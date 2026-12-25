#!/usr/bin/env node
// 正式长稳验收门槛门禁（P0-21）：校验 run-report、全套场景报告、metrics.jsonl、
// 资源持续增长门禁、历史恢复/备份/主备心跳证据，并生成 p0-21-summary.json/.md。
// 用法：node tools/ci/check-endurance-thresholds.mjs --report-dir TestResults/endurance-small --scale small --commit <sha>
import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'

const args = process.argv.slice(2)
const arg = (name, fallback) => {
  const i = args.indexOf(`--${name}`)
  return i >= 0 && args[i + 1] ? args[i + 1] : fallback
}
const root = resolve(import.meta.dirname, '../..')
const reportDir = resolve(arg('report-dir', 'TestResults/endurance'))
const scale = arg('scale', 'small')
const expectedCommit = arg('commit', '')
const freezePath = resolve(root, arg('freeze', 'docs/quality/endurance/baseline-freeze.json'))
const freeze = JSON.parse(readFileSync(freezePath, 'utf8'))

const errors = []
const addError = message => errors.push(message)
const round = (value, digits = 2) => Math.round(value * 10 ** digits) / 10 ** digits
const numberOrNull = value => {
  if (value === null || value === undefined || value === '') return null
  const number = typeof value === 'number' ? value : Number(value)
  return Number.isFinite(number) ? number : null
}
const firstNumber = value => {
  const match = String(value ?? '').match(/-?\d+(?:\.\d+)?/)
  return match ? Number(match[0]) : null
}

function writeSummary(summary) {
  if (!existsSync(reportDir)) return
  writeFileSync(resolve(reportDir, 'p0-21-summary.json'), `${JSON.stringify(summary, null, 2)}\n`, 'utf8')
  const lines = [
    '# P0-21 稳定性验收汇总',
    '',
    `- 档位：${summary.scale}`,
    `- 提交：${summary.commit}`,
    `- 实际连续时长：${summary.durationSeconds} s（标准 ${summary.standardDurationSeconds} s）`,
    `- 结论：**${summary.passed ? '通过' : '未通过'}**`,
    `- 场景：${summary.scenarioCount}/${summary.expectedScenarioCount}，指标样本：${summary.metricsSamples}`,
    '',
    '| 验收项 | 要求 | 实际 | 结果 | 证据 |',
    '|---|---|---|---|---|',
    ...summary.acceptance.map(item =>
      `| ${item.name} | ${item.requirement} | ${String(item.actual).replaceAll('|', '\\|')} | ${item.passed ? '通过' : '失败'} | ${item.evidence} |`),
    '',
    ...(summary.errors.length
      ? ['## 未通过原因', '', ...summary.errors.map(error => `- ${error}`), '']
      : ['## 说明', '', '本汇总由正式场景报告、metrics.jsonl 与固定基线门禁自动生成；替换或缩短时长的运行不得作为正式验收结果。', ''])
  ]
  writeFileSync(resolve(reportDir, 'p0-21-summary.md'), `${lines.join('\n')}\n`, 'utf8')
}

const runReportPath = resolve(reportDir, 'run-report.json')
if (!existsSync(runReportPath)) {
  console.error(`[endurance-thresholds] 缺少 ${runReportPath}`)
  process.exit(1)
}
const run = JSON.parse(readFileSync(runReportPath, 'utf8'))
if (run.scale === 'regression') {
  console.log('[endurance-thresholds] 回归冒烟档：仅验证报告链路，不执行正式验收门槛判定。')
  process.exit(0)
}
if (!freeze.scales[scale]) {
  console.error(`[endurance-thresholds] 未知档位 ${scale}`)
  process.exit(1)
}

