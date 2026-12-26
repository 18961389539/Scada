import { test, expect as baseExpect, type Page, type Route, type WebSocketRoute } from '@playwright/test'
import { createServer, type Server } from 'node:http'
import { existsSync, mkdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { extname, join, resolve, sep } from 'node:path'
import { fileURLToPath } from 'node:url'
import type { AddressInfo } from 'node:net'
import type { HubDiagnostics } from '../src/realtime/hub'

// B7-T6 HMI 大数据量与弱网体验验收：50,000 测点测点表 + 100,000 行原始记录虚拟滚动 +
// 30 秒断网自动恢复（订阅/快照）+ 断线期间危险控制禁止提交 + 过期/质量/缺口明显标识。
// 使用构建产物 + 内存 API / SignalR 替身，不依赖后端进程。
const expect = baseExpect.configure({ timeout: 20_000 })

const DIST = fileURLToPath(new URL('../dist', import.meta.url))
const TAG_COUNT = 50_000
const ALARM_COUNT = 100_000
const RAW_ROWS = 100_000
const RAW_PAGE = 5_000
const TAG_ID_BASE = 910000
const SCREEN_ID = 930010
const HISTORY_TO = Date.parse('2026-12-20T10:00:00+08:00')
const HISTORY_FROM = HISTORY_TO - 3600_000
const TRENDS_PATH = `/trends?tagIds=${TAG_ID_BASE},${TAG_ID_BASE + 1}&from=${HISTORY_FROM}&to=${HISTORY_TO}`
const OFFLINE_MS = 30_000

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
  kind: 'Physical', areaId: 1, area: 'HoldingRegister', address: index % 65536, dataType: 'Float',
  description: `现场规模测点 ${index + 1}`, scale: 1, offset: 0, writable: index < 10, archiveMode: 'None',
  deadband: 0, archivePeriodSec: 600, dbNumber: 1, bitOffset: 0, nodeId: '', unit: '℃'
}))

const history = (url: URL) => {
  const from = Number(url.searchParams.get('from') ?? HISTORY_FROM)
  const to = Number(url.searchParams.get('to') ?? HISTORY_TO)
  const series = [TAG_ID_BASE, TAG_ID_BASE + 1].map((tagId, tagIndex) => ({
    tagId,
    points: Array.from({ length: 200 }, (_, index) => ({
      ts: from + Math.round((to - from) * index / 199),
      value: Math.sin((index + tagIndex * 11) / 17) * 40 + 50 + tagIndex * 5,
      quality: index === 50 && tagIndex === 0 ? 'Uncertain' : 'Good',
      simulated: false
    }))
  }))
  return {
    resolution: 'Raw', downsampled: true, pointLimit: 400, series,
    gaps: [{ tagId: TAG_ID_BASE, from: from + 20 * 60_000, to: from + 25 * 60_000, kind: 'Disconnected', rangeConfidence: 'Exact', recoveryStatus: 'None', detail: '现场设备失联缺口（验收样本）' }],
    holds: []
  }
}

function rawRowsPage(url: URL) {
  const from = Number(url.searchParams.get('from') ?? HISTORY_FROM)
  const limit = Math.min(RAW_PAGE, Math.max(1, Number(url.searchParams.get('limit') ?? RAW_PAGE)))
  const cursor = url.searchParams.get('cursor')
  const offset = cursor?.startsWith('off:') ? Number(cursor.slice(4)) : 0
  const start = Number.isFinite(offset) && offset >= 0 ? offset : 0
  const end = Math.min(RAW_ROWS, start + limit)
  const items = Array.from({ length: Math.max(0, end - start) }, (_, i) => {
    const index = start + i
    const tagId = index % 2 === 0 ? TAG_ID_BASE : TAG_ID_BASE + 1
    const ordinal = Math.floor(index / 2)
    return {
      tagId, ts: from + ordinal * 30, value: Math.sin(ordinal / 31) * 20 + 50,
      quality: ordinal % 50000 === 25000 ? 'Uncertain' : 'Good', text: null, simulated: ordinal % 4999 === 0
    }
  })
  const hasMore = end < RAW_ROWS
  return { items, nextCursor: hasMore ? `off:${end}` : null, hasMore, limit, total: RAW_ROWS }
}

