import { installWorker } from '@inertia-dotnet/client/pwa'
import { installPush } from '@inertia-dotnet/client/push'

declare const self: EventTarget & { readonly registration: ServiceWorkerRegistration }

installWorker(self, {
  revision: '__OFFLINE_REVISION__',
  shell: 'pwa/offline.html',
  assets: [
    { path: 'pwa/offline.html', type: 'text/html' },
    { path: 'pwa/library.js', type: 'text/javascript' },
    { path: 'icons/192.png', type: 'image/png' },
  ],
  entries: ['', 'products', 'deals', 'account/alerts', 'account/orders'],
})
installPush(self, { inbox: 'account/alerts', icon: 'icons/192.png' })