if (!run.officialAcceptance) addError('本次运行不是正式验收档位（officialAcceptance=false）')
if (run.scale !== scale) addError(`报告档位 ${run.scale} 与期望 ${scale} 不一致`)
if (expectedCommit && !String(run.commit ?? '').startsWith(expectedCommit)) {
  addError(`报告提交 ${run.commit} 与期望 ${expectedCommit} 不一致`)
}
if (run.status !== 'completed') addError(`运行状态为 ${run.status}，正式验收必须为 completed`)
if (Number(run.actualDurationSeconds) < Number(run.standardDurationSeconds)) {
  addError(`连续运行时长 ${run.actualDurationSeconds}s 不足标准 ${run.standardDurationSeconds}s`)
}
if (!run.machineConfig?.hostName || !run.machineConfigSummary) {
  addError('run-report 缺少固定测试机环境信息（machineConfig/machineConfigSummary）')
}

const scenarioFiles = readdirSync(reportDir).filter(name =>
  /^[A-Za-z]+-.*\.json$/.test(name) && !name.startsWith('run-report') && name !== 'p0-21-summary.json')
if (scenarioFiles.length !== freeze.scenarios.length) {
  addError(`场景报告数量 ${scenarioFiles.length} 与必需场景 ${freeze.scenarios.length} 不一致`)
}

const scenarioReports = []
const reportByName = new Map()
let maxCollectionP95 = 0
let maxMemoryGrowth = 0
let maxDurationSeconds = 0
for (const file of scenarioFiles) {
  let scenario
  try {
    scenario = JSON.parse(readFileSync(resolve(reportDir, file), 'utf8'))
  } catch (error) {
    addError(`${file}: JSON 无法解析（${error.message}）`)
    continue
  }
  scenarioReports.push({ file, scenario })
  if (scenario.TestName) reportByName.set(scenario.TestName, scenario)
  if (scenario.Conclusion !== 'Passed' || !scenario.Complete) {
    addError(`${file}: 场景未完整通过（Conclusion=${scenario.Conclusion}，Complete=${scenario.Complete}）`)
  }
  if (!scenario.OfficialAcceptance) addError(`${file}: OfficialAcceptance=false`)
  if (expectedCommit && !String(scenario.Commit ?? '').startsWith(expectedCommit)) {
    addError(`${file}: 提交号 ${scenario.Commit} 与期望 ${expectedCommit} 不一致`)
  }
  for (const gate of scenario.Gates ?? []) {
    if (!gate.Passed) addError(`${file}: 验收门 ${gate.Name} 未通过（${gate.Actual}）`)
  }
  for (const latency of scenario.Latencies ?? []) {
    if (latency.Metric === '采集延迟' && latency.FullPeriod?.HasSamples) {
      maxCollectionP95 = Math.max(maxCollectionP95, Number(latency.FullPeriod.P95Ms) || 0)
    }
  }
  if (typeof scenario.SteadyStateMemoryGrowthRatio === 'number') {
    maxMemoryGrowth = Math.max(maxMemoryGrowth, scenario.SteadyStateMemoryGrowthRatio)
  }
  maxDurationSeconds = Math.max(maxDurationSeconds, Number(scenario.DurationSeconds) || 0)
}
for (const name of freeze.scenarios) {
  if (!reportByName.has(name)) addError(`缺少必需场景结果：${name}`)
}
for (const name of reportByName.keys()) {
  if (!freeze.scenarios.includes(name)) addError(`存在未登记的测试场景：${name}`)
}

if (maxMemoryGrowth > freeze.thresholds.memoryGrowthLimit) {
  addError(`场景稳态内存增长 ${(maxMemoryGrowth * 100).toFixed(1)}% 超过上限 ${(freeze.thresholds.memoryGrowthLimit * 100).toFixed(0)}%`)
}

// 只对真正跑满档位时长的场景判定资源趋势，避免把数秒故障注入场景的启动抖动误判为长稳失败。
const fullDurationScenarios = scenarioReports.filter(({ scenario }) =>
  Number(scenario.DurationSeconds) >= Number(run.standardDurationSeconds) - 2)
if (fullDurationScenarios.length === 0) addError('没有任何场景实际跑满标准连续时长')

const allGates = name => scenarioReports.flatMap(({ file, scenario }) =>
  (scenario.Gates ?? []).filter(gate => gate.Name === name).map(gate => ({ file, scenario, gate })))
