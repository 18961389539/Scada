import { http } from './http'

export interface ManualListItem {
  id: number
  role: string
  roleLabel: string
  title: string
  status: string
  version: number
  productVersion: string
  configVersion: string
  updatedBy: string
  updatedTs: number
  publishedBy?: string | null
  publishedTs?: number | null
  conflictCount: number
  sectionCount: number
}

export interface ManualSectionItem {
  key: string
  title: string
  order: number
  requiredPermission: string
  autoText: string
  autoHash: string
  humanText: string
  baseAutoHash: string
  hasHumanEdit: boolean
  conflict: boolean
  conflictReason?: string | null
  visibleObjects: string[]
}

export interface ManualConflictItem {
  sectionKey: string
  title: string
  reason: string
  baseAutoHash: string
  newAutoHash: string
}

export interface ManualSimulatedValue {
  name: string
  tagRef: string
  displayValue: string
  simulated: boolean
}

export interface ManualScreenshotItem {
  key: string
  title: string
  area: string
  width: number
  height: number
  svg: string
  simulatedValues: ManualSimulatedValue[]
  note: string
}

export interface ManualDocumentDetail {
  id: number
  role: string
  roleLabel: string
  title: string
  status: string
  version: number
  productVersion: string
  configVersion: string
  configContentHash: string
  sourceHash: string
  createdBy: string
  createdTs: number
  updatedBy: string
  updatedTs: number
  publishedBy?: string | null
  publishedTs?: number | null
  sections: ManualSectionItem[]
  conflicts: ManualConflictItem[]
  screenshots: ManualScreenshotItem[]
}

export const deliveryManualApi = {
  list: async (): Promise<ManualListItem[]> =>
    (await http.get<ManualListItem[]>('/delivery-manual/')).data,
  get: async (id: number): Promise<ManualDocumentDetail> =>
    (await http.get<ManualDocumentDetail>(`/delivery-manual/${id}`)).data,
  generate: async (role: string, title?: string): Promise<ManualDocumentDetail> =>
    (await http.post<ManualDocumentDetail>('/delivery-manual/generate', { role, title })).data,
  saveSection: async (id: number, sectionKey: string, humanText: string): Promise<ManualDocumentDetail> =>
    (await http.put<ManualDocumentDetail>(`/delivery-manual/${id}/sections/${sectionKey}`, { humanText })).data,
  resolveConflict: async (id: number, sectionKey: string, acceptAuto: boolean): Promise<ManualDocumentDetail> =>
    (await http.post<ManualDocumentDetail>(`/delivery-manual/${id}/conflicts/${sectionKey}/resolve`, { acceptAuto })).data,
  publish: async (id: number): Promise<ManualDocumentDetail> =>
    (await http.post<ManualDocumentDetail>(`/delivery-manual/${id}/publish`)).data,
  render: async (id: number, format: 'html' | 'pdf'): Promise<Blob> =>
    (await http.get<Blob>(`/delivery-manual/${id}/render`, { params: { format }, responseType: 'blob', timeout: 120000 })).data
}
