import { test, expect, type Page } from '@playwright/test'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import ts from 'typescript'

// 3×3 多画面实时负载基准（不依赖后端）：
// 直接用生产 hub.ts 挂 9 个“画面”订阅，验证共享连接下的订阅去重数量与一次批量推送后的刷新延迟。
// 运行：npx playwright test tests/workspace-grid-hub-load.spec.ts

const hubJavaScript = ts.transpileModule(readFileSync(fileURLToPath(new URL('../src/realtime/hub.ts', import.meta.url)), 'utf8'), {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ESNext }
}).outputText

const signalRStub = `
export const HubConnectionState = { Disconnected: 'Disconnected', Connecting: 'Connecting', Connected: 'Connected', Reconnecting: 'Reconnecting' }
export const mock = { connections: [], beforeInvoke: null }
class Hub {
  state = 'Disconnected'; calls = []; subscribed = new Set(); events = {}
  snapshotInFlight = 0; maxSnapshotInFlight = 0
  on(event, handler) { this.events[event] = handler }
  onclose(handler) { this.closed = handler }
  onreconnecting(handler) { this.reconnectingHandler = handler }
  onreconnected(handler) { this.reconnectedHandler = handler }
  emit(event, payload) { this.events[event]?.(payload) }
  close() { this.state = 'Disconnected'; this.subscribed.clear(); this.closed?.() }
  reconnecting() { this.state = 'Reconnecting'; this.subscribed.clear(); this.reconnectingHandler?.() }
  reconnected() { this.state = 'Connected'; this.subscribed.clear(); this.reconnectedHandler?.() }
  start() { this.state = 'Connected'; return Promise.resolve() }
  stop() { this.state = 'Disconnected'; this.subscribed.clear(); return Promise.resolve() }
  invoke(method, ids) {
    this.calls.push({ method, ids: [...ids] })
    const apply = () => {
      if (method === 'Subscribe') { for (const id of ids) this.subscribed.add(id); return [...ids] }
      if (method === 'Unsubscribe') { for (const id of ids) this.subscribed.delete(id); return undefined }
      if (method === 'Snapshot') return []
      return undefined
    }
    if (method === 'Snapshot') {
      this.snapshotInFlight++
      this.maxSnapshotInFlight = Math.max(this.maxSnapshotInFlight, this.snapshotInFlight)
    }
    const releaseSnapshot = () => { if (method === 'Snapshot') this.snapshotInFlight = Math.max(0, this.snapshotInFlight - 1) }
    let hook = null
    try { hook = mock.beforeInvoke ? mock.beforeInvoke(this, method, ids) : null }
    catch (error) { releaseSnapshot(); return Promise.reject(error) }
    const promise = hook ? Promise.resolve(hook).then(apply) : Promise.resolve().then(apply)
    return method === 'Snapshot' ? promise.finally(releaseSnapshot) : promise
  }
}
export class HubConnectionBuilder {
  withUrl() { return this }
  withAutomaticReconnect() { return this }
  build() { const hub = new Hub(); mock.connections.push(hub); return hub }
}
`

interface GridLoadResult {
  connections: number
  subscribedUnique: number
  expectedUnique: number
  subscribeCalls: number
  subscribePayloadSizes: number[]
  dispatchedValues: number
  dispatchMs: number[]
  frameMs: number[]
  domValuesMatched: boolean
}

declare global {
  interface Window {
    gridLoad: {
      api: typeof import('../src/realtime/hub')
      mock: {
        connections: {
          calls: { method: string; ids: number[] }[]
          subscribed: Set<number>
          state: string
          snapshotInFlight: number
          maxSnapshotInFlight: number
          close: () => void
          reconnecting: () => void
          reconnected: () => void
        }[]
        beforeInvoke: ((hub: unknown, method: string, ids: number[]) => unknown) | null
      }
      run: (cellCount: number, tagsPerCell: number, rounds: number) => Promise<GridLoadResult>
    }
  }
}

