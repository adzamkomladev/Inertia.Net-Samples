<script setup lang="ts">
import { onMounted, onUnmounted, shallowRef } from 'vue'
import { BellRing, Download } from '@lucide/vue'
import { Button } from '@/components/ui/button'
import { descriptions, installApp, watchDevice, type DeviceStatus } from '@/lib/pwa'

const props = defineProps<{ available: boolean }>()
const status = shallowRef<DeviceStatus>({ state: 'loading', busy: true })
let device: ReturnType<typeof watchDevice> | undefined
onMounted(() => {
  device = watchDevice(props.available, (next) => {
    status.value = next
  })
})
onUnmounted(() => device?.stop())
</script>

<template>
  <section aria-label="Device settings" :aria-busy="status.busy" class="flex flex-wrap items-center gap-x-4 gap-y-3 border-y py-5">
    <BellRing aria-hidden="true" class="size-5 text-primary" />
    <div class="min-w-0 flex-1 basis-52">
      <h2 class="font-semibold">Push notifications</h2>
      <p role="status" class="mt-1 text-sm text-muted-foreground">{{ descriptions[status.state] }}</p>
    </div>
    <div class="flex flex-wrap gap-2">
      <Button v-if="['disabled', 'rotate'].includes(status.state)" :disabled="status.busy" @click="device?.run('enable')">Turn on</Button>
      <template v-if="['enabled', 'muted'].includes(status.state)">
        <Button variant="outline" :disabled="status.busy" @click="device?.run(status.state === 'enabled' ? 'mute' : 'resume')">
          {{ status.state === 'enabled' ? 'Pause' : 'Resume' }}
        </Button>
        <Button v-if="status.state === 'enabled'" variant="ghost" :disabled="status.busy" @click="device?.run('test')">Test alert</Button>
        <Button variant="ghost" :disabled="status.busy" @click="device?.run('disable')">Turn off</Button>
      </template>
      <Button v-if="['error', 'denied'].includes(status.state)" variant="outline" :disabled="status.busy" @click="device?.run('retry')"
        >Try again</Button
      >
      <Button variant="ghost" @click="installApp"><Download aria-hidden="true" />Install TechLandier</Button>
    </div>
  </section>
</template>
