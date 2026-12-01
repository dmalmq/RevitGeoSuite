import { describe, expect, it } from 'vitest'
import { parseUiLocalizer } from '$lib/bridge/mock/strings'
import uiLocalizerSource from '../../../../../RevitGeoSuite.SharedUI/Localization/UiLocalizer.cs?raw'
import { formatCrsLabel, formatSharedMeters, parseEpsgCode, sharedMeters } from '../coordinateFormat'

const tables = parseUiLocalizer(uiLocalizerSource)
const tEn = (key: string, fallback?: string) => tables.english[key] || fallback || key
const tJa = (key: string, fallback?: string) => tables.japanese[key] || fallback || key

describe('coordinateFormat (rgs-14)', () => {
  it('parses EPSG numbers from numbers and strings', () => {
    expect(parseEpsgCode(6677)).toBe(6677)
    expect(parseEpsgCode('EPSG:6677')).toBe(6677)
    expect(parseEpsgCode('epsg:6669')).toBe(6669)
    expect(parseEpsgCode('')).toBeNull()
    expect(parseEpsgCode(undefined)).toBeNull()
  })

  it('names Japan Plane Rectangular CRS zones with their EPSG code in English and Japanese', () => {
    expect(formatCrsLabel(6677, tEn)).toBe('JGD2011 / Japan Plane Rectangular CS IX (EPSG:6677)')
    expect(formatCrsLabel('EPSG:6677', tEn)).toBe('JGD2011 / Japan Plane Rectangular CS IX (EPSG:6677)')
    expect(formatCrsLabel(6677, tJa)).toBe('JGD2011 平面直角座標系 第IX系（EPSG:6677）')
    expect(formatCrsLabel('EPSG:6677', tJa)).toBe('JGD2011 平面直角座標系 第IX系（EPSG:6677）')

    expect(formatCrsLabel(6669, tEn)).toBe('JGD2011 / Japan Plane Rectangular CS I (EPSG:6669)')
    expect(formatCrsLabel(6687, tJa)).toBe('JGD2011 平面直角座標系 第XIX系（EPSG:6687）')
  })

  it('formats other named CRS with its code and avoids duplicating the code', () => {
    expect(formatCrsLabel(32654, tEn, 'WGS 84 / UTM zone 54N')).toBe('WGS 84 / UTM zone 54N (EPSG:32654)')
    expect(formatCrsLabel(32654, tJa, 'WGS 84 / UTM zone 54N')).toBe('WGS 84 / UTM zone 54N（EPSG:32654）')
    expect(formatCrsLabel(32654, tEn, 'WGS 84 / UTM zone 54N (EPSG:32654)')).toBe('WGS 84 / UTM zone 54N (EPSG:32654)')
    expect(formatCrsLabel(99999, tEn)).toBe('EPSG:99999')
  })

  it('converts shared feet to metres and formats as "E 0.000 m · N 0.000 m"', () => {
    expect(formatSharedMeters(0, 0)).toBe('E 0.000 m · N 0.000 m')
    expect(formatSharedMeters(-0.0001, -0)).toBe('E 0.000 m · N 0.000 m')
    expect(formatSharedMeters(-6000.125, -35000.5)).toBe('E -6000.125 m · N -35000.500 m')

    expect(sharedMeters({ sharedEastWestFeet: 0, sharedNorthSouthFeet: 0 })).toEqual({ easting: 0, northing: 0 })
    const converted = sharedMeters({ sharedEastWestFeet: 100, sharedNorthSouthFeet: -200 })!
    expect(formatSharedMeters(converted.easting, converted.northing)).toBe('E 30.480 m · N -60.960 m')
    expect(sharedMeters({ sharedEastWestFeet: undefined, sharedNorthSouthFeet: 0 })).toBeNull()
  })
})
