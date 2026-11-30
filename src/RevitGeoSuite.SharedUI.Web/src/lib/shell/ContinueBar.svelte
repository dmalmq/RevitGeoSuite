<script lang="ts">
  import type { Snippet } from 'svelte'
  import { Button, type IconName } from '$lib/kit'

  // Kanizu's 40 px next bar: Back/Cancel at the left; the context sentence and the committing
  // action(s) at the right.
  let {
    onback,
    backLabel = 'Back',
    backIcon = 'arrow-left',
    backDisabled = false,
    left,
    context,
    children
  }: {
    onback?: () => void
    backLabel?: string
    backIcon?: IconName | null
    backDisabled?: boolean
    left?: Snippet
    context?: string
    children?: Snippet
  } = $props()
</script>

<footer class="flex h-10 shrink-0 items-center gap-3 border-t border-border px-3" data-testid="continue-bar">
  <div class="flex shrink-0 items-center gap-1.5">
    {#if onback}
      <Button variant="ghost" icon={backIcon ?? undefined} disabled={backDisabled} onclick={onback}>{backLabel}</Button>
    {/if}
    {#if left}{@render left()}{/if}
  </div>
  <div class="ml-auto flex min-w-0 items-center gap-2">
    {#if context}<p class="truncate text-small text-muted-foreground" title={context}>{context}</p>{/if}
    {#if children}{@render children()}{/if}
  </div>
</footer>
