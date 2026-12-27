import { installApp } from '@/lib/pwa'
import { badge } from '@inertia-dotnet/client/pwa'
import NotificationBell from '@/components/NotificationBell'
import NotificationSound from '@/components/NotificationSound'
import { NavigationSkeleton, usePendingVisit } from '@/components/NavigationSkeleton'
import { Head, Link, router, usePage } from '@inertiajs/react'
import {
  Archive,
  BarChart3,
  Bookmark,
  Download,
  FileText,
  Home,
  LogIn,
  LogOut,
  PenLine,
  Search,
  Settings,
  Sparkles,
  UserRound,
  Users,
  X,
} from 'lucide-react'
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { cn } from 'cn'
import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { Button } from '@/components/ui/button'
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu'
import { Toaster } from '@/components/ui/sonner'
import { OfflineBanner } from '@/components/OfflineBanner'
import { TooltipProvider } from '@/components/ui/tooltip'
import { useFlashToasts } from '@/hooks/use-flash-toasts'
import { useTheme } from '@/hooks/use-theme'
import { useRealtime } from '@/hooks/use-realtime'
import type { AuthUser, Flash, SharedProps } from '@/types/shared'
import { routes } from '@/types/routes'

export function initials(name: string) {
  return (
    name
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((p) => p[0]!.toUpperCase())
      .join('') || '?'
  )
}

export function CopyrightYear() {
  const [year] = useState(() => new Date().getFullYear())
  return year
}

/** Serif wordmark used as the logo. */
export function BrandMark({ className }: { className?: string }) {
  const { appName } = usePage<SharedProps>().props
  return <span className={cn('font-serif text-[1.65rem] leading-none font-semibold tracking-[-0.03em]', className)}>{appName}</span>
}

type NavEntry = { href: string; label: string; icon: typeof Home }

function useActive() {
  const url = usePage().url
  return (href: string) => {
    const path = href.split('?')[0]!
    if (href.includes('?')) return url.split('&')[0] === href
    if (path === '/posts') return url === '/posts' || url.startsWith('/posts?') || url === '/'
    return url === href || url.startsWith(`${path}?`) || url.startsWith(`${path}/`)
  }
}

export function UserAvatar({ user, className }: { user: { name: string; avatarUrl: string | null }; className?: string }) {
  return (
    <Avatar className={cn('size-8', className)}>
      {user.avatarUrl && <AvatarImage src={user.avatarUrl} alt="" />}
      <AvatarFallback className="text-xs">{initials(user.name)}</AvatarFallback>
    </Avatar>
  )
}

function AccountMenu({ user, children }: { user: AuthUser; children: ReactNode }) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>{children}</DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-60">
        <DropdownMenuLabel className="font-normal">
          <div className="truncate text-sm font-medium">{user.name}</div>
          <div className="truncate text-xs text-muted-foreground">{user.email}</div>
        </DropdownMenuLabel>
        <DropdownMenuSeparator />
        <DropdownMenuItem asChild>
          <Link href={routes.users.show.url(user.id)}>
            <UserRound /> Profile
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link href={routes.feed.mine.url()}>
            <FileText /> My posts
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link href={routes.feed.index.url({ query: { mode: 'for-you' } })}>
            <Sparkles /> For you
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link href={routes.bookmarks.index.url()}>
            <Bookmark /> Bookmarks
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link href={routes.analytics.index.url()}>
            <BarChart3 /> Analytics
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link href={routes.feed.archives.url()}>
            <Archive /> Archives
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link href={routes.settings.index.url()}>
            <Settings /> Settings
          </Link>
        </DropdownMenuItem>
        {user.isAdmin && (
          <DropdownMenuItem asChild>
            <Link href={routes.admin.team.url()}>
              <Users /> Team management
            </Link>
          </DropdownMenuItem>
        )}
        <DropdownMenuSeparator />
        <DropdownMenuItem asChild>
          <a data-no-prefetch href="/pwa/offline.html"><Bookmark /> Offline reading</a>
        </DropdownMenuItem>
        <DropdownMenuItem onSelect={() => void installApp()}><Download /> Install Inkwell</DropdownMenuItem>
        <DropdownMenuItem onSelect={() => router.post(routes.logout())}>
          <LogOut /> Log out
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

