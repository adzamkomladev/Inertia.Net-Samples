# TechLandier

An electronics storefront built with .NET 10 Minimal APIs, Inertia.Net 1.15.0 and Vue 3, with server-side rendering. Gadgets today, paid over time: the sample showcases a full commerce domain — catalog with inventory, checkout with card / mobile-money / pay-on-delivery, **buy-now-pay-later installment plans**, warranties, device insurance, repairs, reviews, deals, rider deliveries and complaints — with an admin dashboard and a customer dashboard.

## Live demo

[https://techlandier.temtem.dev](https://techlandier.temtem.dev) runs this sample with demo data.

- Admin: `inertia.demo42.techlandier.admin@yopmail.com`
- Customer: `inertia.demo42.techlandier.customer@yopmail.com`
- Password for both: `Password@12345`

For product creation, order/installment/care details, drivers, regions, store hours, team management and sound,
see the [user and admin guide](docs/USER_GUIDE.md).

## The domain in one pass

- **Catalog & inventory.** Products (`draft | active | archived`) with category, brand, specs JSON, compare-at price and a percent discount resolved by one `Pricing.Display` function; stock is guarded by conditional updates at checkout and every change writes a `StockMovement` (stock always equals the sum of movements). Low stock raises an admin `StockAlert` over SignalR.
- **Orders & payments.** Checkout is idempotent per `CheckoutAttemptId` (unique index + one transaction), snapshots the address and item prices, and walks a pure state machine `pending → paid → processing → shipped → delivered` (+ `cancelled`) writing an `OrderEvent` timeline row per hop. Payment methods: `card`, `mobile_money`, `pay_on_delivery` (cash reconciled on the delivery board); a simulated gateway settles in dev.
- **BNPL.** `PayPlan` (3/6/12 installments, 14 days apart, 5% fee baked in) requires a verified customer, at most two active plans and no overdue arrears. Crons: due-soon reminders (daily 07:00), overdue marking + financing pause (07:10), day-14 default escalation, and a Monday weekly statement email.
- **Care.** Warranties are auto-created per order item with `WarrantyMonths > 0` (serial editable, claims only inside the window); device insurance covers insurable products for 12 months (premium 15%, payout 90% of price); repair tickets run `received → quoted → repairing → ready → picked_up → closed` with a flat status history and quoted cost. Every decision notifies the customer (SignalR + email job).
- **Reviews.** Verified-purchase only (one per user per product, `OrderItemId` gate), aggregates maintained on the product row; admins can hide/unhide.
- **Deliveries & riders.** Delivery zones carry fees and ETA text (pay-on-delivery per zone); riders (`in_house | yango | bolt | uber | other`) are assigned on the admin board through `unassigned → assigned → picked_up → delivered` (+ `failed` with reason).
- **Complaints.** Public guest form + account tickets with SLA due dates by priority, staff replies (which re-open resolved tickets) and an hourly escalation cron.
- **Analytics.** Admin overview and `/admin/analytics` build KPIs/series from `SalesDailyStat` rollups; the deferred props load in parallel (each on its own `DbContext` from `IDbContextFactory`) and are cached with Inertia.Net 1.15.0's `.Cache()` (60 s TTL, 30 s stale, per-range keys and `sales`/`catalog` tags).

## Install and use offline

On a product page, choose **Save specs**. **Saved specs** keeps the specifications, warranty and price at the time you saved them. **Update copy** refreshes the snapshot. Check the current offer online before buying. Push covers orders, payments, care and support. Promotions and tips stay in the inbox.

Sign in and open the inbox at `/account/alerts` to install TechLandier or manage alerts on this device. Choose **Turn on** to request permission. You can pause, resume, test or turn off alerts. A generic lock screen message opens the inbox. On iPhone or iPad, use **Share → Add to Home Screen** and open the installed app first.

Saved text is public to anyone using this browser. Use **Remove** to delete a copy. Run `bun run build` in `src/TechLandier` to bundle the app and service worker. [Set up Web Push](docs/DEPLOY.md#installable-app-and-web-push) to enable delivery.

## How it uses Inertia.Net 1.15.0

| Feature | Where |
|---|---|
| `.Parallel()` | Home rails, admin overview and analytics, customer dashboard, order pages. Each loader opens its own `DbContext` from `IDbContextFactory<AppDb>`, since a context is not thread-safe |
| Page records + generated types | `ProductsPage` and `DealsPage` name their components once; `ClientApp/types/inertia.d.ts` follows the C# props and `ClientApp/types/routes.ts` follows the named endpoints |
| Scoped service loaders | Shared `notifications` uses `Prop<AlertsService, NotificationSummary>`; stale refreshes get their own scope |
| `UseInertiaRedirects()` | Cookie auth redirects Inertia visits to login/verify instead of a bare 401/403 |
| `.Cache(key, ttl, staleFor, tags)` | Categories, rails, KPIs, related products; keys carry the range or product id, and catalog/sales tags connect them to the mutations that invalidate them |
| Live props over **SSE + PostgreSQL backplane** | Notification bell, admin dashboards and order timelines refresh from any instance or worker without sticky sessions |
| `.SendWhenCached()` | On `/admin/analytics`, cached KPIs arrive with the page. The KPI strip renders independently of the deferred charts |
| `.Timeout()` | Admin analytics loaders are bounded at 5 s |
| `Vite.PageModule`, `Vite.StartDevServer` | First-visit page preload and `dotnet watch` development |
| `IInertiaCache` invalidation | Product/category edits, restocks, checkout, order transitions and installment payments remove only the affected tags |
| `Defer` with groups | Product reviews and related products; admin KPIs and charts |
| `Scroll` | Catalog and list pages (`<InfiniteScroll>`) |
| `PageRequest` + `ToPageAsync` (Inertia.Net.EntityFrameworkCore) | Every numbered console list: admin catalog/orders/credit/reviews/support and the alerts inbox bind `PageRequest` and page EF queries with `data`/`currentPage`/`total`/`lastPage` (`countTotal: false` on the live orders board and the inbox) |
| `MapInertia` | `/about` |
| Precognition | Registration |
| Embedded V8 SSR; warm the worker with `/` and cache only opted-in storefront routes. Set `Inertia__SsrRenderRevision` to the renderer build ID. | `InertiaSetup.cs`, `Features/Store/Store.cs`, `ClientApp/embedded.ts` |
| Link prefetch (data + page chunk), lazy XSRF cookie refresh, DevTools | `InertiaSetup.cs`, `ClientApp/lib/link-prefetch.ts` |

## Local development

Prerequisites: .NET 10 SDK, [Bun](https://bun.sh), Docker, and an external S3-compatible object store (optional — product cards render deterministic gradient art when no image is set; admin uploads replace the art).

1. Copy `.env.example` to `.env` and fill in credentials. The `.env` file is ignored by Git.
2. Start Postgres: `docker compose -f docker-compose.dev.yml up -d postgres` (host port 5433; the app defaults to `Host=localhost;Port=5432` — set `DATABASE_URL`).
3. Install frontend dependencies: `bun install --cwd src/TechLandier`.
4. Start Vite: `bun run --cwd src/TechLandier dev`.
5. Start the app: `dotnet watch --project src/TechLandier --urls http://localhost:5199`.

Migrations apply at startup (`DATABASE_URL` from `.env`, Postgres 18). In Development, emails are logged when no Maileroo key is configured. Vite renders pages while it runs; `bun run build` also writes `ssr/embedded.js` for the in-process V8 renderer used by the production image.

### Demo accounts

Seed with `dotnet run --project src/TechLandier -- --seed-demo` (database ready first). The deterministic (Bogus seed 42), resumable seeder creates 10 categories, 120 products with specs/deals, 400 orders across every status with payments and timelines, 60 BNPL plans (including one overdue story), warranties + claims, device insurances + claims, repair tickets, verified reviews, tickets with staff replies, rider deliveries, alerts and 30 days of sales rollups. Demo logins (password `Password@12345`):

| Role | Email |
|---|---|
| Admin | `inertia.demo42.techlandier.admin@yopmail.com` |
| Customer | `inertia.demo42.techlandier.customer@yopmail.com` (plus `customer2@`, `customer3@`) |

Demo mail is captured locally and never sent externally.

## Deploy

Compose or the image alone against external PostgreSQL (for example a self-hosted Coolify database), on a VPS, Coolify or Dokploy:
see [docs/DEPLOY.md](docs/DEPLOY.md).

## Checks

```bash
bun run --cwd src/TechLandier build
dotnet build TechLandier.slnx -warnaserror
dotnet test TechLandier.slnx
```

The integration tests create a unique Postgres database per fixture and drop only that generated test database when the fixture is disposed. They target `Host=localhost;Port=55432;Username=inertiablog;Password=local-dev-password` by default; set `INERTIA_TEST_CONNECTION` to a disposable Postgres before running them. Upload assertions also need an S3 public base, for example `S3_PUBLIC_URL=http://localhost/uploads`, so image URLs do not fall back to presigning without credentials.

## Search

Product search runs in PostgreSQL only: a generated, GIN-indexed `tsvector` over name, brand, keywords and summary (`websearch_to_tsquery`, ranked by `ts_rank`), plus `pg_trgm` on the name for substrings and typos. The `PostgresSearch` migration creates the extension, the column and both indexes; there is nothing to sync or reindex.

## Live updates

SignalR at `/realtime` (the `StoreHub`) pushes `OrderChanged {orderNumber, status, paymentStatus}` and `Notification` to the `admins` group, `OrderTimelineUpdated {orderNumber}` to the owning customer whenever their order, delivery, plan, care item or ticket changes, and `StockAlert {productId, stock}` when stock crosses its threshold; the still-raw hub carries the toast wording. The props themselves — the notification bell, the admin dashboards and order timelines — are Inertia.Net 1.15.0 live props over **Server-Sent Events** at `/inertia-live` (`users.{id}` per-user and `admins` role channels plus public `orders.{number}` channels). A **PostgreSQL LISTEN/NOTIFY backplane** carries each publish from the worker (and from any web instance) to every instance, so dashboards stay live without polling or a client-side hub handler.

The hub accepts same-origin browser connections and has no client mutation methods; admins join the `admins` group automatically from their role claim. The raw hub is process-local, so its toasts still need a SignalR backplane for several instances. Live props are different: SSE needs no sticky sessions, and the PostgreSQL backplane already forwards them across instances and workers.

## Feature files and scheduled work

Each feature has a routing file (`Orders/Orders.cs`, ...) and a scoped service (`OrderService.cs`, ...). Route handlers are thin: HTTP concerns, `Render(...)` and the Inertia props. The service owns the queries, mutations, state machines, job staging and realtime signals. Commands return a `SaveResult` (`Features/SaveResult.cs`) that renders itself as back-with-errors, flash, redirect or 404, so most handlers are one line. `*Models.cs` / `Catalog.cs` hold the EF entities and constants; DTO records live next to the service that returns them.


`Cron/CronSetup.cs` registers every entry in `Cron/CronJobs.cs` as a **Runwick** schedule and applies `CRON_*` / `Cron__<name>` overrides. Set `CRON_ENABLED=false` to disable the scheduler. Runwick applies its own schema to the same PostgreSQL database (`DATABASE_URL`) at startup and materializes due occurrences as `cron.scheduled` jobs; the `cron` pool runs them one at a time, and schedule overlap is serialized. The schedule: `sales-rollup` */15 min · `bnpl-reminders` 07:00 daily · `bnpl-overdue` 07:10 daily · `bnpl-statement` Mon 08:00 · `ticket-escalation` hourly · `order-timeout` hourly (cancels stale unpaid orders, releases stock) · `prune-product-views` 03:00 · `orphan-assets` hourly · `prune-unverified` 04:00. Schedule overrides are applied when a schedule is first registered; use `CRON_ENABLED=false` or the dashboard afterwards.

App jobs are Runwick jobs (`Jobs/Jobs.cs`, registered in `Runwick/RunwickSetup.cs`) staged in the same PostgreSQL transaction as the business write, so the job and the write commit together. They retry with backoff: on the `mail` queue `SendVerificationEmail` (the handler mints the link), `OrderPaidEmail`, `OrderShippedEmail`, `OrderCancelledEmail`, `OrderRefundEmail`, `InstallmentPaidEmail`, `InstallmentReminderEmail` (reminder | overdue), `InstallmentStatementEmail`, `TicketReplyEmail`, `CareDecisionEmail`; on the `events` queue `RealtimePush` and `DeleteAssets`.

## Runwick dashboard and demo jobs

Runwick runs every background job and the schedules; the demo job pools exist only when `RUNWICK_DEMO_ENABLED` is on (default: Development only). The management dashboard and API use their own cookie login, separate from the storefront/admin cookie:

- Dashboard: `/runwick` (the local instance below runs at `http://localhost:5100/runwick`; sign in `Admin` / `Admin@12345` in Development; elsewhere the app refuses to start until you set `RUNWICK_ADMIN_USERNAME` / `RUNWICK_ADMIN_PASSWORD`).
- Management API: `/runwick-api/v1` (same cookie; mutations also need Runwick's antiforgery token).
- Demo catalog: `GET /demo/jobs`.
- Trigger one job: `POST /demo/jobs/{kind}`.
- Trigger a batch: `POST /demo/jobs/{kind}/batch?count=100` (1–100, default 100).

| Kind | Work | Queue | Pool |
|---|---|---|---|
| `100ms` | `Task.Delay(100)` | `demo-fast` | fixed 4 |
| `500ms` | `Task.Delay(500)` | `demo-scaled` | auto 1–8 |
| `2s` | `Task.Delay(2s)` | `demo-scaled` | auto 1–8 |
| `10s` | `Task.Delay(10s)` | `demo-slow` | auto 1–4 |
| `30s` | `Task.Delay(30s)` | `demo-long` | auto 1–4 |

The demo endpoints are unauthenticated by design and dispatch side-effect-free sleep jobs; remove them before a real deployment. No demo data is seeded: the dashboard and triggers work against an empty database.


AI workflow setup: [docs/ai/README.md](docs/ai/README.md). Feature conventions: [AGENTS.md](AGENTS.md). Optional worker/cron tuning: [docs/DEPLOY.md](docs/DEPLOY.md).


### Create an administrator from the terminal

```powershell
dotnet run --project src/TechLandier -- --create-admin
```

Enter the name, email and password when prompted (password input is hidden). Existing accounts are never overwritten.
Use the team screen to add or remove administrators. Demo passwords are `Password@12345` and demo emails use `@yopmail.com`.
Rerunning `--seed-demo` updates old seeded credentials once without resetting live data. Migrations apply automatically.

Store settings are at `/admin/settings`; team management at `/admin/team`. Order rows now open their detail pages; installment plans and care cases have dedicated details. Store and delivery hours appear on the home and checkout pages. Enable notification chimes with the speaker button.
