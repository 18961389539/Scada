// 全局唯一的实时长连接。
// 背景：此前 AppLayout、报警页、实时页、画面运行各自 new HubConnection，
// 导致同一用户维持多条连接、alarm 事件（服务端 Clients.All）被重复消费而重复发声，
// 且页面进出必断连重连。这里收敛为单例：消费者只注册处理器，不管理连接。
// 测点订阅按 tagId 引用计数，归零后才向服务端取消，避免多个消费者互相取消订阅。
import * as signalR from '@microsoft/signalr'
import { ref, type Ref } from 'vue'
import { freshToken, readStoredToken } from '../api/http'
import type { TagQuality, TagValue } from '../types'

export type HubState = 'disconnected' | 'connecting' | 'connected' | 'reconnecting'

/**
 * 单个测点在共享连接上的订阅状态：
 * - idle：当前没有消费者申请；
 * - requested：已申请，等待连接同步或重试；
 * - pending：请求已发出，等待服务端确认；
 * - subscribed：服务端已批准并实际生效；
 * - denied：服务端明确拒绝（无权限），不会自动无限重试，需在权限/配置/连接变化时重新申请。
 */
export type TagSubscriptionState = 'idle' | 'requested' | 'pending' | 'subscribed' | 'denied'

export interface TagSubscriptionStateChange {
  tagId: number
  state: TagSubscriptionState
  previous: TagSubscriptionState
}

export interface TagSubscription {
  dispose: () => void
}

/**
 * 当前页面标签页的稳定客户端标识：同一页面内传输层重连或 HubConnection 重建时保持不变，
 * 通过 /hubs/realtime?clientId=... 传给服务端，用于按「用户 + 客户端实例」恢复逻辑会话与补发事件。
 */
export const HUB_CLIENT_ID: string = (() => {
  const cryptoObj = (globalThis as { crypto?: Crypto }).crypto
  if (cryptoObj && typeof cryptoObj.randomUUID === 'function') return cryptoObj.randomUUID().replace(/-/g, '')
  return `c${Date.now().toString(36)}${Math.random().toString(36).slice(2, 12)}`
})()

/** 自动重连的总窗口：覆盖 30 秒及更长的网络中断；超过后转由 onclose 的 5 秒兜底重试接管。 */
export const HUB_MAX_AUTO_RECONNECT_MS = 300_000
/** 自动重连退避序列（毫秒）：0/1/2/3/5/5/5/10/10/10/15... 保证 30 秒中断期间持续重试并在恢复后数秒内连上。 */
export const HUB_RECONNECT_DELAYS_MS: readonly number[] = Object.freeze([0, 1000, 2000, 3000, 5000, 5000, 5000, 10000, 10000, 10000, 15000])

/** SignalR 自动重连策略：网络中断（含 30 秒）期间不停止重试，5 分钟后交由外层重试。 */
export function nextReconnectDelay(context: { previousRetryCount: number; elapsedMilliseconds?: number }): number | null {
  const elapsed = typeof context.elapsedMilliseconds === 'number' ? context.elapsedMilliseconds : 0
  if (elapsed > HUB_MAX_AUTO_RECONNECT_MS) return null
  const index = Math.max(0, Math.floor(context.previousRetryCount))
  return HUB_RECONNECT_DELAYS_MS[Math.min(index, HUB_RECONNECT_DELAYS_MS.length - 1)]
}

/** 客户端未配置服务端新鲜度阈值时的默认过期判定（与实时页回退阈值一致）。 */
export const HUB_VALUE_STALE_AFTER_MS = 15_000

export type HubHeartbeatStatus = 'idle' | 'healthy' | 'delayed' | 'lost' | 'disabled'

export interface HubHeartbeatSnapshot {
  status: HubHeartbeatStatus
  lastReceivedAt: number | null
  intervalMs: number
  timeoutMs: number
  missed: number
  roundTripMs: number | null
  serverClockOffsetMs: number
  lastServerTimestamp: number | null
  serverLastSequence: number
  subscriptionVersion: number
  lastAcknowledgedSequence: number
  heartbeatsSent: number
  heartbeatsFailed: number
}

export interface TagDataFreshness {
  tagId: number
  state: 'missing' | 'fresh' | 'stale'
  stale: boolean
  /** 自最近一次收到该测点推送以来的本地毫秒数 */
  ageMs: number | null
  /** 按服务端时钟估算的采样年龄（当前服务端时间 - 数据时间戳） */
  sampleAgeMs: number | null
  sampleTs: number | null
  receivedAt: number | null
  quality: TagQuality | null
  eventSequence: number | null
  subscriptionVersion: number | null
}

// 重连对齐期间实时值按测点合并缓存（Map<tagId, TagValue>），每个测点只保留最新有效值。
// 以下上限保证异常流量或异常响应不会让缓存与重拉请求失控；报警/操作等需要完整顺序的事件
// 不进入对齐缓存，继续走各自独立的事件分发。
/** 单次快照对齐的总时限（从重连进入对齐开始计时）：超时后按连接失败处理，自动重连并给出错误提示。 */
export const HUB_SNAPSHOT_TIMEOUT_MS = 15_000
/** 单个对齐窗口累计接受增量条数的下限；订阅规模更大时按每测点 HUB_MIN_BUFFERED_UPDATES_PER_TAG 条放大。 */
export const HUB_MAX_BUFFERED_UPDATES = 100_000
/** 订阅规模放大系数：每个活跃订阅至少允许缓存的更新条数。 */
export const HUB_MIN_BUFFERED_UPDATES_PER_TAG = 50
/** 对齐缓存测点数兜底上限（正常缓存键受活跃订阅约束，仅防异常推送）。 */
export const HUB_MAX_BUFFERED_TAGS = 4096

/**
 * 大规模测点分批订阅/快照的可配置参数。
 * 服务端同样限制单次请求规模（Scada:RealtimeMaxSubscribeBatchSize / RealtimeMaxSnapshotBatchSize），
 * 两边默认值保持一致；客户端调大超过服务端上限会被服务端明确拒绝。
 */
export interface HubBatchConfig {
  /** 单批订阅/取消订阅的测点数上限 */
  subscribeBatchSize: number
  /** 单批快照的测点数上限 */
  snapshotBatchSize: number
  /** 快照最大并行批次数 */
  snapshotMaxParallel: number
  /** 单批请求超时（毫秒） */
  batchTimeoutMs: number
  /** 单批超时后的最大重试次数（不含首次尝试） */
  maxRetries: number
}

export const DEFAULT_HUB_BATCH_CONFIG: Readonly<HubBatchConfig> = Object.freeze({
  subscribeBatchSize: 500,
  snapshotBatchSize: 500,
  snapshotMaxParallel: 2,
  batchTimeoutMs: 5000,
  maxRetries: 3
})

let batchConfig: HubBatchConfig = { ...DEFAULT_HUB_BATCH_CONFIG }

/** 读取当前分批参数（副本）。 */
export function hubBatchConfig(): HubBatchConfig {
  return { ...batchConfig }
}

/** 调整分批参数；缺省或非法值保持原值。 */
export function configureHubBatches(options: Partial<HubBatchConfig>): HubBatchConfig {
  const read = (value: unknown, fallback: number, min: number): number => {
    if (typeof value !== 'number' || !Number.isFinite(value)) return fallback
    const normalized = Math.floor(value)
    return normalized >= min ? normalized : fallback
  }
  batchConfig = {
    subscribeBatchSize: read(options.subscribeBatchSize, batchConfig.subscribeBatchSize, 1),
    snapshotBatchSize: read(options.snapshotBatchSize, batchConfig.snapshotBatchSize, 1),
    snapshotMaxParallel: read(options.snapshotMaxParallel, batchConfig.snapshotMaxParallel, 1),
    batchTimeoutMs: read(options.batchTimeoutMs, batchConfig.batchTimeoutMs, 1),
    maxRetries: read(options.maxRetries, batchConfig.maxRetries, 0)
  }
  return { ...batchConfig }
}

/** 恢复默认分批参数。 */
export function resetHubBatchConfig(): HubBatchConfig {
  batchConfig = { ...DEFAULT_HUB_BATCH_CONFIG }
  return { ...batchConfig }
}

export interface SnapshotBatchProgress {
  /** 当前是否正在等待快照对齐 */
  active: boolean
  /** 本轮快照覆盖的测点总数 */
  total: number
  /** 已返回（已完成批次覆盖）的测点数 */
  completed: number
  /** 本轮快照总批次数 */
  totalBatches: number
  /** 已完成批次数 */
  completedBatches: number
  /** 当前在途批次数（不超过 snapshotMaxParallel） */
  inFlight: number
  /** 本轮允许的最大并行批次数 */
  maxParallel: number
  /** 当前批次已重试次数 */
  retries: number
  /** 最近一次快照批次错误（成功后清空） */
  lastError: string | null
}

export interface HubSubscriptionProgress {
  /** 订阅同步阶段：idle 空闲、unsubscribing 批量取消、subscribing 批量订阅、completed 完成、failed 失败 */
  phase: 'idle' | 'unsubscribing' | 'subscribing' | 'completed' | 'failed'
  /** 本次同步需要处理的测点总数（订阅与取消合并计算） */
  total: number
  /** 本次同步已完成的测点数 */
  completed: number
  /** 本次同步总批次数 */
  totalBatches: number
  /** 本次同步已完成批次数 */
  completedBatches: number
  /** 当前批次已重试次数 */
  retries: number
  /** 完成百分比（0～100） */
  percent: number
  /** 最近一次失败原因（成功后清空） */
  lastError: string | null
  /** 快照分批对齐进度 */
  snapshot: SnapshotBatchProgress
  updatedAt: number
}

const progress: HubSubscriptionProgress = {
  phase: 'idle',
  total: 0,
  completed: 0,
  totalBatches: 0,
  completedBatches: 0,
  retries: 0,
  percent: 100,
  lastError: null,
  snapshot: {
    active: false, total: 0, completed: 0, totalBatches: 0, completedBatches: 0,
    inFlight: 0, maxParallel: DEFAULT_HUB_BATCH_CONFIG.snapshotMaxParallel, retries: 0, lastError: null
  },
  updatedAt: Date.now()
}

function touchProgress(): void {
  progress.percent = progress.total > 0 ? Math.min(100, Math.round((progress.completed / progress.total) * 100)) : 100
  progress.updatedAt = Date.now()
}

/** 只读查看当前/最近一次分批订阅与快照进度。 */
export function hubSubscriptionProgress(): HubSubscriptionProgress {
  return { ...progress, snapshot: { ...progress.snapshot } }
}

function resetProgress(): void {
  progress.phase = 'idle'
  progress.total = 0
  progress.completed = 0
  progress.totalBatches = 0
  progress.completedBatches = 0
  progress.retries = 0
  progress.lastError = null
  progress.snapshot = {
    active: false, total: 0, completed: 0, totalBatches: 0, completedBatches: 0,
    inFlight: 0, maxParallel: batchConfig.snapshotMaxParallel, retries: 0, lastError: null
  }
  touchProgress()
}

function beginSubscriptionProgress(total: number, totalBatches: number, phase: 'unsubscribing' | 'subscribing'): void {
  progress.phase = phase
  progress.total = total
  progress.completed = 0
  progress.totalBatches = totalBatches
  progress.completedBatches = 0
  progress.retries = 0
  progress.lastError = null
  touchProgress()
}

