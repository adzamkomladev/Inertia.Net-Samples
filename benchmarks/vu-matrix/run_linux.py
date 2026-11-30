#!/usr/bin/env python3
"""Linux runner for the VU matrix (CarParker and CarParkerReplicas).

Same measurement model as run.ps1: one sample at a time, 10 s ramp + 60 s hold + 5 s ramp-down per level,
500 ms process sampling, every k6 request point in a gzipped JSON stream, DB/cache counter deltas, and
parse-stage.py to merge them. Differences from the Windows harness: processes are found through /proc, the edge
is native nginx, and the databases (MongoDB, cache Redis, Runwick Redis) are started here as Docker containers.

  python3 benchmarks/vu-matrix/run_linux.py carparkerreplicas --levels 10,50,100,200,500,1000
"""
from __future__ import annotations

import argparse
import json
import os
import re
import resource
import shutil
import signal
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

import monitor_linux as mon

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
ART = ROOT / "benchmarks" / "artifacts" / "vu"
K6 = os.environ.get("K6_EXE", "/root/bench-tools/k6-v1.3.0-linux-amd64/k6")
NGINX = shutil.which("nginx") or "/usr/sbin/nginx"

MONGO_PORT, CACHE_REDIS_PORT, RUNWICK_REDIS_PORT = 27018, 6388, 6391
MONGO_URL = f"mongodb://localhost:{MONGO_PORT}/?replicaSet=rs0&directConnection=true"
DB_NAME = "carparker_bench"

COMMON_ENV = {
    "ASPNETCORE_ENVIRONMENT": "Production",
    "DOTNET_gcServer": "0",
    "Logging__LogLevel__Default": "Warning",
    "Logging__LogLevel__Microsoft": "Warning",
    "Logging__LogLevel__System": "Warning",
    "JOBS_ENABLED": "false",
    "CRON_ENABLED": "false",
    "RUNWICK_ADMIN_USERNAME": "perfadmin",
    "RUNWICK_ADMIN_PASSWORD": "perf-local-password",
    "AUTH_SECURE_COOKIES": "false",
    "ANALYTICS_SALT": "bench",
    "Inertia__SsrCacheSeconds": "3600",
    "Inertia__SsrStaleSeconds": "60",
}

procs: list[subprocess.Popen] = []
MON: mon.Monitor | None = None


def sh(cmd: str, check: bool = True, **kw) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, shell=True, check=check, capture_output=True, text=True, **kw)


def wait_http(url: str, seconds: int = 180) -> bool:
    deadline = time.time() + seconds
    while time.time() < deadline:
        try:
            with urllib.request.urlopen(url, timeout=3) as r:
                if r.status == 200:
                    return True
        except Exception:
            time.sleep(0.6)
    return False


def children(pid: int) -> list[int]:
    out = sh(f"pgrep -P {pid}", check=False).stdout.split()
    result: list[int] = []
    for child in out:
        result.append(int(child))
        result += children(int(child))
    return result


def comm(pid: int) -> str:
    try:
        return Path(f"/proc/{pid}/comm").read_text().strip()
    except OSError:
        return ""


# ---- infrastructure -----------------------------------------------------------------------------------------

def start_infra(replicas: bool) -> None:
    sh("docker rm -f bench-mongo bench-cache-redis bench-runwick-redis", check=False)
    sh(f"docker run -d --ulimit nofile=1048576:1048576 --name bench-mongo -p {MONGO_PORT}:27017 mongo:9 mongod --replSet rs0 --bind_ip_all")
    sh(f"docker run -d --ulimit nofile=1048576:1048576 --name bench-cache-redis -p {CACHE_REDIS_PORT}:6379 redis:8-alpine "
       "redis-server --appendonly yes --appendfsync everysec")
    if replicas:
        # Runwick's required profile: appendfsync always, noeviction, aof-load-truncated no.
        sh(f"docker run -d --ulimit nofile=1048576:1048576 --name bench-runwick-redis -p {RUNWICK_REDIS_PORT}:6379 redis:8-alpine "
           "redis-server --appendonly yes --appendfsync always --maxmemory-policy noeviction --aof-load-truncated no")
    for _ in range(40):
        r = sh("docker exec bench-mongo mongosh --quiet --eval \"rs.initiate({_id:'rs0',members:[{_id:0,host:'localhost:27017'}]}).ok\"", check=False)
        if r.returncode == 0:
            break
        time.sleep(1)
    for _ in range(40):
        if sh("docker exec bench-mongo mongosh --quiet --eval 'db.hello().isWritablePrimary'", check=False).stdout.strip() == "true":
            return
        time.sleep(1)
    raise RuntimeError("mongo did not become primary")


def stop_infra() -> None:
    sh("docker rm -f bench-mongo bench-cache-redis bench-runwick-redis", check=False)


def app_env(extra: dict[str, str]) -> dict[str, str]:
    env = dict(os.environ)
    env.update(COMMON_ENV)
    env.update(extra)
    return env


