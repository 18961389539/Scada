import { test, expect, type APIRequestContext, type Page } from './fixtures'
import { loginApi } from './fixtures'
import { SERVER_URL } from './ports'

async function session(page: Page, request: APIRequestContext): Promise<void> {
  const login = await loginApi(request)
  await page.addInitScript(data => {
    localStorage.setItem('scada_token', data.token)
    localStorage.removeItem('scada_user')
    localStorage.setItem('scada_sound', 'off')
  }, login)
}

function tagsFor(deviceId: number) {
  return Array.from({ length: 5000 }, (_, index) => ({
    id: 910001 + index,
    deviceId,
    name: `Perf-${String(index + 1).padStart(5, '0')}`,
    kind: 'Physical',
    description: 'Large catalog fixture',
    area: 'HoldingRegister',
    address: index,
    dataType: 'Float',
    scale: 1,
    offset: 0,
    unit: 'V',
    writable: false,
    archiveMode: 'OnChange',
    deadband: 0,
    archivePeriodSec: 600
  }))
}

async function fixture(page: Page, request: APIRequestContext) {
  await session(page, request)
  const device = { id: 920001, name: 'Performance device', protocol: 'ModbusTcp', areaId: 1, enabled: false }
  const tags = tagsFor(device.id)
  await page.route('**/api/devices', route => route.fulfill({ json: [device] }))
  await page.route('**/api/health', route => route.fulfill({
    json: { devices: [{ deviceId: device.id, name: device.name, online: true, error: null }], onlineDevices: 1, totalDevices: 1, busBacklog: 0, warnings: [], disk: { freeGb: 30, totalGb: 100 } }
  }))
  await page.route('**/api/realtime*', route => route.fulfill({ json: [] }))
  await page.route('**/api/realtime/freshness', route => route.fulfill({
    json: tags.map(tag => ({ tagId: tag.id, staleAfterMs: 15_000 }))
  }))
  await page.route('**/api/alarms*', route => route.fulfill({ json: [] }))
  await page.route('**/api/tags*', async route => {
    const url = new URL(route.request().url())
    if (url.pathname !== '/api/tags') return route.continue()
    const search = url.searchParams.get('search') ?? ''
    const delay = search === 'Slow-9999' ? 500 : search === 'Fast-9999' ? 20 : 0
    if (delay) await new Promise(resolve => setTimeout(resolve, delay))
    const all = search === 'Fast-9999'
      ? [{ ...tags[0], id: 999998, name: 'Fast-9999' }]
      : search === 'Slow-9999'
        ? [{ ...tags[0], id: 999997, name: 'Slow-9999' }]
        : tags.filter(tag => tag.name.includes(search))
    const skip = Number(url.searchParams.get('skip') ?? 0)
    const take = Number(url.searchParams.get('take') ?? all.length)
    return route.fulfill({
      json: all.slice(skip, skip + take),
      headers: {
        'X-Total-Count': String(all.length),
        'X-Abnormal-Count': '0',
        'X-Bad-Quality-Count': '0',
        'X-Stale-Count': '0',
        'X-Missing-Count': '0'
      }
    })
  })
  return tags
}

test('large realtime catalog keeps a bounded page and the latest search wins', async ({ page, request }) => {
  test.setTimeout(120000)
  await fixture(page, request)
  const started = Date.now()
  await page.goto(`${SERVER_URL}/realtime`)
  const rows = page.locator('.el-table__body-wrapper .el-table__row')
  await expect(rows).toHaveCount(100)
  expect(Date.now() - started).toBeLessThan(5000)

  const search = page.locator('input[data-test="realtime-search"], [data-test="realtime-search"] input')
  await search.fill('Slow-9999')
  await page.waitForTimeout(350)
  await search.fill('Fast-9999')
  await expect(rows).toHaveCount(1)
  await expect(rows.first()).toContainText('Fast-9999')
})