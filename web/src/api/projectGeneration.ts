import { http } from './http'

export interface GenFieldChange {
  field: string
  old?: string | null
  new?: string | null
}

export interface GenDiffEntry {
  section: string
  key: string
  action: string
  changes: GenFieldChange[]
  note?: string | null
}

export interface GenSectionDiff {
  section: string
  label: string
  add: number
  update: number
  rename: number
  skip: number
  unchanged: number
  total: number
  entries: GenDiffEntry[]
  truncated: boolean
}

export interface GenConflict {
  code: string
  severity: string
  target: string
  message: string
  fileName?: string | null
  row?: number | null
}

export interface GenCounts {
  devices: number
  assets: number
  tags: number
  alarmRules: number
  screens: number
  maintenancePlans: number
  testCases: number
}

export interface GenActionCounts {
  add: number
  update: number
  rename: number
  skip: number
  unchanged: number
}

export interface GenSourceSummary {
  fileName: string
  kind: string
  label: string
  rows: number
  accepted: number
  warnings: number
  errors: number
}

export interface GenPreview {
  token: string
  expiresAt: number
  baseFingerprint: string
  canApply: boolean
  planned: GenCounts
  actions: GenActionCounts
  sources: GenSourceSummary[]
  sections: GenSectionDiff[]
  conflicts: GenConflict[]
  warnings: string[]
  truncated: boolean
}

export interface GenApplyResult {
  batch: GenBatch
  warnings: string[]
}

export interface GenBatch {
  id: string
  createdTs: number
  createdBy: string
  note: string
  strategy: string
  planned: GenCounts
  actions: GenActionCounts
  versionBeforeId?: number | null
  versionAfterId?: number | null
  runtimeReloaded: boolean
  reloadWarning?: string | null
  rolledBackTs?: number | null
  rolledBackBy?: string | null
  rollbackVersionId?: number | null
}

export interface GenTemplate {
  kind: string
  label: string
  fileName: string
  headers: string[]
  sampleRow: string[]
  hint: string
}

const base = '/project-generation'

export const projectGenerationApi = {
  templates: async (): Promise<GenTemplate[]> => (await http.get<GenTemplate[]>(`${base}/templates`)).data,

  preview: async (files: File[], kinds: string[], strategy: string, note: string): Promise<GenPreview> => {
    const form = new FormData()
    for (const file of files) form.append('files', file, file.name)
    form.append('kinds', kinds.join(','))
    form.append('strategy', strategy)
    form.append('note', note)
    return (await http.post<GenPreview>(`${base}/preview`, form, { timeout: 300000 })).data
  },

  apply: async (token: string, reason: string): Promise<GenApplyResult> =>
    (await http.post<GenApplyResult>(`${base}/apply`, { token, reason }, { timeout: 300000 })).data,

  batches: async (limit = 30): Promise<GenBatch[]> =>
    (await http.get<GenBatch[]>(`${base}/batches`, { params: { limit } })).data,

  rollback: async (id: string, reason: string): Promise<GenBatch> =>
    (await http.post<GenBatch>(`${base}/batches/${encodeURIComponent(id)}/rollback`, { reason }, { timeout: 300000 })).data
}
