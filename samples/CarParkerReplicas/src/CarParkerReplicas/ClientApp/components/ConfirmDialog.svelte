<script lang="ts">
  import { AlertDialog } from 'bits-ui'
  import type { Snippet } from 'svelte'
  import { buttonVariants } from '@/components/ui/button/variants'
  import { cn } from '@/lib/utils'

  /** Confirmation dialog for destructive or irreversible actions. */
  let {
    trigger,
    title,
    description,
    confirmLabel = 'Confirm',
    cancelLabel = 'Cancel',
    destructive = false,
    onConfirm,
    triggerClass,
    disabled = false,
  }: {
    trigger: Snippet
    title: string
    description: string
    confirmLabel?: string
    cancelLabel?: string
    destructive?: boolean
    onConfirm: () => void
    triggerClass?: string
    /** Blocks opening while another request is in flight. */
    disabled?: boolean
  } = $props()
</script>

<AlertDialog.Root>
  <AlertDialog.Trigger>
    {#snippet child({ props })}
      <button {...props} type="button" class={triggerClass} {disabled}>{@render trigger()}</button>
    {/snippet}
  </AlertDialog.Trigger>
  <AlertDialog.Portal>
    <AlertDialog.Overlay
      class="data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:fade-in-0 fixed inset-0 z-50 bg-black/60 backdrop-blur-sm"
    />
    <AlertDialog.Content
      class="bg-popover data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:fade-in-0 data-[state=closed]:zoom-out-95 data-[state=open]:zoom-in-95 fixed top-[50%] left-[50%] z-50 grid w-full max-w-[calc(100%-2rem)] translate-x-[-50%] translate-y-[-50%] gap-4 rounded-2xl border p-6 shadow-pop duration-200 sm:max-w-md"
    >
      <div class="flex flex-col gap-2 text-center sm:text-left">
        <AlertDialog.Title class="font-display text-lg font-semibold">{title}</AlertDialog.Title>
        <AlertDialog.Description class="text-muted-foreground text-sm leading-6">{description}</AlertDialog.Description>
      </div>
      <div class="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
        <AlertDialog.Cancel class={cn(buttonVariants({ variant: 'outline' }), 'mt-2 sm:mt-0')}>{cancelLabel}</AlertDialog.Cancel>
        <AlertDialog.Action
          onclick={onConfirm}
          class={cn(buttonVariants({ variant: destructive ? 'destructive' : 'default' }), 'mt-2 sm:mt-0')}
        >
          {confirmLabel}
        </AlertDialog.Action>
      </div>
    </AlertDialog.Content>
  </AlertDialog.Portal>
</AlertDialog.Root>