def replicas_env(port: int, ssr_port: int) -> dict[str, str]:
    return {
        "APP_BASE_URL": "http://127.0.0.1:8184",
        "DATABASE_URL": MONGO_URL,
        "DATABASE_NAME": DB_NAME,
        "MONGO_MODE": "replica",
        "REDIS_URL": f"redis://localhost:{CACHE_REDIS_PORT}",
        "REPLICA_NAMESPACE": "CarParkerReplicas:perf",
        "CACHE_VERSION": "v1",
        "RUNWICK_REDIS_URL": f"redis://localhost:{RUNWICK_REDIS_PORT}",
        "Replicas__Enabled": "true",
        "Database__InitializeOnStartup": "false",
        "Inertia__SsrBasePort": str(ssr_port),
        "ASPNETCORE_URLS": f"http://127.0.0.1:{port}",
    }


def seed() -> None:
    """Indexes + demo data, and Runwick's Redis store (--seed-demo initializes first)."""
    art = ART / "CarParkerReplicas"
    env = app_env({
        "DATABASE_URL": MONGO_URL, "DATABASE_NAME": DB_NAME, "MONGO_MODE": "replica",
        "REDIS_URL": f"redis://localhost:{CACHE_REDIS_PORT}", "Replicas__Enabled": "false",
        "RUNWICK_REDIS_URL": f"redis://localhost:{RUNWICK_REDIS_PORT}", "APP_BASE_URL": "http://127.0.0.1:8184",
    })
    log = HERE / "logs" / "seed.log"
    r = subprocess.run(["dotnet", str(art / "CarParkerReplicas.dll"), "--seed-demo"], cwd=art, env=env,
                       capture_output=True, text=True, timeout=600)
    log.write_text(r.stdout + r.stderr)
    if r.returncode != 0:
        raise RuntimeError(f"seed failed, see {log}")


def start_app(label: str, sample: str, env_extra: dict[str, str], port: int) -> subprocess.Popen:
    art = ART / sample
    logs = HERE / "logs"
    logs.mkdir(exist_ok=True)
    out = open(logs / f"{sample}-{label}.out.log", "w")
    p = subprocess.Popen(["dotnet", str(art / f"{sample}.dll")], cwd=art, env=app_env(env_extra), stdout=out,
                         stderr=subprocess.STDOUT, preexec_fn=lambda: resource.setrlimit(resource.RLIMIT_NOFILE, (65535, 65535)))
    procs.append(p)
    return p


def start_nginx(backends: list[int], listen: int, name: str = "carparkerreplicas", realtime: int | None = None) -> subprocess.Popen:
    prefix = HERE / "proxy" / name
    shutil.rmtree(prefix, ignore_errors=True)
    (prefix / "logs").mkdir(parents=True)
    servers = "\n".join(f"        server 127.0.0.1:{b};" for b in backends)
    (prefix / "nginx.conf").write_text(f"""worker_processes 2;
worker_rlimit_nofile 65535;
daemon off;
error_log logs/error.log warn;
pid logs/nginx.pid;
events {{ worker_connections 16384; multi_accept on; }}
http {{
    access_log off;
    sendfile on;
    tcp_nopush on;
    upstream apps {{
        zone apps 64k;
        keepalive 128;
        keepalive_requests 10000;
{servers}
    }}
    server {{
        listen {listen};
{('        location /realtime { proxy_pass http://127.0.0.1:' + str(realtime) + '; proxy_http_version 1.1; proxy_set_header Upgrade $http_upgrade; proxy_set_header Connection upgrade; proxy_set_header Host $host; proxy_read_timeout 1h; }') if realtime else ''}
        location / {{
            proxy_pass http://apps;
            proxy_http_version 1.1;
            proxy_set_header Connection "";
            proxy_set_header Host $host;
            proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto http;
            proxy_connect_timeout 5s;
            proxy_read_timeout 120s;
        }}
    }}
}}
""")
    p = subprocess.Popen([NGINX, "-p", str(prefix), "-c", "nginx.conf"], stderr=subprocess.DEVNULL,
                         preexec_fn=lambda: resource.setrlimit(resource.RLIMIT_NOFILE, (65535, 65535)))
    procs.append(p)
    if not wait_http(f"http://127.0.0.1:{listen}/alive", 60):
        raise RuntimeError("nginx edge did not become healthy")
    return p


def start_stack(sample: str) -> dict:
    state = {"app_pids": [], "ssr_pids": [], "aux_pids": [], "base_url": "", "app_kind": "carparker"}
    if sample == "carparker":
        p = start_app("app", "CarParker", {
            "APP_BASE_URL": "http://127.0.0.1:5199", "DATABASE_URL": MONGO_URL, "DATABASE_NAME": DB_NAME,
            "MONGO_MODE": "replica", "Inertia__SsrBasePort": "13816", "ASPNETCORE_URLS": "http://127.0.0.1:5199",
        }, 5199)
        state["app_pids"] = [p.pid]
        if not wait_http("http://127.0.0.1:5199/health"):
            raise RuntimeError("carparker not healthy")
        state["base_url"] = "http://127.0.0.1:5199"
    else:
        apps = [start_app(f"app{i + 1}", "CarParkerReplicas", replicas_env(8201 + i, 13801 + i), 8201 + i) for i in range(3)]
        state["app_pids"] = [p.pid for p in apps]
        for i in range(3):
            if not wait_http(f"http://127.0.0.1:{8201 + i}/health"):
                raise RuntimeError(f"app{i + 1} not healthy; see logs/CarParkerReplicas-app{i + 1}.out.log")
        start_nginx([8201, 8202, 8203], 8184)
        state["base_url"] = "http://127.0.0.1:8184"
    time.sleep(1)
    ssr = []
    for pid in state["app_pids"]:
        ssr += [c for c in children(pid) if comm(c).startswith(("bun", "node"))]
    state["ssr_pids"] = sorted(set(ssr))
    return state


