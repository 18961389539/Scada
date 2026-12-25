// 由 OpenAPI 模式生成按路径域拆分的 TypeScript 契约文件。
// 单一事实源：generate-api-types.mjs 与 check-api-contract.mjs 共用本模块。
import openapiTS, { astToString } from 'openapi-typescript'

const HEADER = '// 由 scripts/generate-api-types.mjs 从 /openapi/v1.json 生成，请勿手改。\n'
const DOMAIN_FILES = 'generated/domains'

function domainOf(path) {
  const segments = path.split('/').filter(Boolean)
  const a = segments[1] ?? 'root'
  const b = segments[2] ?? ''
  if (a === 'v1') return 'external-v1'
  if (a === 'api' || a === 'health' || a === 'metrics') return b && !b.startsWith('{') ? b : a
  return a
}

function pascal(value) {
  return value.split(/[^a-zA-Z0-9]+/).filter(Boolean)
    .map(part => part[0].toUpperCase() + part.slice(1)).join('') || 'Misc'
}

function sliceBetween(text, start, end, label) {
  const from = text.indexOf(start)
  if (from < 0) throw new Error(`OpenAPI 生成结果缺少 ${label} 起始标记`)
  const to = end ? text.indexOf(end, from + start.length) : text.length
  if (to < 0) throw new Error(`OpenAPI 生成结果缺少 ${label} 结束标记`)
  return text.slice(from, to).trimEnd()
}

function reachableSchemas(selectedPaths, allSchemas) {
  const found = new Set()
  const queue = []
  const scan = value => {
    const text = typeof value === 'string' ? value : JSON.stringify(value)
    if (!text) return
    for (const match of text.matchAll(/#\/components\/schemas\/([^"/]+)/g)) {
      if (!found.has(match[1])) { found.add(match[1]); queue.push(match[1]) }
    }
  }
  scan(selectedPaths)
  while (queue.length) {
    const name = queue.shift()
    if (allSchemas[name]) scan(allSchemas[name])
  }
  return Object.fromEntries([...found].filter(name => allSchemas[name]).sort().map(name => [name, allSchemas[name]]))
}

function pickDomains(paths) {
  const counts = new Map()
  for (const path of Object.keys(paths)) {
    const domain = domainOf(path)
    counts.set(domain, (counts.get(domain) ?? 0) + 1)
  }
  const groups = new Map()
  for (const path of Object.keys(paths)) {
    const domain = domainOf(path)
    const name = (counts.get(domain) ?? 0) >= 4 ? domain : 'misc'
    if (!groups.has(name)) groups.set(name, [])
    groups.get(name).push(path)
  }
  return [...groups.entries()].sort(([a], [b]) => a.localeCompare(b))
}

/**
 * 生成完整契约文件集：Map<相对 src/api 的路径, 文件内容>。
 * 兼容旧导出：contract.ts 仍导出 paths / operations / components / webhooks / $defs。
 */
export async function generateFromSchema(schema) {
  // openapi-typescript 会就地裁剪/打包传入的 schema；每次调用传入深拷贝，
  // 保证分组与 schema 计数始终基于完整 OpenAPI 原文。
  const original = structuredClone(schema)
  const files = new Map()
  const paths = original.paths ?? {}

  const fullAst = astToString(await openapiTS(structuredClone(original)))
  const componentsBlock = sliceBetween(fullAst, 'export interface components {', '\nexport type $defs =', 'components')
  const webhooksBlock = sliceBetween(fullAst, 'export type webhooks =', '\nexport interface components {', 'webhooks')
  const defsBlock = sliceBetween(fullAst, 'export type $defs =', '\nexport interface operations {', '$defs')
  files.set('generated/components.ts', `${HEADER}\n${componentsBlock}\n\n${webhooksBlock}\n\n${defsBlock}\n`)

  const groups = pickDomains(paths)
  const barrelImports = []
  const pathExtends = []
  const operationExtends = []
  for (const [domain, pathKeys] of groups) {
    const selected = Object.fromEntries(pathKeys.sort().map(key => [key, paths[key]]))
    const subset = {
      ...original,
      paths: selected,
      components: { ...(original.components ?? {}), schemas: reachableSchemas(selected, original.components?.schemas ?? {}) },
      webhooks: {}
    }
    const ast = astToString(await openapiTS(structuredClone(subset)))
    const domainOperations = `${pascal(domain)}Operations`
    const pathsBlock = sliceBetween(ast, 'export interface paths {', '\nexport type webhooks =', 'paths')
      .replace('export interface paths {', `export interface ${pascal(domain)}Paths {`)
      .replaceAll('operations[', `${domainOperations}[`)
    const operationsBlock = ast.includes('export interface operations {')
      ? sliceBetween(ast, 'export interface operations {', null, 'operations')
          .replace('export interface operations {', `export interface ${domainOperations} {`)
          .replaceAll('operations[', `${domainOperations}[`)
      : `export interface ${domainOperations} {}`
    const file = `${DOMAIN_FILES}/${domain}.ts`
    files.set(file, `${HEADER}\nimport type { components } from '../components'\n\n${pathsBlock}\n\n${operationsBlock}\n`)
    barrelImports.push(`import type { ${pascal(domain)}Paths, ${pascal(domain)}Operations } from './${file.replace(/\.ts$/, '')}'`)
    pathExtends.push(`${pascal(domain)}Paths`)
    operationExtends.push(`${pascal(domain)}Operations`)
  }

  files.set('contract.ts', [
    HEADER,
    "export type { components, webhooks, $defs } from './generated/components'",
    ...barrelImports,
    `export interface paths extends ${pathExtends.join(', ')} {}`,
    `export interface operations extends ${operationExtends.join(', ')} {}`,
    ''
  ].join('\n'))
  return files
}
