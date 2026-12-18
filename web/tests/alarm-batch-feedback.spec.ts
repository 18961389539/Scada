import { test, expect, type APIRequestContext, type Page, loginApi, applySession, mockProtocolCatalog } from './fixtures'
import type { AlarmEvent } from '../src/types'

const baseAlarm = (id: number, overrides: Partial<AlarmEvent> = {}): AlarmEvent => ({
  id, tagId: 8401, deviceId: 8301, ruleId: 900 + id, level: 'Warning', value: 500,
  startTs: Date.now() - 60_000, endTs: null, ackUser: null, ackTs: null,
  message: `报警 ${id}`, state: 'Unack', shelved: false, suppressed: false, ...overrides
})

async function signIn(page: Page, request: APIRequestContext): Promise<void> {
  const auth = await loginApi(request)
  await applySession(page, auth)
}

async function mockCatalog(page: Page): Promise<void> {
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [{ id: 8301, name: '验证设备', areaId: 1, protocol: 'ModbusTcp', enabled: true }] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [{ id: 8401, name: '出口压力', deviceId: 8301, unit: 'kPa', dataType: 'Float', kind: 'Physical', address: 1, area: 'HoldingRegister', enabled: true }] }))
  await page.route(url => url.pathname === '/api/alarm-shelves', route => route.fulfill({ json: [] }))
  await mockProtocolCatalog(page)
}

function summaryJson(alarms: AlarmEvent[], extra: Record<string, unknown> = {}) {
  const active = alarms.filter(a => a.endTs == null)
  return {
    unack: active.filter(a => !a.ackTs).length,
    ackableUnack: active.filter(a => !a.ackTs).length,
    acked: active.filter(a => !!a.ackTs).length,
    rtnUnack: alarms.filter(a => a.endTs != null && !a.ackTs).length,
    shelved: 0, suppressed: 0, outOfServiceRules: 0, shelvedRules: 0, flood: { inFlood: false, count: 0, threshold: 10 },
    ...extra
  }
}

test('batch acknowledgment separates operation outcome, fault status, server rejection and verified timeouts', async ({ page, request }) => {
  await signIn(page, request)
  const alarms = [baseAlarm(201), baseAlarm(202), baseAlarm(203), baseAlarm(204)]
  const timelineCalls: number[] = []
  await mockCatalog(page)
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: summaryJson(alarms) }))
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({ json: { items: alarms, total: alarms.length, offset: 0, limit: 100, capped: false } }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: alarms }))
  await page.route(url => url.pathname === '/api/alarms/204/timeline', route => {
    timelineCalls.push(204)
    return route.fulfill({ json: { alarm: { ...alarms[3], ackTs: Date.now(), ackUser: 'admin', state: 'Acked' }, activities: [], notifications: [] } })
  })
  await page.route(/\/api\/alarms\/\d+\/ack$/, async route => {
    const id = Number(new URL(route.request().url()).pathname.split('/')[3])
    const row = alarms.find(item => item.id === id)!
    if (id === 203) return route.fulfill({ status: 500, json: { message: '服务端明确拒绝' } })
    if (id === 204) return route.abort('timedout')
    row.ackTs = Date.now(); row.ackUser = 'admin'; row.state = 'Acked'
    if (id === 202) { row.endTs = Date.now(); row.state = 'Normal' }
    return route.fulfill({ json: { success: true, alarm: row } })
  })
  await page.goto('/alarms')
  await expect(page.locator('.alarm-desktop-table tbody tr')).toHaveCount(4)
  await page.locator('.alarm-desktop-table thead .el-checkbox').first().click()
  await page.locator('[data-test="batch-ack"]').click()
  await page.locator('.el-message-box button.el-button--primary').click()

  const result = page.locator('[data-test="alarm-batch-result"]')
  await expect(result).toBeVisible({ timeout: 15_000 })
  await expect(result).toContainText('已确认 3 条：2 条仍活动，1 条已恢复')
  await expect(result.locator('[data-test="alarm-batch-fault-status"]')).toContainText('2 条仍活动')
  await expect(result.locator('[data-test="alarm-batch-fault-status"]')).toContainText('1 条已恢复')
  await expect(result.locator('[data-test="alarm-batch-operation"]')).toContainText('成功 3 条，失败 1 条')
  await expect(result.locator('[data-test="alarm-batch-rejected"]')).toContainText('服务端明确拒绝')
  await expect(result.locator('[data-test="alarm-batch-rejected"]')).not.toContainText('回执超时')
  await expect(result.locator('[data-test="alarm-batch-timeouts"]')).toHaveCount(0)
  await expect(result.locator('[data-test="alarm-retry-failed"]')).toContainText('1 条')
  expect(timelineCalls).toEqual([204])
})

