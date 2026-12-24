// 16 项标准交付检查单归档离线校验（由 delivery-archive.mjs 自动分流调用）。
// 只读取已解析的 ZIP 条目 Map，不联网、不访问数据库。
import { sha256Hex } from './lib/zip.mjs'

const META = new Set(['manifest.json', 'manifest.sha256', 'SHA256SUMS.txt'])
const STATUSES = new Set(['pass', 'fail', 'not-executed', 'not-applicable'])
const REQUIRED_TEXT = ['delivery-checklist.txt', 'delivery-checklist.json', 'support/items.json', 'support/evidence-index.json', 'support/signoffs.json', 'support/run.json']
const HEX64 = /^[0-9a-f]{64}$/
const EXPECTED_KEYS = Array.from({ length: 16 }, (_, i) => `DC-${String(i + 1).padStart(2, '0')}`)

function parse(map, name) {
  const bytes = map.get(name)
  if (!bytes) return { ok: false, error: `缺少 ${name}` }
  try { return { ok: true, value: JSON.parse(bytes.toString('utf8')) } }
  catch (error) { return { ok: false, error: `${name} 不是有效 JSON：${error.message}` } }
}
function isHex(value) { return typeof value === 'string' && HEX64.test(value) }
function isObject(value) { return value !== null && typeof value === 'object' && !Array.isArray(value) }

