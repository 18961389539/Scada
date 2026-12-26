#!/usr/bin/env node
// 统一运行时包安装事务：安装前验证签名/完整性/有效期/最低运行时/禁止降级/吊销，
// 备份上一版本 → staging → 原子切换 → 切换后复核；失败或中途断电自动恢复上一版本，并写统一审计。
// 用法：node install-runtime-package.mjs <package-dir> --install-root <dir> --trust-policy <policy.json> \
//   --installed-by <name> [--source <text>] [--current-runtime-version <v>] [--public-key <pem>] \
//   [--audit <jsonl>] [--simulate-interrupt-after switching]
import { cpSync, existsSync, mkdirSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs'
import { basename, join, resolve } from 'node:path'
import {
  verifyTrust, loadTrustPolicy, sha256, auditEntry, appendAudit, TRUST_SCHEMA_VERSION
} from './runtime-trust.mjs'

const args = process.argv.slice(2)
const option = name => {
  const i = args.indexOf(`--${name}`)
  return i >= 0 ? args[i + 1] : undefined
}
const targetArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!targetArg) throw new Error('Usage: node install-runtime-package.mjs <package-dir> --install-root <dir> --trust-policy <policy.json> --installed-by <name>')
const packageDir = resolve(targetArg)
const installRoot = resolve(option('install-root') ?? throwError('缺少 --install-root'))
const policy = loadTrustPolicy(option('trust-policy') ? resolve(option('trust-policy')) : '')
const auditPath = option('audit') ? resolve(option('audit')) : join(installRoot, 'runtime-package-audit.jsonl')
const installedBy = option('installed-by')
const source = option('source') ?? 'local-file'
const publicKeyOverride = option('public-key') ? readFileSync(resolve(option('public-key')), 'utf8') : ''
const currentRuntimeVersion = option('current-runtime-version') ?? ''
const simulateInterrupt = option('simulate-interrupt-after') ?? ''
function throwError(msg) { throw new Error(msg) }

mkdirSync(installRoot, { recursive: true })
const currentDir = join(installRoot, 'current')
const stagingDir = join(installRoot, 'staging')
const previousDir = join(installRoot, 'previous')
const versionFile = join(installRoot, 'installed-version.json')
const stateFile = join(installRoot, 'install-state.json')
const readJson = p => existsSync(p) ? JSON.parse(readFileSync(p, 'utf8')) : null
const writeState = state => writeFileSync(stateFile, `${JSON.stringify(state, null, 2)}\n`, 'utf8')

function restoreFromBackup(state) {
  const backup = state.backupPath
  if (!backup || !existsSync(backup)) throw new Error(`断电恢复失败：备份不存在 ${backup}`)
  if (existsSync(currentDir)) rmSync(currentDir, { recursive: true, force: true })
  cpSync(backup, currentDir, { recursive: true })
  if (existsSync(join(backup, 'installed-version.json'))) {
    cpSync(join(backup, 'installed-version.json'), versionFile)
  }
  if (existsSync(stagingDir)) rmSync(stagingDir, { recursive: true, force: true })
  if (existsSync(previousDir)) rmSync(previousDir, { recursive: true, force: true })
  appendAudit(auditPath, auditEntry({
    packageKind: state.packageKind, packageId: state.packageId,
    issuer: state.issuer ?? '', keyId: state.keyId ?? '',
    version: state.candidateVersion, previousVersion: state.previousVersion ?? '',
    artifactSha256: state.artifactSha256 ?? '', dependencyDigest: state.dependencyDigest ?? '',
    source: state.source ?? source, installedBy: state.installedBy ?? installedBy,
    result: 'restored', reason: state.reason ?? '安装未完成（中断/断电），已从升级前备份恢复上一版本',
    action: 'recover', restoredFrom: backup
  }))
  writeState({ ...state, phase: 'recovered', recoveredAtUtc: new Date().toISOString() })
}

// 0. 断电/中断恢复：仅当事务停在 staging/switching 时恢复上一版本；恢复完成后允许后续安装。
const pendingState = readJson(stateFile)
if (pendingState && ['staging', 'switching'].includes(pendingState.phase)) {
  restoreFromBackup(pendingState)
  console.log(`[runtime-trust] 已从 ${pendingState.backupPath} 恢复中断前的安装（${pendingState.packageKind}/${pendingState.packageId}）`)
  process.exit(2)
}

