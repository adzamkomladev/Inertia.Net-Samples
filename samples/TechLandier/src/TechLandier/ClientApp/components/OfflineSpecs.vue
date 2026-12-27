<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { Check, Download, Loader2, Share2 } from '@lucide/vue'
import { savePublic, savedPublic, share } from '@inertia-dotnet/client/pwa'
import { toast } from 'vue-sonner'
import { Button } from '@/components/ui/button'
import { ensureOffline } from '@/lib/pwa'

const props = defineProps<{ id: string; title: string }>()
const path = 'pwa/products/' + props.id
const saved = ref(false)
const busy = ref(false)
onMounted(async () => {
  try {
    saved.value = (await savedPublic('/')).some((item) => item.url === new URL(path, location.origin).href)
  } catch {
    /* Save reports unavailable storage if requested. */
  }
})
async function save() {
  busy.value = true
  try {
    await ensureOffline()
    await savePublic('/', path)
    saved.value = true
    toast.success('Product specs saved on this device')
  } catch {
    toast.error('Could not save specs. Check your connection and available browser storage.')
  } finally {
    busy.value = false
  }
}
async function send() {
  const result = await share.send({ title: props.title, url: location.origin + location.pathname })
  if (result === 'copied') toast.success('Product link copied')
  if (result === 'manual') toast('Copy the link from the address bar.')
}
</script>

<template>
  <div class="mt-3 flex flex-wrap items-center gap-x-3 gap-y-2 text-sm">
    <Button variant="outline" :disabled="busy" @click="save">
      <Loader2 v-if="busy" class="animate-spin" /><Check v-else-if="saved" class="text-primary" /><Download v-else />
      {{ busy ? 'Saving…' : saved ? 'Update copy' : 'Save specs' }}
    </Button>
    <a
      data-no-prefetch
      href="/pwa/offline.html"
      class="inline-flex min-h-11 items-center text-muted-foreground hover:text-foreground hover:underline"
      >Saved specs</a
    >
    <Button variant="ghost" class="ml-auto" @click="send"><Share2 /> Share</Button>
  </div>
</template>
