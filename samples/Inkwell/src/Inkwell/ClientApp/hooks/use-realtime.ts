import { useEffect, useRef } from 'react'
import type { LiveChannel } from '@inertiajs/core'
import { router, usePage } from '@inertiajs/react'
import { live } from '@/lib/live'
import { playNotificationSound } from '@/lib/notification-sound'
import { toast } from 'sonner'

// Public post-card events and per-user notifications ride the same Server-Sent Events stream as Inertia live props.
// Counter patches and removals are applied in place, without a request, because the feed's `posts` prop is a Scroll
// prop and cannot be a live prop (adoption note in docs/CONTRACT.md). Everything that is a normal prop — the
// notifications badge and the analytics dashboards — refreshes itself through Inertia's liveProps handlers.
type Counts = { id: string; sequence: number; likeCount: number; commentCount: number; viewCount: number; repostCount: number }
type LivePayload = {
  __inertia?: {
    event?: string
    props?: {
      postCounters?: Counts
      newPostId?: string
      removedPostId?: string
      notification?: { message: string; href: string }
    }
  }
}
const PostsChannel: LiveChannel = { type: 'public', name: 'posts' }
const announced = new Set<string>()
let lastSequence = -1

export function patchCounters<T extends Record<string, any>>(items: T[], event: Counts) {
  return items.map((item) =>
    String(item.id) === String(event.id)
      ? {
          ...item,
          likeCount: event.likeCount,
          commentCount: event.commentCount,
          viewCount: event.viewCount,
          repostCount: event.repostCount,
        }
      : item,
  )
}
export function applyCounterEvent<T extends Record<string, any>>(items: T[], event: Counts, lastSequence = -1) {
  return event.sequence <= lastSequence
    ? { items, sequence: lastSequence, applied: false }
    : { items: patchCounters(items, event), sequence: event.sequence, applied: true }
}

