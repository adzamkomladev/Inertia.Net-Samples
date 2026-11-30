# VU-matrix load test — six Inertia.Net samples

Date: 2026-11-30  
Host: Intel Core i5-8265U (4 cores / 8 logical), 16 GB RAM, Windows 10, Docker Desktop 8 GB  
.NET: 10.0.15, Inertia.Net 1.10.1, k6 1.3.0  
Workload: read-only public and signed-in routes; 0.5 s think time; 10 s ramp, 60 s hold, 5 s ramp-down; steady-state window excludes ramp and drain.

## Targets

| Sample | Entry point | App processes | Backing services | Workloads |
|---|---|---|---|---|
| Inkwell | `:5100` | 1 ASP.NET app + managed Bun SSR | SQLite (`App_Data/app.db`) | public, auth |
| TechLandier | `:5199` | 1 ASP.NET app + managed Bun SSR | PostgreSQL 18 (`:5433`) | public, auth |
| CarParker | `:5199` | 1 ASP.NET app + managed Bun SSR | MongoDB 9 replica set (`:27017`) | public, auth |
| KitchenSink | `:5170` | 1 ASP.NET app, no SSR | SQLite (`App_Data/kitchen-sink.db`) | auth only |
| CarParkerReplicas | native edge `:8184` (HAProxy in production) | 3 ASP.NET apps + 3 managed SSR processes | MongoDB replica set (`:27018`), Redis (`:6388`), Runwick PostgreSQL (`:5444`) | public, auth |
| TechLandierDistributed | native edge `:8185` (HAProxy in production) | 3 MainApps + 3 SSR + Worker + Realtime | PgDog `:5443` -> PostgreSQL primary `:5442` + 2 replicas, critical Redis `:6389`, cache Redis `:6390` | public, auth |

KitchenSink has no public read-only pages: every CRM/showcase route requires the demo login, so only the authenticated workload is reported.

## Edge proxy: what was wrong and what was chosen

HAProxy itself is not slow; it remains the production choice in the sample Compose files and now uses `http-reuse safe`, HTTP keep-alive and 2 s health checks with fall 3 / rise 2. The local benchmark was paying Docker Desktop's Windows-to-WSL published-port hairpin, and the old config opened a backend connection per request.

A same-app comparison at 100 VUs, 30 s, public routes:

| Edge path | req/s | p50 | p95 | p99 |
|---|---:|---:|---:|---:|
| Direct to app (no proxy) | 158.3 | 7.5 ms | 71.0 ms | 221.1 ms |
| HAProxy container, Docker Desktop published port, keep-alive/reuse | 110.4 | 199.0 ms | 833.5 ms | 1,382.3 ms |
| Caddy native | 167.7 | 13.5 ms | 44.5 ms | 66.0 ms |
| nginx native | 166.9 | 12.2 ms | 42.1 ms | 61.8 ms |

Native nginx is used for the local benchmark because it had the lowest tail and is already installed. Caddy native is a close second and is the simplest drop-in if the sample wants to replace HAProxy; Traefik would add Docker-label discovery and more moving parts than these three fixed upstreams need. On a Linux host, HAProxy does not pay the Windows VM hop and remains the production default.

## Executive summary

| Sample | Workload | 10 VUs | 50 VUs | 100 VUs | 200 VUs | 500 VUs | 500-VU p95 | 500-VU failures | 500-VU app CPU avg/peak cores | 500-VU peak RSS |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Inkwell | public | 20 | 99 | 198 | 388 | 849 | 225 | 0.00% | 2.54 / 4.10 cores | 319 MB |
| Inkwell | auth | 20 | 99 | 193 | 382 | 741 | 411 | 0.00% | 2.96 / 4.11 cores | 367 MB |
| TechLandier | public | 20 | 98 | 193 | 363 | 714 | 566 | 0.00% | 1.46 / 2.46 cores | 361 MB |
| TechLandier | auth | 19 | 96 | 186 | 351 | 452 | 1,276 | 0.00% | 1.68 / 2.24 cores | 392 MB |
| CarParker | public | 19 | 96 | 189 | 306 | 329 | 1,893 | 0.00% | 1.74 / 2.38 cores | 297 MB |
| CarParker | auth | 19 | 90 | 155 | 175 | 221 | 2,633 | 0.00% | 2.05 / 2.49 cores | 320 MB |
| KitchenSink | auth | 20 | 99 | 197 | 391 | 929 | 100 | 0.00% | 1.88 / 3.02 cores | 145 MB |
| CarParkerReplicas | public | 19 | 95 | 188 | 309 | 290 | 3,043 | 0.02% | 1.85 / 2.66 cores | 876 MB |
| CarParkerReplicas | auth | 19 | 94 | 167 | 213 | 228 | 2,669 | 0.10% | 2.38 / 3.32 cores | 915 MB |
| TechLandierDistributed | public | 19 | 95 | 189 | 339 | 376 | 1,838 | 0.00% | 1.35 / 2.01 cores | 1,112 MB |
| TechLandierDistributed | auth | 19 | 95 | 185 | 289 | 337 | 1,978 | 0.00% | 1.59 / 2.04 cores | 1,093 MB |

