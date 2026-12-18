import { test, expect, type APIRequestContext, type Page, loginApi, applySession, mockProtocolCatalog } from './fixtures'
import type { AlarmEvent } from '../src/types'

const now = Date.now()
const alarm = (id: number, message: string, overrides: Partial<AlarmEvent> = {}): AlarmEvent => ({
  id, tagId: 8401, deviceId: 8301, ruleId: 900 + id, level: 'Warning', value: 500,
  startTs: now - 60_000, endTs: null, ackUser: null, ackTs: null, message,
  state: 'Unack', shelved: false, suppressed: false, areas: [1], ...overrides
})

const alarms: AlarmEvent[] = [
  alarm(501, '活动未确认 A', { areas: [1] }),
  alarm(502, '活动未确认 B', { areas: [2] }),
  alarm(503, '活动已确认 C', { areas: [1], ackTs: now - 30_000, ackUser: 'admin', state: 'Acked' }),
  alarm(504, '已恢复待确认 D', { areas: [1], endTs: now - 5_000, state: 'RtnUnack' }),
  alarm(505, '已恢复待确认 E', { areas: [2], endTs: now - 5_000, state: 'RtnUnack' })
]

const summary = {
  unack: 2, ackableUnack: 2, acked: 1, rtnUnack: 2, shelved: 0, suppressed: 0, chattering: 0,
  shelvedRules: 0, outOfServiceRules: 0, flood: { inFlood: false, count: 0, threshold: 10 }
}

function filterAlarms(list: AlarmEvent[], state: string | null): AlarmEvent[] {
  if (state === 'unack') return list.filter(a => a.endTs == null && a.ackTs == null)
  if (state === 'rtnUnack') return list.filter(a => a.endTs != null && a.ackTs == null)
  if (state === 'active') return list.filter(a => a.endTs == null)
  return [...list]
}

function pageResponse(list: AlarmEvent[], state: string | null, query: URLSearchParams) {
  const items = filterAlarms(list, state)
  const offset = Number(query.get('offset') ?? 0), limit = Number(query.get('limit') ?? 100)
  return { items: items.slice(offset, offset + limit), total: items.length, offset, limit, capped: false }
}

async function prepare(page: Page, request: APIRequestContext, restricted = false): Promise<void> {
  const auth = await loginApi(request)
  if (restricted) {
    auth.user = { ...auth.user, access: { global: ['View'], areas: [{ areaId: 1, permissions: ['AckAlarm'] }] } }
  }
  await applySession(page, auth)
  const visible = restricted ? alarms.filter(a => a.areas?.includes(1)) : alarms
  const visibleSummary = {
    ...summary,
    unack: filterAlarms(visible, 'unack').length,
    ackableUnack: filterAlarms(visible, 'unack').length,
    acked: filterAlarms(visible, 'active').filter(a => a.ackTs != null).length,
    rtnUnack: filterAlarms(visible, 'rtnUnack').length
  }
  const layout = {
    id: 920001, name: '报警口径验收', revision: 1, updatedTs: Date.now(), updatedBy: 'admin',
    document: {
      schemaVersion: 1, width: 800, height: 500, background: '#101b2d',
      monitors: [{
        name: '主屏', columns: 12, rows: 12,
        regions: [
          { id: 'scoped', kind: 'alarmList', title: restricted ? '一区报警' : '二区报警', alarmAreaId: restricted ? 1 : 2, row: 1, col: 1, rowSpan: 12, colSpan: 12 }
        ]
      }]
    }
  }
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [{ id: 8301, name: '验证设备', areaId: 1, protocol: 'ModbusTcp', enabled: true }] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [{ id: 8401, name: '出口压力', deviceId: 8301, unit: 'kPa', dataType: 'Float', kind: 'Physical', address: 1, area: 'HoldingRegister', enabled: true }] }))
  await page.route(url => url.pathname === '/api/areas', route => route.fulfill({ json: [{ id: 1, name: '一区' }, { id: 2, name: '二区' }] }))
  await page.route(url => url.pathname === '/api/alarm-shelves', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({ json: visibleSummary }))
  await page.route(url => url.pathname === '/api/alarms/page', route => {
    const query = new URL(route.request().url()).searchParams
    return route.fulfill({ json: pageResponse(visible, query.get('state'), query) })
  })
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: visible.filter(a => a.endTs == null || a.ackTs == null) }))
  await page.route(url => url.pathname === '/api/hmi/layouts', route => route.fulfill({ json: [layout] }))
  await page.route(url => url.pathname === '/api/hmi/layouts/920001', route => route.fulfill({ json: layout }))
  await page.route(url => url.pathname === '/api/hmi/layouts/published-meta', route => route.fulfill({ json: [{ id: layout.id, revision: layout.revision }] }))
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/screens/folders', route => route.fulfill({ json: [] }))
  await mockProtocolCatalog(page)
}