def stop_stack() -> None:
    for p in reversed(procs):
        try:
            for c in children(p.pid):
                os.kill(c, signal.SIGKILL)
            p.kill()
        except (ProcessLookupError, OSError):
            pass
    procs.clear()



# ---- TechLandierDistributed: PgDog + PostgreSQL primary/replicas + two Redis + 3 web apps, 3 SSR, worker, realtime ------------

TLD_DIR = ROOT / "samples" / "TechLandierDistributed"
TLD_PROJECT = "tld-bench"
PG_PW = "local-dev-password"
TLD_CONTAINERS = [f"{TLD_PROJECT}-{n}-1" for n in ("postgres-primary", "postgres-replica-1", "postgres-replica-2", "pgdog", "redis", "cache")]


def tld_infra_up() -> None:
    sh(f"docker compose -f {TLD_DIR / 'docker-compose.dev.yml'} -p {TLD_PROJECT} down -v", check=False)
    r = sh(f"docker compose -f {TLD_DIR / 'docker-compose.dev.yml'} -p {TLD_PROJECT} up -d --wait", check=False, env=dict(os.environ, POSTGRES_PASSWORD=PG_PW))
    if r.returncode != 0:
        raise RuntimeError("compose up failed: " + (r.stdout + r.stderr)[-600:])


def tld_infra_down() -> None:
    sh(f"docker compose -f {TLD_DIR / 'docker-compose.dev.yml'} -p {TLD_PROJECT} down -v", check=False)


def tld_env(role: str = "web") -> dict[str, str]:
    primary = f"Host=localhost;Port=5443;Database=techlandier;Username=techlandier;Password={PG_PW};Options=-c pgdog.role=primary;Maximum Pool Size=100;No Reset On Close=true"
    replica = f"Host=localhost;Port=5443;Database=techlandier;Username=techlandier;Password={PG_PW};Options=-c pgdog.role=replica;Maximum Pool Size=100;No Reset On Close=true"
    direct = f"Host=localhost;Port=5442;Database=techlandier;Username=techlandier;Password={PG_PW}"
    env = {
        "APP_BASE_URL": "http://127.0.0.1:8185", "DATABASE_URL": primary, "DATABASE_READ_URL": replica,
        "DATABASE_MIGRATE_URL": direct + ";Maximum Pool Size=5", "DATABASE_MIGRATE_ON_STARTUP": "false",
        "RUNWICK_DATABASE_URL": direct + ";Maximum Pool Size=20",
        "REDIS_URL": "redis://localhost:6389", "CACHE_REDIS_URL": "redis://localhost:6390",
        "REPLICA_NAMESPACE": "TechLandierDistributed:perf", "CACHE_VERSION": "v1", "REPLICAS_ENABLED": "true",
        "INERTIA__SSR": "true", "INERTIA__SSRURLS__0": "http://127.0.0.1:13901", "INERTIA__SSRURLS__1": "http://127.0.0.1:13902",
        "INERTIA__SSRURLS__2": "http://127.0.0.1:13903", "INERTIA__SSRTIMEOUTSECONDS": "2",
        "JOBS_ENABLED": "false", "CRON_ENABLED": "false",
        # GC settings from the profile (docs/PERFORMANCE_GC.md): a 64 MB gen0 budget and non-concurrent GC.
        "DOTNET_GCgen0size": "0x4000000", "DOTNET_gcConcurrent": "0",
    }
    if role == "worker":
        env.update(JOBS_ENABLED="true", INERTIA__SSR="false")
    elif role == "realtime":
        env.update(INERTIA__SSR="false")
    return env


def tld_seed() -> None:
    art = ART / "TechLandierDistributed" / "MainApp"
    env = app_env(tld_env() | {"REPLICAS_ENABLED": "false"})
    for flag in ("--migrate", "--seed-demo"):
        x = subprocess.run(["dotnet", str(art / "TechLandierDistributed.MainApp.dll"), flag], cwd=art, env=env, capture_output=True, text=True, timeout=900)
        (HERE / "logs" / f"tld-seed{flag}.log").write_text(x.stdout + x.stderr)
        if x.returncode != 0:
            raise RuntimeError(f"{flag} failed, see logs/tld-seed{flag}.log: {(x.stdout + x.stderr)[-300:]}")


