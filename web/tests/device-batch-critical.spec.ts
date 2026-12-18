import { test, expect, type APIRequestContext, type Page, applySession, loginApi, MOCK_PROTOCOL_CATALOG } from './fixtures'

// 批量停用只能改启用状态：确认框必须先列出关键设备，请求体也不得再带整份设备配置。
const devices = [{
  id: 901,
  name: '关键泵',
  protocol: 'ModbusTcp',
  host: '10.10.1.1',
  port: 502,
  stationNumber: 1,
  byteOrder: 'ABCD',
  pollIntervalMs: 1000,
  timeoutMs: 3000,
  enabled: true,
  critical: true,
  areaId: 1,
  channelId: null,
  serialPort: 'COM1',
  baudRate: 9600,
  dataBits: 8,
  parity: 'None',
  stopBits: 'One',
  cpu: 'S71200',
  rack: 0,
  slot: 1,
  opcEndpointUrl: 'opc.tcp://10.10.1.1:4840',
  opcSecurityMode: 'SignAndEncrypt',
  opcSecurityPolicy: 'Basic256Sha256',
  opcUserName: '',
  hasOpcPassword: false,
  simulationEnabled: false,
  simulationOptions: '',
  revision: 1
}]

async function prepare(page: Page, request: APIRequestContext): Promise<void> {
  const session = await loginApi(request)
  await applySession(page, session)
}

test('批量停用确认列出关键设备，只提交启用状态', async ({ page, request }) => {
  await prepare(page, request)
  const writes: Record<string, unknown>[] = []
  await page.route('**/api/**', async route => {
    const { pathname, method } = { pathname: new URL(route.request().url()).pathname, method: route.request().method() }
    if (pathname === '/api/protocols') return route.fulfill({ json: MOCK_PROTOCOL_CATALOG })
    if (pathname === '/api/devices') {
      return route.fulfill({
        json: devices,
        headers: { 'X-Total-Count': String(devices.length), 'X-Device-Protocols': 'ModbusTcp' }
      })
    }
    if (pathname === '/api/areas') return route.fulfill({ json: [{ id: 1, name: '一车间' }] })
    if (pathname === '/api/health') return route.fulfill({ json: { status: 'ok', devices: [] } })
    if (method === 'POST' && /^\/api\/devices\/\d+\/enabled$/.test(pathname)) {
      writes.push(route.request().postDataJSON())
      return route.fulfill({ json: devices[0] })
    }
    return route.fulfill({ json: [] })
  })

  await page.goto('/config/devices')
  await expect(page.locator('.el-table__body-wrapper .el-table__row')).toHaveCount(1)
  await page.locator('.el-table__header .el-checkbox').first().click()
  await page.locator('[data-test="device-batch-disable"]').click()

  const box = page.locator('.el-message-box')
  await expect(box).toContainText('关键设备 1 台')
  await expect(box).toContainText('关键泵')
  await box.getByRole('button', { name: '停用', exact: true }).click()

  await expect.poll(() => writes.length).toBe(1)
  expect(writes[0]).toEqual({ enabled: false, revision: 1 })
  expect(writes[0]).not.toHaveProperty('critical')
})