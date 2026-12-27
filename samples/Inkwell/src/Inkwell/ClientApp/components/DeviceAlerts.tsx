import { useEffect, useRef, useState } from 'react'
import { BellRing, Download } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { descriptions, installApp, watchDevice, type DeviceStatus } from '@/lib/pwa'

export default function DeviceAlerts({ available }: { available: boolean }) {
  const device = useRef<ReturnType<typeof watchDevice> | null>(null)
  const [{ state, busy }, update] = useState<DeviceStatus>({ state: 'loading', busy: true })
  useEffect(() => {
    const current = watchDevice(available, update)
    device.current = current
    return current.stop
  }, [available])

  return (
    <section aria-label="Device settings" aria-busy={busy} className="mt-6 flex flex-wrap items-center gap-x-4 gap-y-3 border-y py-5">
      <BellRing aria-hidden className="size-5 text-brand" />
      <div className="min-w-0 flex-1 basis-52">
        <h2 className="font-medium">Push notifications</h2>
        <p role="status" className="mt-1 text-sm text-muted-foreground">
          {descriptions[state]}
        </p>
      </div>
      <div className="flex flex-wrap gap-2">
        {(state === 'disabled' || state === 'rotate') && (
          <Button className="rounded-full" disabled={busy} onClick={() => device.current?.run('enable')}>
            Turn on
          </Button>
        )}
        {(state === 'enabled' || state === 'muted') && (
          <>
            <Button
              className="rounded-full"
              variant="outline"
              disabled={busy}
              onClick={() => device.current?.run(state === 'enabled' ? 'mute' : 'resume')}
            >
              {state === 'enabled' ? 'Pause' : 'Resume'}
            </Button>
            {state === 'enabled' && (
              <Button variant="ghost" disabled={busy} onClick={() => device.current?.run('test')}>
                Test alert
              </Button>
            )}
            <Button variant="ghost" disabled={busy} onClick={() => device.current?.run('disable')}>
              Turn off
            </Button>
          </>
        )}
        {(state === 'denied' || state === 'error') && (
          <Button variant="outline" disabled={busy} onClick={() => device.current?.run('retry')}>
            Try again
          </Button>
        )}
        <Button className="rounded-full" variant="ghost" onClick={installApp}>
          <Download aria-hidden />
          Install Inkwell
        </Button>
      </div>
    </section>
  )
}
