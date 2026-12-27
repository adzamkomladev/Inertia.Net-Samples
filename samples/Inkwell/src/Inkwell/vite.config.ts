import { hotFile } from '@inertia-dotnet/client/vite'
import path from 'node:path'
import inertia from '@inertiajs/vite'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig(({ command, isSsrBuild }) => ({
  // Dev: assets come from the Vite origin; build: from the app's /build/ path.
  base: command === 'build' ? '/build/' : '/',
  publicDir: false,
  plugins: [
    react(),
    tailwindcss(),
    // SSR server listens on 127.0.0.1:13714, the Inertia.Net default SSR address.
    inertia({ ssr: { entry: 'ClientApp/ssr.tsx', host: '127.0.0.1', port: 13714, sourcemap: false } }),
    hotFile(),
  ],
  resolve: { alias: { '@': path.resolve(import.meta.dirname, 'ClientApp') } },
  // The page is served by ASP.NET, so asset URLs (fonts, images) must name the Vite origin to resolve in dev.
  server: { port: 5173, strictPort: true, cors: true, origin: 'http://localhost:5173' },
  // Bundle production SSR; let Bun load CommonJS dependencies natively during development.
  ssr: { noExternal: command === 'build' ? true : undefined },
  build: isSsrBuild
    ? { outDir: 'ssr', emptyOutDir: true }
    : {
        outDir: 'wwwroot/build',
        emptyOutDir: true,
        manifest: true,
        rolldownOptions: {
          input: 'ClientApp/app.tsx',
          output: {
            codeSplitting: {
              groups: [{ name: 'react', test: /[\\/]node_modules[\\/](?:react|react-dom|scheduler)[\\/]/ }],
            },
          },
        },
      },
}))
