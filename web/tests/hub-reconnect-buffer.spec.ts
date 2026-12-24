import { test, expect, type Page } from '@playwright/test'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import ts from 'typescript'
import type { TagSubscription } from '../src/realtime/hub'

interface BufferStubHub {
  state: string
  startCalls: number
  stopCalls: number
  calls: { method: string; ids: number[] }[]
  subscribed: Set<number>
  pendingSnapshots: (() => void)[]
  emit: (event: string, payload: unknown) => void
  close: () => void
  reconnecting: () => void
  reconnected: () => void
  finishSnapshot: () => void
  finishSnapshots: () => void
}
interface BufferSnapshotItem {
  tagId: number
  value?: number
  quality?: string
  ts?: number
  source?: string
  sourceGeneration?: number
  sequence?: number
}
interface BufferHarness {
  api: typeof import('../src/realtime/hub')
  mock: { connections: BufferStubHub[]; holdSnapshots: boolean; snapshot: BufferSnapshotItem[] }
  subscriptions: Record<string, TagSubscription>
  values: { tagId: number; ts?: number; value?: number }[]
  latest: Record<number, { ts?: number; value?: number; sequence?: number }>
  watch: () => void
}
declare global {
  interface Window { hubBuffer: BufferHarness }
}

const hubJavaScript = ts.transpileModule(readFileSync(fileURLToPath(new URL('../src/realtime/hub.ts', import.meta.url)), 'utf8'), {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ESNext }
}).outputText

// 只替换外部依赖，用例在浏览器里加载真实的 hub.ts 产物。
const signalRStub = `
export const HubConnectionState = { Disconnected: 'Disconnected', Connecting: 'Connecting', Connected: 'Connected', Reconnecting: 'Reconnecting' }
export const mock = { connections: [], holdSnapshots: false, snapshot: [] }
class Hub {
  state = 'Disconnected'; startCalls = 0; stopCalls = 0; calls = []; subscribed = new Set(); events = {}; pendingSnapshots = []
  on(event, handler) { this.events[event] = handler }
  onclose(handler) { this.closed = handler }
  onreconnecting(handler) { this.reconnectingHandler = handler }
  onreconnected(handler) { this.reconnectedHandler = handler }
  emit(event, payload) { this.events[event]?.(payload) }
  start() {
    this.startCalls++; this.state = 'Connected'; this.started = true
    return Promise.resolve()
  }
  stop() { this.stopCalls++; this.state = 'Disconnected'; this.closed?.(); return Promise.resolve() }
  close() { this.state = 'Disconnected'; this.subscribed.clear(); this.closed?.() }
  reconnecting() { this.state = 'Reconnecting'; this.subscribed.clear(); this.reconnectingHandler?.() }
  reconnected() { this.state = 'Connected'; this.subscribed.clear(); this.reconnectedHandler?.() }
  invoke(method, ids) {
    this.calls.push({ method, ids: [...ids] })
    return new Promise(resolve => {
      const finish = () => {
        let result
        if (method === 'Subscribe') {
          result = []
          for (const id of ids) { this.subscribed.add(id); result.push(id) }
        } else if (method === 'Unsubscribe') {
          for (const id of ids) this.subscribed.delete(id)
          result = undefined
        } else if (method === 'Snapshot') {
          result = mock.snapshot.filter(item => ids.includes(item.tagId)).map(item => ({ ...item }))
        }
        resolve(result)
      }
      if (method === 'Snapshot' && mock.holdSnapshots) this.pendingSnapshots.push(finish)
      else finish()
    })
  }
  finishSnapshot() { this.pendingSnapshots.shift()?.() }
  finishSnapshots() { while (this.pendingSnapshots.length) this.pendingSnapshots.shift()?.() }
}
export class HubConnectionBuilder {
  withUrl() { return this }
  withAutomaticReconnect() { return this }
  build() { const hub = new Hub(); mock.connections.push(hub); return hub }
}
`

async function hubState(page: Page) {
  return page.evaluate(() => {
    const h = window.hubBuffer
    return {
      state: h.api.hubState().value,
      connections: h.mock.connections.length,
      diagnostics: h.api.hubDiagnostics(),
      snapshotCalls: h.mock.connections.map(hub => hub.calls.filter(call => call.method === 'Snapshot').length)
    }
  })
}

async function connected(page: Page, connections = 1) {
  await expect.poll(async () => {
    const current = await hubState(page)
    return [current.state, current.connections]
  }).toEqual(['connected', connections])
}

