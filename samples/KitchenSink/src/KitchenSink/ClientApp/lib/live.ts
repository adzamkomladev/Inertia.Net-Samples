import type { LiveOptions } from '@inertiajs/core';
import { sse } from './inertia-sse';
import { signalr } from './inertia-signalr';

// One build-time switch exercises both live transports: SSE is the default (no client library), while
// `VITE_LIVE_TRANSPORT=signalr` uses the hub mounted at /inertia-live/signalr.
export const live: LiveOptions = import.meta.env.VITE_LIVE_TRANSPORT === 'signalr' ? signalr({ url: '/inertia-live/signalr' }) : sse();
