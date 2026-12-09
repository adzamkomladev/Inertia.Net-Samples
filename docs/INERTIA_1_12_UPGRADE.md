# Inertia.Net 1.12.1 upgrade: SSR prewarm, payload budgets and security hardening

All six samples moved from **Inertia.Net 1.10.1 to 1.12.1** on 2026-12-05. The upgrade keeps the
**Node SSR sidecar** used by every sample and deliberately does not adopt embedded QuickJS SSR. It adds SSR prewarm to
the public entry pages, uses the new test payload budgets, caps SSR entries in the two custom Redis stores, and
absorbs the 1.12.1 security changes.

## Packages

Every sample pins `Inertia.Net` and `Inertia.Net.Testing` to **1.12.1**.

- Inkwell: `Inertia.Net.EntityFrameworkCore`, `Inertia.Net.Live.Sse`.
- TechLandier: `Inertia.Net.EntityFrameworkCore`, `Inertia.Net.Live.Sse`, `Inertia.Net.Postgres`.
- CarParker and CarParkerReplicas: `Inertia.Net.MongoDB`, `Inertia.Net.Live.SignalR`.
- TechLandierDistributed: `Inertia.Net.Live.SignalR` in Realtime and Worker, and `Inertia.Net` in
  `TechLandier.Caching`.
- KitchenSink: `Inertia.Net.Live.SignalR` and `Inertia.Net.Live.Sse`.

The `@inertiajs/*` clients stay on 3.11.0, which is the minimum for live props and server head tags.

## Sidecar decision

The samples keep rendering through the existing Node sidecar:

- Inkwell, TechLandier, CarParker and CarParkerReplicas supervise a loopback Bun process with `Ssr.UseNodeProcess`.
- TechLandierDistributed uses its standalone SSR pool selected by `Inertia:SsrUrls`.

Inertia.Net 1.12's `o.Ssr.UseQuickJs()` renders inside the .NET process and removes the sidecar. That was not adopted:
the samples are also a sidecar reference, and the Node bundles already exist for every frontend. `Inertia.Net.Ssr.QuickJs`
is not referenced by any sample.

The 1.12.1 sidecar hardening (**M2**) requires the managed process to print the exact ready line before the port is
trusted. The stock `@inertiajs/*/server` bundle already prints `Inertia SSR server started.`; all four managed
sidecars continue to start and answer SSR after the upgrade. Production deployments should set an absolute
`Inertia:SsrExecutable` path so a local `bun` cannot be shadowed.

## Feature adoption

| Sample | 1.12 feature added |
|---|---|
| Inkwell | `Ssr.Cache.PrewarmPaths` warms `/posts`; `PageJsonAtMost`/`PropJsonAtMost` payload test |
| TechLandier | Prewarm for `/`, `/products` and `/deals`; payload test |
| CarParker | Prewarm for `/` and `/lots`; payload test |
| CarParkerReplicas | Prewarm for `/` and `/lots`; payload test; `Cache:MaxSsrEntries` cap in the custom Redis store |
| TechLandierDistributed | Prewarm for `/`, `/products` and `/deals` against the remote SSR pool; payload test; `Cache:MaxSsrEntries` cap in the custom Redis store |
| KitchenSink | `WithHead` + `InertiaHead.Alternate` on the Head page (`serverHead: true`); `PageJsonAtMost`/`PropJsonAtMost` payload test |

Prewarm is controlled by `Inertia:SsrPrewarm` (default `true`) and `Inertia:SsrPrewarmPaths` (default: each sample's
public entry pages). The environment form is `Inertia__SsrPrewarm=false` and
`Inertia__SSRPREWARMPATHS__0=/products`. Tests disable it (`Inertia:SsrPrewarm=false`) so warm requests do not count as
test traffic.

Render-behind (`Ssr.Cache.RenderBehind`) was evaluated but not enabled: the first visitor after a cold cache would
get a client-rendered page, which is worse for the SEO-facing storefront and feed than paying one cold render.
Prewarm covers the deploy case without that trade-off.

## Behavior changes absorbed

- **M1: SSR cache cap.** Inertia.Net 1.12.1 caps built-in Redis/PostgreSQL SSR entries at 10,000 by default. The two
  replica samples use custom Redis stores for namespace/versioning, so both now keep their own SSR index and enforce
  `Cache:MaxSsrEntries` (default 10,000, positive), evicting the renders closest to expiring. The index is also
  cleaned on key and tag removal.
- **M2: sidecar ready line.** No code change; the stock bundles print it. A custom SSR server must print the line or
  set `ReadyOutput = null`.
