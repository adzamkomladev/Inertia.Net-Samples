# Route & prop contract

Frontend types live in `ClientApp/types/index.d.ts`. JSON is camelCase. All non-GET requests need the antiforgery
header (`X-XSRF-TOKEN` from the `XSRF-TOKEN` cookie); Inertia's router adds it automatically, `fetch` callers must add it.

Route handler methods (in the feature `.cs` route files) compose the Inertia response; services return plain data/outcomes.

`MONGO_MODE=single` (default outside production Compose) executes transaction callbacks in a session without
cross-document rollback. `MONGO_MODE=replica` requires a replica set or sharded cluster and wraps those callbacks
in transactions. This includes booking writes, refunds, lot creation, registration, upload cleanup and demo seeding.
Single-document guards remain atomic in either mode; single-mode failures may require partial-data repair.
Routes and props are unchanged. See DEPLOY.md for connection settings.

`--initialize` creates indexes and exits; app replicas run with `Database:InitializeOnStartup=false` and rely on
the one-shot service. `--seed-demo` and `--create-admin` still initialize. In Development every HTTP response carries
`X-App-Replica` (never sent elsewhere; HAProxy adds `X-Replica`); clients and tests may use them for acceptance but must not depend on
a particular replica. Cached props and SSR renders live in a shared versioned Redis namespace; see CACHING.md.
Cached props are display data only and never authorize a request.
Rate-limit policies (`auth`, `register`, `verification`, `bookings`, `uploads`, `views`, `writes`) are fixed one-minute windows kept in Redis by
`RedisFixedWindowRateLimiter`, so a limit holds across replicas and fails closed when Redis is down. Their per-address
windows are sized for a whole room behind one NAT (see the budget comments in `Infrastructure/Setup/AuthSetup.cs`);
signed-in callers key their tight per-user windows by identity (`user:{id}`) and anonymous sign-ins are guarded per
account in `AuthService`. HTML documents carry a CSP
(`SecurityHeadersMiddleware`) whose `connect-src` allows same-origin HTTP and the same-host WebSocket used by SignalR (`/realtime`,
`/inertia-live`); auth and antiforgery cookies are `Secure` outside Development unless `AUTH_SECURE_COOKIES=false`.

## Public / storefront

