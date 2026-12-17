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