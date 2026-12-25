#!/usr/bin/env node
// 从 /openapi/v1.json 生成按路径域拆分的 TypeScript 契约（src/api/contract.ts + src/api/generated/）。
// 用法：node scripts/generate-api-types.mjs [--url http://127.0.0.1:5080] [--file openapi.json] [--root src/api]
import { readFile, writeFile, mkdir, readdir, rm } from 'node:fs/promises'
import { dirname, resolve } from 'node:path'
import { generateFromSchema } from './api-contract-generator.mjs'

const args = process.argv.slice(2)
const arg = (name, fallback) => {
  const index = args.indexOf(`--${name}`)
  return index >= 0 && args[index + 1] ? args[index + 1] : fallback
}
const file = arg('file', null)
const url = arg('url', process.env.OPENAPI_URL ?? 'http://127.0.0.1:5080')
const root = resolve(arg('root', 'src/api'))

let schema
if (file) {
  schema = JSON.parse(await readFile(resolve(file), 'utf8'))
} else {
  const response = await fetch(new URL('/openapi/v1.json', url))
  if (!response.ok) throw new Error(`GET ${url}/openapi/v1.json 返回 ${response.status}；先启动服务端或改用 --file`)
  schema = await response.json()
}

const files = await generateFromSchema(schema)
const domainDir = resolve(root, 'generated/domains')
const expected = new Set([...files.keys()].filter(key => key.startsWith('generated/domains/')).map(key => key.split('/').pop()))
try {
  for (const name of await readdir(domainDir)) {
    if (name.endsWith('.ts') && !expected.has(name)) await rm(resolve(domainDir, name))
  }
} catch (error) {
  if (error.code !== 'ENOENT') throw error
}

for (const [relative, content] of files) {
  const target = resolve(root, relative)
  await mkdir(dirname(target), { recursive: true })
  await writeFile(target, content, 'utf8')
}
console.log(`[api-types] 写出 ${files.size} 个契约文件（${Object.keys(schema.paths ?? {}).length} 条路径，${Object.keys(schema.components?.schemas ?? {}).length} 个 schema）`)
