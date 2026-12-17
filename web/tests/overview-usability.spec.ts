import { test, expect, type Page, type APIRequestContext } from './fixtures'

// 总览易用性：统计卡片从纯展示变为可点击跳转，且支持键盘操作；无权页面保持纯展示。
test('overview usability: stat cards navigate to their pages', async ({ page }) => {
  test.setTimeout(90000)
  await page.goto('/login')
  await page.getByPlaceholder(/用户名/).fill('admin')
  await page.getByPlaceholder(/密码/).fill('admin123')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/overview/)

  // 设备、活动未确认、已恢复、抑制/暂挂、测点、存储可点击；运行时长保持纯展示
  await expect(page.locator('.stat-card.clickable')).toHaveCount(6)
  await expect(page.locator('[data-test="stat-devices"]')).toHaveClass(/clickable/)

  // 设备在线 → 实时监视
  await page.locator('[data-test="stat-devices"]').click()
  await expect(page).toHaveURL(/realtime/)

  // 未确认报警 → 报警页
  await page.goto('/overview')
  await page.locator('[data-test="stat-alarms"]').click()
  await expect(page).toHaveURL(/alarms/)

  // 历史存储 → 系统管理
  await page.goto('/overview')
  await page.locator('[data-test="overview-maintenance"] > summary').click()
  await page.locator('[data-test="stat-storage"]').click()
  await expect(page).toHaveURL(/system/)

  // 键盘可达：聚焦卡片后回车同样跳转
  await page.goto('/overview')
  await page.locator('[data-test="overview-maintenance"] > summary').click()
  await expect(page.locator('[data-test="stat-tags"]')).toHaveAttribute('tabindex', '0')
  await page.locator('[data-test="stat-tags"]').focus()
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/realtime/)
})

// 数据口径回归：未确认报警卡片原先用「列表前 10 条」自己数，超过 10 条就少报（最多显示 10）。
// 现在必须用服务端 /alarms/summary 的全量统计。
test('overview usability: unacknowledged count comes from server summary, not the loaded slice', async ({ page }) => {
  test.setTimeout(60000)
  await page.route('**/api/alarms/page**', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({ items: [], total: 0, offset: 0, limit: 50, capped: false })
  }))
  await page.route('**/api/alarms/summary', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ unack: 42, acked: 3, rtnUnack: 1, shelved: 0, suppressed: 0, chattering: 0, shelvedRules: 0, outOfServiceRules: 0 })
    })
  )
  // 列表只给空数组：模拟「页面拿到的活动报警列表远少于全量统计」
  await page.route(
    (url) => url.pathname === '/api/alarms' && url.searchParams.get('live') === 'true',
    (route) => route.fulfill({ status: 200, contentType: 'application/json', body: '[]' })
  )

  await page.goto('/login')
  await page.getByPlaceholder(/用户名/).fill('admin')
  await page.getByPlaceholder(/密码/).fill('admin123')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/overview/)

  const card = page.locator('[data-test="stat-alarms"]')
  await expect(card.locator('.value')).toHaveText('42', { timeout: 15000 })
  await expect(card).toContainText('当前活动报警 45 条')
})

