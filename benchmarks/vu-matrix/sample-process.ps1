param(
    [Parameter(Mandatory = $true)][string]$SpecPath,
    [Parameter(Mandatory = $true)][int]$DurationSeconds,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [int]$IntervalMs = 500
)

# Samples the app/SSR/aux process groups and writes raw 500 ms rows plus per-process and per-group
# summaries (working set, private bytes, CPU, threads, handles). CPU is reported both as a share of
# one core and as a share of the whole machine.
#
# Uses one Win32_Process query per pass instead of repeated Get-Process calls: under sustained 500
# VU load a per-process Get-Process loop occasionally hit an internal CLR crash, and the WMI snapshot
# gives working set, private bytes, CPU time, threads and handles in a single read.
$ErrorActionPreference = 'Stop'
$spec = Get-Content $SpecPath -Raw | ConvertFrom-Json
$logical = [Environment]::ProcessorCount
$groups = @()
$allPids = @()
foreach ($group in $spec.groups) {
    $pids = @($group.pids | ForEach-Object { [int]$_ } | Where-Object { $_ -gt 0 })
    $groups += [ordered]@{ role = [string]$group.role; pids = $pids }
    $allPids += $pids
}
$allPids = @($allPids | Select-Object -Unique)
$wmiFilter = ($allPids | ForEach-Object { "ProcessId=$_" }) -join ' OR '

$state = @{}
$sampleStart = [DateTime]::UtcNow
$initial = @{}
if ($wmiFilter) {
    foreach ($p in @(Get-CimInstance Win32_Process -Filter $wmiFilter -ErrorAction SilentlyContinue)) {
        $initial[[int]$p.ProcessId] = ([double]$p.KernelModeTime + [double]$p.UserModeTime) / 10000.0
    }
}
foreach ($pidValue in $allPids) {
    if ($initial.ContainsKey([int]$pidValue)) {
        $state["$pidValue"] = [ordered]@{
            rows = [System.Collections.Generic.List[object]]::new()
            firstCpuMs = $initial[[int]$pidValue]
            lastCpuMs = $initial[[int]$pidValue]
            lastAt = [DateTime]::UtcNow
        }
    }
}

$deadline = [DateTime]::UtcNow.AddSeconds($DurationSeconds)
while ([DateTime]::UtcNow -lt $deadline) {
    $now = [DateTime]::UtcNow
    $snapshots = @{}
    try {
        if ($wmiFilter) {
            foreach ($p in @(Get-CimInstance Win32_Process -Filter $wmiFilter -ErrorAction SilentlyContinue)) {
                $snapshots[[int]$p.ProcessId] = $p
            }
        }
    } catch {
        Start-Sleep -Milliseconds $IntervalMs
        continue
    }
    foreach ($group in $groups) {
        foreach ($pidValue in $group.pids) {
            $key = "$pidValue"
            if (-not $state.ContainsKey($key)) { continue }
            if (-not $snapshots.ContainsKey([int]$pidValue)) { continue }
            $p = $snapshots[[int]$pidValue]
            $entry = $state[$key]
            $cpuMs = ([double]$p.KernelModeTime + [double]$p.UserModeTime) / 10000.0
            $elapsed = ($now - $entry.lastAt).TotalMilliseconds
            $cpuPct = if ($elapsed -gt 0) { [math]::Round(($cpuMs - $entry.lastCpuMs) / $elapsed * 100, 2) } else { $null }
            $entry.lastCpuMs = $cpuMs
            $entry.lastAt = $now
            $entry.rows.Add([pscustomobject]@{
                at = $now.ToString('o')
                pid = [int]$pidValue
                role = $group.role
                workingSetMb = [math]::Round(([double]$p.WorkingSetSize) / 1MB, 2)
                privateMb = [math]::Round(([double]$p.PrivatePageCount) / 1MB, 2)
                cpuPctOneCore = $cpuPct
                threads = [int]$p.ThreadCount
                handles = [int]$p.HandleCount
            })
        }
    }
    Start-Sleep -Milliseconds $IntervalMs
}

function Stats($values) {
    $v = @($values | Where-Object { $null -ne $_ } | ForEach-Object { [double]$_ })
    if ($v.Count -eq 0) { return $null }
    $sorted = @($v | Sort-Object)
    $p95Index = [math]::Min($sorted.Count - 1, [math]::Ceiling($sorted.Count * 0.95) - 1)
    $medianIndex = [int][math]::Floor($sorted.Count / 2)
    [ordered]@{
        min = [math]::Round(($v | Measure-Object -Minimum).Minimum, 2)
        avg = [math]::Round(($v | Measure-Object -Average).Average, 2)
        median = [math]::Round($sorted[$medianIndex], 2)
        p95 = [math]::Round($sorted[$p95Index], 2)
        max = [math]::Round(($v | Measure-Object -Maximum).Maximum, 2)
        last = [math]::Round($v[$v.Count - 1], 2)
    }
}

