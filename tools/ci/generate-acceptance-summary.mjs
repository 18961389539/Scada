#!/usr/bin/env node
// 由 CI 末端作业（acceptance-summary）或本地门禁调用：汇总当前提交号、SDK、CI 作业结果、测试日志/覆盖率产物、
// 迁移状态与三轴任务状态，生成 ci-status.json 与 VERSION_ACCEPTANCE_SUMMARY.md，供文档一致性校验与版本验收引用。
// 用法：node tools/ci/generate-acceptance-summary.mjs --output-dir <dir> --build-info <build-info.json>
//        --jobs-json '<{"backend-fast":"success",...}>' [--artifacts-root <dir>] [--repository owner/repo]
//        [--run-id 123] [--run-url https://.../actions/runs/123] [--workflow CI] [--commit <sha>]
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs'
import { basename, join, relative, resolve } from 'node:path'

const args = process.argv.slice(2)
const option = (name, fallback) => { const i = args.indexOf(`--${name}`); return i >= 0 && args[i + 1] !== undefined ? args[i + 1] : fallback }
const root = resolve(import.meta.dirname, '../..')
const outputDir = resolve(option('output-dir', option('output', 'acceptance-summary')))
const buildInfoPath = resolve(option('build-info', join(root, 'build-info.json')))
const artifactsRoot = option('artifacts-root') ? resolve(option('artifacts-root')) : null
const jobsRaw = option('jobs-json', option('jobs', '{}'))
const repository = option('repository', process.env.GITHUB_REPOSITORY ?? '')
const runId = option('run-id', process.env.GITHUB_RUN_ID ?? '')
const runUrl = option('run-url', repository && runId ? `https://github.com/${repository}/actions/runs/${runId}` : '')
const workflow = option('workflow', process.env.GITHUB_WORKFLOW ?? 'CI')

if (!existsSync(buildInfoPath)) { console.error(`[acceptance-summary] 缺少 build-info：${buildInfoPath}`); process.exit(1) }
const buildInfo = JSON.parse(readFileSync(buildInfoPath, 'utf8'))
const commit = option('commit', process.env.GITHUB_SHA ?? buildInfo.commit ?? '')
const sdk = option('sdk', buildInfo.sdk ?? '')
const version = buildInfo.version ?? ''
const sha256 = data => createHash('sha256').update(data).digest('hex')
const sha256File = path => sha256(readFileSync(path))

let jobsInput
try { jobsInput = JSON.parse(jobsRaw) } catch (error) { console.error(`[acceptance-summary] --jobs-json 不是合法 JSON：${error.message}`); process.exit(1) }
const jobs = {}
if (Array.isArray(jobsInput)) {
  for (const item of jobsInput) if (item?.name) jobs[item.name] = String(item.result ?? item.status ?? 'unknown')
} else if (jobsInput && typeof jobsInput === 'object') {
  for (const [name, value] of Object.entries(jobsInput)) jobs[name] = String(value)
}
const jobCounts = { total: Object.keys(jobs).length, success: 0, failure: 0, cancelled: 0, skipped: 0, other: 0 }
for (const result of Object.values(jobs)) {
  if (result === 'success') jobCounts.success++
  else if (result === 'failure') jobCounts.failure++
  else if (result === 'cancelled') jobCounts.cancelled++
  else if (result === 'skipped') jobCounts.skipped++
  else jobCounts.other++
}

