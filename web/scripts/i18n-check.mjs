#!/usr/bin/env node
// 未翻译检查：1) 英文缺键/多余键；2) 占位符不一致；3) 代码引用了不存在的键；4) 源码中残留未抽取的中文字面量。
// 有问题时以非零码退出。新增中文文案后先运行 `python3 scripts/i18n-extract.py` 再补 en-US.json。
import { readFileSync, readdirSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../src', import.meta.url))
const load = (f) => JSON.parse(readFileSync(join(root, 'i18n/locales', f), 'utf8'))
const flat = (obj, prefix = '', out = {}) => { for (const [k, v] of Object.entries(obj)) typeof v === 'object' ? flat(v, `${prefix}${k}.`, out) : (out[prefix + k] = v); return out }
const zh = flat(load('zh-CN.json')), en = flat(load('en-US.json'))
const problems = []
// 哈希 key 已全部迁移为语义 key（如 uxImprove.more），额度归零：
// 新增文案必须使用语义 key；这条计数用于拦住从旧分支或旧脚本带回来的 kxxxxxx。
const LEGACY_HASHED_KEY_BUDGET = 0
const hashedKeys = Object.keys(zh).filter(key => /(^|\.)k[0-9a-f]{6}$/.test(key))
if (hashedKeys.length > LEGACY_HASHED_KEY_BUDGET) {
  problems.push(`hashed i18n keys increased: ${hashedKeys.length} > ${LEGACY_HASHED_KEY_BUDGET}; use semantic keys for new text (e.g. uxImprove.*)`)
}
for (const k of Object.keys(zh)) {
  if (!(k in en)) problems.push(`missing en-US: ${k} = ${zh[k]}`)
  else if (!en[k].trim()) problems.push(`empty en-US: ${k}`)
  else {
    const ph = (s) => (s.match(/\{\d+\}|\{'.'\}/g) ?? []).sort().join(',')
    if (ph(zh[k]) !== ph(en[k])) problems.push(`placeholder mismatch: ${k}: "${zh[k]}" vs "${en[k]}"`)
  }
}
for (const k of Object.keys(en)) if (!(k in zh)) problems.push(`stale en-US key: ${k}`)

const loadFlow = async (f) => (await import(join(root, 'i18n/locales', f).replace(/^/, 'file://')).catch(() => ({ default: {} }))).default ?? {}
const flowZh = await loadFlow('zh-CN.ts'), flowEn = await loadFlow('en-US.ts')
// 运行时按顶层浅合并 { ...json, ...ts }（见 src/i18n/index.ts）：同一个命名空间两边都有时，
// ts 里的对象会把 json 里同名命名空间整块替换掉，json 那边的文案全部失效，而不只是重复的那几条。
for (const [name, json, flow] of [['zh-CN', load('zh-CN.json'), flowZh], ['en-US', load('en-US.json'), flowEn]]) {
  for (const ns of Object.keys(flow)) if (ns in json) problems.push(`namespace in both ${name}.json and ${name}.ts (shallow merge drops the json side): ${ns}`)
}
const hand = new Set(Object.keys(flat(flowZh)))
const handEn = new Set(Object.keys(flat(flowEn)))
for (const k of hand) if (!handEn.has(k)) problems.push(`missing en-US.ts: ${k}`)
for (const k of handEn) if (!hand.has(k)) problems.push(`stale en-US.ts key: ${k}`)

// 服务端直接下发前端 key（协议表单的 labelKey/helpKey 等），改名或删 key 时前端检查看不到这些引用。
const serverRoot = fileURLToPath(new URL('../../src', import.meta.url))
const serverFiles = []
const walkServer = (d) => { for (const f of readdirSync(d)) { const p = join(d, f); if (statSync(p).isDirectory()) { if (!['bin', 'obj'].includes(f)) walkServer(p) } else if (f.endsWith('.cs')) serverFiles.push(p) } }
try { walkServer(serverRoot) } catch { /* 只检出前端时跳过 */ }
const i18nNamespaces = new Set([...Object.keys(load('zh-CN.json')), ...Object.keys(flowZh)])
for (const f of serverFiles) {
  const src = readFileSync(f, 'utf8')
  for (const m of src.matchAll(/\b\w*Key\s*[:=]\s*"([A-Za-z]\w*)\.([\w.]+)"/g)) {
    const key = `${m[1]}.${m[2]}`
    if (i18nNamespaces.has(m[1]) && !(key in zh) && !hand.has(key)) problems.push(`unknown key in server ${relative(serverRoot, f)}: ${key}`)
  }
}

const files = []
const walk = (d) => { for (const f of readdirSync(d)) { const p = join(d, f); if (statSync(p).isDirectory()) { if (f !== 'i18n') walk(p) } else if (/\.(vue|ts)$/.test(f) && !f.endsWith('.d.ts')) files.push(p) } }
walk(root)
for (const f of files) {
  const src = readFileSync(f, 'utf8')
  for (const m of src.matchAll(/(?:\$t|\btr|\bt)\(\s*'([\w.]+)'/g)) if (!(m[1] in zh) && !hand.has(m[1]) && !m[1].startsWith('flow.')) problems.push(`unknown key in ${relative(root, f)}: ${m[1]}`)
  // *.test.ts 里的中文是断言期望值（例如断言中文页面名），不是待抽取的界面文案；
  // 翻译它反而会让断言失去意义。测试文件仍参与上面的 missing/hashed key 检查。
  if (f.endsWith('.test.ts')) continue
  // 兼容 CRLF 检出：split('\n') 会留下 '\r'，而正则的 . 不匹配 \r，
  // 导致下面的注释剥离失效、把中文注释误报成未翻译字面量。
  src.split(/\r?\n/).forEach((line, i) => {
    if (line.includes('i18n-ignore')) return
    const code = line.replace(/\/\/.*$/, '').replace(/<!--.*?-->/g, '').replace(/\/\*.*?\*\//g, '')
    if (/^\s*\*/.test(code)) return
    if (/[\u4e00-\u9fff]/.test(code)) problems.push(`untranslated literal ${relative(root, f)}:${i + 1}: ${line.trim().slice(0, 100)}`)
  })
}
if (problems.length) { console.error(problems.join('\n')); console.error(`\n${problems.length} i18n problem(s)`); process.exit(1) }
console.log(`i18n ok: ${Object.keys(zh).length} keys, ${files.length} files`)
