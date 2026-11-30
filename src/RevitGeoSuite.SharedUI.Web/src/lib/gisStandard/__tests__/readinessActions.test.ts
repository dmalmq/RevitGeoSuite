import { describe, expect, it } from 'vitest'
import { parseUiLocalizer } from '$lib/bridge/mock/strings'
import uiLocalizerSource from '../../../../../RevitGeoSuite.SharedUI/Localization/UiLocalizer.cs?raw'
import { isSetupIncludedInPrepare, prepareActionLabel, primaryStandardStep } from '../readinessActions'

const tables = parseUiLocalizer(uiLocalizerSource)
const tEn = (key: string, fallback?: string) => tables.english[key] || fallback || key
const tJa = (key: string, fallback?: string) => tables.japanese[key] || fallback || key

const threeSchedulesAndView = [
  'Create QA schedule Kanizu GIS - Floors (gis_category, gis_restriction, category)',
  'Create QA schedule Kanizu GIS - Circulation (gis_kind, gis_direction, gis_levels_served)',
  'Create QA schedule Kanizu GIS - Doors (gis_door, gis_access_con)',
  'Create view template GIS Export'
]

describe('readinessActions (rgs-13)', () => {
  it('uses "Prepare template" in Template mode and names created items in Project mode (EN & JA)', () => {
    const templateReadiness = { mode: 'template', prepareTemplateLines: threeSchedulesAndView, canSetupModel: true }
    expect(prepareActionLabel(templateReadiness, tEn)).toBe('Prepare template')
    expect(prepareActionLabel(templateReadiness, tJa)).toBe('テンプレートを準備')

    const projectReadiness = { mode: 'project', prepareTemplateLines: threeSchedulesAndView, canSetupModel: false }
    expect(prepareActionLabel(projectReadiness, tEn)).toBe('Create 3 schedules and the view template')
    expect(prepareActionLabel(projectReadiness, tJa)).toBe('集計表 3 件とビューテンプレートを作成')

    const oneSchedule = {
      mode: 'project',
      prepareTemplateLines: [threeSchedulesAndView[0], threeSchedulesAndView[3]],
      canSetupModel: false
    }
    expect(prepareActionLabel(oneSchedule, tEn)).toBe('Create 1 schedule and the view template')
    expect(prepareActionLabel(oneSchedule, tJa)).toBe('集計表 1 件とビューテンプレートを作成')

    const schedulesOnly = {
      mode: 'project',
      prepareTemplateLines: threeSchedulesAndView.slice(0, 2),
      canSetupModel: false
    }
    expect(prepareActionLabel(schedulesOnly, tEn)).toBe('Create 2 schedules')
    expect(prepareActionLabel(schedulesOnly, tJa)).toBe('集計表 2 件を作成')

    const viewOnly = {
      mode: 'project',
      prepareTemplateLines: [threeSchedulesAndView[3]],
      canSetupModel: false
    }
    expect(prepareActionLabel(viewOnly, tEn)).toBe('Create the view template')
    expect(prepareActionLabel(viewOnly, tJa)).toBe('ビューテンプレートを作成')
  })

  it('marks Set up model as included above only when prepareTemplate actually has steps in the active mode', () => {
    expect(
      isSetupIncludedInPrepare({
        readiness: { mode: 'template', canPrepareTemplate: true, prepareTemplateLines: [] } as any,
        setupLines: ['Bind gis_category']
      })
    ).toBe(true)
    expect(
      isSetupIncludedInPrepare({
        readiness: { mode: 'project', canPrepareTemplate: true, prepareTemplateLines: threeSchedulesAndView } as any,
        setupLines: ['Bind gis_category']
      })
    ).toBe(true)
    // Project-mode setup-only: schedules & view template already exist, so setup is NOT covered above.
    expect(
      isSetupIncludedInPrepare({
        readiness: { mode: 'project', canPrepareTemplate: true, prepareTemplateLines: [] } as any,
        setupLines: ['Bind gis_category']
      })
    ).toBe(false)
    expect(
      isSetupIncludedInPrepare({
        readiness: { mode: 'project', canPrepareTemplate: true, prepareTemplateLines: threeSchedulesAndView } as any,
        setupLines: []
      })
    ).toBe(false)
    expect(
      isSetupIncludedInPrepare({
        readiness: { mode: 'template', canPrepareTemplate: false, prepareTemplateLines: [] } as any,
        setupLines: ['Bind gis_category']
      })
    ).toBe(false)
  })

  it('picks strictly one primary step — falling through to setup on Project-mode setup-only models', () => {
    const proposal = { floorTypeId: 1, floorTypeName: 'A', floorCount: 1, standardTypeName: 'B', gisCategory: 'walkway', gisRestriction: '', material: '', reason: 'exact', newName: '' }

    expect(
      primaryStandardStep({
        readiness: { mode: 'project', canPrepareTemplate: true, prepareTemplateLines: threeSchedulesAndView } as any,
        setupLines: ['Bind gis_category'],
        fixBlocker: '',
        proposals: [proposal]
      })
    ).toBe('prepareTemplate')

    // Project-mode setup-only: canPrepareTemplate is true in C# because canSetupModel is true,
    // but prepareTemplateLines is empty — must fall through to 'setup'.
    expect(
      primaryStandardStep({
        readiness: { mode: 'project', canPrepareTemplate: true, prepareTemplateLines: [] } as any,
        setupLines: ['Bind gis_category'],
        fixBlocker: '',
        proposals: [proposal]
      })
    ).toBe('setup')

    // Template-mode setup-only still runs under "Prepare template".
    expect(
      primaryStandardStep({
        readiness: { mode: 'template', canPrepareTemplate: true, prepareTemplateLines: [] } as any,
        setupLines: ['Bind gis_category'],
        fixBlocker: '',
        proposals: [proposal]
      })
    ).toBe('prepareTemplate')

    expect(
      primaryStandardStep({
        readiness: { mode: 'project', canPrepareTemplate: false, prepareTemplateLines: [] } as any,
        setupLines: ['Bind gis_category'],
        fixBlocker: '',
        proposals: [proposal]
      })
    ).toBe('setup')

    expect(
      primaryStandardStep({
        readiness: { mode: 'project', canPrepareTemplate: false, prepareTemplateLines: [] } as any,
        setupLines: [],
        fixBlocker: '',
        proposals: [proposal]
      })
    ).toBe('fix')

    expect(
      primaryStandardStep({
        readiness: { mode: 'project', canPrepareTemplate: false, prepareTemplateLines: [] } as any,
        setupLines: [],
        fixBlocker: '',
        proposals: []
      })
    ).toBeNull()
  })
})
