import { hotFile } from '@inertia-dotnet/client/vite'
import path from 'node:path'
import inertia from '@inertiajs/vite'
import tailwindcss from '@tailwindcss/vite'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vite'

export default defineConfig(({ command, isSsrBuild }) => ({
  base: command === 'build' ? '/build/' : '/',
  publicDir: false,
  plugins: [vue(), tailwindcss(), inertia({ ssr: { entry: 'ClientApp/ssr.ts', host: '127.0.0.1', port: 13714 } }), hotFile()],
  resolve: { alias: { '@': path.resolve(import.meta.dirname, 'ClientApp') } },
  server: { port: 5173, strictPort: true, cors: true },
  // Bundle deps into ssr/ssr.js so the runtime image needs only the node binary, no node_modules.
  ssr: { noExternal: command === 'build' ? true : undefined },
  build: isSsrBuild
    ? { outDir: 'ssr', emptyOutDir: true }
    : {
        outDir: 'wwwroot/build',
        emptyOutDir: true,
        manifest: true,
        rolldownOptions: {
          input: 'ClientApp/app.ts',
          output: {
            codeSplitting: {
              groups: [{ name: 'vue', test: /[\\/]node_modules[\\/](?:vue|@vue)[\\/]/ }],
            },
          },
        },
      },
}))
