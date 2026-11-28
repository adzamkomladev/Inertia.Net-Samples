import { sse } from './inertia-sse'

// One transport for Inertia live props and the feed's public post events.
export const live = sse()