function settleSubscriptionBatch(count: number): void {
  progress.completed += count
  progress.completedBatches++
  progress.retries = 0
  touchProgress()
}

function beginSnapshotProgress(total: number): void {
  progress.snapshot = {
    active: true,
    total,
    completed: 0,
    totalBatches: Math.ceil(total / Math.max(1, batchConfig.snapshotBatchSize)),
    completedBatches: 0,
    inFlight: 0,
    maxParallel: Math.max(1, batchConfig.snapshotMaxParallel),
    retries: 0,
    lastError: null
  }
  touchProgress()
}

function endSnapshotProgress(error?: string | null): void {
  progress.snapshot.active = false
  progress.snapshot.inFlight = 0
  if (error !== undefined) progress.snapshot.lastError = error
  touchProgress()
}

function chunkIds(ids: readonly number[], size: number): number[][] {
  const step = Math.max(1, Math.floor(size))
  const batches: number[][] = []
  for (let index = 0; index < ids.length; index += step) batches.push(ids.slice(index, index + step))
  return batches
}

class BatchTimeoutError extends Error {
  constructor(message: string) {
    super(message)
    this.name = 'BatchTimeoutError'
  }
}

class BatchCancelledError extends Error {
  constructor() {
    super('Realtime batch request cancelled')
    this.name = 'BatchCancelledError'
  }
}

interface TimedInvoke<T> {
  promise: Promise<T>
  cancel: () => void
}

/** 发出单次 Hub 调用并附带超时；调用方可在取消/重拉时通过 cancel 清理挂起的计时器。 */
function startTimedInvoke<T>(current: SharedConnection, method: string, args: readonly unknown[], timeoutMs: number): TimedInvoke<T> {
  let cancel = (): void => {}
  const promise = new Promise<T>((resolve, reject) => {
    let settled = false
    const timer = setTimeout(() => {
      if (settled) return
      settled = true
      reject(new BatchTimeoutError(`Realtime ${method} request timed out after ${timeoutMs}ms`))
    }, timeoutMs)
    const settle = (action: () => void): void => {
      if (settled) return
      settled = true
      clearTimeout(timer)
      action()
    }
    cancel = () => settle(() => reject(new BatchCancelledError()))
    let request: Promise<T>
    try {
      request = Promise.resolve(current.hub.invoke<T>(method, ...args))
    } catch (error) {
      settle(() => reject(error))
      return
    }
    request.then(
      result => settle(() => resolve(result)),
      error => settle(() => reject(error))
    )
  })
  return { promise, cancel }
}

function invokeTimed<T>(current: SharedConnection, method: string, args: readonly unknown[], timeoutMs: number): Promise<T> {
  return startTimedInvoke<T>(current, method, args, timeoutMs).promise
}

/** 传输层/协商层字段：服务端新事件带事件序号、服务端时间与订阅版本；旧格式仍按 ts / sample sequence 处理。 */
type IncomingValue = Partial<TagValue> & {
  tagId: number
  timestamp?: number | null
  sampleSequence?: number | null
  eventSequence?: number | null
  serverTimestamp?: number | null
  subscriptionVersion?: number | null
}

interface NormalizedValue extends TagValue {
  eventSequence?: number
  timestamp: number
  serverTimestamp?: number
  subscriptionVersion?: number
}

function finiteNumber(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null
}

function normalizeIncomingValue(raw: unknown): NormalizedValue | null {
  if (!raw || typeof raw !== 'object') return null
  const item = raw as IncomingValue
  if (typeof item.tagId !== 'number' || !Number.isFinite(item.tagId)) return null
  const envelope = item.timestamp != null || item.serverTimestamp != null || item.subscriptionVersion != null ||
    item.sampleSequence != null || item.eventSequence != null
  const serverTimestamp = finiteNumber(item.serverTimestamp)
  const subscriptionVersion = finiteNumber(item.subscriptionVersion)
  const rawSequence = finiteNumber(item.sequence ?? null)
  const sampleSequence = finiteNumber(item.sampleSequence ?? null)
  // 新消息的 sequence 是服务端事件序号、sampleSequence 才是每测点样本序号；旧消息两者都按样本序号处理。
  const eventSequence = finiteNumber(item.eventSequence ?? null) ?? (envelope && rawSequence != null ? rawSequence : null)
  const sequence = sampleSequence ?? (!envelope && rawSequence != null ? rawSequence : null)
  const timestamp = finiteNumber(item.timestamp) ?? finiteNumber(item.ts) ?? 0
  const quality = (typeof item.quality === 'string' ? item.quality : 'Good') as TagQuality
  const normalized: NormalizedValue = {
    tagId: item.tagId,
    value: typeof item.value === 'number' && Number.isFinite(item.value) ? item.value : 0,
    quality,
    ts: timestamp,
    timestamp,
    sequence,
    ...(item.sourceTs !== undefined ? { sourceTs: item.sourceTs } : {}),
    ...(item.error !== undefined ? { error: item.error } : {}),
    ...(item.definitionRevision !== undefined ? { definitionRevision: item.definitionRevision } : {}),
    ...(item.text !== undefined ? { text: item.text } : {}),
    ...(item.simulated !== undefined ? { simulated: item.simulated } : {}),
    ...(item.dataType !== undefined ? { dataType: item.dataType } : {}),
    ...(item.unit !== undefined ? { unit: item.unit } : {}),
    ...(item.source !== undefined ? { source: item.source } : {}),
    ...(item.sourceGeneration !== undefined ? { sourceGeneration: item.sourceGeneration } : {}),
    ...(eventSequence != null ? { eventSequence } : {}),
    ...(serverTimestamp != null ? { serverTimestamp } : {}),
    ...(subscriptionVersion != null ? { subscriptionVersion } : {})
  }
  return normalized
}

interface RemoteInfo {
  heartbeatIntervalMs: number
  heartbeatTimeoutMs: number
  subscriptionIdleTimeoutMs: number
  maxSubscriptions: number
  maxClientRequestsPerSecond: number
}

interface ValueFreshnessMeta {
  receivedAt: number
  sampleTs: number
  quality: TagQuality
  eventSequence: number | null
  subscriptionVersion: number | null
}

interface ContinuityState {
  /** 已交付/已应用的最大事件序号，也是重连时向服务端请求补发的起点（最后确认序号） */
  lastSequence: number
  /** 最近一次收到服务端确认的已确认序号 */
  acknowledgedSequence: number
  subscriptionVersion: number
  serverLastSequence: number
  lastReplayCount: number
  totalReplayCount: number
  replayTruncatedCount: number
  replayFailureCount: number
  sequenceGapCount: number
  duplicateEventsDropped: number
  staleEventsDropped: number
  heartbeatStatus: HubHeartbeatStatus
  lastHeartbeatAt: number | null
  lastServerTimestamp: number | null
  lastHeartbeatRttMs: number | null
  missedHeartbeats: number
  heartbeatsSent: number
  heartbeatsFailed: number
  serverClockOffsetMs: number
  lastEventSequenceByTag: Map<number, number>
  valueMeta: Map<number, ValueFreshnessMeta>
}

const continuity: ContinuityState = {
  lastSequence: 0,
  acknowledgedSequence: 0,
  subscriptionVersion: 0,
  serverLastSequence: 0,
  lastReplayCount: 0,
  totalReplayCount: 0,
  replayTruncatedCount: 0,
  replayFailureCount: 0,
  sequenceGapCount: 0,
  duplicateEventsDropped: 0,
  staleEventsDropped: 0,
  heartbeatStatus: 'idle',
  lastHeartbeatAt: null,
  lastServerTimestamp: null,
  lastHeartbeatRttMs: null,
  missedHeartbeats: 0,
  heartbeatsSent: 0,
  heartbeatsFailed: 0,
  serverClockOffsetMs: 0,
  lastEventSequenceByTag: new Map(),
  valueMeta: new Map()
}

interface AlignmentState {
  startedAt: number
  deadline: number
  epoch: number
  requests: number
  resyncs: number
  merged: number
  accepted: number
  dropped: number
  attemptUpdates: number
  timer: ReturnType<typeof setTimeout> | null
  onResync: (() => void) | null
  onCancel: (() => void) | null
}

interface SnapshotOutcome {
  kind: 'values' | 'resync' | 'cancelled'
  values?: TagValue[]
}

interface SharedConnection {
  hub: signalR.HubConnection
  revision: number
  starting: Promise<void> | null
  syncing: Promise<void> | null
  // 四类订阅状态：申请（requested）、等待确认（pending）、实际订阅（subscribed）、服务端拒绝（denied）。
  requested: Set<number>
  pending: Set<number>
  subscribed: Set<number>
  denied: Set<number>
  // 重连对齐阶段：订阅已恢复但快照未到，期间到达的增量按测点合并缓存（每个测点仅保留最新有效值），
  // 快照对齐后再按水位放行；旧连接迟到值在进入缓存前就会被 isNewerValue 拒绝。
  aligning: boolean
  bufferedValues: Map<number, NormalizedValue>
  align: AlignmentState | null
  // 当前连接在途订阅/取消批次的取消回调：退役或清理订阅时立即撤销计时器，避免旧请求悬挂。
  pendingBatchCancels: Set<() => void>
  // 每个测点最近一次真正交给消费者的值（跨重连保留），用于拒绝旧连接迟到或重复的消息。
  lastApplied: Map<number, NormalizedValue>
  // 服务端会话能力（session 事件下发）；为 null 表示对端未提供连续性扩展（兼容旧服务端与测试桩）。
  remote: RemoteInfo | null
  replaySupported: boolean
  heartbeatTimer: ReturnType<typeof setInterval> | null
  heartbeatInFlight: boolean
}

function cancelPendingBatches(current: SharedConnection): void {
  for (const cancel of [...current.pendingBatchCancels]) cancel()
  current.pendingBatchCancels.clear()
}

// 固定大小的标量指标，不随重连次数增长；供验收脚本与 hubDiagnostics 核对缓存与恢复行为。
const recoveryStats = {
  lastRecoveryDurationMs: null as number | null,
  lastRecoveryMergedCount: 0,
  lastRecoveryAcceptedUpdates: 0,
  lastRecoveryBufferedTags: 0,
  lastRecoverySnapshotRequests: 0,
  lastRecoveryResyncCount: 0,
  snapshotTimeoutCount: 0,
  bufferLimitResyncCount: 0,
  lastError: null as string | null
}

const state = ref<HubState>('disconnected')
let connection: SharedConnection | null = null
let retry: ReturnType<typeof setTimeout> | undefined
let enabled = true
let connectedBefore = false
let lifecycle = 0

// tagId -> 订阅该测点的处理器集合；集合清空后引用计数归零才真正取消订阅
const tagListeners = new Map<number, Set<(value: TagValue) => void>>()
const tagRefs = new Map<number, number>()

const eventHandlers = new Map<string, Set<(payload: unknown) => void>>()
const reconnectedHandlers = new Set<() => void>()
const closedHandlers = new Set<() => void>()
const stateListeners = new Set<(next: HubState) => void>()
const subscriptionStateListeners = new Set<(change: TagSubscriptionStateChange) => void>()