- **L1: `Inertia.Location` scheme validation.** Samples only use relative paths and `https` `Location` targets.
- **L4: DevTools default reader.** Development still uses the default reader; it now refuses requests with no remote
  IP or `Sec-Fetch-Site: cross-site`. The samples are not proxied locally. A proxied deployment must set
  `Authorize` or `ExcludePaths`.
- **L5: `Pagination.MaxPage` default 10,000.** KitchenSink, CarParker and CarParkerReplicas keep their explicit
  `MaxPage = 1000`; other samples accept the new default.
- **L6: state cookie.** The encrypted cookie is purpose `Inertia.Net.State.v3` and expires after one day. Pending
  flash, errors and history flags from an older instance are dropped once during a rolling deploy.
- **1.10.3 Redis keys are `v2:`.** CarParkerReplicas and TechLandierDistributed use custom stores, so their own
  `Cache:Version` still controls the namespace; bump it when the cached shape changes.
- **PostgreSQL cache index.** No sample uses the built-in PostgreSQL cache store; TechLandierDistributed's custom
  store needs no `inertia_cache_ssr_expires_at_idx`.

## Verification

Recorded in the session that made the upgrade:

| Check | Result |
|---|---|
| `dotnet build` all six solutions with `-warnaserror` | pass, 0 warnings |
| `dotnet test` KitchenSink.Tests | **121/121** |
| `dotnet test` Inkwell.Tests | **121/121** |
| `dotnet test` TechLandier.Tests (disposable PostgreSQL) | **94/94** |
| `dotnet test` CarParker.Tests (Mongo replica set) | **127/127** |
| `dotnet test` CarParkerReplicas.Tests (Mongo + Redis cache + disposable Runwick Redis) | **145/145** |
| `dotnet test` TechLandierDistributed.Tests (PostgreSQL + Redis cache) | **102/102** |
| `bun run build` all six frontends | pass |
| `dotnet csharpier --check` all six samples | pass |
| Each sample ran for a three-minute smoke window | see below |

### Three-minute runs

| Sample | Window | Evidence |
|---|---|---|
| KitchenSink | 3 min on `:5170` | `/login` 200, `/` 302 to login, dashboard and Head page rendered without console errors; `/features/layouts/head` emitted `en` and `x-default` alternate links and the client title template |
| Inkwell | 3 min on `:5100` | `/posts` 200 with server-rendered body and `data-page`, `/login` 200, sidecar ready line and SSR cache warm |
| TechLandier | 3 min on `:5199` | `/products` and `/` 200 with server-rendered catalog, prewarm warmed both before the smoke request |
| CarParker | 3 min on `:5199` | `/lots` and `/` 200 with server-rendered body; prewarm warmed both; the first attempt exposed a leftover Inkwell sidecar on `13714`, which was stopped before the clean run |
| CarParkerReplicas | 3 min on `:5199` | `/lots` and `/` 200 with server-rendered body and managed sidecar; shared Redis cache and Runwick Redis connected |
| TechLandierDistributed | 3 min on `:8185` | `/products` and `/` 200 with server-rendered catalog from the remote SSR pool; MainApp, Worker and Realtime roles ran together; prewarm request for `/deals`, `/products` and `/` visible in the log. The browser's same-origin `/realtime` negotiation answers 419 in this host-only topology because the Realtime role is on `:8186` without a proxy, which is the documented local limitation, not an upgrade failure. |

## UI review (Impeccable)

The mechanical detector (`impeccable detect --json`) ran over every changed frontend:

- **KitchenSink**: only three advisory `animate-bounce` findings on the WhenVisible demo's "scroll down" prompts.
  They are intentional directional cues from the upstream demo, not card easing, so they were kept.
- **Inkwell**: one warning for the prose `blockquote` left rule (`border-left: 3px solid var(--brand)`). It is a
  typographic blockquote, not a card side-tab, so it was kept as a detector false positive.
- **TechLandier, CarParker, CarParkerReplicas, TechLandierDistributed**: detector clean.
- Browser checks on the running samples showed no console errors, no horizontal overflow, and the server head tags
  and titles resolved correctly.

## Follow-up and risk

- Prewarm runs at application start. In TechLandierDistributed the remote SSR pool must already be healthy; a failed
  warm is logged and the next visitor gets a cold render.
- The custom Redis SSR cap is best-effort, like the built-in store's: the index is trimmed after each SSR write and
  can briefly exceed the cap by one write.
- QuickJS embedded SSR remains a deliberate non-goal for these samples.
