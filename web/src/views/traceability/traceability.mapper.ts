import type {
  TraceabilityAttempt,
  TraceabilityCurvePoint,
  TraceabilityDiagnosisFact,
  TraceabilityFailureKind,
  TraceabilityHistoryEvent,
  TraceabilityHistoryPage,
  TraceabilityHistoryResponse,
  TraceabilityInspectionItemView,
  TraceabilityJob,
  TraceabilityOutcome,
  SnSource
} from '../../api/traceability'
import { tr } from '../../i18n'
import { formatTime } from '../../utils'
import type {
  RecordConditions,
  ScanStateView,
  TagType
} from './traceability.types'

export function formatNumber(value: number | null | undefined): string {
  if (value == null || !Number.isFinite(value)) return '-'
  if (Number.isInteger(value)) return String(value)
  return value.toFixed(4).replace(/0+$/, '').replace(/\.$/, '')
}

export const outcomeLabel = (outcome: TraceabilityOutcome): string => tr(`ux.trace.outcomes.${outcome}`)
export const outcomeType = (outcome?: TraceabilityOutcome | null): TagType =>
  outcome === 'Passed' ? 'success' : outcome === 'Failed' ? 'danger' : outcome === 'Unknown' ? 'warning' : 'info'
export const historyOutcomeLabel = (outcome: TraceabilityOutcome): string => tr(`traceability.historyOutcomes.${outcome}`)
export const runKindLabel = (kind: string): string => tr(`traceability.runKinds.${kind}`)
export const attemptKindLabel = (kind?: string): string => tr(`traceability.attemptKinds.${kind || 'Capture'}`)
export const manualSourceLabel = (source: string): string => tr(`traceability.manualSources.${source}`)
export const shortId = (id: string): string => id.replace(/-/g, '').slice(0, 8)
export const failureKindLabel = (kind: TraceabilityFailureKind): string => tr(`traceability.failureKinds.${kind}`)
export const stateLabel = (state: string): string => tr(`traceability.states.${state}`)
export const sourceLabel = (source: SnSource): string =>
  tr(`traceability.${({ Plc: 'plc', WebScan: 'webScan', Tcp: 'tcp', Serial: 'serial' })[source]}`)
export const isScanner = (source?: SnSource | null): boolean => source === 'Tcp' || source === 'Serial'
export const scannerStateLabel = (state?: string): string => tr(`traceability.scannerStates.${state || 'stopped'}`)

export const failureTagType = (row: TraceabilityAttempt): TagType =>
  row.awaitingPlc ? 'warning' : row.failureKind === 'Duplicate' ? 'danger' : row.failureKind === 'MissingSn' ? 'warning' : 'info'

export const historyEventType = (event: Pick<TraceabilityHistoryEvent, 'type'>): TagType =>
  event.type === 'captureFailure' ? 'danger' : event.type === 'disposition' ? 'warning' : 'info'

export function diagnosisToneFor(state?: string | null): TagType {
  switch (state) {
    case 'RecordFound': return 'success'
    case 'SavedAwaitingPlc':
    case 'ScanReceivedNotTriggered':
    case 'HistoryOnly':
    case 'ScanWithoutCapture': return 'warning'
    case 'DuplicateBlocked':
    case 'CaptureFailed': return 'danger'
    default: return 'info'
  }
}

export function diagnosisFactType(fact: TraceabilityDiagnosisFact): TagType {
  if (fact.kind === 'capture') return fact.state === 'Acknowledged' ? 'success' : 'warning'
  if (fact.kind === 'captureFailure') return fact.state === 'AwaitingPlc' ? 'warning' : 'danger'
  return fact.outcome === 'Passed' ? 'success' : fact.outcome === 'Failed' ? 'danger' : 'warning'
}

