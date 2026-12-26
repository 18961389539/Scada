import { http, readPage } from './http'
import { tr } from '../i18n'
import type { CommandSubmissionResult, MomentaryLeasePersistenceState } from './commandTypes'
import { assertControlLinkOpen } from '../realtime/controlLink'

export interface ControlCheck {
  tagId: number; tagName: string; current: number | null; refusals: string[]; requireConfirm: boolean; dualApproval: boolean
  limitMin: number | null; limitMax: number | null; maxStep: number | null; feedback: string | null; mode: 'Remote' | 'Local'; lockouts: string[]
  currentQuality?: string | null; qualityReason?: string | null
}
export interface ControlPoint {
  id?: number; tagId: number; requireConfirm: boolean; requireFreshReference: boolean; dualApproval: boolean; approvalTimeoutSec: number; permitExpression: string | null; permitMessage: string | null
  limitMin: number | null; limitMax: number | null; maxStep: number | null; feedbackExpression: string | null; feedbackTimeoutMs: number; updatedTs?: number; updatedBy?: string | null
}
export interface DeviceControlState { deviceId: number; mode: 'Remote' | 'Local'; reason: string | null; changedTs: number; changedBy: string | null }
export interface ControlLockout {
  id: number; deviceId: number | null; tagId: number | null; kind: 'NoOperate' | 'Maintenance'; reason: string; placedByUserId: number | null; placedBy: string; placedTs: number
  removedTs: number | null; removedBy: string | null; removeReason: string | null
}
export interface ControlRequest {
  id: string; kind: 'command' | 'sequence' | 'recipe'; tagId: number | null; value: number | null; text?: string | null; sequenceId: number | null; source: string; requestedByUserId: number; requestedBy: string
  requestedTs: number; expiresTs: number; status: string; decidedBy: string | null; decidedTs: number | null; comment: string | null; resultMessage: string | null; runId: number | null
}
export type ControlStepType = 'write' | 'wait' | 'condition' | 'parallel' | 'join' | 'jump' | 'end'
export interface ControlStep {
  id?: string; type?: ControlStepType; name: string; tagId: number | null; value: number; confirmExpression: string | null; timeoutMs: number; delayMs: number
  expression?: string | null; next?: string | null; then?: string | null; else?: string | null; branches?: string[] | null; join?: string | null; joinMode?: 'all' | 'any' | null
  x?: number | null; y?: number | null
  target?: string | null; maxIterations?: number | null; onFailure?: 'stop' | 'continue' | 'goto' | null; onFailureGoto?: string | null
}
export interface ControlSequence { id: number; name: string; areaId: number; unitId?: number | null; description: string | null; dualApproval: boolean; revision: number; updatedTs: number; updatedBy: string | null; steps: ControlStep[] }
export interface ControlStepEvent {
  ts: number; kind: string; message: string; tagId?: number | null; value?: number | null; readBack?: number | null; readBackText?: string | null
  commandId?: string | null; outcome?: string | null; actor?: string | null; expression?: string | null; timeoutMs?: number | null
  exitKind?: string | null; exitTo?: string | null; needsReview: boolean
}
export interface ControlStepPass { execution: number; status: string; message?: string | null; startedTs?: number | null; endedTs?: number | null; exitKind?: 'next' | 'then' | 'else' | 'target' | 'fail' | 'join' | null; exitTo?: string | null; events?: ControlStepEvent[] | null; needsFieldCheck?: boolean }
export interface ControlStepResult {
  index: number; stepId?: string | null; type?: string; executions?: number; name: string; tagId: number | null; value: number; status: string; message: string | null
  startedTs: number | null; endedTs: number | null; exitKind?: 'next' | 'then' | 'else' | 'target' | 'fail' | 'join' | null; exitTo?: string | null
  recent?: ControlStepPass[] | null; events?: ControlStepEvent[] | null; needsFieldCheck?: boolean; continueAuthority?: string | null
  fieldCheckBy?: string | null; fieldCheckTs?: number | null; fieldCheckResolution?: string | null; fieldCheckNote?: string | null
}
export interface ControlRunHandoff {
  needsFieldCheck: boolean
  stoppedAt: { index: number; stepId?: string | null; name: string; status: string; message: string | null; continueAuthority?: string | null }[]
  confirmedActions: { index: number; stepId?: string | null; name: string; commandIds: string[] }[]
  responsibilityBoundary: string
}
export interface ControlRun { id: number; sequenceId: number; sequenceName: string; areaId: number; status: string; startedTs: number; endedTs: number | null; startedBy: string; approvedBy: string | null; message: string | null; steps: ControlStepResult[]; definition?: ControlStep[] | null; handoff?: ControlRunHandoff | null }
export type ControlSubmission = CommandSubmissionResult & { pending?: boolean; approvalId?: string | null; refusals?: string[] | null }


export interface MomentaryLease {
  id: string
  tagId: number
  tagName: string
  deviceId: number | null
  releaseValue: number
  source: string
  userName: string
  kind: string
  state: string
  createdTs: number
  expiresTs: number
  releaseRetrying: boolean
  persistenceOk?: boolean
  persistenceState?: MomentaryLeasePersistenceState
  persistenceError?: string | null
}

