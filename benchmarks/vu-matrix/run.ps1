param(
    [Parameter(Mandatory = $true)][ValidateSet('inkwell', 'techlandier', 'carparker', 'kitchensink', 'carparkerreplicas', 'techlandierdistributed')][string]$Sample,
    [ValidateSet('public', 'auth', 'both')][string]$Workloads = 'both',
    [int[]]$Levels = @(10, 50, 100, 200, 500),
    [int]$DurationSeconds = 60,
    [int]$WarmupSeconds = 15,
    [double]$ThinkTime = 0.5,
    [switch]$SkipWarmup,
    [switch]$StartOnly,
    [switch]$KeepStack,
    [switch]$DockerProxy
)

# VU-matrix runner: starts one published sample, drives k6 at each VU level with a realistic think
# time, samples every app/SSR process at 500 ms, captures every k6 request point in a gzipped JSON
# stream and writes a stage JSON, per-second CSV and database/cache deltas.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$artifactRoot = Join-Path $root 'benchmarks\artifacts\vu'
$logRoot = Join-Path $PSScriptRoot 'logs'
$resultRoot = Join-Path $PSScriptRoot 'results'
$stateRoot = Join-Path $PSScriptRoot 'state'
New-Item -ItemType Directory -Force -Path $logRoot, $resultRoot, $stateRoot | Out-Null

$k6 = Join-Path $env:LOCALAPPDATA 'bench\k6-v1.3.0-windows-amd64\k6.exe'
if (-not (Test-Path $k6)) { throw "k6 not found at $k6" }
$samplerDll = Join-Path $PSScriptRoot 'tools/sampler/Sampler.dll'
if (-not (Test-Path $samplerDll)) {
    dotnet publish (Join-Path $PSScriptRoot 'sampler/Sampler.csproj') -c Release -o (Join-Path $PSScriptRoot 'tools/sampler') -p:UseAppHost=false --nologo | Out-Null
    if (-not (Test-Path $samplerDll)) { throw "process sampler not found at $samplerDll" }
}
$python = (Get-Command python).Source
$logical = [Environment]::ProcessorCount
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$sampleResults = Join-Path $resultRoot $Sample
New-Item -ItemType Directory -Force -Path $sampleResults | Out-Null

if ($Workloads -eq 'both') { $workloadList = @('public', 'auth') } else { $workloadList = @($Workloads) }
if ($Sample -eq 'kitchensink') { $workloadList = @('auth') }

$commonEnv = @{
    ASPNETCORE_ENVIRONMENT = 'Production'
    DOTNET_gcServer = '0'
    Logging__LogLevel__Default = 'Warning'
    Logging__LogLevel__Microsoft = 'Warning'
    Logging__LogLevel__System = 'Warning'
    JOBS_ENABLED = 'false'
    CRON_ENABLED = 'false'
    RUNWICK_ADMIN_USERNAME = 'perfadmin'
    RUNWICK_ADMIN_PASSWORD = 'perf-local-password'
    AUTH_SECURE_COOKIES = 'false'
    ANALYTICS_SALT = 'bench'
    Inertia__SsrCacheSeconds = '3600'
    Inertia__SsrStaleSeconds = '60'
}

$appKind = switch ($Sample) {
    'carparkerreplicas' { 'carparker' }
    'techlandierdistributed' { 'techlandier' }
    default { $Sample }
}

$state = [ordered]@{
    sample = $Sample
    startedAt = (Get-Date).ToString('o')
    baseUrl = ''
    appKind = $appKind
    appPids = @()
    ssrPids = @()
    auxPids = @()
    appPorts = @()
    containers = @()
    processes = @()
    proxy = $null
    proxyPid = $null
    proxyPrefix = $null
}

function Stop-Tree([int]$processId) {
    if ($processId -le 0) { return }
    Get-CimInstance Win32_Process -Filter "ParentProcessId=$processId" -ErrorAction SilentlyContinue | ForEach-Object {
        Stop-Tree ([int]$_.ProcessId)
    }
    Stop-Process -Id $processId -Force -ErrorAction SilentlyContinue
}

function Stop-Port([int]$port) {
    Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue |
        ForEach-Object {
            $owner = Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue
            # Ports published by Docker (HAProxy, databases) belong to com.docker.backend, not to a
            # sample app. Killing that process stops Docker Desktop's Linux engine; let `docker rm`
            # release published ports instead.
            if ($owner -and $owner.ProcessName -notmatch '^(com\.docker\.backend|dockerd|vpnkit|Docker Desktop)$') {
                Stop-Tree ([int]$_.OwningProcess)
            }
        }
}

