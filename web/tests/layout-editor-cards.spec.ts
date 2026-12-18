import { test, expect, type Page, mockProtocolCatalog } from './fixtures'
import type { HmiLayout, HmiMonitor, HmiRegion, HmiWorkstation } from '../src/api/hmiLayouts'

const region = (id = 'pump', overrides: Partial<HmiRegion> = {}): HmiRegion => ({ id, kind: 'screen', screenId: 10, title: '监视泵组', row: 1, col: 1, rowSpan: 2, colSpan: 2, ...overrides })
const monitor = (name: string, regions = [region()]): HmiMonitor => ({ name, rows: 4, columns: 4, previewWidth: 1920, previewHeight: 1080, regions })
async function fixture(page: Page, monitors = [monitor('主屏'), monitor('副屏', [region('nav', { kind: 'navigation', screenId: null, row: 3, col: 1, rowSpan: 2, colSpan: 4 })])]) {
  page.on('dialog', dialog => void dialog.accept())
  await page.addInitScript(() => {
    localStorage.setItem('scada_token', 'layout-editor-cards-test')
    localStorage.setItem('scada_user', JSON.stringify({ id: 1, userName: 'admin', displayName: '管理员', role: 'Admin', access: { global: ['View', 'Control', 'AckAlarm', 'Configure', 'ManageUsers', 'System'], areas: [] } }))
    localStorage.setItem('scada_locale', 'zh-CN')
    localStorage.setItem('scada_workstation_id', '77'); localStorage.setItem('scada_workstation', 'OP-A')
  })
  const first: HmiLayout = { id: 501, name: '泵站草稿', revision: 7, updatedTs: 1, updatedBy: 'admin', document: { monitors }, publishedRevision: 5, publishedName: '生产运行布局', hasDraftChanges: true }
  const layouts: HmiLayout[] = [first, { ...structuredClone(first), id: 502, name: '备用布局', publishedName: '备用布局', hasDraftChanges: false }, { ...structuredClone(first), id: 503, name: '新建草稿', publishedRevision: null, publishedName: null }]
  const stations: HmiWorkstation[] = [{ id: 77, name: 'OP-A', description: '主控制室', layoutId: 501, allowControl: true, updatedTs: 1000, updatedBy: 'admin' }, { id: 78, name: 'OP-B', description: '观察工位', layoutId: 501, allowControl: false, updatedTs: 1001, updatedBy: 'admin' }]
  const state = { layouts, stations, saved: [] as HmiLayout[], stationWrites: [] as Record<string, unknown>[], deletes: [] as string[], stationDeletes: [] as string[], failStations: false, conflict: false, publications: 0 }
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url()), path = url.pathname, method = route.request().method()
    if (path === '/api/hmi/layouts' && method === 'GET') return route.fulfill({ json: state.layouts })
    if (path === '/api/hmi/layouts' && method === 'POST') {
      const body = route.request().postDataJSON(); state.saved.push(body)
      const created = { ...body, id: 601, revision: 1, updatedTs: 2, updatedBy: 'admin', publishedRevision: null }
      state.layouts.push(created); return route.fulfill({ json: created })
    }
    if (/^\/api\/hmi\/layouts\/\d+\/delete-impact$/.test(path)) {
      const id = Number(path.split('/').at(-2))
      const layout = state.layouts.find(item => item.id === id)
      return route.fulfill({ json: { layoutId: id, revision: layout?.revision ?? 0, workstations: state.stations.filter(station => station.layoutId === id) } })
    }
    if (/^\/api\/hmi\/layouts\/\d+$/.test(path)) {
      const index = state.layouts.findIndex(layout => layout.id === Number(path.split('/').at(-1))), layout = state.layouts[index]
      if (method === 'GET') return route.fulfill({ json: layout })
      if (method === 'PUT') {
        const body = route.request().postDataJSON(); state.saved.push(body)
        if (state.conflict) return route.fulfill({ status: 409, json: { message: '布局已被他人修改' } })
        Object.assign(layout, body, { revision: layout.revision + 1 }); return route.fulfill({ json: layout })
      }
      if (method === 'DELETE') { state.deletes.push(url.searchParams.get('revision') ?? ''); state.layouts.splice(index, 1); return route.fulfill({ status: 204 }) }
    }
    if (path.endsWith('/publish')) { state.publications++; return route.fulfill({ json: state.layouts[0] }) }
    if (path.endsWith('/versions')) return route.fulfill({ json: [] })
    if (path.includes('/versions/')) return route.fulfill({ json: { ...first, revision: 5, publishedTs: 1, publishedBy: 'admin', note: '生产版本', kind: 'publish' } })
    if (path === '/api/hmi/workstations' && method === 'POST') {
      const body = route.request().postDataJSON(); state.stationWrites.push(body)
      const created = { ...body, id: 900, updatedTs: 2000, updatedBy: 'admin' }
      state.stations.push(created); return route.fulfill({ json: created })
    }
    if (path === '/api/hmi/workstations') return state.failStations ? route.fulfill({ status: 500, json: { message: '工位读取失败' } }) : route.fulfill({ json: state.stations })
    if (/^\/api\/hmi\/workstations\/\d+$/.test(path)) {
      const index = state.stations.findIndex(station => station.id === Number(path.split('/').at(-1)))
      if (method === 'DELETE') { state.stationDeletes.push(url.searchParams.get('updatedTs') ?? ''); state.stations.splice(index, 1); return route.fulfill({ status: 204 }) }
      const body = route.request().postDataJSON(); state.stationWrites.push(body)
      Object.assign(state.stations[index], body, { updatedTs: state.stations[index].updatedTs + 1 }); return route.fulfill({ json: state.stations[index] })
    }
    if (path === '/api/screens') return route.fulfill({ json: [{ id: 10, name: '已发布画面', publishedRevision: 2 }] })
    if (path === '/api/auth/site-info') return route.fulfill({ json: { siteName: '测试项目', demoMode: false } })
    if (path === '/api/license') return route.fulfill({ json: { status: 'Active', blocked: false } })
    if (path === '/api/health') return route.fulfill({ json: { status: 'ok' } })
    if (path === '/api/alarms/summary') return route.fulfill({ json: { unack: 0, acked: 0, rtnUnack: 0, flood: false } })
    return route.fulfill({ json: [] })
  })
  await mockProtocolCatalog(page)
  return state
}
const control = (page: Page, name: string) => page.locator(`[data-test="${name}"]:visible`)
const cards = (page: Page) => page.locator('[data-test="layout-card"]')
async function openEditor(page: Page) {
  await page.goto('/config/layouts')
  await page.locator('[data-test="layouts"]').getByRole('button', { name: '编辑', exact: true }).first().click()
  await expect(control(page, 'layout-region')).toHaveCount(1)
  await control(page, 'layout-advanced-toggle').click()
}

