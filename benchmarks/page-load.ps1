# Sample the web process while the Node client measures end-to-end page responses.
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][int]$Port,
    [Parameter(Mandatory)][string]$Page,
    [switch]$KitchenLogin
)

$ErrorActionPreference = 'Stop'
$web = Get-Process -Id $ProcessId
$start = [Diagnostics.ProcessStartInfo]::new('node')
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.ArgumentList.Add((Join-Path $PSScriptRoot 'page-load.mjs'))
$start.ArgumentList.Add("http://127.0.0.1:$Port")
$start.ArgumentList.Add($Page)
if ($KitchenLogin) { $start.ArgumentList.Add('--kitchen') }

$client = [Diagnostics.Process]::Start($start)
try {
    $samples = [Collections.Generic.List[double]]::new()
    do {
        $web.Refresh()
        if ($web.HasExited) { throw 'The web process stopped during the measurement.' }
        $samples.Add($web.WorkingSet64 / 1MB)
    } until ($client.WaitForExit(100))
    if ($client.ExitCode) { throw "Page measurement failed for $Page" }
    $row = $client.StandardOutput.ReadToEnd() | ConvertFrom-Json -AsHashtable
    $memory = $samples | Measure-Object -Average -Maximum
    $row.peak = $memory.Maximum
    $row.avgRSS = $memory.Average
    $row | ConvertTo-Json
} finally {
    if (!$client.HasExited) { $client.Kill() }
    $client.Dispose()
    $web.Dispose()
}