const requireGate = (name, minimum = 1, actualMustBeZero = false) => {
  const found = allGates(name)
  if (found.length < minimum) addError(`缺少必需验收门「${name}」（至少 ${minimum} 个）`)
  for (const item of found) {
    if (!item.gate.Passed) addError(`${item.file}: 验收门「${name}」失败`)
    if (actualMustBeZero) {
      const value = firstNumber(item.gate.Actual)
      if (value !== 0) addError(`${item.file}: 验收门「${name}」实际值 ${item.gate.Actual} 非 0`)
    }
  }
  return found
}

requireGate('进程崩溃', 1, true)
requireGate('未处理异常', 1, true)
requireGate('非预期数据丢失', 1, true)
requireGate('非预期重复控制', 1, true)
requireGate('内存持续单调增长', 1)
requireGate('线程数持续单调增长', 1)
requireGate('文件句柄持续单调增长', 1)
requireGate('关键报警丢失', 2, true)
requireGate('数据库恢复', 1)
requireGate('数据库锁定', 1)
requireGate('磁盘写满', 1)
requireGate('历史恢复', 1)
requireGate('数据库备份', 1)
requireGate('主备双主', 1, true)
requireGate('主备心跳', 1)

const mainScenario = reportByName.get('ContinuousAcquisitionStaysStableWithNoLossAndBoundedResources')
if (!mainScenario) addError('缺少连续采集主场景报告')
else {
  if (Number(mainScenario.DurationSeconds) < Number(run.standardDurationSeconds) - 2) {
    addError(`连续采集主场景实际运行 ${mainScenario.DurationSeconds}s，不足标准 ${run.standardDurationSeconds}s`)
  }
  for (const gateName of ['内存持续单调增长', '线程数持续单调增长', '文件句柄持续单调增长']) {
    const gate = (mainScenario.Gates ?? []).find(item => item.Name === gateName)
    if (!gate || !gate.Passed) addError(`连续采集主场景缺少或未通过验收门「${gateName}」`)
  }
}

// ---- metrics.jsonl：资源时间序列、覆盖时长、重启次数、稳态与持续单调增长 ----
const candidateMetrics = [
  resolve(reportDir, 'metrics', 'metrics.jsonl'),
  resolve(reportDir, 'metrics.jsonl')
]
if (run.metricsFile && existsSync(run.metricsFile)) candidateMetrics.push(resolve(run.metricsFile))
const metricsPath = candidateMetrics.find(path => existsSync(path))
const samples = []
if (!metricsPath) {
  addError('正式运行缺少 metrics.jsonl（应与长稳同起同止采集）')
} else {
  const lines = readFileSync(metricsPath, 'utf8').split(/\r?\n/).filter(line => line.trim().length > 0)
  if (lines.length === 0) addError('metrics.jsonl 为空')
  for (let index = 0; index < lines.length; index++) {
    try {
      const sample = JSON.parse(lines[index])
      if (!sample || typeof sample !== 'object' || Array.isArray(sample)) {
        addError(`metrics.jsonl 第 ${index + 1} 行不是对象`)
        continue
      }
      samples.push(sample)
    } catch (error) {
      addError(`metrics.jsonl 第 ${index + 1} 行无法解析：${error.message}`)
    }
  }
}

