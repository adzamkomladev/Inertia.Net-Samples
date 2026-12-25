import assert from 'node:assert/strict'
import { createServer } from 'vite'

// Exercise the same module runner as bun run dev without opening ports.
const server = await createServer({ server: { middlewareMode: true }, appType: 'custom' })
try {
  const { default: render } = await server.ssrLoadModule('ClientApp/ssr.ts')
  const result = await render({
    component: 'deals/Index',
    url: '/deals',
    version: null,
    props: { appName: 'SSR check', auth: { user: null }, errors: {}, products: { data: [] }, sort: 'discount' },
    flash: {},
    clearHistory: false,
    encryptHistory: false,
  })
  assert.ok(result.body.includes('No deals right now'))
  console.log('Development SSR rendered deals/Index successfully')
} finally {
  await server.close()
}
