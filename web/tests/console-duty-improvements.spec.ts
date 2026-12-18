import { loginApi, test, expect, type Page } from './fixtures'
import type { HmiLayout, HmiRegion } from '../src/api/hmiLayouts'

const screenDoc = (id: number, name: string) => ({
  id, name, revision: 1, publishedRevision: 1, hasDraftChanges: false, updatedTs: 1, updatedBy: 'admin',
  document: { schemaVersion: 1, width: 800, height: 500, background: '#101b2d', nodes: [] }
})

const layoutOf = (id: number, name: string, revision: number, monitors: HmiRegion[][]): HmiLayout => ({
  id, name, revision, updatedTs: 1, updatedBy: 'admin',
  document: { monitors: monitors.map((regions, index) => ({ name: `屏 ${index + 1}`, columns: 12, rows: 12, regions })) }
})

async function session(page: Page, request: Parameters<typeof loginApi>[0], viewer = false) {
  const auth = await loginApi(request)
  const user = viewer ? { ...auth.user, role: 'Viewer', access: { global: ['View'], areas: [] } } : auth.user
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_locale', 'zh-CN')
    localStorage.setItem('scada_workstation_id', '7')
    localStorage.setItem('scada_workstation', '一号工位')
  }, { token: auth.token, user })
}

async function mockConsole(page: Page, options: {
  layouts: () => HmiLayout[]
  stationLayoutId?: number | null
  alarms?: () => object[]
  summary?: () => object
  screens?: () => object[]
}) {
  await page.route(url => url.pathname === '/api/protocols', route => route.fulfill({
    json: [{ value: 'ModbusTcp', label: 'Modbus TCP', defaultPort: 502, hostPort: true, credentials: false, fields: [], addressPlaceholder: '40001' }]
  }))
  await page.route(url => url.pathname === '/api/hmi/layouts', route => route.fulfill({ json: options.layouts() }))
  await page.route(url => url.pathname === '/api/hmi/layouts/published-meta', route => route.fulfill({
    json: options.layouts().map(item => ({ id: item.id, name: item.name, revision: item.revision, publishedTs: Date.now() }))
  }))
  await page.route(/\/api\/hmi\/layouts\/\d+$/, route => {
    const id = Number(new URL(route.request().url()).pathname.split('/').at(-1))
    const found = options.layouts().find(item => item.id === id)
    return found ? route.fulfill({ json: found }) : route.fulfill({ status: 404, json: { message: 'not found' } })
  })
  await page.route(url => url.pathname === '/api/hmi/workstations', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/hmi/workstations/resolve', route => route.fulfill({
    json: { workstation: { id: 7, name: '一号工位', description: null, layoutId: options.stationLayoutId ?? null, allowControl: true, updatedTs: 1, updatedBy: 'admin' }, layout: null }
  }))
  const screens = options.screens ?? (() => [screenDoc(930010, '总览')])
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: screens() }))
  await page.route(url => url.pathname === '/api/screens/folders', route => route.fulfill({ json: [] }))
  await page.route(/\/api\/screens\/\d+$/, route => {
    const id = Number(new URL(route.request().url()).pathname.split('/').at(-1))
    return route.fulfill({ json: screenDoc(id, `画面 ${id}`) })
  })
  const alarms = options.alarms ?? (() => [])
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: alarms() }))
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({ json: { items: alarms(), total: alarms().length, offset: 0, limit: 100, truncated: false } }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({
    json: options.summary?.() ?? { unack: 0, acked: 0, rtnUnack: 0, suppressed: 0, shelved: 0, flood: false }
  }))
  await page.route(url => url.pathname === '/api/areas', route => route.fulfill({ json: [{ id: 1, name: '一区' }, { id: 2, name: '二区' }] }))
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarm-shelves', route => route.fulfill({ json: [] }))
}

test('workstation-bound console locks layout for operators and blocks direct layout URLs', async ({ page, request }) => {
  test.setTimeout(60000)
  await session(page, request, true)
  const layouts = () => [
    layoutOf(930001, '一号布局', 1, [[{ id: 'alarms', kind: 'alarmList', row: 1, col: 1, rowSpan: 12, colSpan: 12 }]]),
    layoutOf(930002, '二号布局', 1, [[{ id: 'alarms', kind: 'alarmList', row: 1, col: 1, rowSpan: 12, colSpan: 12 }]])
  ]
  await mockConsole(page, { layouts, stationLayoutId: 930001 })
  await page.goto('/console/930002')
  await expect(page.locator('.console-title')).toHaveText('一号布局', { timeout: 20000 })
  await expect(page.locator('[data-test="console-version"]')).toHaveText('运行版本 V1', { timeout: 20000 })
  await expect(page.locator('[data-test="console-layout-locked"]')).toBeVisible()
  await expect(page.locator('[data-test="console-layout-temporary"]')).toHaveCount(0)
  await page.locator('[data-test="console-layout"]').click()
  await expect(page.getByRole('option', { name: '二号布局', exact: true })).toHaveCount(0)
})

