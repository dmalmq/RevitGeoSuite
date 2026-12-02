import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type {
  ShellImportApplyResponse,
  ShellImportInspectResponse,
  ShellImportPreviewResponse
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

function makeInspectResponse(overrides?: Partial<ShellImportInspectResponse>): ShellImportInspectResponse {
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
    wallTypes: [
      { id: 901, name: 'KNZ_Wall_Perimeter_250', familyName: 'Basic Wall', thicknessMeters: 0.25, isStarterKit: true },
      { id: 902, name: 'KNZ_Wall_Partition_150', familyName: 'Basic Wall', thicknessMeters: 0.15, isStarterKit: true },
      { id: 903, name: 'KNZ_Wall_GlassGuard_1100', familyName: 'Basic Wall', thicknessMeters: 0.06, isStarterKit: true },
      { id: 904, name: 'Generic - 200mm', familyName: 'Basic Wall', thicknessMeters: 0.2, isStarterKit: false }
    ],
    openingFamilies: [
      { id: 911, name: 'KNZ_OPEN_DoorAuto', familyName: 'KNZ_OPEN_DoorAuto', isStarterKit: true },
      { id: 912, name: 'KNZ_OPEN_DoorSwing', familyName: 'KNZ_OPEN_DoorSwing', isStarterKit: true }
    ],
    ticketGateFamilies: [
      { id: 921, name: '5-Lane', familyName: 'KNZ_FIX_TicketGateBank', isStarterKit: true }
    ],
    defaultPerimeterWallTypeId: 901,
    defaultPartitionWallTypeId: 902,
    defaultGuardWallTypeId: 903,
    wallCount: 3,
    perimeterWallCount: 1,
    partitionWallCount: 1,
    guardWallCount: 1,
    openingCount: 2,
    hostedOpeningCount: 1,
    unhostedOpeningCount: 1,
    ticketGateCount: 1,
    hasExistingLinkFile: false,
    existingLinkFilePath: undefined,
    warnings: [],
    ...overrides
  }
}

function makePreviewResponse(): ShellImportPreviewResponse {
  return {
    stationName: 'Demo Station',
    totalItems: 6,
    createCount: 4,
    updateCount: 1,
    skipCount: 1,
    wallCount: 3,
    perimeterWallCount: 1,
    partitionWallCount: 1,
    guardWallCount: 1,
    hostedOpeningCount: 1,
    unhostedOpeningCount: 1,
    ticketGateCount: 1,
    directShapeFallbackGateCount: 0,
    unmatchedLevelCount: 0,
    levelMappings: [],
    walls: [
      {
        id: 'wall:1f:w1',
        wallClass: 'perimeter',
        buildMode: 'NativeBasicWall',
        action: 'Create',
        levelName: '1F',
        lengthMeters: 18.5,
        thicknessMeters: 0.25,
        heightMeters: 4.0,
        wallTypeName: 'KNZ_Wall_Perimeter_250',
        hostedOpeningCount: 1,
        gisId: 'wall:1f:w1',
        warningKeys: [],
        warnings: []
      },
      {
        id: 'wall:1f:w2',
        wallClass: 'partition',
        buildMode: 'NativeBasicWall',
        action: 'Update',
        levelName: '1F',
        lengthMeters: 9.2,
        thicknessMeters: 0.15,
        heightMeters: 3.6,
        wallTypeName: 'KNZ_Wall_Partition_150',
        hostedOpeningCount: 0,
        gisId: 'wall:1f:w2',
        warningKeys: [],
        warnings: []
      },
      {
        id: 'wall:1f:w3',
        wallClass: 'guard',
        buildMode: 'NativeBasicWall',
        action: 'Create',
        levelName: '1F',
        lengthMeters: 6.4,
        thicknessMeters: 0.06,
        heightMeters: 1.1,
        wallTypeName: 'KNZ_Wall_GlassGuard_1100',
        hostedOpeningCount: 0,
        gisId: 'wall:1f:w3',
        warningKeys: [],
        warnings: []
      }
    ],
    openings: [
      {
        id: 'open:1f:d1',
        name: 'Main Entrance',
        doorKind: 'auto',
        category: 'pedestrian.principal',
        buildMode: 'HostedDoorFamily',
        action: 'Create',
        levelName: '1F',
        hostWallId: 'wall:1f:w1',
        widthMeters: 2.4,
        heightMeters: 2.4,
        sillHeightMeters: 0,
        wasWidthClamped: false,
        familyName: 'KNZ_OPEN_DoorAuto',
        gisId: 'op-001',
        gisDoor: 'automatic',
        gisOpeningCategory: 'pedestrian.principal',
        warningKeys: [],
        warnings: []
      },
      {
        id: 'open:1f:tg1',
        name: 'Central Fareline',
        doorKind: 'transit_gate',
        category: 'pedestrian.transit',
        buildMode: 'UnhostedOpening',
        action: 'SkipUnhosted',
        levelName: '1F',
        hostWallId: undefined,
        widthMeters: 5.2,
        heightMeters: 2.4,
        sillHeightMeters: 0,
        wasWidthClamped: false,
        familyName: 'KNZ_OPEN_Opening',
        gisId: 'op-002',
        gisDoor: 'open',
        gisOpeningCategory: 'pedestrian.transit',
        warningKeys: ['shellImport.warn.openingUnhosted'],
        warnings: ['Opening has no host wall and will be skipped as unhosted.']
      }
    ],
    ticketGates: [
      {
        id: 'tg:1f:central',
        name: 'Central Gates',
        buildMode: 'FamilyInstance',
        action: 'Create',
        levelName: '1F',
        widthMeters: 5.04,
        depthMeters: 1.6,
        heightMeters: 1.02,
        laneCount: 5,
        familyName: 'KNZ_FIX_TicketGateBank',
        familyTypeName: '5-Lane',
        gisId: 'tg-001',
        warningKeys: [],
        warnings: []
      }
    ],
    warnings: [
      {
        code: 'SH-OP-001',
        localizationKey: 'shellImport.warn.openingUnhosted',
        itemId: 'open:1f:tg1',
        severity: 'Info',
        message: 'Opening has no host wall and will be skipped as unhosted.'
      }
    ]
  }
}

