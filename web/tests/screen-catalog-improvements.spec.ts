import { test, expect, type APIRequestContext, type Page } from './fixtures'
import type { ScreenDocument, ScreenNode } from '../src/screens/model'

async function login(request: APIRequestContext) {
  const response = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(response.ok(), await response.text()).toBeTruthy()
  const auth = await response.json()
  return { ...auth, headers: { Authorization: `Bearer ${auth.token}` } }
}

async function sign(page: Page, auth: { token: string; user: unknown }): Promise<void> {
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token)
    localStorage.setItem('scada_user', JSON.stringify(user))
    localStorage.setItem('scada_locale', 'zh-CN')
  }, auth)
}

function node(id: string, type: ScreenNode['type'], extras: Partial<ScreenNode> = {}): ScreenNode {
  return {
    id, type, x: 40, y: 40, width: 220, height: 72, rotation: 0, text: id, color: '#7394b8', activeColor: '#34d399',
    unit: '', decimals: 1, min: 0, max: 100, activeThreshold: .5, tagId: null,
    action: { type: 'none', tagId: null, screenId: null, value: 1 }, ...extras
  }
}

function screenDocument(nodes: ScreenNode[]): ScreenDocument {
  return { schemaVersion: 1, width: 1200, height: 720, background: '#101b2d', nodes }
}

async function createPublished(request: APIRequestContext, headers: Record<string, string>, name: string, extra: { areaId?: number; folderId?: number; document?: ScreenDocument } = {}) {
  const created = await request.post('/api/screens', { headers, data: { name, areaId: extra.areaId ?? null, folderId: extra.folderId ?? null } })
  expect(created.status(), await created.text()).toBe(201)
  const screen = await created.json()
  const saved = await request.put(`/api/screens/${screen.id}`, { headers, data: {
    name, revision: screen.revision,
    document: extra.document ?? screenDocument([node('label', 'text', { text: name, width: 400 })])
  } })
  expect(saved.ok(), await saved.text()).toBeTruthy()
  const draft = await saved.json()
  const published = await request.post(`/api/screens/${screen.id}/publish`, { headers, data: { revision: draft.revision } })
  expect(published.ok(), await published.text()).toBeTruthy()
  return { id: screen.id as number, name }
}

test('screen catalog finds screens by tag and device names from the published index', async ({ page, request }) => {
  const auth = await login(request)
  const suffix = `${Date.now()}`
  const deviceResponse = await request.post('/api/devices', { headers: auth.headers, data: {
    name: `3 号炉-${suffix}`, protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502, stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 1000, enabled: false
  } })
  expect(deviceResponse.ok(), await deviceResponse.text()).toBeTruthy()
  const device = await deviceResponse.json()
  const tagResponse = await request.post('/api/tags', { headers: auth.headers, data: {
    deviceId: device.id, name: `炉温-${suffix}`, area: 'HoldingRegister', address: 0, dataType: 'Float', scale: 1, offset: 0, writable: false, archiveMode: 'None', deadband: 0, archivePeriodSec: 600
  } })
  expect(tagResponse.ok(), await tagResponse.text()).toBeTruthy()
  const tag = await tagResponse.json()
  const withTag = await createPublished(request, auth.headers, `测点画面${suffix}`, {
    document: screenDocument([node('label', 'text', { text: '炉温', tagId: tag.id, width: 400 })])
  })
  const plain = await createPublished(request, auth.headers, `普通画面${suffix}`)
  await sign(page, auth)
  await page.goto('/screens')
  const search = page.locator('[data-test="screens-search"]')
  await search.fill(`3号炉-${suffix}`)
  await expect(page.locator(`[data-test="screen-card-${withTag.id}"]`)).toBeVisible()
  await expect(page.locator(`[data-test="screen-card-${plain.id}"]`)).toHaveCount(0)
  await search.fill(`炉温-${suffix}`)
  await expect(page.locator(`[data-test="screen-card-${withTag.id}"]`)).toBeVisible()
  await expect(page.locator(`[data-test="screen-card-${plain.id}"]`)).toHaveCount(0)
})

