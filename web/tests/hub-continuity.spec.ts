import { test, expect, type Page } from '@playwright/test'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import ts from 'typescript'
import type { TagSubscription } from '../src/realtime/hub'

/**
 * P1-8 SignalR 断线恢复与数据连续性（前端真实 hub.ts + 模拟 SignalR 服务端，虚拟时钟）：
 * - 断线重连按最后确认序号补发、订阅版本不变、重复事件去重、Ack 最后确认序号；
 * - 30 秒网络中断后自动重连策略持续有效并恢复补发；
 * - 心跳状态（healthy/delayed/lost）与数据过期识别（连接正常但采样时间戳过旧仍判 stale）；
 * - 服务端空闲回收/无权限清理事件触发客户端重新同步、无权测点失活。
 */

interface ContinuityServer {
  everConnected: boolean
  subscriptionVersion: number
  lastSequence: number
  lastAcked: number
  subscribed: Set<number>
  events: Record<string, unknown>[]
  latest: Map<number, Record<string, unknown>>
  denyTags: Set<number>
  silentHeartbeat: boolean
  holdDelivery: boolean
  heartbeatIntervalMs: number
  heartbeatTimeoutMs: number
  resumeCalls: { lastAcked: number; knownVersion: number; desired: number[] | null }[]
  ackCalls: number[]
  heartbeatCalls: number[]
  subscribeCalls: number[][]
  sessionEvents: Record<string, unknown>[]
}

interface ContinuityConnection {
  url: string
  state: string
  calls: { method: string; args: unknown[] }[]
  emit: (event: string, payload: unknown) => void
  close: () => void
  reconnecting: () => void
  reconnected: () => void
}

interface ContinuityHarness {
  api: typeof import('../src/realtime/hub')
  mock: {
    connections: ContinuityConnection[]
    urls: string[]
    policy: { nextRetryDelayInMilliseconds: (context: { previousRetryCount: number; elapsedMilliseconds?: number }) => number | null } | null
    server: ContinuityServer
  }
  publish: (tagId: number, value: number, extra?: Record<string, unknown>) => Record<string, unknown>
  reconnectActive: () => void
  restoreReconnected: () => void
  closeActive: () => void
  sendSession: (reason: string) => void
  subscriptions: Record<string, TagSubscription>
  seen: Record<string, { tagId: number; value: number; ts: number; eventSequence?: number; quality?: string }[]>
  subscribe: (name: string, ids: number[]) => Promise<void>
}

declare global {
  interface Window {
    hubContinuity: ContinuityHarness
  }
}

const hubJavaScript = ts.transpileModule(readFileSync(fileURLToPath(new URL('../src/realtime/hub.ts', import.meta.url)), 'utf8'), {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ESNext }
}).outputText

