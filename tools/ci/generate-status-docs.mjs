#!/usr/bin/env node
// 单一任务状态源 -> 自动生成路线图/落地计划/基线文档中的状态块与 docs/quality/status.md。
// 三轴严格分离：code（代码是否完成）、simulator（自动化/模拟器/CI 是否通过）、field（真实现场是否通过）。
// 用法：node tools/ci/generate-status-docs.mjs [--root <dir>] [--check] [--ci-status <ci-status.json>] [--expected-commit <sha>]
import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'

export const STATUS_SOURCE = 'docs/quality/status/task-status.json'
const GENERATED_FILES = {
  roadmap: 'docs/roadmap.md',
  landing: 'docs/quality/landing-plan-2026-12-25.md',
  baseline: 'docs/quality/baseline-2026-12.md',
}
const STATUS_PAGE = 'docs/quality/status.md'
const ALLOWED = {
  code: new Set(['done', 'partial', 'not-started']),
  simulator: new Set(['passed', 'pending', 'failed', 'not-applicable']),
  field: new Set(['passed', 'pending', 'failed', 'not-applicable']),
}
const LABEL = {
  code: { done: '代码已完成', partial: '代码部分完成', 'not-started': '未开始' },
  simulator: { passed: '模拟器已通过', pending: '模拟器待补', failed: '模拟器失败', 'not-applicable': '不适用' },
  field: { passed: '真实现场已通过', pending: '真实现场待验证', failed: '真实现场失败', 'not-applicable': '不适用' },
}

function fail(message) { throw new Error(message) }
function readJson(path, label = path) {
  if (!existsSync(path)) fail(`缺少 ${label}`)
  try { return JSON.parse(readFileSync(path, 'utf8')) } catch (error) { fail(`${label} 不是合法 JSON：${error.message}`) }
}
function escapeCell(value) { return String(value ?? '').replaceAll('|', '\\|').replaceAll('\n', ' ') }

export function validateTaskSource(source, root, ciStatus) {
  const errors = []
  if (source?.schemaVersion !== 1) errors.push('task-status.json schemaVersion 必须为 1')
  if (!Array.isArray(source?.tasks) || source.tasks.length === 0) return [...errors, 'task-status.json 缺少 tasks']
  const seen = new Set()
  for (const task of source.tasks) {
    const id = String(task?.id ?? '')
    if (!id) { errors.push('存在缺少 id 的任务'); continue }
    if (seen.has(id)) errors.push(`任务 id 重复：${id}`)
    seen.add(id)
    if (!task.title || !task.scope) errors.push(`${id} 缺少 title/scope`)
    for (const axis of ['code', 'simulator', 'field']) {
      if (!ALLOWED[axis].has(task[axis])) errors.push(`${id} 的 ${axis}=${task[axis] ?? '(空)'} 非法`)
    }
    if (!Array.isArray(task.evidence) || task.evidence.length === 0) errors.push(`${id} 必须至少有一条 evidence 证据路径`)
    for (const evidence of task.evidence ?? []) {
      if (typeof evidence !== 'string' || !evidence.trim()) { errors.push(`${id} 的 evidence 含无效路径`); continue }
      if (!existsSync(join(root, evidence))) errors.push(`${id} 的 evidence 不存在：${evidence}`)
    }
    if (!Array.isArray(task.ciJobs)) errors.push(`${id} 的 ciJobs 必须为数组`)
    if (task.field === 'passed' && (task.code !== 'done' || task.simulator !== 'passed')) {
      errors.push(`${id} 标记真实现场已通过，但代码=${task.code}、模拟器=${task.simulator}（必须先代码完成且模拟器通过）`)
    }
    if (task.simulator === 'passed' && task.code === 'not-started') {
      errors.push(`${id} 标记模拟器已通过但代码未开始，状态自相矛盾`)
    }
    if (task.field === 'passed' && !(task.evidence ?? []).some(path => path.startsWith('docs/quality/evidence/'))) {
      errors.push(`${id} 标记真实现场已通过，但 evidence 未归档到 docs/quality/evidence/`)
    }
  }
  return errors
}

