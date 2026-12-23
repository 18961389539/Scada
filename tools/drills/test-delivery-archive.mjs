#!/usr/bin/env node
// 交付归档离线校验器的自测：构造符合 B4 格式的归档夹具，并逐项注入篡改/缺失验证阻断。
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { createZip, sha256Hex } from './lib/zip.mjs'
import { verifyDeliveryArchive, REQUIRED_CATEGORIES } from './delivery-archive.mjs'

const root = mkdtempSync(join(tmpdir(), 'scada-archive-verify-test-'))
const text = value => Buffer.from(value, 'utf8')
const CN_COUNT = 8

function buildArchive(options = {}) {
  const phase = options.phase ?? 'sat'
  const prefix = phase === 'fat' ? 'FAT' : 'SAT'
  const environment = options.environment ?? (phase === 'fat' ? 'simulation' : 'site')
  const simulated = options.simulated ?? (phase === 'fat')
  const runId = options.runId ?? `${prefix}-TEST-RUN-001`
  const entries = new Map()
  const extra = []

  const html = label => `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"><title>${label}</title></head><body><h1>${label}</h1><p>七类交付材料测试夹具</p></body></html>`
  entries.set('01-FAT报告.html', text(html('FAT 报告')))
  entries.set('02-SAT报告.html', text(html('SAT 报告')))
  const csv = (headers, row) => '\uFEFF' + headers.join(',') + '\n' + row.join(',') + '\n'
  entries.set('03-测点检查清单.csv', text(csv(['测点编号', '测点名称', '结论'], ['1', 'T1', '通过'])))
  entries.set('04-报警测试记录.csv', text(csv(['规则编号', '键', '结果'], ['1', 'A1', '通过'])))
  entries.set('05-设备通信报告.csv', text(csv(['设备编号', '名称', '结果'], ['1', 'PLC1', '通过'])))
  entries.set('06-系统性能报告.csv', text(csv(['CPU(%)', '内存使用(%)'], ['3.5', '40'])))
  entries.set('07-未解决问题清单.csv', text(csv(['序号', '级别', '状态'], ['1', 'P1', 'verified'])))

  const keys = Array.from({ length: CN_COUNT }, (_, i) => `${prefix}-${String(i + 1).padStart(2, '0')}`)
  const cases = []
  const evidenceIndex = []
  let evidenceId = 0
  for (const key of keys) {
    const realAction = key === 'SAT-04' || key === 'FAT-05'
    const evidence = []
    if (!realAction) {
      evidenceId++
      const fileName = `note-${key}.txt`
      const filePath = `support/evidence/files/${String(evidenceId).padStart(4, '0')}-${fileName}`
      const bytes = text(`演练证据 ${key}：隔离/现场核对记录`)
      entries.set(filePath, bytes)
      const kind = key === 'SAT-01' ? 'acceptance-report' : 'measurement'
      const sourceRecordId = kind === 'acceptance-report' ? `AR-${phase.toUpperCase()}-001` : null
      const row = {
        id: evidenceId, caseId: evidenceId, kind, fileName, contentType: 'text/plain; charset=utf-8',
        sha256: sha256Hex(bytes), sizeBytes: bytes.length, simulated, summary: `${key} 证据`,
        sourceRecordId, recordedBy: 'admin', recordedTs: 1766400000000, file: filePath
      }
      evidenceIndex.push(row)
      evidence.push({ id: row.id, kind: row.kind, fileName: row.fileName, sha256: row.sha256, sizeBytes: row.sizeBytes, simulated: row.simulated, sourceRecordId: row.sourceRecordId })
    }
    cases.push({
      caseKey: key, category: '演练分类', title: `用例 ${key}`, kind: realAction ? 'real-action' : 'readonly',
      expected: '符合预期', status: realAction ? 'not-applicable' : 'pass',
      actual: realAction ? '演练站无现场 PLC，按不适用记录' : '演练站核对通过', note: '', executor: 'admin',
      executedTs: 1766400000000, writeTestId: null, evidence
    })
  }
  entries.set('support/cases.json', text(JSON.stringify(cases, null, 2)))
  entries.set('support/evidence-index.json', text(JSON.stringify(evidenceIndex, null, 2)))
  const findings = [{ id: 1, runId, caseId: null, severity: 'P1', title: '演练问题', description: '记录格式待补充', status: 'verified', owner: '交付工程师', createdBy: 'admin', createdTs: 1, closedBy: 'admin', closedTs: 2, resolutionNote: '已补充' }]
  const retests = [{ id: 1, runId, findingId: 1, attemptNo: 1, result: 'pass', note: '已补充', retestedBy: 'admin', retestedTs: 2 }]
  entries.set('support/findings-retests.json', text(JSON.stringify({ findings, retests }, null, 2)))
  const signoffs = [
    { id: 1, runId, signerRole: 'delivery', signerName: '交付工程师', signerIdentity: 'DELIVERY-001', signatureNote: '同意', signatureSha256: 'a'.repeat(64), recordedBy: 'admin', signedTs: 3 },
    { id: 2, runId, signerRole: 'customer', signerName: '客户代表', signerIdentity: 'CUSTOMER-002', signatureNote: '同意', signatureSha256: 'b'.repeat(64), recordedBy: 'admin', signedTs: 3 }
  ]
  entries.set('support/signoffs.json', text(JSON.stringify(signoffs, null, 2)))
  const plan = {
    run: { id: runId, phase, environment, productVersion: '2026.12', configVersion: 'v1', configContentHash: 'c'.repeat(64), planSha256: 'd'.repeat(64) },
    cases: keys.map(key => ({ key, phase, category: '演练分类', title: `用例 ${key}`, description: '目录定义', kind: (key === 'SAT-04' || key === 'FAT-05') ? 'real-action' : 'readonly', expected: '符合预期' }))
  }
  entries.set('support/plan.json', text(JSON.stringify(plan, null, 2)))
  const scanBuffer = options.scanBuffer ?? Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4])
  entries.set('support/scan/signoff.png', scanBuffer)

  const counts = {
    totalCases: cases.length,
    passed: cases.filter(c => c.status === 'pass').length,
    failed: cases.filter(c => c.status === 'fail').length,
    notExecuted: cases.filter(c => c.status === 'not-executed').length,
    pendingVerification: cases.filter(c => c.status === 'pending-verification').length,
    notApplicable: cases.filter(c => c.status === 'not-applicable').length,
    findings: findings.length,
    openFindings: findings.filter(f => f.status !== 'verified').length,
    evidence: evidenceIndex.length,
    signoffs: signoffs.length
  }
  const run = {
    id: runId, phase, environment, status: 'signed', locked: true, title: '演练验收运行', note: '',
    productVersion: '2026.12', configVersion: 'v1', configContentHash: 'c'.repeat(64), planSha256: 'd'.repeat(64),
    signatureHash: 'e'.repeat(64), signedTs: 1766400000001, lockedTs: 1766400000002, acceptanceReportId: 'AR-TEST-001',
    scanFileName: 'signoff.png', scanSha256: sha256Hex(scanBuffer), createdBy: 'admin', createdTs: 1766400000000,
    counts, readiness: { ready: true, blockers: [] }
  }
  entries.set('support/run.json', text(JSON.stringify(run, null, 2)))
  if (options.beforeManifest) options.beforeManifest(entries, { runId, phase, keys })
  const manifest = {
    schemaVersion: 1, generatedTs: 1766400000000, runId, phase, environment, status: 'signed', locked: true,
    signedTs: 1766400000001, signatureHash: 'e'.repeat(64), productVersion: '2026.12', configVersion: 'v1',
    configContentHash: 'c'.repeat(64), planSha256: 'd'.repeat(64), scanSha256: sha256Hex(scanBuffer), counts,
    categories: REQUIRED_CATEGORIES,
    files: [...entries.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([path, data]) => ({ path, sha256: sha256Hex(data), size: data.length }))
  }
  const manifestBytes = text(JSON.stringify(manifest, null, 2))
  entries.set('manifest.json', manifestBytes)
  entries.set('manifest.sha256', text(`${sha256Hex(manifestBytes)}  manifest.json\n`))
  const sums = [...entries.entries()].filter(([path]) => path !== 'SHA256SUMS.txt')
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([path, data]) => `${sha256Hex(data)}  ${path}\n`).join('')
  entries.set('SHA256SUMS.txt', text(sums))
  if (options.tamper) options.tamper(entries, { extra, runId, phase, manifestSha256: sha256Hex(manifestBytes) })
  const list = [...entries.entries()].map(([name, data]) => ({ name, data })).concat(extra)
  return createZip(list)
}