// 只替换外部依赖：页面加载真实 hub.ts 产物与模拟 SignalR 服务端。
const signalRStub = `
export const HubConnectionState = { Disconnected: 'Disconnected', Connecting: 'Connecting', Connected: 'Connected', Reconnecting: 'Reconnecting' }
const now = () => Date.now()
export const mock = {
  connections: [], urls: [], policy: null,
  server: {
    everConnected: false, subscriptionVersion: 0, lastSequence: 0, lastAcked: 0,
    subscribed: new Set(), events: [], latest: new Map(), denyTags: new Set(),
    silentHeartbeat: false, holdDelivery: false,
    heartbeatIntervalMs: 1000, heartbeatTimeoutMs: 3000,
    resumeCalls: [], ackCalls: [], heartbeatCalls: [], subscribeCalls: [], sessionEvents: [],
    active: null
  }
}
function sessionPayload(reason) {
  const s = mock.server
  return {
    clientId: 'test-client',
    subscriptionVersion: s.subscriptionVersion,
    lastSequence: s.lastSequence,
    lastAcknowledgedSequence: s.lastAcked,
    activeSubscriptions: s.subscribed.size,
    serverTimestamp: now(),
    heartbeatIntervalMs: s.heartbeatIntervalMs,
    heartbeatTimeoutMs: s.heartbeatTimeoutMs,
    subscriptionIdleTimeoutMs: 60000,
    maxSubscriptions: 5000,
    maxClientRequestsPerSecond: 20,
    reason
  }
}
function emitSession(hub, reason) {
  const payload = sessionPayload(reason || (mock.server.everConnected ? 'resumed' : 'connected'))
  mock.server.everConnected = true
  mock.server.sessionEvents.push(payload)
  hub?.emit('session', payload)
}
export function publish(tagId, value, extra = {}) {
  const s = mock.server
  s.lastSequence += 1
  const timestamp = extra.timestamp ?? now()
  const evt = {
    sequence: s.lastSequence, tagId, value,
    quality: extra.quality ?? 'Good',
    timestamp, ts: timestamp,
    serverTimestamp: extra.serverTimestamp ?? now(),
    subscriptionVersion: s.subscriptionVersion,
    sampleSequence: extra.sampleSequence ?? null,
    source: extra.source ?? null,
    sourceGeneration: extra.sourceGeneration ?? null
  }
  s.events.push(evt)
  s.latest.set(tagId, evt)
  const hub = s.active
  if (!s.holdDelivery && hub && hub.state === 'Connected' && s.subscribed.has(tagId)) {
    hub.emit('values', [{ ...evt }])
  }
  return { ...evt }
}
export function reconnectActive() {
  const hub = mock.server.active
  if (!hub) return
  hub.state = 'Reconnecting'
  hub.reconnectingHandler?.()
}
export function restoreReconnected() {
  const hub = mock.server.active
  if (!hub) return
  hub.state = 'Connected'
  emitSession(hub, 'resumed')
  hub.reconnectedHandler?.()
}
export function closeActive() {
  const hub = mock.server.active
  if (!hub) return
  hub.state = 'Disconnected'
  mock.server.active = null
  hub.closed?.()
}
export function sendSession(reason) {
  emitSession(mock.server.active, reason)
}
class Hub {
  constructor(url) {
    this.url = url; this.state = 'Disconnected'; this.events = {}; this.calls = []; this.subscribed = new Set()
  }
  on(event, handler) { this.events[event] = handler }
  onclose(handler) { this.closed = handler }
  onreconnecting(handler) { this.reconnectingHandler = handler }
  onreconnected(handler) { this.reconnectedHandler = handler }
  emit(event, payload) { this.events[event]?.(payload) }
  start() {
    this.startCalls = (this.startCalls || 0) + 1
    this.state = 'Connected'
    mock.server.active = this
    emitSession(this)
    return Promise.resolve()
  }
  stop() {
    this.state = 'Disconnected'
    if (mock.server.active === this) mock.server.active = null
    this.closed?.()
    return Promise.resolve()
  }
  close() {
    this.state = 'Disconnected'
    if (mock.server.active === this) mock.server.active = null
    this.closed?.()
  }
  reconnecting() {
    this.state = 'Reconnecting'
    this.reconnectingHandler?.()
  }
  reconnected() {
    this.state = 'Connected'
    emitSession(this, 'resumed')
    this.reconnectedHandler?.()
  }
  invoke(method, ...args) {
    const s = mock.server
    this.calls.push({ method, args })
    if (method === 'Subscribe') {
      const ids = args[0] || []
      s.subscribeCalls.push([...ids])
      const allowed = []
      let added = 0
      for (const id of ids) {
        if (s.denyTags.has(id)) continue
        allowed.push(id)
        if (!s.subscribed.has(id)) { s.subscribed.add(id); added++ }
        this.subscribed.add(id)
      }
      if (added > 0) {
        s.subscriptionVersion += 1
        emitSession(this, 'subscribe')
      }
      return Promise.resolve(allowed)
    }
    if (method === 'Unsubscribe') {
      const ids = args[0] || []
      let removed = 0
      for (const id of ids) {
        if (s.subscribed.delete(id)) removed++
        this.subscribed.delete(id)
      }
      if (removed > 0) {
        s.subscriptionVersion += 1
        emitSession(this, 'unsubscribe')
      }
      return Promise.resolve()
    }
    if (method === 'Snapshot') {
      const ids = args[0] || []
      const result = []
      for (const id of ids) {
        if (!s.subscribed.has(id)) continue
        const evt = s.latest.get(id)
        if (!evt) continue
        result.push({
          tagId: id, value: evt.value, quality: evt.quality,
          ts: evt.timestamp, timestamp: evt.timestamp,
          source: evt.source ?? null, sourceGeneration: evt.sourceGeneration ?? null
        })
      }
      return Promise.resolve(result)
    }
    if (method === 'Resume') {
      const [lastAcked, knownVersion, desired] = args
      s.resumeCalls.push({ lastAcked, knownVersion, desired: desired ? [...desired] : null })
      const matches = knownVersion === s.subscriptionVersion
      const replay = []
      if (matches && lastAcked > 0) {
        for (const evt of s.events) {
          if (evt.sequence <= lastAcked) continue
          if (!s.subscribed.has(evt.tagId)) continue
          if (desired && !desired.includes(evt.tagId)) continue
          if (evt.subscriptionVersion !== s.subscriptionVersion) continue
          if (s.denyTags.has(evt.tagId)) continue
          replay.push({ ...evt })
        }
      }
      const oldest = s.events.length ? s.events[0].sequence : s.lastSequence + 1
      const truncated = !matches || (lastAcked > 0 && oldest > lastAcked + 1)
      return Promise.resolve({
        subscriptionVersion: s.subscriptionVersion,
        lastAcknowledgedSequence: lastAcked,
        lastSequence: s.lastSequence,
        serverTimestamp: now(),
        replayAvailable: matches,
        replayTruncated: truncated,
        oldestAvailableSequence: oldest,
        replay: matches ? replay : [],
        heartbeatIntervalMs: s.heartbeatIntervalMs,
        heartbeatTimeoutMs: s.heartbeatTimeoutMs,
        subscriptionIdleTimeoutMs: 60000,
        maxSubscriptions: 5000,
        maxClientRequestsPerSecond: 20
      })
    }
    if (method === 'Ack') {
      const seq = args[0]
      s.ackCalls.push(seq)
      if (typeof seq === 'number' && seq > s.lastAcked) s.lastAcked = seq
      return Promise.resolve(s.lastAcked)
    }
    if (method === 'Heartbeat') {
      s.heartbeatCalls.push(now())
      if (s.silentHeartbeat) return new Promise(() => {})
      return Promise.resolve({
        serverTimestamp: now(), lastSequence: s.lastSequence,
        subscriptionVersion: s.subscriptionVersion, lastAcknowledgedSequence: s.lastAcked,
        activeSubscriptions: s.subscribed.size,
        heartbeatIntervalMs: s.heartbeatIntervalMs, heartbeatTimeoutMs: s.heartbeatTimeoutMs,
        subscriptionIdleTimeoutMs: 60000, maxSubscriptions: 5000, maxClientRequestsPerSecond: 20
      })
    }
    return Promise.resolve(undefined)
  }
}
export class HubConnectionBuilder {
  withUrl(url, options) { this._url = url; this._options = options; mock.urls.push(url); return this }
  withAutomaticReconnect(policy) { mock.policy = policy; return this }
  build() { const hub = new Hub(this._url); mock.connections.push(hub); return hub }
}
`

