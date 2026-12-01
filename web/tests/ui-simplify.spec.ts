import { test, expect, loginApi, applySession } from './fixtures'

const CAPACITY_WARNING = { code: 'history_config_capacity_risk', message: 'History planning scenario exceeds the size/disk budget: 9000 tags, about 900 samples/s.' }

test('overview shows a short localized capacity warning and links to the system health details', async ({ page, request }) => {
  await applySession(page, await loginApi(request))
  await page.route(url => url.pathname === '/api/health', async route => {
    const response = await route.fetch()
    route.fulfill({ response, json: { ...(await response.json()), warnings: [CAPACITY_WARNING] } })
  })
  await page.goto('/overview')
  const warning = page.locator('[data-test="overview-health-warning"]')
  await expect(warning).toContainText('历史库可能超出磁盘预算')
  await expect(warning).not.toContainText('History planning scenario')
  await page.locator('[data-test="overview-health-warning-details"]').click()
  await expect(page).toHaveURL(/\/system\?tab=health$/)
  const detail = page.locator('[data-test="system-health-warning"]')
  await expect(detail).toContainText('历史库可能超出磁盘预算')
  await expect(detail).toContainText('History planning scenario')
  await expect(detail).toBeInViewport()
})

test('alarm rule dialog keeps advanced settings folded, localizes rule types and deletes from the more menu', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const device = await (await request.post('/api/devices', {
    headers: auth.headers,
    data: { name: `SIMPLE-Dev-${suffix}`, protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502, stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 3000, enabled: false, areaId: 1 }
  })).json()
  const tag = await (await request.post('/api/tags', {
    headers: auth.headers,
    data: { deviceId: device.id, name: `SIMPLE-T-${suffix}`, area: 'HoldingRegister', address: 10, dataType: 'Float', scale: 1, offset: 0, writable: false, archiveMode: 'OnChange', deadband: 0, archivePeriodSec: 600 }
  })).json()
  const ruleResponse = await request.post('/api/alarm-rules', {
    headers: auth.headers,
    data: { tagId: tag.id, type: 'High', threshold: 80, level: 'Warning', delaySec: 3, recoverDeadband: 0, enabled: true, message: `SIMPLE-R-${suffix}`, cause: '冷却水不足', offDelaySec: 0, suppressMode: 'None' }
  })
  expect(ruleResponse.ok(), await ruleResponse.text()).toBeTruthy()
  await applySession(page, auth)

  await page.goto('/config/rules')
  await page.locator('[data-test="rule-create"]').click()
  await expect(page.locator('[data-test="rule-type"]')).toContainText('高限')
  await expect(page.locator('[data-test="rule-threshold"]')).toBeVisible()
  await expect(page.locator('[data-test="rule-advanced"]')).toBeHidden()
  await expect(page.locator('[data-test="rule-advanced-summary"]')).toContainText('触发延时 3 秒')
  await page.locator('[data-test="rule-type"]').click()
  await expect(page.getByRole('option', { name: '低低限', exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await page.locator('[data-test="rule-advanced-toggle"]').click()
  await expect(page.locator('[data-test="rule-response-time"]')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.locator('[data-test="rule-dialog"] .el-dialog')).toBeHidden()

  const row = page.getByRole('row').filter({ hasText: `SIMPLE-R-${suffix}` })
  await row.getByRole('button', { name: '编辑', exact: true }).click()
  await expect(page.locator('[data-test="rule-advanced"]')).toBeVisible()
  await expect(page.locator('[data-test="rule-cause"] input')).toHaveValue('冷却水不足')
  await page.keyboard.press('Escape')
  await expect(page.locator('[data-test="rule-dialog"] .el-dialog')).toBeHidden()

  await expect(row.getByRole('button', { name: '删除', exact: true })).toHaveCount(0)
  await row.locator('[data-test="rule-more"]').click()
  await page.locator('[data-test="rule-delete"]:visible').click()
  const confirm = page.locator('.el-message-box').filter({ hasText: '确认删除该规则' })
  await expect(confirm).toContainText(`SIMPLE-T-${suffix}`)
  await confirm.getByRole('button', { name: '删除', exact: true }).click()
  await expect(row).toHaveCount(0)
})

test('device list leads with the device name and hides the acquisition path column without standby paths', async ({ page, request }) => {
  const auth = await loginApi(request)
  const created = await request.post('/api/devices', {
    headers: auth.headers,
    data: { name: `SIMPLE-Col-${Date.now()}`, protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502, stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 3000, enabled: false, areaId: 1 }
  })
  expect(created.ok(), await created.text()).toBeTruthy()
  await applySession(page, auth)
  await page.goto('/config/devices')
  const headers = page.locator('[data-test="devices-table"] .el-table__header-wrapper thead th')
  await expect(headers.nth(1)).toContainText('名称')
  await expect(page.locator('[data-test="devices-table"] .el-table__header-wrapper thead')).not.toContainText('活动采集路径')
})
