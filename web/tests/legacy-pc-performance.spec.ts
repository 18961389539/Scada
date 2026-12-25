import { test, expect, type BrowserContext, type Page } from '@playwright/test'
import { readFileSync } from 'node:fs'
import { cpus, release, totalmem } from 'node:os'
import { resolve } from 'node:path'
import {
  createLegacyHarness,
  P13_SCREEN_ID,
  P13_TAG_ID_BASE,
  startDistServer,
  writeReportFiles,
  type P13RealtimeValue
} from './legacy-pc-harness'

// 性能测试关闭 trace 录制，避免 Playwright 的 screencast 与快照开销污染首屏/切页/滚动指标。
test.use({ trace: 'off' })

interface ProfileBudget {
  firstScreenP95Ms: number
  pageSwitchP95Ms: number
  realtime1000P95Ms: number
  tableScrollP95FrameMs: number
  chartRenderP95Ms: number
  heapGrowthPct: number
  soakHeapGrowthPct: number
  offlineRecoveryP95Ms: number
  multiTabPages: number
  lowResViewport: string
  lowResMaxOverflowPx: number
  touchMinTargetPx: number
  touchActionMs: number
}

interface ProfileConfig {
  label: string
  hardware: { cpuCores: string; memoryGb: number; gpu: string }
  viewport: { width: number; height: number }
  budgets: ProfileBudget
  formalSoakSeconds: number
}

interface WorkloadModeConfig {
  pageRounds: number
  chartRounds: number
  realtimeRounds: number
  offlineRounds: number
  soakSeconds: number
  soakIntervalMs: number
  soakSampleIntervalMs: number
}

interface P13Config {
  schemaVersion: number
  workload: P13WorkloadBase & { smoke: WorkloadModeConfig; formal: WorkloadModeConfig }
  profiles: Record<string, ProfileConfig>
}

interface P13WorkloadBase {
  catalogTags: number
  alarms: number
  historyPointsPerTag: number
  realtimeScreenTags: number
  bigTableRows: number
}

interface Summary {
  avgMs: number
  p95Ms: number
  maxMs: number
  samples: number
}

interface CheckResult {
  id: number
  item: string
  passed: boolean
  actual: string
  budget: string
}

const config = JSON.parse(readFileSync(resolve(process.cwd(), 'performance', 'p1-13-profiles.json'), 'utf8')) as P13Config
const profileId = (process.env.SCADA_P1_13_PROFILE ?? 'standard').trim().toLowerCase()
const profile = config.profiles[profileId]
if (!profile) throw new Error(`未知 P1-13 设备档位：${profileId}`)
const formalMode = process.env.SCADA_P1_13_FORMAL === '1'
const machineVerified = process.env.SCADA_P1_13_MACHINE_VERIFIED === '1'
const mode = formalMode ? 'formal' : 'smoke'
const workload = config.workload
const modeConfig: WorkloadModeConfig = { ...workload[mode] }
if (formalMode) modeConfig.soakSeconds = profile.formalSoakSeconds
if (Number(process.env.SCADA_P1_13_SOAK_SECONDS) > 0) modeConfig.soakSeconds = Number(process.env.SCADA_P1_13_SOAK_SECONDS)
if (Number(process.env.SCADA_P1_13_REALTIME_ROUNDS) > 0) modeConfig.realtimeRounds = Math.floor(Number(process.env.SCADA_P1_13_REALTIME_ROUNDS))
const tagCount = workload.realtimeScreenTags
const lastNodeId = `stress-${tagCount - 1}`
const trendsFrom = Date.parse('2026-12-13T10:00:00+08:00')
const trendsTo = Date.parse('2026-12-20T10:00:00+08:00')
const trendsPath = `/trends?tagIds=${P13_TAG_ID_BASE},${P13_TAG_ID_BASE + 1}&from=${trendsFrom}&to=${trendsTo}`

let server: { baseUrl: string; close: () => Promise<void> }

test.beforeAll(async () => {
  server = await startDistServer()
})

test.afterAll(async () => {
  await server?.close()
})

function summarize(values: number[]): Summary {
  if (!values.length) return { avgMs: 0, p95Ms: 0, maxMs: 0, samples: 0 }
  const sorted = [...values].sort((left, right) => left - right)
  const rank = Math.max(1, Math.ceil(sorted.length * 0.95))
  return {
    avgMs: Math.round((sorted.reduce((sum, value) => sum + value, 0) / sorted.length) * 10) / 10,
    p95Ms: Math.round(sorted[Math.min(sorted.length - 1, rank - 1)] * 10) / 10,
    maxMs: Math.round(sorted[sorted.length - 1] * 10) / 10,
    samples: sorted.length
  }
}

function mb(bytes: number | null): number | null {
  return bytes == null ? null : Math.round((bytes / 1048576) * 10) / 10
}