| Method | Path | Auth | Result |
|---|---|---|---|
| GET | / | public | `Home` { hero + lot cards + how-it-works } |
| GET | /lots?q=&type=&maxPrice=&sort=&page= | public | `lots/Index` { lots: Page<LotCard> (Scroll, wrapper `data`, totals/lastPage from Inertia.Net.MongoDB), filters: { q, type, maxPrice, sort } } |
| GET | /lots/{id} | public | `lots/Show` { lot, spots: SpotView[], tariff, stats } — spot map is live via SignalR |
| GET | /lots/{id}/book?spot=&windowType=&date=&timeFrom=&timeTo=&daysOfWeek=&weeks= | verified | `lots/Book` { lot, tariff, spots, spotsWindow, prefillSpot, vehicles: VehicleView[] (the signed-in user's saved plates; the default prefills the plate) }. The window query uses the POST's lot-local fields. With a valid window (inside the lot's hours) `spots[].state` is the bay's state for that window: `blocked`, `booked` when a Scheduled/Active occurrence of a Confirmed reservation overlaps any slot, else `free`; `spotsWindow` echoes it (`single\|date\|timeFrom\|timeTo` or `recurring\|timeFrom\|timeTo\|daysOfWeek\|weeks`). Without one, `spots` are the live states and `spotsWindow` is null. The page sends the window on a debounced partial reload (`only: ['spots','spotsWindow']`); two reads (lot's confirmed reservations, then one occurrences `$in` + overlap query) |
| GET | /about, /policies | public | `about/Policy` { page: "about"\|"policies" } |
| GET | /error | public | `Error` { status } |
| GET | /ping | public | 204 No Content — the client heartbeat (browser online state plus a 20 s fetch, see `lib/offline.svelte.ts`) proves the session is alive; unnamed so the route generator skips it |

## Customer (auth + verified)

| Method | Path | Result |
|---|---|---|
| GET | /account | `account/Index` { account: { kpis, nextVisit, activeSession (with windowEndUtc and lotPhone: past the window end the card shows the overstay and a call-the-lot link), unreadAlerts } } |
| GET | /account/bookings?view=upcoming\|past&page= | `account/Bookings` { bookings: BookingView[] (20 per page), page, hasMore, view }. `upcoming` (default): confirmed bookings not yet ended, soonest next visit first; `past`: cancelled, completed or ended, latest end first (index `user_end`) |
| POST | /account/bookings | body { lotId, spotId, windowType, date?, timeFrom?, timeTo?, daysOfWeek?, weeks?, startAtUtc?, endAtUtc?, plateNo?, insurance, method, attemptId?, note? } → booking + payment + toast. `date`/`timeFrom`/`timeTo`/`daysOfWeek` are read on the lot's clock (`Lot.TimeZoneId`) and stored as UTC instants; a weekly 09:00 stays 09:00 local across DST, and a time inside a spring-forward gap moves on by the gap's real length (02:15 on Lord Howe's 30-minute change becomes 02:45) and a repeated fall-back time resolves to standard time, the later instant (client `zonedToUtc` and server `LotTime.ToUtc` agree). `startAtUtc`/`endAtUtc` remain for API clients when `date` is absent. Any bay that is not blocked and has no overlapping booking can be reserved (a car parked now or another day's booking does not block it); in replica mode the booking transaction first bumps `Spot.BookingVersion` and re-checks overlaps after that write, so concurrent bookings of one bay conflict on the spot document and the loser (even one that stalled) returns the `spotId` error (409 path); single mode, with no transactions, inserts the booking as `pending` (nothing pays, checks in or emails against it) and re-checks overlaps excluding itself: a booking that then sees another withdraws (deletes its rows, frees the bay if nothing else holds it) and retries up to twice after a random pause, else returns the same `spotId` error; a passing booking becomes `confirmed`. Two racing bookings never both keep the bay. For an Inertia visit a passing POST renders the customer's `account/Booking` page inline instead of redirecting and visiting it again (the page object's `url` is the destination, the toast is flashed, and the antiforgery cookie is re-issued); errors and plain posts keep the mapped response |
| GET | /account/bookings/{id} | `account/Booking` { booking: BookingView (with `lotTimeZoneId`), payment, refund, sessions, policy, cancelPreview: { rule, amountCents, paid, nextStartAtUtc } \| null }. `cancelPreview` is what cancelling now would request under RefundRules (null once nothing is left to cancel; `amountCents` 0 when unpaid) |
| GET | /account/bookings/{id}/receipt.pdf | PDF attachment `receipt-{id8}.pdf` (application/pdf, generated per request, `Cache-Control: private, no-store`); owner or admin, 404 missing, 403 another user's booking |
| GET | /account/bookings/{id}/refund-receipt.pdf | PDF attachment `refund-receipt-{id8}.pdf`; same authorization; 404 when the booking has no refund |
| GET | /dev/emails, /dev/emails/{name}?format=text | Development only (unmapped elsewhere): index of every email template, rendered HTML or plain text with sample data |
| POST | /account/bookings/{id}/cancel | → refund requested per rule matrix + toast; refused only while a session is open on this booking's own windows |
| POST | /account/bookings/{id}/pay | body { method } → payment paid (mock gateway) + toast |
| GET | /account/payments?page= | `account/Payments` { payments (20 per page, newest first; a paid charge reads `refund_pending` while its booking's cancellation refund is requested or approved, `refunded` once paid out), refunds (those of the payments on the page), page, hasMore } |
| GET | /account/insurance | `account/Insurance` { policies + claims } |
| POST | /account/insurance/{policyId}/claims | body { kind, description, incidentOn } → Back() |
| GET | /account/alerts | `account/Alerts` { alerts } |
| POST | /account/alerts/read | marks all read → Back() |

## Guard console (role `guard`)

| Method | Path | Result |
|---|---|---|
| GET | /guard?lot= | `guard/Console` { lots, lotId, lotTimeZoneId, spots, queue (today's occurrences), openSessions (each with `windowEndUtc`, the booked window's end, where overstay grace starts), exitedSessions }; every time shows on the lot's clock |
| POST | /guard/check-in | body { spotId, plateNo } → Back() + toast; validates occurrence window ±15 min; the bay may be Booked or Free (a bay with another booking ahead is returned to Booked, not Free, by checkout, no-show and cancel) |
| POST | /guard/check-out | body { sessionId } → Back() + toast |
| POST | /guard/sessions/{id}/resolve | body { note } → resolves overstay + toast |
| GET | /guard/board | `guard/Console` { boardOnly: true, lots, openSessions, exitedSessions } |
| GET | /guard/incidents?lot=&status= | `guard/Incidents` { lots, filterLot, filterStatus, incidents }; each incident carries `lotTimeZoneId` and its times print on that clock |
| POST | /guard/incidents | body { lotId, kind, plateNo?, description } → Back() |
| POST | /guard/incidents/{id}/resolve | body { note } → Back() |

## Admin (role `admin`)

| Method | Path | Result |
|---|---|---|
| GET | /admin | `admin/Index` { overview: kpis + needs-attention counters } |
| GET / POST | /admin/lots | `admin/Lots` { lots } / create → Back() + toast |
| GET | /admin/lots/{id} | `admin/Lot` { lot, spots } |
| PUT | /admin/lots/{id} | update tariffs/details → Back() + toast |
| POST | /admin/lots/{id}/spots/{spotId}/override | body { state, note } → Back() (manual block/clear) |
| GET | /admin/bookings?q=&status= | `admin/Bookings` { bookings, query, statusFilter }; literal case-insensitive customer name/email, lot or plate search before newest-100 limit |
| GET | /admin/bookings/{id} | `admin/Booking` { booking, payment, occurrences, sessions }; `booking.lotTimeZoneId` (also on `admin/Bookings` rows) |
| POST | /admin/bookings/{id}/cancel | admin cancellation → Back() + toast |
| GET | /admin/sessions?q= | `admin/Sessions` { openSessions, exitedSessions, query } (rows carry `lotTimeZoneId`); literal case-insensitive plate, lot or bay search before newest-100 exit limit |
| POST | /admin/sessions/{id}/force-close | body { note } → Back() |
| GET | /admin/refunds | `admin/Refunds` { pending, decided } |
| POST | /admin/refunds/{id}/approve | body { amountCents } → Back() + toast |
| POST | /admin/refunds/{id}/pay | commits the refund, then queues the `mail.refund-paid` job → Back() + toast |
| POST | /admin/refunds/{id}/reject | body { note } → Back() + toast |
| GET | /admin/insurance | `admin/Insurance` { policies, claims } |
| POST | /admin/claims/{id}/approve · /pay · /reject | → Back() + toast (pay and reject queue the `mail.claim-decision` job) |
| GET | /admin/incidents?lot=&status= | `admin/Incidents` { lots, filterLot, filterStatus, incidents } (rows carry `lotTimeZoneId`) |
| GET | /admin/users?q=&role= | `admin/Users` { users: AdminUserRow[], query, roleFilter }; literal case-insensitive name/email search and role filter before newest-200 limit |
| POST | /admin/users | body { name, email, password }; creates an unverified customer (role always customer), hashes password, validates and rejects duplicate emails → Back() + toast |
| GET | /admin/users/{id} | `admin/User` { detail: { user: AdminUserRow, bookings: BookingView[] } }; newest 100 account bookings, no credentials; 404 for missing account |
| POST | /admin/users/{id}/verify | toggle email verification → Back() |
| GET | /admin/analytics?days=7\|30\|90&lot= | `admin/Analytics` { days, lotFilter, lots, kpis: Defer group `kpis` (.Cache `lots:{lotId}:{days}:{prop}` 60 s), series: Defer group `charts` (.Cache), topLots: Defer group `charts` (.Cache), refundMix: Defer group `charts` (.Cache) } |

## Auth & account

| Method | Path | Auth | Result |
|---|---|---|---|
| GET / POST | /login, /register, /logout, /email/verify(+confirm), /email/verification-notification | guest/signed in | `Auth/Login`, `Auth/Register`, `Auth/VerifyEmail`; redirects + flash/toast as before. A successful login goes to a safe local `returnUrl` when one was requested, otherwise to the role home: `/guard` for guards, `/admin` for admins, `/lots` for customers. For Inertia visits the customer landing renders `lots/Index` inline, registration renders `Auth/VerifyEmail` inline and logout renders `Auth/Login` inline (after clearing the request principal) — the page object's `url` is the destination and the antiforgery cookie is re-issued with the new identity; plain posts keep the redirect. Failed sign-ins are also guarded per account (30 attempts per 5 min in-process, then the guard answers instead of the database), because the per-address `auth` window is sized for a whole room behind one NAT |
| GET / POST | /forgot-password | guest | `Auth/ForgotPassword`; POST { email } → Back() with no flash whatever the address (the page shows a sent state); queues `mail.password-reset` only for a non-demo account; rate limit `password-reset` (the room-sized per-address window; the single-use reset token is the real identity) |
| GET / POST | /reset-password?token= | guest | GET renders `Auth/ResetPassword` { token, email } for a live token, else redirect /forgot-password + error toast. POST { token, password, passwordConfirmation } → /login + toast; sets the password, rotates `User.SessionStamp` (older cookies are signed out) and marks the email verified. Tokens: data protection, 60 min, bound to the current password hash, so single use. Rate limit `auth` |
| GET / PUT | /account/profile | verified | `account/Preferences` shared { profile, preferences, vehicles } |
| GET / PUT | /account/preferences | verified | theme cookie + notification toggles → Back() + toast |
| PUT | /account/vehicles | verified | body { vehicles: [{ plate, label?, isDefault }] } replaces the saved list (max 5, plates uppercased and unique, exactly one default) → Back() + toast; list errors under `vehicles` |
| POST | /uploads/presign · /uploads/{id}/confirm | signed in | JSON as before (avatar uploads); PNG/JPEG/WebP/GIF only (max 5 MB), the presigned PUT signs the exact Content-Length, confirm checks size, type and magic bytes and deletes a mismatching object; 422 ValidationProblem on bad type/size; 429 problem JSON when rate limited |
| GET | /email/unsubscribe/promo?token= | anonymous | data-protected promo unsubscribe (token TTL 180 days) |

## Runwick operations

| Method | Path | Auth | Result |
|---|---|---|---|
| GET / POST | /runwick, /runwick-api/v1/... | Runwick cookie | Dashboard and management API (separate login; `Admin` / `Admin@12345` in Development only) |
| GET / POST | /runwick-login, /runwick-logout | anonymous / Runwick cookie | Sign-in form and sign-out |
| GET | /demo/jobs | admin | Demo job catalog and trigger URLs; mapped only when `RUNWICK_DEMO_ENABLED` (default: Development only) |
| POST | /demo/jobs/{kind} · /demo/jobs/{kind}/batch?count=100 | admin | Dispatch one or up to 100 side-effect-free sleep jobs (needs the antiforgery header) |

The dashboard login is rate limited (the `auth` policy), and `POST /runwick-logout` refuses a browser `Origin` that is not this host. Outside
Development the host refuses to start while the dashboard still uses `Admin` / `Admin@12345`: set `RUNWICK_ADMIN_USERNAME` and
`RUNWICK_ADMIN_PASSWORD`.

### Jobs

Runwick runs every background job; the Mongo `jobs` collection and its custom worker are gone (the collection is dropped at startup). Every replica runs a worker and the scheduler against the shared Redis store; job claims and schedule materialization are atomic there, so each job and each occurrence runs once cluster-wide (`JOBS_ENABLED=false` / `CRON_ENABLED=false` opt a web-only replica out).
Payloads carry ids only; handlers load the rows and render the email, so a retry always mails current content.

| Job (name) | Queue | Dispatched by | Uniqueness | Executions |
|---|---|---|---|---|
| `SendVerificationEmail` (`mail.verification`) | mail | register, resend | while active, per user | 5 |
| `SendPasswordResetEmail` (`mail.password-reset`) | mail | POST /forgot-password (non-demo accounts); the link is minted when the job runs | while active, per user | 5 |
| `NoShowEmail` (`mail.no-show`) | mail | `no-show-check` cron, per released window; states the refund the sweep requested | 30 days, per occurrence | 5 |
| `OverstayEmail` (`mail.overstay`) | mail | `overstay-check` cron, per newly flagged session; skipped if the car has left | 30 days, per session | 5 |
| `SessionEndedEmail` (`mail.session-ended`) | mail | session close (handler checks `EmailOnCheckout`) | 30 days, per session | 5 |
| `RefundPaidEmail` (`mail.refund-paid`) | mail | admin pays a refund | 30 days, per refund | 5 |
| `BookingConfirmedEmail` (`mail.booking-confirmed`) | mail | a booking commits (`BookingsService.CreateAsync`); skipped if cancelled before it runs | 30 days, per reservation | 5 |
| `ReservationReminderEmail` (`mail.reservation-reminder`) | mail | `reservation-sweeper` cron, one batch | 2 days, per occurrence | 5 |
| `ClaimDecisionEmail` (`mail.claim-decision`) | mail | claim paid / rejected | 30 days, per claim and decision | 5 |
| `DeleteAssets` (`events.delete-assets`) | events | rejected upload, `orphan-assets` cron | none (deleting a key twice is harmless) | 5 |
| `RealtimePush` (`events.realtime-push`) | events | every realtime trigger and alert | none | 3 |
| `ScheduledCronJob` (`cron.scheduled`) | cron (1 at a time) | Runwick schedules | per schedule occurrence | 1 |
| `DemoSleep*` | demo-* | `/demo/jobs` | none | 2 (only when the demo is enabled) |

**Consistency trade-off.** Runwick uses its own Redis store and cannot join a MongoDB transaction. A service commits its Mongo write first and dispatches the job
right after. A crash (or Runwick outage) between the two loses that one job, never the business write; the business write is never rolled back by a
failed dispatch. Realtime dispatch is best effort (logged, never fails the request); mail and cleanup dispatch errors surface to the caller.
Delivery is at least once, so handlers are idempotent: alerts use a unique `sourceKey`, the reminder handler skips an occurrence whose alert exists,
cron sweeps are deduplicated by alert markers, and uniqueness keys make a repeated dispatch reuse the first job. Mail handlers re-read state and skip
what no longer applies, but nothing records a send: a worker that dies after the provider accepted a mail and before Runwick records success can
send that mail again. Upload cleanup dispatches the object
deletion before removing the asset row, so a failure in between leaves a row the orphan cron retries.

## Realtime (ParkHub, `/realtime`)

| Event | Audience | Payload |
|---|---|---|
| SpotChanged | All | { lotId, spotId, state } |
| LotPulse | All | { lotId } |
| BoardChanged | `staff` group (admin + guard) | { kind: "session"\|"refund"\|"incident"\|"booking"\|"claim" } |
| Notification | one user or `staff` | { message, href } |

## Live props (Inertia.Net.Live.SignalR, `/inertia-live`)

The live transport of Inertia.Net 1.10 refreshes the props this table's events used to reload by hand:

| Prop | Channel | Event |
|---|---|---|
| shared `notifications` + `account/Alerts` alerts | `private:users.{userId}` | `Notification` (throttle 200 ms) |
| guard/Console `lots`,`spots`,`queue`,`openSessions` (+ board's `exitedSessions`) | `private:staff` | `BoardChanged` |
| admin/Index `overview`; admin/Sessions `openSessions`,`exitedSessions`; admin/Refunds `pending`,`decided`; admin/Insurance `policies`,`claims`; admin/Bookings `bookings`; incidents pages `incidents` | `private:staff` | `BoardChanged` |
| admin/Analytics `kpis`,`series`,`topLots`,`refundMix` (deferred + cached) | `private:staff` | `BoardChanged` |

Analytics cache tags are narrow: `kpis` entries carry `analytics:kpis` and `analytics:kpis:{lotId}` (all lots = empty guid), `refundMix` carries
`analytics:refunds`, `series`/`topLots` carry `analytics:rollup`. A booking, payment, cancellation or session in one lot drops that lot's and the all-lots KPIs; refund
requests/decisions drop the refund mix and every KPI view; lot create/edit and the rollup cron drop the rollup charts; a spot block changes none of them.
The signed-in principal lookup behind the auth cookie is cached per process for 10 s (`PrincipalCache`) and dropped on verification, profile, preference and role changes. The cache is not shared between replicas: a role or claim change invalidates the replica that handled it immediately and every other replica within 10 s (the documented staleness bound).

Publishes ride the Runwick `RealtimePush` job (`events` queue). The handler sends the raw events above and additionally publishes on
the live channels — per-user notification channels for every user and staff recipient (their cache entries are removed
before enqueue, so each reload reads fresh rows), and one `BoardChanged` publish on the staff channel per board event.
The staff channel authorizes by role claims at subscribe time; demoted staff therefore re-authorize on reconnect, matching
the raw hub's connection-time group join. Storefront `lots`/`lots` chapters and the `lot` page keep the raw `SpotChanged`
pulses: those pages hold Scroll props, which cannot be live. Pages without these listeners never open `/inertia-live`.


## Background delivery and feature boundaries

Services return records/data; routes and response filters own HTTP/Inertia conversion. Realtime triggers dispatch Runwick jobs after the write and return. Runwick delivers with retries; HTTP success does not promise immediate delivery. Upload confirmation checks storage metadata before making an asset ready; rejected-object cleanup is queued in the presigned-upload samples. Existing route URLs and prop names remain unchanged.


## Team, operating hours and claim detail

- GET `/admin/team` → `admin/Team` { members }; POST creates { name, email, password, role: admin|guard }.
  POST `/admin/team/{id}/remove` demotes another staff account to customer, preserving bookings. Self-removal and
  duplicate email creation are rejected. Passwords must contain 12–128 characters. Admin policy protects all three routes.
- `dotnet run --project src/CarParkerReplicas -- --create-admin` prompts for name, email and a hidden password and exits.
- `dotnet run --project src/CarParkerReplicas -- --initialize` creates indexes and exits; app replicas keep
  `Database:InitializeOnStartup=false` during a replica deploy.
- `LotInput` / `LotCard` add `open24Hours`, `opens`, `closes`, `timeZoneId`; `LotCard` also returns `isActive`.
- `LotInput` / `LotCard` add `arrivalNotes` (≤ 280 chars, blank stored as null): entrance and height-limit tips shown on the lot page and checkout.
  Defaults preserve existing 24-hour lots. Hours apply daily in the configured zone; new single and recurring booking
  windows must fit within one open day. Existing bookings are preserved. Overnight windows require 24-hour access.
  Lot creation/editing and customer lot/booking screens expose these hours.
- Lot time: storage and the API stay UTC; everything a driver sees or enters for a lot (booking inputs, lot hours, booking
  summary and detail, account home, receipts, reminder and session emails) reads on the lot's clock. `BookingView`,
  account `nextVisit`/`upcoming`/`activeSession` rows carry `lotTimeZoneId`; recurring `pattern.timeFrom/timeTo` are
  lot-local. Demo lots seed as `America/New_York`; existing lots keep their stored zone (default `UTC`).
- GET `/admin/claims/{id}` → `admin/Claim` { detail: { claim, reservationId, coverageCents, premiumCents, email, lotTimeZoneId,
  decidedAt, paidAt } }; missing claims return 404. Existing approve/pay/reject routes remain authoritative.
- Notification sound is opt-in through the header speaker control. Staff realtime deliveries select current staff user IDs,
  preventing demoted staff from receiving private pushes through an existing socket.
- `--seed-demo` uses `inertia.demo42.carparker.{admin|guard|guard2|customer|customer2|customer3}@yopmail.com`,
  password `Password@12345`; a one-time credential phase updates only demo users on resumed databases.

Admin lot and team directories, customer booking history and guard session boards filter their already-scoped loaded rows locally. Creation forms use a focus-trapped right side panel with Escape dismissal. Admin sessions expose details and force-close confirmation in that panel.

## In-app notification center

Every authenticated page shares `notifications: { unreadCount, items }` (latest 10, newest first); guests receive null.
The summary is cached per user for 5 minutes fresh / 1 minute stale and invalidated by every alert create or read
path; it is UI data and never authorizes access. The bell opens a keyboard-accessible panel in every signed-in shell.
A queued live notification refreshes this prop and the inbox when open; reconnect also refreshes it. Counts and
mark-read operations always use the authenticated user, never a user ID supplied by the client. Partial reloads
preserve in-progress navigation and forms.

`POST /notifications/read-all` marks every alert owned by the current user read. The full inbox stays at
`/account/alerts`. New alerts are unread by default. Operational alerts persist for administrators (and guards when
the destination is a guard route); refund payouts and claim decisions have unique per-user source keys so job retries
do not duplicate inbox entries. Internal sweep markers are mapped to human-readable descriptions in page props.
Admins can open `/account` using Customer dashboard and return using Admin console, without changing identity or role.

## Runwick 0.4 workflows

The events pool also consumes `default`. After Mongo commits, `driver.welcome` starts on first email verification for a customer. At day one it suggests finding a lot or checking arrival details; at day three it suggests recurring parking only without a confirmed reservation. Alert source keys make retries safe.

`booking.journey` starts once per confirmed reservation. It queues confirmation, saves the scheduled windows, sleeps until 24 hours before each start and rechecks the occurrence. The reminder job checks ownership, cancellation, time, preferences and alert markers again. The daily sweep covers older bookings and dispatch failures with the same uniqueness key. MongoDB and the job store do not share a transaction.