async function connect(page: Page) {
  await page.goto('http://hub-continuity.test/')
  await page.evaluate(async () => {
    localStorage.setItem('scada_token', 'hub-continuity-test')
    const hubUrl = '/src/realtime/hub.js'
    const stubUrl = '/signalr.js'
    const api = await import(hubUrl)
    const stub = await import(stubUrl)
    const h: ContinuityHarness = window.hubContinuity = {
      api, mock: stub.mock, publish: stub.publish, reconnectActive: stub.reconnectActive,
      restoreReconnected: stub.restoreReconnected, closeActive: stub.closeActive, sendSession: stub.sendSession,
      subscriptions: {}, seen: {},
      subscribe: async (name, ids) => {
        h.seen[name] = []
        h.subscriptions[name] = await api.subscribeTags(ids, value => {
          h.seen[name].push({
            tagId: value.tagId, value: value.value, ts: value.ts,
            eventSequence: (value as { eventSequence?: number }).eventSequence,
            quality: value.quality
          })
        })
      }
    }
  })
}

async function diagnostics(page: Page) {
  return page.evaluate(() => window.hubContinuity.api.hubDiagnostics())
}

test.beforeEach(async ({ page }) => {
  await page.clock.install({ time: new Date('2026-01-01T00:00:00Z') })
  await page.clock.pauseAt(new Date('2026-01-01T00:00:01Z'))
  await page.route('http://hub-continuity.test/**', route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><script type="importmap">{"imports":{"@microsoft/signalr":"/signalr.js","vue":"/vue.js"}}</script>' })
    if (path === '/src/realtime/hub.js') return route.fulfill({ contentType: 'text/javascript', body: hubJavaScript })
    if (path === '/signalr.js') return route.fulfill({ contentType: 'text/javascript', body: signalRStub })
    if (path === '/vue.js') return route.fulfill({ contentType: 'text/javascript', body: 'export const ref = value => ({ value })' })
    if (path === '/src/api/http') return route.fulfill({ contentType: 'text/javascript', body: "export const readStoredToken = () => localStorage.getItem('scada_token') ?? ''; export const freshToken = async () => readStoredToken()" })
    return route.abort()
  })
  await connect(page)
})

