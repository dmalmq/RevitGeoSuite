<!-- Part of GeoreferenceRoute.svelte. -->
<script lang="ts">
  import type { GeoreferenceCurrentStateResponse } from '$lib/bridge/contracts.generated'
  import { formatCrsLabel, sharedMeters } from '$lib/georeference/coordinateFormat'
  import { t } from '$lib/i18n'
  import { Banner, Button } from '$lib/kit'
  import PointCard from './PointCard.svelte'

  interface Props {
    currentState: GeoreferenceCurrentStateResponse | null
    currentStateError: string | null
    currentStateLoading: boolean
    hasUndoSnapshot: boolean
    overrideExistingSetup: boolean
    revertGeoreference: (...args: any[]) => any
    reverting: boolean
    storedCrsName?: string
    treatAsExistingSetup: any
    undoSummary: string
  }

  let {
    currentState,
    currentStateError,
    currentStateLoading,
    hasUndoSnapshot,
    overrideExistingSetup = $bindable(),
    revertGeoreference,
    reverting,
    storedCrsName,
    treatAsExistingSetup,
    undoSummary
  }: Props = $props()

  const choices = $derived([
    {
      id: 'keep',
      override: false,
      label: $t('Georef.Wizard.Keep.Label', 'Keep this setup'),
      description: $t('Georef.Wizard.Keep.Description', 'Save Kanizu Revit metadata so import and export use it. Nothing in Revit moves.')
    },
    {
      id: 'new',
      override: true,
      label: $t('Georef.Wizard.New.Label', 'Set up new coordinates'),
      description: $t('Georef.Wizard.New.Description', 'Pick a CRS and place the project again. Replaces the current setup.')
    }
  ])

  const surveyMeters = $derived(sharedMeters(currentState?.surveyPoint))
  const pbpMeters = $derived(sharedMeters(currentState?.projectBasePoint))
  const crsDisplay = $derived(
    currentState?.storedCrsEpsgCode != null
      ? formatCrsLabel(currentState.storedCrsEpsgCode, $t, storedCrsName)
      : ''
  )
</script>

<div class="flex flex-col gap-3">
  {#if currentStateLoading}
    <p class="text-body text-muted-foreground">{$t('Georef.Wizard.ReadingState', 'Reading current Revit project state…')}</p>
  {:else if currentStateError}
    <Banner tone="danger" title={$t('Georef.Wizard.Error.ReadStateTitle', 'Could not read project state')}>{currentStateError}</Banner>
  {:else if currentState && !currentState.isSupportedDocument}
    <Banner tone="danger" title={$t('Georef.Wizard.Error.Unsupported', 'Unsupported document')}>
      {currentState.statusMessage || $t('Georef.Wizard.Unsupported.Fallback', 'This document is not supported by the georeference workflow.')}
    </Banner>
  {:else if currentState}
    <section class="rounded-card border border-border bg-card px-3 py-2">
      <div class="flex items-start gap-2">
        <span class="mt-[7px] h-2 w-2 shrink-0 rounded-full {treatAsExistingSetup ? 'bg-primary' : 'bg-muted-foreground'}" aria-hidden="true"></span>
        <div class="min-w-0">
          <p class="text-body font-medium text-foreground">
            {treatAsExistingSetup ? $t('Georef.Wizard.Existing.Status', 'Coordinates already set up') : $t('Georef.Wizard.NoExisting.Status', 'No coordinates yet')}
          </p>
          <p class="truncate text-caption text-muted-foreground" title={currentState.documentTitle}>{currentState.documentTitle || $t('Georef.Wizard.Untitled', 'Untitled')}</p>
        </div>
      </div>
    </section>

    {#if treatAsExistingSetup}
      <div class="flex flex-col gap-2">
        <PointCard
          kind="survey"
          label={$t('Georef.Wizard.SurveyPoint', 'Survey Point')}
          eastingMeters={surveyMeters?.easting}
          northingMeters={surveyMeters?.northing}
          lat={currentState.surveyPoint.estimatedLatitudeDegrees}
          lon={currentState.surveyPoint.estimatedLongitudeDegrees}
        />
        <PointCard
          kind="pbp"
          label={$t('Georef.Wizard.ProjectBasePoint', 'Project Base Point')}
          eastingMeters={pbpMeters?.easting}
          northingMeters={pbpMeters?.northing}
          lat={currentState.projectBasePoint.estimatedLatitudeDegrees}
          lon={currentState.projectBasePoint.estimatedLongitudeDegrees}
        />
        {#if crsDisplay}
          <PointCard label={$t('Georef.Wizard.Crs', 'CRS')} lines={[crsDisplay]} />
        {/if}
      </div>
    {/if}

    {#if currentState.isReadOnly}
      <Banner tone="warning" title={$t('Georef.Wizard.ReadOnly', 'Read-only · preview only')} />
    {/if}

    {#if treatAsExistingSetup}
      <div role="radiogroup" aria-labelledby="georef-existing-choice" class="flex flex-col gap-1">
        <span id="georef-existing-choice" class="text-small font-medium text-foreground">{$t('Georef.Wizard.Existing.Question', 'What do you want to do?')}</span>
        {#each choices as choice (choice.id)}
          {@const selected = overrideExistingSetup === choice.override}
          <button
            type="button"
            role="radio"
            aria-checked={selected}
            class="flex items-start gap-2 rounded-control border px-2.5 py-1.5 text-left transition-colors {selected ? 'border-primary/40 bg-accent' : 'border-input bg-card hover:bg-accent'}"
            onclick={() => (overrideExistingSetup = choice.override)}
          >
            <span class="mt-1 flex h-3 w-3 shrink-0 items-center justify-center rounded-full border {selected ? 'border-primary' : 'border-input'}">
              {#if selected}<span class="h-1.5 w-1.5 rounded-full bg-primary"></span>{/if}
            </span>
            <span class="min-w-0">
              <span class="block text-body font-medium {selected ? 'text-primary-text' : 'text-foreground'}">{choice.label}</span>
              <span class="block text-small text-muted-foreground">{choice.description}</span>
            </span>
          </button>
        {/each}
      </div>

      {#if hasUndoSnapshot}
        <div class="flex items-center justify-between gap-2 border-t border-border pt-2">
          <p class="min-w-0 text-small text-muted-foreground">{undoSummary || $t('Georef.Revert.Hint', 'You can revert to the georeference state before the last apply.')}</p>
          <Button size="sm" variant="ghost" icon="rotate-ccw" busy={reverting} onclick={revertGeoreference}>
            {reverting ? $t('Georef.Revert.Reverting', 'Reverting…') : $t('Georef.Revert.Button', 'Revert to previous')}
          </Button>
        </div>
      {/if}
    {:else}
      <p class="text-body text-muted-foreground">
        {$t('Georef.Wizard.NoExisting', 'No existing coordinate setup was detected on the Survey Point or Project Base Point. You can set up a new georeference.')}
      </p>
    {/if}
  {/if}
</div>
