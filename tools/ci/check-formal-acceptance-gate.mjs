#!/usr/bin/env node
// 正式发布阻断门禁：三档正式长稳报告（8h/72h/168h）+ 固定机环境冻结 + 采集 P95 基线冻结
// + 真实 Ubuntu Gateway SAT 证据缺一不可，且提交号、包 SHA-256、环境信息、日志必须一致。
// 用法：node tools/ci/check-formal-acceptance-gate.mjs --commit <sha> [--manifest <formal-acceptance.json>] [--baseline <baseline-freeze.json>]
import { spawnSync } from 'node:child_process'
import { existsSync, readFileSync } from 'node:fs'
import { resolve, join, isAbsolute } from 'node:path'

const root = resolve(import.meta.dirname, '../..')
const arg = (name, fallback = '') => {
  const i = process.argv.indexOf(`--${name}`)
  return i >= 0 && process.argv[i + 1] ? process.argv[i + 1] : fallback
}
const manifestRel = arg('manifest', 'docs/quality/evidence/formal-acceptance.json')
const manifestPath = isAbsolute(manifestRel) ? manifestRel : resolve(root, manifestRel)
const expectedCommit = arg('commit')
const errors = []

const loadJson = (path, label) => {
  if (!existsSync(path)) { errors.push(`缺少 ${label}：${path}`); return null }
  try { return JSON.parse(readFileSync(path, 'utf8')) } catch (e) { errors.push(`${label} 不是合法 JSON：${e.message}`); return null }
}
const resolvePath = (p) => isAbsolute(p) ? p : resolve(root, p)
const readLines = (path, label) => {
  if (!existsSync(path)) { errors.push(`缺少 ${label}：${path}`); return [] }
  const content = readFileSync(path, 'utf8')
  if (!content.trim()) { errors.push(`${label} 为空：${path}`); return [] }
  return content.split(/\r?\n/).filter(Boolean)
}

const manifest = loadJson(manifestPath, '正式验收证据清单')
if (!manifest) {
  console.error('[formal-acceptance-gate] 正式发布被阻断：找不到正式验收证据清单。')
  console.error('  须在固定机三档正式长稳与 Ubuntu Gateway SAT 全部完成后，归档 docs/quality/evidence/formal-acceptance.json。')
  process.exit(1)
}

if (manifest.schemaVersion !== 1) errors.push('正式验收证据清单 schemaVersion 不是 1')
if (expectedCommit && !String(manifest.commit ?? '').startsWith(expectedCommit)) {
  errors.push(`证据清单提交 ${manifest.commit} 与发布提交 ${expectedCommit} 不一致`)
}

const baseline = loadJson(resolvePath(arg('baseline', 'docs/quality/endurance/baseline-freeze.json')), '冻结负载基线')
if (baseline) {
  if (baseline.status !== 'frozen') errors.push(`baseline-freeze.status=${baseline.status}，须在固定机标定并冻结后才能发布`)
  for (const scale of ['small', 'medium', 'large']) {
    const v = baseline.thresholds?.collectionP95BaselineMsByScale?.[scale]
    if (!(Number(v) > 0)) errors.push(`采集 P95 基线未标定：${scale}`)
  }
}

const machineFreeze = manifest.environment?.machineFreeze
  ? loadJson(resolvePath(manifest.environment.machineFreeze), '固定机环境冻结')
  : (() => { errors.push('清单缺少 environment.machineFreeze'); return null })()
if (machineFreeze) {
  if (machineFreeze.status !== 'frozen') errors.push(`machine-freeze.status=${machineFreeze.status}`)
  if (!machineFreeze.environmentFingerprint) errors.push('machine-freeze.environmentFingerprint 不能为空')
  if (machineFreeze.machineConfig?.missingFields?.length > 0) errors.push('固定机环境存在缺失字段')
  if (machineFreeze.machineConfig?.backgroundLoadPolicy !== 'suppressed') errors.push('固定机后台负载策略未冻结为 suppressed')
  if (expectedCommit && !String(machineFreeze.commit ?? '').startsWith(expectedCommit)) errors.push('固定机冻结提交与发布提交不一致')
  if (!Object.keys(machineFreeze.packageSha256 ?? {}).length) errors.push('固定机冻结缺少发布包 SHA-256')
}

const scales = {
  small: { hours: 8, seconds: 28800 },
  medium: { hours: 72, seconds: 259200 },
  large: { hours: 168, seconds: 604800 }
}
const requiredMetrics = baseline?.thresholds?.requiredMetricFields ?? [
  'tsUtc', 'cpuSeconds', 'memoryWorkingSetBytes', 'threadCount', 'fileHandleCount', 'processRestartCount'
]

