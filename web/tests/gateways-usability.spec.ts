import { test, expect, loginApi, applySession, type APIRequestContext } from './fixtures'

async function login(request: APIRequestContext) {
  const r = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(r.ok(), await r.text()).toBeTruthy()
  return (await r.json()) as { token: string }
}

// 网关管理易用性：最后刷新显示相对时间、危险操作在下拉里分隔标红、详情设备清单可筛选。
test('gateways usability: relative last-read, danger separation and device filter', async ({ page, request }) => {
  test.setTimeout(90000)
  const session = await login(request)
  const h = { Authorization: `Bearer ${session.token}` }
  const suffix = `${Date.now()}`.slice(-6)
  const created = await request.post('/api/gateways', { headers: h, data: { name: `UX-GW-${suffix}` } })
  expect(created.ok(), await created.text()).toBeTruthy()

  await page.route('**/api/gateways/*/devices', (route) => route.fulfill({
    status: 200,
    contentType: 'application/json',
    body: JSON.stringify([{ id: 1, name: `PLC-${suffix}`, protocol: 'ModbusTcp', enabled: true, tagCount: 2, online: false, error: null, lastPollTs: 0 }])
  }))
  await page.goto('/login')
  await page.getByPlaceholder(/用户名/).fill('admin')
  await page.getByPlaceholder(/密码/).fill('admin123')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/overview/)
  await page.goto('/config/gateways')

  // 相对时间：绝对时间保留用于对照日志，括号里的「N 秒前」用于判断新鲜度
  await expect(page.locator('[data-test="last-read"]')).toContainText('秒前', { timeout: 15000 })

  const row = page.getByRole('row').filter({ hasText: `UX-GW-${suffix}` })
  await expect(row).toBeVisible()

  // 危险操作与启停/轮换分隔并标红
  // 每行都渲染了自己的 dropdown（teleport 到 body 但隐藏），必须限定当前可见的那个
  await row.getByRole('button', { name: '更多网关操作' }).click()
  await expect(page.locator('.danger-item:visible')).toHaveText('释放会话')
  await page.keyboard.press('Escape')

  // 详情弹窗的设备清单带就地筛选
  await row.getByRole('button', { name: '详情', exact: true }).click()
  await expect(page.locator('[data-test="gateway-device-filter"]')).toBeVisible({ timeout: 15000 })
  await expect(page.locator('[data-test="gateway-devices"]')).toBeVisible()
  const devices = page.locator('[data-test="gateway-devices"]')
  await expect(devices).toContainText('Modbus TCP')
  await expect(devices).not.toContainText('ModbusTcp')
  await page.getByRole('dialog').getByRole('textbox', { name: '筛选设备' }).fill('Modbus TCP')
  await expect(devices).toContainText(`PLC-${suffix}`)
})
function gatewayRow(id: number, name: string, patch: Record<string, unknown> = {}) {
  const now = Date.now()
  return {
    id, name, enabled: true, connected: true, currentRevision: 'a', appliedRevision: 'a', configurationConfirmed: true,
    lastSeenTs: now, leaseUntilTs: now + 30000, serverTs: now, agentVersion: '1.0', capabilities: [],
    deviceCount: 2, enabledDeviceCount: 1, pendingBatches: 0, pendingBytes: 0, oldestPendingTs: null,
    inboxBatches: 0, inboxBytes: 0, deadLetterBatches: 0, deadLetterBytes: 0, adminRevision: '1',
    error: null, reportedError: null, inboxError: null, ...patch
  }
}

test('gateway backlog shows oldest age and marks offline values as last reported', async ({ page, request }) => {
  const session = await loginApi(request)
  await applySession(page, session)
  const online = gatewayRow(7, '积压网关', { pendingBatches: 38, pendingBytes: 2048, oldestPendingTs: Date.now() - 12 * 60000, inboxBatches: 5, inboxBytes: 512 })
  const offline = gatewayRow(8, '断连网关', { connected: false, leaseUntilTs: 0, pendingBatches: 0, pendingBytes: 0, oldestPendingTs: null })
  await page.route(url => url.pathname === '/api/gateways', route => route.fulfill({ json: [online, offline] }))
  await page.route(url => url.pathname === '/api/gateways/7/devices', route => route.fulfill({ json: [] }))
  await page.goto('/config/gateways')
  const onlineRow = page.getByRole('row').filter({ hasText: '积压网关' })
  await expect(onlineRow.locator('[data-test="gateway-pending"]')).toContainText('网关待传')
  await expect(onlineRow.locator('[data-test="gateway-pending"]')).toContainText('38 批')
  await expect(onlineRow.locator('[data-test="gateway-pending"]')).toContainText(/最老 1[12] 分钟/)
  await expect(onlineRow.locator('[data-test="gateway-inbox-pending"]')).toContainText('中心待处理 5 批')
  const offlineRow = page.getByRole('row').filter({ hasText: '断连网关' })
  await expect(offlineRow.locator('[data-test="gateway-pending"]')).toContainText('上次上报')
  await expect(offlineRow.locator('[data-test="gateway-pending"]')).toContainText('0 批')
})

