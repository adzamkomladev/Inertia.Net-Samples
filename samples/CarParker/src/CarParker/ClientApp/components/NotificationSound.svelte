<script lang="ts">
  import { onMount } from 'svelte'
  import Volume2 from '@lucide/svelte/icons/volume-2'
  import VolumeX from '@lucide/svelte/icons/volume-x'
  import { soundEnabled, setSoundEnabled } from '@/lib/notification-sound'
  let enabled = $state(false)
  onMount(() => {
    enabled = soundEnabled()
  })
  async function toggle() {
    try {
      await setSoundEnabled(!enabled)
      enabled = soundEnabled()
    } catch {
      enabled = false
    }
  }
</script>

<button
  type="button"
  class="inline-flex size-11 shrink-0 items-center justify-center rounded-md hover:bg-muted lg:size-9"
  aria-pressed={enabled}
  aria-label={enabled ? 'Mute notification sounds' : 'Enable notification sounds'}
  title={enabled ? 'Mute notification sounds' : 'Enable notification sounds'}
  onclick={toggle}
>
  {#if enabled}<Volume2 class="size-4" />{:else}<VolumeX class="size-4" />{/if}
</button>
