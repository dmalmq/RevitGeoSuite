import { afterEach, describe, expect, it, vi } from 'vitest'

const lang = vi.hoisted(() => ({ set: (_: Record<string, string>) => {} }))
vi.mock('$lib/i18n', async (importOriginal) => {
  const real = await importOriginal<typeof import('$lib/i18n')>()
  const { derived, writable } = await import('svelte/store')
  const strings = writable<Record<string, string>>({})
  lang.set = strings.set
  return { ...real, t: derived(strings, ($s) => (key: string, fallback?: string) => $s[key] || fallback || key) }
})

import { flushSync, mount, unmount } from 'svelte'
import { parseUiLocalizer } from '$lib/bridge/mock/strings'
import uiLocalizerSource from '../../../../../../RevitGeoSuite.SharedUI/Localization/UiLocalizer.cs?raw'
import FeaturesSection from '../FeaturesSection.svelte'
import type { ExporterSettingsPayload } from '$lib/bridge/contracts.generated'

const tables = parseUiLocalizer(uiLocalizerSource)

function sampleSettings(): ExporterSettingsPayload {
  return {
    unit: true,
    detail: true,
    opening: true,
    level: true,
    fixture: false
  } as ExporterSettingsPayload
}

describe('FeaturesSection (rgs-25)', () => {
  let instance: ReturnType<typeof mount> | undefined

  afterEach(() => {
    if (instance) unmount(instance)
    instance = undefined
    lang.set({})
    document.body.innerHTML = ''
  })

  it('renders checkboxes with plain English labels, hints, and mono schema names instead of chips', () => {
    lang.set(tables.english)
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(FeaturesSection, {
      target,
      props: { featureError: '', settings: sampleSettings() }
    })
    flushSync()

    const checkboxes = Array.from(target.querySelectorAll<HTMLInputElement>('input[type="checkbox"]'))
    expect(checkboxes).toHaveLength(5)
    expect(target.querySelectorAll('button')).toHaveLength(0)

    expect(checkboxes.map((c) => c.checked)).toEqual([true, true, true, true, false])

    const text = target.textContent ?? ''
    expect(text).toContain('Units')
    expect(text).toContain('rooms and shops')
    expect(text).toContain('Details')
    expect(text).toContain('linework')
    expect(text).toContain('Openings')
    expect(text).toContain('doors and gates')
    expect(text).toContain('Levels')
    expect(text).toContain('Fixtures')
    expect(text).toContain('equipment')

    // Mono schema names remain visible as hints for GIS staff.
    const monoHints = Array.from(target.querySelectorAll('.font-mono')).map((el) => el.textContent?.trim())
    expect(monoHints).toEqual(['unit', 'detail', 'opening', 'level', 'fixture'])
  })

  it('renders plain Japanese labels and hints alongside the mono schema names', () => {
    lang.set(tables.japanese)
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(FeaturesSection, {
      target,
      props: { featureError: '', settings: sampleSettings() }
    })
    flushSync()

    const text = target.textContent ?? ''
    expect(text).toContain('ユニット')
    expect(text).toContain('部屋・店舗')
    expect(text).toContain('詳細線')
    expect(text).toContain('補助線・線分')
    expect(text).toContain('開口部')
    expect(text).toContain('ドア・改札')
    expect(text).toContain('レベル')
    expect(text).toContain('設備')
    expect(text).toContain('什器・設備')
  })

  it('toggles individual feature checkboxes', () => {
    lang.set(tables.english)
    const target = document.createElement('div')
    document.body.appendChild(target)
    instance = mount(FeaturesSection, {
      target,
      props: { featureError: '', settings: sampleSettings() }
    })
    flushSync()

    const checkboxes = Array.from(target.querySelectorAll<HTMLInputElement>('input[type="checkbox"]'))
    checkboxes[4].click()
    flushSync()
    expect(checkboxes[4].checked).toBe(true)

    checkboxes[0].click()
    flushSync()
    expect(checkboxes[0].checked).toBe(false)
  })
})
