import { test, expect, type APIRequestContext, type Page, loginApi, applySession } from './fixtures'

function unique(prefix: string) {
  return `${prefix}-${Date.now()}-${Math.random().toString(16).slice(2, 8)}`
}

async function apiPost(request: APIRequestContext, headers: Record<string, string>, url: string, data: unknown) {
  const response = await request.post(url, { headers, data })
  expect(response.ok(), await response.text()).toBeTruthy()
  return response.json()
}

async function setup(page: Page, request: APIRequestContext) {
  const session = await loginApi(request, 'admin', 'admin123')
  await applySession(page, session)
  const area = await apiPost(request, session.headers, '/api/areas', { name: unique('质量区域') })
  const device = await apiPost(request, session.headers, '/api/devices', {
    name: unique('质量设备'), protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502,
    stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 500, enabled: false, areaId: area.id
  })
  const product = await apiPost(request, session.headers, '/api/oee/products', {
    name: unique('质量产品'), code: '', areaId: area.id, idealCycleSec: 60, ratedUnitsPerHour: null, description: ''
  })
  const unit = await apiPost(request, session.headers, '/api/process-units', {
    name: unique('质量工序'), areaId: area.id, description: '', equipmentModules: []
  })
  return { session, area, device, product, unit }
}

async function createDefect(request: APIRequestContext, headers: Record<string, string>) {
  return apiPost(request, headers, '/api/quality/defect-codes', {
    code: unique('DEF'), name: '尺寸超差', category: '尺寸', description: '', enabled: true
  })
}

async function selectOption(page: Page, formLabel: string, optionText: string) {
  const item = page.locator('.el-dialog .el-form-item').filter({ hasText: formLabel }).first()
  await item.locator('.el-select').click()
  await page.locator('.el-select-dropdown:visible .el-select-dropdown__item').filter({ hasText: optionText }).first().click()
}

test('quality scan loads unique batch, refuses a default result, and requires a defect code', async ({ page, request }) => {
  const { session, area, product, unit } = await setup(page, request)
  const defect = await createDefect(request, session.headers)
  const sn = unique('SN')
  await apiPost(request, session.headers, '/api/quality/sn-bindings', {
    sn, batchNo: 'B-100', product: product.name, productId: product.id,
    areaId: area.id, deviceId: null, processUnitId: unit.id, active: true
  })
  await page.goto('/quality')
  await page.locator('[data-test="quality-add"]').click()
  await page.locator('[data-test="quality-scan"]').fill(sn)
  await page.locator('[data-test="quality-scan"]').press('Enter')
  await expect(page.locator('[data-test="quality-scan-status"]')).toContainText('B-100')
  await expect(page.locator('[data-test="quality-batch"]')).toHaveValue('B-100')
  await expect(page.locator('[data-test="quality-result"] input')).toHaveValue('')

  await page.locator('[data-test="quality-save"]').click()
  await expect(page.locator('[data-test="quality-save-error"]')).toContainText('请选择检验结果')

  await page.locator('[data-test="quality-result"]').click()
  await page.locator('.el-select-dropdown:visible .el-select-dropdown__item').filter({ hasText: '不合格' }).click()
  await page.locator('[data-test="quality-save"]').click()
  await expect(page.locator('[data-test="quality-save-error"]')).toContainText('缺陷代码')

  await page.locator('[data-test="quality-defect"]').click()
  await page.locator('.el-select-dropdown:visible .el-select-dropdown__item').filter({ hasText: defect.code }).click()
  await page.locator('[data-test="quality-save"]').click()
  await expect(page.locator('[data-test="quality-records"]')).toContainText(sn)
  await page.locator('[data-test="quality-context"]').first().click()
  await expect(page.locator('[data-test="quality-context-drawer"]')).toBeVisible()
  await expect(page.locator('[data-test="quality-context-drawer"]')).toContainText(sn)
})