// 1. 安装前统一校验。
const trustFile = join(packageDir, 'runtime-package-trust.json')
if (!existsSync(trustFile)) throw new Error(`缺少统一信任声明：${trustFile}`)
const trust = JSON.parse(readFileSync(trustFile, 'utf8'))
const sigFile = join(packageDir, 'runtime-package-trust.sig')
const signature = existsSync(sigFile) ? readFileSync(sigFile, 'utf8').trim() : ''
const installed = readJson(versionFile)
const installedVersion = installed?.version ?? ''
const check = verifyTrust({
  declaration: trust.declaration, signature, directory: packageDir, trustPolicy: policy,
  installedVersion, currentRuntimeVersion, publicKeyOverride
})
const d = trust.declaration ?? {}
const artifactSha256 = sha256(`${JSON.stringify(d)}\n${signature}`)
const entryBase = {
  packageKind: d.packageKind, packageId: d.packageId, issuer: d.issuer, keyId: check.keyId || d.keyId,
  version: d.version, previousVersion: installedVersion,
  artifactSha256, dependencyDigest: d.dependencyDigest, source, installedBy
}
if (!check.ok) {
  appendAudit(auditPath, auditEntry({ ...entryBase, result: 'rejected', reason: check.reasons.join('；'), action: 'install' }))
  console.error('[runtime-trust] 安装被拒绝：')
  for (const reason of check.reasons) console.error(`  - ${reason}`)
  process.exit(1)
}

// 2. 备份上一版本并记录事务状态。
const stamp = new Date().toISOString().replace(/[:.]/g, '-')
const backupDir = join(installRoot, '.rollback', `${d.packageKind}-${d.packageId}`, stamp)
mkdirSync(backupDir, { recursive: true })
if (existsSync(currentDir)) cpSync(currentDir, backupDir, { recursive: true })
if (existsSync(versionFile)) cpSync(versionFile, join(backupDir, 'installed-version.json'))
const state = {
  phase: 'staging', packageKind: d.packageKind, packageId: d.packageId, issuer: d.issuer,
  keyId: check.keyId, candidateVersion: d.version, previousVersion: installedVersion,
  artifactSha256, dependencyDigest: d.dependencyDigest, source, installedBy,
  backupPath: backupDir, startedAtUtc: new Date().toISOString()
}
writeState(state)

try {
  if (existsSync(stagingDir)) rmSync(stagingDir, { recursive: true, force: true })
  cpSync(packageDir, stagingDir, { recursive: true })
  state.phase = 'switching'
  writeState(state)
  if (simulateInterrupt === 'switching') {
    console.log('[runtime-trust] 已模拟安装中途断电（switching 阶段），下次安装将自动恢复上一版本')
    process.exit(3)
  }

  if (existsSync(previousDir)) rmSync(previousDir, { recursive: true, force: true })
  if (existsSync(currentDir)) renameSync(currentDir, previousDir)
  renameSync(stagingDir, currentDir)
  // 切换后复核：当前目录逐文件 SHA-256 必须与签名声明一致。
  const postCheck = verifyTrust({ declaration: trust.declaration, signature, directory: currentDir, trustPolicy: policy, publicKeyOverride })
  if (!postCheck.ok) throw new Error(`切换后完整性复核失败：${postCheck.reasons.join('；')}`)

  writeFileSync(versionFile, `${JSON.stringify(entryBase, null, 2)}\n`, 'utf8')
  state.phase = 'committed'
  state.committedAtUtc = new Date().toISOString()
  writeState(state)
  appendAudit(auditPath, auditEntry({ ...entryBase, result: 'installed', reason: '签名、完整性、有效期、最低运行时与降级防护全部通过', action: 'install' }))
  console.log(`[runtime-trust] 已安装 ${d.packageKind}/${d.packageId} ${d.version}（上一版本 ${installedVersion || '无'}，备份 ${backupDir}）`)
} catch (error) {
  restoreFromBackup({ ...state, reason: error.message })
  console.error(`[runtime-trust] 安装失败并已自动恢复上一版本：${error.message}`)
  process.exit(1)
}
