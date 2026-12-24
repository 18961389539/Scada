#!/usr/bin/env node
// B5 现场演练：FAT/SAT 七类交付归档的离线校验器。
// 只读 ZIP 与内存校验，不落盘、不联网、不启动服务；任何一项不满足即判定 fail。
import { readFileSync, writeFileSync, existsSync } from 'node:fs'
import { pathToFileURL } from 'node:url'
import { readZip, sha256Hex } from './lib/zip.mjs'
import { verifyChecklistArchiveParts } from './delivery-checklist.mjs'

export const REQUIRED_CATEGORIES = [
  '01-FAT报告.html',
  '02-SAT报告.html',
  '03-测点检查清单.csv',
  '04-报警测试记录.csv',
  '05-设备通信报告.csv',
  '06-系统性能报告.csv',
  '07-未解决问题清单.csv'
]

const REQUIRED_FILES = [
  'manifest.json', 'manifest.sha256', 'SHA256SUMS.txt',
  ...REQUIRED_CATEGORIES,
  'support/run.json', 'support/plan.json', 'support/cases.json',
  'support/findings-retests.json', 'support/evidence-index.json', 'support/signoffs.json'
]

const METADATA_FILES = new Set(['manifest.json', 'manifest.sha256', 'SHA256SUMS.txt'])
const REAL_ACTION_KEYS = new Set(['FAT-05', 'SAT-04'])
const HEX64 = /^[0-9a-f]{64}$/

function isHex64(value) { return typeof value === 'string' && HEX64.test(value) }
function isObject(value) { return value !== null && typeof value === 'object' && !Array.isArray(value) }
function parseJsonEntry(map, name) {
  const bytes = map.get(name)
  if (!bytes) return { ok: false, error: `缺少 ${name}` }
  try { return { ok: true, value: JSON.parse(bytes.toString('utf8')) } }
  catch (error) { return { ok: false, error: `${name} 不是有效 JSON：${error.message}` } }
}
function sameArray(left, right) {
  return Array.isArray(left) && Array.isArray(right) && left.length === right.length && left.every((item, i) => item === right[i])
}
function normalizeExpected(value) { return String(value ?? '').trim() }

/**
 * 离线校验交付归档 ZIP。
 * @param {string} archivePath
 * @param {{expectedSha256?: string, expectedRunId?: string, expectedPhase?: string}} [options]
 */
