import { http } from './http'

export type SystemHealthStatus = 'ok' | 'warning' | 'error' | 'timeout'
export type SystemHealthSeverity = 'warning' | 'error'
export type SystemHealthMetricKind =
  | 'number' | 'percent' | 'bytes' | 'seconds' | 'milliseconds' | 'timestamp' | 'ratio' | 'text'

export interface SystemHealthMetric {
  key: string
  kind: SystemHealthMetricKind
  value?: number | null
  secondaryValue?: number | null
  text?: string | null
  level?: string | null
}

export interface SystemHealthIssue {
  code: string
  module: string
  severity: SystemHealthSeverity
  title: string
  cause: string
  impact: string
  suggestion: string
  detailPath: string
  detectedAt: number
  diagnosticDetail?: string | null
}

export interface SystemHealthModule {
  module: string
  status: SystemHealthStatus
  sampledAt: number
  durationMs: number
  timedOut: boolean
  detailPath: string
  metrics: SystemHealthMetric[]
  issues: SystemHealthIssue[]
}

export interface SystemHealthOverview {
  status: SystemHealthStatus
  generatedAt: number
  refreshIntervalSeconds: number
  moduleTimeoutMs: number
  redacted: boolean
  viewerScope: 'system' | 'restricted' | string
  modules: SystemHealthModule[]
  issues: SystemHealthIssue[]
}

export interface SystemHealthReport {
  reportVersion: number
  exportedAt: number
  redacted: boolean
  viewerScope: string
  refreshIntervalSeconds: number
  moduleTimeoutMs: number
  overview: SystemHealthOverview
}

export const systemHealthApi = {
  overview: async (signal?: AbortSignal) =>
    (await http.get<SystemHealthOverview>('/system-health/overview', { signal })).data,
  exportReport: async () =>
    (await http.get<Blob>('/system-health/export', { responseType: 'blob' })).data
}