import { test, expect, applySession, loginApi, type APIRequestContext } from './fixtures'
import type { ScreenDocument, ScreenNode, ScreenSummary } from '../src/screens/model'

function node(id: string, type: ScreenNode['type'], extras: Partial<ScreenNode> = {}): ScreenNode {
  return {
    id, type, x: 40, y: 40, width: 220, height: 72, rotation: 0, text: id, color: '#7394b8', activeColor: '#34d399',
    unit: '', decimals: 1, min: 0, max: 100, activeThreshold: .5, tagId: null,
    action: { type: 'none', tagId: null, screenId: null, value: 1 }, ...extras
  }
}

async function create(request: APIRequestContext, headers: Record<string, string>, name: string, document?: ScreenDocument) {
  const created = await request.post('/api/screens', { headers, data: { name } })
  expect(created.status()).toBe(201)
  const screen = await created.json()
  const body = document ?? { schemaVersion: 1, width: 1200, height: 720, background: '#101b2d', nodes: [node('label', 'text', { text: name, width: 400 })] }
  const saved = await request.put(`/api/screens/${screen.id}`, { headers, data: { name, revision: screen.revision, document: body } })
  expect(saved.ok(), await saved.text()).toBeTruthy()
  const result = await saved.json()
  const published = await request.post(`/api/screens/${screen.id}/publish`, { headers, data: { revision: result.revision } })
  expect(published.ok(), await published.text()).toBeTruthy()
  return { id: screen.id as number, name }
}