test('authorized temporary layout switches require confirmation and can return to the assigned layout', async ({ page, request }) => {
  test.setTimeout(60000)
  await session(page, request)
  const layouts = () => [
    layoutOf(930001, '一号布局', 1, [[{ id: 'alarms', kind: 'alarmList', row: 1, col: 1, rowSpan: 12, colSpan: 12 }]]),
    layoutOf(930002, '二号布局', 1, [[{ id: 'alarms', kind: 'alarmList', row: 1, col: 1, rowSpan: 12, colSpan: 12 }]])
  ]
  await mockConsole(page, { layouts, stationLayoutId: 930001 })
  await page.goto('/console')
  await expect(page.locator('.console-title')).toHaveText('一号布局', { timeout: 20000 })
  await expect(page.locator('[data-test="console-layout-locked"]')).toHaveCount(0)
  const choose = async (name: string) => {
    await page.locator('[data-test="console-layout"]').click()
    await page.getByRole('option', { name, exact: true }).evaluate(element => (element as HTMLElement).click())
  }
  await choose('二号布局')
  const box = page.locator('.el-message-box')
  await expect(box).toContainText('临时切换')
  await expect(box).toContainText('一号工位')
  await expect(box).toContainText('一号布局')
  await expect(page.locator('.console-title')).toHaveText('一号布局', { timeout: 20000 })
  await box.getByRole('button', { name: '取消', exact: true }).click()
  await expect(page.locator('.console-title')).toHaveText('一号布局', { timeout: 20000 })

  await choose('二号布局')
  await page.locator('.el-message-box').getByRole('button', { name: '确认临时切换', exact: true }).click()
  await expect(page.locator('.console-title')).toHaveText('二号布局')
  await expect(page.locator('[data-test="console-layout-temporary"]')).toContainText('一号布局')
  await page.locator('[data-test="console-layout-return"]').click()
  await expect(page.locator('.console-title')).toHaveText('一号布局', { timeout: 20000 })
  await expect(page.locator('[data-test="console-layout-temporary"]')).toHaveCount(0)
})

test('layout updates that close or change regions are marked dangerous and require explicit confirmation', async ({ page, request }) => {
  test.setTimeout(60000)
  await session(page, request)
  let current = layoutOf(930101, '验收布局', 1, [[
    { id: 'main', kind: 'screen', title: '主工艺区', screenId: 930010, row: 1, col: 1, rowSpan: 6, colSpan: 12 },
    { id: 'side', kind: 'screen', title: '将关闭区', screenId: 930010, row: 7, col: 1, rowSpan: 6, colSpan: 12 }
  ]])
  await mockConsole(page, { layouts: () => [current], stationLayoutId: null })
  await page.goto('/console/930101')
  await expect(page.locator('[data-test="console-version"]')).toHaveText('运行版本 V1', { timeout: 20000 })
  await expect(page.locator('[data-test="console-update"]')).toHaveCount(0)

  current = layoutOf(930101, '验收布局二版', 2, [[
    { id: 'main', kind: 'screen', title: '主工艺区', screenId: 930010, row: 1, col: 1, rowSpan: 12, colSpan: 12 }
  ]])
  await page.locator('[data-test="console-refresh"]').click()
  await page.mouse.move(10, 10)
  const notice = page.locator('[data-test="console-update"]')
  await expect(notice).toBeVisible()
  await expect(notice).toHaveAttribute('data-risk', 'danger')
  await expect(notice).toHaveClass(/is-danger/)
  await expect(notice.locator('[data-test="console-update-risk"]')).toContainText('将关闭区')
  await expect(page.locator('[data-test="console-version"]')).toHaveText('运行版本 V1', { timeout: 20000 })

  await notice.locator('button').click()
  const confirm = page.locator('.el-message-box')
  await expect(confirm).toContainText('确认应用危险更新')
  await expect(confirm).toContainText('影响当前监看')
  await page.keyboard.press('Escape')
  await expect(confirm).toBeVisible()
  await confirm.getByRole('button', { name: '取消', exact: true }).click()
  await expect(notice).toBeVisible()
  await expect(page.locator('[data-test="console-version"]')).toHaveText('运行版本 V1', { timeout: 20000 })

  await notice.locator('button').click()
  await page.locator('.el-message-box').getByRole('button', { name: '确认应用并关闭受影响区域', exact: true }).click()
  await expect(page.locator('.console-title')).toHaveText('验收布局二版')
  await expect(page.locator('[data-test="console-version"]')).toHaveText('运行版本 V2')
  await expect(page.locator('[data-test="region-side"]')).toHaveCount(0)

  current = layoutOf(930101, '验收布局三版', 3, [[
    { id: 'main', kind: 'screen', title: '主工艺区-改名', screenId: 930010, row: 1, col: 1, rowSpan: 12, colSpan: 12 }
  ]])
  await page.locator('[data-test="console-refresh"]').click()
  await page.mouse.move(10, 10)
  await expect(notice).toBeVisible()
  await expect(notice).toHaveAttribute('data-risk', 'normal')
  await expect(notice).not.toHaveClass(/is-danger/)
  await notice.locator('button').click()
  await page.locator('.el-message-box').getByRole('button', { name: '确定', exact: true }).click()
  await expect(page.locator('.console-title')).toHaveText('验收布局三版')
  await expect(page.locator('[data-test="console-version"]')).toHaveText('运行版本 V3')
})