test('screen catalog marks missing thumbnails and retries them', async ({ page, request }) => {
  const auth = await login(request)
  const suffix = `${Date.now()}`
  const target = await createPublished(request, auth.headers, `缩略图重试${suffix}`)
  let fail = true
  await page.route(url => url.pathname.endsWith('/thumbnail'), route => fail
    ? route.fulfill({ status: 500, json: { message: '缩略图生成失败' } })
    : route.continue())
  await sign(page, auth)
  await page.goto('/screens')
  await page.locator('[data-test="screens-search"]').fill(suffix)
  const card = page.locator(`[data-test="screen-card-${target.id}"]`)
  await expect(card.getByText('缩略图不可用')).toBeVisible()
  fail = false
  await card.locator(`[data-test="screen-thumb-retry-${target.id}"]`).click()
  await expect(card.locator('[data-screen-thumb] svg')).toBeVisible()
  await expect(card.getByText('缩略图不可用')).toHaveCount(0)
})

test('screen catalog labels draft thumbnails for editors with unpublished changes', async ({ page, request }) => {
  const auth = await login(request)
  const suffix = `${Date.now()}`
  const target = await createPublished(request, auth.headers, `草稿角标${suffix}`)
  const detailResponse = await request.get(`/api/screens/${target.id}?draft=true`, { headers: auth.headers })
  expect(detailResponse.ok(), await detailResponse.text()).toBeTruthy()
  const detail = await detailResponse.json()
  const changed: ScreenDocument = { ...detail.document, nodes: detail.document.nodes.map((item: ScreenNode, index: number) => index === 0 ? { ...item, text: '草稿改动' } : item) }
  const saved = await request.put(`/api/screens/${target.id}`, { headers: auth.headers, data: { name: target.name, revision: detail.revision, document: changed } })
  expect(saved.ok(), await saved.text()).toBeTruthy()
  await sign(page, auth)
  await page.goto('/screens')
  await page.locator('[data-test="screens-search"]').fill(suffix)
  const card = page.locator(`[data-test="screen-card-${target.id}"]`)
  await expect(card.locator(`[data-test="screen-thumb-draft-${target.id}"]`)).toHaveText('草稿预览')
  await expect(card.locator(`[data-test="screen-thumb-draft-${target.id}"]`)).toHaveAttribute('title', /草稿 V4.*已发布 V3/)
})

test('run button shows its published version, flags a version drift, and confirms on a stale list', async ({ page, request }) => {
  const auth = await login(request)
  const suffix = `${Date.now()}`
  const target = await createPublished(request, auth.headers, `版本确认${suffix}`)
  await sign(page, auth)
  await page.goto('/screens')
  await page.locator('[data-test="screens-search"]').fill(suffix)
  const card = page.locator(`[data-test="screen-card-${target.id}"]`)
  await expect(card.locator(`[data-test="screen-run-${target.id}"]`)).toHaveText('运行 V3')

  const detail = await (await request.get(`/api/screens/${target.id}?draft=true`, { headers: auth.headers })).json()
  const next: ScreenDocument = { ...detail.document, nodes: detail.document.nodes.map((item: ScreenNode, index: number) => index === 0 ? { ...item, text: '第二版' } : item) }
  const saved = await (await request.put(`/api/screens/${target.id}`, { headers: auth.headers, data: { name: target.name, revision: detail.revision, document: next } })).json()
  const republished = await request.post(`/api/screens/${target.id}/publish`, { headers: auth.headers, data: { revision: saved.revision } })
  expect(republished.ok(), await republished.text()).toBeTruthy()

  await card.locator(`[data-test="screen-run-${target.id}"]`).click()
  await expect(page.locator('[data-test="runtime-version-drift"]')).toContainText('列表显示 V3')
  await expect(page.locator('[data-test="runtime-version-drift"]')).toContainText('当前已发布 V5')
  await expect(page.locator('[data-test="runtime-version"]')).toContainText('运行版本 5')

  await page.locator('[data-test="screen-back"]').click()
  await page.locator('[data-test="screens-search"]').fill(suffix)
  await expect(page.locator(`[data-test="screen-card-${target.id}"]`)).toBeVisible()
  let failList = true
  await page.route(url => url.pathname === '/api/screens', route => route.request().method() === 'GET' && failList
    ? route.fulfill({ status: 500, json: { message: '画面服务暂时不可用' } })
    : route.continue())
  await page.getByRole('button', { name: '刷新', exact: true }).click()
  await expect(page.locator('[data-test="screens-load-error"]')).toContainText('画面服务暂时不可用')
  await expect(page.locator('[data-test="screens-stale-hint"]')).toBeVisible()
  await page.locator(`[data-test="screen-run-${target.id}"]`).click()
  await expect(page.getByRole('button', { name: '仍然运行', exact: true })).toBeVisible()
  await page.getByRole('button', { name: '取消', exact: true }).click()
  await expect(page).toHaveURL(/\/screens(\?|$)/)
  failList = false
})

