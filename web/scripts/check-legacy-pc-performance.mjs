#!/usr/bin/env node
// P1-13 老旧工业电脑性能验收报告门禁：
// 校验 12 项验收结果齐全、全部通过、档位阈值未被放宽；--formal 还要求正式模式与目标机核验标记。
import { existsSync, readFileSync, readdirSync, statSync } from 'node:fs'
import { join, resolve } from 'node:path'

const args = process.argv.slice(2)
const formal = args.includes('--formal')
const reportArg = args.find(arg => !arg.startsWith('--'))
const configPath = resolve(process.cwd(), 'performance', 'p1-13-profiles.json')
const config = JSON.parse(readFileSync(configPath, 'utf8'))

function latestReport() {
  const dir = resolve(process.cwd(), 'test-results')
  if (!existsSync(dir)) return null
  const candidates = readdirSync(dir)
    .filter(name => /^p1-13-legacy-pc-.+\.json$/.test(name))
    .map(name => join(dir, name))
    .sort((left, right) => statSync(right).mtimeMs - statSync(left).mtimeMs)
  return candidates[0] ?? null
}

const reportPath = reportArg ? resolve(reportArg) : latestReport()
if (!reportPath || !existsSync(reportPath)) {
  process.stderr.write('[p1-13] 找不到验收报告。先运行 npm run perf:p1-13，或传入 report.json 路径。\n')
  process.exit(1)
}

const report = JSON.parse(readFileSync(reportPath, 'utf8'))
const problems = []
const expectedItems = [
  '首屏打开时间', '页面切换时间', '实时点位刷新压力', '1000 个标签同时刷新',
  '大表格滚动性能', '图表渲染性能', '浏览器内存增长', '长时间运行内存泄漏',
  '浏览器断网恢复', '多标签页同时打开', '低分辨率屏幕适配', '触摸屏操作'
]

if (report.schemaVersion !== 1) problems.push('报告 schemaVersion 必须为 1')
if (report.testName !== 'p1-13-legacy-industrial-pc-performance') problems.push('报告 testName 不匹配')
const profileId = report.profile?.id
const profile = config.profiles?.[profileId]
if (!profile) problems.push(`未知设备档位：${profileId}`)
else {
  for (const [key, value] of Object.entries(profile.budgets)) {
    if (report.profile?.budgets?.[key] !== value) {
      problems.push(`档位 ${profileId} 阈值 ${key} 与 performance/p1-13-profiles.json 不一致：${report.profile?.budgets?.[key]} != ${value}`)
    }
  }
}

const checks = Array.isArray(report.checks) ? report.checks : []
if (checks.length !== 12) problems.push(`验收项数量应为 12，实际 ${checks.length}`)
for (let index = 0; index < expectedItems.length; index++) {
  const check = checks.find(item => item?.id === index + 1)
  if (!check) problems.push(`缺少验收项 #${index + 1}`)
  else {
    if (check.item !== expectedItems[index]) problems.push(`验收项 #${index + 1} 标题不匹配：${check.item}`)
    if (check.passed !== true) problems.push(`验收项 #${index + 1} ${check.item} 未通过：${check.actual}（目标 ${check.budget}）`)
  }
}
if (report.allPassed !== true) problems.push('报告 allPassed 不为 true')
if (report.results?.pageErrors?.length) problems.push(`存在页面异常：${report.results.pageErrors.slice(0, 3).join(' | ')}`)
if (report.results?.realtime1000?.tags !== config.workload.realtimeScreenTags) {
  problems.push(`实时刷新规模应为 ${config.workload.realtimeScreenTags} 个标签`)
}
if (report.results?.realtime1000?.maxSubscribeBatchSize > 500) {
  problems.push('实时订阅单批超过 500 个测点上限')
}
if (report.results?.bigTable?.renderedRows >= 60) {
  problems.push(`大表格渲染行数未受控：${report.results.bigTable.renderedRows}`)
}
const soakSamples = report.results?.longSoak?.samples?.length ?? 0
const soakMonotonicLimit = report.profile?.mode === 'formal'
  ? Math.max(2, Math.ceil(soakSamples * 0.6))
  : Math.max(3, Math.ceil(soakSamples * 0.75))
if (report.results?.longSoak?.monotonicSteps != null && report.results.longSoak.monotonicSteps > soakMonotonicLimit) {
  problems.push(`长时间运行内存采样持续单调上升次数异常：${report.results.longSoak.monotonicSteps}/${soakMonotonicLimit}`)
}

if (formal) {
  if (report.profile?.mode !== 'formal') problems.push('正式验收必须使用 SCADA_P1_13_FORMAL=1 运行')
  if (report.profile?.machineVerified !== true) problems.push('正式验收必须设置 SCADA_P1_13_MACHINE_VERIFIED=1 并确认目标机')
  if (report.formalAcceptance !== true) problems.push('报告 formalAcceptance 不为 true')
  if (!(report.environment?.hostCpuCores > 0) || !(report.environment?.hostMemoryGb > 0)) problems.push('缺少目标机 CPU/内存信息')
  const expectedSoak = profile?.formalSoakSeconds ?? 0
  if (expectedSoak > 0 && report.profile?.effectiveWorkload?.soakSeconds !== expectedSoak) {
    problems.push(`正式长稳时长应为 ${expectedSoak}s，实际 ${report.profile?.effectiveWorkload?.soakSeconds}s`)
  }
}

if (problems.length) {
  process.stderr.write(`[p1-13] 验收报告未通过：\n${problems.map(problem => `  - ${problem}`).join('\n')}\n`)
  process.exit(1)
}

const prefix = formal ? '正式验收' : '冒烟/基线报告'
process.stdout.write([
  `[p1-13] ${prefix}通过：${report.profile.label}（${profileId}），模式 ${report.profile.mode}`,
  `  报告：${reportPath}`,
  `  首屏 ${report.results.firstScreen.p95Ms}ms / 切页 P95 ${report.results.pageSwitch.p95Ms}ms / 1000 标签 P95 ${report.results.realtime1000.p95Ms}ms`,
  `  大表帧 P95 ${report.results.bigTable.p95FrameMs}ms / 图表 P95 ${report.results.chart.p95Ms}ms / 断网恢复 P95 ${report.results.offlineRecovery.p95Ms}ms`,
  ''
].join('\n'))