test('reconnect replays missed events from last acknowledged sequence, keeps version, dedups repeated events and acks', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubContinuity
    await h.subscribe('main', [1001])
    h.publish(1001, 23.5, { sampleSequence: 1 })
  })
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')
  expect(await page.evaluate(() => window.hubContinuity.seen.main)).toEqual([
    { tagId: 1001, value: 23.5, ts: 1767225601000, eventSequence: 1, quality: 'Good' }
  ])
  expect(await page.evaluate(() => window.hubContinuity.mock.urls[0])).toContain('clientId=')
  expect(await diagnostics(page)).toMatchObject({
    continuityEnabled: true, subscriptionVersion: 1, lastSequence: 1,
    serverSubscribedCount: 1, heartbeatStatus: 'healthy', deniedSubscriptionCount: 0
  })

  // 重复申请同一测点：幂等，不重复向服务端发起订阅，也不重复交付事件。
  const subscribeCallsBefore = await page.evaluate(() => window.hubContinuity.mock.server.subscribeCalls.length)
  await page.evaluate(() => window.hubContinuity.subscribe('second', [1001]))
  expect(await page.evaluate(() => window.hubContinuity.mock.server.subscribeCalls.length)).toBe(subscribeCallsBefore)
  expect((await diagnostics(page)).subscriptionVersion).toBe(1)

  // 网络中断（连接关闭）：5 秒兜底重试自动恢复；断线期间服务端产生两条新事件。
  await page.evaluate(() => {
    const h = window.hubContinuity
    h.closeActive()
    h.publish(1001, 24.0, { sampleSequence: 2 })
    h.publish(1001, 24.5, { sampleSequence: 3 })
  })
  expect((await diagnostics(page)).state).toBe('disconnected')
  await page.clock.runFor(5000)
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')

  const afterReconnect = await page.evaluate(() => ({
    seen: window.hubContinuity.seen.main,
    resume: window.hubContinuity.mock.server.resumeCalls,
    connections: window.hubContinuity.mock.connections.length,
    subscribed: [...window.hubContinuity.mock.server.subscribed]
  }))
  // 重连先按最后确认序号补发断线期间事件（seq 2、3），随后快照只做水位对齐不重复交付。
  expect(afterReconnect.seen).toEqual([
    { tagId: 1001, value: 23.5, ts: 1767225601000, eventSequence: 1, quality: 'Good' },
    { tagId: 1001, value: 24, ts: 1767225601000, eventSequence: 2, quality: 'Good' },
    { tagId: 1001, value: 24.5, ts: 1767225601000, eventSequence: 3, quality: 'Good' }
  ])
  expect(afterReconnect.resume).toEqual([
    { lastAcked: 0, knownVersion: 1, desired: [1001] },
    { lastAcked: 1, knownVersion: 1, desired: [1001] }
  ])
  expect(afterReconnect.connections).toBe(2)
  expect(afterReconnect.subscribed).toEqual([1001])
  expect(await diagnostics(page)).toMatchObject({
    subscriptionVersion: 1, lastSequence: 3, lastReplayCount: 2, totalReplayCount: 2,
    serverSubscribedCount: 1, deniedSubscriptionCount: 0
  })

  // 服务端重复推送同一事件（seq 3）：按事件序号去重，不重复交付。
  await page.evaluate(() => {
    const h = window.hubContinuity
    const duplicate = h.mock.server.events.find(evt => evt.sequence === 3)
    h.mock.connections.at(-1)?.emit('values', [{ ...duplicate }])
  })
  expect(await page.evaluate(() => window.hubContinuity.seen.main.length)).toBe(3)
  expect((await diagnostics(page)).duplicateEventsDropped).toBe(1)

  // 心跳周期内发送最后确认序号 Ack(3)，服务端记录并返回确认结果。
  await page.clock.runFor(1000)
  await expect.poll(async () => (await diagnostics(page)).acknowledgedSequence).toBe(3)
  expect(await page.evaluate(() => window.hubContinuity.mock.server.ackCalls)).toContain(3)
  expect(await page.evaluate(() => window.hubContinuity.mock.server.lastAcked)).toBe(3)
})

