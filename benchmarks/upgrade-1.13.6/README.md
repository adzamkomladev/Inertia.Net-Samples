# Inertia.Net 1.13.6 and Runwick 0.3.0

The comparison starts at `ce92ed1` with Inertia.Net 1.13.2 and Runwick 0.1.4
(0.1.5 for CarParkerReplicas). KitchenSink uses no queue. The upgraded samples
also change project file discovery, Vite manifest publishing, CSP nonce allocation,
Inkwell context pooling and the KitchenSink contacts query. These measurements
cover the combined changes. They cannot isolate a package's contribution.

## Findings

Across 264,865 measured requests, eight of 13 scenarios had higher throughput.
Every matched pair returned the same component and mean payload size to the nearest byte.

- Inkwell had the clearest gains. Page two went from 887 to 1,055 requests/s and
  p95 fell from 13.85 to 11.53 ms. The first feed page gained 9.3%.
- CarParker's home page gained 6.3%, but `/lots` lost 12.0%. On CarParkerReplicas
  the home page's p99 rose from 8.49 to 22.50 ms even as p95 improved slightly.
  These are the first two scenarios to repeat under sustained load.
- KitchenSink's dashboard gained 7.3%. Its contacts query fetched DTOs directly,
  but throughput fell 1.2%. Both storefronts stayed within 4% of baseline.
- Memory showed no consistent reduction. The largest absolute change in sampled
  peak working set was 3.54 MiB on KitchenSink login.

Five of six clean publishes were faster. CarParkerReplicas took 11.08 s versus
9.33 s before. TechLandierDistributed had the largest swing, from 32.17 s to
16.92 s. A single build per version cannot establish a repeatable speedup.

All 715 server tests passed across the six samples. TechLandier logged an Npgsql
exception during test cleanup. Its cache invalidation fixture passed again in isolation
with a longer command timeout. The distributed Worker, Realtime and Dashboard also
built in Release with no warnings or errors.

## Page measurements

Each cell reads **before → after**. [Raw measurements](measurements.json) include
the component name, sample count, elapsed seconds, mean response size in bytes,
latency in milliseconds and working set in MiB.

| Sample | Page | Requests/s | Change | Mean ms | p50 ms | p95 ms | p99 ms | Peak MiB |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| CarParker | / | 4220 → 4487 | +6.3% | 1.88 → 1.76 | 1.81 → 1.69 | 2.45 → 2.31 | 3.04 → 2.97 | 138.1 → 137.1 |
| CarParker | /lots | 5274 → 4641 | -12.0% | 1.50 → 1.71 | 1.44 → 1.66 | 1.93 → 2.24 | 2.27 → 2.88 | 143.0 → 142.3 |
| CarParkerReplicas | / | 1822 → 1707 | -6.3% | 4.35 → 4.65 | 4.10 → 3.99 | 6.48 → 6.30 | 8.49 → 22.50 | 136.7 → 135.3 |
| CarParkerReplicas | /lots | 1888 → 2010 | +6.5% | 4.20 → 3.94 | 3.94 → 3.75 | 6.24 → 5.60 | 8.48 → 7.21 | 139.9 → 141.5 |
| Inkwell | /posts | 1016 → 1111 | +9.3% | 7.84 → 7.17 | 7.13 → 7.03 | 12.83 → 11.62 | 17.47 → 15.41 | 167.5 → 167.6 |
| Inkwell | /posts?page=2 | 887 → 1055 | +18.9% | 8.97 → 7.54 | 7.99 → 7.26 | 13.85 → 11.53 | 17.54 → 14.15 | 171.7 → 172.9 |
| KitchenSink | /login | 4789 → 4936 | +3.1% | 1.65 → 1.60 | 1.61 → 1.58 | 2.09 → 2.01 | 2.61 → 2.39 | 111.7 → 115.3 |
| KitchenSink | /dashboard | 1345 → 1443 | +7.3% | 5.91 → 5.51 | 5.05 → 4.73 | 9.92 → 9.02 | 13.18 → 12.38 | 126.4 → 129.2 |
| KitchenSink | /contacts | 1958 → 1934 | -1.2% | 4.06 → 4.10 | 3.38 → 3.36 | 6.97 → 7.67 | 9.09 → 10.05 | 129.6 → 133.0 |
| TechLandier | / | 1221 → 1247 | +2.1% | 6.50 → 6.36 | 6.21 → 6.07 | 9.41 → 9.24 | 11.99 → 11.59 | 158.3 → 158.6 |
| TechLandier | /products | 552 → 539 | -2.3% | 14.44 → 14.78 | 13.81 → 14.17 | 20.49 → 21.44 | 24.97 → 25.57 | 166.3 → 167.2 |
| TechLandierDistributed | / | 849 → 837 | -1.4% | 9.37 → 9.50 | 8.95 → 9.09 | 13.19 → 13.40 | 16.73 → 17.24 | 163.0 → 162.8 |
| TechLandierDistributed | /products | 579 → 602 | +4.0% | 13.75 → 13.23 | 13.15 → 12.66 | 19.28 → 18.72 | 23.52 → 22.70 | 172.8 → 171.6 |