async function mountHarness(page: Page): Promise<void> {
  await page.route('http://grid-load.test/**', route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><div id="cells"></div><script type="importmap">{"imports":{"@microsoft/signalr":"/signalr.js","vue":"/vue.js"}}</script>' })
    if (path === '/src/realtime/hub.js') return route.fulfill({ contentType: 'text/javascript', body: hubJavaScript })
    if (path === '/signalr.js') return route.fulfill({ contentType: 'text/javascript', body: signalRStub })
    if (path === '/vue.js') return route.fulfill({ contentType: 'text/javascript', body: 'export const ref = value => ({ value })' })
    if (path === '/src/api/http') return route.fulfill({ contentType: 'text/javascript', body: "export const TOKEN_KEY = 'scada_token'; export const readStoredToken = () => localStorage.getItem('scada_token') ?? ''; export const freshToken = async () => readStoredToken()" })
    return route.abort()
  })
  await page.goto('http://grid-load.test/')
  await page.evaluate(async () => {
    localStorage.setItem('scada_token', 'grid-load-test')
    const api = await import('/src/realtime/hub.js')
    const { mock } = await import('/signalr.js')
    window.gridLoad = {
      api, mock,
      run: async (cellCount, tagsPerCell, rounds) => {
        const host = document.getElementById('cells')!
        const cells = Array.from({ length: cellCount }, (_, cellIndex) => {
          const el = document.createElement('div')
          el.dataset.cell = String(cellIndex)
          host.appendChild(el)
          const ids = Array.from({ length: tagsPerCell }, (_, tagIndex) => (cellIndex + 1) * 1000 + tagIndex)
          const spans = ids.map(() => {
            const span = document.createElement('span')
            el.appendChild(span)
            return span
          })
          return { ids, spans }
        })
        const subscriptions = await Promise.all(cells.map((cell, cellIndex) => api.subscribeTags(cell.ids, value => {
          const index = cell.ids.indexOf(value.tagId)
          if (index >= 0) cells[cellIndex].spans[index].textContent = String(value.value)
        })))
        const connection = mock.connections[0]
        // 订阅差量同步是异步的：等共享连接把并集确认完再开始计时。
        const deadline = Date.now() + 5000
        const expectedUnique = cellCount * tagsPerCell
        while (connection.subscribed.size < expectedUnique && Date.now() < deadline) {
          await new Promise(resolve => setTimeout(resolve, 5))
        }
        const dispatchMs: number[] = []
        const frameMs: number[] = []
        let lastValues: { tagId: number; value: number }[] = []
        for (let round = 0; round < rounds; round++) {
          lastValues = cells.flatMap(cell => cell.ids.map(id => ({ tagId: id, value: round * 100 + (id % 1000) })))
          const batch = lastValues.map(item => ({
            tagId: item.tagId, value: item.value, quality: 'Good', ts: Date.now(), unit: '', error: null, simulated: false, text: null
          }))
          const started = performance.now()
          connection.emit('values', batch)
          dispatchMs.push(performance.now() - started)
          await new Promise<void>(resolve => requestAnimationFrame(() => resolve()))
          frameMs.push(performance.now() - started)
        }
        const domValuesMatched = cells.every(cell =>
          cell.ids.every((id, tagIndex) => cell.spans[tagIndex].textContent === String(lastValues.find(item => item.tagId === id)?.value)))
        const subscribeCalls = connection.calls.filter(call => call.method === 'Subscribe')
        const result = {
          connections: mock.connections.length,
          subscribedUnique: connection.subscribed.size,
          expectedUnique,
          subscribeCalls: subscribeCalls.length,
          subscribePayloadSizes: subscribeCalls.map(call => call.ids.length),
          dispatchedValues: lastValues.length,
          dispatchMs,
          frameMs,
          domValuesMatched
        }
        for (const subscription of subscriptions) subscription.dispose()
        return result
      }
    }
  })
}

function percentile(values: number[], p: number): number {
  const sorted = [...values].sort((a, b) => a - b)
  const index = Math.min(sorted.length - 1, Math.max(0, Math.ceil(sorted.length * p) - 1))
  return Number((sorted[index] ?? 0).toFixed(2))
}

