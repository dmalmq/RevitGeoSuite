import type { GeoreferenceBasePointSnapshot } from '$lib/bridge/contracts.generated'
import { format } from '$lib/shell'

export const FEET_TO_METERS = 0.3048

const JAPAN_PLANE_RECTANGULAR_ZONES = [
  'I',
  'II',
  'III',
  'IV',
  'V',
  'VI',
  'VII',
  'VIII',
  'IX',
  'X',
  'XI',
  'XII',
  'XIII',
  'XIV',
  'XV',
  'XVI',
  'XVII',
  'XVIII',
  'XIX'
] as const

export type TranslateFn = (key: string, fallback?: string) => string

/** Extracts the numeric EPSG code from a number or string like "EPSG:6677". */
export function parseEpsgCode(value: string | number | null | undefined): number | null {
  if (typeof value === 'number') {
    return Number.isFinite(value) && value > 0 ? Math.trunc(value) : null
  }
  if (typeof value !== 'string') return null
  const match = /^(?:EPSG:)?\s*(\d+)\s*$/i.exec(value.trim())
  if (!match) return null
  const parsed = Number(match[1])
  return Number.isFinite(parsed) && parsed > 0 ? parsed : null
}

/**
 * Formats a CRS with its human-readable name and EPSG code in the active language.
 * Japan Plane Rectangular CS I-XIX (EPSG:6669-6687) always resolve to their localized name + code:
 * - EN: "JGD2011 / Japan Plane Rectangular CS IX (EPSG:6677)"
 * - JA: "JGD2011 平面直角座標系 第IX系（EPSG:6677）"
 */
export function formatCrsLabel(
  codeOrEpsg: string | number | null | undefined,
  translate: TranslateFn,
  fallbackName?: string
): string {
  const epsg = parseEpsgCode(codeOrEpsg)
  if (epsg != null && epsg >= 6669 && epsg <= 6687) {
    const zone = JAPAN_PLANE_RECTANGULAR_ZONES[epsg - 6669]
    return format(
      translate('Crs.JapanPlaneRectangular.Label', 'JGD2011 / Japan Plane Rectangular CS {0} (EPSG:{1})'),
      zone,
      epsg
    )
  }

  const trimmedFallback = fallbackName?.trim() ?? ''
  if (epsg != null && trimmedFallback) {
    if (new RegExp(`EPSG:${epsg}\\b`, 'i').test(trimmedFallback)) {
      return trimmedFallback
    }
    return format(translate('Crs.Named.Label', '{0} (EPSG:{1})'), trimmedFallback, epsg)
  }

  if (epsg != null) return `EPSG:${epsg}`
  if (trimmedFallback) return trimmedFallback
  return typeof codeOrEpsg === 'string' ? codeOrEpsg.trim() : ''
}

/** Converts a Revit base point snapshot's shared coordinates from feet to metres. */
export function sharedMeters(
  point: Pick<GeoreferenceBasePointSnapshot, 'sharedEastWestFeet' | 'sharedNorthSouthFeet'> | null | undefined
): { easting: number; northing: number } | null {
  if (point?.sharedEastWestFeet == null || point?.sharedNorthSouthFeet == null) return null
  return {
    easting: point.sharedEastWestFeet * FEET_TO_METERS,
    northing: point.sharedNorthSouthFeet * FEET_TO_METERS
  }
}

function formatFixedMeters(value: number): string {
  const cleaned = Math.abs(value) < 0.0005 ? 0 : value
  return cleaned.toFixed(3)
}

/** Formats projected shared coordinates in metres as "E 0.000 m · N 0.000 m". */
export function formatSharedMeters(easting: number, northing: number): string {
  return `E ${formatFixedMeters(easting)} m · N ${formatFixedMeters(northing)} m`
}
