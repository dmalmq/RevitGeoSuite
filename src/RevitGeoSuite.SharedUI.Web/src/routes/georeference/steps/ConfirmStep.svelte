<!-- Part of GeoreferenceRoute.svelte. -->
<script lang="ts">
  import type { CrsGroup } from './types'
  import type { GeoreferenceCurrentStateResponse } from '$lib/bridge/contracts.generated'
  import { formatCrsLabel, sharedMeters } from '$lib/georeference/coordinateFormat'
  import { t } from '$lib/i18n'
  import { Field, Select } from '$lib/kit'
  import PointCard from './PointCard.svelte'

  interface Props {
    crsGroups: CrsGroup[]
    crsLoading: boolean
    currentState: GeoreferenceCurrentStateResponse | null
    selectedCrs: string
    storedCrsName?: string
  }

  let { crsGroups, crsLoading, currentState, selectedCrs = $bindable(), storedCrsName }: Props = $props()

  const surveyMeters = $derived(sharedMeters(currentState?.surveyPoint))
  const pbpMeters = $derived(sharedMeters(currentState?.projectBasePoint))
  const storedCrsDisplay = $derived(
    currentState?.storedCrsEpsgCode != null
      ? formatCrsLabel(currentState.storedCrsEpsgCode, $t, storedCrsName)
      : ''
  )
</script>

<div class="flex flex-col gap-3">
  <h3 class="text-small font-medium text-muted-foreground">{$t('Georef.Wizard.DetectedCoords', 'Detected coordinates')}</h3>
  <PointCard
    kind="survey"
    label={$t('Georef.Wizard.SurveyPoint', 'Survey Point')}
    eastingMeters={surveyMeters?.easting}
    northingMeters={surveyMeters?.northing}
    lat={currentState?.surveyPoint.estimatedLatitudeDegrees}
    lon={currentState?.surveyPoint.estimatedLongitudeDegrees}
  />
  <PointCard
    kind="pbp"
    label={$t('Georef.Wizard.ProjectBasePoint', 'Project Base Point')}
    eastingMeters={pbpMeters?.easting}
    northingMeters={pbpMeters?.northing}
    lat={currentState?.projectBasePoint.estimatedLatitudeDegrees}
    lon={currentState?.projectBasePoint.estimatedLongitudeDegrees}
  />
  {#if storedCrsDisplay}
    <PointCard label={$t('Georef.Wizard.StoredCrs', 'Stored CRS')} lines={[storedCrsDisplay]} />
  {/if}

  <Field
    label={$t('Crs.Title', 'Coordinate Reference System')}
    id="confirm-crs-select"
    hint={$t('Georef.Wizard.ConfirmCrsHint', 'The CRS will be saved with the existing Revit coordinates. Project location values will not be changed.')}
    class="mt-1"
  >
    <Select id="confirm-crs-select" bind:value={selectedCrs} disabled={crsLoading}>
      {#each crsGroups as group}
        <optgroup label={group.region}>
          {#each group.entries as entry}
            <option value="EPSG:{entry.epsgCode}">{formatCrsLabel(entry.epsgCode, $t, entry.name)}</option>
          {/each}
        </optgroup>
      {/each}
    </Select>
  </Field>
</div>