$result = [ordered]@{
    intervalMs = $IntervalMs
    durationSeconds = $DurationSeconds
    logicalProcessors = $logical
    startedAt = $sampleStart.ToString('o')
    finishedAt = (Get-Date).ToUniversalTime().ToString('o')
    groups = @()
    rows = @()
}

foreach ($group in $groups) {
    $processes = @()
    $groupRows = [System.Collections.Generic.List[object]]::new()
    foreach ($pidValue in $group.pids) {
        $key = "$pidValue"
        if (-not $state.ContainsKey($key)) { continue }
        $entry = $state[$key]
        if ($entry.rows.Count -eq 0) { continue }
        $ws = @($entry.rows | ForEach-Object { $_.workingSetMb })
        $priv = @($entry.rows | ForEach-Object { $_.privateMb })
        $cpu = @($entry.rows | ForEach-Object { $_.cpuPctOneCore })
        $threads = @($entry.rows | ForEach-Object { $_.threads })
        $handles = @($entry.rows | ForEach-Object { $_.handles })
        $elapsedSeconds = ($entry.lastAt - $sampleStart).TotalSeconds
        $cores = if ($elapsedSeconds -gt 0) { (($entry.lastCpuMs - $entry.firstCpuMs) / 1000) / $elapsedSeconds } else { $null }
        $processes += [ordered]@{
            pid = [int]$pidValue
            samples = $entry.rows.Count
            workingSetMb = Stats $ws
            privateMb = Stats $priv
            cpuPctOneCoreAvg = if ($null -ne $cores) { [math]::Round($cores * 100, 2) } else { $null }
            cpuPctMachineAvg = if ($null -ne $cores) { [math]::Round($cores * 100 / $logical, 2) } else { $null }
            cpuCoresAvg = if ($null -ne $cores) { [math]::Round($cores, 3) } else { $null }
            cpuPctOneCorePeak = if ($cpu.Count) { [math]::Round(($cpu | Measure-Object -Maximum).Maximum, 2) } else { $null }
            threadsMax = if ($threads.Count) { ($threads | Measure-Object -Maximum).Maximum } else { $null }
            handlesMax = if ($handles.Count) { ($handles | Measure-Object -Maximum).Maximum } else { $null }
        }
        foreach ($row in $entry.rows) { $groupRows.Add($row) }
    }

    $byTime = @{}
    foreach ($row in $groupRows) {
        if (-not $byTime.ContainsKey($row.at)) {
            $byTime[$row.at] = [ordered]@{ at = $row.at; workingSetMb = 0.0; privateMb = 0.0; cpuPctOneCore = 0.0; threads = 0; handles = 0 }
        }
        $agg = $byTime[$row.at]
        $agg.workingSetMb += [double]$row.workingSetMb
        $agg.privateMb += [double]$row.privateMb
        if ($null -ne $row.cpuPctOneCore) { $agg.cpuPctOneCore += [double]$row.cpuPctOneCore }
        $agg.threads += [int]$row.threads
        $agg.handles += [int]$row.handles
    }
    $aggRows = @($byTime.Values | Sort-Object { [DateTime]$_.at })
    $wsAgg = @($aggRows | ForEach-Object { [math]::Round($_.workingSetMb, 2) })
    $privAgg = @($aggRows | ForEach-Object { [math]::Round($_.privateMb, 2) })
    $cpuAgg = @($aggRows | ForEach-Object { [math]::Round($_.cpuPctOneCore, 2) })
    $threadAgg = @($aggRows | ForEach-Object { $_.threads })
    $groupSummary = [ordered]@{
        role = $group.role
        pids = $group.pids
        processes = $processes
        samples = $aggRows.Count
        workingSetMb = Stats $wsAgg
        privateMb = Stats $privAgg
        cpuPctOneCoreAvg = if ($cpuAgg.Count) { [math]::Round(($cpuAgg | Measure-Object -Average).Average, 2) } else { $null }
        cpuPctMachineAvg = if ($cpuAgg.Count) { [math]::Round((($cpuAgg | Measure-Object -Average).Average) / $logical, 2) } else { $null }
        cpuCoresAvg = if ($cpuAgg.Count) { [math]::Round((($cpuAgg | Measure-Object -Average).Average) / 100, 3) } else { $null }
        cpuPctOneCorePeak = if ($cpuAgg.Count) { [math]::Round(($cpuAgg | Measure-Object -Maximum).Maximum, 2) } else { $null }
        cpuPctMachinePeak = if ($cpuAgg.Count) { [math]::Round((($cpuAgg | Measure-Object -Maximum).Maximum) / $logical, 2) } else { $null }
        threadsMax = if ($threadAgg.Count) { ($threadAgg | Measure-Object -Maximum).Maximum } else { $null }
    }
    $result.groups += $groupSummary
    foreach ($row in $groupRows) { $result.rows += $row }
}

$result | ConvertTo-Json -Depth 10 | Set-Content -Path $OutputPath -Encoding utf8
