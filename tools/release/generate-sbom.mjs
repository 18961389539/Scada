#!/usr/bin/env node
// 为每个发布包生成 CycloneDX 1.5 SBOM 与结构化依赖清单 dependencies.json。
// 依赖事实来源：发布目录内的 *.deps.json（NuGet/项目程序集）、*.scadapack（行业模板）、
// 可选的 web/package-lock.json（随服务端发布的前端生产依赖），不依赖外部工具或联网。
import { createHash } from 'node:crypto'
import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { basename, join, relative, resolve } from 'node:path'

const args = process.argv.slice(2)
const option = name => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 ? args[index + 1] : undefined
}
const rootArg = args.find(arg => !arg.startsWith('--') && !args[args.indexOf(arg) - 1]?.startsWith('--'))
if (!rootArg) {
  throw new Error('Usage: node generate-sbom.mjs <package-directory> --product <name> --version <v> --commit <sha> [--runtime <rid>] [--build <n>] [--web-lock <path>] [--extra-components <json>]')
}
const root = resolve(rootArg)
if (!existsSync(root) || !readdirSync(root, { withFileTypes: true }).some(entry => entry.isFile())) {
  throw new Error(`发布目录不存在或为空：${root}`)
}
const product = option('product') ?? throwError('--product is required')
const version = option('version') ?? throwError('--version is required')
const commit = option('commit') ?? throwError('--commit is required')
const runtime = option('runtime') ?? ''
const build = option('build') ?? process.env.GITHUB_RUN_NUMBER ?? 'local'
const webLock = option('web-lock')
const extraComponents = option('extra-components')

