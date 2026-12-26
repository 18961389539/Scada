#!/usr/bin/env node
// 生成版本说明、数据库迁移说明、回滚说明、release.json 与总 SHA-256 / 汇总 SBOM。
// 所有内容基于当前仓库提交、迁移文件与已收口的发布包元数据生成，避免手写发行文档与包体漂移。
import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { readZip } from '../drills/lib/zip.mjs'

function throwError(message) { throw new Error(message) }
const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const version = option('version') ?? throwError('--version is required')
const commit = option('commit') ?? throwError('--commit is required')
const build = option('build') ?? process.env.GITHUB_RUN_NUMBER ?? 'local'
const assetsDir = resolve(option('assets') ?? throwError('--assets is required'))
const outputDir = resolve(option('output') ?? assetsDir)
const previousTag = option('previous-tag') ?? ''
const ciStatusPath = option('ci-status')
let ciStatus = null
if (ciStatusPath && existsSync(resolve(ciStatusPath))) ciStatus = JSON.parse(readFileSync(resolve(ciStatusPath), 'utf8'))
const sha256 = data => createHash('sha256').update(data).digest('hex')
mkdirSync(outputDir, { recursive: true })

function git(argsList) {
  try { return execFileSync('git', argsList, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim() }
  catch { return '' }
}

const generatedNames = new Set([
  'SHA256SUMS.txt', 'checksums.txt', 'release.json', 'RELEASE_NOTES.md', 'release-notes.md',
  'DATABASE_MIGRATION.md', 'ROLLBACK.md', 'VERSION_ACCEPTANCE_SUMMARY.md', 'sbom.cdx.json', 'sbom.spdx.json', 'migration-report.json'
])
const assets = readdirSync(assetsDir, { withFileTypes: true })
  .filter(entry => entry.isFile() && !entry.name.endsWith('.sha256') && !entry.name.endsWith('.verify-public.pem') && !generatedNames.has(entry.name))
  .map(entry => entry.name).sort()

const packages = []
let aggregateSbom = null
for (const name of assets) {
  const path = join(assetsDir, name)
  const bytes = readFileSync(path)
  const sidecar = `${path}.sha256`
  let declared = ''
  if (existsSync(sidecar)) declared = readFileSync(sidecar, 'utf8').trim().split(/\s+/)[0] ?? ''
  const actual = sha256(bytes)
  if (declared && declared.toLowerCase() !== actual) throw new Error(`归档摘要不一致：${name}（声明 ${declared}，实际 ${actual}）`)
  const entry = {
    name, sha256: actual, size: bytes.length, product: '', version: '', commit: '',
    dependencies: 0, sbom: null, sbomSpdx: null, buildInfo: null, migrationReport: null,
    buildInfoSha256: null, migrationReportSha256: null
  }
  if (name.endsWith('.zip')) {
    try {
      const zipEntries = readZip(bytes, { maxEntryBytes: 1024 * 1024 * 1024, maxTotalBytes: 3 * 1024 * 1024 * 1024 })
      const map = new Map(zipEntries.map(item => [item.name.replaceAll('\\', '/'), item.data]))
      const requiredInside = [
        'release-manifest.json', 'dependencies.json', 'sbom.cdx.json', 'sbom.spdx.json',
        'build-info.json', 'release-notes.md', 'checksums.txt', 'migration-report.json', 'SHA256SUMS.txt'
      ]
      const missing = requiredInside.filter(file => !map.has(file))
      if (missing.length) throw new Error(`缺少统一发布元数据：${missing.join('、')}`)
      const manifest = JSON.parse(map.get('release-manifest.json').toString('utf8'))
      const buildInfo = JSON.parse(map.get('build-info.json').toString('utf8'))
      const migrationReport = JSON.parse(map.get('migration-report.json').toString('utf8'))
      const sbomSpdx = JSON.parse(map.get('sbom.spdx.json').toString('utf8'))
      entry.product = manifest.product
      entry.version = manifest.version
      entry.commit = manifest.commit
      entry.dependencies = (manifest.dependencies ?? []).length
      entry.sbom = map.get('sbom.cdx.json')?.toString('utf8') ?? null
      entry.sbomSpdx = sbomSpdx
      entry.buildInfo = buildInfo
      entry.migrationReport = migrationReport
      entry.buildInfoSha256 = sha256(map.get('build-info.json'))
      entry.migrationReportSha256 = sha256(map.get('migration-report.json'))
      if (entry.version !== version || entry.commit.toLowerCase() !== commit.toLowerCase()) {
        throw new Error(`包 ${name} 的版本/提交号不一致：${entry.version} @ ${entry.commit}`)
      }
      if (buildInfo.version !== version || !entry.commit.toLowerCase().startsWith(String(buildInfo.commit ?? '').toLowerCase())) {
        throw new Error(`包 ${name} 的 build-info.json 与发布版本/提交号不一致：${buildInfo.version} @ ${buildInfo.commit}`)
      }
      if (migrationReport.version !== version || String(migrationReport.commit ?? '').toLowerCase() !== entry.commit.toLowerCase()) {
        throw new Error(`包 ${name} 的 migration-report.json 与发布版本/提交号不一致`)
      }
      if (sbomSpdx.spdxVersion !== 'SPDX-2.3') throw new Error(`包 ${name} 的 sbom.spdx.json 版本不受支持`)
      packages.push(entry)
      if (entry.sbom) {
        const sbom = JSON.parse(entry.sbom)
        aggregateSbom ??= {
          bomFormat: 'CycloneDX', specVersion: '1.5',
          serialNumber: `urn:uuid:${sha256(`scada-release@${version}@${commit}`).slice(0, 32)}`,
          version: 1,
          metadata: {
            tools: [{ vendor: 'SCADA', name: 'tools/release/generate-release-docs.mjs', version: '1.0' }],
            component: { type: 'application', name: 'Scada.Release', version, 'bom-ref': `Scada.Release@${version}`,
              properties: [{ name: 'scada:commit', value: commit }, { name: 'scada:build', value: build }] }
          },
          components: [], dependencies: [], properties: []
        }
        aggregateSbom.properties.push({ name: `scada:package:${name}`, value: `${entry.product}@${entry.version}@${entry.commit}` })
        for (const component of sbom.components ?? []) {
          if (!aggregateSbom.components.some(item => item['bom-ref'] === component['bom-ref'])) aggregateSbom.components.push(component)
        }
        aggregateSbom.dependencies.push({ ref: `Scada.Release@${version}`, dependsOn: [sbom.metadata?.component?.['bom-ref'] ?? `Scada.Release@${version}`] })
        aggregateSbom.dependencies.push(...(sbom.dependencies ?? []))
      }
    } catch (error) {
      if (error.message.includes('归档摘要不一致')) throw error
      throw new Error(`无法读取发布包 ${name} 的元数据：${error.message}`)
    }
  }
}

if (aggregateSbom) {
  aggregateSbom.components.sort((a, b) => a['bom-ref'].localeCompare(b['bom-ref']))
  writeFileSync(join(outputDir, 'sbom.cdx.json'), JSON.stringify(aggregateSbom, null, 2) + '\n')
}

let aggregateSpdx = null
if (packages.length) {
  const rootId = 'SPDXRef-Package-Scada-Release'
  const slug = value => String(value).replace(/[^A-Za-z0-9.-]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 64) || 'package'
  aggregateSpdx = {
    spdxVersion: 'SPDX-2.3',
    dataLicense: 'CC0-1.0',
    SPDXID: 'SPDXRef-DOCUMENT',
    name: `Scada.Release@${version}`,
    documentNamespace: `https://scada.invalid/spdx/Scada.Release/${encodeURIComponent(version)}/${encodeURIComponent(commit)}`,
    creationInfo: {
      created: new Date().toISOString(),
      creators: ['Tool: tools/release/generate-release-docs.mjs-1.0', 'Organization: SCADA']
    },
    documentDescribes: [rootId],
    packages: [{
      SPDXID: rootId, name: 'Scada.Release', versionInfo: version, downloadLocation: 'NOASSERTION',
      filesAnalyzed: false, licenseConcluded: 'NOASSERTION', licenseDeclared: 'NOASSERTION',
      copyrightText: 'NOASSERTION', primaryPackagePurpose: 'APPLICATION',
      comment: `scada:commit=${commit}; scada:build=${build}`
    }],
    relationships: [{ spdxElementId: 'SPDXRef-DOCUMENT', relationshipType: 'DESCRIBES', relatedSpdxElement: rootId }]
  }
  for (const pkg of packages) {
    const prefix = slug(pkg.name)
    const ids = new Map()
    for (const item of pkg.sbomSpdx?.packages ?? []) {
      const id = `SPDXRef-${prefix}-${String(item.SPDXID).replace(/^SPDXRef-/, '')}`
      ids.set(item.SPDXID, id)
      aggregateSpdx.packages.push({ ...item, SPDXID: id })
    }
    for (const relation of pkg.sbomSpdx?.relationships ?? []) {
      if (relation.relationshipType === 'DESCRIBES') continue
      const from = ids.get(relation.spdxElementId)
      const to = ids.get(relation.relatedSpdxElement)
      if (from && to) aggregateSpdx.relationships.push({ spdxElementId: from, relationshipType: relation.relationshipType, relatedSpdxElement: to })
    }
    const appId = ids.get('SPDXRef-Package-App')
    if (appId) aggregateSpdx.relationships.push({ spdxElementId: rootId, relationshipType: 'CONTAINS', relatedSpdxElement: appId })
  }
  writeFileSync(join(outputDir, 'sbom.spdx.json'), JSON.stringify(aggregateSpdx, null, 2) + '\n')
}

const migrationBase = packages.find(pkg => pkg.migrationReport)?.migrationReport
if (migrationBase) {
  const aggregateMigration = {
    ...migrationBase,
    product: 'Scada.Release',
    packages: packages.map(pkg => ({
      name: pkg.name, product: pkg.product, version: pkg.version, commit: pkg.commit,
      schema: pkg.migrationReport?.schema ?? pkg.buildInfo?.schema ?? null
    }))
  }
  writeFileSync(join(outputDir, 'migration-report.json'), JSON.stringify(aggregateMigration, null, 2) + '\n')
}

const gitRange = previousTag ? `${previousTag}..HEAD` : ''
const changes = git(['log', '--pretty=format:- %h %s', ...(gitRange ? [gitRange] : ['-n', '20'])])
const repository = process.env.GITHUB_REPOSITORY ?? ''
const serverUrl = process.env.GITHUB_SERVER_URL ?? 'https://github.com'
const runId = process.env.GITHUB_RUN_ID ?? ''
const workflow = process.env.GITHUB_WORKFLOW ?? ''
const runUrl = repository && runId ? `${serverUrl}/${repository}/actions/runs/${runId}` : ''
const commitUrl = repository ? `${serverUrl}/${repository}/commit/${commit}` : ''
const commitChecksUrl = repository ? `${serverUrl}/${repository}/commit/${commit}/checks` : ''
const primaryBuildInfo = packages.find(pkg => pkg.buildInfo)?.buildInfo ?? null
let releaseMigrationManifest = null
try {
  if (existsSync(resolve('tools/migration-baseline/manifest.json'))) {
    releaseMigrationManifest = JSON.parse(readFileSync(resolve('tools/migration-baseline/manifest.json'), 'utf8'))
  }
} catch { /* 迁移清单缺失时摘要仍可生成，发布包内 migration-report 仍会校验 */ }
const traceability = {
  commit,
  shortCommit: String(commit).slice(0, 12),
  sdk: primaryBuildInfo?.sdk ?? null,
  schema: primaryBuildInfo?.schema ?? null,
  buildInfoSha256: packages.find(pkg => pkg.buildInfoSha256)?.buildInfoSha256 ?? null,
  migrationReportSha256: packages.find(pkg => pkg.migrationReportSha256)?.migrationReportSha256 ?? null,
  releaseWorkflow: { workflow: workflow || null, runId: runId || null, runUrl: runUrl || null },
  commitUrl: commitUrl || null,
  commitChecksUrl: commitChecksUrl || null,
  ciStatus: ciStatus ? {
    commit: ciStatus.commit ?? null,
    runUrl: ciStatus.runUrl ?? null,
    jobSummary: ciStatus.jobSummary ?? null,
    tests: ciStatus.tests ?? null,
    artifacts: (ciStatus.artifacts ?? []).map(a => ({ path: a.path, sha256: a.sha256 }))
  } : null
}
const releaseData = {
  product: 'Scada', version, commit, build, createdUtc: new Date().toISOString(),
  previousTag: previousTag || null,
  acceptanceSummary: 'VERSION_ACCEPTANCE_SUMMARY.md',
  traceability,
  packages: packages.map(({ sbom, sbomSpdx, buildInfo, migrationReport, ...rest }) => ({
    ...rest,
    buildTime: buildInfo?.buildTime ?? null,
    schema: buildInfo?.schema ?? null
  })),
  assets: assets.map(name => ({ name, sha256: sha256(readFileSync(join(assetsDir, name))), size: readFileSync(join(assetsDir, name)).length }))
}
writeFileSync(join(outputDir, 'release.json'), JSON.stringify(releaseData, null, 2) + '\n')

const pkgRows = packages.map(p => `| \`${p.name}\` | ${p.product} | ${p.version} | \`${p.commit.slice(0, 12)}\` | ${p.dependencies} | ${(p.size / 1048576).toFixed(1)} MB | \`${p.sha256}\` |`).join('\n')
const releaseNotes = `# SCADA ${version} 发布说明

- 构建提交号：\`${commit}\`
- 构建编号：${build}
- 发布时间：${releaseData.createdUtc}
${previousTag ? `- 上一版本标签：\`${previousTag}\`` : '- 首次带标签发布'}