test('overview lists a severe alarm ahead of a newer info alarm', async ({ page }) => {
  test.setTimeout(60000)
  let priorityFirst = false
  await page.route('**/api/alarms/page**', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({ items: [], total: 0, offset: 0, limit: 50, capped: false })
  }))
  await page.route('**/api/alarms/summary', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ unack: 2, acked: 0, rtnUnack: 0, shelved: 0, suppressed: 0, chattering: 0, shelvedRules: 0, outOfServiceRules: 0 })
    })
  )
  await page.route(
    (url) => url.pathname === '/api/alarms' && url.searchParams.get('live') === 'true',
    (route) => {
      priorityFirst = new URL(route.request().url()).searchParams.get('priorityFirst') === 'true'
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([
          { id: 2, tagId: null, deviceId: null, ruleId: null, level: 'Info', value: 1, startTs: 2_000, endTs: null, ackUser: null, ackTs: null, message: '新的提示' },
          { id: 1, tagId: null, deviceId: null, ruleId: null, level: 'Critical', value: 9, startTs: 1_000, endTs: null, ackUser: null, ackTs: null, message: '老的严重' },
          { id: 5, tagId: null, deviceId: null, ruleId: null, level: 'Warning', value: 3, startTs: 500, endTs: 800, ackTs: null, message: '已恢复待确认' },
          { id: 6, tagId: null, deviceId: null, ruleId: null, level: 'Critical', value: 9, startTs: 9_000, endTs: null, ackTs: 9_100, message: '已确认的严重' },
          { id: 3, level: 'Critical', value: 9, startTs: 3_000, endTs: null, ackTs: null, suppressed: true, message: '被抑制的报警' },
          { id: 4, level: 'Critical', value: 9, startTs: 4_000, endTs: null, ackTs: null, shelved: true, message: '已暂挂的报警' }
        ])
      })
    }
  )
  await page.goto('/login')
  await page.getByPlaceholder(/用户名/).fill('admin')
  await page.getByPlaceholder(/密码/).fill('admin123')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/overview/)
  const rows = page.locator('[data-test="overview-alarms"] .el-table__body tr')
  await expect(rows).toHaveCount(4)
  await expect(rows.nth(0)).toContainText('老的严重')
  await expect(rows.nth(1)).toContainText('已恢复待确认')
  await expect(rows.nth(2)).toContainText('新的提示')
  await expect(rows.nth(3)).toContainText('已确认的严重')
  expect(priorityFirst).toBeTruthy()
})

test('overview shows the refresh error instead of an empty plant', async ({ page }) => {
  test.setTimeout(60000)
  await page.route('**/api/health', route => {
    const url = new URL(route.request().url())
    if (url.pathname !== '/api/health') return route.continue()
    return route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ message: '总览数据不可用' }) })
  })
  await page.goto('/login')
  await page.getByPlaceholder(/用户名/).fill('admin')
  await page.getByPlaceholder(/密码/).fill('admin123')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/overview/)
  await expect(page.locator('[data-test="overview-load-error"]')).toContainText('总览数据不可用')
  await expect(page.getByText('当前没有活动报警')).toHaveCount(0)
  await expect(page.getByText('暂无设备')).toHaveCount(0)
})

test('a failed alarm summary is not shown as zero or as a stale plant total', async ({ page, request }) => {
  test.setTimeout(60000)
  await page.clock.install()
  const response = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(response.ok()).toBeTruthy()
  const body = await response.json()
  await page.addInitScript((data) => {
    localStorage.setItem('scada_token', data.token)
    localStorage.setItem('scada_user', JSON.stringify(data.user))
  }, { token: body.token, user: body.user })

  const many = Array.from({ length: 12 }, (_, index) => ({
    id: index + 1, tagId: null, deviceId: null, ruleId: null, level: 'Warning', value: 1,
    startTs: 10_000 + index, endTs: null, ackUser: null, ackTs: null, message: `报警${index + 1}`, areas: []
  }))
  let summaryMode: 'full' | 'fail' = 'full'
  let list = many
  await page.route('**/api/alarms/page**', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({ items: [], total: 0, offset: 0, limit: 50, capped: false })
  }))
  await page.route('**/api/alarms/summary', (route) => {
    if (summaryMode === 'fail') {
      return route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ message: '报警统计不可用' }) })
    }
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ unack: 4, acked: 1, rtnUnack: 0, shelved: 0, suppressed: 0, chattering: 0, shelvedRules: 0, outOfServiceRules: 0 })
    })
  })
  await page.route(
    (url) => url.pathname === '/api/alarms' && url.searchParams.get('live') === 'true',
    (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(list) })
  )

  await page.goto('/overview')
  const card = page.locator('[data-test="stat-alarms"]')
  await expect(card.locator('.value')).toHaveText('4')
  await expect(card).toContainText('当前活动报警 5 条')
  await expect(page.locator('[data-test="overview-summary-error"]')).toHaveCount(0)
  const bellBadge = page.locator('[data-test="alarm-bell"]').locator('xpath=ancestor::*[contains(@class,"el-badge")]')
  await expect(bellBadge.locator('.el-badge__content')).toHaveText('4')
  await expect(page.locator('[data-test="alarm-count-error"]')).toHaveCount(0)

  summaryMode = 'fail'
  list = many.slice(0, 3)
  await page.clock.fastForward(30_000)
  const summaryAlert = page.locator('[data-test="overview-summary-error"]')
  await expect(summaryAlert).toContainText('报警统计不可用')
  await expect(page.locator('[data-test="overview-freshness"]')).toContainText('失败')
  await expect(page.locator('[data-test="overview-freshness"]')).not.toContainText('等待数据')
  await expect(summaryAlert).toContainText('已加载的报警')
  await expect(card.locator('.value')).toHaveText('3')
  await expect(card).toContainText('当前活动报警 3 条')
  await expect(page.locator('[data-test="overview-alarms"] .el-table__body tr')).toHaveCount(3)
  const stale = page.locator('[data-test="alarm-count-error"]')
  await expect(stale.locator('.el-badge__content')).toHaveText('4')
  await page.locator('[data-test="alarm-bell"]').hover()
  await expect(page.getByRole('tooltip')).toContainText('上次的 4')
})

