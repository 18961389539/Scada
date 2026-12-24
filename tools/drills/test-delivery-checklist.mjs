#!/usr/bin/env node
// 16 项交付检查单归档离线校验自测：合法包通过，缺项/无证据/模拟证据/篡改摘要均被阻断。
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { createZip, sha256Hex } from './lib/zip.mjs'
import { verifyDeliveryArchive } from './delivery-archive.mjs'

const root = mkdtempSync(join(tmpdir(), 'scada-checklist-verify-test-'))
const text = value => Buffer.from(String(value), 'utf8')
let serial = 0

function build(options = {}) {
  const phase = options.phase ?? 'fat'
  const env = phase === 'fat' ? 'simulation' : 'site'
  const runId = options.runId ?? `CHK-${phase.toUpperCase()}-TEST-001`
  const entries = new Map()
  const evidence = []
  const items = []
  for (let i = 1; i <= 16; i++) {
    const key = `DC-${String(i).padStart(2, '0')}`
    const status = i === 3 && options.notApplicable ? 'not-applicable' : 'pass'
    const itemEvidence = []
    if (status === 'pass' && !(i === 9 && options.missingEvidence)) {
      const bytes = text(`${key} 证据文件内容（${phase.toUpperCase()}）`)
      const path = `support/evidence/files/${String(i).padStart(6, '0')}-${key}.txt`
      entries.set(path, bytes)
      const row = {
        id: i, caseId: i, kind: i === 2 ? 'automatic-check' : 'note', fileName: `${key}.txt`,
        contentType: 'text/plain', sha256: sha256Hex(bytes), sizeBytes: bytes.length,
        simulated: options.simulated === true && i === 9, summary: `${key} 证据`, sourceRecordId: null,
        recordedBy: i <= 8 ? 'system:automatic' : 'admin', recordedTs: 1767225600000, file: path
      }
      evidence.push(row)
      itemEvidence.push({ ...row })
    }
    items.push({
      id: i, key, sequence: i, category: '测试分类', title: `检查项 ${key}`, method: `${key} 检查方法`,
      expected: `${key} 预期结果`, nature: i <= 8 ? 'automatic' : 'field-test', binding: `test-${i}`, required: true,
      evidenceHint: '证据', commandHint: null, status, actual: status === 'pass' ? `${key} 实际结果` : '',
      note: status === 'not-applicable' ? '测试环境未启用' : '', operator: status === 'pass' ? (i <= 8 ? 'system:automatic' : 'admin') : 'admin',
      executedTs: 1767225600000, evidenceCount: itemEvidence.length, evidence: itemEvidence
    })
  }
  if (options.dropItem) items.pop()
  const counts = {
    total: items.length, passed: items.filter(x => x.status === 'pass').length, failed: 0,
    notExecuted: items.filter(x => x.status === 'not-executed').length,
    notApplicable: items.filter(x => x.status === 'not-applicable').length,
    evidence: evidence.length, signoffs: 2
  }
  const signoffs = [
    { id: 1, runId, signerRole: 'delivery', signerName: '交付工程师', signerIdentity: 'DEL-001', signatureNote: '齐全', signatureSha256: 'a'.repeat(64), recordedBy: 'admin', signedTs: 1767225600001 },
    { id: 2, runId, signerRole: 'customer', signerName: '客户代表', signerIdentity: 'CUS-002', signatureNote: '通过', signatureSha256: 'b'.repeat(64), recordedBy: 'admin', signedTs: 1767225600001 }
  ]
  const scan = Buffer.from('%PDF-1.4 checklist signoff')
  entries.set('support/scan/signoff.pdf', scan)
  const checklist = { templateVersion: 'delivery-checklist-2026.12-v1', run: { id: runId, phase, environment: env, status: 'signed', locked: true }, counts, items }
  const run = {
    id: runId, templateVersion: 'delivery-checklist-2026.12-v1', phase, environment: env, status: 'signed', locked: true,
    title: '交付检查单', note: '', productVersion: 'test', configVersion: 'v1', configContentHash: 'c'.repeat(64),
    planSha256: 'd'.repeat(64), acceptanceReportId: null, signatureHash: 'e'.repeat(64), signedTs: 1767225600001,
    lockedTs: 1767225600002, scanFileName: 'signoff.pdf', scanSha256: sha256Hex(scan), createdBy: 'admin', createdTs: 1767225600000, counts
  }
  const blocks = items.map(item => {
    const ev = item.evidence.length ? item.evidence.map(x => `${x.fileName}（SHA-256 ${x.sha256}）`).join('；') : '—'
    return [`[${item.key}] ${item.title}`, `检查项：${item.title}`, `检查方法：${item.method}`, `预期结果：${item.expected}`,
      `实际结果：${item.actual || '—'}`, `证据文件：${ev}`, `操作者：${item.operator}`, '时间：2026-01-01 00:00:00Z',
      `是否通过：${item.status === 'pass' ? '通过' : '不适用'}`, ...(item.note ? [`备注：${item.note}`] : [])].join('\n')
  }).join('\n\n')
  entries.set('delivery-checklist.txt', text(`交付检查单 ${runId}\n\n${blocks}\n`))
  entries.set('delivery-checklist.json', text(JSON.stringify(checklist, null, 2)))
  entries.set('support/items.json', text(JSON.stringify(items, null, 2)))
  entries.set('support/evidence-index.json', text(JSON.stringify(evidence, null, 2)))
  entries.set('support/signoffs.json', text(JSON.stringify(signoffs, null, 2)))
  entries.set('support/run.json', text(JSON.stringify(run, null, 2)))
  const files = [...entries.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([path, data]) => ({ path, sha256: sha256Hex(data), sizeBytes: data.length }))
  const manifest = {
    archiveType: 'delivery-checklist', schemaVersion: 1, templateVersion: 'delivery-checklist-2026.12-v1', generatedTs: 1767225600003,
    runId, phase, environment: env, status: 'signed', locked: true, signatureHash: 'e'.repeat(64), counts, files
  }
  if (options.dropManifestFile) manifest.files = manifest.files.filter(x => !x.path.includes(options.dropManifestFile))
  const manifestBytes = text(JSON.stringify(manifest, null, 2))
  entries.set('manifest.json', manifestBytes)
  entries.set('manifest.sha256', text(`${sha256Hex(manifestBytes)}  manifest.json\n`))
  let sums = [...entries.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([path, data]) => `${sha256Hex(data)}  ${path}\n`).join('')
  if (options.tamperAfterSeal) { entries.set('delivery-checklist.txt', text('tampered')); sums = [...entries.entries()].filter(([p]) => p !== 'SHA256SUMS.txt').sort(([a], [b]) => a.localeCompare(b)).map(([p, d]) => `${sha256Hex(d)}  ${p}\n`).join('') }
  entries.set('SHA256SUMS.txt', text(sums))
  const zip = createZip([...entries.entries()].map(([name, data]) => ({ name, data })))
  const path = join(root, `fixture-${++serial}.zip`)
  writeFileSync(path, zip)
  return path
}
function check(report, id) { const found = report.checks.find(x => x.id === id); if (!found) throw new Error(`缺少检查项 ${id}`); return found }
function assert(condition, message) { if (!condition) throw new Error(message) }

