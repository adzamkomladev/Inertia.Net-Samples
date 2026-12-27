# Inertia.Net samples

Six .NET 10 applications built with [Inertia.Net](https://github.com/adzamkomladev/Inertia.Net) and React, Vue or
Svelte frontends. Each sample is an independent solution with its own frontend, Dockerfile, Compose files and
`.env.example`; together they exercise the library from basic page rendering to shared caching across replicas.

| Sample | What it is | Frontend | Database | Topology | Live demo |
| --- | --- | --- | --- | --- | --- |
| [Inkwell](samples/Inkwell/README.md) | Multi-user publishing platform with feeds, search, analytics and live notifications | React | SQLite | One application | [inkwell.temtem.dev](https://inkwell.temtem.dev) |
| [TechLandier](samples/TechLandier/README.md) | Electronics storefront with BNPL, warranties, insurance, repairs and rider deliveries | Vue | PostgreSQL | One application | [techlandier.temtem.dev](https://techlandier.temtem.dev) |
| [CarParker](samples/CarParker/README.md) | Parking-spot rentals with sessions, refunds, spot cover and a guard console | Svelte | MongoDB | One application | [carparker.temtem.dev](https://carparker.temtem.dev) |
| [CarParkerReplicas](samples/CarParkerReplicas/README.md) | CarParker as whole-application replicas | Svelte | MongoDB replica set + Redis | HAProxy in front of app replicas; shared MongoDB and Redis | Local only |
| [TechLandierDistributed](samples/TechLandierDistributed/README.md) | TechLandier split into independently scalable roles | Vue | PostgreSQL + PgDog | MainApp, Worker, Realtime and SSR pools; PgDog 1 primary + 2 read replicas; two Redis instances | Local only |
| [KitchenSink](samples/KitchenSink/README.md) | Port of [inertiajs/demo-v3](https://github.com/inertiajs/demo-v3): mini CRM plus every Inertia v3 feature page | Vue | SQLite | One application | Local only |

The hosted demos run the single-application samples. Demo accounts use `@yopmail.com` addresses with the password
`Password@12345`; each sample README lists its exact logins.

All six samples use **Inertia.Net 1.15.0**, **`@inertia-dotnet/client` 1.15.0** and **Runwick 0.4.0** with **Inertia.js 3.12.0** (`@inertiajs/core`, the Vite plugin and each framework adapter).

Run `bun run build` in each frontend directory to bundle the client and any SSR entry point. Run `bun run typecheck` separately for type diagnostics.

The published client provides the live transports, prop helpers and Vite integration. [Inkwell](samples/Inkwell/README.md#install-and-use-offline) and [TechLandier](samples/TechLandier/README.md#install-and-use-offline) also use `Inertia.Net.Pwa` for installable apps, offline libraries and opt-in Web Push. Each app works without push credentials.

## Durable workflows

| Sample | Try it |
| --- | --- |
| TechLandier and TechLandierDistributed | Verify a customer, save checkout, set a recovery offer in Admin → Settings, then buy on installments. Follow `customer.onboarding`, `checkout.recovery`, `order.lifecycle` and `credit.schedule` in Runwick. |
| CarParker and CarParkerReplicas | Verify a driver and book recurring parking. `driver.welcome` adapts to bookings; `booking.journey` schedules each window separately. |
| Inkwell | Verify a reader or comment on another writer's essay. Reading the notification within 15 minutes suppresses follow-up mail. |
| KitchenSink | Trigger a live-props tick burst. The worker checkpoints all 20 increments, including across restarts. |

See each sample’s `docs/CONTRACT.md` for triggers and timing. Runwick 0.4 workflows are alpha; SQLite support is experimental. For an existing 0.3 store, [drain, stop, back up and migrate](https://runwick.temtem.dev/docs/upgrading-to-workflows) before starting 0.4 processes. The store revisions are PostgreSQL 34, SQLite 5 and Redis layout 4. Do not mix worker versions across this migration. External mail can repeat after a crash before acknowledgment. Review active runs before changing versioned step sequences.

For older CarParkerReplicas deployments, see the [Redis cutover instructions](samples/CarParkerReplicas/docs/DEPLOY.md#upgrading-the-runwick-queue).

## Inertia.Net features in the samples

See the [1.13.6 performance comparison](benchmarks/upgrade-1.13.6/README.md) for historical measurements and reproduction steps.

- All six apps keep **background reloads working across deployments** with `AnswerReloadsFromOldVersions`.
  Polls, live updates and deferred requests can finish on an old tab if the page component still matches.
  Keep prop shapes compatible for one release. The next full visit loads the new assets.
- To see **cached analytics** in action, visit the dashboard twice in Inkwell, either CarParker app or either
  TechLandier app. On a cache hit, `.SendWhenCached()` includes the summary with the page, saving one request.
  Charts still load separately. A cache miss defers both groups.
- To try **smaller reloads** in KitchenSink, open Data Loading → Partial Reloads and click **only: users** twice.
  Inspect the second response in the Network panel. `.SkipUnchanged()` lets the client reuse the user list.
  The dashboard also starts fetching counts during page load and uses `.SendChangedRows()` for recent activity.
- **Managed SSR**: Inkwell and both CarParker apps set `InheritEnvironment = false` so renderer processes
  don't inherit database credentials or other application secrets.
- **Infinite scroll**: KitchenSink's Data Loading → Infinite Scroll demo uses the Inertia.js 3.12 `failed`
  slot prop to offer a retry when the next page fails, keeping the contacts already loaded.
- **1.14**: All six samples enable `Vite.PreloadPageImports` so the first HTML response preloads the current
  page's static JavaScript dependencies. KitchenSink uses `MeasureVisitAsync` to budget the initial page and
  its deferred groups together, including repeated props.
- **Prop diagnostics**: Open a Development DevTools entry and inspect `propWork` for loader counts, cache
  outcomes and duration. Compare a full visit with a partial reload. The diagnostic budgets are 64 KiB for
  full pages and 32 KiB for partial responses.
- **Precognition**: KitchenSink's account demo uses `ShouldValidate` to skip unrelated rules on field checks.
  The confirmation rule depends on both password fields. A normal submit runs every rule.
- **Compiled cursors**: Inkwell compiles the comments query once, passing the post ID and cursor on each
  request. It still checks post visibility before loading comments and enriches only the requested page.
- **Worker warmup**: Inkwell and both CarParker apps target each managed renderer with the first configured
  prewarm URL. TechLandier warms its V8 worker with `/`. TechLandierDistributed warms URLs through its remote
  pool, where MainApp cannot target individual workers.
- **SSR deployments**: Set `Inertia__SsrRenderRevision` on the web app to the SSR bundle's build ID. Use the
  same ID across replicas serving that bundle and change it when the renderer changes, even if page JSON
  stays identical. This isolates cached renders across releases. KitchenSink has SSR disabled.

- **KitchenSink** mirrors the upstream demo-v3 pages: QUERY visits, instant visits, once props, per-response big
  integers, timeouts, server caching, both live transports (SSE by default, SignalR at `/inertia-live/signalr`), and
  Precognition, with backend and opt-in Playwright suites.
- `Scroll` with keyset cursors and infinite-scroll components on feeds, catalogs, lots and profiles.
- **MongoDB pagination (1.9)**: CarParker and CarParkerReplicas page `Find` queries with `Inertia.Net.MongoDB`
  `ToPageAsync`; the lots grid and every admin/guard/insurance pager use the same `Page<T>` metadata.
- **Typed pages and routes**: the five apps with `IInertiaPage` records write
  `ClientApp/types/inertia.d.ts` (page/shared/flash props) and `ClientApp/types/routes.ts` (one typed function per
  named endpoint) with `--inertia-types`. Registration forms use `routes.register.store()` and check their
  fields against `RouteBodiesByMethod['register.store']['post']`. Generated routes support `bigint` query
  values and reject `.` and `..` path segments. Both TechLandier
  apps also export `RouteResponses` for typed results such as `SaveResult`. Both CarParker
  clients check the live lot-detail selectors against `ReloadPath<'lots/Show'>`. KitchenSink uses hand-written
  Wayfinder types.
- **Scoped service loaders (1.9)**: shared `auth` and `notifications` props use `Prop<TService, T>`; request-time
  loaders reuse the request's instance while parallel and stale-while-revalidate loaders get their own scope.
- `UseInertiaRedirects()` sends Inertia visits to login/verify like browser navigations (303 after unsafe methods).
- `Defer`, grouped and parallel deferred props, and `Cache` with `StaleFor` for dashboard analytics.
- **Live props (1.10)**: dashboards, notification badges and order timelines mark listeners with
  `InertiaProp.Live(...)`. Inkwell and TechLandier use the **SSE** transport from the client package; TechLandier adds
  the **PostgreSQL LISTEN/NOTIFY backplane**, so a Runwick job's publish reaches every instance. KitchenSink exposes
  both SSE and SignalR, and the distributed samples keep SignalR on their Redis backplane. The durable queue
  publishes after each write, and the raw `/realtime` hubs keep the toast wording plus storefront `Scroll`-prop
  pulses (see the per-sample CONTRACT.md for each channel).
- **1.10 feature pass**: `.Timeout(...)`, `BroadcastPropsAsync`, per-response `.PreserveBigIntegers(bool)`,
  `Props.CacheMaxBytes`, `Pagination.MaxPage`, `State.RememberPartialReloads`, `Vite.PageModule`,
  `Vite.StartDevServer`, DevTools `ExcludePaths`, projected Mongo pages and page-file assertions in tests.
- **1.12 feature pass**: SSR prewarm (`Ssr.Cache.PrewarmPaths`) warms the anonymous entry pages before the first
  visitor in Inkwell, TechLandier, CarParker, CarParkerReplicas and TechLandierDistributed; KitchenSink renders
  server head tags with `InertiaHead.Alternate`; tests use `PageJsonAtMost`/`PropJsonAtMost`; and the replica
  samples cap SSR entries at 10,000 in their custom Redis stores (`Cache:MaxSsrEntries`).
- **Tooling**: CSharpier for C#, React/Svelte type-check with `tsrs`, Vue with TypeScript 6 + `vue-tsc`, and
  oxlint/oxfmt in every frontend (no ESLint/Prettier).
- `IInertiaCache` tag invalidation after the mutations that change cached props.
- A shared `IInertiaCacheStore` in Redis across replicas (CarParkerReplicas and TechLandierDistributed).
- SSR with cached renders, stale-while-revalidate and a multi-server SSR pool (TechLandierDistributed). TechLandier
  renders in-process with the embedded V8 engine and warms only the storefront routes that opt into caching and prewarm.
- `Once` shared props, `MapInertia`, Precognition validation, hover/touch link prefetch that warms the page chunk
  along with its data, lazy XSRF cookie refresh and Inertia DevTools.
- The single antiforgery middleware, development page-file checks, response compression and dynamic imports.

## Run a sample

Start from the README in the chosen sample. Copy `.env.example` to `.env` only when `.env` does not already exist,
and keep credentials in local configuration or the deployment platform's environment settings.

The single-application samples share local ports (Inkwell `5100`; CarParker and TechLandier `5199`; KitchenSink
`5170` in development or `8080` in Docker), so run one of those stacks at a time. The replica samples use separate
ports: CarParkerReplicas `8184` and TechLandierDistributed `8185`. Stop stacks after use with `docker compose down`;
omit `--volumes` to preserve data.

## Docs

- [Container images: Alpine, multi-stage and the smallest safe runtime](docs/CONTAINER_IMAGES.md)
- [Inertia.Net 1.13.2 upgrade: embedded V8 SSR and security patches](docs/INERTIA_1_13_UPGRADE.md)
- [Inertia.Net 1.12.1 upgrade: SSR prewarm, payload budgets and security hardening](docs/INERTIA_1_12_UPGRADE.md)
- [Inertia.Net 1.10.1 upgrade: SSE, PostgreSQL backplane and tooling](docs/INERTIA_1_10_UPGRADE.md)
- [Inertia.Net 1.9.2 upgrade: Mongo pagination, typed pages and routes](docs/INERTIA_1_9_UPGRADE.md)
- [Inertia.Net 1.6.0 upgrade: live props](docs/INERTIA_1_6_UPGRADE.md)
- [Inertia.Net 1.6.3 upgrade: EF Core pagination](docs/INERTIA_1_6_3_UPGRADE.md)
- [Inertia.Net 1.5.1 upgrade and measurements](docs/INERTIA_1_5_UPGRADE.md)
- [Inertia.Net 1.4.0 feature adoption](docs/INERTIA_1_4_UPGRADE.md)
- [Inertia.Net 1.2.0 upgrade baseline](docs/INERTIA_1_2_UPGRADE.md)
- [Inertia.Net 1.1.0 upgrade measurements](docs/INERTIA_1_1_UPGRADE.md)
- [Memory at rest and database performance research](docs/MEMORY_AND_DB_RESEARCH.md)
- [VU-matrix load test: 10-500 VUs on all six samples](docs/LOAD_TEST_VU_MATRIX_2026_11_30.md)
- [Performance optimization results](docs/PERFORMANCE_OPTIMIZATION_RESULTS.md)
- [Performance playbook adoption](docs/PERFORMANCE_PLAYBOOK_ADOPTION.md)
- [Native AOT compatibility experiment](docs/NATIVE_AOT_2026_10_22.md)
- [Replica scaling research](docs/REPLICA_SCALING_RESEARCH.md)
- [Shared Inertia cache across replicas](docs/INERTIA_CACHE_MULTI_REPLICA.md)
- [PgDog and TechLandierDistributed](docs/PGDOG_TECHLANDIER.md)
- [Replica performance comparison](docs/REPLICA_PERFORMANCE_COMPARISON.md)
- [Benchmark harness](benchmarks/README.md)