async function overviewFixture(page: Page, request: APIRequestContext) {
  const login = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(login.ok()).toBeTruthy()
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_sound', 'off')
  }, await login.json())
  const state = {
    healthFails: false, listFails: false, summaryFails: false, tagFails: false, unack: 1,
    floodAreas: [{ areaId: 1, areaName: '动力区', inFlood: true, count: 20, threshold: 12, exitThreshold: 4, suppressedCount: 1, firstOutEventId: 901, windowStartTs: Date.now() - 300000, windowEndTs: Date.now() }]
  }
  const devices = [
    { id: 101, name: '异常泵', online: false, error: '连接超时', lastPollTs: 1_000, lastCycleMs: 0, tagCount: 1, commFailures: 3 },
    { id: 102, name: '运行泵', online: true, error: null, lastPollTs: 2_000, lastCycleMs: 0, tagCount: 1, commFailures: 0 }
  ]
  await page.route('**/api/health', route => route.fulfill({
    status: state.healthFails ? 500 : 200, contentType: 'application/json',
    body: JSON.stringify(state.healthFails ? { message: '采集状态暂不可用' } : {
      status: 'ok', environment: 'Development', uptimeSeconds: 300, serverTime: new Date().toISOString(),
      devices: devices.map(device => ({ ...device, deviceId: device.id })), onlineDevices: 1, totalDevices: 2, configuredTags: 1, busBacklog: 0,
      disk: { freeGb: 30, totalGb: 100 }, storage: { historyBytes: 1024 }
    })
  }))
  await page.route('**/api/alarms/summary', route => route.fulfill({
    status: state.summaryFails ? 500 : 200, contentType: 'application/json',
    body: JSON.stringify(state.summaryFails ? { message: '报警统计暂不可用' } : {
      unack: state.unack, acked: 0, rtnUnack: 7, suppressed: 1, shelved: 2,
      chattering: 0, shelvedRules: 0, outOfServiceRules: 0,
      flood: { count: 20, threshold: 12, inFlood: true, windowStartTs: Date.now() - 300000, windowEndTs: Date.now() },
      floodGuard: {
        anyInFlood: true, autoSuppress: true, firstOut: true, suppressMaxLevel: 'Warning',
        areas: state.floodAreas
      }
    })
  }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({
    status: state.listFails ? 500 : 200, contentType: 'application/json',
    body: JSON.stringify(state.listFails ? { message: '报警列表暂不可用' } : [
      { id: 901, tagId: 501, deviceId: 101, level: 'Critical', value: 95, startTs: 1_000, endTs: null, ackTs: null, message: '出口温度高限' }
    ])
  }))
  await page.route('**/api/alarms/page**', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({ items: [], total: 0, offset: 0, limit: 50, capped: false })
  }))
  await page.route('**/api/tags', route => route.fulfill({
    status: state.tagFails ? 500 : 200,
    contentType: 'application/json',
    body: JSON.stringify(state.tagFails ? { message: '测点目录暂不可用' } : [{ id: 501, deviceId: 101, name: '出口温度', unit: '°C', dataType: 'Float', kind: 'Physical' }])
  }))
  await page.route('**/api/devices', route => route.fulfill({ contentType: 'application/json', body: JSON.stringify(devices) }))
  await page.route('**/api/areas', route => route.fulfill({
    contentType: 'application/json', body: JSON.stringify([{ id: 1, name: '动力区' }])
  }))
  return state
}