test('device detail failure stays in its section and switching gateways never reuses the old list', async ({ page, request }) => {
  const session = await loginApi(request)
  await applySession(page, session)
  let failDevices = false
  await page.route(url => url.pathname === '/api/gateways', route => route.fulfill({ json: [gatewayRow(7, '网关七', { deviceCount: 1 }), gatewayRow(8, '网关八', { deviceCount: 1 })] }))
  await page.route(url => url.pathname === '/api/gateways/7/devices', route => failDevices
    ? route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ message: '设备明细读取失败' }) })
    : route.fulfill({ json: [{ id: 71, name: '设备甲', protocol: 'ModbusTcp', enabled: true, tagCount: 1, online: true, error: null, lastPollTs: Date.now() }] }))
  await page.route(url => url.pathname === '/api/gateways/8/devices', route => route.fulfill({ json: [{ id: 81, name: '设备乙', protocol: 'ModbusTcp', enabled: true, tagCount: 1, online: true, error: null, lastPollTs: Date.now() }] }))
  await page.goto('/config/gateways')
  const row7 = page.getByRole('row').filter({ hasText: '网关七' })
  await row7.getByRole('button', { name: '详情', exact: true }).click()
  const dialog7 = page.getByRole('dialog').filter({ hasText: '网关 #7' })
  await expect(dialog7.locator('[data-test="gateway-devices"]')).toContainText('设备甲')
  failDevices = true
  await dialog7.getByRole('button', { name: '刷新详情', exact: true }).click()
  await expect(dialog7.locator('[data-test="gateway-device-error"]')).toContainText('设备明细读取失败')
  await expect(row7.locator('[data-test="gateway-pending"]')).toContainText('网关待传')
  await dialog7.getByRole('button', { name: '关闭', exact: true }).click()
  const row8 = page.getByRole('row').filter({ hasText: '网关八' })
  await row8.getByRole('button', { name: '详情', exact: true }).click()
  const dialog8 = page.getByRole('dialog').filter({ hasText: '网关 #8' })
  await expect(dialog8.locator('[data-test="gateway-devices"]')).toContainText('设备乙')
  await expect(dialog8.locator('[data-test="gateway-devices"]')).not.toContainText('设备甲')
})

