import './embedded-globals'
import { createInertiaApp } from '@inertiajs/vue3'
import type { DefineComponent } from 'vue'
import { renderToString } from 'vue/server-renderer'
import { layout, title } from './setup'
import { live } from './lib/live'
import { registerEmbeddedRender } from './embedded-runtime'

// The embedded production renderer. Vite bundles this file and the server-rendered
// pages into ssr/embedded.js; the V8 engine calls globalThis.renderInertiaPage from there.
// Keep this list in sync with StoreRootView.ServerRendered: client-only pages may pull
// in browser-only dependencies (charts style injection, for one) that V8 does not have.
const pages = import.meta.glob<{ default: DefineComponent }>(
  [
    './pages/Home.vue',
    './pages/products/Index.vue',
    './pages/products/Show.vue',
    './pages/deals/Index.vue',
    './pages/pages/About.vue',
    './pages/pages/Policy.vue',
    './pages/Auth/Login.vue',
    './pages/Auth/Register.vue',
  ],
  { eager: true },
)
const render = createInertiaApp({
  serverHead: true,
  layout,
  title,
  live,
  resolve: (name) => pages[`./pages/${name}.vue`],
})

type Page = Parameters<Exclude<Awaited<typeof render>, void>>[0]
registerEmbeddedRender<Page>(async (page) => {
  const app = await render
  if (!app) throw new Error('createInertiaApp did not return a server render function')
  return app(page, renderToString)
})
