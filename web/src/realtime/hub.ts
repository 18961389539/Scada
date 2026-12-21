// 全局唯一的实时长连接。
// 背景：此前 AppLayout、报警页、实时页、画面运行各自 new HubConnection，
// 导致同一用户维持多条连接、alarm 事件（服务端 Clients.All）被重复消费而重复发声，
// 且页面进出必断连重连。这里收敛为单例：消费者只注册处理器，不管理连接。
// 测点订阅按 tagId 引用计数，归零后才向服务端取消，避免多个消费者互相取消订阅。
import * as signalR from '@microsoft/signalr'
import { ref, type Ref } from 'vue'
import { readStoredToken } from '../api/http'
import type { TagValue } from '../types'

export type HubState = 'disconnected' | 'connecting' | 'connected' | 'reconnecting'

export interface TagSubscription {
  dispose: () => void
}

interface SharedConnection {
  hub: signalR.HubConnection
  revision: number
  starting: Promise<void> | null
  syncing: Promise<void> | null
  subscribed: Set<number>
  // 重连对齐阶段：订阅已恢复但快照未到，期间到达的增量先缓存，快照对齐后再按时间顺序放行。
  aligning: boolean
  bufferedValues: TagValue[]
  // 每个测点最近一次真正交给消费者的值（跨重连保留），用于拒绝旧连接迟到或重复的消息。
  lastApplied: Map<number, TagValue>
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
  /** 当前登记了消费者的唯一测点数（引用计数 > 0） */
  tagSubscriptionCount: number
  /** 所有消费者持有的订阅引用总数（同一测点可被多个消费者订阅） */
  tagRefTotal: number
  tagListenerCount: number
  /** 服务端已确认的订阅数（对齐/重连中可能暂时少于 tagSubscriptionCount） */
  serverSubscribedCount: number
  eventHandlerCount: number
  reconnectedHandlerCount: number
  closedHandlerCount: number
  bufferedValues: number
}

