import { test, expect as baseExpect, type Page, type Route } from '@playwright/test'
import { createServer, type Server } from 'node:http'
import { existsSync, mkdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { extname, join, resolve, sep } from 'node:path'
import { fileURLToPath } from 'node:url'
import type { AddressInfo } from 'node:net'
import type { HubDiagnostics } from '../src/realtime/hub'

// 评审项 30 前端弱网验收：不依赖 Scada.Server，直接用构建产物 + 内存 API / SignalR 替身驱动真实前端。
// 这样「现场规模点表 + 反复切页 + 断网重连 20 次」可以重复自动化执行，指标同时写入 test-results/web-weak-network-metrics.json。
// 运行前需要 web/dist（npm run build；仓库的 test:e2e 流程本就会先构建前端）。

// 本机可能同时有其他会话在做构建/测试：页面断言统一放宽到 15s，避免把机器负载当成前端回归。
const expect = baseExpect.configure({ timeout: 15_000 })

const DIST = fileURLToPath(new URL('../dist', import.meta.url))
const TAG_COUNT = 5000
const ALARM_COUNT = 8000
const HISTORY_POINTS = 4000
const ROUNDS = 20
const TAG_ID_BASE = 910000
const SCREEN_ID = 930010
const HISTORY_TO = Date.parse('2026-12-20T10:00:00+08:00')
const HISTORY_FROM = HISTORY_TO - 7 * 24 * 3600_000
const TRENDS_PATH = `/trends?tagIds=${TAG_ID_BASE},${TAG_ID_BASE + 1}&from=${HISTORY_FROM}&to=${HISTORY_TO}`

const admin = {
  id: 1, userName: 'admin', displayName: '验收管理员', role: 'Admin', enabled: true,
  mustChangePassword: false,
  access: { global: ['View', 'Control', 'AckAlarm', 'Configure', 'ManageUsers', 'System'], areas: [] }
}

const protocolCatalog = [{ value: 'ModbusTcp', label: 'Modbus TCP', defaultPort: 502, hostPort: true, credentials: false, fields: [], addressPlaceholder: '40001' }]

const device = {
  id: 901, name: '一号泵站', protocol: 'ModbusTcp', host: '10.30.1.1', port: 502, stationNumber: 1,
  byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 3000, serialPort: 'COM1', baudRate: 9600,
  dataBits: 8, parity: 'None', stopBits: 'One', cpu: 'S71200', rack: 0, slot: 1,
  opcEndpointUrl: '', opcSecurityMode: 'None', opcSecurityPolicy: 'None', opcUserName: '', hasOpcPassword: false,
  enabled: true, gatewayId: null, areaId: 1
}

const tags = Array.from({ length: TAG_COUNT }, (_, index) => ({
  id: TAG_ID_BASE + index, deviceId: 901, name: `PT-${String(index + 1).padStart(5, '0')}`,
  kind: 'Physical', areaId: 1, area: 'HoldingRegister', address: index, dataType: 'Float',
  description: `现场规模测点 ${index + 1}`, scale: 1, offset: 0, writable: false, archiveMode: 'None',
  deadband: 0, archivePeriodSec: 600, dbNumber: 1, bitOffset: 0, nodeId: '', unit: '℃'
}))

const alarmBase = Date.parse('2026-12-20T08:00:00+08:00')
const alarms = Array.from({ length: ALARM_COUNT }, (_, index) => {
  const acked = index % 4 === 3
  return {
    id: 700000 + index, tagId: TAG_ID_BASE + (index % TAG_COUNT), deviceId: 901, ruleId: 1,
    level: index % 11 === 0 ? 'Critical' : index % 3 === 0 ? 'Warning' : 'Info',
    value: 12.5 + (index % 100) / 10, startTs: alarmBase - index * 1000, endTs: null,
    ackUser: acked ? 'operator' : null, ackTs: acked ? alarmBase + 1000 : null,
    message: `压力越限 #${String(index).padStart(5, '0')}`, state: acked ? 'Acked' : 'Unack'
  }
})
const ACKED_COUNT = alarms.filter(alarm => alarm.ackTs != null).length
const UNACK_COUNT = ALARM_COUNT - ACKED_COUNT

const history = {
  resolution: 'Raw',
  series: [TAG_ID_BASE, TAG_ID_BASE + 1].map((tagId, tagIndex) => {
    const step = Math.floor((HISTORY_TO - HISTORY_FROM) / HISTORY_POINTS)
    return {
      tagId,
      points: Array.from({ length: HISTORY_POINTS }, (_, index) => ({
        ts: HISTORY_FROM + index * step,
        value: Math.sin((index + tagIndex * 11) / 37) * 40 + 50 + tagIndex * 5,
        quality: 'Good',
        simulated: false
      }))
    }
  })
}

const screenSummary = {
  id: SCREEN_ID, name: '现场规模验收画面', revision: 1, publishedRevision: 1, hasDraftChanges: false,
  updatedTs: alarmBase, updatedBy: 'admin'
}
const screenDocument = {
  schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
  nodes: [{
    id: 'site-pressure', type: 'value', x: 80, y: 80, width: 360, height: 110, rotation: 0, text: '管网压力',
    color: '#7394b8', activeColor: '#34d399', unit: 'MPa', decimals: 2, min: 0, max: 100, activeThreshold: 0.5,
    tagId: TAG_ID_BASE, action: { type: 'none', tagId: null, screenId: null, value: 1 }
  }]
}

interface HarnessState {
  offline: boolean
  unmocked: Set<string>
  /** 记录页面发出的 SignalR 调用及单次测点数组长度，用于核对分批上限。 */
  wsCalls: { target: string; size: number }[]
}

interface AppHarness {
  state: HarnessState
  setOffline(offline: boolean): Promise<void>
}

function fulfillTags(route: Route, url: URL) {
  const query = url.searchParams
  const idsParam = query.get('ids')
  if (idsParam) {
    const ids = new Set(idsParam.split(',').map(Number))
    return route.fulfill({ json: tags.filter(tag => ids.has(tag.id)), headers: { 'X-Total-Count': String(ids.size) } })
  }
  let list = tags
  const deviceId = query.get('deviceId')
  if (deviceId) list = list.filter(tag => tag.deviceId === Number(deviceId))
  const search = query.get('search')?.trim().toLowerCase() ?? ''
  if (search) list = list.filter(tag => tag.name.toLowerCase().includes(search) || tag.description.toLowerCase().includes(search))
  const sort = query.get('sort')
  const order = query.get('order')
  if (sort === 'name') list = [...list].sort((left, right) => left.name.localeCompare(right.name))
  else if (sort === 'id') list = [...list].sort((left, right) => left.id - right.id)
  if (sort && (order === 'desc' || order === 'descending')) list = [...list].reverse()
  const total = list.length
  const take = Number(query.get('take') ?? 0)
  if (take > 0) {
    const skip = Number(query.get('skip') ?? 0)
    list = list.slice(skip, skip + take)
  }
  return route.fulfill({
    json: list,
    headers: {
      'X-Total-Count': String(total),
      'X-Abnormal-Count': '0',
      'X-Bad-Quality-Count': '0',
      'X-Stale-Count': '0',
      'X-Missing-Count': '0'
    }
  })
}

function alarmPage(url: URL) {
  const query = url.searchParams
  const offset = Number(query.get('offset') ?? 0)
  const limit = Number(query.get('limit') ?? 100)
  let list = alarms
  if (query.get('live') === 'true') {
    const state = query.get('state')
    if (state === 'unack') list = list.filter(alarm => alarm.ackTs == null && alarm.endTs == null)
    else if (state === 'acked') list = list.filter(alarm => alarm.ackTs != null && alarm.endTs == null)
    else if (state === 'rtnUnack') list = []
  } else {
    const from = query.get('from')
    const to = query.get('to')
    if (from || to) {
      list = list.filter(alarm => (!from || alarm.startTs >= Number(from)) && (!to || alarm.startTs <= Number(to)))
    }
  }
  const keyword = query.get('keyword')?.trim().toLowerCase()
  if (keyword) list = list.filter(alarm => alarm.message.toLowerCase().includes(keyword))
  const level = query.get('level')
  if (level) list = list.filter(alarm => alarm.level === level)
  if (query.get('simulated') === 'true') list = []
  return { items: list.slice(offset, offset + limit), total: list.length, offset, limit, capped: false }
}

function realtimeValues(url: URL) {
  const requested = (url.searchParams.get('tagIds') ?? '').split(',').map(Number).filter(id => Number.isFinite(id) && id > 0)
  const ids = requested.length ? requested : [TAG_ID_BASE, TAG_ID_BASE + 1]
  const ts = Date.now()
  return ids.map(tagId => ({
    tagId, value: 12.5 + (tagId % 10), quality: 'Good', ts, sourceTs: null, error: null, text: null, simulated: false
  }))
}

function freshnessValues(url: URL) {
  const requested = (url.searchParams.get('tagIds') ?? '').split(',').map(Number).filter(id => Number.isFinite(id) && id > 0)
  const ids = requested.length ? requested : [TAG_ID_BASE, TAG_ID_BASE + 1]
  return ids.map(tagId => ({ tagId, staleAfterMs: 60_000 }))
}

const healthPayload = {
  status: 'ok', environment: 'Acceptance', uptimeSeconds: 3600, hostUptimeSeconds: 7200,
  onlineDevices: 1, totalDevices: 1, configuredTags: TAG_COUNT, busBacklog: 0,
  disk: { freeGb: 64, totalGb: 128, root: 'D:' },
  storage: { historyBytes: 1024 * 1024, configDbBytes: 512 * 1024 },
  alarmNotifications: { sent: 0, failed: 0, pending: 0, finalFailed: 0, dropped: 0 },
  warnings: [], devices: []
}

async function handleApi(route: Route, state: HarnessState): Promise<void> {
  const request = route.request()
  const url = new URL(request.url())
  const pathname = url.pathname
  if (state.offline) return route.abort('internetdisconnected')
  if (pathname === '/api/protocols') return route.fulfill({ json: protocolCatalog })
  if (pathname === '/api/health') return route.fulfill({ json: healthPayload })
  if (pathname === '/api/control/requests') return route.fulfill({ json: [] })
  if (pathname === '/api/annunciators/status') return route.fulfill({ json: [] })
  if (pathname === '/api/annunciators') return route.fulfill({ json: [] })
  if (pathname === '/api/areas') return route.fulfill({ json: [{ id: 1, name: '一车间', description: '' }] })
  if (pathname === '/api/devices') return route.fulfill({ json: [device], headers: { 'X-Total-Count': '1' } })
  if (pathname === '/api/devices/acquisition') return route.fulfill({ json: [] })
  if (pathname === '/api/tags') return fulfillTags(route, url)
  if (pathname === '/api/tags/anomaly-summary') return route.fulfill({ json: [] })
  if (pathname === '/api/alarms') return route.fulfill({ json: [] })
  if (pathname === '/api/alarms/summary') {
    return route.fulfill({
      json: {
        unack: UNACK_COUNT, acked: ACKED_COUNT, rtnUnack: 0, shelved: 0, suppressed: 0, chattering: 0,
        shelvedRules: 0, outOfServiceRules: 0, flood: false
      }
    })
  }
  if (pathname === '/api/alarms/page') return route.fulfill({ json: alarmPage(url) })
  if (pathname === '/api/alarm-shelves') return route.fulfill({ json: [] })
  if (pathname === '/api/screens') return route.fulfill({ json: [screenSummary] })
  if (pathname === `/api/screens/${SCREEN_ID}`) return route.fulfill({ json: { ...screenSummary, document: screenDocument } })
  if (pathname === '/api/realtime') return route.fulfill({ json: realtimeValues(url) })
  if (pathname === '/api/realtime/freshness') return route.fulfill({ json: freshnessValues(url) })
  if (pathname === '/api/history') return route.fulfill({ json: history })
  if (pathname === '/api/license') return route.fulfill({ json: {} })
  state.unmocked.add(`${request.method()} ${pathname}`)
  return route.fulfill({ json: [] })
}

async function openApp(page: Page): Promise<AppHarness> {
  const state: HarnessState = { offline: false, unmocked: new Set<string>(), wsCalls: [] }
  await page.addInitScript(user => {
    localStorage.setItem('scada_token', 'acceptance-token')
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_locale', 'zh-CN')
    // 声音保持开启：不弹「报警声当前为静音」确认框，避免整页重载后遮挡断言；替身不会推送报警，不会真的出声。
    localStorage.setItem('scada_sound:admin', 'on')
  }, admin)
  await page.route('**/api/**', async route => { await handleApi(route, state) })
  await page.route(url => url.pathname === '/hubs/realtime/negotiate', route => route.fulfill({
    json: {
      negotiateVersion: 1, connectionId: 'acceptance', connectionToken: 'acceptance',
      availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }]
    }
  }))
  await page.routeWebSocket(/\/hubs\/realtime(?:\?|$)/, socket => {
    socket.onMessage(message => {
      for (const part of String(message).split('\x1e').filter(Boolean)) {
        let frame: { protocol?: string; type?: number; invocationId?: string; target?: string; arguments?: unknown[] }
        try { frame = JSON.parse(part) } catch { continue }
        if (frame.protocol) { socket.send('{}\x1e'); continue }
        if (frame.type === 1 && frame.invocationId) {
          const completion: Record<string, unknown> = { type: 3, invocationId: frame.invocationId }
          const tagIds = Array.isArray(frame.arguments?.[0]) ? frame.arguments![0] as number[] : []
          if (frame.target === 'Subscribe' || frame.target === 'Unsubscribe' || frame.target === 'Snapshot') {
            state.wsCalls.push({ target: frame.target, size: tagIds.length })
            // 与服务端一致：单次请求超过 500 个测点直接拒绝并返回明确错误。
            if (tagIds.length > 500) {
              completion.error = `realtime_${frame.target.toLowerCase()}_batch_too_large: 单次请求最多 500 个测点，本次请求 ${tagIds.length} 个`
              socket.send(`${JSON.stringify(completion)}\x1e`)
              continue
            }
          }
          if (frame.target === 'Snapshot') completion.result = []
          // 与服务端一致：Subscribe 返回实际允许订阅的测点。
          if (frame.target === 'Subscribe') completion.result = tagIds
          socket.send(`${JSON.stringify(completion)}\x1e`)
        }
      }
    })
  })
  return {
    state,
    async setOffline(offline: boolean) {
      state.offline = offline
      await page.evaluate(next => { window.dispatchEvent(new Event(next ? 'offline' : 'online')) }, offline)
    }
  }
}