export const controlApi = {
  check: async (tagId: number, value: number) => (await http.post<ControlCheck>('/control/check', { tagId, value })).data,
  checkText: async (tagId: number, text: string) => (await http.post<ControlCheck>('/control/check-text', { tagId, text })).data,
  points: async () => (await http.get<ControlPoint[]>('/control/points')).data,
  savePoint: async (p: ControlPoint) => (await http.put<ControlPoint>(`/control/points/${p.tagId}`, p)).data,
  removePoint: async (tagId: number) => http.delete(`/control/points/${tagId}`),
  modes: async () => (await http.get<DeviceControlState[]>('/control/modes')).data,
  setMode: async (deviceId: number, mode: 'Remote' | 'Local', reason: string) => { assertControlLinkOpen(); return (await http.put<DeviceControlState>(`/control/modes/${deviceId}`, { mode, reason })).data },
  lockouts: async (all = false, before?: number) => readPage(await http.get<ControlLockout[]>('/control/lockouts', { params: { all, before } })),
  placeLockout: async (input: { deviceId?: number | null; tagId?: number | null; kind: string; reason: string }) => { assertControlLinkOpen(); return (await http.post<ControlLockout>('/control/lockouts', input)).data },
  removeLockout: async (id: number, reason: string) => { assertControlLinkOpen(); return (await http.post<ControlLockout>(`/control/lockouts/${id}/remove`, { reason })).data },
  requests: async (status?: string) => (await http.get<{ request: ControlRequest; sequenceName: string | null; recipe?: import('./recipes').RecipeDownload | null; mine: boolean }[]>('/control/requests', { params: { status } })).data,
  approve: async (id: string, comment: string) => {
    assertControlLinkOpen()
    return (await http.post<{ request: ControlRequest; result: ControlSubmission | null; runId: number | null }>(`/control/requests/${id}/approve`, { comment }, { timeout: 120000 })).data
  },
  reject: async (id: string, comment: string) => (await http.post(`/control/requests/${id}/reject`, { comment })).data,
  sequences: async () => (await http.get<ControlSequence[]>('/control/sequences')).data,
  saveSequence: async (s: Omit<ControlSequence, 'id' | 'updatedTs' | 'updatedBy'> & { id?: number }) =>
    (s.id ? await http.put<ControlSequence>(`/control/sequences/${s.id}`, s) : await http.post<ControlSequence>('/control/sequences', s)).data,
  validateSequence: async (s: { name: string; areaId: number; dualApproval: boolean; description: string | null; steps: ControlStep[] }) =>
    (await http.post<{ ok: boolean; message: string | null; stepIds: string[] }>('/control/sequences/validate', s)).data,
  removeSequence: async (id: number) => http.delete(`/control/sequences/${id}`),
  checkStart: async (id: number) => (await http.post<{ ok?: boolean; refusals?: string[]; challenge?: string | null; expiresTs?: number | null; revision: number; runningInArea?: { id: number; sequenceId: number; sequenceName: string; startedBy: string; startedTs: number }[] }>(`/control/sequences/${id}/check-start`, {})).data,
  start: async (id: number) => {
    assertControlLinkOpen()
    const grant = await controlApi.checkStart(id)
    if (grant.ok === false || (grant.refusals && grant.refusals.length > 0) || !grant.challenge) {
      throw new Error((grant.refusals && grant.refusals.length > 0) ? grant.refusals.join('；') : tr('controlView.startPreflightFailed'))
    }
    return (await http.post<{ pending: boolean; approvalId: string | null; runId: number | null }>(`/control/sequences/${id}/start`, { confirmed: true, challenge: grant.challenge })).data
  },
  runs: async (sequenceId?: number, before?: number) => readPage(await http.get<ControlRun[]>('/control/runs', { params: { sequenceId, before } })),
  run: async (id: number) => (await http.get<ControlRun>(`/control/runs/${id}`)).data,
  abort: async (id: number) => http.post(`/control/runs/${id}/abort`),
  fieldCheck: async (id: number, stepIndex: number, resolution: string, note: string) => {
    assertControlLinkOpen()
    return (await http.post(`/control/runs/${id}/field-check`, { stepIndex, resolution, note })).data as { ok: boolean; recorded: boolean; message?: string }
  },
  externalWrites: async (take = 20) => (await http.get<ExternalWrite[]>('/control/external-writes', { params: { take } })).data,
  momentaryLeases: async () => (await http.get<MomentaryLease[]>('/control/momentary-leases')).data,
  audit: async (params: { from?: number; to?: number; areaId?: number | null; category?: string; keyword?: string; page?: number; pageSize?: number }) =>
    (await http.get<ControlAuditResult>('/control/audit', { params })).data
}

export interface ControlAuditRow {
  id: number; ts: number; userName: string; action: string; category: string; result: string | null
  areaId: number | null; areaName: string | null; targetType: string | null; targetId: string | null
  oldValue: string | null; newValue: string | null; details: string | null
}
export interface ControlAuditResult {
  total: number; page: number; pageSize: number; items: ControlAuditRow[]
}

export interface ExternalWrite {
  id: number
  ts: number
  tagId: number
  tagName: string
  userName: string | null
  action: string
  result: string
  oldValue: string | null
  newValue: string | null
  origin: string
  source: string | null
}

