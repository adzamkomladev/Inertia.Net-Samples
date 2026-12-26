<script lang="ts">
  import { untrack } from 'svelte'
  import SidePanel from '@/components/SidePanel.svelte'
  import SearchField from '@/components/SearchField.svelte'
  import { useForm, usePage } from '@inertiajs/svelte'
  import Loader2 from '@lucide/svelte/icons/loader-circle'
  import ScrollText from '@lucide/svelte/icons/scroll-text'
  import Siren from '@lucide/svelte/icons/siren'
  import ShieldAlert from '@lucide/svelte/icons/shield-alert'
  import DataTable from '@/components/DataTable.svelte'
  import Pagination from '@/components/Pagination.svelte'
  import EmptyState from '@/components/EmptyState.svelte'
  import PageHeader from '@/components/PageHeader.svelte'
  import PageTitle from '@/components/PageTitle.svelte'
  import StatusBadge from '@/components/StatusBadge.svelte'
  import Select from '@/components/ui/select/Select.svelte'
  import Input from '@/components/ui/input/Input.svelte'
  import Label from '@/components/ui/label/Label.svelte'
  import Textarea from '@/components/ui/textarea/Textarea.svelte'
  import Button from '@/components/ui/button/Button.svelte'
  import ConfirmDialog from '@/components/ConfirmDialog.svelte'
  import { router } from '@inertiajs/svelte'
  import { fmtStamp } from '@/lib/time'
  import { useDebouncedSearch } from '@/lib/debounced-search.svelte'
  import type { LotOption } from '@/types'

  /** GET/POST /guard/incidents — lot incident log with report + resolve flows. */
  let {
    lots,
    filterLot,
    filterStatus,
    query = '',
    incidents,
    page = 1,
    hasMore = false,
    kinds,
  }: {
    lots: LotOption[]
    filterLot: string | null
    filterStatus: string | null
    query: string
    incidents: {
      id: string
      lotId: string
      kind: string
      plateNo: string | null
      description: string
      note: string | null
      status: string
      createdAt: string
      resolvedAt: string | null
      lotName: string | null
      reporterName: string | null
      /** IANA zone of the incident's lot; times read on its clock. */
      lotTimeZoneId: string
    }[]
    page: number
    hasMore: boolean
    kinds: string[]
  } = $props()

  // The backend renders guard/Incidents and admin/Incidents with the same props; the admin
  // variant is read-only (no create/resolve endpoints on /admin/*).
  const pageStore = usePage()
  const isAdmin = untrack(() => pageStore.component === 'admin/Incidents')

  const statusItems = [
    { value: '', label: 'Any status' },
    { value: 'open', label: 'Open' },
    { value: 'resolved', label: 'Resolved' },
  ]
  const kindItems = $derived(kinds.map((kind) => ({ value: kind, label: kind.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase()) })))

  const href = isAdmin ? '/admin/incidents' : '/guard/incidents'
  const applyFilter = (patch: Record<string, string>) =>
    router.get(href, { lot: filterLot ?? '', status: filterStatus ?? '', q, ...patch }, { preserveState: true, preserveScroll: true })

  const reportForm = useForm(
    untrack(() => ({
      lotId: filterLot ?? lots[0]?.id ?? '',
      kind: kinds[0] ?? 'other',
      plateNo: '',
      description: '',
    })),
  )
  let reportOpen = $state(false)
  let q = $state(untrack(() => query))
  $effect.pre(() => {
    q = query
  })
  useDebouncedSearch(
    () => q,
    href,
    () => ({ lot: filterLot ?? '', status: filterStatus ?? '' }),
  )
  const report = () =>
    reportForm.post('/guard/incidents', {
      onSuccess: () => {
        reportOpen = false
        reportForm.reset()
      },
    })

  // One resolve at a time; the row shows it is working until the board reloads.
  let resolving = $state<string | null>(null)
  const resolve = (id: string) =>
    !resolving &&
    router.post(
      `/guard/incidents/${id}/resolve`,
      {},
      {
        preserveScroll: true,
        onStart: () => {
          resolving = id
        },
        onFinish: () => {
          resolving = null
        },
      },
    )
</script>

<PageTitle title="Incidents" />