test('copy and paste keep a snapshot, use free rectangles and unique IDs, and undo each insertion', async ({ page }) => {
  const state = await fixture(page)
  await openEditor(page)
  await control(page, 'layout-copy-region').click()
  await control(page, 'region-title').fill('源区域新标题')
  await control(page, 'layout-paste-region').click()
  await expect(control(page, 'region-id')).toHaveValue('pump_copy')
  await expect(control(page, 'region-title')).toHaveValue('监视泵组')
  await expect(control(page, 'region-col').locator('input')).toHaveValue('3')
  await expect(control(page, 'region-col-span').locator('input')).toHaveValue('2')
  await control(page, 'layout-paste-region').click()
  await expect(control(page, 'region-id')).toHaveValue('pump_copy2')
  await expect(control(page, 'region-row').locator('input')).toHaveValue('3')
  await control(page, 'layout-undo').click()
  await expect(control(page, 'layout-region')).toHaveCount(2)
  await control(page, 'layout-redo').click()
  await expect(control(page, 'region-id')).toHaveValue('pump_copy2')
  await page.keyboard.press('Control+s')
  await expect(page.locator('[data-test="layout-dialog"]')).toBeHidden()
  expect(state.saved[0].document.monitors[0].regions).toMatchObject([
    { id: 'pump', title: '源区域新标题', row: 1, col: 1 },
    { id: 'pump_copy', kind: 'screen', screenId: 10, title: '监视泵组', row: 1, col: 3, rowSpan: 2, colSpan: 2 },
    { id: 'pump_copy2', row: 3, col: 1 }
  ])
  expect(state.publications).toBe(0)
})

