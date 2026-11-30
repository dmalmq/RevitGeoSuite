<!--
  The shape edits of a drift file: floors whose outline someone changed in the GDB. Each one is drawn
  first (the floor now in grey, the GDB's outline in orange) and can be shown over the floor's plan
  in Revit before anything changes. Applying redraws each ticked floor's sketch, adds a split's new floors,
  deletes a merge's other floors and draws a floor for a hand-drawn unit, each edit as its own undo step.
  A hand-drawn unit's floor type starts as the one its GDB category names, or is picked here.
-->
<script lang="ts">
  import { onDestroy, untrack } from 'svelte'
  import type { GisShapeEditItem } from '$lib/bridge/contracts.generated'
  import { request } from '$lib/bridge/rpc'
  import { t } from '$lib/i18n'
  import { Button, Checkbox, Select } from '$lib/kit'
  import { format } from '$lib/shell'
  import { outlineDrawing, shapeNeedsFloorType, sortShapeEdits } from '$lib/gisStandard/driftReview'

  let {
    shapes,
    path,
    unticked = $bindable(),
    types = $bindable(),
    floorTypes = [],
    disabled = false,
    onerror
  }: {
    shapes: GisShapeEditItem[]
    path: string
    unticked: Set<string>
    /** The floor type of each hand-drawn unit, by its key; empty until picked. */
    types: Record<string, string>
    floorTypes?: string[]
    disabled?: boolean
    onerror: (message: string) => void
  } = $props()

  let shown = $state<string | null>(null)
  let showing = $state<string | null>(null)
  let listEl = $state<HTMLUListElement | null>(null)

  // Lock the sorted order per `shapes` load (DriftPanel keys this component on `{#key drift}`),
  // so picking a floor type or toggling a checkbox does not jump the card mid-edit or blur `<select>`.
  const orderedShapes = $derived(sortShapeEdits(shapes, untrack(() => unticked), untrack(() => types)))
  const untypedShapes = $derived(orderedShapes.filter((shape) => shapeNeedsFloorType(shape, unticked, types)))
  const firstUntyped = $derived(untypedShapes[0] ?? null)

  function scrollToShape(uniqueId: string) {
    const card = Array.from(listEl?.querySelectorAll<HTMLLIElement>('[data-shape-id]') ?? []).find(
      (el) => el.dataset.shapeId === uniqueId
    )
    if (!card) return
    card.scrollIntoView?.({ behavior: 'smooth', block: 'center' })
    card.querySelector<HTMLSelectElement>('select')?.focus()
  }

  // The preview belongs to this list: leaving the page takes it out of the Revit view.
  onDestroy(() => {
    if (shown) void request('gisDrift.clearShape', {}).catch(() => undefined)
  })

  function toggle(uniqueId: string, checked: boolean) {
    const next = new Set(unticked)
    if (checked) next.delete(uniqueId)
    else next.add(uniqueId)
    unticked = next
  }

  async function show(shape: GisShapeEditItem) {
    showing = shape.uniqueId
    try {
      if (shown === shape.uniqueId) {
        await request('gisDrift.clearShape', {})
        shown = null
      } else {
        const response = await request('gisDrift.showShape', { path, uniqueId: shape.uniqueId })
        if (!response.view) onerror($t('GisStandard.Shapes.NoPlan', 'No plan view shows this floor’s level, so the outlines cannot be drawn in Revit.'))
        shown = response.view ? shape.uniqueId : null
      }
    } catch (err: any) {
      onerror(err.message || $t('GisStandard.Shapes.ShowFailed', 'Revit could not draw the outlines.'))
    } finally {
      showing = null
    }
  }
</script>

<div class="mt-3 flex flex-col gap-2" data-testid="shape-edits">
  <div class="flex flex-wrap items-baseline justify-between gap-2">
    <div class="flex flex-wrap items-baseline gap-2">
      <h3 class="text-body font-medium">{format($t('GisStandard.Shapes.Title', 'Shape edits ({0})'), shapes.length)}</h3>
      {#if firstUntyped}
        <button
          type="button"
          class="cursor-pointer text-left text-small font-medium text-warning-text underline underline-offset-2 hover:opacity-80"
          data-testid="shapes-needs-type-link"
          onclick={() => scrollToShape(firstUntyped.uniqueId)}
        >
          {untypedShapes.length === 1
            ? $t('GisStandard.Shapes.NeedsTypeOne', '1 hand-drawn unit needs a floor type')
            : format($t('GisStandard.Shapes.NeedsTypeMany', '{0} hand-drawn units need a floor type'), untypedShapes.length)}
        </button>
      {/if}
    </div>
    <p class="text-small text-muted-foreground">
      <span class="mr-1 inline-block h-0.5 w-4 bg-muted-foreground align-middle"></span>{$t('GisStandard.Shapes.Now', 'floor now')}
      <span class="mr-1 ml-3 inline-block h-0.5 w-4 bg-warning align-middle"></span>{$t('GisStandard.Shapes.Gdb', 'GDB outline')}
    </p>
  </div>
  <ul bind:this={listEl} class="grid grid-cols-[repeat(auto-fill,minmax(14rem,1fr))] gap-2">
    {#each orderedShapes as shape (shape.uniqueId)}
      {@const drawing = outlineDrawing(shape.before, shape.after)}
      <li class="flex flex-col gap-2 rounded-md border border-border p-2" data-testid="shape-edit" data-shape-id={shape.uniqueId}>
        <label class="flex items-start gap-2">
          <Checkbox checked={!unticked.has(shape.uniqueId)} {disabled} onchange={(event) => toggle(shape.uniqueId, event.currentTarget.checked)} aria-label={shape.label} />
          <span class="min-w-0">
            <span class="block truncate" title={shape.label}>{shape.feature}</span>
            <span class="block text-small text-muted-foreground">
              {shape.kind === 'split'
                ? format($t('GisStandard.Shapes.Split', 'Split floor {0} into {1} floors'), shape.elementId, shape.floors)
                : shape.kind === 'merge'
                  ? format($t('GisStandard.Shapes.Merge', 'Merge {1} floors into floor {0}'), shape.elementId, shape.floors)
                  : shape.kind === 'create'
                    ? $t('GisStandard.Shapes.Create', 'New floor drawn in the GDB')
                    : format($t('GisStandard.Shapes.Reshape', 'Reshape floor {0}'), shape.elementId)}
            </span>
          </span>
        </label>
        <svg viewBox={drawing.viewBox} class="aspect-square w-full rounded bg-muted/40" role="img" aria-label={shape.label}>
          <path d={drawing.before} fill="none" fill-rule="evenodd" class="stroke-muted-foreground" stroke-width="1.5" />
          <path d={drawing.after} fill="none" fill-rule="evenodd" class="stroke-warning" stroke-width="2" stroke-dasharray="5 3" />
        </svg>
        {#if shape.kind === 'create'}
          <Select
            aria-label={$t('GisStandard.Shapes.Type', 'Floor type')}
            value={types[shape.uniqueId] ?? ''}
            invalid={!types[shape.uniqueId]}
            {disabled}
            onchange={(event) => (types = { ...types, [shape.uniqueId]: event.currentTarget.value })}
            options={[
              { value: '', label: $t('GisStandard.Shapes.PickType', 'Pick a floor type…'), disabled: true },
              ...floorTypes.map((name) => ({ value: name, label: name }))
            ]}
          />
        {/if}
        <Button size="sm" icon={shown === shape.uniqueId ? 'eye-off' : 'eye'} busy={showing === shape.uniqueId} disabled={disabled || showing !== null} onclick={() => show(shape)}>
          {shown === shape.uniqueId ? $t('GisStandard.Shapes.Hide', 'Hide in Revit') : $t('GisStandard.Shapes.Show', 'Show in Revit')}
        </Button>
      </li>
    {/each}
  </ul>
</div>
