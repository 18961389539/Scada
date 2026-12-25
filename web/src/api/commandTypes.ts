export type CommandOutcome = 'Confirmed' | 'Failed' | 'NotSent' | 'Unknown'
export interface ApiErrorEnvelope {
  code: string
  message: string
  traceId: string
  category: string
  retryable: boolean
  details: Record<string, unknown>
}
// 点动释放的明确结果：过期/重复/错配的释放请求不会回退匹配同测点的新租约。
export type ReleaseStatus = 'Released' | 'AlreadyReleased' | 'LeaseExpired' | 'LeaseMismatch' | 'ReleasePending' | 'ReleaseFailed'
// 点动租约持久化状态：设备执行结果与运行库同步结果分开判断。
export type MomentaryLeasePersistenceState = 'Persisted' | 'PendingSync' | 'SyncFailed' | 'ReleasePending' | 'ReleasedRowCleanupPending'
export function createCommandId(): string {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  const bytes = crypto.getRandomValues(new Uint8Array(16)); bytes[6] = (bytes[6]! & 15) | 64; bytes[8] = (bytes[8]! & 63) | 128
  const hex = [...bytes].map(x => x.toString(16).padStart(2, '0')).join('')
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`
}
export interface CommandSubmissionResult { success: boolean; message: string; readBack: number | null; commandId?: string | null; outcome?: CommandOutcome | null; status?: ReleaseStatus | null; leaseId?: string | null; leaseTagId?: number | null; persistenceOk?: boolean | null; persistenceState?: MomentaryLeasePersistenceState | null; persistenceError?: string | null; errorCode?: string | null; category?: string | null; retryable?: boolean | null; traceId?: string | null; details?: Record<string, unknown> | null; error?: ApiErrorEnvelope | null }
export interface CommandResultView {
  outcome: CommandOutcome
  message: string
  readBack: number | null
  readBackText?: string | null
}
export interface GatewayCommandStatus {
  id: string; gatewayId: number; deviceId: number; tagId: number; value: number; state: string; createdTs: number; expiresTs: number; completedTs: number | null
  result: { outcome: CommandOutcome; message: string; readBack: number | null } | null
}
export interface CommandApprovalInfo {
  id: string
  kind: string
  status: string
  tagId: number | null
  value: number | null
  text: string | null
  requestedBy: string
  requestedByUserId: number
  requestedTs: number
  expiresTs: number
  decidedBy: string | null
  decidedByUserId: number | null
  decidedTs: number | null
  comment: string | null
  message: string | null
}
export interface CommandFeedbackEntry { ts: number; userName: string; action: string; result: string }
export interface CommandTrackingStatus {
  id: string
  source: string
  payloadType: string
  gatewayId: number | null
  deviceId: number | null
  tagId: number | null
  value: number | null
  text: string | null
  state: string
  createdTs: number
  expiresTs: number | null
  completedTs: number | null
  result: CommandResultView | null
  approval: CommandApprovalInfo | null
  feedback: CommandFeedbackEntry[]
  manualCheckRequired: boolean
  manualCheckMessage: string | null
}
