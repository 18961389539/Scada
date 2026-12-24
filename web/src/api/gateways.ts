import { http, readPage, type ItemPage } from './http'

export interface GatewayPauseInterval {
  id: number; startTs: number; resumedFirstSampleTs: number | null; reason: string
  pendingBytesAtStart: number; pendingBatchesAtStart: number
}
export interface GatewayCommandJournalStatus { total: number; unreported: number; limit: number }
export interface GatewayUploadBudgetStatus {
  realtimeIntervalMs: number; backfillIntervalMs: number; backfillBytesPerSecond: number
  effectiveBackfillIntervalMs: number; effectiveBackfillBytesPerSecond: number
  centerLoadLevel: 'Normal' | 'Busy' | 'Overloaded'; centerLoadScore: number; backfillThrottleFactor: number
  backfillThrottled: boolean; realtimeReservedSharePercent: number; throttledWaitMs: number; centerLoadUpdatedTs: number
}
export interface GatewayUploadLaneStats {
  windowSeconds: number; realtimeBatches: number; realtimeBytes: number
  backfillBatches: number; backfillBytes: number; firstBucketTs: number | null
}
export interface GatewayBackfillProgress {
  state: 'Idle' | 'Waiting' | 'Recovering' | 'Completed'
  initialPendingBatches: number; initialPendingBytes: number; totalBatches: number; totalBytes: number
  recoveredBatches: number; recoveredBytes: number; pendingBatches: number; pendingBytes: number
  progressRatio: number; throughputBytesPerSecond: number; throughputBatchesPerSecond: number
  remainingSeconds: number | null; estimatedCompletionTs: number | null; throughputSource: 'measured' | 'budget' | 'none'
  startedTs: number | null; completedTs: number | null; lastAckTs: number | null
}
export interface GatewayQuarantineStatus { openCount: number; totalCount: number; oldestOpenTs: number | null }
export interface GatewayStorageReport {
  level: 'Normal' | 'Warning' | 'Full'
  pendingBatches: number; pendingBytes: number; maxPendingBytes: number; queueUsageRatio: number
  oldestPendingTs: number | null; oldestPendingAgeMs: number | null
  diskFreeBytes: number; diskTotalBytes: number; diskReserveBytes: number
  netBytesPerSecond: number; estimatedOfflineSeconds: number | null; limitSource: 'queue' | 'disk' | null
  windowSeconds: number; windowAddedBytes: number; windowAcknowledgedBytes: number
  reasons: string[]; activePause: GatewayPauseInterval | null; recentPauses: GatewayPauseInterval[]
  pauseCount: number; pausedTotalMs: number
  commandJournal: GatewayCommandJournalStatus; updatedTs: number
  remainingQueueBytes?: number; remainingDiskBytes?: number; remainingCapacityBytes?: number
  backfill?: GatewayBackfillProgress | null; uploadFlow?: GatewayUploadLaneStats | null
  uploadBudget?: GatewayUploadBudgetStatus | null; quarantine?: GatewayQuarantineStatus | null
}
export interface GatewayRecoveryReport {
  gatewayId: number; name: string; enabled: boolean; connected: boolean; streamId: string | null
  state: 'Idle' | 'Waiting' | 'Recovering' | 'Completed'
  pendingBatches: number; pendingBytes: number; initialPendingBatches: number; initialPendingBytes: number
  totalBatches: number; totalBytes: number; recoveredBatches: number; recoveredBytes: number; progressRatio: number
  throughputBytesPerSecond: number; throughputBatchesPerSecond: number
  estimatedRecoverySeconds: number | null; estimatedCompletionTs: number | null
  remainingQueueBytes: number; remainingDiskBytes: number; remainingCapacityBytes: number
  remainingCapacitySeconds: number | null; capacityLimitSource: 'queue' | 'disk' | null
  storagePaused: boolean; pauseCount: number | null; pausedTotalMs: number | null
  gatewayQuarantineOpen: number; gatewayQuarantineTotal: number; oldestQuarantineTs: number | null
  centerPendingBatches: number; centerPendingBytes: number; centerDeadLetterBatches: number; centerDeadLetterBytes: number
  recentReceivedBatches: number; recentCompletedBatches: number; recentDeadLetteredBatches: number
  uploadBudget: GatewayUploadBudgetStatus | null; uploadFlow: GatewayUploadLaneStats | null
  backfill: GatewayBackfillProgress | null; storage: GatewayStorageReport | null
  generatedTs: number; notes: string[]
}
export interface GatewayBatchTrace {
  gatewayId: number; streamId: string; sequence: number; deviceId: number; payloadBytes: number
  submittedTs: number; receivedTs: number; historyCompletedTs: number | null; deadLetteredTs: number | null; failure: string | null
}
export interface GatewayFacet { ok: boolean; detail: string | null }
export interface GatewayHostHealth {
  processAlive: GatewayFacet; configurationUsable: GatewayFacet; acquisitionValid: GatewayFacet
  uploadSmooth: GatewayFacet; commandDispatchAllowed: GatewayFacet; observedTs: number
}
export interface GatewayKeyRotationInfo {
  phase: 'none' | 'pending' | 'expired' | 'completed'
  requestedTs: number; expiresTs: number; requestedBy: string | null; completedTs: number | null; completedBy: string | null
}
export interface GatewayInfo {
  id: number; name: string; enabled: boolean; connected: boolean; lastSeenTs: number; leaseUntilTs: number
  agentVersion: string | null; appliedRevision: string | null; currentRevision: string; configurationConfirmed: boolean
  deviceCount: number; enabledDeviceCount: number; pendingBatches: number; pendingBytes: number; oldestPendingTs: number | null
  inboxBatches: number; inboxBytes: number; error: string | null; reportedError: string | null; inboxError: string | null
  deadLetterBatches: number; deadLetterBytes: number; storage?: GatewayStorageReport | null
  health?: GatewayHostHealth | null; keyRotation?: GatewayKeyRotationInfo | null
  capabilities: string[]; adminRevision: string; serverTs: number
}
export interface GatewayDevice {
  id: number; name: string; protocol: string; enabled: boolean; tagCount: number; online: boolean; error: string | null; lastPollTs: number; configuredStandby?: boolean
  state?: string | null; stateReason?: string | null
}
export interface GatewayAssignment {
  deviceId: number; deviceName: string; gatewayId: number | null; gatewayName: string | null
  enabled: boolean; disabledSinceTs: number; canMove: boolean; blockReason: string | null
  activeGatewayId?: number | null; activeGatewayName?: string | null
}
export interface GatewayDeadLetterPreview {
  gatewayId: number; streamId: string; sequence: number
  canReplay: boolean; alreadyReplayed: boolean
  writeCount: number; skipCount: number
  reason: string | null; notes: string[]
}
export interface GatewayImpactDevice {
  id: number; name: string; critical: boolean; primary: boolean; standbyConfigured: boolean; takenOver: boolean
}
export interface GatewayImpactInfo {
  gatewayId: number; name: string; enabled: boolean; connected: boolean; reported: boolean
  lastSeenTs: number; pendingBatches: number; pendingBytes: number; oldestPendingTs: number | null
  devices: GatewayImpactDevice[]
}
export interface GatewayDeadLetter {
  gatewayId: number; streamId: string; sequence: number; deviceId: number; revision: string
  receivedTs: number; failedTs: number; attempts: number; error: string | null; payloadBytes: number; payloadJson: string | null
}
const letterPath = (letter: GatewayDeadLetter) => `/gateways/${letter.gatewayId}/dead-letters/${letter.streamId}/${letter.sequence}`
const match = (revision: string) => ({ headers: { 'If-Match': `"${revision}"` } })
export const gatewayApi = {
  list: async (signal?: AbortSignal) => (await http.get<GatewayInfo[]>('/gateways', { signal })).data,
  devices: async (id: number, signal?: AbortSignal) => (await http.get<GatewayDevice[]>(`/gateways/${id}/devices`, { signal })).data,
  batches: async (id: number, take = 50, signal?: AbortSignal) => (await http.get<GatewayBatchTrace[]>(`/gateways/${id}/batches`, { params: { take }, signal })).data,
  recoveryReport: async (id: number, signal?: AbortSignal) => (await http.get<GatewayRecoveryReport>(`/gateways/${id}/recovery-report`, { signal })).data,
  impact: async (id: number, signal?: AbortSignal) => (await http.get<GatewayImpactInfo>(`/gateways/${id}/impact`, { signal })).data,
  deadLetters: async (id: number, before?: { failedTs: number; sequence: number; streamId: string }): Promise<ItemPage<GatewayDeadLetter>> =>
    readPage(await http.get<GatewayDeadLetter[]>(`/gateways/${id}/dead-letters`, { params: before ? { beforeTs: before.failedTs, beforeSequence: before.sequence, beforeStream: before.streamId } : {} })),
  deadLetter: async (letter: GatewayDeadLetter) => (await http.get<GatewayDeadLetter>(letterPath(letter))).data,
  discardDeadLetter: async (letter: GatewayDeadLetter) => http.delete(letterPath(letter)),
  previewDeadLetter: async (letter: GatewayDeadLetter) => (await http.post<GatewayDeadLetterPreview>(`${letterPath(letter)}/preview`)).data,
  replayDeadLetter: async (letter: GatewayDeadLetter) => (await http.post<GatewayDeadLetterPreview>(`${letterPath(letter)}/replay`)).data,
  create: async (name: string) => (await http.post<{ id: number; token: string }>('/gateways', { name })).data,
  update: async (gateway: GatewayInfo, name: string, enabled: boolean) => http.put(`/gateways/${gateway.id}`, { name, enabled }, match(gateway.adminRevision)),
  // 轮换是双阶段的：这里只发起第一阶段，新密钥在宽限期内首次认证后才会转正并作废旧密钥。
  rotate: async (gateway: GatewayInfo) => (await http.post<{ token: string; expiresTs: number; phase: string }>(`/gateways/${gateway.id}/rotate-key`, undefined, match(gateway.adminRevision))).data,
  cancelRotate: async (gateway: GatewayInfo) => http.post(`/gateways/${gateway.id}/rotate-key/cancel`, undefined, match(gateway.adminRevision)),
  release: async (gateway: GatewayInfo) => http.post(`/gateways/${gateway.id}/release-session`, undefined, match(gateway.adminRevision)),
  assignment: async (deviceId: number, signal?: AbortSignal) => (await http.get<GatewayAssignment>(`/gateways/assignments/${deviceId}`, { signal })).data,
  assign: async (source: GatewayAssignment, gatewayId: number | null) => http.post(`/gateways/assignments/${source.deviceId}`, {
    gatewayId, expectedGatewayId: source.gatewayId, expectedDisabledSinceTs: source.disabledSinceTs
  })
}