function growthPercent(start: number | null, end: number | null): number | null {
  if (start == null || end == null || start <= 0) return null
  return Math.round(((end - start) / start) * 1000) / 10
}

async function pushRoute(page: Page, path: string): Promise<void> {
  await page.evaluate(path => {
    const root = document.querySelector('#app') as { __vue_app__?: { config: { globalProperties: { $router?: { push: (to: string) => Promise<unknown> } } } } } | null
    const router = root?.__vue_app__?.config.globalProperties.$router
    if (!router) throw new Error('router missing')
    return router.push(path)
  }, path)
}

const alarmRows = (page: Page) => page.locator('[data-test="alarm-table-region"] .el-table__row')

async function alarmsReady(page: Page, expectedTotal = workload.alarms): Promise<void> {
  await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'ready', { timeout: 30_000 })
  await expect(page.locator('[data-test="alarm-result-count"]')).toContainText(String(expectedTotal), { timeout: 30_000 })
  await expect(alarmRows(page)).toHaveCount(100, { timeout: 30_000 })
}

async function tagsReady(page: Page): Promise<void> {
  await expect(page.locator('.page[data-presence="ready"]')).toBeVisible({ timeout: 30_000 })
  await expect(page.locator('[data-test="tag-result-count"]')).toHaveText(`共 ${workload.catalogTags} 条查询结果`, { timeout: 30_000 })
}

async function trendsReady(page: Page): Promise<void> {
  await expect(page.locator('.chart-wrap')).toHaveAttribute('data-presence', 'ready', { timeout: 30_000 })
  await expect(page.locator('[data-test="point-count"]')).toContainText(`${workload.historyPointsPerTag * 2} 点`, { timeout: 30_000 })
  await expect(page.locator('[data-test="trend-pixel-sampled"]')).toBeVisible({ timeout: 30_000 })
}

async function screenReady(page: Page): Promise<void> {
  await expect(page.locator('[data-testid="screen-runtime"]')).toHaveAttribute('data-presence', 'ready', { timeout: 60_000 })
  await expect(page.locator('[data-test="data-trust"]')).toHaveAttribute('data-state', 'live', { timeout: 60_000 })
}

async function timedVisit(page: Page, path: string, ready: () => Promise<void>): Promise<number> {
  const started = Date.now()
  await pushRoute(page, path)
  await ready()
  return Date.now() - started
}

async function switchTagPageSize(page: Page, size: number): Promise<void> {
  const pager = page.locator('[data-test="tag-pagination"]')
  await pager.locator('.el-select').click()
  await page.getByRole('option', { name: new RegExp(`^${size}\\s*条/页$`) }).click()
  await expect(page.locator('[data-test="tags-table"]')).toHaveAttribute('aria-rowcount', String(size))
  await expect(page.locator('[data-test="tags-table"] .tags-virtual-row').first()).toBeVisible()
}

type CdpSession = Awaited<ReturnType<BrowserContext['newCDPSession']>>
const cdpSessions = new WeakMap<Page, CdpSession>()

async function cdpFor(page: Page): Promise<CdpSession | null> {
  try {
    const existing = cdpSessions.get(page)
    if (existing) return existing
    const session = await page.context().newCDPSession(page)
    await session.send('Performance.enable').catch(() => undefined)
    await session.send('HeapProfiler.enable').catch(() => undefined)
    cdpSessions.set(page, session)
    return session
  } catch {
    return null
  }
}

async function heapBytes(page: Page): Promise<number | null> {
  const cdp = await cdpFor(page)
  if (cdp) {
    await cdp.send('HeapProfiler.collectGarbage').catch(() => undefined)
    try {
      const { metrics } = await cdp.send('Performance.getMetrics') as { metrics: { name: string; value: number }[] }
      const used = metrics.find(metric => metric.name === 'JSHeapUsedSize')?.value
      if (used != null) return used
    } catch { /* 退回 performance.memory */ }
  }
  return page.evaluate(() => {
    const memory = (performance as unknown as { memory?: { usedJSHeapSize?: number } }).memory
    return memory?.usedJSHeapSize ?? null
  })
}

async function pageOverflow(page: Page): Promise<number> {
  return page.evaluate(() => Math.max(
    document.documentElement.scrollWidth - window.innerWidth,
    document.body.scrollWidth - window.innerWidth,
    0
  ))
}

