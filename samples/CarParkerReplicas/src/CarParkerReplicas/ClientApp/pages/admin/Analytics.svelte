<script lang="ts">
  import { Deferred, router } from '@inertiajs/svelte'
  import type { Snippet } from 'svelte'
  import RefundMix from '@/components/charts/RefundMix.svelte'
  import SeriesChart from '@/components/charts/SeriesChart.svelte'
  import TopLots from '@/components/charts/TopLots.svelte'
  import PageHeader from '@/components/PageHeader.svelte'
  import PageTitle from '@/components/PageTitle.svelte'
  import StatCard from '@/components/StatCard.svelte'
  import Select from '@/components/ui/select/Select.svelte'
  import Skeleton from '@/components/ui/skeleton/Skeleton.svelte'
  import { moneyCompact } from '@/lib/money'
  import type { AnalyticsSeriesPoint, KpiSet, LotOption, RefundMixRow, TopLotRow } from '@/types'

  /**
   * GET /admin/analytics?days=7|30|90&lot=: revenue, occupancy and sessions over the window.
   * Cached KPIs arrive with the page. Uncached KPIs and the charts each have their own
   * deferred group and skeleton.
   */
  let {
    days,
    lotFilter,
    lots,
    kpis,
    series,
    topLots,
    refundMix,
  }: {
    days: number
    lotFilter: string // Guid.Empty = all lots
    lots: LotOption[]
    kpis?: KpiSet | null
    series?: AnalyticsSeriesPoint[] | null
    topLots?: TopLotRow[] | null
    refundMix?: RefundMixRow[] | null
  } = $props()

  const allLots = $derived(!lotFilter || /^0+(-0+)*$/.test(lotFilter))
  const setRange = (value: number) =>
    router.get('/admin/analytics', { days: value, lot: allLots ? undefined : lotFilter }, { preserveScroll: true })
  const setLot = (value: string) =>
    router.get('/admin/analytics', { days, lot: value === '' ? undefined : value }, { preserveScroll: true })

  // Daily rows are counted midnight to midnight on each lot's own clock (new lots default to Accra, GMT).
  const dayNote = $derived(allLots ? "Days run on each lot's clock." : "Days run on the lot's clock.")

  const rangeItems = [
    { value: '7', label: 'Last 7 days' },
    { value: '30', label: 'Last 30 days' },
    { value: '90', label: 'Last 90 days' },
  ]
</script>

<PageTitle title="Analytics" />