export function hubState(): Ref<HubState> {
  return state
}

/** 状态变化回调：页面用它统一显示「失联/重连中」状态；订阅时立即回调一次当前状态。 */
export function onHubStateChange(listener: (next: HubState) => void): () => void {
  stateListeners.add(listener)
  try { listener(state.value) } catch { /* 单个消费者的渲染失败不影响其他订阅者 */ }
  return () => { stateListeners.delete(listener) }
}

function setState(next: HubState): void {
  if (state.value === next) return
  state.value = next
  for (const listener of [...stateListeners]) {
    try { listener(next) } catch { /* 单个消费者异常不影响连接状态机 */ }
  }
}

/** 只读诊断：验收/排障脚本用它核对订阅数是否在离开页面后回收，不参与连接逻辑。 */
export interface HubDiagnostics {
  state: HubState
  hasConnection: boolean
  /** 当前登记了消费者的唯一测点数（引用计数 > 0），即申请订阅的测点数 */
  tagSubscriptionCount: number
  /** 所有消费者持有的订阅引用总数（同一测点可被多个消费者订阅） */
  tagRefTotal: number
  tagListenerCount: number
  /** 申请订阅的测点数（含等待确认与被拒绝的测点） */
  requestedSubscriptionCount: number
  /** 已向服务端发出订阅/取消请求、等待回执确认的测点数 */
  pendingSubscriptionCount: number
  /** 服务端已确认的实际订阅数（不包含被拒绝的测点；对齐/重连中可能暂时少于申请数） */
  serverSubscribedCount: number
  /** 服务端明确拒绝的测点数 */
  deniedSubscriptionCount: number
  deniedTagIds: number[]
  pendingTagIds: number[]
  eventHandlerCount: number
  reconnectedHandlerCount: number
  closedHandlerCount: number
  /** 对齐缓存中的测点数（按测点合并，每个测点仅一条最新有效值） */
  bufferedValues: number
  /** 当前对齐窗口累计接受（含被合并覆盖）的增量条数 */
  bufferedUpdates: number
  /** 当前对齐窗口内被同一测点新值覆盖的合并次数 */
  bufferedMerged: number
  /** 最近一次恢复耗时（毫秒，含订阅同步、快照等待与缓存回放）；尚未成功恢复为 null */
  lastRecoveryDurationMs: number | null
  /** 最近一次恢复期间被同一测点新值合并覆盖的增量条数 */
  lastRecoveryMergedCount: number
  /** 最近一次恢复期间接受的增量总数 */
  lastRecoveryAcceptedUpdates: number
  /** 最近一次恢复完成时回放的缓存测点数 */
  lastRecoveryBufferedTags: number
  /** 最近一次恢复发出的快照请求数（含超限重拉） */
  lastRecoverySnapshotRequests: number
  /** 最近一次恢复因缓存超限重新拉取快照的次数 */
  lastRecoveryResyncCount: number
  /** 累计快照恢复超时次数 */
  snapshotTimeoutCount: number
  /** 累计缓存超限重拉快照次数 */
  bufferLimitResyncCount: number
  /** 最近一次恢复失败原因（成功后清空），如快照恢复超时 */
  lastError: string | null
  /** 当前生效的分批参数（单批订阅/快照测点数、并行数、超时与重试次数） */
  batchConfig: HubBatchConfig
  /** 订阅/快照分批进度（总批次、已完成批次、在途数、重试与错误信息） */
  subscriptionProgress: HubSubscriptionProgress
  /** 当前页面标签页的稳定客户端标识（服务端按它跨物理连接恢复逻辑会话） */
  clientId: string
  /** 对端是否提供连续性扩展（收到 session 事件后为 true） */
  continuityEnabled: boolean
  /** 已交付/已应用的最大事件序号，重连补发以此为起点 */
  lastSequence: number
  /** 最近一次被服务端确认的最后确认序列号 */
  acknowledgedSequence: number
  /** 服务端已产生的最大事件序号（来自 session/Resume/心跳） */
  serverLastSequence: number
  /** 当前已知订阅版本；订阅集合变化（含清理/回收）时单调递增 */
  subscriptionVersion: number
  /** 心跳状态：healthy/delayed/lost/disabled/idle */
  heartbeatStatus: HubHeartbeatStatus
  heartbeatIntervalMs: number
  heartbeatTimeoutMs: number
  lastHeartbeatAt: number | null
  heartbeatRoundTripMs: number | null
  serverClockOffsetMs: number
  /** 最近一次重连补发实际交付的事件数 */
  lastReplayCount: number
  /** 累计补发交付事件数 */
  totalReplayCount: number
  /** 服务端补发缓冲淘汰或版本不一致导致截断的次数 */
  replayTruncatedCount: number
  replayFailureCount: number
  /** 实时事件序号跳号次数（服务端合并/丢弃或补发截断时出现） */
  sequenceGapCount: number
  /** 因事件序号重复被丢弃的事件数 */
  duplicateEventsDropped: number
  /** 因样本时间戳/序号回退被丢弃的事件数 */
  staleEventsDropped: number
  /** 当前已应用值中按默认新鲜度阈值判定为过期的测点数 */
  staleTagCount: number
  staleAfterMs: number
  maxSubscriptions: number
}

export function hubDiagnostics(): HubDiagnostics {
  let tagRefTotal = 0
  for (const count of tagRefs.values()) tagRefTotal += count
  let tagListenerCount = 0
  for (const listeners of tagListeners.values()) tagListenerCount += listeners.size
  const now = Date.now()
  let staleTagCount = 0
  for (const tagId of tagRefs.keys()) {
    if (!continuity.valueMeta.has(tagId)) continue
    if (tagDataFreshness(tagId, HUB_VALUE_STALE_AFTER_MS, now).stale) staleTagCount++
  }
  const heartbeat = computeHeartbeatSnapshot(now)
  const remote = connection?.remote ?? null
  return {
    state: state.value,
    hasConnection: !!connection,
    tagSubscriptionCount: tagRefs.size,
    tagRefTotal,
    tagListenerCount,
    requestedSubscriptionCount: tagRefs.size,
    pendingSubscriptionCount: connection?.pending.size ?? 0,
    serverSubscribedCount: connection?.subscribed.size ?? 0,
    deniedSubscriptionCount: connection?.denied.size ?? 0,
    deniedTagIds: connection ? [...connection.denied] : [],
    pendingTagIds: connection ? [...connection.pending] : [],
    eventHandlerCount: [...eventHandlers.values()].reduce((sum, handlers) => sum + handlers.size, 0),
    reconnectedHandlerCount: reconnectedHandlers.size,
    closedHandlerCount: closedHandlers.size,
    bufferedValues: connection?.bufferedValues.size ?? 0,
    bufferedUpdates: connection?.align?.attemptUpdates ?? 0,
    bufferedMerged: connection?.align?.merged ?? 0,
    lastRecoveryDurationMs: recoveryStats.lastRecoveryDurationMs,
    lastRecoveryMergedCount: recoveryStats.lastRecoveryMergedCount,
    lastRecoveryAcceptedUpdates: recoveryStats.lastRecoveryAcceptedUpdates,
    lastRecoveryBufferedTags: recoveryStats.lastRecoveryBufferedTags,
    lastRecoverySnapshotRequests: recoveryStats.lastRecoverySnapshotRequests,
    lastRecoveryResyncCount: recoveryStats.lastRecoveryResyncCount,
    snapshotTimeoutCount: recoveryStats.snapshotTimeoutCount,
    bufferLimitResyncCount: recoveryStats.bufferLimitResyncCount,
    lastError: recoveryStats.lastError,
    batchConfig: hubBatchConfig(),
    subscriptionProgress: hubSubscriptionProgress(),
    clientId: HUB_CLIENT_ID,
    continuityEnabled: !!remote,
    lastSequence: continuity.lastSequence,
    acknowledgedSequence: continuity.acknowledgedSequence,
    serverLastSequence: continuity.serverLastSequence,
    subscriptionVersion: continuity.subscriptionVersion,
    heartbeatStatus: heartbeat.status,
    heartbeatIntervalMs: heartbeat.intervalMs,
    heartbeatTimeoutMs: heartbeat.timeoutMs,
    lastHeartbeatAt: continuity.lastHeartbeatAt,
    heartbeatRoundTripMs: continuity.lastHeartbeatRttMs,
    serverClockOffsetMs: continuity.serverClockOffsetMs,
    lastReplayCount: continuity.lastReplayCount,
    totalReplayCount: continuity.totalReplayCount,
    replayTruncatedCount: continuity.replayTruncatedCount,
    replayFailureCount: continuity.replayFailureCount,
    sequenceGapCount: continuity.sequenceGapCount,
    duplicateEventsDropped: continuity.duplicateEventsDropped,
    staleEventsDropped: continuity.staleEventsDropped,
    staleTagCount,
    staleAfterMs: HUB_VALUE_STALE_AFTER_MS,
    maxSubscriptions: remote?.maxSubscriptions ?? 0
  }
}

function computeHeartbeatSnapshot(now: number): HubHeartbeatSnapshot {
  const remote = connection?.remote ?? null
  const intervalMs = remote?.heartbeatIntervalMs ?? 0
  const timeoutMs = remote?.heartbeatTimeoutMs ?? 0
  let status: HubHeartbeatStatus
  if (!remote) status = continuity.heartbeatStatus === 'lost' ? 'lost' : 'idle'
  else if (intervalMs <= 0) status = 'disabled'
  else if (state.value === 'disconnected' || state.value === 'reconnecting') status = continuity.lastHeartbeatAt == null ? 'idle' : 'lost'
  else if (continuity.lastHeartbeatAt == null) status = 'idle'
  else {
    const elapsed = Math.max(0, now - continuity.lastHeartbeatAt)
    if (timeoutMs > 0 && elapsed > timeoutMs) status = 'lost'
    else if (elapsed > intervalMs * 1.5) status = 'delayed'
    else status = 'healthy'
  }
  return {
    status,
    lastReceivedAt: continuity.lastHeartbeatAt,
    intervalMs,
    timeoutMs,
    missed: continuity.missedHeartbeats,
    roundTripMs: continuity.lastHeartbeatRttMs,
    serverClockOffsetMs: continuity.serverClockOffsetMs,
    lastServerTimestamp: continuity.lastServerTimestamp,
    serverLastSequence: continuity.serverLastSequence,
    subscriptionVersion: continuity.subscriptionVersion,
    lastAcknowledgedSequence: continuity.acknowledgedSequence,
    heartbeatsSent: continuity.heartbeatsSent,
    heartbeatsFailed: continuity.heartbeatsFailed
  }
}

/** 当前心跳状态：健康、延迟、丢失、禁用或未启用（兼容旧服务端）。 */
export function hubHeartbeat(now: number = Date.now()): HubHeartbeatSnapshot {
  return computeHeartbeatSnapshot(now)
}

/**
 * 判断单个测点的数据是否过期：连接断开/重连中、距上次收到推送超过阈值、
 * 或按服务端时钟估算的数据时间戳年龄超过阈值，任一满足即判定 stale。
 * 默认阈值 15 秒，可由页面按 /api/realtime/freshness 的逐点阈值传入覆盖。
 */
