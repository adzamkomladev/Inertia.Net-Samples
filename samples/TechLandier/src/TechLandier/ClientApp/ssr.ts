import { createInertiaApp } from '@inertiajs/vue3'
import { layout, title } from './setup'
import { live } from './lib/live'

// @inertiajs/vite wraps this call in the SSR server bootstrap (createServer + renderToString).
// SSR pages subscribe to nothing (server-side), so the transport never opens a stream during a render.
createInertiaApp({ layout, title, live })
