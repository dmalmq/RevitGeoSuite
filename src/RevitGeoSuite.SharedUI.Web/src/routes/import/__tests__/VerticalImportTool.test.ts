import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type {
  VerticalImportApplyResponse,
  VerticalImportInspectResponse,
  VerticalImportPreviewResponse
} from '$lib/bridge/contracts.generated'
import type { RpcEnvelope } from '$lib/bridge/rpc'

vi.hoisted(() => {
  const storage = new Map<string, string>()
  Object.defineProperty(globalThis, 'localStorage', {
    value: {
      getItem: (key: string) => storage.get(key) ?? null,
      setItem: (key: string, value: string) => {
        storage.set(key, String(value))
      },
      removeItem: (key: string) => {
        storage.delete(key)
      },
      clear: () => {
        storage.clear()
      }
    },
    writable: true,
    configurable: true
  })
  window.matchMedia = ((query: string) => ({
    matches: false,
    media: query,
    addEventListener: () => {},
    removeEventListener: () => {}
  })) as unknown as typeof window.matchMedia
  globalThis.ResizeObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  }
})

type MessageHandler = (event: MessageEvent) => void

let messageHandlers: MessageHandler[] = []
let postedMessages: RpcEnvelope[] = []

function setupMockWebView(): void {
  Object.defineProperty(window, 'chrome', {
    value: {
      webview: {
        addEventListener: vi.fn((event: string, handler: MessageHandler) => {
          if (event === 'message') messageHandlers.push(handler)
        }),
        postMessage: vi.fn((msg: RpcEnvelope) => {
          postedMessages.push(msg)
        })
      }
    },
    writable: true,
    configurable: true
  })
}

function reply(req: RpcEnvelope, payload: unknown): void {
  const event = new MessageEvent('message', {
    data: { kind: 'res', id: req.id, method: req.method, payload } satisfies RpcEnvelope
  })
  messageHandlers.forEach((handler) => handler(event))
}

function replyError(req: RpcEnvelope, message: string): void {
  const event = new MessageEvent('message', {
    data: { kind: 'res', id: req.id, method: req.method, error: { code: 'HANDLER_ERROR', message } } satisfies RpcEnvelope
  })
  messageHandlers.forEach((handler) => handler(event))
}

function sent(method: string): RpcEnvelope[] {
  return postedMessages.filter((message) => message.method === method)
}

function makeInspectResponse(overrides?: Partial<VerticalImportInspectResponse>): VerticalImportInspectResponse {
  return {
    stationName: 'Demo Station',
    schemaVersion: 1,
    originLon: 139.7671,
    originLat: 35.6812,
    originTpMeters: 3.5,
    levels: [
      {
        kanizuLevelId: 'b1f',
        kanizuLevelName: 'B1F',
        buildingKey: 'main',
        ordinal: -1,
        kanizuElevationMeters: -5.0,
        matchedLevelId: 30,
        matchedLevelName: 'B1',
        matchedElevationMeters: -5.0,
        matchKind: 'NormalizedName',
        elevationDeltaMeters: 0
      },
      {
        kanizuLevelId: '1f',
        kanizuLevelName: '1F',
        buildingKey: 'main',
        ordinal: 0,
        kanizuElevationMeters: 0.0,
        matchedLevelId: 31,
        matchedLevelName: '1F',
        matchedElevationMeters: 0.0,
        matchKind: 'NormalizedName',
        elevationDeltaMeters: 0
      }
    ],
    modelLevels: [
      { id: 30, name: 'B1', elevationFeet: -16.404 },
      { id: 31, name: '1F', elevationFeet: 0 },
      { id: 32, name: '2F', elevationFeet: 19.685 }
    ],
    stairTypes: [
      { id: 801, name: 'KNZ_Stair_Monolithic', familyName: 'Cast-In-Place Stair', isStarterKit: true },
      { id: 802, name: 'Monolithic Stair', familyName: 'Cast-In-Place Stair', isStarterKit: false }
    ],
    circulationFamilies: [
      { id: 811, name: 'KNZ_CIRC_Escalator', familyName: 'KNZ_CIRC_Escalator', isStarterKit: true },
      { id: 812, name: 'KNZ_CIRC_Elevator', familyName: 'KNZ_CIRC_Elevator', isStarterKit: true }
    ],
    defaultStairTypeId: 801,
    flightCount: 3,
    stairCount: 2,
    escalatorCount: 1,
    movingWalkwayCount: 0,
    elevatorCount: 1,
    voidCount: 2,
    hasExistingLinkFile: false,
    existingLinkFilePath: undefined,
    warnings: [],
    ...overrides
  }
}

