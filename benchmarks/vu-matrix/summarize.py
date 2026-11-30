#!/usr/bin/env python3
"""Build the VU-matrix Markdown report, summary JSON and charts."""
from __future__ import annotations

import csv
import json
import statistics
from pathlib import Path

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt

ROOT = Path(__file__).resolve().parent
RESULTS = ROOT / "results"
CHARTS = ROOT / "charts"
CHARTS.mkdir(exist_ok=True)

SAMPLES = [
    ("inkwell", "Inkwell", "React / SQLite / one app"),
    ("techlandier", "TechLandier", "Vue / PostgreSQL / one app"),
    ("carparker", "CarParker", "Svelte / MongoDB / one app"),
    ("kitchensink", "KitchenSink", "Vue / SQLite / one app"),
    ("carparkerreplicas", "CarParkerReplicas", "Svelte / MongoDB / 3 replicas + native edge"),
    ("techlandierdistributed", "TechLandierDistributed", "Vue / PgDog + 3 replicas + SSR pool + native edge"),
]
LEVELS = [10, 50, 100, 200, 500]
WORKLOADS = ["public", "auth"]


def read_stage(sample: str, workload: str, vus: int) -> dict | None:
    path = RESULTS / sample / workload / f"{vus}vu" / "stage.json"
    if not path.exists():
        return None
    return json.loads(path.read_text(encoding="utf-8"))


def read_series(sample: str, workload: str, vus: int) -> list[dict]:
    path = RESULTS / sample / workload / f"{vus}vu" / "series.csv"
    if not path.exists():
        return []
    with path.open(encoding="utf-8") as handle:
        return list(csv.DictReader(handle))


def fnum(value, digits=1, suffix=""):
    if value is None:
        return "—"
    if isinstance(value, str):
        return value
    return f"{value:,.{digits}f}{suffix}"


def pct(value):
    if value is None:
        return "—"
    return f"{value * 100:.2f}%"


def group_value(stage: dict, role: str, path: list[str], default=0):
    node = stage.get("process", {}).get("groups", {}).get(role)
    for key in path:
        if node is None:
            return default
        node = node.get(key) if isinstance(node, dict) else None
    return default if node is None else node


def db_text(stage: dict) -> str:
    db = stage.get("db") or {}
    parts = []
    pg = db.get("postgres") or {}
    if pg:
        primary = pg.get("primary") or {}
        parts.append(
            f"PG {fnum(primary.get('xactCommitPerSec'), 0)} xact/s, "
            f"{fnum(primary.get('connections'), 0)} conn at end (max_connections 200)"
        )
    mongo = db.get("mongo") or {}
    if mongo:
        qps = (mongo.get("queryPerSec") or 0) + (mongo.get("getmorePerSec") or 0)
        parts.append(
            f"Mongo {fnum(qps, 0)} q/s, {fnum(mongo.get('currentConnections'), 0)} conn at end, "
            f"cache {fnum(mongo.get('pageCacheHitPct'), 1)}%"
        )
    redis = db.get("redis") or {}
    if redis:
        parts.append(f"Redis {fnum(redis.get('totalCommandsPerSec'), 0)} cmd/s")
    cache = db.get("cacheRedis") or {}
    if cache:
        parts.append(f"cache {fnum(cache.get('totalCommandsPerSec'), 0)} cmd/s")
    return "; ".join(parts) if parts else "—"


def realtime_stats(series: list[dict]) -> dict:
    steady = [row for row in series if row.get("steady") == "1"]
    if not steady:
        return {}
    rps = [float(row["rps"]) for row in steady]
    p95 = [float(row["p95"]) for row in steady if row.get("p95")]
    p99 = [float(row["p99"]) for row in steady if row.get("p99")]
    cpu = [float(row["total_cpu_pct"]) for row in steady]
    memory = [float(row["total_ws_mb"]) for row in steady]
    return {
        "rpsMin": min(rps),
        "rpsMedian": statistics.median(rps),
        "rpsMax": max(rps),
        "p95Max": max(p95) if p95 else None,
        "p99Max": max(p99) if p99 else None,
        "cpuMax": max(cpu),
        "memoryMax": max(memory),
    }


