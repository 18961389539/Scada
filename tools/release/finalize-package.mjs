#!/usr/bin/env node
// 统一发布包收口：SBOM + 依赖清单 + release-manifest（版本/提交号/逐文件 SHA-256）+ RSA 签名 +
// SHA256SUMS + ZIP + .sha256 摘要，并对最终 ZIP 做离线验签回放。所有包走同一条流水线。
import { execFileSync } from 'node:child_process'
import { createPublicKey, createPrivateKey } from 'node:crypto'
import { copyFileSync, mkdirSync, readFileSync, readdirSync, unlinkSync, writeFileSync } from 'node:fs'
import { basename, dirname, join, relative, resolve } from 'node:path'
import { createZip } from '../drills/lib/zip.mjs'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const rootArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!rootArg) {
  throw new Error('Usage: node finalize-package.mjs <staged-dir> --product <name> --version <v> --commit <sha> --private-key <pem> [--runtime <rid>] [--build <n>] [--web-lock <path>] [--require <a,b>] [--zip <path>] [--metadata-out <dir>]')
}
const root = resolve(rootArg)
const privateKey = resolve(option('private-key') ?? throwError('--private-key is required'))
const product = option('product') ?? throwError('--product is required')
const version = option('version') ?? throwError('--version is required')
const commit = option('commit') ?? throwError('--commit is required')
const runtime = option('runtime')
const build = option('build')
const webLock = option('web-lock')
const required = option('require')
const zipPath = option('zip') ? resolve(option('zip')) : undefined
const metadataOut = option('metadata-out') ? resolve(option('metadata-out')) : undefined
function throwError(message) { throw new Error(message) }

const tools = resolve(import.meta.dirname)
const run = (script, scriptArgs) => {
  execFileSync(process.execPath, [join(tools, script), ...scriptArgs], { stdio: 'inherit' })
}
const baseArgs = ['--product', product, '--version', version, '--commit', commit]
if (runtime) baseArgs.push('--runtime', runtime)
if (build) baseArgs.push('--build', build)

run('generate-sbom.mjs', [root, ...baseArgs, ...(webLock ? ['--web-lock', resolve(webLock)] : [])])
const manifestArgs = [root, ...baseArgs, '--require-dependencies']
if (required) manifestArgs.push('--require', required)
run(join('..', 'deployment', 'package-manifest.mjs'), manifestArgs)
run('sign-release-package.mjs', [root, '--private-key', privateKey])

if (zipPath) {
  mkdirSync(dirname(zipPath), { recursive: true })
  const files = []
  function walk(directory) {
    for (const entry of readdirSync(directory, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      const path = join(directory, entry.name)
      if (entry.isSymbolicLink()) throw new Error(`发布包不允许包含符号链接：${path}`)
      if (entry.isDirectory()) walk(path)
      else files.push({ name: relative(root, path).replaceAll('\\', '/'), data: readFileSync(path) })
    }
  }
  walk(root)
  writeFileSync(zipPath, createZip(files))
  const publicKey = createPublicKey(createPrivateKey(readFileSync(privateKey, 'utf8'))).export({ type: 'spki', format: 'pem' })
  const publicKeyFile = join(dirname(zipPath), `${basename(zipPath)}.verify-public.pem`)
  writeFileSync(publicKeyFile, publicKey, { mode: 0o644 })
  try {
    run('sign-release-package.mjs', [root, '--private-key', privateKey, '--archive', zipPath, '--sidecar-only'])
    run('verify-release-package.mjs', [zipPath, '--public-key', publicKeyFile, '--product', product, '--version', version, '--commit', commit])
  } finally {
    // 临时公钥仅用于本次回放校验，不进入发布物。
    unlinkSync(publicKeyFile)
  }
}

if (metadataOut) {
  mkdirSync(metadataOut, { recursive: true })
  const prefix = zipPath ? basename(zipPath) : product
  for (const name of ['release-manifest.json', 'release-manifest.sig', 'SHA256SUMS.txt', 'dependencies.json', 'sbom.cdx.json']) {
    copyFileSync(join(root, name), join(metadataOut, `${prefix}.${name}`))
  }
}
console.log(`发布包收口完成：${product} ${version} @ ${commit.slice(0, 12)}${zipPath ? ` -> ${zipPath}` : ''}`)
