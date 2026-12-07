import { afterEach, describe, expect, it, vi } from 'vitest'

vi.mock('$lib/i18n', async (importOriginal) => {
  const real = await importOriginal<typeof import('$lib/i18n')>()
  const { readable } = await import('svelte/store')
  return { ...real, t: readable((key: string, fallback?: string) => fallback || key) }
})

import { flushSync, mount, unmount } from 'svelte'
import PreviewMap from '../PreviewMap.svelte'
import type { PreviewInitialStateResponse, PreviewViewPayload } from '$lib/bridge/contracts.generated'

const noop = () => {}

function previewState(): PreviewInitialStateResponse {
  return {
    views: [
      { id: 11, name: 'GF Plan - Concourse', displayName: 'GF Plan - Concourse [Level: Level 1]' },
      { id: 12, name: 'B1 Plan - Platform', displayName: 'B1 Plan - Platform [Level: Level -1]' },
      { id: 13, name: 'Roof', displayName: 'Roof [Level: Roof]' },
      { id: 14, name: 'Mezzanine Plan', displayName: 'Mezzanine Plan [Level: <no level>]' }
    ],
    supportedCategories: [],
    coordinateSummary: ''
  } as unknown as PreviewInitialStateResponse
}

function previewView(): PreviewViewPayload {
  return {
    viewId: 11,
    viewName: 'GF Plan - Concourse',
    levelName: 'Level 1',
    features: [],
    legend: [],
    quickSummary: ''
  } as unknown as PreviewViewPayload
}

describe('PreviewMap floor strip', () => {
  let instance: ReturnType<typeof mount> | undefined

  afterEach(() => {
    if (instance) unmount(instance)
    instance = undefined
    document.body.innerHTML = ''
  })

  it('leads each floor button with the Revit view name and shows the level name as the subtitle', () => {
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(PreviewMap, {
      target,
      props: {
        assignSelectedFeature: noop,
        busy: false,
        categoryOptions: () => [],
        didDrag: false,
        featureLabel: () => '',
        filteredFeatures: [],
        handleDoubleClick: noop,
        handlePointerDown: noop,
        handlePointerMove: noop,
        handlePointerUp: noop,
        handleWheel: noop,
        isDragging: false,
        leftPanelCollapsed: true,
        loadPreviewView: noop,
        overridesOnly: false,
        pathFor: () => '',
        points: () => '',
        previewSearch: '',
        previewState: previewState(),
        previewView: previewView(),
        resetZoom: noop,
        selectFeature: noop,
        selectFeatureFromKeyboard: noop,
        selectedCategory: '',
        selectedFeature: null,
        selectedFloorTypes: [],
        showDetail: true,
        showFixture: true,
        showLevel: true,
        showOpening: true,
        showUnit: true,
        unassignedOnly: false,
        viewBox: '0 0 1 1',
        viewBoxH: 1,
        viewBoxW: 1,
        viewBoxX: 0,
        viewBoxY: 0,
        warningsOnly: false,
        zoomIn: noop,
        zoomOut: noop,
        levelNames: new Map<number, string>([
          [11, 'Level 1'],
          [12, 'Level -1'],
          [13, 'Roof'],
          [14, '<no level>']
        ])
      }
    })
    flushSync()

    const buttons = Array.from(target.querySelectorAll<HTMLButtonElement>('[data-floor-strip] button'))
    expect(buttons).toHaveLength(4)

    const primary = buttons.map((button) => button.querySelector('[data-floor-view-name]')?.textContent)
    expect(primary).toEqual(['GF Plan - Concourse', 'B1 Plan - Platform', 'Roof', 'Mezzanine Plan'])

    const secondary = buttons.map((button) => button.querySelector('[data-floor-level-name]')?.textContent ?? null)
    // A level name that repeats the view name, or the placeholder of a view without a level,
    // gets no subtitle.
    expect(secondary).toEqual(['Level 1', 'Level -1', null, null])

    expect(buttons[0].getAttribute('aria-current')).toBe('true')
    expect(buttons[0].title).toBe('GF Plan - Concourse [Level: Level 1]')
  })
})
