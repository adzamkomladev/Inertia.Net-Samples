import { createInertiaApp } from '@inertiajs/svelte'
import { layout } from './setup'
import { signalr } from '@inertia-dotnet/client/signalr'

// @inertiajs/vite wraps this call in the SSR server bootstrap (createServer + svelte/server render).
createInertiaApp({ layout, live: signalr() })