function Stop-StrayBun {
    Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Name -match '^(bun|node)(\.exe)?$' -and
            $_.CommandLine -match 'dotnet-inertia-samples' -and
            $_.CommandLine -match 'ssr'
        } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

function Stop-StrayNginx {
    Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Name -eq 'nginx.exe' -and
            $_.CommandLine -match 'vu-matrix[\\/]proxy'
        } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

function Stop-StrayCaddy {
    Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Name -eq 'caddy.exe' -and
            $_.CommandLine -match 'vu-matrix[\\/]proxy'
        } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

function Wait-Healthy([int]$port, [string]$path = '/health', [int]$seconds = 180) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 600
        try {
            $r = Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:$port$path" -TimeoutSec 3
            if ($r.StatusCode -eq 200) { return $true }
        } catch { }
    }
    return $false
}

function Assert-Healthy([int]$port, [string]$label, [string]$path = '/health') {
    if (-not (Wait-Healthy $port $path)) {
        Write-Host "!! $label did not become healthy"
        Get-ChildItem $logRoot -Filter "$Sample-*$label*.log" -ErrorAction SilentlyContinue | ForEach-Object {
            Write-Host "--- $($_.Name) (tail) ---"
            Get-Content $_.FullName -Tail 25
        }
        throw "$label did not become healthy"
    }
}

function Get-AppLog([string]$label) { Join-Path $logRoot "$Sample-$stamp-$label" }

