# GC settings and request-path caching

Measured on the distributed sample (the service layer is shared with this one), a web process under 500 authenticated users, 25 s steady
window, 8-core shared host:

| Setting | GC pause | p50 | p95 | req/s |
|---|---:|---:|---:|---:|
| default | 24.4% | 118 ms | 401 ms | 659 |
| `DOTNET_GCgen0size=0x4000000` (64 MB) | 4.8% | 91 ms | 395 ms | 675 |
| + `DOTNET_gcConcurrent=0` | 4.9% | 83 ms | 294 ms | 694 |

The default gen0 budget is tiny on small hosts, so the runtime collects several times a second; each collection suspends every thread, which
is slow with hundreds of requests in flight. `docker-compose.yml` sets both variables. Memory grows by up to the gen0 budget; lower
`GCgen0size` on small hosts. One run each on a contended host: the pause share is the reliable number.

## Request-path caches that came with it

* **`PrincipalCache`** keeps the cookie validation's user lookup (about 1.2 queries per authenticated request) in process for 10 s. Writes that
  change a claim the cookie carries (verification, name, avatar, theme, role) invalidate it; in a multi-replica deployment other replicas see
  the change within 10 s, which is also how long a removed admin keeps the role on a replica that did not process the removal. Missing users
  are never cached, and a lookup that started before an invalidation cannot put its stale result back.
* **Order lists** (a customer's own, and the admin list) are the heaviest reads (per-row delivery, plan and installment subqueries). They are
  cached for 10 s plus 20 s stale, keyed by user or by filter and page, and dropped by every order change and every checkout. Admin text search
  stays live.
* **Admin catalogue** (product page, status counts, categories) is cached for 60 s plus 30 s stale under the `catalog` tag, which every product,
  category and stock change already drops. Text search stays live.
