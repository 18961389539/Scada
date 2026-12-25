import type {
  CalcJob,
  CalcJobInfo,
  CalcJobInput,
  CalcJobKind,
  CalcResetPeriod,
  CalcTrigger,
  ScriptLibrary
} from '../../api/calcJobs'
import { tr } from '../../i18n'
import { formatValue } from '../../utils'
import type { Device, Tag } from '../../types'

export const isScript = (kind: CalcJobKind): boolean => kind === 'Script' || kind === 'CSharp'

export const kindLabels: Record<CalcJobKind, string> = {
  Accumulator: tr('calcJobsView.accumulator'),
  RunHours: tr('calcJobsView.runningHours'),
  Energy: tr('calcJobsView.energyIntegration'),
  Script: tr('calcJobsView.restrictedScript'),
  CSharp: tr('calcJobsView.csharpKind')
}

export const resetLabels: Record<CalcResetPeriod, string> = {
  None: tr('calcJobsView.noReset'),
  Shift: tr('calcJobsView.perShift'),
  Day: tr('calcJobsView.daily'),
  Month: tr('calcJobsView.monthly')
}

export const bandLabels: Record<string, string> = {
  sharp: tr('calcJobsView.peak'),
  peak: tr('calcJobsView.high'),
  flat: tr('calcJobsView.flat'),
  valley: tr('calcJobsView.valley')
}

export const kindHelp: Record<CalcJobKind, string> = {
  Accumulator: tr('calcJobsView.pulseAccumulatesCountDifferencesWraps'),
  RunHours: tr('calcJobsView.inputAboveThresholdCountsAs'),
  Energy: tr('calcJobsView.powerIntegratedTrapezoidallyIntoEnergy'),
  Script: '',
  CSharp: ''
}

export const scriptLimits = tr('calcJobsView.text100kSteps50Ms')
export const triggerOptions: CalcTrigger[] = ['Periodic', 'OnChange', 'OnAlarm', 'OnStartup']
export const triggerLabel = (item: CalcTrigger): string => tr(`designReview2.scriptTrigger${item}`)
export const previewQualities = ['Good', 'Bad', 'Uncertain', 'CommFailure', 'Stale']

export function resolveToken(token: string, tags: Tag[], devices: Device[]): number | null {
  const text = token.trim()
  if (!text) return null
  if (text.includes('/')) {
    const slash = text.indexOf('/')
    const device = devices.find(item => item.name === text.slice(0, slash))
    return tags.find(item => item.name === text.slice(slash + 1) && item.deviceId === device?.id)?.id ?? null
  }
  const numeric = text.startsWith('#') ? text.slice(1) : text
  if (/^\d+$/.test(numeric)) {
    const id = Number(numeric)
    if (tags.some(item => item.id === id)) return id
    if (!text.startsWith('#')) {
      const named = tags.filter(item => item.name === text)
      if (named.length === 1) return named[0]!.id
    }
    return null
  }
  if (text.startsWith('@')) return tags.find(item => item.deviceId == null && item.name === text.slice(1))?.id ?? null
  const named = tags.filter(item => item.name === text)
  return named.length === 1 ? named[0]!.id : null
}

export function tokenFor(id: number, tags: Tag[], devices: Device[]): string {
  const tag = tags.find(item => item.id === id)
  if (!tag) return `#${id}`
  if (tags.filter(item => item.name === tag.name).length === 1) return tag.name
  const device = devices.find(item => item.id === tag.deviceId)
  return device ? `${device.name}/${tag.name}` : `#${tag.id}`
}

export function tagIdsFromText(text: string, tags: Tag[], devices: Device[]): number[] {
  return text.split(/[,;\s]+/).map(token => resolveToken(token, tags, devices))
    .filter((id): id is number => id != null)
}

export function tokenSet(text: string, resolve: (token: string) => number | null): string {
  return text.split(/[,;\s]+/).map(item => item.trim()).filter(Boolean).map(token => {
    const id = resolve(token)
    return id == null ? token : `#${id}`
  }).sort().join(',')
}

export function nameSet(text: string): string {
  return text.split(/[,;\s]+/).map(item => item.trim()).filter(Boolean).sort().join(',')
}