test('keyboard copy and paste work across monitors without modifying the source', async ({ page }) => {
  const state = await fixture(page)
  const original = structuredClone(state.layouts[0].document.monitors[0])
  await openEditor(page)
  await control(page, 'layout-region').focus(); await page.keyboard.press('Control+c')
  await page.getByRole('tab', { name: '副屏', exact: true }).click()
  await page.keyboard.press('Control+v')
  await expect(control(page, 'region-id')).toHaveValue('pump_copy')
  await expect(control(page, 'region-row').locator('input')).toHaveValue('1')
  await page.keyboard.press('Control+z')
  await expect(control(page, 'layout-region')).toHaveCount(1)
  await page.keyboard.press('Control+Shift+z')
  await expect(control(page, 'layout-region')).toHaveCount(2)
  await control(page, 'layout-save').click()
  expect(state.saved[0].document.monitors[0]).toEqual(original)
  expect(state.saved[0].document.monitors[1].regions[1]).toMatchObject({ id: 'pump_copy', screenId: 10, row: 1, col: 1, rowSpan: 2, colSpan: 2 })
})

test('duplicate, delete and save shortcuts respect text inputs and preserve optimistic conflicts', async ({ page }) => {
  const state = await fixture(page)
  await openEditor(page)
  await control(page, 'region-title').fill('原始标题')
  await page.keyboard.press('Control+d')
  await expect(control(page, 'layout-region')).toHaveCount(1)
  await control(page, 'region-title').press('Delete')
  await expect(control(page, 'layout-region')).toHaveCount(1)
  await control(page, 'layout-region').focus(); await page.keyboard.press('Control+d')
  await expect(control(page, 'layout-region')).toHaveCount(2)
  await expect(control(page, 'region-title')).toHaveValue('原始标题')
  await page.keyboard.press('Delete')
  await expect(control(page, 'layout-region')).toHaveCount(1)
  await control(page, 'layout-region').focus(); await page.keyboard.press('Backspace')
  await expect(control(page, 'layout-region')).toHaveCount(1)
  state.conflict = true
  await control(page, 'region-title').fill('快捷保存的标题')
  await page.keyboard.press('Control+s')
  await expect(control(page, 'layout-save-error')).toContainText('服务器草稿已更新')
  await expect(control(page, 'layout-save')).toBeDisabled()
  await page.keyboard.press('Control+s')
  await expect(control(page, 'region-title')).toHaveValue('快捷保存的标题')
  expect(state.saved).toHaveLength(1)
  expect(state.saved[0]).toMatchObject({ revision: 7, document: { monitors: [{ regions: [{ title: '快捷保存的标题' }] }, {}] } })
  expect(state.publications).toBe(0)
})

for (const scenario of ['full', 'limit', 'small'] as const) {
  test(`paste and duplicate cannot create overlap or exceed limits when target is ${scenario}`, async ({ page }) => {
    const source = monitor('来源', [region('x'.repeat(40))])
    const target = scenario === 'full' ? monitor('目标', [region('left', { rowSpan: 4, colSpan: 3 })])
      : scenario === 'limit' ? { ...monitor('目标', Array.from({ length: 16 }, (_, i) => region(`r${i}`, { row: 1, col: 1, rowSpan: 1, colSpan: 1 }))), rows: 24, columns: 24 }
      : { ...monitor('目标', []), columns: 1, rows: 1 }
    const state = await fixture(page, [source, target])
    await openEditor(page)
    await control(page, 'layout-copy-region').click()
    await page.getByRole('tab', { name: /目标/ }).click()
    await expect(control(page, 'layout-paste-region')).toBeDisabled()
    const undo = control(page, 'layout-undo')
    await expect(undo).toBeDisabled()
    await page.keyboard.press('Control+v')
    await expect(undo).toBeDisabled()
    await expect(control(page, 'layout-region')).toHaveCount(target.regions.length)
    expect(state.saved).toHaveLength(0)
    await page.getByRole('tab', { name: '来源', exact: true }).click()
    await control(page, 'layout-duplicate-region').click()
    await expect(control(page, 'region-id')).toHaveValue('x'.repeat(35) + '_copy')
    await control(page, 'layout-undo').click()
    await expect(control(page, 'layout-region')).toHaveCount(1)
  })
}

