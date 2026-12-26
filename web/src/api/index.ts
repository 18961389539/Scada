import { http, readPage } from './http'
import { tr } from '../i18n'
import { cachedCatalog } from './catalogCache'
import type { CommandSubmissionResult, CommandTrackingStatus } from './commandTypes'
import { createCommandId } from './commandTypes'
import { assertControlLinkOpen } from '../realtime/controlLink'
import type {
  ExcelImportPreview,
  Area,
  Permission,
  RoleCatalog,
  UserAssignment,
  AlarmEvent,
  AlarmPage,
  AlarmPageQuery,
  AlarmKpi,
  AlarmShelve,
  AlarmSummary,
  AlarmTimeline,
  DutyShift,
  NotificationChannel,
  NotificationChannelInput,
  NotificationRoute,
  AlarmRule,
  AlarmRuleInput,
  Asset,
  AssetInput,
  AssetMaintenanceView,
  AssetStatus,
  AuthUser,
  GeneratedWorkOrder,
  Device,
  DeviceInput,
  MaintenancePlan,
  MaintenancePlanInput,
  MaintenanceWorkOrder,
  WorkOrderCompletionReviewView,
  QualityDefectCode,
  QualityDefectCodeInput,
  QualityInspection,
  QualityInspectionContext,
  QualityInspectionInput,
  QualityInspectionPage,
  QualityRevision,
  QualityResult,
  QualitySummary,
  QualitySnBinding,
  QualitySnBindingInput,
  QualitySnMatch,
  QualitySnTrace,
  QualityDisposition,
  QualityDispositionSummary,
  QualityDispositionState,
  QualityStandard,
  QualityStandardInput,
  ProductionProductItem,
  ProcessUnitItem,
  SimulationView,
  SparePart,
  SparePartInput,
  SparePartMovement,
  SparePartMovementType,
  SpcBaseline,
  SpcChart,
  SpcChartInput,
  SpcSample,
  SpcViolation,
  WorkOrderInput,
  WorkOrderPriority,
  WorkOrderStatus,
  WorkOrderType,
  Health,
  HistoryAnalysisResult,
  HistoryRawRowPage,
  TrendDriftReport,
  TrendDriftValidationReport,
  HistoryResult,
  HistoryJobSnapshot,
  HistoryJobView,
  HistorySnapshotResult,
  ImportResult,
  LoginResult,
  OperationLog,
  Paged,
  ReportResult,
  Tag,
  TagInput,
  TagValue,
  UserItem,
  DeviceAcquisitionInfo,
  DeviceBusPeer,
  DeviceDeleteImpact,
  AcquisitionPathKind
} from '../types'

export interface SiteInfo { siteName: string; demoMode: boolean }

export const authApi = {
  siteInfo: async () => (await http.get<SiteInfo>('/auth/site-info')).data,
  login: async (userName: string, password: string) =>
    (await http.post<LoginResult>('/auth/login', { userName, password })).data,
  // 仅服务端 DemoMode 可用；非演示环境会 404。口令留在服务端，前端不携带默认密码。
  demoSession: async () => (await http.post<LoginResult>('/auth/demo-session')).data,
  me: async () => (await http.get<AuthUser>('/auth/me')).data,
  // 登出时服务端会作废当前令牌并断开该令牌建立的实时连接；显式传令牌，避免本地已清空后被拦截器覆盖。
  logout: async (token: string) => {
    if (!token) return
    await http.post('/auth/logout', null, { headers: { Authorization: `Bearer ${token}` } })
  },
  setLocale: async (locale: string) => { await http.put('/auth/me/locale', { locale }) },
  // 改密成功会连带换发令牌：服务端按口令哈希派生 CredentialsVersion，旧令牌随即失效。
  changePassword: async (currentPassword: string, newPassword: string) =>
    (await http.post<LoginResult>('/auth/password', { currentPassword, newPassword })).data
}

function headerText(headers: unknown, name: string): string {
  if (!headers || typeof headers !== 'object') return ''
  const readable = headers as { get?: (header: string) => unknown }
  const record = headers as Record<string, unknown>
  const value = typeof readable.get === 'function'
    ? readable.get(name) ?? readable.get(name.toLowerCase())
    : record[name] ?? record[name.toLowerCase()]
  return value == null ? '' : String(Array.isArray(value) ? value[0] : value)
}

