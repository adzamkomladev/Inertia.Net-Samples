# Inkwell

A multi-user publishing platform: write essays in markdown, follow writers, get a personal feed, see how your posts
read. .NET 10 Minimal APIs, Inertia.Net 1.15.0 and React 19 with server-side rendering, on SQLite. One container.

## Features

See the [administration guide](docs/USER_GUIDE.md) for demo access, terminal admin creation, team management,
settings and notification sound.

- Accounts with email verification and password reset (ASP.NET Core Identity), Precognition-validated forms.
- Markdown editor with drafts, cover images (S3-compatible storage) and up to five topics.
- Latest, **For you** (ranked from your likes, comments and reads) and **Following** feeds; people directory and
  profiles; likes, reposts, bookmarks, archives, threaded responses.
- SQLite FTS5 search ranked with bm25 and highlighted snippets.
- Cookie-free page-view analytics with salted daily hashes.
- Live post counters, notifications and analytics over one Server-Sent Events stream (Inertia.Net 1.10 live props,
  no client hub library); weekly and daily recommendation emails.

## Install and use offline

Open a published essay and choose **Save offline**. **Offline reading** lets you read the text without a connection, even after closing the app. **Update copy** refreshes a saved essay. Every new inbox item can trigger a push, including likes, comments and onboarding tips.

Sign in and open the inbox at `/notifications` to install Inkwell or manage alerts on this device. Choose **Turn on** to request permission. You can pause, resume, test or turn off alerts. A generic lock screen message opens the inbox. On iPhone or iPad, use **Share → Add to Home Screen** and open the installed app first.

