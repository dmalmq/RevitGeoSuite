<!--
  Review GDB edits: the values someone changed in the station's GDB for fields this model owns, as
  Kanizu recorded them in its drift file. Accepting a change writes the GDB's value into the Revit
  parameter, so the next export agrees. Conflicts (Revit changed the field too) start unticked.
-->
<script lang="ts">
  import { onDestroy, onMount, type Snippet } from 'svelte'
  import { request } from '$lib/bridge/rpc'
  import type { GisDriftInspectResponse, GisStandardApplyResponse } from '$lib/bridge/contracts.generated'
  import { t } from '$lib/i18n'
  import { Banner, Button, Card, Checkbox, Chip, Dialog, Table } from '$lib/kit'
  import { ContinueBar, format } from '$lib/shell'
  import { canKeepRevit, driftSource, initiallyUnticked, modelMismatch, needsConfirm as confirmFirst, shapesInitiallyUnticked, initialShapeTypes } from '$lib/gisStandard/driftReview'
  import AppliedBanner from './AppliedBanner.svelte'
  import ProblemList from './ProblemList.svelte'
  import ShapeEditList from './ShapeEditList.svelte'

  let { onfooter }: { onfooter?: (snippet: Snippet | null) => void } = $props()

  let drift = $state<GisDriftInspectResponse | null>(null)
  let working = $state<'read' | 'apply' | 'keep' | 'shapes' | null>(null)
  let error = $state<string | null>(null)
  let unticked = $state<Set<number>>(new Set())
  let shapesUnticked = $state<Set<string>>(new Set())
  let applied = $state<{ log: string[]; skipped: string[]; kind: 'apply' | 'keep' | 'shapes' } | null>(null)
  let confirmOpen = $state(false)
  let confirmShapes = $state(false)
  let confirmKeep = $state(false)

  const ticked = $derived((drift?.changes ?? []).filter((_, index) => !unticked.has(index)))
  const tickedConflicts = $derived(ticked.filter((change) => change.conflict).length)
  const tickedUncontested = $derived(ticked.length - tickedConflicts)
  const appliedCount = $derived(applied ? applied.log.filter((line) => !line.startsWith(' ')).length : 0)
  const tickedShapes = $derived((drift?.shapes ?? []).filter((shape) => !shapesUnticked.has(shape.uniqueId)))
  // A hand-drawn unit's floor type: the one its GDB category names, until the user picks another.
  let shapeTypes = $state<Record<string, string>>({})
  const untypedShapes = $derived(tickedShapes.filter((shape) => shape.kind === 'create' && !shapeTypes[shape.uniqueId]).length)
  const mismatch = $derived(drift ? modelMismatch(drift) : null)
  const otherModel = $derived(mismatch !== null)
  const needsConfirm = $derived(!!drift && confirmFirst(drift))
  const keepAllowed = $derived(!!drift && canKeepRevit(drift))
  const source = $derived(drift ? driftSource(drift) : null)

  onMount(() => void inspect({ path: '', pick: false }))

  async function inspect(payload: { path: string; pick: boolean }) {
    working = 'read'
    error = null
    confirmKeep = false
    try {
      const response = await request('gisDrift.inspect', payload)
      if (response.cancelled) return
      drift = response
      unticked = initiallyUnticked(response)
      shapesUnticked = shapesInitiallyUnticked(response)
      shapeTypes = initialShapeTypes(response.shapes, response.shapeFloorTypes)
    } catch (err: any) {
      error = err.message || $t('GisStandard.Error.Read', 'Could not read the model.')
    } finally {
      working = null
    }
  }

  function start() {
    confirmKeep = false
    confirmShapes = false
    if (needsConfirm) confirmOpen = true
    else void apply()
  }

  function startShapes() {
    confirmKeep = false
    confirmShapes = true
    if (needsConfirm) confirmOpen = true
    else void applyShapes()
  }

  function startKeep() {
    if (!drift || !keepAllowed || ticked.length === 0) return
    confirmKeep = true
  }

  async function applyShapes() {
    if (!drift) return
    confirmOpen = false
    working = 'shapes'
    error = null
    const path = drift.path
    try {
      const types = tickedShapes
        .filter((shape) => shape.kind === 'create')
        .map((shape) => ({ uniqueId: shape.uniqueId, typeName: shapeTypes[shape.uniqueId] ?? '' }))
      applied = { ...(await request('gisDrift.applyShapes', { path, uniqueIds: tickedShapes.map((shape) => shape.uniqueId), types })), kind: 'shapes' }
    } catch (err: any) {
      error = err.message || $t('GisStandard.Error.Apply', 'Revit did not apply the change. The model is unchanged.')
    } finally {
      working = null
    }
    await inspect({ path, pick: false })
  }

  async function apply() {
    if (!drift) return
    confirmOpen = false
    working = 'apply'
    error = null
    const path = drift.path
    try {
      const response: GisStandardApplyResponse = await request('gisDrift.apply', { path, changes: ticked })
      applied = { ...response, kind: 'apply' }
    } catch (err: any) {
      error = err.message || $t('GisStandard.Error.Apply', 'Revit did not apply the change. The model is unchanged.')
    } finally {
      working = null
    }
    await inspect({ path, pick: false })
  }

  async function keep() {
    if (!drift || !keepAllowed) return
    confirmKeep = false
    working = 'keep'
    error = null
    const path = drift.path
    let succeeded = false
    try {
      const response: GisStandardApplyResponse = await request('gisDrift.keep', { path, changes: ticked })
      applied = { ...response, kind: 'keep' }
      succeeded = true
    } catch (err: any) {
      error = err.message || $t('GisStandard.Drift.KeepError', 'Could not record the answer in the station keep file.')
    } finally {
      working = null
    }
    if (succeeded) {
      await inspect({ path, pick: false })
    }
  }

  function toggle(index: number, checked: boolean) {
    confirmKeep = false
    const next = new Set(unticked)
    if (checked) next.delete(index)
    else next.add(index)
    unticked = next
  }

  const applyLabel = $derived(
    mismatch === 'no-model-id'
      ? format($t('GisStandard.Drift.ApplyUnmatched', 'Accept {0} unmatched value change(s)'), ticked.length)
      : mismatch === 'other-model'
        ? format($t('GisStandard.Drift.ApplyOther', 'Accept {0} value change(s) from another model'), ticked.length)
        : format($t('GisStandard.Drift.Apply', 'Accept {0} value change(s)'), ticked.length)
  )
  const empty = (value: string) => (value.length ? value : $t('GisStandard.Empty', '(empty)'))
  const none = $derived($t('GisStandard.Drift.NoModel', '(none)'))
  const hasActions = $derived(!!drift && (drift.changes.length > 0 || drift.shapes.length > 0))
  const footerSummary = $derived.by(() => {
    if (!drift) return ''
    const hasChanges = drift.changes.length > 0
    const hasShapes = drift.shapes.length > 0
    const counts =
      hasChanges && hasShapes
        ? format($t('GisStandard.Drift.Summary.Both', '{0} value change(s) · {1} shape edit(s)'), ticked.length, tickedShapes.length)
        : hasChanges
          ? format($t('GisStandard.Drift.Summary.Values', '{0} value change(s) selected'), ticked.length)
          : hasShapes
            ? format($t('GisStandard.Drift.Summary.Shapes', '{0} shape edit(s) selected'), tickedShapes.length)
            : ''
    if (!counts) return ''
    return source?.station ? `${source.station} · ${counts}` : counts
  })

  $effect(() => {
    onfooter?.(hasActions ? footerBar : null)
  })
  onDestroy(() => onfooter?.(null))
