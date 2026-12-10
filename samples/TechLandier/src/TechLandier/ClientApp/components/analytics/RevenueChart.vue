<script setup lang="ts">
import { computed } from 'vue'
import { CurveType } from '@unovis/ts'
import { VisArea, VisAxis, VisLine, VisXYContainer } from '@unovis/vue'
import { useMounted } from '@vueuse/core'
import {
  ChartContainer,
  ChartCrosshair,
  ChartTooltip,
  ChartTooltipContent,
  componentToString,
  type ChartConfig,
} from '@/components/ui/chart'
import { Skeleton } from '@/components/ui/skeleton'
import { moneyWhole } from '@/lib/money'
import type { RevenueSeriesPoint } from '@/types'

const props = withDefaults(defineProps<{ series: RevenueSeriesPoint[]; height?: string }>(), { height: 'h-72' })

const config = {
  revenue: { label: 'Revenue', color: 'var(--chart-1)' },
} satisfies ChartConfig

// Unovis needs the DOM: render the chart only after mount.
const mounted = useMounted()

const fmt = new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric' })
const label = (i: number | Date) => {
  i = Number(i)
  const p = props.series[Math.round(i)]
  return p ? fmt.format(new Date(p.date + 'T00:00:00')) : ''
}
const x = (_: RevenueSeriesPoint, i: number) => i
const tickFormat = (i: number) => (Number.isInteger(i) ? label(i) : '')
const defs =
  '<linearGradient id="fill-revenue" x1="0" y1="0" x2="0" y2="1"><stop offset="0%" stop-color="var(--chart-1)" stop-opacity="0.18"/><stop offset="100%" stop-color="var(--chart-1)" stop-opacity="0"/></linearGradient>'
const tooltip = componentToString(config, ChartTooltipContent, { labelFormatter: label })
const hasData = computed(() => props.series.length > 0)
const total = computed(() => props.series.reduce((sum, point) => sum + point.revenue, 0))
const best = computed(() =>
  props.series.reduce<RevenueSeriesPoint | null>((top, point) => (!top || point.revenue > top.revenue ? point : top), null),
)
const dayLabel = (date: string) => fmt.format(new Date(date + 'T00:00:00'))
const summary = computed(() => {
  if (!props.series.length || !best.value) return 'Revenue: no data in this range.'
  const first = props.series[0]!
  const last = props.series[props.series.length - 1]!
  return `Revenue from ${dayLabel(first.date)} to ${dayLabel(last.date)}: ${moneyWhole(total.value)} total; best day ${dayLabel(
    best.value.date,
  )} with ${moneyWhole(best.value.revenue)}.`
})
</script>

<!-- Revenue over time (admin dashboards). -->
<template>
  <ChartContainer v-if="mounted && hasData" :config="config" class="aspect-auto w-full" :class="height" role="img" :aria-label="summary">
    <VisXYContainer :data="series" :margin="{ left: 8, right: 8, top: 4 }" :y-domain="[0, undefined]" :svg-defs="defs">
      <VisArea :x="x" :y="(d: RevenueSeriesPoint) => d.revenue" color="url(#fill-revenue)" :opacity="1" :curve-type="CurveType.MonotoneX" />
      <VisLine
        :x="x"
        :y="(d: RevenueSeriesPoint) => d.revenue"
        color="var(--color-revenue)"
        :line-width="1.75"
        :curve-type="CurveType.MonotoneX"
      />
      <VisAxis
        type="x"
        :x="x"
        :tick-format="tickFormat"
        :num-ticks="Math.min(series.length, 7)"
        :grid-line="false"
        :tick-line="false"
        :domain-line="false"
      />
      <VisAxis type="y" :num-ticks="4" :tick-format="(v: number) => moneyWhole(v)" :domain-line="false" :tick-line="false" />
      <ChartTooltip />
      <ChartCrosshair :template="tooltip" :y="(d: RevenueSeriesPoint) => d.revenue" :color="['var(--color-revenue)']" />
    </VisXYContainer>
  </ChartContainer>
  <Skeleton v-else-if="!mounted" class="w-full rounded-xl" :class="height" />
  <p v-else class="text-muted-foreground text-sm">No revenue in this range.</p>
  <details v-if="mounted && hasData" class="mt-3 border-t pt-2">
    <summary class="text-muted-foreground hover:text-foreground min-h-11 cursor-pointer text-sm">View as table</summary>
    <div class="mt-2 max-h-64 overflow-auto">
      <table class="w-full text-sm">
        <caption class="sr-only">
          Revenue by day
        </caption>
        <thead class="text-muted-foreground text-left text-xs">
          <tr class="border-b">
            <th scope="col" class="py-2 pr-3 font-medium">Date</th>
            <th scope="col" class="py-2 text-right font-medium">Revenue</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="point in series" :key="point.date" class="border-b last:border-0">
            <td class="py-2 pr-3 tabular-nums">{{ dayLabel(point.date) }}</td>
            <td class="price py-2 text-right tabular-nums">{{ moneyWhole(point.revenue) }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </details>
</template>
