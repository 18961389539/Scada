import { http, readPage, type ItemPage } from './http'

export interface GatewayInfo {
  id: number; name: string; enabled: boolean; connected: boolean; lastSeenTs: number; leaseUntilTs: number
  agentVersion: string | null; appliedRevision: string | null; currentRevision: string; configurationConfirmed: boolean
  deviceCount: number; enabledDeviceCount: number; pendingBatches: number; pendingBytes: number; oldestPendingTs: number | null
  inboxBatches: number; inboxBytes: number; error: string | null; reportedError: string | null; inboxError: string | null
  deadLetterBatches: number; deadLetterBytes: number
  capabilities: string[]; adminRevision: string; serverTs: number
}
export interface GatewayDevice {
  id: number; name: string; protocol: string; enabled: boolean; tagCount: number; online: boolean; error: string | null; lastPollTs: number; configuredStandby?: boolean
}
export interface GatewayAssignment {
  deviceId: number; deviceName: string; gatewayId: number | null; gatewayName: string | null
  enabled: boolean; disabledSinceTs: number; canMove: boolean; blockReason: string | null
  activeGatewayId?: number | null; activeGatewayName?: string | null
}
export interface GatewayDeadLetterPreview {
  gatewayId: number; streamId: string; sequence: number
  canReplay: boolean; alreadyReplayed: boolean
  writeCount: number; skipCount: number
  reason: string | null; notes: string[]
}
export interface GatewayImpactDevice {
  id: number; name: string; critical: boolean; primary: boolean; standbyConfigured: boolean; takenOver: boolean
}
export interface GatewayImpactInfo {
  gatewayId: number; name: string; enabled: boolean; connected: boolean; reported: boolean
  lastSeenTs: number; pendingBatches: number; pendingBytes: number; oldestPendingTs: number | null
  devices: GatewayImpactDevice[]
}
export interface GatewayDeadLetter {
  gatewayId: number; streamId: string; sequence: number; deviceId: number; revision: string
  receivedTs: number; failedTs: number; attempts: number; error: string | null; payloadBytes: number; payloadJson: string | null
}
const letterPath = (letter: GatewayDeadLetter) => `/gateways/${letter.gatewayId}/dead-letters/${letter.streamId}/${letter.sequence}`
const match = (revision: string) => ({ headers: { 'If-Match': `"${revision}"` } })
export const gatewayApi = {
  list: async (signal?: AbortSignal) => (await http.get<GatewayInfo[]>('/gateways', { signal })).data,
  devices: async (id: number, signal?: AbortSignal) => (await http.get<GatewayDevice[]>(`/gateways/${id}/devices`, { signal })).data,
  impact: async (id: number, signal?: AbortSignal) => (await http.get<GatewayImpactInfo>(`/gateways/${id}/impact`, { signal })).data,
  deadLetters: async (id: number, before?: { failedTs: number; sequence: number; streamId: string }): Promise<ItemPage<GatewayDeadLetter>> =>
    readPage(await http.get<GatewayDeadLetter[]>(`/gateways/${id}/dead-letters`, { params: before ? { beforeTs: before.failedTs, beforeSequence: before.sequence, beforeStream: before.streamId } : {} })),
  deadLetter: async (letter: GatewayDeadLetter) => (await http.get<GatewayDeadLetter>(letterPath(letter))).data,
  discardDeadLetter: async (letter: GatewayDeadLetter) => http.delete(letterPath(letter)),
  previewDeadLetter: async (letter: GatewayDeadLetter) => (await http.post<GatewayDeadLetterPreview>(`${letterPath(letter)}/preview`)).data,
  replayDeadLetter: async (letter: GatewayDeadLetter) => (await http.post<GatewayDeadLetterPreview>(`${letterPath(letter)}/replay`)).data,
  create: async (name: string) => (await http.post<{ id: number; token: string }>('/gateways', { name })).data,
  update: async (gateway: GatewayInfo, name: string, enabled: boolean) => http.put(`/gateways/${gateway.id}`, { name, enabled }, match(gateway.adminRevision)),
  rotate: async (gateway: GatewayInfo) => (await http.post<{ token: string }>(`/gateways/${gateway.id}/rotate-key`, undefined, match(gateway.adminRevision))).data,
  release: async (gateway: GatewayInfo) => http.post(`/gateways/${gateway.id}/release-session`, undefined, match(gateway.adminRevision)),
  assignment: async (deviceId: number, signal?: AbortSignal) => (await http.get<GatewayAssignment>(`/gateways/assignments/${deviceId}`, { signal })).data,
  assign: async (source: GatewayAssignment, gatewayId: number | null) => http.post(`/gateways/assignments/${source.deviceId}`, {
    gatewayId, expectedGatewayId: source.gatewayId, expectedDisabledSinceTs: source.disabledSinceTs
  })
}
