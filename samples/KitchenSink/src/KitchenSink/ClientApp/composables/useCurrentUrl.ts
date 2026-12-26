import type { InertiaLinkProps } from '@inertiajs/vue3';
import { usePage } from '@inertiajs/vue3';
import { computed } from 'vue';
import { toUrl } from '@/lib/utils';

const page = usePage();
const currentUrlReactive = computed(
    () => new URL(page.url, typeof window !== 'undefined' ? window.location.origin : 'http://localhost').pathname,
);

export function useCurrentUrl() {
    function isCurrentUrl(urlToCheck: NonNullable<InertiaLinkProps['href']>) {
        const urlToCompare = currentUrlReactive.value;
        const urlString = toUrl(urlToCheck);

        if (!urlString.startsWith('http')) {
            return urlString === urlToCompare;
        }

        try {
            const absoluteUrl = new URL(urlString);

            return absoluteUrl.pathname === urlToCompare;
        } catch {
            return false;
        }
    }

    return { isCurrentUrl };
}
