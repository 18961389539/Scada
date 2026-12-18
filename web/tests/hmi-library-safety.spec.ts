import { test, expect, loginApi, applySession, mockProtocolCatalog } from './fixtures'
import type { ScreenDocument, ScreenNode } from '../src/screens/model'

const node = (id: string, fields: Partial<ScreenNode> = {}): ScreenNode => ({
  id, type: 'value', x: 20, y: 20, width: 140, height: 80, rotation: 0, text: id, color: '#7394b8', activeColor: '#34d399',
  unit: '', decimals: 1, min: 0, max: 100, activeThreshold: .5, tagId: null, alarmTagId: null,
  action: { type: 'none', screenId: null, tagId: null, value: 1 }, ...fields
})
const templateDocument = (value: number, bind = 'speed'): ScreenDocument => ({
  schemaVersion: 1, width: 800, height: 600, background: '#101b2d',
  nodes: [
    node('speed', { text: '转速', bind }),
    node('panel', { type: 'equipment-panel', x: 200, width: 320, height: 280, text: '泵面板',
      commands: [{ key: 'start', label: '启动', tagId: null, bind: 'cmd', value }] })
  ]
})

test('library version restore checks revision and usage separates drafts, pins and publish state', async ({ page, request }) => {
  const session = await loginApi(request), suffix = `${Date.now()}`
  const device = await (await request.post('/api/devices', { headers: session.headers, data: {
    name: `图库安全-${suffix}`, protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502, stationNumber: 1,
    byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 1000, enabled: false, areaId: 1
  } })).json()
  const tagBody = (name: string, address: number) => ({
    deviceId: device.id, name: `${name}-${suffix}`, area: 'HoldingRegister', address, dataType: 'UInt16',
    scale: 1, offset: 0, writable: true, archiveMode: 'None', archivePeriodSec: 600, deadband: 0
  })
  const run = await (await request.post('/api/tags', { headers: session.headers, data: tagBody('运行', 0) })).json()
  const cmd = await (await request.post('/api/tags', { headers: session.headers, data: tagBody('启停', 1) })).json()
  const key = `safe${suffix}`.slice(0, 40), name = `安全面板${suffix}`
  const created = await (await request.post('/api/hmi/library', { headers: session.headers, data: {
    key, name, category: '泵', kind: 'template', width: 800, height: 600, placeholders: ['speed', 'cmd'], document: templateDocument(1)
  } })).json()
  const id = created.item.id
  let revision = created.item.revision
  await request.post(`/api/hmi/library/${id}/publish`, { headers: session.headers, data: { revision, changeNote: 'v1' } })
  const updated = await (await request.put(`/api/hmi/library/${id}`, { headers: session.headers, data: {
    key, name, category: '泵', kind: 'template', width: 800, height: 600, placeholders: ['speed', 'cmd'], revision, document: templateDocument(2)
  } })).json()
  revision = updated.item.revision
  expect(updated.item.hasUnpublishedChanges).toBe(true)
  await request.post(`/api/hmi/library/${id}/publish`, { headers: session.headers, data: { revision, changeNote: 'v2' } })
  const screenDoc = (templateVersion: number | null) => ({
    schemaVersion: 1, width: 1200, height: 720, background: '#101b2d',
    nodes: [{
      id: 'p1', type: 'template', x: 10, y: 10, width: 400, height: 240, rotation: 0, text: 'P1',
      color: '#8c96a0', activeColor: '#e9ecef', unit: '', decimals: 1, min: 0, max: 100, activeThreshold: .5,
      tagId: null, templateKey: key, templateVersion,
      bindings: [{ key: 'speed', tagId: run.id }, { key: 'cmd', tagId: cmd.id }],
      action: { type: 'none', screenId: null, tagId: null, value: 0 }
    }]
  })
  const pinnedName = `固定画面-${suffix}`, draftName = `草稿画面-${suffix}`
  const pinned = await (await request.post('/api/screens', { headers: session.headers, data: { name: pinnedName } })).json()
  const pinnedSaved = await (await request.put(`/api/screens/${pinned.id}`, { headers: session.headers, data: { name: pinnedName, revision: 1, document: screenDoc(1) } })).json()
  await request.post(`/api/screens/${pinned.id}/publish`, { headers: session.headers, data: { revision: pinnedSaved.revision } })
  const draft = await (await request.post('/api/screens', { headers: session.headers, data: { name: draftName } })).json()
  await request.put(`/api/screens/${draft.id}`, { headers: session.headers, data: { name: draftName, revision: 1, document: screenDoc(null) } })

  await applySession(page, session)
  await page.goto('/config/hmi-library')
  await page.getByRole('tab', { name: /用户图库/ }).click()
  const row = page.locator('[data-test="library-items"] .el-table__row').filter({ hasText: name })
  await expect(row).toContainText('已发布 v2')
  await expect(row.locator('[data-test="library-template-thumb"]')).toHaveCount(1)
  await row.locator(`[data-test="library-usage-${key}"]`).click()
  const usage = page.locator('[data-test="library-usage-dialog"]')
  await expect(usage).toContainText('画面草稿')
  await expect(usage).toContainText(pinnedName)
  await expect(usage).toContainText(draftName)
  await expect(usage.locator('[data-test="library-usage-group-pinnedReferences"]')).toContainText(`已发布 v1`)
  await expect(usage.locator('[data-test="library-usage-group-pinnedReferences"]')).toContainText(`草稿固定 v1`)
  await page.keyboard.press('Escape')
  await expect(usage).not.toBeVisible()

  await row.locator(`[data-test="library-versions-${key}"]`).click()
  const versions = page.locator('[data-test="library-versions"]')
  await expect(versions.locator('.el-table__row')).toHaveCount(2)
  await versions.locator('[data-test="library-restore"]').last().click()
  const confirm = page.locator('.el-message-box')
  await expect(confirm).toContainText(`将 ${name} 的当前内容恢复为 v1`)
  await confirm.getByRole('button', { name: '恢复为草稿' }).click()
  await expect(versions.locator('[data-test="library-versions-error"]')).toHaveCount(0)
  await page.keyboard.press('Escape')
  await expect(row).toContainText('已发布 v2 · 有未发布修改')
  const listed = (await (await request.get('/api/hmi/library', { headers: session.headers })).json()).find((item: { key: string }) => item.key === key)
  expect(listed.revision).toBe(3)
  expect(listed.document.nodes[1].commands[0].value).toBe(1)
})

