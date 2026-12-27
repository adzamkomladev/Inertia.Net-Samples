# Deploying Inkwell

After deployment, follow the [administration guide](USER_GUIDE.md) to bootstrap an administrator and manage
the team. Existing accounts remain non-admin after the additive team migration; use `--create-admin` with
a new email. No database reset or demo reseed is required to use team management or notification sound.

One image runs everything: the web app, server-side rendering (Node in the image, started by the app), the job worker and the
crons. It listens on **8080**, answers **`/health`**, and keeps its SQLite database and Data Protection keys on a
volume at **`/data`**. Migrations run on every boot.

Run **one instance**. SQLite, the in-process job queue, the crons and the in-process SSE fan-out all assume a single replica.

## What you need

- A volume mounted at `/data`. Without it every deploy wipes the database and signs everyone out.
- An S3-compatible bucket for images (RustFS, MinIO, Cloudflare R2, AWS S3). The app creates the bucket
  if it is missing and makes `media` public-read.
- A [Maileroo](https://maileroo.com) API key. Production refuses to send without one (only Development logs mail instead).

## Environment

| Variable | Example | Notes |
|---|---|---|
| `APP_BASE_URL` | `https://blog.example.com` | Required. Used in email links. |
| `ANALYTICS_SALT` | 64 random hex chars | Required. Generate with `openssl rand -hex 32`; keep it stable. |
| `S3_ENDPOINT` | `https://s3.example.com` | S3 API reachable from the container. |
| `S3_ACCESS_KEY`, `S3_SECRET_KEY` | | |
| `S3_REGION`, `S3_BUCKET` | `us-east-1`, `media` | Defaults shown. `S3_BUCKET` is the public-read media bucket. |
| `S3_PUBLIC_BUCKET` | `inkwell-media` | Optional. When set, images are stored here instead of `S3_BUCKET`; point `S3_PUBLIC_URL` at this bucket. |
| `S3_PUBLIC_URL` | `https://cdn.example.com/media` | Only when browsers can't reach `S3_ENDPOINT/media`. |
| `STORAGE_FORCED_PATH_STYLE` | `true` | `false` for virtual-hosted buckets. |
| `EMAIL_API_KEY`, `EMAIL_FROM_ADDRESS`, `EMAIL_FROM_NAME` | | Maileroo. |
| `CRON_ENABLED` | `true` | |

The image already sets `ASPNETCORE_ENVIRONMENT=Production`, `DATABASE_URL=Data Source=/data/app.db;…` and
`DATA_PROTECTION_KEYS_PATH=/data/keys`. Forwarded headers are trusted from private networks, which covers the
Docker networks of Coolify, Dokploy and a local reverse proxy.

## Plain VPS

```sh
git clone <repo> && cd samples/Inkwell
cp .env.example .env    # set APP_BASE_URL, ANALYTICS_SALT, S3_* and EMAIL_*
docker compose up -d --build
```

`docker-compose.override.yml` publishes the app on `${APP_PORT:-8080}`. Put Caddy, nginx or Traefik in front for TLS.
The live stream is `/inertia-live` (Server-Sent Events), so turn proxy buffering off for that path; no WebSocket
upgrade is required.

Or with the image alone:

```sh
docker build -t inkwell .
docker run -d --name inkwell -p 8080:8080 -v inkwell-data:/data --env-file .env --restart unless-stopped inkwell
```

## Coolify

Either build pack works:

- **Dockerfile:** *New Resource → Application → your repo*, Build Pack **Dockerfile**, Base Directory
  `/samples/Inkwell`, Ports Exposes `8080`. Add a persistent volume at `/data` and the environment above.
- **Docker Compose:** Build Pack **Docker Compose**, Base Directory `/samples/Inkwell`, compose file
  `docker-compose.yml`. Coolify creates the `app-data` volume and lists the variables for you.

Set the domain on the `app` service (port 8080). Traefik handles TLS; disable response buffering for `/inertia-live`.

## Dokploy

*Create Service → Application* (Dockerfile, build path `samples/Inkwell`) or *Compose* (compose path
`samples/Inkwell/docker-compose.yml`). Add the environment, a volume mount at `/data` for the application type,
and a domain pointing at container port 8080.

## Demo data

From the container's terminal: `dotnet Inkwell.dll --seed-demo`.


## Worker capacity and optional settings

The environment example contains connection/secret/provider values only. Optional tuning:

| Setting | Default | Purpose |
| --- | --- | --- |
| JOBS_CONCURRENCY | 4 | Upper bound of the auto-scaling `app` pool (1–32) that serves the `events` and `mail` queues. Start at 1 for limited database/provider capacity. |
| JOBS_ENABLED | true | Run the Runwick worker in this process. When false the process still stages and dispatches jobs into the shared store. |
| RUNWICK_DEMO_ENABLED | Development only | Map `/demo/jobs` and register the four demo sleep pools. Leave off in production. |
| CRON_ENABLED | true | Disable schedules on replicas serving HTTP or processing jobs only. |
| SSR_EXECUTABLE | node in the image; bun locally | Override the SSR runtime. |
| Inertia__SsrRenderRevision | unset | SSR bundle build ID for separating cached renders across releases. |
| S3_REGION | us-east-1 | Storage signing region. |
| S3_PUBLIC_URL | endpoint + bucket | Public media/CDN base URL. |
| STORAGE_FORCED_PATH_STYLE | provider-dependent | Override S3 addressing. |

All background work runs on Runwick, which stores jobs in the app's SQLite file. Delivery is at least once with retries: handlers are idempotent, and payloads carry ids, not rendered email. Staged jobs become visible when the business transaction commits and are picked up by polling within about two seconds. Upgrading from the custom outbox: the `DropLegacyJobs` migration drops the old `Jobs` table, so any job still pending in it at deploy time is discarded (drain it first if that matters). Set JOBS_CONCURRENCY on the existing application process; no extra worker framework is needed.

Realtime sends are Runwick jobs on the `events` queue and retry like any other job. Keep consumers enabled in a single-instance deployment. The SSE transport is process-local: a publish reaches the clients connected to the instance that sent it. Publishing from another process, or running several web replicas, requires a live backplane (`AddRedisBackplane` or `AddPostgresBackplane`). Events can be duplicated or reordered; clients reload authoritative state on reconnect.

Run recurring schedules on one designated process (CRON_ENABLED=false elsewhere). Keep periodic maintenance schedules; use queued jobs for event-driven work. `Cron:<name>` overrides are read when a Runwick schedule is first registered; later changes belong in the dashboard. Runwick shares the SQLite file with the app (`/data/app.db` in the container), so keep the volume persistent. The dashboard at `/runwick` uses the sample `Admin` / `Admin@12345` login in Development only. Outside Development it is not mapped (a startup warning says so) until `RUNWICK_ADMIN_PASSWORD` is set to something else; `RUNWICK_ADMIN_USERNAME` optionally renames the operator. The sign-in form shares the 5-per-minute auth rate limit.

Every response carries `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: strict-origin-when-cross-origin`, a restrictive `Permissions-Policy` and a CSP limited to `frame-ancestors`, `base-uri`, `object-src` and `form-action`; HSTS is on outside Development. The orphan-upload sweep now runs every six hours (`15 */6 * * *`) for new databases; an existing Runwick schedule keeps its stored cron until changed in the dashboard.

SQLite consumers share the persistent database file; SQLite is not a remote worker transport. Keep write concurrency modest. Inkwell defaults to path-style S3 addressing. Persist DATA_PROTECTION_KEYS_PATH with the database.

## Installable app and Web Push

Serve Inkwell at the root of its own HTTPS origin. Localhost works for development. In `src/Inkwell`, run `bun install --frozen-lockfile` and `bun run build` before publishing. Both the development and production scripts run `bun run build:pwa`. Ship `wwwroot/sw.js`, `wwwroot/pwa/` and `wwwroot/icons/` with the matching build. Allow revalidation of the worker and keep `/pwa/session` and subscription responses out of shared caches.

Installation and offline copies work without push. Leave all four push settings empty to disable delivery. To enable it, generate a separate, stable VAPID pair for this app in a private terminal. The command prints a private key. Keep it out of source control, build logs and client settings.

```sh
bun -e '
const { privateKey } = require("node:crypto").generateKeyPairSync("ec", { namedCurve: "prime256v1" })
const { x, y, d } = privateKey.export({ format: "jwk" })
const point = Buffer.concat([Buffer.of(4), Buffer.from(x, "base64url"), Buffer.from(y, "base64url")])
console.log("Push__PublicKey=" + point.toString("base64url"))
console.log("Push__PrivateKey=" + d)
'
```

Set both generated environment variables and `Push__Subject` (a monitored contact such as `mailto:ops@example.org`) in your secret manager or local untracked `.env`. Compose forwards these values. `Push__KeyId` defaults to `1`. Change it with the key pair on rotation and ask users to turn alerts back on. Restart all instances with the same settings. Preserve the ASP.NET Core Data Protection keys across restarts and share them with workers so they can open protected subscriptions.

Apply the `PushInstallations` migration with the other EF migrations. Run at least one Runwick worker consuming `events`. Allow outbound HTTPS to `fcm.googleapis.com`, `updates.push.services.mozilla.com` and `web.push.apple.com`.

For a delivery check, open `/notifications` on a supported device, select **Turn on** and grant permission. **Test alert** checks local display only. Close the app, then comment on a different writer’s published post from a second account. Tap the resulting alert to open the recipient's inbox. Check `push.inbox` jobs in Runwick if the alert does not arrive.