async function waitSnapshotCall(page: Page, connectionIndex = 0, count = 1) {
  await expect.poll(async () => (await hubState(page)).snapshotCalls[connectionIndex] ?? 0).toBe(count)
}

test.beforeEach(async ({ page }) => {
  await page.clock.install({ time: new Date('2026-01-01T00:00:00Z') })
  await page.clock.pauseAt(new Date('2026-01-01T00:00:01Z'))
  await page.route('http://hub-buffer.test/**', route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><script type="importmap">{"imports":{"@microsoft/signalr":"/signalr.js","vue":"/vue.js"}}</script>' })
    if (path === '/src/realtime/hub.js') return route.fulfill({ contentType: 'text/javascript', body: hubJavaScript })
    if (path === '/signalr.js') return route.fulfill({ contentType: 'text/javascript', body: signalRStub })
    if (path === '/vue.js') return route.fulfill({ contentType: 'text/javascript', body: 'export const ref = value => ({ value })' })
    if (path === '/src/api/http') return route.fulfill({ contentType: 'text/javascript', body: "export const readStoredToken = () => localStorage.getItem('scada_token') ?? ''; export const freshToken = async () => readStoredToken()" })
    return route.abort()
  })
  await page.goto('http://hub-buffer.test/')
  await page.evaluate(async () => {
    localStorage.setItem('scada_token', 'hub-buffer-test')
    const api = await import('/src/realtime/hub.js'), { mock } = await import('/signalr.js')
    window.hubBuffer = {
      api, mock, subscriptions: {}, values: [], latest: {},
      watch: () => { api.onHubReconnected(() => {}) }
    } satisfies BufferHarness
  })
})

test('snapshot delayed 60s with 1000 tags at 10Hz keeps per-tag cache <= 1000 and recovers to latest values', async ({ page }) => {
  test.setTimeout(120_000)
  await page.evaluate(async () => {
    const h = window.hubBuffer
    h.watch()
    const ids = Array.from({ length: 1000 }, (_, index) => index + 1)
    h.subscriptions.main = await h.api.subscribeTags(ids, value => {
      h.latest[value.tagId] = { ts: value.ts, value: value.value, sequence: value.sequence }
    })
  })
  await connected(page)
  expect(await page.evaluate(() => {
    const h = window.hubBuffer
    h.mock.holdSnapshots = true
    const hub = h.mock.connections[0]
    hub.reconnecting()
    hub.reconnected()
    return h.api.HUB_SNAPSHOT_TIMEOUT_MS
  })).toBe(15000)
  // 1000 个测点按默认单批 500 拆成 2 批并行快照。
  await waitSnapshotCall(page, 0, 2)

  // 60 秒内每秒 10 批 × 1000 测点（10Hz/测点），快照一直挂起；15s 超时后自动重连，后续重试同样挂起。
  let maxBuffered = 0
  let maxUpdates = 0
  let sawTimeoutError = false
  for (let second = 1; second <= 60; second++) {
    const sample = await page.evaluate(sec => {
      const h = window.hubBuffer
      const hub = h.mock.connections.at(-1)
      for (let batch = 0; batch < 10; batch++) {
        const step = (sec - 1) * 10 + batch
        const values = []
        for (let tagId = 1; tagId <= 1000; tagId++) {
          values.push({
            tagId, ts: 1000 + step * 10, value: step * 1000 + tagId, quality: 'Good',
            source: 'device:1', sourceGeneration: 1, sequence: step + 1
          })
        }
        hub.emit('values', values)
      }
      const diagnostics = h.api.hubDiagnostics()
      return { buffered: diagnostics.bufferedValues, updates: diagnostics.bufferedUpdates, error: diagnostics.lastError }
    }, second)
    maxBuffered = Math.max(maxBuffered, sample.buffered)
    maxUpdates = Math.max(maxUpdates, sample.updates)
    if (sample.error) sawTimeoutError = true
    expect(sample.buffered).toBeLessThanOrEqual(1000)
    await page.clock.runFor(1000)
  }
  expect(maxBuffered).toBeGreaterThan(0)
  expect(maxUpdates).toBeLessThanOrEqual(100_000)
  expect(sawTimeoutError).toBe(true)

  const during = await hubState(page)
  expect(during.diagnostics.snapshotTimeoutCount).toBeGreaterThanOrEqual(1)
  expect(during.diagnostics.lastError).toMatch(/timeout/i)
  expect(during.diagnostics.bufferedValues).toBeLessThanOrEqual(1000)
  expect(during.connections).toBeGreaterThan(1)

  // 放开快照：先给一个较旧的快照，再投递最新一批增量，恢复后每个测点应显示最新有效值。
  await expect.poll(async () => page.evaluate(() => window.hubBuffer.mock.connections.at(-1)?.pendingSnapshots.length ?? 0)).toBeGreaterThan(0)
  await page.evaluate(() => {
    const h = window.hubBuffer
    h.mock.holdSnapshots = false
    h.mock.snapshot = Array.from({ length: 1000 }, (_, index) => ({
      tagId: index + 1, ts: 90_000, value: 7_000_000 + index, quality: 'Good', source: 'device:1', sourceGeneration: 1, sequence: 9001
    }))
    const hub = h.mock.connections.at(-1)
    hub.emit('values', Array.from({ length: 1000 }, (_, index) => ({
      tagId: index + 1, ts: 100_000, value: 9_000_000 + index, quality: 'Good', source: 'device:1', sourceGeneration: 1, sequence: 10001
    })))
    hub.finishSnapshots()
  })
  await connected(page, during.connections)
  const after = await page.evaluate(() => {
    const h = window.hubBuffer
    const keys = Object.keys(h.latest).map(Number)
    const mismatches = keys.filter(tagId => h.latest[tagId]?.value !== 9_000_000 + tagId - 1)
    return { count: keys.length, mismatches, diagnostics: h.api.hubDiagnostics() }
  })
  expect(after.count).toBe(1000)
  expect(after.mismatches).toEqual([])
  expect(after.diagnostics.bufferedValues).toBe(0)
  expect(after.diagnostics.lastRecoveryBufferedTags).toBe(1000)
  expect(after.diagnostics.lastError).toBeNull()
})