export const deviceApi = {
  list: () => cachedCatalog('devices', async () => (await http.get<Device[]>('/devices')).data),
  get: async (id: number) => (await http.get<Device>(`/devices/${id}`)).data,
  page: async (params: {
    search?: string
    protocol?: string
    enabled?: string
    health?: string
    gatewayId?: number | null
    skip?: number
    take: number
    sort?: string
    order?: 'ascending' | 'descending' | null
  }) => {
    const query: Record<string, string | number> = { skip: params.skip ?? 0, take: params.take }
    const search = params.search?.trim()
    if (search) query.search = search
    if (params.protocol && params.protocol !== 'all') query.protocol = params.protocol
    if (params.enabled && params.enabled !== 'all') query.enabled = params.enabled
    if (params.health && params.health !== 'all') query.health = params.health
    if (params.gatewayId != null) query.gatewayId = params.gatewayId
    if (params.sort && params.order) {
      query.sort = params.sort
      query.order = params.order
    }
    const response = await http.get<Device[]>('/devices', { params: query })
    const total = Number(headerText(response.headers, 'x-total-count'))
    const sampledAt = Number(headerText(response.headers, 'x-health-sampled-at'))
    return {
      items: response.data,
      total: Number.isFinite(total) ? total : 0,
      protocols: headerText(response.headers, 'x-device-protocols').split(',').map(item => item.trim()).filter(Boolean),
      healthSampledAt: Number.isFinite(sampledAt) && sampledAt > 0 ? sampledAt : null
    }
  },
  create: async (input: DeviceInput) => (await http.post<Device>('/devices', input)).data,
  update: async (id: number, input: DeviceInput) => (await http.put<Device>(`/devices/${id}`, input)).data,
  setEnabled: async (id: number, enabled: boolean, revision?: number) =>
    (await http.post<Device>(`/devices/${id}/enabled`, { enabled, revision })).data,
  busPeers: async (id: number) => (await http.get<DeviceBusPeer[]>(`/devices/${id}/bus-peers`)).data,
  deleteImpact: async (id: number) => (await http.get<DeviceDeleteImpact>(`/devices/${id}/delete-impact`)).data,
  acquisition: async () => (await http.get<DeviceAcquisitionInfo[]>('/devices/acquisition')).data,
  switchAcquisitionPath: async (id: number, path: AcquisitionPathKind | { pathId: number }, reason?: string) =>
    (await http.post(`/devices/${id}/acquisition-path`, typeof path === 'object' ? { pathId: path.pathId, reason } : { path, reason })).data,
  resumeAcquisitionAuto: async (id: number) =>
    (await http.post(`/devices/${id}/acquisition-path/auto`)).data,
  remove: async (id: number) => http.delete(`/devices/${id}`),
  test: async (id: number, area: string, address: number, dataType: string, dbNumber = 1, bitOffset = 0, nodeId = '', textLength = 0) =>
    (
      await http.post<{ connected: boolean; value?: number; message?: string; quality?: string }>(`/devices/${id}/test`, {
        area,
        address,
        dataType, dbNumber, bitOffset, nodeId, textLength
      })
    ).data,
  testDraft: async (device: DeviceInput, id: number | null = null) =>
    (
      await http.post<{ connected: boolean; value?: number; message?: string; quality?: string }>('/devices/test-draft', {
        id,
        device
      })
    ).data
}

export const simulationApi = {
  get: async (deviceId: number) => (await http.get<SimulationView>(`/simulation/${deviceId}`)).data,
  force: async (deviceId: number, tagId: number, value: number) =>
    (await http.post(`/simulation/${deviceId}/force`, { tagId, value })).data,
  release: async (deviceId: number, tagId?: number) =>
    (await http.post(`/simulation/${deviceId}/release`, { tagId })).data,
  fault: async (deviceId: number, kind: string, durationSec: number) =>
    (await http.post(`/simulation/${deviceId}/fault`, { kind, durationSec })).data,
  clearFault: async (deviceId: number) => http.delete(`/simulation/${deviceId}/fault`),
  reset: async (deviceId: number) => (await http.post(`/simulation/${deviceId}/reset`)).data
}

export interface TagUsageComponent { nodeId: string; nodeType: string; nodeText?: string | null; field: string }
export interface TagUsageRef { category: string; id: number; name: string; detail?: string | null; editable: boolean; requiresRepublish?: boolean; components?: TagUsageComponent[] | null }
export interface TagUsageLayoutRef { id: number; name: string; publishedName?: string | null; inDraft: boolean; inPublished: boolean; screenIds: number[] }
export interface TagUsage { tagId: number; tagName: string; references: TagUsageRef[]; unreadable: boolean; layouts?: TagUsageLayoutRef[] | null }
export interface TagRebindResult { screens: number; templates: number; alarmRules: number; sequences: number; recipes: number; publishedScreens: TagUsageRef[] }
export interface TagDeleteCheckReference { category: string; count: number }
export interface TagDeleteCheckItem { id: number; name: string; references?: TagDeleteCheckReference[] | null }
export interface TagDeleteCheck { deletable: TagDeleteCheckItem[]; referenced: TagDeleteCheckItem[]; unverifiable: TagDeleteCheckItem[] }

export interface TagAnomalySummary {
  groupKey: string
  name: string
  total: number
  badQuality: number
  stale: number
  missing: number
  offline: number
}

