#!/usr/bin/env node
// 正式长稳固定基线门禁：校验 docs/quality/endurance/baseline-freeze.json 中冻结的
// 场景清单、三档规模/负载指纹与固定脚本 SHA-256 是否与仓库一致。
// 用法：node tools/ci/check-endurance-freeze.mjs [--update]
import { createHash } from 'node:crypto'
import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'

const root = resolve(import.meta.dirname, '../..')
const arg = (name, fallback) => {
  const i = process.argv.indexOf(`--${name}`)
  return i >= 0 && process.argv[i + 1] ? process.argv[i + 1] : fallback
}
const freezePath = resolve(arg('freeze', 'docs/quality/endurance/baseline-freeze.json'))
const update = process.argv.includes('--update')
const freeze = JSON.parse(readFileSync(freezePath, 'utf8'))
const sha256 = file => createHash('sha256').update(readFileSync(resolve(root, file))).digest('hex')

const errors = []
const updatedFiles = {}

for (const file of freeze.fixedFiles) {
  if (!existsSync(resolve(root, file))) {
    errors.push(`固定脚本缺失：${file}`)
    continue
  }
  const hash = sha256(file)
  updatedFiles[file] = hash
  if (!update && hash !== freeze.hashes[file]) errors.push(`固定脚本发生变化：${file}（期望 ${freeze.hashes[file]}，实际 ${hash}）`)
}

const scenarios = JSON.parse(readFileSync(resolve(root, 'tests/Scada.Endurance.Tests/endurance-scenarios.json'), 'utf8'))
if (scenarios.scenarios.join('|') !== freeze.scenarios.join('|')) errors.push('必需场景清单与 endurance-scenarios.json 不一致')

const baselineTs = readFileSync(resolve(root, 'tests/Scada.Endurance.Tests/EnduranceBaseline.cs'), 'utf8')
const csProperty = {
  devices: 'Devices', tags: 'Tags', clients: 'RealtimeClients',
  cpuPercentLimit: 'CpuPercentLimit', pageRealtimeP95LimitMs: 'PageRealtimeP95LimitMs'
}
for (const [scale, config] of Object.entries(freeze.scales)) {
  for (const [key, value] of Object.entries(config)) {
    if (key === 'workloadFingerprint' || key === 'durationHours') continue
    const name = csProperty[key] ?? key
    const numeric = String(value).replace(/\B(?=(\d{3})+(?!\d))/g, '\\_?')
    const pattern = new RegExp(`${name}:\\s*${numeric}\\b`)
    if (!pattern.test(baselineTs)) errors.push(`${scale}.${key}=${value} 与 EnduranceBaseline.cs 不一致`)
  }
}

if (update) {
  freeze.hashes = updatedFiles
  writeFileSync(freezePath, `${JSON.stringify(freeze, null, 2)}\n`, 'utf8')
  console.log(`[endurance-freeze] 已更新 ${Object.keys(updatedFiles).length} 个固定脚本哈希`)
  process.exit(0)
}

if (errors.length) {
  console.error('[endurance-freeze] 固定基线门禁失败：')
  for (const error of errors) console.error(`  - ${error}`)
  console.error('  有意变更固定脚本/场景时请评审后执行 node tools/ci/check-endurance-freeze.mjs --update')
  process.exit(1)
}
console.log(`[endurance-freeze] 通过：${freeze.scenarios.length} 个必需场景、${Object.keys(freeze.scales).length} 档固定负载、${Object.keys(updatedFiles).length} 个固定脚本一致；正式三档长稳仍待固定机执行。`)