test('workspace keeps per-tab history, tab actions, cache and restore', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const target = await create(request, auth.headers, `工作台目标${suffix}`)
  const quality = await create(request, auth.headers, `工作台质量${suffix}`)
  const source = await create(request, auth.headers, `工作台入口${suffix}`, {
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d', nodes: [
      node('label', 'text', { text: `工作台入口${suffix}`, width: 420 }),
      node('jump', 'button', { y: 160, text: '进入目标', action: { type: 'navigate', screenId: target.id, tagId: null, value: 1 } }),
      node('popup', 'button', { y: 260, text: '打开弹窗', action: { type: 'popup', screenId: target.id, tagId: null, value: 1 } })
    ]
  })
  await applySession(page, auth)
  await page.goto('/workspace')
  await expect(page.locator('[data-test="workspace-empty"]')).toBeVisible()

  const tab = (id: number) => page.locator(`[data-screen-id="${id}"]`)
  const activePane = page.locator('.ws-pane:visible')

  await page.locator('[data-test="workspace-open"]').click()
  await page.locator('[data-test="workspace-search"]').fill(suffix)
  await page.locator(`[data-test="workspace-catalog-${source.id}"]`).click()
  await expect(tab(source.id)).toHaveClass(/active/)
  await expect(activePane.locator('[data-testid="screen-runtime"]')).toBeVisible()

  await activePane.locator('[data-node-id="jump"]').click()
  await expect(tab(target.id)).toHaveClass(/active/)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)
  await expect(page.locator('[data-test="workspace-trail"]')).toContainText(source.name)
  await expect(page.locator('[data-test="workspace-trail"]')).toContainText(target.name)

  await page.locator('[data-test="workspace-back"]').click()
  await expect(tab(source.id)).toHaveClass(/active/)
  await activePane.locator('[data-node-id="popup"]').click()
  await expect(page.locator('[data-test="runtime-popup"]')).toBeVisible()
  await page.locator('[data-test="runtime-popup"] .runtime-popup-close').click()
  await expect(page.locator('[data-test="runtime-popup"]')).toHaveCount(0)

  await page.locator('[data-test="workspace-open"]').click()
  await page.locator('[data-test="workspace-search"]').fill(suffix)
  await page.locator(`[data-test="workspace-catalog-${quality.id}"]`).click()
  await expect(tab(quality.id)).toHaveClass(/active/)
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveCount(2)

  await tab(source.id).click()
  await activePane.locator('[data-node-id="popup"]').click()
  await expect(page.locator('[data-test="runtime-popup"]')).toBeVisible()
  await tab(quality.id).click()
  await expect(page.locator('[data-test="runtime-popup"]')).toHaveCount(0)

  await page.locator('[data-test="workspace-cache"]').click()
  await expect(page.locator('[data-test="workspace-cache"] input')).not.toBeChecked()
  await tab(source.id).click()
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveCount(1)
  await tab(quality.id).click()
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveCount(1)

  await page.reload()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(2)
  await expect(tab(quality.id)).toHaveClass(/active/)
  await tab(source.id).click()
  await expect(activePane.locator('[data-node-id="popup"]')).toBeVisible()
  await expect(page.locator('[data-test="workspace-forward"]')).toBeEnabled()
  await page.locator('[data-test="workspace-forward"]').click()
  await expect(tab(target.id)).toHaveClass(/active/)
  await page.locator('[data-test="workspace-back"]').click()
  await expect(activePane.locator('[data-node-id="jump"]')).toBeVisible()

  await page.locator('.ws-tab.active').click({ button: 'right' })
  await expect(page.locator('[data-test="workspace-context-menu"]')).toBeVisible()
  await page.locator('[data-test="workspace-menu-duplicate"]').click()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(3)
  await page.locator('.ws-tab.active').click({ button: 'right' })
  await page.locator('[data-test="workspace-menu-pin"]').click()
  await expect(page.locator('.ws-tab.active [data-test="workspace-pin-icon"]')).toBeVisible()
  await expect(page.locator('.ws-tab.active .ws-tab-close')).toHaveCount(0)

  await tab(quality.id).click()
  await page.locator('[data-test="workspace-tab-actions"]').click()
  await page.locator('[data-test="workspace-close-others"]').click()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(2)
  await page.locator('[data-test="workspace-tab-actions"]').click()
  await page.locator('[data-test="workspace-close-all"]').click()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)

  await page.locator('.ws-tab:has([data-test="workspace-pin-icon"])').click({ button: 'right' })
  await page.locator('[data-test="workspace-menu-pin"]').click()
  await page.locator('[data-test="workspace-tab-actions"]').click()
  await page.locator('[data-test="workspace-close-all"]').click()
  await expect(page.locator('[data-test="workspace-empty"]')).toBeVisible()

  await page.locator('[data-test="workspace-tab-actions"]').click()
  await page.locator('[data-test="workspace-reopen"]').click()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)
  await page.locator('[data-test="workspace-tab-actions"]').click()
  await page.locator('[data-test="workspace-close-all"]').click()
  await expect(page.locator('[data-test="workspace-empty"]')).toBeVisible()
})
test('workspace copies a shareable tab group link', async ({ page, context, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const first = await create(request, auth.headers, `链接甲${suffix}`)
  const second = await create(request, auth.headers, `链接乙${suffix}`)
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${first.id},${second.id}&active=1`)
  const tab = (id: number) => page.locator(`[data-screen-id="${id}"]`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(2)
  await expect(tab(second.id)).toHaveClass(/active/)

  await context.grantPermissions(['clipboard-read', 'clipboard-write'])
  await page.locator('[data-test="workspace-tab-actions"]').click()
  await page.locator('[data-test="workspace-copy-link"]').click()
  await expect(page.getByText('已复制标签组链接')).toBeVisible()
  const copied = await page.evaluate(() => navigator.clipboard.readText())
  expect(copied).toContain(`/workspace?screens=${first.id},${second.id}&active=1`)
})

test('switching back to an inactive tab marks live data as refreshing', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const first = await create(request, auth.headers, `刷新甲${suffix}`)
  const second = await create(request, auth.headers, `刷新乙${suffix}`)
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${first.id},${second.id}&active=0`)
  const tab = (id: number) => page.locator(`[data-screen-id="${id}"]`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(2)
  await expect(page.locator('.ws-pane:visible [data-testid="screen-runtime"]')).toBeVisible()

  // 切回时 load() 会重拉画面详情；延迟它才能稳定观察到"刷新中"标记。
  await page.route(url => url.pathname === `/api/screens/${first.id}`, async route => {
    await new Promise(resolve => setTimeout(resolve, 800))
    return route.continue()
  })

  await tab(second.id).click()
  await expect(tab(second.id)).toHaveClass(/active/)
  await tab(first.id).click()
  await expect(page.locator('[data-test="runtime-resuming"]')).toBeVisible()
  await expect(page.locator('[data-test="runtime-resuming"]')).toHaveCount(0, { timeout: 5000 })
})
test('workspace marks inactive tabs with unacknowledged alarms and lists all tabs', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  // 这里刻意用 mock 画面：发布校验会拒绝不存在的 tagId，而本用例要验证的正是 tagId 与报警的匹配。
  const summary = (id: number, name: string): ScreenSummary => ({
    id, name, areaId: null, revision: 1, publishedRevision: 1,
    updatedTs: Date.now(), updatedBy: 'admin', hasDraftChanges: false
  })
  const first = summary(9001, `报警甲${suffix}`)
  const second = summary(9002, `报警乙${suffix}`)
  const firstDoc: ScreenDocument = {
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
    nodes: [node('label', 'text', { text: first.name, tagId: 5001 })]
  }
  const secondDoc: ScreenDocument = {
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
    nodes: [node('label', 'text', { text: second.name, tagId: 5002 })]
  }
  await applySession(page, auth)
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: [first, second] }))
  await page.route(url => url.pathname === '/api/screens/9001' || url.pathname === '/api/screens/9002', route => {
    const id = Number(new URL(route.request().url()).pathname.split('/').pop())
    return route.fulfill({ json: { ...(id === 9001 ? first : second), document: id === 9001 ? firstDoc : secondDoc } })
  })
  const alarm = (id: number, tagId: number, level: string) => ({
    id, ruleId: 1, tagId, deviceId: null, level, message: `报警${id}`, value: 1, state: 'Unack',
    startTs: Date.now(), endTs: null, ackTs: null, ackUser: null, firstOut: false, chattering: false, shelved: false, suppressed: false
  })
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({
    json: { items: [alarm(1, 5001, 'Warning'), alarm(2, 5002, 'Critical')], total: 2, offset: 0, limit: 500, capped: false }
  }))
  await page.goto(`/workspace?screens=${first.id},${second.id}&active=0`)
  const tab = (id: number) => page.locator(`[data-screen-id="${id}"]`)

  // 激活时也会拉一次全局未确认报警：非活动标签同样要亮出红点。
  await expect(tab(first.id).locator('[data-test="workspace-tab-alarm"]')).toHaveText('1')
  await expect(tab(second.id).locator('[data-test="workspace-tab-alarm"]')).toHaveText('1')

  // 角标直接进入按该画面测点过滤的未确认报警，不再先弹短列表。
  await tab(first.id).locator('[data-test="workspace-tab-alarm"]').click()
  await expect(page).toHaveURL(/\/alarms/)
  const alarmUrl = new URL(page.url())
  expect(alarmUrl.searchParams.get('state')).toBe('unack')
  expect(alarmUrl.searchParams.get('tagIds')).toBe('5001')
  await page.goBack()
  await expect(tab(first.id).locator('[data-test="workspace-tab-alarm"]')).toHaveText('1')

  // 短列表留在标签菜单里，点一条留在监视页并定位测点。
  await tab(first.id).click({ button: 'right' })
  await expect(page.locator('[data-test="workspace-tab-alarm-item-1"]')).toHaveText('报警1')
  await expect(page.locator('[data-test="workspace-tab-alarms-dialog"]')).toHaveCount(0)
  await page.locator('[data-test="workspace-tab-alarm-item-1"]').click()
  await expect(page).toHaveURL(/\/workspace/)
  await expect(page.locator('[data-test="workspace-context-menu"]')).toHaveCount(0)

  await page.locator('[data-test="workspace-all-tabs"]').click()
  const allTabs = page.locator('.ws-all-tabs-popper .el-dropdown-menu__item')
  await expect(allTabs).toHaveCount(2)
  await expect(allTabs.nth(0).locator('[data-test="workspace-all-alarm"]')).toHaveText('1')
  await allTabs.nth(1).click()
  await expect(tab(second.id)).toHaveClass(/active/)

  // 本组报警汇总：按画面分组列出全部未确认报警，点一条定位到对应标签；分组标题可定位画面。
  await expect(page.locator('[data-test="workspace-alarm-summary-count"]')).toHaveText('2')
  await page.locator('[data-test="workspace-alarm-summary"]').click()
  const summaryDialog = page.locator('[data-test="workspace-alarm-summary-dialog"]')
  await expect(summaryDialog).toBeVisible()
  await expect(summaryDialog.locator('[data-test="workspace-summary-group-9001"]')).toContainText('1 条未确认')
  await expect(summaryDialog.locator('[data-test="workspace-summary-group-9002"]')).toContainText('1 条未确认')
  await summaryDialog.locator('[data-test="workspace-summary-alarm-1"]').click()
  await expect(summaryDialog).toBeHidden()
  await expect(tab(first.id)).toHaveClass(/active/)

  await page.locator('[data-test="workspace-alarm-summary"]').click()
  await expect(summaryDialog).toBeVisible()
  await summaryDialog.locator('[data-test="workspace-summary-group-9002"] [data-test="workspace-summary-locate"]').click()
  await expect(summaryDialog).toBeHidden()
  await expect(tab(second.id)).toHaveClass(/active/)
})