const screenSummary = {
  id: SCREEN_ID, name: '大数据量验收画面', revision: 1, publishedRevision: 1, hasDraftChanges: false,
  updatedTs: HISTORY_TO, updatedBy: 'admin'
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
  wsCalls: { target: string; size: number; at: number }[]
  sockets: Set<WebSocketRoute>
  socketsOpened: number
  commandCalls: number
  historyRequests: URL[]
  alarmTotal: number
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
  const sort = query.get('sort'), order = query.get('order')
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
    headers: { 'X-Total-Count': String(total), 'X-Abnormal-Count': '0', 'X-Bad-Quality-Count': '0', 'X-Stale-Count': '0', 'X-Missing-Count': '0' }
  })
}

const alarmAt = (index: number) => ({
  id: 700000 + index, tagId: TAG_ID_BASE + (index % 100), deviceId: 901, ruleId: 1,
  level: index % 11 === 0 ? 'Critical' : index % 3 === 0 ? 'Warning' : 'Info',
  value: 12.5 + (index % 100) / 10, startTs: HISTORY_TO - index * 1000, endTs: null,
  ackUser: index % 4 === 3 ? 'operator' : null, ackTs: index % 4 === 3 ? HISTORY_TO + 1000 : null,
  message: `压力越限 #${String(index).padStart(6, '0')}`, state: index % 4 === 3 ? 'Acked' : 'Unack'
})

function alarmPage(url: URL) {
  const query = url.searchParams
  const offset = Number(query.get('offset') ?? 0)
  const limit = Math.min(500, Number(query.get('limit') ?? 100))
  const start = Math.max(0, Math.min(ALARM_COUNT, offset))
  const end = Math.min(ALARM_COUNT, start + limit)
  return { items: Array.from({ length: end - start }, (_, i) => alarmAt(start + i)), total: ALARM_COUNT, offset, limit, capped: false }
}

function realtimeValues(url: URL) {
  const requested = (url.searchParams.get('tagIds') ?? '').split(',').map(Number).filter(id => Number.isFinite(id) && id > 0)
  const ids = requested.length ? requested : [TAG_ID_BASE, TAG_ID_BASE + 1]
  const ts = Date.now()
  return ids.map(tagId => ({ tagId, value: 12.5 + (tagId % 10), quality: 'Good', ts, sourceTs: null, error: null, text: null, simulated: false }))
}

