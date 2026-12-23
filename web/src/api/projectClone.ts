import { http } from './http'

export interface ProjectCloneMapping {
  section: string
  sectionLabel: string
  sourceKey: string
  targetKey: string
  action: string
  actionLabel: string
  areas: string[]
  manualReview: string[]
}

export interface ProjectClonePendingBinding { section: string; key: string; field: string; reason: string }

export interface ProjectCloneExternalConnection {
  section: string
  key: string
  protocol: string
  host: string
  port: number
  stationNumber: string
  enabledAfterClone: boolean
}

export interface ProjectCloneExcluded { section: string; sectionLabel: string; count: number; reason: string }

export interface ProjectCloneSafety {
  devicesDisabled: boolean
  devices: number
  calcJobsDisabled: boolean
  calcJobs: number
  writeControlDisabled: boolean
  controlItems: number
  excludedSections: ProjectCloneExcluded[]
  notes: string[]
}

export interface ProjectCloneSummary {
  total: number
  added: number
  reused: number
  conflicts: number
  excluded: number
  pendingBindings: number
  manualReviews: number
}

export interface ProjectClonePreview {
  packId: string
  packName: string
  packVersion: string
  packSource: string
  packChecksum: string
  parameters: Record<string, string>
  baseSha: string
  previewToken: string | null
  mappings: ProjectCloneMapping[]
  summary: ProjectCloneSummary
  pendingBindings: ProjectClonePendingBinding[]
  externalConnections: ProjectCloneExternalConnection[]
  excludedSections: ProjectCloneExcluded[]
  safety: ProjectCloneSafety
  warnings: string[]
  errors: string[]
  forbidden: string[]
  ready: boolean
}

export interface ProjectCloneApplyResult {
  baseSha: string
  versionId: number | null
  previewToken: string | null
  errors: string[]
  forbidden: string[]
  warnings: string[]
  publish: { stage: string; error: string | null } | null
}

export interface ProjectCloneCommitResult {
  apply: ProjectCloneApplyResult
  recordId: number | null
  mappings: ProjectCloneMapping[]
  safety: ProjectCloneSafety
}

export const projectCloneApi = {
  preview: async (packId: string, parameters: Record<string, string>) =>
    (await http.post<ProjectClonePreview>('/project-clone/preview', { packId, parameters })).data,
  commit: async (packId: string, parameters: Record<string, string>, baseSha: string, previewToken: string) =>
    (await http.post<ProjectCloneCommitResult>('/project-clone/commit', { packId, parameters, baseSha, previewToken })).data
}