/** Focuses the given input when "/" is pressed outside a text field. */
function useSlashFocus(enabled: boolean) {
  const input = useRef<HTMLInputElement>(null)
  useEffect(() => {
    if (!enabled) return
    const onKey = (e: KeyboardEvent) => {
      const t = e.target as HTMLElement
      if (e.key !== '/' || e.metaKey || e.ctrlKey || t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName)) return
      e.preventDefault()
      input.current?.focus()
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [enabled])
  return input
}

function SearchForm({
  initial,
  autoFocus,
  onDone,
  className,
  shortcut,
}: {
  initial: string
  autoFocus?: boolean
  onDone?: () => void
  className?: string
  shortcut?: boolean
}) {
  const [q, setQ] = useState(initial)
  const input = useSlashFocus(!!shortcut)
  const submit = (e: FormEvent) => {
    e.preventDefault()
    router.get(routes.posts.index.url(), q.trim() ? { q: q.trim() } : {}, { preserveState: true })
    onDone?.()
  }
  return (
    <form onSubmit={submit} role="search" className={cn('relative', className)}>
      <Search className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden />
      <input
        ref={input}
        type="search"
        value={q}
        onChange={(e) => setQ(e.target.value)}
        autoFocus={autoFocus}
        placeholder="Search essays"
        aria-label="Search posts"
        className="peer h-9 w-full rounded-full border border-transparent bg-muted pr-8 pl-9 text-sm outline-none transition-[background-color,border-color,box-shadow] placeholder:text-muted-foreground focus:border-ring/50 focus:bg-background focus:shadow-[0_0_0_4px_color-mix(in_oklab,var(--ring)_14%,transparent)]"
      />
      {shortcut && !q && (
        <kbd
          aria-hidden
          className="pointer-events-none absolute top-1/2 right-2.5 -translate-y-1/2 rounded border bg-background px-1.5 font-sans text-[11px] leading-5 text-muted-foreground transition-opacity peer-focus:opacity-0"
        >
          /
        </kbd>
      )}
    </form>
  )
}

function HeaderLink({ item, active }: { item: NavEntry; active: boolean }) {
  return (
    <Link
      href={item.href}
      prefetch="hover"
      aria-current={active ? 'page' : undefined}
      className={cn(
        'relative rounded-full px-3 py-1.5 text-sm text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground',
        active && 'bg-muted font-medium text-foreground',
      )}
    >
      {item.label}
    </Link>
  )
}

/** `compose` pages (write, edit) hide the phone tab bar so their own save bar owns the bottom edge. */
export default function AppLayout({
  children,
  title,
  wide,
  compose,
}: {
  children: ReactNode
  title?: string
  wide?: boolean
  compose?: boolean
}) {
  const page = usePage<SharedProps>()
  const { appName, auth } = page.props
  const user = auth.user
  const isActive = useActive()
  const pending = usePendingVisit()
  const [searching, setSearching] = useState(false)
  // Remounting on a new ?q= keeps the box in sync with Back, Clear and search links.
  const query = new URLSearchParams(page.url.split('?')[1] ?? '').get('q') ?? ''
  useRealtime(user?.id)
  const unread = page.props.notifications?.unreadCount ?? 0
  useEffect(() => { badge.set(unread).catch(() => {}) }, [unread])
  useTheme(user?.theme ?? 'system')
  useFlashToasts(page.flash as Flash)

  const nav: NavEntry[] = [
    { href: routes.posts.index.url(), label: 'Latest', icon: Home },
    ...(user
      ? [
          { href: routes.feed.index.url({ query: { mode: 'for-you' } }), label: 'For you', icon: Home },
          { href: routes.feed.index.url({ query: { mode: 'following' } }), label: 'Following', icon: Users },
        ]
      : []),
    { href: routes.users.index.url(), label: 'People', icon: UserRound },
  ]
  const tabs: NavEntry[] = user
    ? [
        { href: routes.posts.index.url(), label: 'Latest', icon: Home },
        { href: routes.feed.index.url({ query: { mode: 'following' } }), label: 'Following', icon: Users },
        ...(user.verified ? [{ href: routes.posts.create.url(), label: 'Write', icon: PenLine }] : []),
        { href: routes.users.index.url(), label: 'People', icon: UserRound },
        { href: routes.bookmarks.index.url(), label: 'Saved', icon: Bookmark },
      ]
    : [
        nav[0]!,
        { href: routes.users.index.url(), label: 'People', icon: UserRound },
        { href: routes.login.url(), label: 'Log in', icon: LogIn },
      ]

  return (
    <TooltipProvider delayDuration={250}>
      <Head title={title ?? ''} />
      <div className="flex min-h-screen flex-col bg-background">
        <a
          href="#content"
          className="sr-only focus:not-sr-only focus:fixed focus:top-2 focus:left-2 focus:z-50 focus:rounded-md focus:bg-background focus:px-3 focus:py-2 focus:text-sm focus:shadow"
        >
          Skip to content
        </a>
        <header className="sticky top-0 z-30 border-b bg-background/85 backdrop-blur-md [view-transition-name:site-header]">
          <div className="mx-auto flex h-14 w-full max-w-5xl items-center gap-2 px-4 sm:px-6 lg:h-16">
            {searching ? (
              <>
                <SearchForm key={query} initial={query} autoFocus onDone={() => setSearching(false)} className="flex-1" />
                <Button variant="ghost" size="icon" className="size-11" onClick={() => setSearching(false)} aria-label="Close search">
                  <X />
                </Button>
              </>
            ) : (
              <>
                <Link
                  href={routes.posts.index.url()}
                  className="inline-flex min-h-11 items-center rounded-md sm:mr-4"
                  aria-label={`${appName} home`}
                >
                  <BrandMark />
                </Link>
                <nav aria-label="Main navigation" className="hidden items-center lg:flex">
                  {nav.map((item) => (
                    <HeaderLink key={item.href} item={item} active={isActive(item.href)} />
                  ))}
                </nav>
                <div className="ml-auto flex items-center gap-1.5">
                  <SearchForm key={query} initial={query} shortcut className="hidden w-56 lg:block" />
                  <Button variant="ghost" size="icon" className="size-11 lg:hidden" onClick={() => setSearching(true)} aria-label="Search">
                    <Search />
                  </Button>
                  {user?.verified && (
                    <Button
                      asChild
                      size="sm"
                      className="group/write hidden h-9 rounded-full px-4 shadow-sm transition-transform active:scale-[0.97] lg:inline-flex"
                    >
                      <Link href={routes.posts.create.url()}>
                        <PenLine className="transition-transform group-hover/write:-rotate-12" /> Write
                      </Link>
                    </Button>
                  )}
                  {user ? (
                    <>
                      <NotificationBell />
                      <NotificationSound />
                      <AccountMenu user={user}>
                        <button
                          type="button"
                          className="flex size-11 items-center justify-center rounded-full lg:size-10"
                          aria-label="Account menu"
                        >
                          <UserAvatar user={user} />
                        </button>
                      </AccountMenu>
                    </>
                  ) : (
                    <>
                      <Button variant="ghost" size="icon" className="size-11 lg:hidden" aria-label="Install Inkwell" onClick={installApp}>
                        <Download />
                      </Button>
                      <Button asChild variant="ghost" size="sm" className="hidden h-9 sm:inline-flex">
                        <Link href={routes.login.url()}>Log in</Link>
                      </Button>
                      <Button asChild size="sm" className="h-9 rounded-full px-4">
                        <Link href={routes.register.url()}>Sign up</Link>
                      </Button>
                    </>
                  )}
                </div>
              </>
            )}
          </div>
        </header>

        {user && !user.verified && (
          <div className="border-b bg-muted px-4 py-2.5 text-center text-sm">
            Verify your email to post, comment and like.{' '}
            <Link href={routes.email.verify.url()} className="font-medium text-brand underline underline-offset-4">
              Resend link
            </Link>
          </div>
        )}

        <main
          id="content"
          aria-busy={pending ? true : undefined}
          className={cn(
            'mx-auto w-full flex-1 px-4 pt-8 sm:px-6 lg:pt-14',
            compose ? 'pb-0' : 'pb-28 lg:pb-20',
            wide ? 'max-w-5xl' : 'max-w-[44rem]',
            // A new topic, feed mode or search keeps the page and dims its list until the results arrive.
            '[&_[role=list]]:transition-opacity [&_[role=list]]:duration-200',
            pending?.samePage && '[&_[role=list]]:opacity-50',
          )}
        >
          {pending?.kind && !pending.samePage ? <NavigationSkeleton kind={pending.kind} /> : children}
        </main>

        <footer className="hidden border-t py-10 text-sm text-muted-foreground lg:block">
          <div className="mx-auto flex max-w-5xl items-end justify-between gap-8 px-6">
            <div className="space-y-1.5">
              <BrandMark className="text-xl text-foreground" />
              <p className="max-w-xs">A quiet place to write essays, follow writers and read what matters to you.</p>
            </div>
            <nav aria-label="Footer" className="flex items-center gap-5">
              <a data-no-prefetch href="/pwa/offline.html" className="hover:text-foreground">Offline reading</a>
              <button onClick={installApp} className="hover:text-foreground">Install Inkwell</button>
              <Link href={routes.posts.index.url()} className="hover:text-foreground">
                Latest
              </Link>
              <Link href={routes.users.index.url()} className="hover:text-foreground">
                People
              </Link>
              {user?.verified && (
                <Link href={routes.posts.create.url()} className="hover:text-foreground">
                  Write
                </Link>
              )}
              <span>
                &copy; <CopyrightYear />
              </span>
            </nav>
          </div>
        </footer>

        {/* Mobile tab bar */}
        {!compose && (
          <nav
            aria-label="Tabs"
            className="fixed inset-x-0 bottom-0 z-30 border-t bg-background/92 pb-[env(safe-area-inset-bottom)] backdrop-blur-md [view-transition-name:tab-bar] lg:hidden"
          >
            <div className="mx-auto flex max-w-md items-stretch justify-around">
              {tabs.map(({ href, label, icon: Icon }) => {
                const active = isActive(href)
                const write = href === '/posts/create'
                return (
                  <Link
                    key={href}
                    href={href}
                    aria-current={active ? 'page' : undefined}
                    className={cn(
                      'relative flex min-h-14 flex-1 flex-col items-center justify-center gap-1 text-[11px] text-muted-foreground transition-[color,transform] active:scale-95',
                      'before:absolute before:top-0 before:h-0.5 before:w-8 before:origin-center before:scale-x-0 before:rounded-full before:bg-foreground before:transition-transform before:duration-300',
                      active && 'font-medium text-foreground before:scale-x-100',
                      write && 'before:hidden',
                    )}
                  >
                    {write ? (
                      <span className="flex size-9 items-center justify-center rounded-full bg-foreground text-background">
                        <Icon className="size-4" aria-hidden />
                      </span>
                    ) : (
                      <Icon className="size-5" strokeWidth={active ? 2.25 : 1.75} aria-hidden />
                    )}
                    <span className={cn(write && 'sr-only')}>{label}</span>
                  </Link>
                )
              })}
            </div>
          </nav>
        )}

        <OfflineBanner />
        <Toaster theme={user?.theme ?? 'system'} position="bottom-right" mobileOffset={{ bottom: "calc(env(safe-area-inset-bottom) + 5rem)" }} closeButton />
      </div>
    </TooltipProvider>
  )
}