test('10000 changes of one tag during reconnect collapse to the latest valid value and record merges and duration', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubBuffer
    h.watch()
    h.subscriptions.main = await h.api.subscribeTags([121, 122], value => {
      h.values.push({ tagId: value.tagId, ts: value.ts, value: value.value })
    })
    h.mock.connections[0].emit('values', [{ tagId: 121, ts: 1000, value: 1, quality: 'Good', source: 'device:1', sourceGeneration: 2, sequence: 1 }])
  })
  await connected(page)
  expect(await page.evaluate(() => window.hubBuffer.values)).toEqual([{ tagId: 121, ts: 1000, value: 1 }])

  await page.evaluate(() => {
    const h = window.hubBuffer
    h.mock.holdSnapshots = true
    h.mock.snapshot = [{ tagId: 121, ts: 2000, value: 20, quality: 'Good', source: 'device:1', sourceGeneration: 2, sequence: 2 }]
    const hub = h.mock.connections[0]
    hub.reconnecting()
    hub.reconnected()
  })
  await waitSnapshotCall(page, 0, 1)

  await page.evaluate(() => {
    const h = window.hubBuffer
    const hub = h.mock.connections[0]
    // 10000 次同测点有效变化（新代次 3，序号与时间戳单调递增）。
    for (let start = 1; start <= 10_000; start += 1000) {
      const values = []
      for (let i = start; i < start + 1000; i++) {
        values.push({
          tagId: 121, ts: 2000 + i, value: i, quality: 'Good',
          source: 'device:1', sourceGeneration: 3, sequence: i + 1
        })
      }
      hub.emit('values', values)
    }
    // 不合法/回退值：旧代次大序号大时间戳、同代次小序号、重复样本，均不得覆盖最新有效值。
    hub.emit('values', [
      { tagId: 121, ts: 999_999, value: -1, quality: 'Good', source: 'device:1', sourceGeneration: 1, sequence: 999_999 },
      { tagId: 121, ts: 999_999, value: -2, quality: 'Good', source: 'device:1', sourceGeneration: 3, sequence: 5 },
      { tagId: 121, ts: 12_000, value: 10_000, quality: 'Good', source: 'device:1', sourceGeneration: 3, sequence: 10_001 },
      { tagId: 121, ts: 13_000, value: -3, quality: 'Good', source: 'device:1', sourceGeneration: 2, sequence: 20_000 }
    ])
  })
  const during = await page.evaluate(() => window.hubBuffer.api.hubDiagnostics())
  expect(during.bufferedValues).toBe(1)
  expect(during.bufferedUpdates).toBe(10_000)
  expect(during.bufferedMerged).toBe(9_999)

  await page.evaluate(() => { window.hubBuffer.mock.connections[0].finishSnapshots() })
  await connected(page)
  const result = await page.evaluate(() => ({ values: window.hubBuffer.values, diagnostics: window.hubBuffer.api.hubDiagnostics() }))
  // 快照先把水位抬到 2000，随后合并后的最新增量 12000/10000 覆盖，之后不再有任何回退值。
  expect(result.values).toEqual([
    { tagId: 121, ts: 1000, value: 1 },
    { tagId: 121, ts: 2000, value: 20 },
    { tagId: 121, ts: 12_000, value: 10_000 }
  ])
  expect(result.diagnostics.lastRecoveryMergedCount).toBe(9_999)
  expect(result.diagnostics.lastRecoveryAcceptedUpdates).toBe(10_000)
  expect(result.diagnostics.lastRecoveryBufferedTags).toBe(1)
  expect(result.diagnostics.lastRecoveryDurationMs).not.toBeNull()
  expect(result.diagnostics.lastRecoveryDurationMs).toBeGreaterThanOrEqual(0)
  expect(result.diagnostics.bufferedValues).toBe(0)

  // 恢复后旧连接再迟到一条代次更旧但时间戳更大的消息，也不能覆盖最新有效值。
  await page.evaluate(() => {
    window.hubBuffer.mock.connections[0].emit('values', [
      { tagId: 121, ts: 999_999, value: -9, quality: 'Good', source: 'device:1', sourceGeneration: 2, sequence: 999_999 }
    ])
  })
  expect(await page.evaluate(() => window.hubBuffer.values.at(-1))).toEqual({ tagId: 121, ts: 12_000, value: 10_000 })
})

