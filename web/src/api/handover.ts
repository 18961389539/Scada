import { http } from './http'

export type HandoverStatus = 'Draft' | 'Submitted' | 'Accepted'

export interface HandoverRecord {
  id: number
  version: number
  status: HandoverStatus
  shiftName: string
  areaId: number | null
  areaName: string
  handoverBy: string
  createdBy: string
  createdTs: number
  updatedTs: number
  updatedBy: string
  cutoffTs: number | null
  submittedTs: number | null
  draftJson: string
  snapshotJson: string
  acceptedTs: number | null
  acceptedBy: string | null
  acceptedVersion: number | null
  acceptNote: string | null
}

export interface HandoverFollowUp {
  id: number
  sourceType: string
  sourceId: string
  title: string
  linkPath: string
  owner: string
  nextCheck: string
  reviewDueTs: number | null
  status: 'Open' | 'Closed'
  originHandoverId: number | null
  createdBy: string
  createdTs: number
  updatedBy: string
  updatedTs: number
  closedTs: number | null
  closedBy: string | null
  closeNote: string | null
}

export interface HandoverState {
  draft: HandoverRecord | null
  latest: HandoverRecord | null
  followUps: HandoverFollowUp[]
  serverTs: number
}

export interface HandoverDraftInput {
  id?: number
  version?: number
  shiftName: string
  areaId?: number | null
  areaName: string
  handoverBy: string
  draftJson: string
}

export interface HandoverSubmitInput {
  version: number
  shiftName: string
  areaId?: number | null
  areaName: string
  handoverBy: string
  cutoffTs?: number | null
  snapshotJson: string
}

export interface HandoverFollowUpInput {
  id?: number
  sourceType: string
  sourceId: string
  title: string
  linkPath: string
  owner: string
  nextCheck: string
  reviewDueTs?: number | null
  originHandoverId?: number | null
}

export const handoverApi = {
  state: async () => (await http.get<HandoverState>('/handover/state')).data,
  saveDraft: async (input: HandoverDraftInput) => (await http.post<HandoverRecord>('/handover/drafts', input)).data,
  submit: async (id: number, input: HandoverSubmitInput) => (await http.post<HandoverRecord>(`/handover/${id}/submit`, input)).data,
  accept: async (id: number, version: number, note?: string) =>
    (await http.post<HandoverRecord>(`/handover/${id}/accept`, { version, note: note ?? null })).data,
  saveFollowUp: async (input: HandoverFollowUpInput) => (await http.post<HandoverFollowUp>('/handover/follow-ups', input)).data,
  closeFollowUp: async (id: number, note?: string) =>
    (await http.post<HandoverFollowUp>(`/handover/follow-ups/${id}/close`, { note: note ?? null })).data
}