Saved text is public to anyone using this browser. Use **Remove** to delete a copy. Run `bun run build` in `src/Inkwell` to bundle the app and service worker. [Set up Web Push](docs/DEPLOY.md#installable-app-and-web-push) to enable delivery.

## How it uses Inertia.Net 1.15.0

| Feature | Where |
|---|---|
| `Scroll` + keyset cursors | Feeds, people, profiles, bookmarks (`<InfiniteScroll>` with a virtualized list). Timelines, the latest feed and comments keyset via `ToCursorPageAsync` (Inertia.Net.EntityFrameworkCore, newest-first over `(createdAt, id)`); people keyset ascending over `Id`; FTS5 search offsets via `Pagination.PaginateAsync` (rank has no keyset). Routes bind `CursorRequest`/`PageRequest` |
| Page records + generated types | `FeedIndexPage` and `UsersIndexPage` name their components once; `ClientApp/types/inertia.d.ts` follows the C# props and `ClientApp/types/routes.ts` follows the named endpoints |
| Compiled EF Core cursor | `PostsService.CommentsPager` reuses a query filtered by post ID, ordered by creation time and comment ID |
| Scoped service loaders | Shared `auth` and `notifications` use `Prop<TService, T>`, so request loads share the request's `DbContext` and stale refreshes get their own scope |
| `UseInertiaRedirects()` | Cookie auth redirects Inertia visits to login/verify instead of a bare 401/403 |
| Live props over **SSE** | Notification badge/inbox, analytics dashboards, post counters and feed events on one `/inertia-live` stream (no SignalR client) |
| `Defer` with groups | Post responses; analytics summary and charts |
| `.Timeout()` + `.Parallel()` | Analytics props, each loader on its own `DbContext` from `IDbContextFactory<AppDb>`; top posts is bounded at 5 s |
| `Props.CacheMaxBytes`, `Vite.PageModule`, `Vite.StartDevServer` | Bounded prop cache, first-visit page preload and `dotnet watch` development |
| `.Cache(key, ttl, staleFor, tags)` | Analytics props, keyed by user, post, range and window; tagged per user/post and served stale while one request refreshes |
| `.SendWhenCached()` | A cached summary arrives with the author or post analytics page. A cache miss defers it along with the charts |
| `IInertiaCache` invalidation | Creating, updating or deleting a post removes that author's analytics entries immediately |
| `Once` | Shared `appName` |
| `MapInertia` | `/posts/create` |
| SSR + SSR cache with `StaleFor` | Public post list and post pages; an expired render is served while one request refreshes it. Private pages render on the client |
| SSR prewarm (`Ssr.Cache.PrewarmPaths`) | `/posts` is rendered and cached once the Node sidecar is ready; override with `Inertia__SsrPrewarmPaths__0` or disable with `Inertia__SsrPrewarm=false` |
| Precognition | Login and registration |
| Link prefetch (data + page chunk), lazy XSRF cookie refresh, DevTools | `InertiaSetup.cs`, `ClientApp/lib/link-prefetch.ts` |

## Run it locally

Prerequisites: .NET 10 SDK, Bun 1.3+, an S3-compatible endpoint (only for uploads).

```sh
cp .env.example .env
bun install --cwd src/Inkwell
bun run --cwd src/Inkwell dev              # Vite
dotnet watch --project src/Inkwell         # http://localhost:5100
```

- Demo data: `dotnet run --project src/Inkwell -- --seed-demo` creates 5,000 users and 40,000 posts. Use an empty database if previously seeded with different counts.
- With `EMAIL_API_KEY` empty, emails go to the console.
- Local S3: `docker compose -f docker-compose.dev.yml --profile local-storage up -d` (RustFS on :9000).
- Checks: `bun run --cwd src/Inkwell typecheck`, `bun run --cwd src/Inkwell build` (client + SSR) and `dotnet test`.
- Migrations: `dotnet ef migrations add <Name> --project src/Inkwell -o Data/Migrations`.

## Live demo

[https://inkwell.temtem.dev](https://inkwell.temtem.dev) runs this sample with demo data.

- Admin: `inertia.demo42.00000@yopmail.com`
- Password: `Password@12345`

## Deploy

One image, a `/data` volume, port 8080. See [docs/DEPLOY.md](docs/DEPLOY.md) for a plain VPS, Coolify and Dokploy.

## Layout

```
src/Inkwell/
  Program.cs                composition root and CLI flags
  Features/<Feature>/       <Feature>Feature.cs (routes, HTTP only) + <Feature>Service.cs (queries, rules)
  Data/                     AppDb, entities, migrations, demo seeder
  Jobs/, Cron/              durable job queue and Runwick schedules
  Runwick/                  dashboard auth, schedules, demo pools and SQLite bootstrap
  Infrastructure/           setup, storage, email, realtime
  ClientApp/                React pages, layouts, components (app.tsx, ssr.tsx)
tests/Inkwell.Tests/
```

More on feeds, recommendations and the daily digest: [docs/SOCIAL_FEATURES.md](docs/SOCIAL_FEATURES.md).

Runwick shares the app's SQLite file for schedules and adds a dashboard at `/runwick` (`Admin` / `Admin@12345` by
default; override with `RUNWICK_ADMIN_USERNAME` / `RUNWICK_ADMIN_PASSWORD`). Open demo triggers are at `GET /demo/jobs`,
`POST /demo/jobs/{kind}` and `POST /demo/jobs/{kind}/batch?count=100`. The existing `Jobs` table remains the
transactional outbox for email/realtime/discovery work.


AI workflow setup: [docs/ai/README.md](docs/ai/README.md). Feature conventions: [AGENTS.md](AGENTS.md). Optional worker/cron tuning: [docs/DEPLOY.md](docs/DEPLOY.md).


### Create an administrator from the terminal

```powershell
dotnet run --project src/Inkwell -- --create-admin
```

Enter the name, email and password when prompted (password input is hidden). Existing accounts are never overwritten.
Use the team screen to add or remove administrators. Demo passwords are `Password@12345` and demo emails use `@yopmail.com`.
Rerunning `--seed-demo` updates old seeded credentials once without resetting live data. Migrations apply automatically.

Team management is at `/admin/team` (also in the admin account menu). On existing databases, bootstrap an admin with the command above. On fresh demo databases the first demo user, `inertia.demo42.00000@yopmail.com`, is an admin. Enable notification chimes with the speaker button.
