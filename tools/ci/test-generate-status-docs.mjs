#!/usr/bin/env node
// generate-status-docs.mjs 正负向自测：单一状态源生成、三轴区分、SDK/迁移校验、CI 结果一致性、重复标题、漂移检测。
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'

const root = resolve(import.meta.dirname, '../..')
const script = join(root, 'tools/ci/generate-status-docs.mjs')
const temp = mkdtempSync(join(tmpdir(), 'scada-status-docs-'))
const write = (relative, text) => {
  const path = join(temp, relative)
  mkdirSync(dirname(path), { recursive: true })
  writeFileSync(path, text, 'utf8')
}
const run = (args = []) => spawnSync(process.execPath, [script, '--root', temp, ...args], { encoding: 'utf8' })

try {
  write('global.json', JSON.stringify({ sdk: { version: '10.0.302', rollForward: 'latestPatch' } }))
  write('build-info.json', JSON.stringify({ product: 'Scada', version: '0.1.0', commit: 'faf45d8', buildTime: '2026-12-26T03:00:00Z', sdk: '10.0.302', schema: { config: '35', runtime: '35', history: '1' } }, null, 2))
  write('tools/migration-baseline/manifest.json', JSON.stringify({ contexts: { Config: { count: 35, last: 'C35' }, Runtime: { count: 35, last: 'R35' }, History: { count: 1, last: 'H1' } } }))
  write('.github/workflows/ci.yml', 'jobs:\n  quality-docs:\n    runs-on: ubuntu-latest\n  backend-fast:\n    runs-on: windows-latest\n')
  write('docs/evidence.md', '# evidence\n')
  write('docs/quality/status/task-status.json', JSON.stringify({
    schemaVersion: 1,
    tasks: [
      { id: 'R0-1', title: '根 README 与架构说明', scope: 'roadmap', code: 'done', simulator: 'passed', field: 'not-applicable', ciJobs: ['quality-docs'], evidence: ['docs/evidence.md'], note: 'ok' },
      { id: 'B0', title: 'B0 迁移基线', scope: 'landing', code: 'done', simulator: 'passed', field: 'pending', ciJobs: ['backend-fast'], evidence: ['docs/evidence.md'], note: '待现场' },
    ],
  }, null, 2))
  const marker = (name, placeholder) => `<!-- BEGIN GENERATED:${name} -->\n${placeholder}\n<!-- END GENERATED:${name} -->`
  write('docs/roadmap.md', `# Roadmap\n\n${marker('roadmap-status', 'placeholder')}\n`)
  write('docs/quality/landing-plan-2026-12-25.md', `# Landing\n\n${marker('landing-status', 'placeholder')}\n`)
  write('docs/quality/baseline-2026-12.md', `# Baseline\n\n${marker('baseline-current', 'placeholder')}\n`)

  const generated = run()
  assert.equal(generated.status, 0, `${generated.stdout}\n${generated.stderr}`)
  const status = readFileSync(join(temp, 'docs/quality/status.md'), 'utf8')
  assert.match(status, /main@faf45d8/)
  assert.match(status, /\.NET SDK `?10\.0\.302/)
  assert.match(status, /Config `35` \/ Runtime `35` \/ History `1`/)
  assert.match(status, /模拟器已通过/)
  assert.match(status, /真实现场待验证/)
  assert.match(readFileSync(join(temp, 'docs/roadmap.md'), 'utf8'), /代码已完成/)
  assert.match(readFileSync(join(temp, 'docs/quality/landing-plan-2026-12-25.md'), 'utf8'), /真实现场待验证/)
  assert.equal(run(['--check']).status, 0, '生成后 --check 应通过')

  // 文档漂移检测
  writeFileSync(join(temp, 'docs/roadmap.md'), readFileSync(join(temp, 'docs/roadmap.md'), 'utf8').replace('代码已完成', '未开始'))
  const drifted = run(['--check'])
  assert.notEqual(drifted.status, 0)
  assert.match(drifted.stderr, /docs\/roadmap\.md/)
  assert.equal(run().status, 0, '重新生成应恢复')

  // 重复标题检测
  writeFileSync(join(temp, 'docs/roadmap.md'), readFileSync(join(temp, 'docs/roadmap.md'), 'utf8').replace('# Roadmap', '# Roadmap\n\n## 重复标题\n\n## 重复标题'))
  const duplicate = run(['--check'])
  assert.notEqual(duplicate.status, 0)
  assert.match(duplicate.stderr, /重复标题/)
  writeFileSync(join(temp, 'docs/roadmap.md'), '# Roadmap\n\n' + marker('roadmap-status', 'placeholder') + '\n')
  assert.equal(run().status, 0)

  // 非法状态：代码未开始但模拟器已通过 / 现场已通过缺证据 / 重复 ID
  const sourcePath = join(temp, 'docs/quality/status/task-status.json')
  const source = JSON.parse(readFileSync(sourcePath, 'utf8'))
  source.tasks[0].simulator = 'passed'
  source.tasks[0].code = 'not-started'
  writeFileSync(sourcePath, JSON.stringify(source))
  assert.match(run().stderr, /状态自相矛盾/)
  source.tasks[0].code = 'done'
  source.tasks[0].field = 'passed'
  writeFileSync(sourcePath, JSON.stringify(source))
  assert.match(run().stderr, /必须至少有一条 evidence|真实现场已通过/)
  source.tasks[0].field = 'not-applicable'
  source.tasks[1].id = 'R0-1'
  writeFileSync(sourcePath, JSON.stringify(source))
  assert.match(run().stderr, /任务 id 重复/)
  source.tasks[1].id = 'B0'
  source.tasks[0].evidence = ['docs/not-exist.md']
  writeFileSync(sourcePath, JSON.stringify(source))
  assert.match(run().stderr, /evidence 不存在/)
  source.tasks[0].evidence = ['docs/evidence.md']
  writeFileSync(sourcePath, JSON.stringify(source))
  assert.equal(run().status, 0)

  // SDK 与迁移不一致
  const buildInfoPath = join(temp, 'build-info.json')
  const buildInfo = JSON.parse(readFileSync(buildInfoPath, 'utf8'))
  buildInfo.sdk = '10.0.999'
  writeFileSync(buildInfoPath, JSON.stringify(buildInfo))
  assert.match(run(['--check']).stderr, /sdk=10\.0\.999.*global\.json/)
  buildInfo.sdk = '10.0.302'
  buildInfo.schema.runtime = '34'
  writeFileSync(buildInfoPath, JSON.stringify(buildInfo))
  assert.match(run(['--check']).stderr, /schema\.runtime=34/)
  buildInfo.schema.runtime = '35'
  writeFileSync(buildInfoPath, JSON.stringify(buildInfo))

  // CI 结果一致性
  const ciPath = join(temp, 'ci-status.json')
  writeFileSync(ciPath, JSON.stringify({ schemaVersion: 1, commit: 'faf45d8', sdk: '10.0.302', jobs: { 'quality-docs': 'success', 'backend-fast': 'success' } }))
  assert.equal(run(['--check', '--ci-status', ciPath]).status, 0)
  writeFileSync(ciPath, JSON.stringify({ schemaVersion: 1, commit: 'faf45d8', sdk: '10.0.302', jobs: { 'quality-docs': 'success', 'backend-fast': 'failure' } }))
  const mismatch = run(['--check', '--ci-status', ciPath])
  assert.notEqual(mismatch.status, 0)
  assert.match(mismatch.stderr, /文档状态与 CI 结果不一致.*B0.*backend-fast=failure/)

  // --update-build-info 同步 sdk/迁移/提交
  buildInfo.sdk = ''
  buildInfo.schema = { config: '1', runtime: '1', history: '1' }
  writeFileSync(buildInfoPath, JSON.stringify(buildInfo))
  const update = run(['--update-build-info', '--commit', 'abcdef1', '--version', '0.1.0', '--build-time', '2026-12-26T04:00:00Z'])
  assert.equal(update.status, 0, update.stderr)
  const updated = JSON.parse(readFileSync(buildInfoPath, 'utf8'))
  assert.equal(updated.commit, 'abcdef1')
  assert.equal(updated.sdk, '10.0.302')
  assert.deepEqual(updated.schema, { config: '35', runtime: '35', history: '1' })

  console.log('[status-docs-test] 通过：生成/漂移/重复标题/三轴状态/证据/SDK/迁移/CI 一致性与 build-info 更新全部校验。')
} finally {
  rmSync(temp, { recursive: true, force: true, maxRetries: 3, retryDelay: 200 })
}