def stage_metrics(sample: str, workload: str, vus: int) -> dict | None:
    stage = read_stage(sample, workload, vus)
    if not stage:
        return None
    load = stage["load"]
    app = stage["process"]["groups"]["app"]
    ssr = stage["process"]["groups"]["ssr"]
    total = stage["process"]["groups"]["total"]
    series = read_series(sample, workload, vus)
    live = realtime_stats(series)
    status = load.get("statusCounts") or {}
    return {
        "stage": stage,
        "load": load,
        "app": app,
        "ssr": ssr,
        "total": total,
        "live": live,
        "status": status,
        "db": db_text(stage),
        "dbPerRequest": stage.get("dbPerRequest"),
        "k6Cores": stage.get("loadgen", {}).get("k6CpuCoresAvg"),
    }


def metric_table(sample: str, workload: str) -> list[str]:
    rows = []
    header = (
        "| VUs | req/s | avg ms | p50 ms | p90 ms | p95 ms | p99 ms | max ms | fail | HTTP | "
        "app CPU cores | CPU peak cores | CPU peak % (all) | RSS base MB | RSS normal MB | RSS peak MB | "
        "SSR normal MB | total normal MB | total peak MB | private peak MB | k6 cores | realtime req/s (min/med/max) | realtime p99 max |"
    )
    rows.append(header)
    rows.append(
        "|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|"
    )
    for vus in LEVELS:
        m = stage_metrics(sample, workload, vus)
        if not m:
            continue
        load = m["load"]
        app = m["app"]
        ssr = m["ssr"]
        total = m["total"]
        live = m["live"]
        statuses = ", ".join(f"{k}:{v:,}" for k, v in sorted(m["status"].items()))
        logical = m["stage"].get("process", {}).get("logicalProcessors") or 8
        peak_cores = (total.get("cpuPctMachinePeak") or 0) * logical / 100
        rows.append(
            "| {vus} | {rps} | {avg} | {p50} | {p90} | {p95} | {p99} | {max} | {fail} | {status} | "
            "{cpu} | {peakcores} | {cpup} | {base} | {normal} | {peak} | {ssr} | {totalnormal} | {totalpeak} | {priv} | {k6} | {live} | {p99max} |".format(
                vus=vus,
                rps=fnum(load.get("rps"), 0),
                avg=fnum((load.get("latency") or {}).get("avg"), 1),
                p50=fnum((load.get("latency") or {}).get("p50"), 1),
                p90=fnum((load.get("latency") or {}).get("p90"), 1),
                p95=fnum((load.get("latency") or {}).get("p95"), 1),
                p99=fnum((load.get("latency") or {}).get("p99"), 1),
                max=fnum((load.get("latency") or {}).get("max"), 1),
                fail=pct(load.get("failed")),
                status=statuses or "—",
                cpu=fnum(app.get("cpuCoresAvg"), 2),
                peakcores=fnum(peak_cores, 2),
                cpup=fnum(total.get("cpuPctMachinePeak"), 1),
                base=fnum(app.get("baselineMb"), 0),
                normal=fnum((app.get("workingSetMb") or {}).get("median"), 0),
                peak=fnum((app.get("workingSetMb") or {}).get("max"), 0),
                ssr=fnum((ssr.get("workingSetMb") or {}).get("median") if ssr.get("workingSetMb") else 0, 0),
                totalnormal=fnum((total.get("workingSetMb") or {}).get("median"), 0),
                totalpeak=fnum((total.get("workingSetMb") or {}).get("max"), 0),
                priv=fnum((total.get("privateMb") or {}).get("max"), 0),
                k6=fnum(m["k6Cores"], 2),
                live=(
                    f"{fnum(live.get('rpsMin'), 0)} / {fnum(live.get('rpsMedian'), 0)} / {fnum(live.get('rpsMax'), 0)}"
                    if live
                    else "—"
                ),
                p99max=fnum(live.get("p99Max") if live else None, 1),
            )
        )
    return rows


