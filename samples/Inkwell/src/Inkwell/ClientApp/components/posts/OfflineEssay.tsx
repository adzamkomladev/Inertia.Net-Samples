import { useEffect, useState } from 'react'
import { Check, Download, Loader2 } from 'lucide-react'
import { savePublic, savedPublic } from '@inertia-dotnet/client/pwa'
import { toast } from 'sonner'
import { Button } from '@/components/ui/button'
import { ensureOffline } from '@/lib/pwa'

export default function OfflineEssay({ id }: { id: string }) {
  const path = 'pwa/posts/' + id
  const [saved, setSaved] = useState(false)
  const [busy, setBusy] = useState(false)
  useEffect(() => {
    let current = true
    savedPublic('/')
      .then((rows) => {
        if (current) setSaved(rows.some((item) => item.url === new URL(path, location.origin).href))
      })
      .catch(() => {})
    return () => {
      current = false
    }
  }, [path])
  async function save() {
    setBusy(true)
    try {
      await ensureOffline()
      await savePublic('/', path)
      setSaved(true)
      toast.success('Essay saved for offline reading')
    } catch {
      toast.error('Could not save this essay. Check your connection and available browser storage.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-x-4 gap-y-2 text-sm">
      <Button className="rounded-full" variant="outline" disabled={busy} onClick={save}>
        {busy ? <Loader2 className="animate-spin" /> : saved ? <Check className="text-brand" /> : <Download />}
        {busy ? 'Saving…' : saved ? 'Update copy' : 'Save offline'}
      </Button>
      <a
        data-no-prefetch
        href="/pwa/offline.html"
        className="inline-flex min-h-11 items-center text-muted-foreground hover:text-foreground hover:underline"
      >
        Offline reading
      </a>
    </div>
  )
}