test('overview prioritizes actionable alarms on desktop and narrow mobile screens', async ({ page, request }, testInfo) => {
  await overviewFixture(page, request)
  await page.goto('/overview')
  await expect(page.locator('[data-test="stat-returned"]')).toContainText('7')
  await expect(page.locator('[data-test="stat-protection"] .value')).toHaveText('1 / 2')
  await expect(page.locator('[data-test="overview-flood"]')).toContainText('动力区')
  await expect(page.locator('[data-test="health-tag"]')).toHaveCount(0)
  await expect(page.locator('[data-test="header-alarm-flood"]')).toHaveText('报警泛滥')
  await expect(page.locator('[data-test="overview-alarms"]')).toContainText('95.00 °C')
  await expect(page.locator('[data-test="overview-alarms"]')).toContainText('异常泵 / 出口温度')
  await expect(page.locator('[data-test="overview-quick"]')).not.toHaveAttribute('open')
  await expect(page.locator('[data-test="overview-maintenance"]')).not.toHaveAttribute('open')
  await expect(page.locator('[data-test="overview-quick-overview"]')).toHaveCount(0)
  await expect(page.locator('button button')).toHaveCount(0)
  for (const width of [1600, 390, 320]) {
    await page.setViewportSize({ width, height: 844 })
    if (width < 768) await expect(page.locator('[data-test="mobile-menu"]')).toBeVisible()
    await expect.poll(async () => (await page.locator('[data-test="overview-alarm-section"]').boundingBox())!.y).toBeLessThan(760)
    const alarmBox = await page.locator('[data-test="overview-alarm-section"]').boundingBox()
    const deviceBox = await page.locator('[data-test="overview-device-section"]').boundingBox()
    expect(alarmBox!.y).toBeLessThan(760)
    expect(alarmBox!.y).toBeLessThan(deviceBox!.y)
    if (width < 768) {
      await expect(page.locator('[data-test="overview-alarm-cards"]')).toBeVisible()
      await expect(page.locator('[data-test="overview-alarms"]')).toBeHidden()
      await expect(page.locator('[data-test="overview-device-cards"]')).toContainText('连接超时')
    }
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true)
    await page.screenshot({ path: testInfo.outputPath(`overview-${width}.png`), fullPage: true })
  }
})

test('overview refresh failures keep prior device data while alarm counts continue updating', async ({ page, request }) => {
  const state = await overviewFixture(page, request)
  await page.goto('/overview')
  await expect(page.locator('[data-test="stat-alarms"] .value')).toHaveText('1')
  await expect(page.locator('[data-test="overview-stale"]')).toHaveCount(0)
  state.healthFails = true
  state.unack = 8
  await page.locator('[data-test="overview-refresh"]').click()
  await expect(page.locator('[data-test="overview-load-error"]')).toContainText('采集状态暂不可用')
  await expect(page.locator('[data-test="stat-alarms"] .value')).toHaveText('8')
  await expect(page.locator('[data-test="stat-devices"] .value')).toHaveText('1 / 2')
  await expect(page.locator('[data-test="overview-stale"]')).toBeVisible()
  await expect(page.locator('[data-test="overview-devices"]')).toContainText('数据已过期')
  state.healthFails = false
  state.listFails = true
  await page.locator('[data-test="overview-refresh"]').click()
  await expect(page.locator('[data-test="overview-load-error"]')).toHaveCount(0)
  await expect(page.locator('[data-test="overview-list-error"]')).toContainText('报警列表暂不可用')
  await expect(page.locator('[data-test="overview-alarms"]')).toContainText('出口温度高限')
  state.listFails = false
  await page.locator('[data-test="overview-refresh"]').click()
  await expect(page.locator('[data-test="overview-stale"]')).toHaveCount(0)
})