export function diagnosisFactLabel(fact: TraceabilityDiagnosisFact): string {
  if (fact.kind === 'capture') return tr(`traceability.factStates.capture.${fact.state}`)
  if (fact.kind === 'captureFailure') return tr(`traceability.factStates.captureFailure.${fact.state}`)
  if (fact.kind === 'inspection') return tr('traceability.factInspection', [historyOutcomeLabel(fact.outcome ?? 'Unknown')])
  if (fact.kind === 'manual') return tr('traceability.factManual', [historyOutcomeLabel(fact.outcome ?? 'NotEvaluated')])
  return fact.title ?? fact.state
}

export function diagnosisTitleFor(state?: string | null): string {
  return state ? tr(`traceability.diagnosisStates.${state}`) : ''
}

export const outcomeStatusLabel = (value?: string | null): string =>
  tr(`traceability.outcomeStatuses.${value || 'Unknown'}`)

export const outcomeTagType = (value?: string | null): TagType => {
  if (value === 'Passed') return 'success'
  if (value === 'Failed' || value === 'Scrap') return 'danger'
  if (value === 'Rework' || value === 'Pending' || value === 'NotEvaluated' || value === 'Unknown') return 'warning'
  return 'info'
}

export const operatorRoleLabel = (role: string): string => {
  const key = `traceability.operatorRoles.${role}`
  const label = tr(key)
  return label === key ? tr('traceability.operatorRoles.other') : label
}

export const reworkTypeLabel = (type: string): string => {
  const key = `traceability.reworkTypes.${type}`
  const label = tr(key)
  return label === key ? type : label
}

export const visionSourceLabel = (source: string): string =>
  source === 'Capture' ? tr('traceability.visionSourceCapture') : tr('traceability.visionSourceInspection')

export function toleranceText(item: TraceabilityInspectionItemView): string {
  const lower = item.lowerTolerance
  const upper = item.upperTolerance
  if (lower == null && upper == null) return '-'
  if (lower != null && upper != null) return `${formatNumber(lower)} ~ ${formatNumber(upper)}`
  return lower != null ? `≥ ${formatNumber(lower)}` : `≤ ${formatNumber(upper)}`
}

export function curvePath(points: TraceabilityCurvePoint[]): string {
  if (!points.length) return ''
  const values = points.map(point => point.value)
  const min = Math.min(...values)
  const max = Math.max(...values)
  const span = max - min || 1
  return points.map((point, index) => {
    const x = points.length === 1 ? 120 : index * 240 / (points.length - 1)
    const y = 54 - ((point.value - min) / span) * 46
    return `${index === 0 ? 'M' : 'L'}${x.toFixed(1)},${y.toFixed(1)}`
  }).join(' ')
}

export function buildResultContext(
  result: { conditions: RecordConditions; jobName: string; generatedAt: number } | null,
  page: number,
  total: number
): string {
  if (!result) return ''
  const { sn, cycleNo, from, to, outcome } = result.conditions
  const time = from == null || to == null ? tr('traceQueryReview.allTime') : `${formatTime(from)} ~ ${formatTime(to)}`
  const snLabel = sn ?? tr('traceQueryReview.allSn')
  return tr('traceQueryReview.resultContext', [
    cycleNo ? `${snLabel} · ${cycleNo}` : snLabel,
    result.jobName,
    outcome ? outcomeLabel(outcome) : tr('ux.trace.allOutcomes'),
    time,
    page,
    total,
    formatTime(result.generatedAt)
  ])
}

export function mergeHistoryEvents(
  currentEvents: TraceabilityHistoryEvent[],
  olderEvents: TraceabilityHistoryEvent[]
): TraceabilityHistoryEvent[] {
  const seen = new Set(currentEvents.map(event => event.eventKey))
  const older = olderEvents.filter(event => {
    if (seen.has(event.eventKey)) return false
    seen.add(event.eventKey)
    return true
  })
  return [...older, ...currentEvents]
}

export function mergeHistoryPage(
  current: TraceabilityHistoryResponse,
  older: { page: TraceabilityHistoryPage; events: TraceabilityHistoryEvent[] }
): TraceabilityHistoryResponse {
  return { ...current, ...older, events: mergeHistoryEvents(current.events, older.events) }
}