test('30 second network interruption keeps automatic reconnect policy alive and recovers with replay', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubContinuity
    await h.subscribe('main', [2001])
    h.publish(2001, 10)
  })
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')

  // 自动重连策略：前 12 次退避均有值（覆盖 30 秒以上），超过 5 分钟才交回外层兜底重试。
  const policy = await page.evaluate(() => {
    const h = window.hubContinuity
    const fn = h.mock.policy!.nextRetryDelayInMilliseconds.bind(h.mock.policy)
    const delays = Array.from({ length: 12 }, (_, index) => fn({ previousRetryCount: index, elapsedMilliseconds: index * 1000 }))
    return {
      delays,
      at30s: fn({ previousRetryCount: 10, elapsedMilliseconds: 30000 }),
      afterWindow: fn({ previousRetryCount: 20, elapsedMilliseconds: 300001 })
    }
  })
  expect(policy.delays.every(delay => typeof delay === 'number')).toBe(true)
  expect(policy.at30s).toBe(15000)
  expect(policy.afterWindow).toBeNull()

  // 传输层进入重连中并持续 30 秒；期间服务端产生 seq 2、3。
  await page.evaluate(() => {
    const h = window.hubContinuity
    h.reconnectActive()
    h.publish(2001, 20)
    h.publish(2001, 30)
  })
  await page.clock.runFor(30000)
  expect((await diagnostics(page)).state).toBe('reconnecting')
  expect(await page.evaluate(() => window.hubContinuity.mock.connections.length)).toBe(1)
  expect(await page.evaluate(() => window.hubContinuity.api.hubHeartbeat().status)).toBe('lost')

  // 30 秒后网络恢复：同一条 HubConnection 重连成功，补发 seq 2、3，状态回到 connected。
  await page.evaluate(() => window.hubContinuity.restoreReconnected())
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')
  const recovered = await page.evaluate(() => ({
    seen: window.hubContinuity.seen.main,
    resume: window.hubContinuity.mock.server.resumeCalls,
    connections: window.hubContinuity.mock.connections.length
  }))
  expect(recovered.seen.map(item => item.value)).toEqual([10, 20, 30])
  expect(recovered.seen.map(item => item.eventSequence)).toEqual([1, 2, 3])
  expect(recovered.resume.at(-1)).toEqual({ lastAcked: 1, knownVersion: 1, desired: [2001] })
  expect(recovered.connections).toBe(1)
  expect(await diagnostics(page)).toMatchObject({
    state: 'connected', lastSequence: 3, lastReplayCount: 2, totalReplayCount: 2, subscriptionVersion: 1
  })
})