export function useRealtime(identity?: string) {
  const page = usePage()
  const pageRef = useRef(page)
  pageRef.current = page
  useEffect(() => {
    if (typeof window === 'undefined') return
    let disposed = false
    // Counts overlapping visits (async toggles, prefetches) so counter events wait for all of them.
    let activeVisits = 0
    let pendingPrompt = false
    let connectedOnce = false
    const pendingCounters = new Map<string, Counts>()
    const pendingRemoved = new Set<string>()
    const updatePosts = (events: Counts[], removed: Set<string> = new Set()) => {
      const current = pageRef.current
      const relevant = events.filter(
        (event) =>
          (current.props.posts as any)?.data?.some((post: any) => String(post.id) === String(event.id)) ||
          String((current.props.post as any)?.id) === String(event.id),
      )
      const removedVisible = [...removed].filter((id) => (current.props.posts as any)?.data?.some((post: any) => String(post.id) === id))
      if (!relevant.length && !removedVisible.length) return
      router.replace({
        url: current.url,
        component: current.component,
        preserveState: true,
        preserveScroll: true,
        props: (old: any) => {
          const next = { ...old }
          if (old.posts?.data)
            next.posts = {
              ...old.posts,
              data: relevant
                .reduce((items, event) => patchCounters(items, event), old.posts.data)
                .filter((post: any) => !removedVisible.includes(String(post.id))),
            }
          if (old.post)
            next.post = relevant.reduce(
              (post, event) =>
                String(post.id) === String(event.id)
                  ? {
                      ...post,
                      likeCount: event.likeCount,
                      commentCount: event.commentCount,
                      viewCount: event.viewCount,
                      repostCount: event.repostCount,
                    }
                  : post,
              old.post,
            )
          return next
        },
      })
    }
    const promptRefresh = () => {
      const current = pageRef.current
      if (
        (!(current.props as any).posts?.data && current.component !== 'Posts/Show') ||
        /^\/posts\/(create|[^/]+\/edit)/.test(window.location.pathname)
      )
        return
      toast('You are back online', {
        action: {
          label: 'Refresh',
          onClick: () => {
            const url = new URL(window.location.href)
            url.searchParams.delete('cursor')
            url.searchParams.delete('page')
            router.visit(url, { replace: true, preserveState: true, preserveScroll: true })
          },
        },
      })
    }
    const removeStart = router.on('start', () => {
      activeVisits++
    })
    const removeFinish = router.on('finish', (event) => {
      activeVisits = Math.max(0, activeVisits - 1)
      // Only a full (non-partial) load actually fetched the new posts the prompt announced.
      const visit = event.detail.visit
      if (visit.completed && !visit.prefetch && !visit.only.length && (pageRef.current.props.posts as any)?.data) {
        announced.clear()
        toast.dismiss('new-posts')
      }
      if (activeVisits) return
      if (pendingCounters.size || pendingRemoved.size) {
        updatePosts([...pendingCounters.values()], pendingRemoved)
        pendingCounters.clear()
        pendingRemoved.clear()
      }
      if (pendingPrompt) {
        pendingPrompt = false
        promptRefresh()
      }
    })
    const announce = (id: string) => {
      const current = pageRef.current
      if (!(current.props.posts as any)?.data || /^\/posts\/(create|[^/]+\/edit)/.test(window.location.pathname)) return
      const key = String(id)
      if (announced.has(key)) return
      announced.add(key)
      if (announced.size > 200) announced.delete(announced.values().next().value!)
      toast(`${announced.size} new post${announced.size === 1 ? '' : 's'} available`, {
        id: 'new-posts',
        duration: Infinity,
        action: {
          label: 'Refresh',
          onClick: () => {
            announced.clear()
            toast.dismiss('new-posts')
            if (!(pageRef.current.props as any).posts?.data || /^\/posts\/(create|[^/]+\/edit)/.test(window.location.pathname)) return
            const url = new URL(window.location.href)
            url.searchParams.delete('cursor')
            url.searchParams.delete('page')
            router.visit(url, { replace: true, preserveState: true, preserveScroll: true })
          },
        },
      })
    }
    const handlePayload = (payload: unknown) => {
      if (disposed) return
      const props = (payload as LivePayload | null)?.__inertia?.props
      if (!props) return
      if (props.postCounters) {
        const event = props.postCounters
        const key = String(event.id)
        const result = applyCounterEvent([], event, lastSequence)
        if (!result.applied) return
        lastSequence = result.sequence
        if (!activeVisits) updatePosts([event])
        else pendingCounters.set(key, event)
      }
      if (props.newPostId) announce(props.newPostId)
      if (props.removedPostId) {
        const key = String(props.removedPostId)
        if (activeVisits) pendingRemoved.add(key)
        else updatePosts([], new Set([key]))
      }
      if (props.notification) {
        const notification = props.notification
        // The badge and the inbox are live props and refresh on their own; these values only speak.
        playNotificationSound()
        toast(notification.message, { action: { label: 'Open', onClick: () => router.visit(notification.href) } })
      }
    }
    const transport = live.transport
    if (!('subscribeToChannel' in transport)) return
    const stops = [transport.subscribeToChannel(PostsChannel, handlePayload)]
    if (identity) stops.push(transport.subscribeToChannel({ type: 'private', name: `users.${identity}` }, handlePayload))
    const stopStatus = transport.onStatusChange?.((connected) => {
      if (!connected) return
      if (!connectedOnce) {
        connectedOnce = true
        return
      }
      // A reconnect can miss events: reload every live prop and warn the reader that the feed may be stale.
      lastSequence = -1
      const current = pageRef.current
      if (!(current.props as any).posts?.data && current.component !== 'Posts/Show') return
      if (activeVisits) pendingPrompt = true
      else promptRefresh()
    })
    return () => {
      disposed = true
      announced.clear()
      toast.dismiss('new-posts')
      removeStart()
      removeFinish()
      stops.forEach((stop) => stop())
      if (stopStatus) stopStatus()
    }
  }, [identity])
}
