import { http } from './http'
import type { LibraryItem, ScreenDocument } from '../screens/model'
export interface LibraryInput { key: string; name: string; category: string; kind: 'symbol' | 'template'; svg?: string | null; document?: ScreenDocument | null; placeholders?: string[]; width: number; height: number; revision?: number }
export interface LibraryVersion {
  id: number; itemId: number; version: number; name: string; category: string; kind: 'symbol' | 'template'
  svg: string | null; width: number; height: number; checksum: string; changeNote: string
  createdTs: number; createdBy: string; publishedTs: number; publishedBy: string
  document: ScreenDocument | null; placeholders: string[]
}
export interface LibraryUpgradeItem {
  id: number; key: string; name: string; kind: 'symbol' | 'template'; latestVersion: number; publishedVersion: number
  hasUnpublishedChanges: boolean; targetVersion: number | null; targetSource: string; checksum: string
}
export interface LibraryUpgradeScreen {
  id: number; name: string; publishedRevision: number | null; published: boolean
  draftAffected: boolean; publishedAffected: boolean; indirect: boolean; viaTemplates: string[]
  currentVersion: number | null; targetVersion: number | null; change: string; status: string
  layouts: string[]; workstations: string[]
}
export interface LibraryUpgradeTemplate { key: string; name: string; version: number | null; referencesSymbol: boolean; screens: string[] }
export interface LibraryUpgradeSummary {
  affectedScreens: number; publishedScreens: number; draftOnlyScreens: number
  upgradeAvailable: number; upToDate: number; requiresRepublish: number; templates: number; layouts: number; workstations: number
}
export interface LibraryUpgradeImpact {
  item: LibraryUpgradeItem; screens: LibraryUpgradeScreen[]; templates: LibraryUpgradeTemplate[]
  layouts: string[]; workstations: string[]; summary: LibraryUpgradeSummary; issues: string[]
}
export interface LibraryUpgradePreview {
  itemId: number; itemKey: string; itemKind: string; targetVersion: number | null
  screenId: number; name: string; publishedRevision: number | null; fromDraft: boolean
  document: ScreenDocument | null; issues: { nodeId: string; message: string }[]
}
export const hmiLibraryApi = {
  list: async () => (await http.get<LibraryItem[]>('/hmi/library')).data,
  create: async (item: LibraryInput) => (await http.post<{ item: LibraryItem; usedBy: string[] }>('/hmi/library', item)).data,
  update: async (id: number, item: LibraryInput) => (await http.put<{ item: LibraryItem; usedBy: string[] }>(`/hmi/library/${id}`, item)).data,
  remove: async (id: number) => http.delete(`/hmi/library/${id}`),
  import: async (items: LibraryInput[]) => (await http.post<{ added: number; updated: number }>('/hmi/library/import', items)).data,
  versions: async (id: number) => (await http.get<LibraryVersion[]>(`/hmi/library/${id}/versions`)).data,
  version: async (id: number, version: number) => (await http.get<LibraryVersion>(`/hmi/library/${id}/versions/${version}`)).data,
  publish: async (id: number, revision: number, changeNote?: string) =>
    (await http.post<{ item: LibraryItem; version: LibraryVersion; unchanged: boolean }>(`/hmi/library/${id}/publish`, { revision, changeNote })).data,
  restore: async (id: number, version: number, revision: number) =>
    (await http.post<{ item: LibraryItem; restoredVersion: number }>(`/hmi/library/${id}/versions/${version}/restore`, { revision })).data,
  upgradeImpact: async (id: number, version?: number) =>
    (await http.get<LibraryUpgradeImpact>(`/hmi/library/${id}/upgrade-impact`, { params: version != null ? { version } : undefined })).data,
  upgradePreview: async (id: number, screenId: number, version?: number) =>
    (await http.get<LibraryUpgradePreview>(`/hmi/library/${id}/upgrade-preview/${screenId}`, { params: version != null ? { version } : undefined })).data,
  syncInstances: async (id: number) =>
    (await http.post<{ screens: string[]; instanceCount: number }>(`/hmi/library/${id}/sync-instances`, {})).data
}