## 发布包

每个 ZIP 包内均包含 \`build-info.json\`（统一版本/提交号/构建时间/三库 schema）、\`release-notes.md\`、
\`checksums.txt\`、\`sbom.spdx.json\`（SPDX 2.3）、\`migration-report.json\`，以及
\`release-manifest.json\`（逐文件 SHA-256）、\`release-manifest.sig\`（发布者 RSA-SHA256 签名）、
\`SHA256SUMS.txt\`、\`dependencies.json\` 与 \`sbom.cdx.json\`(CycloneDX 1.5)。

| 文件 | 产品 | 版本 | 提交号 | 依赖数 | 大小 | SHA-256 |
|---|---|---|---|---:|---:|---|
${pkgRows || '| — | — | — | — | — | — | — |'}

其他发布资产：\`release-public.pem\`（验签公钥）、\`build-info.json\`（顶层统一构建信息）、\`sbom.cdx.json\` / \`sbom.spdx.json\`（汇总 SBOM）、
\`migration-report.json\`（数据库迁移报告）、\`SHA256SUMS.txt\` / \`checksums.txt\`（全部资产摘要）、
\`RELEASE_NOTES.md\` / \`release-notes.md\`、\`DATABASE_MIGRATION.md\`、\`ROLLBACK.md\`、\`VERSION_ACCEPTANCE_SUMMARY.md\`、\`release.json\`。

## 安装前验签（必须）

\`\`\`bash
# 下载 <包>.zip、<包>.zip.sha256 与 release-public.pem 后
sha256sum -c <包>.zip.sha256
node tools/release/verify-release-package.mjs <包>.zip --public-key release-public.pem --product <产品> --version ${version} --commit ${commit}
\`\`\`

签名或 SHA-256 校验失败时，Windows / Linux 安装与升级脚本会在改动任何目录或服务之前拒绝安装。

## 变更记录

${changes || '- 无可用提交记录'}
`
writeFileSync(join(outputDir, 'RELEASE_NOTES.md'), releaseNotes, 'utf8')
writeFileSync(join(outputDir, 'release-notes.md'), releaseNotes, 'utf8')