test('alarm list scope and banner links keep plant-wide counts distinct from filtered rows', async ({ page, request }) => {
  test.setTimeout(60000)
  await session(page, request)
  const alarms = () => [
    { id: 41, tagId: 1, deviceId: 1, areas: [1], level: 'Warning', startTs: Date.now() - 3000, endTs: null, ackTs: null, message: '一区压力高' },
    { id: 42, tagId: 2, deviceId: 2, areas: [2], level: 'Critical', startTs: Date.now() - 2000, endTs: null, ackTs: null, message: '二区温度高' },
    { id: 43, tagId: 3, deviceId: 1, areas: [1], level: 'Info', startTs: Date.now() - 1000, endTs: null, ackTs: Date.now() - 500, message: '一区已确认' }
  ]
  const layouts = () => [layoutOf(930201, '报警口径验收', 1, [
    [{ id: 'alarms', kind: 'alarmList', title: '报警总览', row: 1, col: 1, rowSpan: 12, colSpan: 12 }],
    [{ id: 'areaAlarms', kind: 'alarmList', title: '一区报警', alarmAreaId: 1, row: 1, col: 1, rowSpan: 12, colSpan: 12 }]
  ])]
  await mockConsole(page, {
    layouts, stationLayoutId: null, alarms,
    summary: () => ({ unack: 2, acked: 1, rtnUnack: 1, suppressed: 0, shelved: 0, flood: false })
  })
  await page.goto('/console/930201')
  const list = page.locator('[data-test="alarm-list"]')
  await expect(list.locator('[data-test="alarm-list-scope"]')).toHaveText('全厂')
  await expect(page.locator('[data-test="alarm-banner-scope"]')).toHaveText('全厂')
  await expect(page.locator('[data-test="console-unack-link"]')).toHaveAttribute('href', '/alarms?state=unack')
  await expect(page.locator('[data-test="console-active-link"]')).toHaveAttribute('href', '/alarms?state=active')
  await expect(page.locator('[data-test="alarm-returned-count"]')).toHaveAttribute('href', '/alarms?state=rtnUnack')
  await expect(page.locator('[data-test="alarm-banner-count"]')).toContainText('活动未确认 2')
  await expect(page.locator('[data-test="alarm-banner-count"]')).toContainText('全部活动 3')
  await expect(list.locator('.alarm-row')).toHaveCount(3)
  await page.locator('[data-test="alarm-banner-jump"]').click()
  await expect(page.locator('[data-alarm-id="42"] button').first()).toBeFocused()

  await page.locator('[data-test="console-monitor"]').getByText('屏 2', { exact: true }).click()
  await expect(list.locator('[data-test="alarm-list-scope"]')).toHaveText('本区域筛选')
  await expect(list.locator('.alarm-row')).toHaveCount(2)
  await expect(list.locator('.alarm-row .alarm-content', { hasText: '二区温度高' })).toHaveCount(0)
  await expect(list.getByRole('link', { name: '查看全厂报警', exact: true })).toHaveAttribute('href', '/alarms?state=live')
  await expect(page.locator('[data-test="alarm-banner-count"]')).toContainText('活动未确认 2')
  await page.locator('[data-test="alarm-banner-jump"]').click()
  await expect(page).toHaveURL(/\/alarms\?state=unack&focus=42$/)
})

