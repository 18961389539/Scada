import { http } from './http'

export interface ChecklistDefinition {
  key: string
  sequence: number
  category: string
  title: string
  method: string
  expected: string
  nature: string
  binding: string
  required: boolean
  evidenceHint: string
  commandHint?: string | null
}

export interface ChecklistEvidence {
  id: number
  runId: string
  caseId?: number | null
  caseKey?: string | null
  kind: string
  fileName: string
  contentType: string
  sha256: string
  sizeBytes: number
  hasContent: boolean
  simulated: boolean
  summary: string
  sourceRecordId?: string | null
  recordedBy: string
  recordedTs: number
}

export interface ChecklistItem {
  id: number
  key: string
  sequence: number
  category: string
  title: string
  method: string
  expected: string
  nature: string
  binding: string
  required: boolean
  evidenceHint: string
  commandHint?: string | null
  status: string
  actual: string
  note: string
  operator?: string | null
  executedTs?: number | null
  evidenceCount: number
  evidence: ChecklistEvidence[]
}

export interface ChecklistSignoff {
  id: number
  runId: string
  signerRole: string
  signerName: string
  signerIdentity: string
  signatureNote: string
  signatureSha256: string
  recordedBy: string
  signedTs: number
}

export interface ChecklistRun {
  id: string
  templateVersion: string
  phase: string
  environment: string
  status: string
  locked: boolean
  title: string
  note: string
  productVersion: string
  configVersion: string
  configContentHash: string
  planSha256: string
  acceptanceReportId?: string | null
  createdBy: string
  createdTs: number
  updatedBy: string
  updatedTs: number
  signedTs?: number | null
  signatureHash?: string | null
  lockedTs?: number | null
  scanFileName?: string | null
  hasScan: boolean
  readiness: { ready: boolean; blockers: string[] }
  counts: { total: number; passed: number; failed: number; notExecuted: number; notApplicable: number; evidence: number; signoffs: number }
  items: ChecklistItem[]
  signoffs: ChecklistSignoff[]
  plainText: string
}

export interface ChecklistRunSummary {
  id: string
  phase: string
  status: string
  locked: boolean
  title: string
  productVersion: string
  configVersion: string
  createdBy: string
  createdTs: number
  signedTs?: number | null
  total: number
  passed: number
  failed: number
  notExecuted: number
  openFindings: number
}

export const deliveryChecklistApi = {
  catalog: async (phase?: string): Promise<ChecklistDefinition[]> =>
    (await http.get<ChecklistDefinition[]>('/delivery-checklist/catalog', { params: { phase } })).data,
  list: async (phase?: string): Promise<ChecklistRunSummary[]> =>
    (await http.get<ChecklistRunSummary[]>('/delivery-checklist/runs', { params: { phase } })).data,
  get: async (id: string): Promise<ChecklistRun> =>
    (await http.get<ChecklistRun>(`/delivery-checklist/runs/${encodeURIComponent(id)}`)).data,
  create: async (payload: { phase: string; environment?: string; title?: string; note?: string; acceptanceReportId?: string }): Promise<ChecklistRun> =>
    (await http.post<ChecklistRun>('/delivery-checklist/runs', payload)).data,
  refreshAutomatic: async (id: string): Promise<ChecklistRun> =>
    (await http.post<ChecklistRun>(`/delivery-checklist/runs/${encodeURIComponent(id)}/refresh`)).data,
  recordItem: async (id: string, itemKey: string, payload: { status: string; actual?: string; note?: string }): Promise<ChecklistRun> =>
    (await http.post<ChecklistRun>(`/delivery-checklist/runs/${encodeURIComponent(id)}/items/${itemKey}/record`, payload)).data,
  addEvidence: async (id: string, itemKey: string, payload: {
    kind: string; sourceRecordId?: string; summary?: string; contentBase64?: string; fileName?: string; contentType?: string; simulated?: boolean
  }): Promise<ChecklistRun> =>
    (await http.post<ChecklistRun>(`/delivery-checklist/runs/${encodeURIComponent(id)}/items/${itemKey}/evidence`, payload)).data,
  addSignoff: async (id: string, payload: { signerRole: string; signerName: string; signerIdentity: string; signatureNote: string }): Promise<ChecklistRun> =>
    (await http.post<ChecklistRun>(`/delivery-checklist/runs/${encodeURIComponent(id)}/signoffs`, payload)).data,
  uploadScan: async (id: string, payload: { fileName: string; contentType: string; contentBase64: string }): Promise<ChecklistRun> =>
    (await http.post<ChecklistRun>(`/delivery-checklist/runs/${encodeURIComponent(id)}/scan`, payload)).data,
  lock: async (id: string): Promise<ChecklistRun> =>
    (await http.post<ChecklistRun>(`/delivery-checklist/runs/${encodeURIComponent(id)}/lock`)).data,
  archive: async (id: string): Promise<{ blob: Blob; manifestSha: string; archiveSha: string }> => {
    const response = await http.get<Blob>(`/delivery-checklist/runs/${encodeURIComponent(id)}/archive`, { responseType: 'blob', timeout: 180000 })
    const header = (name: string): string => String(response.headers[name] ?? '')
    return { blob: response.data, manifestSha: header('x-archive-manifest-sha256'), archiveSha: header('x-archive-sha256') }
  }
}
