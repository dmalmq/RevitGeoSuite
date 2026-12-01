<script lang="ts">
  import { t } from '$lib/i18n'
  import { formatSharedMeters } from '$lib/georeference/coordinateFormat'

  // One point as a card with mono coordinates. Shared metres always come first ("E 0.000 m · N 0.000 m"),
  // with labelled Lat / Lon on the second line so every Georeference step uses one consistent format.
  // Survey Point is pine and Project Base Point is info blue, here and on the map.
  let {
    label,
    kind = 'neutral',
    eastingMeters,
    northingMeters,
    lat,
    lon,
    lines = [],
    subtitle
  }: {
    label: string
    kind?: 'survey' | 'pbp' | 'neutral'
    eastingMeters?: number | null
    northingMeters?: number | null
    lat?: number | null
    lon?: number | null
    /** Extra lines, such as a named CRS ("JGD2011 / Japan Plane Rectangular CS IX (EPSG:6677)"). */
    lines?: string[]
    /** Optional muted comparison line, such as the current value on the Preview step. */
    subtitle?: string
  } = $props()

  const DOT = { survey: 'bg-primary', pbp: 'bg-info', neutral: 'bg-muted-foreground' }
</script>

<div class="rounded-card border border-border bg-card px-3 py-2" data-testid="point-card">
  <div class="flex items-center gap-1.5 text-caption font-medium text-muted-foreground">
    <span class="h-2 w-2 shrink-0 rounded-full {DOT[kind]}" aria-hidden="true"></span>
    {label}
  </div>
  {#if eastingMeters != null && northingMeters != null}
    <div class="mt-0.5 font-mono text-small tabular-nums text-foreground" data-testid="point-card-meters">
      {formatSharedMeters(eastingMeters, northingMeters)}
    </div>
  {/if}
  {#if lat != null && lon != null}
    <div class="mt-0.5 font-mono text-small tabular-nums text-muted-foreground" data-testid="point-card-latlon">
      {$t('Common.LatShort', 'Lat')} {lat.toFixed(6)} · {$t('Common.LonShort', 'Lon')} {lon.toFixed(6)}
    </div>
  {/if}
  {#each lines as line (line)}
    <div class="mt-0.5 text-small text-foreground">{line}</div>
  {/each}
  {#if subtitle}
    <div class="mt-1 text-caption text-muted-foreground">{subtitle}</div>
  {/if}
</div>
