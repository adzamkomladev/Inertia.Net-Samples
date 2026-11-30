#!/usr/bin/env python3
"""Whole-stack resource monitor for the Linux benchmark runner.

One sample per second of:
  * every named host process group (web app replicas, SSR servers, worker, realtime, nginx, k6): CPU cores and RSS, from /proc;
  * every named Docker container (Postgres primary/replicas, PgDog, Redis, MongoDB): CPU cores, memory and anonymous memory,
    from the container's cgroup (no `docker stats` round trip);
  * the host: busy and iowait CPU %, available memory, load average.
A slower probe thread (every 2 s) records what queue depth and connection counts look like: PgDog pools (clients waiting,
server connections active/idle, longest wait), Postgres connections per node, Redis ops/s and memory.

`summarize` reduces the rows inside the steady window to mean/peak per series, so a report can answer "where did the CPU and
memory go" for every component at each load level.
"""
from __future__ import annotations

import os
import statistics
import subprocess
import threading
import time
from pathlib import Path
from typing import Callable

TICK = os.sysconf("SC_CLK_TCK")
PAGE = os.sysconf("SC_PAGE_SIZE")


def _proc_cpu_rss(pid: int) -> tuple[float, float] | None:
    try:
        fields = Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()
        cpu = (int(fields[11]) + int(fields[12])) / TICK
        rss = int(Path(f"/proc/{pid}/statm").read_text().split()[1]) * PAGE / 1048576
        return cpu, rss
    except (OSError, IndexError, ValueError):
        return None


def _host_cpu() -> tuple[float, float, float]:
    """(total jiffies, busy jiffies, iowait jiffies) from /proc/stat."""
    parts = [int(x) for x in Path("/proc/stat").read_text().splitlines()[0].split()[1:]]
    idle = parts[3] + parts[4]
    total = sum(parts[:8])
    return total, total - idle, parts[4]


def _mem_available_mb() -> float:
    for line in Path("/proc/meminfo").read_text().splitlines():
        if line.startswith("MemAvailable:"):
            return int(line.split()[1]) / 1024
    return 0.0


class Cgroup:
    def __init__(self, name: str):
        self.name = name
        cid = subprocess.run(["docker", "inspect", "--format", "{{.Id}}", name], capture_output=True, text=True).stdout.strip()
        self.path: Path | None = None
        for candidate in (f"/sys/fs/cgroup/system.slice/docker-{cid}.scope", f"/sys/fs/cgroup/docker/{cid}"):
            if cid and Path(candidate).is_dir():
                self.path = Path(candidate)
                break

    def read(self) -> tuple[float, float, float] | None:
        """(cpu seconds, memory MB, anonymous memory MB)."""
        if self.path is None:
            return None
        try:
            usec = next(int(l.split()[1]) for l in (self.path / "cpu.stat").read_text().splitlines() if l.startswith("usage_usec"))
            mem = int((self.path / "memory.current").read_text()) / 1048576
            anon = next((int(l.split()[1]) for l in (self.path / "memory.stat").read_text().splitlines() if l.startswith("anon ")), 0) / 1048576
            return usec / 1e6, mem, anon
        except (OSError, StopIteration, ValueError):
            return None


class Monitor:
    def __init__(self, procs: dict[str, list[int]], containers: list[str], probes: dict[str, Callable[[], dict]] | None = None):
        self.procs = procs
        self.cgroups = {name: Cgroup(name) for name in containers}
        self.probes = probes or {}
        self.rows: list[dict] = []
        self.slow: list[dict] = []
        self._stop = threading.Event()
        self._threads = [threading.Thread(target=self._fast, daemon=True), threading.Thread(target=self._slow, daemon=True)]

    def start(self) -> "Monitor":
        for t in self._threads:
            t.start()
        return self

    def stop(self) -> None:
        self._stop.set()
        for t in self._threads:
            t.join(timeout=10)

    def _fast(self) -> None:
        last_proc: dict[str, float] = {}
        last_cg: dict[str, float] = {}
        last_host = _host_cpu()
        last_t = time.time()
        while not self._stop.wait(1.0):
            now = time.time()
            dt = max(now - last_t, 1e-3)
            host = _host_cpu()
            d_total = max(host[0] - last_host[0], 1)
            row: dict = {
                "t": now,
                "host": {
                    "cpuBusyPct": round(100 * (host[1] - last_host[1]) / d_total, 1),
                    "iowaitPct": round(100 * (host[2] - last_host[2]) / d_total, 2),
                    "memAvailableMb": round(_mem_available_mb(), 0),
                    "load1": float(Path("/proc/loadavg").read_text().split()[0]),
                },
                "procs": {},
                "containers": {},
            }
            last_host, last_t = host, now
            for label, pids in self.procs.items():
                cpu = rss = 0.0
                for pid in pids:
                    r = _proc_cpu_rss(pid)
                    if r:
                        cpu += r[0]
                        rss += r[1]
                key = f"p:{label}"
                prev = last_proc.get(key)
                last_proc[key] = cpu
                if prev is not None:
                    row["procs"][label] = {"cores": round(max(cpu - prev, 0) / dt, 3), "rssMb": round(rss, 1)}
            for name, cg in self.cgroups.items():
                r = cg.read()
                if r:
                    prev = last_cg.get(name)
                    last_cg[name] = r[0]
                    if prev is not None:
                        row["containers"][name] = {"cores": round(max(r[0] - prev, 0) / dt, 3), "memMb": round(r[1], 1), "anonMb": round(r[2], 1)}
            self.rows.append(row)

    def _slow(self) -> None:
        while not self._stop.wait(2.0):
            sample: dict = {"t": time.time()}
            for name, probe in self.probes.items():
                try:
                    sample[name] = probe()
                except Exception as exc:  # a probe must never stop the benchmark
                    sample[name] = {"error": str(exc)[:80]}
            self.slow.append(sample)

    def window(self, start: float, end: float) -> tuple[list[dict], list[dict]]:
        return ([r for r in self.rows if start <= r["t"] <= end], [s for s in self.slow if start <= s["t"] <= end])


def _stats(values: list[float]) -> dict:
    return {"avg": round(statistics.fmean(values), 3), "max": round(max(values), 3)} if values else {"avg": None, "max": None}


def summarize(rows: list[dict], slow: list[dict]) -> dict:
    out: dict = {"seconds": len(rows), "host": {}, "procs": {}, "containers": {}, "probes": {}}
    for key in ("cpuBusyPct", "iowaitPct", "load1", "memAvailableMb"):
        out["host"][key] = _stats([r["host"][key] for r in rows])
    for label in sorted({l for r in rows for l in r["procs"]}):
        series = [r["procs"][label] for r in rows if label in r["procs"]]
        out["procs"][label] = {"cores": _stats([s["cores"] for s in series]), "rssMb": _stats([s["rssMb"] for s in series])}
    for name in sorted({n for r in rows for n in r["containers"]}):
        series = [r["containers"][name] for r in rows if name in r["containers"]]
        out["containers"][name] = {
            "cores": _stats([s["cores"] for s in series]),
            "memMb": _stats([s["memMb"] for s in series]),
            "anonMb": _stats([s["anonMb"] for s in series]),
        }
    for probe in sorted({k for s in slow for k in s if k != "t"}):
        samples = [s[probe] for s in slow if isinstance(s.get(probe), dict) and "error" not in s[probe]]
        keys = sorted({k for s in samples for k, v in s.items() if isinstance(v, (int, float))})
        out["probes"][probe] = {k: _stats([s[k] for s in samples if k in s]) for k in keys}
    return out