test('3×3 full load keeps one shared connection and measures subscription count and refresh latency', async ({ page }) => {
  await mountHarness(page)
  const raw = await page.evaluate(() => window.gridLoad.run(9, 12, 20))
  const summary = {
    cells: 9,
    tagsPerCell: 12,
    connections: raw.connections,
    subscribedUnique: raw.subscribedUnique,
    expectedUnique: raw.expectedUnique,
    subscribeCalls: raw.subscribeCalls,
    subscribePayloadSizes: raw.subscribePayloadSizes,
    dispatchedValues: raw.dispatchedValues,
    dispatchP50Ms: percentile(raw.dispatchMs, 0.5),
    dispatchP95Ms: percentile(raw.dispatchMs, 0.95),
    frameP50Ms: percentile(raw.frameMs, 0.5),
    frameP95Ms: percentile(raw.frameMs, 0.95)
  }
  console.log('[workspace-grid-load]', JSON.stringify(summary))
  expect(raw.connections).toBe(1)
  expect(raw.subscribedUnique).toBe(108)
  expect(raw.expectedUnique).toBe(108)
  expect(raw.subscribeCalls).toBeGreaterThanOrEqual(1)
  expect(raw.subscribePayloadSizes.reduce((sum, size) => sum + size, 0)).toBe(108)
  expect(raw.dispatchedValues).toBe(108)
  expect(raw.domValuesMatched).toBe(true)
  expect(summary.dispatchP95Ms).toBeLessThan(50)
  expect(summary.frameP95Ms).toBeLessThan(120)

  // 共享同一测点按引用计数：关闭一个画面不应取消其它画面仍在使用或重复登记同一测点。
  const shared = await page.evaluate(async () => {
    const api = window.gridLoad.api
    const seen: number[] = []
    const first = await api.subscribeTags([7001, 7002], value => seen.push(value.tagId))
    const second = await api.subscribeTags([7002, 7003], value => seen.push(value.tagId))
    const hub = window.gridLoad.mock.connections.at(-1)!
    const before = [...hub.subscribed].filter(id => id >= 7001).sort()
    first.dispose()
    await new Promise(resolve => setTimeout(resolve, 20))
    const afterFirst = [...hub.subscribed].filter(id => id >= 7001).sort()
    second.dispose()
    await new Promise(resolve => setTimeout(resolve, 20))
    // 最后一个消费者释放后共享连接会主动断开，不再保留任何实时订阅。
    return { before, afterFirst, stateAfterBoth: hub.state, seen }
  })
  expect(shared.before).toEqual([7001, 7002, 7003])
  expect(shared.afterFirst).toEqual([7002, 7003])
  expect(shared.stateAfterBoth).toBe('Disconnected')
})

test('10000 tags subscribe in batches within limits, keep refcount dedup, expose progress and release on page switch', async ({ page }) => {
  test.setTimeout(60_000)
  await mountHarness(page)
  const result = await page.evaluate(async () => {
    const api = window.gridLoad.api
    const { mock } = window.gridLoad
    const waitFor = async (predicate: () => boolean, timeout = 5000) => {
      const deadline = Date.now() + timeout
      while (!predicate() && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 5))
      return predicate()
    }
    const ids = Array.from({ length: 10000 }, (_, index) => index + 1)
    const first = await api.subscribeTags(ids, () => {})
    const second = await api.subscribeTags(ids.slice(0, 6000), () => {})
    await waitFor(() => mock.connections[0].subscribed.size === 10000)
    const hub = mock.connections[0]
    const subscribeCalls = hub.calls.filter(call => call.method === 'Subscribe')
    const diagnostics = api.hubDiagnostics()
    const progress = api.hubSubscriptionProgress()
    const config = api.hubBatchConfig()

    // 第一个消费者离开：仅不再被引用的 4000 个测点被分批取消，共享的 6000 个测点保留。
    first.dispose()
    await waitFor(() => hub.subscribed.size === 6000)
    const afterFirst = {
      unsubscribeCalls: hub.calls.filter(call => call.method === 'Unsubscribe').map(call => call.ids.length),
      subscribed: hub.subscribed.size,
      sharedHeld: [...hub.subscribed].filter(id => id >= 6001).length,
      diag: api.hubDiagnostics()
    }
    second.dispose()
    await waitFor(() => hub.subscribed.size === 0 && hub.state === 'Disconnected')
    return {
      config,
      subscribeCalls: subscribeCalls.map(call => call.ids.length),
      subscribeTotalUnique: new Set(subscribeCalls.flatMap(call => call.ids)).size,
      subscribeTotalCount: subscribeCalls.reduce((sum, call) => sum + call.ids.length, 0),
      diagnostics,
      progress,
      afterFirst,
      finalSubscribed: hub.subscribed.size,
      finalState: hub.state,
      finalDiag: api.hubDiagnostics(),
      unsubscribeBatchSizes: hub.calls.filter(call => call.method === 'Unsubscribe').map(call => call.ids.length)
    }
  })

  expect(result.config).toEqual({ subscribeBatchSize: 500, snapshotBatchSize: 500, snapshotMaxParallel: 2, batchTimeoutMs: 5000, maxRetries: 3 })
  expect(result.subscribeCalls).toHaveLength(20)
  expect(result.subscribeCalls.every(size => size <= 500)).toBe(true)
  expect(result.subscribeTotalCount).toBe(10000)
  expect(result.subscribeTotalUnique).toBe(10000)
  expect(result.diagnostics.tagSubscriptionCount).toBe(10000)
  expect(result.diagnostics.tagRefTotal).toBe(16000)
  expect(result.diagnostics.serverSubscribedCount).toBe(10000)
  expect(result.diagnostics.batchConfig).toEqual(result.config)
  expect(result.progress).toMatchObject({
    phase: 'completed', total: 10000, completed: 10000, totalBatches: 20, completedBatches: 20, percent: 100, lastError: null
  })
  expect(result.diagnostics.subscriptionProgress).toEqual(result.progress)
  expect(result.afterFirst.unsubscribeCalls).toEqual([500, 500, 500, 500, 500, 500, 500, 500])
  expect(result.afterFirst.subscribed).toBe(6000)
  expect(result.afterFirst.sharedHeld).toBe(0)
  expect(result.afterFirst.diag.tagRefTotal).toBe(6000)
  expect(result.afterFirst.diag.serverSubscribedCount).toBe(6000)
  expect(result.finalSubscribed).toBe(0)
  expect(result.finalState).toBe('Disconnected')
  expect(result.finalDiag.tagSubscriptionCount).toBe(0)
  expect(result.finalDiag.serverSubscribedCount).toBe(0)
  expect(result.unsubscribeBatchSizes).toHaveLength(8)
  expect(result.unsubscribeBatchSizes.every(size => size <= 500)).toBe(true)
})