async function handleApi(route: Route, state: HarnessState): Promise<void> {
  const request = route.request()
  const url = new URL(request.url())
  const pathname = url.pathname
  if (state.offline) return route.abort('internetdisconnected')
  if (pathname === '/api/auth/site-info') return route.fulfill({ json: { siteName: '验收站点', demoMode: false } })
  if (pathname === '/api/auth/me') return route.fulfill({ json: admin })
  if (pathname === '/api/protocols') return route.fulfill({ json: protocolCatalog })
  if (pathname === '/api/health') return route.fulfill({ json: { status: 'ok', warnings: [], devices: [] } })
  if (pathname === '/api/areas') return route.fulfill({ json: [{ id: 1, name: '一车间', description: '' }] })
  if (pathname === '/api/devices') return route.fulfill({ json: [device], headers: { 'X-Total-Count': '1' } })
  if (pathname === '/api/devices/acquisition') return route.fulfill({ json: [] })
  if (pathname === '/api/tags') return fulfillTags(route, url)
  if (pathname === '/api/tags/anomaly-summary') return route.fulfill({ json: [] })
  if (pathname === '/api/alarms/page') return route.fulfill({ json: alarmPage(url) })
  if (pathname === '/api/alarms') return route.fulfill({ json: [] })
  if (pathname === '/api/alarms/summary') {
    return route.fulfill({ json: { unack: Math.floor(ALARM_COUNT * 3 / 4), acked: Math.floor(ALARM_COUNT / 4), rtnUnack: 0, shelved: 0, suppressed: 0, chattering: 0, shelvedRules: 0, outOfServiceRules: 0, flood: false } })
  }
  if (pathname === '/api/alarm-shelves') return route.fulfill({ json: [] })
  if (pathname === '/api/history') { state.historyRequests.push(url); return route.fulfill({ json: history(url) }) }
  if (pathname === '/api/history/rows') return route.fulfill({ json: rawRowsPage(url) })
  if (pathname === '/api/history/analysis') return route.fulfill({ json: { tags: [], gaps: [], holds: [] } })
  if (pathname === '/api/realtime') return route.fulfill({ json: realtimeValues(url) })
  if (pathname === '/api/realtime/freshness') return route.fulfill({ json: [TAG_ID_BASE, TAG_ID_BASE + 1].map(tagId => ({ tagId, staleAfterMs: 60_000 })) })
  if (pathname === '/api/screens') return route.fulfill({ json: [screenSummary] })
  if (pathname === `/api/screens/${SCREEN_ID}`) return route.fulfill({ json: { ...screenSummary, document: screenDocument } })
  if (pathname === '/api/control/lockouts' || pathname === '/api/control/points' || pathname === '/api/control/requests') return route.fulfill({ json: [] })
  if (pathname === '/api/control/modes') return route.fulfill({ json: [] })
  if (pathname === '/api/control/check') return route.fulfill({ json: { tagId: TAG_ID_BASE, tagName: 'PT-00001', current: 12.5, refusals: [], requireConfirm: false, dualApproval: false, limitMin: null, limitMax: null, maxStep: null, feedback: null, mode: 'Remote', lockouts: [] } })
  if (pathname === '/api/commands') {
    state.commandCalls++
    return route.fulfill({ json: { success: true, message: 'ok', readBack: 42, commandId: 'cmd-acceptance' } })
  }
  if (pathname === '/api/license') return route.fulfill({ json: {} })
  if (pathname === '/api/annunciators/status' || pathname === '/api/annunciators') return route.fulfill({ json: [] })
  state.unmocked.add(`${request.method()} ${pathname}`)
  return route.fulfill({ json: [] })
}

interface AppHarness {
  state: HarnessState
  setOffline(offline: boolean): Promise<void>
}

