import { test, expect, type Page, mockProtocolCatalog } from './fixtures'
import type { KioskPlaylist } from '../src/api/kioskPlaylists'

const user = { id: 1, userName: 'admin', displayName: '管理员', role: 'Admin', access: { global: ['View', 'Configure'], areas: [] } }

async function fixture(page: Page, failScreens: boolean) {
  await page.addInitScript(account => {
    localStorage.setItem('scada_token', 'kiosk-playlist-config-test')
    localStorage.setItem('scada_user', JSON.stringify(account))
    localStorage.setItem('scada_locale', 'zh-CN')
  }, user)
  const acknowledged: KioskPlaylist = {
    id: 10, name: '夜间轮播', screenIds: [100, 999], intervalSeconds: 20, monitorOnly: false,
    revision: 1720000000000, updatedTs: 1720000000000, updatedBy: '工程师', ackRevision: 1720000000000,
    ackTs: 1720000001000, ackBy: 'OP-A'
  }
  const pending: KioskPlaylist = {
    id: 11, name: '未确认列表', screenIds: [100], intervalSeconds: 30, monitorOnly: true,
    revision: 1720000002000, updatedTs: 1720000002000, updatedBy: '工程师', ackRevision: null, ackTs: null, ackBy: null
  }
  const state = { failScreens }
  await page.route('**/api/**', async route => {
    const path = new URL(route.request().url()).pathname, method = route.request().method()
    if (path === '/api/kiosk-playlists' && method === 'GET') return route.fulfill({ json: [acknowledged, pending] })
    if (path === '/api/screens') {
      if (state.failScreens) return route.fulfill({ status: 500, json: { message: '画面目录不可用' } })
      return route.fulfill({ json: [{ id: 100, name: '已发布画面', publishedRevision: 1 }] })
    }
    if (path === '/api/auth/site-info') return route.fulfill({ json: { siteName: '测试项目', demoMode: false } })
    if (path === '/api/license') return route.fulfill({ json: { status: 'Active', blocked: false } })
    if (path === '/api/health') return route.fulfill({ json: { status: 'ok' } })
    if (path === '/api/alarms/summary') return route.fulfill({ json: { unack: 0, acked: 0, rtnUnack: 0, flood: false } })
    return route.fulfill({ json: [] })
  })
  await mockProtocolCatalog(page)
  return state
}

test('kiosk playlist page shows terminal acknowledgement and distinguishes missing screens', async ({ page }) => {
  await fixture(page, false)
  await page.goto('/config/kiosk-playlists')
  const acknowledged = page.locator('[data-test="kiosk-playlists-table"]').getByRole('row').filter({ hasText: '夜间轮播' })
  await expect(acknowledged.locator('[data-test="kiosk-playlist-acknowledged"]')).toContainText('OP-A')
  await expect(acknowledged).toContainText('画面 #999 不在已发布目录中')
  const pending = page.locator('[data-test="kiosk-playlists-table"]').getByRole('row').filter({ hasText: '未确认列表' })
  await expect(pending.locator('[data-test="kiosk-playlist-unacknowledged"]')).toHaveText('未确认')

  await acknowledged.locator('[data-test="kiosk-playlist-replace-screens"]').click()
  const editor = page.locator('[data-test="kiosk-playlist-editor"]')
  await expect(editor.locator('[data-test="kiosk-playlist-missing-screens"]')).toContainText('#999')
  await editor.locator('[data-test="kiosk-playlist-remove-missing-999"]').click()
  await expect(editor.locator('[data-test="kiosk-playlist-missing-screens"]')).toHaveCount(0)
  await expect(editor.locator('[data-test="kiosk-playlist-order"]')).not.toContainText('#999')
})

test('kiosk playlist page marks unreadable screen catalogs as unverified and retries', async ({ page }) => {
  const state = await fixture(page, true)
  await page.goto('/config/kiosk-playlists')
  const row = page.locator('[data-test="kiosk-playlists-table"]').getByRole('row').filter({ hasText: '夜间轮播' })
  await expect(row).toContainText('画面 #999（暂无法核对）')
  await expect(page.locator('[data-test="kiosk-playlists-screens-error"]')).toContainText('画面目录不可用')
  state.failScreens = false
  await page.locator('[data-test="kiosk-playlists-screens-retry"]').click()
  await expect(row).toContainText('已发布画面')
  await expect(row).toContainText('画面 #999 不在已发布目录中')
})