test('monitor ordering keeps the active region and configuration through undo, redo and saving', async ({ page }) => {
  const state = await fixture(page, [monitor('一屏'), monitor('二屏', [region('nav', { kind: 'navigation' }), region('alarms', { kind: 'alarmList', col: 3 })]), monitor('三屏')])
  const original = structuredClone(state.layouts[0].document.monitors)
  await openEditor(page)
  await expect(control(page, 'layout-monitor-previous')).toBeDisabled()
  await page.getByRole('tab', { name: '二屏', exact: true }).click()
  await control(page, 'layout-pick-region-1').click()
  await control(page, 'layout-monitor-previous').click()
  await expect(page.getByRole('tab', { name: '二屏', exact: true })).toHaveAttribute('aria-selected', 'true')
  await expect(control(page, 'region-id')).toHaveValue('alarms')
  await control(page, 'layout-undo').click()
  await expect(page.getByRole('tab', { name: '二屏', exact: true })).toHaveAttribute('aria-selected', 'true')
  await expect(control(page, 'region-id')).toHaveValue('alarms')
  await control(page, 'layout-redo').click()
  await control(page, 'layout-monitor-next').click(); await control(page, 'layout-monitor-next').click()
  await expect(control(page, 'layout-monitor-next')).toBeDisabled()
  await expect(control(page, 'region-id')).toHaveValue('alarms')
  await page.screenshot({ path: test.info().outputPath('layout-editor-actions-desktop.png'), animations: 'disabled' })
  await control(page, 'layout-save').click()
  expect(state.saved[0].document.monitors).toEqual([original[0], original[2], original[1]])
})

test('mobile cards expose preview, publication, assignments and filtering without horizontal tables', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const state = await fixture(page)
  state.layouts[0].name = '泵站草稿名称较长用于验证自动换行'.repeat(3)
  await page.goto('/config/layouts')
  await expect(cards(page)).toHaveCount(3)
  await expect(page.locator('[data-test="layouts"], [data-test="stations"]')).toHaveCount(0)
  const card = cards(page).first()
  await expect(card).toContainText('生产运行布局')
  await expect(card).toContainText('草稿有变更')
  await expect(card.getByRole('img')).toHaveCount(2)
  await card.locator('summary').click()
  await expect(card).toContainText('OP-A'); await expect(card).toContainText('主控制室')
  await expect(card).toContainText('本机'); await expect(card).toContainText('只监视')
  await page.locator('[data-test="layouts-search"]').fill('生产运行')
  await expect(cards(page)).toHaveCount(1)
  await page.locator('[data-test="layouts-status-filter"]').click()
  await page.getByRole('option', { name: '未发布', exact: true }).click()
  await expect(page.locator('[data-test="layout-cards-empty"]')).toContainText('没有符合筛选条件')
  await page.locator('[data-test="layouts-reset-filters"]').click()
  await expect(cards(page)).toHaveCount(3)
  await expect(page.locator('[data-test="layout-open-503"]')).toBeDisabled()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
  await page.screenshot({ path: test.info().outputPath('layout-cards-mobile.png'), animations: 'disabled' })
})

test('mobile layout cards keep edit, copy, publish, history and revision-protected deletion', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const state = await fixture(page)
  await page.goto('/config/layouts')
  await cards(page).first().getByRole('button', { name: '编辑', exact: true }).click()
  await expect(control(page, 'layout-name')).toHaveValue('泵站草稿')
  await page.locator('[data-test="layout-dialog"]').getByRole('button', { name: '取消', exact: true }).click()
  await page.locator('[data-test="layout-more-501"]').click(); await page.locator('[data-test="layout-copy-501"]').click()
  await expect(control(page, 'layout-name')).toHaveValue('泵站草稿 副本')
  await control(page, 'layout-save').click()
  expect(state.saved[0].id).toBeUndefined()
  await page.locator('[data-test="layout-publish-501"]').click()
  await expect(control(page, 'layout-impact')).toContainText('OP-A')
  await page.locator('[data-test="layout-lifecycle-dialog"]').getByRole('button', { name: '关闭', exact: true }).click()
  await page.locator('[data-test="layout-more-501"]').click(); await page.locator('[data-test="layout-history-501"]').click()
  await expect(control(page, 'layout-version-list')).toBeVisible()
  await page.locator('[data-test="layout-lifecycle-dialog"]').getByRole('button', { name: '关闭', exact: true }).click()
  await page.locator('[data-test="layout-more-503"]').click(); await page.locator('[data-test="layout-delete-503"]').click()
  await page.locator('.el-message-box').getByRole('button', { name: '确定', exact: true }).click()
  await expect(cards(page).filter({ hasText: '新建草稿' })).toHaveCount(0)
  expect(state.deletes).toEqual(['7'])
  expect(state.publications).toBe(0)
})