export function historyRangeOf(history?: TraceabilityHistoryResponse | null): { start: number; end: number } | null {
  const events = history?.events ?? []
  if (!events.length) return null
  return { start: events[0]!.ts, end: events[events.length - 1]!.ts }
}

export function pendingSnOf(job: TraceabilityJob | undefined | null, now: number): string | null {
  const expires = job?.status.scanExpiresTs
  return expires != null && expires > now ? job?.status.pendingSn ?? null : null
}

export function scanStateOf(job: TraceabilityJob | undefined | null): ScanStateView {
  const state = job?.status.state ?? 'idle'
  const fallback: ScanStateView = {
    title: tr('traceability.scanStates.idle.title'),
    hint: tr('traceability.scanStates.idle.hint'),
    badge: tr('traceability.scanStates.idle.badge'),
    tagType: 'info',
    tone: 'idle'
  }
  const map: Record<string, ScanStateView> = {
    idle: fallback,
    ready: { title: tr('traceability.scanStates.ready.title'), hint: tr('traceability.scanStates.ready.hint'), badge: tr('traceability.scanStates.ready.badge'), tagType: 'primary', tone: 'ready' },
    capturing: { title: tr('traceability.scanStates.capturing.title'), hint: tr('traceability.scanStates.capturing.hint'), badge: tr('traceability.scanStates.capturing.badge'), tagType: 'warning', tone: 'active' },
    awaitingReply: { title: tr('traceability.scanStates.awaitingReply.title'), hint: tr('traceability.scanStates.awaitingReply.hint'), badge: tr('traceability.scanStates.awaitingReply.badge'), tagType: 'warning', tone: 'active' },
    completed: { title: tr('traceability.scanStates.completed.title'), hint: tr('traceability.scanStates.completed.hint'), badge: tr('traceability.scanStates.completed.badge'), tagType: 'success', tone: 'success' },
    failed: { title: tr('traceability.scanStates.failed.title'), hint: tr('traceability.scanStates.failed.hint'), badge: tr('traceability.scanStates.failed.badge'), tagType: 'danger', tone: 'danger' },
    error: { title: tr('traceability.scanStates.error.title'), hint: tr('traceability.scanStates.error.hint'), badge: tr('traceability.scanStates.error.badge'), tagType: 'danger', tone: 'danger' },
    offline: { title: tr('traceability.scanStates.offline.title'), hint: tr('traceability.scanStates.offline.hint'), badge: tr('traceability.scanStates.offline.badge'), tagType: 'warning', tone: 'warning' }
  }
  return map[state] ?? fallback
}

export function remainingTextOf(expires: number | null | undefined, pendingSn: string | null, now: number): string {
  if (!pendingSn || expires == null) return '-'
  const remain = Math.max(0, expires - now)
  if (remain <= 0) return tr('traceability.expired')
  const seconds = Math.ceil(remain / 1000)
  return `${String(Math.floor(seconds / 60)).padStart(2, '0')}:${String(seconds % 60).padStart(2, '0')}`
}

export const TRACE_PROTOCOLS = [
  'ModbusTcp', 'ModbusRtu', 'ModbusAscii', 'ModbusRtuOverTcp', 'SiemensS7',
  'MitsubishiMc', 'OmronFins', 'EtherNetIp', 'Inovance', 'Xinje', 'Delta'
]

export function traceBlock(device: { id: number; protocol: string; gatewayId?: number | null }): string {
  if (TRACE_PROTOCOLS.includes(device.protocol)) return ''
  return tr('traceability.blocked', [
    device.id,
    device.protocol,
    device.gatewayId ? tr('traceability.viaGateway', [device.gatewayId]) : ''
  ])
}

export function traceLabel(device: { id: number; name: string; protocol: string; gatewayId?: number | null }): string {
  const block = traceBlock(device)
  return block
    ? `${device.name}（${tr('traceability.collectible')}）— ${block}`
    : `${device.name}（${tr('traceability.traceable')}）`
}
