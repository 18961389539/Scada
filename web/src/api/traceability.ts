import type { components } from './contract'
import { http } from './http'

export type SnSource = 'Plc' | 'WebScan' | 'Tcp' | 'Serial'
export type SnFormat = 'Numeric' | 'AsciiLowByteFirst' | 'AsciiHighByteFirst'
export type TraceabilityRunKind = 'Normal' | 'Rework' | 'Retest'
export type TraceabilityAttemptKind = 'Capture' | 'Retry' | 'ReplyRetry' | 'Rework' | 'Retest'
export type TraceabilityFailureKind = 'None' | 'MissingSn' | 'Duplicate' | 'ReadFailed' | 'AwaitingPlc' | 'PersistenceFailed' | 'Interrupted' | 'Other'
export interface TraceabilityScannerOptions {
  tcpMode: 'Client' | 'Server'; host: string; port: number; serialPort: string; baudRate: number
  dataBits: number; parity: 'None' | 'Odd' | 'Even'; stopBits: 'One' | 'Two'
  terminator: 'CrLf' | 'Lf' | 'Cr'; encoding: 'Utf8' | 'Ascii'; allowedSources?: string[]
}
export type TraceabilityOutcome = NonNullable<components['schemas']['TraceabilityOutcome']>
export interface TraceabilityField { name: string; tagId: number; outcomeMapping?: { passValue: number; failValue: number } | null }
export interface TraceabilityStatus {
  jobId: number; state: string; pendingSn: string | null; scanExpiresTs: number | null; reply: number | null; error: string | null
  runKind?: TraceabilityRunKind; originalRecordId?: number | null; cycleNo?: string | null; rawSn?: string | null
}
export interface TraceabilityJobInput {
  name: string; enabled: boolean; triggerTagId: number; cycleTagId?: number | null; snSource: SnSource; snFormat: SnFormat
  snTagIds: number[]; fields: TraceabilityField[]; scanExpirySeconds: number; revision: number; scanner: TraceabilityScannerOptions
  duplicateCheckEnabled: boolean; duplicateCheckWindowDays: number
}
export interface TraceabilityJob extends TraceabilityJobInput {
  id: number; canConfigure: boolean; canScan: boolean; status: TraceabilityStatus; scannerStatus: { state: string; error: string | null }; warning?: string | null
}
export interface TraceabilityRecord {
  id: number; jobId: number; jobName: string; sn: string; capturedAt: string; sampledAt: number | null; acknowledged: boolean
  outcome: TraceabilityOutcome
  values: { name: string; tagId: number; value: number; unit: string | null; outcome?: TraceabilityOutcome | null; ts?: number | null; sourceTs?: number | null; quality?: string | null; simulated?: boolean | null }[]
  simulated?: boolean; jobRevision?: number; snSource?: SnSource | null; runKind?: TraceabilityRunKind; originalRecordId?: number | null
  occurrenceCount?: number; cycleNo?: string; rawSn?: string; normalizedSn?: string; snPath?: string
}
export interface TraceabilityQuery {
  sn?: string; cycleNo?: string; jobId?: number; from?: number; to?: number; outcome?: TraceabilityOutcome
  duplicateOnly?: boolean; repeatedOnly?: boolean; page: number; pageSize: number
}
export interface TraceabilityAttempt {
  id: string; jobId: number; jobName: string; areaId: number; deviceId: number | null; sn: string | null
  startedAt: string; closedAt: string | null; reply: number; acknowledged: boolean
  failureKind: TraceabilityFailureKind; awaitingPlc: boolean; duplicateOfRecordId: number | null; windowDays: number | null; error: string | null
  cycleNo?: string; rawSn?: string; normalizedSn?: string; snPath?: string; kind?: TraceabilityAttemptKind
  retryOfAttemptId?: string | null; retryOfRecordId?: number | null; recordId?: number | null; retryCount?: number; reason?: string
}
export interface TraceabilityAttemptQuery {
  sn?: string; cycleNo?: string; jobId?: number; deviceId?: number; from?: number; to?: number; kind?: TraceabilityFailureKind
  attemptId?: string; pendingOnly?: boolean; page: number; pageSize: number
}
export interface TraceabilityHistoryBinding { sn: string; batchNo: string; product: string; active: boolean; source: string; areaId: number }
export interface TraceabilityHistoryBatch {
  state: 'Bound' | 'Unbound' | 'NotFound' | 'Ambiguous'; reason: string; batchNumber: string | null; unitName: string | null
  recipeName: string | null; recipeVersion: number | null; status: string | null; startedTs: number | null; endedTs: number | null
}
export interface TraceabilityHistoryEvent {
  eventKey: string; type: string; ts: number; title: string; detail: string | null; recordId: number | null; attemptId: string | null
  inspectionId: number | null; dispositionId: number | null; jobId: number; jobName: string
  outcome: TraceabilityOutcome | null; runKind: string | null; failureKind: string | null; status: string | null; source: string | null
}
export interface TraceabilityDiagnosisFact {
  kind: string; state: string; jobName: string | null; ts: number; title: string | null; detail: string | null
  outcome: TraceabilityOutcome | null
}
export interface TraceabilityDiagnosis {
  state: string; reason: string; lastEventTs: number | null; lastEventTitle: string | null; lastEventDetail: string | null
  jobId: number | null; jobName: string | null; suggestedArea: string | null; suggestedSignal: string | null
  facts: TraceabilityDiagnosisFact[]
}
export interface TraceabilityHistoryPage {
  hasMore: boolean; nextBeforeTs: number | null; nextBeforeType: string | null; nextBeforeEventKey: string | null
  rangeStartTs: number | null; rangeEndTs: number | null; limit: number
}
export interface TraceabilityHistoryResponse {
  sn: string; binding: TraceabilityHistoryBinding | null; batch: TraceabilityHistoryBatch
  events: TraceabilityHistoryEvent[]; page: TraceabilityHistoryPage; diagnosis: TraceabilityDiagnosis
}
export interface TraceabilityPendingScan {
  jobId: number; jobName: string; areaId: number; sn: string; expiresAt: string
  runKind: TraceabilityRunKind; originalRecordId: number | null; triggerTagName: string
  cycleNo?: string | null; rawSn?: string
}
export interface TraceabilityJobVersion {
  jobId: number; revision: number; createdAt: string; createdBy: string; snapshot: Record<string, unknown>
}
export interface TraceabilityManualRecord {
  id: number; originalRecordId: number | null; attemptId: string | null; jobId: number; jobName: string; sn: string
  capturedAt: string; outcome: TraceabilityOutcome; values: TraceabilityRecord['values']; source: string; reason: string
  operatorUserId: string; operator: string; createdAt: string; rawSn?: string; normalizedSn?: string; cycleNo?: string | null
}
export interface TraceabilityManualRecordInput {
  sn: string; jobId: number; ts: number; values: TraceabilityRecord['values']; outcome?: TraceabilityOutcome
  source?: string; reason: string; originalRecordId?: number | null; attemptId?: string | null; cycleNo?: string | null
}
export const traceabilityApi = {
  jobs: async () => (await http.get<TraceabilityJob[]>('/traceability/jobs')).data,
  save: async (id: number | undefined, input: TraceabilityJobInput) =>
    (id ? await http.put<TraceabilityJob>(`/traceability/jobs/${id}`, input) : await http.post<TraceabilityJob>('/traceability/jobs', input)).data,
  scan: async (id: number, sn: string, runKind?: TraceabilityRunKind, originalRecordId?: number | null, cycleNo?: string | null) =>
    (await http.post<TraceabilityStatus>(`/traceability/jobs/${id}/scan`, { sn, runKind, originalRecordId, cycleNo })).data,
  clear: async (id: number) => { await http.delete(`/traceability/jobs/${id}/scan`) },
  records: async (params: TraceabilityQuery) =>
    (await http.get<{ total: number; items: TraceabilityRecord[] }>('/traceability/records', { params })).data,
  attempts: async (params: TraceabilityAttemptQuery) =>
    (await http.get<{ total: number; items: TraceabilityAttempt[] }>('/traceability/attempts', { params })).data,
  history: async (sn: string, params?: { from?: number; to?: number; beforeTs?: number; beforeType?: string; beforeEventKey?: string; limit?: number }) =>
    (await http.get<TraceabilityHistoryResponse>(`/traceability/sn/${encodeURIComponent(sn)}/history`, { params })).data,
  pendingScans: async () => (await http.get<TraceabilityPendingScan[]>('/traceability/pending-scans')).data,
  versions: async (id: number) => (await http.get<TraceabilityJobVersion[]>(`/traceability/jobs/${id}/versions`)).data,
  manualRecords: async (params: { sn?: string; cycleNo?: string; jobId?: number; from?: number; to?: number; page: number; pageSize: number }) =>
    (await http.get<{ total: number; items: TraceabilityManualRecord[] }>('/traceability/manual-records', { params })).data,
  createManualRecord: async (input: TraceabilityManualRecordInput) =>
    (await http.post<TraceabilityManualRecord>('/traceability/manual-records', input)).data
}