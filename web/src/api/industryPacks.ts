import { http } from './http'

export interface IndustryPackParameter {
  key: string
  label: string
  type: 'string' | 'number' | string
  default?: string | null
  required: boolean
  pattern?: string | null
  maxLength?: number | null
  min?: number | null
  max?: number | null
  description?: string | null
}

export interface IndustryPackAttachment {
  key: string
  name: string
  kind: string
  mediaType: string
  file?: string | null
  content?: string | null
  sha256?: string
  bytes?: number
}

export interface IndustryPackManifest {
  format: number
  packId: string
  name: string
  version: string
  schemaVersion: number
  minProductVersion?: string
  source: string
  industry?: string
  description?: string
  parameters?: IndustryPackParameter[]
  dependencies?: { packId: string; version: string }[]
  attachments?: IndustryPackAttachment[]
  checksum?: string
  payload?: unknown
}

export interface IndustryPackTemplateSummary {
  packId: string
  name: string
  industry: string
  description: string
  version: string
  source: string
  minProductVersion: string
  sections: Record<string, number>
  parameters: IndustryPackParameter[]
  installed: boolean
  installedVersion?: string | null
  installedTs?: number | null
}

export interface IndustryPackAttachmentStatus {
  key: string
  name: string
  kind: string
  mediaType: string
  verified: boolean
  bytes: number
  sha256: string
}

export interface IndustryPackVerification {
  packId: string
  name: string
  version: string
  source: string
  schemaVersion: number
  minProductVersion: string
  productVersion: string
  sourceVerified: boolean
  versionCompatible: boolean
  checksumVerified: boolean
  checksum: string
  attachments: IndustryPackAttachmentStatus[]
}

export interface IndustryPackResult {
  baseSha: string | null
  versionId: number | null
  previewToken?: string | null
  saved: boolean
  publish: { stage: string; error: string | null; status?: unknown } | null
  status?: unknown
  verification?: IndustryPackVerification | null
  pack?: IndustryPackVerification | null
  parameters?: Record<string, string> | null
  skipped: number
  counts: Record<string, number>
  entries: { section: string; key: string; action: string }[]
  errors: string[]
  forbidden: string[]
  warnings: string[]
}

export interface InstalledIndustryPack {
  packId: string
  name: string
  version: string
  source: string
  schemaVersion: number
  minProductVersion: string
  attachmentCount: number
  checksum: string
  installedTs: number
  installedBy: string
}

export const industryPackApi = {
  listInstalled: async () => (await http.get<InstalledIndustryPack[]>('/industry-packs')).data,
  listTemplates: async () => (await http.get<IndustryPackTemplateSummary[]>('/industry-packs/templates')).data,
  previewTemplate: async (packId: string, parameters: Record<string, string>) =>
    (await http.post<IndustryPackResult>(`/industry-packs/templates/${packId}/preview`, { parameters })).data,
  installTemplate: async (packId: string, parameters: Record<string, string>, baseSha: string, previewToken: string) =>
    (await http.post<IndustryPackResult>(`/industry-packs/templates/${packId}/install`, { parameters, baseSha, previewToken })).data,
  preview: async (manifest: IndustryPackManifest, parameters?: Record<string, string>) =>
    (await http.post<IndustryPackResult>('/industry-packs/preview', { manifest, parameters })).data,
  install: async (manifest: IndustryPackManifest, parameters: Record<string, string> | undefined, baseSha: string, previewToken: string) =>
    (await http.post<IndustryPackResult>('/industry-packs/install', { manifest, parameters, baseSha, previewToken })).data,
  exportPack: async (packId: string, version?: string) =>
    (await http.get(`/industry-packs/${packId}/export`, { params: version ? { version } : undefined, responseType: 'blob' })).data as Blob
}