test('main console tracks detached and blocked popup windows and exposes duty shortcuts', async ({ page, request }) => {
  test.setTimeout(60000)
  await session(page, request)
  await page.addInitScript(() => {
    const display = (index: number) => ({ label: `物理屏 ${index + 1}`, availLeft: index * 1600, availTop: 0, availWidth: 1600, availHeight: 900, isPrimary: index === 0 })
    Object.defineProperty(window, 'getScreenDetails', { configurable: true, value: async () => ({ screens: [0, 1].map(display) }) })
    const opened: { closed: boolean; focused: boolean; moveTo(): void; resizeTo(): void; focus(): void }[] = []
    Object.defineProperty(window, '__dutyWindows', { value: opened })
    window.open = () => {
      const handle = { closed: false, focused: false, moveTo() {}, resizeTo() {}, focus() { this.focused = true } }
      opened.push(handle)
      return handle as unknown as Window
    }
  })
  const layouts = () => [layoutOf(930301, '弹窗验收', 1, [
    [{ id: 'main', kind: 'screen', title: '主工艺区', screenId: 930310, row: 1, col: 1, rowSpan: 12, colSpan: 12 }],
    [{ id: 'main', kind: 'screen', title: '主工艺区', screenId: 930310, row: 1, col: 1, rowSpan: 12, colSpan: 12 }]
  ])]
  await mockConsole(page, { layouts, stationLayoutId: null, screens: () => [screenDoc(930310, '总览')] })
  await page.goto('/console/930301')
  const detach = page.getByRole('dialog', { name: '选择显示器', exact: true })
  await page.locator('[data-test="region-window-main"]').click()
  await expect(detach).toBeVisible()
  await detach.locator('.el-radio').first().click()
  await detach.locator('[data-test="monitor-open"]').click()
  await expect(detach).toBeHidden()
  const status = page.locator('[data-test="console-popup-status"]')
  await expect(status).toContainText('开 1')
  await expect(status).toContainText('拦截 0')
  await status.click()
  const item = page.locator('[data-test="console-popup-item"]')
  await expect(item).toHaveCount(1)
  await expect(item).toContainText('总览')
  await expect(item).toContainText('已打开')
  await item.locator('[data-test="console-popup-focus"]').click()
  expect(await page.evaluate(() => (window as unknown as { __dutyWindows: { focused: boolean }[] }).__dutyWindows[0].focused)).toBe(true)

  await page.locator('[data-test="region-window-main"]').click()
  await expect(detach).toBeVisible()
  await expect(detach.locator('.el-radio.is-checked')).toContainText('物理屏 1')
  await detach.getByRole('button', { name: '取消', exact: true }).click()

  await page.evaluate(() => { (window as unknown as { __dutyWindows: { closed: boolean }[] }).__dutyWindows[0].closed = true })
  await expect(status).toHaveCount(0, { timeout: 5000 })

  await page.evaluate(() => { window.open = () => null })
  await page.locator('[data-test="region-window-main"]').click()
  await detach.locator('[data-test="monitor-open"]').click()
  await expect(detach.locator('[data-test="console-window-error"]')).toContainText('浏览器阻止了新窗口')
  await expect(status).toContainText('拦截 1')
  await detach.getByRole('button', { name: '取消', exact: true }).click()
  await status.click()
  await expect(item).toHaveCount(1)
  await expect(item).toContainText('被浏览器拦截')
  await item.locator('[data-test="console-popup-dismiss"]').click()
  await expect(status).toHaveCount(0)

  await page.locator('[data-test="console-more"]').click()
  await expect(page.locator('[data-test="console-handover"]')).toBeVisible()
  await expect(page.locator('[data-test="console-annunciator"]')).toBeVisible()
  await page.locator('[data-test="console-handover"]').click()
  await expect(page).toHaveURL(/\/handover$/)
  await page.goto('/console/930301')
  await page.locator('[data-test="console-more"]').click()
  await page.locator('[data-test="console-annunciator"]').click()
  await expect(page).toHaveURL(/\/config\/annunciators$/)
})
