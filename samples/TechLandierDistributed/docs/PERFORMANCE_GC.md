# GC settings for the roles

Profiling a MainApp replica under 500 authenticated users (dotnet-counters, 25 s steady window, 8-core shared host) showed the runtime
paused for garbage collection 24-34% of every second: about 4 gen0 and 1 gen1 collections per second on a heap of a few megabytes. A
collection suspends every thread, and with hundreds of requests in flight on a busy host each suspension is slow, so the process used under
a core of CPU while requests queued.

| Setting | GC pause | p50 | p95 | req/s (500 VUs, 45 s) |
|---|---:|---:|---:|---:|
| default | 24.4% | 118 ms | 401 ms | 659 |
| `DOTNET_GCgen0size=0x4000000` (64 MB) | 4.8% | 91 ms | 395 ms | 675 |
| + `DOTNET_gcConcurrent=0` | 4.9% | 83 ms | 294 ms | 694 |

`docker-compose.yml` sets both for every role. One run each on a contended host: the pause share is the reliable number, the latency
deltas are indicative. Memory per role grows by up to the gen0 budget; lower `GCgen0size` on small hosts. The other costs the CPU trace
named: lock contention in Npgsql's pool and in EF Core's command cache, DataProtection key derivation per cookie and antiforgery check, and the
per-request user lookup in `ValidatePrincipal`.

## Principal cache

`ValidatePrincipal` looked the signed-in user up on every authenticated request (about 1.2 queries per request). `PrincipalCache` keeps that
lookup in process for 10 seconds. Writes that change a claim the cookie carries (verification, name, avatar, theme, role) invalidate it on the
replica that handled them; every other replica sees the change within 10 s, which is also how long a removed admin keeps the role on a
replica that did not process the removal. Missing users are never cached, and a lookup that started before an invalidation cannot put its
stale result back. After the change the lookup is 0.003 queries per request.

Auth workload, 45 s per level, one run each (the same run order and host):

| VUs | order lists cached | + GC settings + principal cache |
|---:|---|---|
| 500 | 754 req/s, p95 436 ms | **856 req/s, p95 220 ms** |
| 1000 | 677 req/s, p95 3,123 ms | **1,377 req/s, p95 455 ms** |
| 2000 | 694 req/s, p95 6,260 ms | **1,426 req/s, p95 1,734 ms** |

Both changes landed together, so the split between them is not measured.
