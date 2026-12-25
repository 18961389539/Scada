import type {
  QualityDispositionState,
  QualityInspection,
  QualityResult,
  QualityRevision,
  QualitySnCandidate,
  QualitySnTrace,
  QualityStandardState
} from '../../types'
import { tr } from '../../i18n'
import { formatTime } from '../../utils'

export const resultOptions: QualityResult[] = ['Passed', 'Failed', 'Rework', 'Scrap']
export const resultLabels: Record<QualityResult, string> = {
  Passed: tr('quality.resultPassed'),
  Failed: tr('quality.resultFailed'),
  Rework: tr('quality.resultRework'),
  Scrap: tr('quality.resultScrap')
}
export const dispositionOptions: QualityDispositionState[] = ['Pending', 'Rework', 'Scrap', 'Recheck', 'Closed']
export const dispositionLabels: Record<QualityDispositionState, string> = {
  Pending: tr('quality.statusPending'),
  Rework: tr('quality.statusRework'),
  Scrap: tr('quality.statusScrap'),
  Recheck: tr('quality.statusRecheck'),
  Closed: tr('quality.statusClosed')
}
export const standardStatuses: QualityStandardState[] = ['Draft', 'Active', 'Retired']
export const standardStatusLabels: Record<QualityStandardState, string> = {
  Draft: tr('quality.standardDraft'),
  Active: tr('quality.standardActive'),
  Retired: tr('quality.standardRetired')
}

export function formatPercent(value: number | null): string {
  return value == null ? '-' : `${(value * 100).toFixed(1)}%`
}

export function resultLabel(result: QualityResult): string {
  return resultLabels[result]
}

export function resultType(result: QualityResult): string {
  return result === 'Passed' ? 'success' : result === 'Failed' ? 'danger' : result === 'Rework' ? 'warning' : 'info'
}

export function dispositionLabel(status: QualityDispositionState): string {
  return dispositionLabels[status]
}

export function dispositionType(status: QualityDispositionState): string {
  return status === 'Closed' ? 'success' : status === 'Pending' ? 'danger' : status === 'Recheck' ? 'warning' : 'info'
}

export function standardStatusLabel(status: QualityStandardState): string {
  return standardStatusLabels[status]
}

export function standardStatusType(status: QualityStandardState): string {
  return status === 'Active' ? 'success' : status === 'Draft' ? 'info' : 'info'
}

export function itemPassed(row: {
  measuredValue: number | null
  nominal: number | null
  lowerTolerance: number | null
  upperTolerance: number | null
}): boolean {
  if (row.measuredValue == null || row.nominal == null) return true
  const min = row.nominal + (row.lowerTolerance ?? Number.NEGATIVE_INFINITY)
  const max = row.nominal + (row.upperTolerance ?? Number.POSITIVE_INFINITY)
  return row.measuredValue >= min && row.measuredValue <= max
}

export function isRevised(row: QualityInspection): boolean {
  return !!row.amendmentReason || (!!row.updatedTs && row.updatedTs > (row.createdTs || 0) && !row.deletedTs)
}

export function actionLabel(action: string): string {
  if (action === 'create') return tr('quality.actionCreate')
  if (action === 'update') return tr('quality.actionUpdate')
  if (action === 'delete') return tr('quality.actionDelete')
  return action
}

export function dispositionActionLabel(action: string): string {
  const labels: Record<string, string> = {
    open: tr('quality.actionOpen'),
    rework: tr('quality.actionRework'),
    'scrap-close': tr('quality.actionScrap'),
    'recheck-pass': tr('quality.actionRecheckPass'),
    'recheck-fail': tr('quality.actionRecheckFail'),
    close: tr('quality.actionClose')
  }
  return labels[action] ?? action
}

export function readField(obj: Record<string, unknown> | null, key: string): unknown {
  if (!obj) return undefined
  const found = Object.keys(obj).find(name => name.toLowerCase() === key.toLowerCase())
  return found ? obj[found] : undefined
}

