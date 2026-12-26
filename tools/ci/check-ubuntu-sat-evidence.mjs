#!/usr/bin/env node
// 真实 Ubuntu Gateway SAT 证据门禁：校验场景完整性、提交号、包 SHA-256、环境信息、日志与关键验收数据。
// 用法：node tools/ci/check-ubuntu-sat-evidence.mjs --evidence <dir> [--commit <sha>] [--package-sha256 <sha>]
import { existsSync, readFileSync, statSync } from 'node:fs'
import { resolve, join } from 'node:path'

const root = resolve(import.meta.dirname, '../..')
const arg = (name, fallback = '') => {
  const i = process.argv.indexOf(`--${name}`)
  return i >= 0 && process.argv[i + 1] ? process.argv[i + 1] : fallback
}
const evidenceDir = resolve(arg('evidence'))
const expectedCommit = arg('commit')
const expectedPackageSha = arg('package-sha256').toLowerCase()

const requiredScenarios = [
  '01-clean-install', '02-start-stop', '03-config-reject', '04-center-tls-verify',
  '05-cert-expiry-reject', '06-cert-revocation-reject', '07-center-outage-recovery',
  '08-gateway-offline-retransmit', '09-upgrade', '10-upgrade-fail-rollback',
  '11-manual-rollback', '12-cert-rotation', '13-duplicate-control-check', '14-72h-soak'
]

const errors = []
const readJson = (rel) => {
  const p = join(evidenceDir, rel)
  if (!existsSync(p)) { errors.push(`缺少证据文件：${rel}`); return null }
  try { return JSON.parse(readFileSync(p, 'utf8')) } catch (e) { errors.push(`证据文件不是合法 JSON：${rel}（${e.message}）`); return null }
}
const requireNonEmpty = (rel) => {
  const p = join(evidenceDir, rel)
  if (!existsSync(p)) { errors.push(`缺少证据文件：${rel}`); return '' }
  const content = readFileSync(p, 'utf8')
  if (!content.trim()) errors.push(`证据文件为空：${rel}`)
  return content
}

const report = readJson('sat-report.json')
const env = readJson('environment.json')

if (report && report.passed !== true) errors.push(`sat-report.passed 不是 true（counts=${JSON.stringify(report.counts)}）`)
if (report && report.schemaVersion !== 1) errors.push('sat-report.schemaVersion 不是 1')
if (report && expectedCommit && !String(report.commit ?? '').startsWith(expectedCommit)) {
  errors.push(`SAT 报告提交 ${report.commit} 与期望 ${expectedCommit} 不一致`)
}
if (env && expectedCommit && !String(env.commit ?? '').startsWith(expectedCommit)) {
  errors.push(`SAT 环境提交 ${env.commit} 与期望 ${expectedCommit} 不一致`)
}
if (env && (!env.os?.prettyName || !env.os?.kernel)) errors.push('environment.json 缺少 OS/内核信息')
if (env && !env.satScriptSha256) errors.push('environment.json 缺少 SAT 执行脚本 SHA-256')
if (env && !env.packages?.v1?.digestSha256) errors.push('environment.json 缺少 v1 发布包 SHA-256')
if (env && !env.packages?.v2?.digestSha256) errors.push('environment.json 缺少 v2 发布包 SHA-256')
if (expectedPackageSha && env) {
  const all = Object.values(env.packages ?? {}).flatMap(p => [p?.digestSha256, ...Object.values(p?.files ?? {})]).filter(Boolean)
  if (!all.includes(expectedPackageSha)) errors.push(`发布包 SHA-256 ${expectedPackageSha} 未出现在 SAT 环境证据中`)
}

requireNonEmpty('logs/sat-execution.log')
requireNonEmpty('logs/journal-01-clean-install.log')

if (report) {
  const byId = new Map((report.scenarios ?? []).map(s => [s.id, s]))
  for (const id of requiredScenarios) {
    const s = byId.get(id)
    if (!s) { errors.push(`缺少必需场景：${id}`); continue }
    if (s.status !== 'passed') errors.push(`场景 ${id} 状态为 ${s.status}（${s.reason ?? ''}）`)
    for (const ev of s.evidence ?? []) requireNonEmpty(ev)
  }
  if ((report.scenarioCount ?? 0) < requiredScenarios.length) errors.push(`场景总数 ${report.scenarioCount} 少于 ${requiredScenarios.length}`)
  if ((report.blockedReasons ?? []).length > 0) errors.push(`SAT 存在 ${report.blockedReasons.length} 个未通过/阻断场景`)
}

const timeline = requireNonEmpty('logs/gateway-offline-timeline.jsonl')
if (timeline) {
  for (const event of ['gateway-network-off', 'gateway-network-on', 'retransmit-observed']) {
    if (!timeline.includes(event)) errors.push(`断网时间线缺少事件：${event}`)
  }
}
const retransmit = readJson('logs/retransmit-sequence.json')
if (retransmit && (retransmit.ordered !== true || (retransmit.gaps ?? []).length > 0 || (retransmit.duplicates ?? []).length > 0)) {
  errors.push('网关断网补传序号不连续或存在重复')
}

const rollback = readJson('snapshots/10-upgrade-fail-rollback/status.json')
if (rollback && !(rollback.gatewayId > 0 && rollback.state === 'Running')) errors.push('升级失败自动回滚后网关未恢复 Running')

const certRotation = readJson('logs/cert-rotation.json')
if (certRotation && certRotation.rotated !== true) errors.push('证书轮换未确认指纹变化')
if (env && env.certificates?.current?.fingerprintSha256 && env.certificates?.next?.fingerprintSha256 &&
    env.certificates.current.fingerprintSha256 === env.certificates.next.fingerprintSha256) {
  errors.push('证书轮换前后指纹相同')
}
for (const log of ['logs/center-tls-verify.log', 'logs/cert-expired-verify.log', 'logs/cert-revoked-verify.log']) {
  requireNonEmpty(log)
}

const dup = readJson('logs/duplicate-control-check.json')
if (dup && dup.zeroDuplicate !== true) errors.push(`控制命令存在重复：${JSON.stringify(dup.duplicates ?? [])}`)

const soak = readJson('logs/soak-summary.json')
if (soak) {
  if (Number(soak.plannedHours) < 72) errors.push(`连续运行窗口不足 72h：${soak.plannedHours}`)
  if (Number(soak.sampleCount) < 72) errors.push(`72h 采样点不足：${soak.sampleCount}`)
  if (Number(soak.unexplainedGaps) !== 0) errors.push(`连续运行存在 ${soak.unexplainedGaps} 个无法解释的数据缺口`)
}
requireNonEmpty('logs/soak-samples.jsonl')

if (errors.length) {
  console.error('[ubuntu-sat] 证据门禁失败：')
  for (const e of errors) console.error(`  - ${e}`)
  process.exit(1)
}
console.log(`[ubuntu-sat] 通过：${requiredScenarios.length} 个场景、72h 连续运行、提交 ${report.commit}、包 SHA-256 ${env.packages.v1.digestSha256}、日志与证书指纹齐全。`)