function Start-App([string]$label, [int]$port, [string]$dll, [string]$workDir, [hashtable]$extra) {
    $envMap = $commonEnv.Clone()
    foreach ($key in $extra.Keys) { $envMap[$key] = [string]$extra[$key] }
    if ($port -gt 0) { $envMap.ASPNETCORE_URLS = "http://127.0.0.1:$port" }
    $out = "$(Get-AppLog $label).out.log"
    $err = "$(Get-AppLog $label).err.log"
    $p = Start-Process -FilePath 'dotnet' -ArgumentList @($dll) -WorkingDirectory $workDir -Environment $envMap `
        -RedirectStandardOutput $out -RedirectStandardError $err -PassThru
    return $p
}

function Get-BunChildren([int]$parent) {
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$parent" -ErrorAction SilentlyContinue)
    $result = @()
    foreach ($child in $children) {
        if ($child.Name -match '^(bun|node)(\.exe)?$') { $result += [int]$child.ProcessId }
        $result += Get-BunChildren ([int]$child.ProcessId)
    }
    return $result
}

function Get-PgStats([string]$container) {
    $raw = docker exec $container psql -U techlandier -d techlandier -t -A -F '|' -c "select coalesce(sum(xact_commit),0), coalesce(sum(tup_returned),0), coalesce(sum(tup_fetched),0), coalesce(sum(blks_hit),0), coalesce(sum(blks_read),0) from pg_stat_database where datname='techlandier'; select count(*) from pg_stat_activity where datname='techlandier';" 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $raw) { return $null }
    $lines = @($raw -split "`r?`n" | Where-Object { $_ -match '\|' -or $_ -match '^\d+$' })
    $counters = ($lines[0] -split '\|')
    $connections = if ($lines.Count -gt 1) { [int]$lines[1] } else { $null }
    return [ordered]@{
        xactCommit = [long]$counters[0]
        tupReturned = [long]$counters[1]
        tupFetched = [long]$counters[2]
        blocksHit = [long]$counters[3]
        blocksRead = [long]$counters[4]
        connections = $connections
        maxConnections = 200
    }
}

function Get-MongoStats([string]$container) {
    $json = docker exec $container mongosh --quiet --eval 'const s=db.adminCommand({serverStatus:1}); JSON.stringify({query:Number(s.opcounters.query),command:Number(s.opcounters.command),getmore:Number(s.opcounters.getmore),insert:Number(s.opcounters.insert),update:Number(s.opcounters.update),delete:Number(s.opcounters.delete),current:Number(s.connections.current),available:Number(s.connections.available),pagesRequested:Number(s.wiredTiger.cache["pages requested from the cache"]||0),pagesRead:Number(s.wiredTiger.cache["pages read into cache"]||0),bytesInCache:Number(s.wiredTiger.cache["bytes currently in the cache"]||0)})' 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $json) { return $null }
    return $json | ConvertFrom-Json
}

function Get-RedisStats([string]$container) {
    $info = docker exec $container redis-cli INFO 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $info) { return $null }
    $map = @{}
    foreach ($line in ($info -split "`r?`n")) {
        if ($line -match '^([^:#]+):(.+)$') { $map[$matches[1].Trim()] = $matches[2].Trim() }
    }
    return [ordered]@{
        totalCommands = [long]($map['total_commands_processed'] -as [long])
        keyspaceHits = [long]($map['keyspace_hits'] -as [long])
        keyspaceMisses = [long]($map['keyspace_misses'] -as [long])
        usedMemory = [long]($map['used_memory'] -as [long])
        maxMemory = [long]($map['maxmemory'] -as [long])
    }
}

function Get-DbSnapshot {
    switch ($Sample) {
        'techlandier' { return [ordered]@{ postgres = [ordered]@{ primary = Get-PgStats 'techlandier-postgres-1' } } }
        'techlandierdistributed' {
            return [ordered]@{
                postgres = [ordered]@{
                    primary = Get-PgStats 'techlandier-distributed-dev-postgres-primary-1'
                    replica1 = Get-PgStats 'techlandier-distributed-dev-postgres-replica-1-1'
                    replica2 = Get-PgStats 'techlandier-distributed-dev-postgres-replica-2-1'
                }
                redis = Get-RedisStats 'techlandier-distributed-dev-redis-1'
                cacheRedis = Get-RedisStats 'techlandier-distributed-dev-cache-1'
            }
        }
        'carparker' { return [ordered]@{ mongo = Get-MongoStats 'carparker-mongo-1' } }
        'carparkerreplicas' {
            return [ordered]@{
                mongo = Get-MongoStats 'carparkerreplicas-dev-mongo-1'
                redis = Get-RedisStats 'carparkerreplicas-dev-redis-1'
            }
        }
        default { return $null }
    }
}

function Get-Delta($before, $after, [string[]]$fields, [int]$seconds) {
    $delta = [ordered]@{}
    foreach ($field in $fields) {
        $delta[$field] = if ($null -ne $before -and $null -ne $after) { [double]$after.$field - [double]$before.$field } else { $null }
        $delta["$($field)PerSec"] = if ($null -ne $delta[$field] -and $seconds -gt 0) { [math]::Round($delta[$field] / $seconds, 2) } else { $null }
    }
    return $delta
}

function Get-DbDelta($before, $after, [int]$seconds) {
    if ($null -eq $before -or $null -eq $after) { return $null }
    $result = [ordered]@{}
    if ($before.postgres) {
        $result.postgres = [ordered]@{}
        foreach ($key in @($before.postgres.Keys)) {
            $delta = Get-Delta $before.postgres[$key] $after.postgres[$key] @('xactCommit', 'tupReturned', 'tupFetched', 'blocksHit', 'blocksRead') $seconds
            $hits = $delta.blocksHit
            $reads = $delta.blocksRead
            $delta.blockCacheHitPct = if ($null -ne $hits -and $null -ne $reads -and ($hits + $reads) -gt 0) { [math]::Round(100 * $hits / ($hits + $reads), 2) } else { $null }
            $delta.connections = $after.postgres[$key].connections
            $delta.maxConnections = $after.postgres[$key].maxConnections
            $result.postgres[$key] = $delta
        }
    }
    if ($before.mongo) {
        $delta = Get-Delta $before.mongo $after.mongo @('query', 'command', 'getmore', 'insert', 'update', 'delete', 'pagesRequested', 'pagesRead') $seconds
        $delta.currentConnections = $after.mongo.current
        $delta.availableConnections = $after.mongo.available
        $delta.cacheBytes = $after.mongo.bytesInCache
        $delta.pageCacheHitPct = if ($null -ne $delta.pagesRequested -and $delta.pagesRequested -gt 0) { [math]::Round(100 * (1 - $delta.pagesRead / $delta.pagesRequested), 2) } else { $null }
        $result.mongo = $delta
    }
    if ($before.redis) {
        $result.redis = Get-Delta $before.redis $after.redis @('totalCommands', 'keyspaceHits', 'keyspaceMisses') $seconds
        $result.redis.usedMemoryMb = if ($after.redis.usedMemory) { [math]::Round($after.redis.usedMemory / 1MB, 2) } else { $null }
        $result.redis.maxMemoryMb = if ($after.redis.maxMemory) { [math]::Round($after.redis.maxMemory / 1MB, 2) } else { $null }
    }
    if ($before.cacheRedis) {
        $result.cacheRedis = Get-Delta $before.cacheRedis $after.cacheRedis @('totalCommands', 'keyspaceHits', 'keyspaceMisses') $seconds
        $result.cacheRedis.usedMemoryMb = if ($after.cacheRedis.usedMemory) { [math]::Round($after.cacheRedis.usedMemory / 1MB, 2) } else { $null }
    }
    return $result
}

function Start-Proxy([string]$name, [int]$hostPort, [string]$config) {
    docker rm -f $name *> $null
    docker run -d --name $name -p "${hostPort}:8080" --add-host=host.docker.internal:host-gateway `
        -v "${config}:/usr/local/etc/haproxy/haproxy.cfg:ro" haproxy:3.2-alpine *> $null
    if (-not (Wait-Healthy $hostPort '/alive' 60)) { throw "proxy $name did not become healthy" }
    return [ordered]@{
        kind = 'haproxy-docker'
        container = $name
        pid = $null
        prefix = $null
    }
}