test('a timed-out subscribe batch retries only itself with observable progress and never resubmits completed batches', async ({ page }) => {
  await mountHarness(page)
  const result = await page.evaluate(async () => {
    const api = window.gridLoad.api
    const { mock } = window.gridLoad
    api.configureHubBatches({ subscribeBatchSize: 100, snapshotBatchSize: 80, snapshotMaxParallel: 2, batchTimeoutMs: 40, maxRetries: 2 })
    let delayed = false
    let retryProgress: ReturnType<typeof api.hubSubscriptionProgress> | null = null
    mock.beforeInvoke = (_hub, method, ids) => {
      if (method !== 'Subscribe' || ids.length !== 100) return null
      if (ids[0] === 101 && !delayed) {
        delayed = true
        return new Promise(() => {})
      }
      if (ids[0] === 101) retryProgress = api.hubSubscriptionProgress()
      return null
    }
    const ids = Array.from({ length: 300 }, (_, index) => index + 1)
    const subscription = await api.subscribeTags(ids, () => {})
    const hub = mock.connections[0]
    const calls = hub.calls.filter(call => call.method === 'Subscribe').map(call => call.ids)
    const diagnostics = api.hubDiagnostics()
    const subscribed = hub.subscribed.size
    subscription.dispose()
    await new Promise(resolve => setTimeout(resolve, 20))
    return { config: api.hubBatchConfig(), calls, subscribed, diagnostics, retryProgress, finalState: hub.state }
  })

  expect(result.config).toEqual({ subscribeBatchSize: 100, snapshotBatchSize: 80, snapshotMaxParallel: 2, batchTimeoutMs: 40, maxRetries: 2 })
  expect(result.calls.map(ids => ids.length)).toEqual([100, 100, 100, 100])
  expect(result.calls[0]).toEqual(Array.from({ length: 100 }, (_, index) => index + 1))
  expect(result.calls[1]).toEqual(Array.from({ length: 100 }, (_, index) => index + 101))
  // 第二批第一次超时后只重试第二批自己；第一批已完成，不再重复提交。
  expect(result.calls[2]).toEqual(result.calls[1])
  expect(result.calls[3]).toEqual(Array.from({ length: 100 }, (_, index) => index + 201))
  expect(result.retryProgress).toMatchObject({
    phase: 'subscribing', total: 300, completed: 100, totalBatches: 3, completedBatches: 1, retries: 1, percent: 33
  })
  expect(result.retryProgress?.lastError).toMatch(/timed out/i)
  expect(result.subscribed).toBe(300)
  expect(result.diagnostics.serverSubscribedCount).toBe(300)
  expect(result.diagnostics.subscriptionProgress).toMatchObject({
    phase: 'completed', total: 300, completed: 300, totalBatches: 3, completedBatches: 3, percent: 100, lastError: null
  })
  expect(result.finalState).toBe('Disconnected')
})