async function openApp(page: Page, pageSize500 = false): Promise<AppHarness> {
  const state: HarnessState = { offline: false, unmocked: new Set(), wsCalls: [], sockets: new Set(), socketsOpened: 0, commandCalls: 0, historyRequests: [], alarmTotal: ALARM_COUNT }
  await page.addInitScript(({ user, size }: { user: typeof admin; size: boolean }) => {
    localStorage.setItem('scada_token', 'acceptance-token')
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_locale', 'zh-CN')
    localStorage.setItem('scada_sound:admin', 'on')
    if (size) {
      localStorage.setItem('scada_last_admin:tag-page-size', '500')
      localStorage.setItem('scada_last_admin:alarms-live-page-size', '500')
    }
  }, { user: admin, size: pageSize500 })
  await page.route('**/api/**', async route => { await handleApi(route, state) })
  await page.route(url => url.pathname === '/hubs/realtime/negotiate', route => state.offline
    ? route.fulfill({ status: 503, json: { message: 'offline' } })
    : route.fulfill({ json: { negotiateVersion: 1, connectionId: 'acceptance', connectionToken: 'acceptance', availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }] } }))
  await page.routeWebSocket(/\/hubs\/realtime(?:\?|$)/, socket => {
    if (state.offline) { void socket.close(); return }
    state.sockets.add(socket); state.socketsOpened++
    socket.onClose(() => { state.sockets.delete(socket) })
    socket.onMessage(message => {
      for (const part of String(message).split('\x1e').filter(Boolean)) {
        let frame: { protocol?: string; type?: number; invocationId?: string; target?: string; arguments?: unknown[] }
        try { frame = JSON.parse(part) } catch { continue }
        if (frame.protocol) { socket.send('{}\x1e'); continue }
        if (frame.type !== 1 || !frame.invocationId) continue
        const completion: Record<string, unknown> = { type: 3, invocationId: frame.invocationId }
        const ids = Array.isArray(frame.arguments?.[0]) ? frame.arguments![0] as number[] : []
        if (frame.target === 'Subscribe' || frame.target === 'Unsubscribe' || frame.target === 'Snapshot') {
          state.wsCalls.push({ target: frame.target, size: ids.length, at: Date.now() })
          if (ids.length > 500) { completion.error = `realtime_batch_too_large: ${ids.length}`; socket.send(`${JSON.stringify(completion)}\x1e`); continue }
        }
        if (frame.target === 'Snapshot') completion.result = ids.map(tagId => ({ tagId, value: 12.5 + (tagId % 10), quality: 'Good', ts: Date.now(), sourceTs: null, simulated: false }))
        if (frame.target === 'Subscribe') completion.result = ids
        socket.send(`${JSON.stringify(completion)}\x1e`)
      }
    })
  })
  return {
    state,
    async setOffline(offline: boolean) {
      state.offline = offline
      if (offline) {
        const sockets = [...state.sockets]
        state.sockets.clear()
        for (const socket of sockets) await socket.close().catch(() => undefined)
      }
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

function summarize(values: number[]) {
  if (!values.length) return { avgMs: 0, p95Ms: 0, maxMs: 0, samples: 0 }
  const sorted = [...values].sort((a, b) => a - b)
  const pick = (ratio: number) => sorted[Math.min(sorted.length - 1, Math.floor(ratio * sorted.length))]
  return { avgMs: Math.round(sorted.reduce((a, b) => a + b, 0) / sorted.length), p95Ms: pick(0.95), maxMs: sorted[sorted.length - 1], samples: sorted.length }
}

let server: Server
let baseUrl = ''
const metricsFile = resolve(process.cwd(), 'test-results', 'hmi-big-data-weak-network-metrics.json')
const metrics: Record<string, unknown> = { generatedAt: new Date().toISOString(), scale: { tags: TAG_COUNT, alarms: ALARM_COUNT, rawRows: RAW_ROWS }, offlineMs: OFFLINE_MS }

test.beforeAll(async () => {
  if (!existsSync(join(DIST, 'index.html'))) throw new Error('web/dist 缺失：请先执行 npm run build')
  const mime: Record<string, string> = {
    '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
    '.json': 'application/json', '.webmanifest': 'application/manifest+json', '.svg': 'image/svg+xml', '.png': 'image/png',
    '.ico': 'image/x-icon', '.woff2': 'font/woff2', '.woff': 'font/woff', '.txt': 'text/plain; charset=utf-8'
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
    } catch { response.statusCode = 500; response.end('static error') }
  })
  await new Promise<void>(done => server.listen(0, '127.0.0.1', () => done()))
  baseUrl = `http://127.0.0.1:${(server.address() as AddressInfo).port}`
})

test.afterAll(async () => {
  if (server) await new Promise<void>(done => server.close(() => done()))
  mkdirSync(resolve(process.cwd(), 'test-results'), { recursive: true })
  writeFileSync(metricsFile, JSON.stringify(metrics, null, 2))
})