const migrationRoot = resolve('src/Scada.Data/Migrations')
const contexts = ['Config', 'Runtime', 'History']
const migrationSections = []
for (const context of contexts) {
  const dir = join(migrationRoot, context)
  const files = existsSync(dir)
    ? readdirSync(dir).filter(name => name.endsWith('.cs') && !name.endsWith('.Designer.cs') && name !== 'ModelSnapshot.cs').sort()
    : []
  migrationSections.push(`### ${context}DbContext（${files.length} 个迁移）\n\n${files.map(name => `- \`${name.replace(/\.cs$/, '')}\``).join('\n') || '- 无迁移文件'}`)
}
const migrationDoc = `# SCADA ${version} 数据库迁移说明

构建提交号：\`${commit}\`

## 三库与迁移清单

服务端使用配置库（\`scada.db\`）、运行库与按天分片的历史库；启动时由 EF Core 自动执行待应用迁移，
迁移前自动对每个库做在线 SQLite 备份（\`pre-migrate-config-*\` / \`pre-migrate-runtime-*\` / \`pre-migrate-history-*\`，各保留 5 份），备份失败会中止迁移。

${migrationSections.join('\n\n')}

## 升级前准备

1. 用 \`tools/Scada.BackupTool\` 创建完整备份并 \`verify\` 校验；备份包保留在站点外部存储。
2. Windows 升级脚本 \`Upgrade-ScadaService.ps1\`、Linux 升级脚本 \`upgrade.sh\` 会在停服后自动对 \`scada.db\` 做一份离线快照（\`upgrade-snapshots/scada-*.db\`）。
3. 主备部署先升级备机，确认复制与心跳正常后再切换并升级原主机；详见 \`docs/high-availability.md\`。

## 迁移失败与回滚

- 升级健康检查失败时，Windows 与 Linux 升级脚本自动切回上一版本并恢复升级前配置库快照（\`--restore-db\` / \`-RestoreDatabase\`）。
- 历史数据按天分片、格式向后兼容，不随配置库回滚；回滚前会把失败状态的 \`scada.db\` 归档到 \`upgrade-snapshots/failed-*.db\`。
- 若新版本已执行结构迁移且需回退旧程序，必须带数据库快照恢复；快照之后的配置修改会丢失。

## 手工核对命令（CI / 发布门禁）

\`\`\`bash
for context in ConfigDbContext RuntimeDbContext HistoryDbContext; do
  dotnet ef migrations has-pending-model-changes --project src/Scada.Data --startup-project src/Scada.Data --context "$context" --configuration Release --no-build
done
python tools/migration-baseline/analyze.py --warn 80
\`\`\`
`
writeFileSync(join(outputDir, 'DATABASE_MIGRATION.md'), migrationDoc, 'utf8')

