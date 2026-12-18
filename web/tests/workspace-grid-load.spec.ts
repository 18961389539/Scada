import { test, expect, applySession, loginApi } from './fixtures'
import type { ScreenDocument, ScreenNode, ScreenSummary } from '../src/screens/model'

// 3×3 满载压测（真实工作台 + 100% 假 SignalR 服务端）：
// 9 个画面 × 12 个测点同时保持实时，统计共享连接上的订阅去重数、一轮推送的全链路刷新延迟，
// 以及连接稳定后 8 秒内的 HTTP 轮询请求数。运行：PW_WEB_ROOT=dist npx playwright test tests/workspace-grid-load.spec.ts

const CELLS = 9
const TAGS_PER_CELL = 12
const ROUNDS = 8
const STEADY_WINDOW_MS = 8000

function screenNode(index: number, tagId: number, text: string): ScreenNode {
  return {
    id: `n${index}`, type: 'text', x: 40, y: 30 + index * 48, width: 360, height: 40, rotation: 0,
    text, color: '#7394b8', activeColor: '#34d399', unit: '', decimals: 1, min: 0, max: 100,
    activeThreshold: .5, tagId, action: { type: 'none', tagId: null, screenId: null, value: 1 }
  }
}

function percentile(values: number[], p: number): number {
  const sorted = [...values].sort((a, b) => a - b)
  const index = Math.min(sorted.length - 1, Math.max(0, Math.ceil(sorted.length * p) - 1))
  return Number((sorted[index] ?? 0).toFixed(1))
}