export function verifyDeliveryArchive(archivePath, options = {}) {
  const checks = []
  const add = (id, name, ok, detail = '') => checks.push({ id, name, ok: !!ok, detail: String(detail ?? '') })
  const report = {
    tool: 'scada-delivery-archive-verifier', schemaVersion: 1,
    archive: archivePath, verifiedAt: new Date().toISOString(),
    archiveSha256: '', bytes: 0, verdict: 'fail', checks, problems: [], summary: null
  }
  const finish = () => {
    report.problems = checks.filter(item => !item.ok).map(item => `${item.id} ${item.name}：${item.detail}`)
    report.verdict = report.problems.length === 0 ? 'pass' : 'fail'
    return report
  }

  let file
  try {
    if (!existsSync(archivePath)) throw new Error('归档文件不存在')
    file = readFileSync(archivePath)
  } catch (error) {
    add('A01', '归档可读取且为有效 ZIP', false, error.message)
    return finish()
  }
  report.bytes = file.length
  report.archiveSha256 = sha256Hex(file)

  const expectedSha = normalizeExpected(options.expectedSha256).toLowerCase()
  if (expectedSha && !/^[0-9a-f]{64}$/.test(expectedSha)) {
    add('A02', '归档 SHA-256 与期望值一致', false, '期望摘要不是 64 位十六进制')
  } else {
    add('A02', '归档 SHA-256 与期望值一致', !expectedSha || report.archiveSha256 === expectedSha,
      expectedSha ? (report.archiveSha256 === expectedSha ? `摘要一致 ${report.archiveSha256}` : `期望 ${expectedSha}，实际 ${report.archiveSha256}`) : `未提供期望值，记录实际摘要 ${report.archiveSha256}`)
  }

  let entries
  try {
    entries = readZip(file)
    add('A01', '归档可读取且为有效 ZIP', true, `条目 ${entries.length} 个，共 ${file.length} 字节`)
  } catch (error) {
    add('A01', '归档可读取且为有效 ZIP', false, `ZIP 解析失败：${error.message}`)
    return finish()
  }

  // A03：条目路径安全与去重（拒绝路径穿越、绝对路径、反斜杠、盘符、空条目、重复名）。
  const rawNames = entries.map(item => item.name)
  const badNames = []
  for (const name of rawNames) {
    if (!name) { badNames.push('<空名>'); continue }
    if (name.startsWith('/') || name.startsWith('\\') || /^[A-Za-z]:/.test(name) || name.includes('\\') || name.includes('\0')) { badNames.push(name); continue }
    if (name.endsWith('/')) { badNames.push(name); continue }
    if (name.split('/').some(segment => segment === '..' || segment === '.' || segment === '')) badNames.push(name)
  }
  const seenExact = new Set(); const seenLower = new Set(); const duplicates = []
  for (const name of rawNames) {
    const lower = name.toLowerCase()
    if (seenExact.has(name) || seenLower.has(lower)) duplicates.push(name)
    seenExact.add(name); seenLower.add(lower)
  }
  const safetyProblems = []
  if (badNames.length) safetyProblems.push(`非法路径：${[...new Set(badNames)].slice(0, 8).join('、')}`)
  if (duplicates.length) safetyProblems.push(`重复条目：${[...new Set(duplicates)].slice(0, 8).join('、')}`)
  add('A03', 'ZIP 条目路径安全且无重复', safetyProblems.length === 0, safetyProblems.join('；') || `全部 ${entries.length} 个条目路径安全`)

  const map = new Map()
  for (const entry of entries) if (!map.has(entry.name)) map.set(entry.name, entry.data)

  // 16 项标准交付检查单使用同一离线入口；按 manifest.archiveType 分流，公共的 ZIP 安全与摘要检查复用。
  const headerParsed = parseJsonEntry(map, 'manifest.json')
  if (headerParsed.ok && isObject(headerParsed.value) && headerParsed.value.archiveType === 'delivery-checklist') {
    const checklist = verifyChecklistArchiveParts(map, entries, options)
    checks.push(...checklist.checks)
    report.summary = checklist.summary
    return finish()
  }

  // A04：必需文件齐全。
  const missing = REQUIRED_FILES.filter(name => !map.has(name))
  add('A04', '七类交付材料与元数据文件齐全', missing.length === 0, missing.length ? `缺少：${missing.join('、')}` : `必需文件 ${REQUIRED_FILES.length} 个齐全`)

  // A05：manifest.sha256 与 manifest.json 摘要一致。
  let manifest = null
  const manifestBytes = map.get('manifest.json')
  const manifestShaBytes = map.get('manifest.sha256')
  if (!manifestBytes || !manifestShaBytes) {
    add('A05', 'manifest.sha256 与 manifest.json 摘要一致', false, '缺少 manifest.json 或 manifest.sha256')
  } else {
    const actual = sha256Hex(manifestBytes)
    const declared = manifestShaBytes.toString('utf8').trim().split(/\s+/)
    const ok = declared.length >= 2 && declared[0].toLowerCase() === actual && declared[1] === 'manifest.json'
    add('A05', 'manifest.sha256 与 manifest.json 摘要一致', ok,
      ok ? `manifest.json 摘要 ${actual}` : `声明 ${declared.join(' ')}，实际 ${actual} manifest.json`)
  }
  const manifestParsed = parseJsonEntry(map, 'manifest.json')
  if (manifestParsed.ok && isObject(manifestParsed.value)) manifest = manifestParsed.value
  report.summary = manifest ? {
    runId: manifest.runId ?? null, phase: manifest.phase ?? null, environment: manifest.environment ?? null,
    signatureHash: manifest.signatureHash ?? null, productVersion: manifest.productVersion ?? null,
    configVersion: manifest.configVersion ?? null, counts: manifest.counts ?? null, scanSha256: manifest.scanSha256 ?? null
  } : null

  // A06：清单标识、阶段、环境、锁定与期望值。
  if (!manifest) {
    add('A06', '清单标识、阶段、环境与锁定状态正确', false, manifestParsed.ok ? 'manifest.json 不是对象' : manifestParsed.error)
  } else {
    const issues = []
    const phase = manifest.phase
    const expectedEnv = phase === 'fat' ? 'simulation' : phase === 'sat' ? 'site' : null
    if (manifest.schemaVersion !== 1) issues.push(`schemaVersion=${manifest.schemaVersion}`)
    if (typeof manifest.runId !== 'string' || !manifest.runId.trim()) issues.push('runId 为空')
    if (phase !== 'fat' && phase !== 'sat') issues.push(`phase=${phase}`)
    if (!expectedEnv || manifest.environment !== expectedEnv) issues.push(`phase=${phase} 应为 ${expectedEnv} 环境（实际 ${manifest.environment}）`)
    if (manifest.status !== 'signed') issues.push(`status=${manifest.status}`)
    if (manifest.locked !== true) issues.push('locked 不为 true')
    if (typeof manifest.signedTs !== 'number' || manifest.signedTs <= 0) issues.push('signedTs 无效')
    if (!isHex64(manifest.signatureHash)) issues.push('signatureHash 不是 64 位十六进制')
    if (typeof manifest.productVersion !== 'string' || !manifest.productVersion) issues.push('productVersion 为空')
    if (typeof manifest.configVersion !== 'string' || !manifest.configVersion) issues.push('configVersion 为空')
    if (typeof manifest.planSha256 !== 'string' || !manifest.planSha256) issues.push('planSha256 为空')
    if (typeof manifest.configContentHash !== 'string') issues.push('configContentHash 缺失')
    if (!sameArray(manifest.categories, REQUIRED_CATEGORIES)) issues.push('categories 与七类交付材料不一致')
    const expectedRunId = normalizeExpected(options.expectedRunId)
    if (expectedRunId && manifest.runId !== expectedRunId) issues.push(`期望运行 ${expectedRunId}，实际 ${manifest.runId}`)
    const expectedPhase = normalizeExpected(options.expectedPhase).toLowerCase()
    if (expectedPhase && phase !== expectedPhase) issues.push(`期望阶段 ${expectedPhase}，实际 ${phase}`)
    add('A06', '清单标识、阶段、环境与锁定状态正确', issues.length === 0, issues.join('；') || `运行 ${manifest.runId} / ${phase} / ${manifest.environment} 已签收锁定`)
  }

  // A07：manifest.files 逐文件摘要/大小一致且无未登记文件。
  if (!manifest || !Array.isArray(manifest.files)) {
    add('A07', 'manifest.files 摘要、大小与 ZIP 条目一致且无未登记文件', false, manifest ? 'manifest.files 不是数组' : '缺少有效 manifest.json')
  } else {
    const issues = []
    const listed = new Set()
    for (const row of manifest.files) {
      if (!isObject(row) || typeof row.path !== 'string') { issues.push('files 存在无效条目'); continue }
      if (METADATA_FILES.has(row.path)) issues.push(`files 不应列出元数据 ${row.path}`)
      if (listed.has(row.path)) issues.push(`files 重复列出 ${row.path}`)
      listed.add(row.path)
      const data = map.get(row.path)
      if (!data) { issues.push(`缺少条目 ${row.path}`); continue }
      const actualSha = sha256Hex(data)
      if (row.sha256 !== actualSha) issues.push(`${row.path} 摘要不一致`)
      if (row.size !== data.length) issues.push(`${row.path} 大小不一致（清单 ${row.size}，实际 ${data.length}）`)
    }
    const expectedNames = entries.map(item => item.name).filter(name => !METADATA_FILES.has(name))
    const unlisted = [...new Set(expectedNames)].filter(name => !listed.has(name))
    if (unlisted.length) issues.push(`未登记文件：${unlisted.slice(0, 8).join('、')}`)
    add('A07', 'manifest.files 摘要、大小与 ZIP 条目一致且无未登记文件', issues.length === 0,
      issues.slice(0, 12).join('；') || `${manifest.files.length} 个登记文件全部一致`)
  }

  // A08：SHA256SUMS.txt 覆盖除自身外的全部条目且摘要一致。
  const sumsBytes = map.get('SHA256SUMS.txt')
  if (!sumsBytes) {
    add('A08', 'SHA256SUMS.txt 与全部 ZIP 条目摘要一致', false, '缺少 SHA256SUMS.txt')
  } else {
    const issues = []
    const lines = sumsBytes.toString('utf8').split(/\r?\n/).filter(line => line.trim().length > 0)
    const recorded = new Map()
    for (const line of lines) {
      const match = /^([0-9a-fA-F]{64}) {2}(.+)$/.exec(line)
      if (!match) { issues.push(`无法解析行：${line.slice(0, 80)}`); continue }
      const path = match[2]
      if (recorded.has(path)) issues.push(`重复路径 ${path}`)
      recorded.set(path, match[1].toLowerCase())
    }
    const expectedNames = entries.map(item => item.name).filter(name => name !== 'SHA256SUMS.txt')
    for (const name of expectedNames) {
      if (!recorded.has(name)) { issues.push(`未记录 ${name}`); continue }
      const data = map.get(name)
      if (data && recorded.get(name) !== sha256Hex(data)) issues.push(`${name} 摘要不一致`)
    }
    for (const path of recorded.keys()) if (!expectedNames.includes(path)) issues.push(`多出条目 ${path}`)
    add('A08', 'SHA256SUMS.txt 与全部 ZIP 条目摘要一致', issues.length === 0,
      issues.slice(0, 12).join('；') || `${lines.length} 条摘要全部一致`)
  }

  // A09：七类材料内容非空且形态正确。
  {
    const issues = []
    for (const name of REQUIRED_CATEGORIES) {
      const data = map.get(name)
      if (!data) { issues.push(`${name} 缺失`); continue }
      if (data.length === 0) { issues.push(`${name} 为空`); continue }
      const text = data.toString('utf8')
      if (name.endsWith('.html')) {
        if (!/<html[\s>]/i.test(text) || !/<\/html>/i.test(text)) issues.push(`${name} 不是完整 HTML`)
      } else if (name.endsWith('.csv')) {
        const normalized = text.replace(/^\uFEFF/, '')
        if (!normalized.includes('\n') || normalized.trim().length < 10) issues.push(`${name} 不是有效 CSV`)
      }
    }
    add('A09', '七类交付材料内容非空且形态正确', issues.length === 0, issues.join('；') || 'FAT/SAT 报告为 HTML，其余五类为 CSV')

  }

  const runParsed = parseJsonEntry(map, 'support/run.json')
  const planParsed = parseJsonEntry(map, 'support/plan.json')
  const casesParsed = parseJsonEntry(map, 'support/cases.json')
  const findingsParsed = parseJsonEntry(map, 'support/findings-retests.json')
  const evidenceParsed = parseJsonEntry(map, 'support/evidence-index.json')
  const signoffsParsed = parseJsonEntry(map, 'support/signoffs.json')

  const run = runParsed.ok && isObject(runParsed.value) ? runParsed.value : null
  const plan = planParsed.ok && isObject(planParsed.value) ? planParsed.value : null
  const cases = casesParsed.ok && Array.isArray(casesParsed.value) ? casesParsed.value : null
  const findingsDoc = findingsParsed.ok && isObject(findingsParsed.value) ? findingsParsed.value : null
  const evidenceIndex = evidenceParsed.ok && Array.isArray(evidenceParsed.value) ? evidenceParsed.value : null
  const signoffs = signoffsParsed.ok && Array.isArray(signoffsParsed.value) ? signoffsParsed.value : null

  // A10：support/run.json 与清单一致。
  if (!manifest || !run) {
    add('A10', 'support/run.json 与清单一致', false, run ? '缺少有效 manifest.json' : runParsed.error)
  } else {
    const issues = []
    for (const field of ['id', 'phase', 'environment', 'status', 'locked', 'signatureHash', 'productVersion', 'configVersion', 'configContentHash', 'planSha256', 'scanSha256']) {
      const runField = field === 'id' ? run.id : run[field]
      const manifestField = field === 'id' ? manifest.runId : manifest[field]
      if (runField !== manifestField) issues.push(`${field} 不一致`)
    }
    if (isObject(run.counts) && isObject(manifest.counts) && JSON.stringify(run.counts) !== JSON.stringify(manifest.counts)) issues.push('counts 不一致')
    if (!isObject(run.readiness) || run.readiness.ready !== true) issues.push('run.readiness 未就绪')
    if (isObject(run.readiness) && Array.isArray(run.readiness.blockers) && run.readiness.blockers.length > 0) issues.push(`run 仍存在阻塞项：${run.readiness.blockers.join('；')}`)
    add('A10', 'support/run.json 与清单一致', issues.length === 0, issues.join('；') || `运行 ${run.id} 字段一致且就绪`)
  }

  // A14：support/plan.json 与阶段用例目录一致（先于 A11 计算期望用例键）。
  let expectedKeys = null
  let planCaseKinds = new Map()
  if (!manifest || !plan) {
    add('A14', 'support/plan.json 与阶段用例目录一致', false, plan ? '缺少有效 manifest.json' : planParsed.error)
  } else {
    const issues = []
    if (!isObject(plan.run)) issues.push('plan.run 缺失')
    else {
      for (const field of ['id', 'phase', 'environment', 'productVersion', 'configVersion', 'configContentHash', 'planSha256']) {
        const expected = field === 'id' ? manifest.runId : manifest[field]
        const planValue = field === 'id' ? plan.run.id : plan.run[field]
        if (planValue !== expected) issues.push(`plan.run.${field} 不一致`)
      }
    }
    if (!Array.isArray(plan.cases) || plan.cases.length !== 8) issues.push('plan.cases 应为 8 条')
    else {
      const prefix = manifest.phase === 'fat' ? 'FAT' : 'SAT'
      expectedKeys = Array.from({ length: 8 }, (_, i) => `${prefix}-${String(i + 1).padStart(2, '0')}`)
      const keys = plan.cases.map(item => item?.key)
      if (!sameArray(keys, expectedKeys)) issues.push(`plan.cases 键不符合 ${prefix}-01..08`)
      if (plan.cases.some(item => item?.phase !== manifest.phase)) issues.push('plan.cases 存在跨阶段用例')
      for (const item of plan.cases) if (typeof item?.key === 'string') planCaseKinds.set(item.key, item.kind)
    }
    add('A14', 'support/plan.json 与阶段用例目录一致', issues.length === 0, issues.join('；') || `阶段 ${manifest.phase} 的 8 条用例与清单一致`)
  }

  // A11：用例全部通过/不适用，证据齐全且真实动作关联写入测试。
  let casePassed = null, caseNotApplicable = null
  if (!manifest || !cases) {
    add('A11', '用例全部通过/不适用且证据齐全（真实动作需写入测试证据）', false, cases ? '缺少有效 manifest.json' : casesParsed.error)
  } else {
    const issues = []
    const prefix = manifest.phase === 'fat' ? 'FAT' : 'SAT'
    const keys = expectedKeys ?? Array.from({ length: 8 }, (_, i) => `${prefix}-${String(i + 1).padStart(2, '0')}`)
    const actualKeys = cases.map(item => item?.caseKey)
    if (cases.length !== 8 || !sameArray(actualKeys, keys)) issues.push(`用例集合应为 ${prefix}-01..08（实际 ${actualKeys.join(',')}）`)
    casePassed = 0; caseNotApplicable = 0
    for (const item of cases) {
      if (!isObject(item)) { issues.push('用例条目无效'); continue }
      const evidence = Array.isArray(item.evidence) ? item.evidence : []
      if (item.status === 'pass') {
        casePassed++
        if (evidence.length === 0) issues.push(`用例 ${item.caseKey} 通过但缺少证据`)
        const kind = planCaseKinds.get(item.caseKey) ?? (REAL_ACTION_KEYS.has(item.caseKey) ? 'real-action' : 'readonly')
        if (kind === 'real-action') {
          const writeEvidence = evidence.some(e => e?.kind === 'write-test' && typeof e?.sourceRecordId === 'string' && e.sourceRecordId.trim().length > 0)
          if (!writeEvidence) issues.push(`真实动作用例 ${item.caseKey} 缺少写入测试证据`)
          if (typeof item.writeTestId !== 'string' || !item.writeTestId.trim()) issues.push(`真实动作用例 ${item.caseKey} 未关联 writeTestId`)
        }
      } else if (item.status === 'not-applicable') {
        caseNotApplicable++
      } else {
        issues.push(`用例 ${item.caseKey} 状态为 ${item.status}，不能作为已签收归档`)
      }
    }
    add('A11', '用例全部通过/不适用且证据齐全（真实动作需写入测试证据）', issues.length === 0,
      issues.slice(0, 12).join('；') || `通过 ${casePassed}、不适用 ${caseNotApplicable}，证据齐全`)
  }

  // A12：双签认为两名不同身份人员。
  if (!signoffs) {
    add('A12', '双签任由两名独立不同身份人员签署', false, signoffsParsed.error)
  } else {
    const issues = []
    const delivery = signoffs.filter(item => item?.signerRole === 'delivery')
    const customer = signoffs.filter(item => item?.signerRole === 'customer')
    if (delivery.length !== 1) issues.push(`delivery 签认数量 ${delivery.length}`)
    if (customer.length !== 1) issues.push(`customer 签认数量 ${customer.length}`)
    for (const item of signoffs) {
      if (!isObject(item)) { issues.push('签认条目无效'); continue }
      if (!['delivery', 'customer'].includes(item.signerRole)) issues.push(`未知签认角色 ${item.signerRole}`)
      for (const field of ['signerName', 'signerIdentity', 'signatureNote', 'signatureSha256']) {
        if (typeof item[field] !== 'string' || !item[field].trim()) issues.push(`${item.signerRole ?? '签认'}.${field} 为空`)
      }
    }
    if (delivery.length === 1 && customer.length === 1
      && delivery[0].signerIdentity?.trim().toLowerCase() === customer[0].signerIdentity?.trim().toLowerCase()) {
      issues.push('交付方与客户方签认身份相同')
    }
    add('A12', '双签任由两名独立不同身份人员签署', issues.length === 0,
      issues.join('；') || `交付方 ${delivery[0].signerName} / 客户方 ${customer[0].signerName}，身份互相独立`)
  }

  // A13：证据索引文件存在、摘要一致；SAT 不得含模拟值证据。
  if (!evidenceIndex || !manifest) {
    add('A13', '证据索引文件存在且摘要一致，SAT 无模拟值证据', false, evidenceIndex ? '缺少有效 manifest.json' : evidenceParsed.error)
  } else {
    const issues = []
    const ids = new Set()
    let simulatedCount = 0
    for (const row of evidenceIndex) {
      if (!isObject(row)) { issues.push('证据索引存在无效条目'); continue }
      if (ids.has(row.id)) issues.push(`证据编号重复 ${row.id}`)
      ids.add(row.id)
      if (typeof row.file !== 'string' || !row.file.startsWith('support/evidence/files/')) { issues.push(`证据 #${row.id} 缺少文件路径`); continue }
      const data = map.get(row.file)
      if (!data) { issues.push(`证据 #${row.id} 文件缺失 ${row.file}`); continue }
      if (sha256Hex(data) !== row.sha256) issues.push(`证据 #${row.id} 摘要不一致`)
      if (typeof row.sizeBytes === 'number' && data.length !== row.sizeBytes) issues.push(`证据 #${row.id} 大小不一致`)
      if (manifest.phase === 'sat' && row.simulated === true) { simulatedCount++; issues.push(`证据 #${row.id} 标记为模拟值`) }
      if (row.kind === 'write-test' && (typeof row.sourceRecordId !== 'string' || !row.sourceRecordId.trim())) issues.push(`写入测试证据 #${row.id} 缺少 sourceRecordId`)
    }
    const referenced = new Set()
    if (cases) for (const item of cases) for (const ev of (Array.isArray(item?.evidence) ? item.evidence : [])) referenced.add(ev?.id)
    for (const id of referenced) if (!ids.has(id)) issues.push(`evidence-index 缺少被引用的证据 #${id}`)
    for (const id of ids) if (!referenced.has(id)) issues.push(`evidence-index 包含未被用例引用的证据 #${id}`)
    add('A13', '证据索引文件存在且摘要一致，SAT 无模拟值证据', issues.length === 0,
      issues.slice(0, 12).join('；') || `证据 ${evidenceIndex.length} 条文件齐全、摘要一致${manifest.phase === 'sat' ? '，无模拟值' : ''}`)
  }

  // A15：纸质签认扫描件存在且摘要一致。
  if (!manifest) {
    add('A15', '纸质签认扫描件存在且摘要一致', false, '缺少有效 manifest.json')
  } else {
    const issues = []
    if (!isHex64(manifest.scanSha256)) issues.push('scanSha256 无效')
    const scans = entries.filter(item => item.name.startsWith('support/scan/'))
    if (scans.length !== 1) issues.push(`应为 1 个扫描件（实际 ${scans.length} 个）`)
    if (scans.length === 1) {
      if (sha256Hex(scans[0].data) !== manifest.scanSha256) issues.push('扫描件摘要与清单不一致')
      if (scans[0].data.length === 0) issues.push('扫描件为空')
    }
    if (run && run.scanSha256 !== manifest.scanSha256) issues.push('run.json 的 scanSha256 不一致')
    add('A15', '纸质签认扫描件存在且摘要一致', issues.length === 0, issues.join('；') || `扫描件 ${scans[0]?.name ?? ''} 摘要一致`)

  }

  // A16：问题闭环，P0 必须有复验通过记录。
  if (!findingsDoc) {
    add('A16', '问题全部闭环且 P0 存在复验通过记录', false, findingsParsed.error)
  } else {
    const issues = []
    const findings = Array.isArray(findingsDoc.findings) ? findingsDoc.findings : null
    const retests = Array.isArray(findingsDoc.retests) ? findingsDoc.retests : null
    if (!findings || !retests) issues.push('findings-retests.json 结构不完整')
    if (findings) {
      for (const finding of findings) {
        if (!['P0', 'P1', 'P2'].includes(finding?.severity)) issues.push(`问题 #${finding?.id} 级别无效`)
        if (finding?.status !== 'verified') issues.push(`问题 #${finding?.id} 未闭环（${finding?.status}）`)
        if (finding?.severity === 'P0' && finding?.status === 'verified') {
          if (!retests?.some(r => r?.findingId === finding.id && r?.result === 'pass')) issues.push(`P0 问题 #${finding.id} 缺少复验通过记录`)
        }
      }
    }
    add('A16', '问题全部闭环且 P0 存在复验通过记录', issues.length === 0,
      issues.slice(0, 12).join('；') || `问题 ${findings?.length ?? 0} 条全部闭环${(findings ?? []).some(f => f.severity === 'P0') ? '，P0 均已复验通过' : ''}`)
  }

  // A17：计数在 manifest / run / 用例 / 证据 / 问题 / 签认间一致。
  if (!manifest || !isObject(manifest.counts) || !run || !isObject(run.counts) || !cases || !evidenceIndex || !findingsDoc || !signoffs) {
    add('A17', '计数在清单、运行与用例/证据/问题/签认间一致', false, '前置数据不完整，无法核对计数')
  } else {
    const issues = []
    const findings = Array.isArray(findingsDoc.findings) ? findingsDoc.findings : []
    const derived = {
      totalCases: cases.length,
      passed: cases.filter(c => c?.status === 'pass').length,
      failed: cases.filter(c => c?.status === 'fail').length,
      notExecuted: cases.filter(c => c?.status === 'not-executed').length,
      pendingVerification: cases.filter(c => c?.status === 'pending-verification').length,
      notApplicable: cases.filter(c => c?.status === 'not-applicable').length,
      findings: findings.length,
      openFindings: findings.filter(f => f?.status !== 'verified').length,
      evidence: evidenceIndex.length,
      signoffs: signoffs.length
    }
    for (const key of Object.keys(derived)) {
      if (manifest.counts[key] !== derived[key]) issues.push(`manifest.counts.${key}=${manifest.counts[key]}，推导=${derived[key]}`)
      if (run.counts[key] !== derived[key]) issues.push(`run.counts.${key}=${run.counts[key]}，推导=${derived[key]}`)
    }
    add('A17', '计数在清单、运行与用例/证据/问题/签认间一致', issues.length === 0, issues.slice(0, 12).join('；') || '十项计数全部一致')
  }

  return finish()
}