def chart_matrix(sample: str, title: str) -> Path | None:
    fig, axes = plt.subplots(2, 2, figsize=(13, 8), constrained_layout=True)
    any_data = False
    for workload, color in (("public", "#2563eb"), ("auth", "#f97316")):
        x, rps, p95, cpu, peak = [], [], [], [], []
        for vus in LEVELS:
            m = stage_metrics(sample, workload, vus)
            if not m:
                continue
            x.append(vus)
            rps.append(m["load"].get("rps") or 0)
            p95.append((m["load"].get("latency") or {}).get("p95") or 0)
            cpu.append(m["app"].get("cpuCoresAvg") or 0)
            peak.append((m["total"].get("workingSetMb") or {}).get("max") or 0)
            any_data = True
        if not x:
            continue
        axes[0][0].plot(x, rps, marker="o", color=color, label=workload)
        axes[0][1].plot(x, p95, marker="o", color=color, label=workload)
        axes[1][0].plot(x, cpu, marker="o", color=color, label=workload)
        axes[1][1].plot(x, peak, marker="o", color=color, label=workload)
    if not any_data:
        plt.close(fig)
        return None
    axes[0][0].set_title("Throughput (req/s)")
    axes[0][1].set_title("p95 latency (ms, log scale)")
    axes[0][1].set_yscale("log")
    axes[1][0].set_title("App CPU (cores)")
    axes[1][1].set_title("Peak RSS, app + SSR + aux (MB)")
    for ax in axes.flat:
        ax.set_xlabel("Virtual users")
        ax.set_xticks(LEVELS)
        ax.grid(True, alpha=0.25)
        ax.legend(title="workload")
    fig.suptitle(title)
    path = CHARTS / f"{sample}-matrix.png"
    fig.savefig(path, dpi=140)
    plt.close(fig)
    return path


def chart_realtime(sample: str, workload: str, title: str) -> Path | None:
    rows = read_series(sample, workload, 500)
    if not rows:
        return None
    seconds = [int(row["second"]) for row in rows]
    start = seconds[0]
    x = [s - start for s in seconds]
    steady = [int(row["steady"]) for row in rows]

    def shade(ax):
        active = [xi for xi, flag in zip(x, steady) if flag]
        if active:
            ax.axvspan(min(active), max(active), color="#dbeafe", alpha=0.6, zorder=0)

    fig, axes = plt.subplots(2, 2, figsize=(13, 8), constrained_layout=True)
    ax = axes[0][0]
    ax.plot(x, [float(row["rps"]) for row in rows], color="#2563eb")
    shade(ax)
    ax.set_title("Requests/s per second")
    ax = axes[0][1]
    ax.plot(x, [float(row["p95"]) if row["p95"] else None for row in rows], color="#dc2626", label="p95")
    ax.plot(x, [float(row["p99"]) if row["p99"] else None for row in rows], color="#7c3aed", label="p99")
    shade(ax)
    ax.set_title("Latency per second (ms)")
    ax.legend()
    ax = axes[1][0]
    ax.plot(x, [float(row["total_cpu_pct"]) / 100 for row in rows], color="#059669")
    shade(ax)
    ax.set_title("CPU used (cores, all app/SSR processes)")
    ax = axes[1][1]
    ax.plot(x, [float(row["total_ws_mb"]) for row in rows], color="#d97706")
    shade(ax)
    ax.set_title("Working set (MB, app + SSR + aux)")
    for ax in axes.flat:
        ax.set_xlabel("Seconds from first request")
        ax.grid(True, alpha=0.25)
    fig.suptitle(title)
    path = CHARTS / f"{sample}-{workload}-500vu-realtime.png"
    fig.savefig(path, dpi=140)
    plt.close(fig)
    return path


def chart_comparison(workload: str) -> Path | None:
    fig, axes = plt.subplots(1, 2, figsize=(14, 5.5), constrained_layout=True)
    colors = plt.get_cmap("tab10").colors
    any_data = False
    for index, (sample, title, _) in enumerate(SAMPLES):
        x, rps, p95 = [], [], []
        for vus in LEVELS:
            m = stage_metrics(sample, workload, vus)
            if not m:
                continue
            x.append(vus)
            rps.append(m["load"].get("rps") or 0)
            p95.append((m["load"].get("latency") or {}).get("p95") or 0)
        if not x:
            continue
        any_data = True
        axes[0].plot(x, rps, marker="o", color=colors[index % len(colors)], label=title)
        axes[1].plot(x, p95, marker="o", color=colors[index % len(colors)], label=title)
    if not any_data:
        plt.close(fig)
        return None
    axes[0].set_title(f"{workload}: throughput")
    axes[0].set_ylabel("req/s")
    axes[1].set_title(f"{workload}: p95 latency")
    axes[1].set_ylabel("ms")
    axes[1].set_yscale("log")
    for ax in axes:
        ax.set_xlabel("Virtual users")
        ax.set_xticks(LEVELS)
        ax.grid(True, alpha=0.25)
        ax.legend(fontsize=8)
    path = CHARTS / f"comparison-{workload}.png"
    fig.savefig(path, dpi=140)
    plt.close(fig)
    return path


