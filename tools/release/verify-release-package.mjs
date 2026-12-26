#!/usr/bin/env node
// 发布包离线校验：目录或 ZIP 均可，逐项核验发布者签名、版本/构建提交号、统一构建信息、
// 发布说明、迁移报告、CycloneDX/SPDX SBOM、依赖清单、逐文件 SHA-256、两面校验清单与归档摘要。
import { constants, createPublicKey, createHash, verify } from 'node:crypto'
import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { basename, join, relative, resolve } from 'node:path'
import { readZip } from '../drills/lib/zip.mjs'
import { loadTrustPolicy, verifyTrust, auditEntry, appendAudit, sha256 as trustSha256 } from './runtime-trust.mjs'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const targetArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!targetArg) {
  throw new Error('Usage: node verify-release-package.mjs <package-dir-or-zip> [--public-key <pem>] [--require-signature] [--trust-policy <json>] [--installed-version <v>] [--current-runtime-version <v>] [--installed-by <name>] [--source <text>] [--audit <jsonl>] [--require-trust] [--product <name>] [--version <v>] [--commit <sha>] [--sidecar <sha256>] [--report <json>]')
}
const target = resolve(targetArg)
const publicKeyPath = option('public-key')
const requireSignature = args.includes('--require-signature') || !!publicKeyPath
const metadata = new Set(['release-manifest.json', 'release-manifest.sig', 'SHA256SUMS.txt', 'checksums.txt'])
const sha256 = data => createHash('sha256').update(data).digest('hex')
const checks = []
const check = (id, name, ok, detail = '') => checks.push({ id, name, ok: !!ok, detail: String(detail) })