{#snippet statusCell(i: (typeof incidents)[number])}<StatusBadge status={i.status} size="xs" />{/snippet}
{#snippet kindCell(i: (typeof incidents)[number])}
  <span class="capitalize">{i.kind.replace(/_/g, ' ')}</span>
  <!-- Phones hide the plate and description columns, so the row carries them under the kind. -->
  <span class="text-muted-foreground mt-0.5 block text-sm font-normal md:hidden">
    {#if i.plateNo}
      <span class="font-mono font-bold tracking-wider">{i.plateNo}</span> ·
    {/if}{i.description.length > 90 ? `${i.description.slice(0, 90)}…` : i.description}
  </span>
{/snippet}
{#snippet whenCell(i: (typeof incidents)[number])}
  <span class="font-mono text-xs tabular-nums">{fmtStamp(i.createdAt, i.lotTimeZoneId)}</span>
{/snippet}
{#snippet actionCell(i: (typeof incidents)[number])}
  {#if i.status === 'open' && !isAdmin}
    {#if resolving === i.id}
      <span class="text-muted-foreground inline-flex min-h-11 items-center gap-1.5 px-3 text-sm" role="status">
        <Loader2 class="size-4 animate-spin" aria-hidden="true" />Resolving…
      </span>
    {:else}
      <ConfirmDialog
        title="Mark this incident resolved?"
        description="It moves to the resolved list with the time and your name. Report a new incident if it happens again."
        confirmLabel="Mark resolved"
        onConfirm={() => resolve(i.id)}
        disabled={resolving !== null}
        triggerClass="text-primary hover:bg-primary/10 inline-flex min-h-11 items-center rounded-lg px-3 text-sm font-semibold transition-colors disabled:opacity-50"
      >
        {#snippet trigger()}Resolve{/snippet}
      </ConfirmDialog>
    {/if}
  {:else}
    <span class="text-muted-foreground text-xs">{i.resolvedAt ? fmtStamp(i.resolvedAt, i.lotTimeZoneId) : ''}</span>
  {/if}
{/snippet}

<div class="flex flex-col gap-6">
  <PageHeader title="Incidents" description="Keep a clear record of what happens on your lots.">
    {#snippet actions()}
      {#if !isAdmin}<Button onclick={() => (reportOpen = true)}>Report incident</Button>{/if}
    {/snippet}
  </PageHeader>
  <SearchField bind:value={q} label="Search incidents" placeholder="Search description, lot, plate or kind…" />
  <div class="flex flex-col gap-3 sm:flex-row">
    <Select
      items={[{ value: '', label: 'All lots' }, ...lots.map((l) => ({ value: l.id, label: l.name }))]}
      value={filterLot ?? ''}
      onValueChange={(v) => applyFilter({ lot: v })}
      ariaLabel="Filter by lot"
      class="sm:w-48"
    />
    <Select
      items={statusItems}
      value={filterStatus ?? ''}
      onValueChange={(v) => applyFilter({ status: v })}
      ariaLabel="Filter by status"
      class="sm:w-40"
    />
  </div>

  {#if incidents.length}
    <div class="bg-card shadow-card overflow-hidden rounded-xl">
      <DataTable
        rows={incidents}
        rowKey={(i) => i.id}
        columns={[
          { key: 'kind', header: 'Kind', primary: true, snippet: kindCell },
          { key: 'lot', header: 'Lot', cell: (i) => i.lotName ?? '—' },
          { key: 'plate', header: 'Plate', desktopOnly: true, cell: (i) => i.plateNo ?? '—' },
          {
            key: 'description',
            header: 'Description',
            desktopOnly: true,
            cell: (i) => (i.description.length > 80 ? `${i.description.slice(0, 80)}…` : i.description),
          },
          { key: 'reporter', header: 'Reported by', desktopOnly: true, cell: (i) => i.reporterName ?? 'Guard' },
          { key: 'when', header: 'When', snippet: whenCell },
          { key: 'status', header: 'Status', align: 'right' as const, snippet: statusCell },
          { key: 'action', header: '', align: 'right' as const, snippet: actionCell },
        ]}
      />
    </div>
  {:else}
    <div class="bg-card shadow-card rounded-xl">
      <EmptyState
        icon={ShieldAlert}
        title="No incidents"
        description="Try another search or filter, or report a new incident."
        class="py-12"
      />
    </div>
  {/if}
  {#if page > 1 || hasMore}<Pagination {href} {page} {hasMore} params={{ lot: filterLot ?? '', status: filterStatus ?? '', q }} />{/if}

  <!-- Report incident (guard console only; the admin variant is read-only) -->
  {#if !isAdmin}
    <SidePanel
      bind:open={reportOpen}
      title="Report incident"
      description="Record the facts, location and people involved. Your report will be visible to administrators."
    >
      <h2 class="font-display flex items-center gap-2 text-base font-semibold">
        <Siren class="text-destructive size-4" aria-hidden="true" /> Report an incident
      </h2>
      <form
        novalidate
        class="mt-4 grid grid-cols-1 gap-4 sm:grid-cols-2"
        onsubmit={(event: SubmitEvent) => {
          event.preventDefault()
          report()
        }}
      >
        <div class="grid gap-2">
          <Label for="lot">Lot</Label>
          <Select
            id="lot"
            items={lots.map((l) => ({ value: l.id, label: l.name }))}
            bind:value={reportForm.lotId}
            ariaLabel="Lot"
            class="w-full"
          />
          {#if reportForm.errors.lotId}<p class="text-destructive text-sm" role="alert">{reportForm.errors.lotId}</p>{/if}
        </div>
        <div class="grid gap-2">
          <Label for="kind">Kind</Label>
          <Select id="kind" items={kindItems} bind:value={reportForm.kind} ariaLabel="Incident kind" class="w-full" />
          {#if reportForm.errors.kind}<p class="text-destructive text-sm" role="alert">{reportForm.errors.kind}</p>{/if}
        </div>
        <div class="grid gap-2">
          <Label for="plate">Plate (if involved)</Label>
          <Input id="plate" bind:value={reportForm.plateNo} maxlength="16" placeholder="Optional" />
        </div>
        <div class="grid gap-2 sm:col-span-2">
          <Label for="description">What happened</Label>
          <Textarea
            id="description"
            bind:value={reportForm.description}
            rows={3}
            maxlength="500"
            required
            placeholder="Facts, where in the lot, who was involved."
          />
          {#if reportForm.errors.description}<p class="text-destructive text-sm" role="alert">{reportForm.errors.description}</p>{/if}
        </div>
        <div>
          <Button type="submit" disabled={reportForm.processing}>
            {#if reportForm.processing}
              <Loader2 class="animate-spin" aria-hidden="true" />
            {:else}
              <ScrollText class="size-4" aria-hidden="true" />
            {/if}
            {reportForm.processing ? 'Reporting…' : 'File report'}
          </Button>
        </div>
      </form>
    </SidePanel>
  {/if}
</div>
