import { http } from './http'

export interface KioskPlaylistScreen {
  id: number
  name: string
  publishedRevision: number | null
  tagIds: number[]
}

export interface KioskPlaylist {
  id: number
  name: string
  screenIds: number[]
  intervalSeconds: number
  monitorOnly: boolean
  revision: number
  updatedTs: number
  updatedBy: string
  ackRevision: number | null
  ackTs: number | null
  ackBy: string | null
  pauseOnAlarm?: boolean
  pauseAlarmLevels?: string[]
  screens?: KioskPlaylistScreen[]
}

export interface KioskPlaylistRequest {
  name: string
  screenIds: number[]
  intervalSeconds: number
  monitorOnly: boolean
  pauseOnAlarm?: boolean
  pauseAlarmLevels?: string[]
  revision?: number
}

export interface KioskDuty {
  dutyId: string
  playlistId: number
  terminalId: string
  userId: number
  userName: string
  siteName: string
  startedTs: number
  expiresTs: number
  screenId: number | null
  screenRevision: number | null
  lastValidDataTs: number | null
  lastSeenTs: number
}

export interface KioskPlaylistAck {
  id: number
  ackRevision: number
  ackTs: number
  ackBy: string
  confirmationId?: number | null
  alreadyConfirmed?: boolean
  dutyId?: string | null
}

export interface KioskDisplayStatus {
  dutyId: string
  terminalId: string
  userId: number
  userName: string
  screenId: number | null
  screenName: string | null
  screenRevision: number | null
  siteName: string
  lastValidDataTs: number | null
  lastSeenTs: number
  startedTs: number
  online: boolean
}

export interface KioskDwellRecord {
  id: number
  entryId: string
  dutyId: string
  terminalId: string
  userId: number
  userName: string
  screenId: number
  screenRevision: number | null
  playlistRevision: number
  trigger: string
  startedTs: number
  endedTs: number
  durationMs: number
  endReason: string
  recordedTs: number
}

export interface KioskDwellEntry {
  entryId: string
  screenId: number
  screenRevision?: number | null
  playlistRevision?: number | null
  startedTs: number
  endedTs: number
  trigger?: string
  endReason?: string
}

export interface KioskConfirmationRecord {
  id: number
  playlistRevision: number
  dutyId: string
  terminalId: string
  userId: number
  userName: string
  workstation: string | null
  screenId: number | null
  screenRevision: number | null
  requestId: string | null
  confirmedTs: number
}

export interface KioskDutyHeartbeat {
  screenId?: number | null
  screenRevision?: number | null
  lastValidDataTs?: number | null
}

export interface KioskConfirmRequest {
  revision: number
  dutyId: string
  requestId?: string
  screenId?: number | null
  screenRevision?: number | null
}

export const kioskPlaylistApi = {
  list: async () => (await http.get<KioskPlaylist[]>('/kiosk-playlists')).data,
  get: async (id: number) => (await http.get<KioskPlaylist>(`/kiosk-playlists/${id}`)).data,
  create: async (request: KioskPlaylistRequest) => (await http.post<KioskPlaylist>('/kiosk-playlists', request)).data,
  save: async (id: number, request: KioskPlaylistRequest) => (await http.put<KioskPlaylist>(`/kiosk-playlists/${id}`, request)).data,
  remove: async (id: number, revision: number) => http.delete(`/kiosk-playlists/${id}`, { params: { revision } }),
  ack: async (id: number, revision: number) => (await http.post<KioskPlaylistAck>(`/kiosk-playlists/${id}/ack`, { revision })).data,
  enterMonitor: async (id: number) => (await http.post<{ monitorOnly: boolean; entered: boolean }>(`/kiosk-playlists/${id}/enter-monitor`)).data,
  leaveMonitor: async () => { await http.post('/kiosk-playlists/leave-monitor') },
  registerDuty: async (id: number, body: { terminalId: string; screenId?: number | null; screenRevision?: number | null; lastValidDataTs?: number | null }) =>
    (await http.post<KioskDuty>(`/kiosk-playlists/${id}/duty`, body)).data,
  heartbeatDuty: async (id: number, dutyId: string, body: KioskDutyHeartbeat) =>
    (await http.put<KioskDuty>(`/kiosk-playlists/${id}/duty/${dutyId}`, body)).data,
  endDuty: async (id: number, dutyId: string) => { await http.post(`/kiosk-playlists/${id}/duty/${dutyId}/end`) },
  confirm: async (id: number, body: KioskConfirmRequest) => (await http.post<KioskPlaylistAck>(`/kiosk-playlists/${id}/confirm`, body)).data,
  reportDwells: async (id: number, dutyId: string, entries: KioskDwellEntry[]) =>
    (await http.post<{ recorded: number; duplicates: number }>(`/kiosk-playlists/${id}/dwells`, { dutyId, entries })).data,
  listDwells: async (id: number, limit = 50) => (await http.get<KioskDwellRecord[]>(`/kiosk-playlists/${id}/dwells`, { params: { limit } })).data,
  listConfirmations: async (id: number, limit = 50) => (await http.get<KioskConfirmationRecord[]>(`/kiosk-playlists/${id}/confirmations`, { params: { limit } })).data,
  listDisplays: async (id: number) => (await http.get<KioskDisplayStatus[]>(`/kiosk-playlists/${id}/displays`)).data
}