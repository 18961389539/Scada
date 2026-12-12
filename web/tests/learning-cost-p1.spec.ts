import { test, expect, type APIRequestContext, type Page } from './fixtures'

async function login(request: APIRequestContext) {
  const response = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(response.ok()).toBeTruthy()
  return response.json() as Promise<{ token: string; user: unknown }>
}

async function signIn(page: Page, auth: { token: string; user: unknown }, viewer = false) {
  const user = viewer
    ? { ...(auth.user as Record<string, unknown>), role: 'Viewer', access: { global: ['View'], areas: [] } }
    : auth.user
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_locale', 'zh-CN')
    localStorage.setItem('scada_sound', 'off')
  }, { token: auth.token, user })
}

test('role task cards open the right work and command search uses task words', async ({ page, request }) => {
  await signIn(page, await login(request))
  await page.goto('/overview')
  await expect(page.locator('[data-test="role-tasks"]')).toBeVisible()
  await expect(page.locator('[data-test="role-task-site-health-check"]')).toBeVisible()
  await page.locator('[data-test="role-task-alarm-triage"]').click()
  await expect(page).toHaveURL(/\/alarms\?state=unack/)

  await page.keyboard.press('Control+KeyK')
  const input = page.locator('[data-test="command-palette-input"]')
  await input.fill('设备没数据')
  await expect(page.locator('[data-test="command-palette-item-task-first-tag-commission"]')).toBeVisible()
  await page.locator('[data-test="command-palette-item-task-first-tag-commission"]').click()
  await expect(page).toHaveURL(/\/overview\?setup=1/)
  await expect(page.locator('[data-test="setup-guide"]')).toBeVisible()
})

test('viewer task cards stay read-only and do not leak configuration tasks', async ({ page, request }) => {
  await signIn(page, await login(request), true)
  await page.goto('/overview')
  await expect(page.locator('[data-test="role-tasks"]')).toBeVisible()
  await expect(page.locator('[data-test="role-task-readonly-screen-check"]')).toBeVisible()
  await expect(page.locator('[data-test="role-task-first-tag-commission"]')).toHaveCount(0)
  await page.locator('[data-test="role-task-readonly-screen-check"]').click()
  await expect(page).toHaveURL(/\/screens$/)

  await page.keyboard.press('Control+KeyK')
  await page.locator('[data-test="command-palette-input"]').fill('首个测点')
  await expect(page.locator('[data-test="command-palette-item-task-first-tag-commission"]')).toHaveCount(0)
})

test('page help answers the four questions and handover explains link permissions', async ({ page, request }) => {
  await signIn(page, await login(request))
  await page.goto('/overview')
  await page.locator('[data-test="page-help"]').click()
  const quick = page.locator('[data-test="page-help-quick"]')
  await expect(quick).toBeVisible()
  for (const label of ['何时用', '怎么做', '怎么判断成功', '失败找哪里']) await expect(quick).toContainText(label)
  await expect(quick).toContainText('顶部更新条不是“数据已过期”')
  await page.locator('[data-test="page-help-close"]').click()

  await page.goto('/handover')
  await expect(page.locator('[data-test="handover-permission-note"]')).toContainText('不会授予权限')
  await page.locator('[data-test="page-help"]').click()
  await expect(page.locator('[data-test="page-help-quick"]')).toContainText('生成时间、未确认数量')
})