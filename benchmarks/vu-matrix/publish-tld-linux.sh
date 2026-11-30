#!/usr/bin/env bash
# Linux counterpart of the TechLandierDistributed block in publish-all.ps1: Vite client + SSR bundles, then MainApp/Worker/Realtime publishes.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
out="$root/benchmarks/artifacts/vu/TechLandierDistributed"
logs="$root/benchmarks/vu-matrix/logs"; mkdir -p "$logs"
proj="$root/samples/TechLandierDistributed/apps/MainApp"
(cd "$proj" && bun install --frozen-lockfile && bun --bun vite build && bun --bun vite build --ssr) >"$logs/publish-TLD-frontend.log" 2>&1
rm -rf "$out"
for app in MainApp Worker Realtime; do
  dotnet publish "$root/samples/TechLandierDistributed/apps/$app/TechLandierDistributed.$app.csproj" -c Release -o "$out/$app" /p:UseAppHost=false >"$logs/publish-TLD-$app.log" 2>&1
done
rm -rf "$out/MainApp/wwwroot/build" "$out/MainApp/ssr"
cp -r "$proj/wwwroot/build" "$out/MainApp/wwwroot/build"
cp -r "$proj/ssr" "$out/MainApp/ssr"
echo done