function throwError(message) { throw new Error(message) }
function sha256(bytes) { return createHash('sha256').update(bytes).digest('hex') }
function walk(directory) {
  const results = []
  for (const entry of readdirSync(directory, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
    if (entry.name === 'obj' || entry.name === 'bin' || entry.name === 'node_modules') continue
    const path = join(directory, entry.name)
    if (entry.isSymbolicLink()) throw new Error(`发布包不允许包含符号链接：${path}`)
    if (entry.isDirectory()) results.push(...walk(path))
    else results.push(path)
  }
  return results
}

const components = new Map()
const sources = new Set()
const edges = new Map()
function addComponent(component) {
  const ref = component['bom-ref']
  if (!components.has(ref)) components.set(ref, component)
}
function addEdge(from, to) {
  if (!edges.has(from)) edges.set(from, new Set())
  if (to) edges.get(from).add(to)
}

const files = walk(root)
const appRef = `${product}@${version}`
addComponent({
  type: 'application',
  name: product,
  version,
  'bom-ref': appRef,
  purl: `pkg:generic/${product.toLowerCase()}@${version}`,
  properties: [
    { name: 'scada:commit', value: commit },
    { name: 'scada:build', value: build },
    ...(runtime ? [{ name: 'scada:runtime', value: runtime }] : [])
  ]
})

for (const file of files) {
  const name = basename(file)
  const rel = relative(root, file).replaceAll('\\', '/')
  if (name.endsWith('.deps.json')) {
    sources.add(rel)
    let deps
    try { deps = JSON.parse(readFileSync(file, 'utf8')) } catch (error) { throw new Error(`${rel} 不是有效 JSON：${error.message}`) }
    const libraries = deps.libraries ?? {}
    const targets = deps.targets ?? {}
    for (const [targetName, target] of Object.entries(targets)) {
      for (const [key, entry] of Object.entries(target)) {
        const slash = key.lastIndexOf('/')
        const libName = slash > 0 ? key.slice(0, slash) : key
        const libVersion = slash > 0 ? key.slice(slash + 1) : ''
        const library = libraries[key] ?? {}
        const isProject = library.type === 'project'
        const ref = `${isProject ? 'pkg:generic' : 'pkg:nuget'}/${libName}@${libVersion}`
        addComponent({
          type: isProject ? 'library' : 'library',
          name: libName,
          version: libVersion,
          'bom-ref': ref,
          purl: ref,
          ...(library.sha512 ? { hashes: [{ alg: 'SHA-512', content: library.sha512 }] } : {})
        })
        addEdge(`${product}@${version}`, ref)
        for (const [depName, depVersion] of Object.entries(entry.dependencies ?? {})) {
          addEdge(ref, `pkg:nuget/${depName}@${depVersion}`)
        }
      }
      void targetName
    }
  } else if (name.endsWith('.scadapack')) {
    sources.add(rel)
    let pack
    try { pack = JSON.parse(readFileSync(file, 'utf8')) } catch (error) { throw new Error(`${rel} 不是有效 JSON：${error.message}`) }
    if (!pack.packId || !pack.version) throw new Error(`${rel} 缺少 packId 或 version`)
    const ref = `pkg:generic/${pack.packId}@${pack.version}`
    addComponent({
      type: 'library', name: pack.packId, version: pack.version, 'bom-ref': ref, purl: ref,
      ...(pack.minProductVersion ? { properties: [{ name: 'scada:minProductVersion', value: pack.minProductVersion }] } : {})
    })
    addEdge(appRef, ref)
    for (const dep of pack.dependencies ?? []) {
      addEdge(ref, typeof dep === 'string' ? dep : `pkg:generic/${dep.id ?? dep.name ?? ''}@${dep.version ?? ''}`)
    }
  }
}

if (webLock && existsSync(webLock)) {
  const rel = relative(process.cwd(), resolve(webLock)).replaceAll('\\', '/')
  sources.add(rel)
  const lock = JSON.parse(readFileSync(webLock, 'utf8'))
  const packages = lock.packages ?? {}
  for (const [path, info] of Object.entries(packages)) {
    if (info.dev || info.optional || !path.startsWith('node_modules/')) continue
    const name = path.startsWith('node_modules/@') ? path.split('node_modules/').slice(-2).join('/') : path.split('node_modules/').pop()
    const pkgVersion = info.version ?? ''
    if (!name || !pkgVersion) continue
    const ref = `pkg:npm/${name}@${pkgVersion}`
    addComponent({ type: 'library', name, version: pkgVersion, 'bom-ref': ref, purl: ref })
    addEdge(appRef, ref)
  }
}

if (extraComponents && existsSync(extraComponents)) {
  sources.add(relative(process.cwd(), resolve(extraComponents)).replaceAll('\\', '/'))
  const extra = JSON.parse(readFileSync(extraComponents, 'utf8'))
  for (const item of extra.components ?? []) {
    if (!item.name || !item.version) continue
    const ref = item.purl ?? `pkg:generic/${item.name}@${item.version}`
    addComponent({ type: item.type ?? 'library', name: item.name, version: item.version, 'bom-ref': ref, purl: ref })
    addEdge(appRef, ref)
  }
}

const sortedComponents = [...components.values()].sort((a, b) => a['bom-ref'].localeCompare(b['bom-ref']))
const dependencies = [...edges.entries()]
  .sort((a, b) => a[0].localeCompare(b[0]))
  .map(([ref, targets]) => ({ ref, dependsOn: [...targets].sort() }))

const dependencyInventory = {
  product,
  version,
  commit,
  runtime,
  build,
  generatedUtc: new Date().toISOString(),
  sources: [...sources].sort(),
  count: sortedComponents.length - 1,
  components: sortedComponents
    .filter(component => component['bom-ref'] !== appRef)
    .map(component => ({ name: component.name, version: component.version, type: component.type, purl: component.purl }))
}

const sbom = {
  bomFormat: 'CycloneDX',
  specVersion: '1.5',
  serialNumber: `urn:uuid:${sha256(`${product}@${version}@${commit}`).slice(0, 32)}`,
  version: 1,
  metadata: {
    timestamp: new Date().toISOString(),
    tools: [{ vendor: 'SCADA', name: 'tools/release/generate-sbom.mjs', version: '1.0' }],
    component: {
      type: 'application',
      name: product,
      version,
      'bom-ref': appRef,
      purl: `pkg:generic/${product.toLowerCase()}@${version}`,
      properties: [
        { name: 'scada:commit', value: commit },
        { name: 'scada:build', value: build },
        ...(runtime ? [{ name: 'scada:runtime', value: runtime }] : [])
      ]
    },
    properties: [{ name: 'scada:dependencySources', value: dependencyInventory.sources.join(',') }]
  },
  components: sortedComponents,
  dependencies
}

const created = new Date().toISOString()
const spdxSlug = value => String(value).replace(/[^A-Za-z0-9.-]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 48) || 'component'
const spdxIdByRef = new Map()
const spdxPackages = sortedComponents.map((component, index) => {
  const isApp = component['bom-ref'] === appRef
  const id = isApp ? 'SPDXRef-Package-App' : `SPDXRef-Package-${String(index).padStart(4, '0')}-${spdxSlug(component.name)}`
  spdxIdByRef.set(component['bom-ref'], id)
  return {
    SPDXID: id,
    name: component.name,
    versionInfo: component.version || '',
    downloadLocation: 'NOASSERTION',
    filesAnalyzed: false,
    licenseConcluded: 'NOASSERTION',
    licenseDeclared: 'NOASSERTION',
    copyrightText: 'NOASSERTION',
    ...(isApp ? { primaryPackagePurpose: 'APPLICATION', comment: `scada:commit=${commit}; scada:build=${build}${runtime ? `; scada:runtime=${runtime}` : ''}` } : {}),
    ...(component.purl ? {
      externalRefs: [{ referenceCategory: 'PACKAGE-MANAGER', referenceType: 'purl', referenceLocator: component.purl }]
    } : {})
  }
})
const spdxRelationships = [
  { spdxElementId: 'SPDXRef-DOCUMENT', relationshipType: 'DESCRIBES', relatedSpdxElement: 'SPDXRef-Package-App' }
]
for (const edge of dependencies) {
  const from = spdxIdByRef.get(edge.ref)
  if (!from) continue
  for (const target of edge.dependsOn) {
    const to = spdxIdByRef.get(target)
    if (to) spdxRelationships.push({ spdxElementId: from, relationshipType: 'DEPENDS_ON', relatedSpdxElement: to })
  }
}
const spdx = {
  spdxVersion: 'SPDX-2.3',
  dataLicense: 'CC0-1.0',
  SPDXID: 'SPDXRef-DOCUMENT',
  name: `${product}@${version}`,
  documentNamespace: `https://scada.invalid/spdx/${encodeURIComponent(product)}/${encodeURIComponent(version)}/${encodeURIComponent(commit)}`,
  creationInfo: {
    created,
    creators: ['Tool: tools/release/generate-sbom.mjs-1.0', 'Organization: SCADA']
  },
  documentDescribes: ['SPDXRef-Package-App'],
  packages: spdxPackages,
  relationships: spdxRelationships
}

writeFileSync(join(root, 'dependencies.json'), JSON.stringify(dependencyInventory, null, 2) + '\n')
writeFileSync(join(root, 'sbom.cdx.json'), JSON.stringify(sbom, null, 2) + '\n')
writeFileSync(join(root, 'sbom.spdx.json'), JSON.stringify(spdx, null, 2) + '\n')
console.log(`SBOM: ${dependencyInventory.count} dependencies from ${dependencyInventory.sources.length} sources -> ${join(root, 'sbom.cdx.json')} + ${join(root, 'sbom.spdx.json')}`)