test('snapshot alignment splits batches within the limit, bounds parallelism and reports snapshot progress', async ({ page }) => {
  await mountHarness(page)
  const result = await page.evaluate(async () => {
    const api = window.gridLoad.api
    const { mock } = window.gridLoad
    api.configureHubBatches({ subscribeBatchSize: 500, snapshotBatchSize: 200, snapshotMaxParallel: 2, batchTimeoutMs: 500, maxRetries: 1 })
    const ids = Array.from({ length: 1000 }, (_, index) => index + 1)
    const subscription = await api.subscribeTags(ids, () => {})
    const hub = mock.connections[0]
    const pending: { batch: number[]; resolve: () => void }[] = []
    mock.beforeInvoke = (_hub, method, batch) => {
      if (method !== 'Snapshot') return null
      return new Promise<void>(resolve => { pending.push({ batch: [...batch], resolve: () => resolve() }) })
    }
    const waitFor = async (predicate: () => boolean, timeout = 5000) => {
      const deadline = Date.now() + timeout
      while (!predicate() && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 5))
      return predicate()
    }
    hub.reconnecting()
    hub.reconnected()
    await waitFor(() => pending.length >= 2)
    await new Promise(resolve => setTimeout(resolve, 20))
    const atPeak = {
      pending: pending.length,
      inFlight: hub.snapshotInFlight,
      maxInFlight: hub.maxSnapshotInFlight,
      progress: api.hubSubscriptionProgress().snapshot
    }
    while (pending.length > 0 || hub.snapshotInFlight > 0) {
      const next = pending.shift()
      if (next) next.resolve()
      await new Promise(resolve => setTimeout(resolve, 10))
    }
    await waitFor(() => api.hubState().value === 'connected')
    const snapshotCalls = hub.calls.filter(call => call.method === 'Snapshot').map(call => call.ids)
    const diagnostics = api.hubDiagnostics()
    const snapshotProgress = api.hubSubscriptionProgress().snapshot
    subscription.dispose()
    await new Promise(resolve => setTimeout(resolve, 20))
    return { atPeak, snapshotCalls, diagnostics, snapshotProgress, finalState: hub.state }
  })

  expect(result.atPeak.pending).toBe(2)
  expect(result.atPeak.inFlight).toBe(2)
  expect(result.atPeak.maxInFlight).toBe(2)
  expect(result.atPeak.progress).toMatchObject({ active: true, total: 1000, totalBatches: 5, maxParallel: 2, inFlight: 2 })
  expect(result.snapshotCalls).toHaveLength(5)
  expect(result.snapshotCalls.every(ids => ids.length === 200)).toBe(true)
  expect(result.snapshotCalls.flat().sort((a, b) => a - b)).toEqual(Array.from({ length: 1000 }, (_, index) => index + 1))
  expect(result.diagnostics.state).toBe('connected')
  expect(result.diagnostics.serverSubscribedCount).toBe(1000)
  expect(result.diagnostics.lastRecoverySnapshotRequests).toBe(5)
  expect(result.snapshotProgress).toMatchObject({
    active: false, total: 1000, completed: 1000, totalBatches: 5, completedBatches: 5, maxParallel: 2, inFlight: 0, lastError: null
  })
  expect(result.finalState).toBe('Disconnected')
})