test('buffer limit reached during a slow snapshot discards the merged cache and re-requests a fresh snapshot', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubBuffer
    h.watch()
    h.subscriptions.main = await h.api.subscribeTags([1, 2], value => {
      h.values.push({ tagId: value.tagId, ts: value.ts, value: value.value })
    })
  })
  await connected(page)
  await page.evaluate(() => {
    const h = window.hubBuffer
    h.mock.holdSnapshots = true
    h.mock.snapshot = [
      { tagId: 1, ts: 100, value: 10, quality: 'Good' },
      { tagId: 2, ts: 100, value: 20, quality: 'Good' }
    ]
    const hub = h.mock.connections[0]
    hub.reconnecting()
    hub.reconnected()
  })
  await waitSnapshotCall(page, 0, 1)

  // 两个测点、活跃订阅 4 → 更新条数上限 100000；连续 100000 条同测点变化触发一次超限重拉。
  const accepted = await page.evaluate(() => {
    const h = window.hubBuffer
    const hub = h.mock.connections[0]
    for (let start = 1; start <= 100_000; start += 1000) {
      const values = []
      for (let i = start; i < start + 1000; i++) {
        values.push({ tagId: 1, ts: 1000 + i, value: i, quality: 'Good', source: 'device:1', sourceGeneration: 1, sequence: i })
      }
      hub.emit('values', values)
    }
    const diagnostics = h.api.hubDiagnostics()
    return { buffered: diagnostics.bufferedValues, updates: diagnostics.bufferedUpdates, resyncs: diagnostics.bufferLimitResyncCount }
  })
  expect(accepted).toEqual({ buffered: 0, updates: 0, resyncs: 1 })
  await waitSnapshotCall(page, 0, 2)
  expect((await hubState(page)).state).toBe('reconnecting')

  // 新快照在途时继续缓存最新值，随后旧快照与新快照依次返回：旧纪元响应被丢弃，新快照 + 最新增量恢复。
  await page.evaluate(() => {
    const h = window.hubBuffer
    const hub = h.mock.connections[0]
    hub.emit('values', [{ tagId: 1, ts: 200_000, value: 12_345, quality: 'Good', source: 'device:1', sourceGeneration: 1, sequence: 200_000 }])
    hub.finishSnapshots()
  })
  await connected(page)
  const result = await page.evaluate(() => ({
    values: window.hubBuffer.values,
    diagnostics: window.hubBuffer.api.hubDiagnostics(),
    calls: window.hubBuffer.mock.connections[0].calls.map(call => call.method)
  }))
  expect(result.values).toEqual([
    { tagId: 1, ts: 100, value: 10 },
    { tagId: 2, ts: 100, value: 20 },
    { tagId: 1, ts: 200_000, value: 12_345 }
  ])
  expect(result.calls.filter(method => method === 'Snapshot')).toHaveLength(2)
  expect(result.diagnostics.bufferLimitResyncCount).toBe(1)
  expect(result.diagnostics.lastRecoveryResyncCount).toBe(1)
  expect(result.diagnostics.lastRecoverySnapshotRequests).toBe(2)
  expect(result.diagnostics.lastRecoveryBufferedTags).toBe(1)
  expect(result.diagnostics.bufferedValues).toBe(0)
})

