import { sse } from './inertia-sse'

// One transport for Inertia live props (the raw /realtime hub stays SignalR for storefront pulses).
export const live = sse()