test('opening a tenth screen replaces the least recently used tab after confirmation', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const created = []
  for (let index = 0; index < 10; index++) created.push(await create(request, auth.headers, `上限${index}·${suffix}`))
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${created.slice(0, 9).map(screen => screen.id).join(',')}&active=0`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(9)
  await expect(page.locator('[data-test="workspace-count"]')).toContainText('9 / 9')

  await page.locator('[data-test="workspace-open"]').click()
  await page.locator('[data-test="workspace-search"]').fill(created[9].name)
  await page.locator(`[data-test="workspace-catalog-${created[9].id}"]`).click()

  // 上限与 3×3 容量对齐为 9：第 1 个是当前激活标签，不能被自动替换；最旧的非活动标签是第 2 个。
  await expect(page.locator('.el-message-box')).toContainText(created[1].name)
  await page.getByRole('button', { name: '关闭并打开' }).click()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(9)
  await expect(page.locator(`[data-screen-id="${created[1].id}"]`)).toHaveCount(0)
  await expect(page.locator(`[data-screen-id="${created[9].id}"]`)).toHaveCount(1)
})

test('grid2 warns about tabs beyond its four cells while grid3 shows all nine', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const created = []
  for (let index = 0; index < 5; index++) created.push(await create(request, auth.headers, `网格容量${index}·${suffix}`))
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${created.map(screen => screen.id).join(',')}&active=0`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(5)

  await page.locator('[data-test="workspace-layout-grid2"]').click()
  await expect(page.locator('[data-test="workspace-grid"]')).toHaveClass(/is-grid2/)
  await expect(page.locator('[data-test="workspace-cell"]')).toHaveCount(4)
  await expect(page.locator('[data-test="workspace-grid-overflow"]')).toContainText('其余 1 个')

  await page.locator('[data-test="workspace-layout-grid3"]').click()
  await expect(page.locator('[data-test="workspace-grid"]')).toHaveClass(/is-grid3/)
  await expect(page.locator('[data-test="workspace-cell"]')).toHaveCount(5)
  await expect(page.locator('[data-test="workspace-grid-overflow"]')).toHaveCount(0)
  await expect(page.locator('[data-test="workspace-grid-empty"]')).toBeVisible()
})