test('50k tags page opens with virtual rows and 100k raw rows scroll smoothly with server downsampling', async ({ page }) => {
  test.setTimeout(180_000)
  const harness = await openApp(page, true)
  await page.goto(`${baseUrl}/config/tags`)
  const openStarted = Date.now()
  await expect(page.locator('.page[data-presence="ready"]')).toBeVisible({ timeout: 30_000 })
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText(`共 ${TAG_COUNT} 条查询结果`, { timeout: 30_000 })
  const tagsTable = page.locator('[data-test="tags-table"]')
  await expect(tagsTable).toHaveAttribute('aria-rowcount', '500')
  const tagsVirtualRows = await tagsTable.locator('.tags-virtual-row').count()
  expect(tagsVirtualRows).toBeGreaterThan(0)
  expect(tagsVirtualRows).toBeLessThan(60)
  const tagsOpenMs = Date.now() - openStarted
  expect(tagsOpenMs).toBeLessThan(20_000)

  // 报警表：100,000 条总量下每页 500 行走虚拟滚动，DOM 只渲染视口附近几十行。
  await pushRoute(page, '/alarms')
  const alarmTable = page.locator('[data-test="alarm-table-region"]')
  await expect(alarmTable).toHaveAttribute('data-presence', 'ready', { timeout: 30_000 })
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText(String(ALARM_COUNT), { timeout: 30_000 })
  const alarmVirtual = page.locator('[data-test="alarm-virtual-table"]')
  await expect(alarmVirtual).toHaveAttribute('aria-rowcount', '500')
  const alarmRenderedBefore = await alarmVirtual.locator('.alarm-virtual-row').count()
  expect(alarmRenderedBefore).toBeGreaterThan(0)
  expect(alarmRenderedBefore).toBeLessThan(60)
  await alarmVirtual.evaluate(el => { el.scrollTop = el.scrollHeight / 2; el.dispatchEvent(new Event('scroll')) })
  await expect.poll(async () => alarmVirtual.locator('.alarm-virtual-row').count()).toBeLessThan(60)
  const alarmRenderedAfter = await alarmVirtual.locator('.alarm-virtual-row').count()
  expect(alarmRenderedAfter).toBeGreaterThan(0)

  // 趋势：服务端降采样（请求携带 pixelWidth，响应 downsampled=true）+ 质量异常/缺口明显标识。
  await pushRoute(page, TRENDS_PATH)
  await expect(page.locator('[data-test="trend-source"]')).toContainText('抽稀', { timeout: 30_000 })
  await expect(page.locator('[data-test="point-count"]')).toContainText('400 点')
  await expect(page.locator('[data-test="trend-gap-layer"]')).toBeVisible()
  await expect(page.locator('[data-test="gap-legend-Disconnected"]')).toBeVisible()
  await expect(page.locator('[data-test="trend-quality-legend"]')).toBeVisible()
  const historyRequest = harness.state.historyRequests.find(item => item.searchParams.get('tagIds')?.includes(String(TAG_ID_BASE)))
  expect(historyRequest).toBeTruthy()
  expect(Number(historyRequest!.searchParams.get('pixelWidth'))).toBeGreaterThan(0)

  // 100,000 行原始记录表：游标分页 20 页 × 5,000 行追加，DOM 只保留视口附近几十行。
  await page.locator('[data-test="raw-open-range"]').click()
  const rawTable = page.locator('[data-test="raw-virtual-table"]')
  await expect(rawTable).toHaveAttribute('aria-rowcount', String(RAW_PAGE), { timeout: 20_000 })
  for (let pageNo = 2; pageNo <= RAW_ROWS / RAW_PAGE; pageNo++) {
    await rawTable.evaluate(el => { el.scrollTop = el.scrollHeight; el.dispatchEvent(new Event('scroll')) })
    await expect.poll(async () => Number(await rawTable.getAttribute('aria-rowcount')), { timeout: 15_000 }).toBe(pageNo * RAW_PAGE)
  }
  await expect(page.locator('[data-test="raw-loaded-count"]')).toContainText(String(RAW_ROWS))
  await expect(rawTable).toHaveAttribute('aria-rowcount', String(RAW_ROWS))
  const rawRenderedRows = await rawTable.locator('.raw-virtual-row').count()
  expect(rawRenderedRows).toBeGreaterThan(0)
  expect(rawRenderedRows).toBeLessThan(60)

  const frameDeltas = await rawTable.evaluate(async (el) => {
    const deltas: number[] = []
    let previous = performance.now()
    for (let frame = 0; frame < 70; frame++) {
      await new Promise<void>(resolve => requestAnimationFrame(() => resolve()))
      const now = performance.now()
      deltas.push(now - previous)
      previous = now
      el.scrollTop = ((frame * 7919) % 100_000) * 28
      el.dispatchEvent(new Event('scroll'))
    }
    return deltas.slice(2)
  })
  const scrollStats = summarize(frameDeltas)
  expect(scrollStats.p95Ms).toBeLessThan(100)
  metrics.tagPage = { openMs: tagsOpenMs, renderedRows: tagsVirtualRows, total: TAG_COUNT }
  metrics.alarmTable = { total: ALARM_COUNT, pageRows: 500, renderedRows: Math.max(alarmRenderedBefore, alarmRenderedAfter), virtual: true }
  metrics.rawTable = { rows: RAW_ROWS, renderedRows: rawRenderedRows, pages: RAW_ROWS / RAW_PAGE, scrollFrame: scrollStats }
  console.log(`[B7] tags open ${tagsOpenMs}ms rows=${tagsVirtualRows}/${TAG_COUNT}; alarm total=${ALARM_COUNT} page=500 rendered=${alarmRenderedBefore}/${alarmRenderedAfter}; raw rows=${RAW_ROWS} rendered=${rawRenderedRows} scrollP95=${scrollStats.p95Ms}ms`)
})