test('new workstation starts unassigned and monitor-only', async ({ page }) => {
  const state = await fixture(page)
  await page.goto('/config/layouts')
  await page.locator('[data-test="station-new"]').click()
  await expect(page.locator('[data-test="station-control"]').getByRole('switch')).not.toBeChecked()
  await page.locator('[data-test="station-name"]').fill('OP-NEW')
  await page.locator('[data-test="station-save"]').click()
  expect(state.stationWrites[0]).toMatchObject({ name: 'OP-NEW', layoutId: null, allowControl: false })
})

test('mobile workstation cards retain local identity, permissions and timestamp-protected changes', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const state = await fixture(page)
  state.stations[1].description = '观察工位描述'.repeat(30)
  await page.goto('/config/layouts')
  const card = page.locator('[data-test="station-card"][data-station-id="78"]')
  await expect(card).toContainText('只监视')
  await expect(card).toContainText('生产运行布局')
  await card.locator('[data-test="station-local-OP-B"]').click()
  await expect(card).toContainText('本机')
  await expect(card.locator('[data-test="station-local-OP-B"]')).toBeDisabled()
  await expect(page.locator('[data-test="local-workstation-summary"]')).toContainText('OP-B')
  await card.getByRole('button', { name: '编辑', exact: true }).click()
  await control(page, 'station-name').fill('OP-B-RENAMED')
  await page.locator('[data-test="station-control"]').click()
  await control(page, 'station-save').click()
  await expect(card).toContainText('OP-B-RENAMED')
  expect(state.stationWrites[0]).toMatchObject({ expectedUpdatedTs: 1001, allowControl: true })
  await card.scrollIntoViewIfNeeded()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
  await page.screenshot({ path: test.info().outputPath('station-cards-mobile.png'), animations: 'disabled' })
  await card.getByRole('button', { name: '删除', exact: true }).click()
  await page.locator('.el-message-box').getByRole('button', { name: '确定', exact: true }).click()
  await expect(card).toHaveCount(0)
  expect(state.stationDeletes).toEqual(['1002'])
  expect(await page.evaluate(() => localStorage.getItem('scada_workstation_id'))).toBeNull()
})

test('mobile assignment errors stay unknown, and resizing preserves search and closes menus', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const state = await fixture(page); state.failStations = true
  await page.goto('/config/layouts')
  await expect(cards(page).first().locator('[data-test="layout-usage"]')).toContainText('待校验')
  await expect(page.locator('[data-test="station-cards-empty"]')).toContainText('工位读取失败')
  await expect(page.locator('[data-test="layouts-usage-filter"]').getByRole('combobox')).toBeDisabled()
  await page.locator('[data-test="layouts-search"]').fill('备用')
  await page.locator('[data-test="layout-more-502"]').click()
  await expect(page.locator('[data-test="layout-publish-502"]')).toBeVisible()
  await page.setViewportSize({ width: 1600, height: 1000 })
  await expect(page.locator('[data-test="layouts"] .el-table__row')).toHaveCount(1)
  await expect(page.locator('[data-test="layout-publish-502"]')).toBeHidden()
  await expect(page.locator('[data-test="layouts-search"]')).toHaveValue('备用')
  await page.setViewportSize({ width: 390, height: 844 })
  await expect(cards(page)).toHaveCount(1)
})

test('touch controls copy across monitors and reorder them inside the mobile editor', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const state = await fixture(page)
  await page.goto('/config/layouts')
  await cards(page).first().getByRole('button', { name: '编辑', exact: true }).click()
  await control(page, 'layout-advanced-toggle').click()
  await control(page, 'layout-region-properties').locator(':scope > summary').click()
  await control(page, 'layout-copy-region').click()
  await page.getByRole('tab', { name: '副屏', exact: true }).click()
  await control(page, 'layout-monitor-settings').locator(':scope > summary').click()
  await control(page, 'layout-paste-region').click()
  await expect(control(page, 'region-id')).toHaveValue('pump_copy')
  await control(page, 'layout-monitor-previous').click()
  await expect(control(page, 'region-id')).toHaveValue('pump_copy')
  expect((await control(page, 'layout-copy-region').boundingBox())!.height).toBeGreaterThanOrEqual(44)
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
  await page.screenshot({ path: test.info().outputPath('layout-editor-actions-mobile.png'), animations: 'disabled' })
  await control(page, 'layout-save').click()
  expect(state.saved[0].document.monitors.map(monitor => monitor.name)).toEqual(['副屏', '主屏'])
  expect(state.saved[0].document.monitors[0].regions[1].id).toBe('pump_copy')
})