test('overview marks each affected card and list with its data source failure and last success time', async ({ page, request }) => {
  const state = await overviewFixture(page, request)
  await page.goto('/overview')
  await expect(page.locator('[data-test="stat-alarms"]')).toContainText('当前活动报警')
  await expect(page.locator('[data-test="overview-alarms-freshness"]')).not.toContainText('失败')

  state.summaryFails = true
  state.unack = 3
  await page.locator('[data-test="overview-refresh"]').click()
  for (const id of ['stat-alarms', 'stat-returned', 'stat-protection']) {
    const card = page.locator(`[data-test="${id}"]`)
    await expect(card).toContainText('获取失败')
    await expect(card).toContainText('最后成功')
  }
  await expect(page.locator('[data-test="stat-alarms"]')).toContainText('仅已加载部分')

  state.summaryFails = false
  state.healthFails = true
  await page.locator('[data-test="overview-refresh"]').click()
  await expect(page.locator('[data-test="stat-devices"]')).toContainText('数据已过期')
  await expect(page.locator('[data-test="stat-devices"]')).toContainText('最后成功')
  await expect(page.locator('[data-test="overview-devices-freshness"]')).toContainText('失败')

  state.healthFails = false
  state.listFails = true
  await page.locator('[data-test="overview-refresh"]').click()
  await expect(page.locator('[data-test="overview-alarms-freshness"]')).toContainText('失败')
  await expect(page.locator('[data-test="overview-alarms"]')).toContainText('出口温度高限')
})

test('overview retries a failed tag catalog and restores alarm names and units', async ({ page, request }) => {
  const state = await overviewFixture(page, request)
  state.tagFails = true
  await page.goto('/overview')
  const table = page.locator('[data-test="overview-alarms"]')
  const alert = page.locator('[data-test="overview-tags-error"]')
  await expect(alert).toContainText('测点目录暂不可用')
  await expect(alert).toContainText('点击右上角刷新可重试')
  await expect(table).toContainText('异常泵 / #501')
  await expect(table).not.toContainText('95.00 °C')

  state.tagFails = false
  await page.locator('[data-test="overview-refresh"]').click()
  await expect(alert).toHaveCount(0)
  await expect(table).toContainText('异常泵 / 出口温度')
  await expect(table).toContainText('95.00 °C')
})

test('overview marks paused background data stale until foreground refresh succeeds', async ({ page, request }) => {
  await page.clock.install()
  await overviewFixture(page, request)
  await page.goto('/overview')
  await expect(page.locator('[data-test="stat-alarms"] .value')).toHaveText('1')
  await page.evaluate(() => Object.defineProperty(document, 'hidden', { configurable: true, value: true }))
  await page.clock.fastForward(20_000)
  await expect(page.locator('[data-test="overview-stale"]')).toBeVisible()
  await page.evaluate(() => {
    Object.defineProperty(document, 'hidden', { configurable: true, value: false })
    document.dispatchEvent(new Event('visibilitychange'))
  })
  await expect(page.locator('[data-test="overview-stale"]')).toHaveCount(0)
})

