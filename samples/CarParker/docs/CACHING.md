# Caching
## Page caches for MongoDB reads (`PageCache`)

Every MongoDB read costs a round trip and a LINQ translation, and a page that fans out ten of them multiplies that under load.
The hot read-mostly pages therefore cache the assembled prop with Inertia's `.Cache(key, fresh, stale, tags)`:

| Page | Key | Tag |
|---|---|---|
| `/admin` overview (same for every admin) | `admin:overview` | `page:admin` |
| `/account`, `account.lots` | `account:{user}` | `page:user:{user}` |
| `/account/bookings` | `bookings:{user}:{view}:{page}:{prop}` | `page:user:{user}` |
| `/` and `/lots` (no text search) | `lots:home`, `lots:index:{filters}:{page}` | `page:lots` |
| `/lots/{id}` (spot grid, card, calendar) | `lots:show:{id}:{part}` | `page:lots` |
| `/guard` console (5 s window) | `guard:{lot}:{part}` | `page:admin`, `page:lots` |
| `/admin/bookings` (no text search) | `admin:bookings:{status}:{page}:{part}` | `page:admin` |

Entries are fresh for 10 s and served stale for 20 s more while one request refreshes them. The writes that change them drop the tags:
`AnalyticsCache.LotActivityAsync`, `RefundsChangedAsync` and `RollupChangedAsync` (booking, payment, cancellation, check-in/out, lot
edits, refund decisions) drop `page:lots` and `page:admin`; the customer's own book/pay/cancel drops `page:user:{id}`. Counters the
overview reads from claims and incidents have no tag and rely on the 10 s window. A write that bypasses the services (direct database
edit, test seeding) is not seen until the entry expires; tests that write through `AppFactory.QueryAsync` clear the prop cache for that reason.

MongoDB itself needs a high file-descriptor limit: one descriptor per client connection. Compose sets `ulimits.nofile` on every mongod
service because a 1024 soft limit starves it at a few hundred connections, and the Mongo pool size per app process defaults to 50 for this single process
(`maxPoolSize` in `DATABASE_URL` wins; 500 was needed above ~1,000 concurrent users).