test('snapshot timeout raises an error state, clears the buffer, and auto-recovers with the subscribed tags', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubBuffer
    h.watch()
    h.subscriptions.main = await h.api.subscribeTags([201], value => {
      h.values.push({ tagId: value.tagId, ts: value.ts, value: value.value })
    })
  })
  await connected(page)
  const timeoutMs = await page.evaluate(() => {
    const h = window.hubBuffer
    h.mock.holdSnapshots = true
    const hub = h.mock.connections[0]
    hub.reconnecting()
    hub.reconnected()
    return h.api.HUB_SNAPSHOT_TIMEOUT_MS
  })
  await waitSnapshotCall(page, 0, 1)
  await page.evaluate(() => {
    window.hubBuffer.mock.connections[0].emit('values', [
      { tagId: 201, ts: 1000, value: 5, quality: 'Good' }
    ])
  })
  expect((await hubState(page)).diagnostics.bufferedValues).toBe(1)

  await page.clock.runFor(timeoutMs)
  await expect.poll(async () => (await hubState(page)).state).toBe('disconnected')
  const timedOut = await hubState(page)
  expect(timedOut.diagnostics.snapshotTimeoutCount).toBe(1)
  expect(timedOut.diagnostics.lastError).toMatch(/timeout/i)
  expect(timedOut.diagnostics.bufferedValues).toBe(0)
  expect(timedOut.diagnostics.bufferedUpdates).toBe(0)
  expect(timedOut.connections).toBe(1)

  // 5 秒后自动重试新连接；放开快照后恢复订阅并回到 connected。
  await page.evaluate(() => {
    const h = window.hubBuffer
    h.mock.holdSnapshots = false
    h.mock.snapshot = [{ tagId: 201, ts: 3000, value: 9, quality: 'Good' }]
  })
  await page.clock.runFor(5000)
  await connected(page, 2)
  const recovered = await hubState(page)
  expect(recovered.diagnostics.snapshotTimeoutCount).toBe(1)
  expect(recovered.diagnostics.lastError).toBeNull()
  expect(recovered.diagnostics.lastRecoveryDurationMs).not.toBeNull()
  expect(await page.evaluate(() => window.hubBuffer.values.at(-1))).toEqual({ tagId: 201, ts: 3000, value: 9 })
  expect(await page.evaluate(() => window.hubBuffer.mock.connections[1].calls.map(call => call.method))).toEqual(['Subscribe', 'Snapshot'])
})