</script>

{#snippet footerBar()}
  {#if hasActions && drift}
    <ContinueBar context={footerSummary}>
      {#if drift.shapes.length > 0}
        <Button
          variant="primary"
          icon="square-pen"
          onclick={startShapes}
          disabled={working !== null || tickedShapes.length === 0 || untypedShapes > 0}
          busy={working === 'shapes'}
          title={untypedShapes > 0 ? $t('GisStandard.Shapes.NeedsType', 'Pick a floor type for each ticked hand-drawn unit first.') : undefined}
        >
          {format($t('GisStandard.Shapes.Apply', 'Apply {0} shape edit(s)'), tickedShapes.length)}
        </Button>
      {/if}
      {#if drift.changes.length > 0}
        <Button
          icon="pin"
          onclick={startKeep}
          disabled={working !== null || ticked.length === 0 || !keepAllowed || confirmKeep}
          busy={working === 'keep'}
          title={!keepAllowed ? $t('GisStandard.Drift.KeepStationOnly', "Keep Revit's value is only available for this model's own station drift file.") : undefined}
        >
          {format($t('GisStandard.Drift.Keep', "Keep Revit's ({0})"), ticked.length)}
        </Button>
        <Button variant="primary" icon="check" onclick={start} disabled={working !== null || ticked.length === 0} busy={working === 'apply'}>
          {applyLabel}
        </Button>
      {/if}
    </ContinueBar>
  {/if}
{/snippet}

<div class="flex flex-col gap-3">
  {#if error}<Banner tone="danger" onclose={() => (error = null)}>{error}</Banner>{/if}
  {#if applied}
    <AppliedBanner
      title={applied.kind === 'shapes'
        ? format($t('GisStandard.Shapes.Done', '{0} shape edit(s) applied, each one undo step. Export again so Kanizu sees them.'), appliedCount)
        : applied.kind === 'keep'
          ? appliedCount === 0
            ? $t('GisStandard.Drift.KeepNoneTitle', 'No Revit values were kept.')
            : format($t('GisStandard.Drift.Kept', '{0} Revit value(s) kept. Kanizu will take them into the GDB at its next apply.'), appliedCount)
          : format($t('GisStandard.Drift.Done', '{0} GDB value(s) accepted. Export again so Kanizu sees them.'), appliedCount)}
      log={applied.log}
      skipped={applied.skipped}
      undoHint={applied.kind === 'shapes'
        ? $t('GisStandard.Shapes.UndoHint', 'Each edit is its own undo step in Revit.')
        : applied.kind === 'keep'
          ? appliedCount === 0
            ? $t('GisStandard.Drift.KeepNoneHint', 'No keep file was written. Nothing changed in Revit or the station folder.')
            : $t('GisStandard.Drift.KeepHint', 'Nothing changed in Revit. The answer is saved beside the station drift file.')
          : undefined}
      skippedTitle={applied.kind === 'shapes'
        ? format($t('GisStandard.Shapes.Skipped', '{0} ticked shape edit(s) were not applied:'), applied.skipped.length)
        : applied.kind === 'keep'
          ? format($t('GisStandard.Drift.KeepSkipped', '{0} ticked change(s) were not kept:'), applied.skipped.length)
          : format($t('GisStandard.Drift.Skipped', '{0} ticked change(s) were not written:'), applied.skipped.length)}
      onclose={() => (applied = null)}
    />
  {/if}

  <Card
    title={$t('GisStandard.Drift.Title', 'Review GDB edits')}
    description={$t('GisStandard.Drift.Description', "Values someone changed in the station's GDB for fields this model owns. Accepting one writes the GDB's value into the Revit parameter, so the next export keeps it.")}
  >
    {#if !drift}
      <p class="text-small text-muted-foreground">{working === 'read' ? $t('GisStandard.Reading', 'Reading the model…') : ''}</p>
    {:else if drift.source === 'none'}
      <p class="text-small text-muted-foreground" data-testid="drift-none">
        {drift.expectedPath
          ? format($t('GisStandard.Drift.NoFile', 'Kanizu has not recorded GDB edits for this model yet ({0}).'), drift.expectedPath)
          : $t('GisStandard.Drift.NoStation', 'This model has no station folder yet. Export it to a station once, or pick a drift file.')}
      </p>
    {:else}
      <p class="text-small text-muted-foreground" title={drift.path} data-testid="drift-source">
        {source?.applied
          ? format($t('GisStandard.Drift.FromStation', 'GDB edits from {0}, checked against the export of {1}.'), source.station, source.applied.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }))
          : format($t('GisStandard.Drift.FromStationOnly', 'GDB edits from {0}.'), source?.station ?? '')}
      </p>
      {#if needsConfirm}
        <Banner
          tone="warning"
          title={mismatch === 'no-model-id'
            ? $t('GisStandard.Drift.NoModelId', 'This model has no id yet, so the drift file cannot be matched to it')
            : mismatch === 'other-model'
              ? $t('GisStandard.Drift.OtherModel', 'This drift file is for another model')
              : $t('GisStandard.Drift.Picked', 'This drift file was picked by hand')}
        >
          {format($t('GisStandard.Drift.Models', 'File: {0} · Open model: {1} ({2})'), drift.fileModel || none, drift.modelKey || none, drift.documentTitle)}
          {#if mismatch === 'no-model-id'}
            <p class="mt-1">{$t('GisStandard.Drift.NoModelIdHint', 'A model gets its id the first time it is exported to a station. Until then nothing tells which model a drift file belongs to.')}</p>
          {/if}
          {#if otherModel}
            <p class="mt-1">{$t('GisStandard.Drift.OtherModelHint', 'Rows match elements by their Revit unique id, which a copied model shares with its source. Every row starts unticked: tick only values you know belong to this model.')}</p>
          {/if}
        </Banner>
      {/if}
      {#if drift.changes.length === 0 && drift.shapes.length === 0}
        <p class="mt-2 text-small text-muted-foreground">{$t('GisStandard.Drift.Nothing', 'The model already has every GDB edit it can take.')}</p>
      {:else if drift.changes.length > 0}
        <Table class="mt-2" maxHeight="45vh">
          <thead>
            <tr>
              <th class="w-8"></th>
              <th>{$t('GisStandard.Drift.Feature', 'Feature')}</th>
              <th>{$t('GisStandard.Parameter', 'Parameter')}</th>
              <th>{$t('GisStandard.Drift.Revit', 'In Revit now')}</th>
              <th>{$t('GisStandard.Drift.Gdb', 'In the GDB (will be written)')}</th>
            </tr>
          </thead>
          <tbody>
            {#each drift.changes as change, index (index)}
              <tr>
                <td><Checkbox checked={!unticked.has(index)} onchange={(event) => toggle(index, event.currentTarget.checked)} aria-label={change.label} /></td>
                <td class="max-w-0"><div class="truncate" title={change.label}>{change.feature} <span class="text-muted-foreground">{change.layer} {change.field}</span></div></td>
                <td>
                  <span class="font-mono">{change.parameter}</span>
                  {#if change.binding === 'type'}
                    <Chip tone="info" title={$t('GisStandard.Drift.TypeHint', 'A type parameter: every element of the type changes.')}>{$t('GisStandard.Drift.Type', 'type')}</Chip>
                  {/if}
                  {#if change.conflict}
                    <Chip tone="warning" title={$t('GisStandard.Drift.ConflictHint', 'Revit changed this field too since the last apply. It starts unticked.')}>{$t('GisStandard.Drift.Conflict', 'conflict')}</Chip>
                  {/if}
                </td>
                <td class="max-w-0"><div class="truncate text-muted-foreground" title={change.oldValue}>{empty(change.oldValue)}</div></td>
                <td class="max-w-0"><div class="truncate" title={change.newValue}>{empty(change.newValue)}</div></td>
              </tr>
            {/each}
          </tbody>
        </Table>
      {/if}
      {#if drift.shapes.length > 0}
        <!-- A new read starts a new list, so a preview from the old one is cleared and no button says "Hide". -->
        {#key drift}
          <ShapeEditList
            shapes={drift.shapes}
            path={drift.path}
            floorTypes={drift.shapeFloorTypes}
            bind:unticked={shapesUnticked}
            bind:types={shapeTypes}
            disabled={working !== null}
            onerror={(message) => (error = message)}
          />
        {/key}
      {/if}
      <ProblemList problems={drift.problems} />
      {#if confirmKeep && keepAllowed && ticked.length > 0}
        <div class="mt-3" data-testid="drift-keep-confirm">
          <Banner
            tone="warning"
            title={format($t('GisStandard.Drift.KeepConfirmTitle', "Keep Revit's value for {0} ticked row(s)?"), ticked.length)}
          >
            <p>{format($t('GisStandard.Drift.KeepConfirmBody', "{0} uncontested GDB edit(s) and {1} conflict(s) will be recorded in the station keep file. Kanizu will overwrite those GDB values with Revit's values at its next apply."), tickedUncontested, tickedConflicts)}</p>
            <div class="mt-2 flex gap-2">
              <Button onclick={() => (confirmKeep = false)} disabled={working !== null}>{$t('Common.Cancel', 'Cancel')}</Button>
              <Button variant="primary" icon="pin" onclick={keep} disabled={working !== null} busy={working === 'keep'}>
                {$t('GisStandard.Drift.KeepConfirmAction', 'Confirm keep')}
              </Button>
            </div>
          </Banner>
        </div>
      {/if}
    {/if}
    {#snippet actions()}
      <Button icon="refresh-cw" onclick={() => inspect({ path: drift?.source === 'picked' ? drift.path : '', pick: false })} disabled={working !== null} busy={working === 'read'}>
        {$t('GisStandard.Refresh', 'Check again')}
      </Button>
      <Button icon="folder-open" onclick={() => inspect({ path: '', pick: true })} disabled={working !== null}>{$t('GisStandard.Drift.Pick', 'Pick a drift file…')}</Button>
    {/snippet}
  </Card>
  {#if !onfooter}
    {@render footerBar()}
  {/if}
</div>

<Dialog
  bind:open={confirmOpen}
  size="sm"
  title={$t('GisStandard.Drift.ConfirmTitle', 'Accept GDB edits from this file?')}
  closeLabel={$t('Common.Close', 'Close')}
>
  {#if drift}
    <dl class="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-small" data-testid="drift-confirm">
      <dt class="text-muted-foreground">{$t('GisStandard.Drift.FileModel', 'Drift file for')}</dt>
      <dd class="font-mono">{drift.fileModel || none}</dd>
      <dt class="text-muted-foreground">{$t('GisStandard.Drift.OpenModel', 'Open model')}</dt>
      <dd><span class="font-mono">{drift.modelKey || none}</span> ({drift.documentTitle})</dd>
    </dl>
  {/if}
  {#snippet footer()}
    <Button onclick={() => (confirmOpen = false)}>{$t('Common.Cancel', 'Cancel')}</Button>
    {#if confirmShapes}
      <Button variant="primary" icon="square-pen" onclick={applyShapes}>{format($t('GisStandard.Shapes.Apply', 'Apply {0} shape edit(s)'), tickedShapes.length)}</Button>
    {:else}
      <Button variant="primary" icon="check" onclick={apply}>{applyLabel}</Button>
    {/if}
  {/snippet}
</Dialog>