export function tagDataFreshness(
  tagId: number,
  staleAfterMs: number = HUB_VALUE_STALE_AFTER_MS,
  now: number = Date.now()
): TagDataFreshness {
  const meta = continuity.valueMeta.get(tagId)
  if (!meta) {
    return {
      tagId, state: 'missing', stale: true, ageMs: null, sampleAgeMs: null,
      sampleTs: null, receivedAt: null, quality: null, eventSequence: null, subscriptionVersion: null
    }
  }
  const threshold = Number.isFinite(staleAfterMs) && staleAfterMs > 0 ? staleAfterMs : HUB_VALUE_STALE_AFTER_MS
  const ageMs = Math.max(0, now - meta.receivedAt)
  const serverNow = now + continuity.serverClockOffsetMs
  const sampleAgeMs = Math.max(0, serverNow - meta.sampleTs)
  const linkDown = !connection || state.value === 'disconnected' || state.value === 'reconnecting'
  const stale = linkDown || ageMs > threshold || sampleAgeMs > threshold
  return {
    tagId,
    state: stale ? 'stale' : 'fresh',
    stale,
    ageMs,
    sampleAgeMs,
    sampleTs: meta.sampleTs,
    receivedAt: meta.receivedAt,
    quality: meta.quality,
    eventSequence: meta.eventSequence,
    subscriptionVersion: meta.subscriptionVersion
  }
}

/** 查询单个测点当前的实际订阅状态；连接尚未建立或正在重连时按“已申请”处理。 */
export function tagSubscriptionState(tagId: number): TagSubscriptionState {
  const current = connection
  if (current) {
    if (current.denied.has(tagId)) return 'denied'
    if (current.pending.has(tagId)) return 'pending'
    if (current.subscribed.has(tagId)) return 'subscribed'
    if (current.requested.has(tagId)) return 'requested'
  }
  return tagRefs.has(tagId) ? 'requested' : 'idle'
}

/**
 * 订阅状态变化回调：页面用它显示“无权限”等明确状态，
 * 并在 denied 时清理该测点在本页的缓存值。
 */
export function onTagSubscriptionStateChange(listener: (change: TagSubscriptionStateChange) => void): () => void {
  subscriptionStateListeners.add(listener)
  return () => { subscriptionStateListeners.delete(listener) }
}

/**
 * 权限、配置或连接发生变化后重新申请此前被拒绝的测点。
 * 只在显式触发时清空 denied 并重新同步，不会在拒绝后自动重试。
 */
export function retryDeniedSubscriptions(): Promise<void> {
  const current = connection
  if (!current || current.denied.size === 0) return Promise.resolve()
  const before = snapshotTagStates(current.denied)
  current.denied.clear()
  notifyTagStates(before)
  return syncCurrentTags()
}

function snapshotTagStates(ids: Iterable<number>): Map<number, TagSubscriptionState> {
  const states = new Map<number, TagSubscriptionState>()
  for (const id of ids) states.set(id, tagSubscriptionState(id))
  return states
}

function notifyTagStates(before: Map<number, TagSubscriptionState>): void {
  for (const [tagId, previous] of before) {
    const state = tagSubscriptionState(tagId)
    if (state === previous) continue
    for (const listener of [...subscriptionStateListeners]) {
      try {
        listener({ tagId, state, previous })
      } catch {
        // 单个消费者的界面清理失败不影响连接状态机。
      }
    }
  }
}

function syncRequested(current: SharedConnection): void {
  current.requested.clear()
  for (const id of tagRefs.keys()) current.requested.add(id)
}

function hasConsumers(): boolean {
  return !!(tagRefs.size || eventHandlers.size || reconnectedHandlers.size || closedHandlers.size)
}

function canConnect(): boolean {
  return enabled && !!readStoredToken() && hasConsumers()
}

function clearRetry(): void {
  if (retry === undefined) return
  clearTimeout(retry)
  retry = undefined
}

function stopHub(hub: signalR.HubConnection): void {
  void hub.stop().catch(error => { console.warn('Failed to stop realtime connection', error) })
}

function retire(current: SharedConnection): void {
  if (connection !== current) return
  stopHeartbeatLoop(current)
  const affected = new Set([...current.requested, ...current.subscribed, ...current.denied, ...current.pending])
  const before = snapshotTagStates(affected)
  connection = null
  current.revision++
  // 旧连接的订阅表直接作废：切换账号后旧订阅不能延续到新连接。
  current.requested.clear()
  current.subscribed.clear()
  current.denied.clear()
  current.pending.clear()
  cancelPendingBatches(current)
  abortAlignment(current)
  if (progress.phase === 'subscribing' || progress.phase === 'unsubscribing') {
    progress.phase = 'idle'
    touchProgress()
  }
  notifyTagStates(before)
  setState('disconnected')
  stopHub(current.hub)
}

function isCurrent(current: SharedConnection, revision: number): boolean {
  return connection === current && current.revision === revision
}

function usable(current: SharedConnection, revision: number): boolean {
  if (!isCurrent(current, revision)) return false
  if (canConnect()) return true
  resetHub()
  return false
}

function failed(current: SharedConnection, revision: number): void {
  if (!isCurrent(current, revision)) return
  retire(current)
  scheduleRetry()
}

/** 单批订阅/取消订阅请求：超时按配置重试当前批次，已完成批次不会重复提交。 */
async function invokeSubscriptionBatch<T>(
  current: SharedConnection,
  revision: number,
  method: string,
  batch: number[]
): Promise<T> {
  let attempt = 0
  let rateRetries = 0
  for (;;) {
    const timeoutMs = Math.max(1, batchConfig.batchTimeoutMs)
    const timed = startTimedInvoke<T>(current, method, [batch], timeoutMs)
    current.pendingBatchCancels.add(timed.cancel)
    try {
      const result = await timed.promise
      current.pendingBatchCancels.delete(timed.cancel)
      return result
    } catch (error) {
      current.pendingBatchCancels.delete(timed.cancel)
      if (!usable(current, revision)) throw error
      if (error instanceof BatchTimeoutError && attempt < batchConfig.maxRetries) {
        attempt++
        progress.retries = attempt
        progress.lastError = error.message
        touchProgress()
        continue
      }
      const rateDelay = rateLimitRetryDelay(error)
      if (rateDelay != null && rateRetries < 8 && usable(current, revision)) {
        rateRetries++
        progress.retries = attempt + rateRetries
        progress.lastError = error instanceof Error ? error.message : String(error)
        touchProgress()
        await wait(rateDelay)
        if (!usable(current, revision)) throw error
        continue
      }
      throw error
    }
  }
}

/** 服务端客户端速率限制错误 → 建议等待毫秒；非限流错误返回 null。 */
function rateLimitRetryDelay(error: unknown): number | null {
  const message = error instanceof Error ? error.message : String(error ?? '')
  if (!message.includes('realtime_rate_limited')) return null
  const match = /(\d+)\s*ms/.exec(message)
  const parsed = match ? Number(match[1]) : NaN
  return Number.isFinite(parsed) && parsed > 0 ? Math.max(10, Math.min(parsed, 5000)) : 250
}

function wait(ms: number): Promise<void> {
  return new Promise(resolve => setTimeout(resolve, ms))
}

async function subscribeBatch(current: SharedConnection, revision: number, batch: number[]): Promise<void> {
  progress.retries = 0
  const beforePending = snapshotTagStates(batch)
  for (const id of batch) current.pending.add(id)
  notifyTagStates(beforePending)
  // 服务端返回实际允许订阅的测点：只把这个返回值当作“实际订阅成功”的依据。
  const result = await invokeSubscriptionBatch<number[]>(current, revision, 'Subscribe', batch)
  if (!usable(current, revision)) return
  const requestedIds = new Set(batch)
  const allowed = Array.isArray(result) ? result.filter(id => typeof id === 'number' && requestedIds.has(id)) : []
  const beforeSettled = snapshotTagStates(batch)
  for (const id of batch) current.pending.delete(id)
  const allowedSet = new Set(allowed)
  const denied: number[] = []
  for (const id of batch) {
    if (allowedSet.has(id)) {
      current.subscribed.add(id)
      current.denied.delete(id)
    } else if (current.requested.has(id)) {
      current.subscribed.delete(id)
      current.denied.add(id)
      denied.push(id)
    }
  }
  if (denied.length) purgeDeniedValues(current, denied)
  notifyTagStates(beforeSettled)
  settleSubscriptionBatch(batch.length)
}

async function unsubscribeBatch(current: SharedConnection, revision: number, batch: number[]): Promise<void> {
  progress.retries = 0
  const beforePending = snapshotTagStates(batch)
  for (const id of batch) current.pending.add(id)
  notifyTagStates(beforePending)
  await invokeSubscriptionBatch<void>(current, revision, 'Unsubscribe', batch)
  if (!usable(current, revision)) return
  const beforeSettled = snapshotTagStates(batch)
  for (const id of batch) current.pending.delete(id)
  for (const id of batch) current.subscribed.delete(id)
  notifyTagStates(beforeSettled)
  settleSubscriptionBatch(batch.length)
}

/** 同一连接串行同步订阅差集：分批发送并逐批确认，启动和并发消费者不会重复 Subscribe。 */
function syncSubscriptions(current: SharedConnection, revision: number): Promise<void> {
  if (!usable(current, revision) || current.hub.state !== signalR.HubConnectionState.Connected) return Promise.resolve()
  if (current.syncing) return current.syncing.then(() => syncSubscriptions(current, revision))
  syncRequested(current)
  // 已经不再申请的测点，其拒绝记录直接作废，避免取消订阅后仍残留“无权限”状态。
  for (const id of [...current.denied]) if (!current.requested.has(id)) current.denied.delete(id)
  const removed = [...current.subscribed].filter(id => !current.requested.has(id))
  const added = [...current.requested].filter(id =>
    !current.subscribed.has(id) && !current.denied.has(id) && !current.pending.has(id))
  if (!removed.length && !added.length) return Promise.resolve()
  const removeBatches = chunkIds(removed, batchConfig.subscribeBatchSize)
  const addBatches = chunkIds(added, batchConfig.subscribeBatchSize)
  beginSubscriptionProgress(removed.length + added.length, removeBatches.length + addBatches.length,
    removed.length ? 'unsubscribing' : 'subscribing')
  const syncing = Promise.resolve().then(async () => {
    if (!usable(current, revision)) return
    try {
      if (removeBatches.length) {
        progress.phase = 'unsubscribing'
        touchProgress()
        for (const batch of removeBatches) {
          if (!usable(current, revision)) return
          await unsubscribeBatch(current, revision, batch)
        }
      }
      if (addBatches.length) {
        progress.phase = 'subscribing'
        touchProgress()
        for (const batch of addBatches) {
          if (!usable(current, revision)) return
          await subscribeBatch(current, revision, batch)
        }
      }
      if (!usable(current, revision)) return
      progress.phase = 'completed'
      progress.lastError = null
      touchProgress()
    } catch (error) {
      // 旧连接/旧修订的失败不能覆盖新连接已完成的进度，只保留当前连接的错误。
      if (isCurrent(current, revision)) {
        progress.phase = 'failed'
        progress.lastError = error instanceof Error ? error.message : String(error)
        touchProgress()
      }
      throw error
    }
  }).finally(() => {
    if (current.syncing === syncing) current.syncing = null
  })
  current.syncing = syncing
  // 包括 await/清理期间发生的登记和释放，通知恢复前必须收敛到最新并集。
  return syncing.then(() => syncSubscriptions(current, revision))
}

