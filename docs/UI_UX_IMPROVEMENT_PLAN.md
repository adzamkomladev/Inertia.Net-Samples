# UI/UX improvement plan for the six samples

Audit date: 10 December 2026. Repository state: `main` at `334b633` ("Warm page chunks with link prefetch, drop all-chunk waterfall").

Status: the Inkwell, TechLandier, CarParker and both copy items in this brief are implemented in this pass; KitchenSink was intentionally excluded.

You are implementing a UI/UX polish pass on the Inertia.Net samples. This document is the complete brief: it lists what to change, where, why, and how to verify it. It is intentionally split by sample so each change can ship as its own PR. Do the P0 items before any P1/P2 item.

**Contents**

- [How the audit was done](#how-the-audit-was-done)
- [Rules for the implementing agent](#rules-for-the-implementing-agent)
- [Priority summary](#priority-summary)
- [1. KitchenSink](#1-kitchensink)
- [2. Inkwell](#2-inkwell)
- [3. TechLandier](#3-techlandier)
- [4. CarParker](#4-carparker)
- [5. CarParkerReplicas and TechLandierDistributed](#5-carparkerreplicas-and-techlandierdistributed)
- [6. Suggested order of work](#6-suggested-order-of-work)
- [7. Non-issues](#7-non-issues-do-not-churn-these)
- [8. Final verification matrix](#8-final-verification-matrix)

## How the audit was done

- Rendered and inspected **KitchenSink** and **Inkwell** in Chromium at 1440×900 and 390×844, light and dark, with a real signed-in session. Checked console errors, horizontal overflow, accessible names, labels and tap targets in the DOM.
- Reviewed the frontend source, design systems and layouts of **all six** samples, including the two copies.
- Read `DESIGN.md` / `PRODUCT.md` where present so the changes below extend the existing visual identity instead of rebranding.
- Docker was not running, so **TechLandier, CarParker and their copies were not re-rendered**. Their items are source-audit findings and must be visually confirmed before and after the change.

## Rules for the implementing agent

1. Read the sample's `AGENTS.md` before editing. It overrides this brief where they differ.
2. Keep routes, prop names, component names and backend contracts stable, except for the explicitly listed CarParker booking-detail additions.
3. Preserve each sample's design language. This is refinement: no new colour systems, fonts, icon sets or component libraries.
4. Reuse the local shadcn/Bits primitives. Do not add a dependency unless this brief names one. Do not introduce ESLint/Prettier; the repo uses oxlint/oxfmt.
5. Use `bun` and the committed `bun.lock`. Do not add lockfiles.
6. No native date/time/select controls in application forms. KitchenSink is the exception today; replace its native controls using components copied from the sibling samples, not by inventing new ones.
7. Every interactive change must be checked at 360–390px, keyboard-only, with reduced motion, and in dark mode.
8. Definition of done for every item: no horizontal overflow, visible `focus-visible`, no console errors, no layout shift when the state changes, and the sample's typecheck/build/tests pass.

## Priority summary

| Priority | Sample | Item | Effort |
|---|---|---|---|
| P0 | KitchenSink | Mobile contact header clips the Delete button | S |
| P0 | KitchenSink | Mobile sidebar has no visible close control | S |
| P0 | KitchenSink | Breadcrumbs with no `href` render dead `#` links | S |
| P0 | KitchenSink | Unlabelled search fields, note field and favourite toggle | S |
| P0 | KitchenSink | Code block copy control is invisible on touch and has no name | S |
| P0 | KitchenSink | Form errors are not announced or associated with fields | M |
| P0 | KitchenSink | No skip link; dashboard has no `h1` | S |
| P0 | KitchenSink | No reduced-motion handling | S |
| P1 | KitchenSink | Touch targets below 44px across the shadcn shell | M |
| P1 | KitchenSink | Native selects/textarea/checkbox in CRM and form demos | M |
| P1 | KitchenSink | Feature "source" links point at the upstream PHP demo | S |
| P1 | KitchenSink | No jump-to-page search in a 60+ page demo | M |
| P1 | KitchenSink | Sidebar group does not open on client-side navigation | S |
| P1 | KitchenSink | Sticky header and readable content width | S |
| P1 | KitchenSink | Pagination targets, `aria-current`, entity-encoded labels | S |
| P1 | Inkwell | "For you" feed is unreachable on phones | S |
| P1 | Inkwell | Composer has no draft autosave/recovery | M |
| P1 | TechLandier | Fixed buy/checkout bars obscure keyboard focus | S |
| P1 | TechLandier | Revenue chart has no accessible summary or table | S |
| P1 | CarParker | Same-day one-off bookings are impossible in the UI | S |
| P1 | CarParker | `maxPrice` is supported by the server but has no UI | S |
| P1 | CarParker | Fixed console/booking bars obscure keyboard focus | S |
| P1 | CarParker | Booking page has no calendar file, reference or address | M |
| P2 | Inkwell | Analytics chart lacks a table alternative | S |
| P2 | Inkwell | Social actions are 40px on touch | S |
| P2 | TechLandier | Checkout address lacks `autocomplete`; phone has no "why" hint | S |
| P2 | TechLandier | Product buy box lacks returns/delivery reassurance | S |
| P2 | CarParker | Confirmation lacks directions/map link | S |
| P2 | CarParker | Guard console says "No more bookings today" when a search matches nothing | S |
| P2 | Copies | Port every applicable change to CarParkerReplicas and TechLandierDistributed | M |

### If you can only do six things

1. KitchenSink P0 items 1–8 (mobile header, sidebar close, breadcrumbs, labels, copy button, errors, skip link, reduced motion).
2. Inkwell: make "For you" reachable on phones.
3. Inkwell: composer draft recovery.
4. CarParker: allow same-day one-off bookings and add the max-price filter.
5. TechLandier + CarParker: `scroll-padding-*` for the fixed bars.
6. TechLandier: accessible revenue chart.

Everything else is polish that can follow.

---

# 1. KitchenSink

KitchenSink is the only sample that has never had a design/UX pass. It is a port of `inertiajs/demo-v3`, so the shadcn shell still carries assumptions from the Laravel starter kit. Preserve its neutral shadcn identity; do not turn it into one of the other samples.

## 1.1 P0 — fix first

### 1. Mobile contact header clips the Delete button

**Evidence:** At 390px, `/contacts/1` renders `Delete` as `Dele` because the header actions overflow the viewport and `AppContent` clips horizontal overflow. The name also wraps into a narrow column.

**Files:**
- `samples/KitchenSink/src/KitchenSink/ClientApp/pages/Contacts/Show.vue`
- `samples/KitchenSink/src/KitchenSink/ClientApp/layouts/app/AppSidebarLayout.vue` (the `overflow-x-hidden` class hides the bug)

**Change:** Make the header a two-row layout below `sm`: avatar + name + favourite on the first row, Edit/Delete actions on the second row. Add `min-w-0` and `break-words` to the name block, and `flex-wrap` to the header. Do not rely on `overflow-x-hidden` to hide the problem.
**Acceptance:** At 360px and 390px, both action buttons are fully visible, focusable and at least 44px tall; the name wraps or truncates cleanly; `document.documentElement.scrollWidth <= innerWidth`.

### 2. Mobile sidebar has no visible close control

**Evidence:** `components/ui/sidebar/Sidebar.vue` hides the sheet's built-in close button with `[&>button]:hidden`. The only exits are the overlay, Escape, or choosing a link. On a phone, the overlay is not obvious.

**Files:** `components/ui/sidebar/Sidebar.vue`, `components/AppSidebar.vue`.

**Change:** Add a visible 44px close button to the top of the mobile sidebar (or stop hiding the sheet close button and restyle it). It must call `setOpenMobile(false)` and have `aria-label="Close navigation"`.
**Acceptance:** The drawer can be closed by a visible button, Escape and the overlay. The close button is the first or last focusable element in the drawer and receives focus when the drawer opens.

### 3. Breadcrumbs with no `href` render dead links

**Evidence:** `components/Breadcrumbs.vue` renders `<Link :href="item.href ?? '#'">`. On `/contacts/1`, the "CRM" crumb is `<a href="#">`; on feature pages the section crumb ("Forms", "Data Loading") behaves the same. Clicking it jumps to the top and adds `#` to the URL.

**Files:** `components/Breadcrumbs.vue`, plus the `breadcrumbs` arrays in the CRM and feature pages.

**Change:** If an item has no `href`, render it as plain text (`BreadcrumbPage` or a `<span>`), not a link. Give section crumb items a real href only where an index exists (`/dashboard` for CRM; use the first feature page or omit for showcase sections). Never emit `href="#"`.
**Acceptance:** No breadcrumb is a dead link; only the final crumb has `aria-current="page"`; each crumb is at least 44px tall on coarse pointers.

### 4. Unlabelled search inputs, note field and favourite toggle

**Evidence from the DOM audit:**
- `/contacts` and `/organizations`: `<Input placeholder="Search…">` with no label or `aria-label`.
- `/contacts/1`: the "Add a note" `<textarea>` has only a placeholder.
- `/contacts/1`: the heart button is 20×20 and has neither an accessible name nor `aria-pressed`.

**Files:** `pages/Contacts/Index.vue`, `pages/Contacts/Show.vue`, `pages/Organizations/Index.vue`.

**Change:**
- Add a visually hidden `<Label>` (or `aria-label`) to each search input. Add `type="search"`, `enterkeyhint="search"`, and a clear button when non-empty.
- Add a visible or `sr-only` label for the note field (`Note`), plus `aria-describedby` for its error.
- Give the favourite button an accessible name that changes with state (`Add to favourites` / `Remove from favourites`) and `aria-pressed`. Give it a 44px hit area without making the heart glyph larger.
**Acceptance:** Every form control has an accessible name; the favourite state is announced; the heart's clickable box is at least 44×44px on touch.

### 5. Code block copy control is invisible on touch and has no name

**Evidence:** `components/CodeBlock.vue` renders the copy button with `opacity-0 group-hover:opacity-100`, no `aria-label`, no focus-visible style and no confirmation announcement. On a touch device there is no hover, so the control is effectively invisible.

**Change:** Use `focus-visible:opacity-100 pointer-coarse:opacity-100` (or always show it), add `aria-label="Copy code"` that becomes `aria-label="Copied"` after success, and announce the result with a polite live region. Increase the hit area to at least 44px on touch.
**Acceptance:** The copy button is visible without hover, keyboard focus reveals it, and a screen reader announces "Copied" after activation.

### 6. Form errors are not announced or associated with their fields

**Evidence:** `components/InputError.vue` is a `<div><p>` with no `role`, no `id`, and no form control ever sets `aria-describedby`. An invalid form is silent to a screen reader and the red text can be missed visually.

**Files:** `components/InputError.vue`, `pages/Contacts/Create.vue`, `pages/Contacts/Edit.vue`, `pages/Auth/Login.vue`, the feature pages using `InputError` (53 usages).

**Change:** Give `InputError` an optional `id` prop and `role="alert"`. On the main CRM and auth forms, set `aria-invalid` and `aria-describedby` on the matching input when an error exists. A simple convention is `id="email-error"` and `aria-describedby="email-error"`.
**Acceptance:** Submitting an invalid form announces the first error, and focusing an invalid field reads its error as part of the field description.

### 7. No skip link; dashboard has no `h1`

**Evidence:** The app shell has no skip link. `/dashboard` has no `<h1>`; "Dashboard" exists only in the breadcrumb/header. The DOM audit found `h1: []` on `/dashboard`.

**Files:** `components/AppContent.vue` or `layouts/app/AppSidebarLayout.vue`, `pages/Crm/Dashboard.vue`.

**Change:** Add `<a href="#main">Skip to content</a>` that is `sr-only` until focused, and add `id="main"` to the inset `<main>` in `SidebarInset.vue` (it does not have one today). Add a visible page heading on the dashboard (e.g. "Dashboard" plus one line of context) or an `sr-only` `h1` if the visual design must stay unchanged.
**Acceptance:** Tab from the top of the page reveals "Skip to content"; activating it moves focus to the main region. Every page has exactly one `h1`.

### 8. No reduced-motion handling

**Evidence:** `app.css` has no `prefers-reduced-motion` block. Dialog/sheet/slide/zoom animations, `animate-pulse`, `animate-spin`, and the view-transition demo all run regardless of the OS setting.

**Change:** Add the same global override used in the sibling samples:

```css
@media (prefers-reduced-motion: reduce) {
  *, *::before, *::after {
    animation-duration: 0.01ms !important;
    animation-iteration-count: 1 !important;
    transition-duration: 0.01ms !important;
    scroll-behavior: auto !important;
  }
  ::view-transition-group(*), ::view-transition-old(*), ::view-transition-new(*) { animation: none !important; }
}
```

Keep spinners visible as static progress indicators; do not remove state feedback.
**Acceptance:** With reduced motion enabled, dialogs/sheets open without slide/zoom, no component pulses, and page content does not animate in.

## 1.2 P1 — shell, navigation and states

### 9. Touch targets across the shadcn shell are too small

**Evidence:** `components/ui/button/index.ts` uses `h-9`/`h-8`/`size-9`/`size-8`. On touch this is 32–36px, below the 44px target the sibling samples use. Breadcrumb and feature "Docs/Vue page/Controller" links are 20px tall. The mobile audit found many 20–24px targets.

**Change:** Add `pointer-coarse` sizes instead of changing desktop:
- default: `h-9 pointer-coarse:h-11`
- sm: `h-8 pointer-coarse:h-11`
- icon: `size-9 pointer-coarse:size-11`
- icon-sm: `size-8 pointer-coarse:size-11`
- breadcrumb links: `-my-2 inline-flex min-h-11 items-center` on phones
- `SourceLinks` links: same treatment

Do this in the shared button variants; do not patch every call site.
**Acceptance:** At 390px, every standalone control is at least 44px in one dimension (inline links in prose are exempt). Desktop sizes are unchanged.

### 10. Native controls in CRM and form demos

**Evidence:** Native `<select>` in `pages/Contacts/Create.vue`, `pages/Contacts/Edit.vue`, `pages/Features/Forms/FormComponent.vue`, `pages/Features/Forms/UseForm.vue`; native `<textarea>` in `Contacts/Show.vue`; native checkbox in `UseForm.vue`. They are styled by hand and do not match the shadcn fields.

**Change:** Add the standard shadcn-vue `Select`, `Textarea` and `AlertDialog` primitives (copy from `samples/TechLandier/src/TechLandier/ClientApp/components/ui/` or `samples/Inkwell/src/Inkwell/ClientApp/components/ui/`). Replace the native controls in the CRM forms first, then the `useForm`/`Form Component` demos. Keep the demo's pedagogical value: the point is the Inertia state, not the HTML control.
**Acceptance:** Keyboard and screen-reader behaviour matches the other samples; no hand-styled `border-input` controls remain in the CRM pages.

### 11. Feature "source" links point at the upstream PHP demo

**Evidence:** `components/SourceLinks.vue` builds `resources/js/pages/${component}.vue` and links to `github.com/inertiajs/demo-v3` or a `vscode://` path. `__PROJECT_ROOT__` is not defined in this repo. The "Controller" links point to PHP files that do not exist here. Labels such as "Controller" are misleading for a .NET sample.

**Change:** Point "Vue page" at `samples/KitchenSink/src/KitchenSink/ClientApp/pages/<component>.vue` in this repository. Replace the `controller` prop with a .NET source path (feature file) or remove it. If upstream links are kept for attribution, label them "Upstream Vue page" and open in a new tab with `rel="noopener noreferrer"`.
**Acceptance:** Every source link resolves to a real file in this repo or is clearly labeled upstream. No link opens a 404 or the wrong project.

### 12. No jump-to-page search in a 60+ page demo

**Evidence:** The sidebar lists every showcase page in collapsible groups. There is no search. Finding "QUERY Visits" or "Big Integers" means opening groups and scanning. TechLandier already demonstrates the right pattern in `components/CommandPalette.vue`.

**Change:** Add a "Jump to…" button in `AppSidebarHeader` (and a `Ctrl/Cmd+K` shortcut) that opens a small dialog with an input and a filtered list of all `NavItem`s plus the CRM pages. Reuse the existing `Dialog`, `Input`, `Badge` and sidebar nav data; no new dependency. Show the group name and badge next to each result.
**Acceptance:** `Ctrl/Cmd+K` opens the palette, typing filters by title/group, Enter visits the first result, Escape closes it, and focus returns to the trigger.

### 13. Sidebar group does not open on client-side navigation

**Evidence:** `components/NavCollapsible.vue` uses `:default-open="isGroupActive()"`. That is evaluated only when the collapsible mounts. If a user follows a breadcrumb or a cross-link into a page in another group, that group may stay closed and the active page is hidden.

**Change:** Make the open state reactive to the current URL (open the active group when the URL changes), while still letting the user collapse it manually. Prefer a controlled `open` set keyed by group title over a forced-open computed, so the user can still close the active group.
**Acceptance:** Navigating into any feature group opens that group and reveals the active item; the user can still close it; no animation jank.

### 14. Header does not stay visible; content lines are too wide

**Evidence:** `AppSidebarHeader` is a normal header, so the sidebar trigger and breadcrumbs scroll away. At 1440px, dashboard activity text spans the full inset width (~1100px), well beyond a readable measure.

**Change:** Make the header sticky (`sticky top-0 z-20 border-b bg-background/95 backdrop-blur`) and add `scroll-padding-top: 4rem` to `html`. Cap the content area to a readable width (e.g. `max-w-[90rem]` centered) without narrowing the sidebar. Do not constrain feature pages that intentionally use two columns; cap the outer canvas.
**Acceptance:** The header stays put while scrolling; content lines stay readable; no regression to the sidebar inset layout at 1024/1280/1440.

### 15. Pagination needs real targets and semantics

**Evidence:** `pages/Organizations/Index.vue` renders `meta.links` with `v-html` and `px-3 py-1` (roughly 28px tall). There is no `aria-current`, no `rel="prev/next"`, and entity labels such as `&laquo; Previous` are injected.

**Change:** Keep the server labels but render them with explicit text/`aria-label`; add `aria-current="page"` for the active page, `rel="prev"/"next"`, `min-h-11 min-w-11 inline-flex items-center justify-center`, and a disabled style for `null` links. Do not rely on `v-html` for accessible names.
**Acceptance:** Pagination works with keyboard and screen readers; active page is announced; targets are 44px on touch.

### 16. Empty, loading and date states are inconsistent

**Evidence:**
- Dashboard "Recent Activity" shows a bare line of text when empty.
- Contact notes show a bare "No notes yet." line.
- Contact/organization infinite scroll says "Loading more…" but has no skeleton.
- Dates use `toLocaleDateString()` only; activity and notes show `11/28/2026`, not relative time.

**Change:** Add one shared `EmptyState` component (icon, title, description, optional action) and use it for dashboard activity, notes, organizations and the contact list. Add a `timeAgo` helper for activity/notes; keep a `title`/`dateTime` with the full date. Use skeleton rows for infinite-scroll loading.
**Acceptance:** Every empty collection has a title and a next action where one exists; loading never collapses the layout; relative times are understandable and have an exact date on hover/focus.

## 1.3 P2 — finishing

- Replace the native `confirm()` in `Contacts/Show.vue` with a styled `AlertDialog`, and show a pending state on Delete while the request runs.
- Improve the mobile contact row: keep name, email and organization badge on separate lines at `<sm`; the badge must not force the name into a narrow column.
- Add a small "Saved"/"Updated" live region after inline organization edits; currently the green text is not announced.
- Add a feature index/landing page or a "next feature" pager so the showcase has an obvious path beyond the sidebar.
- Add a `DESIGN.md` for KitchenSink (tokens, shell, states, touch rules) so future passes do not re-litigate the neutral shadcn identity.

## 1.4 Verification

```sh
dotnet test tests/KitchenSink.Tests
dotnet build tests/KitchenSink.BrowserTests
RUN_BROWSER_TESTS=1 dotnet test tests/KitchenSink.BrowserTests

cd src/KitchenSink
bun run typecheck
bun run build
bun run lint
bun run format:check
```

Also check `/dashboard`, `/contacts`, `/contacts/1`, `/organizations` and two feature pages at 360, 390, 768 and 1440, light/dark/reduced-motion. Run the browser tests after the shell changes.

---

# 2. Inkwell

Inkwell already has a strong, documented reading-room identity and a clean accessibility baseline: no unlabelled controls and no missing names were found in the DOM audit. Do not redesign it. These are the remaining flow gaps.

## 2.1 P1 — "For you" is unreachable on phones

**Evidence:** `layouts/AppLayout.tsx` puts "For you" only in the desktop `nav` (`hidden lg:flex`). The phone tab bar has `Latest`, `Following`, `Write`, `People`, `Saved`; the account menu has `My posts`, `Bookmarks`, `Analytics`, `Archives`, `Settings`. A signed-in phone user cannot reach `/feed?mode=for-you`.

**Change:** Add "For you" to the account menu and add a compact mode switcher (Latest / For you / Following) on the feed pages for signed-in users below `lg`, using the existing `LinkTabs`. Do not add a sixth bottom tab; five is already the limit.
**Acceptance:** From any phone page, a signed-in user can reach the personalised feed in at most two taps; the current mode is visibly selected; desktop navigation is unchanged.

## 2.2 P1 — composer has no draft autosave or recovery

**Evidence:** `components/posts/PostForm.tsx` warns before unload but stores nothing. A refresh, crash or accidental navigation loses a long essay. The UI/UX research already recommended autosave.

**Change:** Add a small `useDraftRecovery` hook:
- key by `new` or `edit:<postId>` in `localStorage` (not the server);
- debounce writes (~800ms) from title, body, topics, cover URL and visibility;
- show "Saved on this device · HH:MM" in the sticky save bar;
- on mount, if a saved draft is newer than the initial payload and differs, show a dismissible "Restore local draft / Discard" banner instead of silently overwriting;
- clear the key after a successful submit;
- keep the existing beforeunload warning.
Do not auto-submit and do not store passwords or image blobs.
**Acceptance:** Reloading a half-written post restores the text after confirmation; discarding leaves the server state untouched; a successful publish clears the local draft; two tabs editing different posts do not collide.

## 2.3 P2 — analytics chart needs a table alternative

**Evidence:** `components/analytics/TrafficChart.tsx` renders a Recharts bar chart with an `aria-labelledby` section but no text summary or table. The values are only available visually and via tooltips.

**Change:** Give the chart a one-line programmatic summary (total views, date range, peak day) and add a `<details><summary>View as table</summary>` containing a real `<table>` of date/views. Keep the chart as the default. Use the same pattern for any future chart.
**Acceptance:** A screen-reader user can read the total and the daily values without interacting with the SVG; the table is keyboard reachable.

## 2.4 P2 — social actions are 40px on touch

**Evidence:** `components/posts/PostActionBar.tsx` uses `h-10 min-w-10` (40px). The design system promises 44px touch targets. The comment like button is smaller still.

**Change:** Add `pointer-coarse:h-11 pointer-coarse:min-w-11` to the social action class and give the comment-like button a `min-h-11` hit area on touch. Do not enlarge the glyphs.
**Acceptance:** On a coarse pointer, like/repost/bookmark/comment targets are at least 44px; desktop density is unchanged.

## 2.5 Verification

```sh
dotnet test tests/Inkwell.Tests
cd src/Inkwell
bun run typecheck
bun run build
bun run lint
bun run format:check
```

Check `/posts`, `/feed?mode=for-you`, a post page, `/analytics`, `/settings` and `/posts/create` at 390 and 1440, including the mobile tab bar and the sticky compose bar.

---

# 3. TechLandier

TechLandier has the most complete commerce flow in the repo. The remaining items are accessibility and reassurance, not layout rewrites.

## 3.1 P1 — fixed buy/checkout bars obscure keyboard focus

**Evidence:** The product sticky buy bar (`components/BuyBox.vue`), the checkout summary (`pages/products/Buy.vue`) and the console shells are fixed to the bottom edge. `app.css` has no `scroll-padding-bottom`. Tabbing to a control near the bottom can leave it under the bar, failing WCAG 2.4.11.

**Change:** In `ClientApp/app.css`, add:

```css
html { scroll-padding-top: 5rem; }
@media (max-width: 1023px) {
  html { scroll-padding-bottom: calc(6rem + env(safe-area-inset-bottom)); }
}
```

If a page's bar is taller (checkout), add a page-scoped override rather than increasing the global value.
**Acceptance:** Tab through the product page and all three checkout steps at 390px; the focused control is never completely hidden by a fixed bar. Test with the on-screen keyboard at 360px too.

## 3.2 P1 — revenue chart has no accessible summary or table

**Evidence:** `components/analytics/RevenueChart.vue` renders Unovis SVG axes and a crosshair tooltip with no `role`, no `aria-label` and no text alternative. `BarList` is already accessible because it is a list.

**Change:** Compute a short summary (date range, total revenue, best day) and expose it with `role="img"` + `aria-label` on the chart container. Add a `<details>` table of date/revenue below it (or beside it on desktop). Keep the chart mounted only after `useMounted`, as now.
**Acceptance:** The summary is announced without hovering; the table is reachable and complete; the skeleton fallback has `aria-busy`.

## 3.3 P2 — checkout address and phone hints

**Files:** `pages/products/Buy.vue`.

**Change:** Add `autocomplete="street-address"` to the digital-address field. Add a one-line hint under the phone label: "Only for delivery updates." (Baymard: shoppers are reluctant to give a phone number without a reason.) Keep `type="tel"`, `inputmode="tel"` and `autocomplete="tel"`.
**Acceptance:** Mobile autofill recognises the address field; the hint is visible and associated with the input via `aria-describedby`.

## 3.4 P2 — product buy box lacks returns/delivery reassurance

**Files:** `components/BuyBox.vue`, `pages/products/Show.vue`.

**Change:** Under the buy CTA, add one quiet line: "Returns and complaints within the policy · delivery fee and estimate shown at checkout" with a link to `/support/policy#returns` and `#delivery`. Do not invent a delivery date; the zone estimate is only known after the zone is chosen.
**Acceptance:** Both links resolve to the correct open policy section; the line does not compete with the price or CTA.

## 3.5 P2 — category strip needs an overflow affordance

**Files:** `components/FilterBar.vue`.

**Change:** Add the same right-edge mask used by Inkwell's mobile topic strip, or a subtle fade/arrow, so it is obvious the category pills scroll. Keep scroll snap and `scrollbar-none`.
**Acceptance:** At 390px, a partly visible pill reads as "more to scroll", not as a clipped control.

## 3.6 Copy to TechLandierDistributed

Apply the same changes to:
- `samples/TechLandierDistributed/apps/MainApp/ClientApp/app.css`
- `.../components/analytics/RevenueChart.vue`
- `.../pages/products/Buy.vue`
- `.../components/FilterBar.vue`
- `.../components/BuyBox.vue`

The distributed copy keeps SignalR instead of SSE and its own paging shapes. Do not port the SSE files. Re-check the admin pages that take `{ data, page, hasMore }` instead of `NumberedPage<T>`.

## 3.7 Verification

```sh
cd src/TechLandier
bun run typecheck
bun run build
bun run lint
bun run format:check
dotnet build TechLandier.slnx -warnaserror
dotnet test TechLandier.slnx
```

Database integration tests need a disposable Postgres. For the distributed copy, repeat the checks and run the compose stack if possible; the store/product/checkout pages must render at 390px with no overflow.

---

# 4. CarParker

CarParker already has the strongest phone-first booking flow and guard console. The remaining items are missing controls, missing confirmation information, and one actual product gap.

## 4.1 P1 — same-day one-off bookings are impossible in the UI

**Evidence:** `components/BookingFlow.svelte` sets `singleDate = tomorrow` and passes `min={tomorrow}` to the date picker. The server allows any future start time (`BookingsService`: "Start times must be in the future"); only weekly windows are documented as starting tomorrow.

**Change:** Keep tomorrow as the default for convenience, but set the single-booking date minimum to **today** (`min={today}`). If the chosen date is today, validate that the arrival instant is in the future before enabling submission; show an inline message ("Arrival must still be in the future") and do not send a request the server will reject. Keep weekly bookings starting tomorrow.
**Acceptance:** A user can book a bay later today when the lot is open; a past time today is blocked inline; a booking tomorrow still works; server validation remains the source of truth.

## 4.2 P1 — `maxPrice` has no UI

**Evidence:** `pages/lots/Index.svelte` accepts `filters.maxPrice`, forwards it to the API and the server filters on it, but the form has no control to set it. Users can only get it by editing the URL.

**Change:** Add a "Max price per hour" control to the filter form. Prefer a small set of chips (`Any`, `$2`, `$5`, `$10`) or a `MoneyInput` + Apply button; either is fine. Wire it through `apply({ maxPrice: … })` and the debounced search, include it in the Reset, and show it as an active filter chip above the results.
**Acceptance:** Selecting a cap updates the URL, the result count and the list; Reset clears it; an impossible cap shows the existing empty state with "Clear search and filters".

## 4.3 P1 — fixed console/booking bars obscure keyboard focus

**Files:** `ClientApp/app.css`, `pages/lots/Book.svelte`, `components/ConsoleShell.svelte`, `pages/guard/Console.svelte`.

**Change:** Add `scroll-padding-bottom: calc(6rem + env(safe-area-inset-bottom))` below `lg` (and `scroll-padding-top: 5rem` for sticky headers). Keep the existing page bottom padding.
**Acceptance:** Tabbing through the booking steps and the guard console never hides the focused control behind the Reserve bar or the quick-nav bar.

## 4.4 P1 — booking confirmation lacks a calendar file, reference and address

**Evidence:** `pages/account/Booking.svelte` shows the window, bay, plate and receipts, but no "Add to calendar", no human-readable reference and no lot address. `BookingView` has `LotName` but no address. The research called for all three.

**Change:**
1. Add `lib/calendar.ts` that builds an `.ics` from `booking.occurrences` (one VEVENT per occurrence, or a recurrence rule for weekly bookings). Add an "Add to calendar" download button next to "Download receipt".
2. Show a short booking reference derived from the booking id (e.g. first 8 hex characters, grouped `ABCD-1234`) in the page header and receipt rail. If the backend later adds a real reference field, swap the source.
3. Add `LotAddress` to `BookingView` and project it in `BookingsService` (both CarParker and CarParkerReplicas). Show the address under the lot name, with a "Directions" link to Google Maps using the encoded address.
4. Optional, not required: a QR code for the guard. Do not add a QR dependency in this pass.

**Backend contract change:** `BookingView` gains `string LotAddress` (or `string? LotAddress` for old records). Update the record, the projection, and any tests/type generation. Do not change the route.
**Acceptance:** The downloaded `.ics` opens in a calendar with the correct local times; the reference is stable and copyable; the address and directions link are correct; receipts still download.

## 4.5 P2 — guard console empty search state

**Evidence:** `pages/guard/Console.svelte` renders "No more bookings today." whenever `visibleQueue` is empty, even when the queue is non-empty but the search query filtered everything out. The same pattern exists on the session board.

**Change:** Distinguish "nothing scheduled" from "no matches". When `queue.length > 0 && visibleQueue.length === 0`, show "No plate or bay matches “{query}”" with a Clear search button.
**Acceptance:** Searching a non-existent plate on a busy day says "no matches", not "no bookings".

## 4.6 P2 — booking summary before first interaction

**Evidence:** The mobile Reserve button is enabled until the user taps it; only then does `attempted` become true and the disabled reason appear. This is acceptable, but the user can tap a large enabled CTA and get a list of missing steps.

**Change:** Leave the button enabled (so the reason is discoverable), but show the first missing step as helper text under the mobile total before the tap: "Next: choose a bay". Once `attempted`, keep the existing error. Do not disable the CTA silently.
**Acceptance:** A first-time user knows what is missing before tapping; the tap still focuses the right step.

## 4.7 Copy to CarParkerReplicas

Port every applicable change to:
- `samples/CarParkerReplicas/src/CarParkerReplicas/ClientApp/app.css`
- `.../components/BookingFlow.svelte`
- `.../pages/lots/Index.svelte`
- `.../pages/account/Booking.svelte`
- `.../pages/guard/Console.svelte`
- `.../Features/Bookings/Models/BookingModels.cs`
- `.../Features/Bookings/BookingsService.cs`

The replica copy differs only in paging/caching and two formatting lines; keep it file-for-file with CarParker otherwise. Do not copy the single-node lease.

## 4.8 Verification

```sh
cd src/CarParker
bun run typecheck
bun run build
bun run lint
bun run format:check
dotnet test tests/CarParker.Tests
```

Mongo tests default to replica mode on 27017; test standalone too when changing booking serialization. Re-run the booking flow at 390px and the guard console at 820px, light/dark, keyboard-only.

---

# 5. CarParkerReplicas and TechLandierDistributed

These are the same product UIs as their originals. Treat the changes above as shared patches:

- Apply the same file changes in the copy, keeping only the replica-specific code (Redis cache/rate limits, HAProxy, Postgres store, SignalR instead of SSE, paging shapes).
- Do not copy sample-specific environment values, secrets or compose files.
- After porting, diff the two `ClientApp` trees. Expected differences are only the transport files, `AuthLayout` formatting and the documented paging types. Anything else is drift.
- Re-run the same typecheck/build/tests for each copy, and one visual pass at 390 and 1280.

---

# 6. Suggested order of work

1. **KitchenSink P0** (mobile header, sidebar close, breadcrumbs, labels, copy button, errors, skip link, reduced motion). This is the highest user-visible return.
2. **KitchenSink P1** (touch sizes, native controls, source links, jump palette, active group, sticky header, pagination, empty/loading states).
3. **Inkwell P1** (For you on phones, draft recovery) and **CarParker P1** (same-day, max price, scroll padding, confirmation). These are independent and can run in parallel.
4. **TechLandier P1** (scroll padding, chart accessibility), then the P2 reassurance items.
5. **Port to the two copies**, then run the full verification matrix.
6. **P2 polish** for KitchenSink (dialogs, mobile contact row, feature pager, DESIGN.md) and Inkwell (chart table, 44px social actions).

# 7. Non-issues (do not churn these)

- Hidden skip links are 1×1 when not focused; that is intentional. Do not give them visible size.
- Inline links inside a sentence (author byline, prose links) are exempt from the 24px target rule. Do not pad them into buttons.
- Inkwell and TechLandier use visually hidden radio inputs inside large segmented labels. The label is the target; do not turn the `sr-only` input into a visible control.
- Recharts and Unovis render third-party SVG internals. Wrap them with an accessible summary/table; do not patch their generated SVG.
- KitchenSink's `overflow-x-hidden` is currently hiding the clipped contact header. Fix the header layout; do not remove the clip and leave a horizontal scrollbar.
- The `DataTable`/card duplication in the designed samples is intentional (responsive layouts), not duplicate content to delete.

# 8. Final verification matrix

For every changed sample:

| Check | How |
|---|---|
| No horizontal overflow | 360, 390, 768, 1024, 1440; `document.documentElement.scrollWidth <= innerWidth` |
| Keyboard | Tab through the header, nav, main content and footer; focus ring visible; no focus under a fixed bar |
| Touch | 390px with a coarse pointer; every standalone control ≥44px |
| Reduced motion | OS setting on; dialogs/sheets/transitions do not animate; state feedback remains |
| Dark mode | All changed pages; contrast and borders hold |
| Screen reader names | Inputs, icon-only buttons, pagination, breadcrumbs, charts |
| Console/network | No new errors or failed requests during the changed flows |
| Build/tests | Sample-specific commands above |

Do not report a UI change as verified from a build alone. Use `playwright-cli` screenshots and interaction, as each sample's `AGENTS.md` requires.