function markdownReport(report: Record<string, unknown>, checks: CheckResult[]): string {
  const environment = report.environment as Record<string, unknown>
  const profileInfo = report.profile as Record<string, unknown>
  const results = report.results as Record<string, Record<string, unknown>>
  return [
    '# P1-13 老旧工业电脑性能验收报告',
    '',
    `- 生成时间（UTC）：${String(report.generatedAtUtc)}`,
    `- 设备档位：${String(profileInfo.label)}（${String(profileInfo.id)}，${String(profileInfo.mode)} 模式）`,
    `- 正式验收：${report.formalAcceptance === true ? '是' : '否（需在实际目标机使用正式模式并完成机器核验）'}`,
    `- 主机：${String(environment.hostCpuCores)} 核 / ${String(environment.hostMemoryGb)} GB，${String(environment.hostPlatform)}；浏览器 ${String(environment.browserName)} ${String(environment.browserVersion)}`,
    `- 浏览器上报：hardwareConcurrency=${String(environment.browserHardwareConcurrency)}，deviceMemory=${String(environment.browserDeviceMemoryGb ?? 'n/a')} GB；视口 ${String(environment.viewport)}`,
    '',
    '## 验收项目',
    '',
    '| # | 项目 | 结果 | 实测 | 目标 |',
    '|---:|---|---|---|---|',
    ...checks.map(check => `| ${check.id} | ${check.item} | ${check.passed ? '通过' : '失败'} | ${check.actual} | ${check.budget} |`),
    '',
    '## 关键明细',
    '',
    `- 首屏：P95 ${String((results.firstScreen as Record<string, unknown>)?.p95Ms)} ms`,
    `- 页面切换：P95 ${String((results.pageSwitch as Record<string, unknown>)?.p95Ms)} ms（${String((results.pageSwitch as Record<string, unknown>)?.samples)} 样本）`,
    `- 1000 标签同时刷新：P95 ${String((results.realtime1000 as Record<string, unknown>)?.p95Ms)} ms，订阅 ${String((results.realtime1000 as Record<string, unknown>)?.subscribedTags)} 个，最大单批 ${String((results.realtime1000 as Record<string, unknown>)?.maxSubscribeBatchSize)}`,
    `- 大表格滚动：P95 帧耗时 ${String((results.bigTable as Record<string, unknown>)?.p95FrameMs)} ms，渲染行上限 ${String((results.bigTable as Record<string, unknown>)?.renderedRowsMax)}`,
    `- 图表渲染：P95 ${String((results.chart as Record<string, unknown>)?.p95Ms)} ms`,
    `- 页面切换堆增长：${String((results.memoryGrowth as Record<string, unknown>)?.growthPct)}%`,
    `- 长时间运行堆增长：${String((results.longSoak as Record<string, unknown>)?.growthPct)}%（${String((results.longSoak as Record<string, unknown>)?.seconds)} s，${String((results.longSoak as Record<string, unknown>)?.samples)} 次采样）`,
    `- 断网恢复：P95 ${String((results.offlineRecovery as Record<string, unknown>)?.p95Ms)} ms`,
    `- 多标签页：${String((results.multiTab as Record<string, unknown>)?.readyPages)} / ${String((results.multiTab as Record<string, unknown>)?.pages)} 页就绪`,
    `- 低分辨率：${String((results.lowResolution as Record<string, unknown>)?.viewport)} 最大横向溢出 ${String((results.lowResolution as Record<string, unknown>)?.maxOverflowPx)} px`,
    `- 触控：最小可点尺寸 ${String((results.touch as Record<string, unknown>)?.minTargetPx)} px，点击响应 ${String((results.touch as Record<string, unknown>)?.actionMs)} ms`,
    '',
    '> 说明：本报告默认使用自包含静态产物与内存 API / SignalR 替身测量前端体验；正式现场验收还需记录目标机资产编号、操作系统、Edge/Chromium 版本、电源计划与测试人签字。'
  ].join('\n')
}