/** 被拒绝的测点不再允许展示：清掉内部水位缓存与待对齐增量，防止旧值回填。 */
function purgeDeniedValues(current: SharedConnection, tagIds: readonly number[]): void {
  if (!tagIds.length) return
  const denied = new Set(tagIds)
  for (const id of denied) {
    current.lastApplied.delete(id)
    current.bufferedValues.delete(id)
    continuity.valueMeta.delete(id)
    if (!tagRefs.has(id)) continuity.lastEventSequenceByTag.delete(id)
  }
}

// 与服务端 TagValueOrdering 对齐的新旧判定：时间戳不允许回退；同来源同代次按序号，其余按采样时间。
function isNewerValue(previous: TagValue | undefined, incoming: TagValue): boolean {
  if (!previous) return true
  if (previous.tagId !== incoming.tagId) return true
  const previousTs = typeof previous.ts === 'number' ? previous.ts : 0
  const incomingTs = typeof incoming.ts === 'number' ? incoming.ts : 0
  const previousSource = previous.source ?? null
  const incomingSource = incoming.source ?? null
  if (previousSource === null || incomingSource === null || previousSource !== incomingSource)
    return incomingTs > previousTs || (incomingTs === previousTs && incoming.quality !== previous.quality)
  if (previous.sourceGeneration != null && incoming.sourceGeneration != null &&
      previous.sourceGeneration !== incoming.sourceGeneration)
    return incoming.sourceGeneration > previous.sourceGeneration
  if (previous.sequence != null && incoming.sequence != null) {
    if (incoming.sequence !== previous.sequence) return incoming.sequence > previous.sequence
    return incomingTs > previousTs || (incomingTs === previousTs && incoming.quality !== previous.quality)
  }
  return incomingTs > previousTs || (incomingTs === previousTs && incoming.quality !== previous.quality)
}

/** 采样排序的平局判定：来源/代次/样本序号不冲突，且采样时间戳与质量相同。 */
function isOrderingTie(previous: TagValue, incoming: TagValue): boolean {
  if (previous.tagId !== incoming.tagId) return false
  const previousSource = previous.source ?? null
  const incomingSource = incoming.source ?? null
  if (previousSource !== null && incomingSource !== null && previousSource !== incomingSource) return false
  if (previous.sourceGeneration != null && incoming.sourceGeneration != null &&
      previous.sourceGeneration !== incoming.sourceGeneration) return false
  const previousTs = typeof previous.ts === 'number' ? previous.ts : 0
  const incomingTs = typeof incoming.ts === 'number' ? incoming.ts : 0
  return previousTs === incomingTs && previous.quality === incoming.quality
}

/**
 * 新格式事件的单调事件序号是同一订阅流内的交付顺序：同一采样毫秒内连续更新的两个值
 * （采样时间戳与质量相同）按更高事件序号接受；旧格式消息仍完全沿用 isNewerValue 水位。
 */
function shouldAcceptValue(previous: TagValue | undefined, incoming: NormalizedValue): boolean {
  if (!previous) return true
  if (isNewerValue(previous, incoming)) return true
  if (incoming.eventSequence == null) return false
  const previousEventSequence = (previous as NormalizedValue).eventSequence
  if (previousEventSequence == null || incoming.eventSequence <= previousEventSequence) return false
  if (previous.sequence != null && incoming.sequence != null && incoming.sequence < previous.sequence) return false
  return isOrderingTie(previous, incoming)
}

function recordAppliedValue(value: NormalizedValue): void {
  continuity.valueMeta.set(value.tagId, {
    receivedAt: Date.now(),
    sampleTs: value.ts,
    quality: value.quality,
    eventSequence: value.eventSequence ?? null,
    subscriptionVersion: value.subscriptionVersion ?? null
  })
  if (value.eventSequence == null) return
  const sequence = value.eventSequence
  const previousMax = continuity.lastSequence
  if (sequence > previousMax) {
    // 首个事件不判断跳号；重连补发/实时流中出现 > 上一序号 + 1 说明中间有合并或淘汰，记录数据缺口指标。
    if (previousMax > 0 && sequence > previousMax + 1) continuity.sequenceGapCount++
    continuity.lastSequence = sequence
  }
  if (sequence > continuity.serverLastSequence) continuity.serverLastSequence = sequence
  const previousTagSequence = continuity.lastEventSequenceByTag.get(value.tagId)
  if (previousTagSequence == null || sequence > previousTagSequence) continuity.lastEventSequenceByTag.set(value.tagId, sequence)
}

function deliverValues(current: SharedConnection, incoming: NormalizedValue[], _options?: { replay?: boolean }): void {
  for (const value of incoming) {
    if (typeof value?.tagId !== 'number') continue
    // 被服务端拒绝的测点即使收到迟到推送也不得进入缓存或交给消费者。
    if (current.denied.has(value.tagId)) continue
    if (value.eventSequence != null) {
      const lastTagSequence = continuity.lastEventSequenceByTag.get(value.tagId)
      if (lastTagSequence != null && value.eventSequence <= lastTagSequence) {
        // 同一事件因补发与实时流重叠或重复订阅再次到达：按事件序号去重，绝不重复交付。
        continuity.duplicateEventsDropped++
        continuity.staleEventsDropped++
        continue
      }
    }
    const previous = current.lastApplied.get(value.tagId)
    if (!shouldAcceptValue(previous, value)) {
      continuity.staleEventsDropped++
      continue
    }
    current.lastApplied.set(value.tagId, value)
    recordAppliedValue(value)
    const listeners = tagListeners.get(value.tagId)
    if (!listeners?.size) continue
    for (const listener of [...listeners]) {
      try {
        listener(value)
      } catch {
        // 单个订阅者抛异常只隔离它自己：不重试，同一批里其余订阅者照常收到该值。
      }
    }
  }
}

function beginAlignment(current: SharedConnection): void {
  abortAlignment(current)
  const now = Date.now()
  current.aligning = true
  current.align = {
    startedAt: now,
    deadline: now + HUB_SNAPSHOT_TIMEOUT_MS,
    epoch: 0,
    requests: 0,
    resyncs: 0,
    merged: 0,
    accepted: 0,
    dropped: 0,
    attemptUpdates: 0,
    timer: null,
    onResync: null,
    onCancel: null
  }
}

function abortAlignment(current: SharedConnection): void {
  const align = current.align
  if (align?.timer != null) clearTimeout(align.timer)
  if (align) {
    align.timer = null
    align.onResync = null
    const cancel = align.onCancel
    align.onCancel = null
    if (cancel) cancel()
  }
  current.align = null
  current.aligning = false
  current.bufferedValues.clear()
  if (progress.snapshot.active || progress.snapshot.inFlight > 0) endSnapshotProgress()
}

function alignmentLimits(current: SharedConnection): { tags: number; updates: number } {
  const active = Math.max(tagRefs.size, current.subscribed.size)
  return {
    tags: Math.max(HUB_MAX_BUFFERED_TAGS, active * 2),
    updates: Math.max(HUB_MAX_BUFFERED_UPDATES, active * HUB_MIN_BUFFERED_UPDATES_PER_TAG)
  }
}

/** 缓存超过上限：丢弃当前合并缓存并让正在等待的快照作废旧纪元，随后重新拉取快照。 */
function resyncAlignment(current: SharedConnection, reason: 'tag-limit' | 'update-limit'): void {
  const align = current.align
  if (!align) return
  align.epoch++
  align.resyncs++
  align.attemptUpdates = 0
  current.bufferedValues.clear()
  recoveryStats.bufferLimitResyncCount++
  const wake = align.onResync
  align.onResync = null
  if (align.timer != null) {
    clearTimeout(align.timer)
    align.timer = null
  }
  if (wake) wake()
  else console.info(`[realtime] alignment buffer limit reached (${reason}), re-requesting snapshot`)
}

/**
 * 对齐期间到达的增量按测点合并：每个测点仅保留最新有效值，新旧判定沿用 isNewerValue。
 * 只为仍有消费者且未被拒绝的测点缓存，其余值不可能显示，不占用缓存。
 */
function bufferAlignmentValues(current: SharedConnection, incoming: NormalizedValue[]): void {
  const align = current.align
  if (!align || !Array.isArray(incoming)) return
  const limits = alignmentLimits(current)
  for (const value of incoming) {
    if (typeof value?.tagId !== 'number') continue
    if (!tagRefs.has(value.tagId) || current.denied.has(value.tagId)) {
      align.dropped++
      continue
    }
    if (value.eventSequence != null) {
      const lastTagSequence = continuity.lastEventSequenceByTag.get(value.tagId)
      if (lastTagSequence != null && value.eventSequence <= lastTagSequence) {
        align.dropped++
        continuity.duplicateEventsDropped++
        continue
      }
    }
    const buffered = current.bufferedValues.get(value.tagId)
    if (buffered && value.eventSequence != null && buffered.eventSequence != null && value.eventSequence <= buffered.eventSequence) {
      align.dropped++
      continuity.duplicateEventsDropped++
      continue
    }
    // 沿用来源/代次/序号/时间戳判定：回退值（含旧连接迟到值）不进入缓存，更不会覆盖最新有效值。
    if (!shouldAcceptValue(buffered ?? current.lastApplied.get(value.tagId), value)) {
      align.dropped++
      continue
    }
    if (buffered) align.merged++
    current.bufferedValues.set(value.tagId, value)
    align.accepted++
    align.attemptUpdates++
    if (current.bufferedValues.size > limits.tags || align.attemptUpdates >= limits.updates) {
      resyncAlignment(current, current.bufferedValues.size > limits.tags ? 'tag-limit' : 'update-limit')
      return
    }
  }
}

/**
 * 在总时限内等待一轮快照：按 snapshotBatchSize 分批、最多 snapshotMaxParallel 批并行，
 * 单批超时按 maxRetries 重试该批；缓存超限时提前唤醒并按新纪元整轮重拉，迟到的旧纪元响应直接丢弃。
 */
