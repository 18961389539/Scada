// 统一运行时包信任链：签发者、版本、最低运行时版本、依赖摘要、有效期、签名、公钥轮换/吊销与统一审计。
// 适用于驱动插件、行业包、脚本包，以及服务端/网关/桌面/备份工具发布包。
import { constants, createHash, createPublicKey, sign, verify } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, readdirSync, appendFileSync } from 'node:fs'
import { dirname } from 'node:path'

export const TRUST_SCHEMA_VERSION = 1
export const AUDIT_SCHEMA_VERSION = 1
export const PACKAGE_KINDS = new Set([
  'driver', 'industry-pack', 'script-pack', 'server', 'gateway', 'desktop', 'backup-tool'
])

export const sha256 = data => createHash('sha256').update(data).digest('hex')
export const sha256File = path => sha256(readFileSync(path))

export function normalizeVersion(value) {
  return String(value ?? '').trim().replace(/^v/i, '')
}

// 语义化版本比较：1.2.3-rc.1 < 1.2.3 < 1.2.4；非数字段按字典序。
export function compareVersions(left, right) {
  const a = normalizeVersion(left).split(/[.+-]/).filter(Boolean)
  const b = normalizeVersion(right).split(/[.+-]/).filter(Boolean)
  const n = Math.max(a.length, b.length)
  for (let i = 0; i < n; i++) {
    const x = a[i] ?? '0'
    const y = b[i] ?? '0'
    if (x === y) continue
    const nx = /^\d+$/.test(x), ny = /^\d+$/.test(y)
    if (nx && ny) return Number(x) < Number(y) ? -1 : 1
    if (nx !== ny) return nx ? 1 : -1 // 正式版本高于预发布段
    return x < y ? -1 : 1
  }
  return 0
}

export function keyFingerprint(publicKeyPem) {
  const der = createPublicKey(String(publicKeyPem).trim()).export({ type: 'spki', format: 'der' })
  return sha256(der)
}

export function canonicalDeclaration(declaration) {
  const d = declaration
  return JSON.stringify({
    schemaVersion: TRUST_SCHEMA_VERSION,
    packageKind: d.packageKind,
    packageId: d.packageId,
    issuer: d.issuer,
    version: normalizeVersion(d.version),
    minimumRuntimeVersion: normalizeVersion(d.minimumRuntimeVersion),
    dependencyDigest: String(d.dependencyDigest ?? '').toLowerCase(),
    validFrom: d.validFrom,
    validTo: d.validTo,
    keyId: d.keyId,
    files: d.files
  })
}

export function signDeclaration(declaration, privateKeyPem) {
  const payload = Buffer.from(canonicalDeclaration(declaration), 'utf8')
  return sign('sha256', payload, { key: privateKeyPem, padding: constants.RSA_PKCS1_PADDING }).toString('base64')
}

export function loadTrustPolicy(policyPath) {
  if (!policyPath || !existsSync(policyPath)) throw new Error(`缺少统一信任策略：${policyPath}`)
  const doc = JSON.parse(readFileSync(policyPath, 'utf8'))
  if (doc.schemaVersion !== TRUST_SCHEMA_VERSION) throw new Error(`信任策略 schemaVersion=${doc.schemaVersion}`)
  const activeKeys = new Map()
  for (const [keyId, entry] of Object.entries(doc.activeKeys ?? {})) {
    const pem = typeof entry === 'string' ? entry : entry?.publicKey
    if (!pem) throw new Error(`信任策略公钥 ${keyId} 缺少 publicKey`)
    activeKeys.set(keyId, { pem: String(pem).trim(), fingerprint: keyFingerprint(pem), ...(typeof entry === 'object' ? entry : {}) })
  }
  const revokedKeyIds = new Set(doc.revokedKeys ?? [])
  const revokedFingerprints = new Set((doc.revokedFingerprints ?? []).map(x => String(x).toLowerCase()))
  return {
    policyPath,
    activeKeys,
    revokedKeyIds,
    revokedFingerprints,
    requireSignature: doc.requireSignature !== false,
    rotationGraceDays: Number(doc.rotationGraceDays ?? 0),
    issuerAllowlist: new Set(doc.issuerAllowlist ?? []),
    document: doc
  }
}