test('30s offline automatically restores subscriptions and snapshot, blocks hazardous controls, and bounded memory across reconnects', async ({ page }) => {
  test.setTimeout(240_000)
  const harness = await openApp(page)
  const cdp = await page.context().newCDPSession(page).catch(() => null)
  await cdp?.send('Performance.enable').catch(() => undefined)
  await cdp?.send('HeapProfiler.enable').catch(() => undefined)
  const heapMb = async (): Promise<number | null> => {
    if (!cdp) return null
    try {
      await cdp.send('HeapProfiler.collectGarbage')
      const { metrics: perf } = await cdp.send('Performance.getMetrics') as { metrics: { name: string; value: number }[] }
      const used = perf.find(metric => metric.name === 'JSHeapUsedSize')?.value
      return used == null ? null : Math.round((used / 1048576) * 10) / 10
    } catch { return null }
  }

  await page.goto(`${baseUrl}/screens/${SCREEN_ID}`)
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveAttribute('data-presence', 'ready', { timeout: 30_000 })
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'live', { timeout: 30_000 })
  await expect.poll(async () => (await diagnostics(page))?.serverSubscribedCount, { timeout: 10_000 }).toBe(1)
  const snapshotsBefore = harness.state.wsCalls.filter(call => call.target === 'Snapshot').length

  // 断网 30 秒：页面保留数据但明确显示失联/过期，并自动禁止危险控制。
  await harness.setOffline(true)
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveAttribute('data-presence', 'disconnected')
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'disconnected')
  await expect(page.locator('[data-test="runtime-control-blocked"]')).toBeVisible()
  await expect(page.locator('[data-test="runtime-control-link-blocked"]')).toBeVisible()
  const offlineStarted = Date.now()
  await page.waitForTimeout(OFFLINE_MS)
  expect(Date.now() - offlineStarted).toBeGreaterThanOrEqual(OFFLINE_MS - 1000)
  const duringOutage = await diagnostics(page)
  expect(duringOutage?.state).not.toBe('connected')
  expect(harness.state.sockets.size).toBe(0)

  // 恢复联网：自动重连、重新订阅并重新拉取快照，页面回到实时态。
  await harness.setOffline(false)
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveAttribute('data-presence', 'ready', { timeout: 25_000 })
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'live', { timeout: 25_000 })
  await expect.poll(async () => (await diagnostics(page))?.state, { timeout: 25_000 }).toBe('connected')
  await expect.poll(async () => (await diagnostics(page))?.serverSubscribedCount, { timeout: 15_000 }).toBe(1)
  await expect.poll(async () => harness.state.wsCalls.filter(call => call.target === 'Snapshot').length, { timeout: 10_000 }).toBeGreaterThan(snapshotsBefore)
  const snapshotsAfter = harness.state.wsCalls.filter(call => call.target === 'Snapshot').length
  expect(snapshotsAfter).toBeGreaterThan(snapshotsBefore)
  const recoveryMs = Date.now() - offlineStarted - OFFLINE_MS
  expect(recoveryMs).toBeLessThan(20_000)
  await expect(page.locator('[data-test="runtime-control-blocked"]')).toHaveCount(0)

  // 危险控制闸：断线期间实时写对话框的提交按钮禁用且不产生 /api/commands 请求；恢复后解除。
  await pushRoute(page, '/realtime')
  const writeButton = page.locator('[data-test="realtime-write"]').first()
  await expect(writeButton).toBeVisible({ timeout: 20_000 })
  await expect(writeButton).toBeEnabled({ timeout: 20_000 })
  await writeButton.click()
  await expect(page.locator('[data-test="realtime-write-dialog"]')).toBeVisible()
  const submit = page.locator('[data-test="realtime-write-dialog"] .el-dialog__footer .el-button--primary')
  await expect(submit).toBeEnabled()
  await harness.setOffline(true)
  await expect(page.locator('[data-test="realtime-control-blocked"]')).toBeVisible()
  await expect(submit).toBeDisabled()
  await submit.click({ force: true }).catch(() => undefined)
  await page.waitForTimeout(200)
  expect(harness.state.commandCalls).toBe(0)
  await harness.setOffline(false)
  await expect.poll(async () => (await diagnostics(page))?.state, { timeout: 25_000 }).toBe('connected')
  await expect(submit).toBeEnabled({ timeout: 25_000 })

  // 连续短断网重连：每次自动恢复订阅，强制 GC 后 JS 堆不随重连次数持续增长。
  const heapStart = await heapMb()
  for (let round = 0; round < 4; round++) {
    await harness.setOffline(true)
    await page.waitForTimeout(400)
    await harness.setOffline(false)
    await expect.poll(async () => (await diagnostics(page))?.state, { timeout: 25_000 }).toBe('connected')
    await expect.poll(async () => (await diagnostics(page))?.serverSubscribedCount, { timeout: 10_000 }).toBeGreaterThan(0)
  }
  const heapEnd = await heapMb()
  const heapGrowthMb = heapStart != null && heapEnd != null ? Math.round((heapEnd - heapStart) * 10) / 10 : null
  if (heapGrowthMb != null) expect(heapGrowthMb).toBeLessThan(40)
  metrics.offlineRecovery = {
    offlineMs: OFFLINE_MS, recoveryMs, stateDuringOutage: duringOutage?.state, snapshotsBefore, snapshotsAfter,
    commandsSubmittedWhileOffline: 0, reconnectRounds: 4, heapStartMb: heapStart, heapEndMb: heapEnd, heapGrowthMb,
    socketsOpened: harness.state.socketsOpened, unmocked: [...harness.state.unmocked]
  }
  console.log(`[B7] offline ${OFFLINE_MS}ms recovered in ${recoveryMs}ms; snapshots ${snapshotsBefore}->${snapshotsAfter}; heap ${heapStart}->${heapEnd}MB; commandsWhileOffline=0`)
})