function awaitSnapshot(
  current: SharedConnection,
  revision: number,
  align: AlignmentState,
  epoch: number,
  ids: number[]
): Promise<SnapshotOutcome> {
  return new Promise<SnapshotOutcome>((resolve, reject) => {
    let settled = false
    let failed = false
    const cancels = new Set<() => void>()
    const cancelPending = (): void => {
      for (const cancel of [...cancels]) cancel()
      cancels.clear()
    }
    const onCancel = (): void => finish(() => resolve({ kind: 'cancelled' }))
    const onResync = (): void => finish(() => resolve({ kind: 'resync' }))
    const finish = (settle: () => void): void => {
      if (settled) return
      settled = true
      if (align.timer != null) {
        clearTimeout(align.timer)
        align.timer = null
      }
      if (align.onResync === onResync) align.onResync = null
      if (align.onCancel === onCancel) align.onCancel = null
      cancelPending()
      settle()
    }
    const failTimeout = (): void => finish(() => {
      const error = new Error(`Realtime snapshot recovery timeout after ${HUB_SNAPSHOT_TIMEOUT_MS}ms`)
      recoveryStats.snapshotTimeoutCount++
      recoveryStats.lastError = error.message
      progress.snapshot.lastError = error.message
      console.warn(`[realtime] ${error.message}; reconnecting`)
      reject(error)
    })
    align.onResync = onResync
    align.onCancel = onCancel
    const remaining = align.deadline - Date.now()
    if (remaining <= 0) {
      failTimeout()
      return
    }
    align.timer = setTimeout(failTimeout, remaining)

    const batches = chunkIds(ids, batchConfig.snapshotBatchSize)
    beginSnapshotProgress(ids.length)
    const results: TagValue[][] = new Array(batches.length)
    let nextBatch = 0

    const requestBatch = async (batch: number[]): Promise<TagValue[] | null> => {
      let attempt = 0
      let rateRetries = 0
      for (;;) {
        if (settled || failed) return null
        if (!isCurrent(current, revision) || current.align !== align || align.epoch !== epoch) return null
        align.requests++
        const timeoutMs = Math.max(1, batchConfig.batchTimeoutMs)
        const timed = startTimedInvoke<TagValue[]>(current, 'Snapshot', [batch], timeoutMs)
        cancels.add(timed.cancel)
        try {
          const result = await timed.promise
          cancels.delete(timed.cancel)
          if (settled || failed) return null
          if (!isCurrent(current, revision) || current.align !== align || align.epoch !== epoch) return null
          return Array.isArray(result) ? result : []
        } catch (error) {
          cancels.delete(timed.cancel)
          if (error instanceof BatchCancelledError || settled || failed) return null
          if (!isCurrent(current, revision) || current.align !== align || align.epoch !== epoch) return null
          if (error instanceof BatchTimeoutError && attempt < batchConfig.maxRetries) {
            attempt++
            progress.snapshot.retries = attempt
            progress.snapshot.lastError = error.message
            touchProgress()
            continue
          }
          const rateDelay = rateLimitRetryDelay(error)
          if (rateDelay != null && rateRetries < 8) {
            rateRetries++
            progress.snapshot.retries = attempt + rateRetries
            progress.snapshot.lastError = error instanceof Error ? error.message : String(error)
            touchProgress()
            await wait(rateDelay)
            continue
          }
          throw error
        }
      }
    }

    const worker = async (): Promise<void> => {
      for (;;) {
        if (settled || failed) return
        if (!isCurrent(current, revision) || current.align !== align || align.epoch !== epoch) return
        const index = nextBatch++
        if (index >= batches.length) return
        const batch = batches[index]
        progress.snapshot.inFlight++
        progress.snapshot.retries = 0
        touchProgress()
        try {
          const values = await requestBatch(batch)
          progress.snapshot.inFlight = Math.max(0, progress.snapshot.inFlight - 1)
          if (values == null) {
            touchProgress()
            return
          }
          results[index] = values
          progress.snapshot.completed += batch.length
          progress.snapshot.completedBatches++
          progress.snapshot.lastError = null
          progress.snapshot.retries = 0
          touchProgress()
        } catch (error) {
          failed = true
          progress.snapshot.inFlight = Math.max(0, progress.snapshot.inFlight - 1)
          progress.snapshot.lastError = error instanceof Error ? error.message : String(error)
          touchProgress()
          throw error
        }
      }
    }

    const concurrency = Math.min(Math.max(1, batchConfig.snapshotMaxParallel), batches.length)
    Promise.all(Array.from({ length: concurrency }, () => worker())).then(() => {
      if (settled || failed) return
      if (!isCurrent(current, revision) || current.align !== align || align.epoch !== epoch) {
        finish(() => resolve({ kind: 'cancelled' }))
        return
      }
      finish(() => resolve({ kind: 'values', values: results.flat() }))
    }, error => {
      if (settled) return
      if (!isCurrent(current, revision) || current.align !== align || align.epoch !== epoch) {
        finish(() => resolve({ kind: 'cancelled' }))
        return
      }
      finish(() => reject(error))
    })
  })
}

function completeAlignment(current: SharedConnection, snapshot: TagValue[]): void {
  const align = current.align
  if (align?.timer != null) clearTimeout(align.timer)
  if (align) {
    align.timer = null
    align.onResync = null
    align.onCancel = null
  }
  current.align = null
  current.aligning = false
  endSnapshotProgress(null)
  const buffered = [...current.bufferedValues.values()]
  current.bufferedValues.clear()
  // 快照先抬水位，再按原规则放行合并后的每测点最新增量。
  const normalizedSnapshot = snapshot.map(normalizeIncomingValue).filter((value): value is NormalizedValue => value != null)
  deliverValues(current, normalizedSnapshot)
  deliverValues(current, buffered)
  if (!align) return
  const durationMs = Math.max(0, Date.now() - align.startedAt)
  recoveryStats.lastRecoveryDurationMs = durationMs
  recoveryStats.lastRecoveryMergedCount = align.merged
  recoveryStats.lastRecoveryAcceptedUpdates = align.accepted
  recoveryStats.lastRecoveryBufferedTags = buffered.length
  recoveryStats.lastRecoverySnapshotRequests = align.requests
  recoveryStats.lastRecoveryResyncCount = align.resyncs
  recoveryStats.lastError = null
  console.info(`[realtime] snapshot alignment complete in ${durationMs}ms: ${align.merged} merged, ${align.accepted} accepted, ${buffered.length} buffered tags replayed (${align.requests} snapshot requests, ${align.resyncs} resyncs)`)
}

async function alignWithSnapshot(current: SharedConnection, revision: number): Promise<void> {
  for (;;) {
    if (!usable(current, revision)) return
    if (current.hub.state !== signalR.HubConnectionState.Connected) throw new Error('Realtime connection closed during recovery')
    await syncSubscriptions(current, revision)
    if (!usable(current, revision)) return
    const align = current.align
    if (!current.aligning || !align) return
    if (current.hub.state !== signalR.HubConnectionState.Connected) throw new Error('Realtime connection closed during recovery')
    const ids = [...current.subscribed]
    if (!ids.length) {
      current.bufferedValues.clear()
      completeAlignment(current, [])
      return
    }
    const epoch = ++align.epoch
    const outcome = await awaitSnapshot(current, revision, align, epoch, ids)
    if (outcome.kind === 'cancelled') return
    if (!usable(current, revision)) return
    if (outcome.kind === 'resync') continue
    completeAlignment(current, outcome.values ?? [])
    return
  }
}

/**
 * 断线重连补发：用最后确认序号 + 已知订阅版本向服务端请求断线期间仍保留的事件，
 * 并附带当前期望订阅集合，让服务端回收断线期间已释放的停放订阅。补发事件直接交付（按事件序号去重），
 * 随后的 Snapshot 对齐负责补齐最新关键状态；补发失败/截断不会阻断恢复。
 */
async function replayMissed(current: SharedConnection, revision: number): Promise<void> {
  if (!current.remote || !current.replaySupported) return
  const requestedSequence = continuity.lastSequence
  const requestedVersion = continuity.subscriptionVersion
  const desiredTagIds = [...tagRefs.keys()]
  let rateRetries = 0
  let result: Record<string, unknown> | undefined
  for (;;) {
    try {
      result = await invokeTimed<Record<string, unknown> | undefined>(
        current, 'Resume', [requestedSequence, requestedVersion, desiredTagIds], Math.max(1000, batchConfig.batchTimeoutMs))
      break
    } catch (error) {
      if (!usable(current, revision)) return
      if (isMissingMethodError(error)) {
        current.replaySupported = false
        return
      }
      const delay = rateLimitRetryDelay(error)
      if (delay != null && rateRetries < 8) {
        rateRetries++
        await wait(delay)
        if (!usable(current, revision)) return
        continue
      }
      continuity.replayFailureCount++
      console.warn('[realtime] replay request failed; snapshot alignment will restore latest state', error)
      return
    }
  }
  if (!usable(current, revision)) return
  if (!result || typeof result !== 'object') return
  const serverTimestamp = finiteNumber(result.serverTimestamp)
  if (serverTimestamp != null) touchHeartbeat(current, serverTimestamp)
  const serverLastSequence = finiteNumber(result.lastSequence)
  if (serverLastSequence != null && serverLastSequence > continuity.serverLastSequence) {
    continuity.serverLastSequence = Math.floor(serverLastSequence)
  }
  const version = finiteNumber(result.subscriptionVersion)
  if (version != null) continuity.subscriptionVersion = Math.floor(version)
  if (result.replayTruncated === true) continuity.replayTruncatedCount++
  const replayRaw = Array.isArray(result.replay) ? result.replay : []
  let applied = 0
  if (replayRaw.length && (version == null || Math.floor(version) === requestedVersion)) {
    const replayValues = replayRaw.map(normalizeIncomingValue).filter((value): value is NormalizedValue => value != null)
    deliverValues(current, replayValues, { replay: true })
    applied = replayValues.length
  }
  continuity.lastReplayCount = applied
  continuity.totalReplayCount += applied
  if (version != null && Math.floor(version) !== requestedVersion) {
    // 服务端订阅集合在断线期间被清理/回收或版本不一致：重新同步本地期望订阅，随后由快照按新集合补齐。
    clearLiveSubscriptions(current)
    await syncSubscriptions(current, revision)
  }
}

async function restore(current: SharedConnection, revision: number): Promise<void> {
  const recovered = connectedBefore
  // 重连时先进入对齐态再恢复订阅：恢复期间到达的实时增量先按测点合并，不会被误当成已对齐数据，
  // 也不会在补发前推进最后交付序号而漏掉断线期间事件。
  if (recovered && (!current.aligning || !current.align)) beginAlignment(current)
  await syncSubscriptions(current, revision)
  if (!usable(current, revision)) return
  if (current.hub.state !== signalR.HubConnectionState.Connected) throw new Error('Realtime connection closed during recovery')
  connectedBefore = true
  // 携带当前期望订阅集合调用 Resume 还负责回收服务端可能残留的停放订阅（例如同标签页重新登录、
  // 断线期间释放了测点）；即使本地尚无已确认事件（lastSequence=0）也执行一次空补发对齐。
  if (current.remote && current.replaySupported) {
    await replayMissed(current, revision)
    if (!usable(current, revision)) return
  }
  if (recovered) {
    // 重连后先对齐带时间戳的最新快照，再处理增量：快照把每个测点的时间水位抬到最新；
    // 对齐期间到达的增量按测点合并成最新有效值，缓冲的增量与旧连接迟到消息都要过 isNewerValue，
    // 早于水位或旧代次/旧序号的一律丢弃，时间不会回退。
    try {
      await alignWithSnapshot(current, revision)
    } catch (error) {
      abortAlignment(current)
      recoveryStats.lastError = error instanceof Error ? error.message : String(error)
      throw error
    }
    if (!usable(current, revision)) return
  } else {
    abortAlignment(current)
  }
  if (!usable(current, revision)) return
  setState('connected')
  if (recovered && current.remote) ensureHeartbeatLoop(current)
  if (!recovered) return
  for (const handler of [...reconnectedHandlers]) {
    if (!usable(current, revision)) break
    try {
      handler()
    } catch {
      // 消费者失败只隔离它自己，不影响其余消费者补拉快照。
    }
  }
}