test('P1-13 legacy industrial PC performance acceptance', async ({ browser }, testInfo) => {
  test.setTimeout(formalMode ? Math.max(600_000, modeConfig.soakSeconds * 1000 + 600_000) : 420_000)
  const context = await browser.newContext({ viewport: profile.viewport, serviceWorkers: 'block' })
  const harness = await createLegacyHarness(context, workload)
  const page = await context.newPage()
  await harness.attachPage(page)
  const pageErrors: string[] = []
  page.on('pageerror', error => pageErrors.push(String(error?.message ?? error)))

  const firstScreenStart = Date.now()
  await page.goto(`${server.baseUrl}/alarms`)
  await alarmsReady(page)
  const firstScreenMs = Date.now() - firstScreenStart
  await expect.poll(async () => (await harness.diagnostics(page))?.state, { timeout: 15_000 }).toBe('connected')

  // 预热一次页面切换后再采样，避免把首次模块初始化计入页面切换性能。
  await page.goto(`${server.baseUrl}/config/tags`)
  await tagsReady(page)
  await switchTagPageSize(page, workload.bigTableRows)
  const virtualBefore = await page.locator('[data-test="tags-table"] .tags-virtual-row').count()
  expect(virtualBefore).toBeGreaterThan(0)
  expect(virtualBefore).toBeLessThan(60)
  // 滚动预热一遍，排除路由首次挂载和虚拟列表首次测量造成的冷启动抖动。
  await page.evaluate(async () => {
    const scroller = document.querySelector('[data-test="tags-table"]') as HTMLElement | null
    if (!scroller) return
    scroller.scrollTop = scroller.scrollHeight
    scroller.dispatchEvent(new Event('scroll'))
    await new Promise(resolve => requestAnimationFrame(() => resolve(undefined)))
    await new Promise(resolve => requestAnimationFrame(() => resolve(undefined)))
    scroller.scrollTop = 0
    scroller.dispatchEvent(new Event('scroll'))
    await new Promise(resolve => requestAnimationFrame(() => resolve(undefined)))
  })
  const bigTable = await page.evaluate(async () => {
    const scroller = document.querySelector('[data-test="tags-table"]') as HTMLElement | null
    if (!scroller) throw new Error('tags-table not found')
    const frames: number[] = []
    const maxScroll = Math.max(1, scroller.scrollHeight - scroller.clientHeight)
    const started = performance.now()
    let previous = 0
    await new Promise<void>(resolve => {
      const step = (now: number) => {
        if (previous > 0) frames.push(now - previous)
        previous = now
        const elapsed = now - started
        scroller.scrollTop = Math.min(maxScroll, maxScroll * Math.min(1, elapsed / 1200))
        if (elapsed < 1500) requestAnimationFrame(step)
        else resolve()
      }
      requestAnimationFrame(step)
    })
    const sorted = [...frames].sort((left, right) => left - right)
    const p95 = sorted[Math.min(sorted.length - 1, Math.ceil(sorted.length * 0.95) - 1)] ?? 0
    return {
      p95FrameMs: Math.round(p95 * 10) / 10,
      avgFrameMs: Math.round((frames.reduce((sum, value) => sum + value, 0) / Math.max(1, frames.length)) * 10) / 10,
      maxFrameMs: Math.round(Math.max(...frames, 0) * 10) / 10,
      frames: frames.length,
      renderedRows: document.querySelectorAll('[data-test="tags-table"] .tags-virtual-row').length,
      rowCount: Number(scroller.getAttribute('aria-rowcount') ?? 0)
    }
  })
  expect(bigTable.renderedRows).toBeLessThan(60)
  await expect(page.locator('[data-test="tags-table"]')).toHaveAttribute('aria-rowcount', String(workload.bigTableRows))

  // 页面切换采样：预热一次完整往返后记录。
  await pushRoute(page, '/alarms')
  await alarmsReady(page)
  await pushRoute(page, '/config/tags')
  await tagsReady(page)
  await pushRoute(page, '/alarms')
  await alarmsReady(page)
  await pushRoute(page, '/config/tags')
  await tagsReady(page)
  const memoryStart = await heapBytes(page)
  const memorySamples: number[] = []
  const pageSwitchMs: number[] = []
  for (let round = 0; round < modeConfig.pageRounds; round++) {
    pageSwitchMs.push(await timedVisit(page, '/alarms', () => alarmsReady(page)))
    pageSwitchMs.push(await timedVisit(page, '/config/tags', () => tagsReady(page)))
    const sample = await heapBytes(page)
    if (sample != null) memorySamples.push(sample)
  }
  const memoryEnd = await heapBytes(page)
  if (memoryEnd != null) memorySamples.push(memoryEnd)

  const chartRenderMs: number[] = []
  for (let round = 0; round < modeConfig.chartRounds; round++) {
    chartRenderMs.push(await timedVisit(page, trendsPath, () => trendsReady(page)))
    if (round < modeConfig.chartRounds - 1) {
      await pushRoute(page, '/alarms')
      await alarmsReady(page)
    }
  }

  // 1000 个标签同时刷新：运行画面承载 1000 个 value 图元，SignalR 模拟服务一次性推送 1000 条值。
  await pushRoute(page, `/screens/${P13_SCREEN_ID}`)
  await screenReady(page)
  await expect.poll(async () => (await harness.diagnostics(page))?.tagSubscriptionCount ?? -1, { timeout: 60_000 }).toBe(tagCount)
  await expect.poll(async () => (await harness.diagnostics(page))?.serverSubscribedCount ?? -1, { timeout: 60_000 }).toBe(tagCount)
  await expect.poll(async () => page.evaluate(() => document.querySelectorAll('[data-node-id]').length), { timeout: 30_000 }).toBe(tagCount)
  await expect.poll(async () => page.evaluate(id => document.querySelector(`[data-node-id="${id}"]`)?.textContent ?? '', lastNodeId), { timeout: 30_000 }).not.toContain('--')

  const realtimeLatencies: number[] = []
  let stressTimestamp = Date.now() + 1
  for (let round = 0; round < modeConfig.realtimeRounds; round++) {
    const expected = String(10000 + round * 1000 + (tagCount - 1))
    await page.evaluate(({ id, value }) => {
      const target = document.querySelector(`[data-node-id="${id}"]`)
      const started = performance.now()
      ;(window as unknown as { __p13BatchWait?: Promise<number> }).__p13BatchWait = new Promise<number>(resolve => {
        const check = () => {
          if ((target?.textContent ?? '').includes(value)) resolve(performance.now() - started)
          else requestAnimationFrame(check)
        }
        requestAnimationFrame(check)
      })
    }, { id: lastNodeId, value: expected })
    stressTimestamp = Math.max(Date.now(), stressTimestamp + 1)
    const ts = stressTimestamp
    const values: P13RealtimeValue[] = Array.from({ length: tagCount }, (_, index) => ({
      tagId: P13_TAG_ID_BASE + index,
      value: 10000 + round * 1000 + index,
      quality: 'Good',
      ts
    }))
    expect(harness.pushValues(page, values), '实时推送没有可用的模拟 WebSocket').toBeGreaterThan(0)
    const elapsed = await page.evaluate(() => (window as unknown as { __p13BatchWait: Promise<number> }).__p13BatchWait)
    realtimeLatencies.push(elapsed)
    await expect.poll(async () => page.evaluate(id => document.querySelector(`[data-node-id="${id}"]`)?.textContent ?? '', 'stress-0'), { timeout: 10_000 })
      .toContain(String(10000 + round * 1000))
    if (round < modeConfig.realtimeRounds - 1) await page.waitForTimeout(formalMode ? 100 : 30)
  }
  const subscribeCalls = harness.state.wsCalls.filter(call => call.target === 'Subscribe')
  const maxSubscribeBatchSize = subscribeCalls.reduce((max, call) => Math.max(max, call.size), 0)
  const finalDiagnostics = await harness.diagnostics(page)
  expect(subscribeCalls.length).toBeGreaterThan(0)
  expect(maxSubscribeBatchSize).toBeLessThanOrEqual(500)

  // 浏览器断网恢复：保留已加载列表，恢复联网后自动回到 ready。
  await pushRoute(page, '/alarms')
  await alarmsReady(page)
  const offlineRecoveryMs: number[] = []
  for (let round = 0; round < modeConfig.offlineRounds; round++) {
    await harness.setOffline(true, [page])
    await expect(page.locator('[data-test="alarm-table-region"]')).toHaveAttribute('data-presence', 'disconnected')
    await expect(alarmRows(page)).toHaveCount(100)
    const started = Date.now()
    await harness.setOffline(false, [page])
    await alarmsReady(page)
    offlineRecoveryMs.push(Date.now() - started)
  }
  await expect.poll(async () => (await harness.diagnostics(page))?.state, { timeout: 15_000 }).toBe('connected')

  // 多标签页同时打开：同一浏览器上下文 3 个标签页都能完成加载并保持会话。
  const page2 = await context.newPage()
  const page3 = await context.newPage()
  await harness.attachPage(page2)
  await harness.attachPage(page3)
  await Promise.all([page2.goto(`${server.baseUrl}/alarms`), page3.goto(`${server.baseUrl}/alarms`)])
  await Promise.all([alarmsReady(page2), alarmsReady(page3)])
  const multiTab = {
    pages: 3,
    readyPages: 3,
    rows: [await alarmRows(page).count(), await alarmRows(page2).count(), await alarmRows(page3).count()]
  }
  await page2.close()
  await page3.close()

  // 长时间运行内存泄漏：保持 1000 标签运行画面持续刷新，定期强制 GC 后采样 JS 堆。
  await pushRoute(page, `/screens/${P13_SCREEN_ID}`)
  await screenReady(page)
  await expect.poll(async () => (await harness.diagnostics(page))?.tagSubscriptionCount ?? -1, { timeout: 60_000 }).toBe(tagCount)
  const soakStart = Date.now()
  const soakEndAt = soakStart + modeConfig.soakSeconds * 1000
  const soakHeapStart = await heapBytes(page)
  const soakSamples: number[] = soakHeapStart == null ? [] : [soakHeapStart]
  let nextSampleAt = soakStart + modeConfig.soakSampleIntervalMs
  let soakRound = 0
  while (Date.now() < soakEndAt) {
    const expected = String(30000 + soakRound * 1000 + (tagCount - 1))
    await page.evaluate(({ id, value }) => {
      const target = document.querySelector(`[data-node-id="${id}"]`)
      ;(window as unknown as { __p13SoakWait?: Promise<void> }).__p13SoakWait = new Promise<void>(resolve => {
        const check = () => {
          if ((target?.textContent ?? '').includes(value)) resolve()
          else requestAnimationFrame(check)
        }
        requestAnimationFrame(check)
      })
    }, { id: lastNodeId, value: expected })
    stressTimestamp = Math.max(Date.now(), stressTimestamp + 1)
    const ts = stressTimestamp
    const values: P13RealtimeValue[] = Array.from({ length: tagCount }, (_, index) => ({
      tagId: P13_TAG_ID_BASE + index,
      value: 30000 + soakRound * 1000 + index,
      quality: 'Good',
      ts
    }))
    expect(harness.pushValues(page, values), '长稳实时推送没有可用的模拟 WebSocket').toBeGreaterThan(0)
    await page.evaluate(() => (window as unknown as { __p13SoakWait: Promise<void> }).__p13SoakWait)
    soakRound++
    if (Date.now() >= nextSampleAt) {
      const sample = await heapBytes(page)
      if (sample != null) soakSamples.push(sample)
      nextSampleAt = Date.now() + modeConfig.soakSampleIntervalMs
    }
    const remaining = soakEndAt - Date.now()
    if (remaining > 0) await page.waitForTimeout(Math.min(modeConfig.soakIntervalMs, remaining))
  }
  const soakHeapEnd = await heapBytes(page)
  if (soakHeapEnd != null) soakSamples.push(soakHeapEnd)
  const soakSecondsActual = Math.round(((Date.now() - soakStart) / 1000) * 10) / 10
  const soakMonotonicSteps = soakSamples.slice(1).filter((value, index) => value > soakSamples[index]).length

  // 低分辨率与触控：1024×768 触摸屏上下文检查关键页面不溢出、关键触控目标可点。
  const touchContext = await browser.newContext({ viewport: { width: 1024, height: 768 }, hasTouch: true, serviceWorkers: 'block' })
  const touchHarness = await createLegacyHarness(touchContext, workload)
  const touchPage = await touchContext.newPage()
  await touchHarness.attachPage(touchPage)
  const lowResRoutes: { path: string; ready: () => Promise<void> }[] = [
    { path: '/alarms', ready: () => alarmsReady(touchPage) },
    { path: '/realtime', ready: async () => {
      await expect(touchPage.locator('[data-test="realtime-table"], [data-test="realtime-mobile-list"]').first()).toBeVisible({ timeout: 30_000 })
    } },
    { path: '/config/tags', ready: () => tagsReady(touchPage) },
    { path: trendsPath, ready: () => trendsReady(touchPage) },
    { path: `/screens/${P13_SCREEN_ID}`, ready: () => screenReady(touchPage) }
  ]
  const lowResRows: { path: string; overflowPx: number }[] = []
  for (const route of lowResRoutes) {
    await touchPage.goto(`${server.baseUrl}${route.path}`)
    await route.ready()
    lowResRows.push({ path: route.path, overflowPx: await pageOverflow(touchPage) })
  }
  await touchPage.goto(`${server.baseUrl}/alarms`)
  await alarmsReady(touchPage)
  const checkbox = touchPage.locator('.alarm-desktop-table tbody tr').first().locator('.el-checkbox')
  const checkboxBox = await checkbox.boundingBox()
  const trend = touchPage.locator('[data-test="alarm-trend"]').first()
  const trendBox = await trend.boundingBox()
  const tapStarted = Date.now()
  if (checkboxBox) await checkbox.tap({ position: { x: Math.min(4, checkboxBox.width / 2), y: checkboxBox.height / 2 } })
  await expect(touchPage.locator('[data-test="batch-ack"]')).toContainText('(1)')
  const touchActionMs = Date.now() - tapStarted
  const touchMinTargetPx = Math.min(checkboxBox?.width ?? 0, checkboxBox?.height ?? 0, trendBox?.height ?? 0)
  await touchContext.close()

  const firstScreen = summarize([firstScreenMs])
  const pageSwitch = summarize(pageSwitchMs)
  const realtime1000 = summarize(realtimeLatencies)
  const chart = summarize(chartRenderMs)
  const offlineRecovery = summarize(offlineRecoveryMs)
  const tableP95 = bigTable.p95FrameMs
  const heapGrowthPct = growthPercent(memoryStart, memoryEnd)
  const soakGrowthPct = growthPercent(soakHeapStart, soakHeapEnd)
  const maxOverflowPx = Math.max(0, ...lowResRows.map(row => row.overflowPx))
  const budgets = profile.budgets
  const soakMonotonicLimit = formalMode
    ? Math.max(2, Math.ceil(soakSamples.length * 0.6))
    : Math.max(3, Math.ceil(soakSamples.length * 0.75))

  const checks: CheckResult[] = [
    { id: 1, item: '首屏打开时间', passed: firstScreen.p95Ms <= budgets.firstScreenP95Ms, actual: `P95 ${firstScreen.p95Ms} ms`, budget: `≤ ${budgets.firstScreenP95Ms} ms` },
    { id: 2, item: '页面切换时间', passed: pageSwitch.p95Ms <= budgets.pageSwitchP95Ms, actual: `P95 ${pageSwitch.p95Ms} ms（${pageSwitch.samples} 样本）`, budget: `≤ ${budgets.pageSwitchP95Ms} ms` },
    { id: 3, item: '实时点位刷新压力', passed: finalDiagnostics?.serverSubscribedCount === tagCount && realtime1000.p95Ms <= budgets.realtime1000P95Ms, actual: `${realtime1000.p95Ms} ms，订阅 ${finalDiagnostics?.serverSubscribedCount ?? 0}，单批 ≤ ${maxSubscribeBatchSize}`, budget: `≤ ${budgets.realtime1000P95Ms} ms / ≤500 一批` },
    { id: 4, item: '1000 个标签同时刷新', passed: tagCount === 1000 && finalDiagnostics?.serverSubscribedCount === tagCount && realtimeLatencies.length === modeConfig.realtimeRounds, actual: `${tagCount} 标签 × ${realtimeLatencies.length} 轮`, budget: `1000 标签，无丢失` },
    { id: 5, item: '大表格滚动性能', passed: tableP95 <= budgets.tableScrollP95FrameMs && bigTable.renderedRows < 60 && bigTable.rowCount === workload.bigTableRows, actual: `P95 帧 ${tableP95} ms，渲染 ${bigTable.renderedRows}/${bigTable.rowCount} 行`, budget: `≤ ${budgets.tableScrollP95FrameMs} ms/帧，<60 行` },
    { id: 6, item: '图表渲染性能', passed: chart.p95Ms <= budgets.chartRenderP95Ms, actual: `P95 ${chart.p95Ms} ms（${workload.historyPointsPerTag * 2} 点）`, budget: `≤ ${budgets.chartRenderP95Ms} ms` },
    { id: 7, item: '浏览器内存增长', passed: heapGrowthPct != null && heapGrowthPct <= budgets.heapGrowthPct, actual: `${heapGrowthPct ?? 'n/a'}%（${mb(memoryStart)} → ${mb(memoryEnd)} MB）`, budget: `≤ ${budgets.heapGrowthPct}%` },
    { id: 8, item: '长时间运行内存泄漏', passed: soakGrowthPct != null && soakGrowthPct <= budgets.soakHeapGrowthPct && soakMonotonicSteps <= soakMonotonicLimit, actual: `${soakGrowthPct ?? 'n/a'}%（${soakSecondsActual} s，${soakSamples.length} 次采样，单调升 ${soakMonotonicSteps}/${soakMonotonicLimit} 次）`, budget: `≤ ${budgets.soakHeapGrowthPct}%，${formalMode ? '正式' : '冒烟'}` },
    { id: 9, item: '浏览器断网恢复', passed: offlineRecovery.p95Ms <= budgets.offlineRecoveryP95Ms && offlineRecovery.samples === modeConfig.offlineRounds, actual: `P95 ${offlineRecovery.p95Ms} ms（${offlineRecovery.samples} 次）`, budget: `≤ ${budgets.offlineRecoveryP95Ms} ms` },
    { id: 10, item: '多标签页同时打开', passed: multiTab.pages === budgets.multiTabPages && multiTab.readyPages === budgets.multiTabPages && multiTab.rows.every(count => count === 100), actual: `${multiTab.readyPages}/${multiTab.pages} 页就绪，行数 ${multiTab.rows.join('/')}`, budget: `${budgets.multiTabPages} 页同时可用` },
    { id: 11, item: '低分辨率屏幕适配', passed: maxOverflowPx <= budgets.lowResMaxOverflowPx, actual: `${budgets.lowResViewport} 最大溢出 ${maxOverflowPx}px（${lowResRows.length} 页）`, budget: `≤ ${budgets.lowResMaxOverflowPx}px` },
    { id: 12, item: '触摸屏操作', passed: touchMinTargetPx >= budgets.touchMinTargetPx && touchActionMs <= budgets.touchActionMs, actual: `最小目标 ${touchMinTargetPx}px，点击 ${touchActionMs}ms`, budget: `≥ ${budgets.touchMinTargetPx}px，≤ ${budgets.touchActionMs}ms` }
  ]
  const allPassed = checks.every(check => check.passed)
  const hostHardware = {
    hostCpuCores: cpus().length,
    hostMemoryGb: Math.round((totalmem() / 1073741824) * 10) / 10,
    hostPlatform: `${process.platform} ${release()}`
  }
  const browserHardware = await page.evaluate(() => ({
    hardwareConcurrency: navigator.hardwareConcurrency ?? null,
    deviceMemory: (navigator as unknown as { deviceMemory?: number }).deviceMemory ?? null
  }))
  const report = {
    schemaVersion: 1,
    testName: 'p1-13-legacy-industrial-pc-performance',
    generatedAtUtc: new Date().toISOString(),
    profile: {
      id: profileId,
      label: profile.label,
      hardware: profile.hardware,
      viewport: `${profile.viewport.width}x${profile.viewport.height}`,
      mode,
      formal: formalMode,
      machineVerified,
      budgets,
      smokeWorkload: workload.smoke,
      formalWorkload: workload.formal,
      effectiveWorkload: modeConfig
    },
    environment: {
      ...hostHardware,
      browserName: browser.browserType().name(),
      browserVersion: browser.version(),
      browserHardwareConcurrency: browserHardware.hardwareConcurrency,
      browserDeviceMemoryGb: browserHardware.deviceMemory,
      userAgent: await page.evaluate(() => navigator.userAgent),
      viewport: `${profile.viewport.width}x${profile.viewport.height}`
    },
    workload: {
      catalogTags: workload.catalogTags,
      alarms: workload.alarms,
      historyPointsPerTag: workload.historyPointsPerTag,
      historyTotalPoints: workload.historyPointsPerTag * 2,
      realtimeScreenTags: tagCount,
      bigTableRows: workload.bigTableRows
    },
    results: {
      firstScreen: { ...firstScreen, budgetMs: budgets.firstScreenP95Ms },
      pageSwitch: { ...pageSwitch, budgetMs: budgets.pageSwitchP95Ms },
      realtime1000: {
        ...realtime1000,
        tags: tagCount,
        rounds: modeConfig.realtimeRounds,
        subscribedTags: finalDiagnostics?.serverSubscribedCount ?? 0,
        subscribeBatchCount: subscribeCalls.length,
        maxSubscribeBatchSize,
        budgetMs: budgets.realtime1000P95Ms
      },
      bigTable: { ...bigTable, budgetFrameMs: budgets.tableScrollP95FrameMs },
      chart: { ...chart, points: workload.historyPointsPerTag * 2, budgetMs: budgets.chartRenderP95Ms },
      memoryGrowth: {
        startMb: mb(memoryStart),
        endMb: mb(memoryEnd),
        growthPct: heapGrowthPct,
        samples: memorySamples.map(value => mb(value)),
        budgetPct: budgets.heapGrowthPct
      },
      longSoak: {
        seconds: soakSecondsActual,
        formal: formalMode,
        rounds: soakRound,
        startMb: mb(soakHeapStart),
        endMb: mb(soakHeapEnd),
        growthPct: soakGrowthPct,
        monotonicSteps: soakMonotonicSteps,
        samples: soakSamples.map(value => mb(value)),
        budgetPct: budgets.soakHeapGrowthPct
      },
      offlineRecovery: { ...offlineRecovery, budgetMs: budgets.offlineRecoveryP95Ms },
      multiTab: { ...multiTab, budgetPages: budgets.multiTabPages },
      lowResolution: {
        viewport: budgets.lowResViewport,
        routes: lowResRows,
        maxOverflowPx,
        budgetPx: budgets.lowResMaxOverflowPx
      },
      touch: {
        minTargetPx: touchMinTargetPx,
        actionMs: touchActionMs,
        batchCounterUpdated: true,
        budgetTargetPx: budgets.touchMinTargetPx,
        budgetMs: budgets.touchActionMs
      },
      pageErrors: [...harness.state.pageErrors.values()].flat().concat(pageErrors)
    },
    checks,
    allPassed,
    formalAcceptance: formalMode && machineVerified && allPassed,
    notes: [
      '自包含静态产物 + 内存 API/SignalR 替身，测量前端加载、切页、渲染与内存体验，不包含真实后端查询耗时。',
      '正式验收必须使用 SCADA_P1_13_FORMAL=1 与 SCADA_P1_13_MACHINE_VERIFIED=1 在对应目标机执行，并归档目标机资产信息与报告。',
      '内存口径为浏览器 JS 堆（CDP JSHeapUsedSize，采样前强制 GC），不是浏览器进程总 RSS。'
    ]
  }
  const reportDirectory = process.env.SCADA_P1_13_REPORT_DIR
    ? resolve(process.env.SCADA_P1_13_REPORT_DIR)
    : resolve(process.cwd(), 'test-results')
  const files = writeReportFiles(reportDirectory, `p1-13-legacy-pc-${profileId}-${mode}`, report, markdownReport(report, checks))
  await testInfo.attach('p1-13-legacy-pc-report.json', { body: JSON.stringify(report, null, 2), contentType: 'application/json' })
  await testInfo.attach('p1-13-legacy-pc-report.md', { body: markdownReport(report, checks), contentType: 'text/markdown' })

  expect(pageErrors, `主页面出现未处理异常：${pageErrors.slice(0, 3).join(' | ')}`).toHaveLength(0)
  expect(harness.state.pageErrors.get(1) ?? [], '主页面采集到未处理异常').toHaveLength(0)
  const failed = checks.filter(check => !check.passed)
  expect(failed, `P1-13 未通过：${failed.map(check => `${check.item}(${check.actual} vs ${check.budget})`).join('；')}；报告：${files.json}`).toEqual([])
})
