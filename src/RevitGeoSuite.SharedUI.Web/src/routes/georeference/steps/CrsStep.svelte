<!-- Part of GeoreferenceRoute.svelte. -->
<script lang="ts">
  import type { CrsGroup } from './types'
  import { formatCrsLabel } from '$lib/georeference/coordinateFormat'
  import { t } from '$lib/i18n'
  import { Field, Select } from '$lib/kit'

  interface Props {
    crsGroups: CrsGroup[]
    crsLoading: boolean
    selectedCrs: string
  }

  let { crsGroups, crsLoading, selectedCrs = $bindable() }: Props = $props()
</script>

<div class="flex flex-col gap-3">
  <Field
    label={$t('Crs.Title', 'Coordinate Reference System')}
    id="crs-select"
    hint={$t('Georef.Wizard.CrsOriginHint', 'The Survey Point is placed automatically at this CRS origin (projected 0,0). No clicking required.')}
  >
    <Select id="crs-select" bind:value={selectedCrs} disabled={crsLoading}>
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
