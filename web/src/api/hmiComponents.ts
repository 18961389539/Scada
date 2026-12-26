import { http } from './http'
import type {
  HmiComponentPackageView, HmiComponentPrecheckResult, HmiComponentCatalogSnapshot, HmiComponentOperationResult
} from '../screens/hmiComponents'

function packageForm(file: File): FormData {
  const form = new FormData()
  form.append('file', file, file.name || 'component.zip')
  return form
}

export const hmiComponentApi = {
  list: async () => (await http.get<HmiComponentPackageView[]>('/hmi/components')).data,
  lifecycle: async () => (await http.get<HmiComponentCatalogSnapshot>('/hmi/components/lifecycle')).data,
  precheck: async (file: File) => (await http.post<HmiComponentPrecheckResult>('/hmi/components/precheck', packageForm(file), { timeout: 60000 })).data,
  install: async (file: File) => (await http.post<HmiComponentOperationResult>('/hmi/components/install', packageForm(file), { timeout: 120000 })).data,
  upgrade: async (file: File) => (await http.post<HmiComponentOperationResult>('/hmi/components/upgrade', packageForm(file), { timeout: 120000 })).data,
  rollback: async (key: string) => (await http.post<HmiComponentOperationResult>(`/hmi/components/${encodeURIComponent(key)}/rollback`, {}, { timeout: 120000 })).data
}
