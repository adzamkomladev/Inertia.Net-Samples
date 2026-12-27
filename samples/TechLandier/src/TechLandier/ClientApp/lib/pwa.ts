import { badge, capabilities, install, offline, registerPwa, updates } from '@inertia-dotnet/client/pwa'
import { createPush, onInbox, pushPermission } from '@inertia-dotnet/client/push'
import { router } from '@inertiajs/vue3'
import { toast } from 'vue-sonner'

let prompt: (() => Promise<boolean>) | undefined
let worker: Promise<ServiceWorkerRegistration | undefined> | undefined

export function startPwa() {
  if (!capabilities().worker) return
  const stopInstall = install((next) => {
    prompt = next
  })
  let stopUpdates: (() => void) | undefined
  worker = registerPwa()
    .then(({ registration }) => {
      stopUpdates = updates(registration, (activate) => {
        toast('An update is ready', {
          description: 'Save your work before reloading.',
          duration: Infinity,
          action: {
            label: 'Reload',
            onClick: () => {
              navigator.serviceWorker.addEventListener('controllerchange', () => location.reload(), { once: true })
              activate()
            },
          },
        })
      })
      return registration
    })
    .catch(() => undefined)

  // A worker message is only a hint. Fetch the authorized props for the current page.
  let visiting = 0
  let pending = false
  const stopStart = router.on('start', () => {
    visiting++
  })
  const refresh = () => {
    pending = visiting > 0
    if (pending) return
    const only = location.pathname === '/account/alerts' ? ['notifications', 'alerts', 'unreadCount'] : ['notifications']
    router.reload({ only, preserveErrors: true })
  }
  const stopInbox = onInbox(refresh)
  const stopFinish = router.on('finish', () => {
    visiting = Math.max(0, visiting - 1)
    if (pending && !visiting) refresh()
  })
  const stopLogout = router.on('success', (event) => {
    if (event.detail.page.clearHistory && event.detail.page.component === 'Auth/Login') void clearDevice().catch(() => {})
  })
  if (import.meta.hot)
    import.meta.hot.dispose(() => {
      stopInstall()
      stopUpdates?.()
      stopStart()
      stopFinish()
      stopInbox()
      stopLogout()
    })
}

// The server revokes the login during sign-out. Clear any visible alerts on shared devices too.
async function clearDevice() {
  localStorage.removeItem('push-enrolled')
  await badge.clear().catch(() => {})
  const registration = await worker
  if (!registration) return
  const alerts = await registration.getNotifications?.()
  for (const alert of alerts ?? []) {
    if (alert.tag.startsWith('inertia:')) alert.close()
  }
  const subscription = await registration.pushManager?.getSubscription()
  if (subscription) await subscription.unsubscribe()
}

export async function installApp() {
  if (capabilities().standalone) return toast('TechLandier is already installed')
  if (!window.isSecureContext) return toast('Open TechLandier over HTTPS to install it.')
  if (prompt) {
    try {
      if (await prompt()) toast.success('Installing TechLandier')
      return
    } catch {
      /* The browser may have dismissed the prompt. */
    }
  }
  toast('Install TechLandier', {
    description: 'Choose Install app in your browser menu. On iPhone or iPad, use Share → Add to Home Screen.',
    duration: 9000,
  })
}

export async function ensureOffline() {
  const registration = await worker
  if (!registration) throw new Error('Offline storage unavailable')
  if (!registration.active) {
    const installing = registration.installing
    if (!installing) throw new Error('Offline storage unavailable')
    await new Promise<void>((resolve, reject) => {
      installing.addEventListener('statechange', () => {
        if (installing.state === 'activated') resolve()
        if (installing.state === 'redundant') reject(new Error('Offline setup failed'))
      })
    })
  }
  return registration
}

type PushState = 'loading' | 'unsupported' | 'denied' | 'unavailable' | 'disabled' | 'enabled' | 'muted' | 'rotate' | 'error'
export type DeviceStatus = { state: PushState; busy: boolean }
export type DeviceAction = 'enable' | 'disable' | 'mute' | 'resume' | 'test' | 'retry'

export const descriptions: Record<PushState, string> = {
  loading: 'Checking this device…',
  unsupported: 'This browser cannot receive push. On iPhone or iPad, install TechLandier and open it from your Home Screen.',
  denied: 'Notifications are blocked. Allow them in your browser settings, then try again.',
  unavailable: 'Push is unavailable on this server. You can still check your inbox here.',
  disabled: 'Get order, payment, care and support updates on this device. No promotions.',
  enabled: 'On for this device. Lock screen alerts hide private details.',
  muted: 'Paused on this device. Your inbox still updates.',
  rotate: 'Turn notifications back on to refresh this device.',
  error: 'Could not check this device. Check your connection and site permissions.',
}

export function watchDevice(available: boolean, update: (status: DeviceStatus) => void) {
  let client: ReturnType<typeof createPush> | undefined
  let state: PushState = 'loading'
  let busy = false
  let disposed = false

  const run = async (action: DeviceAction) => {
    if (busy || disposed) return
    busy = true
    update({ state, busy })
    try {
      if (!available) state = 'unavailable'
      else if (pushPermission() === 'unsupported') state = 'unsupported'
      else if (action === 'retry') {
        const registration = await ensureOffline()
        const { partition, publicKey, keyId } = await offline.session(registration.scope)
        if (!publicKey || !keyId) {
          state = 'unavailable'
          return
        }
        client = createPush({ registration, partition, publicKey, keyId })
        // A new installation has no binding to reconcile. Ask for permission only on Turn on.
        const existing = await registration.pushManager.getSubscription()
        state = existing || localStorage.getItem('push-enrolled') ? await client.reconcile() : 'disabled'
        if (state === 'disabled') localStorage.removeItem('push-enrolled')
        if (pushPermission() === 'denied') state = 'denied'
      } else if (client) {
        if (action === 'enable') {
          await client.enable()
          localStorage.setItem('push-enrolled', '1')
          state = 'enabled'
          toast.success('Notifications turned on')
        } else if (action === 'disable') {
          await client.disable()
          localStorage.removeItem('push-enrolled')
          state = 'disabled'
        } else if (action === 'test') {
          await client.notify('TechLandier notifications are on')
        } else {
          await client.preference(action === 'resume')
          state = action === 'resume' ? 'enabled' : 'muted'
        }
      }
    } catch {
      if (pushPermission() === 'denied') state = 'denied'
      else if (action === 'retry') state = 'error'
      else {
        state = 'error'
        toast.error('Could not complete that action. Check your connection and try again.')
      }
    } finally {
      busy = false
      if (!disposed) update({ state, busy })
    }
  }

  const check = () => {
    if (!document.hidden) void run('retry')
  }
  document.addEventListener('visibilitychange', check)
  window.addEventListener('online', check)
  void run('retry')
  return {
    run,
    stop() {
      disposed = true
      document.removeEventListener('visibilitychange', check)
      window.removeEventListener('online', check)
    },
  }
}