{#snippet panel(title: string, subtitle: string, body: Snippet)}
  <section class="bg-card shadow-card rounded-xl p-4 sm:p-5">
    <h2 class="text-lg font-bold">{title}</h2>
    <p class="text-muted-foreground text-sm">{subtitle}</p>
    <div class="mt-4">{@render body()}</div>
  </section>
{/snippet}

<div class="flex flex-col gap-6">
  <PageHeader title="Analytics">
    {#snippet actions()}
      <div class="flex flex-wrap items-center gap-2">
        <Select
          items={[{ value: '', label: 'All lots' }, ...lots.map((l) => ({ value: l.id, label: l.name }))]}
          value={allLots ? '' : lotFilter}
          onValueChange={setLot}
          ariaLabel="Lot"
          class="w-full sm:w-48"
        />
        <Select
          items={rangeItems}
          value={String(days)}
          onValueChange={(v: string) => setRange(Number(v))}
          ariaLabel="Date range"
          class="w-full sm:w-40"
        />
      </div>
    {/snippet}
  </PageHeader>

  {#snippet loading(height: string)}
    <div class="relative">
      <Skeleton class={height} />
      <p class="text-muted-foreground absolute inset-0 grid place-items-center text-sm">Loading figures…</p>
    </div>
  {/snippet}

  {#snippet failed(height: string)}
    <div
      class={`bg-muted text-muted-foreground flex items-center justify-center rounded-lg px-4 text-center text-sm ${height}`}
      role="alert"
    >
      This block could not load. Reload the page to try again.
    </div>
  {/snippet}

  <Deferred data="kpis">
    {#snippet fallback()}
      <div class="grid grid-cols-2 gap-3 xl:grid-cols-4">
        {#each Array(4) as _, i (i)}<Skeleton class="h-[7.25rem] rounded-xl" />{/each}
      </div>
      <p class="text-muted-foreground mt-2 text-sm" role="status" aria-live="polite">Loading figures…</p>
    {/snippet}
    {#snippet rescue()}{@render failed('h-[7.25rem]')}{/snippet}
    {#if kpis}
      <div class="grid grid-cols-2 gap-3 xl:grid-cols-4">
        <StatCard label="Revenue" value={moneyCompact(kpis.revenueCents)} hint="paid bookings" />
        <StatCard label="Average occupancy" value={`${kpis.occupancyAvgPct}%`} hint="across all bays" />
        <StatCard label="Sessions" value={kpis.sessions} hint={`${kpis.reservations} bookings`} />
        <StatCard label="No-shows" value={`${kpis.noShowPct}%`} hint={`${moneyCompact(kpis.refundsPaidCents)} refunded`} />
      </div>
    {:else}
      {@render failed('h-[7.25rem]')}
    {/if}
  </Deferred>

  {#snippet revenue()}
    <Deferred data="series">
      {#snippet fallback()}{@render loading('h-56')}{/snippet}
      {#snippet rescue()}{@render failed('h-56')}{/snippet}
      {#if series}<SeriesChart {series} label="Revenue" value={(d) => d.revenueCents} format={moneyCompact} color="var(--chart-1)" />{/if}
    </Deferred>
  {/snippet}
  {#snippet occupancy()}
    <Deferred data="series">
      {#snippet fallback()}{@render loading('h-56')}{/snippet}
      {#snippet rescue()}{@render failed('h-56')}{/snippet}
      {#if series}
        <SeriesChart
          {series}
          label="Occupancy"
          kind="line"
          max={100}
          value={(d) => d.occupancyPct}
          format={(n) => `${Math.round(n)}%`}
          color="var(--chart-3)"
        />
      {/if}
    </Deferred>
  {/snippet}
  {#snippet sessions()}
    <Deferred data="series">
      {#snippet fallback()}{@render loading('h-44')}{/snippet}
      {#snippet rescue()}{@render failed('h-44')}{/snippet}
      {#if series}
        <SeriesChart
          {series}
          label="Sessions"
          value={(d) => d.sessions}
          format={(n) => String(Math.round(n))}
          color="var(--chart-4)"
          height={176}
        />
      {/if}
    </Deferred>
  {/snippet}
  {#snippet top()}
    <Deferred data="topLots">
      {#snippet fallback()}{@render loading('h-44')}{/snippet}
      {#snippet rescue()}{@render failed('h-44')}{/snippet}
      {#if topLots}<TopLots lots={topLots} />{/if}
    </Deferred>
  {/snippet}
  {#snippet refunds()}
    <Deferred data="refundMix">
      {#snippet fallback()}{@render loading('h-32')}{/snippet}
      {#snippet rescue()}{@render failed('h-32')}{/snippet}
      {#if refundMix}<RefundMix rows={refundMix} />{/if}
    </Deferred>
  {/snippet}
  {@render panel('Revenue per day', `Paid bookings, in dollars. ${dayNote}`, revenue)}
  {@render panel('Occupancy per day', 'Share of bays in use, 0 to 100%.', occupancy)}
  <div class="grid grid-cols-1 gap-6 lg:grid-cols-2">
    {@render panel('Sessions per day', 'Cars checked in at the gate.', sessions)}
    {@render panel('Top lots by revenue', 'Over the selected range.', top)}
  </div>
  {@render panel('Refund decisions', 'How requested refunds were resolved.', refunds)}
</div>
