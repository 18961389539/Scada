import { deviceApi, tagApi } from '../../api'
import {
  traceabilityApi,
  type SnSource,
  type TraceabilityAttemptQuery,
  type TraceabilityHistoryResponse,
  type TraceabilityJob,
  type TraceabilityJobVersion,
  type TraceabilityLotAffectedProducts,
  type TraceabilityManualRecord,
  type TraceabilityPendingScan,
  type TraceabilityProductOverview,
  type TraceabilityQuery,
  type TraceabilityRecord
} from '../../api/traceability'
import type { Device, Tag } from '../../types'

type HistoryParams = { from?: number; to?: number; beforeTs?: number; beforeType?: string; beforeEventKey?: string; limit?: number }
type ManualParams = { sn?: string; cycleNo?: string; jobId?: number; from?: number; to?: number; status?: string; page: number; pageSize: number }

interface GatewayDependencies {
  jobs: () => Promise<TraceabilityJob[]>
  devices: () => Promise<Device[]>
  tags: () => Promise<Tag[]>
  pendingScans: () => Promise<TraceabilityPendingScan[]>
  records: (params: TraceabilityQuery) => Promise<{ total: number; items: TraceabilityRecord[] }>
  history: (sn: string, params?: HistoryParams) => Promise<TraceabilityHistoryResponse>
  versions: (id: number) => Promise<TraceabilityJobVersion[]>
  manualRecords: (params: ManualParams) => Promise<{ total: number; items: TraceabilityManualRecord[] }>
  attempts: (params: TraceabilityAttemptQuery) => Promise<{ total: number; items: import('../../api/traceability').TraceabilityAttempt[] }>
  overview: (sn: string, curveWindowSec?: number) => Promise<TraceabilityProductOverview>
  lotProducts: (lotNo: string, params: { page: number; pageSize: number }) => Promise<TraceabilityLotAffectedProducts>
}

const defaultDependencies: GatewayDependencies = {
  jobs: () => traceabilityApi.jobs(),
  devices: () => deviceApi.list(),
  tags: () => tagApi.list(),
  pendingScans: () => traceabilityApi.pendingScans(),
  records: params => traceabilityApi.records(params),
  history: (sn, params) => traceabilityApi.history(sn, params),
  versions: id => traceabilityApi.versions(id),
  manualRecords: params => traceabilityApi.manualRecords(params),
  attempts: params => traceabilityApi.attempts(params),
  overview: (sn, curveWindowSec) => traceabilityApi.overview(sn, curveWindowSec),
  lotProducts: (lotNo, params) => traceabilityApi.lotProducts(lotNo, params)
}

function stableValue(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(stableValue)
  if (value && typeof value === 'object') {
    return Object.keys(value as Record<string, unknown>)
      .sort()
      .reduce<Record<string, unknown>>((result, key) => {
        const item = (value as Record<string, unknown>)[key]
        if (item !== undefined) result[key] = stableValue(item)
        return result
      }, {})
  }
  return value
}

/**
 * 页面级共享读取网关：只合并在途的相同请求，不缓存已完成结果。
 * 这样拆分后的组件即便同时需要同一份目录，也只产生一次 HTTP 请求；
 * 用户主动刷新或写入后的重载可传 fresh=true 绕过旧的在途请求。
 */
export function createTraceabilityGateway(overrides: Partial<GatewayDependencies> = {}) {
  const dependencies = { ...defaultDependencies, ...overrides }
  const inFlight = new Map<string, Promise<unknown>>()

  function single<T>(key: string, request: () => Promise<T>, fresh = false): Promise<T> {
    if (fresh) {
      const promise = request()
      inFlight.set(key, promise)
      void promise.finally(() => {
        if (inFlight.get(key) === promise) inFlight.delete(key)
      }).catch(() => undefined)
      return promise
    }
    const existing = inFlight.get(key)
    if (existing) return existing as Promise<T>
    const promise = request()
    inFlight.set(key, promise)
    void promise.finally(() => {
      if (inFlight.get(key) === promise) inFlight.delete(key)
    }).catch(() => undefined)
    return promise
  }

  const keyOf = (prefix: string, value?: unknown): string =>
    `${prefix}:${JSON.stringify(stableValue(value ?? null))}`

  return {
    jobs: (fresh = false) => single('jobs', dependencies.jobs, fresh),
    devices: (fresh = false) => single('devices', dependencies.devices, fresh),
    tags: (fresh = false) => single('tags', dependencies.tags, fresh),
    pendingScans: () => single('pending-scans', dependencies.pendingScans),
    records: (params: TraceabilityQuery) => single(keyOf('records', params), () => dependencies.records(params)),
    history: (sn: string, params?: HistoryParams) =>
      single(keyOf(`history:${sn}`, params), () => dependencies.history(sn, params)),
    versions: (id: number) => single(`versions:${id}`, () => dependencies.versions(id)),
    manualRecords: (params: ManualParams) =>
      single(keyOf('manual-records', params), () => dependencies.manualRecords(params)),
    attempts: (params: TraceabilityAttemptQuery) =>
      single(keyOf('attempts', params), () => dependencies.attempts(params)),
    overview: (sn: string, curveWindowSec?: number, fresh = false) =>
      single(keyOf(`overview:${sn}`, curveWindowSec), () => dependencies.overview(sn, curveWindowSec), fresh),
    lotProducts: (lotNo: string, params: { page: number; pageSize: number }) =>
      single(keyOf(`lot-products:${lotNo}`, params), () => dependencies.lotProducts(lotNo, params))
  }
}

export type TraceabilityGateway = ReturnType<typeof createTraceabilityGateway>

export const traceabilityGateway = createTraceabilityGateway()

export function traceSourceFrom(value: unknown): SnSource | null {
  return value === 'Plc' || value === 'WebScan' || value === 'Tcp' || value === 'Serial' ? value : null
}