function Start-NginxProxy([string]$sample, [int]$hostPort, [int[]]$backends) {
    $candidates = @(
        $env:NGINX_EXE,
        'C:\laragon\bin\nginx\nginx-1.22.0\nginx.exe',
        (Get-Command nginx -ErrorAction SilentlyContinue).Source
    ) | Where-Object { $_ -and (Test-Path $_) }
    $nginx = $candidates | Select-Object -First 1
    if (-not $nginx) { return $null }

    $prefix = Join-Path $root "benchmarks/vu-matrix/proxy/$sample"
    Remove-Item -Recurse -Force $prefix -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Join-Path $prefix 'logs') | Out-Null
    foreach ($dir in @('client_body_temp', 'proxy_temp', 'fastcgi_temp', 'uwsgi_temp', 'scgi_temp')) {
        New-Item -ItemType Directory -Force -Path (Join-Path $prefix "temp/$dir") | Out-Null
    }
    $servers = ($backends | ForEach-Object { "        server 127.0.0.1:$_;" }) -join "`n"
    $config = @"
worker_processes 2;
error_log logs/error.log warn;
pid logs/nginx.pid;
events { worker_connections 8192; multi_accept on; }
http {
    access_log off;
    sendfile on;
    tcp_nopush on;
    upstream apps {
        zone apps 64k;
        keepalive 128;
        keepalive_requests 10000;
$servers
    }
    server {
        listen $hostPort;
        location / {
            proxy_pass http://apps;
            proxy_http_version 1.1;
            proxy_set_header Connection "";
            proxy_set_header Host `$host;
            proxy_set_header X-Forwarded-For `$proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto http;
            proxy_connect_timeout 5s;
            proxy_read_timeout 120s;
        }
    }
}
"@
    Set-Content -Path (Join-Path $prefix 'nginx.conf') -Value $config -Encoding ascii
    $prefixArg = $prefix.Replace('\', '/')
    $process = Start-Process -FilePath $nginx -ArgumentList @('-p', $prefixArg, '-c', 'nginx.conf') `
        -WindowStyle Hidden -PassThru
    if (-not (Wait-Healthy $hostPort '/alive' 60)) {
        throw "nginx proxy for $sample did not become healthy; see $prefix/logs/error.log"
    }
    return [ordered]@{
        kind = 'nginx-native'
        container = $null
        pid = $process.Id
        prefix = $prefix
    }
}

function Start-CaddyProxy([string]$sample, [int]$hostPort, [int[]]$backends) {
    $candidates = @(
        $env:CADDY_EXE,
        (Join-Path $PSScriptRoot 'tools/caddy.exe'),
        (Get-Command caddy -ErrorAction SilentlyContinue).Source
    ) | Where-Object { $_ -and (Test-Path $_) }
    $caddy = $candidates | Select-Object -First 1
    if (-not $caddy) { return $null }

    $prefix = Join-Path $root "benchmarks/vu-matrix/proxy/$sample"
    Remove-Item -Recurse -Force $prefix -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $prefix | Out-Null
    $upstreams = ($backends | ForEach-Object { "127.0.0.1:$_" }) -join ' '
    $config = @"
{
    admin off
    auto_https off
}

:$hostPort {
    reverse_proxy $upstreams {
        lb_policy round_robin
        health_uri /alive
        health_interval 2s
        health_timeout 2s
    }
}
"@
    $configPath = Join-Path $prefix 'Caddyfile'
    Set-Content -Path $configPath -Value $config -Encoding ascii
    $process = Start-Process -FilePath $caddy `
        -ArgumentList @('run', '--config', $configPath, '--adapter', 'caddyfile') `
        -RedirectStandardOutput (Join-Path $prefix 'caddy.out.log') `
        -RedirectStandardError (Join-Path $prefix 'caddy.err.log') `
        -WindowStyle Hidden -PassThru
    if (-not (Wait-Healthy $hostPort '/alive' 60)) {
        throw "Caddy proxy for $sample did not become healthy; see $prefix/caddy.err.log"
    }
    return [ordered]@{
        kind = 'caddy-native'
        container = $null
        pid = $process.Id
        prefix = $prefix
    }
}

function Start-EdgeProxy([string]$sample, [int]$hostPort, [int[]]$backends, [string]$containerName, [string]$haproxyConfig) {
    if (-not $DockerProxy) {
        $nginx = Start-NginxProxy $sample $hostPort $backends
        if ($null -ne $nginx) {
            Write-Host "Edge proxy: native nginx on $hostPort (no Docker Desktop hairpin)"
            return $nginx
        }
        $caddy = Start-CaddyProxy $sample $hostPort $backends
        if ($null -ne $caddy) {
            Write-Host "Edge proxy: native Caddy on $hostPort (no Docker Desktop hairpin)"
            return $caddy
        }
        Write-Warning 'Native nginx/Caddy not found; falling back to HAProxy in Docker.'
    }
    $proxy = Start-Proxy $containerName $hostPort $haproxyConfig
    Write-Host "Edge proxy: HAProxy container $containerName on $hostPort"
    return $proxy
}

function Start-Stack {
    Stop-StrayBun
    Stop-StrayNginx
    Stop-StrayCaddy
    # Remove proxies first so their published ports are released before the port sweep. Starting a
    # sample while the other sample's proxy is still up used to make the sweep kill com.docker.backend.
    docker rm -f perf-cp-proxy perf-tld-proxy *> $null
    foreach ($port in @(5100, 5199, 5170, 8184, 8185, 8201, 8202, 8203, 8401, 8402, 8403, 8404, 8405, 13901, 13902, 13903, 13801, 13802, 13803, 13814, 13815, 13816)) { Stop-Port $port }

    switch ($Sample) {
        'inkwell' {
            $artifact = Join-Path $artifactRoot 'Inkwell'
            $work = Join-Path $root 'samples/Inkwell/src/Inkwell'
            $app = Start-App 'app' 5100 (Join-Path $artifact 'Inkwell.dll') $work @{
                APP_BASE_URL = 'http://127.0.0.1:5100'
                Inertia__SsrBasePort = '13814'
            }
            $state.appPids = @($app.Id)
            $state.appPorts = @(5100)
            $state.baseUrl = 'http://127.0.0.1:5100'
            Assert-Healthy 5100 'app'
        }
        'techlandier' {
            $artifact = Join-Path $artifactRoot 'TechLandier'
            $work = Join-Path $root 'samples/TechLandier/src/TechLandier'
            $app = Start-App 'app' 5199 (Join-Path $artifact 'TechLandier.dll') $work @{
                APP_BASE_URL = 'http://127.0.0.1:5199'
                DATABASE_URL = 'postgresql://techlandier:local-dev-password@localhost:5433/techlandier'
                DATABASE_POOL_SIZE = if ($env:BENCH_PG_POOL) { $env:BENCH_PG_POOL } else { '100' }
                Inertia__SsrBasePort = '13815'
            }
            $state.appPids = @($app.Id)
            $state.appPorts = @(5199)
            $state.baseUrl = 'http://127.0.0.1:5199'
            Assert-Healthy 5199 'app'
        }
        'carparker' {
            $artifact = Join-Path $artifactRoot 'CarParker'
            $work = Join-Path $root 'samples/CarParker/src/CarParker'
            $mongoUrl = 'mongodb://localhost:27017/?replicaSet=rs0&directConnection=true'
            if ($env:BENCH_MONGO_MAX_POOL) { $mongoUrl += "&maxPoolSize=$($env:BENCH_MONGO_MAX_POOL)" }
            $app = Start-App 'app' 5199 (Join-Path $artifact 'CarParker.dll') $work @{
                APP_BASE_URL = 'http://127.0.0.1:5199'
                DATABASE_URL = $mongoUrl
                DATABASE_NAME = 'carparker'
                MONGO_MODE = 'replica'
                Inertia__SsrBasePort = '13816'
            }
            $state.appPids = @($app.Id)
            $state.appPorts = @(5199)
            $state.baseUrl = 'http://127.0.0.1:5199'
            Assert-Healthy 5199 'app'
        }
        'kitchensink' {
            $artifact = Join-Path $artifactRoot 'KitchenSink'
            # The published output carries app.html; running from the artifact also keeps the
            # App_Data database, Data Protection keys and logs under a fresh benchmark directory.
            $work = $artifact
            $app = Start-App 'app' 5170 (Join-Path $artifact 'KitchenSink.dll') $work @{
                APP_BASE_URL = 'http://127.0.0.1:5170'
                Demo__GlobalRateLimit = 'false'
                Demo__DailyReset = 'false'
                App__DataDir = 'App_Data'
            }
            $state.appPids = @($app.Id)
            $state.appPorts = @(5170)
            $state.baseUrl = 'http://127.0.0.1:5170'
            Assert-Healthy 5170 'app'
        }
        'carparkerreplicas' {
            $artifact = Join-Path $artifactRoot 'CarParkerReplicas'
            $apps = @()
            for ($i = 0; $i -lt 3; $i++) {
                $port = 8201 + $i
                $ssrPort = 13801 + $i
                $apps += Start-App "app$($i + 1)" $port (Join-Path $artifact 'CarParkerReplicas.dll') $artifact @{
                    APP_BASE_URL = 'http://127.0.0.1:8184'
                    DATABASE_URL = 'mongodb://localhost:27018/?replicaSet=rs0&directConnection=true'
                    DATABASE_NAME = 'carparker_bench'
                    MONGO_MODE = 'replica'
                    REDIS_URL = 'redis://localhost:6388'
                    REPLICA_NAMESPACE = 'CarParkerReplicas:perf'
                    CACHE_VERSION = 'v1'
                    RUNWICK_DATABASE_URL = 'Host=localhost;Port=5444;Database=carparker_runwick;Username=carparker;Password=local-dev-password'
                    Replicas__Enabled = 'true'
                    Database__InitializeOnStartup = 'false'
                    Inertia__SsrBasePort = "$ssrPort"
                }
            }
            $state.appPids = @($apps | ForEach-Object { $_.Id })
            $state.appPorts = @(8201, 8202, 8203)
            for ($i = 0; $i -lt 3; $i++) { Assert-Healthy (8201 + $i) "app$($i + 1)" }
            $config = Join-Path $root 'benchmarks/replica-comparison/haproxy-cp.cfg'
            $proxy = Start-EdgeProxy 'carparkerreplicas' 8184 @(8201, 8202, 8203) 'perf-cp-proxy' $config
            $state.baseUrl = 'http://127.0.0.1:8184'
            $state.proxy = $proxy
            $state.proxyPid = $proxy.pid
            $state.proxyPrefix = $proxy.prefix
            $state.containers = @($proxy.container | Where-Object { $_ })
        }
        'techlandierdistributed' {
            $artifact = Join-Path $artifactRoot 'TechLandierDistributed'
            $main = Join-Path $artifact 'MainApp'
            $workerDir = Join-Path $artifact 'Worker'
            $realtimeDir = Join-Path $artifact 'Realtime'
            $common = @{
                APP_BASE_URL = 'http://127.0.0.1:8185'
                DATABASE_URL = 'Host=localhost;Port=5443;Database=techlandier;Username=techlandier;Password=local-dev-password;Options=-c pgdog.role=primary;Maximum Pool Size=50'
                DATABASE_READ_URL = 'Host=localhost;Port=5443;Database=techlandier;Username=techlandier;Password=local-dev-password;Options=-c pgdog.role=replica;Maximum Pool Size=25'
                DATABASE_MIGRATE_URL = 'Host=localhost;Port=5442;Database=techlandier;Username=techlandier;Password=local-dev-password;Maximum Pool Size=5'
                DATABASE_MIGRATE_ON_STARTUP = 'false'
                RUNWICK_DATABASE_URL = 'Host=localhost;Port=5442;Database=techlandier;Username=techlandier;Password=local-dev-password;Maximum Pool Size=20'
                REDIS_URL = 'redis://localhost:6389'
                CACHE_REDIS_URL = 'redis://localhost:6390'
                REPLICA_NAMESPACE = 'TechLandierDistributed:perf'
                CACHE_VERSION = 'v1'
                REPLICAS_ENABLED = 'true'
                INERTIA__SSR = 'true'
                INERTIA__SSRURLS__0 = 'http://127.0.0.1:13901'
                INERTIA__SSRURLS__1 = 'http://127.0.0.1:13902'
                INERTIA__SSRURLS__2 = 'http://127.0.0.1:13903'
                INERTIA__SSRTIMEOUTSECONDS = '2'
            }
            $ssrPids = @()
            for ($i = 0; $i -lt 3; $i++) {
                $ssrEnv = @{
                    INERTIA_SSR_HOST = '127.0.0.1'
                    INERTIA_SSR_PORT = "$(13901 + $i)"
                    NODE_ENV = 'production'
                }
                $out = "$(Get-AppLog "ssr$($i + 1)").out.log"
                $err = "$(Get-AppLog "ssr$($i + 1)").err.log"
                $p = Start-Process -FilePath 'bun' -ArgumentList @('ssr/ssr.js') -WorkingDirectory $main -Environment $ssrEnv `
                    -RedirectStandardOutput $out -RedirectStandardError $err -PassThru
                $ssrPids += $p.Id
                if (-not (Wait-Healthy (13901 + $i) '/health' 60)) { throw "ssr$($i + 1) did not become healthy" }
            }
            $state.ssrPids = $ssrPids

            $apps = @()
            for ($i = 0; $i -lt 3; $i++) {
                $apps += Start-App "main$($i + 1)" (8401 + $i) (Join-Path $main 'TechLandierDistributed.MainApp.dll') $main $common
            }
            $state.appPids = @($apps | ForEach-Object { $_.Id })
            $state.appPorts = @(8401, 8402, 8403)
            for ($i = 0; $i -lt 3; $i++) { Assert-Healthy (8401 + $i) "main$($i + 1)" }

            $workerEnv = $common.Clone()
            $workerEnv.JOBS_ENABLED = 'true'
            $workerEnv.INERTIA__SSR = 'false'
            $worker = Start-App 'worker' 8405 (Join-Path $workerDir 'TechLandierDistributed.Worker.dll') $workerDir $workerEnv

            $realtimeEnv = $common.Clone()
            $realtimeEnv.INERTIA__SSR = 'false'
            $realtime = Start-App 'realtime' 8404 (Join-Path $realtimeDir 'TechLandierDistributed.Realtime.dll') $realtimeDir $realtimeEnv
            $state.auxPids = @($worker.Id, $realtime.Id)
            Assert-Healthy 8404 'realtime'

            $config = Join-Path $root 'benchmarks/replica-comparison/haproxy-tld.cfg'
            $proxy = Start-EdgeProxy 'techlandierdistributed' 8185 @(8401, 8402, 8403) 'perf-tld-proxy' $config
            $state.baseUrl = 'http://127.0.0.1:8185'
            $state.proxy = $proxy
            $state.proxyPid = $proxy.pid
            $state.proxyPrefix = $proxy.prefix
            $state.containers = @($proxy.container | Where-Object { $_ })
        }
    }

    Start-Sleep -Seconds 1
    if ($state.ssrPids.Count -eq 0) {
        foreach ($appPid in $state.appPids) { $state.ssrPids += Get-BunChildren ([int]$appPid) }
        $state.ssrPids = @($state.ssrPids | Select-Object -Unique)
    }
    $state.processGroups = @(
        [ordered]@{ role = 'app'; pids = @($state.appPids) },
        [ordered]@{ role = 'ssr'; pids = @($state.ssrPids) },
        [ordered]@{ role = 'aux'; pids = @($state.auxPids) }
    )
    $state | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $stateRoot "$Sample.json") -Encoding utf8
    Write-Host "Stack ready: $Sample at $($state.baseUrl) apps=$($state.appPids -join ',') ssr=$($state.ssrPids -join ',')"
}

