import { test, expect, type APIRequestContext, type Page, loginApi, applySession } from './fixtures'
import type { Recipe, RecipeCompare, RecipeDownload, RecipeTemplate } from '../src/api/recipes'

const template: RecipeTemplate = {
  id: 901, name: 'Pump A', areaId: 1, description: null, dualApproval: false, revision: 1, updatedTs: 1, updatedBy: 'admin',
  parameters: [{ key: 'pressure', name: '出口压力', tagId: 921, unit: 'MPa', min: 0, max: 50, defaultValue: 10 }]
}
const recipe: Recipe = {
  id: 911, templateId: 901, templateName: 'Pump A', areaId: 1, name: 'Batch A', description: null,
  version: 4, publishedVersion: 3, versionStatus: 'Draft', hasDraft: true, parameters: template.parameters,
  updatedTs: 2, updatedBy: 'admin', values: [{ key: 'pressure', value: 12 }], note: '草稿', source: 'manual'
}
const compare: RecipeCompare = {
  leftLabel: 'Batch A v4', rightLabel: 'Batch A v3', differences: 1,
  rows: [{
    key: 'pressure', name: '出口压力', unit: 'MPa', tagId: 921,
    leftUnit: 'MPa', rightUnit: 'bar', leftTagId: 921, rightTagId: 922,
    left: 12, right: 10, different: true
  }]
}
const pending: RecipeDownload = {
  id: 1002, recipeId: 911, recipeName: 'Batch A', version: 3, templateId: 901, areaId: 1,
  status: 'PartiallyApplied', statusLabel: '部分下发', requestedBy: 'operator-a', approvedBy: null, approvalId: null,
  createdTs: Date.now(), startedTs: Date.now(), endedTs: Date.now(), written: 1, message: '部分下发：出口压力结果未知',
  doneCount: 1, unknownCount: 1, failedCount: 0, skippedCount: 0, needsFieldCheck: true, needsVerification: true,
  verifiedBy: null, verifiedTs: null, verifyResult: 'None', verifyNote: null, verifyResolvedTs: null,
  results: [{ key: 'pressure', name: '出口压力', tagId: 921, target: 0.005, before: 0, readBack: null, status: 'unknown', message: '结果未知', checkedTs: Date.now() }],
  verifications: []
}

async function prepare(page: Page, request: APIRequestContext): Promise<void> {
  await applySession(page, await loginApi(request))
  await page.route(url => url.pathname === '/api/areas', route => route.fulfill({ json: [{ id: 1, name: '一车间' }] }))
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({ json: [{ id: 931, name: '泵站', areaId: 1 }] }))
  await page.route(url => url.pathname === '/api/tags', route => route.fulfill({ json: [{ id: 921, name: '出口压力', deviceId: 931, writable: true }] }))
  await page.route(url => url.pathname === '/api/recipes/templates', route => route.fulfill({ json: [template] }))
  await page.route(url => url.pathname === '/api/recipes', route => route.fulfill({ json: [recipe] }))
  await page.route(url => url.pathname === '/api/recipes/downloads', route => route.fulfill({ json: [pending] }))
  await page.route(url => url.pathname === '/api/recipes/compare', route => route.fulfill({ json: compare }))
  await page.goto('/recipes')
  await expect(page.locator('[data-test="recipes"] .el-table__row')).toHaveCount(1)
}

test('配方列表标出版本、下装按钮带版本并提供草稿/发布差异', async ({ page, request }) => {
  await prepare(page, request)
  const row = page.locator('[data-test="recipes"] .el-table__row')
  await expect(row.locator('[data-test="recipe-parameter-version-911"]')).toHaveText('草稿 v4')
  await expect(row.locator('[data-test="recipe-download-911"]')).toHaveText('下装 v3')
  await row.locator('[data-test="recipe-version-diff-911"]').click()
  const compareDialog = page.locator('[data-test="recipe-compare"]')
  await expect(compareDialog).toContainText('出口压力')
  await expect(compareDialog).toContainText('MPa')
  await expect(compareDialog).toContainText('bar')
})

test('发布确认直接显示相对当前发布版的参数、单位和测点差异', async ({ page, request }) => {
  await prepare(page, request)
  let published = 0
  await page.route('**/api/recipes/911/versions/4/publish', route => {
    published++
    return route.fulfill({ json: { ...recipe, version: 4, publishedVersion: 4, versionStatus: 'Published', hasDraft: false } })
  })
  await page.locator('[data-test="recipe-more-911"]').click()
  await page.locator('[data-test="recipe-publish-911"]:visible').click()
  const dialog = page.locator('[data-test="recipe-publish-dialog"]')
  await expect(dialog).toContainText('相对当前发布版变更 1 项')
  await expect(dialog.locator('[data-test="recipe-publish-changes"]')).toContainText('目标值 12 → 10')
  await expect(dialog.locator('[data-test="recipe-publish-changes"]')).toContainText('单位 MPa → bar')
  await expect(dialog.locator('[data-test="recipe-publish-changes"]')).toContainText('绑定测点')
  await dialog.locator('[data-test="recipe-publish-confirm"]').click()
  await expect.poll(() => published).toBe(1)
})

test('现场核验初始不选结论，显示无可靠回读证据，待核实保持问题开启并追加留痕', async ({ page, request }) => {
  await prepare(page, request)
  let submitted = ''
  await page.route(url => url.pathname === '/api/recipes/downloads/1002', route => route.fulfill({ json: pending }))
  await page.route(url => url.pathname === '/api/recipes/downloads/1002/verify', route => {
    const body = route.request().postDataJSON() as { result: number; note: string }
    submitted = `${body.result}:${body.note}`
    return route.fulfill({
      json: {
        ...pending,
        verifiedBy: 'admin', verifiedTs: Date.now(), verifyResult: 'Pending', verifyNote: body.note,
        needsVerification: true, verifyResolvedTs: null,
        verifications: [{ id: 1, ts: Date.now(), userName: 'admin', result: 'Pending', note: body.note }]
      }
    })
  })
  await page.getByRole('button', { name: '刷新', exact: true }).click()
  await page.locator('[data-test="download-detail-1002"]').click()
  const drawer = page.locator('[data-test="download-detail"]')
  await expect(drawer).toBeVisible()
  await expect(drawer.locator('[data-test="recipe-verify-evidence"]')).toContainText('0.005')
  await expect(drawer.locator('.el-radio-button.is-active')).toHaveCount(0)
  await expect(drawer.locator('[data-test="download-verify-submit"]')).toBeDisabled()
  await drawer.locator('.el-radio-button', { hasText: '待核实' }).click()
  await drawer.locator('[data-test="download-verify-note"]').fill('下一班带仪表复核')
  await drawer.locator('[data-test="download-verify-submit"]').click()
  await expect.poll(() => submitted).toBe('4:下一班带仪表复核')
  await expect(drawer.locator('[data-test="recipe-verify-history"]')).toContainText('待核实')
  await expect(drawer.locator('[data-test="recipe-verify-history"]')).toContainText('下一班带仪表复核')
  await expect(drawer.locator('[data-test="download-verify"]')).toBeVisible()
})