test('device migration keeps ownership update separate from acceptance and does not auto-enable', async ({ page, request }) => {
  const session = await loginApi(request)
  await applySession(page, session)
  let assigned = false, firstDataTs = 0, deviceUpdates = 0
  const source = {
    deviceId: 71, deviceName: '迁移泵', gatewayId: 7, gatewayName: '旧网关', enabled: false,
    disabledSinceTs: Date.now() - 1000, canMove: true, blockReason: null, activeGatewayId: 7, activeGatewayName: '旧网关'
  }
  await page.route(url => url.pathname === '/api/gateways', route => route.fulfill({ json: [gatewayRow(7, '旧网关', { deviceCount: 1 }), gatewayRow(8, '新网关', { deviceCount: 1 })] }))
  await page.route(url => url.pathname === '/api/gateways/7/devices', route => route.fulfill({ json: [{ id: 71, name: '迁移泵', protocol: 'ModbusTcp', enabled: true, tagCount: 2, online: true, error: null, lastPollTs: Date.now() }] }))
  await page.route(url => url.pathname === '/api/gateways/assignments/71', route => {
    if (route.request().method() === 'GET')
      return route.fulfill({ json: assigned ? { ...source, gatewayId: 8, gatewayName: '新网关', activeGatewayId: 8, activeGatewayName: '新网关' } : source })
    assigned = true
    return route.fulfill({ json: {} })
  })
  await page.route(url => url.pathname === '/api/health', route => route.fulfill({
    json: {
      status: 'ok', environment: 'test', serverTime: new Date().toISOString(), uptimeSeconds: 1,
      devices: firstDataTs ? [{ deviceId: 71, name: '迁移泵', online: true, error: null, lastPollTs: firstDataTs, lastCycleMs: 10, tagCount: 2, reconnectAttempts: 0, commFailures: 0 }] : [],
      onlineDevices: firstDataTs ? 1 : 0, totalDevices: 1, configuredTags: 2, busBacklog: 0,
      disk: { root: '', totalGb: 0, freeGb: 0 }, storage: { configDb: '', configDbBytes: 0, historyBytes: 0 }
    }
  }))
  await page.route(url => url.pathname === '/api/devices/71', route => {
    if (route.request().method() === 'PUT') deviceUpdates++
    return route.fulfill({ json: {} })
  })
  await page.goto('/config/gateways')
  const row = page.getByRole('row').filter({ hasText: '旧网关' })
  await row.getByRole('button', { name: '详情', exact: true }).click()
  const details = page.getByRole('dialog').filter({ hasText: '当前由本网关采集的设备' })
  await details.getByRole('row').filter({ hasText: '迁移泵' }).getByRole('button', { name: '更改采集位置' }).click()
  const dialog = page.getByRole('dialog', { name: '更改采集位置', exact: true })
  await expect(dialog.locator('.el-select')).toContainText('网关 #7 · 旧网关')
  await dialog.locator('.el-select').click()
  await page.getByRole('option', { name: '网关 #8 · 新网关', exact: true }).click()
  await dialog.getByRole('button', { name: '保存采集位置' }).click()
  await page.getByRole('button', { name: '确认迁移', exact: true }).click()
  const verify = page.getByRole('dialog', { name: '迁移验收', exact: true })
  await expect(verify).toContainText('保存只完成归属变更')
  await expect(verify).toContainText('目标网关已确认包含该设备的最新配置')
  await expect(verify).toContainText('待启用')
  await expect(verify).toContainText('设备保持停用')
  expect(deviceUpdates).toBe(0)
  firstDataTs = Date.now()
  await verify.getByRole('button', { name: '刷新迁移进度' }).click()
  await expect(verify).toContainText('首条有效数据时间')
  expect(deviceUpdates).toBe(0)
})

test('gateway disable and key rotation show impact scope and block confirmation when it cannot be read', async ({ page, request }) => {
  const session = await loginApi(request)
  await applySession(page, session)
  let impactFail = false
  const impact = {
    gatewayId: 7, name: '一线网关', enabled: true, connected: true, reported: true,
    lastSeenTs: Date.now(), pendingBatches: 4, pendingBytes: 800, oldestPendingTs: Date.now() - 5 * 60000,
    devices: [
      { id: 1, name: '关键泵', critical: true, primary: true, standbyConfigured: false, takenOver: false },
      { id: 2, name: '备用风机', critical: false, primary: false, standbyConfigured: true, takenOver: true }
    ]
  }
  await page.route(url => url.pathname === '/api/gateways', route => route.fulfill({ json: [gatewayRow(7, '一线网关')] }))
  await page.route(url => url.pathname === '/api/gateways/7/devices', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/gateways/7/impact', route => impactFail
    ? route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ message: '影响范围不可用' }) })
    : route.fulfill({ json: impact }))
  await page.goto('/config/gateways')
  const row = page.getByRole('row').filter({ hasText: '一线网关' })
  await row.getByRole('button', { name: '更多网关操作' }).click()
  await page.getByRole('menuitem', { name: '停用网关', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '停用网关', exact: true })
  await expect(dialog).toContainText('当前经它采集的设备')
  await expect(dialog).toContainText('关键泵')
  await expect(dialog).toContainText('已配置备用路径')
  await expect(dialog).toContainText('已确认接管')
  await expect(dialog).toContainText('最近上报的待传')
  await expect(dialog.locator('[data-test="gateway-impact-confirm"]')).toBeEnabled()
  await dialog.getByRole('button', { name: '取消', exact: true }).click()
  impactFail = true
  await row.getByRole('button', { name: '更多网关操作' }).click()
  await page.getByRole('menuitem', { name: '停用网关', exact: true }).click()
  const failed = page.getByRole('dialog', { name: '停用网关', exact: true })
  await expect(failed.locator('[data-test="gateway-impact-error"]')).toContainText('影响范围不可用')
  await expect(failed.locator('[data-test="gateway-impact-confirm"]')).toBeDisabled()
})
