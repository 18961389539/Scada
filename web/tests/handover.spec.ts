import { test, expect, type APIRequestContext, type Page } from './fixtures'

async function auth(request: APIRequestContext) {
  const response = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(response.ok()).toBeTruthy()
  return response.json()
}

async function signIn(page: Page, session: { token: string; user: unknown }) {
  await page.goto('/login')
  await page.evaluate(s => {
    localStorage.setItem('scada_token', s.token)
    localStorage.setItem('scada_user', JSON.stringify(s.user))
  }, session)
}

test('handover keeps sections independent and shows long-running active alarms', async ({ page, request }) => {
  const session = await auth(request)
  const started = Date.now() - 31 * 60_000
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({
    json: [{
      id: 910001,
      tagId: 910001,
      deviceId: 910001,
      level: 'Warning',
      category: 'Process',
      consequence: 'Major',
      responseTimeSec: 0,
      value: 1,
      startTs: started,
      endTs: null,
      ackTs: null,
      message: '长时间活动报警',
      shelved: false,
      suppressed: false,
      chattering: false,
      firstOut: false,
      firstUp: false,
      simulated: false
    }]
  }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({
    json: { unack: 1, rtnUnack: 0, shelved: 0, suppressed: 0, outOfServiceRules: 0, simulatedUnack: 0 }
  }))
  await page.route(url => url.pathname === '/api/control/lockouts', route => route.fulfill({
    status: 500,
    contentType: 'application/json',
    body: JSON.stringify({ message: '挂牌读取失败' })
  }))

  await signIn(page, session)
  await page.goto('/handover')

  await expect(page.locator('[data-test="handover-long-running-section"]')).toBeVisible()
  await expect(page.locator('[data-test="handover-long-running-alarms"]')).toContainText('长时间活动报警')
  await expect(page.locator('[data-test="handover-lockouts-error"]')).toContainText('挂牌读取失败')
  await expect(page.locator('[data-test="handover-section-errors"]')).toBeVisible()
  await expect(page.locator('[data-test="handover-unacked"]')).toBeVisible()
  await expect(page.locator('[data-test="handover-capture-exceptions-section"]')).toBeVisible()
  await expect(page.locator('[data-test="handover-quality-section"]')).toBeVisible()
})

test('handover marks failed sections, keeps counts honest, and links alarm cohorts to the same records', async ({ page, request }) => {
  const session = await auth(request)
  const started = Date.now() - 40 * 60_000
  const baseAlarm = {
    tagId: 910002, deviceId: 910002, category: 'Process', consequence: 'Major', responseTimeSec: 0,
    value: 1, messageEn: null, shelved: false, suppressed: false, chattering: false, firstOut: false,
    firstUp: false, simulated: false
  }
  const ackedCritical = {
    ...baseAlarm, id: 910101, level: 'Critical', startTs: started, endTs: null, ackTs: started + 60_000,
    ackUser: 'admin', message: '已确认持续严重报警'
  }
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({
    json: [{ ...baseAlarm, id: 910102, level: 'Warning', startTs: started, endTs: null, ackTs: null, message: '持续运行报警' }]
  }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({
    status: 500, contentType: 'application/json', body: JSON.stringify({ message: '汇总读取失败' })
  }))
  await page.route(url => url.pathname === '/api/alarms/page', route => {
    const params = new URL(route.request().url()).searchParams
    const state = params.get('state')
    const level = params.get('level')
    if (state === 'acked' && level === 'Critical') {
      return route.fulfill({ json: { items: [ackedCritical], total: 1, offset: 0, limit: 100, capped: false } })
    }
    if (state === 'unack' && level === 'Warning' && params.get('limit') === '1') {
      return route.fulfill({ json: { items: [], total: 2, offset: 0, limit: 1, capped: false } })
    }
    return route.fulfill({ json: { items: [], total: 0, offset: 0, limit: 1, capped: false } })
  })
  await page.route(url => url.pathname === '/api/control/lockouts', route => route.fulfill({
    status: 500, contentType: 'application/json', body: JSON.stringify({ message: '挂牌读取失败' })
  }))
  await page.route(url => url.pathname === '/api/handover/state', route => route.fulfill({
    json: { draft: null, latest: null, followUps: [], serverTs: Date.now() }
  }))

  await signIn(page, session)
  await page.goto('/handover')

  // 汇总失败时显示“获取失败”，绝不回退为 0
  await expect(page.locator('[data-test="handover-suppressed-failed"]')).toContainText('获取失败')
  await expect(page.locator('[data-test="handover-suppressed-failed"]')).not.toContainText('：0')
  await expect(page.locator('[data-test="handover-integrity-incomplete"]')).toBeVisible()
  await expect(page.locator('[data-test="handover-missing-sections"]')).toContainText('报警汇总')
  await expect(page.locator('[data-test="handover-submit"]')).toBeDisabled()
  // 加载完成后不完整也允许打印，但打印标记始终带数据不完整提示
  await expect(page.locator('[data-test="handover-print"]')).toBeEnabled()
  await expect(page.locator('[data-test="handover-print-integrity"]')).toContainText('数据不完整')

  // 已确认但仍持续的严重报警必须列在交班页，并直达同一条记录
  await expect(page.locator('[data-test="handover-acked-critical"]')).toContainText('已确认持续严重报警')
  const ackedHref = await page.locator('[data-test="handover-acked-critical-link"]').getAttribute('href')
  expect(ackedHref).toContain('state=acked')
  expect(ackedHref).toContain('level=Critical')
  expect(ackedHref).toContain('simulated=false')
  expect(ackedHref).toContain('focus=910101')

  await expect(page.locator('[data-test="handover-unacked"]')).toContainText('警告：2')
  const warningHref = await page.locator('[data-test="handover-unacked"] a').nth(1).getAttribute('href')
  expect(warningHref).toContain('state=unack')
  expect(warningHref).toContain('level=Warning')
  expect(warningHref).toContain('simulated=false')

  await Promise.all([
    page.waitForURL(/\/alarms\?/),
    page.locator('[data-test="handover-unacked"] a').nth(1).click()
  ])
  expect(page.url()).toContain('state=unack')
  expect(page.url()).toContain('level=Warning')
  expect(page.url()).toContain('simulated=false')
  await expect(page.locator('[data-test="alarm-simulated-filter"]')).toBeVisible()
})
test('capture exception links carry the attempt id so a missing SN can still be located', async ({ page, request }) => {
  const session = await auth(request)
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({
    json: { unack: 0, rtnUnack: 0, shelved: 0, suppressed: 0, outOfServiceRules: 0, simulatedUnack: 0 }
  }))
  const attemptId = '11111111-1111-1111-1111-111111111111'
  await page.route(url => url.pathname === '/api/traceability/attempts', route => route.fulfill({
    json: {
      total: 1, page: 1, pageSize: 200,
      items: [{
        id: attemptId, jobId: 1, jobName: 'A工位', areaId: 1, deviceId: null, sn: null,
        startedAt: '2026-10-01T08:00:00Z', closedAt: null, reply: 0, acknowledged: false,
        failureKind: 'MissingSn', awaitingPlc: true, duplicateOfRecordId: null, windowDays: null, error: '缺少 SN'
      }]
    }
  }))
  await signIn(page, session)
  await page.goto('/handover')
  const link = page.locator('[data-test="handover-capture-exception-link"]')
  await expect(link).toBeVisible()
  await expect(link).toContainText('缺少 SN')
  const href = await link.getAttribute('href')
  expect(href).toContain(`attemptId=${attemptId}`)
  expect(href).toContain('tab=attempts')
})