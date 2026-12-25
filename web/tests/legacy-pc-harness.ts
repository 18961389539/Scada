import type { BrowserContext, Page, Route } from '@playwright/test'
import { createServer, type Server } from 'node:http'
import type { AddressInfo } from 'node:net'
import { existsSync, mkdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { extname, join, resolve, sep } from 'node:path'
import { fileURLToPath } from 'node:url'

export const P13_ADMIN = {
  id: 1, userName: 'admin', displayName: '性能验收管理员', role: 'Admin', enabled: true,
  mustChangePassword: false,
  access: { global: ['View', 'Control', 'AckAlarm', 'Configure', 'ManageUsers', 'System'], areas: [] }
}

export const P13_SCREEN_ID = 930010
export const P13_TAG_ID_BASE = 910000

export interface P13Workload {
  catalogTags: number
  alarms: number
  historyPointsPerTag: number
  realtimeScreenTags: number
}

export interface P13RealtimeValue {
  tagId: number
  value: number
  quality: 'Good'
  ts: number
  timestamp?: number
  sequence?: number
}

export interface P13HubDiagnostics {
  state: string
  hasConnection: boolean
  tagSubscriptionCount: number
  serverSubscribedCount: number
  tagRefTotal: number
  eventHandlerCount: number
}

export interface P13Harness {
  state: {
    offline: boolean
    unmocked: Set<string>
    wsCalls: { pageId: number; target: string; size: number }[]
    pageErrors: Map<number, string[]>
  }
  attachPage(page: Page): Promise<void>
  pushValues(page: Page, values: P13RealtimeValue[]): number
  setOffline(offline: boolean, pages: Page[]): Promise<void>
  diagnostics(page: Page): Promise<P13HubDiagnostics | null>
}

const DIST = fileURLToPath(new URL('../dist', import.meta.url))

export async function startDistServer(): Promise<{ baseUrl: string; close: () => Promise<void> }> {
  if (!existsSync(join(DIST, 'index.html'))) {
    throw new Error('web/dist 缺失：请先执行 npm run build 再运行 P1-13 性能验收')
  }
  const mime: Record<string, string> = {
    '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
    '.json': 'application/json', '.webmanifest': 'application/manifest+json', '.svg': 'image/svg+xml',
    '.png': 'image/png', '.ico': 'image/x-icon', '.woff2': 'font/woff2', '.woff': 'font/woff',
    '.map': 'application/json', '.txt': 'text/plain; charset=utf-8'
  }
  let server: Server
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
  const baseUrl = `http://127.0.0.1:${(server.address() as AddressInfo).port}`
  return {
    baseUrl,
    async close() {
      await new Promise<void>(done => server.close(() => done()))
    }
  }
}

export function writeReportFiles(reportDirectory: string, baseName: string, report: unknown, markdown: string): { json: string; md: string } {
  mkdirSync(reportDirectory, { recursive: true })
  const jsonPath = join(reportDirectory, `${baseName}.json`)
  const mdPath = join(reportDirectory, `${baseName}.md`)
  writeFileSync(jsonPath, JSON.stringify(report, null, 2))
  writeFileSync(mdPath, markdown)
  return { json: jsonPath, md: mdPath }
}

function initialValue(tagId: number): number {
  return 20 + (tagId % 80)
}

function tagsFor(deviceId: number, count: number) {
  return Array.from({ length: count }, (_, index) => ({
    id: P13_TAG_ID_BASE + index,
    deviceId,
    name: `PT-${String(index + 1).padStart(5, '0')}`,
    kind: 'Physical',
    areaId: 1,
    area: 'HoldingRegister',
    address: index,
    dataType: 'Float',
    description: `P1-13 现场规模测点 ${index + 1}`,
    scale: 1,
    offset: 0,
    writable: false,
    archiveMode: 'None',
    deadband: 0,
    archivePeriodSec: 600,
    dbNumber: 1,
    bitOffset: 0,
    nodeId: '',
    unit: '℃'
  }))
}

function screenDocumentFor(tagCount: number) {
  const columns = 40
  const width = 24
  const height = 22
  const gapX = 5
  const gapY = 6
  const nodes = Array.from({ length: tagCount }, (_, index) => ({
    id: `stress-${index}`,
    type: 'value',
    x: 10 + (index % columns) * (width + gapX),
    y: 10 + Math.floor(index / columns) * (height + gapY),
    width,
    height,
    rotation: 0,
    text: `N${index}`,
    color: '#7394b8',
    activeColor: '#34d399',
    unit: '',
    decimals: 0,
    min: 0,
    max: 100000,
    activeThreshold: 0.5,
    tagId: P13_TAG_ID_BASE + index,
    action: { type: 'none', screenId: null, tagId: null, value: 0 }
  }))
  return { schemaVersion: 1, width: 1200, height: 720, background: '#101b2d', nodes }
}

function decodeSocketMessage(message: string | Buffer): string {
  return typeof message === 'string' ? message : message.toString('utf8')
}

export async function createLegacyHarness(context: BrowserContext, workload: P13Workload): Promise<P13Harness> {
  const protocolCatalog = [{
    value: 'ModbusTcp', label: 'Modbus TCP', defaultPort: 502, hostPort: true, credentials: false,
    fields: [], addressPlaceholder: '40001'
  }]
  const device = {
    id: 901, name: '一号泵站', protocol: 'ModbusTcp', host: '10.30.1.1', port: 502, stationNumber: 1,
    byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 3000, serialPort: 'COM1', baudRate: 9600,
    dataBits: 8, parity: 'None', stopBits: 'One', cpu: 'S71200', rack: 0, slot: 1,
    opcEndpointUrl: '', opcSecurityMode: 'None', opcSecurityPolicy: 'None', opcUserName: '', hasOpcPassword: false,
    enabled: true, gatewayId: null, areaId: 1
  }
  const tags = tagsFor(device.id, workload.catalogTags)
  const alarmBase = Date.parse('2026-12-20T08:00:00+08:00')
  const alarms = Array.from({ length: workload.alarms }, (_, index) => {
    const acked = index % 4 === 3
    return {
      id: 700000 + index,
      tagId: P13_TAG_ID_BASE + (index % workload.catalogTags),
      deviceId: device.id,
      ruleId: 1,
      level: index % 11 === 0 ? 'Critical' : index % 3 === 0 ? 'Warning' : 'Info',
      value: 12.5 + (index % 100) / 10,
      startTs: alarmBase - index * 1000,
      endTs: null,
      ackUser: acked ? 'operator' : null,
      ackTs: acked ? alarmBase + 1000 : null,
      message: `压力越限 #${String(index).padStart(5, '0')}`,
      state: acked ? 'Acked' : 'Unack'
    }
  })
  const ackedCount = alarms.filter(alarm => alarm.ackTs != null).length
  const unackCount = workload.alarms - ackedCount
  const historyFrom = Date.parse('2026-12-13T10:00:00+08:00')
  const historyTo = Date.parse('2026-12-20T10:00:00+08:00')
  const historyStep = Math.floor((historyTo - historyFrom) / workload.historyPointsPerTag)
  const history = {
    resolution: 'Raw',
    series: [P13_TAG_ID_BASE, P13_TAG_ID_BASE + 1].map((tagId, tagIndex) => ({
      tagId,
      points: Array.from({ length: workload.historyPointsPerTag }, (_, index) => ({
        ts: historyFrom + index * historyStep,
        value: Math.sin((index + tagIndex * 11) / 37) * 40 + 50 + tagIndex * 5,
        quality: 'Good',
        simulated: false
      }))
    }))
  }
  const screenSummary = {
    id: P13_SCREEN_ID, name: 'P1-13 1000 测点压力画面', revision: 1, publishedRevision: 1, hasDraftChanges: false,
    updatedTs: alarmBase, updatedBy: 'admin'
  }
  const screenDocument = screenDocumentFor(workload.realtimeScreenTags)
  const healthPayload = {
    status: 'ok', environment: 'Acceptance', uptimeSeconds: 3600, hostUptimeSeconds: 7200,
    onlineDevices: 1, totalDevices: 1, configuredTags: workload.catalogTags, busBacklog: 0,
    disk: { freeGb: 64, totalGb: 128, root: 'D:' },
    storage: { historyBytes: 1024 * 1024, configDbBytes: 512 * 1024 },
    alarmNotifications: { sent: 0, failed: 0, pending: 0, finalFailed: 0, dropped: 0 },
    warnings: [], devices: []
  }
  const state: P13Harness['state'] = {
    offline: false,
    unmocked: new Set<string>(),
    wsCalls: [],
    pageErrors: new Map<number, string[]>()
  }
  const sockets = new Map<number, { send(message: string): unknown }[]>()
  const pageIds = new Map<Page, number>()
  let nextPageId = 1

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
      const selected = query.get('state')
      if (selected === 'unack') list = list.filter(alarm => alarm.ackTs == null && alarm.endTs == null)
      else if (selected === 'acked') list = list.filter(alarm => alarm.ackTs != null && alarm.endTs == null)
      else if (selected === 'rtnUnack') list = []
    } else {
      const from = query.get('from')
      const to = query.get('to')
      if (from || to) list = list.filter(alarm => (!from || alarm.startTs >= Number(from)) && (!to || alarm.startTs <= Number(to)))
    }
    const keyword = query.get('keyword')?.trim().toLowerCase()
    if (keyword) list = list.filter(alarm => alarm.message.toLowerCase().includes(keyword))
    const level = query.get('level')
    if (level) list = list.filter(alarm => alarm.level === level)
    if (query.get('simulated') === 'true') list = []
    return { items: list.slice(offset, offset + limit), total: list.length, offset, limit, capped: false }
  }

  function requestedIds(url: URL, fallbackCount = 2): number[] | null {
    const requested = (url.searchParams.get('tagIds') ?? '').split(',').map(Number).filter(id => Number.isFinite(id) && id > 0)
    if (requested.length) return requested
    return fallbackCount > 0 ? [P13_TAG_ID_BASE, P13_TAG_ID_BASE + 1].slice(0, fallbackCount) : null
  }

  function realtimeValues(url: URL) {
    const ids = requestedIds(url) ?? []
    const ts = Date.now()
    return ids.map(tagId => ({
      tagId, value: initialValue(tagId), quality: 'Good', ts, sourceTs: null, error: null, text: null, simulated: false
    }))
  }

  function freshnessValues(url: URL) {
    return (requestedIds(url) ?? []).map(tagId => ({ tagId, staleAfterMs: 60_000 }))
  }

  async function handleApi(route: Route): Promise<void> {
    const request = route.request()
    const url = new URL(request.url())
    const pathname = url.pathname
    if (state.offline) return route.abort('internetdisconnected')
    if (pathname === '/api/auth/site-info') return route.fulfill({ json: { demoMode: false } })
    if (pathname === '/api/auth/refresh') {
      return route.fulfill({
        json: {
          token: 'p13-acceptance-token',
          expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
          user: P13_ADMIN,
          csrfToken: 'p13-acceptance-csrf'
        },
        headers: { 'set-cookie': 'scada_refresh=p13-acceptance; Path=/; SameSite=Lax' }
      })
    }
    if (pathname === '/api/auth/me') return route.fulfill({ json: P13_ADMIN })
    if (pathname === '/api/protocols') return route.fulfill({ json: protocolCatalog })
    if (pathname === '/api/health') return route.fulfill({ json: healthPayload })
    if (pathname === '/api/control/requests' || pathname === '/api/control/lockouts') return route.fulfill({ json: [] })
    if (pathname === '/api/annunciators/status' || pathname === '/api/annunciators') return route.fulfill({ json: [] })
    if (pathname === '/api/areas') return route.fulfill({ json: [{ id: 1, name: '一车间', description: '' }] })
    if (pathname === '/api/devices') return route.fulfill({ json: [device], headers: { 'X-Total-Count': '1' } })
    if (pathname === '/api/devices/acquisition') return route.fulfill({ json: [] })
    if (pathname === '/api/tags') return fulfillTags(route, url)
    if (pathname === '/api/tags/anomaly-summary') return route.fulfill({ json: [] })
    if (pathname === '/api/alarms') return route.fulfill({ json: [] })
    if (pathname === '/api/alarms/summary') {
      return route.fulfill({
        json: {
          unack: unackCount, acked: ackedCount, rtnUnack: 0, shelved: 0, suppressed: 0, chattering: 0,
          shelvedRules: 0, outOfServiceRules: 0, flood: { inFlood: false }, floodGuard: { anyInFlood: false, areas: [] }
        }
      })
    }
    if (pathname === '/api/alarms/page') return route.fulfill({ json: alarmPage(url) })
    if (pathname === '/api/alarm-shelves') return route.fulfill({ json: [] })
    if (pathname === '/api/screens') return route.fulfill({ json: [screenSummary] })
    if (pathname === `/api/screens/${P13_SCREEN_ID}`) return route.fulfill({ json: { ...screenSummary, document: screenDocument } })
    if (pathname === '/api/realtime') return route.fulfill({ json: realtimeValues(url) })
    if (pathname === '/api/realtime/freshness') return route.fulfill({ json: freshnessValues(url) })
    if (pathname === '/api/history') return route.fulfill({ json: history })
    if (pathname === '/api/license') return route.fulfill({ json: {} })
    state.unmocked.add(`${request.method()} ${pathname}`)
    return route.fulfill({ json: [] })
  }

  await context.route('**/api/**', route => handleApi(route))
  await context.route(url => url.pathname === '/hubs/realtime/negotiate', route => route.fulfill({
    json: {
      negotiateVersion: 1, connectionId: 'p13-acceptance', connectionToken: 'p13-acceptance',
      availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }]
    }
  }))
  await context.addInitScript(admin => {
    localStorage.setItem('scada_token', 'acceptance-token')
    localStorage.setItem('scada_user', JSON.stringify(admin))
    localStorage.setItem('scada_locale', 'zh-CN')
    localStorage.setItem('scada_sound:admin', 'on')
  }, P13_ADMIN)

  async function attachPage(page: Page): Promise<void> {
    const pageId = nextPageId++
    pageIds.set(page, pageId)
    sockets.set(pageId, [])
    state.pageErrors.set(pageId, [])
    page.on('pageerror', error => state.pageErrors.get(pageId)?.push(String(error?.message ?? error)))
    await page.routeWebSocket(/\/hubs\/realtime(?:\?|$)/, socket => {
      sockets.get(pageId)?.push(socket)
      socket.onMessage(message => {
        const text = decodeSocketMessage(message as string | Buffer)
        for (const part of text.split('\x1e').filter(Boolean)) {
          let frame: { protocol?: string; type?: number; invocationId?: string; target?: string; arguments?: unknown[] }
          try { frame = JSON.parse(part) as typeof frame } catch { continue }
          if (frame.protocol) { socket.send('{}\x1e'); continue }
          if (frame.type !== 1 || !frame.invocationId) continue
          const completion: Record<string, unknown> = { type: 3, invocationId: frame.invocationId }
          const arg0 = frame.arguments?.[0]
          const ids = Array.isArray(arg0)
            ? arg0.filter((id): id is number => typeof id === 'number' && Number.isFinite(id))
            : []
          if (frame.target === 'Subscribe' || frame.target === 'Unsubscribe' || frame.target === 'Snapshot') {
            state.wsCalls.push({ pageId, target: frame.target, size: ids.length })
            if (ids.length > 500) {
              completion.error = `realtime_${frame.target.toLowerCase()}_batch_too_large: 单次请求最多 500 个测点，本次请求 ${ids.length} 个`
              socket.send(`${JSON.stringify(completion)}\x1e`)
              continue
            }
          }
          if (frame.target === 'Subscribe') completion.result = ids
          else if (frame.target === 'Snapshot') {
            const ts = Date.now()
            completion.result = ids.map(tagId => ({
              tagId, value: initialValue(tagId), quality: 'Good', ts, sourceTs: null, error: null, text: null, simulated: false
            }))
          } else if (frame.target === 'Unsubscribe') completion.result = null
          else if (frame.target === 'Heartbeat') completion.result = { serverTimestamp: Date.now(), subscriptionVersion: 0, lastSequence: 0 }
          else if (frame.target === 'Ack') completion.result = typeof arg0 === 'number' ? arg0 : 0
          else completion.result = null
          socket.send(`${JSON.stringify(completion)}\x1e`)
        }
      })
    })
  }

  function pushValues(page: Page, values: P13RealtimeValue[]): number {
    let sent = 0
    const pageId = pageIds.get(page)
    if (pageId === undefined) return 0
    const payload = `${JSON.stringify({ type: 1, target: 'values', arguments: [values] })}\x1e`
    for (const socket of sockets.get(pageId) ?? []) {
      try {
        socket.send(payload)
        sent++
      } catch {
        // 重连后旧套接字已关闭时忽略，下一次推送走新套接字。
      }
    }
    return sent
  }

  return {
    state,
    attachPage,
    pushValues,
    async setOffline(offline, pages) {
      state.offline = offline
      for (const page of pages) {
        await page.evaluate(next => { window.dispatchEvent(new Event(next ? 'offline' : 'online')) }, offline)
      }
    },
    async diagnostics(page) {
      return page.evaluate(() => {
        const read = (window as unknown as { __scadaHubDiagnostics?: () => P13HubDiagnostics }).__scadaHubDiagnostics
        return read ? read() : null
      })
    }
  }
}