function Invoke-K6([string]$workload, [int]$vus, [string]$duration, [string]$summary, [string]$log, [string]$rawPath) {
    $script = if ($workload -eq 'auth') { Join-Path $root 'benchmarks/auth-load.js' } else { Join-Path $root 'benchmarks/load.js' }
    $envMap = @{
        BASE_URL = $state.baseUrl
        BASE_URLS = $state.baseUrl
        APP = $state.appKind
        PROFILE = 'ramp'
        VUS = "$vus"
        RAMP_SECONDS = '10'
        DURATION = $duration
        THINK_TIME = "$ThinkTime"
        SUMMARY_PATH = $summary
        K6_INFLUXDB_PUSH_INTERVAL = '2s'
        K6_INFLUXDB_CONCURRENT_WRITES = '4'
    }
    $k6Args = @('run')
    if ($rawPath) { $k6Args += @('--out', "json=$rawPath") }
    $k6Args += $script
    $p = Start-Process -FilePath $k6 -ArgumentList $k6Args -Environment $envMap -PassThru `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    return $p
}

function Get-K6Cpu([System.Diagnostics.Process]$process, [double]$seconds) {
    try {
        $cpuSeconds = $process.TotalProcessorTime.TotalSeconds
        return [ordered]@{
            cpuSeconds = [math]::Round($cpuSeconds, 2)
            cpuCoresAvg = if ($seconds -gt 0) { [math]::Round($cpuSeconds / $seconds, 3) } else { $null }
            cpuPctMachineAvg = if ($seconds -gt 0) { [math]::Round($cpuSeconds / $seconds / $logical * 100, 2) } else { $null }
        }
    } catch {
        return [ordered]@{ cpuSeconds = $null; cpuCoresAvg = $null; cpuPctMachineAvg = $null }
    }
}

try {
    Start-Stack
    if ($StartOnly) {
        Write-Host "Stack left running at $($state.baseUrl); state: $(Join-Path $stateRoot "$Sample.json")"
        return
    }

    foreach ($workload in $workloadList) {
        $workloadDir = Join-Path $sampleResults $workload
        New-Item -ItemType Directory -Force -Path $workloadDir | Out-Null
        if (-not $SkipWarmup) {
            Write-Host "Warming up $workload for $WarmupSeconds s at 10 VUs ..."
            $warmLog = Join-Path $workloadDir 'warmup.log'
            $warmSummary = Join-Path $workloadDir 'warmup.json'
            $warm = Invoke-K6 $workload 10 "${WarmupSeconds}s" $warmSummary $warmLog $null
            $warm.WaitForExit()
            if ($warm.ExitCode -ne 0) { throw "warmup failed for $workload; see $warmLog" }
            Start-Sleep -Seconds 3
        }

        foreach ($vus in $Levels) {
            $stageDir = Join-Path $workloadDir "$($vus)vu"
            New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
            $summaryPath = Join-Path $stageDir 'k6.json'
            $rawPath = Join-Path $stageDir 'k6-raw.json.gz'
            $k6Log = Join-Path $stageDir 'k6.log'
            $processPath = Join-Path $stageDir 'process.json'
            $specPath = Join-Path $stageDir 'process-spec.json'
            Remove-Item $processPath, $rawPath, (Join-Path $stageDir 'sampler.err.log') -Force -ErrorAction SilentlyContinue
            @{ groups = @($state.processGroups) } | ConvertTo-Json -Depth 6 | Set-Content $specPath -Encoding utf8

            $rampSeconds = 10
            $stageSeconds = $DurationSeconds + $rampSeconds + 5
            $samplerSeconds = $stageSeconds + 15
            Write-Host "$Sample / $workload / $vus VUs / ${rampSeconds}s ramp + $($DurationSeconds)s hold ..."
            $sampler = Start-Process -FilePath 'dotnet' -ArgumentList @(
                $samplerDll, '--spec', $specPath, '--duration-seconds', "$samplerSeconds",
                '--output', $processPath, '--interval-ms', '500'
            ) -PassThru -RedirectStandardOutput (Join-Path $stageDir 'sampler.out.log') -RedirectStandardError (Join-Path $stageDir 'sampler.err.log')
            $dbBefore = Get-DbSnapshot
            Start-Sleep -Seconds 3
            $k6Proc = Invoke-K6 $workload $vus "${DurationSeconds}s" $summaryPath $k6Log $rawPath
            $k6Proc.WaitForExit()
            $k6Exit = $k6Proc.ExitCode
            $k6Seconds = $stageSeconds
            $k6Cpu = Get-K6Cpu $k6Proc $k6Seconds
            $dbAfter = Get-DbSnapshot
            $dbPath = Join-Path $stageDir 'db.json'
            $dbDelta = Get-DbDelta $dbBefore $dbAfter $stageSeconds
            if ($null -ne $dbDelta) { $dbDelta | ConvertTo-Json -Depth 8 | Set-Content $dbPath -Encoding utf8 }
            Start-Sleep -Seconds 3
            if (-not $sampler.HasExited) { $sampler.WaitForExit() }
            if (-not (Test-Path $processPath)) {
                throw "process sampler did not write $processPath; see $stageDir/sampler.err.log"
            }

            $stageJson = Join-Path $stageDir 'stage.json'
            & $python (Join-Path $PSScriptRoot 'parse-stage.py') `
                --raw $rawPath --summary $summaryPath --process $processPath --db $dbPath `
                --sample $Sample --workload $workload --vus $vus --duration $DurationSeconds `
                --ramp-seconds $rampSeconds `
                --out $stageJson --series (Join-Path $stageDir 'series.csv') `
                --k6-exit $k6Exit --k6-cpu-seconds "$($k6Cpu.cpuSeconds)" --k6-cpu-cores "$($k6Cpu.cpuCoresAvg)"
            if ($LASTEXITCODE -ne 0) { throw "parse-stage failed for $Sample/$workload/${vus}vu" }

            $stage = Get-Content $stageJson -Raw | ConvertFrom-Json
            Write-Host ("  rps={0:N0} p95={1:N1}ms p99={2:N1}ms fail={3:P2} cpu={4:N2} cores appRSS={5:N0}MB peak={6:N0}MB" -f `
                $stage.load.rps, $stage.load.latency.p95, $stage.load.latency.p99, $stage.load.failed, `
                $stage.process.groups.app.cpuCoresAvg, $stage.process.groups.app.workingSetMb.median, $stage.process.groups.app.workingSetMb.max)

        }
    }
} finally {
    if (-not ($KeepStack -or $StartOnly)) {
        if ($state.proxyPid) { Stop-Tree ([int]$state.proxyPid) }
        docker rm -f perf-cp-proxy perf-tld-proxy *> $null
        foreach ($pidValue in @($state.auxPids) + @($state.ssrPids) + @($state.appPids)) {
            Stop-Tree ([int]$pidValue)
        }
        Stop-StrayBun
        Stop-StrayNginx
        Stop-StrayCaddy
        Write-Host 'Stack stopped.'
    }
}
