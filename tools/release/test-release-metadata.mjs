#!/usr/bin/env node
// 发布包统一元数据自测：无签名收口后核对五项元数据、离线校验与缺文件拒绝。
import assert from 'node:assert/strict'
import { execFileSync, spawnSync } from 'node:child_process'
import { copyFileSync, existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, unlinkSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { readZip } from '../drills/lib/zip.mjs'

const root = resolve(import.meta.dirname, '../..')
let commit = 'd8379bd0000000000000000000000000000000'
try {
  commit = execFileSync('git', ['rev-parse', 'HEAD'], { cwd: root, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim()
} catch { /* 非 Git 临时目录使用占位 40 位提交号 */ }

const temp = mkdtempSync(join(tmpdir(), 'scada-release-meta-'))
const stage = join(temp, 'stage')
const zip = join(temp, 'scada-test.zip')
const metadata = join(temp, 'metadata')
try {
  mkdirSync(stage, { recursive: true })
  writeFileSync(join(stage, 'app.bin'), 'release-metadata-test\n')
  const finalize = spawnSync(process.execPath, [
    join(root, 'tools/release/finalize-package.mjs'), stage,
    '--product', 'Scada.Test',
    '--version', '0.1.0',
    '--commit', commit,
    '--runtime', 'win-x64',
    '--build', '42',
    '--build-time', '2026-12-25T23:18:00+08:00',
    '--require', 'app.bin',
    '--zip', zip,
    '--metadata-out', metadata
  ], { cwd: root, encoding: 'utf8' })
  assert.equal(finalize.status, 0, `${finalize.stdout}\n${finalize.stderr}`)

  const entries = readZip(readFileSync(zip), {
    maxEntryBytes: 64 * 1024 * 1024, maxTotalBytes: 128 * 1024 * 1024
  })
  const map = new Map(entries.map(entry => [entry.name, entry.data]))
  for (const name of ['build-info.json', 'release-notes.md', 'checksums.txt', 'sbom.spdx.json', 'migration-report.json']) {
    assert.ok(map.has(name), `发布包缺少 ${name}`)
  }
  const buildInfo = JSON.parse(map.get('build-info.json').toString('utf8'))
  const migration = JSON.parse(map.get('migration-report.json').toString('utf8'))
  const spdx = JSON.parse(map.get('sbom.spdx.json').toString('utf8'))
  assert.equal(buildInfo.version, '0.1.0')
  assert.equal(buildInfo.commit, commit.slice(0, 7).toLowerCase())
  const migrationManifest = JSON.parse(readFileSync(join(root, 'tools/migration-baseline/manifest.json'), 'utf8'))
  assert.deepEqual(buildInfo.schema, {
    config: String(migrationManifest.contexts.Config.count),
    runtime: String(migrationManifest.contexts.Runtime.count),
    history: String(migrationManifest.contexts.History.count)
  })
  assert.equal(migration.version, '0.1.0')
  assert.equal(migration.commit, commit)
  assert.equal(spdx.spdxVersion, 'SPDX-2.3')
  assert.ok(map.get('checksums.txt').toString('utf8').includes('build-info.json'))

  const assets = join(temp, 'assets')
  const output = join(temp, 'release-output')
  const ciStatusPath = join(temp, 'ci-status.json')
  writeFileSync(ciStatusPath, JSON.stringify({
    schemaVersion: 1, commit, sdk: buildInfo.sdk, runUrl: 'https://github.com/example/scada/actions/runs/9',
    jobSummary: { total: 3, success: 3, failure: 0 }, tests: { suiteCount: 2, total: 20, passed: 20, failed: 0 },
    artifacts: [{ path: 'results.trx', sha256: 'abc123' }], migration: { configLast: migration.current?.Config ?? null }
  }))
  mkdirSync(assets, { recursive: true })
  copyFileSync(zip, join(assets, 'scada-test.zip'))
  copyFileSync(`${zip}.sha256`, join(assets, 'scada-test.zip.sha256'))
  const docs = spawnSync(process.execPath, [
    join(root, 'tools/release/generate-release-docs.mjs'),
    '--version', '0.1.0', '--commit', commit, '--build', '42',
    '--assets', assets, '--output', output, '--ci-status', ciStatusPath
  ], { cwd: root, encoding: 'utf8' })
  assert.equal(docs.status, 0, `${docs.stdout}\n${docs.stderr}`)
  for (const name of ['sbom.spdx.json', 'migration-report.json', 'release-notes.md', 'checksums.txt', 'SHA256SUMS.txt', 'VERSION_ACCEPTANCE_SUMMARY.md']) {
    assert.ok(existsSync(join(output, name)), `汇总发布目录缺少 ${name}`)
  }
  const acceptance = readFileSync(join(output, 'VERSION_ACCEPTANCE_SUMMARY.md'), 'utf8')
  const releaseData = JSON.parse(readFileSync(join(output, 'release.json'), 'utf8'))
  assert.ok(acceptance.includes(commit) && acceptance.includes('0.1.0'), '版本验收摘要必须可追溯到提交与版本')
  assert.ok(acceptance.includes(String(buildInfo.sdk ?? '')), '版本验收摘要必须包含与 global.json 一致的 SDK')
  assert.equal(releaseData.traceability.commit, commit)
  assert.equal(releaseData.traceability.sdk, buildInfo.sdk)
  assert.equal(releaseData.acceptanceSummary, 'VERSION_ACCEPTANCE_SUMMARY.md')
  assert.equal(releaseData.traceability.ciStatus.tests.total, 20)
  assert.ok(acceptance.includes('CI 状态：提交') && acceptance.includes('测试套件 2 个'))
  assert.ok(readFileSync(join(output, 'SHA256SUMS.txt'), 'utf8').includes('VERSION_ACCEPTANCE_SUMMARY.md'))

  unlinkSync(join(stage, 'sbom.spdx.json'))
  const negative = spawnSync(process.execPath, [
    join(root, 'tools/release/verify-release-package.mjs'), stage,
    '--product', 'Scada.Test', '--version', '0.1.0', '--commit', commit
  ], { cwd: root, encoding: 'utf8' })
  assert.notEqual(negative.status, 0, '缺少 sbom.spdx.json 时离线校验必须失败')
  assert.match(`${negative.stdout}\n${negative.stderr}`, /sbom\.spdx\.json/)
  console.log('[release-metadata-test] 通过：五项元数据齐全、版本/提交/schema 一致、缺文件被校验拒绝。')
} finally {
  rmSync(temp, { recursive: true, force: true, maxRetries: 3, retryDelay: 200 })
}
