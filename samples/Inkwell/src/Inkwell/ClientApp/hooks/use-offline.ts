import { useEffect, useState } from 'react'
import { router } from '@inertiajs/react'
import { live } from '@/lib/live'

type Connection = {
  /** The browser's navigator.onLine. */
  online: boolean
  /** Whether the last /ping reached the server. Starts true so a fresh page never flashes "Offline". */
  pinged: boolean
}

const INTERVAL_MS = 20_000

/**
 * Heartbeat the app proves its connection with (playbook: surface failed background calls). The timer resets
 * after every completed Inertia visit — that request already proved the session is alive — and a failed ping
 * turns the offline banner on until either the browser reports itself online again or a ping succeeds.
 */
export function useOffline(): boolean {
  // Start optimistic: ping/server responses, not a possibly stale navigator.onLine, decide when to show the banner.
  const [state, setState] = useState<Connection>({ online: true, pinged: true })

  useEffect(() => {
    let timer: number | undefined

    const apply = (next: Connection) => setState((s) => (s.online === next.online && s.pinged === next.pinged ? s : next))

    const ping = async () => {
      try {
        const r = await fetch('/ping', { cache: 'no-store', signal: AbortSignal.timeout(5_000) })
        // A successful server response is stronger evidence than navigator.onLine, which is stale/false on
        // some browsers (VPNs, mobile networks, privacy modes) even while requests and SSE work.
        apply({ online: r.ok || navigator.onLine, pinged: r.ok })
      } catch {
        apply({ online: navigator.onLine, pinged: false })
      }
      timer = window.setTimeout(() => void ping(), INTERVAL_MS)
    }

    // Any completed visit proves the connection, so the next heartbeat is due INTERVAL_MS from now.
    const finish = () => {
      apply({ online: true, pinged: true })
      window.clearTimeout(timer)
      timer = window.setTimeout(() => void ping(), INTERVAL_MS)
    }
    const removeFinish = router.on('finish', finish)

    const online = () => void ping() // back online: verify at once instead of waiting for the timer
    const offline = () => apply({ online: false, pinged: false })
    window.addEventListener('online', online)
    window.addEventListener('offline', offline)

    // A connected live stream is direct proof the network and the server are reachable, even when a
    // browser reports itself offline or a heartbeat is blocked by a proxy/extension.
    const transport = live.transport
    const stopLiveStatus =
      'onStatusChange' in transport
        ? transport.onStatusChange?.((connected) => connected && apply({ online: true, pinged: true }))
        : undefined

    timer = window.setTimeout(() => void ping(), INTERVAL_MS)
    return () => {
      removeFinish()
      window.removeEventListener('online', online)
      window.removeEventListener('offline', offline)
      stopLiveStatus?.()
      window.clearTimeout(timer)
    }
  }, [])

  return !state.online || !state.pinged
}
