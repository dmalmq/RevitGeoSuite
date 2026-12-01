<!--
  Vertical circulation import: reads Kanizu's vertical_circulation.json handover file, previews
  native Revit stairs, Starter Kit escalators/moving walkways/elevators, and stairwell slab cutouts,
  then builds them in one Revit Undo group with an atomic link file for idempotent re-imports.
-->
<script lang="ts">
  import { request } from '$lib/bridge/rpc'
  import type {
    GisLevelOption,
    VerticalImportApplyResponse,
    VerticalImportInspectResponse,
    VerticalImportLevelMappingItem,
    VerticalImportLevelOverride,
    VerticalImportPlanRequest,
    VerticalImportPreviewResponse,
    VerticalImportTypeOption,
    VerticalImportWarningItem
  } from '$lib/bridge/contracts.generated'
  import { t } from '$lib/i18n'
  import { format } from '$lib/shell'
  import { Banner, Button, Checkbox, Chip, Field, Input, ProgressCard, Result, Select, SummaryStrip, Table, type Tone } from '$lib/kit'
  import type { VerticalImportPhase } from './types'

  let { phase = $bindable('options'), onhome }: { phase?: VerticalImportPhase; onhome: () => void } = $props()

  const UNMATCHED = ''

  let path = $state('')
  let stationName = $state('')
  let levels = $state<VerticalImportLevelMappingItem[]>([])
  let modelLevels = $state<GisLevelOption[]>([])
  let stairTypes = $state<VerticalImportTypeOption[]>([])
  let circulationFamilies = $state<VerticalImportTypeOption[]>([])
  let hasExistingLinkFile = $state(false)
  let inspectCounts = $state({ stairs: 0, escalators: 0, movingWalkways: 0, elevators: 0, voids: 0 })
  let inspectWarnings = $state<VerticalImportWarningItem[]>([])

  // User selections
  let levelSelectionByKanizuId = $state<Record<string, string>>({})
  let stairTypeId = $state('')
  let includeStairs = $state(true)
  let includeEscalators = $state(true)
  let includeMovingWalkways = $state(true)
  let includeElevators = $state(true)
  let includeVoidCutouts = $state(true)
  let updateExistingOnChange = $state(true)

  let inspecting = $state(false)
  let previewing = $state(false)
  let preview = $state<VerticalImportPreviewResponse | null>(null)
  let previewKey = $state('')
  let result = $state<VerticalImportApplyResponse | null>(null)
  let error = $state<string | null>(null)

  const modelLevelOptions = $derived([
    { value: UNMATCHED, label: $t('VerticalImport.UnmatchedLevel', 'Unmatched (skip)') },
    ...modelLevels.map((level) => ({
      value: String(level.id),
      label: `${level.name} (${(level.elevationFeet * 0.3048).toFixed(2)} m)`
    }))
  ])

  const stairTypeOptions = $derived([
    { value: '', label: $t('VerticalImport.DefaultStairType', 'Default cast-in-place stair') },
    ...stairTypes.map((st) => ({
      value: String(st.id),
      label: st.isStarterKit ? `${st.name} ★` : st.name
    }))
  ])

  const levelOverrides = $derived.by<VerticalImportLevelOverride[]>(() => {
    const overrides: VerticalImportLevelOverride[] = []
    for (const lvl of levels) {
      const selected = levelSelectionByKanizuId[lvl.kanizuLevelId]
      const autoMatched = lvl.matchedLevelId != null ? String(lvl.matchedLevelId) : UNMATCHED
      if (selected && selected !== autoMatched) {
        const numericId = Number(selected)
        if (Number.isFinite(numericId) && numericId > 0) {
          overrides.push({ kanizuLevelId: lvl.kanizuLevelId, revitLevelId: numericId })
        }
      }
    }
    return overrides
  })

  const payload = $derived<VerticalImportPlanRequest>({
    path,
    levelOverrides,
    stairTypeId: stairTypeId ? Number(stairTypeId) : undefined,
    escalatorFamilyName: '',
    movingWalkwayFamilyName: '',
    elevatorFamilyName: '',
    includeStairs,
    includeEscalators,
    includeMovingWalkways,
    includeElevators,
    includeVoidCutouts,
    updateExistingOnChange
  })

  const currentKey = $derived(JSON.stringify(payload))
  const previewCurrent = $derived(preview !== null && previewKey === currentKey)
  const hasFile = $derived(!!path && (levels.length > 0 || inspectCounts.stairs + inspectCounts.escalators + inspectCounts.movingWalkways + inspectCounts.elevators > 0))
  const canPreview = $derived(hasFile && !inspecting && !previewing)
  const actionableCount = $derived(preview ? preview.createCount + preview.updateCount : 0)

  function fileName(value: string): string {
    return value.split(/[\\/]/).pop() || value
  }

  function kindLabel(kind: string): string {
    return (
      {
        stairs: $t('VerticalImport.Kind.Stairs', 'Stair'),
        escalator: $t('VerticalImport.Kind.Escalator', 'Escalator'),
        movingwalkway: $t('VerticalImport.Kind.MovingWalkway', 'Walkway'),
        elevator: $t('VerticalImport.Kind.Elevator', 'Elevator'),
        void: $t('VerticalImport.Kind.Void', 'Void cutout')
      }[kind] ?? kind
    )
  }

  function shapeLabel(shape: string): string {
    return (
      {
        straight: $t('VerticalImport.Shape.Straight', 'Straight'),
        l_shaped: $t('VerticalImport.Shape.LShaped', 'L-shaped'),
        u_turn: $t('VerticalImport.Shape.UTurn', 'U-turn'),
        irregular: $t('VerticalImport.Shape.Irregular', 'Irregular'),
        shaft: $t('VerticalImport.Shape.Shaft', 'Shaft')
      }[shape] ?? shape
    )
  }

  function modeLabel(mode: string): string {
    return (
      {
        NativeStraightRuns: $t('VerticalImport.Mode.NativeStraightRuns', 'Native stairs'),
        FallbackSketchedRun: $t('VerticalImport.Mode.FallbackSketchedRun', 'Sketched stair'),
        FallbackSteppedDirectShape: $t('VerticalImport.Mode.FallbackSteppedDirectShape', 'Stepped DirectShape'),
        FamilyInstance: $t('VerticalImport.Mode.FamilyInstance', 'Starter Kit family'),
        FallbackDirectShape: $t('VerticalImport.Mode.FallbackDirectShape', 'DirectShape fallback'),
        Opening: $t('VerticalImport.Mode.Opening', 'Slab opening'),
        Skipped: $t('VerticalImport.Mode.Skipped', 'Skipped')
      }[mode] ?? mode
    )
  }

  function modeTone(mode: string): Tone {
    if (mode === 'NativeStraightRuns' || mode === 'FamilyInstance' || mode === 'Opening') return 'success'
    if (mode === 'FallbackSketchedRun' || mode === 'FallbackSteppedDirectShape' || mode === 'FallbackDirectShape') return 'warning'
    return 'neutral'
  }

  function actionLabel(action: string): string {
    return (
      {
        Create: $t('VerticalImport.Action.Create', 'Create'),
        Update: $t('VerticalImport.Action.Update', 'Update'),
        SkipExisting: $t('VerticalImport.Action.SkipExisting', 'Skip (unchanged)'),
        SkipUnmatchedLevel: $t('VerticalImport.Action.SkipUnmatchedLevel', 'Skip (unmatched level)'),
        SkipInvalid: $t('VerticalImport.Action.SkipInvalid', 'Skip (invalid)'),
        SkipDisabled: $t('VerticalImport.Action.SkipDisabled', 'Disabled')
      }[action] ?? action
    )
  }

  function actionTone(action: string): Tone {
    if (action === 'Create') return 'success'
    if (action === 'Update') return 'info'
    if (action === 'SkipUnmatchedLevel' || action === 'SkipInvalid') return 'warning'
    return 'neutral'
  }

  function voidReasonLabel(reason: string): string {
    return (
      {
        flight_upper: $t('VerticalImport.VoidReason.FlightUpper', 'Upper flight opening'),
        top_down_stub: $t('VerticalImport.VoidReason.TopDownStub', 'Top-down stub opening'),
        elevator_shaft: $t('VerticalImport.VoidReason.ElevatorShaft', 'Elevator shaft opening')
      }[reason] ?? reason
    )
  }

  function warningText(warning: VerticalImportWarningItem): string {
    const localized = warning.localizationKey ? $t(warning.localizationKey, warning.message || warning.localizationKey) : warning.message
    return warning.itemId ? `${warning.itemId}: ${localized}` : localized
  }

  function setLevelSelection(kanizuLevelId: string, value: string) {
    levelSelectionByKanizuId = { ...levelSelectionByKanizuId, [kanizuLevelId]: value }
  }

  async function browse() {
    try {
      const response = await request('dialog.openFile', {
        initialPath: path,
        title: $t('VerticalImport.Title', 'Vertical circulation from Kanizu'),
        filter: 'json',
        multiSelect: false
      })
      if (response?.error) return void (error = response.error)
      const picked = response?.paths?.[0] ?? response?.path
      if (picked) await inspect(picked)
    } catch (err: any) {
      error = err.message || 'Failed to open file dialog'
    }
  }

  async function inspect(picked: string, options?: { preserveSelection?: boolean }) {
    if (!picked.toLowerCase().endsWith('.json')) {
      error = $t('VerticalImport.Error.NotJson', 'Choose a Kanizu vertical_circulation.json (.json) file.')
      return
    }

    const preserveSelection = options?.preserveSelection === true
    const prevSelections = { ...levelSelectionByKanizuId }
    const prevStairTypeId = stairTypeId

    inspecting = true
    error = null
    preview = null
    previewKey = ''
    try {
      const response: VerticalImportInspectResponse = await request('verticalImport.inspect', { path: picked })
      path = picked
      stationName = response.stationName || ''
      levels = response.levels
      modelLevels = response.modelLevels
      stairTypes = response.stairTypes
      circulationFamilies = response.circulationFamilies
      hasExistingLinkFile = response.hasExistingLinkFile
      inspectCounts = {
        stairs: response.stairCount,
        escalators: response.escalatorCount,
        movingWalkways: response.movingWalkwayCount,
        elevators: response.elevatorCount,
        voids: response.voidCount
      }
      inspectWarnings = response.warnings

      const validLevelIds = new Set(modelLevels.map((l) => String(l.id)))
      const nextSelections: Record<string, string> = {}
      for (const lvl of levels) {
        const prev = preserveSelection ? prevSelections[lvl.kanizuLevelId] : undefined
        if (prev && validLevelIds.has(prev)) {
          nextSelections[lvl.kanizuLevelId] = prev
        } else {
          nextSelections[lvl.kanizuLevelId] = lvl.matchedLevelId != null ? String(lvl.matchedLevelId) : UNMATCHED
        }
      }
      levelSelectionByKanizuId = nextSelections

      const defaultStair = response.defaultStairTypeId != null ? String(response.defaultStairTypeId) : ''
      if (preserveSelection && prevStairTypeId && stairTypes.some((st) => String(st.id) === prevStairTypeId)) {
        stairTypeId = prevStairTypeId
      } else {
        stairTypeId = defaultStair
      }
    } catch (err: any) {
      error = err.message || $t('VerticalImport.Error.Read', 'Could not read the vertical circulation file.')
    } finally {
      inspecting = false
    }
  }

  async function runPreview() {
    if (!canPreview) return
    previewing = true
    error = null
    const key = currentKey
    try {
      preview = await request('verticalImport.preview', payload)
      previewKey = key
    } catch (err: any) {
      preview = null
      error = err.message || $t('VerticalImport.Error.Preview', 'Could not plan vertical circulation.')
    } finally {
      previewing = false
    }
  }

  async function apply() {
    if (!previewCurrent || actionableCount === 0) return
    error = null
    result = null
    phase = 'running'
    try {
      result = await request('verticalImport.apply', payload)
      phase = 'done'
    } catch (err: any) {
      error = err.message || $t('VerticalImport.Error.Apply', 'Could not import vertical circulation.')
      phase = 'failed'
    }
  }

  export function refreshAfterPrepare() {
    if (path && !inspecting && !previewing && phase === 'options') {
      void inspect(path, { preserveSelection: true })
    }
  }

  function startOver() {
    path = ''
    stationName = ''
    levels = []
    modelLevels = []
    stairTypes = []
    circulationFamilies = []
    hasExistingLinkFile = false
    inspectWarnings = []
    levelSelectionByKanizuId = {}
    stairTypeId = ''
    preview = null
    previewKey = ''
    result = null
    error = null
    phase = 'options'
    onhome()
  }
