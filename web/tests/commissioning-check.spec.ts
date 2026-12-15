import { test, expect, applySession, loginApi, mockProtocolCatalog, type Page } from './fixtures'

const device = {
  id: 501, name: 'Binding Pump', areaId: 1, gatewayId: null as number | null, protocol: 'ModbusTcp', host: '127.0.0.1', port: 502,
  stationNumber: 1, byteOrder: 'CDAB', pollIntervalMs: 2000, timeoutMs: 7000, enabled: true,
  serialPort: 'COM1', baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One',
  cpu: 'S71200', rack: 0, slot: 1, opcEndpointUrl: 'opc.tcp://localhost:4840',
  opcSecurityMode: 'SignAndEncrypt', opcSecurityPolicy: 'Basic256Sha256', opcUserName: '', hasOpcPassword: false
}

const tagId = 601
const point = {
  tagId, name: 'Binding Temperature', address: '0', dataType: 'Float', rawValue: 1, value: 1,
  quality: 'Good', ts: Date.now(), sourceTs: null, lastGoodTs: Date.now(), ageMs: 0, stale: false, error: null
}

function diagnostic(quality: 'Good' | 'Bad', count: number) {
  return {
    deviceId: device.id, name: device.name, protocol: device.protocol, connection: '127.0.0.1:502', state: 'Online',
    operation: 'Idle', operationTagId: null, currentError: null, enabled: true, configurationPending: false, configVersion: 1,
    capturedTs: Date.now(), startedTs: Date.now() - 60_000, pollIntervalMs: 2000, timeoutMs: 7000, staleAfterMs: 60_000,
    pendingCommands: 0, pointCount: 1,
    quality: { good: quality === 'Good' ? count : 0, bad: quality === 'Bad' ? count : 0, uncertain: 0, commFailure: 0, unknown: 0, stale: 0 },
    metrics: {
      connectAttempts: 1, connectFailures: 0, pollAttempts: 1, pollSuccesses: 1, pollFailures: 0, degradedPolls: 0,
      consecutiveFailures: 0, lastAttemptTs: Date.now(), lastSuccessTs: Date.now(), lastFailureTs: null,
      nextRetryTs: null, lastFailure: null, commandsSucceeded: 0, commandsFailed: 0, commandsExpired: 0,
      commandsRejected: 0, lastCommandTs: null, lastPollMs: 1, windowAvgMs: 1, windowMaxMs: 1, windowP95Ms: 1, windowSamples: 1
    },
    readGroups: [], points: [{ ...point, quality, value: quality === 'Good' ? 1 : null, rawValue: quality === 'Good' ? 1 : null }],
    events: [], samples: []
  }
}

async function mockApi(page: Page, options: { gateway?: unknown[]; diagnostics?: unknown; tagIndex?: unknown[]; realtime?: unknown[]; freshness?: unknown[] }) {
  await page.route('**/api/**', route => route.fulfill({ json: [] }))
  await mockProtocolCatalog(page)
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [device] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [{ id: tagId, deviceId: device.id, name: 'Binding Temperature', kind: 'Physical', areaId: 1, area: 'HoldingRegister', address: 0, dataType: 'Float', description: '', unit: 'C', scale: 1, offset: 0, writable: false, archiveMode: 'None', deadband: 0, archivePeriodSec: 600, dbNumber: 1, bitOffset: 0, nodeId: '' }] }))
  await page.route(url => url.pathname === `/api/devices/${device.id}/diagnostics`, route => options.diagnostics === undefined
    ? route.fulfill({ status: 500, json: { message: '诊断接口不可用' } })
    : route.fulfill({ json: { diagnostics: options.diagnostics, total: 1, page: 1, pageSize: 100 } }))
  if (options.gateway) await page.route(url => url.pathname === '/api/gateways', route => route.fulfill({ json: options.gateway }))
  await page.route(url => url.pathname === '/api/screens/tag-index', route => route.fulfill({ json: options.tagIndex ?? [] }))
  await page.route(url => url.pathname === '/api/realtime', route => route.fulfill({ json: options.realtime ?? [] }))
  await page.route(url => url.pathname === '/api/realtime/freshness', route => route.fulfill({ json: options.freshness ?? [{ tagId, staleAfterMs: 60_000 }] }))
}

async function openCheck(page: Page) {
  await page.goto(`/config/devices?diagnoseId=${device.id}`)
  await expect(page.locator('[data-test="commissioning-check"]')).toBeVisible()
}

test('网关版本未应用时指出第一个未通过步骤', async ({ page, request }) => {
  await applySession(page, await loginApi(request))
  await mockApi(page, {
    gateway: [{ id: 9, name: 'Gateway', enabled: true, connected: true, configurationConfirmed: false, appliedRevision: 'a', currentRevision: 'b' }],
    diagnostics: diagnostic('Good', 1),
    tagIndex: [{ tagId, screens: [{ id: 701, name: 'Binding Screen' }] }],
    realtime: [{ tagId, value: 1, quality: 'Good', ts: Date.now() }]
  })
  device.gatewayId = 9
  await openCheck(page)
  await expect(page.locator('[data-test="commissioning-step-gateway"]')).toHaveAttribute('data-state', 'pending')
  await expect(page.locator('[data-test="commissioning-next"]')).toContainText('网关已应用对应版本')
})

test('已应用但没有有效读数时指出样本步骤', async ({ page, request }) => {
  await applySession(page, await loginApi(request))
  await mockApi(page, {
    diagnostics: diagnostic('Bad', 1),
    tagIndex: [{ tagId, screens: [{ id: 701, name: 'Binding Screen' }] }],
    realtime: [],
    freshness: [{ tagId, staleAfterMs: 60_000 }]
  })
  device.gatewayId = null
  await openCheck(page)
  await expect(page.locator('[data-test="commissioning-step-sample"]')).toHaveAttribute('data-state', 'pending')
  await expect(page.locator('[data-test="commissioning-next"]')).toContainText('收到新鲜且质量良好的样本')
})

test('有读数但画面未绑定时指出绑定步骤', async ({ page, request }) => {
  await applySession(page, await loginApi(request))
  await mockApi(page, {
    diagnostics: diagnostic('Good', 1),
    tagIndex: [],
    realtime: [{ tagId, value: 1, quality: 'Good', ts: Date.now() }]
  })
  device.gatewayId = null
  await openCheck(page)
  await expect(page.locator('[data-test="commissioning-step-binding"]')).toHaveAttribute('data-state', 'pending')
  await expect(page.locator('[data-test="commissioning-next"]')).toContainText('已发布画面绑定此点')
})

test('诊断接口不可用时样本步骤显示未核实', async ({ page, request }) => {
  await applySession(page, await loginApi(request))
  await mockApi(page, { realtime: [{ tagId, value: 1, quality: 'Good', ts: Date.now() }] })
  device.gatewayId = null
  await openCheck(page)
  await expect(page.locator('[data-test="commissioning-step-sample"]')).toHaveAttribute('data-state', 'unknown')
  await expect(page.locator('[data-test="commissioning-step-sample"]')).toContainText('待验证')
})