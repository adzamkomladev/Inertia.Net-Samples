import { buildWorker } from '@inertia-dotnet/client/vite'
import { createHash } from 'node:crypto'
import { existsSync } from 'node:fs'
import { readFile, writeFile } from 'node:fs/promises'
import { build } from 'vite'

// The library opens without a network connection or an authenticated Inertia page.
await build({
  configFile: false,
  publicDir: false,
  define: { 'process.env.NODE_ENV': JSON.stringify('production') },
  build: {
    outDir: 'wwwroot/pwa',
    emptyOutDir: false,
    lib: { entry: 'ClientApp/offline.ts', formats: ['es'], fileName: () => 'library.js' },
  },
})
await buildWorker()
const revision = createHash('sha256')
for (const path of ['sw.js', 'pwa/offline.html', 'pwa/library.js', 'icons/192.png']) {
  revision.update(await readFile('wwwroot/' + path))
}
// A release can change the online app without touching the offline shell.
const manifest = 'wwwroot/build/.vite/manifest.json'
if (existsSync(manifest)) revision.update(await readFile(manifest))
const worker = await readFile('wwwroot/sw.js', 'utf8')
await writeFile('wwwroot/sw.js', worker.replace('__OFFLINE_REVISION__', revision.digest('hex').slice(0, 16)))
