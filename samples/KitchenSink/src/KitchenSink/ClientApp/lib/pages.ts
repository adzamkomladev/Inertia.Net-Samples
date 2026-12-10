/** Every page component, each its own lazy chunk. The Inertia Vite plugin resolves pages from the same glob. */
const pages = import.meta.glob('../pages/**/*.vue');

/** Downloads a page's code in the background so opening it later waits only for its data. */
export function preloadPage(name: string) {
    const load = pages[`../pages/${name}.vue`];
    if (load) void load().catch(() => {}); // a failed warm-up is retried by the real visit
}
