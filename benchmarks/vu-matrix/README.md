# VU-matrix load harness

Runs one sample at a time at **10 → 50 → 100 → 200 → 500 virtual users** and records throughput,
percentiles, CPU, working set, private bytes, CPU peaks, realtime per-second series and database
counters. The generated report is [`summary.md`](summary.md), also copied to
[`docs/LOAD_TEST_VU_MATRIX_2026_11_30.md`](../../docs/LOAD_TEST_VU_MATRIX_2026_11_30.md).

## Layout

| Path | Purpose |
|---|---|
| `publish-all.ps1` | Release publish for all six samples, including Vite client/SSR bundles |
| `run.ps1` | Start a sample, run the VU ladder, sample processes, capture DB counters |
| `sampler/` | .NET process sampler (working set, private bytes, CPU, threads, handles) |
| `parse-stage.py` | Merge k6 JSON, process samples and DB deltas into `stage.json` + `series.csv` |
| `summarize.py` | Build `summary.md`, `summary.json` and the charts |
| `results/` | Per-stage raw evidence (git-ignored) |
| `charts/` | Matrix and realtime charts used by the report |

## Run

```powershell
# once, after the sample databases are seeded
pwsh benchmarks/vu-matrix/publish-all.ps1

pwsh benchmarks/vu-matrix/run.ps1 -Sample inkwell -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample techlandier -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample carparker -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample kitchensink -Workloads auth
pwsh benchmarks/vu-matrix/run.ps1 -Sample carparkerreplicas -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample techlandierdistributed -Workloads both

python benchmarks/vu-matrix/summarize.py
```

`run.ps1` defaults to `-Levels 10,50,100,200,500`, a 60 s hold per level and a 0.5 s think time.
Pass a `[int[]]` from PowerShell (`-Levels 10,50`) when invoking the script directly; the
`pwsh -File` form treats `10,50` as one string, so use the default or `pwsh -Command`.

## Measurement model

- Every stage is `10 s ramp + 60 s hold + 5 s ramp-down` (`ramping-vus`). The ramp avoids a SYN
  stampede when 500 VUs start at once, and the ramp/drain are excluded from the aggregates.
- k6 writes a gzipped JSON stream carrying every request point. `parse-stage.py` filters
  `http_req_duration` points to the steady window, so p50/p90/p95/p99/max are exact rather than
  sampled. Do not use k6's InfluxDB output for this: it silently dropped roughly half the points
  at high rates on this host.
- Process sampling is 500 ms. `normal` memory is the median of the steady window; `peak` is the
  maximum sample; `base` is the last sample before the steady window.
- DB snapshots use `pg_stat_database`/`pg_stat_activity`, MongoDB `serverStatus()` and Redis INFO
  before and after the stage. Connection counts are after-stage residuals, not peaks.
- Single-application samples run on the host against dev database containers. Replica samples run
  as three host instances behind a native nginx edge, with Mongo/Redis/PostgreSQL/PgDog in Docker.
  Native nginx avoids Docker Desktop's Windows-to-WSL published-port hairpin; the production Compose
  files still use HAProxy, with `http-reuse safe`, keep-alive and tuned health checks. Caddy native is
  supported as the next fallback (`CADDY_EXE` or `tools/caddy.exe`).

## Prerequisites

.NET 10 SDK, Bun 1.3+, k6 1.3.0 at `%LOCALAPPDATA%\bench\k6-v1.3.0-windows-amd64\k6.exe`,
Python 3.11+ with matplotlib, Docker Desktop, a native nginx (`NGINX_EXE`; Laragon path is
auto-detected) or Caddy (`CADDY_EXE`; `tools/caddy.exe` is used when present), and seeded databases
for TechLandier, CarParker, CarParkerReplicas and TechLandierDistributed. The harness fills
KitchenSink's `App_Data` on first run.
