#!/usr/bin/env bash
# Linux counterpart of publish-all.ps1 for the Mongo samples: Vite client + SSR bundles, then a Release publish.
# Usage: publish-linux.sh [CarParker CarParkerReplicas ...]
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
out="$root/benchmarks/artifacts/vu"
mkdir -p "$out" "$root/benchmarks/vu-matrix/logs"
for name in "${@:-CarParker CarParkerReplicas}"; do
  for n in $name; do
    proj="$root/samples/$n/src/$n"
    echo "== $n =="
    (cd "$proj" && bun install --frozen-lockfile && bun --bun vite build && bun --bun vite build --ssr) >"$root/benchmarks/vu-matrix/logs/publish-$n-frontend.log" 2>&1
    rm -rf "$out/$n"
    dotnet publish "$proj/$n.csproj" -c Release -o "$out/$n" /p:UseAppHost=false >"$root/benchmarks/vu-matrix/logs/publish-$n-dotnet.log" 2>&1
    rm -rf "$out/$n/wwwroot/build" "$out/$n/ssr"
    cp -r "$proj/wwwroot/build" "$out/$n/wwwroot/build"
    cp -r "$proj/ssr" "$out/$n/ssr"
  done
done
echo done