async function pushRoute(page: Page, path: string): Promise<void> {
  await page.evaluate(path => {
    const root = document.querySelector('#app') as { __vue_app__?: { config: { globalProperties: { $router?: { push: (to: string) => Promise<unknown> } } } } } | null
    const router = root?.__vue_app__?.config.globalProperties.$router
    if (!router) throw new Error('router missing')
    return router.push(path)
  }, path)
}

async function diagnostics(page: Page): Promise<HubDiagnostics | null> {
  return page.evaluate(() => {
    const read = (window as unknown as { __scadaHubDiagnostics?: () => HubDiagnostics }).__scadaHubDiagnostics
    return read ? read() : null
  })
}

const alarmRows = (page: Page) => page.locator('[data-test="alarm-table-region"] .el-table__row')

async function tagsReady(page: Page): Promise<void> {
  await expect(page.locator('.page[data-presence="ready"]')).toBeVisible({ timeout: 30_000 })
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText(`共 ${TAG_COUNT} 条查询结果`, { timeout: 30_000 })
}

async function alarmsReady(page: Page): Promise<void> {
  await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'ready', { timeout: 30_000 })
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText(String(ALARM_COUNT), { timeout: 30_000 })
  await expect(alarmRows(page)).toHaveCount(100)
}

async function trendsReady(page: Page): Promise<void> {
  await expect(page.locator('.chart-wrap')).toHaveAttribute('data-presence', 'ready', { timeout: 30_000 })
  await expect(page.locator('[data-test="point-count"]')).toContainText(`${HISTORY_POINTS * 2} 点`, { timeout: 30_000 })
  await expect(page.locator('[data-test="trend-pixel-sampled"]')).toBeVisible()
}

