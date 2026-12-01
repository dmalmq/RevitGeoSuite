<!-- Part of GeoreferenceRoute.svelte. -->
<script lang="ts">
  import type { GeoreferenceBasePointResponse, GeoreferenceCurrentStateResponse } from '$lib/bridge/contracts.generated'
  import { formatCrsLabel, formatSharedMeters, sharedMeters } from '$lib/georeference/coordinateFormat'
  import { t } from '$lib/i18n'
  import PointCard from './PointCard.svelte'

  interface Props {
    basePoint: GeoreferenceBasePointResponse | null
    basePointSource: 'grid' | 'manual' | null
    currentState: GeoreferenceCurrentStateResponse | null
    fmt: (...args: any[]) => any
    hasStoredCrs: boolean
    selectedCrsDisplay: string
    selectedMeshCodes: string[]
    storedCrsName?: string
    surveyOrigin: { lat: number; lon: number } | null
  }

  let {
    basePoint,
    basePointSource,
    currentState,
    fmt,
    hasStoredCrs,
    selectedCrsDisplay,
    selectedMeshCodes,
    storedCrsName,
    surveyOrigin
  }: Props = $props()

  const currentCrs = $derived(
    currentState?.storedCrsEpsgCode != null
      ? formatCrsLabel(currentState.storedCrsEpsgCode, $t, storedCrsName)
      : hasStoredCrs
        ? $t('Georef.Wizard.Configured', 'Configured')
        : ''
  )
  const currentSurveyMeters = $derived(sharedMeters(currentState?.surveyPoint))
  const currentPbpMeters = $derived(sharedMeters(currentState?.projectBasePoint))

  function currentPointLine(
    meters: { easting: number; northing: number } | null,
    lat?: number | null,
    lon?: number | null
  ): string | undefined {
    const prefix = $t('VisualDiff.Current', 'Current')
    if (meters) return `${prefix}: ${formatSharedMeters(meters.easting, meters.northing)}`
    if (lat != null && lon != null) return `${prefix}: ${$t('Common.LatShort', 'Lat')} ${lat.toFixed(6)} · ${$t('Common.LonShort', 'Lon')} ${lon.toFixed(6)}`
    return undefined
  }
</script>

<div class="flex flex-col gap-3">
  <PointCard
    label={$t('VisualDiff.Crs', 'Coordinate Reference System')}
    lines={[selectedCrsDisplay]}
    subtitle={currentCrs && currentCrs !== selectedCrsDisplay ? `${$t('VisualDiff.Current', 'Current')}: ${currentCrs}` : undefined}
  />

  <PointCard
    kind="survey"
    label={$t('Georef.Wizard.SurveyCrsOrigin', 'Survey Point (CRS origin)')}
    eastingMeters={0}
    northingMeters={0}
    lat={surveyOrigin?.lat}
    lon={surveyOrigin?.lon}
    subtitle={currentPointLine(
      currentSurveyMeters,
      currentState?.surveyPoint.estimatedLatitudeDegrees,
      currentState?.surveyPoint.estimatedLongitudeDegrees
    )}
  />

  <PointCard
    kind="pbp"
    label={basePointSource === 'manual'
      ? $t('Georef.Wizard.PbpExact', 'Exact Project Base Point')
      : $t('Georef.Wizard.PbpSwCorner', 'Project Base Point (south-west corner)')}
    eastingMeters={basePoint?.easting}
    northingMeters={basePoint?.northing}
    lat={basePoint?.lat}
    lon={basePoint?.lon}
    subtitle={currentPointLine(
      currentPbpMeters,
      currentState?.projectBasePoint.estimatedLatitudeDegrees,
      currentState?.projectBasePoint.estimatedLongitudeDegrees
    )}
  />

  {#if selectedMeshCodes.length > 0}
    <div>
      <div class="text-caption font-medium text-muted-foreground">{fmt($t('Georef.Wizard.SelectedGrids', 'Selected grids ({0})'), selectedMeshCodes.length)}</div>
      <div class="break-words font-mono text-small text-foreground">{selectedMeshCodes.join(', ')}</div>
    </div>
  {/if}
</div>