function makeApplyResponse(): ShellImportApplyResponse {
  return {
    created: 4,
    updated: 1,
    skipped: 1,
    failed: 0,
    wallsCreated: 3,
    openingsCreated: 1,
    ticketGatesCreated: 1,
    linkFilePath: 'C:\\Data\\Kanizu\\station_shell.shell-import.json',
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

describe('StationShellImportTool', () => {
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
    const { default: StationShellImportTool } = await import('../shell/StationShellImportTool.svelte')
    const instance = mount(StationShellImportTool, { target, props: { onhome } })
    unmountComponent = () => unmount(instance)
    await flush()
    return { instance: instance as { refreshAfterPrepare?: () => void }, onhome }
  }

  function findButton(label: string): HTMLButtonElement | undefined {
    return Array.from(target.querySelectorAll('button')).find((b) => b.textContent?.includes(label))
  }

  it('walks through browse, inspect, wall type + level overrides, preview, and apply cleanly', async () => {
    const { onhome } = await mountTool()

    findButton('Browse')!.click()
    await flush()

    const fileReqs = sent('dialog.openFile')
    expect(fileReqs).toHaveLength(1)
    expect(fileReqs[0].payload).toMatchObject({ filter: 'json', multiSelect: false })

    reply(fileReqs[0], { path: 'C:\\Data\\Kanizu\\station_shell.json', paths: ['C:\\Data\\Kanizu\\station_shell.json'] })
    await flush()

    const inspectReqs = sent('shellImport.inspect')
    expect(inspectReqs).toHaveLength(1)
    expect(inspectReqs[0].payload).toEqual({ path: 'C:\\Data\\Kanizu\\station_shell.json' })

    reply(inspectReqs[0], makeInspectResponse())
    await flush()

    expect(target.textContent).toContain('Demo Station')
    expect(target.textContent).toContain('KNZ_OPEN_DoorAuto')
    expect(target.textContent).toContain('KNZ_FIX_TicketGateBank')

    // Override partition wall type -> 904 (Generic - 200mm) and level 1f -> 32 (2F)
    const partitionSelect = target.querySelector<HTMLSelectElement>('#shell-import-partition-wall-type')!
    expect(partitionSelect.value).toBe('902')
    partitionSelect.value = '904'
    partitionSelect.dispatchEvent(new Event('change', { bubbles: true }))

    const levelSelect = target.querySelector<HTMLSelectElement>('#shell-level-1f')!
    expect(levelSelect.value).toBe('31')
    levelSelect.value = '32'
    levelSelect.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    findButton('Preview')!.click()
    await flush()

    const previewReqs = sent('shellImport.preview')
    expect(previewReqs).toHaveLength(1)
    expect(previewReqs[0].payload).toMatchObject({
      path: 'C:\\Data\\Kanizu\\station_shell.json',
      perimeterWallTypeId: 901,
      partitionWallTypeId: 904,
      guardWallTypeId: 903,
      levelOverrides: [{ kanizuLevelId: '1f', revitLevelId: 32 }],
      includePerimeterWalls: true,
      includePartitionWalls: true,
      includeGuardWalls: true,
      includeOpenings: true,
      includeTicketGates: true,
      updateExistingOnChange: true
    })

    reply(previewReqs[0], makePreviewResponse())
    await flush()

    expect(target.textContent).toContain('KNZ_Wall_Perimeter_250')
    expect(target.textContent).toContain('Main Entrance')
    expect(target.textContent).toContain('Central Fareline')
    expect(target.textContent).toContain('Central Gates')
    expect(target.textContent).toContain('5-Lane')
    expect(target.textContent).toContain('Native wall')
    expect(target.textContent).toContain('Hosted door')
    expect(target.textContent).toContain('Starter Kit family')

    const applyBtn = findButton('Import 5 item(s)')!
    expect(applyBtn.disabled).toBe(false)
    applyBtn.click()
    await flush()

    const applyReqs = sent('shellImport.apply')
    expect(applyReqs).toHaveLength(1)

    reply(applyReqs[0], makeApplyResponse())
    await flush()

    expect(target.textContent).toContain('5 element(s) imported')
    expect(target.textContent).toContain('station_shell.shell-import.json')

    findButton('Done')!.click()
    await flush()
    expect(onhome).toHaveBeenCalledTimes(1)
  })

  it('rejects non-JSON files before calling shellImport.inspect', async () => {
    await mountTool()

    findButton('Browse')!.click()
    await flush()

    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\GIS\\units.gpkg', paths: ['C:\\Data\\GIS\\units.gpkg'] })
    await flush()

    expect(sent('shellImport.inspect')).toHaveLength(0)
    expect(target.textContent).toContain('.json')
  })

  it('marks preview stale and disables Import when settings change', async () => {
    await mountTool()

    findButton('Browse')!.click()
    await flush()
    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\station_shell.json' })
    await flush()
    reply(sent('shellImport.inspect')[0], makeInspectResponse())
    await flush()

    findButton('Preview')!.click()
    await flush()
    reply(sent('shellImport.preview')[0], makePreviewResponse())
    await flush()

    expect(findButton('Import 5 item(s)')!.disabled).toBe(false)

    // Change guard wall type -> preview becomes stale
    const guardSelect = target.querySelector<HTMLSelectElement>('#shell-import-guard-wall-type')!
    guardSelect.value = '904'
    guardSelect.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    expect(target.textContent).toContain('Settings changed. Preview again before importing.')
    expect(findButton('Import 5 item(s)')!.disabled).toBe(true)
  })

  it('refreshAfterPrepare re-inspects the active file while preserving level and wall type overrides', async () => {
    const { instance } = await mountTool()

    findButton('Browse')!.click()
    await flush()
    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\station_shell.json' })
    await flush()
    reply(sent('shellImport.inspect')[0], makeInspectResponse({ openingFamilies: [], ticketGateFamilies: [] }))
    await flush()

    const perimeterSelect = target.querySelector<HTMLSelectElement>('#shell-import-perimeter-wall-type')!
    perimeterSelect.value = '904'
    perimeterSelect.dispatchEvent(new Event('change', { bubbles: true }))

    const partitionSelect = target.querySelector<HTMLSelectElement>('#shell-import-partition-wall-type')!
    partitionSelect.value = '904'
    partitionSelect.dispatchEvent(new Event('change', { bubbles: true }))

    const levelSelect = target.querySelector<HTMLSelectElement>('#shell-level-1f')!
    levelSelect.value = '32'
    levelSelect.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    instance.refreshAfterPrepare?.()
    await flush()

    const inspectReqs = sent('shellImport.inspect')
    expect(inspectReqs).toHaveLength(2)
    reply(inspectReqs[1], makeInspectResponse())
    await flush()

    expect(target.querySelector<HTMLSelectElement>('#shell-import-perimeter-wall-type')!.value).toBe('904')
    expect(target.querySelector<HTMLSelectElement>('#shell-import-partition-wall-type')!.value).toBe('904')
    expect(target.querySelector<HTMLSelectElement>('#shell-level-1f')!.value).toBe('32')
    expect(target.textContent).toContain('KNZ_OPEN_DoorAuto')
    expect(target.textContent).toContain('KNZ_FIX_TicketGateBank')
  })

  it('shows failure state with Back button when apply rejects', async () => {
    await mountTool()

    findButton('Browse')!.click()
    await flush()
    reply(sent('dialog.openFile')[0], { path: 'C:\\Data\\station_shell.json' })
    await flush()
    reply(sent('shellImport.inspect')[0], makeInspectResponse())
    await flush()

    findButton('Preview')!.click()
    await flush()
    reply(sent('shellImport.preview')[0], makePreviewResponse())
    await flush()

    findButton('Import 5 item(s)')!.click()
    await flush()
    replyError(sent('shellImport.apply')[0], 'Model is read-only.')
    await flush()

    expect(target.textContent).toContain('Could not import station shell')
    expect(target.textContent).toContain('Model is read-only.')

    findButton('Back')!.click()
    await flush()
    expect(findButton('Preview')).toBeTruthy()
  })
})