async function expectUnackPage(page: Page) {
  await expect(page).toHaveURL(/\/alarms\?state=unack$/)
  await expect(page.locator('[data-test="filter-unack"]')).toHaveAttribute('aria-pressed', 'true')
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText('本页 2 条')
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText('符合条件共 2 条')
  const rows = page.locator('.alarm-desktop-table tbody tr')
  await expect(rows).toHaveCount(2)
  await expect(rows.filter({ hasText: '活动未确认 A' })).toHaveCount(1)
  await expect(rows.filter({ hasText: '活动未确认 B' })).toHaveCount(1)
  await expect(page.locator('[data-test="alarm-state-hint"]')).toContainText('故障仍在持续')
  await expect(page.locator('[data-test="alarm-state-hint"]')).toContainText('确认只表示已知悉')
}

async function expectReturnedUnackPage(page: Page) {
  await expect(page).toHaveURL(/\/alarms\?state=rtnUnack$/)
  await expect(page.locator('[data-test="filter-rtn"]')).toHaveAttribute('aria-pressed', 'true')
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText('本页 2 条')
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText('符合条件共 2 条')
  const rows = page.locator('.alarm-desktop-table tbody tr')
  await expect(rows).toHaveCount(2)
  await expect(rows.filter({ hasText: '已恢复待确认 D' })).toHaveCount(1)
  await expect(rows.filter({ hasText: '已恢复待确认 E' })).toHaveCount(1)
  await expect(page.locator('[data-test="alarm-state-hint"]')).toContainText('故障已恢复')
  await expect(page.locator('[data-test="alarm-state-hint"]')).toContainText('核对后可确认关闭')
}

