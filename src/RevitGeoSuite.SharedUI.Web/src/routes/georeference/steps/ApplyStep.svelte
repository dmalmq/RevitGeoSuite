<!-- Part of GeoreferenceRoute.svelte. -->
<script lang="ts">
  import type { GeoreferenceBasePointResponse, GeoreferenceCurrentStateResponse } from '$lib/bridge/contracts.generated'
  import { sharedMeters } from '$lib/georeference/coordinateFormat'
  import { t } from '$lib/i18n'
  import { Button, Result } from '$lib/kit'
  import PointCard from './PointCard.svelte'

  interface Props {
    applyResult: { success: boolean; message: string } | null
    basePoint: GeoreferenceBasePointResponse | null
    basePointSource: 'grid' | 'manual' | null
    currentState: GeoreferenceCurrentStateResponse | null
    fmt: (...args: any[]) => any
    isConfirmExistingSetupMode: boolean
    reset: (...args: any[]) => any
    selectedCrsDisplay: string
    selectedMeshCodes: string[]
    surveyOrigin: { lat: number; lon: number } | null
  }

  let {
    applyResult,
    basePoint,
    basePointSource,
    currentState,
    fmt,
    isConfirmExistingSetupMode,
    reset,
    selectedCrsDisplay,
    selectedMeshCodes,
    surveyOrigin
  }: Props = $props()

  const currentSurveyMeters = $derived(sharedMeters(currentState?.surveyPoint))
  const currentPbpMeters = $derived(sharedMeters(currentState?.projectBasePoint))
</script>

<div class="flex flex-col gap-3">
  {#if applyResult}
    <Result
      tone={applyResult.success ? 'success' : 'danger'}
      title={applyResult.success
        ? (isConfirmExistingSetupMode ? $t('Georef.Wizard.MetadataSaved', 'Metadata saved') : $t('Georef.Wizard.Applied', 'Applied'))
        : $t('Georef.Wizard.ApplyFailed', 'Could not apply')}
    >
      <p class="text-body text-muted-foreground">{applyResult.message}</p>
      {#snippet actions()}
        <Button icon="rotate-ccw" onclick={reset}>{$t('Georef.Wizard.StartOver', 'Start Over')}</Button>
      {/snippet}
    </Result>
  {:else if isConfirmExistingSetupMode}
    <p class="text-body text-muted-foreground">{$t('Georef.Wizard.SaveMetaIntro', 'This will save the following shared metadata for the existing setup:')}</p>
    <div class="flex flex-col gap-2">
      <PointCard label={$t('Georef.Wizard.Crs', 'CRS')} lines={[selectedCrsDisplay]} />
      <PointCard
        kind="survey"
        label={$t('Georef.Wizard.SurveyPoint', 'Survey Point')}
        eastingMeters={currentSurveyMeters?.easting}
        northingMeters={currentSurveyMeters?.northing}
        lat={currentState?.surveyPoint.estimatedLatitudeDegrees}
        lon={currentState?.surveyPoint.estimatedLongitudeDegrees}
      />
      <PointCard
        kind="pbp"
        label={$t('Georef.Wizard.ProjectBasePoint', 'Project Base Point')}
        eastingMeters={currentPbpMeters?.easting}
        northingMeters={currentPbpMeters?.northing}
        lat={currentState?.projectBasePoint.estimatedLatitudeDegrees}
        lon={currentState?.projectBasePoint.estimatedLongitudeDegrees}
      />
    </div>
    <p class="text-small text-muted-foreground">
      {$t('Georef.Wizard.NoModifyPre', "Revit's")} <code>ProjectPosition</code> {$t('Georef.Wizard.NoModifyPost', 'and base points are not modified.')}
    </p>
  {:else}
    <p class="text-body text-muted-foreground">{$t('Georef.Wizard.ApplyIntro', 'This will apply the following to your Revit project:')}</p>
    <div class="flex flex-col gap-2">
      <PointCard label={$t('Georef.Wizard.Crs', 'CRS')} lines={[selectedCrsDisplay]} />
      {#if surveyOrigin}
        <PointCard
          kind="survey"
          label={$t('Georef.Wizard.SurveyCrsOrigin', 'Survey Point (CRS origin)')}
          eastingMeters={0}
          northingMeters={0}
          lat={surveyOrigin.lat}
          lon={surveyOrigin.lon}
        />
      {/if}
      {#if basePoint}
        <PointCard
          kind="pbp"
          label={basePointSource === 'manual'
            ? $t('Georef.Wizard.PbpExact', 'Exact Project Base Point')
            : $t('Georef.Wizard.PbpSwCorner', 'Project Base Point (south-west corner)')}
          eastingMeters={basePoint.easting}
          northingMeters={basePoint.northing}
          lat={basePoint.lat}
          lon={basePoint.lon}
        />
      {/if}
    </div>
    {#if basePointSource !== 'manual'}
      <p class="text-small text-muted-foreground">
        {fmt($t('Georef.Wizard.GridsSelectedCount', '{0} PLATEAU grid(s) selected'), selectedMeshCodes.length)}
      </p>
    {/if}
  {/if}
</div>
