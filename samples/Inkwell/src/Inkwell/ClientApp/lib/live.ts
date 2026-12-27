import { sse } from '@inertia-dotnet/client/sse'

// One transport for Inertia live props and the feed's public post events.
export const live = sse()