export function hubDiagnostics(): HubDiagnostics {
  let tagRefTotal = 0
  for (const count of tagRefs.values()) tagRefTotal += count
  let tagListenerCount = 0
  for (const listeners of tagListeners.values()) tagListenerCount += listeners.size
  return {
    state: state.value,
    hasConnection: !!connection,
    tagSubscriptionCount: tagRefs.size,
    tagRefTotal,
    tagListenerCount,
    serverSubscribedCount: connection?.subscribed.size ?? 0,
    eventHandlerCount: [...eventHandlers.values()].reduce((sum, handlers) => sum + handlers.size, 0),
    reconnectedHandlerCount: reconnectedHandlers.size,
    closedHandlerCount: closedHandlers.size,
    bufferedValues: connection?.bufferedValues.length ?? 0
  }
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
  connection = null
  current.revision++
  // 旧连接的订阅表直接作废：切换账号后旧订阅不能延续到新连接。
  current.subscribed.clear()
  current.bufferedValues = []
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

/** 同一连接串行同步订阅差集，启动和并发消费者不会重复 Subscribe。 */
function syncSubscriptions(current: SharedConnection, revision: number): Promise<void> {
  if (!usable(current, revision) || current.hub.state !== signalR.HubConnectionState.Connected) return Promise.resolve()
  if (current.syncing) return current.syncing.then(() => syncSubscriptions(current, revision))
  const ids = new Set(tagRefs.keys())
  const removed = [...current.subscribed].filter(id => !ids.has(id))
  const added = [...ids].filter(id => !current.subscribed.has(id))
  if (!removed.length && !added.length) return Promise.resolve()
  const method = removed.length ? 'Unsubscribe' : 'Subscribe'
  const changed = removed.length ? removed : added
  const syncing = Promise.resolve().then(async () => {
    if (!usable(current, revision)) return
    await current.hub.invoke(method, changed)
    if (!usable(current, revision)) return
    for (const id of changed) {
      if (method === 'Subscribe') current.subscribed.add(id)
      else current.subscribed.delete(id)
    }
  }).finally(() => {
    if (current.syncing === syncing) current.syncing = null
  })
  current.syncing = syncing
  // 包括 await/清理期间发生的登记和释放，通知恢复前必须收敛到最新并集。
  return syncing.then(() => syncSubscriptions(current, revision))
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

function deliverValues(current: SharedConnection, incoming: TagValue[]): void {
  for (const value of incoming) {
    if (typeof value?.tagId !== 'number') continue
    const previous = current.lastApplied.get(value.tagId)
    if (!isNewerValue(previous, value)) continue
    current.lastApplied.set(value.tagId, value)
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

async function restore(current: SharedConnection, revision: number): Promise<void> {
  await syncSubscriptions(current, revision)
  if (!usable(current, revision)) return
  if (current.hub.state !== signalR.HubConnectionState.Connected) throw new Error('Realtime connection closed during recovery')
  const recovered = connectedBefore
  connectedBefore = true
  if (recovered) {
    // 重连后先对齐带时间戳的最新快照，再处理增量：快照把每个测点的时间水位抬到最新，
    // 缓冲的增量与旧连接迟到消息都要过 isNewerValue，早于水位的一律丢弃，时间不会回退。
    let snapshot: TagValue[] | null = null
    try {
      if (current.subscribed.size > 0) {
        const result = await current.hub.invoke<TagValue[]>('Snapshot', [...current.subscribed])
        if (!usable(current, revision)) return
        snapshot = Array.isArray(result) ? result : []
      }
    } catch (error) {
      current.aligning = false
      current.bufferedValues = []
      throw error
    }
    if (!usable(current, revision)) return
    current.aligning = false
    if (snapshot) deliverValues(current, snapshot)
    const buffered = current.bufferedValues
    current.bufferedValues = []
    deliverValues(current, buffered)
  } else {
    current.aligning = false
    current.bufferedValues = []
  }
  if (!usable(current, revision)) return
  setState('connected')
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
    .withUrl('/hubs/realtime', { accessTokenFactory: () => readStoredToken() ?? '' })
    .withAutomaticReconnect()
    .build()
  const current: SharedConnection = {
    hub, revision: 0, starting: null, syncing: null, subscribed: new Set(),
    aligning: false, bufferedValues: [], lastApplied: new Map()
  }

  // 服务端推送订阅并集，这里按 tagId 分发；退役连接的迟到推送与时间回退的值都必须丢弃。
  hub.on('values', (incoming: TagValue[]) => {
    if (!usable(current, current.revision)) return
    if (current.aligning) {
      current.bufferedValues.push(...incoming)
      return
    }
    // 重连握手尚未完成时到达的只能是旧传输的迟到消息，不能让它覆盖已对齐的快照或当前值。
    if (state.value === 'reconnecting') return
    deliverValues(current, incoming)
  })

  hub.on('alarm', (payload: unknown) => {
    if (usable(current, current.revision)) dispatch('alarm', payload)
  })

  // 画面发布通知与报警一样是服务端主动推送；事件处理器由运行端按 screenId 过滤。
  hub.on('screenPublished', (payload: unknown) => {
    if (usable(current, current.revision)) dispatch('screenPublished', payload)
  })

  hub.onreconnecting(() => {
    if (!usable(current, current.revision)) return
    current.revision++
    current.subscribed.clear()
    current.syncing = null
    current.aligning = false
    current.bufferedValues = []
    setState('reconnecting')
  })
  hub.onreconnected(() => {
    if (!usable(current, current.revision)) return
    const revision = ++current.revision
    current.subscribed.clear()
    current.syncing = null
    current.aligning = true
    current.bufferedValues = []
    void restore(current, revision).catch(() => { failed(current, revision) })
  })
  hub.onclose(() => {
    if (connection !== current) return
    connection = null
    current.revision++
    current.aligning = false
    current.bufferedValues = []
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
  for (const id of unique) {
    const count = tagRefs.get(id) ?? 0
    tagRefs.set(id, count + 1)
    let listeners = tagListeners.get(id)
    if (!listeners) {
      listeners = new Set()
      tagListeners.set(id, listeners)
    }
    listeners.add(wrapped)
  }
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
  for (const id of ids) {
    tagListeners.get(id)?.delete(listener)
    const count = (tagRefs.get(id) ?? 0) - 1
    if (count > 0) {
      tagRefs.set(id, count)
      continue
    }
    tagRefs.delete(id)
    if (!tagListeners.get(id)?.size) tagListeners.delete(id)
  }
  stopIfIdle()
  void syncCurrentTags()
}

/** 登出或布局卸载时断开共享连接；订阅注册表由各消费者自行 dispose。 */
export function resetHub(): void {
  enabled = false
  connectedBefore = false
  lifecycle++
  clearRetry()
  if (connection) retire(connection)
  setState('disconnected')
}