test('two workspace windows keep independent tab groups', async ({ page, context, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const first = await create(request, auth.headers, `窗口甲${suffix}`)
  const second = await create(request, auth.headers, `窗口乙${suffix}`)
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${first.id}&active=0`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)

  const other = await context.newPage()
  await applySession(other, auth)
  await other.goto(`/workspace?screens=${second.id}&active=0`)
  await expect(other.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)

  // sessionStorage 按窗口隔离：一个窗口刷新不能把另一个窗口的标签组覆盖掉。
  await page.reload()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)
  await expect(page.locator(`[data-screen-id="${first.id}"]`)).toHaveCount(1)
  await other.reload()
  await expect(other.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)
  await expect(other.locator(`[data-screen-id="${second.id}"]`)).toHaveCount(1)
  await other.close()
})

test('adds several catalog screens at once from the workspace picker', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const first = await create(request, auth.headers, `批量甲${suffix}`)
  const second = await create(request, auth.headers, `批量乙${suffix}`)
  await applySession(page, auth)
  await page.goto('/workspace')
  await expect(page.locator('[data-test="workspace-empty"]')).toBeVisible()

  await page.locator('[data-test="workspace-open"]').click()
  await page.locator('[data-test="workspace-search"]').fill(suffix)
  await page.locator(`[data-test="workspace-catalog-check-${first.id}"]`).click()
  await page.locator(`[data-test="workspace-catalog-check-${second.id}"]`).click()
  await page.locator('[data-test="workspace-catalog-add"]').click()

  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(2)
  await expect(page.locator(`[data-screen-id="${first.id}"]`)).toHaveCount(1)
  await expect(page.locator(`[data-screen-id="${second.id}"]`)).toHaveCount(1)
})
test('grid layouts show several screens at once and survive a refresh', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const first = await create(request, auth.headers, `平铺甲${suffix}`)
  const second = await create(request, auth.headers, `平铺乙${suffix}`)
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${first.id},${second.id}&active=0`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(2)

  await page.locator('[data-test="workspace-layout-grid2"]').click()
  await expect(page.locator('[data-test="workspace-grid"]')).toHaveClass(/is-grid2/)
  await expect(page.locator('[data-test="workspace-cell"]')).toHaveCount(2)
  await expect(page.locator('[data-test="workspace-grid-empty"]')).toBeVisible()
  // 平铺不暂停非活动页：两格都应挂载运行时（与标签切换的 suspended 行为不同）。
  await expect(page.locator('[data-test="workspace-cell"] [data-testid="screen-runtime"]')).toHaveCount(2)

  await page.locator('[data-test="workspace-cell"]').nth(1).locator('.ws-cell-head').click()
  await expect(page.locator('[data-test="workspace-cell"]').nth(1)).toHaveClass(/active/)

  // 布局模式随窗口快照保存，刷新后仍是 2×2。
  await page.reload()
  await expect(page.locator('[data-test="workspace-grid"]')).toHaveClass(/is-grid2/)

  await page.locator('[data-test="workspace-layout-grid3"]').click()
  await expect(page.locator('[data-test="workspace-grid"]')).toHaveClass(/is-grid3/)
  await expect(page.locator('[data-test="workspace-cell"]')).toHaveCount(2)
})
test('workspace keyboard shortcuts switch and close tabs', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const first = await create(request, auth.headers, `键甲${suffix}`)
  const second = await create(request, auth.headers, `键乙${suffix}`)
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${first.id},${second.id}&active=0`)
  const tab = (id: number) => page.locator(`[data-screen-id="${id}"]`)
  await expect(tab(first.id)).toHaveClass(/active/)

  await page.keyboard.press('Control+Tab')
  await expect(tab(second.id)).toHaveClass(/active/)
  await page.keyboard.press('Control+Tab')
  await expect(tab(first.id)).toHaveClass(/active/)

  await page.keyboard.press('Control+w')
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)
  await expect(tab(first.id)).toHaveCount(0)
})

test('pinned tabs survive closing the tabs to their right', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const created = []
  for (let index = 0; index < 3; index++) created.push(await create(request, auth.headers, `右关${index}${suffix}`))
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${created.map(screen => screen.id).join(',')}&active=0`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(3)

  await page.locator('.ws-tab.active').click({ button: 'right' })
  await page.locator('[data-test="workspace-menu-pin"]').click()
  await expect(page.locator('.ws-tab.active [data-test="workspace-pin-icon"]')).toBeVisible()

  await page.locator('.ws-tab.active').click({ button: 'right' })
  await page.locator('[data-test="workspace-menu-close-right"]').click()
  // 关闭右侧只移除未固定的标签，固定的当前标签必须留下。
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)
  await expect(page.locator(`[data-screen-id="${created[0].id}"]`)).toHaveCount(1)
})

