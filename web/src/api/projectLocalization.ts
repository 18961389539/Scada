import { http } from './http'

export interface ProjectLocalizationTextEntry {
  textId: string
  section: string
  sectionLabel: string
  objectKey: string
  fieldPath: string
  sourceText: string
  critical: boolean
}

export interface ProjectLocalizationCatalog {
  entries: ProjectLocalizationTextEntry[]
  summary: {
    total: number
    sections: number
    critical: number
    bySection: Record<string, number>
  }
  catalogSha256: string
}

export interface ProjectLocalizationImportRow {
  rowNumber: number
  textId: string
  section: string
  sectionLabel: string
  objectKey: string
  fieldPath: string
  sourceText: string
  translation: string
  critical: boolean
  translated: boolean
  reviewed: boolean
  status: string
  flagged: boolean
  issues: string[]
}

export interface ProjectLocalizationImportPreview {
  draftVersionId: number | null
  locale: string
  totalRows: number
  catalogTotal: number
  missingFromImport: number
  validRows: number
  flaggedRows: number
  untranslated: number
  critical: number
  criticalUnreviewed: number
  rows: ProjectLocalizationImportRow[]
  errors: string[]
  ready: boolean
}

export interface ProjectLocalizationVersion {
  id: number
  locale: string
  version: number
  status: string
  source: string
  catalogSha256: string
  contentSha256: string
  summary: {
    total: number
    translated: number
    untranslated: number
    critical: number
    criticalUnreviewed: number
    flagged: number
  }
  note: string
  createdBy: string
  createdTs: number
  publishedBy: string | null
  publishedTs: number | null
  reviewedTextIds: string[]
}

export interface ProjectLocalizationRuntimeEntry {
  textId: string
  section: string
  sectionLabel: string
  objectKey: string
  fieldPath: string
  sourceText: string
  translation: string | null
  effectiveText: string
  fallbackToSource: boolean
  critical: boolean
}

export interface ProjectLocalizationRuntime {
  locale: string
  activeVersionId: number | null
  version: number | null
  contentSha256: string | null
  publishedBy: string | null
  publishedTs: number | null
  total: number
  translated: number
  fallbackToSource: number
  entries: ProjectLocalizationRuntimeEntry[]
}

export interface ProjectLocalizationImportPayload {
  locale: string
  fileName?: string
  fileBase64?: string
  rows?: { textId: string; sourceText?: string; translation: string }[]
  note?: string
}

export const projectLocalizationApi = {
  catalog: async (): Promise<ProjectLocalizationCatalog> =>
    (await http.post<ProjectLocalizationCatalog>('/project-localization/catalog', {})).data,
  exportXlsx: async (locale: string): Promise<Blob> =>
    (await http.get<Blob>('/project-localization/export', { params: { locale }, responseType: 'blob', timeout: 180000 })).data,
  importPreview: async (body: ProjectLocalizationImportPayload): Promise<ProjectLocalizationImportPreview> =>
    (await http.post<ProjectLocalizationImportPreview>('/project-localization/import/preview', body, { timeout: 180000 })).data,
  versions: async (locale: string): Promise<ProjectLocalizationVersion[]> =>
    (await http.get<ProjectLocalizationVersion[]>('/project-localization/versions', { params: { locale } })).data,
  publish: async (id: number, reviewedTextIds: string[], note?: string): Promise<ProjectLocalizationVersion> =>
    (await http.post<ProjectLocalizationVersion>(`/project-localization/versions/${id}/publish`, { reviewedTextIds, note })).data,
  activate: async (id: number): Promise<ProjectLocalizationVersion> =>
    (await http.post<ProjectLocalizationVersion>(`/project-localization/versions/${id}/activate`, {})).data,
  runtime: async (locale: string): Promise<ProjectLocalizationRuntime> =>
    (await http.post<ProjectLocalizationRuntime>('/project-localization/runtime', { locale })).data
}