export type ScriptReleaseFields = Pick<CalcJob,
  'script' | 'publishedScript' | 'readTags' | 'publishedReadTags' | 'writeTags' | 'publishedWriteTags'
  | 'historyWindowSec' | 'publishedHistoryWindowSec' | 'alarmSnapshot' | 'publishedAlarmSnapshot'
  | 'libraries' | 'publishedLibraries' | 'trigger' | 'publishedTrigger'
  | 'intervalMs' | 'publishedIntervalMs' | 'changeDeadband' | 'publishedChangeDeadband'
  | 'changeCooldownMs' | 'publishedChangeCooldownMs' | 'alarmMinLevel' | 'publishedAlarmMinLevel'
  | 'alarmOnRaise' | 'publishedAlarmOnRaise' | 'alarmOnAck' | 'publishedAlarmOnAck'
  | 'alarmOnRecover' | 'publishedAlarmOnRecover' | 'publishedRevision'>

export function hasScriptDrift(job: ScriptReleaseFields, resolve: (token: string) => number | null): boolean {
  return job.publishedRevision > 0 && (
    job.script !== job.publishedScript
    || tokenSet(job.readTags, resolve) !== tokenSet(job.publishedReadTags, resolve)
    || tokenSet(job.writeTags, resolve) !== tokenSet(job.publishedWriteTags, resolve)
    || job.historyWindowSec !== job.publishedHistoryWindowSec
    || job.alarmSnapshot !== job.publishedAlarmSnapshot
    || nameSet(job.libraries) !== nameSet(job.publishedLibraries)
    || job.trigger !== job.publishedTrigger
    || job.intervalMs !== job.publishedIntervalMs
    || job.changeDeadband !== job.publishedChangeDeadband
    || job.changeCooldownMs !== job.publishedChangeCooldownMs
    || job.alarmMinLevel !== job.publishedAlarmMinLevel
    || job.alarmOnRaise !== job.publishedAlarmOnRaise
    || job.alarmOnAck !== job.publishedAlarmOnAck
    || job.alarmOnRecover !== job.publishedAlarmOnRecover
  )
}

export function jobSubtitle(
  job: CalcJob,
  areaName: (id: number) => string,
  resolve: (token: string) => number | null
): { text: string; warn: boolean } {
  const kind = kindLabels[job.kind]
  const area = areaName(job.areaId)
  if (!isScript(job.kind)) return { text: tr('calcJobsView.revision', [kind, area, job.revision]), warn: false }
  if (!job.publishedRevision) return { text: tr('calcJobsView.versionUnpublished', [kind, area]), warn: true }
  if (hasScriptDrift(job, resolve)) {
    return { text: tr('calcJobsView.versionRunningDraft', [kind, area, job.publishedRevision, job.revision]), warn: true }
  }
  return { text: tr('calcJobsView.versionRunning', [kind, area, job.publishedRevision]), warn: false }
}

export function durationText(sec: number): string {
  if (sec < 60) return `${Math.round(sec)}s`
  if (sec < 3600) return `${Math.round(sec / 60)}min`
  return `${(sec / 3600).toFixed(1)}h`
}

export function qualityNote(row: CalcJobInfo): { text: string; type: 'success' | 'warning' | 'danger'; lastTs: number | null } | null {
  const status = row.status
  if (!status || isScript(row.job.kind)) return null
  const hold = status.holdSec ?? 0
  const zero = status.zeroSec ?? 0
  const skip = status.skipSec ?? 0
  const lastTs = status.lastGoodInputTs ?? null
  if (hold <= 0 && zero <= 0 && skip <= 0) return { text: tr('calcJobsView.measured'), type: 'success', lastTs }
  const parts: string[] = []
  if (hold > 0) parts.push(tr('calcJobsView.heldFor', [durationText(hold)]))
  if (zero > 0) parts.push(tr('calcJobsView.zeroedFor', [durationText(zero)]))
  if (skip > 0) parts.push(tr('calcJobsView.skippedFor', [durationText(skip)]))
  return { text: parts.join(' · '), type: skip > 0 ? 'danger' : 'warning', lastTs }
}

export function lineDiff(before: string, after: string): { kind: 'eq' | 'del' | 'add'; text: string }[] {
  const left = before.split('\n')
  const right = after.split('\n')
  if (left.length * right.length > 250_000) {
    return [
      ...left.map(text => ({ kind: 'del' as const, text })),
      ...right.map(text => ({ kind: 'add' as const, text }))
    ]
  }
  const scores = Array.from({ length: left.length + 1 }, () => new Array<number>(right.length + 1).fill(0))
  for (let row = left.length - 1; row >= 0; row--) {
    for (let column = right.length - 1; column >= 0; column--) {
      scores[row]![column] = left[row] === right[column]
        ? scores[row + 1]![column + 1]! + 1
        : Math.max(scores[row + 1]![column]!, scores[row]![column + 1]!)
    }
  }
  const lines: { kind: 'eq' | 'del' | 'add'; text: string }[] = []
  let row = 0
  let column = 0
  while (row < left.length && column < right.length) {
    if (left[row] === right[column]) {
      lines.push({ kind: 'eq', text: left[row]! })
      row++
      column++
    } else if (scores[row + 1]![column]! >= scores[row]![column + 1]!) {
      lines.push({ kind: 'del', text: left[row++]! })
    } else {
      lines.push({ kind: 'add', text: right[column++]! })
    }
  }
  while (row < left.length) lines.push({ kind: 'del', text: left[row++]! })
  while (column < right.length) lines.push({ kind: 'add', text: right[column++]! })
  return lines
}