const tests = []
const test = (name, fn) => tests.push({ name, fn })
test('合法 FAT 检查单归档通过', () => {
  const report = verifyDeliveryArchive(build())
  assert(report.verdict === 'pass', report.problems.join('; '))
  assert(report.checks.some(x => x.id === 'C12'), '未走检查单校验分支')
})
test('合法 SAT 且无模拟证据通过', () => {
  const report = verifyDeliveryArchive(build({ phase: 'sat', notApplicable: true }))
  assert(report.verdict === 'pass', report.problems.join('; '))
})
test('缺少 DC-16 被阻断', () => { const r = verifyDeliveryArchive(build({ dropItem: true })); assert(r.verdict === 'fail' && !check(r, 'C08').ok && !check(r, 'C12').ok, '缺项未被阻断') })
test('通过项缺少证据被阻断', () => { const r = verifyDeliveryArchive(build({ missingEvidence: true })); assert(!check(r, 'C09').ok, '缺证据未被阻断') })
test('SAT 模拟证据被阻断', () => { const r = verifyDeliveryArchive(build({ phase: 'sat', simulated: true })); assert(!check(r, 'C10').ok, '模拟证据未被阻断') })
test('封存后篡改原文被摘要校验阻断', () => { const r = verifyDeliveryArchive(build({ tamperAfterSeal: true })); assert(!check(r, 'C07').ok && r.verdict === 'fail', '篡改未被阻断') })
test('期望运行号或阶段不符被阻断', () => { const r = verifyDeliveryArchive(build(), { expectedRunId: 'CHK-FAT-OTHER', expectedPhase: 'sat' }); assert(!check(r, 'C06').ok, '过滤条件未生效') })

let failed = 0
try {
  for (const item of tests) {
    try { item.fn(); console.log(`ok - ${item.name}`) }
    catch (error) { failed++; console.error(`not ok - ${item.name}: ${error.message}`) }
  }
} finally { rmSync(root, { recursive: true, force: true }) }
if (failed) { console.error(`${failed}/${tests.length} failed`); process.exit(1) }
console.log(`[delivery-checklist] ${tests.length}/${tests.length} 通过`)
