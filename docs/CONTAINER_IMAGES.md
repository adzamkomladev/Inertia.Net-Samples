# Container images: Alpine, multi-stage and the smallest safe runtime

Five samples build production images from Alpine. TechLandier runs on Ubuntu 24.04 because its embedded V8 SSR
renderer needs Linux x64 with glibc 2.39 or newer; Alpine/musl cannot load the native V8 library. The goal is to
remove build tooling from the final image without dropping features: the apps still use EF Core, MongoDB, SQLite,
culture-aware money formatting and named time zones, so the images keep ICU and `tzdata` instead of switching on
invariant globalization.

## What the Dockerfiles do

- **Build frontend with Bun, run SSR with the app.** `oven/bun:1-alpine` is a build-only stage. Inkwell, CarParker and
  CarParkerReplicas still install Alpine's `nodejs` package and set `Inertia__SsrExecutable=node`; KitchenSink is a SPA.
  TechLandier builds `ssr/embedded.js` and runs it inside the app with V8, so its runtime image has no Node.
- **Build the backend in a pinned SDK image.** Alpine samples use `mcr.microsoft.com/dotnet/sdk:10.0.405-alpine3.24`;
  TechLandier uses `10.0.405-noble`. The SDK never reaches the final image.
- **Run on a pinned, patched ASP.NET image.** Alpine samples use `mcr.microsoft.com/dotnet/aspnet:10.0.16-alpine3.24`
  with `icu-libs`, `tzdata` and `nodejs` as needed. TechLandier uses `10.0.16-noble`, which already carries ICU and
  `tzdata`, and installs `curl` for its health check.
- **Publish RID-specific but framework-dependent.** Alpine samples restore/publish `linux-musl-x64`; TechLandier
  publishes `linux-x64`. For Inkwell this is the difference between shipping every platform's SQLite native library
  and just `libe_sqlite3.so`.
- **Copy only the publish output and the built assets.** `bin`, `obj`, `node_modules`, tests, local databases, SSR
  build output and `.env` files are already excluded by each sample's `.dockerignore`.
- **Use a health-check tool that exists in the image.** Alpine app images use BusyBox `wget` or the installed Node
  (`node -e "fetch(...)"`); TechLandier installs `curl` because the Ubuntu image has neither `curl` nor `wget`.
- **TechLandierDistributed SSR** uses `alpine:3.22` plus `apk add --no-cache nodejs`; the bundle is plain JavaScript,
  so a full Node base image is unnecessary.

## Measured sizes

Built locally on 2026-11-16 with the repository Dockerfiles (linux/amd64):

| Image | Size |
| --- | ---: |
| `techlandier-distributed-ssr` (Alpine + nodejs) | 91.9 MB |
| `techlandier-distributed` MainApp | 151 MB |
| `carparker` (Alpine, RID-specific) | 213 MB |
| `carparker-replicas` | 215 MB |
| `techlandier` | 220 MB |
| `inkwell` (Alpine, RID-specific) | 212 MB |
| `kitchen-sink` (Alpine, no SSR/Node) | 141 MB |

The single-app images include the ASP.NET runtime, ICU, time-zone data, the SSR runtime they use (Node for Inkwell,
CarParker and CarParkerReplicas; embedded V8 for TechLandier) and the full app plus frontend assets. The table above
predates the 1.13.2/10.0.16 upgrade. Rebuilt on 2026-12-09: `techlandier` is 510 MB (Ubuntu 24.04 + V8, no Node) and
`carparker` is 341 MB (Alpine 3.24, ASP.NET 10.0.16). KitchenSink is client-rendered, so its image installs neither
Node nor an SSR bundle.

## Why not Native AOT

The [Native AOT experiment](NATIVE_AOT_2026_10_22.md) found blockers in these full applications:

- Inkwell needs an EF Core compiled model before the native executable can start.
- CarParker fails while creating MongoDB enum serializers without native metadata.
- TechLandier fails in the ASP.NET Request Delegate Generator with `CS8639`.

Native AOT requires removing or reworking those paths. It is not a drop-in image-size switch for these samples, so
the Dockerfiles stay framework-dependent. A future AOT sample should start from a trimmed feature set and add the
required EF compiled model, Mongo serializer registration and Request Delegate Generator fixes.

## Invariant globalization

`InvariantGlobalization=true` is deliberately not set. CarParker and TechLandier format money and business hours in
named time zones, and Inkwell uses culture-aware formatting. Using invariant mode would remove ICU and reduce the
image, but it changes behavior. If a future sample only needs invariant formatting, set it in that project and drop
`icu-libs`/`tzdata` from its runtime stage.