export function formatArchiveReport(report) {
  const lines = []
  lines.push(`Scada 交付归档离线校验：${report.verdict === 'pass' ? 'PASS（通过）' : 'FAIL（不通过）'}`)
  lines.push(`归档    ：${report.archive}`)
  lines.push(`SHA-256 ：${report.archiveSha256 || '-'}（${report.bytes} 字节）`)
  if (report.summary) {
    lines.push(`运行    ：${report.summary.runId ?? '-'} / ${report.summary.phase ?? '-'} / ${report.summary.environment ?? '-'}`)
    lines.push(`签名摘要：${report.summary.signatureHash ?? '-'}`)
  }
  for (const check of report.checks) lines.push(`[${check.ok ? '通过' : '失败'}] ${check.id} ${check.name} — ${check.detail}`)
  if (report.problems.length) {
    lines.push('')
    lines.push(`共 ${report.problems.length} 项阻断：`)
    for (const problem of report.problems) lines.push(`  - ${problem}`)
  }
  return lines.join('\n')
}

function runCli() {
  const args = process.argv.slice(2)
  let archive = null
  const options = {}
  for (let i = 0; i < args.length; i++) {
    const arg = args[i]
    if (arg === '--expected-sha256') options.expectedSha256 = args[++i]
    else if (arg === '--expected-run-id') options.expectedRunId = args[++i]
    else if (arg === '--expected-phase') options.expectedPhase = args[++i]
    else if (arg === '--report') options.report = args[++i]
    else if (!arg.startsWith('--') && !archive) archive = arg
    else { console.error(`无法识别的参数：${arg}`); process.exit(2) }
  }
  if (!archive) {
    console.error('用法：node delivery-archive.mjs <archive.zip> [--expected-sha256 <hex>] [--expected-run-id <id>] [--expected-phase fat|sat] [--report <结果.json>]')
    process.exit(2)
  }
  const report = verifyDeliveryArchive(archive, options)
  console.log(formatArchiveReport(report))
  if (options.report) writeFileSync(options.report, JSON.stringify(report, null, 2) + '\n', 'utf8')
  process.exit(report.verdict === 'pass' ? 0 : 1)
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) runCli()
