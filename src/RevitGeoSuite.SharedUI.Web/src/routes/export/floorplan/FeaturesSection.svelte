<!-- Part of FloorPlanExportRoute.svelte; split out of it. -->
<script lang="ts">
  import type { ExporterSettingsPayload } from '$lib/bridge/contracts.generated'
  import { t } from '$lib/i18n'
  import { Card, Checkbox } from '$lib/kit'

  export let featureError: any
  export let settings: ExporterSettingsPayload

  const FEATURES = [
    { key: 'unit', label: 'Exporter.Unit', fallback: 'Units', hintKey: 'Exporter.Unit.Hint', hintFallback: 'rooms and shops' },
    { key: 'detail', label: 'Exporter.Detail', fallback: 'Details', hintKey: 'Exporter.Detail.Hint', hintFallback: 'linework' },
    { key: 'opening', label: 'Exporter.Opening', fallback: 'Openings', hintKey: 'Exporter.Opening.Hint', hintFallback: 'doors and gates' },
    { key: 'level', label: 'Exporter.Level', fallback: 'Levels', hintKey: null, hintFallback: '' },
    { key: 'fixture', label: 'Exporter.Fixture', fallback: 'Fixtures', hintKey: 'Exporter.Fixture.Hint', hintFallback: 'equipment' }
  ] as const
</script>

<Card title={$t('Exporter.Features', 'Features')}>
  <div class="grid grid-cols-1 gap-x-4 gap-y-0.5 sm:grid-cols-2" data-testid="feature-toggles">
    {#each FEATURES as feature (feature.key)}
      <Checkbox
        checked={settings[feature.key]}
        onchange={(event) => (settings = { ...settings, [feature.key]: event.currentTarget.checked })}
      >
        <span>{$t(feature.label, feature.fallback)}</span>
        <span class="text-small text-muted-foreground">
          {#if feature.hintKey}{$t(feature.hintKey, feature.hintFallback)} · {/if}<span class="font-mono">{feature.key}</span>
        </span>
      </Checkbox>
    {/each}
  </div>
  {#if featureError}
    <p class="mt-2 text-small text-destructive-text">{featureError}</p>
  {/if}
</Card>
