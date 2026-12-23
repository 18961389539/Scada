import { test, expect, applySession, loginApi } from './fixtures'

function ioCsv(count: number): string {
  const lines = ['点位编号,名称,方向,地址,设备,工站']
  for (let i = 1; i <= count; i++) {
    const code = `DI${String(i).padStart(4, '0')}`
    lines.push(`${code},测试点位${i},DI,I${i % 128}.${i % 8},1号机,工站${(i % 5) + 1}`)
  }
  return lines.join('\n')
}

test('设备自动调试助手：导入 1000 个 IO 点位、生成检查清单、标记未验证、问题整改复验、报告与验收关联', async ({ page, request }) => {
  test.setTimeout(180000)
  await applySession(page, await loginApi(request))
  await page.goto('/acceptance/commissioning')
  await expect(page.locator('.commissioning .page-title')).toHaveText('设备自动调试助手')

  // create session
  await page.locator('[data-test="commissioning-new-session"]').click()
  await page.locator('[data-test="commissioning-create-name"]').fill(`E2E 调试会话 ${Date.now()}`)
  await page.locator('[data-test="commissioning-create-submit"]').click()
  await expect(page.locator('[data-test="commissioning-session-status"]')).toHaveText('草稿')
  await expect(page.locator('[data-test="commissioning-stat-tasks"] .stat-value')).toHaveText('0')

  // import 1000 IO points: template, file, preview, submit
  await page.getByRole('tab', { name: '导入' }).click()
  await expect(page.locator('.template-box')).toContainText('IO 清单')
  await page.locator('input[type="file"]').setInputFiles({
    name: 'io-1000.csv', mimeType: 'text/csv', buffer: Buffer.from(ioCsv(1000), 'utf8')
  })
  await expect(page.locator('[data-test="commissioning-import-filename"]')).toHaveText('io-1000.csv')
  await page.locator('[data-test="commissioning-import-preview"]').click()
  await expect(page.locator('[data-test="commissioning-import-preview-result"]')).toContainText('共 1000 行：接受 1000 行，拒绝 0 行')
  await page.locator('[data-test="commissioning-import-submit"]').click()
  await expect(page.locator('[data-test="commissioning-import-result"]')).toContainText('生成检查任务 1000 个')
  await expect(page.locator('[data-test="commissioning-import-history"] .el-table__row').first()).toBeVisible()

  // overview reflects 1000 tasks and 1000 unverified points
  await page.getByRole('tab', { name: '概览' }).click()
  await expect(page.locator('[data-test="commissioning-stat-tasks"] .stat-value')).toHaveText('1000')
  await expect(page.locator('[data-test="commissioning-stat-points"] .stat-value')).toHaveText('1000')
  await expect(page.locator('[data-test="commissioning-stat-points"]')).toContainText('已验证 0 · 未验证 0 · 人工确认 0 · 未映射 1000')
  await expect(page.locator('[data-test="commissioning-stat-issues"]')).toContainText('1000')
  const ioRow = page.locator('[data-test="commissioning-category-table"] .el-table__row').first()
  await expect(ioRow).toContainText('IO 检查')
  await expect(ioRow).toContainText('1000')

  // check tasks
  await page.getByRole('tab', { name: /检查任务/ }).click()
  await expect(page.locator('[data-test="commissioning-task-table"] .el-table__row').first()).toBeVisible()
  await expect(page.locator('[data-test="commissioning-task-table"]')).toContainText('IO 检查')

  // points: only 50 rows per page, unverified / unmapped quick filters, keyword search
  await page.getByRole('tab', { name: /点位清单/ }).click()
  await expect(page.locator('[data-test="commissioning-point-table"] .el-table__row')).toHaveCount(50)
  await expect(page.locator('[data-test="commissioning-point-only-unverified"]')).toContainText('(0)')
  await expect(page.locator('[data-test="commissioning-point-only-unmapped"]')).toContainText('(1000)')
  await expect(page.locator('[data-test="commissioning-point-table"]')).toContainText('DI0001')
  await page.locator('[data-test="commissioning-point-search"]').fill('DI1000')
  await expect(page.locator('[data-test="commissioning-point-table"] .el-table__row')).toHaveCount(1)
  await expect(page.locator('[data-test="commissioning-point-table"]')).toContainText('DI1000')
  await page.locator('[data-test="commissioning-point-search"]').fill('')

  // issues list
  await page.getByRole('tab', { name: /问题清单/ }).click()
  await expect(page.locator('[data-test="commissioning-issue-table"] .el-table__row').first()).toBeVisible()
  await expect(page.locator('[data-test="commissioning-issue-table"]')).toContainText('CI-0001')

  // read-only monitoring: start, evaluate, stop
  await page.locator('[data-test="commissioning-start"]').click()
  await expect(page.locator('[data-test="commissioning-session-status"]')).toHaveText('监测中')
  await page.locator('[data-test="commissioning-evaluate"]').click()
  await page.locator('[data-test="commissioning-stop"]').click()
  await expect(page.locator('[data-test="commissioning-session-status"]')).toHaveText('已停止')

  // rectify -> recheck (reset observation => pending, attempt recorded as recheck count 1)
  const firstIssueRow = page.locator('[data-test="commissioning-issue-table"] .el-table__row').first()
  await page.locator('[data-test="commissioning-issue-rectify"]').first().click()
  await page.locator('[data-test="commissioning-issue-note"]').fill('已补齐测点绑定')
  await page.locator('[data-test="commissioning-issue-submit"]').click()
  await expect(page.locator('[data-test="commissioning-issue-verify"]').first()).toBeVisible()
  await expect(firstIssueRow).toContainText('已整改')
  await page.locator('[data-test="commissioning-issue-verify"]').first().click()
  await page.locator('[data-test="commissioning-issue-note"]').fill('复验：重置观察窗口')
  await page.locator('[data-test="commissioning-issue-submit"]').click()
  await expect(firstIssueRow).toContainText('复验 1 次')
  await expect(page.locator('[data-test="commissioning-error"]')).toHaveCount(0)

  // report: generate, view detail, close
  await page.locator('[data-test="commissioning-generate-report"]').click()
  await expect(page.locator('[data-test="commissioning-report-table"] .el-table__row').first()).toBeVisible({ timeout: 30000 })
  await page.locator('[data-test="commissioning-report-view"]').first().click()
  const reportDialog = page.locator('.el-dialog').filter({ hasText: '调试报告详情' })
  await expect(reportDialog).toBeVisible()
  await expect(reportDialog).toContainText('IO 检查')
  await expect(reportDialog).toContainText('有效变化次数')
  await page.keyboard.press('Escape')
  await expect(reportDialog).toBeHidden()

  // FAT/SAT acceptance link: run FAT acceptance now and link it to the session
  await page.getByRole('tab', { name: /FAT\/SAT/ }).click()
  await expect(page.locator('[data-test="commissioning-acceptance"]')).toContainText('活动问题')
  await page.locator('[data-test="commissioning-acceptance-link"]').click()
  await expect(page.locator('[data-test="commissioning-acceptance-link-info"]')).toBeVisible({ timeout: 60000 })
  await expect(page.locator('[data-test="commissioning-acceptance-link-info"]')).toContainText('FAT')
  await expect(page.locator('[data-test="commissioning-error"]')).toHaveCount(0)
})