test('timed-out requests still unacknowledged stay out of retry failures until checked', async ({ page, request }) => {
  await signIn(page, request)
  const alarms = [baseAlarm(211), baseAlarm(212)]
  await mockCatalog(page)
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: summaryJson(alarms) }))
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({ json: { items: alarms, total: alarms.length, offset: 0, limit: 100, capped: false } }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: alarms }))
  await page.route(url => url.pathname === '/api/alarms/212/timeline', route => route.fulfill({ json: { alarm: alarms[1], activities: [], notifications: [] } }))
  await page.route(/\/api\/alarms\/\d+\/ack$/, async route => {
    const id = Number(new URL(route.request().url()).pathname.split('/')[3])
    if (id === 211) return route.fulfill({ status: 503, json: { message: '服务端拒绝写入' } })
    return route.abort('timedout')
  })
  await page.goto('/alarms')
  await expect(page.locator('.alarm-desktop-table tbody tr')).toHaveCount(2)
  await page.locator('.alarm-desktop-table thead .el-checkbox').first().click()
  await page.locator('[data-test="batch-ack"]').click()
  await page.locator('.el-message-box button.el-button--primary').click()

  const result = page.locator('[data-test="alarm-batch-result"]')
  await expect(result).toBeVisible({ timeout: 15_000 })
  await expect(result.locator('[data-test="alarm-batch-rejected"]')).toContainText('服务端拒绝写入')
  await expect(result.locator('[data-test="alarm-batch-timeouts"]')).toContainText('仍未确认')
  await expect(result.locator('[data-test="alarm-batch-timeouts"]')).not.toContainText('服务端拒绝写入')
  await expect(result.locator('[data-test="alarm-retry-failed"]')).toContainText('1 条')
})

test('ack visible explains skipped critical alarms and still acknowledges only eligible rows', async ({ page, request }) => {
  await signIn(page, request)
  const alarms = [baseAlarm(221), baseAlarm(222), baseAlarm(223, { level: 'Critical' })]
  const acked: number[] = []
  await mockCatalog(page)
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: summaryJson(alarms) }))
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({ json: { items: alarms, total: alarms.length, offset: 0, limit: 100, capped: false } }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: alarms }))
  await page.route(/\/api\/alarms\/\d+\/ack$/, route => {
    const id = Number(new URL(route.request().url()).pathname.split('/')[3])
    acked.push(id)
    const row = alarms.find(item => item.id === id)!
    row.ackTs = Date.now()
    return route.fulfill({ json: { success: true, alarm: row } })
  })
  await page.goto('/alarms')
  await expect(page.locator('[data-test="ack-visible"]')).toContainText('(2)')
  await page.locator('[data-test="ack-visible"]').click()
  const box = page.locator('.el-message-box')
  await expect(box).toContainText('跳过 1 条严重报警')
  await expect(box).toContainText('可确认的 2 条报警')
  await box.getByRole('button', { name: '确认可见', exact: true }).click()
  await expect(page.locator('[data-test="alarm-batch-result"]')).toContainText('已确认 2 条：2 条仍活动，0 条已恢复')
  expect(acked.sort()).toEqual([221, 222])
})

test('console ack visible shares progress, stop and result feedback with the alarm page', async ({ page, request }) => {
  await signIn(page, request)
  const alarms = [baseAlarm(231, { level: 'Critical' }), baseAlarm(232), baseAlarm(233)]
  const acked: number[] = []
  const layout = {
    id: 930001, name: '批量确认验收', revision: 1, updatedTs: Date.now(), updatedBy: 'admin',
    document: { schemaVersion: 1, width: 800, height: 500, background: '#101b2d', monitors: [{
      name: '主屏', columns: 12, rows: 12,
      regions: [{ id: 'alarms', kind: 'alarmList', title: '报警区', row: 1, col: 1, rowSpan: 12, colSpan: 12 }]
    }] }
  }
  await mockCatalog(page)
  await page.route(url => url.pathname === '/api/hmi/layouts', route => route.fulfill({ json: [layout] }))
  await page.route(url => url.pathname === '/api/hmi/layouts/930001', route => route.fulfill({ json: layout }))
  await page.route(url => url.pathname === '/api/hmi/layouts/published-meta', route => route.fulfill({ json: [{ id: layout.id, revision: layout.revision }] }))
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/screens/folders', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/areas', route => route.fulfill({ json: [{ id: 1, name: '一区' }] }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: summaryJson(alarms) }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: alarms }))
  await page.route(/\/api\/alarms\/\d+\/ack$/, async route => {
    const id = Number(new URL(route.request().url()).pathname.split('/')[3])
    await new Promise(resolve => setTimeout(resolve, 500))
    acked.push(id)
    const row = alarms.find(item => item.id === id)!
    row.ackTs = Date.now()
    return route.fulfill({ json: { success: true, alarm: row } })
  })
  await page.goto('/console/930001')
  const list = page.locator('[data-test="alarm-list"]')
  await expect(list.locator('.alarm-row')).toHaveCount(3)
  await list.locator('[data-test="alarm-ack-visible"]').click()
  const box = page.locator('.el-message-box')
  await expect(box).toContainText('本区域')
  await expect(box).toContainText('2 条非紧急')
  await expect(box).toContainText('跳过 1 条严重报警')
  await box.locator('button.el-button--primary').click()

  await expect(list.locator('[data-test="batch-progress"]')).toBeVisible()
  const stop = list.locator('[data-test="batch-stop"]')
  await expect(stop).toBeVisible()
  await stop.click()
  await expect(stop).toBeDisabled()
  const result = list.locator('[data-test="alarm-batch-result"]')
  await expect(result).toBeVisible({ timeout: 15_000 })
  await expect(result).toContainText('已确认 1 条：1 条仍活动，0 条已恢复')
  await expect(result.locator('[data-test="alarm-batch-stopped"]')).toContainText('还有 1 条未确认')
  expect(acked).toEqual([232])
})