export function diffValue(
  value: unknown,
  field: string,
  areaName: (id: number) => string
): string {
  if (value === null || value === undefined || value === '') return '-'
  if (field === 'result') return resultLabels[value as QualityResult] ?? String(value)
  if (field === 'ts' && typeof value === 'number') return formatTime(value)
  if (field === 'areaId' && typeof value === 'number') return areaName(value)
  return String(value)
}

// 区分「没有快照」与「快照损坏」：损坏时必须提示无法核对，不能把缺字段当成新增/删除。
export function parseSnapshotJson(raw?: string | null): { value: Record<string, unknown> | null; corrupt: boolean } {
  if (!raw) return { value: null, corrupt: false }
  try {
    const parsed = JSON.parse(raw)
    return {
      value: parsed && typeof parsed === 'object' ? parsed as Record<string, unknown> : null,
      corrupt: false
    }
  } catch {
    return { value: null, corrupt: true }
  }
}

export function revisionCorrupt(row: QualityRevision): boolean {
  return parseSnapshotJson(row.beforeJson).corrupt || parseSnapshotJson(row.afterJson).corrupt
}

export function diffRows(
  row: QualityRevision,
  areaName: (id: number) => string
): Array<{ field: string; before: string; after: string }> {
  const before = parseSnapshotJson(row.beforeJson)
  const after = parseSnapshotJson(row.afterJson)
  // 任一侧快照损坏时不做字段级对比，避免生成推测性的差异。
  if (before.corrupt || after.corrupt) return []
  if (!before.value && !after.value) return []
  const fields: Array<[string, string]> = [
    ['sn', tr('quality.sn')],
    ['batchNo', tr('quality.batchNo')],
    ['product', tr('quality.product')],
    ['areaId', tr('quality.area')],
    ['result', tr('quality.result')],
    ['defectCodeId', tr('quality.defectCode')],
    ['inspector', tr('quality.inspector')],
    ['ts', tr('quality.time')],
    ['note', tr('quality.note')],
    ['standardVersion', tr('quality.standardVersion')],
    ['matchSource', tr('quality.scanMatchSource')]
  ]
  return fields.flatMap(([key, label]) => {
    const oldValue = readField(before.value, key)
    const newValue = readField(after.value, key)
    if (JSON.stringify(oldValue ?? null) === JSON.stringify(newValue ?? null)) return []
    return [{
      field: label,
      before: diffValue(oldValue, key, areaName),
      after: diffValue(newValue, key, areaName)
    }]
  })
}

export function candidateKey(candidate: QualitySnCandidate): string {
  return `${candidate.source}-${candidate.bindingId ?? candidate.batchNo}-${candidate.product}-${candidate.areaId}`
}

export function traceStatusLabel(status: QualitySnTrace['finalStatus']): string {
  if (status === 'Released') return tr('quality.traceReleased')
  if (status === 'Rejected') return tr('quality.traceRejected')
  return tr('quality.tracePending')
}

export function traceKindLabel(kind: string): string {
  const labels: Record<string, string> = {
    first: tr('quality.traceKindFirst'),
    recheck: tr('quality.traceKindRecheck'),
    disposition_open: tr('quality.traceKindDispositionOpen'),
    rework: tr('quality.traceKindRework'),
    recheck_pass: tr('quality.traceKindRecheckPass'),
    recheck_fail: tr('quality.traceKindRecheckFail'),
    final_release: tr('quality.traceKindFinalRelease'),
    scrap: tr('quality.traceKindScrap')
  }
  return labels[kind] ?? kind
}

export function traceResultLabel(result: string): string {
  return resultLabels[result as QualityResult] ?? result
}

export function traceResultType(result: string): string {
  if (result === 'Passed') return 'success'
  if (result === 'Failed' || result === 'Scrap') return 'danger'
  if (result === 'Rework') return 'warning'
  return 'info'
}
