import { test, expect, type APIRequestContext, type Page } from './fixtures'
import type { Device } from '../src/types'
import type { CollectorDiagnostics } from '../src/api/diagnostics'

const device: Device = {
  id: 501, name: 'Binding Pump', areaId: 1, gatewayId: null, protocol: 'ModbusTcp', host: '127.0.0.1', port: 502,
  stationNumber: 1, byteOrder: 'CDAB', pollIntervalMs: 2000, timeoutMs: 7000, enabled: true,
  serialPort: 'COM1', baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One',
  cpu: 'S71200', rack: 0, slot: 1, opcEndpointUrl: 'opc.tcp://localhost:4840',
  opcSecurityMode: 'SignAndEncrypt', opcSecurityPolicy: 'Basic256Sha256', opcUserName: '', hasOpcPassword: false
}
const tag = {
  id: 601, deviceId: device.id, name: 'Binding Temperature', kind: 'Physical', areaId: 1,
  area: 'HoldingRegister', address: 0, dataType: 'Float', description: '', unit: 'C', scale: 1, offset: 0,
  writable: false, archiveMode: 'None', deadband: 0, archivePeriodSec: 600, dbNumber: 1, bitOffset: 0, nodeId: ''
}
function diagnostic(): CollectorDiagnostics {
  return {
    deviceId: device.id, name: device.name, protocol: device.protocol, connection: '127.0.0.1:502', state: 'Online',
    operation: 'Idle', operationTagId: null, currentError: null, enabled: true, configurationPending: false, configVersion: 1,
    capturedTs: Date.now(), startedTs: Date.now() - 60000, pollIntervalMs: 2000, timeoutMs: 7000, staleAfterMs: 60000,
    pendingCommands: 0, pointCount: 1, quality: { good: 1, bad: 0, uncertain: 0, commFailure: 0, unknown: 0, stale: 0 },
    metrics: {
      connectAttempts: 1, connectFailures: 0, pollAttempts: 1, pollSuccesses: 1, pollFailures: 0, degradedPolls: 0,
      consecutiveFailures: 0, lastAttemptTs: Date.now(), lastSuccessTs: Date.now(), lastFailureTs: null,
      nextRetryTs: null, lastFailure: null, commandsSucceeded: 0, commandsFailed: 0, commandsExpired: 0,
      commandsRejected: 0, lastCommandTs: null, lastPollMs: 1, windowAvgMs: 1, windowMaxMs: 1, windowP95Ms: 1, windowSamples: 1
    },
    readGroups: [], points: [], events: [], samples: []
  }
}
async function login(request: APIRequestContext) {
  const response = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(response.ok()).toBeTruthy()
  return response.json() as Promise<{ token: string; user: unknown }>
}
async function signIn(page: Page, auth: { token: string; user: unknown }) {
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_locale', 'zh-CN')
  }, auth)
}

test('setup guide verifies screen binding evidence and requires manual confirmation', async ({ page, request }) => {
  await signIn(page, await login(request))
  let published = true
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [device] }))
  await page.route(url => url.pathname === '/api/areas', route => route.fulfill({ json: [{ id: 1, name: 'Area 1' }] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [tag] }))
  await page.route(url => url.pathname === '/api/alarm-rules', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: published ? [{ id: 701, name: 'Binding Screen', revision: 1, publishedRevision: 1 }] : [] }))
  await page.route(url => url.pathname === '/api/screens/tag-index', route => route.fulfill({ json: [{ tagId: tag.id, screens: [{ id: 701, name: 'Binding Screen' }] }] }))
  await page.route(url => url.pathname === `/api/devices/${device.id}/diagnostics`, route => route.fulfill({ json: { diagnostics: diagnostic(), total: 1, page: 1, pageSize: 1 } }))

  await page.goto('/overview?setupDeviceId=501')
  const guide = page.locator('[data-test="setup-guide"]')
  await expect(guide).toContainText('Binding Pump')
  if (await guide.getAttribute('open') === null) await guide.locator('summary').click()
  const state = page.locator('[data-test="setup-step-binding"] .el-tag')
  await expect(page.locator('[data-test="setup-step-binding"]')).toContainText('已发现 1 个测点绑定到 1 个已发布画面')
  await expect(state).toHaveText('待完成')
  await page.locator('[data-test="setup-binding-checked"]').check()
  await expect(state).toHaveText('已验证')

  published = false
  await page.locator('[data-test="setup-verify"]').click()
  await expect(state).toHaveText('待完成')
})