The SQLite samples still scale the furthest: KitchenSink reaches 929 req/s and Inkwell 849 public / 741 auth req/s at 500 VUs. The external-database samples now reach 221-714 req/s at 500 VUs with **at most 0.1% HTTP failures** after the pool and async-driver fixes. The replica samples no longer shed requests at 500 VUs; their remaining tail (p95 1.8-3.0 s) is app/Redis/database queueing, not a proxy 503 cliff.

How to read the per-sample tables: `req/s` is the average over the 60 s steady hold; `p50`-`p99` and `max` are computed from every request in that window; `app CPU` is the application process group only; `CPU peak` is the largest 500 ms sample across app + SSR + auxiliaries; `RSS base` is the last sample before the steady window, `normal` is the median and `peak` the maximum; `total peak` adds SSR and auxiliaries. `realtime req/s` is min/median/max of the per-second series; `realtime p99 max` is the worst single-second p99. Replica tables sum three app processes.

Raw evidence for every stage is under `benchmarks/vu-matrix/results/<sample>/<workload>/<vus>vu/`: `stage.json` (combined), `k6.json` (k6 summary), `k6-raw.json.gz` (every request point), `process.json` (500 ms samples), `series.csv` (per-second realtime) and `db.json` (database/cache deltas).

## Inkwell

*React / SQLite / one app*

![Inkwell VU matrix](../benchmarks/vu-matrix/charts/inkwell-matrix.png)

### Inkwell — public

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 20 | 3.5 | 2.7 | 6.1 | 9.2 | 15.4 | 31.2 | 0.00% | 200:1,184 | 0.07 | 0.21 | 2.7 | 170 | 171 | 177 | 93 | 264 | 270 | 62 | 0.03 | 15 / 20 / 20 | 31.2 |
| 50 | 99 | 2.9 | 2.5 | 4.9 | 6.1 | 9.7 | 17.3 | 0.00% | 200:5,955 | 0.27 | 0.66 | 8.2 | 173 | 174 | 175 | 94 | 268 | 269 | 59 | 0.11 | 96 / 100 / 100 | 17.1 |
| 100 | 198 | 3.6 | 2.8 | 6.5 | 8.3 | 14.0 | 85.5 | 0.00% | 200:11,895 | 0.58 | 1.14 | 14.2 | 176 | 177 | 180 | 94 | 271 | 274 | 63 | 0.26 | 180 / 199 / 200 | 85.5 |
| 200 | 388 | 14.1 | 7.6 | 37.2 | 46.9 | 73.9 | 176.3 | 0.00% | 200:23,258 | 1.17 | 1.89 | 23.6 | 184 | 192 | 201 | 94 | 286 | 296 | 84 | 0.43 | 340 / 394 / 400 | 156.2 |
| 500 | 849 | 84.5 | 62.9 | 173.7 | 225.5 | 425.0 | 924.5 | 0.00% | 200:50,962 | 2.54 | 4.10 | 51.3 | 207 | 216 | 224 | 94 | 310 | 319 | 107 | 0.84 | 528 / 849 / 1,000 | 920.8 |