test('background tab keeps last known data trust and says only alarms are monitored', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const summary = (id: number, name: string): ScreenSummary => ({
    id, name, areaId: null, revision: 1, publishedRevision: 1,
    updatedTs: Date.now(), updatedBy: 'admin', hasDraftChanges: false
  })
  const first = summary(9101, `可信甲${suffix}`)
  const second = summary(9102, `可信乙${suffix}`)
  const firstDoc: ScreenDocument = {
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
    nodes: [node('label', 'text', { text: first.name, tagId: 5001 })]
  }
  const secondDoc: ScreenDocument = {
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
    nodes: [node('label', 'text', { text: second.name, tagId: 5002 })]
  }
  await applySession(page, auth)
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: [first, second] }))
  await page.route(url => url.pathname === '/api/screens/9101' || url.pathname === '/api/screens/9102', route => {
    const id = Number(new URL(route.request().url()).pathname.split('/').pop())
    return route.fulfill({ json: { ...(id === 9101 ? first : second), document: id === 9101 ? firstDoc : secondDoc } })
  })
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({
    json: [
      { id: 5001, name: 'T1', unit: '', areaId: 1, deviceId: null },
      { id: 5002, name: 'T2', unit: '', areaId: 1, deviceId: null }
    ]
  }))
  await page.route(url => url.pathname.startsWith('/api/devices'), route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({
    json: { items: [], total: 0, offset: 0, limit: 500, capped: false }
  }))
  await page.route(url => url.pathname === '/api/realtime/freshness', route => route.fulfill({
    json: [{ tagId: 5001, staleAfterMs: 15000 }, { tagId: 5002, staleAfterMs: 15000 }]
  }))
  await page.route(url => url.pathname === '/api/realtime', route => {
    const ids = new URL(route.request().url()).searchParams.get('tagIds')?.split(',').map(Number) ?? []
    const values = ids.map(tagId => ({
      tagId, value: 1, quality: tagId === 5001 ? 'Bad' : 'Good', ts: Date.now(), simulated: false, text: null, error: null
    }))
    return route.fulfill({ json: values })
  })

  await page.goto(`/workspace?screens=${first.id},${second.id}&active=0`)
  const tab = (id: number) => page.locator(`[data-screen-id="${id}"]`)
  const activePane = page.locator('.ws-pane:visible')
  await expect(activePane.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'bad-quality')

  // 切到第二个画面：第一个标签转入后台，保留坏质量警告，并明确后台只监视报警、不监视数据质量。
  await tab(second.id).click()
  await expect(activePane.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'live')
  const firstTrust = tab(first.id).locator('[data-test="workspace-tab-trust"]')
  await expect(firstTrust).toContainText('⚠')
  await expect(firstTrust).toHaveAttribute('data-trust-state', 'bad-quality')
  await expect(firstTrust).toHaveAttribute('title', /质量不良/)
  await expect(firstTrust).toHaveAttribute('title', /不监视数据质量/)
  await expect(tab(second.id).locator('[data-test="workspace-tab-trust"]')).toHaveCount(0)

  // 再切回第一个：第二个标签在后台保留“暂停前数据正常”，显示暂停标记而不是警告。
  await tab(first.id).click()
  const secondTrust = tab(second.id).locator('[data-test="workspace-tab-trust"]')
  await expect(secondTrust).toContainText('Ⅱ')
  await expect(secondTrust).toHaveAttribute('data-trust-state', 'live')
  await expect(secondTrust).toHaveAttribute('title', /暂停前数据正常/)
  await expect(secondTrust).toHaveAttribute('title', /不监视数据质量/)
})