export function localFunctions(source: string): { name: string; signature: string }[] {
  const code = source.replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/\/\/.*$/gm, '').replace(/"(?:\\.|[^"\\])*"/g, '""')
  const skip = new Set(['if', 'while', 'for', 'foreach', 'switch', 'catch', 'using', 'lock', 'fixed', 'when'])
  const result: { name: string; signature: string }[] = []
  for (const match of code.matchAll(/(?:^|[\n;{}])\s*(?:async\s+)?(?:[\w.?\[\],<>]+\s+)+([A-Za-z_]\w*)\s*\(([^)]*)\)\s*(?:=>|\{)/g)) {
    const name = match[1]
    if (!name || skip.has(name) || result.some(item => item.name === name)) continue
    result.push({ name, signature: `${name}(${match[2]!.trim()})` })
    if (result.length >= 40) break
  }
  return result
}

export function libraryFunctionHints(items: { name: string; source: string }[]): { name: string; detail: string }[] {
  const result: { name: string; detail: string }[] = []
  for (const item of items) {
    for (const fn of localFunctions(item.source)) {
      if (result.some(existing => existing.name === fn.name)) continue
      result.push({ name: fn.name, detail: `${item.name}: ${fn.signature}` })
    }
  }
  return result
}

export function snapshotText(json: string): string {
  try {
    return Object.entries(JSON.parse(json) as Record<string, number>)
      .map(([key, value]) => `${key}=${formatValue(value)}`).join('  ')
  } catch {
    return json
  }
}

export function parseCheckValues(json: string): Record<string, number> {
  try {
    return JSON.parse(json) as Record<string, number>
  } catch {
    return {}
  }
}

export function describeTagIds(ids: string, tags: Tag[]): string {
  const token = (id: number): string => {
    const tag = tags.find(item => item.id === id)
    if (!tag) return String(id)
    return tags.some(item => item.id !== id && item.name === tag.name) ? `#${id}` : tag.name
  }
  return ids.split(',').map(part => part.trim()).filter(Boolean)
    .map(part => (/^\d+$/.test(part) ? token(Number(part)) : part)).join(', ')
}

export function createEmptyCalcJobInput(): CalcJobInput {
  return {
    name: '',
    kind: 'Accumulator',
    enabled: true,
    areaId: 1,
    intervalMs: 1000,
    revision: 0,
    inputTagId: null,
    mode: 'Pulse',
    factor: 1,
    counterMax: null,
    maxDelta: null,
    badQuality: 'Hold',
    maxGapSec: 60,
    runThreshold: 0.5,
    maintenanceHours: null,
    resetPeriod: 'Day',
    shiftStarts: '08:00,20:00',
    touJson: '[]',
    script: '',
    readTags: '',
    writeTags: '',
    unit: '',
    trigger: 'Periodic',
    changeDeadband: 0,
    changeCooldownMs: 1000,
    alarmMinLevel: 'Info',
    alarmOnRaise: true,
    alarmOnAck: false,
    alarmOnRecover: false,
    historyWindowSec: 0,
    alarmSnapshot: false,
    libraries: '',
    publishedLibraries: '',
    publishedLibrarySource: '',
    publishedScript: '',
    publishedReadTags: '',
    publishedWriteTags: '',
    publishedHistoryWindowSec: 0,
    publishedAlarmSnapshot: false,
    publishedRevision: 0,
    publishedTrigger: 'Periodic',
    publishedIntervalMs: 1000,
    publishedChangeDeadband: 0,
    publishedChangeCooldownMs: 1000,
    publishedAlarmMinLevel: 'Info',
    publishedAlarmOnRaise: true,
    publishedAlarmOnAck: false,
    publishedAlarmOnRecover: false
  }
}

export function publishedLibraryBundle(
  form: CalcJobInput,
  libraries: ScriptLibrary[]
): string {
  const names = form.publishedLibraries.split(/[,;\s]+/).map(item => item.trim()).filter(Boolean)
  return names.map(name => libraries.find(item => item.name === name)?.publishedSource ?? '\0').join('\n')
}
