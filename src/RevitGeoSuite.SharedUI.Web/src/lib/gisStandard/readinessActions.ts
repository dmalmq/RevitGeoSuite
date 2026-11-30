import type { GisReadinessSummary, GisStandardInspectResponse } from '$lib/bridge/contracts.generated'
import { format } from '$lib/shell'

export type TranslateFn = (key: string, fallback?: string) => string
export type ReadinessMode = 'template' | 'project'
export type StandardPrimaryStep = 'prepareTemplate' | 'setup' | 'fix' | null

/** Counts QA schedule and view template steps described in prepareTemplateLines. */
export function countPrepareArtifacts(lines: string[]): { schedules: number; hasViewTemplate: boolean } {
  let schedules = 0
  let hasViewTemplate = false
  for (const line of lines) {
    if (/QA schedule/i.test(line)) schedules += 1
    else if (/view template/i.test(line)) hasViewTemplate = true
  }
  return { schedules, hasViewTemplate }
}

/**
 * Mode-aware label for the readiness preparation button:
 * - Template mode: "Prepare template" (テンプレートを準備)
 * - Project mode: names what it actually creates, e.g.
 *   "Create 3 schedules and the view template" (集計表 3 件とビューテンプレートを作成)
 */
export function prepareActionLabel(
  readiness: Pick<GisReadinessSummary, 'mode' | 'prepareTemplateLines' | 'canSetupModel'>,
  translate: TranslateFn
): string {
  if (readiness.mode === 'template') {
    return translate('GisStandard.Readiness.PrepareTemplate', 'Prepare template')
  }

  const { schedules, hasViewTemplate } = countPrepareArtifacts(readiness.prepareTemplateLines)
  if (schedules > 0 && hasViewTemplate) {
    return schedules === 1
      ? translate('GisStandard.Readiness.PrepareProject.BothOne', 'Create 1 schedule and the view template')
      : format(
          translate('GisStandard.Readiness.PrepareProject.Both', 'Create {0} schedules and the view template'),
          schedules
        )
  }
  if (schedules > 0) {
    return schedules === 1
      ? translate('GisStandard.Readiness.PrepareProject.ScheduleOne', 'Create 1 schedule')
      : format(translate('GisStandard.Readiness.PrepareProject.SchedulesOnly', 'Create {0} schedules'), schedules)
  }
  if (hasViewTemplate) {
    return translate('GisStandard.Readiness.PrepareProject.ViewTemplateOnly', 'Create the view template')
  }
  if (readiness.canSetupModel) {
    return translate('GisStandard.Setup.Title', 'Set up model')
  }
  return translate('GisStandard.Readiness.PrepareProject.Fallback', 'Create schedules and the view template')
}

export function preparePendingLabel(mode: ReadinessMode, translate: TranslateFn): string {
  return mode === 'template'
    ? translate('GisStandard.Readiness.PrepareTemplate.Pending', 'Preparing template')
    : translate('GisStandard.Readiness.PrepareProject.Pending', 'Creating schedules and view template')
}

export function prepareDoneLabel(mode: ReadinessMode, translate: TranslateFn): string {
  return mode === 'template'
    ? translate('GisStandard.Readiness.PrepareTemplate.Done', 'Template prepared')
    : translate('GisStandard.Readiness.PrepareProject.Done', 'Schedules and view template created')
}

/**
 * True when the readiness preparation action itself has work to show/run in the current mode.
 * In Template mode, any actionable template or setup step runs under "Prepare template".
 * In Project mode, require missing schedules or view template (`prepareTemplateLines.length > 0`);
 * if only model setup remains, fall through to the dedicated "Set up model" step instead.
 */
function hasPrepareStep(
  readiness: Pick<GisReadinessSummary, 'mode' | 'canPrepareTemplate' | 'prepareTemplateLines'> | null | undefined
): boolean {
  if (!readiness?.canPrepareTemplate) return false
  if (readiness.mode === 'template') return true
  return readiness.prepareTemplateLines.length > 0
}

/**
 * True when the readiness step above will already run "Set up model" in the same transaction,
 * so the "Set up model" card replaces its own button with "Included in the step above".
 */
export function isSetupIncludedInPrepare(
  model: Pick<GisStandardInspectResponse, 'readiness' | 'setupLines'> | null | undefined
): boolean {
  if (!model) return false
  return hasPrepareStep(model.readiness) && model.setupLines.length > 0
}

/**
 * Picks the single primary (pine) step on the Standard tab: the first step that is not done.
 */
export function primaryStandardStep(
  model: Pick<GisStandardInspectResponse, 'readiness' | 'setupLines' | 'fixBlocker' | 'proposals'> | null | undefined
): StandardPrimaryStep {
  if (!model) return null
  if (hasPrepareStep(model.readiness)) return 'prepareTemplate'
  if (model.setupLines.length > 0) return 'setup'
  if (!model.fixBlocker && model.proposals.length > 0) return 'fix'
  return null
}