function walk(dir, base = dir, out = []) {
  if (!existsSync(dir)) return out
  for (const entry of readdirSync(dir, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
    const full = join(dir, entry.name)
    if (entry.isDirectory()) walk(full, base, out)
    else if (entry.isFile()) out.push({ full, relative: relative(base, full).replaceAll('\\', '/') })
  }
  return out
}

function parseXmlAttributes(text, tag) {
  const match = new RegExp(`<${tag}\\b([^>]*)>`).exec(text)
  if (!match) return null
  const attrs = {}
  for (const attr of match[1].matchAll(/([A-Za-z0-9_:-]+)="([^"]*)"/g)) attrs[attr[1]] = attr[2]
  return attrs
}

const suites = []
const artifacts = []
if (artifactsRoot) {
  for (const file of walk(artifactsRoot)) {
    const ext = file.relative.toLowerCase()
    const stat = statSync(file.full)
    const entry = { path: file.relative, size: stat.size, sha256: sha256File(file.full), kind: 'log' }
    if (ext.endsWith('.trx')) {
      entry.kind = 'trx'
      const text = readFileSync(file.full, 'utf8')
      const counters = parseXmlAttributes(text, 'Counters')
      if (counters) {
        const total = Number(counters.total ?? 0)
        const passed = Number(counters.passed ?? 0)
        const failed = Number(counters.failed ?? 0) + Number(counters.error ?? 0) + Number(counters.timeout ?? 0)
        const skipped = Math.max(0, total - passed - failed)
        entry.testSummary = { total, passed, failed, skipped }
        suites.push({ name: basename(file.relative, '.trx'), file: file.relative, total, passed, failed, skipped })
      }
    } else if (ext.endsWith('coverage.cobertura.xml')) {
      entry.kind = 'coverage'
      const attrs = parseXmlAttributes(readFileSync(file.full, 'utf8'), 'coverage')
      if (attrs) entry.coverage = { lineRate: Number(attrs['line-rate'] ?? 0), branchRate: Number(attrs['branch-rate'] ?? 0) }
    } else if (ext.endsWith('/report.json') || ext === 'report.json') {
      try {
        const report = JSON.parse(readFileSync(file.full, 'utf8'))
        entry.kind = 'acceptance-report'
        entry.summary = { ok: report.ok, ...(report.summary ?? {}) }
      } catch { /* 非验收报告保持 log */ }
    } else if (ext.endsWith('/run-report.json') || ext === 'run-report.json') {
      try {
        const report = JSON.parse(readFileSync(file.full, 'utf8'))
        entry.kind = 'endurance-report'
        entry.summary = { status: report.status, scale: report.scale, officialAcceptance: report.officialAcceptance, commit: report.commit }
      } catch { /* 非长稳报告 */ }
    }
    artifacts.push(entry)
  }
}
const tests = {
  suiteCount: suites.length,
  total: suites.reduce((sum, s) => sum + s.total, 0),
  passed: suites.reduce((sum, s) => sum + s.passed, 0),
  failed: suites.reduce((sum, s) => sum + s.failed, 0),
  skipped: suites.reduce((sum, s) => sum + s.skipped, 0),
  suites,
}

let taskStatus = null
const sourcePath = join(root, 'docs/quality/status/task-status.json')
if (existsSync(sourcePath)) {
  try {
    const source = JSON.parse(readFileSync(sourcePath, 'utf8'))
    const tasks = source.tasks ?? []
    taskStatus = {
      source: 'docs/quality/status/task-status.json',
      total: tasks.length,
      codeDone: tasks.filter(t => t.code === 'done').length,
      codePartial: tasks.filter(t => t.code === 'partial').length,
      codeNotStarted: tasks.filter(t => t.code === 'not-started').length,
      simulatorPassed: tasks.filter(t => t.simulator === 'passed').length,
      simulatorPending: tasks.filter(t => t.simulator === 'pending').length,
      fieldPassed: tasks.filter(t => t.field === 'passed').length,
      fieldPending: tasks.filter(t => t.field === 'pending').length,
    }
  } catch { /* 缺失/损坏时由 generate-status-docs 报错 */ }
}

let manifest = null
const manifestPath = join(root, 'tools/migration-baseline/manifest.json')
if (existsSync(manifestPath)) {
  try { manifest = JSON.parse(readFileSync(manifestPath, 'utf8')) } catch { /* 保持 null */ }
}
const schema = buildInfo.schema ?? {}
const migration = {
  schema,
  configLast: manifest?.contexts?.Config?.last ?? null,
  runtimeLast: manifest?.contexts?.Runtime?.last ?? null,
  historyLast: manifest?.contexts?.History?.last ?? null,
}

const commitShort = String(commit).slice(0, 7)
const commitUrl = repository && commit ? `https://github.com/${repository}/commit/${commit}` : ''
const commitChecksUrl = repository && commit ? `https://github.com/${repository}/commit/${commit}/checks` : ''
const ciStatus = {
  schemaVersion: 1,
  generatedAt: new Date().toISOString(),
  commit: String(commit),
  shortCommit: commitShort,
  sdk,
  version,
  buildTime: buildInfo.buildTime ?? null,
  schema,
  migration,
  repository,
  workflow,
  runId,
  runUrl,
  commitUrl,
  commitChecksUrl,
  jobs,
  jobSummary: jobCounts,
  tests,
  artifacts,
  taskStatus,
  buildInfoPath: relative(root, buildInfoPath).replaceAll('\\', '/'),
}

mkdirSync(outputDir, { recursive: true })
writeFileSync(join(outputDir, 'ci-status.json'), JSON.stringify(ciStatus, null, 2) + '\n', 'utf8')

const resultLabel = { success: '通过', failure: '失败', cancelled: '取消', skipped: '跳过' }
const jobRows = Object.entries(jobs).sort(([a], [b]) => a.localeCompare(b))
  .map(([name, result]) => `| \`${name}\` | ${resultLabel[result] ?? result} |`).join('\n') || '| — | 未提供 |'
const suiteRows = suites.map(s => `| \`${s.name}\` | ${s.total} | ${s.passed} | ${s.failed} | ${s.skipped} | \`${s.file}\` |`).join('\n') || '| — | 0 | 0 | 0 | 0 | 未下载到 TRX 测试结果（见 CI 作业日志） |'
const artifactRows = artifacts.slice(0, 80).map(a => `| \`${a.path}\` | ${a.kind} | ${a.size} | \`${a.sha256.slice(0, 16)}\` |`).join('\n') || '| — | log | 0 | — |'
const taskLine = taskStatus
  ? `共 ${taskStatus.total} 项：代码已完成 ${taskStatus.codeDone} / 部分完成 ${taskStatus.codePartial} / 未开始 ${taskStatus.codeNotStarted}；模拟器已通过 ${taskStatus.simulatorPassed} / 待补 ${taskStatus.simulatorPending}；真实现场已通过 ${taskStatus.fieldPassed} / 待验证 ${taskStatus.fieldPending}。`
  : '未找到 docs/quality/status/task-status.json。'
const summary = `# SCADA ${version} 版本验收摘要（自动生成）

> 生成器：\`tools/ci/generate-acceptance-summary.mjs\`；生成时间：${ciStatus.generatedAt}；工作流：\`${workflow}\`。

## 1. 构建与提交追溯

| 项 | 值 |
|---|---|
| 版本 | \`${version}\` |
| 提交号 | \`${commit}\`${commitUrl ? `（[commit](${commitUrl}) / [checks](${commitChecksUrl})）` : ''} |
| 构建时间 | \`${buildInfo.buildTime ?? ''}\`（\`${ciStatus.buildInfoPath}\`） |
| .NET SDK | \`${sdk}\`（与 \`global.json\` 一致） |
| CI 运行 | ${runUrl ? `[#${runId}](${runUrl})` : '本地生成（无 Actions run URL）'} |
| 作业结果 | 共 ${jobCounts.total}：通过 ${jobCounts.success} / 失败 ${jobCounts.failure} / 取消 ${jobCounts.cancelled} / 跳过 ${jobCounts.skipped} / 其它 ${jobCounts.other} |

## 2. 版本验收与三轴任务状态

- 三轴任务状态（唯一来源 \`docs/quality/status/task-status.json\`，完整表见 \`docs/quality/status.md\`）：${taskLine}
- **区分口径**：代码已完成 ≠ 模拟器/自动化测试已通过 ≠ 真实现场已通过；真实现场已通过必须有 \`docs/quality/evidence/\` 归档证据（当前 \`fieldPassed=${taskStatus?.fieldPassed ?? 0}\`，正式现场验收不得由模拟器/回归结果替代）。
- 本摘要只汇总当前工作流实际执行的作业与产物；三档正式长稳与真实 Ubuntu Gateway SAT 的独立发布阻断由 \`tools/ci/check-formal-acceptance-gate.mjs\` 执行。

## 3. CI 作业结果

| 作业 | 结果 |
|---|---|
${jobRows}

## 4. 测试结果（TRX 解析）

- 测试套件 ${tests.suiteCount} 个，总计 ${tests.total}，通过 ${tests.passed}，失败 ${tests.failed}，跳过 ${tests.skipped}。

| 套件 | 总数 | 通过 | 失败 | 跳过 | 日志文件 |
|---|---:|---:|---:|---:|---|
${suiteRows}

## 5. 测试日志与归档产物

| 产物（相对于 artifacts root） | 类型 | 字节 | SHA-256 前 16 位 |
|---|---|---:|---|
${artifactRows}

> 原始日志随 CI 运行产物归档（\`actions/upload-artifact\`）；完整 SHA-256 与逐文件列表见同目录 \`ci-status.json\` 的 \`artifacts[]\`。

## 6. 数据库迁移状态

| 库 | 条数 | 最新迁移 |
|---|---:|---|
| Config | ${schema.config ?? ''} | \`${migration.configLast ?? ''}\` |
| Runtime | ${schema.runtime ?? ''} | \`${migration.runtimeLast ?? ''}\` |
| History | ${schema.history ?? ''} | \`${migration.historyLast ?? ''}\` |

事实源：\`tools/migration-baseline/manifest.json\`；\`build-info.json\` 的 \`schema\` 必须与之一致（\`tools/ci/check-baseline.py\` 校验）。

## 7. 可追溯文件

- 机器可读状态：\`ci-status.json\`（commit/sdk/jobs/tests/artifacts/migration/taskStatus）。
- 发布时同一摘要生成链路在发行目录输出 \`VERSION_ACCEPTANCE_SUMMARY.md\`，与 \`release.json\`、\`build-info.json\`、\`migration-report.json\`、\`SHA256SUMS.txt\` 一同归档。
`
writeFileSync(join(outputDir, 'VERSION_ACCEPTANCE_SUMMARY.md'), summary, 'utf8')
console.log(`[acceptance-summary] commit=${commitShort} sdk=${sdk} jobs=${jobCounts.success}/${jobCounts.total} success tests=${tests.total} artifacts=${artifacts.length} -> ${outputDir}`)