async function screenReady(page: Page): Promise<void> {
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveAttribute('data-presence', 'ready', { timeout: 30_000 })
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'live', { timeout: 30_000 })
}

async function timedVisit(page: Page, path: string, ready: () => Promise<void>): Promise<number> {
  const started = Date.now()
  await pushRoute(page, path)
  await ready()
  return Date.now() - started
}

async function timedOperation(operation: () => Promise<void>): Promise<number> {
  const started = Date.now()
  await operation()
  return Date.now() - started
}

function summarize(values: number[]) {
  if (!values.length) return { avgMs: 0, p95Ms: 0, maxMs: 0, samples: 0 }
  const sorted = [...values].sort((left, right) => left - right)
  const pick = (ratio: number) => sorted[Math.min(sorted.length - 1, Math.floor(ratio * sorted.length))]
  return {
    avgMs: Math.round(sorted.reduce((sum, value) => sum + value, 0) / sorted.length),
    p95Ms: pick(0.95),
    maxMs: sorted[sorted.length - 1],
    samples: sorted.length
  }
}

let server: Server
let baseUrl = ''

test.beforeAll(async () => {
  if (!existsSync(join(DIST, 'index.html'))) throw new Error('web/dist 缺失：请先运行 npm run build 再执行评审项 30 验收用例')
  const mime: Record<string, string> = {
    '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
    '.json': 'application/json', '.webmanifest': 'application/manifest+json', '.svg': 'image/svg+xml', '.png': 'image/png',
    '.ico': 'image/x-icon', '.woff2': 'font/woff2', '.woff': 'font/woff', '.map': 'application/json', '.txt': 'text/plain; charset=utf-8'
  }
  server = createServer((request, response) => {
    try {
      const pathname = decodeURIComponent(new URL(request.url ?? '/', 'http://127.0.0.1').pathname)
      const candidate = resolve(DIST, pathname.replace(/^\/+/, ''))
      const allowed = candidate === DIST || candidate.startsWith(DIST + sep)
      const file = allowed && existsSync(candidate) && statSync(candidate).isFile() ? candidate : join(DIST, 'index.html')
      response.setHeader('Content-Type', mime[extname(file)] ?? 'application/octet-stream')
      response.setHeader('Cache-Control', 'no-cache')
      response.end(readFileSync(file))
    } catch {
      response.statusCode = 500
      response.end('static error')
    }
  })
  await new Promise<void>(done => server.listen(0, '127.0.0.1', () => done()))
  baseUrl = `http://127.0.0.1:${(server.address() as AddressInfo).port}`
})