test('3×3 full load measures subscriptions, UI refresh latency and steady HTTP polling', async ({ page, request }) => {
  test.setTimeout(90000)
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const summaries: ScreenSummary[] = Array.from({ length: CELLS }, (_, cell) => ({
    id: 9301 + cell, name: `负载${cell + 1}·${suffix}`, areaId: null,
    revision: 1, publishedRevision: 1, updatedTs: Date.now(), updatedBy: 'admin', hasDraftChanges: false
  }))
  const tagIdFor = (cell: number, tag: number) => 6000 + cell * 100 + tag
  const documents = new Map<number, ScreenDocument>(summaries.map((summary, cell) => [summary.id, {
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
    nodes: Array.from({ length: TAGS_PER_CELL }, (_, tag) => screenNode(tag, tagIdFor(cell, tag), `负载${cell + 1}-${tag + 1}`))
  }]))
  const allTagIds = summaries.flatMap((_, cell) => Array.from({ length: TAGS_PER_CELL }, (_, tag) => tagIdFor(cell, tag)))

  await applySession(page, auth)
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: summaries }))
  await page.route(url => url.pathname.startsWith('/api/screens/'), route => {
    const match = /^\/api\/screens\/(\d+)$/.exec(new URL(route.request().url()).pathname)
    if (!match) return route.continue()
    const id = Number(match[1])
    const summary = summaries.find(item => item.id === id)
    if (!summary) return route.fulfill({ status: 404, body: 'not found' })
    return route.fulfill({ json: { ...summary, document: documents.get(id) } })
  })
  await page.route(url => url.pathname === '/api/tags', route => {
    const raw = new URL(route.request().url()).searchParams.get('ids') ?? ''
    const ids = raw ? raw.split(',').map(Number) : allTagIds
    return route.fulfill({ json: ids.map(id => ({ id, name: `T${id}`, unit: '', areaId: 1, deviceId: null })) })
  })
  await page.route(url => url.pathname.startsWith('/api/devices'), route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({
    json: { items: [], total: 0, offset: 0, limit: 500, capped: false }
  }))
  await page.route(url => url.pathname === '/api/realtime/freshness', route => {
    const raw = new URL(route.request().url()).searchParams.get('tagIds') ?? ''
    const ids = raw ? raw.split(',').map(Number) : allTagIds
    return route.fulfill({ json: ids.map(tagId => ({ tagId, staleAfterMs: 15000 })) })
  })
  await page.route(url => url.pathname === '/api/realtime', route => {
    const raw = new URL(route.request().url()).searchParams.get('tagIds') ?? ''
    const ids = raw ? raw.split(',').map(Number) : []
    return route.fulfill({
      json: ids.map(tagId => ({ tagId, value: 0, quality: 'Good', ts: Date.now(), simulated: false, text: null, error: null }))
    })
  })

  // 假 SignalR 服务端：记录 Subscribe 帧、回复完成，并允许测试主动推送 values。
  await page.route(url => url.pathname === '/hubs/realtime/negotiate', route => route.fulfill({
    json: {
      negotiateVersion: 1, connectionId: 'grid-load', connectionToken: 'grid-load-token',
      availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }]
    }
  }))
  const subscribeFrames: number[][] = []
  let socket: { send: (message: string) => void } | null = null
  let connectionCount = 0
  await page.routeWebSocket(/\/hubs\/realtime/, ws => {
    connectionCount++
    socket = ws
    ws.onMessage(message => {
      const text = typeof message === 'string' ? message : message.toString()
      for (const frame of text.split('\x1e').filter(Boolean)) {
        let payload: Record<string, unknown>
        try { payload = JSON.parse(frame) as Record<string, unknown> } catch { continue }
        if (payload.protocol) { ws.send('{}\x1e'); continue }
        if (payload.type !== 1) continue
        const invocationId = payload.invocationId
        const target = payload.target
        if (target === 'Subscribe') {
          const ids = ((payload.arguments as unknown[][] | undefined)?.[0] ?? []).filter((id): id is number => typeof id === 'number')
          subscribeFrames.push(ids)
          ws.send(JSON.stringify({ type: 3, invocationId, result: ids }) + '\x1e')
        } else if (target === 'Unsubscribe') {
          ws.send(JSON.stringify({ type: 3, invocationId, result: null }) + '\x1e')
        }
      }
    })
  })

  await page.goto(`/workspace?screens=${summaries.map(item => item.id).join(',')}&active=0&layout=grid3`)
  const cells = page.locator('[data-test="workspace-cell"]')
  await expect(cells).toHaveCount(CELLS)
  await expect(cells.locator('[data-testid="screen-runtime"]')).toHaveCount(CELLS)
  await expect(page.locator('[data-test="workspace-grid-overflow"]')).toHaveCount(0)

  // 等待所有画面的测点都完成订阅（或 20s 超时给出明确断言）。
  await expect.poll(() => subscribeFrames.reduce((sum, ids) => sum + ids.length, 0), { timeout: 20000 }).toBe(CELLS * TAGS_PER_CELL)
  const subscribedIds = subscribeFrames.flat()
  const uniqueSubscribed = new Set(subscribedIds)
  expect(connectionCount).toBe(1)
  expect(uniqueSubscribed.size).toBe(CELLS * TAGS_PER_CELL)
  expect(subscribedIds.length).toBe(uniqueSubscribed.size)

  // 静默 1s 后统计 8 秒稳态内的 HTTP 轮询请求；连接正常时每秒兜底轮询只做本地判断，不应产生请求风暴。
  await page.waitForTimeout(1000)
  const apiRequests: Record<string, number> = {}
  const recordRequest = (request: { url: () => string }) => {
    const path = new URL(request.url()).pathname
    if (!path.startsWith('/api/')) return
    apiRequests[path] = (apiRequests[path] ?? 0) + 1
  }
  page.on('request', recordRequest)
  await page.waitForTimeout(STEADY_WINDOW_MS)
  page.off('request', recordRequest)

  // 逐轮推送 9×12 个测点值，测量从服务端发出到 9 个格子目标节点 DOM 全部更新的时间。
  const latencies: number[] = []
  for (let round = 0; round < ROUNDS; round++) {
    const expected = (100 + round).toFixed(1)
    const values = summaries.flatMap((_, cell) => Array.from({ length: TAGS_PER_CELL }, (_, tag) => ({
      tagId: tagIdFor(cell, tag), value: 100 + round + tag / 100, quality: 'Good', ts: Date.now(),
      sourceTs: null, error: null, text: null, simulated: false
    })))
    await page.evaluate(({ expectedText }) => {
      const previous = (window as unknown as { __gridLoadObserver?: MutationObserver }).__gridLoadObserver
      previous?.disconnect()
      const targets = [...document.querySelectorAll('[data-test="workspace-cell"]')]
        .map(cell => cell.querySelector('[data-node-id="n0"]'))
      ;(window as unknown as { __gridLoadDone?: Promise<number> }).__gridLoadDone = new Promise<number>(resolve => {
        const check = () => {
          if (targets.length === 9 && targets.every(el => el?.textContent?.includes(expectedText))) {
            observer.disconnect()
            resolve(Date.now())
          }
        }
        const observer = new MutationObserver(check)
        observer.observe(document.body, { subtree: true, childList: true, characterData: true })
        ;(window as unknown as { __gridLoadObserver?: MutationObserver }).__gridLoadObserver = observer
        check()
      })
    }, { expectedText: expected })
    expect(socket).not.toBeNull()
    const sentAt = Date.now()
    socket!.send(JSON.stringify({ type: 1, target: 'values', arguments: [values] }) + '\x1e')
    const doneAt = await page.evaluate(() => (window as unknown as { __gridLoadDone: Promise<number> }).__gridLoadDone)
    latencies.push(doneAt - sentAt)
    await page.waitForTimeout(120)
  }

  const summary = {
    cells: CELLS,
    tagsPerCell: TAGS_PER_CELL,
    connections: connectionCount,
    subscribeFrames: subscribeFrames.length,
    subscribeFrameSizes: subscribeFrames.map(ids => ids.length),
    subscribedUnique: uniqueSubscribed.size,
    expectedUnique: CELLS * TAGS_PER_CELL,
    steadyApiRequests: apiRequests,
    steadyApiRequestCount: Object.values(apiRequests).reduce((sum, count) => sum + count, 0),
    refreshLatencyMs: latencies,
    refreshP50Ms: percentile(latencies, 0.5),
    refreshP95Ms: percentile(latencies, 0.95)
  }
  console.log('[workspace-grid-3x3]', JSON.stringify(summary))

  expect(Object.values(apiRequests).reduce((sum, count) => sum + count, 0)).toBeLessThanOrEqual(20)
  expect(summary.refreshP95Ms).toBeLessThan(500)
})
