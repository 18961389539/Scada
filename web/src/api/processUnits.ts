import { http } from './http'

export interface ProcessUnit {
  id: number
  areaId: number
  name: string
  description: string | null
  equipmentModules: string[]
  updatedTs: number
  updatedBy: string
  revision: number
}

export const processUnitApi = {
  list: async (areaId?: number | null) => (await http.get<ProcessUnit[]>('/process-units', { params: areaId != null ? { areaId } : undefined })).data,
  save: async (unit: { id?: number; name: string; areaId: number; description?: string | null; equipmentModules?: string[]; revision?: number }) =>
    (unit.id
      ? await http.put<ProcessUnit>(`/process-units/${unit.id}`, unit)
      : await http.post<ProcessUnit>('/process-units', unit)).data,
  remove: async (id: number) => http.delete(`/process-units/${id}`)
}