test('overview drilldowns preserve device, tag and alarm state context', async ({ page, request }) => {
  await overviewFixture(page, request)
  await page.goto('/overview')
  await page.locator('[data-test="stat-devices"]').click()
  await expect(page).toHaveURL(/realtime\?deviceState=offline/)
  await expect(page.locator('[data-test="realtime-offline-devices"]')).toContainText('离线或通信异常')
  await page.goto('/overview')
  await page.locator('[data-test="overview-device-filter"]').click()
  await expect(page).toHaveURL(/devices=all/)
  await page.goto('/overview')
  await page.locator('[data-test="overview-devices"]').getByRole('button', { name: '异常泵', exact: true }).click()
  await expect(page).toHaveURL(/realtime\?deviceId=101/)
  await expect(page.locator('[data-test="device-filter"]')).toContainText('异常泵')
  await page.goto('/overview')
  await page.locator('[data-test="overview-alarms"] [data-test="overview-row-more"]').click()
  await page.locator('[data-test="overview-open-trend"]').click()
  // 除了测点，还要带上报警前后那一段；只带 tagId 会落到默认的最近 1 小时
  await expect(page).toHaveURL(/trends\?tagId=501&from=\d+&to=\d+/)
  await expect(page.locator('[data-test="tag-picker"]')).toContainText('出口温度')
  await page.goto('/overview')
  await page.locator('[data-test="stat-alarms"]').click()
  await expect(page).toHaveURL(/alarms\?state=unack/)
  await expect(page.locator('[data-test="filter-unack"]')).toHaveAttribute('aria-pressed', 'true')
  await page.goto('/overview')
  await page.locator('[data-test="stat-returned"]').click()
  await expect(page).toHaveURL(/alarms\?state=rtnUnack/)
  await expect(page.locator('[data-test="filter-rtn"]')).toHaveAttribute('aria-pressed', 'true')
  await page.goto('/overview')
  await page.locator('[data-test="overview-review-suppressed"]').click()
  await expect(page.locator('[data-test="filter-suppressed"]')).toHaveAttribute('aria-pressed', 'true')
  await page.goto('/overview')
  await page.locator('[data-test="overview-review-shelved"]').click()
  await expect(page).toHaveURL(/alarms\?state=shelved/)
  await expect(page.locator('[data-test="filter-shelved"]')).toHaveAttribute('aria-pressed', 'true')
  await page.goto('/overview')
  await page.locator('[data-test="overview-flood-review"]').click()
  await expect(page).toHaveURL(/\/alarms\/?$/)
  await expect(page.locator('[data-test="filter-active"]')).toHaveAttribute('aria-pressed', 'true')
  await page.goto('/overview')
  await page.locator('[data-test="overview-alarms"] [data-test="overview-row-more"]').click()
  await page.locator('[data-test="overview-open-alarm"]').click()
  await expect(page).toHaveURL(/state=unack/)
  await expect(page).toHaveURL(/focus=901/)
  await page.goto('/overview')
  await page.locator('[data-test="overview-open-console"]').click()
  await expect(page).toHaveURL(/\/console/)
})

test('overview role digest shows duty, shift leader and maintenance summaries', async ({ page, request }) => {
  await overviewFixture(page, request)
  await page.route('**/api/oee/shifts', route => route.fulfill({
    contentType: 'application/json',
    body: JSON.stringify([{ id: 1, name: '白班', areaId: 1, startMinute: 0, endMinute: 1439, days: 127, enabled: true, revision: 1 }])
  }))
  await page.route('**/api/oee/analytics**', route => route.fulfill({
    contentType: 'application/json',
    body: JSON.stringify({ kpi: { good: 80, total: 100, quality: 0.95 } })
  }))

  await page.goto('/overview')
  await expect(page.locator('[data-test="role-digest"]')).toBeVisible()
  await expect(page.locator('[data-test="digest-ops-backlog"]')).toContainText('0')
  await expect(page.locator('[data-test="digest-ops-disk"]')).toContainText('30 GB')

  await page.locator('[data-test="role-digest-picker"]').click()
  await page.getByRole('option', { name: '值班员' }).click()
  await expect(page.locator('[data-test="digest-duty-handover"]')).toContainText('8')
  await page.locator('[data-test="digest-duty-handover"]').click()
  await expect(page).toHaveURL(/\/handover/)

  await page.goto('/overview')
  await page.locator('[data-test="role-digest-picker"]').click()
  await page.getByRole('option', { name: '班组长' }).click()
  await expect(page.locator('[data-test="digest-leader-output"]')).toContainText('80 / 100')
  await expect(page.locator('[data-test="digest-leader-quality"]')).toContainText('95.0%')
  await page.locator('[data-test="digest-leader-output"]').click()
  await expect(page).toHaveURL(/\/oee$/)
})

