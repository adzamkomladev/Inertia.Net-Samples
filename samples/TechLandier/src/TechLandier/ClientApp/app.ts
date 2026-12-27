import './app.css'
import { startPwa } from './lib/pwa'
import { createApp } from 'vue'
import { createInertiaApp } from '@inertiajs/vue3'
import AppToaster from './components/AppToaster.vue'
import OfflineBanner from './components/OfflineBanner.vue'
import { layout, title } from './setup'
import { installLinkPrefetch } from './lib/link-prefetch'
import { live } from './lib/live'

// @inertiajs/vite injects the page resolver (ClientApp/pages/**). Hydrates automatically when the page was server-rendered.
// Live props (notification bell, admin dashboards, order timelines) refresh over Server-Sent Events; the stream starts
// on the first subscription and reopens when a page joins or leaves a channel.
// In-app links load their data and page chunk in the background before the click (lib/link-prefetch.ts).
startPwa()
installLinkPrefetch()
createInertiaApp({ layout, title, progress: { color: 'var(--primary)' }, live })

// One Toaster for every layout, client only (toasts are never part of server-rendered HTML).
const toaster = document.createElement('div')
document.body.appendChild(toaster)
createApp(AppToaster).mount(toaster)

// One offline pill for every layout, client only; it shows when the browser or the heartbeat says the app is offline.
const offline = document.createElement('div')
document.body.appendChild(offline)
createApp(OfflineBanner).mount(offline)
