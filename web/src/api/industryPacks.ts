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

export interface IndustryPackValidationCheck {
  id: string
  title: string
  status: 'pass' | 'warn' | 'fail' | 'skip' | string
  errors: string[]
  warnings: string[]
}

export interface IndustryPackValidationResult {
  valid: boolean
  errors: string[]
  warnings: string[]
  checks: IndustryPackValidationCheck[]
}

export interface IndustryPackParameterChange {
  key: string
  label: string
  change: string
  before?: string | null
  after?: string | null
  breaking: boolean
}

export interface IndustryPackFieldChange {
  field: string
  before?: string | null
  after?: string | null
}

export interface IndustryPackSectionChange {
  section: string
  key: string
  fields: IndustryPackFieldChange[]
}

export interface IndustryPackDependencyChange {
  packId: string
  before?: string | null
  after?: string | null
  change: string
  satisfied: boolean
  installedVersion?: string | null
}

export interface IndustryPackCompatibilityReport {
  packId: string
  name: string
  installed: boolean
  comparable: boolean
  installedVersion?: string | null
  targetVersion: string
  installedChecksum?: string | null
  targetChecksum?: string | null
  installKind: 'new' | 'upgrade' | 'reinstall' | 'downgrade' | string
  isUpgrade: boolean
  isDowngrade: boolean
  isSameVersion: boolean
  compatible: boolean
  canInstall: boolean
  fromSchemaVersion?: number | null
  toSchemaVersion: number
  schemaCompatible: boolean
  fromMinProductVersion?: string | null
  toMinProductVersion?: string | null
  minProductVersionCompatible: boolean
  productVersion: string
  blockers: string[]
  warnings: string[]
  parameterChanges: IndustryPackParameterChange[]
  added: IndustryPackSectionChange[]
  removed: IndustryPackSectionChange[]
  changed: IndustryPackSectionChange[]
  dependencyChanges: IndustryPackDependencyChange[]
  addedCount: number
  removedCount: number
  changedCount: number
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
  validateManifest: async (manifest: IndustryPackManifest) =>
    (await http.post<IndustryPackValidationResult>('/industry-packs/validate', { manifest })).data,
  validateTemplate: async (packId: string) =>
    (await http.post<IndustryPackValidationResult>(`/industry-packs/templates/${packId}/validate`)).data,
  upgradeDiff: async (packId: string) =>
    (await http.get<IndustryPackCompatibilityReport>(`/industry-packs/templates/${packId}/upgrade-diff`)).data,
  compatibility: async (manifest: IndustryPackManifest) =>
    (await http.post<IndustryPackCompatibilityReport>('/industry-packs/compatibility', { manifest })).data,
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