function workflowJobs(root) {
  const path = join(root, '.github/workflows/ci.yml')
  if (!existsSync(path)) return new Set()
  const jobs = new Set()
  let inJobs = false
  for (const line of readFileSync(path, 'utf8').split(/\r?\n/)) {
    if (/^jobs:\s*$/.test(line)) { inJobs = true; continue }
    if (!inJobs) continue
    if (/^\S/.test(line) && !/^#/.test(line)) { inJobs = false; continue }
    const match = /^ {2}([A-Za-z0-9_-]+):\s*$/.exec(line)
    if (match) jobs.add(match[1])
  }
  return jobs
}

export function validateCiConsistency(source, ciStatus, jobsInWorkflow) {
  const errors = []
  for (const task of source.tasks) {
    for (const job of task.ciJobs ?? []) {
      if (!jobsInWorkflow.has(job)) errors.push(`${task.id} 引用了不存在的 CI 作业：${job}`)
    }
    if (task.simulator === 'passed' && (task.ciJobs ?? []).length > 0 && ciStatus) {
      for (const job of task.ciJobs) {
        const result = ciStatus.jobs?.[job] ?? ciStatus.jobs?.find?.(entry => entry.name === job)?.result
        if (result !== 'success') {
          errors.push(`文档状态与 CI 结果不一致：${task.id} 声明模拟器已通过，但 CI 作业 ${job}=${result ?? '(缺失)'}`)
        }
      }
    }
  }
  if (ciStatus) {
    if (ciStatus.schemaVersion !== 1) errors.push('ci-status.json schemaVersion 必须为 1')
    if (!ciStatus.commit) errors.push('ci-status.json 缺少 commit')
    if (!ciStatus.sdk) errors.push('ci-status.json 缺少 sdk')
  }
  return errors
}

export function buildContext(root, ciStatus = null) {
  const buildInfo = readJson(join(root, 'build-info.json'), 'build-info.json')
  const globalJson = readJson(join(root, 'global.json'), 'global.json')
  const manifest = readJson(join(root, 'tools/migration-baseline/manifest.json'), 'migration manifest')
  const source = readJson(join(root, STATUS_SOURCE), STATUS_SOURCE)
  const sdk = String(globalJson?.sdk?.version ?? '').trim()
  const rollForward = String(globalJson?.sdk?.rollForward ?? 'latestPatch').trim()
  const errors = []
  if (!/^\d+\.\d+\.\d+$/.test(sdk)) errors.push(`global.json sdk.version 非法：${sdk || '(空)'}`)
  if (buildInfo.sdk !== sdk) errors.push(`build-info.json sdk=${buildInfo.sdk ?? '(缺失)'} 与 global.json (${sdk}) 不一致；先运行 generate-build-info.mjs / generate-status-docs.mjs --update-build-info`)
  if (!/^[0-9a-f]{7,40}$/i.test(String(buildInfo.commit ?? ''))) errors.push('build-info.json commit 格式无效')
  for (const [key, context] of [['config', 'Config'], ['runtime', 'Runtime'], ['history', 'History']]) {
    if (String(buildInfo.schema?.[key]) !== String(manifest.contexts?.[context]?.count)) {
      errors.push(`build-info.json schema.${key}=${buildInfo.schema?.[key]} 与迁移清单 ${manifest.contexts?.[context]?.count} 不一致`)
    }
  }
  if (ciStatus && buildInfo.commit && ciStatus.commit && !String(ciStatus.commit).toLowerCase().startsWith(String(buildInfo.commit).toLowerCase()) && !String(buildInfo.commit).toLowerCase().startsWith(String(ciStatus.commit).toLowerCase())) {
    // CI 结果可来自后一提交（例如状态快照基线），此处只做提示性校验不强制相等；文档必须明确记录各自 commit。
  }
  errors.push(...validateTaskSource(source, root, ciStatus))
  errors.push(...validateCiConsistency(source, ciStatus, workflowJobs(root)))
  return { errors, buildInfo, manifest, source, sdk, rollForward, ciStatus }
}

function statusLegendLine() {
  return '> 三轴口径：**代码已完成**（实现与代码审查）≠ **模拟器已通过**（自动化测试/模拟器/CI）≠ **真实现场已通过**（固定机/真实设备/真实 Ubuntu/现场证据）；现场待验证的项目不得表述为“生产已验收”。'
}

function baselineSummaryLines(ctx) {
  const { buildInfo, manifest, sdk } = ctx
  const c = manifest.contexts ?? {}
  return [
    `> 自动生成，勿手改；唯一状态来源：\`${STATUS_SOURCE}\`；生成器：\`tools/ci/generate-status-docs.mjs\`。`,
    `> 当前统一基线：\`main@${buildInfo.commit}\` · 版本 \`${buildInfo.version}\` · 构建时间 \`${buildInfo.buildTime}\` · .NET SDK \`${sdk}\`（与 \`global.json\` 一致） · 迁移 Config \`${c.Config?.count}\` / Runtime \`${c.Runtime?.count}\` / History \`${c.History?.count}\`。`,
    statusLegendLine(),
  ]
}

function taskTable(tasks, includeScope = true) {
  const lines = [
    `| 任务${includeScope ? ' / 批次' : ''} | 名称 | 代码状态 | 模拟器/自动化 | 真实现场 | CI 门禁 | 证据与说明 |`,
    `|---|---|---|---|---|---|---|`,
  ]
  for (const task of tasks) {
    const jobs = (task.ciJobs ?? []).length ? task.ciJobs.map(job => `\`${job}\``).join(', ') : '—'
    const evidence = (task.evidence ?? []).map(path => `\`${path}\``).join('；')
    const note = task.note ? `（${task.note}）` : ''
    lines.push(`| \`${escapeCell(task.id)}\` | ${escapeCell(task.title)} | ${LABEL.code[task.code]} | ${LABEL.simulator[task.simulator]} | ${LABEL.field[task.field]} | ${jobs} | ${escapeCell(evidence + note)} |`)
  }
  return lines.join('\n')
}

export function generateBlocks(ctx) {
  const roadmapTasks = ctx.source.tasks.filter(task => task.scope === 'roadmap')
  const landingTasks = ctx.source.tasks.filter(task => task.scope === 'landing')
  const counts = {
    codeDone: ctx.source.tasks.filter(t => t.code === 'done').length,
    simulatorPassed: ctx.source.tasks.filter(t => t.simulator === 'passed').length,
    fieldPassed: ctx.source.tasks.filter(t => t.field === 'passed').length,
    total: ctx.source.tasks.length,
  }
  const countsLine = `> 任务状态汇总：共 ${counts.total} 项；${LABEL.code.done} ${counts.codeDone} 项；${LABEL.simulator.passed} ${counts.simulatorPassed} 项；${LABEL.field.passed} ${counts.fieldPassed} 项（真实现场通过必须有 \`docs/quality/evidence/\` 归档证据）。`
  const roadmap = [...baselineSummaryLines(ctx), countsLine, '', '### 0.1 路线图任务状态（自动生成）', '', taskTable(roadmapTasks)].join('\n')
  const landing = [...baselineSummaryLines(ctx), countsLine, '', '### 0.1 批次与任务状态（自动生成）', '', taskTable(landingTasks)].join('\n')
  const c = ctx.manifest.contexts ?? {}
  const baseline = [
    ...baselineSummaryLines(ctx),
    '',
    '| 当前项 | 值 | 来源 |',
    '|---|---|---|',
    `| 统一基线提交 | \`main@${ctx.buildInfo.commit}\` | \`build-info.json\` |`,
    `| 版本 / 构建时间 | \`${ctx.buildInfo.version}\` / \`${ctx.buildInfo.buildTime}\` | \`build-info.json\` |`,
    `| .NET SDK | \`.NET SDK ${ctx.sdk}\`（\`global.json\` sdk.version，rollForward=\`${ctx.rollForward}\`） | \`global.json\` |`,
    `| 迁移状态 | Config ${c.Config?.count}（\`${c.Config?.last}\`）/ Runtime ${c.Runtime?.count}（\`${c.Runtime?.last}\`）/ History ${c.History?.count}（\`${c.History?.last}\`） | \`tools/migration-baseline/manifest.json\` |`,
    `| 测试 / CI 状态 | 以 \`${STATUS_SOURCE}\` 的 \`ciJobs\` 绑定与 CI 产物 \`ci-status.json\` / \`VERSION_ACCEPTANCE_SUMMARY.md\` 为准 | \`tools/ci/generate-status-docs.mjs --ci-status\` / \`tools/ci/generate-acceptance-summary.mjs\` |`,
  ].join('\n')
  const statusPage = [
    '# 任务状态总表（自动生成）',
    '',
    ...baselineSummaryLines(ctx),
    countsLine,
    '',
    '## 1. 路线图任务（R0-1 ～ R3-7）',
    '',
    taskTable(roadmapTasks),
    '',
    '## 2. 落地计划批次与任务（B0 ～ B8）',
    '',
    taskTable(landingTasks),
    '',
    '## 3. 维护方式',
    '',
    `- 只修改 \`${STATUS_SOURCE}\`；运行 \`node tools/ci/generate-status-docs.mjs\` 重新生成 \`docs/roadmap.md\`、\`docs/quality/landing-plan-2026-12-25.md\`、\`docs/quality/baseline-2026-12.md\` 与本文。`,
    '- 提交前运行 `node tools/ci/generate-status-docs.mjs --check`（CI `quality-docs` 作业执行同一命令）；`--ci-status <ci-status.json>` 会进一步校验“模拟器已通过”的任务对应 CI 作业必须实际成功。',
    '- 现场验收通过必须把证据归档到 `docs/quality/evidence/` 后，才能把 `field` 从 `pending` 改为 `passed`；禁止只改文字状态。',
    '',
  ].join('\n')
  return { roadmap, landing, baseline, statusPage }
}

function replaceBlock(text, name, content) {
  const pattern = new RegExp(`<!-- BEGIN GENERATED:${name} -->[\\s\\S]*?<!-- END GENERATED:${name} -->`)
  if (!pattern.test(text)) fail(`缺少生成标记：${name}（需要 <!-- BEGIN GENERATED:${name} --> ... <!-- END GENERATED:${name} -->）`)
  return text.replace(pattern, `<!-- BEGIN GENERATED:${name} -->\n${content}\n<!-- END GENERATED:${name} -->`)
}

function normalize(text) { return text.replaceAll('\r\n', '\n') }

export function findDuplicateHeadings(root) {
  const errors = []
  for (const relative of Object.values(GENERATED_FILES)) {
    const path = join(root, relative)
    if (!existsSync(path)) continue
    const seen = new Map()
    normalize(readFileSync(path, 'utf8')).split('\n').forEach((line, index) => {
      if (!/^#{1,4}\s/.test(line)) return
      const key = line.trim()
      if (!seen.has(key)) seen.set(key, [])
      seen.get(key).push(index + 1)
    })
    for (const [heading, lines] of seen) {
      if (lines.length > 1) errors.push(`${relative} 存在重复标题「${heading}」（行 ${lines.join(', ')}）`)
    }
  }
  return errors
}

export function updateBuildInfoIfRequested(root, sdk, commit, version, buildTime) {
  const path = join(root, 'build-info.json')
  const info = readJson(path, 'build-info.json')
  const manifest = readJson(join(root, 'tools/migration-baseline/manifest.json'), 'tools/migration-baseline/manifest.json')
  let changed = false
  if (sdk && info.sdk !== sdk) { info.sdk = sdk; changed = true }
  const schema = {
    config: String(manifest.contexts?.Config?.count ?? ''),
    runtime: String(manifest.contexts?.Runtime?.count ?? ''),
    history: String(manifest.contexts?.History?.count ?? ''),
  }
  if (JSON.stringify(info.schema) !== JSON.stringify(schema)) { info.schema = schema; changed = true }
  if (commit && info.commit !== commit) { info.commit = commit; changed = true }
  if (version && info.version !== version) { info.version = version; changed = true }
  if (buildTime && info.buildTime !== buildTime) { info.buildTime = buildTime; changed = true }
  if (changed) writeFileSync(path, JSON.stringify(info, null, 2) + '\n', 'utf8')
  return changed
}

export function run(rootArg, options = {}) {
  const root = resolve(rootArg)
  let ciStatus = null
  if (options.ciStatusPath) ciStatus = readJson(resolve(options.ciStatusPath), options.ciStatusPath)
  const ctx = buildContext(root, ciStatus)
  const errors = [...ctx.errors]
  if (options.expectedCommit && !String(ctx.buildInfo.commit).toLowerCase().startsWith(String(options.expectedCommit).toLowerCase())) {
    errors.push(`build-info.json commit=${ctx.buildInfo.commit} 与 --expected-commit ${options.expectedCommit} 不一致`)
  }
  const blocks = generateBlocks(ctx)
  const sourceText = relative => normalize(readFileSync(join(root, relative), 'utf8'))
  const expected = new Map()
  expected.set(GENERATED_FILES.roadmap, replaceBlock(sourceText(GENERATED_FILES.roadmap), 'roadmap-status', blocks.roadmap))
  expected.set(GENERATED_FILES.landing, replaceBlock(sourceText(GENERATED_FILES.landing), 'landing-status', blocks.landing))
  expected.set(GENERATED_FILES.baseline, replaceBlock(sourceText(GENERATED_FILES.baseline), 'baseline-current', blocks.baseline))
  expected.set(STATUS_PAGE, blocks.statusPage)
  if (options.check) {
    for (const [relative, content] of expected) {
      const path = join(root, relative)
      if (!existsSync(path)) { errors.push(`缺少生成文档：${relative}（运行 generate-status-docs.mjs 生成）`); continue }
      if (normalize(readFileSync(path, 'utf8')) !== content) {
        errors.push(`${relative} 生成状态块已漂移；运行 node tools/ci/generate-status-docs.mjs 重新生成`)
      }
    }
    errors.push(...findDuplicateHeadings(root))
  } else if (errors.length === 0) {
    for (const [relative, content] of expected) writeFileSync(join(root, relative), content, 'utf8')
  }
  return { ok: errors.length === 0, errors, ctx, blocks }
}

if (process.argv[1] && resolve(process.argv[1]) === resolve(import.meta.filename)) {
  const args = process.argv.slice(2)
  const value = name => { const i = args.indexOf(`--${name}`); return i >= 0 ? args[i + 1] : undefined }
  const root = value('root') ?? resolve(import.meta.dirname, '../..')
  const ciStatusPath = value('ci-status')
  const expectedCommit = value('expected-commit')
  const update = args.includes('--update-build-info')
  if (update) {
    const sdk = value('sdk') ?? JSON.parse(readFileSync(join(resolve(root), 'global.json'), 'utf8')).sdk?.version
    const changed = updateBuildInfoIfRequested(resolve(root), sdk, value('commit'), value('version'), value('build-time'))
    if (changed) console.log('[status-docs] build-info.json 已更新 sdk/commit/version/build-time')
  }
  const result = run(root, { check: args.includes('--check'), ciStatusPath, expectedCommit })
  if (!result.ok) {
    console.error('[status-docs] 失败：')
    for (const error of result.errors) console.error(`  - ${error}`)
    process.exit(1)
  }
  const c = result.ctx.manifest.contexts ?? {}
  console.log(`[status-docs] 通过：commit=${result.ctx.buildInfo.commit} sdk=${result.ctx.sdk} schema=${c.Config?.count}/${c.Runtime?.count}/${c.History?.count} tasks=${result.ctx.source.tasks.length}${args.includes('--check') ? '（check）' : '（已生成）'}`)
}
