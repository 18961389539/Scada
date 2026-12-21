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
  checklistJson: string
  acceptedSnapshotJson: string | null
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

export interface HandoverChecklistItem {
  key: string
  category: string
  sourceType: string
  sourceId: string
  title: string
  originalEvent: string
  linkPath: string
  owner: string
  dueTs: number
  eventTs: number
  eventId: string | null
  areaId: number | null
  deviceName: string | null
}

export interface HandoverChecklistSource {
  key: string
  total: number
  returned: number
  truncated: boolean
  error: string | null
}

export interface HandoverChecklist {
  generatedTs: number
  fromTs: number
  cutoffTs: number
  areaId: number | null
  items: HandoverChecklistItem[]
  sources: HandoverChecklistSource[]
  total: number
  truncated: boolean
}

export interface HandoverAcceptedSnapshot {
  acceptedTs: number
  acceptedBy: string
  version: number
  note: string | null
  snapshotJson: string
  checklist: HandoverChecklist | null
  followUps: HandoverFollowUp[]
}

export interface HandoverChecklistQuery {
  areaId?: number | null
  fromTs?: number
  cutoffTs?: number
  handoverBy?: string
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
  checklist: async (query: HandoverChecklistQuery = {}) => (await http.get<HandoverChecklist>('/handover/checklist', { params: query })).data,
  records: async (take = 20) => (await http.get<HandoverRecord[]>('/handover/records', { params: { take } })).data,
  record: async (id: number) => (await http.get<HandoverRecord>(`/handover/records/${id}`)).data,
  submit: async (id: number, input: HandoverSubmitInput) => (await http.post<HandoverRecord>(`/handover/${id}/submit`, input)).data,
  accept: async (id: number, version: number, note?: string) =>
    (await http.post<HandoverRecord>(`/handover/${id}/accept`, { version, note: note ?? null })).data,
  saveFollowUp: async (input: HandoverFollowUpInput) => (await http.post<HandoverFollowUp>('/handover/follow-ups', input)).data,
  closeFollowUp: async (id: number, note?: string) =>
    (await http.post<HandoverFollowUp>(`/handover/follow-ups/${id}/close`, { note: note ?? null })).data
}