test('refresh failure pauses acknowledge-and-next and keeps the previous receipt until refresh succeeds', async ({ page, request }) => {
  await signIn(page, request)
  const alarms = [baseAlarm(241), baseAlarm(242)]
  let failNextPage = false
  await mockCatalog(page)
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: summaryJson(alarms) }))
  await page.route(url => url.pathname === '/api/alarms/page', route => {
    if (failNextPage) {
      failNextPage = false
      return route.fulfill({ status: 500, json: { message: '列表刷新失败' } })
    }
    return route.fulfill({ json: { items: alarms, total: alarms.length, offset: 0, limit: 100, capped: false } })
  })
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: alarms }))
  await page.route(/\/api\/alarms\/\d+\/ack$/, route => {
    const id = Number(new URL(route.request().url()).pathname.split('/')[3])
    const row = alarms.find(item => item.id === id)!
    row.ackTs = Date.now(); row.ackUser = 'admin'; row.state = 'Acked'
    failNextPage = true
    return route.fulfill({ json: { success: true, alarm: row } })
  })
  await page.goto('/alarms')
  const rows = page.locator('.alarm-desktop-table tbody tr')
  await expect(rows).toHaveCount(2)
  await rows.first().locator('[data-test="ack"]').click()
  const dialog = page.getByRole('dialog', { name: '确认报警' })
  await expect(dialog).toBeVisible()
  await dialog.locator('[data-test="ack-and-next"]').click()

  const paused = page.locator('[data-test="ack-paused"]')
  await expect(paused).toBeVisible()
  await expect(paused).toContainText('上一条已确认')
  await expect(paused).toContainText('已确认，报警仍活动')
  await expect(paused).toContainText('列表刷新失败')
  await expect(dialog).toBeHidden()

  await paused.locator('[data-test="ack-pause-resume"]').click()
  await expect(dialog).toBeVisible()
  await expect(dialog).toContainText('报警 242')
  await expect(paused).toHaveCount(0)
})

test('critical acknowledgment dialog shows configured guidance with expandable long text', async ({ page, request }) => {
  await signIn(page, request)
  const longAction = '关闭进料阀并检查压力传感器，确认无泄漏后复位报警；若压力仍高，切换备用支路并通知值班长，同时记录现场处理经过。'
  const alarms = [baseAlarm(251, { level: 'Critical' })]
  await mockCatalog(page)
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: summaryJson(alarms) }))
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({ json: { items: alarms, total: alarms.length, offset: 0, limit: 100, capped: false } }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: alarms }))
  await page.route(url => url.pathname === '/api/alarms/251/timeline', route => route.fulfill({
    json: { alarm: alarms[0], activities: [], notifications: [], guidance: { cause: '压力传感器漂移', action: longAction } }
  }))
  await page.goto('/alarms')
  await page.locator('.alarm-desktop-table tbody tr').first().locator('[data-test="ack"]').click()
  const dialog = page.getByRole('dialog', { name: '确认报警' })
  const action = dialog.locator('[data-test="ack-guidance-action"]')
  await expect(action).toHaveText(longAction)
  await expect(action).toHaveClass(/is-clamped/)
  const toggle = dialog.locator('[data-test="ack-guidance-toggle"]')
  await expect(toggle).toBeVisible()
  await toggle.click()
  await expect(action).not.toHaveClass(/is-clamped/)
})