const requiredSampleFields = ['memoryWorkingSetBytes', 'threadCount', 'fileHandleCount', 'processRestartCount', 'cpuSeconds']
let processRestartCountMax = 0
const timestampOf = sample => Date.parse(sample.tsUtc ?? sample.timestampUtc ?? '')
const firstValid = (sample, fields) => {
  for (const field of fields) {
    if (field in sample) {
      const value = numberOrNull(sample[field])
      if (value !== null) return value
    }
  }
  return null
}
const normalized = []
for (let index = 0; index < samples.length; index++) {
  const sample = samples[index]
  const ts = timestampOf(sample)
  if (!Number.isFinite(ts)) {
    addError(`metrics.jsonl 第 ${index + 1} 行缺少有效时间戳`)
    continue
  }
  const values = {
    ts,
    memory: firstValid(sample, ['memoryWorkingSetBytes', 'testWorkingSetBytes']),
    threads: firstValid(sample, ['threadCount', 'testThreadCount']),
    handles: firstValid(sample, ['fileHandleCount', 'testHandleCount']),
    cpu: firstValid(sample, ['cpuSeconds', 'testCpuSeconds']),
    restarts: firstValid(sample, ['processRestartCount'])
  }
  for (const field of requiredSampleFields) {
    const alias = field === 'memoryWorkingSetBytes' ? values.memory
      : field === 'threadCount' ? values.threads
      : field === 'fileHandleCount' ? values.handles
      : field === 'cpuSeconds' ? values.cpu
      : values.restarts
    if (alias === null || alias === undefined) {
      addError(`metrics.jsonl 第 ${index + 1} 行缺少必需指标 ${field}`)
      break
    }
  }
  if (values.restarts !== null) {
    if (values.restarts > 0) addError(`metrics.jsonl 第 ${index + 1} 行记录进程重启 ${values.restarts} 次`)
    processRestartCountMax = Math.max(processRestartCountMax, values.restarts)
  }
  if (values.handles !== null && values.handles < 0) addError(`metrics.jsonl 第 ${index + 1} 行文件句柄数无效（${values.handles}）`)
  normalized.push(values)
}

function windowedGrowth(values, selector) {
  if (values.length < 2) return { ratio: 0, window: '样本不足' }
  const start = values[0].ts
  const total = Math.max(1, values[values.length - 1].ts - start)
  const average = source => {
    let sum = 0
    let count = 0
    for (const item of source) {
      const value = selector(item)
      if (!Number.isFinite(value) || value < 0) continue
      sum += value
      count++
    }
    return count ? sum / count : 0
  }
  if (total >= 48 * 3600 * 1000) {
    const last24 = average(values.filter(item => item.ts >= start + total - 24 * 3600 * 1000))
    const previous24 = average(values.filter(item => item.ts >= start + total - 48 * 3600 * 1000 && item.ts < start + total - 24 * 3600 * 1000))
    if (previous24 > 0) return { ratio: Math.max(0, (last24 - previous24) / previous24), window: '最后 24h 均值 vs 前 24h 均值' }
  }
  const middle = average(values.filter(item => item.ts >= start + total * 0.25 && item.ts < start + total * 0.5))
  const late = average(values.filter(item => item.ts >= start + total * 0.75))
  if (middle <= 0) return { ratio: 0, window: '预热后样本不足' }
  return { ratio: Math.max(0, (late - middle) / middle), window: '末段 25% 均值 vs 中前段 25% 均值' }
}

function analyzeTrend(values, selector, minAbsolute, minRelative) {
  const valid = values.filter(item => {
    const value = selector(item)
    return Number.isFinite(value) && value >= 0
  })
  if (valid.length < 4) return { sustained: false, nonDecreasingRatio: 0, buckets: 0, first: 0, last: 0 }
  const start = valid[0].ts
  const warmup = start + (valid[valid.length - 1].ts - start) * 0.2
  let steady = valid.filter(item => item.ts >= warmup)
  if (steady.length < 6) steady = valid
  const bucketCount = steady.length >= 24 ? 12 : Math.max(2, Math.min(6, Math.floor(steady.length / 2)))
  if (bucketCount < 2) return { sustained: false, nonDecreasingRatio: 0, buckets: 0, first: 0, last: 0 }
  const span = Math.max(1, steady[steady.length - 1].ts - steady[0].ts)
  const sums = new Array(bucketCount).fill(0)
  const counts = new Array(bucketCount).fill(0)
  for (const item of steady) {
    let index = Math.floor((item.ts - steady[0].ts) / span * (bucketCount - 1))
    index = Math.max(0, Math.min(bucketCount - 1, index))
    sums[index] += selector(item)
    counts[index]++
  }
  const buckets = []
  for (let i = 0; i < bucketCount; i++) if (counts[i] > 0) buckets.push(sums[i] / counts[i])
  if (buckets.length < 4) return { sustained: false, nonDecreasingRatio: 0, buckets: buckets.length, first: buckets[0] ?? 0, last: buckets.at(-1) ?? 0 }
  let nonDecreasing = 0
  const min = Math.min(...buckets)
  const max = Math.max(...buckets)
  const tolerance = Math.max(1e-9, (max - min) * 0.005)
  for (let i = 1; i < buckets.length; i++) if (buckets[i] + tolerance >= buckets[i - 1]) nonDecreasing++
  const ratio = nonDecreasing / (buckets.length - 1)
  const first = buckets[0]
  const last = buckets.at(-1)
  const increase = last - first
  const relative = first > 0 ? increase / first : 0
  return {
    sustained: buckets.length >= 4 && ratio >= 0.8 && increase >= minAbsolute && relative >= minRelative,
    nonDecreasingRatio: ratio,
    buckets: buckets.length,
    first,
    last
  }
}

