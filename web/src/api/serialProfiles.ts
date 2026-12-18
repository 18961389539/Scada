import { http } from './http'

export interface SerialPortOwner {
  kind: 'profile' | 'config' | 'channel' | 'device' | 'scanner' | string
  name: string
  port: string
  id?: number | null
}

export interface SerialPortScan {
  ports: string[]
  status: 'discovered' | 'none' | 'failed'
  error?: string | null
  owners: SerialPortOwner[]
}

export interface SerialProfileReferenceTask {
  jobId: number
  jobName: string
  published: boolean
  draft: boolean
  publishedUncertain: boolean
  draftUncertain: boolean
}

export interface SerialProfileReferences {
  name: string
  publishedReferenced: boolean
  draftReferenced: boolean
  uncertain: boolean
  tasks: SerialProfileReferenceTask[]
}

export interface SerialProfileInfo {
  id: number | null
  name: string
  source: 'database' | 'config'
  editable: boolean
  description: string
  enabled: boolean
  port: string
  baudRate: number
  dataBits: number
  parity: 'None' | 'Odd' | 'Even'
  stopBits: 'One' | 'Two'
  encoding: string
  newLine: string
  readTimeoutMs: number
  maxReplyChars: number
  dtrEnable: boolean
  rtsEnable: boolean
  revision: number
  conflict?: string | null
  lastUsedAt?: number | null
  lastOk?: boolean | null
  lastError?: string | null
  lastElapsedMs?: number | null
  lastRevision?: number | null
  lastStale?: boolean | null
  publishedReferences: number
  draftReferences: number
  referencesUncertain: boolean
}

export interface SerialProfileList {
  items: SerialProfileInfo[]
  workerCount: number
  effectiveWorkerCount: number
  serialReady: boolean
}

export interface SerialProfileInput {
  name: string
  description: string
  enabled: boolean
  port: string
  baudRate: number
  dataBits: number
  parity: 'None' | 'Odd' | 'Even'
  stopBits: 'One' | 'Two'
  encoding: string
  newLine: string
  readTimeoutMs: number
  maxReplyChars: number
  dtrEnable: boolean
  rtsEnable: boolean
  revision?: number
}

export const serialProfileApi = {
  list: async (signal?: AbortSignal) => (await http.get<SerialProfileList>('/serial-profiles', { signal })).data,
  ports: async (params?: { exceptProfileId?: number | null; exceptConfigName?: string | null }) => {
    const query: Record<string, number | string> = {}
    if (params?.exceptProfileId != null) query.exceptProfileId = params.exceptProfileId
    if (params?.exceptConfigName) query.exceptConfigName = params.exceptConfigName
    return (await http.get<SerialPortScan>('/serial-profiles/ports', { params: query })).data
  },
  references: async (id: number) => (await http.get<SerialProfileReferences>(`/serial-profiles/${id}/references`)).data,
  create: async (input: SerialProfileInput) => (await http.post<SerialProfileInfo>('/serial-profiles', input)).data,
  update: async (id: number, input: SerialProfileInput) => (await http.put<SerialProfileInfo>(`/serial-profiles/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/serial-profiles/${id}`)
}