const rollbackDoc = `# SCADA ${version} 回滚说明

构建提交号：\`${commit}\`

## 升级失败自动回滚

| 平台 | 触发 | 自动动作 | 证据位置 |
|---|---|---|---|
| Windows 服务端 | \`Upgrade-ScadaService.ps1\` 健康检查失败 | 自动调用 \`Rollback-ScadaService.ps1 -RestoreDatabase\`，切回 \`previous.json\` 记录的版本并恢复升级前配置库快照 | 数据目录 \`logs\`、\`upgrade-snapshots/failed-*.db\`、事件查看器 |
| Linux 服务端 | \`upgrade.sh\` 的 \`wait_healthy\` 超时 | 自动调用 \`rollback.sh --restore-db\` 切回 \`previous-release\` 并恢复快照 | \`journalctl -u scada\`、\`$SCADA_DATA/upgrade-snapshots/\` |
| Windows 网关 | \`Upgrade-GatewayService.ps1\` 预检、租约等待或状态新鲜度失败 | 恢复 SCM \`binPath\` 到旧目录并等待网关状态恢复；数据目录不改 | \`VersionRoot/<服务名>/<时间戳>/snapshot.json\` |
| Windows 桌面 | \`Upgrade-DesktopClient.ps1\` 安装或进程驻留检测失败 | 切回 \`current\` 联接至上一版本 | \`%LOCALAPPDATA%\\Scada\\Desktop\\install.json\` |

## 手动回滚

\`\`\`powershell
# Windows 服务端（管理员终端）
pwsh -File tools/deployment/server/Rollback-ScadaService.ps1 -InstallRoot 'C:\\Program Files\\Scada' -RestoreDatabase

# Windows 网关（管理员终端）
pwsh -File tools/deployment/Rollback-GatewayService.ps1 -ServiceName ScadaGateway -VersionRoot 'C:\\ScadaVersions'

# Windows 桌面客户端
pwsh -File tools/deployment/desktop/Rollback-DesktopClient.ps1 -Version '<上一版本>' -RequireSignature -PublicKeyPath release-public.pem
\`\`\`

\`\`\`bash
# Linux 服务端（systemd）
sudo ./rollback.sh --restore-db
systemctl status scada
journalctl -u scada -n 100
\`\`\`

## 签名与完整性拒绝

所有安装包在停服或改动目录前校验 \`release-manifest.sig\` 与逐文件 SHA-256：

\`\`\`powershell
# Windows 安装强制验签示例
pwsh -File tools/deployment/server/Install-ScadaService.ps1 -PublishPath <解压目录> -InstallRoot 'C:\\Program Files\\Scada' -DataPath 'D:\\ScadaData' -Version ${version} -Start -RequireSignature -PublicKeyPath release-public.pem
\`\`\`

\`\`\`bash
# Linux 安装强制验签示例
SCADA_REQUIRE_SIGNATURE=1 SCADA_PUBLIC_KEY=./release-public.pem sudo ./install.sh <解压目录> ${version}
\`\`\`

校验失败时返回非零并保留当前可启动版本；请核对下载链路与公钥来源，不要绕过验签。
`
writeFileSync(join(outputDir, 'ROLLBACK.md'), rollbackDoc, 'utf8')