test('bell, overview cards and console banner jump to alarm page with the same plant-wide state scope', async ({ page, request }) => {
  test.setTimeout(120_000)
  await prepare(page, request)

  // 总览：卡片数量、铃铛角标与后端 summary 同源；活动未确认和已恢复待确认分别进入对应状态。
  await page.goto('/overview')
  await expect(page.locator('[data-test="stat-alarms"]')).toContainText('2')
  await expect(page.locator('[data-test="stat-returned"]')).toContainText('2')
  const bellBadge = page.locator('.el-badge', { has: page.locator('[data-test="alarm-bell"]') }).locator('.el-badge__content')
  await expect(bellBadge).toHaveText('2')
  await page.locator('[data-test="stat-alarms"]').click()
  await expectUnackPage(page)

  await page.goto('/overview')
  await page.locator('[data-test="stat-returned"]').click()
  await expectReturnedUnackPage(page)

  await page.goto('/overview')
  await page.locator('[data-test="alarm-bell"]').click()
  await expectUnackPage(page)

  // 控制室：顶部横幅按全厂口径显示；即使报警列表区域本身按二区筛选，横幅跳转仍落到全厂同状态列表。
  await page.goto('/console/920001')
  await expect(page.locator('[data-test="console-unack-link"]')).toHaveText('活动未确认 2')
  await expect(page.locator('[data-test="console-active-link"]')).toHaveText('全部活动 3')
  await expect(page.locator('[data-test="alarm-returned-count"]')).toHaveText('恢复待确认 2')
  await expect(page.locator('[data-test="alarm-banner-scope"]')).toHaveText('全厂')
  await expect(page.locator('[data-test="alarm-list-scope"]')).toHaveText('本区域筛选')
  const scopedRows = page.locator('[data-test="alarm-list"] .alarm-row')
  await expect(scopedRows).toHaveCount(2)
  await expect(scopedRows.locator('.alarm-content')).toHaveText(['活动未确认 B', '已恢复待确认 E'])

  await expect(page.locator('[data-test="console-unack-link"]')).toHaveText('活动未确认 2')
  await page.locator('[data-test="console-unack-link"]').click()
  await expectUnackPage(page)

  await page.goto('/console/920001')
  await expect(page.locator('[data-test="alarm-returned-count"]')).toHaveText('恢复待确认 2')
  await page.locator('[data-test="alarm-returned-count"]').click()
  await expectReturnedUnackPage(page)

  await page.goto('/console/920001')
  await expect(page.locator('[data-test="console-active-link"]')).toHaveText('全部活动 3')
  await expect(page.locator('[data-test="console-unack-link"]')).toHaveText('活动未确认 2')
  await page.locator('[data-test="console-active-link"]').click()
  await expect(page).toHaveURL(/\/alarms\?state=active$/)
  await expect(page.locator('[data-test="filter-active"]')).toHaveAttribute('aria-pressed', 'true')
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText('符合条件共 3 条')
  const activeRows = page.locator('.alarm-desktop-table tbody tr')
  await expect(activeRows).toHaveCount(3)
  await expect(activeRows.filter({ hasText: '活动未确认 A' })).toHaveCount(1)
  await expect(activeRows.filter({ hasText: '活动已确认 C' })).toHaveCount(1)
})

test('restricted area permissions keep bell, overview and console counts on the same visible scope', async ({ page, request }) => {
  test.setTimeout(120_000)
  await prepare(page, request, true)
  await page.goto('/overview')
  const bellBadge = page.locator('.el-badge', { has: page.locator('[data-test="alarm-bell"]') }).locator('.el-badge__content')
  await expect(bellBadge).toHaveText('1')
  await expect(page.locator('[data-test="stat-alarms"]')).toContainText('1')
  await expect(page.locator('[data-test="stat-returned"]')).toContainText('1')
  await page.locator('[data-test="stat-alarms"]').click()
  await expectUnackPageRestricted(page)

  await page.goto('/console/920001')
  await expect(page.locator('[data-test="console-unack-link"]')).toHaveText('活动未确认 1')
  await expect(page.locator('[data-test="console-active-link"]')).toHaveText('全部活动 2')
  await expect(page.locator('[data-test="alarm-returned-count"]')).toHaveText('恢复待确认 1')
  const scopedRows = page.locator('[data-test="alarm-list"] .alarm-row')
  await expect(scopedRows).toHaveCount(3)
  await expect(scopedRows.filter({ hasText: '活动未确认 B' })).toHaveCount(0)
  await expect(scopedRows.filter({ hasText: '已恢复待确认 E' })).toHaveCount(0)
  await page.locator('[data-test="console-unack-link"]').click()
  await expectUnackPageRestricted(page)
})

async function expectUnackPageRestricted(page: Page) {
  await expect(page).toHaveURL(/\/alarms\?state=unack$/)
  await expect(page.locator('[data-test="filter-unack"]')).toHaveAttribute('aria-pressed', 'true')
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText('符合条件共 1 条')
  const rows = page.locator('.alarm-desktop-table tbody tr')
  await expect(rows).toHaveCount(1)
  await expect(rows.filter({ hasText: '活动未确认 A' })).toHaveCount(1)
  await expect(page.locator('[data-test="ack-visible"]')).toContainText('(1)')
}
