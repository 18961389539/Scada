import { http } from './http'

export type ExternalApiKey = {
  id: number
  name: string
  keyPrefix: string
  scopes: string[]
  areaIds: number[] | null
  rateLimitPerMinute: number
  enabled: boolean
  createdTs: number
  createdBy?: string
  lastUsedTs?: number
  revokedTs?: number
  notes?: string
  areaRestrictionInvalid?: boolean
  keyVersion?: number
  previousKeyExpiresTs?: number | null
}

export type ExternalEndpointStatus = {
  enabled?: boolean
  listenAddress?: string
  port?: number
  tls?: boolean
  maxConnections?: number
  ipAllowlist?: string[]
  connections?: number
  running?: boolean
  mappedPoints?: number
  allowWrite?: boolean
  allowControl?: boolean
  autoAddressing?: boolean
  unitIds?: Array<number | string>
  commonAddresses?: Array<number | string>
  warnings?: string[]
  badQualityValue?: number | null
  keepLastGood?: boolean
  simulationExportQuality?: string
}

export type McpRecentCall = {
  ts: number
  action: string
  targetType?: string
  targetId?: string
  result: string
}

export type McpStatus = {
  enabled?: boolean
  path?: string
  sourceRestriction?: 'loopback' | 'any' | 'allowlist' | string
  allowedCidrs?: string[]
  allowControlWrites?: boolean
  allowConfigurationWrites?: boolean
  lastActivityTs?: number | null
  recent?: McpRecentCall[]
}

export type ExternalStatus = {
  rest?: {
    enabled?: boolean
    allowApiKey?: boolean
    allowJwt?: boolean
    cors?: string[]
    defaultRateLimitPerMinute?: number
    maxRequestBytes?: number
    maxResponseBytes?: number
    secretRotationGraceMinutes?: number
  }
  tcp?: ExternalEndpointStatus
  opcUa?: { enabled?: boolean; running?: boolean; endpoint?: string; endpointUrl?: string; allowWrite?: boolean }
  modbusSlave?: ExternalEndpointStatus
  iec104Server?: ExternalEndpointStatus
  mcp?: McpStatus
}

export const externalApi = {
  status: () => http.get<ExternalStatus>('/external/status').then(r => r.data),
  listKeys: () => http.get<ExternalApiKey[]>('/external/keys').then(r => r.data),
  createKey: (body: { name: string; scopes: string[]; areaIds?: number[] | null; rateLimitPerMinute?: number; notes?: string }) =>
    http.post<{ key: ExternalApiKey; secret: string }>('/external/keys', body).then(r => r.data),
  revokeKey: (id: number) => http.post<ExternalApiKey>(`/external/keys/${id}/revoke`, {}).then(r => r.data),
  setEnabled: (id: number, enabled: boolean) => http.put<ExternalApiKey>(`/external/keys/${id}/enabled`, { enabled }).then(r => r.data),
  rotateKey: (id: number, gracePeriodMinutes?: number) =>
    http.post<{ key: ExternalApiKey; secret: string; previousSecretValidUntilTs?: number | null }>(`/external/keys/${id}/rotate`, { gracePeriodMinutes }).then(r => r.data)
}
