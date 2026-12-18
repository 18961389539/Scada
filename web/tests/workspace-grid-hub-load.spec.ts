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
export const mock = { connections: [] }
class Hub {
  state = 'Disconnected'; calls = []; subscribed = new Set(); events = {}
  on(event, handler) { this.events[event] = handler }
  onclose(handler) { this.closed = handler }
  onreconnecting(handler) { this.reconnectingHandler = handler }
  onreconnected(handler) { this.reconnectedHandler = handler }
  emit(event, payload) { this.events[event]?.(payload) }
  start() { this.state = 'Connected'; return Promise.resolve() }
  stop() { this.state = 'Disconnected'; return Promise.resolve() }
  invoke(method, ids) {
    this.calls.push({ method, ids: [...ids] })
    if (method === 'Subscribe') for (const id of ids) this.subscribed.add(id)
    else for (const id of ids) this.subscribed.delete(id)
    return Promise.resolve([...ids])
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
      mock: { connections: { calls: { method: string; ids: number[] }[]; subscribed: Set<number> }[] }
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
    if (path === '/src/api/http') return route.fulfill({ contentType: 'text/javascript', body: "export const TOKEN_KEY = 'scada_token'" })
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