test('overview shows device area and gateway and escalates multiple offline devices on one gateway', async ({ page, request }) => {
  test.setTimeout(60000)
  const login = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(login.ok()).toBeTruthy()
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_sound', 'off')
  }, await login.json())

  const devices = [
    { id: 201, name: '一号泵', online: false, error: '连接超时', lastPollTs: 1_000, lastCycleMs: 0, tagCount: 1, commFailures: 2, areaId: 1, gatewayId: 1, critical: true },
    { id: 202, name: '二号泵', online: false, error: '连接超时', lastPollTs: 1_100, lastCycleMs: 0, tagCount: 1, commFailures: 2, areaId: 1, gatewayId: 1 },
    { id: 203, name: '三号泵', online: false, error: '连接超时', lastPollTs: 1_200, lastCycleMs: 0, tagCount: 1, commFailures: 1, areaId: 2, gatewayId: 3 },
    { id: 204, name: '运行泵', online: true, error: null, lastPollTs: 2_000, lastCycleMs: 0, tagCount: 1, commFailures: 0, areaId: 2, gatewayId: 2 }
  ]
  await page.route('**/api/health', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({
      status: 'degraded', environment: 'Development', uptimeSeconds: 300, serverTime: new Date().toISOString(),
      devices: devices.map(({ areaId: _areaId, gatewayId: _gatewayId, ...device }) => ({ ...device, deviceId: device.id })),
      onlineDevices: 1, totalDevices: 4, configuredTags: 1, busBacklog: 0,
      disk: { freeGb: 30, totalGb: 100 }, storage: { historyBytes: 1024 }, warnings: []
    })
  }))
  await page.route('**/api/devices', route => route.fulfill({ contentType: 'application/json', body: JSON.stringify(devices) }))
  await page.route('**/api/areas', route => route.fulfill({
    contentType: 'application/json',
    body: JSON.stringify([{ id: 1, name: '动力区' }, { id: 2, name: '辅助区' }])
  }))
  await page.route('**/api/alarms/summary', route => route.fulfill({
    contentType: 'application/json',
    body: JSON.stringify({ unack: 0, acked: 0, rtnUnack: 0, shelved: 0, suppressed: 0, chattering: 0, shelvedRules: 0, outOfServiceRules: 0 })
  }))
  await page.route('**/api/alarms/page**', route => route.fulfill({
    contentType: 'application/json',
    body: JSON.stringify({ items: [], total: 0, offset: 0, limit: 50, capped: false })
  }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ contentType: 'application/json', body: '[]' }))
  await page.route('**/api/tags', route => route.fulfill({ contentType: 'application/json', body: '[]' }))

  await page.goto('/overview')
  const table = page.locator('[data-test="overview-devices"]')
  await expect(table).toContainText('动力区')
  await expect(table).toContainText('网关 #1')
  await expect(table.locator('[data-test="overview-device-gateway-offline"]').first()).toContainText('同网关 2 台离线')
  await expect(table.locator('[data-test="overview-device-critical"]').first()).toContainText('关键设备')
  await expect(table.locator('.el-table__body tr').first()).toContainText('一号泵')
  await expect(page.locator('[data-test="stat-devices"]')).toHaveClass(/is-alarm/)
})

