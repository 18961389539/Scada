import { http } from './http'

/** 只读 AI 故障诊断：报警前后上下文（/api/ai/field/alarm-context）与报警分析（/api/ai/diagnose/alarm）。 */

export interface AiDiagnosisTimeRange {
  from: number
  to: number
  anchorTs?: number | null
  shiftEndTs?: number | null
  shiftId?: number | null
  shiftName?: string | null
  windowMinutes?: number | null
  basis?: string | null
}

export interface AiDiagnosisDevice {
  id?: number | null
  name: string
  areaId?: number | null
  areaName?: string | null
  role: string
  online?: boolean | null
  lastPollTs?: number | null
  error?: string | null
}

export interface AiDiagnosisEvent {
  ts: number
  kind: string
  title: string
  detail?: string | null
  recordType?: string | null
  recordId?: string | null
  link?: string | null
}

export interface AiDiagnosisCheckCandidate {
  topic: string
  reason: string
  basis: string
  link?: string | null
  recordType?: string | null
  recordId?: string | null
}

export interface AiDiagnosisGap {
  kind: string
  detail: string
  from?: number | null
  to?: number | null
  tagId?: number | null
  lineId?: number | null
  eventId?: number | null
}

export interface AiDiagnosisRawLink {
  kind: string
  id: string
  label: string
  uiPath: string
  apiPath?: string | null
}

export interface AiDiagnosisReportLink {
  label: string
  uiPath: string
  apiPath?: string | null
}

export interface AiDiagnosisLinks {
  rawRecords: AiDiagnosisRawLink[]
  report?: AiDiagnosisReportLink | null
  handoverDraft?: Record<string, unknown> | null
}

export interface AiDiagnosisQuality {
  status: string
  summary: string
  gapCount: number
}

export interface AiAlarmContextItem {
  id: number
  isPrimary: boolean
  tagId?: number | null
  tagName?: string | null
  deviceId?: number | null
  deviceName?: string | null
  message: string
  level: string
  state: string
  value: number
  startTs: number
  endTs?: number | null
  ackTs?: number | null
  ackUser?: string | null
  endReason?: string | null
  shelved: boolean
  suppressed: boolean
  simulated: boolean
  ruleId?: number | null
  cause?: string | null
  action?: string | null
  uiPath: string
  apiPath: string
}

export interface AiAlarmContextSignal {
  tagId: number
  name: string
  unit?: string | null
  isPrimary: boolean
  samples: number
  goodSamples: number
  badSamples: number
  simulatedSamples: number
  firstTs?: number | null
  lastTs?: number | null
  min?: number | null
  max?: number | null
  firstValue?: number | null
  lastValue?: number | null
  hasData: boolean
  qualityGaps: AiDiagnosisGap[]
  uiPath: string
  apiPath: string
}

export interface AiAlarmContextAnswer {
  diagnosis: string
  question: string
  dataAsOf: number
  timeRange: AiDiagnosisTimeRange
  answer: {
    hasAnswer: boolean
    summary: string
    alarm: AiAlarmContextItem
    windowMinutes: number
  }
  devices: AiDiagnosisDevice[]
  relatedAlarms: AiAlarmContextItem[]
  signals: AiAlarmContextSignal[]
  verifiedSequence: AiDiagnosisEvent[]
  checkCandidates: AiDiagnosisCheckCandidate[]
  quality: AiDiagnosisQuality
  gaps: AiDiagnosisGap[]
  links: AiDiagnosisLinks
}

export interface AiFaultDiagnosisRecordRef {
  recordType: string
  recordId: string
  ts?: number | null
  label?: string | null
  uiPath?: string | null
  apiPath?: string | null
}

export interface AiFaultDiagnosisEvidence {
  id: string
  statement: string
  metric?: string | null
  value?: number | null
  unit?: string | null
  recordType?: string | null
  recordId?: string | null
  ts?: number | null
  uiPath?: string | null
  apiPath?: string | null
  metrics?: Record<string, number> | null
  records?: AiFaultDiagnosisRecordRef[] | null
  note?: string | null
}

export interface AiFaultDiagnosisFinding {
  code: string
  severity: string
  title: string
  detail: string
  evidenceIds: string[]
}

export interface AiFaultDiagnosisCause {
  rank: number
  cause: string
  basis: string
  confidence: string
  evidenceIds: string[]
  caveat?: string | null
  code?: string | null
}

export interface AiFaultDiagnosisConfirmation {
  item: string
  reason: string
  evidenceIds: string[]
  uiPath?: string | null
}

export interface AiFaultDiagnosisCheckStep {
  order: number
  action: string
  purpose: string
  evidenceIds: string[]
  target?: string | null
}

export interface AiFaultDiagnosisSource {
  name: string
  kind: string
  from: number
  to: number
  recordCount: number
  table?: string | null
  apiPath?: string | null
  note?: string | null
}

export interface AiDiagnosisHistoricalCase {
  caseId: string
  kind: string
  actualRootCauseCode: string
  actualRootCause: string
  solution: string
  repairMinutes: number
  recurrenceCount: number
  recordedTs: number
}

export interface AiFaultDiagnosisReport {
  diagnosis: string
  title: string
  question: string
  verdict: string
  canDetermine: boolean
  summary: string
  dataAsOf: number
  timeRange: AiDiagnosisTimeRange
  sectionOrder: string[]
  findings: AiFaultDiagnosisFinding[]
  evidence: AiFaultDiagnosisEvidence[]
  possibleCauses: AiFaultDiagnosisCause[]
  confirmations: AiFaultDiagnosisConfirmation[]
  checkSteps: AiFaultDiagnosisCheckStep[]
  dataSources: AiFaultDiagnosisSource[]
  gaps: AiDiagnosisGap[]
  devices: AiDiagnosisDevice[]
  verifiedSequence: AiDiagnosisEvent[]
  rawRecords: AiDiagnosisRawLink[]
  links: AiDiagnosisReportLink[]
  historicalCases?: AiDiagnosisHistoricalCase[] | null
}

export const aiDiagnosisApi = {
  alarmContext: async (alarmId: number, windowMinutes = 10, signal?: AbortSignal) =>
    (await http.get<AiAlarmContextAnswer>('/ai/field/alarm-context', { params: { alarmId, windowMinutes }, signal })).data,
  alarmDiagnosis: async (params: { deviceId: number; areaId?: number | null; from?: number; to?: number; top?: number }, signal?: AbortSignal) =>
    (await http.get<AiFaultDiagnosisReport>('/ai/diagnose/alarm', {
      params: { deviceId: params.deviceId, areaId: params.areaId ?? undefined, from: params.from, to: params.to, top: params.top ?? 5 },
      signal
    })).data,
  diagnose: async (kind: string, params?: Record<string, string | number | undefined>, signal?: AbortSignal) =>
    (await http.get<AiFaultDiagnosisReport>(`/ai/diagnose/${kind}`, { params, signal })).data
}