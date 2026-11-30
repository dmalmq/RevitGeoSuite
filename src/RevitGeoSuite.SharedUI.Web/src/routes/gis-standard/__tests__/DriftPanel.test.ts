import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { RpcEnvelope } from '$lib/bridge/rpc'

type MessageHandler = (event: MessageEvent) => void

let messageHandlers: MessageHandler[] = []
let postedMessages: RpcEnvelope[] = []

function setupMockWebView(): void {
  const mockWebview = {
    addEventListener: vi.fn((event: string, handler: MessageHandler) => {
      if (event === 'message') {
        messageHandlers.push(handler)
      }
    }),
    postMessage: vi.fn((msg: RpcEnvelope) => {
      postedMessages.push(msg)
    })
  }

  Object.defineProperty(window, 'chrome', {
    value: { webview: mockWebview },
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
    data: { kind: 'res', id: req.id, method: req.method, error: { code: 'HOST_ERROR', message } } satisfies RpcEnvelope
  })
  messageHandlers.forEach((handler) => handler(event))
}

const stationPath = 'D:\\Stations\\Tokyo\\gis-drift\\m1.gis-drift.json'

function sampleDrift(overrides: Record<string, unknown> = {}) {
  return {
    cancelled: false,
    source: 'station',
    path: stationPath,
    documentTitle: 'Station.rvt',
    modelKey: 'm1',
    fileModel: 'm1',
    stationFolder: 'D:\\Stations\\Tokyo',
    expectedPath: stationPath,
    appliedVersion: 'revit/tokyo/20261110T000000Z-aaaaaaaa',
    changes: [
      {
        uniqueId: 'u-1',
        layer: 'unit',
        field: 'name',
        feature: '北改札',
        parameter: 'name',
        binding: 'instance',
        oldValue: '改札',
        newValue: '北改札',
        conflict: false,
        label: 'unit 北改札 name: name 改札 to 北改札'
      },
      {
        uniqueId: 'u-2',
        layer: 'unit',
        field: 'category',
        feature: '店舗',
        parameter: 'category',
        binding: 'instance',
        oldValue: 'retail',
        newValue: 'walkway',
        conflict: true,
        label: 'unit 店舗 category: category retail to walkway (also changed in Revit since the last apply)'
      }
    ],
    shapes: [],
    shapeFloorTypes: [],
    problems: [],
    ...overrides
  }
}

