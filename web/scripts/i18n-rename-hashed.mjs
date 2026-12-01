#!/usr/bin/env node
// 把自动抽取留下的哈希 key（如 navMenu.k8a1840）按英文文案改成语义 key（navMenu.screenCatalog），
// 同步改写前端源码、Playwright 用例和服务端 C#（协议表单的 labelKey 等直接引用前端 key），
// 并把 i18n-check 的哈希 key 预算降到新的存量。默认只打印映射，加 --write 才落盘。
// 用法：node scripts/i18n-rename-hashed.mjs --namespace navMenu,index [--write]
import { readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const web = fileURLToPath(new URL('..', import.meta.url))
const repo = resolve(web, '..')
const locales = join(web, 'src/i18n/locales')
const args = process.argv.slice(2)
const write = args.includes('--write')
const nsIndex = args.indexOf('--namespace')
const namespaces = nsIndex >= 0 ? (args[nsIndex + 1] ?? '').split(',').map(s => s.trim()).filter(Boolean) : []
if (!namespaces.length) {
  console.error('用法：node scripts/i18n-rename-hashed.mjs --namespace <ns[,ns...]> [--write]')
  process.exit(2)
}

const HASHED = /^k[0-9a-f]{6}$/
const readJson = (name) => {
  const text = readFileSync(join(locales, name), 'utf8')
  return { text, eol: text.includes('\r\n') ? '\r\n' : '\n', data: JSON.parse(text) }
}
const zh = readJson('zh-CN.json'), en = readJson('en-US.json')
const flowZh = (await import(pathToFileURL(join(locales, 'zh-CN.ts')).href)).default

const STOP = new Set(['a', 'an', 'the', 'of', 'to', 'for', 'and', 'or', 'is', 'are', 'be', 'on', 'in', 'at', 'this', 'that', 'it'])
function semanticName(text) {
  const words = String(text)
    .replace(/\{[^}]*\}/g, ' ')
    .replace(/[^A-Za-z0-9]+/g, ' ')
    .trim().split(/\s+/).filter(Boolean)
  const meaningful = words.filter(w => !STOP.has(w.toLowerCase()))
  const picked = (meaningful.length ? meaningful : words).slice(0, 5)
  const name = picked.map((w, i) => {
    const lower = w.toLowerCase()
    return i === 0 ? lower : lower[0].toUpperCase() + lower.slice(1)
  }).join('')
  return /^[a-z]/.test(name) ? name : `text${name ? name[0].toUpperCase() + name.slice(1) : ''}`
}

const mapping = new Map()
for (const ns of namespaces) {
  const zhNs = zh.data[ns], enNs = en.data[ns]
  if (!zhNs || !enNs) { console.error(`命名空间不存在：${ns}`); process.exit(2) }
  const taken = new Set([...Object.keys(zhNs), ...Object.keys(flowZh[ns] ?? {})].filter(key => !HASHED.test(key)))
  for (const key of Object.keys(zhNs)) {
    if (!HASHED.test(key) || typeof zhNs[key] !== 'string') continue
    const base = semanticName(enNs[key] ?? '')
    let name = base, n = 2
    while (taken.has(name)) name = `${base}${n++}`
    taken.add(name)
    mapping.set(`${ns}.${key}`, `${ns}.${name}`)
  }
}

if (!mapping.size) { console.log('没有需要改名的哈希 key'); process.exit(0) }
for (const [from, to] of mapping) console.log(`${from} -> ${to}    ${JSON.stringify(en.data[from.split('.')[0]][from.split('.')[1]]).slice(0, 80)}`)

const renameKeys = (doc) => {
  for (const ns of namespaces) {
    const next = {}
    for (const [key, value] of Object.entries(doc.data[ns])) next[mapping.get(`${ns}.${key}`)?.split('.')[1] ?? key] = value
    doc.data[ns] = next
  }
  return JSON.stringify(doc.data, null, 2).replace(/\n/g, doc.eol) + doc.eol
}

const skipDirs = new Set(['node_modules', 'dist', 'bin', 'obj', '.git', 'test-results', 'TestResults', 'i18n'])
const files = []
const walk = (dir, pattern) => {
  for (const name of readdirSync(dir)) {
    const path = join(dir, name)
    if (statSync(path).isDirectory()) { if (!skipDirs.has(name)) walk(path, pattern) }
    else if (pattern.test(name) && name !== 'contract.ts') files.push(path)
  }
}
walk(join(web, 'src'), /\.(ts|vue)$/)
walk(join(web, 'tests'), /\.ts$/)
walk(join(repo, 'src'), /\.cs$/)
walk(join(repo, 'tests'), /\.cs$/)

const pattern = new RegExp(`\\b(?:${namespaces.join('|')})\\.k[0-9a-f]{6}\\b`, 'g')
const changed = []
for (const file of files) {
  const text = readFileSync(file, 'utf8')
  const next = text.replace(pattern, match => mapping.get(match) ?? match)
  if (next !== text) changed.push([file, next])
}
console.log(`\n${mapping.size} 个 key，涉及 ${changed.length} 个源码文件`)
for (const [file] of changed) console.log(`  ${relative(repo, file)}`)

if (!write) { console.log('\n（预览模式，加 --write 落盘）'); process.exit(0) }
writeFileSync(join(locales, 'zh-CN.json'), renameKeys(zh), 'utf8')
writeFileSync(join(locales, 'en-US.json'), renameKeys(en), 'utf8')
for (const [file, next] of changed) writeFileSync(file, next, 'utf8')

const flatKeys = (obj, prefix = '') => Object.entries(obj).flatMap(([k, v]) => typeof v === 'object' && v ? flatKeys(v, `${prefix}${k}.`) : [`${prefix}${k}`])
const remaining = flatKeys(zh.data).filter(key => /(^|\.)k[0-9a-f]{6}$/.test(key)).length
const checkPath = join(web, 'scripts/i18n-check.mjs')
const check = readFileSync(checkPath, 'utf8')
writeFileSync(checkPath, check.replace(/const LEGACY_HASHED_KEY_BUDGET = \d+/, `const LEGACY_HASHED_KEY_BUDGET = ${remaining}`), 'utf8')
console.log(`\n已写入；哈希 key 预算降到 ${remaining}`)
