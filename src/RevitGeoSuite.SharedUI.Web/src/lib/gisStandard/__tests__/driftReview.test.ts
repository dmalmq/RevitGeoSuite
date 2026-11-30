import { describe, expect, it } from 'vitest'
import { canKeepRevit, driftSource, initialShapeTypes, initiallyUnticked, modelMismatch, needsConfirm, outlineDrawing, shapeNeedsFloorType, shapesInitiallyUnticked, sortShapeEdits } from '../driftReview'

const change = (conflict: boolean) => ({
  uniqueId: 'u', layer: 'unit', field: 'name', feature: 'f', parameter: 'name', binding: 'instance',
  oldValue: 'a', newValue: 'b', conflict, label: 'l'
})
const rows = [change(false), change(true), change(false)]

describe('drift review ticks', () => {
  it('starts only conflicts unticked for the open model own file', () => {
    const drift = { modelKey: 'm1', fileModel: 'm1', source: 'station', changes: rows }
    expect(modelMismatch(drift)).toBeNull()
    expect([...initiallyUnticked(drift)]).toEqual([1])
    expect(needsConfirm(drift)).toBe(false)
  })

  it('starts every row unticked for a file written for another model', () => {
    const drift = { modelKey: 'm1', fileModel: 'm2', source: 'picked', changes: rows }
    expect(modelMismatch(drift)).toBe('other-model')
    expect([...initiallyUnticked(drift)]).toEqual([0, 1, 2])
    expect(needsConfirm(drift)).toBe(true)
  })

  it('starts every row unticked when the open model has no id yet', () => {
    const drift = { modelKey: '', fileModel: 'm2', source: 'picked', changes: rows }
    expect(modelMismatch(drift)).toBe('no-model-id')
    expect([...initiallyUnticked(drift)]).toEqual([0, 1, 2])
    expect(needsConfirm(drift)).toBe(true)
  })

  it('asks before accepting a hand-picked file even for the same model', () => {
    const drift = { modelKey: 'm1', fileModel: 'm1', source: 'picked', changes: [change(false)] }
    expect([...initiallyUnticked(drift)]).toEqual([])
    expect(needsConfirm(drift)).toBe(true)
  })

  it('allows keeping Revit values only for the open model own station drift file', () => {
    expect(canKeepRevit({ modelKey: 'm1', fileModel: 'm1', source: 'station', changes: rows })).toBe(true)
    expect(canKeepRevit({ modelKey: 'm1', fileModel: 'M1', source: 'station', changes: rows })).toBe(true)
    expect(canKeepRevit({ modelKey: 'm1', fileModel: 'm1', source: 'picked', changes: rows })).toBe(false)
    expect(canKeepRevit({ modelKey: 'm1', fileModel: 'm2', source: 'station', changes: rows })).toBe(false)
    expect(canKeepRevit({ modelKey: '', fileModel: 'm1', source: 'station', changes: rows })).toBe(false)
    expect(canKeepRevit({ modelKey: 'm1', fileModel: '', source: 'station', changes: rows })).toBe(false)
  })
})

describe('shape edits', () => {
  const shape = { uniqueId: 'f-1', kind: 'reshape', floors: 1, typeName: '', elementId: 1, feature: 'f', label: 'l', before: [], after: [] }

  it('start ticked for the model own file and unticked for another model', () => {
    expect([...shapesInitiallyUnticked({ modelKey: 'm1', fileModel: 'm1', source: 'station', changes: [], shapes: [shape] })]).toEqual([])
    expect([...shapesInitiallyUnticked({ modelKey: 'm1', fileModel: 'm2', source: 'station', changes: [], shapes: [shape] })]).toEqual(['f-1'])
  })

  it('starts a hand-drawn unit on the type its GDB category names, and asks when there is none', () => {
    const types = initialShapeTypes([
      { uniqueId: 'handDrawn:0', kind: 'create', typeName: 'j ラチ外店舗_床' },
      { uniqueId: 'handDrawn:1', kind: 'create', typeName: '' },
      { uniqueId: 'f-1', kind: 'reshape', typeName: '' }
    ], ['j ラチ外店舗_床'])
    expect(types).toEqual({ 'handDrawn:0': 'j ラチ外店舗_床' })
  })

  it('asks for a type the model does not have yet', () => {
    expect(initialShapeTypes([{ uniqueId: 'handDrawn:0', kind: 'create', typeName: 'j ラチ外店舗_床' }], ['j ラチ内店舗_床'])).toEqual({})
  })

  it('sorts ticked hand-drawn units needing a floor type first while keeping relative order otherwise', () => {
    const items = [
      { uniqueId: 'r-1', kind: 'reshape' },
      { uniqueId: 'c-typed', kind: 'create' },
      { uniqueId: 'r-2', kind: 'split' },
      { uniqueId: 'c-missing-1', kind: 'create' },
      { uniqueId: 'c-unticked', kind: 'create' },
      { uniqueId: 'c-missing-2', kind: 'create' }
    ]
    const unticked = new Set(['c-unticked'])
    const types = { 'c-typed': 'j ラチ外店舗_床' }

    expect(shapeNeedsFloorType(items[3], unticked, types)).toBe(true)
    expect(shapeNeedsFloorType(items[4], unticked, types)).toBe(false)
    expect(shapeNeedsFloorType(items[1], unticked, types)).toBe(false)

    const sorted = sortShapeEdits(items, unticked, types)
    expect(sorted.map((s) => s.uniqueId)).toEqual([
      'c-missing-1',
      'c-missing-2',
      'r-1',
      'c-typed',
      'r-2',
      'c-unticked'
    ])
  })

  it('draws both outlines in one square with north up', () => {
    const square = [[[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]]]
    const wider = [[[0, 0], [20, 0], [20, 10], [0, 10], [0, 0]]]
    const drawing = outlineDrawing(square, wider, 100, 0)
    expect(drawing.viewBox).toBe('0 0 100 100')
    expect(drawing.before).toBe('M0 75L50 75L50 25L0 25L0 75Z')
    expect(drawing.after).toBe('M0 75L100 75L100 25L0 25L0 75Z')
  })
})

describe('drift source line', () => {
  it('names the station folder and reads the export time from the applied version', () => {
    const source = driftSource({
      stationFolder: 'C:\\stations\\Shinjuku',
      appliedVersion: 'revit/lumine/20261113T081205Z-1a2b3c4d',
      path: 'C:\\stations\\Shinjuku\\revit\\lumine\\drift.json',
    })
    expect(source.station).toBe('Shinjuku')
    expect(source.applied?.toISOString()).toBe('2026-11-13T08:12:05.000Z')
  })

  it('falls back to the file name and no time when the file has neither', () => {
    expect(driftSource({ stationFolder: '', appliedVersion: '', path: 'D:/picked/drift.json' })).toEqual({ station: 'drift.json', applied: null })
  })
})