let metricsSpanSeconds = 0
let maxGapSeconds = 0
let memoryTrend = { ratio: 0, window: '样本不足' }
let memoryMonotonic = { sustained: false, nonDecreasingRatio: 0, buckets: 0, first: 0, last: 0 }
let threadMonotonic = { sustained: false, nonDecreasingRatio: 0, buckets: 0, first: 0, last: 0 }
let handleMonotonic = { sustained: false, nonDecreasingRatio: 0, buckets: 0, first: 0, last: 0 }
if (normalized.length >= 2) {
  const ordered = [...normalized].sort((a, b) => a.ts - b.ts)
  metricsSpanSeconds = (ordered.at(-1).ts - ordered[0].ts) / 1000
  const gaps = []
  for (let i = 1; i < ordered.length; i++) {
    const gap = (ordered[i].ts - ordered[i - 1].ts) / 1000
    gaps.push(gap)
    maxGapSeconds = Math.max(maxGapSeconds, gap)
  }
  const sortedGaps = [...gaps].sort((a, b) => a - b)
  const medianGap = sortedGaps[Math.floor(sortedGaps.length / 2)] ?? 0
  const maxAllowedGap = Math.max(15 * 60, medianGap * 5)
  if (maxGapSeconds > maxAllowedGap) {
    addError(`metrics.jsonl 存在 ${round(maxGapSeconds, 1)}s 采样空洞（允许上限 ${round(maxAllowedGap, 1)}s），疑似暂停或采集中断`)
  }
  if (metricsSpanSeconds < Number(run.standardDurationSeconds) * 0.98) {
    addError(`metrics.jsonl 覆盖 ${round(metricsSpanSeconds, 1)}s，不足标准时长的 98%`)
  }
  memoryTrend = windowedGrowth(ordered, item => item.memory)
  if (memoryTrend.ratio > freeze.thresholds.memoryGrowthLimit) {
    addError(`metrics.jsonl 稳态内存增长 ${(memoryTrend.ratio * 100).toFixed(1)}% 超过上限 ${(freeze.thresholds.memoryGrowthLimit * 100).toFixed(0)}%`)
  }
  memoryMonotonic = analyzeTrend(ordered, item => item.memory, 1024 * 1024, 0.02)
  threadMonotonic = analyzeTrend(ordered, item => item.threads, 2, 0.10)
  handleMonotonic = analyzeTrend(ordered, item => item.handles, 20, 0.10)
  if (memoryMonotonic.sustained) addError('metrics.jsonl 检测到内存持续单调增长')
  if (threadMonotonic.sustained) addError('metrics.jsonl 检测到线程数持续单调增长')
  if (handleMonotonic.sustained) addError('metrics.jsonl 检测到文件句柄持续单调增长')
} else if (metricsPath) {
  addError('metrics.jsonl 有效样本不足 2 条，无法判断资源趋势')
}