## Build, startup and memory

| Web project | Rebuild + publish (s) | Ready (s) | Idle MiB |
|---|---:|---:|---:|
| CarParker | 12.5 → 10.0 | 3.8 → 2.6 | 118.9 → 117.0 |
| CarParkerReplicas | 9.3 → 11.1 | 3.9 → 3.3 | 117.9 → 117.9 |
| Inkwell | 9.4 → 9.1 | 17.6 → 17.6 | 130.8 → 131.1 |
| KitchenSink | 9.4 → 8.8 | 2.6 → 2.3 | 95.8 → 99.1 |
| TechLandier | 12.9 → 11.8 | 4.4 → 4.9 | 141.1 → 142.5 |
| TechLandierDistributed | 32.2 → 16.9 | 4.6 → 4.5 | 140.8 → 143.9 |

## How to read the results

- The client measures complete, uncompressed Inertia JSON responses over loopback HTTP.
  It checks the HTML page, CSP nonce when present, and matching JSON component before load.
  A non-200, empty body, wrong content type or request error during load fails the run.
- Each page gets eight concurrent clients, two seconds of warm-up and one five-second
  measurement. The timer includes finishing in-flight requests. Percentiles use nearest
  rank. The order of the two versions alternates by sample. The pages run sequentially
  in the same process, so later pages inherit warmed caches and heap allocations.
- Ready time runs from process launch through a successful `/health` request. Idle is
  the web process working set one second later. Peak and average sample the same process
  about every 100 ms from client launch through completion, including preflight and warm-up.
  They exclude the load client, database, Redis, workers and browser. Inkwell starts
  without object storage, so its startup includes the unavailable storage check.
- Build time is one wall-clock Release rebuild and framework-dependent publish of the web
  project after restore. Frontend bundling, dependency installation and the separate
  distributed roles are excluded. Each build used a fresh source directory with the
  tracked application files and matching prebuilt Vite output, without node_modules.
  Package caches and the compiler server were shared. The final builds and page runs
  ran separately after the server tests finished.
- These are short local samples. They do not measure browser paint, SSR, background
  job throughput, production capacity or a multi-replica deployment. Use longer repeated
  runs on an idle machine before making capacity decisions.

## Reproduction

Use Windows, .NET SDK 10.0.405, Node 26.13.1 and PowerShell 7. Build the Vite clients
with the committed Bun lockfiles. From each web project directory, use a fresh output
directory outside the source tree for each version.

```powershell
dotnet restore
Measure-Command {
    dotnet publish --no-restore '-t:Rebuild;Publish' -c Release -o $out /p:UseAppHost=false
}
```

Copy the client build including the hidden `.vite/manifest.json` into the baseline
publish as the Dockerfiles do. The upgraded publish includes the manifest when present.
Launch the DLL from its publish directory. Use Production, `DOTNET_gcServer=0`,
`JOBS_ENABLED=false`, `CRON_ENABLED=false`, `Inertia__SsrPrewarm=false` and
`SSR_ENABLED=false`. Omit Node sidecars. Set `APP_BASE_URL` and `ASPNETCORE_URLS` to the
same loopback URL. Configure each sample's data paths and connections explicitly.

- Use the demo seeders on disposable databases. Both CarParker apps use MongoDB 8
  in single mode. CarParkerReplicas uses Redis 8 for shared state and separate
  [version-specific queue stores](../../samples/CarParkerReplicas/docs/DEPLOY.md#upgrading-the-runwick-queue).
- Both Inkwell processes use copies of the same SQLite snapshot with 16,000 posts.
  The 40,000-post seed timed out. SQLite's quick check passed before copying.
  KitchenSink uses a seeded SQLite database with 100 contacts, global rate limiting
  and daily reset disabled. Its dashboard and contacts use the demo login.
- The storefronts use PostgreSQL 18. Clone each seeded database for the upgrade and
  [preserve the old queue schema](../../samples/TechLandier/docs/DEPLOY.md#upgrading-the-runwick-queue).
  TechLandierDistributed runs MainApp with direct primary connections, startup migration
  enabled and a local Redis 8 instance for cache and shared state.

With the web app already running, pass its process ID and port to the sampler.
Run once per table row, adding `-KitchenLogin` only for the two authenticated KitchenSink pages.

```powershell
./benchmarks/page-load.ps1 -ProcessId $web.Id -Port 56886 -Page /lots
./benchmarks/page-load.ps1 -ProcessId $kitchen.Id -Port 5170 -Page /contacts -KitchenLogin
```
