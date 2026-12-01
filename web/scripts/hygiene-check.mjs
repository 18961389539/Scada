#!/usr/bin/env node
// 轻量卫生检查：不引入 lint 依赖，只守住几条“只会单向变坏”的指标。
// 阈值是棘轮：可以往下调，往上调必须在 PR 里说明原因。
// 等 ESLint 依赖可以正常安装后，这个脚本由 eslint 接管（规则见 docs/quality/full-review-2026-11.md）。
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../src', import.meta.url))

// 当前实测值：0 处 any（ScreenPropertiesPanel / AlarmAnalyticsView 已类型化），0 处 console.log。
// 额度是棘轮：清理后同步下调，不允许上调；新增 any 必须改用具体类型或带类型守卫的 unknown。
// tokenColor：.vue 样式块里写死、但 style.css 已有同值变量的颜色（应改用 var(--scada-*) / var(--console-*)）。
// longTemplateLine：模板里超过 300 字符的行。剩下的多是一整段 {{ }} 表达式，应改成计算属性而不是硬折行。
const BUDGET = { any: 0, consoleLog: 0, tokenColor: 0, longTemplateLine: 18 }
const LONG_LINE = 300

const themeSource = readFileSync(join(root, 'style.css'), 'utf8')
const rootBlock = themeSource.match(/:root\s*\{([\s\S]*?)\n\}/)?.[1] ?? ''
const tokenByColor = new Map()
for (const [, name, hex] of rootBlock.matchAll(/(--(?:scada|console)-[\w-]+)\s*:\s*(#[0-9a-fA-F]{6})\s*;/g)) {
  if (!tokenByColor.has(hex.toLowerCase())) tokenByColor.set(hex.toLowerCase(), name)
}

const files = []
const walk = (dir) => {
  for (const name of readdirSync(dir)) {
    const path = join(dir, name)
    if (statSync(path).isDirectory()) walk(path)
    else if (/\.(vue|ts)$/.test(name) && !name.endsWith('.d.ts')) files.push(path)
  }
}
walk(root)

let any = 0
let consoleLog = 0
let tokenColor = 0
let longTemplateLine = 0
const offenders = []
for (const file of files) {
  const source = readFileSync(file, 'utf8')
  const anyHits = source.match(/:\s*any\b|\bas any\b|<any\b|\bany\s*>/g) ?? []
  const logHits = source.match(/console\.(log|debug)\(/g) ?? []
  if (anyHits.length) offenders.push([anyHits.length, 'any', relative(root, file)])
  any += anyHits.length
  consoleLog += logHits.length
  if (file.endsWith('.vue')) {
    // var(--x, #fallback) 里的兜底值不算
    const styles = [...source.matchAll(/<style[^>]*>([\s\S]*?)<\/style>/g)].map(match => match[1]).join('\n').replace(/var\([^()]*\)/g, '')
    const colorHits = (styles.match(/#[0-9a-fA-F]{6}\b/g) ?? []).filter(hex => tokenByColor.has(hex.toLowerCase()))
    if (colorHits.length) offenders.push([colorHits.length, `color (${[...new Set(colorHits.map(hex => tokenByColor.get(hex.toLowerCase())))].join(', ')})`, relative(root, file)])
    tokenColor += colorHits.length
    const template = source.replace(/\r\n/g, '\n').match(/^<template>\n([\s\S]*?)\n<\/template>/m)?.[1] ?? ''
    const longLines = template.split('\n').filter(line => line.length > LONG_LINE).length
    if (longLines) offenders.push([longLines, `template line > ${LONG_LINE}`, relative(root, file)])
    longTemplateLine += longLines
  }
}

const problems = []
if (any > BUDGET.any) problems.push(`any: ${any} > ${BUDGET.any}`)
if (consoleLog > BUDGET.consoleLog) problems.push(`console.log: ${consoleLog} > ${BUDGET.consoleLog}`)
if (tokenColor > BUDGET.tokenColor) problems.push(`token colors: ${tokenColor} > ${BUDGET.tokenColor}`)
if (longTemplateLine > BUDGET.longTemplateLine) problems.push(`long template lines: ${longTemplateLine} > ${BUDGET.longTemplateLine}`)
if (problems.length) {
  console.error('卫生检查未通过：' + problems.join('；'))
  console.error('超出定额的文件：')
  for (const [count, kind, file] of offenders.sort((a, b) => b[0] - a[0]).slice(0, 10)) {
    console.error(`  ${String(count).padStart(3)} ${kind}  ${file}`)
  }
  console.error('\n要么改掉新增的用法，要么在 scripts/hygiene-check.mjs 里写明为什么放宽定额。')
  process.exit(1)
}

console.log(`hygiene ok: any=${any}/${BUDGET.any}, console.log=${consoleLog}/${BUDGET.consoleLog}, token colors=${tokenColor}/${BUDGET.tokenColor}, long template lines=${longTemplateLine}/${BUDGET.longTemplateLine}, ${files.length} files`)