test('named tab group presets can be saved, set as default and restored on a fresh window', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const first = await create(request, auth.headers, `预设甲${suffix}`)
  const second = await create(request, auth.headers, `预设乙${suffix}`)
  const presetThird = await create(request, auth.headers, `预设丙${suffix}`)
  await applySession(page, auth)
  await page.goto(`/workspace?screens=${first.id},${second.id},${presetThird.id}&active=1&layout=grid2`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(3)

  await page.locator('[data-test="workspace-presets"]').click()
  await page.locator('[data-test="workspace-preset-save"]').click()
  const dialog = page.locator('[data-test="workspace-presets-dialog"]')
  await expect(dialog).toBeVisible()
  await dialog.locator('[data-test="workspace-preset-name"]').fill('1 号炉巡检')
  await dialog.locator('[data-test="workspace-preset-save-current"]').click()
  await expect(page.getByText('已保存标签组「1 号炉巡检」')).toBeVisible()
  const row = dialog.locator('[data-test="workspace-preset-row"]')
  await expect(row).toHaveCount(1)
  await expect(row).toContainText('1 号炉巡检')
  await expect(row).toContainText('3 个画面 · 2×2')

  await row.locator('[data-test="workspace-preset-default"]').click()
  await expect(page.getByText('已将「1 号炉巡检」设为默认组')).toBeVisible()
  await expect(row).toContainText('默认')
  await dialog.locator('.el-dialog__headerbtn').click()
  await expect(dialog).toBeHidden()

  // 换班/重启场景：清掉本窗口会话快照后重新进入无画面参数的 /workspace，应自动调出默认组并恢复布局与激活项。
  await page.evaluate(() => sessionStorage.clear())
  await page.goto('/workspace')
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(3)
  await expect(page.locator('[data-test="workspace-grid"]')).toHaveClass(/is-grid2/)
  await expect(page.locator('.ws-tab.active')).toHaveAttribute('data-screen-id', String(second.id))

  // 一键调出：从只有一个标签的会话打开预设，替换为组内 3 个画面。
  await page.goto(`/workspace?screens=${presetThird.id}&active=0`)
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(1)
  await page.locator('[data-test="workspace-presets"]').click()
  await page.locator('.ws-presets-popper [data-test="workspace-preset-option"]').filter({ hasText: '1 号炉巡检' }).click()
  await expect(page.getByText('已调出标签组「1 号炉巡检」')).toBeVisible()
  await expect(page.locator('[data-test="workspace-tabs"] .ws-tab')).toHaveCount(3)
  await expect(page.locator('[data-test="workspace-grid"]')).toHaveClass(/is-grid2/)
  await expect(page.locator('.ws-tab.active')).toHaveAttribute('data-screen-id', String(second.id))
})