test('100 consecutive reconnects keep buffers empty, timers released and heap bounded', async ({ page }) => {
  test.setTimeout(120_000)
  await page.evaluate(async () => {
    const h = window.hubBuffer
    h.watch()
    const ids = Array.from({ length: 200 }, (_, index) => index + 1)
    h.subscriptions.main = await h.api.subscribeTags(ids, value => {
      h.latest[value.tagId] = { ts: value.ts, value: value.value, sequence: value.sequence }
    })
  })
  await connected(page)

  const client = await page.context().newCDPSession(page)
  await client.send('HeapProfiler.collectGarbage')
  const before = await client.send('Runtime.getHeapUsage') as { usedSize: number }

  const result = await page.evaluate(async () => {
    const h = window.hubBuffer
    const hub = h.mock.connections[0]
    let maxBuffered = 0
    for (let cycle = 0; cycle < 100; cycle++) {
      h.mock.holdSnapshots = true
      hub.reconnecting()
      hub.reconnected()
      for (let batch = 0; batch < 5; batch++) {
        const step = cycle * 5 + batch + 1
        const values = []
        for (let tagId = 1; tagId <= 200; tagId++) {
          values.push({
            tagId, ts: step * 1000, value: cycle * 1000 + batch * 10 + tagId, quality: 'Good',
            source: 'device:1', sourceGeneration: 1, sequence: step
          })
        }
        hub.emit('values', values)
      }
      maxBuffered = Math.max(maxBuffered, h.api.hubDiagnostics().bufferedValues)
      for (let tick = 0; tick < 500 && hub.pendingSnapshots.length === 0; tick++) await Promise.resolve()
      if (hub.pendingSnapshots.length === 0) throw new Error(`cycle ${cycle}: snapshot was not requested`)
      h.mock.holdSnapshots = false
      hub.finishSnapshots()
      for (let tick = 0; tick < 500 && h.api.hubState().value !== 'connected'; tick++) await Promise.resolve()
      if (h.api.hubState().value !== 'connected') throw new Error(`cycle ${cycle}: state=${h.api.hubState().value}`)
      if (h.api.hubDiagnostics().bufferedValues !== 0) throw new Error(`cycle ${cycle}: buffer not cleared`)
    }
    const diagnostics = h.api.hubDiagnostics()
    const latestCount = Object.keys(h.latest).length
    const lastSample = h.latest[200]
    return {
      maxBuffered, connections: h.mock.connections.length,
      pendingSnapshots: hub.pendingSnapshots.length,
      latestCount, lastSample, diagnostics
    }
  })

  await client.send('HeapProfiler.collectGarbage')
  const after = await client.send('Runtime.getHeapUsage') as { usedSize: number }
  await client.detach()

  expect(result.maxBuffered).toBeLessThanOrEqual(200)
  expect(result.maxBuffered).toBeGreaterThan(0)
  expect(result.connections).toBe(1)
  expect(result.pendingSnapshots).toBe(0)
  expect(result.latestCount).toBe(200)
  expect(result.lastSample).toEqual({ ts: 500_000, value: 99_000 + 4 * 10 + 200, sequence: 500 })
  expect(result.diagnostics.bufferedValues).toBe(0)
  expect(result.diagnostics.lastRecoveryMergedCount).toBe(800)
  expect(result.diagnostics.lastRecoveryBufferedTags).toBe(200)
  expect(result.diagnostics.snapshotTimeoutCount).toBe(0)
  // 100 轮重连后强制 GC，JS 堆不应持续增长（宽松上限 12 MB，防止假阳性）。
  expect(after.usedSize - before.usedSize).toBeLessThan(12 * 1024 * 1024)
})

test('late data from the retired connection cannot enter or overwrite the new connection alignment', async ({ page }) => {
  await page.evaluate(async () => {
    const h = window.hubBuffer
    h.watch()
    h.subscriptions.main = await h.api.subscribeTags([301], value => {
      h.values.push({ tagId: value.tagId, ts: value.ts, value: value.value })
    })
    h.mock.connections[0].emit('values', [{ tagId: 301, ts: 1000, value: 1, quality: 'Good' }])
  })
  await connected(page)
  await page.evaluate(() => {
    const h = window.hubBuffer
    h.mock.holdSnapshots = true
    h.mock.snapshot = [{ tagId: 301, ts: 4000, value: 400, quality: 'Good' }]
    h.mock.connections[0].close()
  })
  await page.clock.runFor(5000)
  await expect.poll(async () => (await hubState(page)).connections).toBe(2)
  await expect.poll(async () => (await hubState(page)).snapshotCalls[1] ?? 0).toBe(1)

  await page.evaluate(() => {
    const h = window.hubBuffer
    // 旧连接在新连接对齐期间迟到一条时间戳更大的消息：连接已退役，不得进入缓存或覆盖新值。
    h.mock.connections[0].emit('values', [{ tagId: 301, ts: 9000, value: 999, quality: 'Good' }])
  })
  expect((await hubState(page)).diagnostics.bufferedValues).toBe(0)
  await page.evaluate(() => {
    const h = window.hubBuffer
    const current = h.mock.connections[1]
    current.emit('values', [{ tagId: 301, ts: 5000, value: 500, quality: 'Good' }])
    current.finishSnapshots()
  })
  await connected(page, 2)
  expect(await page.evaluate(() => window.hubBuffer.values)).toEqual([
    { tagId: 301, ts: 1000, value: 1 },
    { tagId: 301, ts: 4000, value: 400 },
    { tagId: 301, ts: 5000, value: 500 }
  ])
  expect(await page.evaluate(() => window.hubBuffer.api.hubDiagnostics())).toMatchObject({
    bufferedValues: 0, lastRecoveryBufferedTags: 1, lastRecoveryMergedCount: 0
  })
})