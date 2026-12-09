# Inertia.Net 1.13.2 upgrade: embedded V8 SSR and the December 2026 .NET patches

All six samples moved from **Inertia.Net 1.12.1 to 1.13.2** on 2026-12-09, on top of main's earlier
1.10.1 → 1.12.1 upgrade. The upgrade also moves TechLandier's production SSR from a managed Node process to the
embedded V8 engine, makes SSR caching and startup prewarming per-route, and applies the December 2026 .NET/ASP.NET
Core security updates.

## Packages

Every project now pins `Inertia.Net` and `Inertia.Net.Testing` to **1.13.2**:

- Inkwell: `Inertia.Net.EntityFrameworkCore`, `Inertia.Net.Live.Sse`.
- TechLandier: `Inertia.Net.EntityFrameworkCore`, `Inertia.Net.Live.Sse`, `Inertia.Net.Postgres`, and the new
  `Inertia.Net.Ssr.V8`.
- CarParker and CarParkerReplicas: `Inertia.Net.MongoDB`, `Inertia.Net.Live.SignalR`.
- KitchenSink: `Inertia.Net.Live.SignalR`, `Inertia.Net.Live.Sse`.
- TechLandierDistributed: `Inertia.Net.Live.SignalR` on MainApp, Worker and Realtime; `Inertia.Net` in
  `TechLandier.Caching`.

The 1.11–1.13 changes used by the samples are additive (added APIs and performance work); no application source
changes were required for the version jump. The release notes are at
<https://github.com/adzamkomladev/Inertia.Net/releases>.

## TechLandier: embedded V8 SSR

- `InertiaSetup` now calls `o.Ssr.UseV8(...)` with `ssr/embedded.js`, one worker and a 128 MiB heap. The managed
  Node/bun process and `Inertia__SsrExecutable` are gone.
- `ClientApp/embedded.ts` builds the classic-script bundle together with `embedded-globals.ts` and
  `embedded-runtime.ts`. `vite build --mode embedded-ssr` writes `ssr/embedded.js`; the bundle is published with the
  app.
- The bundle includes only the pages `StoreRootView` server-renders. Client-only pages could pull browser-only
  dependencies (chart style injection is the current example) into the V8 isolate.
- V8 needs Linux x64 with glibc 2.39 or newer, so the runtime image moved from `aspnet:10.0-alpine` to
  `aspnet:10.0.16-noble` and publishes `linux-x64`. The image no longer installs Node; its health check uses `curl`.
- In Development the Vite SSR server renders while it runs. Stop it, build the bundle and set
  `Inertia:StartDevServer=false` to exercise V8 locally.

## TechLandier: per-route cache and prewarm

The old setup enabled `Ssr.Cache.Duration` and `StaleFor` for every page. Now the global cache is off and each route
opts in:

- `Home`, `products/Index`, `deals/Index` and `pages/Policy` call `.WithSsrCache(300s, stale 60s)`.
- The same routes add their URLs to `SsrPrewarmRoutes`, and `Program.cs` hands that list to the library's startup
  warmer. `/about`, product detail pages, auth pages and client-rendered pages are not prewarmed.
- A test asserts the registry contains exactly `/`, `/products`, `/deals` and `/support/policy`.

## December 2026 .NET security updates

The December 8, 2026 servicing release fixes the ASP.NET Core 10.0 vulnerabilities in the 10.0.16 runtime
(including CVE-2026-136568, CVE-2026-133298 and the rest of the December set) and the NuGet client issue
CVE-2026-136567 in the 10.0.405 SDK. The samples now:

- Reference `Microsoft.*` **10.0.16** packages instead of 10.0.15.
- Build on the patched `10.0.405` SDK images.
- Run on the patched `10.0.16` ASP.NET images (Alpine 3.24 for the Alpine samples, Ubuntu 24.04 for TechLandier).

`dotnet list package --vulnerable --include-transitive` reports no known vulnerabilities for any of the six solutions.

## Verification

- `dotnet build` succeeds for all six solutions.
- All test suites pass: Inkwell 121, KitchenSink 121 + 66 browser, TechLandier 99, CarParker 127, CarParkerReplicas 145,
  TechLandierDistributed 102.
- Frontend `bun run build` succeeds for Inkwell, KitchenSink, CarParker, CarParkerReplicas, TechLandier and
  TechLandierDistributed.
- TechLandier serves `/`, `/products`, `/deals`, `/about` and `/support/policy` with `data-server-rendered="true"` from
  the V8 bundle; the first four are startup-prewarmed and the later requests hit the render cache.

Integration tests need disposable services: PostgreSQL on `localhost:55432`, a MongoDB replica set on
`localhost:27017` with a raised file-descriptor limit, Redis on `localhost:6391` for the replica sample, and
`S3_PUBLIC_URL` for TechLandier's upload assertions.