test('screen catalog exposes publisher, area sort, references and stacked folder filters', async ({ page, request }) => {
  const auth = await login(request)
  const suffix = `${Date.now()}`
  const areasResponse = await request.get('/api/areas', { headers: auth.headers })
  expect(areasResponse.ok(), await areasResponse.text()).toBeTruthy()
  const areas = await areasResponse.json() as { id: number; name: string }[]
  expect(areas.length).toBeGreaterThan(0)
  const area = areas[0]
  const folderResponse = await request.post('/api/screens/folders', { headers: auth.headers, data: { name: `目录${suffix}`, areaId: area.id, parentId: null, sortOrder: 0 } })
  expect(folderResponse.ok(), await folderResponse.text()).toBeTruthy()
  const folder = await folderResponse.json()
  const target = await createPublished(request, auth.headers, `引用画面${suffix}`, { areaId: area.id, folderId: folder.id })
  const other = await createPublished(request, auth.headers, `普通画面${suffix}`, { areaId: area.id })
  const layoutName = `引用布局${suffix}`
  const layoutResponse = await request.post('/api/hmi/layouts', { headers: auth.headers, data: {
    name: layoutName,
    document: { monitors: [{ name: '主屏', columns: 12, rows: 12, regions: [{ id: 'main', kind: 'screen', screenId: target.id, row: 1, col: 1, rowSpan: 12, colSpan: 12 }] }] }
  } })
  expect(layoutResponse.ok(), await layoutResponse.text()).toBeTruthy()
  const layout = await layoutResponse.json()
  const layoutPublished = await request.post(`/api/hmi/layouts/${layout.id}/publish`, { headers: auth.headers, data: { revision: layout.revision, note: '引用摘要' } })
  expect(layoutPublished.ok(), await layoutPublished.text()).toBeTruthy()
  const stationName = `Station-${suffix}`
  const stationResponse = await request.post('/api/hmi/workstations', { headers: auth.headers, data: { name: stationName, description: null, layoutId: layout.id, allowControl: true } })
  expect(stationResponse.ok(), await stationResponse.text()).toBeTruthy()
  const referencing = await createPublished(request, auth.headers, `入口画面${suffix}`, {
    areaId: area.id,
    document: screenDocument([node('go', 'button', { text: '去', action: { type: 'navigate', screenId: target.id, tagId: null, value: 1 } })])
  })
  await sign(page, auth)
  await page.goto('/screens')
  await page.locator('[data-test="screens-search"]').fill(suffix)
  const card = page.locator(`[data-test="screen-card-${target.id}"]`)
  await expect(card.locator('[data-test="screen-published-by"]')).toContainText('发布人')
  await expect(card.locator('[data-test="screen-layouts"]')).toContainText(layoutName)
  await expect(card.locator('[data-test="screen-refs-workstations"]')).toContainText(stationName)
  await expect(card.locator('[data-test="screen-refs-screens"]')).toContainText(referencing.name)
  await page.locator(`[data-test="screens-folder-${folder.id}"]`).click()
  await expect(page.locator(`[data-test="screen-card-${target.id}"]`)).toBeVisible()
  await expect(page.locator(`[data-test="screen-card-${other.id}"]`)).toHaveCount(0)
  await page.locator('[data-test="screens-sort"]').click()
  await page.getByRole('option', { name: '按发布人', exact: true }).click()
  await expect(page).toHaveURL(/sort=publishedBy/)
  await page.locator('[data-test="screens-sort"]').click()
  await page.getByRole('option', { name: '按区域', exact: true }).click()
  await expect(page).toHaveURL(/sort=area/)
})