def start_tld_stack() -> dict:
    root = ART / "TechLandierDistributed"
    main_dir, worker_dir, realtime_dir = root / "MainApp", root / "Worker", root / "Realtime"
    logs = HERE / "logs"
    logs.mkdir(exist_ok=True)
    nofile = lambda: resource.setrlimit(resource.RLIMIT_NOFILE, (65535, 65535))
    ssr = []
    for i in range(3):
        env = dict(os.environ, INERTIA_SSR_HOST="127.0.0.1", INERTIA_SSR_PORT=str(13901 + i), NODE_ENV="production")
        p = subprocess.Popen(["bun", "ssr/ssr.js"], cwd=main_dir, env=env, stdout=open(logs / f"tld-ssr{i + 1}.out.log", "w"), stderr=subprocess.STDOUT, preexec_fn=nofile)
        procs.append(p)
        ssr.append(p)
        if not wait_http(f"http://127.0.0.1:{13901 + i}/health", 60):
            raise RuntimeError(f"ssr{i + 1} not healthy")

    def launch(label: str, dll: str, cwd: Path, port: int, role: str) -> subprocess.Popen:
        env = app_env(tld_env(role) | ({"ASPNETCORE_URLS": f"http://127.0.0.1:{port}"} if port else {}))
        p = subprocess.Popen(["dotnet", str(cwd / dll)], cwd=cwd, env=env, stdout=open(logs / f"tld-{label}.out.log", "w"), stderr=subprocess.STDOUT, preexec_fn=nofile)
        procs.append(p)
        return p

    mains = [launch(f"main{i + 1}", "TechLandierDistributed.MainApp.dll", main_dir, 8401 + i, "web") for i in range(3)]
    for i in range(3):
        if not wait_http(f"http://127.0.0.1:{8401 + i}/health"):
            raise RuntimeError(f"main{i + 1} not healthy; see logs/tld-main{i + 1}.out.log")
    worker = launch("worker", "TechLandierDistributed.Worker.dll", worker_dir, 8405, "worker")
    realtime = launch("realtime", "TechLandierDistributed.Realtime.dll", realtime_dir, 8404, "realtime")
    if not wait_http("http://127.0.0.1:8404/health"):
        raise RuntimeError("realtime not healthy; see logs/tld-realtime.out.log")
    nginx = start_nginx([8401, 8402, 8403], 8185, name="techlandierdistributed", realtime=8404)
    return {"app_pids": [p.pid for p in mains], "ssr_pids": [p.pid for p in ssr], "aux_pids": [worker.pid, realtime.pid], "nginx_pid": nginx.pid,
            "base_url": "http://127.0.0.1:8185", "app_kind": "techlandier", "worker_pid": worker.pid, "realtime_pid": realtime.pid}


def pgdog_probe() -> dict:
    out = subprocess.run(["psql", "-h", "127.0.0.1", "-p", "5443", "-U", "admin", "-d", "admin", "-tA", "-F", "|", "-c", "SHOW POOLS"],
                         env=dict(os.environ, PGPASSWORD="pgdog-admin"), capture_output=True, text=True, timeout=5).stdout
    agg = {"clWaiting": 0, "svActive": 0, "svIdle": 0, "svTotal": 0, "maxwaitMs": 0, "banned": 0, "primarySvActive": 0, "replicaSvActive": 0}
    for line in out.splitlines():
        f = line.split("|")
        if len(f) < 18:
            continue
        agg["clWaiting"] += int(f[7]); agg["svIdle"] += int(f[8]); agg["svActive"] += int(f[9]); agg["svTotal"] += int(f[11])
        agg["maxwaitMs"] = max(agg["maxwaitMs"], int(f[13]) / 1000)
        agg["banned"] += 1 if f[16] == "t" else 0
        agg["primarySvActive" if f[6] == "primary" else "replicaSvActive"] += int(f[9])
    return agg


def pg_probe() -> dict:
    out: dict = {}
    for tag, c in (("primary", "postgres-primary"), ("replica1", "postgres-replica-1"), ("replica2", "postgres-replica-2")):
        r = sh(f"docker exec {TLD_PROJECT}-{c}-1 psql -U techlandier -d techlandier -tA -F'|' -c \"select count(*), count(*) filter (where state='active') from pg_stat_activity where datname='techlandier'\"", check=False).stdout.strip().split("|")
        if len(r) == 2 and r[0].isdigit():
            out[f"{tag}Conns"], out[f"{tag}Active"] = int(r[0]), int(r[1])
    return out


def redis_probe(prefix: str, container: str) -> dict:
    r = sh(f"docker exec {container} redis-cli INFO", check=False).stdout
    m = {k.strip(): v.strip() for k, v in (l.split(":", 1) for l in r.splitlines() if ":" in l and not l.startswith("#"))}
    return {f"{prefix}OpsPerSec": int(m.get("instantaneous_ops_per_sec", 0)), f"{prefix}UsedMb": round(int(m.get("used_memory", 0)) / 1048576, 1),
            f"{prefix}Clients": int(m.get("connected_clients", 0))}


def tld_wait_replicas(seconds: int = 240) -> None:
    """After a seed burst the replicas lag, PgDog bans them for it, and their reads fall back to the primary for minutes. Wait until the
    replicas have replayed the primary's WAL and PgDog has them back in rotation, so a run measures the topology it claims to."""
    deadline = time.time() + seconds
    while time.time() < deadline:
        lsn = sh(f"docker exec {TLD_PROJECT}-postgres-primary-1 psql -U techlandier -d techlandier -tAc 'select pg_current_wal_lsn()'", check=False).stdout.strip()
        caught = []
        for c in ("postgres-replica-1", "postgres-replica-2"):
            r = sh(f"docker exec {TLD_PROJECT}-{c}-1 psql -U techlandier -d techlandier -tAc \"select pg_wal_lsn_diff('{lsn}', pg_last_wal_replay_lsn()) < 1048576\"", check=False).stdout.strip()
            caught.append(r == "t")
        try:
            banned = pgdog_probe()["banned"]
        except Exception:
            banned = 1
        if all(caught) and banned == 0:
            return
        time.sleep(3)
    print("warning: replicas not caught up or still banned after the wait", flush=True)


