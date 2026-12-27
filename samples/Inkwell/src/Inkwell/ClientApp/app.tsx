import './app.css'
import { startPwa } from './lib/pwa'
import { createInertiaApp } from '@inertiajs/react'
import { installLinkPrefetch } from '@/lib/link-prefetch'
import { live } from '@/lib/live'
import { defaults, layout, title } from '@/setup'

// @inertiajs/vite injects the page resolver (ClientApp/pages/**) and hydrates when the page was server-rendered.
// Live props (notifications badge, analytics dashboards) refresh over Server-Sent Events; the stream starts on the
// first subscription and reopens when a page joins or leaves a channel.
// In-app links load their data and page chunk in the background before the click (lib/link-prefetch.ts).
startPwa()
installLinkPrefetch()
createInertiaApp({ layout, title, defaults, progress: { color: 'var(--brand)', delay: 250 }, live })
