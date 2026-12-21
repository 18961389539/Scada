import { loginApi, test, expect, type Page, type WebSocketRoute } from './fixtures'
import { CONSOLE_ALARM_RECONCILE_MS } from '../src/components/console/alarmPush'

const screenDoc = (id: number, name: string) => ({
  id, name, revision: 1, publishedRevision: 1, hasDraftChanges: false, updatedTs: 1, updatedBy: 'admin',
  document: { schemaVersion: 1, width: 800, height: 500, background: '#101b2d', nodes: [] }
})

const alarm = (id: number, overrides: Record<string, unknown> = {}) => ({
  id, tagId: 1, deviceId: 1, ruleId: 1, level: 'Warning', value: 1,
  startTs: Date.now() - 5000, endTs: null, ackTs: null, ackUser: null, message: `报警 ${id}`, ...overrides
})

async function signIn(page: Page, request: Parameters<typeof loginApi>[0]) {
  const auth = await loginApi(request)
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_locale', 'zh-CN')
    localStorage.removeItem('scada_workstation')
    localStorage.removeItem('scada_workstation_id')
  }, auth)
}

test('console keeps the alarm cache bounded during a long push burst', async ({ page, request }) => {
  test.setTimeout(90000)
  await signIn(page, request)
  const initial = Array.from({ length: 250 }, (_, index) => alarm(index + 1, { level: 'Warning', startTs: Date.now() - 100_000 - index * 1000 }))
  const layout = {
    id: 930401, name: '无人值守验收', revision: 1, updatedTs: 1, updatedBy: 'admin',
    document: { monitors: [{ name: '主屏', columns: 12, rows: 12, regions: [{ id: 'alarms', kind: 'alarmList', row: 1, col: 1, rowSpan: 12, colSpan: 12 }] }] }
  }
  await page.route(url => url.pathname === '/api/hmi/layouts', route => route.fulfill({ json: [layout] }))
  await page.route(url => url.pathname === '/api/hmi/layouts/published-meta', route => route.fulfill({ json: [{ id: layout.id, name: layout.name, revision: 1, publishedTs: Date.now() }] }))
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/screens/folders', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: initial }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: { unack: 250, acked: 0, rtnUnack: 0, suppressed: 0, shelved: 0, flood: false } }))
  let socket: WebSocketRoute | undefined
  let hubReady!: () => void
  const ready = new Promise<void>(resolve => { hubReady = resolve })
  await page.routeWebSocket(/\/hubs\/realtime(?:\?|$)/, ws => {
    socket = ws
    ws.onMessage(message => {
      for (const part of String(message).split('\x1e').filter(Boolean)) {
        const frame = JSON.parse(part)
        if (frame.protocol) { ws.send('{}\x1e'); hubReady() }
        else if (frame.type === 1 && frame.invocationId) ws.send(JSON.stringify({
          type: 3, invocationId: frame.invocationId,
          ...(frame.target === 'Subscribe' ? { result: frame.arguments?.[0] ?? [] } : {})
        }) + '\x1e')
      }
    })
  })
  await page.goto(`/console/${layout.id}`)
  const rows = page.locator('[data-test="alarm-list"] .alarm-row')
  await expect(rows).toHaveCount(200)
  await expect(page.locator('[data-test="alarm-list"] [data-test="alarm-truncated"]')).toBeVisible()
  await ready
  await expect.poll(() => Boolean(socket)).toBe(true)
  for (let index = 0; index < 300; index++) {
    const next = alarm(1000 + index, { level: 'Critical', startTs: Date.now() + index, message: `风暴报警 ${1000 + index}` })
    socket!.send(JSON.stringify({ type: 1, target: 'alarm', arguments: [{ action: 'raise', alarm: next }] }) + '\x1e')
  }
  await expect(page.locator('[data-alarm-id="1299"]')).toBeVisible({ timeout: 15000 })
  await expect(rows).toHaveCount(200)
  await expect(page.locator('[data-alarm-id="1"]')).toHaveCount(0)
  expect(await page.locator('[data-test="alarm-list"] [data-alarm-id]').count()).toBe(200)
})

test('kiosk snapshot reconcile clears alarms that recovered while unattended', async ({ page, request }) => {
  test.setTimeout(60000)
  await signIn(page, request)
  await page.clock.install()
  const state = { items: [alarm(77, { level: 'Critical', message: '无人值守遗留报警' })], fail: false }
  await page.route(url => url.pathname === '/api/alarms/page', route => state.fail
    ? route.fulfill({ status: 503, json: { message: '报警服务暂不可用' } })
    : route.fulfill({ json: { items: state.items, total: state.items.length, offset: 0, limit: 200, truncated: false } }))
  await page.route(/\/api\/screens\/930402$/, route => route.fulfill({ json: screenDoc(930402, '无人值守画面') }))
  await page.goto('/kiosk/screens/930402')
  const banner = page.locator('[data-test="kiosk-critical-banner"]')
  await expect(banner).toContainText('无人值守遗留报警')

  // 对账失败时保留现场提示，不把未知状态当作无报警。
  state.fail = true
  await page.clock.runFor(CONSOLE_ALARM_RECONCILE_MS + 1000)
  await expect(page.locator('[data-test="kiosk-alarms-hydrate-error"]')).toBeVisible()
  await expect(banner).toContainText('无人值守遗留报警')

  // 服务恢复后按最新快照整体替换：已恢复的报警不会继续挂在无人值守大屏上。
  state.fail = false
  state.items = []
  await page.clock.runFor(CONSOLE_ALARM_RECONCILE_MS + 1000)
  await expect(banner).toHaveCount(0)
  await expect(page.locator('[data-test="kiosk-alarm-paused"]')).toHaveCount(0)
})