let entries
try {
  if (!existsSync(target)) throw new Error('目标不存在')
  if (target.toLowerCase().endsWith('.zip')) {
    const bytes = readFileSync(target)
    entries = readZip(bytes, { maxEntryBytes: 1024 * 1024 * 1024, maxTotalBytes: 3 * 1024 * 1024 * 1024 })
      .map(item => ({ name: item.name.replaceAll('\\', '/'), data: item.data }))
      .filter(item => !(item.name.endsWith('/') && item.data.length === 0))
  } else {
    if (!readdirSync(target, { withFileTypes: true }).some(item => item.isFile())) throw new Error('目录为空')
    function walk(directory) {
      const results = []
      for (const item of readdirSync(directory, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
        const path = join(directory, item.name)
        if (item.isSymbolicLink()) throw new Error(`发布包不允许包含符号链接：${path}`)
        if (item.isDirectory()) results.push(...walk(path))
        else results.push({ name: relative(target, path).replaceAll('\\', '/'), data: readFileSync(path) })
      }
      return results
    }
    entries = walk(target)
  }
  check('R01', '发布包可读取且路径安全', true, `${entries.length} 个文件`)
} catch (error) {
  check('R01', '发布包可读取且路径安全', false, error.message)
}

const map = new Map()
let manifest = null
if (entries) {
  const badPaths = entries
    .map(item => item.name)
    .filter(name => !name || name.startsWith('/') || name.includes('\\') || /^[A-Za-z]:/.test(name) || name.split('/').some(part => part === '..' || part === '.' || part === ''))
  check('R02', '无非法路径与重复条目', badPaths.length === 0 && entries.length === new Set(entries.map(item => item.name)).size,
    badPaths.length ? `非法路径：${badPaths.slice(0, 5).join('、')}` : '全部条目路径安全')
  for (const entry of entries) if (!map.has(entry.name)) map.set(entry.name, entry.data)
  const requiredMetadata = [
    'release-manifest.json', 'SHA256SUMS.txt', 'checksums.txt', 'dependencies.json',
    'sbom.cdx.json', 'sbom.spdx.json', 'build-info.json', 'release-notes.md', 'migration-report.json'
  ]
  const missing = requiredMetadata.filter(name => !map.has(name))
  check('R03', '统一构建信息、发布说明、校验和、依赖清单与双格式 SBOM 齐全', missing.length === 0,
    missing.length ? `缺少：${missing.join('、')}` : `${requiredMetadata.length} 项元数据齐全`)
  try { manifest = JSON.parse(map.get('release-manifest.json').toString('utf8')) }
  catch (error) { check('R04', 'release-manifest.json 可解析', false, error.message) }
}

if (manifest) {
  const issues = []
  if (manifest.format !== 1) issues.push(`format=${manifest.format}`)
  if (!manifest.product || typeof manifest.product !== 'string') issues.push('product 缺失')
  if (!manifest.version || typeof manifest.version !== 'string') issues.push('version 缺失')
  if (!manifest.commit || !/^[0-9a-f]{40}$/i.test(manifest.commit)) issues.push('commit 不是 40 位提交号')
  if (manifest.revision !== manifest.commit) issues.push('revision 与 commit 不一致')
  if (manifest.algorithm !== 'SHA256') issues.push(`algorithm=${manifest.algorithm}`)
  if (manifest.dependenciesFile !== 'dependencies.json' || !Array.isArray(manifest.dependencies)) issues.push('dependencies 缺失')
  if (!manifest.sbom || manifest.sbom.file !== 'sbom.cdx.json' || manifest.sbom.sha256 !== sha256(map.get('sbom.cdx.json') ?? Buffer.alloc(0))) issues.push('sbom 引用或摘要不一致')
  if (manifest.sbomSpdx && (manifest.sbomSpdx.file !== 'sbom.spdx.json' || manifest.sbomSpdx.sha256 !== sha256(map.get('sbom.spdx.json') ?? Buffer.alloc(0)))) issues.push('SPDX SBOM 引用或摘要不一致')
  let buildInfo = null
  try { buildInfo = JSON.parse(map.get('build-info.json')?.toString('utf8') ?? '') }
  catch (error) { issues.push(`build-info.json 无法解析：${error.message}`) }
  if (buildInfo) {
    if (buildInfo.product !== 'Scada') issues.push(`build-info.product=${buildInfo.product}`)
    if (buildInfo.version !== manifest.version) issues.push(`build-info.version=${buildInfo.version}，manifest.version=${manifest.version}`)
    if (!manifest.commit.toLowerCase().startsWith(String(buildInfo.commit ?? '').toLowerCase())) {
      issues.push(`build-info.commit=${buildInfo.commit} 与 manifest.commit=${manifest.commit} 不一致`)
    }
    if (Number.isNaN(Date.parse(buildInfo.buildTime))) issues.push(`build-info.buildTime 无效：${buildInfo.buildTime}`)
    for (const key of ['config', 'runtime', 'history']) {
      if (typeof buildInfo.schema?.[key] !== 'string' || !/^\d+$/.test(buildInfo.schema[key])) issues.push(`build-info.schema.${key} 无效`)
    }
    if (manifest.buildInfo && manifest.buildInfo.sha256 !== sha256(map.get('build-info.json') ?? Buffer.alloc(0))) {
      issues.push('build-info 引用或摘要不一致')
    }
  }
  let migrationReport = null
  try { migrationReport = JSON.parse(map.get('migration-report.json')?.toString('utf8') ?? '') }
  catch (error) { issues.push(`migration-report.json 无法解析：${error.message}`) }
  if (migrationReport) {
    if (migrationReport.version !== manifest.version) issues.push(`migration-report.version=${migrationReport.version}`)
    if (String(migrationReport.commit ?? '').toLowerCase() !== manifest.commit.toLowerCase()) issues.push('migration-report.commit 与 manifest.commit 不一致')
    if (buildInfo && ['config', 'runtime', 'history'].some(key => String(migrationReport.schema?.[key]) !== String(buildInfo.schema?.[key]))) {
      issues.push('migration-report.schema 与 build-info.schema 不一致')
    }
  }
  let spdx = null
  try { spdx = JSON.parse(map.get('sbom.spdx.json')?.toString('utf8') ?? '') }
  catch (error) { issues.push(`sbom.spdx.json 无法解析：${error.message}`) }
  if (spdx) {
    if (spdx.spdxVersion !== 'SPDX-2.3') issues.push(`sbom.spdx.json spdxVersion=${spdx.spdxVersion}`)
    if (!Array.isArray(spdx.packages) || !spdx.packages.some(pkg => pkg.name === manifest.product && pkg.versionInfo === manifest.version)) {
      issues.push('sbom.spdx.json 缺少当前产品包')
    }
  }
  if (!map.get('release-notes.md')?.toString('utf8').trim()) issues.push('release-notes.md 为空')
  const expectedProduct = option('product')
  const expectedVersion = option('version')
  const expectedCommit = option('commit')
  if (expectedProduct && manifest.product !== expectedProduct) issues.push(`期望 product=${expectedProduct}，实际 ${manifest.product}`)
  if (expectedVersion && manifest.version !== expectedVersion) issues.push(`期望 version=${expectedVersion}，实际 ${manifest.version}`)
  if (expectedCommit && manifest.commit.toLowerCase() !== expectedCommit.toLowerCase()) issues.push(`期望 commit=${expectedCommit}，实际 ${manifest.commit}`)
  check('R04', '版本号、构建提交号、构建信息、迁移报告、依赖清单与 SBOM 引用一致', issues.length === 0,
    issues.join('；') || `${manifest.product} ${manifest.version} @ ${manifest.commit.slice(0, 12)}，依赖 ${manifest.dependencies.length} 项`)

  if (requireSignature) {
    let reason = ''
    if (!publicKeyPath || !existsSync(publicKeyPath)) reason = '未提供可读的公钥文件'
    else if (!map.has('release-manifest.sig')) reason = '缺少 release-manifest.sig'
    else {
      try {
        const publicKey = createPublicKey(readFileSync(publicKeyPath, 'utf8'))
        const signature = Buffer.from(map.get('release-manifest.sig').toString('ascii').replace(/\s+/g, ''), 'base64')
        const ok = verify('sha256', map.get('release-manifest.json'), { key: publicKey, padding: constants.RSA_PKCS1_PADDING }, signature)
        if (!ok) reason = '签名验证不匹配（清单被替换或密钥不一致）'
      } catch (error) { reason = `签名验证异常：${error.message}` }
    }
    check('R05', '发布者 RSA-SHA256 签名有效', !reason, reason || '签名有效')
  } else {
    check('R05', '发布者签名校验', true, '未要求签名（仅用于开发预演）')
  }

  const files = manifest.files
  const fileIssues = []
  let verified = 0
  if (!files || typeof files !== 'object' || Array.isArray(files) || !Object.keys(files).length) {
    fileIssues.push('manifest.files 缺失或为空')
  } else {
    for (const [name, expected] of Object.entries(files)) {
      if (metadata.has(name)) { fileIssues.push(`元数据 ${name} 不应列入 files`); continue }
      if (name.startsWith('/') || name.includes('\\') || name.split('/').some(part => part === '..' || part === '.')) {
        fileIssues.push(`非法路径 ${name}`); continue
      }
      const data = map.get(name)
      if (!data) { fileIssues.push(`缺少文件 ${name}`); continue }
      if (sha256(data) !== String(expected).toLowerCase()) { fileIssues.push(`SHA-256 不匹配 ${name}`); continue }
      verified++
    }
    const listed = new Set(Object.keys(files))
    const unlisted = [...map.keys()].filter(name => !metadata.has(name) && !listed.has(name))
    if (unlisted.length) fileIssues.push(`清单外文件：${unlisted.slice(0, 5).join('、')}`)
  }
  check('R06', '逐文件 SHA-256 一致且无清单外文件', fileIssues.length === 0,
    fileIssues.slice(0, 8).join('；') || `${verified} 个文件校验通过`)

  const sumsText = map.get('SHA256SUMS.txt')?.toString('utf8') ?? ''
  const checksumsText = map.get('checksums.txt')?.toString('utf8') ?? ''
  const sums = sumsText.split(/\r?\n/).filter(line => line.trim())
  const sumIssues = []
  if (sumsText.replace(/\r\n/g, '\n') !== checksumsText.replace(/\r\n/g, '\n')) {
    sumIssues.push('checksums.txt 与 SHA256SUMS.txt 内容不一致')
  }
  const recorded = new Map()
  for (const line of sums) {
    const match = /^([0-9a-fA-F]{64}) {2}(.+)$/.exec(line)
    if (!match) { sumIssues.push(`无法解析：${line.slice(0, 60)}`); continue }
    if (recorded.has(match[2])) sumIssues.push(`重复条目 ${match[2]}`)
    recorded.set(match[2], match[1].toLowerCase())
  }
  for (const name of map.keys()) {
    if (name === 'SHA256SUMS.txt' || name === 'checksums.txt') continue
    if (!recorded.has(name)) { sumIssues.push(`未记录 ${name}`); continue }
    if (recorded.get(name) !== sha256(map.get(name))) sumIssues.push(`摘要不一致 ${name}`)
  }
  for (const name of recorded.keys()) if (!map.has(name) || name === 'SHA256SUMS.txt' || name === 'checksums.txt') sumIssues.push(`多出条目 ${name}`)
  check('R07', 'SHA256SUMS.txt 与 checksums.txt 一致并覆盖全部载荷文件', sumIssues.length === 0,
    sumIssues.slice(0, 8).join('；') || `${recorded.size} 条摘要一致`)
}

const sidecar = option('sidecar') ?? (target.toLowerCase().endsWith('.zip') ? `${target}.sha256` : undefined)
if (sidecar && existsSync(sidecar)) {
  const declared = readFileSync(sidecar, 'utf8').trim().split(/\s+/)
  const actual = sha256(readFileSync(target))
  check('R08', '归档 .sha256 摘要一致', declared[0]?.toLowerCase() === actual && declared[1] === basename(target),
    declared[0]?.toLowerCase() === actual ? `SHA-256 ${actual}` : `期望 ${declared[0]}，实际 ${actual}`)
}

// R09 统一运行时包信任声明（签发者/版本/最低运行时/依赖摘要/有效期/公钥轮换与吊销/禁止降级）。
let trustAudit = null
if (map.has('runtime-package-trust.json')) {
  let trustResult = { ok: false, reasons: ['runtime-package-trust.json 无法解析'], keyId: '', declaration: null }
  try {
    const trust = JSON.parse(map.get('runtime-package-trust.json').toString('utf8'))
    const signature = map.get('runtime-package-trust.sig')?.toString('utf8').trim() ?? ''
    const policy = option('trust-policy')
      ? loadTrustPolicy(resolve(option('trust-policy')))
      : { requireSignature: requireSignature, activeKeys: new Map(), revokedKeyIds: new Set(),
          revokedFingerprints: new Set(), issuerAllowlist: new Set() }
    const publicKeyOverride = publicKeyPath && existsSync(publicKeyPath) ? readFileSync(publicKeyPath, 'utf8') : ''
    const fileHashes = {}
    for (const [name, data] of map.entries()) {
      if (!metadata.has(name) && name !== 'runtime-package-trust.json' && name !== 'runtime-package-trust.sig') {
        fileHashes[name] = sha256(data)
      }
    }
    trustResult = verifyTrust({
      declaration: trust.declaration, signature, fileHashes, trustPolicy: policy,
      installedVersion: option('installed-version') ?? '',
      currentRuntimeVersion: option('current-runtime-version') ?? '',
      publicKeyOverride
    })
  } catch (error) { trustResult.reasons.push(error.message) }
  const d = trustResult.declaration ?? {}
  check('R09', '统一运行时包信任声明（签发者/有效期/最低运行时/依赖摘要/签名/吊销/禁止降级）',
    trustResult.ok, trustResult.reasons.join('；') || `${d.packageKind}/${d.packageId} ${d.version}，签发者 ${d.issuer}，keyId ${trustResult.keyId}`)
  trustAudit = auditEntry({
    packageKind: d.packageKind, packageId: d.packageId, issuer: d.issuer, keyId: trustResult.keyId,
    version: d.version, previousVersion: option('installed-version') ?? '',
    artifactSha256: sha256(`${JSON.stringify(d)}\n${map.get('runtime-package-trust.sig')?.toString('utf8').trim() ?? ''}`),
    dependencyDigest: d.dependencyDigest,
    source: option('source') ?? 'package-file', installedBy: option('installed-by') ?? 'verify',
    result: trustResult.ok ? 'verified' : 'rejected', reason: trustResult.reasons.join('；'), action: 'verify'
  })
} else if (args.includes('--require-trust')) {
  check('R09', '统一运行时包信任声明', false, '缺少 runtime-package-trust.json')
} else {
  check('R09', '统一运行时包信任声明', true, '旧格式发布包，未包含统一信任声明（兼容模式）')
}
if (option('audit') && trustAudit) appendAudit(resolve(option('audit')), trustAudit)

const failed = checks.filter(item => !item.ok)
const report = { target, verdict: failed.length ? 'fail' : 'pass', checks, problems: failed.map(item => `${item.id} ${item.name}：${item.detail}`) }
for (const item of checks) console.log(`[${item.ok ? 'PASS' : 'FAIL'}] ${item.id} ${item.name} — ${item.detail}`)
console.log(`发布包校验：${report.verdict.toUpperCase()}`)
if (option('report')) writeFileSync(option('report'), JSON.stringify(report, null, 2) + '\n', 'utf8')
process.exit(failed.length ? 1 : 0)
