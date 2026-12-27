import { sse } from '@inertia-dotnet/client/sse'

// One transport for Inertia live props (the raw /realtime hub stays SignalR for storefront pulses).
export const live = sse()