// 与目录文件对比；包内还允许存在 trust 声明与签名文件本身。
const TRUST_META = new Set(['runtime-package-trust.json', 'runtime-package-trust.sig'])

export function collectFiles(directory, exclude = TRUST_META) {
  const out = {}
  function walk(dir, prefix = '') {
    for (const entry of readdirSync(dir, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      const path = `${dir}/${entry.name}`
      const name = prefix ? `${prefix}/${entry.name}` : entry.name
      if (entry.isSymbolicLink()) throw new Error(`包内不允许符号链接：${path}`)
      if (entry.isDirectory()) walk(path, name)
      else if (!exclude.has(name)) out[name] = sha256File(path)
    }
  }
  walk(directory)
  return out
}
export function verifyFilesAgainstMap(files, actual) {
  const issues = []
  for (const [name, expected] of Object.entries(files ?? {})) {
    if (TRUST_META.has(name)) { issues.push(`元数据 ${name} 不应列入 files`); continue }
    if (!/^[A-Za-z0-9._/-]+$/.test(name) || name.includes('..')) { issues.push(`非法路径 ${name}`); continue }
    if (!actual[name]) { issues.push(`缺少文件 ${name}`); continue }
    if (actual[name] !== String(expected).toLowerCase()) issues.push(`SHA-256 不匹配 ${name}`)
  }
  const listed = new Set(Object.keys(files ?? {}))
  for (const name of Object.keys(actual)) {
    if (!TRUST_META.has(name) && !listed.has(name)) issues.push(`清单外文件 ${name}`)
  }
  return issues
}

export function verifyFiles(files, directory) {
  return verifyFilesAgainstMap(files, collectFiles(directory))
}

export function verifyTrust({ declaration, signature, directory, fileHashes, trustPolicy, now = new Date(),
  installedVersion = '', currentRuntimeVersion = '', publicKeyOverride = '' }) {
  const reasons = []
  const d = declaration
  if (!d || d.schemaVersion !== TRUST_SCHEMA_VERSION) reasons.push('缺少或不受支持的 runtime-package-trust.json schemaVersion')
  if (!d || !PACKAGE_KINDS.has(d.packageKind)) reasons.push(`非法 packageKind：${d?.packageKind}`)
  if (!d?.packageId || !d.issuer || !d.version || !d.minimumRuntimeVersion) reasons.push('packageId/issuer/version/minimumRuntimeVersion 缺失')
  if (!d || !/^[0-9a-f]{64}$/i.test(String(d.dependencyDigest ?? ''))) reasons.push('dependencyDigest 不是 64 位 SHA-256')
  if (!d?.keyId) reasons.push('keyId 缺失')

  // 有效期：now 必须在 [validFrom, validTo] 内。
  const from = Date.parse(d?.validFrom ?? ''), to = Date.parse(d?.validTo ?? '')
  const ts = now instanceof Date ? now.getTime() : Date.parse(String(now))
  if (!Number.isFinite(from) || !Number.isFinite(to) || from >= to) reasons.push('validFrom/validTo 无效')
  else if (ts < from) reasons.push(`包尚未生效（validFrom=${d.validFrom}）`)
  else if (ts > to) reasons.push(`包已过期（validTo=${d.validTo}）`)

  // 最低运行时版本。
  if (currentRuntimeVersion && d?.minimumRuntimeVersion && compareVersions(currentRuntimeVersion, d.minimumRuntimeVersion) < 0) {
    reasons.push(`运行时 ${currentRuntimeVersion} 低于包要求 ${d.minimumRuntimeVersion}`)
  }
  // 禁止降级：低版本包不能覆盖高版本包。
  if (installedVersion && d?.version && compareVersions(d.version, installedVersion) < 0) {
    reasons.push(`禁止降级安装：候选 ${d.version} 低于已安装 ${installedVersion}`)
  }
  // 签发者白名单（可选）。
  if (trustPolicy?.issuerAllowlist?.size && d?.issuer && !trustPolicy.issuerAllowlist.has(d.issuer)) {
    reasons.push(`签发者不在信任列表：${d.issuer}`)
  }

  // 公钥轮换与吊销：必须命中策略中登记的 activeKey，且不得在吊销列表中；--public-key 覆盖也须核对指纹。
  let matchedKey = null
  const overrideFingerprint = publicKeyOverride ? keyFingerprint(publicKeyOverride) : ''
  if (trustPolicy?.revokedKeyIds?.has(d?.keyId)) reasons.push(`签发密钥已吊销：${d.keyId}`)
  if (overrideFingerprint && trustPolicy?.revokedFingerprints?.has(overrideFingerprint)) {
    reasons.push('提供的公钥指纹已在吊销列表')
  }
  if (trustPolicy?.requireSignature !== false) {
    if (!signature) reasons.push('缺少 runtime-package-trust.sig 签名')
    else {
      const candidates = []
      if (publicKeyOverride) {
        candidates.push({ keyId: d?.keyId, pem: String(publicKeyOverride).trim(), source: 'override' })
      } else {
        const active = trustPolicy?.activeKeys?.get(d?.keyId)
        if (!active) reasons.push(`keyId ${d?.keyId} 不在当前信任策略的 activeKeys 中（须完成公钥轮换登记）`)
        else candidates.push({ keyId: d.keyId, pem: active.pem, source: 'policy' })
      }
      for (const candidate of candidates) {
        const fp = keyFingerprint(candidate.pem)
        if (trustPolicy?.revokedFingerprints?.has(fp)) { reasons.push('验签公钥指纹已吊销'); continue }
        try {
          const key = createPublicKey(candidate.pem)
          const raw = Buffer.from(String(signature).trim(), 'base64')
          if (verify('sha256', Buffer.from(canonicalDeclaration(d), 'utf8'),
            { key, padding: constants.RSA_PKCS1_PADDING }, raw)) matchedKey = candidate
        } catch (error) { reasons.push(`验签异常：${error.message}`) }
      }
      if (!matchedKey) reasons.push('签名验证失败（错误公钥、清单被修改或密钥已吊销）')
    }
  }

  // 完整性：逐文件 SHA-256 与依赖摘要。
  const actualHashes = fileHashes ?? (directory ? collectFiles(directory) : null)
  if (actualHashes) {
    reasons.push(...verifyFilesAgainstMap(d?.files, actualHashes))
    if (d?.files?.['dependencies.json'] && String(d.files['dependencies.json']).toLowerCase() !== String(d.dependencyDigest).toLowerCase()) {
      reasons.push('dependencyDigest 与 dependencies.json 的 SHA-256 不一致')
    }
  }

  const artifactSha256 = signature ? sha256(`${canonicalDeclaration(d)}\n${signature}`) : ''
  return {
    ok: reasons.length === 0,
    reasons,
    keyId: matchedKey?.keyId ?? d?.keyId ?? '',
    fingerprint: matchedKey ? keyFingerprint(matchedKey.pem) : (overrideFingerprint || ''),
    declaration: d
  }
}

export function auditEntry({ packageKind = '', packageId = '', issuer = '', keyId = '', version = '',
  previousVersion = '', artifactSha256 = '', dependencyDigest = '', source = '', installedBy = '',
  result = '', reason = '', action = 'install', restoredFrom = '' }) {
  return {
    tsUtc: new Date().toISOString(),
    auditSchemaVersion: AUDIT_SCHEMA_VERSION,
    packageKind, packageId, issuer, keyId, version, previousVersion,
    artifactSha256, dependencyDigest, source, installedBy,
    result, reason, action, restoredFrom
  }
}

export function appendAudit(auditPath, entry) {
  if (!auditPath) return
  mkdirSync(dirname(auditPath), { recursive: true })
  appendFileSync(auditPath, `${JSON.stringify(entry)}\n`, 'utf8')
}