test('heartbeat reports healthy, delayed, lost and recovers; stale data is detected even while connected', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubContinuity
    await h.subscribe('main', [3001])
    h.publish(3001, 12)
  })
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')
  const fresh = await page.evaluate(() => {
    const api = window.hubContinuity.api
    return { heartbeat: api.hubHeartbeat(), freshness: api.tagDataFreshness(3001, 15000) }
  })
  expect(fresh.heartbeat.status).toBe('healthy')
  expect(fresh.freshness).toMatchObject({ state: 'fresh', stale: false, quality: 'Good', eventSequence: 1 })
  expect(fresh.freshness.sampleAgeMs).toBeLessThanOrEqual(1)

  // 连接与心跳一直正常，但采样时间戳已超过 15 秒：客户端仍能识别数据过期。
  await page.clock.runFor(16000)
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')
  const stale = await page.evaluate(() => {
    const api = window.hubContinuity.api
    return { heartbeat: api.hubHeartbeat(), freshness: api.tagDataFreshness(3001, 15000) }
  })
  expect(stale.heartbeat.status).toBe('healthy')
  expect(stale.heartbeat.lastReceivedAt).toBeGreaterThan(1767225601000)
  expect(stale.freshness.stale).toBe(true)
  expect(stale.freshness.state).toBe('stale')
  expect(stale.freshness.sampleAgeMs).toBeGreaterThan(15000)

  // 新样本到达后恢复新鲜。
  await page.evaluate(() => window.hubContinuity.publish(3001, 13))
  expect(await page.evaluate(() => window.hubContinuity.api.tagDataFreshness(3001, 15000).stale)).toBe(false)

  // 心跳 RPC 无响应：超过 1.5 个周期进入 delayed，超过超时阈值判定 lost 并自动重建连接。
  await page.evaluate(() => { window.hubContinuity.mock.server.silentHeartbeat = true })
  await page.clock.runFor(1600)
  expect(await page.evaluate(() => window.hubContinuity.api.hubHeartbeat().status)).toBe('delayed')
  await page.clock.runFor(3000)
  expect(await page.evaluate(() => window.hubContinuity.api.hubHeartbeat().status)).toBe('lost')
  await expect.poll(async () => (await diagnostics(page)).hasConnection).toBe(false)

  await page.evaluate(() => { window.hubContinuity.mock.server.silentHeartbeat = false })
  await page.clock.runFor(5000)
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')
  expect(await page.evaluate(() => window.hubContinuity.mock.connections.length)).toBe(2)
  expect(await page.evaluate(() => window.hubContinuity.api.hubHeartbeat().status)).toBe('healthy')
})

test('server idle-reclaim and unauthorized-cleanup session events resync subscriptions and stop denied tags', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubContinuity
    await h.subscribe('main', [4001, 4002])
    h.publish(4001, 1)
    h.publish(4002, 2)
  })
  await expect.poll(async () => (await diagnostics(page)).state).toBe('connected')
  expect(await page.evaluate(() => window.hubContinuity.seen.main.map(item => item.tagId))).toEqual([4001, 4002])

  // 服务端空闲回收：清空订阅并推进版本，推送 session(idle_reclaim)；客户端自动重新申请当前消费者需要的测点。
  await page.evaluate(() => {
    const h = window.hubContinuity
    const server = h.mock.server
    server.subscribed.clear()
    server.subscriptionVersion += 1
    h.sendSession('idle_reclaim')
  })
  await expect.poll(async () => (await diagnostics(page)).subscriptionVersion).toBe(3)
  expect(await page.evaluate(() => window.hubContinuity.mock.server.subscribeCalls.length)).toBe(2)
  expect(await page.evaluate(() => [...window.hubContinuity.mock.server.subscribed].sort((a, b) => a - b))).toEqual([4001, 4002])
  expect((await diagnostics(page)).serverSubscribedCount).toBe(2)
  expect(await page.evaluate(() => window.hubContinuity.seen.main.length)).toBe(2)

  // 权限撤销：服务端清理 4002 并通知 unauthorized_cleanup；客户端重同步后 4002 进入 denied，迟到推送不再交付。
  await page.evaluate(() => {
    const h = window.hubContinuity
    const server = h.mock.server
    server.subscribed.delete(4002)
    server.denyTags.add(4002)
    server.subscriptionVersion += 1
    h.sendSession('unauthorized_cleanup')
  })
  await expect.poll(async () => (await diagnostics(page)).deniedSubscriptionCount).toBe(1)
  const state = await page.evaluate(() => {
    const h = window.hubContinuity
    const server = h.mock.server
    const denied = server.events.find(evt => evt.tagId === 4002)
    h.mock.connections.at(-1)?.emit('values', [{ ...denied, sequence: server.lastSequence + 1, subscriptionVersion: server.subscriptionVersion }])
    return {
      diag: h.api.hubDiagnostics(),
      s4001: h.api.tagSubscriptionState(4001),
      s4002: h.api.tagSubscriptionState(4002),
      seen: h.seen.main.map(item => item.tagId)
    }
  })
  expect(state.diag).toMatchObject({ serverSubscribedCount: 1, deniedSubscriptionCount: 1, deniedTagIds: [4002], subscriptionVersion: 4 })
  expect(state.s4001).toBe('subscribed')
  expect(state.s4002).toBe('denied')
  expect(state.seen).toEqual([4001, 4002])
})