function syncCurrentTags(): Promise<void> {
  const current = connection
  if (!current || current.hub.state !== signalR.HubConnectionState.Connected) return Promise.resolve()
  const revision = current.revision
  return syncSubscriptions(current, revision).catch(() => { failed(current, revision) })
}

function dispatch(event: string, payload: unknown): void {
  const handlers = eventHandlers.get(event)
  if (!handlers?.size) return
  for (const handler of [...handlers]) {
    try {
      handler(payload)
    } catch {
      // 单个消费者异常不应影响其他消费者
    }
  }
}

function build(): SharedConnection {
  const hub = new signalR.HubConnectionBuilder()
    // 重连时也取最新 Access Token：必要时经 HttpOnly Cookie 续期，避免短令牌过期把实时连接踢掉。
    // clientId 让服务端按「用户 + 浏览器标签页」恢复逻辑会话、订阅版本与断线补发缓冲。
    .withUrl(`/hubs/realtime?clientId=${encodeURIComponent(HUB_CLIENT_ID)}`, { accessTokenFactory: async () => (await freshToken()) ?? '' })
    // 自定义退避覆盖 30 秒及以上网络中断：0/1/2/3/5/5/5/10/10/10/15 秒持续重试，5 分钟后交给 onclose 的 5 秒兜底重试。
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: nextReconnectDelay })
    .build()
  const current: SharedConnection = {
    hub, revision: 0, starting: null, syncing: null,
    requested: new Set(tagRefs.keys()), pending: new Set(), subscribed: new Set(), denied: new Set(),
    aligning: false, bufferedValues: new Map(), align: null, pendingBatchCancels: new Set(), lastApplied: new Map(),
    remote: null, replaySupported: false, heartbeatTimer: null, heartbeatInFlight: false
  }

  // 服务端推送订阅并集，这里按 tagId 分发；退役连接的迟到推送与时间回退的值都必须丢弃。
  hub.on('values', (incoming: unknown) => {
    if (!usable(current, current.revision)) return
    if (!Array.isArray(incoming)) return
    const normalized: NormalizedValue[] = []
    for (const item of incoming) {
      const value = normalizeIncomingValue(item)
      if (value) normalized.push(value)
    }
    if (!normalized.length) return
    if (current.aligning) {
      // 对齐缓存按测点合并，每个测点仅保留最新有效值；报警/操作等事件不走这里。
      bufferAlignmentValues(current, normalized)
      return
    }
    // 重连握手尚未完成时到达的只能是旧传输的迟到消息，不能让它覆盖已对齐的快照或当前值。
    if (state.value === 'reconnecting') return
    deliverValues(current, normalized)
  })

  // 会话能力/订阅版本通知：服务端在连接建立、订阅变化、无权限清理或空闲回收时下发。
  hub.on('session', (payload: unknown) => {
    handleSessionEvent(current, payload, current.revision)
  })

  // 服务端周期心跳：独立于测点变化，客户端据此判断连接与数据是否仍新鲜。
  hub.on('heartbeat', (payload: unknown) => {
    handleHeartbeatEvent(current, payload)
  })

  // 报警、画面发布等事件需要完整顺序：不进入对齐缓存，仍按到达顺序直接分发。
  hub.on('alarm', (payload: unknown) => {
    if (usable(current, current.revision)) dispatch('alarm', payload)
  })

  // 画面发布通知与报警一样是服务端主动推送；事件处理器由运行端按 screenId 过滤。
  hub.on('screenPublished', (payload: unknown) => {
    if (usable(current, current.revision)) dispatch('screenPublished', payload)
  })

  hub.onreconnecting(() => {
    if (!usable(current, current.revision)) return
    if (continuity.lastHeartbeatAt != null) continuity.heartbeatStatus = 'lost'
    stopHeartbeatLoop(current)
    clearLiveSubscriptions(current)
    current.revision++
    current.syncing = null
    abortAlignment(current)
    setState('reconnecting')
  })
  hub.onreconnected(() => {
    if (!usable(current, current.revision)) return
    stopHeartbeatLoop(current)
    clearLiveSubscriptions(current)
    const revision = ++current.revision
    current.syncing = null
    beginAlignment(current)
    void restore(current, revision).catch(() => { failed(current, revision) })
  })
  hub.onclose(() => {
    if (connection !== current) return
    if (continuity.lastHeartbeatAt != null) continuity.heartbeatStatus = 'lost'
    stopHeartbeatLoop(current)
    const affected = new Set([...current.requested, ...current.subscribed, ...current.denied, ...current.pending])
    const before = snapshotTagStates(affected)
    connection = null
    current.revision++
    current.requested.clear()
    current.pending.clear()
    current.subscribed.clear()
    current.denied.clear()
    cancelPendingBatches(current)
    abortAlignment(current)
    if (progress.phase === 'subscribing' || progress.phase === 'unsubscribing') {
      progress.phase = 'idle'
      touchProgress()
    }
    notifyTagStates(before)
    setState('disconnected')
    const closedLifecycle = lifecycle
    for (const handler of [...closedHandlers]) {
      if (lifecycle !== closedLifecycle) break
      try {
        handler()
      } catch {
        // 某个消费者失败不会中断其余消费者的清理。
      }
    }
    scheduleRetry()
  })

  return current
}

// 连接断开/重连时实际订阅与拒绝结论都失效：恢复后按最新权限重新申请全部 requested 测点。
function clearLiveSubscriptions(current: SharedConnection): void {
  const affected = new Set([...current.subscribed, ...current.denied, ...current.pending])
  const before = snapshotTagStates(affected)
  current.subscribed.clear()
  current.denied.clear()
  current.pending.clear()
  cancelPendingBatches(current)
  if (progress.phase === 'subscribing' || progress.phase === 'unsubscribing') {
    progress.phase = 'idle'
    touchProgress()
  }
  notifyTagStates(before)
}

function stopHeartbeatLoop(current: SharedConnection): void {
  if (current.heartbeatTimer == null) return
  clearInterval(current.heartbeatTimer)
  current.heartbeatTimer = null
}

function ensureHeartbeatLoop(current: SharedConnection): void {
  stopHeartbeatLoop(current)
  const remote = current.remote
  if (!remote) return
  if (remote.heartbeatIntervalMs <= 0) {
    continuity.heartbeatStatus = 'disabled'
    return
  }
  const tickMs = Math.max(100, Math.min(remote.heartbeatIntervalMs, 60_000))
  current.heartbeatTimer = setInterval(() => { void heartbeatTick(current) }, tickMs)
}

function touchHeartbeat(current: SharedConnection, serverTimestamp?: number, rttMs?: number): void {
  const receivedAt = Date.now()
  continuity.lastHeartbeatAt = receivedAt
  continuity.missedHeartbeats = 0
  const rtt = typeof rttMs === 'number' && Number.isFinite(rttMs) ? Math.max(0, rttMs) : null
  if (typeof serverTimestamp === 'number' && Number.isFinite(serverTimestamp)) {
    continuity.lastServerTimestamp = Math.floor(serverTimestamp)
    continuity.serverClockOffsetMs = Math.round(serverTimestamp + (rtt ?? 0) / 2 - receivedAt)
  }
  if (rtt != null) continuity.lastHeartbeatRttMs = rtt
  continuity.heartbeatStatus = current.remote && current.remote.heartbeatIntervalMs <= 0 ? 'disabled' : 'healthy'
}

function isMissingMethodError(error: unknown): boolean {
  const message = error instanceof Error ? error.message : String(error ?? '')
  return /does not exist|unknown method|no such method|method not found/i.test(message)
}

function forceReconnect(current: SharedConnection, reason: string): void {
  if (!isCurrent(current, current.revision)) return
  console.warn(`[realtime] reconnecting: ${reason}`)
  recoveryStats.lastError = reason
  failed(current, current.revision)
}

/** 服务端心跳上报的订阅版本比本地新：说明期间发生了服务端清理/回收，按当前消费者重新申请订阅。 */
function observeHeartbeatVersion(current: SharedConnection, version: number): void {
  const next = Math.floor(version)
  const previous = continuity.subscriptionVersion
  if (next === previous) return
  continuity.subscriptionVersion = next
  if (next > previous && state.value === 'connected' && !current.syncing) {
    clearLiveSubscriptions(current)
    void syncCurrentTags()
  }
}

function handleHeartbeatEvent(current: SharedConnection, payload: unknown): void {
  if (!usable(current, current.revision)) return
  if (!payload || typeof payload !== 'object') return
  const data = payload as Record<string, unknown>
  const serverTimestamp = finiteNumber(data.serverTimestamp)
  touchHeartbeat(current, serverTimestamp ?? undefined)
  const serverLastSequence = finiteNumber(data.lastSequence)
  if (serverLastSequence != null && serverLastSequence > continuity.serverLastSequence) {
    continuity.serverLastSequence = Math.floor(serverLastSequence)
  }
  const version = finiteNumber(data.subscriptionVersion)
  if (version != null) observeHeartbeatVersion(current, version)
}

function handleSessionEvent(current: SharedConnection, payload: unknown, revision: number): void {
  if (!usable(current, revision)) return
  if (!payload || typeof payload !== 'object') return
  const data = payload as Record<string, unknown>
  const interval = Math.max(0, Math.floor(finiteNumber(data.heartbeatIntervalMs) ?? 0))
  const timeout = Math.max(0, Math.floor(finiteNumber(data.heartbeatTimeoutMs) ?? (interval > 0 ? Math.max(interval * 3, 15_000) : 0)))
  current.remote = {
    heartbeatIntervalMs: interval,
    heartbeatTimeoutMs: timeout,
    subscriptionIdleTimeoutMs: Math.max(0, Math.floor(finiteNumber(data.subscriptionIdleTimeoutMs) ?? 0)),
    maxSubscriptions: Math.max(0, Math.floor(finiteNumber(data.maxSubscriptions) ?? 0)),
    maxClientRequestsPerSecond: Math.max(0, Math.floor(finiteNumber(data.maxClientRequestsPerSecond) ?? 0))
  }
  current.replaySupported = true
  const serverTimestamp = finiteNumber(data.serverTimestamp)
  touchHeartbeat(current, serverTimestamp ?? undefined)
  const serverLastSequence = finiteNumber(data.lastSequence)
  if (serverLastSequence != null && serverLastSequence > continuity.serverLastSequence) {
    continuity.serverLastSequence = Math.floor(serverLastSequence)
  }
  const reason = typeof data.reason === 'string' ? data.reason : ''
  const version = finiteNumber(data.subscriptionVersion)
  if (version != null) {
    const next = Math.floor(version)
    const previous = continuity.subscriptionVersion
    continuity.subscriptionVersion = next
    if (reason === 'idle_reclaim' || reason === 'unauthorized_cleanup') {
      // 服务端已清空/清退订阅：本地已确认结果作废，按当前消费者重新申请（幂等，不会重复交付事件）。
      clearLiveSubscriptions(current)
      if (usable(current, revision)) void syncCurrentTags()
    } else if (next > previous && reason !== 'subscribe' && reason !== 'unsubscribe' &&
               state.value === 'connected' && !current.syncing) {
      clearLiveSubscriptions(current)
      if (usable(current, revision)) void syncCurrentTags()
    }
  } else if (reason === 'idle_reclaim' || reason === 'unauthorized_cleanup') {
    clearLiveSubscriptions(current)
    if (usable(current, revision)) void syncCurrentTags()
  }
  ensureHeartbeatLoop(current)
}

