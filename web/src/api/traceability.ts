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
  ruleSetHash?: string
}
export interface TraceabilityRecord {
  id: number; jobId: number; jobName: string; sn: string; capturedAt: string; sampledAt: number | null; acknowledged: boolean
  outcome: TraceabilityOutcome
  values: { name: string; tagId: number; value: number; unit: string | null; outcome?: TraceabilityOutcome | null; ts?: number | null; sourceTs?: number | null; quality?: string | null; simulated?: boolean | null }[]
  simulated?: boolean; jobRevision?: number; snSource?: SnSource | null; runKind?: TraceabilityRunKind; originalRecordId?: number | null
  occurrenceCount?: number; cycleNo?: string; rawSn?: string; normalizedSn?: string; snPath?: string; ruleSnapshotHash?: string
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
  status?: string; requiresApproval?: boolean; approvedBy?: string | null; approvedTs?: number | null; approvalNote?: string | null
}
export interface TraceabilityManualRecordInput {
  sn: string; jobId: number; ts: number; values: TraceabilityRecord['values']; outcome?: TraceabilityOutcome
  source?: string; reason: string; originalRecordId?: number | null; attemptId?: string | null; cycleNo?: string | null
  requireApproval?: boolean
}
export interface TraceabilityParameterView {
  name: string; tagId: number; value: number; unit: string | null; outcome: string | null; ts: number | null
  quality: string | null; simulated: boolean; sourceTs: number | null
}
export interface TraceabilityProductIdentity {
  sn: string; productModel: string; productCode: string; productId: number | null
  snSource: string; bindingBatchNo: string; batchStatus: string
}
export interface TraceabilityBatchView {
  batchNumber: string; productName: string; unitName: string; recipeId: number; recipeName: string; recipeVersion: number
  status: string; recipeEffective: boolean; recipeEffectiveTs: number | null; startedTs: number; endedTs: number | null
  startedBy: string; recipeDownloadId: number | null; goodCount: number; scrapCount: number; reworkCount: number
  pendingInspectionCount: number; quantityReconciled: boolean; message: string | null
}
export interface TraceabilityOverviewSummary {
  finalResult: string; stationCount: number; recordCount: number; passedRecordCount: number; failedRecordCount: number
  reworkCount: number; retestCount: number; materialLotCount: number; inspectionCount: number; recheckCount: number
  alarmCount: number; operatorCount: number; curveCount: number; firstTs: number | null; lastTs: number | null
  hasRework: boolean; hasRetest: boolean
}
export interface TraceabilityStationRecord {
  id: number; jobId: number; stationName: string; areaId: number; areaName: string; ts: number; sampledTs: number | null
  outcome: string; runKind: string; cycleNo: string; jobRevision: number; acknowledged: boolean; simulated: boolean
  originalRecordId: number | null; originalStationName: string | null; originalOutcome: string | null; round: number | null
  operator: string | null; deviceName: string | null; parameters: TraceabilityParameterView[]
}
export interface TraceabilityStationSummary {
  jobId: number; stationName: string; visits: number; passed: number; failed: number
  firstTs: number; lastTs: number; latestOutcome: string; runKinds: string[]
}
export interface TraceabilityOverviewAttempt {
  id: string; jobId: number; jobName: string; areaId: number; areaName: string; deviceId: number | null; deviceName: string | null
  sn: string; rawSn: string; cycleNo: string; kind: string; retryOfRecordId: number | null; recordId: number | null
  retryCount: number; reason: string; startedTs: number; closedTs: number | null; reply: number; acknowledged: boolean
  failureKind: string; error: string | null
}
export interface TraceabilityInspectionItemView {
  id: number; standardItemId: number | null; tagId: number | null; seq: number; name: string; unit: string
  nominal: number | null; lowerTolerance: number | null; upperTolerance: number | null; measuredValue: number | null
  passed: boolean; note: string; instrument: string; rawReading: number | null
}
export interface TraceabilityInspectionView {
  id: number; ts: number; areaId: number; areaName: string; result: string; rawResult: string; sn: string; batchNo: string
  product: string; inspector: string; instrument: string; note: string; defectCodeId: number | null; defectCode: string | null
  defectName: string | null; defectCategory: string | null; productId: number | null; standardId: number | null
  standardVersion: number | null; standardName: string | null; recheckOfId: number | null; processUnitId: number | null
  processUnitName: string | null; deviceId: number | null; deviceName: string | null; tagId: number | null; tagName: string | null
  matchSource: string; snBindingId: number | null; version: number; createdTs: number; updatedTs: number
  createdBy: string; updatedBy: string; amendmentReason: string; deletedTs: number | null; deletedBy: string | null
  deleteReason: string | null; items: TraceabilityInspectionItemView[]
}
export interface TraceabilityVisionResult {
  source: 'Capture' | 'Inspection' | string; sourceId: number; ts: number; stationName: string; deviceName: string | null
  result: string; inspector: string | null; instrument: string | null; note: string | null
  parameters: TraceabilityParameterView[]; items: TraceabilityInspectionItemView[]
}
export interface TraceabilityCurvePoint { ts: number; value: number }
export interface TraceabilityCurveView {
  recordId: number; stationName: string; recordTs: number; name: string; tagId: number; unit: string | null
  fromTs: number; toTs: number; capturedValue: number; capturedTs: number; min: number; max: number; avg: number
  pointCount: number; source: string; points: TraceabilityCurvePoint[]
}
export interface TraceabilityTestDataView {
  recordId: number; jobId: number; stationName: string; ts: number; outcome: string
  parameters: TraceabilityParameterView[]; curves: TraceabilityCurveView[]
}
export interface TraceabilityOperatorView {
  name: string; roles: string[]; sources: string[]; eventCount: number; firstTs: number | null; lastTs: number | null
}
export interface TraceabilityRecipeView {
  downloadId: number | null; recipeId: number; recipeName: string; version: number; status: string; requestedBy: string
  approvedBy: string | null; createdTs: number | null; startedTs: number | null; endedTs: number | null
  written: number; message: string; source: string
}
export interface TraceabilityAlarmView {
  id: number; startTs: number; endTs: number | null; tagId: number | null; tagName: string | null
  deviceId: number | null; deviceName: string | null; message: string; level: string; category: string
  consequence: string; state: string; value: number; ackUser: string | null; ackTs: number | null
  acknowledged: boolean; firstOut: boolean; firstUp: boolean; simulated: boolean
  relatedRecordId: number | null; stationName: string | null
}
export interface TraceabilityReworkRetestView {
  type: string; source: string; id: number; ts: number; stationName: string; result: string
  originalRecordId: number | null; originalResult: string | null; originalStationName: string | null
  cycleNo: string; round: number; operator: string | null; note: string | null
}
export interface TraceabilityManualRecordView {
  id: number; originalRecordId: number | null; jobId: number; jobName: string; areaId: number; areaName: string
  sn: string; cycleNo: string | null; ts: number; outcome: string; source: string; reason: string; operator: string
  parameters: TraceabilityParameterView[]
}
export interface TraceabilityDispositionEventView {
  id: number; ts: number; user: string; action: string; fromStatus: string; toStatus: string; basis: string; note: string
}
export interface TraceabilityDispositionView {
  id: number; inspectionId: number; round: number; status: string; method: string; owner: string; basis: string
  openedTs: number; openedBy: string; dueTs: number | null; decidedTs: number | null; decidedBy: string
  closedTs: number | null; closedBy: string; closeNote: string; recheckInspectionId: number | null
  events: TraceabilityDispositionEventView[]
}
export interface TraceabilityMaterialBindingView {
  id: number; lotId: number; lotNo: string; materialCode: string; materialName: string; supplier: string; sn: string
  areaId: number; areaName: string; jobId: number | null; jobName: string; quantity: number | null; unit: string
  operator: string; source: string; note: string; boundTs: number; createdBy: string; createdTs: number
}
export interface TraceabilityProductOverview {
  sn: string; found: boolean; product: TraceabilityProductIdentity; batch: TraceabilityBatchView | null
  summary: TraceabilityOverviewSummary; materialLots: TraceabilityMaterialBindingView[]
  stations: TraceabilityStationRecord[]; stationSummaries: TraceabilityStationSummary[]
  attempts: TraceabilityOverviewAttempt[]; inspections: TraceabilityInspectionView[]
  visionResults: TraceabilityVisionResult[]; testData: TraceabilityTestDataView[]
  operators: TraceabilityOperatorView[]; recipes: TraceabilityRecipeView[]; alarms: TraceabilityAlarmView[]
  reworkRetests: TraceabilityReworkRetestView[]; manualRecords: TraceabilityManualRecordView[]
  dispositions: TraceabilityDispositionView[]
}
export interface TraceabilityMaterialLotView {
  id: number; areaId: number; areaName: string; lotNo: string; materialCode: string; materialName: string
  supplier: string; createdBy: string; createdTs: number; updatedTs: number; bindingCount: number
  affectedProductCount: number; lastBoundTs: number | null
}
export interface TraceabilityMaterialLotPage {
  items: TraceabilityMaterialLotView[]; total: number; page: number; pageSize: number
}
export interface TraceabilityLotBindingSummary {
  id: number; areaId: number; areaName: string; jobId: number | null; jobName: string
  quantity: number | null; unit: string; operator: string; boundTs: number
}
export interface TraceabilityLotAffectedProduct {
  sn: string; productModel: string; productCode: string; batchNumber: string; bindingCount: number
  firstBoundTs: number; lastBoundTs: number; bindings: TraceabilityLotBindingSummary[]
  stationNames: string[]; recordCount: number; failedRecordCount: number; inspectionCount: number
  latestResult: string; hasReworkRetest: boolean; hasFailure: boolean
}
export interface TraceabilityLotAffectedProducts {
  lot: TraceabilityMaterialLotView; total: number; page: number; pageSize: number
  items: TraceabilityLotAffectedProduct[]
}
export interface TraceabilityMaterialLotBindInput {
  lotNo: string; sn: string; areaId?: number | null; materialCode?: string | null; materialName?: string | null
  supplier?: string | null; jobId?: number | null; stationName?: string | null; quantity?: number | null
  unit?: string | null; note?: string | null; boundTs?: number | null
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
  manualRecords: async (params: { sn?: string; cycleNo?: string; jobId?: number; from?: number; to?: number; status?: string; page: number; pageSize: number }) =>
    (await http.get<{ total: number; items: TraceabilityManualRecord[] }>('/traceability/manual-records', { params })).data,
  createManualRecord: async (input: TraceabilityManualRecordInput) =>
    (await http.post<TraceabilityManualRecord>('/traceability/manual-records', input)).data,
  approveManualRecord: async (id: number, note?: string) =>
    (await http.post<TraceabilityManualRecord>(`/traceability/manual-records/${id}/approve`, { note })).data,
  rejectManualRecord: async (id: number, note?: string) =>
    (await http.post<TraceabilityManualRecord>(`/traceability/manual-records/${id}/reject`, { note })).data,
  overview: async (sn: string, curveWindowSec = 60) =>
    (await http.get<TraceabilityProductOverview>(`/traceability/sn/${encodeURIComponent(sn)}/overview`, { params: { curveWindowSec } })).data,
  materialLots: async (params: { search?: string; page: number; pageSize: number }) =>
    (await http.get<TraceabilityMaterialLotPage>('/traceability/material-lots', { params })).data,
  lotProducts: async (lotNo: string, params: { page: number; pageSize: number }) =>
    (await http.get<TraceabilityLotAffectedProducts>(`/traceability/material-lots/${encodeURIComponent(lotNo)}/products`, { params })).data,
  bindMaterialLot: async (input: TraceabilityMaterialLotBindInput) =>
    (await http.post<TraceabilityMaterialBindingView>('/traceability/material-lots/bind', input)).data,
  exportReport: async (sn: string, format: 'pdf' | 'xlsx') =>
    (await http.get<Blob>(`/traceability/sn/${encodeURIComponent(sn)}/report`, { params: { format }, responseType: 'blob', timeout: 180000 })).data
}
