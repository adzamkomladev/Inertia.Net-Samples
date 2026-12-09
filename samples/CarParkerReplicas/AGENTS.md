# CarParkerReplicas

This is an independently shareable Inertia.Net sample: Svelte 5, MongoDB (standalone or a three-node replica set), S3-compatible object storage, and several identical app replicas sharing Redis. Do not add dependencies on sibling samples or standardize its providers with theirs. Paths below are relative to this sample root.

- Every replica runs the whole app: web, managed Bun SSR, Runwick jobs and schedules (Redis store). Preserve Runwick's atomic job claims and schedule materialization, plus idempotent handlers, when changing replica behavior. `Replicas:Enabled=true` requires a shared Redis URL; `Replicas:Enabled=false` is allowed for a single process or the one-shot `--initialize`.
- Data Protection keys live in Redis whenever `REDIS_URL` is configured, even when replicas are disabled; never downgrade the initializer to file keys. Keep `Replicas:Namespace`, cookie names, Redis keys and the SignalR channel prefix scoped to this sample.
- The Inertia cache is shared and versioned (`Cache:Version`). Preserve tag invalidation, per-user isolation and the Lua tag-set TTL. A cache failure must be logged (throttled) and treated as a miss/no-op; cached props never authorize requests. See docs/CACHING.md before changing the store. The custom store keeps an SSR index and enforces `Cache:MaxSsrEntries` (default 10,000), matching Inertia.Net 1.12.1's built-in stores.
- SSR stays on the managed Node sidecar. Each replica prewarms `/` and `/lots` at startup (`Inertia:SsrPrewarmPaths`); tests set `Inertia:SsrPrewarm=false`. Do not adopt embedded QuickJS SSR.
- Preserve HAProxy cookie affinity. The SignalR backplane distributes messages but does not replace sticky sessions. Keep `/health` semantics: MongoDB/critical Redis Unhealthy, SSR/cache Degraded.

- Read the affected code and trace callers, tests, seeders, registrations and frontend types before editing. Preserve unrelated user changes and local .env files.
- Features live in `src/CarParkerReplicas/Features/<Feature>/`. Routes own MapGet/MapPost and HTTP/Inertia responses (Render, Back, Location, flash, InertiaProps and prop modifiers). Services own business logic, database queries, durable job enqueueing and realtime triggers, returning POCOs/records rather than IResult.
- Put DTOs/entities/records/enums/static literals in feature Models files; validation routines in Validators; conversions in Mappers; feature utilities in Utils. Keep declarative DataAnnotations on input models. If there are multiple files of a kind, group them under Models/, Services/, Validators/, Mappers/ or Utils/. Do not create empty files or forwarding wrappers to satisfy a naming convention.
- Prefer direct, readable LINQ projections and the existing data API. Avoid speculative query abstractions, overfetching and raw SQL. Retain documented SQL only where provider-specific search or atomic concurrency guarantees require it; test that guarantee before replacing it.
- Queue work whose result the response does not need, including emails, cleanup and realtime delivery. Await validation and the business commit. Dispatch Runwick jobs (Jobs/Jobs.cs) right after the Mongo write commits (Runwick's Redis store cannot join a Mongo transaction), with ids-only payloads, uniqueness keys, the registered retry policy and idempotent handlers. Never use Task.Run or unobserved fire-and-forget tasks in requests.
- Preserve per-user cache isolation and invalidation after writes; cached UI props never authorize requests. For concurrent EF queries use separate factory-created contexts, never a shared DbContext. Preserve deferred prop groups and test initial plus partial responses. See docs/ai/FLOWS.md for sample-specific flows and regression checks.
- Always await asynchronous work in the method or delegate that starts it. Use async/await (return await for Task<T>/ValueTask<T> results); never forward a Task/ValueTask directly, including in routes, callbacks, services, jobs, infrastructure and tests. Keep intentional parallel work concurrent and await Task.WhenAll. Preserve cancellation, disposal scopes and exception propagation; never use async void outside required event-handler contracts.
- Keep cron to actual wall-clock/periodic maintenance. Event-driven work belongs in the queue. Preserve Runwick's serialized schedule overlap and misfire policy. Runwick pool concurrency is Jobs:Concurrency (JOBS_CONCURRENCY); Jobs:Enabled (JOBS_ENABLED) and CRON_ENABLED let a web replica opt out. See docs/DEPLOY.md before changing topology.
- Preserve object storage, upload ownership/type/size checks and backup storage. Keep .env.example limited to required connection/secret/provider values; document optional tuning in docs/DEPLOY.md.
- Reuse local shadcn components and their native backers. Use accessible styled date/time/select controls, never native date/time inputs or HTML selects in application forms. Preserve keyboard focus, touch targets and reduced-motion support. Prevent page overflow; hide scrollbar chrome without disabling scrolling.
- Use Inertia useForm for mutations; use existing Precognition support when live server validation helps. Valibot is the only permitted frontend schema validator, and is unnecessary for forms already covered by server validation. Do not add Zod.
- Use Svelte 5 runes and small .svelte.ts hooks for shared reactive behavior. Prefer installed Bits UI primitives. Keep effects for external synchronization; build submission payloads at submit time instead of mirroring form state in effects.
- Keep hooks/composables small and focused. Reuse the existing ones before adding another. Micro-interactions should communicate pending, success, error and selection states without blocking the user.
- Use Bun and the committed bun.lock. No alternate lockfiles. Verify UI in playwright-cli on desktop/mobile, exercise changed controls and inspect screenshots and console/network errors. Never claim browser verification from a build alone.
- Remove only files proven unrelated or obsolete. Never delete .env, persisted storage or another person's untracked files as cleanup.

Checks from this sample root:

```text
dotnet build CarParkerReplicas.slnx -warnaserror
dotnet test tests/CarParkerReplicas.Tests
node scripts/ai/sync.mjs --check
node --test scripts/ai/sync.test.mjs
```

From `src/CarParkerReplicas`: `bun run typecheck`, `bun run build` and relevant `check:*` scripts in package.json. Database integration tests need a disposable MongoDB instance and a disposable Redis 8.2+ for Runwick (INERTIA_TEST_REDIS, default localhost:6391; appendfsync everysec, noeviction, aof-load-truncated no); test both single and replica modes when changing transaction behavior (see README.md). Redis cache tests run only when `REDIS_URL` is set and reachable. Update docs/CONTRACT.md when route, prop, job or realtime contracts change. Report actual checks, skips and remaining risk.

For AI setup changes, edit AGENTS.md and .agents canonical sources, regenerate adapters with `node scripts/ai/sync.mjs`, and check for drift. Do not edit generated harness copies directly.

AI setup and available workflows: [docs/ai/README.md](docs/ai/README.md). Inertia adapter APIs: [Inertia.Net](https://github.com/adzamkomladev/Inertia.Net); check the installed package version before adopting an API from main.