test.afterAll(async () => {
  if (server) await new Promise<void>(done => server.close(() => done()))
})

test('site-scale pages handle 20 rounds of switching and offline reconnects, then release subscriptions', async ({ page }, testInfo) => {
  test.setTimeout(600_000)
  const harness = await openApp(page)
  const cdp = await page.context().newCDPSession(page).catch(() => null)
  await cdp?.send('Performance.enable').catch(() => undefined)
  const heapMb = async (): Promise<number | null> => {
    if (cdp) {
      try {
        const { metrics } = await cdp.send('Performance.getMetrics') as { metrics: { name: string; value: number }[] }
        const used = metrics.find(metric => metric.name === 'JSHeapUsedSize')?.value
        if (used != null) return Math.round((used / 1048576) * 10) / 10
      } catch { /* 退回 performance.memory */ }
    }
    return page.evaluate(() => {
      const memory = (performance as unknown as { memory?: { usedJSHeapSize?: number } }).memory
      return memory?.usedJSHeapSize != null ? Math.round((memory.usedJSHeapSize / 1048576) * 10) / 10 : null
    })
  }

  const metrics = {
    firstScreenMs: { alarms: [] as number[], trends: [] as number[], screen: [] as number[], tags: [] as number[] },
    reconnectMs: [] as number[],
    operationMs: { tagSearch: [] as number[], alarmUnackFilter: [] as number[] },
    memoryMb: [] as number[],
    virtualRowsMax: 0,
    subscriptions: [] as { round: number; tagSubscriptionCount: number; serverSubscribedCount: number; tagRefTotal: number; hasConnection: boolean; eventHandlerCount: number }[]
  }

  // 首屏冷启动：直接整页打开报警列表，后续轮次全部走应用内切页。
  const coldStart = Date.now()
  await page.goto(`${baseUrl}/alarms`)
  await alarmsReady(page)
  metrics.firstScreenMs.alarms.push(Date.now() - coldStart)
  await expect.poll(async () => (await diagnostics(page))?.state, { timeout: 15_000 }).toBe('connected')

  const tagSearch = page.locator('input[placeholder="搜索测点名称/描述"]')
  for (let round = 0; round < ROUNDS; round++) {
    if (round > 0) metrics.firstScreenMs.alarms.push(await timedVisit(page, '/alarms', () => alarmsReady(page)))

    // 操作延迟：切换报警状态筛选到「未确认」再切回全部活动
    metrics.operationMs.alarmUnackFilter.push(await timedOperation(async () => {
      await page.locator('[data-test="filter-unack"]').click()
      await expect(page.locator('[data-test="alarm-result-count"]')).toContainText(String(UNACK_COUNT))
      await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'ready')
    }))
    await page.locator('[data-test="filter-active"]').click()
    await expect(page.locator('[data-test="alarm-result-count"]')).toContainText(String(ALARM_COUNT))
    await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'ready')

    // 断网：已加载数据保留并显示失联；恢复联网后无需刷新自动回到就绪
    await harness.setOffline(true)
    await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'disconnected')
    await expect(alarmRows(page)).toHaveCount(100)
    const reconnectStart = Date.now()
    await harness.setOffline(false)
    await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'ready')
    await expect(alarmRows(page)).toHaveCount(100)
    metrics.reconnectMs.push(Date.now() - reconnectStart)

    // 趋势：8000 点按容器像素宽度降采样
    metrics.firstScreenMs.trends.push(await timedVisit(page, TRENDS_PATH, () => trendsReady(page)))

    // 画面：订阅 1 个测点
    metrics.firstScreenMs.screen.push(await timedVisit(page, `/screens/${SCREEN_ID}`, () => screenReady(page)))
    await expect.poll(async () => (await diagnostics(page))?.tagSubscriptionCount, { timeout: 5_000 }).toBe(1)
    await expect.poll(async () => (await diagnostics(page))?.serverSubscribedCount, { timeout: 5_000 }).toBe(1)

    // 测点表：离开画面即卸载，订阅随之回收；200 行/页走可视区渲染
    metrics.firstScreenMs.tags.push(await timedVisit(page, '/config/tags', () => tagsReady(page)))
    if (round === 0) await switchTagPageSize(page, 200)
    const table = page.locator('[data-test="tags-table"]')
    await expect(table).toHaveAttribute('aria-rowcount', '200')
    const virtualRows = await page.locator('[data-test="tags-table"] .tags-virtual-row').count()
    expect(virtualRows).toBeGreaterThan(0)
    expect(virtualRows).toBeLessThan(60)
    metrics.virtualRowsMax = Math.max(metrics.virtualRowsMax, virtualRows)

    // 操作延迟：输入测点号并查询
    metrics.operationMs.tagSearch.push(await timedOperation(async () => {
      await tagSearch.fill('PT-01234')
      await page.locator('[data-test="tag-query"]').click()
      await expect(page.locator('[data-test="tag-result-count"]')).toHaveText('共 1 条查询结果')
    }))

    await expect.poll(async () => (await diagnostics(page))?.tagSubscriptionCount, { timeout: 5_000 }).toBe(0)
    await expect.poll(async () => (await diagnostics(page))?.serverSubscribedCount, { timeout: 5_000 }).toBe(0)
    const diag = await diagnostics(page)
    expect(diag, '页面应暴露 window.__scadaHubDiagnostics').not.toBeNull()
    expect(diag!.hasConnection).toBe(true)
    expect(diag!.tagRefTotal).toBe(0)
    // 分批参数与订阅进度可通过诊断入口查看。
    expect(diag!.batchConfig).toEqual({
      subscribeBatchSize: 500, snapshotBatchSize: 500, snapshotMaxParallel: 2, batchTimeoutMs: 5000, maxRetries: 3
    })
    expect(diag!.subscriptionProgress.phase).toBe('completed')
    expect(diag!.subscriptionProgress.completed).toBe(diag!.subscriptionProgress.total)
    expect(diag!.subscriptionProgress.completedBatches).toBe(diag!.subscriptionProgress.totalBatches)
    expect(diag!.subscriptionProgress.percent).toBe(100)
    expect(diag!.subscriptionProgress.lastError).toBeNull()
    expect(diag!.subscriptionProgress.snapshot.active).toBe(false)
    metrics.subscriptions.push({
      round: round + 1,
      tagSubscriptionCount: diag!.tagSubscriptionCount,
      serverSubscribedCount: diag!.serverSubscribedCount,
      tagRefTotal: diag!.tagRefTotal,
      hasConnection: diag!.hasConnection,
      eventHandlerCount: diag!.eventHandlerCount
    })

    const mb = await heapMb()
    if (mb != null) metrics.memoryMb.push(mb)
  }

  const report = {
    scenario: '评审项 30 Web 前端：现场规模点表 + 20 轮页面切换 + 20 次断网重连',
    generatedAt: new Date().toISOString(),
    data: { tags: TAG_COUNT, alarms: ALARM_COUNT, historyPointsPerTag: HISTORY_POINTS, rounds: ROUNDS },
    summary: {
      firstScreenMs: {
        alarms: summarize(metrics.firstScreenMs.alarms),
        trends: summarize(metrics.firstScreenMs.trends),
        screen: summarize(metrics.firstScreenMs.screen),
        tags: summarize(metrics.firstScreenMs.tags)
      },
      reconnectMs: summarize(metrics.reconnectMs),
      operationMs: {
        tagSearch: summarize(metrics.operationMs.tagSearch),
        alarmUnackFilter: summarize(metrics.operationMs.alarmUnackFilter)
      },
      memoryMb: metrics.memoryMb.length
        ? { min: Math.min(...metrics.memoryMb), max: Math.max(...metrics.memoryMb), last: metrics.memoryMb[metrics.memoryMb.length - 1] }
        : null,
      virtualRowsMax: metrics.virtualRowsMax,
      subscriptionsReleasedEveryRound: metrics.subscriptions.every(item => item.tagSubscriptionCount === 0 && item.serverSubscribedCount === 0 && item.tagRefTotal === 0)
    },
    ...metrics,
    unmockedEndpoints: [...harness.state.unmocked]
  }

  const outDir = resolve(DIST, '..', 'test-results')
  mkdirSync(outDir, { recursive: true })
  writeFileSync(join(outDir, 'web-weak-network-metrics.json'), JSON.stringify(report, null, 2))
  await testInfo.attach('web-weak-network-metrics.json', { body: JSON.stringify(report, null, 2), contentType: 'application/json' })

  expect(metrics.firstScreenMs.alarms).toHaveLength(ROUNDS)
  expect(metrics.firstScreenMs.trends).toHaveLength(ROUNDS)
  expect(metrics.firstScreenMs.screen).toHaveLength(ROUNDS)
  expect(metrics.firstScreenMs.tags).toHaveLength(ROUNDS)
  expect(metrics.reconnectMs).toHaveLength(ROUNDS)
  expect(metrics.subscriptions).toHaveLength(ROUNDS)
  expect(report.summary.subscriptionsReleasedEveryRound).toBe(true)
  // 页面切换与断网重连期间所有 SignalR 订阅/快照请求都不超过单批上限。
  const subscribeFrames = harness.state.wsCalls.filter(call => call.target === 'Subscribe')
  expect(subscribeFrames.length).toBeGreaterThan(0)
  expect(harness.state.wsCalls.every(call => call.size <= 500)).toBe(true)
})

