import { test, expect, type APIRequestContext, type Page, applySession, loginApi, MOCK_PROTOCOL_CATALOG } from './fixtures'

const devices = [
  {
    id: 911, name: '在线泵', protocol: 'ModbusTcp', host: '10.10.1.1', port: 502, stationNumber: 1,
    byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 3000, enabled: true, critical: false, areaId: 1,
    channelId: null, serialPort: 'COM1', baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One',
    cpu: 'S71200', rack: 0, slot: 1, opcEndpointUrl: 'opc.tcp://10.10.1.1:4840',
    opcSecurityMode: 'SignAndEncrypt', opcSecurityPolicy: 'Basic256Sha256', opcUserName: '',
    hasOpcPassword: false, simulationEnabled: false, simulationOptions: '', revision: 1
  },
  {
    id: 912, name: '故障泵', protocol: 'ModbusTcp', host: '10.10.1.2', port: 502, stationNumber: 2,
    byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 3000, enabled: true, critical: false, areaId: 1,
    channelId: null, serialPort: 'COM1', baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One',
    cpu: 'S71200', rack: 0, slot: 1, opcEndpointUrl: 'opc.tcp://10.10.1.2:4840',
    opcSecurityMode: 'SignAndEncrypt', opcSecurityPolicy: 'Basic256Sha256', opcUserName: '',
    hasOpcPassword: false, simulationEnabled: false, simulationOptions: '', revision: 1
  }
]

const healthDevices = [
  { deviceId: 911, name: '在线泵', online: true, error: null, lastPollTs: Date.now(), lastCycleMs: 5, tagCount: 1, reconnectAttempts: 0, commFailures: 0 },
  { deviceId: 912, name: '故障泵', online: false, error: 'timeout', lastPollTs: Date.now(), lastCycleMs: 5, tagCount: 1, reconnectAttempts: 0, commFailures: 1 }
]

async function prepare(page: Page, request: APIRequestContext): Promise<void> {
  const session = await loginApi(request)
  await applySession(page, session)
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url())
    const { pathname } = url
    if (pathname === '/api/protocols') return route.fulfill({ json: MOCK_PROTOCOL_CATALOG })
    if (pathname === '/api/devices') {
      const health = url.searchParams.get('health')
      const filtered = health === 'fault' ? devices.filter(device => device.id === 912) : devices
      return route.fulfill({
        json: filtered,
        headers: {
          'X-Total-Count': String(filtered.length),
          'X-Device-Protocols': 'ModbusTcp',
          ...(health ? { 'X-Health-Sampled-At': String(Date.now()) } : {})
        }
      })
    }
    if (pathname === '/api/areas') return route.fulfill({ json: [{ id: 1, name: '一车间' }] })
    if (pathname === '/api/health') return route.fulfill({ json: { status: 'ok', devices: healthDevices } })
    return route.fulfill({ json: [] })
  })
}

async function chooseHealth(page: Page, label: string): Promise<void> {
  await page.locator('[data-test="device-filter-health"]').click()
  await page.getByRole('option', { name: label, exact: true }).click()
}

test('运行状态筛选由服务端返回当前页、总数与采样时间', async ({ page, request }) => {
  await prepare(page, request)
  await page.goto('/config/devices')
  await expect(page.locator('.el-table__body-wrapper .el-table__row')).toHaveCount(2)

  await chooseHealth(page, '故障')
  await expect(page.locator('.el-table__body-wrapper .el-table__row')).toHaveCount(1)
  await expect(page.locator('.el-table__body-wrapper')).toContainText('故障泵')
  await expect(page.locator('[data-test="device-result-count"]')).toHaveText('显示 1 / 2 条')
  await expect(page.locator('[data-test="device-health-sampled-at"]')).toContainText('状态采样于')
})

test('健康数据不可用时故障筛选显示状态数据不可用而不是零条', async ({ page, request }) => {
  await prepare(page, request)
  await page.unroute('**/api/health')
  await page.route('**/api/health*', route => route.fulfill({ status: 500, contentType: 'application/json', body: '{"message":"模拟故障"}' }))
  await page.goto('/config/devices')
  await expect(page.locator('.el-table__body-wrapper .el-table__row')).toHaveCount(2)

  await chooseHealth(page, '故障')
  await expect(page.locator('[data-test="device-health-unavailable"]')).toContainText('状态数据不可用')
  await expect(page.locator('.el-table__empty-block')).toContainText('状态数据不可用')
  await expect(page.locator('.el-table__empty-block')).not.toContainText('没有符合筛选条件')
})