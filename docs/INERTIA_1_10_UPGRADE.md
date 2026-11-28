# Inertia.Net 1.10.1 upgrade: SSE, PostgreSQL backplane and tooling

All six samples moved from **Inertia.Net 1.9.5 to 1.10.1** on 2026-11-28. The upgrade also gives each sample a
focused set of 1.10 features, switches Inkwell and TechLandier to live props over Server-Sent Events, adds the
PostgreSQL backplane to TechLandier, and moves every frontend to oxlint/oxfmt and the requested type-checkers.

## Packages

Every sample pins `Inertia.Net` and `Inertia.Net.Testing` to **1.10.1**.

- Inkwell: `Inertia.Net.EntityFrameworkCore` 1.10.1 and `Inertia.Net.Live.Sse` 1.10.1 (replacing
  `Inertia.Net.Live.SignalR`).
- TechLandier: `Inertia.Net.EntityFrameworkCore` 1.10.1, `Inertia.Net.Live.Sse` 1.10.1 and
  `Inertia.Net.Postgres` 1.10.1.
- CarParker and CarParkerReplicas: `Inertia.Net.MongoDB` 1.10.1, `Inertia.Net.Live.SignalR` 1.10.1.
- TechLandierDistributed and KitchenSink: `Inertia.Net.Live.SignalR` 1.10.1; KitchenSink also has
  `Inertia.Net.Live.Sse` 1.10.1.

The `@inertiajs/*` clients stay on 3.11.0, the minimum for live props.

## Live transports

| Sample | Live props | Raw realtime |
|---|---|---|
| Inkwell | **SSE** at `/inertia-live`; post counters, `NewPost`, `PostRemoved` and notification toasts share the same stream | none — the former `BlogHub`, `use-realtime` SignalR client and `@microsoft/signalr` dependency are gone |
| TechLandier | **SSE** at `/inertia-live` + **PostgreSQL LISTEN/NOTIFY backplane** | raw `/realtime` `StoreHub` stays SignalR for toast wording |
| TechLandierDistributed | SignalR at `/inertia-live`; `AllowExternalHubLifetimeManager = true` because the hub uses SignalR's Redis backplane | raw `/realtime` `StoreHub` |
| CarParker | SignalR at `/inertia-live` | raw `/realtime` `ParkHub` |
| CarParkerReplicas | SignalR at `/inertia-live`; `AllowExternalHubLifetimeManager = true` | raw `/realtime` `ParkHub`, shared Redis backplane |
| KitchenSink | SSE by default at `/inertia-live`; SignalR at `/inertia-live/signalr` with `VITE_LIVE_TRANSPORT=signalr` | none |

SSE needs no sticky sessions and no client library. Inkwell's feed events use the public `posts` channel of the
same stream; the client hook (`ClientApp/hooks/use-realtime.ts`) subscribes through the transport and applies the
published values in place. TechLandier's client keeps the SignalR hub for transient toasts while the live props
refresh over SSE.

The PostgreSQL backplane is configured with the app's `DATABASE_URL` on channel `techlandier_live` (override with
`Inertia:Live:PostgresChannel`). A publish from a Runwick job reaches the web instance that did not send it, and no
sticky routing is required. `PostgresLiveBackplane.PublishAsync(message, connection, transaction)` remains available
for publish-on-commit flows.

## Feature adoption

| Sample | 1.10 features added |
|---|---|
| Inkwell | `.Timeout()` on admin analytics; bounded `Props.CacheMaxBytes`; `Vite.PageModule`; `Vite.StartDevServer`; DevTools `ExcludePaths`; remembered previous URLs/partial reloads |
| TechLandier | SSE + PostgreSQL backplane; `.Timeout()` on admin analytics; bounded cache; `Vite.PageModule`; `Vite.StartDevServer`; remembered URLs; DevTools excludes |
| TechLandierDistributed | SignalR external lifetime-manager flag; missing `.Live()` on admin analytics fixed; `.Timeout()`; `Vite.PageModule`/`StartDevServer`; remembered URLs; DevTools excludes |
| CarParker | `ToProjectedPageAsync` for the admin users page; `.Timeout()` on admin analytics; `Pagination.MaxPage`; bounded cache; `Vite.PageModule`/`StartDevServer`; DevTools excludes |
| CarParkerReplicas | Same as CarParker, plus `AllowExternalHubLifetimeManager` for the shared SignalR Redis backplane |
| KitchenSink | Both live transports; `.Timeout()` + `.Rescue()` + `.Parallel()` demo page; `.Cache()` + `IInertiaCache` server-cache demo page; `BroadcastPropsAsync`; per-response `.PreserveBigIntegers(bool)`; bounded cache; `Pagination.MaxPage`; remembered URLs; `Vite.PageModule`/`StartDevServer`; DevTools excludes |

KitchenSink's new pages are `/features/data-loading/timeouts` and `/features/data-loading/server-cache`; both are in
the sidebar, the backend smoke list and the Playwright smoke list. The timeouts page retries the rescued loader with
`X-Force-Success`, and the cache page invalidates the `demo-server-cache` tag through `IInertiaCache`.

## 1.10 behavior absorbed

- A version-mismatch `409` now sends the request path and query in `X-Inertia-Location`, not an absolute URL. The
  KitchenSink test asserts the path.
- `AddSse()` and `AddSignalR()` register local transports behind one relay broadcaster. A registered
  `IInertiaLiveBroadcaster` still wins; KitchenSink's tests keep their recording broadcaster.