def pg_stats(container: str) -> dict | None:
    r = sh(f"docker exec {container} psql -U techlandier -d techlandier -tA -F'|' -c \"select coalesce(sum(xact_commit),0), coalesce(sum(tup_returned),0), coalesce(sum(tup_fetched),0), coalesce(sum(blks_hit),0), coalesce(sum(blks_read),0) from pg_stat_database where datname='techlandier'; select count(*) from pg_stat_activity where datname='techlandier';\"", check=False)
    lines = [l for l in r.stdout.strip().splitlines() if l]
    if r.returncode != 0 or len(lines) < 2:
        return None
    c = lines[0].split("|")
    return {"xactCommit": int(c[0]), "tupReturned": int(c[1]), "tupFetched": int(c[2]), "blocksHit": int(c[3]), "blocksRead": int(c[4]), "connections": int(lines[1]), "maxConnections": 200}



# ---- TechLandier (single instance): one app + managed SSR + PostgreSQL --------------------------------------------------------------

TL_DIR = ROOT / "samples" / "TechLandier"
TL_PROJECT = "tl-bench"
TL_PG = f"{TL_PROJECT}-postgres-1"


def tl_env() -> dict[str, str]:
    return {
        "APP_BASE_URL": "http://127.0.0.1:5199",
        "DATABASE_URL": f"postgresql://techlandier:{PG_PW}@localhost:5463/techlandier",
        "DATABASE_POOL_SIZE": os.environ.get("BENCH_PG_POOL", "100"),
        "Inertia__SsrBasePort": "13815", "ASPNETCORE_URLS": "http://127.0.0.1:5199",
        # The compose file's GC settings (docs/PERFORMANCE_GC.md).
        "DOTNET_GCgen0size": "0x4000000", "DOTNET_gcConcurrent": "0",
    }


def tl_infra_up() -> None:
    sh(f"docker compose -f {TL_DIR / 'docker-compose.dev.yml'} -p {TL_PROJECT} down -v", check=False)
    r = sh(f"docker compose -f {TL_DIR / 'docker-compose.dev.yml'} -p {TL_PROJECT} up -d --wait", check=False, env=dict(os.environ, POSTGRES_PORT="5463"))
    if r.returncode != 0:
        raise RuntimeError("compose up failed: " + (r.stdout + r.stderr)[-600:])


def tl_infra_down() -> None:
    sh(f"docker compose -f {TL_DIR / 'docker-compose.dev.yml'} -p {TL_PROJECT} down -v", check=False)


def tl_seed() -> None:
    art = ART / "TechLandier"
    x = subprocess.run(["dotnet", str(art / "TechLandier.dll"), "--seed-demo"], cwd=art, env=app_env(tl_env()), capture_output=True, text=True, timeout=900)
    (HERE / "logs" / "tl-seed.log").write_text(x.stdout + x.stderr)
    if x.returncode != 0:
        raise RuntimeError(f"seed failed, see logs/tl-seed.log: {(x.stdout + x.stderr)[-300:]}")


def start_tl_stack() -> dict:
    art = ART / "TechLandier"
    logs = HERE / "logs"
    logs.mkdir(exist_ok=True)
    p = subprocess.Popen(["dotnet", str(art / "TechLandier.dll")], cwd=art, env=app_env(tl_env()), stdout=open(logs / "tl-app.out.log", "w"),
                         stderr=subprocess.STDOUT, preexec_fn=lambda: resource.setrlimit(resource.RLIMIT_NOFILE, (65535, 65535)))
    procs.append(p)
    if not wait_http("http://127.0.0.1:5199/health"):
        raise RuntimeError("techlandier not healthy; see logs/tl-app.out.log")
    time.sleep(1)
    ssr = [c for c in children(p.pid) if comm(c).startswith(("bun", "node"))]
    return {"app_pids": [p.pid], "ssr_pids": sorted(set(ssr)), "aux_pids": [], "base_url": "http://127.0.0.1:5199", "app_kind": "techlandier"}


# ---- database snapshots ------------------------------------------------------------------------------------

MONGO_JS = ("const s=db.adminCommand({serverStatus:1}); JSON.stringify({query:Number(s.opcounters.query),command:Number(s.opcounters.command),"
            "getmore:Number(s.opcounters.getmore),insert:Number(s.opcounters.insert),update:Number(s.opcounters.update),"
            "delete:Number(s.opcounters.delete),current:Number(s.connections.current),available:Number(s.connections.available),"
            "pagesRequested:Number(s.wiredTiger.cache['pages requested from the cache']||0),"
            "pagesRead:Number(s.wiredTiger.cache['pages read into cache']||0),"
            "bytesInCache:Number(s.wiredTiger.cache['bytes currently in the cache']||0)})")


def mongo_stats() -> dict | None:
    r = sh(f"docker exec bench-mongo mongosh --quiet --eval \"{MONGO_JS}\"", check=False)
    try:
        return json.loads(r.stdout.strip().splitlines()[-1])
    except Exception:
        return None


