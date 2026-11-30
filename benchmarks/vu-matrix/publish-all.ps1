param(
    [string[]]$Only = @(),
    [switch]$SkipFrontend
)

# Publishes the six samples the way their Dockerfiles do: Vite client bundle, SSR bundle where the
# sample has one, then a Release framework-dependent publish. Output:
#   benchmarks/artifacts/vu/<Sample>/            (single-app samples)
#   benchmarks/artifacts/vu/TechLandierDistributed/{MainApp,Worker,Realtime}
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$outRoot = Join-Path $root 'benchmarks\artifacts\vu'
$logRoot = Join-Path $PSScriptRoot 'logs'
New-Item -ItemType Directory -Force -Path $outRoot, $logRoot | Out-Null

$samples = @(
    @{ Name = 'Inkwell'; Project = 'samples/Inkwell/src/Inkwell'; Csproj = 'Inkwell.csproj'; Ssr = $true },
    @{ Name = 'TechLandier'; Project = 'samples/TechLandier/src/TechLandier'; Csproj = 'TechLandier.csproj'; Ssr = $true },
    @{ Name = 'CarParker'; Project = 'samples/CarParker/src/CarParker'; Csproj = 'CarParker.csproj'; Ssr = $true },
    @{ Name = 'CarParkerReplicas'; Project = 'samples/CarParkerReplicas/src/CarParkerReplicas'; Csproj = 'CarParkerReplicas.csproj'; Ssr = $true },
    @{ Name = 'KitchenSink'; Project = 'samples/KitchenSink/src/KitchenSink'; Csproj = 'KitchenSink.csproj'; Ssr = $false }
)

function Invoke-Step([string]$label, [scriptblock]$block, [string]$log) {
    Write-Host "== $label =="
    & $block *> $log
    if ($LASTEXITCODE -ne 0) { throw "$label failed (exit $LASTEXITCODE); see $log" }
}

foreach ($sample in $samples) {
    if ($Only.Count -gt 0 -and $Only -notcontains $sample.Name) { continue }
    $project = Join-Path $root $sample.Project
    $out = Join-Path $outRoot $sample.Name
    Write-Host "Publishing $($sample.Name) -> $out"
    if (-not $SkipFrontend) {
        Push-Location $project
        try {
            Invoke-Step "$($sample.Name) bun install" { bun install --frozen-lockfile } (Join-Path $logRoot "publish-$($sample.Name)-install.log")
            Invoke-Step "$($sample.Name) vite build" { bun --bun vite build } (Join-Path $logRoot "publish-$($sample.Name)-client.log")
            if ($sample.Ssr) {
                Invoke-Step "$($sample.Name) vite ssr" { bun --bun vite build --ssr } (Join-Path $logRoot "publish-$($sample.Name)-ssr.log")
            }
        } finally { Pop-Location }
    }
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    Invoke-Step "$($sample.Name) dotnet publish" {
        dotnet publish (Join-Path $project $sample.Csproj) -c Release -o $out /p:UseAppHost=false
    } (Join-Path $logRoot "publish-$($sample.Name)-dotnet.log")
    $buildDest = Join-Path $out 'wwwroot/build'
    if (Test-Path $buildDest) { Remove-Item -Recurse -Force $buildDest }
    Copy-Item -Recurse -Force (Join-Path $project 'wwwroot/build') $buildDest
    if ($sample.Ssr) {
        $ssrDest = Join-Path $out 'ssr'
        if (Test-Path $ssrDest) { Remove-Item -Recurse -Force $ssrDest }
        Copy-Item -Recurse -Force (Join-Path $project 'ssr') $ssrDest
    }
}

if ($Only.Count -eq 0 -or $Only -contains 'TechLandierDistributed') {
    $project = Join-Path $root 'samples/TechLandierDistributed/apps/MainApp'
    $out = Join-Path $outRoot 'TechLandierDistributed'
    Write-Host "Publishing TechLandierDistributed -> $out"
    if (-not $SkipFrontend) {
        Push-Location $project
        try {
            Invoke-Step 'TechLandierDistributed bun install' { bun install --frozen-lockfile } (Join-Path $logRoot 'publish-TechLandierDistributed-install.log')
            Invoke-Step 'TechLandierDistributed vite build' { bun --bun vite build } (Join-Path $logRoot 'publish-TechLandierDistributed-client.log')
            Invoke-Step 'TechLandierDistributed vite ssr' { bun --bun vite build --ssr } (Join-Path $logRoot 'publish-TechLandierDistributed-ssr.log')
        } finally { Pop-Location }
    }
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    foreach ($app in @('MainApp', 'Worker', 'Realtime')) {
        $appProj = Join-Path $root "samples/TechLandierDistributed/apps/$app"
        $appOut = Join-Path $out $app
        Invoke-Step "TechLandierDistributed $app publish" {
            dotnet publish (Join-Path $appProj "TechLandierDistributed.$app.csproj") -c Release -o $appOut /p:UseAppHost=false
        } (Join-Path $logRoot "publish-TechLandierDistributed-$app.log")
    }
    $buildDest = Join-Path $out 'MainApp/wwwroot/build'
    if (Test-Path $buildDest) { Remove-Item -Recurse -Force $buildDest }
    Copy-Item -Recurse -Force (Join-Path $project 'wwwroot/build') $buildDest
    $ssrDest = Join-Path $out 'MainApp/ssr'
    if (Test-Path $ssrDest) { Remove-Item -Recurse -Force $ssrDest }
    Copy-Item -Recurse -Force (Join-Path $project 'ssr') $ssrDest
}

Write-Host "Done. Artifacts under $outRoot"
