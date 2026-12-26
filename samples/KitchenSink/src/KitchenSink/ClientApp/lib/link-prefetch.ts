import { router } from '@inertiajs/vue3';
import { preloadPage } from './pages';

/**
 * App-wide prefetching for in-app links, so the next page is usually already loaded when it is opened. Pointing at a
 * link (75 ms) or touching it fetches its page in the background; the response is kept for 30 s and served stale up to
 * 5 min while a fresh copy loads. One listener covers every link, including table rows and menus.
 *
 * Never prefetched: sign-out and other non-GET actions, downloads, new-tab and external links, the current page, and
 * anything marked `data-no-prefetch`. Any successful write (POST/PUT/PATCH/DELETE) clears the cache so no stale page is
 * shown after it. After each page load, once the browser is idle, the navigation's destinations are fetched too, so the
 * usual next page is ready before the pointer gets there. Each prefetched page's code is downloaded along with its
 * data: otherwise a page's first visit waits for its chunks after the data arrives (seconds on a slow connection).
 */
const SKIP = [/\/logout$/i, /^\/files\//, /\/export(?:$|\?)/i, /^\/downloads?\//i];
const HOVER_DELAY = 75;
const IDLE_MAX = 8;
const NAV_LINKS = 'nav a[href], header a[href], [role="navigation"] a[href]';

let installed = false;
let idleScheduled = false;

/** Chromium only; elsewhere undefined and treated as a good connection. */
function connection() {
    return (navigator as Navigator & { connection?: { saveData?: boolean; effectiveType?: string; downlink?: number } }).connection;
}

function prefetchable(href: string): string | null {
    const url = new URL(href, location.href);
    if (url.origin !== location.origin || url.pathname === location.pathname) return null;
    if (SKIP.some((re) => re.test(url.pathname))) return null;
    return url.pathname + url.search;
}

function hrefOf(a: HTMLAnchorElement | null): string | null {
    if (!a || a.target === '_blank' || a.hasAttribute('download') || a.closest('[data-no-prefetch]')) return null;
    const method = a.dataset.method?.toLowerCase();
    if (method && method !== 'get') return null;
    return prefetchable(a.href);
}

function target(event: Event): string | null {
    return hrefOf((event.target as Element | null)?.closest?.('a[href]') as HTMLAnchorElement | null);
}

function prefetch(href: string) {
    router.prefetch(href, { method: 'get' }, { cacheFor: ['30s', '5m'] });
}

/** Prefetching demo pages show each Link mode; an app-wide hover prefetch would pre-empt them. */
function demoPage() {
    return location.pathname.startsWith('/features/prefetching');
}

function prefetchNavWhenIdle() {
    if (demoPage()) return;
    // On 3G or under ~1.5 Mbit/s, fetching every nav page's code slows the page the visitor actually clicks; hovering still prefetches.
    const conn = connection();
    if (conn?.saveData || /(^|-)2g$/.test(conn?.effectiveType ?? '') || conn?.effectiveType === '3g' || (conn?.downlink ?? Infinity) < 1.5)
        return;
    if (idleScheduled) return;
    idleScheduled = true;
    const idle = window.requestIdleCallback ?? ((fn: () => void) => setTimeout(fn, 600));
    idle(() => {
        idleScheduled = false;
        const hrefs = new Set<string>();
        for (const a of document.querySelectorAll<HTMLAnchorElement>(NAV_LINKS)) {
            const path = hrefOf(a);
            if (path) hrefs.add(path);
            if (hrefs.size >= IDLE_MAX) break;
        }
        hrefs.forEach(prefetch);
    });
}

export function installLinkPrefetch() {
    if (typeof document === 'undefined' || installed) return;
    installed = true;

    // A page's code is warmed for every prefetch, including the Link components' own hover/mount prefetches.
    router.on('prefetched', (event) => {
        try {
            const { data } = event.detail.response;
            const { component } = typeof data === 'string' ? JSON.parse(data) : data;
            if (component) preloadPage(component);
        } catch {
            // A prefetch that was not Inertia JSON has no component to warm.
        }
    });
    router.on('finish', (event) => {
        const visit = event.detail.visit;
        if (visit.method !== 'get' && !visit.cancelled && !visit.interrupted) router.flushAll();
    });

    // Saving data or on a 2G connection: don't spend the visitor's bandwidth on guesses. Links that ask for a prefetch
    // still get their page code warmed above.
    const conn = connection();
    if (conn?.saveData || /(^|-)2g$/.test(conn?.effectiveType ?? '')) return;

    let timer: ReturnType<typeof setTimeout> | undefined;
    document.addEventListener('pointerover', (e) => {
        if (demoPage()) return;
        const href = target(e);
        clearTimeout(timer);
        if (href) timer = setTimeout(() => prefetch(href), HOVER_DELAY);
    });
    document.addEventListener('pointerout', () => clearTimeout(timer));
    document.addEventListener(
        'pointerdown',
        (e) => {
            if (demoPage()) return;
            const href = target(e);
            if (href) prefetch(href);
        },
        { passive: true },
    );
    document.addEventListener('focusin', (e) => {
        if (demoPage()) return;
        const href = target(e);
        if (href) prefetch(href);
    });

    window.addEventListener('load', prefetchNavWhenIdle, { once: true });
    if (document.readyState === 'complete') prefetchNavWhenIdle();
    router.on('navigate', prefetchNavWhenIdle);
}