def redis_stats(container: str) -> dict | None:
    r = sh(f"docker exec {container} redis-cli INFO", check=False)
    if r.returncode != 0:
        return None
    m = {}
    for line in r.stdout.splitlines():
        if ":" in line and not line.startswith("#"):
            k, v = line.split(":", 1)
            m[k.strip()] = v.strip()
    g = lambda k: int(m.get(k, 0) or 0)
    return {"totalCommands": g("total_commands_processed"), "keyspaceHits": g("keyspace_hits"),
            "keyspaceMisses": g("keyspace_misses"), "usedMemory": g("used_memory"), "maxMemory": g("maxmemory")}


def snapshot(sample: str) -> dict:
    if sample == "techlandier":
        return {"postgres": {"primary": pg_stats(TL_PG)}}
    if sample == "techlandierdistributed":
        return {"postgres": {"primary": pg_stats(f"{TLD_PROJECT}-postgres-primary-1"), "replica1": pg_stats(f"{TLD_PROJECT}-postgres-replica-1-1"),
                             "replica2": pg_stats(f"{TLD_PROJECT}-postgres-replica-2-1")},
                "redis": redis_stats(f"{TLD_PROJECT}-redis-1"), "cacheRedis": redis_stats(f"{TLD_PROJECT}-cache-1")}
    snap = {"mongo": mongo_stats()}
    if sample == "carparkerreplicas":
        snap["redis"] = redis_stats("bench-cache-redis")
    return snap


def delta(b: dict | None, a: dict | None, fields: list[str], seconds: float) -> dict:
    d = {}
    for f in fields:
        v = (a[f] - b[f]) if a and b else None
        d[f] = v
        d[f + "PerSec"] = round(v / seconds, 2) if v is not None and seconds > 0 else None
    return d


def db_delta(before: dict, after: dict, seconds: float) -> dict:
    out = {}
    if before.get("postgres"):
        out["postgres"] = {}
        for key, b in before["postgres"].items():
            a = after["postgres"].get(key)
            if not b or not a:
                continue
            d = delta(b, a, ["xactCommit", "tupReturned", "tupFetched", "blocksHit", "blocksRead"], seconds)
            hr = d["blocksHit"] + d["blocksRead"]
            d["blockCacheHitPct"] = round(100 * d["blocksHit"] / hr, 2) if hr else None
            d["connections"], d["maxConnections"] = a["connections"], a["maxConnections"]
            out["postgres"][key] = d
    if before.get("cacheRedis") and after.get("cacheRedis"):
        d = delta(before["cacheRedis"], after["cacheRedis"], ["totalCommands", "keyspaceHits", "keyspaceMisses"], seconds)
        d["usedMemoryMb"] = round(after["cacheRedis"]["usedMemory"] / 1048576, 2) if after["cacheRedis"]["usedMemory"] else None
        out["cacheRedis"] = d
    if before.get("mongo") and after.get("mongo"):
        d = delta(before["mongo"], after["mongo"], ["query", "command", "getmore", "insert", "update", "delete", "pagesRequested", "pagesRead"], seconds)
        d["currentConnections"] = after["mongo"]["current"]
        d["availableConnections"] = after["mongo"]["available"]
        d["cacheBytes"] = after["mongo"]["bytesInCache"]
        pr = d["pagesRequested"]
        d["pageCacheHitPct"] = round(100 * (1 - d["pagesRead"] / pr), 2) if pr else None
        out["mongo"] = d
    if before.get("redis") and after.get("redis"):
        d = delta(before["redis"], after["redis"], ["totalCommands", "keyspaceHits", "keyspaceMisses"], seconds)
        d["usedMemoryMb"] = round(after["redis"]["usedMemory"] / 1048576, 2) if after["redis"]["usedMemory"] else None
        d["maxMemoryMb"] = round(after["redis"]["maxMemory"] / 1048576, 2) if after["redis"]["maxMemory"] else None
        out["redis"] = d
    return out


# ---- k6 -----------------------------------------------------------------------------------------------------

def run_k6(state: dict, workload: str, vus: int, duration: int, summary: Path, log: Path, raw: Path | None, think: float):
    script = ROOT / "benchmarks" / ("auth-load.js" if workload == "auth" else "load.js")
    env = dict(os.environ, BASE_URL=state["base_url"], BASE_URLS=state["base_url"], APP=state["app_kind"], PROFILE="ramp",
               VUS=str(vus), RAMP_SECONDS="10", DURATION=f"{duration}s", THINK_TIME=str(think), SUMMARY_PATH=str(summary))
    cmd = [K6, "run"] + (["--out", f"json={raw}"] if raw else []) + [str(script)]
    with open(log, "w") as lf:
        p = subprocess.Popen(cmd, env=env, stdout=lf, stderr=subprocess.STDOUT,
                             preexec_fn=lambda: resource.setrlimit(resource.RLIMIT_NOFILE, (200000, 200000)))
        if MON:
            MON.procs["k6"] = [p.pid]
        _, status, ru = os.wait4(p.pid, 0)
        if MON:
            MON.procs.pop("k6", None)
    code = os.waitstatus_to_exitcode(status)
    return code, ru.ru_utime + ru.ru_stime


