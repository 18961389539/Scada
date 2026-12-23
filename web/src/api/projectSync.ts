import { http } from './http'

export interface ProjectSyncBaseline {
  id: number
  baselineKey: string
  version: number
  name: string
  source: string
  contentSha256: string
  summary: Record<string, number>
  note: string
  createdBy: string
  createdTs: number
}

export interface ProjectSyncSite {
  id: number
  siteId: string
  name: string
  baselineKey: string
  enabled: boolean
  appliedBaselineId: number | null
  appliedBaselineVersion: number | null
  appliedBaselineSha256: string
  liveSha256: string
  lockedFields: string[]
  lastReceiptId: string | null
  updatedBy: string
  updatedTs: number
  publishState: string
  pendingReceiptId: string | null
  pendingBaselineVersion: number | null
  pendingTargetSha256: string
}

export interface ProjectSyncChangeRow {
  section: string
  sectionLabel: string
  objectKey: string
  field: string
  baseValue: string
  masterValue: string
  liveValue: string
  resultValue: string
  outcome: string
  outcomeLabel: string
  locked: boolean
  conflict: boolean
}

export interface ProjectSyncRisk {
  level: string
  code: string
  message: string
}

export interface ProjectSyncDependency {
  kind: string
  target: string
  requiredBy: string
  satisfied: boolean
  detail: string
}

export interface ProjectSyncSummary {
  totalRows: number
  masterUpdated: number
  added: number
  removed: number
  siteKept: number
  locked: number
  conflicts: number
  siteOnly: number
}

export interface ProjectSyncPlan {
  planId: string
  siteId: string
  baselineId: number
  baselineVersion: number
  baselineSha256: string
  previousBaselineId: number | null
  previousBaselineVersion: number | null
  previousBaselineSha256: string
  liveSha256: string
  mergedSha256: string
  rollbackSha256: string
  rollbackSnapshotSha256: string
  rollbackBaselineId: number | null
  rollbackBaselineVersion: number | null
  status: string
  ready: boolean
  errors: string[]
  warnings: string[]
  changes: ProjectSyncChangeRow[]
  risks: ProjectSyncRisk[]
  dependencies: ProjectSyncDependency[]
  summary: ProjectSyncSummary
  createdBy: string
  createdTs: number
  publishedBy: string | null
  publishedTs: number | null
  receiptId: string | null
  lockedFields: string[]
  appliedBy: string | null
  appliedTs: number | null
}

export interface ProjectSyncReceipt {
  receiptId: string
  planId: string
  siteId: string
  baselineId: number
  baselineVersion: number
  baselineSha256: string
  targetSha256: string
  snapshotSha256: string
  rollbackBaselineId: number | null
  rollbackBaselineVersion: number | null
  rollbackSha256: string
  status: string
  error: string | null
  baselineAdvanced: boolean
  publishedBy: string
  publishedTs: number
  appliedSha256: string
  appliedBy: string | null
  appliedTs: number | null
  applyAttempts: number
}

export interface ProjectSyncPublishResult {
  receipt: ProjectSyncReceipt
  site: ProjectSyncSite
}

export interface ProjectSyncApplyReceiptRequest {
  receiptId?: string
  siteId?: string
  baselineVersion?: number
  targetSha256?: string
  success: boolean
  error?: string
  appliedBy?: string
}

export interface ProjectSyncApplyResult {
  receipt: ProjectSyncReceipt
  site: ProjectSyncSite
  duplicate: boolean
}

export const projectSyncApi = {
  baselines: async (baselineKey?: string): Promise<ProjectSyncBaseline[]> =>
    (await http.get<ProjectSyncBaseline[]>('/project-sync/baselines', { params: { baselineKey } })).data,
  createBaseline: async (body: { baselineKey: string; name: string; note?: string }): Promise<ProjectSyncBaseline> =>
    (await http.post<ProjectSyncBaseline>('/project-sync/baselines', body)).data,
  sites: async (): Promise<ProjectSyncSite[]> => (await http.get<ProjectSyncSite[]>('/project-sync/sites')).data,
  registerSite: async (body: {
    siteId: string
    name: string
    baselineKey: string
    livePackage: unknown
    enabled?: boolean
  }): Promise<ProjectSyncSite> => (await http.post<ProjectSyncSite>('/project-sync/sites', body)).data,
  updateSnapshot: async (siteId: string, livePackage: unknown): Promise<ProjectSyncSite> =>
    (await http.post<ProjectSyncSite>(`/project-sync/sites/${siteId}/snapshot`, { package: livePackage })).data,
  updateLocks: async (siteId: string, fields: string[]): Promise<ProjectSyncSite> =>
    (await http.put<ProjectSyncSite>(`/project-sync/sites/${siteId}/locks`, { fields })).data,
  setEnabled: async (siteId: string, enabled: boolean): Promise<ProjectSyncSite> =>
    (await http.put<ProjectSyncSite>(`/project-sync/sites/${siteId}/enabled`, { enabled })).data,
  preview: async (siteId: string, baselineId?: number): Promise<ProjectSyncPlan> =>
    (await http.post<ProjectSyncPlan>('/project-sync/plans/preview', { siteId, baselineId })).data,
  getPlan: async (planId: string): Promise<ProjectSyncPlan> =>
    (await http.get<ProjectSyncPlan>(`/project-sync/plans/${planId}`)).data,
  publish: async (planId: string, note?: string): Promise<ProjectSyncPublishResult> =>
    (await http.post<ProjectSyncPublishResult>(`/project-sync/plans/${planId}/publish`, { note })).data,
  receipts: async (siteId: string): Promise<ProjectSyncReceipt[]> =>
    (await http.get<ProjectSyncReceipt[]>(`/project-sync/sites/${siteId}/receipts`)).data,
  applyReceipt: async (receiptId: string, body: ProjectSyncApplyReceiptRequest): Promise<ProjectSyncApplyResult> =>
    (await http.post<ProjectSyncApplyResult>(`/project-sync/receipts/${receiptId}/apply`, body)).data,
  downloadReceiptPackage: async (receiptId: string): Promise<Blob> =>
    (await http.get<Blob>(`/project-sync/receipts/${receiptId}/package`, { responseType: 'blob' })).data
}
