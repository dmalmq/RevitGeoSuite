import { afterEach, describe, expect, it, vi } from 'vitest'

vi.hoisted(() => {
  window.matchMedia = ((query: string) => ({
    matches: false,
    media: query,
    addEventListener: () => {},
    removeEventListener: () => {}
  })) as unknown as typeof window.matchMedia
})
const bridge = vi.hoisted(() => ({
  documentKey: 'path:model-a',
  floorPlanProfiles: ['station'] as string[],
  lastOutputFolder: 'C:\\Exports\\Cesium',
  lastHeightDatum: 'unknown',
  getStateHandler: null as null | (() => Promise<any>),
  jobHandler: null as null | ((method: string, payload: any) => Promise<any>),
  listeners: new Map<string, Set<(payload: any) => void>>(),
  jobs: [] as { method: string; payload: any }[]
}))
vi.mock('$lib/bridge/rpc', async (importOriginal) => {
  const real = await importOriginal<typeof import('$lib/bridge/rpc')>()
  return {
    ...real,
    on: vi.fn((event: string, handler: (payload: any) => void) => {
      let set = bridge.listeners.get(event)
      if (!set) {
        set = new Set()
        bridge.listeners.set(event, set)
      }
      set.add(handler)
      return () => {
        set!.delete(handler)
      }
    }),
    request: vi.fn(async (method: string, payload: any) => {
      if (method === 'cesium.export.getState') {
        if (bridge.getStateHandler) return bridge.getStateHandler()
        return {
          documentKey: bridge.documentKey,
          firstRun: false,
          floorPlanProfiles: bridge.floorPlanProfiles,
          hasToken: false,
          lastHeightDatum: bridge.lastHeightDatum,
          lastKeepVersions: true,
          lastOutputFolder: bridge.lastOutputFolder,
          viewerUrl: ''
        }
      }
      if (method === 'cesium.settings.save') return { hasToken: false, viewerUrl: payload?.viewerUrl ?? '' }
      if (method === 'readiness.getStatus') return { exportReadiness: { status: 'ready' }, findings: [] }
      return {}
    })
  }
})
vi.mock('$lib/bridge/jobs', () => ({
  startJob: vi.fn((method: string, payload: any) => {
    bridge.jobs.push({ method, payload })
    const result = bridge.jobHandler ? bridge.jobHandler(method, payload) : new Promise(() => {})
    return { result, cancel: () => {} }
  })
}))
import { flushSync, mount, tick, unmount } from 'svelte'
import ExportRoute from '../ExportRoute.svelte'
import CesiumModal from '../steps/CesiumModal.svelte'
import { datumAnswer } from '../heightDatum'

describe('The survey point answer the model remembers', () => {
  it('keeps TP and notTp, and leaves anything else unanswered', () => {
    expect(datumAnswer('TP')).toBe('TP')
    expect(datumAnswer('notTp')).toBe('notTp')
    expect(datumAnswer('unknown')).toBe('')
    expect(datumAnswer('ellipsoid')).toBe('')
    expect(datumAnswer('')).toBe('')
    expect(datumAnswer(null)).toBe('')
    expect(datumAnswer(undefined)).toBe('')
  })
})

