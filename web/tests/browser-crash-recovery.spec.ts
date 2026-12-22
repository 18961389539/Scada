import { applySession, expect, loginApi, test, type APIRequestContext, type Page } from './fixtures'

// 浏览器崩溃故障注入：页面/渲染进程崩溃后，用户重新打开浏览器回到原页面，
// 必须凭浏览器本地保存的会话自动恢复（不重新登录），实时测点表重新建立订阅并继续刷新数据。

const TAG_NAME = 'Crash-Recovery-Probe'

async function createProbeTag(request: APIRequestContext): Promise<number> {
  const session = await loginApi(request)
  const deviceResponse = await request.post('/api/devices', {
    headers: session.headers,
    data: {
      name: 'Crash-Recovery-Sim', protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502,
      stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 200, timeoutMs: 1000, enabled: true,
      simulationEnabled: true,
      simulationOptions: JSON.stringify({ waveform: 'Constant', periodSec: 1, min: 0, max: 100, noisePercent: 10, seed: 77 })
    }
  })
  expect(deviceResponse.status(), await deviceResponse.text()).toBe(201)
  const device = await deviceResponse.json() as { id: number }
  const tagResponse = await request.post('/api/tags', {
    headers: session.headers,
    data: {
      deviceId: device.id, name: TAG_NAME, description: 'Browser crash recovery probe', area: 'HoldingRegister',
      address: 0, dataType: 'Float', scale: 1, offset: 0, unit: '', writable: false,
      archiveMode: 'None', deadband: 0, archivePeriodSec: 600, minValue: 0, maxValue: 100
    }
  })
  expect(tagResponse.status(), await tagResponse.text()).toBe(201)
  const tag = await tagResponse.json() as { id: number }
  await expect.poll(async () => {
    const response = await request.get('/api/realtime', { headers: session.headers })
    if (!response.ok()) return undefined
    const samples = await response.json() as { tagId: number; quality: string }[]
    return samples.find(item => item.tagId === tag.id)?.quality
  }, { timeout: 20000 }).toBe('Good')
  return tag.id
}

async function openRealtimeWithProbe(page: Page): Promise<void> {
  await page.goto('/realtime')
  const search = page.locator('input[data-test="realtime-search"], [data-test="realtime-search"] input')
  await search.fill(TAG_NAME)
  const row = page.locator('.el-table__body-wrapper .el-table__row').filter({ hasText: TAG_NAME }).first()
  await expect(row.locator('.value-strong')).toBeVisible({ timeout: 20000 })
}

function withTimeout<T>(promise: Promise<T>, ms: number): Promise<T | undefined> {
  return Promise.race([promise.catch(() => undefined), new Promise<undefined>(resolve => setTimeout(() => resolve(undefined), ms))])
}

test('a crashed browser reopens the realtime view with the saved session and resumes live updates', async ({ page, context, browser, request }) => {
  test.setTimeout(120000)
  await createProbeTag(request)
  const session = await loginApi(request)
  await applySession(page, session)

  await openRealtimeWithProbe(page)
  const rowBefore = page.locator('.el-table__body-wrapper .el-table__row').filter({ hasText: TAG_NAME }).first()
  const valueBefore = await rowBefore.locator('.value-strong').innerText()
  await expect.poll(async () => await rowBefore.locator('.value-strong').innerText(), { timeout: 15000 }).not.toBe(valueBefore)

  // 在崩溃前保存浏览器持久化状态（cookies + localStorage，等同浏览器用户配置目录）。
  const realtimeUrl = page.url()
  const storage = await context.storageState()

  // 模拟渲染进程崩溃：通过 CDP 让当前页面崩溃（带超时兜底；即便崩溃导致页面/上下文失效也不影响后续恢复）。
  const cdp = await context.newCDPSession(page).catch(() => null)
  if (cdp) await withTimeout(cdp.send('Page.crash'), 3000)
  await withTimeout(page.close(), 3000)

  // 用户重新打开浏览器并回到同一地址：用崩溃前的浏览器存储状态新建上下文（不重新登录）。
  const reopenedContext = await browser.newContext({
    storageState: storage,
    viewport: { width: 1600, height: 1000 },
    serviceWorkers: 'block'
  })
  try {
    const reopened = await reopenedContext.newPage()
    reopened.on('dialog', dialog => dialog.accept().catch(() => undefined))
    await reopened.goto(realtimeUrl)
    expect(new URL(reopened.url()).pathname).toBe('/realtime')
    await expect(reopened.locator('[data-test="login-submit"], input[type="password"]')).toHaveCount(0)

    const search = reopened.locator('input[data-test="realtime-search"], [data-test="realtime-search"] input')
    await search.fill(TAG_NAME)
    const rowAfter = reopened.locator('.el-table__body-wrapper .el-table__row').filter({ hasText: TAG_NAME }).first()
    await expect(rowAfter.locator('.value-strong')).toBeVisible({ timeout: 20000 })
    const firstValue = await rowAfter.locator('.value-strong').innerText()
    await expect.poll(async () => await rowAfter.locator('.value-strong').innerText(), { timeout: 20000 }).not.toBe(firstValue)

    // 浏览器端提交的受保护请求也凭保存的会话成功（证明客户端恢复的不是静态缓存页面）。
    const token = await reopened.evaluate(() => localStorage.getItem('scada_token'))
    expect(token).toBeTruthy()
    const me = await request.get('/api/auth/me', { headers: { Authorization: `Bearer ${token}` } })
    expect(me.ok(), await me.text()).toBe(true)
  } finally {
    await reopenedContext.close().catch(() => undefined)
  }
})