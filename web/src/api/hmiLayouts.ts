import { http } from './http'
export type RegionKind = 'screen' | 'alarmBanner' | 'alarmList' | 'navigation'
export interface HmiRegion {
  id: string
  kind: RegionKind
  screenId?: number | null
  alarmAreaId?: number | null
  alarmDeviceId?: number | null
  alarmScreenId?: number | null
  title?: string | null
  row: number
  col: number
  rowSpan: number
  colSpan: number
}
export interface HmiMonitor { name: string; columns: number; rows: number; previewWidth?: number | null; previewHeight?: number | null; regions: HmiRegion[] }
export interface HmiLayoutDocument { monitors: HmiMonitor[] }
export interface HmiLayout { id: number; name: string; revision: number; updatedTs: number; updatedBy: string; document: HmiLayoutDocument; publishedRevision?: number | null; publishedName?: string | null; publishedTs?: number | null; publishedBy?: string | null; hasDraftChanges?: boolean; manifestFingerprint?: string | null }
export interface HmiLayoutMeta { id: number; name: string | null; revision: number | null; publishedTs: number | null }
export interface HmiManifestLayout { id: number; name: string; revision: number; documentChecksum: string; monitorCount: number }
export interface HmiManifestScreenSymbol { key: string; name: string | null; version: number | null; frozenChecksum: string | null; publishedVersion: number | null; upToDate: boolean }
export interface HmiManifestScreenTemplate { key: string; name: string | null; version: number; checksum: string | null; publishedVersion: number | null; upToDate: boolean }
export interface HmiManifestScreen { id: number; name: string; publishedRevision: number | null; published: boolean; checksum: string | null; symbols: HmiManifestScreenSymbol[]; templates: HmiManifestScreenTemplate[]; tagIds: number[] }
export interface HmiManifestLibraryItem { kind: string; key: string; name: string | null; version: number | null; checksum: string | null; screenIds: number[] }
export interface HmiManifestTag { id: number; name: string | null; deviceId: number | null; deviceName: string | null; areaId: number | null; kind: string | null; writable: boolean; revision: number; checksum: string | null; exists: boolean }
export interface HmiManifestDevice { id: number; name: string | null; protocol: string | null; areaId: number | null; revision: number; checksum: string | null; exists: boolean }
export interface HmiManifestArea { id: number; name: string | null; revision: number; exists: boolean }
export interface HmiManifestBoundObjects { tags: HmiManifestTag[]; devices: HmiManifestDevice[]; areas: HmiManifestArea[] }
export interface HmiManifestCounts { screens: number; symbols: number; templates: number; tags: number; devices: number; areas: number }
export interface HmiLayoutManifest { schemaVersion: number; generatedTs: number; fingerprint: string; layout: HmiManifestLayout; screens: HmiManifestScreen[]; library: HmiManifestLibraryItem[]; boundObjects: HmiManifestBoundObjects; issues: string[]; counts: HmiManifestCounts }
export interface HmiLayoutVersionSummary { revision: number; name: string; publishedTs: number; publishedBy: string; note: string; restoredFromRevision?: number | null; kind: string; manifestFingerprint?: string | null }
export interface HmiLayoutVersion extends HmiLayoutVersionSummary { document: HmiLayoutDocument; screenRevisions?: Record<number, number> | null; manifest?: HmiLayoutManifest | null; manifestMatchesCurrent?: boolean | null }
export interface HmiMonitorMapping { logicalIndex: number; deviceName?: string | null; label?: string | null }
export interface HmiReportedDisplay { deviceName: string; x: number; y: number; width: number; height: number; primary?: boolean }
export interface HmiWorkstationHeartbeat { layoutId?: number | null; loadedLayoutRevision?: number | null; loadedMonitorCount?: number | null; loadedScreenRevisions?: Record<number, number> | null; displays?: HmiReportedDisplay[] | null; loadError?: string | null }
export interface HmiWorkstation { id: number; name: string; description: string | null; layoutId: number | null; allowControl: boolean; updatedTs: number; updatedBy: string; lastSeenTs?: number; online?: boolean; layoutName?: string | null; monitorMap?: HmiMonitorMapping[] | null; monitorMapJson?: string | null; reportedDisplays?: HmiReportedDisplay[] | null; displaysJson?: string | null; runtimeReported?: boolean; expectedLayoutRevision?: number | null; expectedMonitorCount?: number | null; expectedScreenRevisions?: Record<number, number> | null; loadedLayoutId?: number | null; loadedLayoutRevision?: number | null; loadedMonitorCount?: number | null; loadedScreenRevisions?: Record<number, number> | null; runtimeLoadError?: string | null; runtimeReportedTs?: number | null; versionStatus?: string }
export interface HmiLayoutDeleteImpactStation { id: number; name: string; updatedTs: number; allowControl: boolean }
export interface HmiLayoutDeleteImpact { layoutId: number; revision: number; workstations: HmiLayoutDeleteImpactStation[] }
export const WORKSTATION_KEY = 'scada_workstation'
export const WORKSTATION_ID_KEY = 'scada_workstation_id'
export function getLocalWorkstation(): { id: number | null; name: string | null } {
  const raw = localStorage.getItem(WORKSTATION_ID_KEY)
  const id = raw && /^[1-9]\d*$/.test(raw) && Number.isSafeInteger(Number(raw)) ? Number(raw) : null
  return { id, name: localStorage.getItem(WORKSTATION_KEY) }
}
export function setLocalWorkstation(station: Pick<HmiWorkstation, 'id' | 'name'> | null): void {
  if (station) {
    localStorage.setItem(WORKSTATION_ID_KEY, String(station.id))
    localStorage.setItem(WORKSTATION_KEY, station.name)
  } else {
    localStorage.removeItem(WORKSTATION_ID_KEY)
    localStorage.removeItem(WORKSTATION_KEY)
  }
}
export function isLocalWorkstation(station: Pick<HmiWorkstation, 'id' | 'name'>): boolean {
  const local = getLocalWorkstation()
  return localStorage.getItem(WORKSTATION_ID_KEY) != null ? local.id === station.id : local.name === station.name
}
export interface ResolvedWorkstation { workstation: HmiWorkstation; layout: HmiLayout | null }
export const hmiLayoutApi = {
  list: async (draft = false) => (await http.get<HmiLayout[]>('/hmi/layouts', { params: draft ? { draft: true } : undefined })).data,
  publishedMeta: async () => (await http.get<HmiLayoutMeta[]>('/hmi/layouts/published-meta')).data,
  get: async (id: number, draft = false) => (await http.get<HmiLayout>(`/hmi/layouts/${id}`, { params: draft ? { draft: true } : undefined })).data,
  save: async (l: { id?: number; name: string; document: HmiLayoutDocument; revision?: number }) =>
    (l.id ? await http.put<HmiLayout>(`/hmi/layouts/${l.id}`, l) : await http.post<HmiLayout>('/hmi/layouts', l)).data,
  remove: async (id: number, revision: number, expectedWorkstationIds: number[]) =>
    http.delete(`/hmi/layouts/${id}`, { params: { revision, expectedWorkstationIds: expectedWorkstationIds.join(',') } }),
  deleteImpact: async (id: number) => (await http.get<HmiLayoutDeleteImpact>(`/hmi/layouts/${id}/delete-impact`)).data,
  publish: async (id: number, revision: number, note: string) => (await http.post<HmiLayout>(`/hmi/layouts/${id}/publish`, { revision, note })).data,
  rollback: async (id: number, revision: number, targetRevision: number, note: string) => (await http.post<HmiLayout>(`/hmi/layouts/${id}/rollback`, { revision, targetRevision, note })).data,
  versions: async (id: number) => (await http.get<HmiLayoutVersionSummary[]>(`/hmi/layouts/${id}/versions`, { params: { limit: 200 } })).data,
  version: async (id: number, revision: number) => (await http.get<HmiLayoutVersion>(`/hmi/layouts/${id}/versions/${revision}`)).data,
  manifest: async (id: number, targetRevision?: number) => (await http.get<HmiLayoutManifest>(`/hmi/layouts/${id}/manifest`, { params: targetRevision != null ? { targetRevision } : undefined })).data,
  workstations: async () => (await http.get<HmiWorkstation[]>('/hmi/workstations')).data,
  saveWorkstation: async (w: { id?: number; name: string; description: string | null; layoutId: number | null; allowControl: boolean; expectedUpdatedTs?: number }) =>
    (w.id ? await http.put<HmiWorkstation>(`/hmi/workstations/${w.id}`, w) : await http.post<HmiWorkstation>('/hmi/workstations', w)).data,
  removeWorkstation: async (id: number, updatedTs: number) => http.delete(`/hmi/workstations/${id}`, { params: { updatedTs } }),
  resolve: async (name: string) => (await http.get<ResolvedWorkstation>('/hmi/workstations/resolve', { params: { name } })).data,
  saveMonitorMap: async (id: number, mappings: HmiMonitorMapping[]) =>
    (await http.put<HmiWorkstation>(`/hmi/workstations/${id}/monitor-map`, mappings)).data,
  heartbeat: async (id: number, payload?: HmiWorkstationHeartbeat) => (await http.post<HmiWorkstation>(`/hmi/workstations/${id}/heartbeat`, payload ?? undefined)).data,
  resolveLocal: async (): Promise<ResolvedWorkstation | null> => {
    const id = localStorage.getItem(WORKSTATION_ID_KEY)
    const name = localStorage.getItem(WORKSTATION_KEY)
    if (id == null && !name) return null
    const resolved = (await http.get<ResolvedWorkstation>('/hmi/workstations/resolve', { params: id != null ? { id } : { name } })).data
    // A delayed response must not undo a newer binding made in another window.
    if (localStorage.getItem(WORKSTATION_ID_KEY) === id && localStorage.getItem(WORKSTATION_KEY) === name) setLocalWorkstation(resolved.workstation)
    return resolved
  }
}
