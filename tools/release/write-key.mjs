#!/usr/bin/env node
// 从 CI Secret 安全落盘发行 RSA 私钥并导出配套公钥。
// 私钥只留在受控 Runner 的临时目录，绝不打包进发布物；公钥随 GitHub Release 发布供现场验签。
import { createPrivateKey, createPublicKey } from 'node:crypto'
import { mkdirSync, rmSync, writeFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const privateOut = option('private-key-out')
const publicOut = option('public-key-out')
if (!privateOut || !publicOut) {
  throw new Error('Usage: node write-key.mjs --private-key-out <pem> --public-key-out <pem>')
}
const pem = (process.env.SCADA_RELEASE_PRIVATE_KEY ?? '').trim()
if (!pem) {
  throw new Error('缺少 SCADA_RELEASE_PRIVATE_KEY 密钥；发布签名不可跳过')
}
let privateKey
try {
  privateKey = createPrivateKey(pem)
} catch (error) {
  throw new Error(`SCADA_RELEASE_PRIVATE_KEY 不是有效的 PEM 私钥：${error.message}`)
}
if (privateKey.asymmetricKeyType !== 'rsa') {
  throw new Error(`发行签名密钥必须为 RSA（当前：${privateKey.asymmetricKeyType}）`)
}
const publicKey = createPublicKey(privateKey)
for (const target of [privateOut, publicOut]) {
  mkdirSync(dirname(resolve(target)), { recursive: true })
  rmSync(target, { force: true })
}
writeFileSync(privateOut, pem + '\n', { mode: 0o600 })
writeFileSync(publicOut, publicKey.export({ type: 'spki', format: 'pem' }), { mode: 0o644 })
console.log(`签名密钥已就绪（RSA ${privateKey.asymmetricKeyDetails?.modulusLength ?? '?'} bit），公钥：${publicOut}`)
