import { useCallback, useEffect, useState } from 'react'

type SavedDraft<T> = { savedAt: number; data: T }

/**
 * Keeps a copy of an unfinished form on this device so a refresh, crash or closed tab does not lose writing.
 * It never writes to the server and never restores automatically: the reader chooses Restore or Discard.
 */
export function useLocalDraft<T>(key: string, data: T, isDirty: boolean) {
  const [initialSerialized] = useState(() => JSON.stringify(data))
  const [savedAt, setSavedAt] = useState<number | null>(null)
  const [recovered, setRecovered] = useState<SavedDraft<T> | null>(null)

  // Read once when the form mounts or its draft identity changes.
  const draftRef = useCallback(
    (form: HTMLFormElement | null) => {
      if (!form) return
      setRecovered(null)
      setSavedAt(null)
      try {
        const raw = localStorage.getItem(key)
        if (!raw) return
        const saved = JSON.parse(raw) as SavedDraft<T>
        if (!saved || typeof saved.savedAt !== 'number' || !saved.data) {
          localStorage.removeItem(key)
          return
        }
        if (JSON.stringify(saved.data) === initialSerialized) {
          localStorage.removeItem(key)
          return
        }
        setRecovered(saved)
        setSavedAt(saved.savedAt)
      } catch {
        // Storage may be disabled or contain an unreadable draft.
      }
    },
    [initialSerialized, key],
  )

  useEffect(() => {
    if (!isDirty) return
    const timer = setTimeout(() => {
      const now = Date.now()
      try {
        localStorage.setItem(key, JSON.stringify({ savedAt: now, data }))
        setSavedAt(now)
      } catch {
        // Private mode or a full quota: autosave is best-effort and must never block writing.
      }
    }, 800)
    return () => clearTimeout(timer)
  }, [data, isDirty, key])

  const clear = useCallback(() => {
    try {
      localStorage.removeItem(key)
    } catch {
      // Ignore storage failures.
    }
    setSavedAt(null)
    setRecovered(null)
  }, [key])

  /** Returns the saved payload and stops offering it; the caller applies it to the form. */
  const restore = useCallback(() => {
    if (!recovered) return null
    setRecovered(null)
    setSavedAt(recovered.savedAt)
    return recovered.data
  }, [recovered])

  return { draftRef, recovered, savedAt, clear, restore }
}