function makePreviewResponse(): VerticalImportPreviewResponse {
  return {
    stationName: 'Demo Station',
    totalItems: 4,
    createCount: 5,
    updateCount: 1,
    skipCount: 0,
    nativeStairCount: 1,
    fallbackStairCount: 1,
    escalatorCount: 1,
    movingWalkwayCount: 0,
    elevatorCount: 1,
    voidCount: 2,
    unmatchedLevelCount: 0,
    levelMappings: [],
    items: [
      {
        id: 'flight:stairs:b1f:st1:to:1f',
        name: 'Central Stair',
        kind: 'stairs',
        shape: 'l_shaped',
        buildMode: 'NativeStraightRuns',
        action: 'Create',
        baseLevelName: 'B1',
        topLevelName: '1F',
        riseMeters: 5.0,
        widthMeters: 2.4,
        lengthMeters: 8.5,
        runCount: 2,
        landingCount: 1,
        desiredRisers: 28,
        direction: '',
        familyOrTypeName: 'KNZ_Stair_Monolithic',
        gisId: 'st-1',
        warningKeys: [],
        warnings: []
      },
      {
        id: 'flight:stairs:b1f:st2:to:1f',
        name: 'Tight Stair',
        kind: 'stairs',
        shape: 'u_turn',
        buildMode: 'FallbackSteppedDirectShape',
        action: 'Update',
        baseLevelName: 'B1',
        topLevelName: '1F',
        riseMeters: 5.0,
        widthMeters: 3.0,
        lengthMeters: 4.5,
        runCount: 2,
        landingCount: 1,
        desiredRisers: 28,
        direction: '',
        familyOrTypeName: 'KNZ_Stair_Monolithic',
        gisId: 'st-2',
        warningKeys: ['verticalImport.warn.stairTightGeometryFallback'],
        warnings: ['Tight stair geometry fell back to stepped DirectShape.']
      },
      {
        id: 'flight:escalator:b1f:esc1:to:1f',
        name: 'Up Escalator',
        kind: 'escalator',
        shape: 'straight',
        buildMode: 'FamilyInstance',
        action: 'Create',
        baseLevelName: 'B1',
        topLevelName: '1F',
        riseMeters: 5.0,
        widthMeters: 1.2,
        lengthMeters: 9.8,
        runCount: 1,
        landingCount: 0,
        desiredRisers: 0,
        direction: 'up',
        familyOrTypeName: 'KNZ_CIRC_Escalator',
        gisId: 'esc-1',
        warningKeys: [],
        warnings: []
      },
      {
        id: 'shaft:ev1',
        name: 'North Elevator',
        kind: 'elevator',
        shape: 'shaft',
        buildMode: 'FamilyInstance',
        action: 'Create',
        baseLevelName: 'B1',
        topLevelName: '1F',
        riseMeters: 5.0,
        widthMeters: 2.2,
        lengthMeters: 2.2,
        runCount: 2,
        landingCount: 0,
        desiredRisers: 0,
        direction: '',
        familyOrTypeName: 'KNZ_CIRC_Elevator',
        gisId: 'ev-1',
        warningKeys: [],
        warnings: []
      }
    ],
    voids: [
      {
        id: 'void:1f:st1',
        reason: 'flight_upper',
        levelName: '1F',
        areaSquareMeters: 20.4,
        action: 'Create',
        sourceFlightId: 'flight:stairs:b1f:st1:to:1f',
        sourceShaftId: undefined,
        warningKeys: [],
        warnings: []
      },
      {
        id: 'void:1f:ev1',
        reason: 'elevator_shaft',
        levelName: '1F',
        areaSquareMeters: 4.84,
        action: 'Create',
        sourceFlightId: undefined,
        sourceShaftId: 'shaft:ev1',
        warningKeys: [],
        warnings: []
      }
    ],
    warnings: [
      {
        code: 'VI-ST-005',
        localizationKey: 'verticalImport.warn.stairTightGeometryFallback',
        itemId: 'flight:stairs:b1f:st2:to:1f',
        severity: 'Warning',
        message: 'Tight stair geometry fell back to stepped DirectShape.'
      }
    ]
  }
}