describe('Export to Cesium dialog', () => {
  let instance: ReturnType<typeof mount> | undefined
  afterEach(() => {
    if (instance) unmount(instance)
    instance = undefined
    document.body.innerHTML = ''
  })

  function render(datum: string) {
    const values: Record<string, unknown> = {
      open: true,
      cesiumError: null,
      cesiumHeightDatum: datum,
      cesiumKeepVersions: true,
      cesiumLod: 'coarse',
      cesiumOutputFolder: 'C:\\station',
      cesiumPreciseCrs: true,
      cesiumProfile: 'Station',
      cesiumProgress: null,
      cesiumPush: false,
      cesiumResult: null,
      cesiumRunning: false,
      cesiumState: { firstRun: false, floorPlanProfiles: ['Station'], lastHeightDatum: datum } as any,
      cesiumViewerUrl: '',
      closeCesiumExport: vi.fn(),
      pickCesiumOutputFolder: vi.fn(),
      runCesiumExport: vi.fn()
    }
    const props: Record<string, unknown> = {}
    for (const key of Object.keys(values)) {
      Object.defineProperty(props, key, { get: () => values[key], set: (v) => (values[key] = v), enumerable: true })
    }
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(CesiumModal, { target, props: props as any })
    flushSync()
    const exportButton = [...document.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Export') as HTMLButtonElement
    const radios = [...document.querySelectorAll<HTMLInputElement>('input[name="cesium-height-datum"]')]
    return { values, exportButton, radios }
  }

  it('keeps Export off and says why until the question is answered', () => {
    const { values, exportButton, radios } = render('')
    expect(radios.map((r) => r.checked)).toEqual([false, false])
    expect(exportButton.disabled).toBe(true)
    expect(exportButton.getAttribute('aria-describedby')).toBe('cesium-datum-required')
    const notice = document.getElementById('cesium-datum-required')
    expect(notice?.textContent).toBe('Answer this before you export.')
    expect(notice?.className).toContain('text-warning-text')
    expect(notice?.className).not.toContain('text-warning-foreground')
    radios[1].click()
    flushSync()
    // The page's state is reactive; this plain object is not, so the re-render is checked by the
    // answered case below rather than here.
    expect(values.cesiumHeightDatum).toBe('notTp')
  })

  it('preselects the answer the model remembers, each with its consequence as the description', () => {
    const { exportButton, radios } = render('TP')
    expect(radios.find((r) => r.value === 'TP')?.checked).toBe(true)
    expect(exportButton.disabled).toBe(false)
    expect(exportButton.hasAttribute('aria-describedby')).toBe(false)
    expect(document.getElementById('cesium-datum-required')).toBeNull()
    for (const radio of radios) {
      const description = document.getElementById(radio.getAttribute('aria-describedby')!)
      expect(description?.textContent).toMatch(/Kanizu/)
    }
    expect(document.querySelector('fieldset legend')?.textContent?.trim()).toBe('Was the survey point elevation set from T.P. (Tokyo Peil)?')
  })
})

describe('Export to Cesium from the export page', () => {
  let instance: ReturnType<typeof mount> | undefined
  afterEach(() => {
    if (instance) unmount(instance)
    instance = undefined
    document.body.innerHTML = ''
    bridge.documentKey = 'path:model-a'
    bridge.floorPlanProfiles = ['station']
    bridge.lastOutputFolder = 'C:\\Exports\\Cesium'
    bridge.lastHeightDatum = 'unknown'
    bridge.getStateHandler = null
    bridge.jobHandler = null
    bridge.listeners.clear()
    bridge.jobs = []
  })

  async function settle() {
    for (let i = 0; i < 5; i++) {
      await tick()
      await new Promise((resolve) => setTimeout(resolve, 0))
    }
    flushSync()
  }

  function emit(event: string, payload: unknown = {}) {
    bridge.listeners.get(event)?.forEach((handler) => handler(payload))
  }

  const cesiumRow = () => [...document.querySelectorAll('button')].find((b) => b.textContent?.includes('Export to Cesium')) as HTMLButtonElement
  const closeButton = () => [...document.querySelectorAll('dialog button')].find((b) => b.textContent?.trim() === 'Close') as HTMLButtonElement
  const exportButton = () => [...document.querySelectorAll('dialog button')].find((b) => b.textContent?.trim() === 'Export') as HTMLButtonElement
  const radios = () => [...document.querySelectorAll<HTMLInputElement>('input[name="cesium-height-datum"]')]

  it('sends notTp and documentKey after the user picks "No" on a model that never answered', async () => {
    bridge.documentKey = 'path:model-a'
    bridge.lastHeightDatum = 'unknown'
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(ExportRoute, { target, props: {} })
    await settle()
    cesiumRow().click()
    await settle()
    expect(exportButton().disabled).toBe(true)
    document.querySelector<HTMLInputElement>('input[name="cesium-height-datum"][value="notTp"]')!.click()
    await settle()
    expect(exportButton().disabled).toBe(false)
    exportButton().click()
    await settle()
    const run = bridge.jobs.find((job) => job.method === 'cesium.export.run')
    expect(run?.payload.heightDatum).toBe('notTp')
    expect(run?.payload.documentKey).toBe('path:model-a')
  })

  it('clears the previous answer immediately when reopening the dialog while getState is in flight or fails', async () => {
    bridge.documentKey = 'path:model-a'
    bridge.lastHeightDatum = 'TP'
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(ExportRoute, { target, props: {} })
    await settle()

    // First open on Model A: TP is selected and Export is enabled.
    cesiumRow().click()
    await settle()
    expect(radios().find((r) => r.value === 'TP')?.checked).toBe(true)
    expect(exportButton().disabled).toBe(false)

    // Close and reopen while getState is still pending: previous TP must be cleared right away.
    closeButton().click()
    await settle()
    let rejectState!: (err: Error) => void
    bridge.getStateHandler = () => new Promise((_, reject) => { rejectState = reject })
    cesiumRow().click()
    flushSync()
    await tick()
    expect(radios().map((r) => r.checked)).toEqual([false, false])
    expect(exportButton().disabled).toBe(true)

    // If getState fails, Export must stay disabled with no stale TP selected.
    rejectState(new Error('Model read failed'))
    await settle()
    expect(radios().map((r) => r.checked)).toEqual([false, false])
    expect(exportButton().disabled).toBe(true)
  })

  it('resets and reloads Cesium dialog state on document.changed so Model A TP never exports onto Model B', async () => {
    bridge.documentKey = 'path:model-a'
    bridge.lastHeightDatum = 'TP'
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(ExportRoute, { target, props: {} })
    await settle()

    cesiumRow().click()
    await settle()
    expect(radios().find((r) => r.value === 'TP')?.checked).toBe(true)
    expect(exportButton().disabled).toBe(false)

    // Switch active model to Model B (unanswered): dialog clears TP and reloads Model B's state.
    bridge.documentKey = 'path:model-b'
    bridge.lastHeightDatum = 'unknown'
    emit('document.changed', { documentId: 'doc-b', documentTitle: 'ModelB.rvt' })
    await settle()
    expect(radios().map((r) => r.checked)).toEqual([false, false])
    expect(exportButton().disabled).toBe(true)

    // Answering for Model B sends Model B's documentKey.
    document.querySelector<HTMLInputElement>('input[name="cesium-height-datum"][value="notTp"]')!.click()
    await settle()
    expect(exportButton().disabled).toBe(false)
    exportButton().click()
    await settle()
    const run = bridge.jobs.find((job) => job.method === 'cesium.export.run')
    expect(run?.payload.heightDatum).toBe('notTp')
    expect(run?.payload.documentKey).toBe('path:model-b')
  })

  it('keeps cesiumResult visible when document.changed arrives during a succeeding export, while reloading the new model', async () => {
    bridge.documentKey = 'path:model-a'
    bridge.lastHeightDatum = 'TP'
    let resolveJob!: (value: any) => void
    bridge.jobHandler = () => new Promise((resolve) => { resolveJob = resolve })
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(ExportRoute, { target, props: {} })
    await settle()

    cesiumRow().click()
    await settle()
    exportButton().click()
    await settle()

    // Switch to Model B while the export is in flight.
    bridge.documentKey = 'path:model-b'
    bridge.lastHeightDatum = 'unknown'
    emit('document.changed', { documentId: 'doc-b', documentTitle: 'ModelB.rvt' })
    await settle()

    // Export finishes with summary and a warning; both must stay visible after deferred reload.
    resolveJob({
      packageRoot: 'C:\\Station\\revit\\ModelA\\v1',
      manifestPath: 'C:\\Station\\revit\\ModelA\\v1\\cesium-package.json',
      tilesetPath: 'C:\\Station\\revit\\ModelA\\v1\\tiles\\tileset.json',
      gisArtifacts: [],
      pushed: false,
      pushMessage: 'Viewer offline',
      summary: 'Package written to C:\\Station\\revit\\ModelA\\v1',
      warnings: ['Another model is active now. Open Export to Cesium again from that model.']
    })
    await settle()

    const dialog = document.querySelector('dialog')!
    expect(dialog.textContent).toContain('Package written to C:\\Station\\revit\\ModelA\\v1')
    expect(dialog.textContent).toContain('Another model is active now.')
    expect(radios().map((r) => r.checked)).toEqual([false, false])
    expect(exportButton().disabled).toBe(true)
  })

  it('keeps cesiumError visible when document.changed arrives during a failing export, while reloading the new model', async () => {
    bridge.documentKey = 'path:model-a'
    bridge.lastHeightDatum = 'TP'
    let rejectJob!: (err: Error) => void
    bridge.jobHandler = () => new Promise((_, reject) => { rejectJob = reject })
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(ExportRoute, { target, props: {} })
    await settle()

    cesiumRow().click()
    await settle()
    exportButton().click()
    await settle()

    // Switch to Model B while the export is in flight, then the handler refuses with OtherModel.
    bridge.documentKey = 'path:model-b'
    bridge.lastHeightDatum = 'unknown'
    emit('document.changed', { documentId: 'doc-b', documentTitle: 'ModelB.rvt' })
    await settle()

    rejectJob(new Error('Another model is active now. Open Export to Cesium again from that model.'))
    await settle()

    const dialog = document.querySelector('dialog')!
    expect(dialog.textContent).toContain('Another model is active now. Open Export to Cesium again from that model.')
    expect(radios().map((r) => r.checked)).toEqual([false, false])
    expect(exportButton().disabled).toBe(true)
  })

  it('preserves chosen output folder and profile on same documentKey reopen or reload, and resets them on a different model', async () => {
    bridge.documentKey = 'path:model-a'
    bridge.floorPlanProfiles = ['gis-default', 'station-profile']
    bridge.lastOutputFolder = 'C:\\GIS\\ModelA'
    bridge.lastHeightDatum = 'TP'
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(ExportRoute, { target, props: {} })
    await settle()

    cesiumRow().click()
    await settle()

    const folderInput = () => document.getElementById('cesiumFolderInput') as HTMLInputElement
    const profileSelect = () => document.getElementById('cesiumProfileSelect') as HTMLSelectElement
    expect(folderInput().value).toBe('C:\\GIS\\ModelA')
    expect(profileSelect().value).toBe('gis-default')

    // User picks a custom station folder and second profile.
    folderInput().value = 'D:\\StationShare'
    folderInput().dispatchEvent(new Event('input', { bubbles: true }))
    profileSelect().value = 'station-profile'
    profileSelect().dispatchEvent(new Event('change', { bubbles: true }))
    await settle()

    // Spurious same-model document.changed preserves folder and profile.
    emit('document.changed', { documentId: 'doc-a', documentTitle: 'ModelA.rvt' })
    await settle()
    expect(folderInput().value).toBe('D:\\StationShare')
    expect(profileSelect().value).toBe('station-profile')

    // Closing and reopening on the same model preserves folder and profile too.
    closeButton().click()
    await settle()
    cesiumRow().click()
    await settle()
    expect(folderInput().value).toBe('D:\\StationShare')
    expect(profileSelect().value).toBe('station-profile')

    // Switching to a different model resets folder and profile to Model B's defaults.
    bridge.documentKey = 'path:model-b'
    bridge.floorPlanProfiles = ['model-b-profile']
    bridge.lastOutputFolder = 'E:\\ModelB'
    bridge.lastHeightDatum = 'unknown'
    emit('document.changed', { documentId: 'doc-b', documentTitle: 'ModelB.rvt' })
    await settle()
    expect(folderInput().value).toBe('E:\\ModelB')
    expect(profileSelect().value).toBe('model-b-profile')
  })
})
