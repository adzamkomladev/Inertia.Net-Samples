#!/usr/bin/env python3
"""Markdown report from a Linux run: load results plus where the CPU and memory went, per component and load level.

  python3 benchmarks/vu-matrix/monitor_report.py techlandierdistributed [> report.md]
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent


def short(name: str) -> str:
    return re.sub(r"-1$", "", name.replace("tld-bench-", "").replace("bench-", ""))


def load(path: Path) -> dict | None:
    return json.loads(path.read_text()) if path.exists() else None


def main(sample: str) -> None:
    root = HERE / "results" / sample
    for workload in ("public", "auth"):
        stages = sorted((d for d in (root / workload).glob("*vu") if (d / "stage.json").exists()), key=lambda d: int(d.name[:-2]))
        if not stages:
            continue
        print(f"\n## {sample} - {workload}\n")
        print("| VUs | req/s | p50 ms | p95 ms | p99 ms | fail | host CPU % | host iowait % | load1 |")
        print("|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
        monitors = {}
        for d in stages:
            st = json.loads((d / "stage.json").read_text())
            ld = st["load"]
            m = (load(d / "monitor.json") or {}).get("summary")
            monitors[int(d.name[:-2])] = m
            host = (m or {}).get("host", {})
            print(f"| {d.name[:-2]} | {ld['rps']:.0f} | {ld['latency'].get('p50', 0):.0f} | {ld['latency']['p95']:.0f} | {ld['latency']['p99']:.0f} | "
                  f"{ld['failed'] * 100:.2f}% | {host.get('cpuBusyPct', {}).get('avg')} | {host.get('iowaitPct', {}).get('avg')} | {host.get('load1', {}).get('avg')} |")

        procs = sorted({k for m in monitors.values() if m for k in m["procs"]})
        conts = sorted({k for m in monitors.values() if m for k in m["containers"]})
        for title, keys, field, getter in (
            ("CPU cores used (average over the steady window)", procs, "procs", lambda v: v["cores"]["avg"]),
            ("Resident memory MB (peak)", procs, "procs", lambda v: v["rssMb"]["max"]),
            ("Container CPU cores used (average)", conts, "containers", lambda v: v["cores"]["avg"]),
            ("Container memory MB (peak, includes page cache)", conts, "containers", lambda v: v["memMb"]["max"]),
        ):
            if not keys:
                continue
            print(f"\n**{title}**\n")
            print("| component | " + " | ".join(f"{v}" for v in monitors) + " |")
            print("|---|" + "---:|" * len(monitors))
            for k in keys:
                cells = []
                for v, m in monitors.items():
                    cell = (m or {}).get(field, {}).get(k)
                    cells.append("-" if cell is None else f"{getter(cell):g}")
                print(f"| {short(k)} | " + " | ".join(cells) + " |")

        probe_keys = {}
        for v, m in monitors.items():
            for probe, series in ((m or {}).get("probes") or {}).items():
                for key in series:
                    probe_keys.setdefault((probe, key), {})[v] = series[key]["max"]
        if probe_keys:
            print("\n**Queues and connections (peak over the steady window; PgDog `clWaiting` is the queue at PgDog)**\n")
            print("| metric | " + " | ".join(f"{v}" for v in monitors) + " |")
            print("|---|" + "---:|" * len(monitors))
            for (probe, key), by in sorted(probe_keys.items()):
                print(f"| {probe}.{key} | " + " | ".join("-" if by.get(v) is None else f"{by[v]:g}" for v in monitors) + " |")


if __name__ == "__main__":
    main(sys.argv[1])