test('alarm badge retries tag prefetch first and explains when it falls back to all unacked alarms', async ({ page, request }) => {
  test.setTimeout(120000)
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const summary = (id: number, name: string): ScreenSummary => ({
    id, name, areaId: null, revision: 1, publishedRevision: 1,
    updatedTs: Date.now(), updatedBy: 'admin', hasDraftChanges: false
  })
  const first = summary(9201, `回退甲${suffix}`)
  const retryable = summary(9202, `回退乙${suffix}`)
  const failing = summary(9203, `回退丙${suffix}`)
  const doc = (name: string, tagId: number): ScreenDocument => ({
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
    nodes: [node('label', 'text', { text: name, tagId })]
  })
  let retryableCalls = 0
  await applySession(page, auth)
  await page.route(url => url.pathname === '/api/screens', route => route.fulfill({ json: [first, retryable, failing] }))
  await page.route(url => url.pathname.startsWith('/api/screens/'), route => {
    const id = Number(new URL(route.request().url()).pathname.split('/').pop())
    if (id === 9202) {
      retryableCalls++
      if (retryableCalls === 1) return route.fulfill({ status: 500, body: 'temporary failure' })
      return route.fulfill({ json: { ...retryable, document: doc(retryable.name, 5002) } })
    }
    if (id === 9203) return route.fulfill({ status: 500, body: 'missing screen' })
    return route.fulfill({ json: { ...first, document: doc(first.name, 5001) } })
  })
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({
    json: [
      { id: 5001, name: 'T1', unit: '', areaId: 1, deviceId: null },
      { id: 5002, name: 'T2', unit: '', areaId: 1, deviceId: null }
    ]
  }))
  await page.route(url => url.pathname.startsWith('/api/devices'), route => route.fulfill({ json: [] }))
  await page.route(url => url.pathname === '/api/realtime', route => route.fulfill({ json: [] }))
  const alarm = { id: 1, ruleId: 1, tagId: 5001, deviceId: null, level: 'Warning', message: '报警1', value: 1, state: 'Unack', startTs: Date.now(), endTs: null, ackTs: null, ackUser: null, firstOut: false, chattering: false, shelved: false, suppressed: false }
  await page.route(url => url.pathname === '/api/alarms/page', route => route.fulfill({
    json: { items: [alarm], total: 1, offset: 0, limit: 500, capped: false }
  }))

  await page.goto(`/workspace?screens=${first.id},${retryable.id},${failing.id}&active=0`)
  const tab = (id: number) => page.locator(`[data-screen-id="${id}"]`)
  await expect(tab(first.id).locator('[data-test="workspace-tab-alarm"]')).toHaveText('1', { timeout: 20000 })
  await expect(tab(retryable.id).locator('[data-test="workspace-tab-alarm"]')).toHaveText('?', { timeout: 20000 })
  await expect(tab(failing.id).locator('[data-test="workspace-tab-alarm"]')).toHaveText('?', { timeout: 20000 })

  // 徽标为 ? 时先重试测点绑定；重试成功则继续按该画面测点过滤，不弹回退确认。
  await tab(retryable.id).locator('[data-test="workspace-tab-alarm"]').click()
  await expect(page).toHaveURL(/\/alarms\?/)
  let url = new URL(page.url())
  expect(url.searchParams.get('state')).toBe('unack')
  expect(url.searchParams.get('tagIds')).toBe('5002')
  expect(url.searchParams.get('workspaceFallback')).toBeNull()
  await expect(page.locator('[data-test="alarm-workspace-fallback"]')).toHaveCount(0)

  await page.goBack()
  await expect(tab(failing.id).locator('[data-test="workspace-tab-alarm"]')).toHaveText('?', { timeout: 20000 })
  // 重试仍失败：先明确告知将回退到全部未确认报警，确认后报警页仍保留这条说明。
  await tab(failing.id).locator('[data-test="workspace-tab-alarm"]').click()
  const box = page.locator('.el-message-box')
  await expect(box).toContainText('画面测点未就绪', { timeout: 20000 })
  await expect(box).toContainText('可能包含无关画面')
  await box.getByRole('button', { name: '查看全部未确认报警' }).click()
  await expect(page).toHaveURL(/\/alarms\?/)
  url = new URL(page.url())
  expect(url.searchParams.get('state')).toBe('unack')
  expect(url.searchParams.get('workspaceFallback')).toBe('1')
  expect(url.searchParams.get('tagIds')).toBeNull()
  await expect(page.locator('[data-test="alarm-workspace-fallback"]')).toBeVisible()
  await expect(page.locator('[data-test="alarm-workspace-fallback"]')).toContainText('该画面测点未就绪，已显示全部未确认报警')
})
