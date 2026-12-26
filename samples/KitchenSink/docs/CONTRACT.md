# KitchenSink contracts

The Vue pages are the upstream inertiajs/demo-v3 UI. Keep component names, prop names and route URLs stable;
the pages, the page smoke tests and the Playwright suite rely on them.

## Shared props

| Key | Shape | Notes |
|---|---|---|
| `name` | string | App name from `App:Name` |
| `auth.user` | `{ id, name, email, email_verified_at, created_at, updated_at } \| null` | Loaded from the database per request |
| `sidebarOpen` | bool | `sidebar_state` cookie, default true |
| `queryMethod` | bool | `Demo:QueryMethod`; hides the QUERY demos |
| `demoResetAt` | ISO timestamp \| null | Live prop on `public:demo`, event `DemoDataReset` |

`errors` and `flash` are supplied by Inertia.Net's session state store.

## Reloads

- A full `/dashboard` visit starts the deferred counts request while the client bundle loads.
  Only the `totalContacts,totalOrganizations,recentNotesCount` group on this path can start early.
- `ClientApp/lib/inertia-props.ts` runs before `createInertiaApp`. It reuses that request and restores
  unchanged props or rows on partial reloads. Treat the restored values as read-only. Clients without
  the helper receive full values.
- Dashboard polls request `recentActivity`. The server can send just the changed rows.
  On `/features/data-loading/partial-reloads` the server can omit unchanged `users` and `stats`.
- After a deployment, partial reloads for the same component keep the tab's asset version.
  Keep prop shapes compatible for one deployment. Full visits with an old version still receive a 409.

## CRM

| Method | Path | Result |
|---|---|---|
| GET | `/dashboard` | `Crm/Dashboard`; `recentActivity` now, stats deferred |
| GET | `/contacts?search=&favorite=&cursor=` | `Contacts/Index`; `contacts` Scroll prop, 15 per page |
| GET | `/contacts/create` | `Contacts/Create`; `organizations` |
| POST | `/contacts` | Create and redirect to show |
| GET | `/contacts/{id}` | `Contacts/Show`; `notes` deferred |
| GET | `/contacts/{id}/edit` | `Contacts/Edit`; `contact`, `organizations` |
| PUT/PATCH | `/contacts/{id}` | Update and redirect to show |
| DELETE | `/contacts/{id}` | Delete and redirect to index |
| POST | `/contacts/{id}/favorite` | Toggle and `Back()` |
| POST | `/contacts/{id}/notes` | Create note and `Back()` |
| GET | `/organizations?search=&page=` | `Organizations/Index`; `organizations.data` + `meta.links` |
| GET | `/organizations/{id}` | `Organizations/Show`; `contacts` Scroll prop |
| PUT/PATCH | `/organizations/{id}` | Rename and `Back()` |

All CRM routes require authentication. JSON bodies and form posts are both accepted.

## Showcase

`/features/forms/*`, `/features/navigation/*`, `/features/data-loading/*`, `/features/prefetching/*`,
`/features/state/*`, `/features/layouts/*`, `/features/events/*`, `/features/errors/*` and `/features/http/*`
follow the upstream page list. Notable protocol behavior:

- `QUERY /features/navigation/links` and `/query-visits` are safe reads and skip antiforgery validation.
- `GET /features/events/location-event/deploy` resolves to asset version `new-asset-version-hash`; the Inertia
  middleware answers a current client with `409`, `X-Inertia-Location` and the new version.
- `POST /features/forms/precognition` answers Precognition requests with `204` + `Precognition-Success: true`
  or `422` + `Precognition: true`, limited to `Precognition-Validate-Only`.
- `GET /features/data-loading/big-integers` calls `.PreserveBigIntegers(preserve)`; when `preserve` is not `0`
  the long is written as `$bigint`, with `?preserve=0` as a JSON number so the browser rounds it.
- `GET /features/data-loading/timeouts` defers `fast`, `withinLimit`, `tooSlow`, `parallelA` and `parallelB`;
  `tooSlow` has a 200 ms deadline and is rescued, and `X-Force-Success` makes its retry succeed.
- `GET /features/data-loading/server-cache` caches `cached` for 5 minutes fresh / 5 minutes stale under tag
  `demo-server-cache`; `POST /features/data-loading/server-cache/invalidate` evicts it.
- `POST /features/data-loading/live-props/votes|reactions|ticks` return `204`; ticks run on a background queue.
  Reactions resolve `reactions` through `BroadcastPropsAsync` before publishing.

## Live props

All listeners are on the public `demo` channel:

| Event | Props |
|---|---|
| `VoteCast` | `votes`, `yourVote` (reload; the event also carries `visitor`/`framework` for the log) |
| `ReactionAdded` | `reactions` (carried values) |
| `CounterTicked` | `ticks`, `slowTicks` (slowTicks throttled to 3 s) |
| `DemoDataReset` | shared `demoResetAt` |

`demo:reset` is `dotnet run --project src/KitchenSink -- --reset-demo`. It replaces contacts, organizations,
notes and live data in one transaction, keeps the shared user, then publishes `DemoDataReset`.

The client chooses the live transport at build time: SSE by default (`VITE_LIVE_TRANSPORT` unset), or
`VITE_LIVE_TRANSPORT=signalr` for the hub mounted at `/inertia-live/signalr`. The server maps both endpoints.

## Runwick 0.4 workflows

Authenticated `POST /features/data-loading/live-props/ticks` durably starts `live.tick-burst` before returning 204. One Runwick SQLite worker consumes `default`. Each of 20 increments commits with its step checkpoint; `CounterTicked` publishes afterward and can repeat on retry. A 200 ms durable wait separates steps; actual spacing depends on worker load. Demo reset clears ticks but does not cancel in-flight bursts.