test('library versions ignore stale item rows and template import shows content diff with per-item skip', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('scada_token', 'library-safety-test')
    localStorage.setItem('scada_user', JSON.stringify({ id: 1, userName: 'admin', displayName: '管理员', role: 'Admin', access: { global: ['View', 'Control', 'AckAlarm', 'Configure', 'ManageUsers', 'System'], areas: [] } }))
    localStorage.setItem('scada_locale', 'zh-CN')
  })
  const item = (id: number, key: string, name: string, revision: number) => ({
    id, key, name, category: '泵', kind: 'template', svg: null, width: 800, height: 600,
    revision, publishedVersion: 1, hasUnpublishedChanges: false, updatedTs: 1, updatedBy: 'admin',
    placeholders: ['speed', 'cmd'], document: templateDocument(1), usedBy: ['画面A'],
    usage: { draftScreens: ['画面A'], pinnedReferences: [], republishScreens: [], templateUsers: [] }
  })
  const state = { items: [item(1, 'tpl-a', '模板A', 2), item(2, 'tpl-b', '模板B', 4)], imported: null as unknown[] | null }
  await page.route('**/api/**', async route => {
    const path = new URL(route.request().url()).pathname, method = route.request().method()
    if (path === '/api/hmi/library' && method === 'GET') return route.fulfill({ json: state.items })
    if (path === '/api/hmi/library/1/versions') return route.fulfill({ json: [
      { version: 1, changeNote: 'A v1', publishedBy: 'admin', publishedTs: 1 }
    ] })
    if (path === '/api/hmi/library/2/versions') return route.fulfill({ status: 500, json: { message: 'B 历史暂不可用' } })
    if (path === '/api/hmi/library/import') {
      state.imported = route.request().postDataJSON() as unknown[]
      return route.fulfill({ json: { added: 1, updated: 1 } })
    }
    if (path === '/api/auth/site-info') return route.fulfill({ json: { siteName: '测试项目', demoMode: false } })
    if (path === '/api/license') return route.fulfill({ json: { status: 'Active', blocked: false } })
    if (path === '/api/health') return route.fulfill({ json: { status: 'ok' } })
    if (path === '/api/alarms/summary') return route.fulfill({ json: { unack: 0, acked: 0, rtnUnack: 0, flood: false } })
    return route.fulfill({ json: [] })
  })
  await mockProtocolCatalog(page)
  await page.goto('/config/hmi-library')
  await page.getByRole('tab', { name: /用户图库/ }).click()

  // 切换条目时先清空历史；B 加载失败时不能残留 A 的版本，且恢复按钮禁用
  const versions = page.locator('[data-test="library-versions"]')
  await page.locator('[data-test="library-versions-tpl-a"]').click()
  await expect(versions).toContainText('A v1')
  await page.keyboard.press('Escape')
  await expect(versions).not.toBeVisible()
  await page.locator('[data-test="library-versions-tpl-b"]').click()
  await expect(versions).toContainText('模板B')
  await expect(versions.locator('[data-test="library-versions-error"]')).toContainText('B 历史暂不可用')
  await expect(versions).not.toContainText('A v1')
  await expect(versions.locator('[data-test="library-restore"]')).toHaveCount(0)
  await page.keyboard.press('Escape')
  await expect(versions).not.toBeVisible()

  // 模板覆盖前展示真实差异，并允许逐项跳过
  const incomingB = { ...state.items[1], placeholders: ['rpm', 'cmd'], document: templateDocument(1, 'rpm') }
  const incomingA = { ...state.items[0], placeholders: ['speed', 'cmd'], document: templateDocument(1) }
  const fresh = { ...state.items[0], id: 3, key: 'tpl-new', name: '新模板', revision: 0 }
  await page.locator('[data-test="library-json-file"]').setInputFiles({
    name: 'library.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify({ items: [incomingA, incomingB, fresh] }))
  })
  const compare = page.locator('[data-test="library-import-compare"]')
  await expect(compare).toBeVisible()
  const rowB = compare.locator('[data-test="library-import-compare-row"]').filter({ hasText: '模板B' })
  await expect(rowB.locator('[data-test="library-import-diff"]')).toContainText('改名的占位符')
  await expect(rowB.locator('[data-test="library-import-diff"]')).toContainText('speed → rpm')
  await rowB.locator('[data-test="library-import-skip-tpl-b"]').click()
  await expect(compare).toContainText('将覆盖 1 / 2 项')
  await compare.locator('[data-test="library-import-confirm"]').click()
  await expect.poll(() => state.imported?.length ?? 0).toBe(2)
  expect((state.imported ?? []).map(x => (x as { key: string }).key)).toEqual(['tpl-a', 'tpl-new'])

  // 筛选与选中详情：不进编辑器也能看到尺寸、占位符用途
  await page.locator('[data-test="library-filter"]').fill('模板B')
  await expect(page.locator('[data-test="library-items"] .el-table__row')).toHaveCount(1)
  await page.locator('[data-test="library-items"] .el-table__row').first().click()
  const detail = page.locator('[data-test="library-detail"]')
  await expect(detail).toContainText('800 × 600')
  await expect(detail).toContainText('speed')
  await page.locator('[data-test="library-filter"]').fill('')

  // 未修改直接关闭；修改占位符后取消/Esc 需确认
  await page.locator('[data-test="library-edit-tpl-a"]').click()
  const editor = page.locator('[data-test="library-template-dialog"]')
  await expect(editor).toBeVisible()
  await editor.getByRole('button', { name: '取消', exact: true }).click()
  await expect(editor).not.toBeVisible()
  await page.locator('[data-test="library-edit-tpl-a"]').click()
  await editor.getByRole('textbox', { name: '新占位符', exact: true }).fill('extra')
  await editor.getByRole('button', { name: '添加', exact: true }).click()
  await editor.getByRole('button', { name: '取消', exact: true }).click()
  const discard = page.locator('.el-message-box')
  await expect(discard).toContainText('有未保存的修改')
  await discard.getByRole('button', { name: '继续编辑' }).click()
  await expect(editor).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(discard).toBeVisible()
  await discard.getByRole('button', { name: '放弃修改' }).click()
  await expect(editor).not.toBeVisible()
})
