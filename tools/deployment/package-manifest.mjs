import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, relative, resolve, sep } from 'node:path'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const rootArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!rootArg) {
  throw new Error('Usage: node package-manifest.mjs <package-directory> [--product name] [--require file1,file2] [--version version] [--runtime rid] [--commit sha] [--require-dependencies]')
}
const root = resolve(rootArg)
const product = option('product') ?? 'Scada.Server'
const defaultRequired = product === 'Scada.Server' ? 'Scada.Server.dll,wwwroot/index.html' : ''
const required = (option('require') ?? defaultRequired).split(',').map(value => value.trim()).filter(Boolean)
const hash = data => createHash('sha256').update(data).digest('hex')
const files = {}
// 元数据文件在签名/校验和生成之前不可能自哈希；它们由后续签名步骤生成并单独校验。
const METADATA = new Set(['release-manifest.json', 'release-manifest.sig', 'SHA256SUMS.txt', 'checksums.txt'])
function walk(directory) {
  for (const entry of readdirSync(directory, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
    const path = join(directory, entry.name)
    if (entry.isSymbolicLink()) throw new Error(`Package must not contain links: ${path}`)
    if (entry.isDirectory()) walk(path)
    else if (!METADATA.has(relative(root, path).replaceAll('\\', '/'))) files[relative(root, path).replaceAll('\\', '/')] = hash(readFileSync(path))
  }
}
walk(root)
const missing = required.filter(file => !files[file])
if (missing.length) throw new Error(`Not a complete ${product} package; missing: ${missing.join(', ')}`)
const explicitCommit = option('commit')
const revision = explicitCommit ?? execFileSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8' }).trim()
const dirty = explicitCommit ? false : (() => {
  const trackedDirty = execFileSync('git', ['status', '--porcelain', '--untracked-files=no'], { encoding: 'utf8' }).trim().length > 0
  const untracked = execFileSync('git', ['ls-files', '--others', '--exclude-standard', '-z'], { encoding: 'utf8' }).split('\0').filter(Boolean)
  return trackedDirty || untracked.some(file => !resolve(file).startsWith(root + sep))
})()
const build = process.env.GITHUB_RUN_NUMBER ?? 'local'
const requireDependencies = args.includes('--require-dependencies')
if (requireDependencies && (!files['dependencies.json'] || !files['sbom.cdx.json'])) {
  throw new Error('Release metadata missing: dependencies.json and sbom.cdx.json are required')
}
let dependencies = undefined
let dependenciesFile = undefined
let sbom = undefined
let sbomSpdx = undefined
let buildInfo = undefined
if (files['dependencies.json']) {
  const document = JSON.parse(readFileSync(join(root, 'dependencies.json'), 'utf8'))
  dependencies = (document.components ?? []).map(component => ({
    name: component.name, version: component.version, type: component.type, purl: component.purl
  }))
  dependenciesFile = 'dependencies.json'
}
if (files['sbom.cdx.json']) {
  sbom = { file: 'sbom.cdx.json', sha256: files['sbom.cdx.json'] }
}
if (files['sbom.spdx.json']) {
  sbomSpdx = { file: 'sbom.spdx.json', sha256: files['sbom.spdx.json'] }
}
if (files['build-info.json']) {
  const document = JSON.parse(readFileSync(join(root, 'build-info.json'), 'utf8'))
  buildInfo = {
    file: 'build-info.json',
    sha256: files['build-info.json'],
    product: document.product,
    version: document.version,
    commit: document.commit,
    buildTime: document.buildTime,
    schema: document.schema
  }
}
const runtime = option('runtime')
const manifest = {
  format: 1,
  product,
  revision,
  commit: revision,
  dirty,
  version: option('version') ?? `${build}-${revision.slice(0, 12)}${dirty ? '-dirty' : ''}`,
  build,
  createdUtc: new Date().toISOString(),
  algorithm: 'SHA256',
  files
}
if (runtime) manifest.runtime = runtime
if (dependenciesFile) manifest.dependenciesFile = dependenciesFile
if (dependencies) manifest.dependencies = dependencies
if (sbom) manifest.sbom = sbom
if (sbomSpdx) manifest.sbomSpdx = sbomSpdx
if (buildInfo) manifest.buildInfo = buildInfo
writeFileSync(join(root, 'release-manifest.json'), JSON.stringify(manifest, null, 2) + '\n')
console.log(`Manifest: ${Object.keys(files).length} files, product ${product}, version ${manifest.version}, commit ${revision.slice(0, 12)}, dirty=${dirty}`)