describe('DriftPanel keep wiring', () => {
  let cleanupInstance: (() => void) | undefined

  beforeEach(() => {
    messageHandlers = []
    postedMessages = []
    vi.resetModules()
    setupMockWebView()
  })

  afterEach(() => {
    cleanupInstance?.()
    cleanupInstance = undefined
    document.body.innerHTML = ''
    vi.restoreAllMocks()
  })

  async function mountPanel(driftOverrides: Record<string, unknown> = {}) {
    const { flushSync, mount, unmount } = await import('svelte')
    const { default: DriftPanel } = await import('../DriftPanel.svelte')

    const flush = async () => {
      await Promise.resolve()
      await new Promise((resolve) => setTimeout(resolve, 0))
      flushSync()
    }

    const target = document.createElement('div')
    document.body.appendChild(target)
    const instance = mount(DriftPanel, { target })
    cleanupInstance = () => unmount(instance)
    flushSync()

    const initialInspect = postedMessages.find((m) => m.method === 'gisDrift.inspect')!
    reply(initialInspect, sampleDrift(driftOverrides))
    await flush()

    return { target, flush }
  }

  it('requires inline confirmation noting uncontested vs conflict counts before calling gisDrift.keep, and refreshes on success', async () => {
    const { target, flush } = await mountPanel()

    // Non-conflict row starts ticked, conflict row starts unticked -> count is 1.
    const keepButton = Array.from(target.querySelectorAll('button')).find((b) => /Keep Revit's \(1\)/.test(b.textContent ?? ''))
    expect(keepButton).toBeDefined()
    expect(keepButton!.disabled).toBe(false)

    keepButton!.click()
    await flush()

    // No RPC sent before explicit confirmation.
    expect(postedMessages.find((m) => m.method === 'gisDrift.keep')).toBeUndefined()

    const confirmBox = target.querySelector('[data-testid="drift-keep-confirm"]')
    expect(confirmBox).not.toBeNull()
    expect(confirmBox!.textContent).toContain("Keep Revit's value for 1 ticked row(s)?")
    expect(confirmBox!.textContent).toContain('1 uncontested GDB edit(s) and 0 conflict(s)')

    // Cancel closes the confirmation without calling gisDrift.keep.
    const cancelButton = Array.from(confirmBox!.querySelectorAll('button')).find((b) => /Cancel/.test(b.textContent ?? ''))!
    cancelButton.click()
    await flush()
    expect(target.querySelector('[data-testid="drift-keep-confirm"]')).toBeNull()
    expect(postedMessages.find((m) => m.method === 'gisDrift.keep')).toBeUndefined()

    // Re-open and confirm keep.
    keepButton!.click()
    await flush()
    const confirmButton = Array.from(target.querySelectorAll<HTMLButtonElement>('[data-testid="drift-keep-confirm"] button')).find((b) => /Confirm keep/.test(b.textContent ?? ''))!
    confirmButton.click()
    await flush()

    const keepReq = postedMessages.find((m) => m.method === 'gisDrift.keep')
    expect(keepReq).toBeDefined()
    expect(keepReq!.payload).toEqual({
      path: stationPath,
      changes: [sampleDrift().changes[0]]
    })

    reply(keepReq!, {
      log: ["unit name of m1|u-1|0: Revit's 改札 is kept over the GDB's 北改札; Kanizu takes it in at its next apply."],
      skipped: []
    })
    await flush()

    // Triggers a clean refresh inspect with the station drift path.
    const inspectCalls = postedMessages.filter((m) => m.method === 'gisDrift.inspect')
    expect(inspectCalls).toHaveLength(2)
    expect(inspectCalls[1].payload).toEqual({ path: stationPath, pick: false })
    reply(inspectCalls[1], sampleDrift())
    await flush()

    expect(target.textContent).toContain('1 Revit value(s) kept.')
    expect(target.textContent).toContain('Nothing changed in Revit. The answer is saved beside the station drift file.')
  })

  it('shows honest no-values-kept copy when every ticked row is skipped', async () => {
    const { target, flush } = await mountPanel()

    const keepButton = Array.from(target.querySelectorAll('button')).find((b) => /Keep Revit's/.test(b.textContent ?? ''))!
    keepButton.click()
    await flush()
    const confirmButton = Array.from(target.querySelectorAll<HTMLButtonElement>('[data-testid="drift-keep-confirm"] button')).find((b) => /Confirm keep/.test(b.textContent ?? ''))!
    confirmButton.click()
    await flush()

    const keepReq = postedMessages.find((m) => m.method === 'gisDrift.keep')!
    reply(keepReq, {
      log: [],
      skipped: ["unit 北改札 name: Revit changed since the last export — export again before keeping Revit's value."]
    })
    await flush()

    const inspectCalls = postedMessages.filter((m) => m.method === 'gisDrift.inspect')
    expect(inspectCalls).toHaveLength(2)
    reply(inspectCalls[1], sampleDrift())
    await flush()

    expect(target.textContent).toContain('No Revit values were kept.')
    expect(target.textContent).toContain('No keep file was written.')
    expect(target.textContent).not.toContain('saved beside the station drift file')
    expect(target.textContent).toContain('Revit changed since the last export')
  })

  it('shows an error without refreshing when gisDrift.keep fails', async () => {
    const { target, flush } = await mountPanel()

    const keepButton = Array.from(target.querySelectorAll('button')).find((b) => /Keep Revit's/.test(b.textContent ?? ''))!
    keepButton.click()
    await flush()
    const confirmButton = Array.from(target.querySelectorAll<HTMLButtonElement>('[data-testid="drift-keep-confirm"] button')).find((b) => /Confirm keep/.test(b.textContent ?? ''))!
    confirmButton.click()
    await flush()

    const keepReq = postedMessages.find((m) => m.method === 'gisDrift.keep')!
    replyError(keepReq, 'Station share is read-only.')
    await flush()

    // Error stays visible and no follow-up inspect clears it.
    expect(postedMessages.filter((m) => m.method === 'gisDrift.inspect')).toHaveLength(1)
    expect(target.textContent).toContain('Station share is read-only.')
  })

  it('disables Keep Revit button for a hand-picked drift file', async () => {
    const { target } = await mountPanel({ source: 'picked', path: 'C:\\Temp\\picked.gis-drift.json' })

    const keepButton = Array.from(target.querySelectorAll('button')).find((b) => /Keep Revit's/.test(b.textContent ?? ''))
    expect(keepButton).toBeDefined()
    expect(keepButton!.disabled).toBe(true)
  })

  it('sorts untyped hand-drawn units first, shows a warning link beside Shape edits that scrolls to the card, and puts committing buttons in the bottom bar (rgs-6, rgs-17)', async () => {
    const square = [[[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]]]
    const { target, flush } = await mountPanel({
      shapes: [
        { uniqueId: 's-1', kind: 'reshape', floors: 1, typeName: '', elementId: 101, feature: 'コンビニ', label: 'コンビニ', before: square, after: square },
        { uniqueId: 's-2', kind: 'split', floors: 2, typeName: '', elementId: 102, feature: '売店', label: '売店', before: square, after: square },
        { uniqueId: 'handDrawn:0', kind: 'create', floors: 1, typeName: '', elementId: 0, feature: '休憩所', label: '休憩所', before: [], after: square }
      ],
      shapeFloorTypes: ['j ラチ外コンコース_床', 'j ラチ外店舗_床']
    })

    // Committing buttons live in the bottom ContinueBar, not in the card header.
    const continueBar = target.querySelector('[data-testid="continue-bar"]')
    expect(continueBar).not.toBeNull()
    const applyShapesBtn = Array.from(continueBar!.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      /Apply 3 shape edit\(s\)/.test(b.textContent ?? '')
    )
    expect(applyShapesBtn).toBeDefined()
    expect(applyShapesBtn!.disabled).toBe(true)
    const acceptValuesBtn = Array.from(continueBar!.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      /Accept 1 value change\(s\)/.test(b.textContent ?? '')
    )
    expect(acceptValuesBtn).toBeDefined()

    // Card needing a floor type is sorted first in the list.
    const cards = Array.from(target.querySelectorAll<HTMLLIElement>('[data-testid="shape-edit"]'))
    expect(cards.map((c) => c.dataset.shapeId)).toEqual(['handDrawn:0', 's-1', 's-2'])

    // Warning link sits beside the Shape edits heading and scrolls to + focuses the card's floor type select.
    const reasonLink = target.querySelector<HTMLButtonElement>('[data-testid="shapes-needs-type-link"]')
    expect(reasonLink).not.toBeNull()
    expect(reasonLink!.textContent?.trim()).toBe('1 hand-drawn unit needs a floor type')

    const scrollSpy = vi.fn()
    cards[0].scrollIntoView = scrollSpy
    reasonLink!.click()
    expect(scrollSpy).toHaveBeenCalledTimes(1)
    expect(document.activeElement).toBe(cards[0].querySelector('select'))

    // Picking a floor type clears the warning link and enables Apply shape edits
    // WITHOUT jumping the card out of its position or blurring the select.
    const select = cards[0].querySelector<HTMLSelectElement>('select')!
    select.value = 'j ラチ外店舗_床'
    select.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    expect(target.querySelector('[data-testid="shapes-needs-type-link"]')).toBeNull()
    expect(applyShapesBtn!.disabled).toBe(false)
    const cardsAfterPick = Array.from(target.querySelectorAll<HTMLLIElement>('[data-testid="shape-edit"]'))
    expect(cardsAfterPick.map((c) => c.dataset.shapeId)).toEqual(['handDrawn:0', 's-1', 's-2'])
  })

  it('keeps card order stable when multiple hand-drawn units are answered while updating the warning link and target', async () => {
    const square = [[[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]]]
    const { target, flush } = await mountPanel({
      shapes: [
        { uniqueId: 's-1', kind: 'reshape', floors: 1, typeName: '', elementId: 101, feature: 'コンビニ', label: 'コンビニ', before: square, after: square },
        { uniqueId: 'handDrawn:0', kind: 'create', floors: 1, typeName: '', elementId: 0, feature: '休憩所A', label: '休憩所A', before: [], after: square },
        { uniqueId: 'handDrawn:1', kind: 'create', floors: 1, typeName: '', elementId: 0, feature: '休憩所B', label: '休憩所B', before: [], after: square }
      ],
      shapeFloorTypes: ['j ラチ外コンコース_床', 'j ラチ外店舗_床']
    })

    const initialOrder = () =>
      Array.from(target.querySelectorAll<HTMLLIElement>('[data-testid="shape-edit"]')).map((c) => c.dataset.shapeId)
    expect(initialOrder()).toEqual(['handDrawn:0', 'handDrawn:1', 's-1'])
    expect(target.querySelector('[data-testid="shapes-needs-type-link"]')?.textContent?.trim()).toBe(
      '2 hand-drawn units need a floor type'
    )

    // Pick a floor type on the first untyped card: order stays locked, warning link updates to 1 and targets the second card.
    const firstCard = target.querySelector<HTMLLIElement>('[data-shape-id="handDrawn:0"]')!
    const firstSelect = firstCard.querySelector<HTMLSelectElement>('select')!
    firstSelect.focus()
    firstSelect.value = 'j ラチ外店舗_床'
    firstSelect.dispatchEvent(new Event('change', { bubbles: true }))
    await flush()

    expect(initialOrder()).toEqual(['handDrawn:0', 'handDrawn:1', 's-1'])
    expect(document.activeElement).toBe(firstSelect)

    const link = target.querySelector<HTMLButtonElement>('[data-testid="shapes-needs-type-link"]')!
    expect(link.textContent?.trim()).toBe('1 hand-drawn unit needs a floor type')

    const secondCard = target.querySelector<HTMLLIElement>('[data-shape-id="handDrawn:1"]')!
    const scrollSpy = vi.fn()
    secondCard.scrollIntoView = scrollSpy
    link.click()
    expect(scrollSpy).toHaveBeenCalledTimes(1)
    expect(document.activeElement).toBe(secondCard.querySelector('select'))
  })
})
