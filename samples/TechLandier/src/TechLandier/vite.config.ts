import { hotFile } from '@inertia-dotnet/client/vite'
import path from 'node:path'
import inertia from '@inertiajs/vite'
import tailwindcss from '@tailwindcss/vite'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vite'

export default defineConfig(({ command, mode, isSsrBuild }) => {
  if (command === 'build' && mode === 'embedded-ssr') {
    // Both embedded engines load the same self-contained classic script from ssr/embedded.js.
    return {
      publicDir: false,
      plugins: [vue()],
      ssr: { noExternal: true, target: 'webworker' },
      define: { 'process.env.NODE_ENV': JSON.stringify('production') },
      build: {
        ssr: 'ClientApp/embedded.ts',
        outDir: 'ssr',
        emptyOutDir: true,
        rolldownOptions: { output: { format: 'iife', entryFileNames: 'embedded.js' } },
      },
    }
  }

  return {
    base: command === 'build' ? '/build/' : '/',
    publicDir: false,
    plugins: [vue(), tailwindcss(), inertia({ ssr: { entry: 'ClientApp/ssr.ts', host: '127.0.0.1', port: 13714 } }), hotFile()],
    resolve: { alias: { '@': path.resolve(import.meta.dirname, 'ClientApp') } },
    server: { port: 5173, strictPort: true, cors: true },
    // The Node SSR build is kept for local comparisons; production uses ssr/embedded.js.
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
  }
})
