import { http } from './http'

export interface CaseDefinitionItem {
  key: string
  phase: string
  category: string
  title: string
  description: string
  kind: string
  expected: string
}

export interface CaseEvidenceItem {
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

export interface CaseRetestItem {
  id: number
  findingId: number
  attemptNo: number
  result: string
  note: string
  retestedBy: string
  retestedTs: number
}

export interface CaseFindingItem {
  id: number
  runId: string
  caseId?: number | null
  severity: string
  title: string
  description: string
  status: string
  owner: string
  createdBy: string
  createdTs: number
  closedBy?: string | null
  closedTs?: number | null
  resolutionNote?: string | null
  retests: CaseRetestItem[]
}

export interface CaseSignoffItem {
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

export interface CaseItem {
  id: number
  caseKey: string
  category: string
  title: string
  description: string
  kind: string
  phase: string
  environment: string
  expected: string
  status: string
  actual: string
  note: string
  executor?: string | null
  executedTs?: number | null
  writeTestId?: string | null
  evidence: CaseEvidenceItem[]
  findings: CaseFindingItem[]
}

export interface CaseRunReadiness {
  ready: boolean
  blockers: string[]
}

export interface CaseRunCounts {
  totalCases: number
  passed: number
  failed: number
  notExecuted: number
  pendingVerification: number
  notApplicable: number
  findings: number
  openFindings: number
  evidence: number
  signoffs: number
}

export interface CaseRunDetail {
  id: string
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
  scanContentType?: string | null
  scanSha256?: string | null
  scanUploadedTs?: number | null
  scanUploadedBy?: string | null
  hasScan: boolean
  readiness: CaseRunReadiness
  counts: CaseRunCounts
  cases: CaseItem[]
  findings: CaseFindingItem[]
  signoffs: CaseSignoffItem[]
}

export interface CaseRunSummary {
  id: string
  phase: string
  environment: string
  status: string
  locked: boolean
  title: string
  productVersion: string
  configVersion: string
  createdBy: string
  createdTs: number
  signedTs?: number | null
  totalCases: number
  passed: number
  failed: number
  notExecuted: number
  openFindings: number
}

export const acceptanceCasesApi = {
  catalog: async (phase?: string): Promise<CaseDefinitionItem[]> =>
    (await http.get<CaseDefinitionItem[]>('/project-acceptance/case-catalog', { params: { phase } })).data,
  list: async (phase?: string): Promise<CaseRunSummary[]> =>
    (await http.get<CaseRunSummary[]>('/project-acceptance/case-runs', { params: { phase } })).data,
  get: async (id: string): Promise<CaseRunDetail> =>
    (await http.get<CaseRunDetail>(`/project-acceptance/case-runs/${encodeURIComponent(id)}`)).data,
  create: async (payload: { phase: string; environment: string; title?: string; note?: string; acceptanceReportId?: string }): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>('/project-acceptance/case-runs', payload)).data,
  recordCase: async (runId: string, caseKey: string, payload: { status: string; actual?: string; note?: string; writeTestId?: string }): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>(`/project-acceptance/case-runs/${runId}/cases/${caseKey}/record`, payload)).data,
  addEvidence: async (runId: string, caseKey: string, payload: { kind: string; fileName?: string; contentType?: string; contentBase64?: string; summary?: string; simulated?: boolean; sourceRecordId?: string }): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>(`/project-acceptance/case-runs/${runId}/cases/${caseKey}/evidence`, payload)).data,
  createFinding: async (runId: string, payload: { caseId?: number; severity: string; title: string; description?: string; owner?: string }): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>(`/project-acceptance/case-runs/${runId}/findings`, payload)).data,
  retestFinding: async (runId: string, findingId: number, payload: { result: string; note?: string }): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>(`/project-acceptance/case-runs/${runId}/findings/${findingId}/retest`, payload)).data,
  addSignoff: async (runId: string, payload: { signerRole: string; signerName: string; signerIdentity: string; signatureNote: string }): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>(`/project-acceptance/case-runs/${runId}/signoffs`, payload)).data,
  uploadScan: async (runId: string, payload: { fileName: string; contentType: string; contentBase64: string }): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>(`/project-acceptance/case-runs/${runId}/scan`, payload)).data,
  lock: async (runId: string): Promise<CaseRunDetail> =>
    (await http.post<CaseRunDetail>(`/project-acceptance/case-runs/${runId}/lock`)).data,
  archive: async (runId: string): Promise<{ blob: Blob; manifestSha: string; archiveSha: string }> => {
    const response = await http.get<Blob>(`/project-acceptance/case-runs/${runId}/archive`, { responseType: 'blob', timeout: 180000 })
    const header = (name: string): string => String(response.headers[name] ?? '')
    return { blob: response.data, manifestSha: header('x-archive-manifest-sha256'), archiveSha: header('x-archive-sha256') }
  }
}
