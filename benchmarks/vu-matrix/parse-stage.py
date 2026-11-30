#!/usr/bin/env python3
"""Combine the k6 JSON stream, the k6 summary and the 500 ms process sampler into one stage record.

Each stage ramps to the target VU count, holds it, then ramps down. The reported load and process
numbers are taken from the steady hold window (the ramp and ramp-down are kept in the realtime CSV
but excluded from the aggregates), which avoids the connection stampede at t=0 and the drain at the
end.

k6's gzipped JSON stream is used instead of InfluxDB: InfluxDB silently dropped roughly half of the
request points at high rates, while the JSON stream carries every point.
"""
from __future__ import annotations

import argparse
import csv
import gzip
import json
import math
import statistics
from datetime import datetime, timezone
from pathlib import Path

HTTP_DURATION_METRIC = "http_req_duration"


def parse_time(value: str) -> float:
    text = value.strip()
    if text.endswith("Z"):
        text = text[:-1] + "+00:00"
    if "." in text:
        head, tail = text.split(".", 1)
        # Keep at most six fractional digits; fromisoformat handles the rest on 3.11+ but this
        # also works on older runtimes.
        fraction = ""
        for char in tail:
            if char.isdigit():
                fraction += char
            else:
                break
        rest = tail[len(fraction):]
        text = f"{head}.{fraction[:6]}{rest}"
    return datetime.fromisoformat(text).timestamp()


def parse_at(value: str) -> float:
    return parse_time(value)


def percentile(values: list[float], pct: float) -> float | None:
    if not values:
        return None
    ordered = sorted(values)
    index = min(len(ordered) - 1, max(0, math.ceil(len(ordered) * pct / 100) - 1))
    return round(ordered[index], 3)


def latency_stats(values: list[float]) -> dict | None:
    if not values:
        return None
    return {
        "avg": round(statistics.fmean(values), 3),
        "min": round(min(values), 3),
        "p50": percentile(values, 50),
        "p90": percentile(values, 90),
        "p95": percentile(values, 95),
        "p99": percentile(values, 99),
        "max": round(max(values), 3),
    }


def memory_stats(values: list[float | None]) -> dict | None:
    clean = [float(v) for v in values if v is not None]
    if not clean:
        return None
    ordered = sorted(clean)
    median_index = len(ordered) // 2
    return {
        "min": round(min(clean), 2),
        "avg": round(statistics.fmean(clean), 2),
        "median": round(ordered[median_index], 2),
        "p95": round(percentile(clean, 95), 2),
        "max": round(max(clean), 2),
        "last": round(clean[-1], 2),
    }