test('dashboard device drill opens inspection records with the same filters', async ({ page, request }) => {
  const { session, area, device } = await setup(page, request)
  for (const sn of [unique('SN'), unique('SN')]) {
    await apiPost(request, session.headers, '/api/quality/inspections', {
      sn, batchNo: 'B-200', product: 'P-200', areaId: area.id, deviceId: device.id, tagId: null,
      result: 'Passed', defectCodeId: null, inspector: 'admin', ts: Date.now(), note: ''
    })
  }
  await page.goto('/quality')
  await page.getByRole('tab', { name: '质量看板' }).click()
  await expect(page.locator('[data-test="quality-first-pass-yield"]')).toBeVisible()
  await expect(page.locator('[data-test="quality-product-final-yield"]')).toBeVisible()
  await expect(page.locator('[data-test="quality-open-all-kpi"]')).toBeVisible()
  await expect(page.locator('[data-test="quality-by-process-unit"]')).toBeVisible()
  const row = page.locator('[data-test="quality-by-device"] .el-table__row').filter({ hasText: device.name }).first()
  await expect(row).toBeVisible()
  await row.click()
  await expect(page.getByRole('tab', { name: '检验记录' })).toHaveClass(/is-active/)
  await expect(page.locator('[data-test="quality-device-filter"]')).toContainText(device.name)
  await expect(page.locator('[data-test="quality-records"]')).toContainText(device.name)
})

test('dashboard open and overdue cards drill into the same disposition scope', async ({ page, request }) => {
  const { session, area, product } = await setup(page, request)
  const defect = await createDefect(request, session.headers)
  const recentSn = unique('OPEN-R')
  const oldSn = unique('OPEN-O')
  const recent = await apiPost(request, session.headers, '/api/quality/inspections', {
    sn: recentSn, batchNo: 'B-OPEN', product: product.name, productId: product.id, areaId: area.id,
    deviceId: null, tagId: null, result: 'Failed', defectCodeId: defect.id, inspector: 'admin', ts: Date.now(), note: ''
  })
  const old = await apiPost(request, session.headers, '/api/quality/inspections', {
    sn: oldSn, batchNo: 'B-OPEN', product: product.name, productId: product.id, areaId: area.id,
    deviceId: null, tagId: null, result: 'Failed', defectCodeId: defect.id, inspector: 'admin',
    ts: Date.now() - 40 * 86400000, note: ''
  })
  for (const id of [recent.id, old.id]) {
    await apiPost(request, session.headers, `/api/quality/inspections/${id}/disposition`, {
      owner: 'admin', basis: '看板下钻试验', dueTs: Date.now() - 3600000
    })
  }

  await page.goto('/quality')
  await page.getByRole('tab', { name: '质量看板' }).click()
  await page.locator('[data-test="quality-dashboard-product"]').click()
  await page.locator('.el-select-dropdown:visible .el-select-dropdown__item').filter({ hasText: product.name }).click()
  await expect(page.locator('[data-test="quality-pending-kpi"]')).toContainText('1')
  await expect(page.locator('[data-test="quality-open-all-kpi"]')).toContainText('2')
  await expect(page.locator('[data-test="quality-overdue-kpi"]')).toContainText('1')
  await expect(page.locator('[data-test="quality-overdue-all-kpi"]')).toContainText('2')

  await page.locator('[data-test="quality-pending-kpi"]').click()
  await expect(page.getByRole('tab', { name: '检验记录' })).toHaveClass(/is-active/)
  await expect(page.locator('[data-test="quality-open-filter"]')).toBeVisible()
  await expect(page.locator('[data-test="quality-records"]')).toContainText(recentSn)
  await expect(page.locator('[data-test="quality-records"]')).not.toContainText(oldSn)

  await page.getByRole('tab', { name: '质量看板' }).click()
  await page.locator('[data-test="quality-open-all-kpi"]').click()
  await expect(page.locator('[data-test="quality-all-time-filter"]')).toBeVisible()
  await expect(page.locator('[data-test="quality-records"]')).toContainText(recentSn)
  await expect(page.locator('[data-test="quality-records"]')).toContainText(oldSn)
})

test('standard load failure keeps entered content and blocks a pass result', async ({ page, request }) => {
  const { session, area, product, unit } = await setup(page, request)
  const sn = unique('STD-FAIL')
  await apiPost(request, session.headers, '/api/quality/sn-bindings', {
    sn, batchNo: 'B-STD', product: product.name, productId: product.id,
    areaId: area.id, deviceId: null, processUnitId: unit.id, active: true
  })
  await page.route('**/api/quality/standards/active**', route => route.fulfill({
    status: 500, contentType: 'application/json', body: JSON.stringify({ message: '标准服务暂时不可用' })
  }))
  await page.goto('/quality')
  await page.locator('[data-test="quality-add"]').click()
  await page.locator('[data-test="quality-scan"]').fill(sn)
  await page.locator('[data-test="quality-scan"]').press('Enter')
  await expect(page.locator('[data-test="quality-standard-load-error"]')).toBeVisible()
  await page.locator('[data-test="quality-result"]').click()
  await page.locator('.el-select-dropdown:visible').getByRole('option', { name: '合格', exact: true }).click()
  await page.locator('[data-test="quality-save"]').click()
  await expect(page.locator('[data-test="quality-save-error"]')).toContainText('检验标准加载失败')
})

