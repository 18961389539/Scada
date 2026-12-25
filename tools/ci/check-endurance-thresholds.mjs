#!/usr/bin/env node
// 正式长稳验收门槛门禁：基于固定基线 freeze 文件校验 run-report、14 个场景报告与 metrics.jsonl。
// 用法：node tools/ci/check-endurance-thresholds.mjs --report-dir TestResults/endurance-small --scale small --commit <sha>
import { existsSync, readFileSync, readdirSync } from 'node:fs'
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
const freeze = JSON.parse(readFileSync(resolve(root, arg('freeze', 'docs/quality/endurance/baseline-freeze.json')), 'utf8'))

const runReportPath = resolve(reportDir, 'run-report.json')
if (!existsSync(runReportPath)) {
  console.error(`[endurance-thresholds] 缺少 ${runReportPath}`)
  process.exit(1)
}
const run = JSON.parse(readFileSync(runReportPath, 'utf8'))
if (run.scale !== 'regression' && !freeze.scales[scale]) {
  console.error(`[endurance-thresholds] 未知档位 ${scale}`)
  process.exit(1)
}
if (run.scale === 'regression') {
  console.log('[endurance-thresholds] 回归冒烟档：仅验证报告链路，不执行正式验收门槛判定。')
  process.exit(0)
}

const errors = []
if (!run.officialAcceptance) errors.push('本次运行不是正式验收档位（officialAcceptance=false）')
if (run.scale !== scale) errors.push(`报告档位 ${run.scale} 与期望 ${scale} 不一致`)
if (expectedCommit && !String(run.commit).startsWith(expectedCommit)) errors.push(`报告提交 ${run.commit} 与期望 ${expectedCommit} 不一致`)
if (Number(run.actualDurationSeconds) < Number(run.standardDurationSeconds)) {
  errors.push(`连续运行时长 ${run.actualDurationSeconds}s 不足标准 ${run.standardDurationSeconds}s`)
}

const scenarioFiles = readdirSync(reportDir).filter(name => /^[A-Za-z]+-.*\.json$/.test(name) && name !== 'run-report.json')
if (scenarioFiles.length !== freeze.scenarios.length) {
  errors.push(`场景报告数量 ${scenarioFiles.length} 与必需场景 ${freeze.scenarios.length} 不一致`)
}
let maxCollectionP95 = 0
let maxMemoryGrowth = 0
for (const file of scenarioFiles) {
  const scenario = JSON.parse(readFileSync(resolve(reportDir, file), 'utf8'))
  for (const gate of scenario.Gates ?? []) {
    if (!gate.Passed) errors.push(`${file}: 验收门 ${gate.Name} 未通过（${gate.Actual}）`)
  }
  for (const latency of scenario.Latencies ?? []) {
    if (latency.Metric === '采集延迟' && latency.FullPeriod?.HasSamples)
      maxCollectionP95 = Math.max(maxCollectionP95, latency.FullPeriod.P95Ms)
  }
  if (typeof scenario.SteadyStateMemoryGrowthRatio === 'number')
    maxMemoryGrowth = Math.max(maxMemoryGrowth, scenario.SteadyStateMemoryGrowthRatio)
}
if (maxMemoryGrowth > freeze.thresholds.memoryGrowthLimit)
  errors.push(`稳态内存增长 ${(maxMemoryGrowth * 100).toFixed(1)}% 超过上限 ${(freeze.thresholds.memoryGrowthLimit * 100).toFixed(0)}%`)

const baseline = freeze.thresholds.collectionP95BaselineMsByScale?.[scale]
if (baseline == null) {
  errors.push(`${scale} 档采集 P95 基线尚未标定，先在固定机完成标定并回填 baseline-freeze.json`)
} else if (maxCollectionP95 > baseline * freeze.thresholds.collectionP95RatioLimit) {
  errors.push(`采集 P95 ${maxCollectionP95.toFixed(3)}ms 超过基线 ${baseline}ms 的 ${freeze.thresholds.collectionP95RatioLimit * 100}%`)
}

const metricsPath = resolve(reportDir, 'metrics.jsonl')
if (!existsSync(metricsPath)) {
  errors.push('正式运行缺少 metrics.jsonl（由 collect-endurance-metrics.ps1 采样）')
} else {
  const lines = readFileSync(metricsPath, 'utf8').split(/\r?\n/).filter(Boolean)
  if (lines.length === 0) errors.push('metrics.jsonl 为空')
  for (const line of lines) {
    const sample = JSON.parse(line)
    if (sample.processRestartCount > 0) errors.push('测试期间发生进程重启')
    for (const field of freeze.thresholds.requiredMetricFields) {
      if (sample[field] === null || sample[field] === undefined) {
        errors.push(`metrics.jsonl 缺少必需指标 ${field}（来源：${(sample.pendingFields ?? []).join(', ') || '未标注'}）`)
        break
      }
    }
  }
}

if (errors.length) {
  console.error('[endurance-thresholds] 正式验收门槛未通过：')
  for (const error of errors.slice(0, 20)) console.error(`  - ${error}`)
  process.exit(1)
}
console.log(`[endurance-thresholds] 通过：${scale} 档 ${scenarioFiles.length} 个场景、采集 P95 ${maxCollectionP95.toFixed(3)}ms、稳态内存增长 ${(maxMemoryGrowth * 100).toFixed(1)}%。`)