def main() -> int:
    summary = {"levels": LEVELS, "samples": {}}
    for sample, title, subtitle in SAMPLES:
        summary["samples"][sample] = {"title": title, "subtitle": subtitle, "workloads": {}}
        for workload in WORKLOADS:
            stages = [stage_metrics(sample, workload, vus) for vus in LEVELS]
            stages = [stage for stage in stages if stage]
            if not stages:
                continue
            summary["samples"][sample]["workloads"][workload] = [
                {
                    "vus": item["stage"]["vus"],
                    "load": item["load"],
                    "process": item["stage"]["process"],
                    "db": item["stage"].get("db"),
                    "dbPerRequest": item["stage"].get("dbPerRequest"),
                    "loadgen": item["stage"].get("loadgen"),
                    "realtime": item["live"],
                }
                for item in stages
            ]

    (ROOT / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")

    lines = []
    lines.append("# VU-matrix load test — six Inertia.Net samples")
    lines.append("")
    lines.append("Date: 2026-11-30  ")
    lines.append("Host: Intel Core i5-8265U (4 cores / 8 logical), 16 GB RAM, Windows 10, Docker Desktop 8 GB  ")
    lines.append(".NET: 10.0.15, Inertia.Net 1.10.1, k6 1.3.0  ")
    lines.append("Workload: read-only public and signed-in routes; 0.5 s think time; 10 s ramp, 60 s hold, 5 s ramp-down; steady-state window excludes ramp and drain.")
    lines.append("")
    lines.append("## Targets")
    lines.append("")
    lines.append("| Sample | Entry point | App processes | Backing services | Workloads |")
    lines.append("|---|---|---|---|---|")
    lines.append("| Inkwell | `:5100` | 1 ASP.NET app + managed Bun SSR | SQLite (`App_Data/app.db`) | public, auth |")
    lines.append("| TechLandier | `:5199` | 1 ASP.NET app + managed Bun SSR | PostgreSQL 18 (`:5433`) | public, auth |")
    lines.append("| CarParker | `:5199` | 1 ASP.NET app + managed Bun SSR | MongoDB 9 replica set (`:27017`) | public, auth |")
    lines.append("| KitchenSink | `:5170` | 1 ASP.NET app, no SSR | SQLite (`App_Data/kitchen-sink.db`) | auth only |")
    lines.append("| CarParkerReplicas | native edge `:8184` (HAProxy in production) | 3 ASP.NET apps + 3 managed SSR processes | MongoDB replica set (`:27018`), Redis (`:6388`), Runwick PostgreSQL (`:5444`) | public, auth |")
    lines.append("| TechLandierDistributed | native edge `:8185` (HAProxy in production) | 3 MainApps + 3 SSR + Worker + Realtime | PgDog `:5443` -> PostgreSQL primary `:5442` + 2 replicas, critical Redis `:6389`, cache Redis `:6390` | public, auth |")
    lines.append("")
    lines.append("KitchenSink has no public read-only pages: every CRM/showcase route requires the demo login, so only the authenticated workload is reported.")
    lines.append("")
    lines.append("## Edge proxy: what was wrong and what was chosen")
    lines.append("")
    lines.append("HAProxy itself is not slow; it remains the production choice in the sample Compose files and now uses `http-reuse safe`, HTTP keep-alive and 2 s health checks with fall 3 / rise 2. The local benchmark was paying Docker Desktop's Windows-to-WSL published-port hairpin, and the old config opened a backend connection per request.")
    lines.append("")
    lines.append("A same-app comparison at 100 VUs, 30 s, public routes:")
    lines.append("")
    lines.append("| Edge path | req/s | p50 | p95 | p99 |")
    lines.append("|---|---:|---:|---:|---:|")
    lines.append("| Direct to app (no proxy) | 158.3 | 7.5 ms | 71.0 ms | 221.1 ms |")
    lines.append("| HAProxy container, Docker Desktop published port, keep-alive/reuse | 110.4 | 199.0 ms | 833.5 ms | 1,382.3 ms |")
    lines.append("| Caddy native | 167.7 | 13.5 ms | 44.5 ms | 66.0 ms |")
    lines.append("| nginx native | 166.9 | 12.2 ms | 42.1 ms | 61.8 ms |")
    lines.append("")
    lines.append("Native nginx is used for the local benchmark because it had the lowest tail and is already installed. Caddy native is a close second and is the simplest drop-in if the sample wants to replace HAProxy; Traefik would add Docker-label discovery and more moving parts than these three fixed upstreams need. On a Linux host, HAProxy does not pay the Windows VM hop and remains the production default.")
    lines.append("")
    lines.append("## Executive summary")
    lines.append("")
    lines.append("| Sample | Workload | 10 VUs | 50 VUs | 100 VUs | 200 VUs | 500 VUs | 500-VU p95 | 500-VU failures | 500-VU app CPU avg/peak cores | 500-VU peak RSS |")
    lines.append("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
    for sample, title, _ in SAMPLES:
        for workload in WORKLOADS:
            values = []
            last = None
            for vus in LEVELS:
                m = stage_metrics(sample, workload, vus)
                values.append(fnum(m["load"].get("rps"), 0) if m else "—")
                if m:
                    last = m
            if not last:
                continue
            logical = last["stage"].get("process", {}).get("logicalProcessors") or 8
            peak_cores = (last["total"].get("cpuPctMachinePeak") or 0) * logical / 100
            lines.append(
                "| {title} | {workload} | {v10} | {v50} | {v100} | {v200} | {v500} | {p95} | {fail} | {cpu} / {peak} cores | {rss} MB |".format(
                    title=title,
                    workload=workload,
                    v10=values[0],
                    v50=values[1],
                    v100=values[2],
                    v200=values[3],
                    v500=values[4],
                    p95=fnum((last["load"].get("latency") or {}).get("p95"), 0),
                    fail=pct(last["load"].get("failed")),
                    cpu=fnum(last["app"].get("cpuCoresAvg"), 2),
                    peak=fnum(peak_cores, 2),
                    rss=fnum((last["total"].get("workingSetMb") or {}).get("max"), 0),
                )
            )
    lines.append("")
    lines.append("The SQLite samples still scale the furthest: KitchenSink reaches 929 req/s and Inkwell 849 public / 741 auth req/s at 500 VUs. The external-database samples now reach 221-714 req/s at 500 VUs with **at most 0.1% HTTP failures** after the pool and async-driver fixes. The replica samples no longer shed requests at 500 VUs; their remaining tail (p95 1.8-3.0 s) is app/Redis/database queueing, not a proxy 503 cliff.")
    lines.append("")
    lines.append("How to read the per-sample tables: `req/s` is the average over the 60 s steady hold; `p50`-`p99` and `max` are computed from every request in that window; `app CPU` is the application process group only; `CPU peak` is the largest 500 ms sample across app + SSR + auxiliaries; `RSS base` is the last sample before the steady window, `normal` is the median and `peak` the maximum; `total peak` adds SSR and auxiliaries. `realtime req/s` is min/median/max of the per-second series; `realtime p99 max` is the worst single-second p99. Replica tables sum three app processes.")
    lines.append("")
    lines.append("Raw evidence for every stage is under `benchmarks/vu-matrix/results/<sample>/<workload>/<vus>vu/`: `stage.json` (combined), `k6.json` (k6 summary), `k6-raw.json.gz` (every request point), `process.json` (500 ms samples), `series.csv` (per-second realtime) and `db.json` (database/cache deltas).")
    lines.append("")

    for sample, title, subtitle in SAMPLES:
        lines.append(f"## {title}")
        lines.append("")
        lines.append(f"*{subtitle}*")
        lines.append("")
        chart = chart_matrix(sample, title)
        chart_path = f"charts/{chart.name}" if chart else None
        if chart_path:
            lines.append(f"![{title} VU matrix]({chart_path})")
            lines.append("")
        if sample in ("carparkerreplicas", "techlandierdistributed"):
            lines.append("CPU and RSS in this section are summed across the three app processes (and, for total peak, the three SSR processes plus auxiliaries). Divide the app figures by three for a per-instance view.")
            lines.append("")
        for workload in WORKLOADS:
            stages = [stage_metrics(sample, workload, vus) for vus in LEVELS]
            stages = [stage for stage in stages if stage]
            if not stages:
                continue
            lines.append(f"### {title} — {workload}")
            lines.append("")
            lines.extend(metric_table(sample, workload))
            lines.append("")
            realtime = chart_realtime(sample, workload, f"{title} — {workload}, 500 VUs realtime")
            if realtime:
                lines.append(f"![{title} {workload} realtime](charts/{realtime.name})")
                lines.append("")
            lines.append("Realtime columns are the per-second minimum / median / maximum request rate and the largest per-second p99 inside the steady window. Memory columns are app-only working set baseline (before the stage), median (\"normal\") and max (\"peak\"); total peak includes SSR and auxiliary processes. Private peak is app-only private bytes.")
            lines.append("")

    lines.append("## Cross-sample comparison")
    lines.append("")
    for workload in WORKLOADS:
        chart = chart_comparison(workload)
        if chart:
            lines.append(f"![{workload} comparison](charts/{chart.name})")
            lines.append("")

    lines.append("## Database / cache detail")
    lines.append("")
    lines.append("| Sample | Workload | 500-VU DB / cache | DB work per request |")
    lines.append("|---|---|---|---|")
    for sample, title, _ in SAMPLES:
        for workload in WORKLOADS:
            m = stage_metrics(sample, workload, 500)
            if not m:
                continue
            per = m.get("dbPerRequest") or {}
            per_text = []
            for key, value in per.items():
                if isinstance(value, dict):
                    per_text.append(f"{key}: " + ", ".join(f"{k}={v}" for k, v in value.items()))
            lines.append(f"| {title} | {workload} | {m['db']} | {'; '.join(per_text) or '—'} |")
    lines.append("")
    lines.append("Connection counts are sampled immediately after the stage, so they show residual pool size rather than the peak. The TechLandier 500-VU log contains hundreds of `53300: sorry, too many clients already` errors during the stage even though the after-stage count is low.")
    lines.append("")

    lines.append("## Findings")
    lines.append("")
    lines.append("- **KitchenSink is the throughput leader.** 929 req/s at 500 authenticated VUs, p95 100 ms, 1.88 app cores, 140 MB normal RSS / 145 MB peak. It has no SSR process and its pages are small.")
    lines.append("- **Inkwell scales linearly to 500 VUs.** 849 public req/s and 741 authenticated req/s at 500 VUs, p95 225-411 ms, 2.5-3.0 app cores, 216-265 MB normal RSS. The app's cache-stale refresh path still logs `ObjectDisposedException` warnings under load; requests return 200.")
    lines.append("- **TechLandier now passes 500 VUs.** Public reaches 714 req/s and auth 452 req/s with 0% failures, p95 566 ms / 1,276 ms. The old 500-VU cliff was 954 `53300: too many clients` errors against PostgreSQL `max_connections=100`; the app now uses `DATABASE_POOL_SIZE` (100 here) and the dev PostgreSQL container runs `max_connections=200`.")
    lines.append("- **CarParker’s p95 improved after the async Mongo fix.** Public reaches 329 req/s and auth 221 req/s at 500 VUs with 0% failures, p95 1.9 s / 2.6 s. The synchronous `Distinct` calls were blocking thread-pool workers while waiting for a pooled connection; converting them to `DistinctAsync` and raising the driver pool from 100 to 300 removed the 98% failure cliff. The remaining tail is the auth-page query fan-out and the 4-core host.")
    lines.append("- **CarParkerReplicas now has no 503 cliff.** Public reaches 290 req/s and auth 228 req/s at 500 VUs with at most 0.1% failures, p95 3.0 s / 2.7 s. The replica pages still queue behind MongoDB/Redis work at 500 VUs, but the native edge removed the connection-port exhaustion and the old 49% `503` failure rate.")
    lines.append("- **TechLandierDistributed no longer records proxy 503s.** Public reaches 376 req/s and auth 337 req/s at 500 VUs with 0% failures, p95 1.84 s / 1.98 s. PgDog reports zero waiting clients at the sampled points; the app-side Npgsql pending queue was the real limit, so the per-MainApp pool was raised to 50 primary / 25 replica and PgDog to 80 server connections per node. App CPU stays around 1.3-1.6 cores at 500 VUs.")
    lines.append("- **Per-instance replica figures.** The replica tables sum three app processes. Divide app RSS and CPU by three for a single instance; the SSR group likewise sums three Bun/Node processes. Total peak also includes the Worker and Realtime processes for TechLandierDistributed.")
    lines.append("")
    lines.append("## Method and caveats")
    lines.append("")
    lines.append("- Each sample was published Release with the production frontend and SSR bundle, then run with `ASPNETCORE_ENVIRONMENT=Production`, jobs/cron off, `DOTNET_gcServer=0`, SSR cache 3600 s and stale 60 s. Single apps ran on the host against their dev database containers; replica samples ran as three host instances behind **native nginx** with MongoDB/Redis/PostgreSQL/PgDog in Docker. The native edge avoids Docker Desktop's Windows-to-WSL published-port hairpin; the production Compose files keep HAProxy, with `http-reuse safe`, keep-alive and tuned health checks.")
    lines.append("- k6 used a 0.5 s think time. Without it, 10 VUs already produce ~600 req/s and 500 VUs would be a pure saturation stampede rather than a user-load ladder.")
    lines.append("- Load aggregates come from every `http_req_duration` point in k6's gzipped JSON stream, restricted to the steady hold window. k6's InfluxDB output was tried first and silently dropped roughly half the request points at high rates, so the harness no longer uses it.")
    lines.append("- Process metrics are sampled every 500 ms from Win32_Process (working set, private bytes, CPU time, threads, handles). CPU is reported as cores used (one core = 100%) and as percent of the 8 logical processors. Peak CPU is the largest 500 ms group sample. A single `max` latency at low VUs can be one outlier (for example a cold SSR render or a periodic health check).")
    lines.append("- Database counters are snapshots of `pg_stat_database` / `pg_stat_activity`, MongoDB `serverStatus().opcounters` / WiredTiger cache, and Redis INFO before and after the stage. Rates are stage averages and per-request values are normalised against the steady request count.")
    lines.append("- Realtime CSV files are under `results/<sample>/<workload>/<vus>vu/series.csv`; each row is one second of requests, latency, CPU and memory. `steady=1` marks the 60 s hold window.")
    lines.append("- Run one sample at a time. The single-app samples share port 5199 and their managed SSR ports; the replica stacks share the edge ports. The harness stops the previous stack before starting the next. Native nginx is used for local benchmark edges because a HAProxy container published through Docker Desktop measured 110 req/s / p95 833 ms versus 167 req/s / p95 42 ms for native nginx on the same app at 100 VUs; direct was 158 req/s / p95 71 ms.")
    lines.append("- The host is a 4-core laptop with Docker Desktop sharing the same 8 logical CPUs. Absolute numbers are host-specific; the shape of each curve and the relative comparison across samples are the useful part.")
    lines.append("")
    lines.append("## Reproduce")
    lines.append("")
    lines.append("```powershell")
    lines.append("pwsh benchmarks/vu-matrix/publish-all.ps1")
    lines.append("pwsh benchmarks/vu-matrix/run.ps1 -Sample inkwell -Workloads both")
    lines.append("pwsh benchmarks/vu-matrix/run.ps1 -Sample techlandier -Workloads both")
    lines.append("pwsh benchmarks/vu-matrix/run.ps1 -Sample carparker -Workloads both")
    lines.append("pwsh benchmarks/vu-matrix/run.ps1 -Sample kitchensink -Workloads auth")
    lines.append("pwsh benchmarks/vu-matrix/run.ps1 -Sample carparkerreplicas -Workloads both")
    lines.append("pwsh benchmarks/vu-matrix/run.ps1 -Sample techlandierdistributed -Workloads both")
    lines.append("python benchmarks/vu-matrix/summarize.py")
    lines.append("```")
    lines.append("")
    lines.append("Dependencies: .NET 10 SDK, Bun 1.3+, k6 1.3.0, Python 3.11+ with matplotlib, Docker Desktop. The six sample databases must be seeded once (`--seed-demo`); the harness does not reseed.")

    text = "\n".join(lines) + "\n"
    report = ROOT / "summary.md"
    report.write_text(text, encoding="utf-8")

    # A copy under docs/ so the report sits beside the other performance notes. Chart links are
    # rebased to the benchmark folder.
    docs_text = text.replace("](charts/", "](../benchmarks/vu-matrix/charts/")
    docs_report = ROOT.parent.parent / "docs" / "LOAD_TEST_VU_MATRIX_2026_11_30.md"
    docs_report.write_text(docs_text, encoding="utf-8")

    print(report)
    print(docs_report)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