export function verifyChecklistArchiveParts(map, entries, options = {}) {
  const checks = []
  const add = (id, name, ok, detail = '') => checks.push({ id, name, ok: !!ok, detail: String(detail ?? '') })
  const manifestParsed = parse(map, 'manifest.json')
  const manifest = manifestParsed.ok && isObject(manifestParsed.value) ? manifestParsed.value : null
  const checklistParsed = parse(map, 'delivery-checklist.json')
  const checklist = checklistParsed.ok && isObject(checklistParsed.value) ? checklistParsed.value : null
  const runParsed = parse(map, 'support/run.json')
  const run = runParsed.ok && isObject(runParsed.value) ? runParsed.value : null
  const evidenceParsed = parse(map, 'support/evidence-index.json')
  const evidence = evidenceParsed.ok && Array.isArray(evidenceParsed.value) ? evidenceParsed.value : null
  const signoffsParsed = parse(map, 'support/signoffs.json')
  const signoffs = signoffsParsed.ok && Array.isArray(signoffsParsed.value) ? signoffsParsed.value : null
  const items = checklist && Array.isArray(checklist.items) ? checklist.items : null

  // C04 必需文件齐全（关联报告存在时也必须打包）。
  {
    const required = [...REQUIRED_TEXT]
    if (run?.acceptanceReportId) required.push('support/acceptance-report.json')
    const missing = required.filter(name => !map.has(name))
    add('C04', '检查单原文、结构、证据索引与运行文件齐全', missing.length === 0,
      missing.length ? `缺少：${missing.join('、')}` : `必需文件 ${required.length} 个齐全`)
  }

  // C05 SHA256SUMS 覆盖全部条目。
  {
    const issues = []
    const sums = map.get('SHA256SUMS.txt')?.toString('utf8').split(/\r?\n/).filter(Boolean) ?? []
    const recorded = new Map()
    for (const line of sums) {
      const match = /^([0-9a-fA-F]{64}) {2}(.+)$/.exec(line)
      if (!match) { issues.push(`无法解析：${line.slice(0, 60)}`); continue }
      if (recorded.has(match[2])) issues.push(`重复路径 ${match[2]}`)
      recorded.set(match[2], match[1].toLowerCase())
    }
    const expected = entries.map(x => x.name).filter(name => name !== 'SHA256SUMS.txt')
    for (const name of expected) {
      if (!recorded.has(name)) issues.push(`未记录 ${name}`)
      else if (recorded.get(name) !== sha256Hex(map.get(name))) issues.push(`${name} 摘要不一致`)
    }
    for (const name of recorded.keys()) if (!expected.includes(name)) issues.push(`多出 ${name}`)
    add('C05', 'SHA256SUMS.txt 与全部归档条目摘要一致', issues.length === 0,
      issues.slice(0, 10).join('；') || `${sums.length} 条摘要全部一致`)
  }

  // C06 清单标识、阶段、环境与锁定。
  if (!manifest) {
    add('C06', '清单为已签收锁定的交付检查单', false, manifestParsed.ok ? 'manifest 不是对象' : manifestParsed.error)
  } else {
    const issues = []
    const phase = manifest.phase
    const env = phase === 'fat' ? 'simulation' : phase === 'sat' ? 'site' : null
    if (manifest.archiveType !== 'delivery-checklist') issues.push(`archiveType=${manifest.archiveType}`)
    if (manifest.schemaVersion !== 1) issues.push(`schemaVersion=${manifest.schemaVersion}`)
    if (typeof manifest.templateVersion !== 'string' || !manifest.templateVersion) issues.push('templateVersion 为空')
    if (typeof manifest.runId !== 'string' || !manifest.runId.startsWith('CHK-')) issues.push('runId 须以 CHK- 开头')
    if (!env || manifest.environment !== env) issues.push(`phase=${phase} 应为 ${env} 环境`)
    if (manifest.status !== 'signed' || manifest.locked !== true) issues.push('未签收锁定')
    if (!isHex(manifest.signatureHash)) issues.push('signatureHash 无效')
    const expectedRun = String(options.expectedRunId ?? '').trim()
    const expectedPhase = String(options.expectedPhase ?? '').trim().toLowerCase()
    if (expectedRun && manifest.runId !== expectedRun) issues.push(`期望运行 ${expectedRun}，实际 ${manifest.runId}`)
    if (expectedPhase && phase !== expectedPhase) issues.push(`期望阶段 ${expectedPhase}，实际 ${phase}`)
    add('C06', '清单为已签收锁定的交付检查单', issues.length === 0,
      issues.join('；') || `${manifest.runId} / ${phase} / ${env} / ${manifest.signatureHash.slice(0, 12)}…`)
  }

  // C07 manifest.files 逐项一致且无漏登。
  if (!manifest || !Array.isArray(manifest.files)) {
    add('C07', 'manifest.files 摘要、大小与 ZIP 条目一致', false, 'manifest.files 不是数组')
  } else {
    const issues = []
    const listed = new Set()
    for (const row of manifest.files) {
      if (!isObject(row) || typeof row.path !== 'string') { issues.push('存在无效文件条目'); continue }
      if (META.has(row.path)) issues.push(`不应登记元数据 ${row.path}`)
      if (listed.has(row.path)) issues.push(`重复登记 ${row.path}`)
      listed.add(row.path)
      const data = map.get(row.path)
      if (!data) { issues.push(`缺少 ${row.path}`); continue }
      if (row.sha256 !== sha256Hex(data)) issues.push(`${row.path} 摘要不一致`)
      if (row.sizeBytes !== data.length) issues.push(`${row.path} 大小不一致`)
    }
    const unlisted = entries.map(x => x.name).filter(name => !META.has(name) && !listed.has(name))
    if (unlisted.length) issues.push(`未登记：${unlisted.slice(0, 8).join('、')}`)
    add('C07', 'manifest.files 摘要、大小与 ZIP 条目一致', issues.length === 0,
      issues.slice(0, 10).join('；') || `${manifest.files.length} 个登记文件全部一致`)
  }

  // C08 标准 16 项齐全，模板、阶段与计数一致。
  if (!checklist || !items || !run) {
    add('C08', '16 项标准检查齐全且计数一致', false, checklistParsed.error || runParsed.error || 'items 不是数组')
  } else {
    const issues = []
    const keys = items.map(x => x?.key)
    if (keys.length !== 16) issues.push(`应为 16 项，实际 ${keys.length}`)
    for (const key of EXPECTED_KEYS) if (!keys.includes(key)) issues.push(`缺少 ${key}`)
    const counts = {
      total: items.length,
      passed: items.filter(x => x?.status === 'pass').length,
      failed: items.filter(x => x?.status === 'fail').length,
      notExecuted: items.filter(x => x?.status === 'not-executed').length,
      notApplicable: items.filter(x => x?.status === 'not-applicable').length,
      evidence: evidence?.length ?? -1,
      signoffs: signoffs?.length ?? -1
    }
    for (const key of Object.keys(counts)) {
      if (manifest?.counts?.[key] !== counts[key]) issues.push(`manifest.counts.${key}=${manifest?.counts?.[key]}，推导=${counts[key]}`)
      if (checklist.counts?.[key] !== counts[key]) issues.push(`checklist.counts.${key}=${checklist.counts?.[key]}，推导=${counts[key]}`)
      if (run.counts?.[key] !== counts[key]) issues.push(`run.counts.${key}=${run.counts?.[key]}，推导=${counts[key]}`)
    }
    if (checklist.templateVersion !== manifest?.templateVersion) issues.push('模板版本与清单不一致')
    if (run.templateVersion !== manifest?.templateVersion) issues.push('run.json 模板版本与清单不一致')
    add('C08', '16 项标准检查齐全且计数一致', issues.length === 0, issues.slice(0, 12).join('；') || '16 项齐全，计数一致')
  }

  // C09 每项字段、结论与证据约束。
  if (!items || !manifest) {
    add('C09', '每项字段完整且通过/不适用约束成立', false, '缺少 items 或 manifest')
  } else {
    const issues = []
    for (const item of items) {
      const key = item?.key ?? '?'
      for (const field of ['key', 'category', 'title', 'method', 'expected', 'actual', 'note', 'status', 'evidence', 'nature']) {
        if (item?.[field] === undefined || item?.[field] === null) issues.push(`${key} 缺少 ${field}`)
      }
      if (!STATUSES.has(item?.status)) issues.push(`${key} 状态无效 ${item?.status}`)
      if (!Array.isArray(item?.evidence)) issues.push(`${key} evidence 不是数组`)
      if (item?.status === 'pass') {
        if (!String(item.actual ?? '').trim()) issues.push(`${key} 通过但实际结果为空`)
        if (!item.operator) issues.push(`${key} 通过但缺少操作者`)
        if (typeof item.executedTs !== 'number' || item.executedTs <= 0) issues.push(`${key} 通过但缺少时间`)
        if (!Array.isArray(item.evidence) || item.evidence.length === 0) issues.push(`${key} 通过但缺少证据`)
      }
      if (item?.status === 'not-applicable' && !String(item.note ?? '').trim()) issues.push(`${key} 不适用但未填原因`)
      if (item?.status === 'fail') issues.push(`${key} 未通过`)
      if (item?.status === 'not-executed') issues.push(`${key} 未执行`)
      for (const field of ['title', 'method', 'expected', 'actual']) {
        if (typeof item?.[field] !== 'string' || item[field].trim().length === 0) {
          if (!(field === 'actual' && ['not-executed', 'not-applicable'].includes(item?.status))) issues.push(`${key}.${field} 为空`)
        }
      }
    }
    add('C09', '每项包含检查项/方法/预期/实际/证据/操作者/时间/结论且约束成立', issues.length === 0,
      issues.slice(0, 12).join('；') || `${items.length} 项字段完整，无失败或未执行项`)
  }

  // C10 证据索引文件与摘要。
  if (!evidence || !checklist || !items) {
    add('C10', '证据文件存在且摘要一致，SAT 不含模拟证据', false, evidenceParsed.error || '缺少清单结构')
  } else {
    const issues = []
    const ids = new Set()
    for (const row of evidence) {
      if (!isObject(row)) { issues.push('存在无效证据条目'); continue }
      if (ids.has(row.id)) issues.push(`证据编号重复 #${row.id}`)
      ids.add(row.id)
      if (typeof row.file !== 'string' || !row.file.startsWith('support/evidence/files/')) { issues.push(`证据 #${row.id} 路径无效`); continue }
      const data = map.get(row.file)
      if (!data) { issues.push(`证据 #${row.id} 文件缺失`); continue }
      if (sha256Hex(data) !== row.sha256) issues.push(`证据 #${row.id} 摘要不一致`)
      if (row.sizeBytes !== data.length) issues.push(`证据 #${row.id} 大小不一致`)
      if (manifest?.phase === 'sat' && row.simulated === true) issues.push(`证据 #${row.id} 为模拟值`)
    }
    const referenced = new Set(items.flatMap(x => Array.isArray(x?.evidence) ? x.evidence.map(e => e.id) : []))
    for (const id of referenced) if (!ids.has(id)) issues.push(`索引缺少被引用证据 #${id}`)
    for (const id of ids) if (!referenced.has(id)) issues.push(`存在未被检查项引用的证据 #${id}`)
    add('C10', '证据文件存在且摘要一致，SAT 不含模拟证据', issues.length === 0,
      issues.slice(0, 12).join('；') || `证据 ${evidence.length} 份，文件与摘要一致${manifest?.phase === 'sat' ? '，无模拟值' : ''}`)
  }

  // C11 双签认独立、扫描件与运行一致性。
  if (!signoffs || !run || !manifest) {
    add('C11', '双签认独立且纸质扫描件摘要一致', false, signoffsParsed.error || '缺少 run/manifest')
  } else {
    const issues = []
    const delivery = signoffs.filter(x => x?.signerRole === 'delivery')
    const customer = signoffs.filter(x => x?.signerRole === 'customer')
    if (delivery.length !== 1) issues.push(`交付方签认数量 ${delivery.length}`)
    if (customer.length !== 1) issues.push(`客户方签认数量 ${customer.length}`)
    if (delivery.length === 1 && customer.length === 1 && String(delivery[0].signerIdentity).toLowerCase() === String(customer[0].signerIdentity).toLowerCase()) issues.push('双签认身份相同')
    const scans = entries.filter(x => x.name.startsWith('support/scan/'))
    if (scans.length !== 1) issues.push(`扫描件应为 1 个，实际 ${scans.length}`)
    if (!isHex(run.scanSha256)) issues.push('run.scanSha256 无效')
    if (scans.length === 1) {
      if (sha256Hex(scans[0].data) !== run.scanSha256) issues.push('扫描件摘要与 run 不一致')
      if (scans[0].data.length === 0) issues.push('扫描件为空')
    }
    if (run.signatureHash !== manifest.signatureHash) issues.push('run 与 manifest 签名摘要不一致')
    if (run.status !== 'signed' || run.locked !== true) issues.push('run 未签收锁定')
    add('C11', '双签认独立且纸质扫描件摘要一致', issues.length === 0,
      issues.join('；') || '交付方与客户方身份独立，扫描件摘要一致')
  }

  // C12 原文可读、16 项齐全，关联报告已打包。
  {
    const issues = []
    const text = map.get('delivery-checklist.txt')?.toString('utf8') ?? ''
    if (!text.trim()) issues.push('原文为空')
    for (const key of EXPECTED_KEYS) if (!text.includes(`[${key}]`)) issues.push(`原文缺少 ${key}`)
    for (const item of items ?? []) {
      for (const label of ['检查项：', '检查方法：', '预期结果：', '实际结果：', '证据文件：', '操作者：', '时间：', '是否通过：']) {
        if (!text.includes(label)) { issues.push(`原文缺少字段 ${label}`); break }
      }
      if (item?.key) {
        const blockStart = text.indexOf(`[${item.key}]`)
        const next = text.indexOf('\n[DC-', blockStart + 1)
        const block = blockStart >= 0 ? text.slice(blockStart, next > blockStart ? next : undefined) : ''
        for (const value of [item.title, item.method, item.expected, item.actual].filter(v => typeof v === 'string' && v.trim())) {
          if (!block.includes(value)) issues.push(`原文 ${item.key} 缺少内容：${value.slice(0, 24)}`)
        }
      }
    }
    if (run?.acceptanceReportId && !map.has('support/acceptance-report.json')) issues.push('缺少关联验收报告文件')
    add('C12', '纯文本原文完整可读且关联证据已打包', issues.length === 0,
      issues.slice(0, 12).join('；') || '16 项原文与各字段逐项匹配')
  }

  return {
    checks,
    summary: manifest ? {
      runId: manifest.runId ?? null, phase: manifest.phase ?? null, environment: manifest.environment ?? null,
      signatureHash: manifest.signatureHash ?? null, counts: manifest.counts ?? null,
      templateVersion: manifest.templateVersion ?? null
    } : null
  }
}
