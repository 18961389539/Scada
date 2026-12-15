import { test, expect, applySession, loginApi, mockProtocolCatalog, type APIRequestContext, type Page } from './fixtures'

const device = {
  id: 901, name: 'Freshness Device', areaId: 1, gatewayId: null, protocol: 'ModbusTcp', host: '127.0.0.1', port: 502,
  stationNumber: 1, byteOrder: 'CDAB', pollIntervalMs: 2000, timeoutMs: 7000, enabled: true,
  serialPort: 'COM1', baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One',
  cpu: 'S71200', rack: 0, slot: 1, opcEndpointUrl: 'opc.tcp://localhost:4840',
  opcSecurityMode: 'SignAndEncrypt', opcSecurityPolicy: 'Basic256Sha256', opcUserName: '', hasOpcPassword: false
}
const tag = {
  id: 902, deviceId: device.id, name: 'Freshness Tag', kind: 'Physical', areaId: 1, area: 'HoldingRegister',
  address: 0, dataType: 'Float', description: '', unit: 'C', scale: 1, offset: 0, writable: false,
  archiveMode: 'None', deadband: 0, archivePeriodSec: 600, dbNumber: 1, bitOffset: 0, nodeId: ''
}
const staleValue = { tagId: tag.id, value: 1, quality: 'Good', ts: Date.now() - 60_000, sourceTs: null, error: null, text: null, simulated: false }

async function mockRealtime(page: Page, freshness: { status?: number; json?: unknown }) {
  await page.route('**/api/**', route => route.fulfill({ json: [] }))
  await mockProtocolCatalog(page)
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [device] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [tag], headers: { 'X-Total-Count': '1' } }))
  await page.route(url => url.pathname === '/api/realtime', route => route.fulfill({ json: [staleValue] }))
  await page.route(url => url.pathname === '/api/realtime/freshness', route => freshness.status
    ? route.fulfill({ status: freshness.status, json: { message: '时效阈值不可用' } })
    : route.fulfill({ json: freshness.json ?? [{ tagId: tag.id, staleAfterMs: 15_000 }] }))
}

test('实时页超过统一阈值时显示数据过期', async ({ page, request }) => {
  await applySession(page, await loginApi(request))
  await mockRealtime(page, { json: [{ tagId: tag.id, staleAfterMs: 15_000 }] })
  await page.goto('/realtime')
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'stale')
  await expect(page.locator('[data-test="data-trust"]')).toContainText('数据已过期')
})

test('时效阈值接口失败时显示未核实而不是坏值', async ({ page, request }) => {
  await applySession(page, await loginApi(request))
  await mockRealtime(page, { status: 500 })
  await page.goto('/realtime')
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'unverified')
  await expect(page.locator('[data-test="data-trust"]')).toContainText('未核实')
})

async function createScreen(request: APIRequestContext, headers: Record<string, string>) {
  const suffix = `${Date.now()}`
  const created = await (await request.post('/api/devices', {
    headers, data: { name: `freshness-${suffix}`, protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502, stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 1000, enabled: false, areaId: 1 }
  })).json()
  const point = await (await request.post('/api/tags', {
    headers, data: { deviceId: created.id, name: `freshness-tag-${suffix}`, area: 'HoldingRegister', address: 0, dataType: 'Float', scale: 1, offset: 0, writable: false, archiveMode: 'None', deadband: 0, archivePeriodSec: 60 }
  })).json()
  const screen = await (await request.post('/api/screens', { headers, data: { name: `freshness-screen-${suffix}` } })).json()
  const document = {
    schemaVersion: 1, width: 800, height: 600, background: '#101b2d',
    nodes: [{ id: 'value', type: 'value', x: 40, y: 40, width: 160, height: 60, rotation: 0, text: '值', color: '#7394b8', unit: '', decimals: 1, min: 0, max: 100, activeThreshold: 0.5, tagId: point.id, action: { type: 'none', tagId: null, screenId: null, value: 1 } }]
  }
  const saved = await (await request.put(`/api/screens/${screen.id}`, { headers, data: { name: `freshness-screen-${suffix}`, revision: screen.revision, document } })).json()
  expect((await request.post(`/api/screens/${screen.id}/publish`, { headers, data: { revision: saved.revision } })).ok()).toBeTruthy()
  return { screen, point, device: created }
}

test('运行画面超过统一阈值时显示数据过期', async ({ page, request }) => {
  const auth = await loginApi(request)
  const created = await createScreen(request, auth.headers)
  await applySession(page, auth)
  await page.route(url => url.pathname === '/api/realtime', route => route.fulfill({
    json: [{ tagId: created.point.id, value: 1, quality: 'Good', ts: Date.now() - 60_000 }]
  }))
  await page.route(url => url.pathname === '/api/realtime/freshness', route => route.fulfill({ json: [{ tagId: created.point.id, staleAfterMs: 15_000 }] }))
  await page.goto(`/screens/${created.screen.id}`)
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'stale')
})