async function heartbeatTick(current: SharedConnection): Promise<void> {
  if (!isCurrent(current, current.revision) || current.heartbeatInFlight) return
  if (current.hub.state !== signalR.HubConnectionState.Connected) return
  const remote = current.remote
  if (!remote || remote.heartbeatIntervalMs <= 0) return
  const now = Date.now()
  if (continuity.lastHeartbeatAt != null && remote.heartbeatTimeoutMs > 0 &&
      now - continuity.lastHeartbeatAt > remote.heartbeatTimeoutMs) {
    continuity.heartbeatStatus = 'lost'
    continuity.missedHeartbeats++
    forceReconnect(current, 'heartbeat_lost')
    return
  }
  current.heartbeatInFlight = true
  try {
    if (current.replaySupported) {
      continuity.heartbeatsSent++
      const startedAt = Date.now()
      try {
        const info = await invokeTimed<Record<string, unknown> | undefined>(
          current, 'Heartbeat', [], Math.max(1000, remote.heartbeatTimeoutMs || remote.heartbeatIntervalMs * 2))
        if (!usable(current, current.revision)) return
        if (info && typeof info === 'object') {
          const serverTimestamp = finiteNumber(info.serverTimestamp)
          touchHeartbeat(current, serverTimestamp ?? undefined, Math.max(0, Date.now() - startedAt))
          const version = finiteNumber(info.subscriptionVersion)
          if (version != null) observeHeartbeatVersion(current, version)
          const serverLastSequence = finiteNumber(info.lastSequence)
          if (serverLastSequence != null && serverLastSequence > continuity.serverLastSequence) {
            continuity.serverLastSequence = Math.floor(serverLastSequence)
          }
        } else {
          touchHeartbeat(current)
        }
      } catch (error) {
        continuity.heartbeatsFailed++
        if (isMissingMethodError(error)) {
          current.replaySupported = false
          stopHeartbeatLoop(current)
          return
        }
      }
      const ackTarget = continuity.lastSequence
      if (ackTarget > continuity.acknowledgedSequence && current.replaySupported) {
        try {
          const acked = await invokeTimed<number | undefined>(current, 'Ack', [ackTarget], 5000)
          if (usable(current, current.revision)) {
            const effective = finiteNumber(acked)
            continuity.acknowledgedSequence = Math.max(
              continuity.acknowledgedSequence, effective != null ? Math.floor(effective) : ackTarget)
          }
        } catch {
          // 确认失败不致命：最后确认序号保持在上次成功值，下个心跳周期重试。
        }
      }
    }
    if (!usable(current, current.revision)) return
    const remoteAfter = current.remote
    if (!remoteAfter || remoteAfter.heartbeatIntervalMs <= 0 || continuity.lastHeartbeatAt == null) return
    const elapsed = Math.max(0, Date.now() - continuity.lastHeartbeatAt)
    if (remoteAfter.heartbeatTimeoutMs > 0 && elapsed > remoteAfter.heartbeatTimeoutMs) {
      continuity.heartbeatStatus = 'lost'
      continuity.missedHeartbeats++
      forceReconnect(current, 'heartbeat_lost')
    } else if (elapsed > remoteAfter.heartbeatIntervalMs * 1.5) {
      continuity.heartbeatStatus = 'delayed'
    } else {
      continuity.heartbeatStatus = 'healthy'
    }
  } finally {
    current.heartbeatInFlight = false
  }
}

function scheduleRetry(): void {
  // SignalR 自动重连耗尽后仍需重试，但登出、显式断开、无消费者时不能复活连接。
  if (!readStoredToken()) { resetHub(); return }
  if (retry !== undefined || connection || !canConnect()) return
  retry = setTimeout(() => {
    retry = undefined
    void ensureConnection()
  }, 5000)
}

async function ensureConnection(): Promise<void> {
  if (!readStoredToken()) { resetHub(); return }
  if (!canConnect()) return
  if (connection?.starting) return connection.starting
  if (connection && connection.hub.state !== signalR.HubConnectionState.Disconnected) return
  if (connection) retire(connection)
  clearRetry()
  setState('connecting')
  let current: SharedConnection
  try {
    current = build()
  } catch {
    setState('disconnected')
    scheduleRetry()
    return
  }
  connection = current
  const revision = current.revision
  const starting = Promise.resolve().then(async () => {
    if (!usable(current, revision)) return
    await current.hub.start()
    if (connection !== current) {
      stopHub(current.hub)
      return
    }
    if (!isCurrent(current, revision)) return
    await restore(current, revision)
  }).catch(() => {
    failed(current, revision)
  }).finally(() => {
    // Promise 只清理自己所属连接，不能清掉登出后新连接的启动任务。
    if (current.starting === starting) current.starting = null
  })
  current.starting = starting
  return starting
}

function activateConsumer(): Promise<void> {
  // 只有新的注册能解除 resetHub 的显式停止，旧异步任务和定时器不能解除。
  if (readStoredToken()) enabled = true
  return ensureConnection()
}

function stopIfIdle(): void {
  if (!hasConsumers()) resetHub()
}

/**
 * 注册实时事件处理器（如 alarm），返回取消注册的函数。
 * 首次注册即触发连接建立，消费者无需关心连接生命周期。
 */
export function onHubEvent<T>(event: string, handler: (payload: T) => void): () => void {
  let handlers = eventHandlers.get(event)
  if (!handlers) {
    handlers = new Set()
    eventHandlers.set(event, handlers)
  }
  const wrapped = (payload: unknown): void => handler(payload as T)
  handlers.add(wrapped)
  void activateConsumer()
  return () => {
    handlers?.delete(wrapped)
    if (handlers && !handlers.size && eventHandlers.get(event) === handlers) eventHandlers.delete(event)
    stopIfIdle()
  }
}

/** 首次启动不通知；自动重连或终止断线重启成功并恢复订阅后，通知消费者补拉快照。 */
export function onHubReconnected(handler: () => void): () => void {
  const wrapped = (): void => handler()
  reconnectedHandlers.add(wrapped)
  void activateConsumer()
  return () => {
    reconnectedHandlers.delete(wrapped)
    stopIfIdle()
  }
}

/** 连接关闭回调：用于恢复性检查（例如授权被撤销后重新确认登录态）。 */
export function onHubClosed(handler: () => void): () => void {
  const wrapped = (): void => handler()
  closedHandlers.add(wrapped)
  void activateConsumer()
  return () => {
    closedHandlers.delete(wrapped)
    stopIfIdle()
  }
}

/**
 * 订阅测点实时值。同一 tagId 可被多个消费者订阅，引用计数归零才取消，
 * 因此互不影响。返回的 dispose 必须由调用方在卸载/换订阅时执行。
 */
export async function subscribeTags(
  ids: readonly number[],
  listener: (value: TagValue) => void
): Promise<TagSubscription> {
  const unique = [...new Set(ids)]
  const wrapped = (value: TagValue): void => listener(value)
  const registeredLifecycle = lifecycle
  const beforeRequested = snapshotTagStates(unique)
  for (const id of unique) {
    const count = tagRefs.get(id) ?? 0
    tagRefs.set(id, count + 1)
    connection?.requested.add(id)
    let listeners = tagListeners.get(id)
    if (!listeners) {
      listeners = new Set()
      tagListeners.set(id, listeners)
    }
    listeners.add(wrapped)
  }
  notifyTagStates(beforeRequested)
  await activateConsumer()
  if (registeredLifecycle === lifecycle) await syncCurrentTags()
  let disposed = false
  return {
    dispose: () => {
      if (disposed) return
      disposed = true
      releaseTags(unique, wrapped)
    }
  }
}

function releaseTags(ids: readonly number[], listener: (value: TagValue) => void): void {
  const beforeReleased = snapshotTagStates(ids)
  for (const id of ids) {
    tagListeners.get(id)?.delete(listener)
    const count = (tagRefs.get(id) ?? 0) - 1
    if (count > 0) {
      tagRefs.set(id, count)
      continue
    }
    tagRefs.delete(id)
    connection?.requested.delete(id)
    connection?.denied.delete(id)
    // 已无消费者的测点不再保留对齐缓存与水位，长期订阅变化不会让 lastApplied 无限增长。
    connection?.bufferedValues.delete(id)
    connection?.lastApplied.delete(id)
    continuity.valueMeta.delete(id)
    continuity.lastEventSequenceByTag.delete(id)
    if (!tagListeners.get(id)?.size) tagListeners.delete(id)
  }
  notifyTagStates(beforeReleased)
  stopIfIdle()
  void syncCurrentTags()
}

function resetRecoveryStats(): void {
  recoveryStats.lastRecoveryDurationMs = null
  recoveryStats.lastRecoveryMergedCount = 0
  recoveryStats.lastRecoveryAcceptedUpdates = 0
  recoveryStats.lastRecoveryBufferedTags = 0
  recoveryStats.lastRecoverySnapshotRequests = 0
  recoveryStats.lastRecoveryResyncCount = 0
  recoveryStats.snapshotTimeoutCount = 0
  recoveryStats.bufferLimitResyncCount = 0
  recoveryStats.lastError = null
}

function resetContinuity(): void {
  continuity.lastSequence = 0
  continuity.acknowledgedSequence = 0
  continuity.subscriptionVersion = 0
  continuity.serverLastSequence = 0
  continuity.lastReplayCount = 0
  continuity.totalReplayCount = 0
  continuity.replayTruncatedCount = 0
  continuity.replayFailureCount = 0
  continuity.sequenceGapCount = 0
  continuity.duplicateEventsDropped = 0
  continuity.staleEventsDropped = 0
  continuity.heartbeatStatus = 'idle'
  continuity.lastHeartbeatAt = null
  continuity.lastServerTimestamp = null
  continuity.lastHeartbeatRttMs = null
  continuity.missedHeartbeats = 0
  continuity.heartbeatsSent = 0
  continuity.heartbeatsFailed = 0
  continuity.serverClockOffsetMs = 0
  continuity.lastEventSequenceByTag.clear()
  continuity.valueMeta.clear()
}

/** 登出或布局卸载时断开共享连接；订阅注册表由各消费者自行 dispose。 */
/**
 * 桌面端网络恢复/页面恢复后调用：清除退避等待并立即尝试建立实时连接，连接成功后按现有恢复流程重新订阅测点。
 * 正在启动或 SignalR 正在自动重连时保持原流程；只影响实时连接，不涉及任何控制提交。
 */
export function nudgeRealtimeReconnect(): void {
  if (!canConnect()) return
  if (connection?.starting) return
  if (connection && connection.hub.state !== signalR.HubConnectionState.Disconnected) return
  clearRetry()
  void ensureConnection()
}

// 浏览器网络恢复事件：跳过退避等待立即重建实时连接（桌面端也会注入 online 事件调用同一入口）。
if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
  window.addEventListener('online', () => nudgeRealtimeReconnect())
}

export function resetHub(): void {
  enabled = false
  connectedBefore = false
  lifecycle++
  clearRetry()
  if (connection) retire(connection)
  resetRecoveryStats()
  resetContinuity()
  resetProgress()
  setState('disconnected')
}