let counter = 0
function writeFixture(buffer) {
  const path = join(root, `fixture-${++counter}.zip`)
  writeFileSync(path, buffer)
  return path
}
function checkOf(report, id) {
  const found = report.checks.find(item => item.id === id)
  if (!found) throw new Error(`报告缺少检查项 ${id}`)
  return found
}
function assert(condition, message) { if (!condition) throw new Error(message) }
function expectCheck(report, id, ok) {
  const check = checkOf(report, id)
  assert(check.ok === ok, `${id} 期望 ${ok ? '通过' : '失败'}，实际 ${check.ok}：${check.detail}`)
}
function expectFail(report, id) {
  assert(report.verdict === 'fail', '期望整体判定 fail')
  expectCheck(report, id, false)
}

const tests = []
const test = (name, fn) => tests.push({ name, fn })

test('合法 SAT 归档通过全部 17 项检查', () => {
  const report = verifyDeliveryArchive(writeFixture(buildArchive({ phase: 'sat' })))
  if (report.verdict !== 'pass') {
    throw new Error('期望 pass，问题：' + report.problems.join(' | '))
  }
  assert(report.checks.length === 17, `检查项应为 17 个，实际 ${report.checks.length}`)
  assert(report.summary.phase === 'sat' && report.summary.environment === 'site', '摘要应记录 sat/site')
})
test('合法 FAT 归档（模拟值证据）通过', () => {
  const report = verifyDeliveryArchive(writeFixture(buildArchive({ phase: 'fat' })))
  if (report.verdict !== 'pass') throw new Error('期望 pass，问题：' + report.problems.join(' | '))
})
test('期望摘要一致通过，不一致阻断 A02', () => {
  const buffer = buildArchive()
  const path = writeFixture(buffer)
  const good = verifyDeliveryArchive(path, { expectedSha256: sha256Hex(buffer).toUpperCase() })
  if (good.verdict !== 'pass') throw new Error('期望摘要匹配时通过：' + good.problems.join(' | '))
  const bad = verifyDeliveryArchive(path, { expectedSha256: '0'.repeat(64) })
  expectFail(bad, 'A02')
})
test('期望运行号/阶段不一致阻断 A06', () => {
  const path = writeFixture(buildArchive({ runId: 'SAT-REAL-001' }))
  expectFail(verifyDeliveryArchive(path, { expectedRunId: 'SAT-OTHER-001' }), 'A06')
  expectFail(verifyDeliveryArchive(path, { expectedPhase: 'fat' }), 'A06')
})
test('篡改 CSV 内容（未更新摘要）阻断 A07/A08', () => {
  const path = writeFixture(buildArchive({
    tamper: (entries, { extra }) => {
      entries.set('03-测点检查清单.csv', Buffer.concat([entries.get('03-测点检查清单.csv'), text('篡改')]))
    }
  }))
  const report = verifyDeliveryArchive(path)
  expectFail(report, 'A07')
  expectFail(report, 'A08')
})
test('篡改 manifest.json（manifest.sha256 未同步）阻断 A05', () => {
  const path = writeFixture(buildArchive({
    tamper: (entries) => {
      const manifest = JSON.parse(entries.get('manifest.json').toString('utf8'))
      manifest.configVersion = 'v9'
      entries.set('manifest.json', text(JSON.stringify(manifest, null, 2)))
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A05')
})
test('路径穿越条目阻断 A03', () => {
  const path = writeFixture(buildArchive({
    tamper: (entries, { extra }) => { extra.push({ name: '../evil.txt', data: text('escape') }) }
  }))
  expectFail(verifyDeliveryArchive(path), 'A03')
})
test('重复条目阻断 A03', () => {
  const path = writeFixture(buildArchive({
    tamper: (entries, { extra }) => { extra.push({ name: 'support/run.json', data: entries.get('support/run.json') }) }
  }))
  expectFail(verifyDeliveryArchive(path), 'A03')
})
test('缺少 04 报警测试记录阻断 A04', () => {
  const path = writeFixture(buildArchive({ tamper: (entries) => { entries.delete('04-报警测试记录.csv') } }))
  expectFail(verifyDeliveryArchive(path), 'A04')
})
test('SAT 阶段配 simulation 环境阻断 A06', () => {
  const path = writeFixture(buildArchive({ phase: 'sat', environment: 'simulation' }))
  expectFail(verifyDeliveryArchive(path), 'A06')
})
test('SAT 归档出现模拟值证据阻断 A13', () => {
  const path = writeFixture(buildArchive({ phase: 'sat', simulated: true }))
  expectFail(verifyDeliveryArchive(path), 'A13')
})
test('通过用例缺少证据阻断 A11', () => {
  const path = writeFixture(buildArchive({
    beforeManifest: (entries) => {
      const cases = JSON.parse(entries.get('support/cases.json').toString('utf8'))
      cases[0].evidence = []
      entries.set('support/cases.json', text(JSON.stringify(cases, null, 2)))
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A11')
})
test('真实动作用例通过却缺写入测试证据阻断 A11', () => {
  const path = writeFixture(buildArchive({
    beforeManifest: (entries, { phase }) => {
      const key = phase === 'fat' ? 'FAT-05' : 'SAT-04'
      const cases = JSON.parse(entries.get('support/cases.json').toString('utf8'))
      const target = cases.find(c => c.caseKey === key)
      target.status = 'pass'
      target.writeTestId = null
      target.evidence = [{ id: 999, kind: 'note', fileName: 'x.txt', sha256: 'f'.repeat(64), sizeBytes: 1, simulated: false, sourceRecordId: null }]
      entries.set('support/cases.json', text(JSON.stringify(cases, null, 2)))
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A11')
})
test('双签认身份相同阻断 A12', () => {
  const path = writeFixture(buildArchive({
    beforeManifest: (entries, { runId }) => {
      const signoffs = JSON.parse(entries.get('support/signoffs.json').toString('utf8'))
      signoffs[1].signerIdentity = 'delivery-001'
      entries.set('support/signoffs.json', text(JSON.stringify(signoffs, null, 2)))
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A12')
})
test('扫描件字节被篡改阻断 A07/A08/A15', () => {
  const path = writeFixture(buildArchive({
    tamper: (entries) => { entries.set('support/scan/signoff.png', Buffer.from([9, 9, 9, 9])) }
  }))
  const report = verifyDeliveryArchive(path)
  expectFail(report, 'A07')
  expectFail(report, 'A15')
})
test('未闭环 P0 问题阻断 A16', () => {
  const path = writeFixture(buildArchive({
    beforeManifest: (entries, { runId }) => {
      const doc = JSON.parse(entries.get('support/findings-retests.json').toString('utf8'))
      doc.findings = [{ id: 9, runId, severity: 'P0', title: '安全联锁未确认', description: 'P0', status: 'open', owner: '交付', createdBy: 'admin', createdTs: 1 }]
      doc.retests = []
      entries.set('support/findings-retests.json', text(JSON.stringify(doc, null, 2)))
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A16')
})
test('P0 已标记闭环但无复验通过记录阻断 A16', () => {
  const path = writeFixture(buildArchive({
    beforeManifest: (entries, { runId }) => {
      const doc = JSON.parse(entries.get('support/findings-retests.json').toString('utf8'))
      doc.findings = [{ id: 9, runId, severity: 'P0', title: '安全联锁未确认', description: 'P0', status: 'verified', owner: '交付', createdBy: 'admin', createdTs: 1, closedBy: 'admin', closedTs: 2 }]
      doc.retests = [{ id: 1, runId, findingId: 9, attemptNo: 1, result: 'fail', note: '首次失败', retestedBy: 'admin', retestedTs: 2 }]
      entries.set('support/findings-retests.json', text(JSON.stringify(doc, null, 2)))
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A16')
})
test('证据索引文件摘要不一致阻断 A13', () => {
  const path = writeFixture(buildArchive({
    tamper: (entries) => {
      for (const [name, data] of entries) {
        if (name.startsWith('support/evidence/files/')) {
          entries.set(name, Buffer.concat([data, text('!')]))
          break
        }
      }
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A13')
})
test('非 ZIP 文件安全失败并给出 A01', () => {
  const path = writeFixture(text('this is not a zip archive'))
  const report = verifyDeliveryArchive(path)
  expectFail(report, 'A01')
  assert(report.verdict === 'fail', '必须判定 fail')
})
test('不存在的归档路径安全失败', () => {
  const report = verifyDeliveryArchive(join(root, 'missing.zip'))
  expectFail(report, 'A01')
})
test('计数不一致阻断 A17', () => {
  const path = writeFixture(buildArchive({
    tamper: (entries, { manifestSha256 }) => {
      const manifest = JSON.parse(entries.get('manifest.json').toString('utf8'))
      manifest.counts.passed = manifest.counts.passed + 1
      const bytes = text(JSON.stringify(manifest, null, 2))
      entries.set('manifest.json', bytes)
      entries.set('manifest.sha256', text(`${sha256Hex(bytes)}  manifest.json\n`))
      const sums = [...entries.entries()].filter(([name]) => name !== 'SHA256SUMS.txt')
        .sort(([a], [b]) => a.localeCompare(b)).map(([name, data]) => `${sha256Hex(data)}  ${name}\n`).join('')
      entries.set('SHA256SUMS.txt', text(sums))
    }
  }))
  expectFail(verifyDeliveryArchive(path), 'A17')
})

let passed = 0; let failed = 0
try {
  for (const item of tests) {
    try {
      item.fn()
      passed++
      console.log(`[通过] ${item.name}`)
    } catch (error) {
      failed++
      console.error(`[失败] ${item.name}\n       ${error.message}`)
    }
  }
} finally {
  try { rmSync(root, { recursive: true, force: true }) } catch { /* ignore */ }
}
console.log(`\n交付归档离线校验自测：${passed}/${tests.length} 通过${failed ? `，${failed} 失败` : ''}`)
process.exit(failed === 0 ? 0 : 1)
