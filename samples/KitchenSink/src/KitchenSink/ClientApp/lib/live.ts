import type { LiveOptions } from '@inertiajs/core';
import { sse } from '@inertia-dotnet/client/sse';
import { signalr } from '@inertia-dotnet/client/signalr';

// One build-time switch exercises both live transports: SSE is the default (EventSource), while
// `VITE_LIVE_TRANSPORT=signalr` uses the hub mounted at /inertia-live/signalr.
export const live: LiveOptions = import.meta.env.VITE_LIVE_TRANSPORT === 'signalr' ? signalr({ url: '/inertia-live/signalr' }) : sse();