def read_points(path: Path) -> list[tuple[float, float, str, str]]:
    points: list[tuple[float, float, str, str]] = []
    opener = gzip.open if path.suffix == ".gz" else open
    with opener(path, "rt", encoding="utf-8") as handle:
        for line in handle:
            if not line:
                continue
            try:
                item = json.loads(line)
            except json.JSONDecodeError:
                continue
            if item.get("type") != "Point" or item.get("metric") != HTTP_DURATION_METRIC:
                continue
            data = item.get("data") or {}
            tags = data.get("tags") or {}
            if tags.get("scenario") != "load":
                continue
            try:
                at = parse_time(data.get("time", ""))
                value = float(data.get("value") or 0)
            except (TypeError, ValueError):
                continue
            points.append(
                (
                    at,
                    value,
                    tags.get("route") or "",
                    (tags.get("status") or "0"),
                )
            )
    return points


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--raw", required=True)
    parser.add_argument("--summary", required=True)
    parser.add_argument("--process", required=True)
    parser.add_argument("--db", default="")
    parser.add_argument("--sample", required=True)
    parser.add_argument("--workload", required=True)
    parser.add_argument("--vus", type=int, required=True)
    parser.add_argument("--duration", type=int, required=True)
    parser.add_argument("--ramp-seconds", type=int, default=10)
    parser.add_argument("--out", required=True)
    parser.add_argument("--series", required=True)
    parser.add_argument("--k6-exit", type=int, default=0)
    parser.add_argument("--k6-cpu-seconds", default="")
    parser.add_argument("--k6-cpu-cores", default="")
    args = parser.parse_args()

    summary = json.loads(Path(args.summary).read_text(encoding="utf-8"))
    process = json.loads(Path(args.process).read_text(encoding="utf-8"))
    logical = int(process.get("logicalProcessors") or 8)

    points = read_points(Path(args.raw))
    if points:
        first_load = int(math.floor(min(p[0] for p in points)))
        last_load = int(math.floor(max(p[0] for p in points)))
    else:
        first_load = last_load = int(datetime.now(timezone.utc).timestamp())

    # Stable hold window: ramp up, one settling second, then the configured hold.
    steady_start = first_load + args.ramp_seconds + 1
    steady_end = steady_start + args.duration - 1
    if steady_end > last_load:
        steady_end = last_load
    if steady_start > steady_end:
        steady_start, steady_end = first_load, last_load
    steady_seconds = max(1, steady_end - steady_start + 1)

    steady_points = [
        p for p in points if steady_start <= int(math.floor(p[0])) <= steady_end
    ]
    steady_durations = [p[1] for p in steady_points]
    steady_status = {}
    for _, _, _, status in steady_points:
        steady_status[status] = steady_status.get(status, 0) + 1
    steady_failures = sum(
        count for status, count in steady_status.items() if not status.isdigit() or int(status) >= 400
    )

    route_points: dict[str, list[float]] = {}
    for _, value, route, _ in steady_points:
        if route:
            route_points.setdefault(route, []).append(value)
    routes = {
        route: {"count": len(values), **latency_stats(values)}
        for route, values in sorted(route_points.items())
    }

    if steady_durations:
        load = {
            "source": "k6-json-steady",
            "window": {
                "from": datetime.fromtimestamp(steady_start, timezone.utc).isoformat(),
                "to": datetime.fromtimestamp(steady_end, timezone.utc).isoformat(),
                "seconds": steady_seconds,
                "rampSeconds": args.ramp_seconds,
            },
            "requests": len(steady_durations),
            "rps": round(len(steady_durations) / steady_seconds, 2),
            "failed": round(steady_failures / len(steady_durations), 6),
            "failedCount": steady_failures,
            "statusCounts": steady_status,
            "checks": summary.get("checks"),
            "thinkTime": summary.get("thinkTime"),
            "latency": latency_stats(steady_durations),
            "routes": routes,
            "iterations": summary.get("iterations"),
            "droppedIterations": summary.get("droppedIterations"),
            "dataReceived": summary.get("dataReceived"),
            "summary": {
                "requests": summary.get("requests"),
                "rps": summary.get("rps"),
                "failed": summary.get("failed"),
                "latency": summary.get("latencyMs"),
            },
        }
    else:
        load = {
            "source": "k6-summary",
            "requests": summary.get("requests"),
            "iterations": summary.get("iterations"),
            "droppedIterations": summary.get("droppedIterations"),
            "rps": summary.get("rps"),
            "failed": summary.get("failed"),
            "checks": summary.get("checks"),
            "thinkTime": summary.get("thinkTime"),
            "latency": summary.get("latencyMs"),
            "routes": summary.get("routes"),
            "dataReceived": summary.get("dataReceived"),
            "statusCounts": {},
        }

    # Group process rows by second. The sampler records one timestamp per pass and the same `at`
    # for every pid, so summing per timestamp keeps replicas and the SSR process together.
    by_time: dict[str, dict] = {}
    for row in process.get("rows") or []:
        role = row.get("role")
        at = row.get("at")
        if not at or role not in ("app", "ssr", "aux"):
            continue
        entry = by_time.setdefault(
            at,
            {
                "epoch": parse_at(at),
                "app_ws": 0.0,
                "app_priv": 0.0,
                "app_cpu": 0.0,
                "ssr_ws": 0.0,
                "ssr_cpu": 0.0,
                "aux_ws": 0.0,
                "aux_cpu": 0.0,
            },
        )
        ws = float(row.get("workingSetMb") or 0)
        private = float(row.get("privateMb") or 0)
        cpu = float(row.get("cpuPctOneCore") or 0)
        entry[f"{role}_ws"] += ws
        entry[f"{role}_cpu"] += cpu
        if role == "app":
            entry["app_priv"] += private

    ordered_times = sorted(by_time.values(), key=lambda item: item["epoch"])

    def in_window(item: dict) -> bool:
        return steady_start <= item["epoch"] <= steady_end + 1

    def group_stats(key_ws: str, key_cpu: str) -> dict:
        window = [item for item in ordered_times if in_window(item)]
        pre = [item for item in ordered_times if item["epoch"] < steady_start]
        baseline = pre[-1] if pre else (window[0] if window else None)
        ws = [item[key_ws] for item in window]
        cpu = [item[key_cpu] for item in window]
        return {
            "baselineMb": round(baseline[key_ws], 2) if baseline else None,
            "workingSetMb": memory_stats(ws),
            "cpuPctOneCoreAvg": round(statistics.fmean(cpu), 2) if cpu else None,
            "cpuPctMachineAvg": round(statistics.fmean(cpu) / logical, 2) if cpu else None,
            "cpuCoresAvg": round(statistics.fmean(cpu) / 100, 3) if cpu else None,
            "cpuPctOneCorePeak": round(max(cpu), 2) if cpu else None,
            "cpuPctMachinePeak": round(max(cpu) / logical, 2) if cpu else None,
            "samples": len(window),
        }

    total_ws = [
        item["app_ws"] + item["ssr_ws"] + item["aux_ws"]
        for item in ordered_times
        if in_window(item)
    ]
    total_cpu = [
        item["app_cpu"] + item["ssr_cpu"] + item["aux_cpu"]
        for item in ordered_times
        if in_window(item)
    ]
    total_private = [item["app_priv"] for item in ordered_times if in_window(item)]
    total_pre = [item for item in ordered_times if item["epoch"] < steady_start]
    total_baseline = (
        total_pre[-1]["app_ws"] + total_pre[-1]["ssr_ws"] + total_pre[-1]["aux_ws"]
        if total_pre
        else (total_ws[0] if total_ws else None)
    )

    process_summary = {
        "window": {
            "from": datetime.fromtimestamp(steady_start, timezone.utc).isoformat(),
            "to": datetime.fromtimestamp(steady_end, timezone.utc).isoformat(),
            "seconds": steady_seconds,
        },
        "logicalProcessors": logical,
        "groups": {
            "app": group_stats("app_ws", "app_cpu"),
            "ssr": group_stats("ssr_ws", "ssr_cpu"),
            "aux": group_stats("aux_ws", "aux_cpu"),
            "total": {
                "baselineMb": round(total_baseline, 2) if total_baseline is not None else None,
                "workingSetMb": memory_stats(total_ws),
                "privateMb": memory_stats(total_private),
                "cpuPctOneCoreAvg": round(statistics.fmean(total_cpu), 2) if total_cpu else None,
                "cpuPctMachineAvg": round(statistics.fmean(total_cpu) / logical, 2)
                if total_cpu
                else None,
                "cpuCoresAvg": round(statistics.fmean(total_cpu) / 100, 3)
                if total_cpu
                else None,
                "cpuPctOneCorePeak": round(max(total_cpu), 2) if total_cpu else None,
                "cpuPctMachinePeak": round(max(total_cpu) / logical, 2)
                if total_cpu
                else None,
                "samples": len(total_ws),
            },
        },
    }

    # Realtime CSV: the full stage (ramp + hold + drain) with a flag for the steady window.
    per_second: dict[int, dict] = {}
    for second in range(first_load, last_load + 1):
        per_second[second] = {
            "second": second,
            "time": datetime.fromtimestamp(second, timezone.utc).isoformat(),
            "steady": 1 if steady_start <= second <= steady_end else 0,
            "reqs": 0,
            "rps": 0,
            "p50": None,
            "p95": None,
            "p99": None,
            "avg": None,
            "failures": 0,
            "app_ws_mb": 0.0,
            "app_private_mb": 0.0,
            "app_cpu_pct": 0.0,
            "ssr_ws_mb": 0.0,
            "ssr_cpu_pct": 0.0,
            "aux_ws_mb": 0.0,
            "aux_cpu_pct": 0.0,
            "total_ws_mb": 0.0,
            "total_cpu_pct": 0.0,
        }

    points_by_second: dict[int, list[tuple[float, float, str, str]]] = {}
    for point in points:
        points_by_second.setdefault(int(math.floor(point[0])), []).append(point)
    for second, bucket in points_by_second.items():
        if second not in per_second:
            continue
        durations = [p[1] for p in bucket]
        row = per_second[second]
        row["reqs"] = len(durations)
        row["rps"] = len(durations)
        row["p50"] = percentile(durations, 50)
        row["p95"] = percentile(durations, 95)
        row["p99"] = percentile(durations, 99)
        row["avg"] = round(statistics.fmean(durations), 3)
        row["failures"] = sum(
            1 for p in bucket if not p[3].isdigit() or int(p[3]) >= 400
        )

    for second in range(first_load, last_load + 1):
        bucket = [item for item in ordered_times if math.floor(item["epoch"]) == second]
        if not bucket:
            continue
        row = per_second[second]
        row["app_ws_mb"] = round(statistics.fmean(x["app_ws"] for x in bucket), 2)
        row["app_private_mb"] = round(statistics.fmean(x["app_priv"] for x in bucket), 2)
        row["app_cpu_pct"] = round(statistics.fmean(x["app_cpu"] for x in bucket), 2)
        row["ssr_ws_mb"] = round(statistics.fmean(x["ssr_ws"] for x in bucket), 2)
        row["ssr_cpu_pct"] = round(statistics.fmean(x["ssr_cpu"] for x in bucket), 2)
        row["aux_ws_mb"] = round(statistics.fmean(x["aux_ws"] for x in bucket), 2)
        row["aux_cpu_pct"] = round(statistics.fmean(x["aux_cpu"] for x in bucket), 2)
        row["total_ws_mb"] = round(row["app_ws_mb"] + row["ssr_ws_mb"] + row["aux_ws_mb"], 2)
        row["total_cpu_pct"] = round(
            row["app_cpu_pct"] + row["ssr_cpu_pct"] + row["aux_cpu_pct"], 2
        )

    series_path = Path(args.series)
    series_path.parent.mkdir(parents=True, exist_ok=True)
    fieldnames = [
        "second", "time", "steady", "reqs", "rps", "p50", "p95", "p99", "avg", "failures",
        "app_ws_mb", "app_private_mb", "app_cpu_pct", "ssr_ws_mb", "ssr_cpu_pct",
        "aux_ws_mb", "aux_cpu_pct", "total_ws_mb", "total_cpu_pct",
    ]
    with series_path.open("w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=fieldnames)
        writer.writeheader()
        for second in range(first_load, last_load + 1):
            writer.writerow(per_second[second])

    k6_cpu_seconds = None
    if args.k6_cpu_seconds not in ("", "None"):
        k6_cpu_seconds = float(args.k6_cpu_seconds)
    k6_cpu_cores = None
    if args.k6_cpu_cores not in ("", "None"):
        k6_cpu_cores = float(args.k6_cpu_cores)

    db = None
    db_per_request = None
    if args.db and Path(args.db).exists():
        db = json.loads(Path(args.db).read_text(encoding="utf-8"))
        requests = int(load.get("requests") or 0)
        db_per_request = {}
        if requests > 0 and db.get("postgres", {}).get("primary"):
            primary = db["postgres"]["primary"]
            db_per_request["postgres"] = {
                "xactCommit": round((primary.get("xactCommit") or 0) / requests, 3),
                "tuplesFetched": round((primary.get("tupFetched") or 0) / requests, 3),
                "tuplesReturned": round((primary.get("tupReturned") or 0) / requests, 3),
            }
        if requests > 0 and db.get("mongo"):
            mongo = db["mongo"]
            ops = sum((mongo.get(key) or 0) for key in ("query", "getmore", "command", "insert", "update", "delete"))
            db_per_request["mongo"] = {"operations": round(ops / requests, 3)}
        if requests > 0 and db.get("redis"):
            redis = db["redis"]
            db_per_request["redis"] = {
                "commands": round((redis.get("totalCommands") or 0) / requests, 3)
            }
        if requests > 0 and db.get("cacheRedis"):
            cache = db["cacheRedis"]
            db_per_request["cacheRedis"] = {
                "commands": round((cache.get("totalCommands") or 0) / requests, 3)
            }

    result = {
        "sample": args.sample,
        "workload": args.workload,
        "vus": args.vus,
        "durationSeconds": args.duration,
        "measuredAt": datetime.now(timezone.utc).isoformat(),
        "k6Exit": args.k6_exit,
        "load": load,
        "loadgen": {
            "k6CpuSeconds": k6_cpu_seconds,
            "k6CpuCoresAvg": k6_cpu_cores,
        },
        "process": process_summary,
        "db": db,
        "dbPerRequest": db_per_request,
    }
    Path(args.out).write_text(json.dumps(result, indent=2), encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