const baseline = freeze.thresholds.collectionP95BaselineMsByScale?.[scale]
if (freeze.status !== 'frozen') {
  addError(`固定机基线状态为 ${freeze.status}（须完成专用机标定并冻结后才能通过正式验收）`)
}
if (baseline == null) {
  addError(`${scale} 档采集 P95 基线尚未标定，先在固定机完成标定并回填 baseline-freeze.json`)
} else if (maxCollectionP95 > baseline * freeze.thresholds.collectionP95RatioLimit) {
  addError(`采集 P95 ${maxCollectionP95.toFixed(3)}ms 超过基线 ${baseline}ms 的 ${freeze.thresholds.collectionP95RatioLimit * 100}%`)
}

// ---- P0-21 验收矩阵（十条硬指标）----
const sumGateZero = name => allGates(name).reduce((sum, item) => sum + (firstNumber(item.gate.Actual) ?? 0), 0)
const unhandledExceptions = scenarioReports.reduce((sum, { scenario }) => sum + (Number(scenario.UnhandledExceptions) || 0), 0)
const criticalAlarmGates = allGates('关键报警丢失')
const criticalAlarmLoss = sumGateZero('关键报警丢失')
const dualPrimaryGate = allGates('主备双主')
const dualPrimary = dualPrimaryGate.reduce((sum, item) => sum + (firstNumber(item.gate.Actual) ?? 0), 0)
const historyRecoveryGates = ['数据库恢复', '数据库锁定', '磁盘写满', '历史恢复'].map(name => ({
  name,
  found: allGates(name),
  passed: allGates(name).length > 0 && allGates(name).every(item => item.gate.Passed)
}))
const backupGates = allGates('数据库备份')
const mainMonotonicGates = mainScenario
  ? ['内存持续单调增长', '线程数持续单调增长', '文件句柄持续单调增长'].map(name =>
      (mainScenario.Gates ?? []).find(gate => gate.Name === name))
  : []
const unexpectedProcessExit = Math.max(
  processRestartCountMax,
  sumGateZero('进程崩溃')
)
const severeDataLoss = sumGateZero('非预期数据丢失')
const duplicateControl = sumGateZero('非预期重复控制')
const mainMemoryRatio = mainScenario ? Number(mainScenario.SteadyStateMemoryGrowthRatio) || 0 : 1
const memoryNoGrowth = !memoryMonotonic.sustained && mainMemoryRatio <= freeze.thresholds.memoryGrowthLimit &&
  mainMonotonicGates[0]?.Passed === true