- SignalR refuses to start beside another hub lifetime manager unless `AllowExternalHubLifetimeManager = true`.
  CarParkerReplicas and both SignalR roles in TechLandierDistributed set it explicitly.
- SSE streams enforce their own origin/authentication checks, so Inkwell no longer needs the raw-hub origin
  middleware or a SignalR negotiate antiforgery exemption.
- Per-response `.PreserveBigIntegers(bool)` overrides the global option. KitchenSink's Big Integers page now stores
  the id as a `long` and toggles the override.

## Tooling

- **CSharpier 0.30.6** formatted every C# project (including tests and migrations).
- **React (Inkwell)** type-checks with `tsrs --noEmit --fast` instead of `tsc`.
- **Svelte (CarParker, CarParkerReplicas)** type-checks with `svelte-check-native` and `SVN_ENGINE=tsrs`. The
  official `svelte-check` does not yet accept tsrs; `svelte-check-native` supports it on Windows, macOS and Linux.
- **Vue (TechLandier, TechLandierDistributed, KitchenSink)** uses TypeScript 6.0.3 with `vue-tsc` 3.3.14;
  `baseUrl` was removed from every tsconfig because TypeScript 6 deprecates and TypeScript 7 removes it.
- **Lint/format**: every package has `lint` (`oxlint`), `format` (`oxfmt`) and `format:check`. Each app has
  `.oxlintrc.json` and `.oxfmtrc.json`; KitchenSink keeps its 4-space/semicolon style, the others keep
  no-semicolon/single-quote. No ESLint or Prettier configuration remains.

## Faster tests

- **KitchenSink**: `DemoTiming` scales the simulated loader delays through `Demo:DelayScale`; the backend factory
  sets `0.01`, so deferred/optional/async/timeout tests no longer wait seconds. Timeout deadlines scale with the
  same value, so the rescued loader still times out.
- **Inkwell**: the test factory sets `PasswordHasherOptions.IterationCount = 1`; integration tests create users on
  nearly every auth path and no longer pay 100k PBKDF2 rounds.
- **TechLandier and TechLandierDistributed**: a migrated template database is created once per test run and each
  fixture clones it with `CREATE DATABASE ... TEMPLATE`, instead of applying every EF migration per test class.
- **CarParker and CarParkerReplicas**: test collections now run in parallel (`maxParallelThreads: 4`); each class
  already had its own Mongo database and Runwick store.
- Tests that exercise the new features use `Inertia.Net.Testing` metadata and deferred-load helpers, and the SSE
  tests read the real event stream instead of opening a SignalR WebSocket.

## Verification

Recorded in the session that made the upgrade:

| Check | Result |
|---|---|
| `dotnet build` all six solutions with `-warnaserror` | pass, 0 warnings |
| `dotnet test` KitchenSink.Tests | **119/119**, 16 s (was 47 s) |
| `dotnet test` Inkwell.Tests | **120/120**, 45 s (was 54 s) |
| `dotnet test` TechLandier.Tests (disposable PostgreSQL) | **90/90**, 1 m 26 s |
| `dotnet test` CarParker.Tests (Mongo replica set) | **126/126**, 2 m 10 s |
| `dotnet test` CarParkerReplicas.Tests (Mongo + Runwick PostgreSQL) | **143/143**, 1 m 59 s |
| `dotnet test` TechLandierDistributed.Tests (PostgreSQL; Redis tests skip) | **96/96**, 1 m 38 s |
| `bun run typecheck` / `bun run build` all six frontends | pass |
| `bun run lint` / `bun run format:check` all six frontends | pass (existing warnings only) |
| `dotnet csharpier --check` all six samples | pass |

## UI review fixes (Impeccable)

The two new KitchenSink pages were reviewed with Impeccable's design review and detector passes. The fixes that came
out of it:

- The Server Cache cards no longer force a 518px track at 390px: grid children are `min-w-0`, `CodeBlock` is
  `min-w-0 max-w-full` and its `<pre>` scrolls horizontally.
- Primary controls now meet WCAG AA: the light primary token is 52% (4.75:1 with white), dark primary labels are dark
  (6.98:1), destructive copy on the timeout page uses red-700/red-400, and the new status chips are secondary/outline
  rather than button-like primary blue.
- Sidebar/card version badges use indigo-700/indigo-300 at 10px, and active sidebar links emit `aria-current="page"`.
- Deferred results, the rescued timeout and the cache timestamps are `role="status" aria-live="polite"`; card titles
  are `h2` under the page `h1`.
- The timeout demo promotes the rescued loader to the full-width lead card, labels the magic retry
  "Force success (demo)", and explains the header in its title. The cache demo uses a 5-minute fresh window, names the
  cache fill as a "resolution", and flashes the eviction through the shared toast.
- The detector reports zero findings on the final files.

## Follow-up and risk

- SSE behind a buffering proxy needs `proxy_buffering off` (or `X-Accel-Buffering: no`) for `/inertia-live`.
- Inkwell's raw stream is process-local; running several web replicas needs a backplane (`AddRedisBackplane` or
  `AddPostgresBackplane`). The current deployment is explicitly single-instance.
- TechLandier's raw `/realtime` toasts still need a SignalR backplane for multiple web instances; only the live
  props use the PostgreSQL backplane.
- KitchenSink's dual transport is a build-time switch, not a per-page switch: one client bundle uses one transport.