test('weak network keeps unsubmitted drafts and applied filters, and restores them after reconnect and reload', async ({ page }) => {
  test.setTimeout(120_000)
  const harness = await openApp(page)
  await page.goto(`${baseUrl}/config/tags`)
  await tagsReady(page)

  // 测点表：未点「查询」的输入按路由写入 sessionStorage 草稿
  const tagSearch = page.locator('input[placeholder="搜索测点名称/描述"]')
  const draftKey = 'scada_catalog_draft:/config/tags'
  await tagSearch.fill('PT-01234')
  await expect(page.locator('[data-test="tag-query-pending"]')).toBeVisible()
  await expect.poll(() => page.evaluate(key => sessionStorage.getItem(key), draftKey)).toContain('PT-01234')

  // 断网：已加载数据保留并标记失联，未提交的输入与草稿不丢
  await harness.setOffline(true)
  await expect(page.locator('.page')).toHaveAttribute('data-presence', 'disconnected')
  await expect(tagSearch).toHaveValue('PT-01234')
  await expect(page.locator('[data-test="tag-query-pending"]')).toBeVisible()
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText(`共 ${TAG_COUNT} 条查询结果`)

  // 断网期间点查询：筛选条件写进地址栏，请求失败但输入内容保留
  await page.locator('[data-test="tag-query"]').click()
  await expect(page).toHaveURL(/search=PT-01234/)
  await expect(tagSearch).toHaveValue('PT-01234')
  await expect(page.locator('.page')).toHaveAttribute('data-presence', 'disconnected')

  // 恢复联网：自动补拉当前筛选，输入条件仍在
  await harness.setOffline(false)
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText('共 1 条查询结果')
  await expect(tagSearch).toHaveValue('PT-01234')
  await expect(page.locator('.page')).toHaveAttribute('data-presence', 'ready')

  // 整页刷新：已应用的筛选条件从地址栏恢复
  await page.reload()
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText('共 1 条查询结果')
  await expect(tagSearch).toHaveValue('PT-01234')

  // 清空筛选后只输入不提交，再整页刷新：草稿从 sessionStorage 恢复，地址栏保持干净
  await page.locator('[data-test="tag-reset-filters"]').click()
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText(`共 ${TAG_COUNT} 条查询结果`)
  await tagSearch.fill('PT-05678')
  await expect(page.locator('[data-test="tag-query-pending"]')).toBeVisible()
  await page.reload()
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText(`共 ${TAG_COUNT} 条查询结果`)
  await expect(tagSearch).toHaveValue('PT-05678')
  await expect(page.locator('[data-test="tag-query-pending"]')).toBeVisible()
  expect(new URL(page.url()).searchParams.get('search')).toBeNull()

  // 报警列表：断网时输入筛选条件，重连后条件与结果都保留
  await pushRoute(page, '/alarms')
  await alarmsReady(page)
  await harness.setOffline(true)
  await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'disconnected')
  const alarmKeyword = page.locator('[data-test="alarm-keyword"]')
  await alarmKeyword.fill('#00077')
  await expect(page).toHaveURL(/keyword=%2300077/)
  await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'error')
  await expect(alarmKeyword).toHaveValue('#00077')

  await harness.setOffline(false)
  await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'ready')
  await expect(alarmKeyword).toHaveValue('#00077')
  await expect(alarmRows(page)).toHaveCount(1)
  await expect(page).toHaveURL(/keyword=%2300077/)

  // 整页刷新：筛选条件从地址栏恢复并继续生效
  await page.reload()
  await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'ready')
  await expect(alarmKeyword).toHaveValue('#00077')
  await expect(alarmRows(page)).toHaveCount(1)
})

async function switchTagPageSize(page: Page, size: number): Promise<void> {
  const pager = page.locator('[data-test="tag-pagination"]')
  await pager.locator('.el-select').click()
  await page.getByRole('option', { name: new RegExp(`^${size}\\s*条/页$`) }).click()
  await expect(page.locator('[data-test="tags-table"]')).toHaveAttribute('aria-rowcount', String(size))
  await expect(page.locator('[data-test="tags-table"] .tags-virtual-row').first()).toBeVisible()
}