export const tagApi = {
  list: async (params?: { deviceId?: number; search?: string; ids?: number[] }) => params
    ? (await http.get<Tag[]>('/tags', { params: params.ids ? { ...params, ids: params.ids.join(',') } : params })).data
    : cachedCatalog('tags', async () => (await http.get<Tag[]>('/tags')).data),
  page: async (params: { deviceId?: number; search?: string; quality?: 'good' | 'abnormal'; state?: 'bad' | 'stale' | 'missing'; sort?: 'abnormal' | 'name' | 'id'; order?: 'asc' | 'desc'; deviceIds?: number[]; includeAbnormal?: boolean; skip: number; take: number; signal?: AbortSignal }) => {
    const { signal, ...query } = params
    const response = await http.get<Tag[]>('/tags', {
      params: { ...query, deviceIds: params.deviceIds?.join(','), quality: params.quality, state: params.state, sort: params.sort, order: params.order, includeAbnormal: params.includeAbnormal },
      signal
    })
    const header = (name: string): number | null => {
      const raw = response.headers[name] ?? response.headers[name.toLowerCase()]
      return raw == null ? null : Number(raw)
    }
    const abnormal = header('x-abnormal-count') ?? 0
    // 少数调用方（E2E mock、反向代理丢头）拿不到 X-Total-Count：退化为当前批条数，至少分页不会显示 0。
    return {
      items: response.data,
      total: header('x-total-count') || response.data.length,
      abnormal,
      badQuality: header('x-bad-quality-count') ?? abnormal,
      stale: header('x-stale-count') ?? 0,
      missing: header('x-missing-count') ?? 0
    }
  },
  anomalySummary: async (params: { groupBy: 'device' | 'gateway' | 'area'; deviceId?: number; search?: string; quality?: 'good' | 'abnormal'; state?: 'bad' | 'stale' | 'missing' }) =>
    (await http.get<TagAnomalySummary[]>('/tags/anomaly-summary', { params: { ...params, deviceIds: undefined } })).data,
  create: async (input: TagInput) => (await http.post<Tag>('/tags', input)).data,
  update: async (id: number, input: TagInput) => (await http.put<Tag>(`/tags/${id}`, input)).data,
  batchCreate: async (deviceId: number, tags: TagInput[]) =>
    (await http.post<{ created: number }>('/tags/batch', { deviceId, tags })).data,
  remove: async (id: number) => http.delete(`/tags/${id}`),
  deleteCheck: async (ids: number[]) => (await http.post<TagDeleteCheck>('/tags/delete-check', { ids })).data,
  usage: async (id: number) => (await http.get<TagUsage>(`/tags/${id}/usage`)).data,
  rebind: async (id: number, targetTagId: number) => (await http.post<TagRebindResult>(`/tags/${id}/rebind`, { targetTagId })).data,
  export: async (params?: { deviceId?: number; search?: string; ids?: number[]; deviceIds?: number[]; quality?: string }) =>
    (await http.get('/tags/export', {
      params: params ? { ...params, ids: params.ids?.join(','), deviceIds: params.deviceIds?.join(',') } : undefined,
      responseType: 'blob'
    })).data as Blob,
  import: async (file: File) => {
    const form = new FormData()
    form.append('file', file)
    return (
      await http.post<ImportResult>('/tags/import', form, {
        headers: { 'Content-Type': 'multipart/form-data' }
      })
    ).data
  },
  importPreview: async (file: File) => {
    const form = new FormData()
    form.append('file', file)
    return (await http.post<ExcelImportPreview>('/tags/import/preview', form, {
      headers: { 'Content-Type': 'multipart/form-data' }
    })).data
  },
  importApply: async (previewId: string) =>
    (await http.post<ImportResult>(`/tags/import/${previewId}`)).data,
  parseScl: async (file: File) => {
    const form = new FormData()
    form.append('file', file)
    return (await http.post<SclParseResult>('/protocols/iec61850/scl/parse', form, {
      headers: { 'Content-Type': 'multipart/form-data' }
    })).data
  }
}

export interface SclAttribute {
  iedName: string
  logicalDevice: string
  logicalNode: string
  fc: string
  path: string
  nodeId: string
  cdc?: string | null
  bType: string
  dataType: string
  writable: boolean
  suggestedName: string
}

export interface SclParseResult {
  iedNames: string[]
  attributes: SclAttribute[]
  truncated: number
}

export interface AlarmRuleSimulateResult {
  triggered: boolean | null
  recovered: boolean | null
  indeterminate: string | null
  evaluatedValue: number
  bitIndex: number | null
  expression: string | null
  message: string
  messageEn: string | null
  references: { tagId: number; tagName: string; value: number; quality: string }[]
}