![Inkwell public realtime](../benchmarks/vu-matrix/charts/inkwell-public-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

### Inkwell — auth

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 20 | 3.4 | 2.8 | 6.5 | 9.0 | 14.2 | 28.7 | 0.00% | 200:1,188 | 0.10 | 0.39 | 4.9 | 246 | 238 | 246 | 97 | 335 | 343 | 118 | 0.04 | 17 / 20 / 20 | 28.7 |
| 50 | 99 | 4.5 | 3.1 | 8.7 | 11.4 | 23.1 | 224.8 | 0.00% | 200:5,923 | 0.41 | 0.76 | 9.4 | 238 | 238 | 241 | 97 | 335 | 338 | 113 | 0.12 | 86 / 99 / 100 | 224.8 |
| 100 | 193 | 4.3 | 3.4 | 8.9 | 11.2 | 16.1 | 31.1 | 0.00% | 200:11,609 | 0.85 | 1.41 | 17.6 | 238 | 239 | 241 | 97 | 336 | 338 | 111 | 0.22 | 0 / 198 / 200 | 24.9 |
| 200 | 382 | 22.2 | 9.7 | 41.7 | 63.3 | 192.7 | 839.1 | 0.00% | 200:22,893 | 1.63 | 2.35 | 29.4 | 251 | 253 | 257 | 97 | 350 | 355 | 128 | 0.44 | 200 / 394 / 400 | 828.0 |
| 500 | 741 | 170.3 | 145.6 | 328.8 | 411.3 | 606.1 | 948.4 | 0.00% | 200:44,435 | 2.96 | 4.11 | 51.4 | 258 | 265 | 270 | 97 | 362 | 367 | 141 | 0.73 | 426 / 750 / 897 | 898.0 |

![Inkwell auth realtime](../benchmarks/vu-matrix/charts/inkwell-auth-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

## TechLandier

*Vue / PostgreSQL / one app*

![TechLandier VU matrix](../benchmarks/vu-matrix/charts/techlandier-matrix.png)

### TechLandier — public

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 20 | 7.7 | 5.6 | 15.9 | 19.5 | 29.1 | 49.0 | 0.00% | 200:1,175 | 0.09 | 0.38 | 4.7 | 184 | 184 | 189 | 91 | 275 | 281 | 63 | 0.07 | 15 / 20 / 20 | 49.0 |
| 50 | 98 | 8.4 | 5.5 | 18.5 | 24.1 | 38.6 | 100.3 | 0.00% | 200:5,883 | 0.29 | 0.70 | 8.7 | 190 | 191 | 197 | 92 | 283 | 289 | 69 | 0.17 | 88 / 99 / 100 | 89.1 |
| 100 | 193 | 15.7 | 9.7 | 32.4 | 44.6 | 106.0 | 238.3 | 0.00% | 200:11,554 | 0.53 | 1.35 | 16.9 | 193 | 198 | 206 | 92 | 290 | 298 | 78 | 0.30 | 153 / 198 / 200 | 235.5 |
| 200 | 363 | 42.0 | 23.3 | 102.5 | 141.4 | 270.1 | 744.0 | 0.00% | 200:21,768 | 0.85 | 1.55 | 19.4 | 203 | 214 | 223 | 92 | 307 | 315 | 94 | 0.52 | 266 / 366 / 400 | 598.3 |
| 500 | 714 | 185.2 | 122.8 | 429.8 | 565.7 | 861.0 | 1,312.9 | 0.00% | 200:42,844 | 1.46 | 2.46 | 30.7 | 227 | 254 | 268 | 92 | 346 | 361 | 139 | 0.95 | 264 / 752 / 920 | 1,231.7 |

![TechLandier public realtime](../benchmarks/vu-matrix/charts/techlandier-public-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

### TechLandier — auth

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 19 | 10.4 | 8.4 | 18.1 | 26.4 | 45.9 | 79.9 | 0.00% | 200:1,167 | 0.11 | 0.38 | 4.8 | 274 | 272 | 278 | 96 | 369 | 374 | 141 | 0.04 | 13 / 20 / 20 | 79.9 |
| 50 | 96 | 18.7 | 11.0 | 39.4 | 56.9 | 138.1 | 321.9 | 0.00% | 200:5,755 | 0.44 | 0.95 | 11.9 | 272 | 269 | 274 | 96 | 365 | 371 | 138 | 0.14 | 77 / 98 / 100 | 321.9 |
| 100 | 186 | 32.3 | 19.1 | 73.0 | 103.4 | 184.6 | 514.5 | 0.00% | 200:11,189 | 0.82 | 1.22 | 15.2 | 272 | 270 | 275 | 96 | 365 | 370 | 138 | 0.24 | 139 / 190 / 200 | 463.0 |
| 200 | 351 | 65.6 | 38.6 | 139.1 | 217.3 | 493.8 | 936.2 | 0.00% | 200:21,042 | 1.38 | 2.11 | 26.4 | 273 | 273 | 277 | 94 | 367 | 371 | 140 | 0.37 | 205 / 359 / 400 | 771.0 |
| 500 | 452 | 604.9 | 524.1 | 1,053.7 | 1,275.5 | 1,723.8 | 2,389.1 | 0.00% | 200:27,106 | 1.68 | 2.24 | 28.0 | 277 | 297 | 298 | 94 | 391 | 392 | 161 | 0.42 | 235 / 465 / 594 | 2,281.6 |

![TechLandier auth realtime](../benchmarks/vu-matrix/charts/techlandier-auth-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

## CarParker

*Svelte / MongoDB / one app*

![CarParker VU matrix](../benchmarks/vu-matrix/charts/carparker-matrix.png)

### CarParker — public

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 19 | 14.5 | 9.2 | 22.2 | 29.2 | 74.0 | 454.0 | 0.00% | 200:1,159 | 0.11 | 0.39 | 4.9 | 152 | 155 | 160 | 78 | 232 | 238 | 55 | 0.06 | 12 / 20 / 20 | 454.0 |
| 50 | 96 | 15.9 | 11.5 | 31.5 | 43.6 | 78.3 | 317.8 | 0.00% | 200:5,785 | 0.49 | 0.73 | 9.1 | 159 | 161 | 164 | 78 | 240 | 243 | 57 | 0.16 | 80 / 99 / 100 | 317.8 |
| 100 | 189 | 25.8 | 18.0 | 54.6 | 71.5 | 117.0 | 241.6 | 0.00% | 200:11,329 | 0.94 | 1.61 | 20.1 | 161 | 169 | 176 | 78 | 247 | 254 | 68 | 0.28 | 162 / 192 / 200 | 240.8 |
| 200 | 306 | 145.2 | 105.4 | 310.8 | 385.1 | 650.6 | 1,243.0 | 0.00% | 200:18,387 | 1.54 | 2.15 | 26.9 | 177 | 183 | 192 | 79 | 261 | 270 | 83 | 0.42 | 96 / 311 / 400 | 1,214.0 |
| 500 | 329 | 1,003.4 | 887.8 | 1,563.7 | 1,893.2 | 3,305.2 | 5,295.6 | 0.00% | 200:19,720 | 1.74 | 2.38 | 29.8 | 192 | 211 | 219 | 78 | 289 | 297 | 109 | 0.44 | 0 / 354 / 592 | 4,564.8 |

![CarParker public realtime](../benchmarks/vu-matrix/charts/carparker-public-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

### CarParker — auth

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 19 | 20.8 | 15.1 | 37.7 | 60.5 | 176.5 | 348.5 | 0.00% | 200:1,147 | 0.18 | 0.46 | 5.8 | 220 | 220 | 227 | 82 | 302 | 309 | 108 | 0.03 | 11 / 20 / 20 | 348.5 |
| 50 | 90 | 48.5 | 24.8 | 97.9 | 174.1 | 483.3 | 814.0 | 0.00% | 200:5,414 | 0.88 | 1.35 | 16.8 | 222 | 220 | 222 | 82 | 302 | 304 | 103 | 0.13 | 25 / 96 / 100 | 814.0 |
| 100 | 155 | 138.7 | 87.6 | 335.5 | 451.0 | 615.4 | 1,037.2 | 0.00% | 200:9,298 | 1.52 | 2.19 | 27.4 | 223 | 222 | 226 | 82 | 303 | 308 | 108 | 0.20 | 91 / 156 / 198 | 1,010.9 |
| 200 | 175 | 634.9 | 516.5 | 1,196.0 | 1,434.0 | 1,926.9 | 2,369.1 | 0.00% | 200:10,510 | 1.69 | 2.95 | 36.9 | 222 | 223 | 227 | 82 | 305 | 309 | 108 | 0.22 | 0 / 188 / 291 | 2,368.1 |
| 500 | 221 | 1,747.4 | 1,649.2 | 2,456.6 | 2,632.7 | 3,181.0 | 4,000.8 | 0.00% | 200:13,267 | 2.05 | 2.49 | 31.1 | 224 | 233 | 238 | 82 | 315 | 320 | 119 | 0.25 | 0 / 222 / 456 | 3,651.7 |

![CarParker auth realtime](../benchmarks/vu-matrix/charts/carparker-auth-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

## KitchenSink

*Vue / SQLite / one app*

![KitchenSink VU matrix](../benchmarks/vu-matrix/charts/kitchensink-matrix.png)

### KitchenSink — auth

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 20 | 2.8 | 2.2 | 4.6 | 6.2 | 11.9 | 26.7 | 0.00% | 200:1,192 | 0.05 | 0.25 | 3.1 | 127 | 124 | 128 | 0 | 124 | 128 | 40 | 0.03 | 17 / 20 / 20 | 26.7 |
| 50 | 99 | 2.5 | 1.9 | 4.2 | 6.0 | 12.7 | 32.6 | 0.00% | 200:5,962 | 0.22 | 0.66 | 8.3 | 126 | 126 | 128 | 0 | 126 | 128 | 41 | 0.10 | 91 / 100 / 100 | 32.6 |
| 100 | 197 | 5.8 | 2.9 | 12.8 | 19.2 | 36.6 | 56.5 | 0.00% | 200:11,817 | 0.53 | 1.25 | 15.6 | 128 | 130 | 131 | 0 | 130 | 131 | 43 | 0.20 | 171 / 200 / 200 | 55.9 |
| 200 | 391 | 9.1 | 5.4 | 23.4 | 29.9 | 43.0 | 71.6 | 0.00% | 200:23,476 | 0.90 | 1.60 | 20.0 | 134 | 135 | 136 | 0 | 135 | 136 | 47 | 0.34 | 328 / 399 / 400 | 69.5 |
| 500 | 929 | 34.2 | 25.0 | 76.7 | 100.5 | 158.0 | 312.8 | 0.00% | 200:55,763 | 1.88 | 3.02 | 37.7 | 139 | 140 | 145 | 0 | 140 | 145 | 56 | 0.60 | 674 / 956 / 1,000 | 221.4 |

![KitchenSink auth realtime](../benchmarks/vu-matrix/charts/kitchensink-auth-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

## CarParkerReplicas

*Svelte / MongoDB / 3 replicas + native edge*

![CarParkerReplicas VU matrix](../benchmarks/vu-matrix/charts/carparkerreplicas-matrix.png)

CPU and RSS in this section are summed across the three app processes (and, for total peak, the three SSR processes plus auxiliaries). Divide the app figures by three for a per-instance view.

### CarParkerReplicas — public

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 19 | 18.1 | 13.9 | 36.0 | 43.4 | 60.3 | 96.4 | 0.00% | 200:1,151 | 0.18 | 0.49 | 6.1 | 490 | 488 | 505 | 205 | 692 | 710 | 171 | 0.06 | 11 / 20 / 20 | 96.4 |
| 50 | 95 | 24.3 | 18.9 | 47.0 | 58.0 | 83.7 | 120.8 | 0.00% | 200:5,680 | 0.55 | 1.22 | 15.2 | 492 | 495 | 506 | 208 | 703 | 714 | 167 | 0.14 | 68 / 99 / 100 | 112.8 |
| 100 | 188 | 28.8 | 21.8 | 53.6 | 68.6 | 131.3 | 293.2 | 0.00% | 200:11,283 | 1.23 | 2.30 | 28.8 | 494 | 497 | 521 | 208 | 706 | 729 | 181 | 0.28 | 148 / 190 / 200 | 226.9 |
| 200 | 309 | 140.6 | 115.9 | 265.3 | 346.8 | 547.5 | 957.5 | 0.00% | 200:18,549 | 1.82 | 2.36 | 29.4 | 508 | 528 | 543 | 209 | 737 | 752 | 200 | 0.45 | 194 / 315 / 367 | 788.6 |
| 500 | 290 | 1,202.1 | 802.7 | 2,363.0 | 3,043.0 | 7,037.2 | 11,224.1 | 0.02% | 200:17,377, 500:3 | 1.85 | 2.66 | 33.2 | 564 | 610 | 634 | 242 | 851 | 876 | 282 | 0.43 | 119 / 292 / 401 | 11,110.6 |

![CarParkerReplicas public realtime](../benchmarks/vu-matrix/charts/carparkerreplicas-public-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

### CarParkerReplicas — auth

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 19 | 25.9 | 23.3 | 47.5 | 55.0 | 67.7 | 100.0 | 0.00% | 200:1,138 | 0.27 | 0.92 | 11.4 | 628 | 619 | 632 | 242 | 860 | 874 | 261 | 0.04 | 10 / 20 / 20 | 100.0 |
| 50 | 94 | 31.5 | 28.3 | 57.0 | 67.4 | 90.3 | 175.3 | 0.00% | 200:5,622 | 1.02 | 1.53 | 19.1 | 631 | 572 | 631 | 242 | 813 | 873 | 256 | 0.14 | 84 / 94 / 100 | 175.3 |
| 100 | 167 | 95.6 | 75.2 | 188.3 | 240.5 | 401.1 | 684.5 | 0.00% | 200:10,021 | 1.82 | 2.44 | 30.5 | 575 | 573 | 584 | 241 | 814 | 825 | 209 | 0.22 | 118 / 166 / 196 | 607.3 |
| 200 | 213 | 428.8 | 390.0 | 735.8 | 853.5 | 1,133.5 | 1,631.2 | 0.00% | 200:12,773 | 2.24 | 3.01 | 37.6 | 587 | 595 | 613 | 241 | 836 | 854 | 236 | 0.24 | 115 / 219 / 272 | 1,540.5 |
| 500 | 228 | 1,660.4 | 1,655.3 | 2,441.2 | 2,669.1 | 3,232.0 | 3,926.7 | 0.10% | 200:13,679, 500:14 | 2.38 | 3.32 | 41.5 | 610 | 650 | 675 | 242 | 891 | 915 | 298 | 0.29 | 49 / 216 / 499 | 3,895.6 |

![CarParkerReplicas auth realtime](../benchmarks/vu-matrix/charts/carparkerreplicas-auth-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

## TechLandierDistributed

*Vue / PgDog + 3 replicas + SSR pool + native edge*

![TechLandierDistributed VU matrix](../benchmarks/vu-matrix/charts/techlandierdistributed-matrix.png)

CPU and RSS in this section are summed across the three app processes (and, for total peak, the three SSR processes plus auxiliaries). Divide the app figures by three for a per-instance view.

### TechLandierDistributed — public

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 19 | 17.9 | 9.5 | 16.4 | 24.2 | 78.9 | 2,138.3 | 0.00% | 200:1,150 | 0.16 | 1.10 | 13.7 | 533 | 534 | 552 | 225 | 963 | 980 | 192 | 0.04 | 16 / 20 / 20 | 2,138.3 |
| 50 | 95 | 25.7 | 14.3 | 36.2 | 45.4 | 66.9 | 2,139.9 | 0.00% | 200:5,684 | 0.43 | 0.92 | 11.5 | 559 | 560 | 579 | 224 | 992 | 1,008 | 214 | 0.16 | 80 / 97 / 100 | 2,139.9 |
| 100 | 189 | 26.5 | 16.1 | 37.2 | 48.8 | 125.0 | 2,438.8 | 0.00% | 200:11,333 | 0.81 | 1.90 | 23.8 | 562 | 572 | 592 | 225 | 1,002 | 1,020 | 226 | 0.31 | 74 / 192 / 200 | 2,405.4 |
| 200 | 339 | 88.5 | 69.6 | 158.3 | 194.9 | 293.5 | 2,537.1 | 0.00% | 200:20,323 | 1.22 | 2.68 | 33.5 | 572 | 598 | 607 | 225 | 1,028 | 1,037 | 239 | 0.52 | 285 / 340 / 383 | 2,516.8 |
| 500 | 376 | 810.2 | 681.6 | 1,602.4 | 1,837.7 | 2,187.8 | 4,294.4 | 0.00% | 200:22,574 | 1.35 | 2.01 | 25.1 | 620 | 663 | 678 | 225 | 1,094 | 1,112 | 307 | 0.62 | 102 / 380 / 482 | 4,079.4 |

![TechLandierDistributed public realtime](../benchmarks/vu-matrix/charts/techlandierdistributed-public-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

### TechLandierDistributed — auth

| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|
| 10 | 19 | 19.1 | 14.6 | 32.6 | 40.8 | 50.3 | 2,073.1 | 0.00% | 200:1,147 | 0.16 | 0.49 | 6.1 | 670 | 670 | 682 | 226 | 1,104 | 1,113 | 289 | 0.04 | 14 / 20 / 20 | 2,073.1 |
| 50 | 95 | 27.2 | 19.6 | 41.3 | 49.7 | 67.8 | 2,108.2 | 0.00% | 200:5,684 | 0.55 | 0.96 | 12.0 | 680 | 652 | 680 | 225 | 1,084 | 1,111 | 285 | 0.13 | 80 / 97 / 100 | 2,108.2 |
| 100 | 185 | 39.8 | 31.1 | 70.4 | 85.9 | 124.4 | 2,349.4 | 0.00% | 200:11,088 | 1.14 | 1.54 | 19.2 | 650 | 656 | 660 | 225 | 1,087 | 1,092 | 266 | 0.23 | 147 / 185 / 197 | 2,243.3 |
| 200 | 289 | 188.2 | 147.0 | 306.2 | 380.0 | 850.7 | 4,653.5 | 0.00% | 200:17,366 | 1.42 | 2.00 | 24.9 | 659 | 669 | 686 | 165 | 1,036 | 1,053 | 296 | 0.32 | 177 / 293 / 351 | 2,801.3 |
| 500 | 337 | 971.8 | 833.5 | 1,700.5 | 1,977.9 | 3,053.1 | 4,304.1 | 0.00% | 200:20,222 | 1.59 | 2.04 | 25.5 | 688 | 712 | 721 | 165 | 1,081 | 1,093 | 326 | 0.35 | 290 / 338 / 428 | 3,702.1 |

![TechLandierDistributed auth realtime](../benchmarks/vu-matrix/charts/techlandierdistributed-auth-500vu-realtime.png)

Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median ("normal") and max ("peak"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.

## Cross-sample comparison

![public comparison](../benchmarks/vu-matrix/charts/comparison-public.png)

![auth comparison](../benchmarks/vu-matrix/charts/comparison-auth.png)

## Database / cache detail

| Sample | Workload | 500-VU DB / cache | DB work per request |
|---|---|---|---|
| Inkwell | public | — | — |
| Inkwell | auth | — | — |
| TechLandier | public | PG 1,943 xact/s, 104 conn at end (max_connections 200) | postgres: xactCommit=3.401, tuplesFetched=9.56, tuplesReturned=79.019 |
| TechLandier | auth | PG 2,152 xact/s, 104 conn at end (max_connections 200) | postgres: xactCommit=5.955, tuplesFetched=22.691, tuplesReturned=2950.966 |
| CarParker | public | Mongo 388 q/s, 163 conn at end, cache 100.0% | mongo: operations=1.491 |
| CarParker | auth | Mongo 867 q/s, 188 conn at end, cache 100.0% | mongo: operations=5.522 |
| KitchenSink | auth | — | — |
| CarParkerReplicas | public | Mongo 357 q/s, 209 conn at end, cache 100.0%; Redis 211 cmd/s | mongo: operations=1.557; redis: commands=0.908 |
| CarParkerReplicas | auth | Mongo 907 q/s, 563 conn at end, cache 100.0%; Redis 280 cmd/s | mongo: operations=5.641; redis: commands=1.534 |
| TechLandierDistributed | public | PG 113 xact/s, 32 conn at end (max_connections 200); Redis 1 cmd/s; cache 805 cmd/s | postgres: xactCommit=0.375, tuplesFetched=0.764, tuplesReturned=6.136; redis: commands=0.003; cacheRedis: commands=2.676 |
| TechLandierDistributed | auth | PG 678 xact/s, 93 conn at end (max_connections 200); Redis 1 cmd/s; cache 661 cmd/s | postgres: xactCommit=2.514, tuplesFetched=23.48, tuplesReturned=2939.08; redis: commands=0.003; cacheRedis: commands=2.45 |

Connection counts are sampled immediately after the stage, so they show residual pool size rather than the peak. The TechLandier 500-VU log contains hundreds of `53300: sorry, too many clients already` errors during the stage even though the after-stage count is low.

## Findings

- **KitchenSink is the throughput leader.** 929 req/s at 500 authenticated VUs, p95 100 ms, 1.88 app cores, 140 MB normal RSS / 145 MB peak. It has no SSR process and its pages are small.
- **Inkwell scales linearly to 500 VUs.** 849 public req/s and 741 authenticated req/s at 500 VUs, p95 225-411 ms, 2.5-3.0 app cores, 216-265 MB normal RSS. The app's cache-stale refresh path still logs `ObjectDisposedException` warnings under load; requests return 200.
- **TechLandier now passes 500 VUs.** Public reaches 714 req/s and auth 452 req/s with 0% failures, p95 566 ms / 1,276 ms. The old 500-VU cliff was 954 `53300: too many clients` errors against PostgreSQL `max_connections=100`; the app now uses `DATABASE_POOL_SIZE` (100 here) and the dev PostgreSQL container runs `max_connections=200`.
- **CarParker’s p95 improved after the async Mongo fix.** Public reaches 329 req/s and auth 221 req/s at 500 VUs with 0% failures, p95 1.9 s / 2.6 s. The synchronous `Distinct` calls were blocking thread-pool workers while waiting for a pooled connection; converting them to `DistinctAsync` and raising the driver pool from 100 to 300 removed the 98% failure cliff. The remaining tail is the auth-page query fan-out and the 4-core host.
- **CarParkerReplicas now has no 503 cliff.** Public reaches 290 req/s and auth 228 req/s at 500 VUs with at most 0.1% failures, p95 3.0 s / 2.7 s. The replica pages still queue behind MongoDB/Redis work at 500 VUs, but the native edge removed the connection-port exhaustion and the old 49% `503` failure rate.
- **TechLandierDistributed no longer records proxy 503s.** Public reaches 376 req/s and auth 337 req/s at 500 VUs with 0% failures, p95 1.84 s / 1.98 s. PgDog reports zero waiting clients at the sampled points; the app-side Npgsql pending queue was the real limit, so the per-MainApp pool was raised to 50 primary / 25 replica and PgDog to 80 server connections per node. App CPU stays around 1.3-1.6 cores at 500 VUs.
- **Per-instance replica figures.** The replica tables sum three app processes. Divide app RSS and CPU by three for a single instance; the SSR group likewise sums three Bun/Node processes. Total peak also includes the Worker and Realtime processes for TechLandierDistributed.

## Method and caveats

- Each sample was published Release with the production frontend and SSR bundle, then run with `ASPNETCORE_ENVIRONMENT=Production`, jobs/cron off, `DOTNET_gcServer=0`, SSR cache 3600 s and stale 60 s. Single apps ran on the host against their dev database containers; replica samples ran as three host instances behind **native nginx** with MongoDB/Redis/PostgreSQL/PgDog in Docker. The native edge avoids Docker Desktop's Windows-to-WSL published-port hairpin; the production Compose files keep HAProxy, with `http-reuse safe`, keep-alive and tuned health checks.
- k6 used a 0.5 s think time. Without it, 10 VUs already produce ~600 req/s and 500 VUs would be a pure saturation stampede rather than a user-load ladder.
- Load aggregates come from every `http_req_duration` point in k6's gzipped JSON stream, restricted to the steady hold window. k6's InfluxDB output was tried first and silently dropped roughly half the request points at high rates, so the harness no longer uses it.
- Process metrics are sampled every 500 ms from Win32_Process (working set, private bytes, CPU time, threads, handles). CPU is reported as cores used (one core = 100%) and as percent of the 8 logical processors. Peak CPU is the largest 500 ms group sample. A single `max` latency at low VUs can be one outlier (for example a cold SSR render or a periodic health check).
- Database counters are snapshots of `pg_stat_database` / `pg_stat_activity`, MongoDB `serverStatus().opcounters` / WiredTiger cache, and Redis INFO before and after the stage. Rates are stage averages and per-request values are normalised against the steady request count.
- Realtime CSV files are under `results/<sample>/<workload>/<vus>vu/series.csv`; each row is one second of requests, latency, CPU and memory. `steady=1` marks the 60 s hold window.
- Run one sample at a time. The single-app samples share port 5199 and their managed SSR ports; the replica stacks share the edge ports. The harness stops the previous stack before starting the next. Native nginx is used for local benchmark edges because a HAProxy container published through Docker Desktop measured 110 req/s / p95 833 ms versus 167 req/s / p95 42 ms for native nginx on the same app at 100 VUs; direct was 158 req/s / p95 71 ms.
- The host is a 4-core laptop with Docker Desktop sharing the same 8 logical CPUs. Absolute numbers are host-specific; the shape of each curve and the relative comparison across samples are the useful part.

## Reproduce

```powershell
pwsh benchmarks/vu-matrix/publish-all.ps1
pwsh benchmarks/vu-matrix/run.ps1 -Sample inkwell -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample techlandier -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample carparker -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample kitchensink -Workloads auth
pwsh benchmarks/vu-matrix/run.ps1 -Sample carparkerreplicas -Workloads both
pwsh benchmarks/vu-matrix/run.ps1 -Sample techlandierdistributed -Workloads both
python benchmarks/vu-matrix/summarize.py
```

Dependencies: .NET 10 SDK, Bun 1.3+, k6 1.3.0, Python 3.11+ with matplotlib, Docker Desktop. The six sample databases must be seeded once (`--seed-demo`); the harness does not reseed.