test('overview distinguishes zero active unacknowledged alarms from returned backlog and recent flood arrivals', async ({ page, request }) => {
  const state = await overviewFixture(page, request)
  state.unack = 0
  state.floodAreas.push({ areaId: 2, areaName: '辅助区', inFlood: true, count: 30, threshold: 15, exitThreshold: 6, suppressedCount: 2, firstOutEventId: 902, windowStartTs: Date.now() - 180000, windowEndTs: Date.now() })
  await page.goto('/overview')
  await expect(page.locator('[data-test="stat-alarms"]')).toContainText('活动未确认')
  await expect(page.locator('[data-test="stat-alarms"] .value')).toHaveText('0')
  await expect(page.locator('[data-test="stat-returned"]')).toContainText('已恢复待确认')
  await expect(page.locator('[data-test="stat-returned"] .value')).toHaveText('7')
  const flood = page.locator('[data-test="overview-flood"]')
  await expect(flood).toContainText(/5(?:\.0)? 分钟/)
  await expect(flood).toContainText('20 条')
  await expect(flood).toContainText('12')
  await expect(flood).toContainText('当前活动')
  await flood.locator('[data-test="flood-review"]').click()
  const details = page.locator('[data-test="flood-banner"]')
  await expect(details).toContainText(/5(?:\.0)? 分钟/)
  await expect(details).toContainText('4')
  await expect(details).toContainText('首出 #901')
  await expect(details).toContainText('辅助区')
  await expect(details).toContainText('首出 #902')
  await expect(details).not.toContainText('NaN')
})
test('overview acknowledgement uses the shared dialog and reports active or returned state', async ({ page, request }) => {
  test.setTimeout(90000)
  const login = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(login.ok()).toBeTruthy()
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_sound', 'off')
  }, await login.json())

  const active = { id: 901, tagId: 501, deviceId: 101, ruleId: null, level: 'Critical', value: 95, startTs: 1_000, endTs: null, ackTs: null, message: '出口温度高限' }
  const returned = { ...active, id: 902, level: 'Warning', startTs: 2_000, endTs: 2_500, message: '出口温度恢复' }
  let mode: 'active' | 'returned' = 'active'
  const ackBodies: Array<Record<string, unknown>> = []

  await page.route('**/api/health', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({
      status: 'ok', environment: 'Development', uptimeSeconds: 300, serverTime: new Date().toISOString(),
      devices: [{ deviceId: 101, name: '异常泵', online: false, error: '连接超时', lastPollTs: 1_000, lastCycleMs: 0, tagCount: 1, reconnectAttempts: 0, commFailures: 3 }],
      onlineDevices: 0, totalDevices: 1, configuredTags: 1, busBacklog: 0,
      disk: { freeGb: 30, totalGb: 100 }, storage: { historyBytes: 1024 }, warnings: []
    })
  }))
  await page.route('**/api/alarms/summary', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({ unack: 1, acked: 0, rtnUnack: 0, shelved: 0, suppressed: 0, chattering: 0, shelvedRules: 0, outOfServiceRules: 0 })
  }))
  await page.route('**/api/alarms/page**', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({ items: [], total: 0, offset: 0, limit: 50, capped: false })
  }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify([mode === 'active' ? active : returned])
  }))
  await page.route('**/api/tags', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify([{ id: 501, deviceId: 101, name: '出口温度', unit: '°C', dataType: 'Float', kind: 'Physical' }])
  }))
  await page.route('**/api/devices', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify([{ id: 101, name: '异常泵', areaId: 1, gatewayId: 1, protocol: 'ModbusTcp', enabled: true }])
  }))
  await page.route(url => /^\/api\/alarms\/\d+\/ack$/.test(url.pathname), route => {
    ackBodies.push(JSON.parse(route.request().postData() ?? '{}') as Record<string, unknown>)
    const alarm = mode === 'active'
      ? { ...active, ackTs: 3_000, ackUser: 'admin' }
      : { ...returned, ackTs: 3_000, ackUser: 'admin' }
    return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ success: true, alarm }) })
  })

  await page.goto('/overview')
  await page.locator('[data-test="overview-alarms"] [data-test="overview-ack"]').click()
  await expect(page.locator('[data-test="note-input"]')).toBeVisible()
  await page.locator('[data-test="note-submit"]').click()
  await expect(page.locator('[data-test="overview-ack-error"]')).toContainText('严重报警确认必须填写处理说明')
  await page.locator('[data-test="note-input"]').fill('现场已确认，待复位')
  await page.locator('[data-test="note-submit"]').click()
  await expect(page.locator('[data-test="overview-ack-notice"]')).toContainText('已确认，报警仍活动')
  expect(ackBodies[ackBodies.length - 1]).toEqual({ note: '现场已确认，待复位' })

  mode = 'returned'
  await page.locator('[data-test="overview-refresh"]').click()
  await expect(page.locator('[data-test="overview-alarms"]')).toContainText('出口温度恢复')
  await page.locator('[data-test="overview-alarms"] [data-test="overview-ack"]').click()
  await page.locator('[data-test="note-submit"]').click()
  await expect(page.locator('[data-test="overview-ack-notice"]')).toContainText('已确认，报警已恢复')
  expect(ackBodies[ackBodies.length - 1]).toEqual({ note: null })
})