for (const [scale, rule] of Object.entries(scales)) {
  const entry = manifest.endurance?.[scale]
  if (!entry) { errors.push(`清单缺少 ${scale} 档正式报告登记`); continue }
  const dir = resolvePath(entry.reportDir)
  const run = loadJson(join(dir, 'run-report.json'), `${scale} run-report.json`)
  const summary = loadJson(join(dir, 'p0-21-summary.json'), `${scale} p0-21-summary.json`)
  const manifestFile = loadJson(join(dir, 'manifest.json'), `${scale} 场景清单`)

  if (run) {
    if (run.scale !== scale) errors.push(`${scale} run-report.scale=${run.scale}`)
    if (run.officialAcceptance !== true) errors.push(`${scale} 非官方验收档位（officialAcceptance != true）`)
    if (run.status !== 'completed') errors.push(`${scale} run-report.status=${run.status}（非 completed）`)
    if (expectedCommit && !String(run.commit ?? '').startsWith(expectedCommit)) errors.push(`${scale} 报告提交与发布提交不一致`)
    if (!(Number(run.actualDurationSeconds) >= rule.seconds)) errors.push(`${scale} 实际连续时长 ${run.actualDurationSeconds}s < ${rule.seconds}s`)
    if (!run.machineConfigSummary) errors.push(`${scale} 缺少固定机环境摘要`)
    if (machineFreeze && run.machineConfig?.hostName !== machineFreeze.machineConfig?.hostName) {
      errors.push(`${scale} 报告机名 ${run.machineConfig?.hostName} 与固定机冻结 ${machineFreeze.machineConfig?.hostName} 不一致`)
    }
    if (entry.packageSha256) {
      const blob = JSON.stringify(run)
      if (!blob.includes(entry.packageSha256)) errors.push(`${scale} 报告未包含指定包 SHA-256 ${entry.packageSha256}`)
    }
  }
  if (summary) {
    if (summary.passed !== true) errors.push(`${scale} P0-21 验收矩阵未通过（${(summary.errors ?? []).join('；')}）`)
    if (summary.scale !== scale) errors.push(`${scale} p0-21-summary.scale=${summary.scale}`)
    if (expectedCommit && !String(summary.commit ?? '').startsWith(expectedCommit)) errors.push(`${scale} p0-21-summary 提交不一致`)
    const matrix = summary.acceptance ?? []
    if (matrix.length < 10) errors.push(`${scale} P0-21 验收矩阵少于 10 项`)
    for (const item of matrix) if (item.passed !== true) errors.push(`${scale} 验收矩阵项未通过：${item.id}`)
  }
  if (manifestFile) {
    const count = Array.isArray(manifestFile) ? manifestFile.length : (manifestFile.scenarios?.length ?? 0)
    if (count < 16) errors.push(`${scale} 场景报告数 ${count} < 16`)
  }

  const lines = readLines(join(dir, 'metrics/metrics.jsonl'), `${scale} metrics.jsonl`)
  if (lines.length > 1) {
    try {
      const first = JSON.parse(lines[0])
      for (const field of requiredMetrics) {
        if (!(field in first)) errors.push(`${scale} metrics.jsonl 缺少必需字段：${field}`)
      }
    } catch (e) {
      errors.push(`${scale} metrics.jsonl 首行不是合法 JSON：${e.message}`)
    }
  }

  const browser = loadJson(join(dir, 'browser-hmi-soak.json'), `${scale} browser-hmi-soak.json`)
  if (browser) {
    if (!(Number(browser.RefreshCount) > 0)) errors.push(`${scale} 浏览器 HMI 刷新次数为 0`)
    if (Number(browser.ReconnectFailures ?? -1) !== 0) errors.push(`${scale} 浏览器重连失败数不为 0`)
    if (Number(browser.UnhandledPageErrors ?? -1) !== 0) errors.push(`${scale} 浏览器未处理异常不为 0`)
  }
}

const sat = manifest.ubuntuSat
if (!sat) {
  errors.push('清单缺少 ubuntuSat 现场验收登记')
} else {
  const satDir = resolvePath(sat.evidenceDir)
  const check = spawnSync(process.execPath, [
    resolve(root, 'tools/ci/check-ubuntu-sat-evidence.mjs'),
    '--evidence', satDir,
    ...(expectedCommit ? ['--commit', expectedCommit] : []),
    ...(sat.packageSha256 ? ['--package-sha256', sat.packageSha256] : [])
  ], { encoding: 'utf8' })
  if (check.status !== 0) {
    errors.push(`Ubuntu Gateway 现场验收证据门禁未通过：\n${(check.stdout || '') + (check.stderr || '')}`.trimEnd())
  }
}

if (errors.length) {
  console.error('[formal-acceptance-gate] 正式发布被阻断，以下证据缺失或未通过：')
  for (const e of errors) console.error(`  - ${e}`)
  process.exit(1)
}
console.log(`[formal-acceptance-gate] 通过：8h/72h/168h 三档正式长稳 + 固定机冻结 + Ubuntu Gateway SAT 全部齐备，提交 ${manifest.commit}。`)
