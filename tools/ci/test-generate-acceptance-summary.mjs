#!/usr/bin/env node
// generate-acceptance-summary.mjs 自测：提交/SDK/作业结果/TRX 测试计数/产物哈希与文档 CI 一致性联动。
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'

const root = resolve(import.meta.dirname, '../..')
const temp = mkdtempSync(join(tmpdir(), 'scada-acceptance-summary-'))
try {
  mkdirSync(join(temp, 'artifacts'), { recursive: true })
  const trx = '<TestRun><ResultSummary outcome="Completed"><Counters total="10" executed="10" passed="8" failed="2" error="0" timeout="0" aborted="0" inconclusive="0" notExecuted="0" /></ResultSummary></TestRun>'
  writeFileSync(join(temp, 'artifacts', 'sample.trx'), trx)
  writeFileSync(join(temp, 'artifacts', 'coverage.cobertura.xml'), '<coverage line-rate="0.8" branch-rate="0.7"></coverage>')
  const buildInfo = JSON.parse(readFileSync(join(root, 'build-info.json'), 'utf8'))
  const globalSdk = JSON.parse(readFileSync(join(root, 'global.json'), 'utf8')).sdk.version
  const result = spawnSync(process.execPath, [
    join(root, 'tools/ci/generate-acceptance-summary.mjs'),
    '--output-dir', join(temp, 'out'),
    '--build-info', join(root, 'build-info.json'),
    '--jobs-json', JSON.stringify({ 'backend-fast': 'success', 'quality-docs': 'failure' }),
    '--artifacts-root', join(temp, 'artifacts'),
    '--repository', 'example/scada', '--run-id', '7', '--workflow', 'CI',
  ], { encoding: 'utf8' })
  assert.equal(result.status, 0, `${result.stdout}\n${result.stderr}`)
  const status = JSON.parse(readFileSync(join(temp, 'out', 'ci-status.json'), 'utf8'))
  assert.equal(status.schemaVersion, 1)
  assert.equal(status.commit, buildInfo.commit)
  assert.equal(status.sdk, globalSdk)
  assert.deepEqual(status.schema, buildInfo.schema)
  assert.equal(status.jobSummary.total, 2)
  assert.equal(status.jobSummary.success, 1)
  assert.equal(status.jobSummary.failure, 1)
  assert.equal(status.tests.total, 10)
  assert.equal(status.tests.passed, 8)
  assert.equal(status.tests.failed, 2)
  assert.equal(status.tests.skipped, 0)
  const trxArtifact = status.artifacts.find(a => a.kind === 'trx')
  assert.ok(trxArtifact)
  assert.equal(trxArtifact.sha256, createHash('sha256').update(trx).digest('hex'))
  assert.ok(status.artifacts.some(a => a.kind === 'coverage' && a.coverage.lineRate === 0.8))
  assert.equal(status.runUrl, 'https://github.com/example/scada/actions/runs/7')
  const summary = readFileSync(join(temp, 'out', 'VERSION_ACCEPTANCE_SUMMARY.md'), 'utf8')
  assert.ok(summary.includes(buildInfo.commit) && summary.includes(globalSdk))
  assert.match(summary, /失败 1/)
  assert.match(summary, /真实现场已通过/)

  const consistency = spawnSync(process.execPath, [
    join(root, 'tools/ci/generate-status-docs.mjs'), '--check', '--ci-status', join(temp, 'out', 'ci-status.json'),
  ], { encoding: 'utf8' })
  assert.notEqual(consistency.status, 0, 'quality-docs 失败时文档“模拟器已通过”必须被判定不一致')
  assert.match(consistency.stderr, /文档状态与 CI 结果不一致.*quality-docs=failure/)
  console.log('[acceptance-summary-test] 通过：提交/SDK/迁移/作业结果/TRX/产物哈希/可追溯链接生成与 CI 一致性联动。')
} finally {
  rmSync(temp, { recursive: true, force: true, maxRetries: 3, retryDelay: 200 })
}