</script>

{#if phase === 'running'}
  <ProgressCard
    title={$t('VerticalImport.Applying', 'Building vertical circulation…')}
    message={$t('VerticalImport.ApplyingHint', 'Revit is creating stairs, circulation families, and stairwell cutouts in one Undo group.')}
  />
{:else if phase === 'done' && result}
  <Result
    tone={result.failed > 0 ? 'warning' : 'success'}
    title={format($t('VerticalImport.Done', '{0} element(s) imported'), result.created + result.updated)}
  >
    <SummaryStrip
      items={[
        { label: $t('VerticalImport.Summary.Created', 'Created'), value: result.created, tone: 'success' },
        { label: $t('VerticalImport.Summary.Updated', 'Updated'), value: result.updated, tone: result.updated > 0 ? 'info' : 'neutral' },
        { label: $t('VerticalImport.Summary.Skipped', 'Skipped'), value: result.skipped },
        { label: $t('VerticalImport.Summary.Failed', 'Failed'), value: result.failed, tone: result.failed > 0 ? 'warning' : 'neutral' }
      ]}
    />
    <div class="mt-2 flex flex-wrap gap-1.5">
      <Chip tone={result.stairsCreated > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Include.Stairs', 'Stairs')}: {result.stairsCreated}</Chip>
      <Chip tone={result.escalatorsCreated > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Include.Escalators', 'Escalators')}: {result.escalatorsCreated}</Chip>
      <Chip tone={result.movingWalkwaysCreated > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Include.MovingWalkways', 'Moving walkways')}: {result.movingWalkwaysCreated}</Chip>
      <Chip tone={result.elevatorsCreated > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Include.Elevators', 'Elevators')}: {result.elevatorsCreated}</Chip>
      <Chip tone={result.voidsCreated > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Summary.Voids', 'Slab cutouts')}: {result.voidsCreated}</Chip>
    </div>
    {#if result.linkFilePath}
      <div class="mt-2 text-small text-muted-foreground">{$t('VerticalImport.LinkFile', 'Link file')}</div>
      <div class="break-all font-mono text-small text-foreground">{result.linkFilePath}</div>
    {/if}
    {#if result.warnings.length > 0}
      <p class="mt-2 text-warning-text">{format($t('Import.Warnings', '{0} warning(s)'), result.warnings.length)}</p>
      <ul class="ml-4 max-h-28 list-disc overflow-y-auto text-small">
        {#each result.warnings.slice(0, 12) as warning, index (index)}
          <li title={warning.message}>{warningText(warning)}</li>
        {/each}
      </ul>
    {/if}
    <p class="mt-2 text-small text-muted-foreground">{$t('VerticalImport.UndoHint', 'One Undo in Revit reverts all stairs, families, and openings created or updated here.')}</p>
    {#snippet actions()}
      <Button variant="primary" onclick={startOver}>{$t('Common.Done', 'Done')}</Button>
    {/snippet}
  </Result>
{:else if phase === 'failed'}
  <Result tone="danger" title={$t('VerticalImport.Failed', 'Could not import vertical circulation')}>
    {error}
    {#snippet actions()}
      <Button icon="arrow-left" onclick={() => ((phase = 'options'), (error = null))}>{$t('Common.Back', 'Back')}</Button>
    {/snippet}
  </Result>
{:else}
  <div class="flex flex-col gap-3">
    {#if error}<Banner tone="danger" onclose={() => (error = null)}>{error}</Banner>{/if}

    <Field
      label={$t('VerticalImport.File', 'Vertical circulation JSON')}
      id="vertical-import-path"
      hint={$t('VerticalImport.FileHint', "Choose Kanizu's vertical_circulation.json handover file to build native stairs, circulation families, and slab openings.")}
    >
      <div class="flex gap-1.5">
        <Input
          id="vertical-import-path"
          class="min-w-0 flex-1"
          mono
          value={path ? fileName(path) : ''}
          title={path}
          readonly
          placeholder={$t('VerticalImport.FilePlaceholder', 'Select a vertical_circulation.json file…')}
        />
        <Button icon="folder-open" onclick={browse} disabled={inspecting}>{$t('Common.Browse', 'Browse')}</Button>
      </div>
    </Field>

    {#if inspecting}
      <p class="text-small text-muted-foreground">{$t('VerticalImport.Reading', 'Reading vertical circulation file…')}</p>
    {/if}

    {#if hasFile}
      {#if hasExistingLinkFile}
        <Banner tone="info">{$t('VerticalImport.ExistingLinkHint', 'Previous import link file found — unchanged items will be skipped automatically.')}</Banner>
      {/if}

      {#if inspectWarnings.length > 0 && !preview}
        <Banner tone="warning">
          <ul class="ml-4 list-disc text-small">
            {#each inspectWarnings.slice(0, 8) as warning, index (index)}
              <li title={warning.message}>{warningText(warning)}</li>
            {/each}
          </ul>
        </Banner>
      {/if}

      <div class="flex flex-wrap items-center gap-1.5 text-small text-muted-foreground">
        {#if stationName}<span class="font-medium text-foreground">{stationName}</span><span>·</span>{/if}
        <Chip>{$t('VerticalImport.Include.Stairs', 'Stairs')}: {inspectCounts.stairs}</Chip>
        <Chip>{$t('VerticalImport.Include.Escalators', 'Escalators')}: {inspectCounts.escalators}</Chip>
        <Chip>{$t('VerticalImport.Include.MovingWalkways', 'Moving walkways')}: {inspectCounts.movingWalkways}</Chip>
        <Chip>{$t('VerticalImport.Include.Elevators', 'Elevators')}: {inspectCounts.elevators}</Chip>
        <Chip>{$t('VerticalImport.Summary.Voids', 'Slab cutouts')}: {inspectCounts.voids}</Chip>
      </div>

      {#if circulationFamilies.length > 0}
        <div class="flex flex-wrap items-center gap-1 text-caption text-muted-foreground">
          {#each circulationFamilies as fam (fam.familyName)}
            <Chip tone={fam.isStarterKit ? 'success' : 'neutral'}>{fam.familyName}</Chip>
          {/each}
        </div>
      {/if}

      <Field label={$t('VerticalImport.StairType', 'Stair type')} id="vertical-import-stair-type">
        <Select id="vertical-import-stair-type" bind:value={stairTypeId} options={stairTypeOptions} />
      </Field>

      {#if levels.length > 0}
        <div class="flex flex-col gap-1.5">
          <div class="text-small font-medium text-foreground">{$t('VerticalImport.LevelMapping', 'Level mapping')}</div>
          <p class="text-caption text-muted-foreground">{$t('VerticalImport.LevelMappingHint', 'Verify how Kanizu levels match your Revit levels, or pick an override.')}</p>
          <Table maxHeight="24vh">
            <thead>
              <tr>
                <th>{$t('VerticalImport.KanizuLevel', 'Kanizu level')}</th>
                <th>{$t('VerticalImport.RevitLevel', 'Revit level')}</th>
              </tr>
            </thead>
            <tbody>
              {#each levels as lvl (lvl.kanizuLevelId)}
                <tr>
                  <td class="align-middle">
                    <div class="flex items-center gap-1.5">
                      <span class="font-medium text-foreground">{lvl.kanizuLevelName}</span>
                      <span class="font-mono text-caption text-muted-foreground">{lvl.kanizuElevationMeters.toFixed(2)} m</span>
                    </div>
                  </td>
                  <td>
                    <Select
                      id={`vertical-level-${lvl.kanizuLevelId}`}
                      value={levelSelectionByKanizuId[lvl.kanizuLevelId] ?? UNMATCHED}
                      options={modelLevelOptions}
                      onchange={(event) => setLevelSelection(lvl.kanizuLevelId, event.currentTarget.value)}
                    />
                  </td>
                </tr>
              {/each}
            </tbody>
          </Table>
        </div>
      {/if}

      <div class="flex flex-col gap-1.5 rounded-control border border-border bg-card px-3 py-2">
        <div class="text-small font-medium text-foreground">{$t('VerticalImport.IncludeSection', 'Elements to import')}</div>
        <div class="grid grid-cols-2 gap-1.5">
          <Checkbox bind:checked={includeStairs} label={`${$t('VerticalImport.Include.Stairs', 'Stairs')} (${inspectCounts.stairs})`} />
          <Checkbox bind:checked={includeEscalators} label={`${$t('VerticalImport.Include.Escalators', 'Escalators')} (${inspectCounts.escalators})`} />
          <Checkbox bind:checked={includeMovingWalkways} label={`${$t('VerticalImport.Include.MovingWalkways', 'Moving walkways')} (${inspectCounts.movingWalkways})`} />
          <Checkbox bind:checked={includeElevators} label={`${$t('VerticalImport.Include.Elevators', 'Elevators')} (${inspectCounts.elevators})`} />
          <Checkbox bind:checked={includeVoidCutouts} label={`${$t('VerticalImport.Include.Voids', 'Stairwell slab cutouts')} (${inspectCounts.voids})`} />
        </div>
        <div class="mt-1 border-t border-border pt-2">
          <Checkbox
            bind:checked={updateExistingOnChange}
            label={$t('VerticalImport.UpdateExisting', 'Update existing linked elements when geometry changed')}
            hint={$t('VerticalImport.UpdateExistingHint', 'Replaces only elements previously created by this import link file.')}
          />
        </div>
      </div>

      <Button icon="eye" onclick={runPreview} disabled={!canPreview} class="w-full">
        {previewing ? $t('VerticalImport.Previewing', 'Planning vertical circulation…') : $t('VerticalImport.Preview', 'Preview')}
      </Button>
    {/if}

    {#if preview}
      <div class="flex flex-col gap-2 {previewCurrent ? '' : 'opacity-55'}">
        {#if !previewCurrent}
          <Banner tone="warning">{$t('VerticalImport.Stale', 'Settings changed. Preview again before importing.')}</Banner>
        {/if}

        <SummaryStrip
          items={[
            { label: $t('VerticalImport.Summary.Create', 'Create'), value: preview.createCount, tone: 'success' },
            { label: $t('VerticalImport.Summary.Update', 'Update'), value: preview.updateCount, tone: preview.updateCount > 0 ? 'info' : 'neutral' },
            { label: $t('VerticalImport.Summary.Skip', 'Skip'), value: preview.skipCount, tone: preview.skipCount > 0 ? 'warning' : 'neutral' }
          ]}
        />

        <div class="flex flex-wrap gap-1.5">
          <Chip tone={preview.nativeStairCount > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Summary.StairsNative', 'Native stairs')}: {preview.nativeStairCount}</Chip>
          <Chip tone={preview.fallbackStairCount > 0 ? 'warning' : 'neutral'}>{$t('VerticalImport.Summary.StairsFallback', 'Fallback stairs')}: {preview.fallbackStairCount}</Chip>
          <Chip tone={preview.escalatorCount > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Summary.Escalators', 'Escalators')}: {preview.escalatorCount}</Chip>
          <Chip tone={preview.movingWalkwayCount > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Summary.MovingWalkways', 'Moving walkways')}: {preview.movingWalkwayCount}</Chip>
          <Chip tone={preview.elevatorCount > 0 ? 'success' : 'neutral'}>{$t('VerticalImport.Summary.Elevators', 'Elevators')}: {preview.elevatorCount}</Chip>
          <Chip tone={preview.voidCount > 0 ? 'info' : 'neutral'}>{$t('VerticalImport.Summary.Voids', 'Slab cutouts')}: {preview.voidCount}</Chip>
        </div>

        {#if preview.items.length > 0}
          <Table maxHeight="32vh">
            <thead>
              <tr>
                <th>{$t('VerticalImport.Table.Item', 'Item')}</th>
                <th>{$t('VerticalImport.Table.Levels', 'Levels')}</th>
                <th>{$t('VerticalImport.Table.Mode', 'Build mode')}</th>
                <th>{$t('VerticalImport.Table.Action', 'Action')}</th>
              </tr>
            </thead>
            <tbody>
              {#each preview.items as item (item.id)}
                <tr>
                  <td class="max-w-0">
                    <div class="truncate font-medium text-foreground" title={`${item.name || item.id} (${item.id})`}>
                      {item.name || item.id}
                    </div>
                    <div class="truncate text-caption text-muted-foreground">
                      {kindLabel(item.kind)} · {shapeLabel(item.shape)} · {item.widthMeters.toFixed(2)}×{item.lengthMeters.toFixed(2)} m
                    </div>
                  </td>
                  <td class="whitespace-nowrap font-mono text-caption text-muted-foreground">
                    {item.baseLevelName || '—'}{item.topLevelName && item.topLevelName !== item.baseLevelName ? ` → ${item.topLevelName}` : ''}
                  </td>
                  <td>
                    <Chip tone={modeTone(item.buildMode)}>{modeLabel(item.buildMode)}</Chip>
                  </td>
                  <td>
                    <Chip tone={actionTone(item.action)}>{actionLabel(item.action)}</Chip>
                  </td>
                </tr>
              {/each}
            </tbody>
          </Table>
        {/if}

        {#if preview.voids.length > 0}
          <details class="rounded-control border border-border bg-card px-3 py-2 text-small">
            <summary class="cursor-pointer font-medium text-foreground">
              {format($t('VerticalImport.VoidsHeading', '{0} stairwell / shaft slab cutout(s)'), preview.voids.length)}
            </summary>
            <ul class="mt-1.5 flex max-h-36 flex-col gap-1 overflow-y-auto">
              {#each preview.voids as v (v.id)}
                <li class="flex items-center justify-between gap-2 text-caption">
                  <span class="truncate font-mono text-foreground" title={v.id}>{v.levelName || '—'} · {voidReasonLabel(v.reason)}</span>
                  <span class="flex shrink-0 items-center gap-1.5">
                    <span class="font-mono text-muted-foreground">{v.areaSquareMeters.toFixed(1)} m²</span>
                    <Chip tone={actionTone(v.action)}>{actionLabel(v.action)}</Chip>
                  </span>
                </li>
              {/each}
            </ul>
          </details>
        {/if}

        {#if preview.warnings.length > 0}
          <ul class="ml-4 max-h-28 list-disc overflow-y-auto text-small text-warning-text">
            {#each preview.warnings.slice(0, 12) as warning, index (index)}
              <li title={warning.message}>{warningText(warning)}</li>
            {/each}
          </ul>
        {/if}

        <Button
          variant="primary"
          size="lg"
          class="w-full"
          icon="route"
          onclick={apply}
          disabled={!previewCurrent || actionableCount === 0}
        >
          {format($t('VerticalImport.Apply', 'Import {0} item(s)'), actionableCount)}
        </Button>
      </div>
    {/if}
  </div>
{/if}
