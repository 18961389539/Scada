#!/usr/bin/env node
// 为暂存发布包生成 release-notes.md 与 migration-report.json。
// 版本、提交号、构建时间与三库 schema 全部取自包内 build-info.json，避免手写发行文档漂移。
import { createHash } from 'node:crypto'
import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const rootArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!rootArg) {
  throw new Error('Usage: node generate-package-docs.mjs <package-directory> [--product <name>] [--version <v>] [--commit <sha>] [--runtime <rid>] [--build <n>]')
}
const root = resolve(rootArg)
const buildInfoPath = join(root, 'build-info.json')
if (!existsSync(buildInfoPath)) throw new Error(`缺少 ${buildInfoPath}；先生成统一构建信息`)
const buildInfo = JSON.parse(readFileSync(buildInfoPath, 'utf8'))
const product = option('product') ?? 'Scada.Server'
const version = option('version') ?? buildInfo.version
const commit = option('commit') ?? buildInfo.commit
const runtime = option('runtime') ?? ''
const build = option('build') ?? process.env.GITHUB_RUN_NUMBER ?? 'local'

if (String(buildInfo.version) !== String(version)) {
  throw new Error(`build-info.json 版本 ${buildInfo.version} 与发布版本 ${version} 不一致`)
}
if (!String(commit).toLowerCase().startsWith(String(buildInfo.commit).toLowerCase())) {
  throw new Error(`build-info.json 提交 ${buildInfo.commit} 与发布提交 ${commit} 不一致`)
}

const repoRoot = resolve(import.meta.dirname, '../..')
const manifestPath = join(repoRoot, 'tools', 'migration-baseline', 'manifest.json')
if (!existsSync(manifestPath)) throw new Error(`缺少迁移清单：${manifestPath}`)
const manifestBytes = readFileSync(manifestPath)
const migrationManifest = JSON.parse(manifestBytes.toString('utf8'))
const expectedSchema = {
  config: String(migrationManifest.contexts?.Config?.count ?? ''),
  runtime: String(migrationManifest.contexts?.Runtime?.count ?? ''),
  history: String(migrationManifest.contexts?.History?.count ?? '')
}
for (const key of ['config', 'runtime', 'history']) {
  if (!expectedSchema[key] || String(buildInfo.schema?.[key]) !== expectedSchema[key]) {
    throw new Error(`build-info.json schema.${key}=${buildInfo.schema?.[key]} 与迁移清单 ${expectedSchema[key] || '(空)'} 不一致`)
  }
}

const schema = buildInfo.schema
const contextMap = {
  config: migrationManifest.contexts.Config,
  runtime: migrationManifest.contexts.Runtime,
  history: migrationManifest.contexts.History
}
const databaseVersions = {}
for (const [key, context] of Object.entries(contextMap)) {
  databaseVersions[key] = {
    migrations: context.count,
    first: context.first,
    latest: context.last,
    latestMigrationId: context.last
  }
}

const notes = `# SCADA ${product} ${version} 发布说明

- 产品：${product}
- 版本：${version}
- 构建提交号：\`${commit}\`（统一构建信息：\`${buildInfo.commit}\`）
- 构建时间：${buildInfo.buildTime}
- 构建编号：${build}
- 运行时：${runtime || 'any'}
- 数据库 schema：Config ${schema.config} / Runtime ${schema.runtime} / History ${schema.history}

## 包内统一元数据

本发布包保存以下可供现场独立核对的元数据：

- \`build-info.json\`：统一构建信息（版本、提交号、构建时间、三库 schema 版本）
- \`release-notes.md\`：本发布说明
- \`checksums.txt\`：包内文件 SHA-256 清单（与 \`SHA256SUMS.txt\` 一致）
- \`sbom.spdx.json\`：SPDX 2.3 软件物料清单（同时保留 \`sbom.cdx.json\` CycloneDX 1.5）
- \`migration-report.json\`：数据库迁移链与三库最新迁移报告

安装前请核对发布清单、签名与摘要；运行后可通过 \`GET /api/system/build-info\` 与前端“关于”页复核当前进程实际加载的版本。
`
writeFileSync(join(root, 'release-notes.md'), notes, 'utf8')

const migrationReport = {
  format: 1,
  product,
  version,
  commit,
  buildInfoCommit: buildInfo.commit,
  buildTime: buildInfo.buildTime,
  build,
  runtime: runtime || null,
  schema,
  databaseVersions,
  source: 'tools/migration-baseline/manifest.json',
  sourceSha256: createHash('sha256').update(manifestBytes).digest('hex'),
  note: '数据库迁移链在构建时冻结；安装后以服务端启动迁移完成后的 __EFMigrationsHistory 为准。'
}
writeFileSync(join(root, 'migration-report.json'), `${JSON.stringify(migrationReport, null, 2)}\n`, 'utf8')
console.log(`发布文档完成：${product} ${version} @ ${buildInfo.commit}（Config ${schema.config} / Runtime ${schema.runtime} / History ${schema.history}）`)
