#!/usr/bin/env node
// 统一发布包收口：build-info + 发布说明 + 迁移报告 + CycloneDX/SPDX SBOM + 依赖清单 +
// release-manifest（版本/提交号/逐文件 SHA-256）+ RSA 签名（可选）+ checksums/SHA256SUMS +
// ZIP + .sha256 摘要，并对最终 ZIP 做离线验签回放。所有包走同一条流水线。
import { execFileSync } from 'node:child_process'
import { createPublicKey, createPrivateKey } from 'node:crypto'
import { copyFileSync, mkdirSync, readFileSync, readdirSync, unlinkSync, writeFileSync } from 'node:fs'
import { basename, dirname, join, relative, resolve } from 'node:path'
import { createZip } from '../drills/lib/zip.mjs'
import { createBuildInfo, validateBuildInfo } from '../ci/generate-build-info.mjs'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const rootArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!rootArg) {
  throw new Error('Usage: node finalize-package.mjs <staged-dir> --product <name> --version <v> --commit <sha> [--private-key <pem>] [--build-info <json>] [--runtime <rid>] [--build <n>] [--build-time <iso>] [--web-lock <path>] [--require <a,b>] [--zip <path>] [--metadata-out <dir>]')
}
const root = resolve(rootArg)
const privateKeyOption = option('private-key')
const privateKey = privateKeyOption ? resolve(privateKeyOption) : undefined
const product = option('product') ?? throwError('--product is required')
const version = option('version') ?? throwError('--version is required')
const commit = option('commit') ?? throwError('--commit is required')
const buildInfoOption = option('build-info')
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

const buildInfo = buildInfoOption
  ? validateBuildInfo(JSON.parse(readFileSync(resolve(buildInfoOption), 'utf8')), buildInfoOption)
  : createBuildInfo({ version, commit, buildTime: option('build-time') ?? process.env.SCADA_BUILD_TIME })
if (String(buildInfo.version) !== String(version)) {
  throw new Error(`build-info 版本 ${buildInfo.version} 与发布版本 ${version} 不一致`)
}
if (!String(commit).toLowerCase().startsWith(String(buildInfo.commit).toLowerCase())) {
  throw new Error(`build-info 提交 ${buildInfo.commit} 与发布提交 ${commit} 不一致`)
}
writeFileSync(join(root, 'build-info.json'), `${JSON.stringify(buildInfo, null, 2)}\n`, 'utf8')

run('generate-sbom.mjs', [root, ...baseArgs, ...(webLock ? ['--web-lock', resolve(webLock)] : [])])
run('generate-package-docs.mjs', [root, ...baseArgs])
const requiredFiles = new Set(['build-info.json', 'release-notes.md', 'sbom.spdx.json', 'migration-report.json'])
for (const value of (required ?? '').split(',').map(item => item.trim()).filter(Boolean)) requiredFiles.add(value)
const manifestArgs = [root, ...baseArgs, '--require-dependencies', '--require', [...requiredFiles].join(',')]
run(join('..', 'deployment', 'package-manifest.mjs'), manifestArgs)
if (privateKey) run('sign-release-package.mjs', [root, '--private-key', privateKey])
else run('sign-release-package.mjs', [root, '--checksums-only'])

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
  run('sign-release-package.mjs', [root, '--archive', zipPath, '--sidecar-only'])
  if (privateKey) {
    const publicKey = createPublicKey(createPrivateKey(readFileSync(privateKey, 'utf8'))).export({ type: 'spki', format: 'pem' })
    const publicKeyFile = join(dirname(zipPath), `${basename(zipPath)}.verify-public.pem`)
    writeFileSync(publicKeyFile, publicKey, { mode: 0o644 })
    try {
      run('verify-release-package.mjs', [zipPath, '--public-key', publicKeyFile, '--product', product, '--version', version, '--commit', commit])
    } finally {
      // 临时公钥仅用于本次回放校验，不进入发布物。
      unlinkSync(publicKeyFile)
    }
  } else {
    run('verify-release-package.mjs', [zipPath, '--product', product, '--version', version, '--commit', commit])
  }
}

if (metadataOut) {
  mkdirSync(metadataOut, { recursive: true })
  const prefix = zipPath ? basename(zipPath) : product
  for (const name of ['build-info.json', 'release-notes.md', 'checksums.txt', 'sbom.spdx.json', 'migration-report.json',
    'release-manifest.json', 'release-manifest.sig', 'SHA256SUMS.txt', 'dependencies.json', 'sbom.cdx.json']) {
    if (!readdirSync(root).includes(name)) continue
    copyFileSync(join(root, name), join(metadataOut, `${prefix}.${name}`))
  }
}
console.log(`发布包收口完成：${product} ${version} @ ${commit.slice(0, 12)}${zipPath ? ` -> ${zipPath}` : ''}`)
