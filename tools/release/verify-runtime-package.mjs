#!/usr/bin/env node
// 安装前/发布前统一信任校验：签名、完整性、有效期、最低运行时、禁止降级、公钥吊销与统一审计。
// 用法：node verify-runtime-package.mjs <package-dir> --trust-policy <policy.json> \
//   [--installed-version <v>] [--current-runtime-version <v>] [--public-key <pem>] \
//   [--installed-by <name>] [--source <text>] [--audit <jsonl>] [--report <json>]
import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { loadTrustPolicy, verifyTrust, auditEntry, appendAudit, sha256 } from './runtime-trust.mjs'

const args = process.argv.slice(2)
const option = name => {
  const i = args.indexOf(`--${name}`)
  return i >= 0 ? args[i + 1] : undefined
}
const targetArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!targetArg) throw new Error('Usage: node verify-runtime-package.mjs <package-dir> --trust-policy <policy.json>')
const root = resolve(targetArg)
const trustFile = resolve(root, 'runtime-package-trust.json')
if (!existsSync(trustFile)) throw new Error(`缺少统一信任声明：${trustFile}`)
const trust = JSON.parse(readFileSync(trustFile, 'utf8'))
const sigFile = resolve(root, 'runtime-package-trust.sig')
const signature = existsSync(sigFile) ? readFileSync(sigFile, 'utf8').trim() : ''
const policy = loadTrustPolicy(option('trust-policy') ? resolve(option('trust-policy')) : '')
const publicKeyOverride = option('public-key') ? readFileSync(resolve(option('public-key')), 'utf8') : ''
const result = verifyTrust({
  declaration: trust.declaration,
  signature,
  directory: root,
  trustPolicy: policy,
  installedVersion: option('installed-version') ?? '',
  currentRuntimeVersion: option('current-runtime-version') ?? '',
  publicKeyOverride
})
const d = trust.declaration ?? {}
const audit = auditEntry({
  packageKind: d.packageKind, packageId: d.packageId, issuer: d.issuer, keyId: result.keyId,
  version: d.version, previousVersion: option('installed-version') ?? '',
  artifactSha256: sha256(`${JSON.stringify(d)}\n${signature}`),
  dependencyDigest: d.dependencyDigest,
  source: option('source') ?? 'package-file',
  installedBy: option('installed-by') ?? 'verify',
  result: result.ok ? 'verified' : 'rejected',
  reason: result.reasons.join('；'),
  action: 'verify'
})
appendAudit(option('audit') ? resolve(option('audit')) : '', audit)
const report = { target: root, verdict: result.ok ? 'pass' : 'fail', reasons: result.reasons, audit }
if (option('report')) writeFileSync(resolve(option('report')), `${JSON.stringify(report, null, 2)}\n`, 'utf8')
console.log(`[runtime-trust] ${result.ok ? 'PASS' : 'FAIL'} ${d.packageKind ?? '?'}/${d.packageId ?? '?'} ${d.version ?? '?'}（签发者 ${d.issuer ?? '?'}，keyId ${result.keyId || '?'}）`)
for (const reason of result.reasons) console.error(`  - ${reason}`)
process.exit(result.ok ? 0 : 1)