test('nonconformance disposition flows to closure while the original result stays failed', async ({ page, request }) => {
  const { session, area } = await setup(page, request)
  const defect = await createDefect(request, session.headers)
  const sn = unique('SN')
  const created = await apiPost(request, session.headers, '/api/quality/inspections', {
    sn, batchNo: 'B-300', product: 'P-300', areaId: area.id, deviceId: null, tagId: null,
    result: 'Failed', defectCodeId: defect.id, inspector: 'admin', ts: Date.now(), note: '首检不合格'
  })
  await page.goto('/quality')
  const row = page.locator('[data-test="quality-records"] .el-table__row').filter({ hasText: sn })
  await expect(row).toBeVisible()
  await row.locator('[data-test="quality-disposition"]').click()
  await page.locator('[data-test="quality-disposition-basis"]').fill('返工处理')
  await page.locator('[data-test="quality-disposition-submit"]').click()
  await expect(page.locator('.el-dialog').filter({ hasText: '不合格处置' })).toContainText('待处置')

  await page.locator('.el-dialog').filter({ hasText: '不合格处置' }).locator('.el-form-item').filter({ hasText: '处置依据' }).locator('textarea').fill('返工处理')
  await page.locator('[data-test="quality-disposition-decide"]').click()
  await expect(page.locator('.el-dialog').filter({ hasText: '不合格处置' })).toContainText('返工中')

  await page.locator('[data-test="quality-recheck"]').click()
  await page.locator('[data-test="quality-recheck-result"]').click()
  await page.locator('.el-select-dropdown:visible').getByRole('option', { name: '合格', exact: true }).click()
  await page.locator('[data-test="quality-recheck-save"]').click()
  await expect(page.locator('.el-dialog').filter({ hasText: '不合格处置' })).toContainText('待结案')

  await page.locator('[data-test="quality-disposition-close"]').click()
  await expect(page.locator('.el-dialog').filter({ hasText: '不合格处置' })).toContainText('已结案')

  const inspected = await request.get(`/api/quality/inspections?sn=${encodeURIComponent(sn)}&from=${Date.now() - 3600000}&to=${Date.now() + 60000}`, { headers: session.headers })
  expect(inspected.ok()).toBeTruthy()
  const pageData = await inspected.json()
  const original = pageData.items.find((item: { id: number }) => item.id === created.id)
  expect(original.result).toBe('Failed')
  expect(original.dispositionStatus).toBe('Closed')
})

test('standard editor creates a product-and-process standard with tolerance items', async ({ page, request }) => {
  const { session, product, unit } = await setup(page, request)
  await page.goto('/quality')
  await page.getByRole('tab', { name: '检验标准' }).click()
  await page.locator('[data-test="quality-standard-add"]').click()
  const name = unique('标准')
  await page.locator('[data-test="quality-standard-name"]').fill(name)
  await selectOption(page, '产品', product.name)
  await selectOption(page, '工序', unit.name)
  await page.locator('[data-test="quality-standard-item-name-0"]').fill('长度')
  await page.locator('[data-test="quality-standard-item-unit-0"]').fill('mm')
  await page.locator('[data-test="quality-standard-item-nominal-0"] input').fill('10')
  await page.locator('[data-test="quality-standard-item-lower-0"] input').fill('-0.1')
  await page.locator('[data-test="quality-standard-item-upper-0"] input').fill('0.1')
  await page.locator('[data-test="quality-standard-save"]').click()
  await expect(page.locator('[data-test="quality-standards"]')).toContainText(name)
  const standards = await request.get(`/api/quality/standards?productId=${product.id}&processUnitId=${unit.id}`, { headers: session.headers })
  expect(standards.ok()).toBeTruthy()
  const rows = await standards.json()
  expect(rows[0].items[0].name).toBe('长度')
})