const threadNoGrowth = !threadMonotonic.sustained && mainMonotonicGates[1]?.Passed === true
const handleNoGrowth = !handleMonotonic.sustained && mainMonotonicGates[2]?.Passed === true
const historyRecoverable = historyRecoveryGates.every(item => item.passed) && allGates('关键异常可追踪').every(item => item.gate.Passed)
const acceptance = [
  {
    id: 'unexpected-process-exit', name: '非预期进程退出', requirement: '0 次',
    actual: unexpectedProcessExit, passed: unexpectedProcessExit === 0 && run.status === 'completed',
    evidence: 'metrics.jsonl processRestartCount + 场景门「进程崩溃」'
  },
  {
    id: 'unhandled-exception', name: '未处理异常', requirement: '0 次',
    actual: unhandledExceptions, passed: unhandledExceptions === 0 && allGates('未处理异常').every(item => item.gate.Passed),
    evidence: '全部场景 UnhandledExceptions + 场景门「未处理异常」'
  },
  {
    id: 'duplicate-control', name: '控制命令重复执行', requirement: '0 次',
    actual: duplicateControl, passed: duplicateControl === 0,
    evidence: '控制场景门「非预期重复控制」'
  },
  {
    id: 'severe-data-loss', name: '严重数据丢失', requirement: '0 次',
    actual: severeDataLoss, passed: severeDataLoss === 0,
    evidence: '全部场景门「非预期数据丢失」与历史账目守恒'
  },
  {
    id: 'critical-alarm-loss', name: '关键报警丢失', requirement: '0 次',
    actual: criticalAlarmLoss, passed: criticalAlarmGates.length >= 2 && criticalAlarmLoss === 0 && criticalAlarmGates.every(item => item.gate.Passed),
    evidence: '报警场景门/计数「关键报警丢失」'
  },
  {
    id: 'memory-growth', name: '内存持续增长', requirement: '无持续单调增长且稳态 ≤10%',
    actual: `场景 ${(mainMemoryRatio * 100).toFixed(2)}%，采样 ${(memoryTrend.ratio * 100).toFixed(2)}%（单调=${memoryMonotonic.sustained}）`,
    passed: memoryNoGrowth, evidence: '连续采集主场景 + metrics.jsonl 分桶单调性'
  },
  {
    id: 'thread-growth', name: '线程数持续增长', requirement: '无持续单调增长',
    actual: `分桶 ${threadMonotonic.first} → ${threadMonotonic.last}，非递减 ${(threadMonotonic.nonDecreasingRatio * 100).toFixed(0)}%（单调=${threadMonotonic.sustained}）`,
    passed: threadNoGrowth, evidence: '连续采集主场景 + metrics.jsonl 分桶单调性'
  },
  {
    id: 'file-handle-growth', name: '文件句柄持续增长', requirement: '无持续单调增长',
    actual: `分桶 ${handleMonotonic.first} → ${handleMonotonic.last}，非递减 ${(handleMonotonic.nonDecreasingRatio * 100).toFixed(0)}%（单调=${handleMonotonic.sustained}）`,
    passed: handleNoGrowth, evidence: '连续采集主场景 + metrics.jsonl 分桶单调性'
  },
  {
    id: 'history-write-recovery', name: '历史写入错误', requirement: '可追踪且可恢复',
    actual: `${historyRecoveryGates.filter(item => item.passed).length}/4 恢复门通过；备份 ${backupGates.filter(item => item.gate.Passed).length} 轮`,
    passed: historyRecoverable && backupGates.length > 0 && backupGates.every(item => item.gate.Passed),
    evidence: '数据库故障/锁定/磁盘写满/重启恢复/备份场景'
  },
  {
    id: 'dual-primary', name: '主备双主', requirement: '0 次',
    actual: dualPrimary, passed: dualPrimaryGate.length > 0 && dualPrimary === 0 && dualPrimaryGate.every(item => item.gate.Passed),
    evidence: '主备心跳场景门「主备双主」+「主备心跳」'
  }
]
for (const item of acceptance) {
  if (!item.passed) addError(`P0-21 验收项未通过：${item.name}（实际：${item.actual}）`)
}

const passed = errors.length === 0 && acceptance.every(item => item.passed)
const summary = {
  schemaVersion: 1,
  generatedAtUtc: new Date().toISOString(),
  scale,
  commit: run.commit ?? '',
  durationSeconds: Number(run.actualDurationSeconds) || 0,
  standardDurationSeconds: Number(run.standardDurationSeconds) || 0,
  passed,
  scenarioCount: scenarioReports.length,
  expectedScenarioCount: freeze.scenarios.length,
  metricsSamples: normalized.length,
  metricsSpanSeconds: round(metricsSpanSeconds, 1),
  maxMetricsGapSeconds: round(maxGapSeconds, 1),
  baselineFreezeStatus: freeze.status,
  collectionP95Ms: round(maxCollectionP95, 3),
  collectionP95BaselineMs: baseline,
  acceptance,
  errors: [...new Set(errors)]
}
writeSummary(summary)

if (!passed) {
  console.error('[endurance-thresholds] 正式验收门槛未通过：')
  for (const error of summary.errors.slice(0, 40)) console.error(`  - ${error}`)
  process.exit(1)
}
console.log(`[endurance-thresholds] 通过：${scale} 档 ${scenarioReports.length} 个场景、采集 P95 ${maxCollectionP95.toFixed(3)}ms、稳态内存增长 ${(maxMemoryGrowth * 100).toFixed(1)}%、${normalized.length} 个指标样本。`)