def report_line(m: dict) -> str:
    """One compact line: host CPU, every process's avg cores / peak RSS, container avg cores / peak memory, queue depth at PgDog."""
    h = m["host"]
    parts = [f"host cpu {h['cpuBusyPct']['avg']}% (iowait {h['iowaitPct']['avg']}%, load {h['load1']['avg']})"]
    parts += [f"{k} {v['cores']['avg']}c/{v['rssMb']['max']:.0f}MB" for k, v in m["procs"].items()]
    parts += [f"{re.sub(r'-1$', '', k.replace('tld-bench-', ''))} {v['cores']['avg']}c/{v['memMb']['max']:.0f}MB" for k, v in m["containers"].items()]
    pg = m["probes"].get("pgdog", {})
    if pg:
        parts.append(f"pgdog waiting max {pg.get('clWaiting', {}).get('max')} active max {pg.get('svActive', {}).get('max')} maxwait {pg.get('maxwaitMs', {}).get('max')}ms")
    return " | ".join(parts)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("sample", choices=["carparker", "carparkerreplicas", "techlandier", "techlandierdistributed"])
    ap.add_argument("--workloads", default="public,auth")
    ap.add_argument("--levels", default="10,50,100,200,500,1000")
    ap.add_argument("--duration", type=int, default=60)
    ap.add_argument("--warmup", type=int, default=15)
    ap.add_argument("--think", type=float, default=0.5)
    ap.add_argument("--pgstat", action="store_true", help="TechLandierDistributed: record the primary's top statements per stage (pg_stat_statements)")
    ap.add_argument("--no-infra", action="store_true", help="reuse running containers (skips start and seed)")
    args = ap.parse_args()

    levels = [int(x) for x in args.levels.split(",")]
    sample = args.sample
    sampler = HERE / "tools" / "sampler" / "Sampler.dll"
    if not sampler.exists():
        sh(f"dotnet publish {HERE / 'sampler' / 'Sampler.csproj'} -c Release -o {HERE / 'tools' / 'sampler'} -p:UseAppHost=false --nologo")
    (HERE / "logs").mkdir(exist_ok=True)
    resource.setrlimit(resource.RLIMIT_NOFILE, (65535, 65535))

    try:
        tld = sample == "techlandierdistributed"
        tl = sample == "techlandier"
        if not args.no_infra:
            print("starting databases ...", flush=True)
            if tl:
                tl_infra_up()
                print("seeding ...", flush=True)
                tl_seed()
            elif tld:
                tld_infra_up()
                print("migrating and seeding ...", flush=True)
                tld_seed()
            else:
                start_infra(replicas=True)
                print("seeding ...", flush=True)
                seed()
        if tld and args.pgstat:
            sh(f"docker exec {TLD_PROJECT}-postgres-primary-1 psql -U techlandier -d techlandier -c 'CREATE EXTENSION IF NOT EXISTS pg_stat_statements'", check=False)
        if tld:
            tld_wait_replicas()
        state = start_tld_stack() if tld else start_tl_stack() if tl else start_stack(sample)
        print(f"stack ready: {sample} {state['base_url']} apps={state['app_pids']} ssr={state['ssr_pids']} aux={state['aux_pids']}", flush=True)
        groups = [{"role": "app", "pids": state["app_pids"]}, {"role": "ssr", "pids": state["ssr_pids"]}, {"role": "aux", "pids": state["aux_pids"]}]

        # Whole-stack monitor: per-process CPU/RSS, per-container CPU/memory (cgroups), host CPU, plus PgDog queue / DB connection probes.
        nginx_pids = []
        if state.get("nginx_pid"):
            nginx_pids = [state["nginx_pid"]] + children(state["nginx_pid"])
        elif sample == "carparkerreplicas":
            nginx_pids = [int(p) for p in sh("pgrep -f 'nginx.*proxy/carparkerreplicas|nginx: (master|worker)'", check=False).stdout.split()]
        proc_map = {f"app{i + 1}" if len(state["app_pids"]) > 1 else "app": [pid] for i, pid in enumerate(state["app_pids"])}
        proc_map.update({f"ssr{i + 1}": [pid] for i, pid in enumerate(state["ssr_pids"])})
        if tld:
            proc_map["worker"], proc_map["realtime"] = [state["worker_pid"]], [state["realtime_pid"]]
        if nginx_pids:
            proc_map["nginx"] = nginx_pids
        if tl:
            containers = [TL_PG]
            probes = {}
        elif tld:
            containers = TLD_CONTAINERS
            probes = {"pgdog": pgdog_probe, "postgres": pg_probe, "redis": lambda: redis_probe("critical", f"{TLD_PROJECT}-redis-1") | redis_probe("cache", f"{TLD_PROJECT}-cache-1")}
        else:
            containers = ["bench-mongo", "bench-cache-redis"] + (["bench-runwick-redis"] if sample == "carparkerreplicas" else [])
            probes = {"redis": lambda: redis_probe("cache", "bench-cache-redis")} if sample == "carparkerreplicas" else {}
        global MON
        MON = mon.Monitor(proc_map, containers, probes).start()

        for workload in args.workloads.split(","):
            wdir = HERE / "results" / sample / workload
            wdir.mkdir(parents=True, exist_ok=True)
            print(f"warming up {workload} ...", flush=True)
            code, _ = run_k6(state, workload, 10, args.warmup, wdir / "warmup.json", wdir / "warmup.log", None, args.think)
            if code != 0:
                raise RuntimeError(f"warmup failed for {workload}; see {wdir / 'warmup.log'}")
            time.sleep(3)
            if not tld:
                ssr = []
                for pid in state["app_pids"]:
                    ssr += [c for c in children(pid) if comm(c).startswith(("bun", "node"))]
                groups[1]["pids"] = sorted(set(ssr))
                MON.procs.update({f"ssr{i + 1}": [pid] for i, pid in enumerate(groups[1]["pids"])})
                print(f"ssr pids: {groups[1]['pids']}", flush=True)
            for vus in levels:
                sdir = wdir / f"{vus}vu"
                sdir.mkdir(parents=True, exist_ok=True)
                for stale in ("process.json", "k6-raw.json.gz"):
                    (sdir / stale).unlink(missing_ok=True)
                spec = sdir / "process-spec.json"
                spec.write_text(json.dumps({"groups": groups}))
                stage_seconds = args.duration + 10 + 5
                print(f"{sample} / {workload} / {vus} VUs ...", flush=True)
                samp = subprocess.Popen(["dotnet", str(sampler), "--spec", str(spec), "--duration-seconds", str(stage_seconds + 15),
                                         "--output", str(sdir / "process.json"), "--interval-ms", "500"],
                                        stdout=open(sdir / "sampler.out.log", "w"), stderr=open(sdir / "sampler.err.log", "w"))
                before = snapshot(sample)
                if tld and args.pgstat:
                    sh(f"docker exec {TLD_PROJECT}-postgres-primary-1 psql -U techlandier -d techlandier -tAc 'select pg_stat_statements_reset()'", check=False)
                time.sleep(3)
                k6_started = time.time()
                stage_wall = time.strftime("%Y-%m-%dT%H:%M:%S", time.gmtime(k6_started))
                code, cpu = run_k6(state, workload, vus, args.duration, sdir / "k6.json", sdir / "k6.log", sdir / "k6-raw.json.gz", args.think)
                after = snapshot(sample)
                (sdir / "db.json").write_text(json.dumps(db_delta(before, after, stage_seconds)))
                time.sleep(3)
                samp.wait()
                parse = [sys.executable, str(HERE / "parse-stage.py"), "--raw", str(sdir / "k6-raw.json.gz"), "--summary", str(sdir / "k6.json"),
                         "--process", str(sdir / "process.json"), "--db", str(sdir / "db.json"), "--sample", sample, "--workload", workload,
                         "--vus", str(vus), "--duration", str(args.duration), "--ramp-seconds", "10", "--out", str(sdir / "stage.json"),
                         "--series", str(sdir / "series.csv"), "--k6-exit", str(code), "--k6-cpu-seconds", f"{cpu:.2f}",
                         "--k6-cpu-cores", f"{cpu / stage_seconds:.3f}"]
                r = subprocess.run(parse, capture_output=True, text=True)
                if r.returncode != 0:
                    raise RuntimeError(f"parse-stage failed: {r.stderr}")
                st = json.loads((sdir / "stage.json").read_text())
                ld = st["load"]
                print(f"  rps={ld['rps']:.0f} p50={ld['latency'].get('p50')} p95={ld['latency']['p95']} p99={ld['latency']['p99']} "
                      f"fail={ld['failed']:.2%} k6exit={code}", flush=True)
                if tld:
                    # PgDog and primary logs for exactly this stage: what happens around a reset is the evidence.
                    for c in ("pgdog", "postgres-primary"):
                        out = sh(f"docker logs --since {stage_wall}Z {TLD_PROJECT}-{c}-1 2>&1", check=False).stdout
                        (sdir / f"{c}.log").write_text(out)
                if tld and args.pgstat:
                    q = ("select coalesce(json_agg(t),'[]') from (select calls, round(total_exec_time::numeric,1) as total_ms, round(mean_exec_time::numeric,3) as mean_ms, "
                         "rows, shared_blks_hit as hit, shared_blks_read as read, left(regexp_replace(query,'\\s+',' ','g'),220) as query from pg_stat_statements "
                         "where dbid=(select oid from pg_database where datname='techlandier') order by total_exec_time desc limit 25) t")
                    out = sh(f"docker exec {TLD_PROJECT}-postgres-primary-1 psql -U techlandier -d techlandier -tA -c \"{q}\"", check=False).stdout.strip()
                    (sdir / "pgstat.json").write_text(out or "[]")
                rows, slow = MON.window(k6_started + 10, k6_started + 10 + args.duration)
                msum = mon.summarize(rows, slow)
                (sdir / "monitor.json").write_text(json.dumps({"summary": msum, "rows": rows, "probes": slow}))
                print("  " + report_line(msum), flush=True)
                time.sleep(5)
    finally:
        if MON:
            MON.stop()
        stop_stack()
        if not args.no_infra:
            if sample == "techlandier":
                tl_infra_down()
            elif sample == "techlandierdistributed":
                tld_infra_down()
            else:
                stop_infra()
    return 0


if __name__ == "__main__":
    sys.exit(main())
