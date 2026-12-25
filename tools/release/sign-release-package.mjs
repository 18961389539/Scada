#!/usr/bin/env node
// 为已生成 release-manifest.json 的发布包写入 RSA-SHA256 分离签名与 SHA256SUMS.txt / checksums.txt。
// 签名算法与 tools/deployment/desktop/Sign-ReleaseManifest.ps1 完全一致：
// RSA PKCS#1 v1.5 + SHA-256，Base64 文本，保证桌面/服务端/网关/行业包共用同一公钥验签。
import { constants, createHash, createPrivateKey, sign } from 'node:crypto'
import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { basename, join, relative, resolve } from 'node:path'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const rootArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
const keyOption = option('private-key')
const sidecarOnly = args.includes('--sidecar-only')
const checksumsOnly = args.includes('--checksums-only')
if (!rootArg) {
  throw new Error('Usage: node sign-release-package.mjs <package-directory> [--private-key <pem> | --checksums-only] [--archive <zip>] [--sidecar-only]')
}
const root = resolve(rootArg)
const manifestPath = join(root, 'release-manifest.json')
if (!existsSync(manifestPath)) throw new Error(`缺少 release-manifest.json：${manifestPath}`)
const sha256 = data => createHash('sha256').update(data).digest('hex')
function writeChecksums() {
  function walk(directory) {
    const results = []
    for (const entry of readdirSync(directory, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      const path = join(directory, entry.name)
      if (entry.isSymbolicLink()) throw new Error(`发布包不允许包含符号链接：${path}`)
      if (entry.isDirectory()) results.push(...walk(path))
      else results.push(relative(root, path).replaceAll('\\', '/'))
    }
    return results
  }
  const names = walk(root).filter(name => name !== 'SHA256SUMS.txt' && name !== 'checksums.txt').sort()
  const sums = names.map(name => `${sha256(readFileSync(join(root, name)))}  ${name}`).join('\n') + '\n'
  writeFileSync(join(root, 'SHA256SUMS.txt'), sums, 'ascii')
  writeFileSync(join(root, 'checksums.txt'), sums, 'ascii')
  return names.length
}

if (!sidecarOnly) {
  if (checksumsOnly) {
    const count = writeChecksums()
    console.log(`校验和完成：${join(root, 'checksums.txt')}（${count} 项，与 SHA256SUMS.txt 一致）`)
  } else {
    if (!keyOption) throw new Error('缺少 --private-key（仅生成校验和时使用 --checksums-only）')
    const keyPath = resolve(keyOption)
    if (!existsSync(keyPath)) throw new Error(`缺少签名私钥：${keyPath}`)
    const privateKey = createPrivateKey(readFileSync(keyPath, 'utf8'))
    if (privateKey.asymmetricKeyType !== 'rsa') throw new Error('签名私钥必须为 RSA')
    const manifestBytes = readFileSync(manifestPath)
    const signature = sign('sha256', manifestBytes, { key: privateKey, padding: constants.RSA_PKCS1_PADDING })
    writeFileSync(join(root, 'release-manifest.sig'), signature.toString('base64') + '\n', 'ascii')
    const count = writeChecksums()
    console.log(`签名完成：${join(root, 'release-manifest.sig')}（SHA256SUMS/checksums ${count} 项）`)
  }
}

const archive = option('archive')
if (archive) {
  const target = resolve(archive)
  if (!existsSync(target)) throw new Error(`归档文件不存在：${target}`)
  const sidecar = `${target}.sha256`
  writeFileSync(sidecar, `${sha256(readFileSync(target))}  ${basename(target)}\n`, 'ascii')
  console.log(`归档摘要：${sidecar}`)
}
