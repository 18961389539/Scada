import { test, expect, type Page, loginApi, applySession } from './fixtures'
import type { AlarmEvent } from '../src/types'

const alarm = (id: number, message: string, level: AlarmEvent['level'] = 'Warning'): AlarmEvent => ({
  id, message, level, ruleId: id, tagId: id + 100, deviceId: 1, areas: [1], state: 'Unack',
  startTs: Date.now() - 60_000, endTs: null, ackTs: null, ackUser: null, value: 1,
  shelved: false, suppressed: false, chattering: false, gatewayId: null
})

async function mockAlarmDesk(page: Page, live: AlarmEvent[]): Promise<{ acked: number[] }> {
  const state = { live: [...live], acked: [] as number[] }
  await page.route(url => url.pathname === '/api/areas', route => route.fulfill({ json: [{ id: 1, name: '区' }] }))
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [{ id: 1, name: '设备', areaId: 1, enabled: true }] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({
    json: { unack: state.live.filter(item => !item.ackTs).length, ackableUnack: state.live.filter(item => !item.ackTs).length, acked: state.acked.length, rtnUnack: 0, shelved: 0, suppressed: 0, outOfServiceRules: 0, shelvedRules: 0 }
  }))
  await page.route(url => url.pathname === '/api/alarm-shelves', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms/page', route => {
    const items = state.live.filter(item => !item.ackTs)
    return route.fulfill({ json: { items, total: items.length, offset: 0, limit: 100, capped: false } })
  })
  await page.route(url => /\/api\/alarms\/\d+\/ack$/.test(url.pathname), async route => {
    const id = Number(new URL(route.request().url()).pathname.split('/')[3])
    const row = state.live.find(item => item.id === id)
    if (!row) return route.fulfill({ status: 404, json: { message: `Unknown alarm ${id}` } })
    row.ackTs = Date.now()
    row.ackUser = 'admin'
    state.acked.push(id)
    await route.fulfill({ json: { success: true, alarm: row } })
  })
  return state
}

test('acknowledge and next keeps the dialog on the following unacked alarm', async ({ page, request }) => {
  const session = await loginApi(request)
  await applySession(page, session)
  const first = alarm(501, '第一条待确认', 'Warning')
  const second = alarm(502, '第二条待确认', 'Info')
  await mockAlarmDesk(page, [first, second])
  await page.goto('/overview')
  await page.locator('[data-test="alarm-bell"]').click()
  await expect(page).toHaveURL(/\/alarms\?state=unack$/)
  await page.goto('/alarms?tab=history')
  await page.locator('[data-test="alarm-bell"]').click()
  await expect(page).toHaveURL(/\/alarms\?state=unack$/)
  await expect(page.locator('[data-test="filter-unack"]')).toHaveAttribute('aria-pressed', 'true')
  const row = page.getByRole('row').filter({ hasText: '第一条待确认' })
  await row.locator('[data-test="ack"]').click()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toBeVisible()
  await expect(page.locator('[data-test="ack-and-next"]')).toBeVisible()
  await page.locator('[data-test="ack-and-next"]').click()
  await expect(page.getByText('已确认，报警仍活动', { exact: true })).toBeVisible()
  await expect(dialog).toContainText('第二条待确认')
  await expect(page.locator('[data-test="ack-shortcut-hint"]')).toBeVisible()
})

test('live alarm level and sort stay on the toolbar', async ({ page, request }) => {
  const session = await loginApi(request)
  await applySession(page, session)
  await mockAlarmDesk(page, [alarm(601, '常驻筛选')])
  await page.goto('/alarms')
  await expect(page.locator('[data-test="level-filter"]')).toBeVisible()
  await expect(page.locator('[data-test="alarm-sort"]')).toBeVisible()
  await expect(page.locator('[data-test="alarm-filters"]')).toBeVisible()
})

test('console keeps layout target refresh on the main bar', async ({ page, request }) => {
  const session = await loginApi(request)
  await applySession(page, session)
  await page.route(url => url.pathname === '/api/hmi/layouts', route => route.fulfill({
    json: [{
      id: 29001, name: '便捷布局', revision: 1, updatedTs: Date.now(), updatedBy: 'admin',
      document: {
        monitors: [{
          name: '主屏', columns: 12, rows: 12,
          regions: [
            { id: 'main', kind: 'screen', title: '主区', screenId: 1, row: 1, col: 1, rowSpan: 8, colSpan: 12 },
            { id: 'nav', kind: 'navigation', title: '目录', row: 9, col: 1, rowSpan: 4, colSpan: 12 }
          ]
        }]
      }
    }]
  }))
  await page.route(url => url.pathname === '/api/hmi/layouts/29001', route => route.fulfill({
    json: {
      id: 29001, name: '便捷布局', revision: 1, updatedTs: Date.now(), updatedBy: 'admin',
      document: {
        monitors: [{
          name: '主屏', columns: 12, rows: 12,
          regions: [
            { id: 'main', kind: 'screen', title: '主区', screenId: 1, row: 1, col: 1, rowSpan: 8, colSpan: 12 },
            { id: 'nav', kind: 'navigation', title: '目录', row: 9, col: 1, rowSpan: 4, colSpan: 12 }
          ]
        }]
      }
    }
  }))
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: [{ id: 1, name: '画面A', publishedRevision: 1 }] }))
  await page.route(url => url.pathname === '/api/screens/folders', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms', route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms/summary', route => route.fulfill({
    json: { unack: 0, ackableUnack: 0, acked: 0, rtnUnack: 0, shelved: 0, suppressed: 0, outOfServiceRules: 0, shelvedRules: 0 }
  }))
  await page.goto('/console/29001')
  await expect(page.locator('[data-test="console-layout"]')).toBeVisible()
  await expect(page.locator('[data-test="console-target-region"]')).toBeVisible()
  await expect(page.locator('[data-test="console-monitor-mode"]')).toBeVisible()
  await expect(page.locator('[data-test="console-refresh"]')).toBeVisible()
  await expect(page.locator('[data-test="console-more-panel"]')).toBeHidden()
})
