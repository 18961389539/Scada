import type { components } from './contract'
import { http } from './http'

export type ConflictResolution = NonNullable<components['schemas']['ConflictResolution']>
export interface FieldChange { field: string; old: string | null; new: string | null }
export interface PlanEntry { section: string; sectionLabel: string; key: string; finalKey: string; action: 'add' | 'update' | 'rename' | 'skip' | 'delete'; areas: string[]; changes: FieldChange[] }
export interface PublishInfo { stage: 'done' | 'alarms' | 'runtime'; error: string | null; status?: PublishStatus | null }
export interface ImpactItem { id: number | null; name: string; action: string; refs: string[] }
export interface ProjectChangeRow {
  section: string; sectionLabel: string; object: string; objectKey: string; action: string
  property: string; propertyLabel: string; oldValue: string | null; newValue: string | null
}
export interface DeletedTagReference { category: string; categoryLabel: string; id: number; name: string; detail: string | null }
export interface DeletedTagReferenceGroup { tagKey: string; tagName: string; references: DeletedTagReference[]; locations: string[] }
export interface PrecheckItem { key: string; label: string; passed: boolean; blocking: boolean; detail: string }
export interface PrecheckGuarantees {
  historyUntouched: boolean; productionDataUntouched: boolean; controlActionsExecuted: boolean
  historyStatement: string; controlStatement: string; atomicPublishStatement: string
}
export interface ProjectPrecheck { passed: boolean; summary: string; items: PrecheckItem[]; guarantees: PrecheckGuarantees }
export interface PlanImpact {
  writableTags: ImpactItem[]; inUseRecipes: ImpactItem[]; runningScreens: ImpactItem[]; alarmRules: ImpactItem[]; activeBatches: ImpactItem[]
}
export interface GatewayApplyStatus {
  id: number; name: string; enabled: boolean; online: boolean; agentVersion: string | null
  currentRevision: string | null; appliedRevision: string | null; applied: boolean; lastSeenTs: number; error: string | null
}
export interface PublishStatus {
  saved: boolean; versionId: number | null; runtimeLoaded: boolean; runtimeError: string | null
  gatewaysApplied: boolean; gateways: GatewayApplyStatus[]
}
export interface RuntimeSnapshotInfo { version: number; collectionVersion: number; loadedAt: number; deviceCount: number; tagCount: number; alarmRuleCount: number }
export interface DeviceConnectionState { id: number; name: string; enabled: boolean; online: boolean; error: string | null; gatewayId: number | null }
export interface RollbackVerification {
  versionId: number; runtime: RuntimeSnapshotInfo; devices: DeviceConnectionState[]; gateways: GatewayApplyStatus[]
  gatewaysApplied: boolean; siteSettingsPreserved: boolean; localCredentialsPreserved: boolean; listenAddresses: string[]
}
export interface PlanView {
  baseSha: string | null; versionId: number | null; saved?: boolean; previewToken?: string | null; publish?: PublishInfo | null
  status?: PublishStatus | null; verification?: RollbackVerification | null; impact?: PlanImpact | null
  precheck?: ProjectPrecheck | null; changeReason?: string | null; operatorName?: string | null
  compatibilityUpgrades?: string[]; deletedTagReferences?: DeletedTagReferenceGroup[]; changeRows?: ProjectChangeRow[]
  counts: Record<string, number>; entries: PlanEntry[]; hidden: number
  errors: string[]; forbidden: string[]; warnings: string[]
}
export interface ConfigVersion {
  id: number; kind: string; note: string; changeReason?: string; previousVersionId?: number | null
  createdTs: number; createdBy: string; contentSha256: string; summary: Record<string, number>
}
export interface ConfigVersionPage { total: number; page: number; pageSize: number; items: ConfigVersion[] }
export interface VersionQuery {
  page?: number; pageSize?: number; version?: number; note?: string; createdBy?: string; reason?: string
  fromTs?: number; toTs?: number; kind?: string
}
// 工程包是任意 JSON：只固定控制台展示用到的字段，其余键透传给服务端做校验。
export interface ProjectPackage {
  exportedTs?: number
  exportedBy?: string
  partial?: boolean
  [key: string]: unknown
}

const reasonConfig = (reason?: string) => {
  const value = reason?.trim()
  return value ? { headers: { 'X-Scada-Reason': value } } : {}
}

export const projectApi = {
  versions: async (query?: VersionQuery) => (await http.get<ConfigVersionPage>('/project/versions', { params: query })).data,
  snapshot: async (note: string, reason?: string) => (await http.post<ConfigVersion>('/project/versions', { note, reason }, reasonConfig(reason))).data,
  diff: async (from: string, to: string) => (await http.get<PlanView>('/project/diff', { params: { from, to } })).data,
  exportPackage: async () => (await http.get('/project/export', { responseType: 'blob' })).data as Blob,
  downloadVersion: async (id: number) => (await http.get(`/project/versions/${id}/download`, { responseType: 'blob' })).data as Blob,
  rollbackPreview: async (id: number) => (await http.post<PlanView>(`/project/versions/${id}/rollback/preview`)).data,
  rollback: async (id: number, baseSha: string, previewToken: string, reason?: string) =>
    (await http.post<PlanView>(`/project/versions/${id}/rollback`, { baseSha, previewToken, reason }, { timeout: 120000, ...reasonConfig(reason) })).data,
  retryPublish: async (id: number) => (await http.post<PublishInfo>(`/project/versions/${id}/publish`)).data,
  importPreview: async (pkg: ProjectPackage, resolution: ConflictResolution, resolutions: Record<string, ConflictResolution>, reason?: string) =>
    (await http.post<PlanView>('/project/import/preview', { package: pkg, resolution, resolutions, reason }, { timeout: 120000, ...reasonConfig(reason) })).data,
  importApply: async (pkg: ProjectPackage, resolution: ConflictResolution, resolutions: Record<string, ConflictResolution>, baseSha: string, previewToken: string, reason?: string) =>
    (await http.post<PlanView>('/project/import', { package: pkg, resolution, resolutions, baseSha, previewToken, reason }, { timeout: 120000, ...reasonConfig(reason) })).data
}