test('a timed-out snapshot batch retries only that batch and exposes retry progress', async ({ page }) => {
  await mountHarness(page)
  const result = await page.evaluate(async () => {
    const api = window.gridLoad.api
    const { mock } = window.gridLoad
    api.configureHubBatches({ subscribeBatchSize: 500, snapshotBatchSize: 2, snapshotMaxParallel: 2, batchTimeoutMs: 40, maxRetries: 1 })
    const subscription = await api.subscribeTags([1, 2, 3, 4], () => {})
    const hub = mock.connections[0]
    let delayed = false
    let retryProgress: ReturnType<typeof api.hubSubscriptionProgress>['snapshot'] | null = null
    mock.beforeInvoke = (_hub, method, ids) => {
      if (method !== 'Snapshot' || ids[0] !== 3) return null
      if (!delayed) {
        delayed = true
        return new Promise(() => {})
      }
      retryProgress = api.hubSubscriptionProgress().snapshot
      return null
    }
    const waitFor = async (predicate: () => boolean, timeout = 5000) => {
      const deadline = Date.now() + timeout
      while (!predicate() && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 5))
      return predicate()
    }
    hub.reconnecting()
    hub.reconnected()
    await waitFor(() => api.hubState().value === 'connected')
    const snapshotCalls = hub.calls.filter(call => call.method === 'Snapshot').map(call => call.ids)
    const diagnostics = api.hubDiagnostics()
    subscription.dispose()
    await new Promise(resolve => setTimeout(resolve, 20))
    return { snapshotCalls, retryProgress, diagnostics, finalState: hub.state }
  })

  expect(result.snapshotCalls).toEqual([[1, 2], [3, 4], [3, 4]])
  expect(result.retryProgress).toMatchObject({ active: true, total: 4, totalBatches: 2, retries: 1 })
  expect(result.retryProgress?.lastError).toMatch(/timed out/i)
  expect(result.diagnostics.state).toBe('connected')
  expect(result.diagnostics.subscriptionProgress.snapshot).toMatchObject({
    active: false, total: 4, completed: 4, totalBatches: 2, completedBatches: 2, inFlight: 0, retries: 0, lastError: null
  })
  expect(result.finalState).toBe('Disconnected')
})

test('network interruption during batched subscription recovers and completes all 10000 tags in bounded batches', async ({ page }) => {
  test.setTimeout(60_000)
  await mountHarness(page)
  const result = await page.evaluate(async () => {
    const api = window.gridLoad.api
    const { mock } = window.gridLoad
    api.configureHubBatches({ subscribeBatchSize: 500, snapshotBatchSize: 500, snapshotMaxParallel: 2, batchTimeoutMs: 100, maxRetries: 1 })
    const waitFor = async (predicate: () => boolean, timeout = 8000) => {
      const deadline = Date.now() + timeout
      while (!predicate() && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 5))
      return predicate()
    }
    let interrupted = false
    mock.beforeInvoke = (hub, method, ids) => {
      if (method !== 'Subscribe' || ids[0] !== 1001 || interrupted) return null
      interrupted = true
      // 第三批订阅在途时断网重连：旧请求挂起，连接经历 reconnecting → reconnected。
      setTimeout(() => { hub.reconnecting(); hub.reconnected() }, 0)
      return new Promise(() => {})
    }
    const ids = Array.from({ length: 10000 }, (_, index) => index + 1)
    const subscriptionPromise = api.subscribeTags(ids, () => {})
    const hub = mock.connections[0]
    await waitFor(() => api.hubDiagnostics().serverSubscribedCount === 10000 && api.hubState().value === 'connected')
    const diagnostics = api.hubDiagnostics()
    const progress = api.hubSubscriptionProgress()
    const allSubscribeCalls = hub.calls.filter(call => call.method === 'Subscribe').map(call => call.ids)
    const recoveryCalls = allSubscribeCalls.slice(-20)
    const subscribed = hub.subscribed.size
    const subscription = await subscriptionPromise
    subscription.dispose()
    await new Promise(resolve => setTimeout(resolve, 20))
    return {
      interrupted,
      subscribed,
      totalSubscribeCalls: allSubscribeCalls.length,
      recoveryCalls: recoveryCalls.map(call => call.length),
      recoveryUnique: new Set(recoveryCalls.flat()).size,
      diagnostics,
      progress,
      finalState: hub.state
    }
  })

  expect(result.interrupted).toBe(true)
  expect(result.diagnostics.state).toBe('connected')
  expect(result.diagnostics.serverSubscribedCount).toBe(10000)
  expect(result.diagnostics.tagSubscriptionCount).toBe(10000)
  expect(result.subscribed).toBe(10000)
  expect(result.totalSubscribeCalls).toBe(23)
  expect(result.recoveryCalls).toEqual(Array.from({ length: 20 }, () => 500))
  expect(result.recoveryUnique).toBe(10000)
  expect(result.progress).toMatchObject({
    phase: 'completed', total: 10000, completed: 10000, totalBatches: 20, completedBatches: 20, percent: 100, lastError: null
  })
  expect(result.finalState).toBe('Disconnected')
})