export const ruleApi = {
  list: async (tagId?: number) => (await http.get<AlarmRule[]>('/alarm-rules', { params: { tagId } })).data,
  page: async (params: {
    tagId?: number
    search?: string
    state?: string
    category?: string
    skip?: number
    take: number
    sort?: string
    order?: 'ascending' | 'descending' | null
  }) => {
    const query: Record<string, string | number> = { skip: params.skip ?? 0, take: params.take }
    const search = params.search?.trim()
    if (params.tagId != null) query.tagId = params.tagId
    if (search) query.search = search
    if (params.state && params.state !== 'all') query.state = params.state
    if (params.category && params.category !== 'all') query.category = params.category
    if (params.sort && params.order) {
      query.sort = params.sort
      query.order = params.order
    }
    const response = await http.get<AlarmRule[]>('/alarm-rules', { params: query })
    const total = Number(headerText(response.headers, 'x-total-count'))
    return { items: response.data, total: Number.isFinite(total) ? total : 0 }
  },
  create: async (input: AlarmRuleInput) => (await http.post<AlarmRule>('/alarm-rules', input)).data,
  update: async (id: number, input: AlarmRuleInput) =>
    (await http.put<AlarmRule>(`/alarm-rules/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/alarm-rules/${id}`),
  shelve: async (id: number, minutes: number, reason: string) =>
    (await http.post<AlarmShelve>(`/alarm-rules/${id}/shelve`, { minutes, reason })).data,
  unshelve: async (id: number, reason?: string) => (await http.post(`/alarm-rules/${id}/unshelve`, { reason })).data,
  outOfService: async (id: number, outOfService: boolean, reason?: string) =>
    (await http.post<AlarmRule>(`/alarm-rules/${id}/out-of-service`, { outOfService, reason })).data,
  export: async (format: 'xlsx' | 'csv', tagId?: number) =>
    (await http.get('/alarm-rules/export', { params: { format, tagId }, responseType: 'blob' })).data as Blob,
  import: async (file: File) => {
    const form = new FormData()
    form.append('file', file)
    return (await http.post<ImportResult>('/alarm-rules/import', form, { headers: { 'Content-Type': 'multipart/form-data' } })).data
  },
  importPreview: async (file: File) => {
    const form = new FormData()
    form.append('file', file)
    return (await http.post<ExcelImportPreview>('/alarm-rules/import/preview', form, { headers: { 'Content-Type': 'multipart/form-data' } })).data
  },
  importApply: async (previewId: string) =>
    (await http.post<ImportResult>(`/alarm-rules/import/${previewId}`)).data,
  simulate: async (id: number, body: { value: number; quality?: string; previousValue?: number; references?: Record<number, number>; referenceQualities?: Record<number, string> }) =>
    (await http.post<AlarmRuleSimulateResult>(`/alarm-rules/${id}/simulate`, body)).data,
  shelves: async (history = false) => (await http.get<AlarmShelve[]>('/alarm-shelves', { params: { history } })).data
}

export interface RealtimeFreshness {
  tagId: number
  staleAfterMs: number
}

export const realtimeApi = {
  get: async (tagIds?: number[]) =>
    (
      await http.get<TagValue[]>('/realtime', {
        params: tagIds?.length ? { tagIds: tagIds.join(',') } : undefined
      })
    ).data,
  freshness: async (tagIds: number[]) =>
    (
      await http.get<RealtimeFreshness[]>('/realtime/freshness', {
        params: tagIds.length ? { tagIds: tagIds.join(',') } : undefined
      })
    ).data
}

// 大范围历史查询由服务端自动转为后台任务（202 + jobId）：这里负责轮询作业直到完成/失败/取消，
// 对调用方仍返回与同步查询一致的 HistoryResult，避免各视图各自处理 202。
async function waitForHistoryJob(jobId: string, signal?: AbortSignal): Promise<HistoryResult> {
  const deadline = Date.now() + 15 * 60 * 1000
  for (;;) {
    if (signal?.aborted) throw new DOMException('Aborted', 'AbortError')
    const snapshot = (await http.get<HistoryJobSnapshot>(`/history/jobs/${jobId}`, { signal })).data
    if (snapshot.job.status === 'succeeded') {
      if (snapshot.result) return snapshot.result
      throw new Error(tr('http.historyJobNoResult'))
    }
    if (snapshot.job.status === 'failed' || snapshot.job.status === 'cancelled') {
      throw new Error(snapshot.job.failureReason || tr('http.historyJobFailed'))
    }
    if (Date.now() > deadline) throw new Error(tr('http.historyJobTimeout'))
    await new Promise<void>((resolve, reject) => {
      const timer = setTimeout(resolve, 1000)
      const onAbort = () => { clearTimeout(timer); reject(new DOMException('Aborted', 'AbortError')) }
      signal?.addEventListener('abort', onAbort, { once: true })
    })
  }
}

async function requestHistory(params: Record<string, unknown>, signal?: AbortSignal): Promise<HistoryResult> {
  const response = await http.get<HistoryResult | HistoryJobView>('/history', { params, signal })
  if (response.status !== 202) return response.data as HistoryResult
  const accepted = response.data as HistoryJobView
  return waitForHistoryJob(accepted.jobId, signal)
}

export const historyApi = {
  query: async (tagIds: number[], from: number, to: number, options?: { pixelWidth?: number; signal?: AbortSignal }) =>
    requestHistory(
      {
        tagIds: tagIds.join(','), from, to,
        ...(options?.pixelWidth && options.pixelWidth > 0 ? { pixelWidth: Math.round(options.pixelWidth) } : {})
      },
      options?.signal
    ),
  /** 局部查看原始记录：显式要求 Raw 分辨率，不经过自动聚合/抽稀。exact 用于原始数据分块导出，放宽安全读取上限到查询上限。 */
  queryRaw: async (tagIds: number[], from: number, to: number, options?: { signal?: AbortSignal; exact?: boolean }) =>
    requestHistory(
      { tagIds: tagIds.join(','), from, to, resolution: 'Raw', ...(options?.exact ? { exact: true } : {}) },
      options?.signal
    ),
  /** 大表原始记录游标分页：按 (TagId, Ts) 升序，每次只取一页，滚动接近已加载末尾时用 nextCursor 继续追加。 */
  rawRowsPage: async (tagIds: number[], from: number, to: number, options?: { cursor?: string | null; limit?: number; signal?: AbortSignal }) =>
    (await http.get<HistoryRawRowPage>('/history/rows', {
      params: { tagIds: tagIds.join(','), from, to, cursor: options?.cursor ?? undefined, limit: options?.limit ?? 1000 },
      signal: options?.signal
    })).data,
  /** 查询后台历史作业状态（大范围查询自动转后台后轮询使用）。 */
  job: async (jobId: string, signal?: AbortSignal) =>
    (await http.get<HistoryJobSnapshot>(`/history/jobs/${jobId}`, { signal })).data,
  cancelJob: async (jobId: string) =>
    (await http.post(`/history/jobs/${jobId}/cancel`, {})).data,
  analyze: async (tagIds: number[], from: number, to: number, signal?: AbortSignal) =>
    (
      await http.get<HistoryAnalysisResult>('/history/analysis', {
        params: { tagIds: tagIds.join(','), from, to }, signal
      })
    ).data,
  drift: async (tagIds: number[], from: number, to: number, baselineHours = 72, recentHours = 24, minSamples = 20, signal?: AbortSignal) =>
    (
      await http.get<TrendDriftReport>('/history/drift', {
        params: { tagIds: tagIds.join(','), from, to, baselineHours, recentHours, minSamples }, signal
      })
    ).data,
  driftValidation: async (tagIds: number[], from: number, to: number, baselineHours = 72, recentHours = 24, minSamples = 20, signal?: AbortSignal) =>
    (
      await http.get<TrendDriftValidationReport>('/history/drift/validation', {
        params: { tagIds: tagIds.join(','), from, to, baselineHours, recentHours, minSamples }, signal
      })
    ).data,
  // 历史复盘：一次最多 300 个测点；大画面按 200 个分块，避免服务端拒绝。
  snapshot: async (tagIds: number[], ts: number, signal?: AbortSignal): Promise<HistorySnapshotResult> => {
    const unique = [...new Set(tagIds.filter(id => Number.isInteger(id) && id > 0))]
    const items: HistorySnapshotResult['items'] = []
    for (let index = 0; index < unique.length; index += 200) {
      const chunk = unique.slice(index, index + 200)
      const result = (await http.get<HistorySnapshotResult>('/history/snapshot', {
        params: { tagIds: chunk.join(','), ts }, signal
      })).data
      items.push(...result.items)
    }
    return { ts, items }
  }
}

export const alarmApi = {
  query: async (params: { from?: number; to?: number; activeOnly?: boolean; live?: boolean; unackedOnly?: boolean; includeShelved?: boolean; priorityFirst?: boolean; limit?: number; tagIds?: number[]; touch?: boolean }, signal?: AbortSignal) => {
    const { tagIds, ...rest } = params
    return (await http.get<AlarmEvent[]>('/alarms', { params: { ...rest, tagIds: tagIds?.join(',') || undefined }, signal })).data
  },
  queryPage: async (params: AlarmPageQuery, signal?: AbortSignal) =>
    (await http.get<AlarmPage>('/alarms/page', { params, signal })).data,
  ack: async (id: number, note?: string) => (await http.post<{ success: boolean; alarm: AlarmEvent }>(`/alarms/${id}/ack`, { note: note || null })).data,
  note: async (id: number, note: string) => (await http.post(`/alarms/${id}/notes`, { note })).data,
  timeline: async (id: number, signal?: AbortSignal) => (await http.get<AlarmTimeline>(`/alarms/${id}/timeline`, { signal })).data,
  summary: async (signal?: AbortSignal) => (await http.get<AlarmSummary>('/alarms/summary', { signal })).data,
  kpi: async (params: { from?: number; to?: number; top?: number; standingHours?: number }) =>
    (await http.get<AlarmKpi>('/alarms/kpi', { params })).data
}

export interface OutboxFailure {
  id: number; alarmEventId: number; alarmMessage: string; routeId: number; channelId: number; action: string; attempts: number; lastError: string | null; finishedTs: number | null
  deliveryKey?: string | null; mayDuplicate?: boolean; outcomeUnknown?: boolean; acceptedTs?: number | null; confirmedTs?: number | null; confirmedBy?: string | null
}
export interface OutboxDelivery {
  id: number; deliveryKey: string; alarmEventId: number | null; alarmMessage: string | null; routeId: number; channelId: number; action: string
  status: string; stage: 'Requested' | 'Accepted' | 'Confirmed' | 'Failed' | 'Reassigned'; requestedTs: number; acceptedTs: number | null
  confirmedTs: number | null; confirmedBy: string | null; attempts: number; maxAttempts: number; outcomeUnknown: boolean; mayDuplicate: boolean
  lastError: string | null; finishedTs: number | null
}
export const notificationApi = {
  failed: async (before?: number) => readPage(await http.get<OutboxFailure[]>('/notification-outbox/failed', { params: { before } })),
  recent: async (take = 50) => (await http.get<OutboxDelivery[]>('/notification-outbox/recent', { params: { take } })).data,
  confirm: async (id: number, note?: string) => (await http.post<OutboxDelivery>(`/notification-outbox/${id}/confirm`, { note })).data,
  acknowledge: async (ids: number[]) => (await http.post<{ acknowledged: number }>('/notification-outbox/acknowledge', { ids })).data,
  retry: async (ids: number[]) => (await http.post<{ retried: number; skipped: number; reasons: string[] }>('/notification-outbox/retry', { ids })).data,
  channels: async () => (await http.get<NotificationChannel[]>('/notification-channels')).data,
  createChannel: async (input: NotificationChannelInput) => (await http.post<NotificationChannel>('/notification-channels', input)).data,
  updateChannel: async (id: number, input: NotificationChannelInput) => (await http.put<NotificationChannel>(`/notification-channels/${id}`, input)).data,
  removeChannel: async (id: number) => http.delete(`/notification-channels/${id}`),
  testChannel: async (id: number, recipients: string) =>
    (await http.post<{ success: boolean; message: string }>(`/notification-channels/${id}/test`, { recipients })).data,
  shifts: async () => (await http.get<DutyShift[]>('/duty-shifts')).data,
  createShift: async (input: Omit<DutyShift, 'id'>) => (await http.post<DutyShift>('/duty-shifts', input)).data,
  updateShift: async (id: number, input: Omit<DutyShift, 'id'>) => (await http.put<DutyShift>(`/duty-shifts/${id}`, input)).data,
  removeShift: async (id: number) => http.delete(`/duty-shifts/${id}`),
  routes: async () => (await http.get<NotificationRoute[]>('/notification-routes')).data,
  createRoute: async (input: Omit<NotificationRoute, 'id'>) => (await http.post<NotificationRoute>('/notification-routes', input)).data,
  updateRoute: async (id: number, input: Omit<NotificationRoute, 'id'>) => (await http.put<NotificationRoute>(`/notification-routes/${id}`, input)).data,
  removeRoute: async (id: number) => http.delete(`/notification-routes/${id}`)
}

export const commandApi = {
  write: async (tagId: number, value: number, requestId: string = createCommandId(), confirmed = true, text?: string) => {
    assertControlLinkOpen()
    return (await http.post<CommandSubmissionResult & { pending?: boolean; approvalId?: string | null; refusals?: string[] | null; readBackText?: string | null }>('/commands', {
      tagId,
      value, requestId, confirmed, text
    }, { timeout: 120000 })).data
  },
  status: async (id: string, signal?: AbortSignal) => (await http.get<CommandTrackingStatus>(`/commands/${id}`, { signal })).data
}

export const reportApi = {
  query: async (params: { type: string; from?: string | number; to?: string | number; tagIds: number[] }) =>
    (await http.get<ReportResult>('/reports', { params: { ...params, tagIds: params.tagIds.join(',') } })).data,
  export: async (params: { type: string; from?: string | number; to?: string | number; tagIds: number[] }) =>
    (
      await http.get('/reports/export', {
        params: { ...params, tagIds: params.tagIds.join(',') },
        responseType: 'blob'
      })
    ).data as Blob
}

export interface InvocationAuditEnvelope {
  traceId: string
  caller: string
  apiKeyOrSession: string
  siteScope: string
  areaScope: string
  toolName: string
  tier: string
  inputDigest: string
  outputDigest: string
  fieldChanged: boolean
  outcome: string
  authorization?: string
}

export interface InvocationReplayStep {
  id: number
  ts: number
  action: string
  targetType?: string
  result: string
  audit: InvocationAuditEnvelope
}

export interface InvocationReplayResponse {
  summary: {
    traceId: string
    steps: number
    tiers: string[]
    callers: string[]
    siteScopes: string[]
    fieldChanges: number
    firstTs?: number
    lastTs?: number
  }
  steps: InvocationReplayStep[]
}

export const logApi = {
  query: async (params: { from?: number; to?: number; keyword?: string; traceId?: string; page?: number; pageSize?: number }) =>
    (await http.get<Paged<OperationLog>>('/logs', { params })).data,
  invocations: async (params: { traceId?: string; tier?: string; from?: number; to?: number; page?: number; pageSize?: number }) =>
    (await http.get<{ total: number; page: number; pageSize: number; items: InvocationReplayStep[] }>('/audit/invocations', { params })).data,
  replay: async (traceId: string) =>
    (await http.get<InvocationReplayResponse>(`/audit/replay/${encodeURIComponent(traceId)}`)).data
}

export const assetApi = {
  list: async (params?: { search?: string; status?: AssetStatus; areaId?: number; deviceId?: number; enabled?: boolean }) =>
    (await http.get<Asset[]>('/assets', { params })).data,
  create: async (input: AssetInput) => (await http.post<Asset>('/assets', input)).data,
  update: async (id: number, input: AssetInput) => (await http.put<Asset>(`/assets/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/assets/${id}`),
  maintenance: async (id: number) => (await http.get<AssetMaintenanceView>(`/assets/${id}/maintenance`)).data
}

export const workOrderApi = {
  list: async (params?: {
    search?: string; status?: WorkOrderStatus; type?: WorkOrderType; priority?: WorkOrderPriority
    assetId?: number; areaId?: number; overdue?: boolean; take?: number
  }) => (await http.get<MaintenanceWorkOrder[]>('/work-orders', { params })).data,
  create: async (input: WorkOrderInput) => (await http.post<MaintenanceWorkOrder>('/work-orders', input)).data,
  update: async (id: number, input: WorkOrderInput) => (await http.put<MaintenanceWorkOrder>(`/work-orders/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/work-orders/${id}`),
  setStatus: async (id: number, input: {
    status: WorkOrderStatus; resolution?: string; downtimeMinutes?: number; note?: string; restoreStatus?: AssetStatus
  }) => (await http.post<MaintenanceWorkOrder>(`/work-orders/${id}/status`, input)).data,
  parts: async (id: number) => (await http.get<SparePartMovement[]>(`/work-orders/${id}/parts`)).data,
  issuePart: async (id: number, input: { partId: number; quantity: number; note?: string; requestNo?: string }) =>
    (await http.post<{ partId: number; stock: number; balanceAfter: number; requestNo: string; movementId: number; reused: boolean }>(`/work-orders/${id}/parts`, input)).data,
  review: async (id: number) => (await http.get<WorkOrderCompletionReviewView>(`/work-orders/${id}/review`)).data
}

export const sparePartApi = {
  list: async (params?: { search?: string; lowStock?: boolean; enabled?: boolean }) =>
    (await http.get<SparePart[]>('/spare-parts', { params })).data,
  create: async (input: SparePartInput) => (await http.post<SparePart>('/spare-parts', input)).data,
  update: async (id: number, input: SparePartInput) => (await http.put<SparePart>(`/spare-parts/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/spare-parts/${id}`),
  movements: async (id: number) => (await http.get<SparePartMovement[]>(`/spare-parts/${id}/movements`)).data,
  addMovement: async (id: number, input: { type: SparePartMovementType; quantity: number; note?: string; workOrderId?: number | null }) =>
    (await http.post<SparePart>(`/spare-parts/${id}/movements`, input)).data
}

export const maintenancePlanApi = {
  createForAsset: async (assetId: number, input: MaintenancePlanInput) =>
    (await http.post<MaintenancePlan>(`/maintenance-plans/for-asset/${assetId}`, input)).data,
  update: async (id: number, input: MaintenancePlanInput) =>
    (await http.put<MaintenancePlan>(`/maintenance-plans/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/maintenance-plans/${id}`),
  generateOrder: async (id: number) =>
    (await http.post<GeneratedWorkOrder>(`/maintenance-plans/${id}/order`)).data
}

export const spcApi = {
  charts: async (signal?: AbortSignal) => (await http.get<SpcChart[]>('/spc/charts', { signal })).data,
  chart: async (id: number, signal?: AbortSignal) => (await http.get<SpcChart>(`/spc/charts/${id}`, { signal })).data,
  samples: async (id: number, params?: { from?: number; to?: number; take?: number }, signal?: AbortSignal) =>
    (await http.get<SpcSample[]>(`/spc/charts/${id}/samples`, { params, signal })).data,
  violations: async (id: number, params?: { from?: number; to?: number; activeOnly?: boolean; take?: number }, signal?: AbortSignal) =>
    (await http.get<SpcViolation[]>(`/spc/charts/${id}/violations`, { params, signal })).data,
  create: async (input: SpcChartInput) => (await http.post<SpcChart>('/spc/charts', input)).data,
  update: async (id: number, input: SpcChartInput) => (await http.put<SpcChart>(`/spc/charts/${id}`, input)).data,
  resetLimits: async (id: number) => (await http.post<SpcChart>(`/spc/charts/${id}/reset-limits`, {})).data,
  baselines: async (id: number) => (await http.get<SpcBaseline[]>(`/spc/charts/${id}/baselines`)).data,
  samplePiece: async (id: number, pieceId: string) => (await http.post<{ accepted: boolean; skipReason?: string | null }>(`/spc/charts/${id}/sample`, { pieceId })).data,
  remove: async (id: number) => http.delete(`/spc/charts/${id}`)
}

export const qualityApi = {
  defectCodes: async (params?: { enabled?: boolean }) =>
    (await http.get<QualityDefectCode[]>('/quality/defect-codes', { params })).data,
  createDefectCode: async (input: QualityDefectCodeInput) =>
    (await http.post<QualityDefectCode>('/quality/defect-codes', input)).data,
  updateDefectCode: async (id: number, input: QualityDefectCodeInput) =>
    (await http.put<QualityDefectCode>(`/quality/defect-codes/${id}`, input)).data,
  removeDefectCode: async (id: number) => http.delete(`/quality/defect-codes/${id}`),
  inspections: async (params: {
    search?: string; sn?: string; batchNo?: string; product?: string; result?: QualityResult
    defectCodeId?: number; areaId?: number; deviceId?: number; productId?: number; processUnitId?: number
    dispositionStatus?: QualityDispositionState; dispositionOpen?: boolean; dispositionOverdue?: boolean
    allTime?: boolean; from?: number; to?: number
    page?: number; pageSize?: number; includeDeleted?: boolean
  }) => (await http.get<QualityInspectionPage>('/quality/inspections', { params })).data,
  createInspection: async (input: QualityInspectionInput) =>
    (await http.post<QualityInspection>('/quality/inspections', input)).data,
  updateInspection: async (id: number, input: QualityInspectionInput) =>
    (await http.put<QualityInspection>(`/quality/inspections/${id}`, input)).data,
  removeInspection: async (id: number, reason: string, expectedVersion?: number) =>
    http.post(`/quality/inspections/${id}/delete`, { reason, expectedVersion }),
  revisions: async (id: number) =>
    (await http.get<QualityRevision[]>(`/quality/inspections/${id}/revisions`)).data,
  context: async (id: number) =>
    (await http.get<QualityInspectionContext>(`/quality/inspections/${id}/context`)).data,
  summary: async (params: { from?: number; to?: number; areaId?: number; deviceId?: number; product?: string; batchNo?: string; productId?: number; processUnitId?: number }) =>
    (await http.get<QualitySummary>('/quality/summary', { params })).data,
  snMatch: async (sn: string) =>
    (await http.get<QualitySnMatch>('/quality/sn-match', { params: { sn } })).data,
  snTrace: async (sn: string) =>
    (await http.get<QualitySnTrace>('/quality/inspections/trace', { params: { sn } })).data,
  snBindings: async (params?: { search?: string; areaId?: number; active?: boolean }) =>
    (await http.get<QualitySnBinding[]>('/quality/sn-bindings', { params })).data,
  createSnBinding: async (input: QualitySnBindingInput) =>
    (await http.post<QualitySnBinding>('/quality/sn-bindings', input)).data,
  updateSnBinding: async (id: number, input: QualitySnBindingInput) =>
    (await http.put<QualitySnBinding>(`/quality/sn-bindings/${id}`, input)).data,
  removeSnBinding: async (id: number) => http.delete(`/quality/sn-bindings/${id}`),
  importSnBindings: async (csv: string) =>
    (await http.post<{ imported: number; updated: number; skipped: number; errors: string[] }>('/quality/sn-bindings/import', { csv })).data,
  dispositions: async (params?: { status?: QualityDispositionState; areaId?: number; owner?: string; inspectionId?: number; page?: number; pageSize?: number }) =>
    (await http.get<{ total: number; page: number; pageSize: number; items: QualityDispositionSummary[] }>('/quality/dispositions', { params })).data,
  disposition: async (id: number) =>
    (await http.get<QualityDisposition>(`/quality/dispositions/${id}`)).data,
  openDisposition: async (inspectionId: number, input: { owner: string; basis: string; dueTs?: number | null }) =>
    (await http.post<QualityDisposition>(`/quality/inspections/${inspectionId}/disposition`, input)).data,
  decideDisposition: async (id: number, input: { method: 'Rework' | 'Scrap'; owner: string; basis: string; dueTs?: number | null }) =>
    (await http.post<QualityDisposition>(`/quality/dispositions/${id}/decide`, input)).data,
  recheckDisposition: async (id: number, input: { result: QualityResult; defectCodeId: number | null; inspector: string; ts: number | null; note: string; items?: QualityInspectionInput['items']; instrument?: string | null; rawReading?: number | null }) =>
    (await http.post<QualityDisposition>(`/quality/dispositions/${id}/recheck`, input)).data,
  closeDisposition: async (id: number, note: string) =>
    (await http.post<QualityDisposition>(`/quality/dispositions/${id}/close`, { note })).data,
  standards: async (params?: { productId?: number; processUnitId?: number; status?: string }) =>
    (await http.get<QualityStandard[]>('/quality/standards', { params })).data,
  activeStandard: async (productId: number, processUnitId: number) =>
    (await http.get<QualityStandard>('/quality/standards/active', { params: { productId, processUnitId } })).data,
  createStandard: async (input: QualityStandardInput) =>
    (await http.post<QualityStandard>('/quality/standards', input)).data,
  updateStandard: async (id: number, input: QualityStandardInput) =>
    (await http.put<QualityStandard>(`/quality/standards/${id}`, input)).data,
  publishStandard: async (id: number) =>
    (await http.post<QualityStandard>(`/quality/standards/${id}/publish`, {})).data,
  retireStandard: async (id: number) =>
    (await http.post<QualityStandard>(`/quality/standards/${id}/retire`, {})).data,
  exportUrl: (params: Record<string, unknown>) => {
    const q = new URLSearchParams()
    Object.entries(params).forEach(([k, v]) => { if (v !== undefined && v !== null && v !== '') q.set(k, String(v)) })
    return `/api/quality/export?${q}`
  }
}

export const productionProductApi = {
  list: async () => (await http.get<ProductionProductItem[]>('/oee/products')).data
}

export const processUnitApi = {
  list: async (params?: { areaId?: number }) => (await http.get<ProcessUnitItem[]>('/process-units', { params })).data
}

export const userApi = {
  list: async () => (await http.get<UserItem[]>('/users')).data,
  create: async (input: { userName: string; password: string; displayName: string; role: string; enabled: boolean }) =>
    (await http.post<UserItem>('/users', input)).data,
  update: async (id: number, input: { displayName: string; role: string; enabled: boolean }) =>
    (await http.put<UserItem>(`/users/${id}`, input)).data,
  resetPassword: async (id: number, password: string) =>
    (await http.post(`/users/${id}/password`, { password })).data,
  remove: async (id: number) => http.delete(`/users/${id}`)
}

export const areaApi = {
  list: () => cachedCatalog('areas', async () => (await http.get<Area[]>('/areas')).data),
  create: async (input: { name: string; description?: string | null; revision?: number }) => (await http.post<Area>('/areas', input)).data,
  update: async (id: number, input: { name: string; description?: string | null; revision?: number }) => (await http.put<Area>(`/areas/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/areas/${id}`)
}

export const roleApi = {
  list: async () => (await http.get<RoleCatalog>('/roles')).data,
  create: async (input: { name: string; description?: string | null; permissions: Permission[] }) => (await http.post('/roles', input)).data,
  update: async (id: number, input: { name: string; description?: string | null; permissions: Permission[] }) => (await http.put(`/roles/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/roles/${id}`),
  assignments: async (userId: number) => (await http.get<UserAssignment[]>(`/users/${userId}/assignments`)).data,
  saveAssignments: async (userId: number, assignments: { roleId: number; areaId: number | null }[]) =>
    (await http.put<UserAssignment[]>(`/users/${userId}/assignments`, { assignments })).data
}

export const healthApi = {
  get: async () => (await http.get<Health>('/health')).data
}

export { annunciatorApi } from './annunciators'
export type { AnnunciatorPanel, AnnunciatorStatus, AnnunciatorPanelInput } from './annunciators'
