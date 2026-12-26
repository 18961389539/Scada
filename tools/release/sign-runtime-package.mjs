#!/usr/bin/env node
// 为驱动插件、行业包、脚本包及发布包生成统一信任声明与 RSA-SHA256 签名。
// 用法：node sign-runtime-package.mjs <package-dir> \
//   --package-kind driver|industry-pack|script-pack|server|gateway|desktop|backup-tool \
//   --package-id <id> --issuer <issuer> --version <v> --minimum-runtime-version <v> \
//   --valid-from <iso> --valid-to <iso> --key-id <id> --private-key <pem> \
//   [--dependency-digest <sha256>] [--public-key-out <pem>] [--audit <jsonl>]
import { createPublicKey, createPrivateKey } from 'node:crypto'
import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import {
  TRUST_SCHEMA_VERSION, PACKAGE_KINDS, collectFiles, signDeclaration,
  sha256, auditEntry, appendAudit
} from './runtime-trust.mjs'

const args = process.argv.slice(2)
const option = name => {
  const i = args.indexOf(`--${name}`)
  return i >= 0 ? args[i + 1] : undefined
}
const targetArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!targetArg) throw new Error('Usage: node sign-runtime-package.mjs <package-dir> --package-kind ... --private-key <pem>')
const root = resolve(targetArg)
if (!existsSync(root)) throw new Error(`包目录不存在：${root}`)

const packageKind = option('package-kind')
const packageId = option('package-id')
const issuer = option('issuer')
const version = option('version')
const minimumRuntimeVersion = option('minimum-runtime-version')
const validFrom = option('valid-from')
const validTo = option('valid-to')
const keyId = option('key-id')
const privateKeyPath = option('private-key')
for (const [name, value] of Object.entries({ packageKind, packageId, issuer, version, minimumRuntimeVersion, validFrom, validTo, keyId, privateKeyPath })) {
  if (!value) throw new Error(`缺少 --${name}`)
}
if (!PACKAGE_KINDS.has(packageKind)) throw new Error(`非法 --package-kind：${packageKind}`)
if (!Number.isFinite(Date.parse(validFrom)) || !Number.isFinite(Date.parse(validTo)) || Date.parse(validFrom) >= Date.parse(validTo)) {
  throw new Error('validFrom/validTo 必须为合法 ISO 时间且 validFrom < validTo')
}
const keyPath = resolve(privateKeyPath)
const privateKey = createPrivateKey(readFileSync(keyPath, 'utf8'))
if (privateKey.asymmetricKeyType !== 'rsa' || privateKey.asymmetricKeySize < 2048) {
  throw new Error('签名私钥必须为 RSA 且不少于 2048 位')
}

const files = collectFiles(root)
const dependencyDigest = option('dependency-digest') ?? files['dependencies.json'] ?? sha256(JSON.stringify(Object.entries(files).sort(([a], [b]) => a.localeCompare(b))))
if (!/^[0-9a-f]{64}$/i.test(dependencyDigest)) throw new Error('dependencyDigest 不是 64 位 SHA-256')
const declaration = {
  schemaVersion: TRUST_SCHEMA_VERSION,
  packageKind, packageId, issuer, version, minimumRuntimeVersion,
  dependencyDigest: String(dependencyDigest).toLowerCase(),
  validFrom, validTo, keyId, files
}
const signature = signDeclaration(declaration, privateKey)
const trustFile = { declaration, signature }
writeFileSync(join(root, 'runtime-package-trust.json'), `${JSON.stringify(trustFile, null, 2)}\n`, 'utf8')
writeFileSync(join(root, 'runtime-package-trust.sig'), `${signature}\n`, 'ascii')
if (option('public-key-out')) {
  const pem = createPublicKey(privateKey).export({ type: 'spki', format: 'pem' })
  writeFileSync(resolve(option('public-key-out')), pem, { mode: 0o644 })
}
appendAudit(option('audit') ? resolve(option('audit')) : '', auditEntry({
  packageKind, packageId, issuer, keyId, version,
  artifactSha256: sha256(`${JSON.stringify(declaration)}\n${signature}`),
  dependencyDigest: declaration.dependencyDigest,
  source: option('source') ?? 'sign-pipeline',
  installedBy: option('installed-by') ?? 'release-pipeline',
  result: 'signed', action: 'sign'
}))
console.log(`[runtime-trust] 已签名：${packageKind}/${packageId} ${version}，签发者 ${issuer}，keyId ${keyId}，有效期 ${validFrom} ~ ${validTo}，${Object.keys(files).length} 个文件`)