const summaryPkgRows = packages.map(p => `| \`${p.name}\` | ${p.product} | ${p.version} | \`${p.commit}\` | \`${p.sha256}\` | \`${p.buildInfoSha256 ?? ''}\` |`).join('\n')
  || '| — | — | — | — | — | — |'
const summaryCiLine = ciStatus
  ? `CI 状态：提交 \`${ciStatus.commit}\`，作业通过 ${ciStatus.jobSummary?.success ?? 0}/${ciStatus.jobSummary?.total ?? 0}，测试套件 ${ciStatus.tests?.suiteCount ?? 0} 个 / 总计 ${ciStatus.tests?.total ?? 0}（失败 ${ciStatus.tests?.failed ?? 0}）${ciStatus.runUrl ? `，[CI 运行日志](${ciStatus.runUrl})` : ''}。`
  : 'CI 状态：本发布未附带 ci-status.json；测试日志与作业结果可通过提交检查页与 Actions 运行日志追溯。'
const versionAcceptanceSummary = `# SCADA ${version} 版本验收摘要（发布归档）

> 自动生成：\`tools/release/generate-release-docs.mjs\`；生成时间：${releaseData.createdUtc}。

## 1. 构建与提交追溯

| 项 | 值 |
|---|---|
| 版本 | \`${version}\` |
| 提交号 | \`${commit}\`${commitUrl ? `（[commit](${commitUrl}) / [checks](${commitChecksUrl})）` : ''} |
| 构建编号 | \`${build}\` |
| .NET SDK | \`${traceability.sdk ?? ''}\`（来自包内 \`build-info.json\`，与仓库 \`global.json\` 一致） |
| 构建时间 | \`${primaryBuildInfo?.buildTime ?? ''}\` |
| 发布工作流运行 | ${runUrl ? `[${workflow || 'release'} #${runId}](${runUrl})` : '本地生成（无 Actions run URL）'} |
| 统一 build-info SHA-256 | \`${traceability.buildInfoSha256 ?? ''}\` |
| 迁移报告 SHA-256 | \`${traceability.migrationReportSha256 ?? ''}\` |

## 2. 发布包验收与摘要

全部 ZIP 包在 \`verify-windows-clean\` / \`verify-linux-clean\` 作业中完成离线验签、文件哈希校验、干净机器安装、升级失败自动回滚与网关/桌面部署演练；
\`formal-acceptance-gate\` 作业要求固定机 8h/72h/168h 正式长稳与真实 Ubuntu Gateway SAT 证据齐备，未通过则不会进入本发布汇总。

| 发布包 | 产品 | 版本 | 提交号 | 包 SHA-256 | 包内 build-info SHA-256 |
|---|---|---|---|---|---|
${summaryPkgRows}

## 3. 三轴验收状态与测试证据

- ${summaryCiLine}
- 任务状态唯一来源：\`docs/quality/status/task-status.json\`（生成表见 \`docs/quality/status.md\`）；代码已完成 ≠ 模拟器/自动化测试已通过 ≠ 真实现场已通过。
- 现场验收（固定机长稳、真实 Ubuntu Gateway SAT 等）证据位于 \`docs/quality/evidence/\`；发布阻断门禁为 \`tools/ci/check-formal-acceptance-gate.mjs\`。
- 测试日志与覆盖率/TRX/验收报告作为 Actions 运行产物归档；其路径、大小与 SHA-256 记录在 \`ci-status.json\`（本发布若提供 \`--ci-status\` 则同时嵌入 \`release.json.traceability.ciStatus\`）。

## 4. 数据库迁移状态

| 库 | 条数 | 最新迁移 |
|---|---:|---|
| Config | ${traceability.schema?.config ?? ''} | \`${ciStatus?.migration?.configLast ?? releaseMigrationManifest?.contexts?.Config?.last ?? ''}\` |
| Runtime | ${traceability.schema?.runtime ?? ''} | \`${ciStatus?.migration?.runtimeLast ?? releaseMigrationManifest?.contexts?.Runtime?.last ?? ''}\` |
| History | ${traceability.schema?.history ?? ''} | \`${ciStatus?.migration?.historyLast ?? releaseMigrationManifest?.contexts?.History?.last ?? ''}\` |

## 5. 归档文件

\`VERSION_ACCEPTANCE_SUMMARY.md\`、\`release.json\`、\`RELEASE_NOTES.md\`、\`DATABASE_MIGRATION.md\`、\`ROLLBACK.md\`、
\`migration-report.json\`、\`sbom.cdx.json\` / \`sbom.spdx.json\`、\`SHA256SUMS.txt\` / \`checksums.txt\` 与全部发布包一并归档/上传。
`
writeFileSync(join(outputDir, 'VERSION_ACCEPTANCE_SUMMARY.md'), versionAcceptanceSummary, 'utf8')

const resolveAsset = name => existsSync(join(assetsDir, name)) ? join(assetsDir, name) : join(outputDir, name)
const generatedTopLevel = [
  'sbom.cdx.json', 'sbom.spdx.json', 'migration-report.json', 'release-notes.md', 'RELEASE_NOTES.md',
  'DATABASE_MIGRATION.md', 'ROLLBACK.md', 'VERSION_ACCEPTANCE_SUMMARY.md', 'release.json'
].filter(name => existsSync(join(outputDir, name)))
const sumNames = [...new Set([...assets, ...generatedTopLevel])].sort()
const sums = sumNames.map(name => `${sha256(readFileSync(resolveAsset(name)))}  ${name}`).join('\n') + '\n'
writeFileSync(join(outputDir, 'SHA256SUMS.txt'), sums, 'ascii')
writeFileSync(join(outputDir, 'checksums.txt'), sums, 'ascii')
console.log(`发行文档完成：${version} @ ${commit.slice(0, 12)}，${packages.length} 个发布包，${assets.length} 个发布资产`)