function makeApplyResponse(): VerticalImportApplyResponse {
  return {
    created: 5,
    updated: 1,
    skipped: 0,
    failed: 0,
    stairsCreated: 2,
    escalatorsCreated: 1,
    movingWalkwaysCreated: 0,
    elevatorsCreated: 1,
    voidsCreated: 2,
    linkFilePath: 'C:\\Data\\Kanizu\\vertical_circulation.vertical-import.json',
    results: [],
    warnings: []
  }
}

async function flush(): Promise<void> {
  const { tick } = await import('svelte')
  await Promise.resolve()
  await tick()
  await Promise.resolve()
  await tick()
}

describe('VerticalImportTool', () => {
  let target: HTMLElement
  let unmountComponent: (() => void) | null = null

  beforeEach(() => {
    vi.resetModules()
    messageHandlers = []
    postedMessages = []
    localStorage.clear()
    setupMockWebView()
    target = document.createElement('div')
    document.body.appendChild(target)
  })

  afterEach(() => {
    unmountComponent?.()
    unmountComponent = null
    target.remove()
    vi.restoreAllMocks()
  })

  async function mountTool(onhome = vi.fn()) {
    const { mount, unmount } = await import('svelte')
    const { default: VerticalImportTool } = await import('../vertical/VerticalImportTool.svelte')
    const instance = mount(VerticalImportTool, { target, props: { onhome } })
    unmountComponent = () => unmount(instance)
    await flush()
    return { instance: instance as { refreshAfterPrepare?: () => void }, onhome }
  }

  function findButton(label: string): HTMLButtonElement | undefined {
    return Array.from(target.querySelectorAll('button')).find((b) => b.textContent?.includes(label))
  }

  it('walks through browse, inspect, level override, preview, and apply cleanly', async () => {
    const { onhome } = await mountTool()

    findButton('Browse')!.click()
    await flush()

    const fileReqs = sent('dialog.openFile')
    expect(fileReqs).toHaveLength(1)
    expect(fileReqs[0].payload).toMatchObject({ filter: 'json', multiSelect: false })

    reply(fileReqs[0], { path: 'C:\\Data\\Kanizu\\vertical_circulation.json', paths: ['C:\\Data\\Kanizu\\vertical_circulation.json'] })
    await flush()

    const inspectReqs = sent('verticalImport.inspect')
    expect(inspectReqs).toHaveLength(1)
    expect(inspectReqs[0].payload).toEqual({ path: 'C:\\Data\\Kanizu\\vertical_circulation.json' })

    reply(inspectReqs[0], makeInspectResponse())
    await flush()

    expect(target.textContent).toContain('Demo Station')
    expect(target.textContent).toContain('KNZ_CIRC_Escalator')

    // Override Kanizu level 1f -> Revit level 32 (2F)
    const levelSelect = target.querySelector<HTMLSelectElement>('#vertical-level-1f')!
    expect(levelSelect.value).toBe('31')
    levelSelect.value = '32'
    levelSelect.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    findButton('Preview')!.click()
    await flush()

    const previewReqs = sent('verticalImport.preview')
    expect(previewReqs).toHaveLength(1)
    expect(previewReqs[0].payload).toMatchObject({
      path: 'C:\\Data\\Kanizu\\vertical_circulation.json',
      stairTypeId: 801,
      levelOverrides: [{ kanizuLevelId: '1f', revitLevelId: 32 }],
      includeStairs: true,
      includeEscalators: true,
      includeMovingWalkways: true,
      includeElevators: true,
      includeVoidCutouts: true,
      updateExistingOnChange: true
    })

    reply(previewReqs[0], makePreviewResponse())
    await flush()

    expect(target.textContent).toContain('Central Stair')
    expect(target.textContent).toContain('Tight Stair')
    expect(target.textContent).toContain('Native stairs')
    expect(target.textContent).toContain('Stepped DirectShape')
    expect(target.textContent).toContain('Up Escalator')
    expect(target.textContent).toContain('North Elevator')
    expect(target.textContent).toContain('2 stairwell / shaft slab cutout(s)')

    const applyBtn = findButton('Import 6 item(s)')!
    expect(applyBtn.disabled).toBe(false)
    applyBtn.click()
    await flush()

    const applyReqs = sent('verticalImport.apply')
    expect(applyReqs).toHaveLength(1)

    reply(applyReqs[0], makeApplyResponse())
    await flush()

    expect(target.textContent).toContain('6 element(s) imported')
    expect(target.textContent).toContain('vertical_circulation.vertical-import.json')

    findButton('Done')!.click()
    await flush()
    expect(onhome).toHaveBeenCalledTimes(1)
  })

  it('rejects non-JSON files before calling verticalImport.inspect', async () => {
    await mountTool()

    findButton('Browse')!.click()
    await flush()

    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\GIS\\units.gpkg', paths: ['C:\\Data\\GIS\\units.gpkg'] })
    await flush()

    expect(sent('verticalImport.inspect')).toHaveLength(0)
    expect(target.textContent).toContain('.json')
  })

  it('marks preview stale and disables Import when settings change', async () => {
    await mountTool()

    findButton('Browse')!.click()
    await flush()
    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\vertical_circulation.json' })
    await flush()
    reply(sent('verticalImport.inspect')[0], makeInspectResponse())
    await flush()

    findButton('Preview')!.click()
    await flush()
    reply(sent('verticalImport.preview')[0], makePreviewResponse())
    await flush()

    expect(findButton('Import 6 item(s)')!.disabled).toBe(false)

    // Change stair type -> preview becomes stale
    const stairSelect = target.querySelector<HTMLSelectElement>('#vertical-import-stair-type')!
    stairSelect.value = '802'
    stairSelect.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    expect(target.textContent).toContain('Settings changed. Preview again before importing.')
    expect(findButton('Import 6 item(s)')!.disabled).toBe(true)
  })

  it('refreshAfterPrepare re-inspects the active file while preserving level overrides and stair type', async () => {
    const { instance } = await mountTool()

    findButton('Browse')!.click()
    await flush()
    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\vertical_circulation.json' })
    await flush()
    reply(sent('verticalImport.inspect')[0], makeInspectResponse({ circulationFamilies: [] }))
    await flush()

    const stairSelect = target.querySelector<HTMLSelectElement>('#vertical-import-stair-type')!
    stairSelect.value = '802'
    stairSelect.dispatchEvent(new Event('change', { bubbles: true }))

    const levelSelect = target.querySelector<HTMLSelectElement>('#vertical-level-1f')!
    levelSelect.value = '32'
    levelSelect.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    instance.refreshAfterPrepare?.()
    await flush()

    const inspectReqs = sent('verticalImport.inspect')
    expect(inspectReqs).toHaveLength(2)
    reply(inspectReqs[1], makeInspectResponse())
    await flush()

    expect(target.querySelector<HTMLSelectElement>('#vertical-import-stair-type')!.value).toBe('802')
    expect(target.querySelector<HTMLSelectElement>('#vertical-level-1f')!.value).toBe('32')
    expect(target.textContent).toContain('KNZ_CIRC_Escalator')
  })

  it('shows failure state with Back button when apply rejects', async () => {
    await mountTool()

    findButton('Browse')!.click()
    await flush()
    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\vertical_circulation.json' })
    await flush()
    reply(sent('verticalImport.inspect')[0], makeInspectResponse())
    await flush()

    findButton('Preview')!.click()
    await flush()
    reply(sent('verticalImport.preview')[0], makePreviewResponse())
    await flush()

    findButton('Import 6 item(s)')!.click()
    await flush()
    replyError(sent('verticalImport.apply')[0], 'Model is read-only.')
    await flush()

    expect(target.textContent).toContain('Could not import vertical circulation')
    expect(target.textContent).toContain('Model is read-only.')

    findButton('Back')!.click()
    await flush()
    expect(findButton('Preview')).toBeTruthy()
  })
})
