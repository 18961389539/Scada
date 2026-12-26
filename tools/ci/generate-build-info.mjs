#!/usr/bin/env node
// 生成统一的 build-info.json。schema 条数从迁移清单读取，确保发布包、接口与文档基线一致。
// 用法：node tools/ci/generate-build-info.mjs --output <path> [--version <v>] [--commit <sha>] [--build-time <iso>]
import { execFileSync } from 'node:child_process'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'

export const REPO_ROOT = resolve(import.meta.dirname, '../..')
const COMMIT_PATTERN = /^[0-9a-f]{7,40}$/i

function throwError(message) { throw new Error(message) }

export function readMigrationManifest(root = REPO_ROOT, ref = '') {
  if (ref && COMMIT_PATTERN.test(ref)) {
    try {
      return JSON.parse(execFileSync('git', ['-C', root, 'show', `${ref}:tools/migration-baseline/manifest.json`], {
        encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore']
      }))
    } catch { /* 浅克隆或单提交检出时回退到工作树清单 */ }
  }
  const path = join(root, 'tools', 'migration-baseline', 'manifest.json')
  if (!existsSync(path)) throw new Error(`缺少迁移清单：${path}`)
  return JSON.parse(readFileSync(path, 'utf8'))
}

export function readMigrationSchema(root = REPO_ROOT, ref = '') {
  const manifest = readMigrationManifest(root, ref)
  const contexts = manifest.contexts ?? {}
  const schema = {}
  for (const [key, name] of [['config', 'Config'], ['runtime', 'Runtime'], ['history', 'History']]) {
    const count = contexts[name]?.count
    if (!Number.isInteger(count) || count < 0) throw new Error(`迁移清单缺少 ${name}.count`)
    schema[key] = String(count)
  }
  return schema
}

export function readSdkVersion(root = REPO_ROOT) {
  const path = join(root, 'global.json')
  if (!existsSync(path)) throw new Error(`缺少 global.json：${path}`)
  let sdk
  try { sdk = String(JSON.parse(readFileSync(path, 'utf8'))?.sdk?.version ?? '').trim() }
  catch (error) { throw new Error(`global.json 无法解析：${error.message}`) }
  if (!/^\d+\.\d+\.\d+$/.test(sdk)) throw new Error(`global.json 的 sdk.version 无效：${sdk || '(空)'}`)
  return sdk
}

export function normalizeCommit(value) {
  const commit = String(value ?? '').trim().toLowerCase()
  if (!COMMIT_PATTERN.test(commit)) throw new Error(`提交号格式无效：${value ?? '(空)'}`)
  return commit.slice(0, 7)
}

export function validateBuildInfo(info, source = 'build-info.json') {
  if (!info || typeof info !== 'object') throw new Error(`${source} 不是对象`)
  for (const field of ['product', 'version', 'commit', 'buildTime']) {
    if (typeof info[field] !== 'string' || !info[field].trim()) throw new Error(`${source} 缺少 ${field}`)
  }
  if (!COMMIT_PATTERN.test(info.commit)) throw new Error(`${source} 的 commit 格式无效`)
  if (Number.isNaN(Date.parse(info.buildTime))) throw new Error(`${source} 的 buildTime 不是 ISO 8601 时间`)
  const schema = info.schema
  if (!schema || typeof schema !== 'object') throw new Error(`${source} 缺少 schema`)
  for (const key of ['config', 'runtime', 'history']) {
    if (typeof schema[key] !== 'string' || !/^\d+$/.test(schema[key])) {
      throw new Error(`${source} 的 schema.${key} 必须是非负整数字符串`)
    }
  }
  if (info.sdk !== undefined && (typeof info.sdk !== 'string' || !/^\d+\.\d+\.\d+$/.test(info.sdk))) {
    throw new Error(`${source} 的 sdk 必须为 x.y.z（与 global.json 一致）`)
  }
  return info
}

export function createBuildInfo({ version, commit, buildTime, product = 'Scada', sdk, root = REPO_ROOT }) {
  if (!version || !String(version).trim()) throw new Error('version 不能为空')
  const timestamp = buildTime ?? new Date().toISOString()
  if (Number.isNaN(Date.parse(timestamp))) throw new Error(`buildTime 格式无效：${timestamp}`)
  return validateBuildInfo({
    product,
    version: String(version).trim(),
    commit: normalizeCommit(commit),
    buildTime: timestamp,
    sdk: sdk ?? readSdkVersion(root),
    schema: readMigrationSchema(root)
  })
}

export function writeBuildInfo(path, info) {
  validateBuildInfo(info)
  mkdirSync(dirname(resolve(path)), { recursive: true })
  writeFileSync(path, `${JSON.stringify(info, null, 2)}\n`, 'utf8')
}

function gitCommit() {
  try {
    return execFileSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim()
  } catch {
    return ''
  }
}

if (process.argv[1] && resolve(process.argv[1]) === resolve(import.meta.filename)) {
  const args = process.argv.slice(2)
  const option = name => {
    const index = args.indexOf(`--${name}`)
    return index >= 0 ? args[index + 1] : undefined
  }
  const output = resolve(option('output') ?? throwError('--output is required'))
  const baselinePath = resolve(option('baseline') ?? join(REPO_ROOT, 'build-info.json'))
  const baseline = existsSync(baselinePath) ? JSON.parse(readFileSync(baselinePath, 'utf8')) : {}
  const schema = readMigrationSchema(REPO_ROOT)
  // 以当前工作树迁移清单为事实源（CI 在提交检出后工作树即该提交内容；本地未提交迁移也需要先同步 build-info）。
  if (baseline.schema && Object.entries(schema).some(([key, value]) => String(baseline.schema[key]) !== value)) {
    throw new Error('build-info.json 的 schema 与 tools/migration-baseline/manifest.json 不一致，先同步基线文件')
  }
  const version = option('version') ?? process.env.SCADA_VERSION ?? baseline.version
  if (!version) throw new Error('缺少 version（--version、SCADA_VERSION 或 build-info.json）')
  const commit = option('commit') ?? process.env.SCADA_COMMIT ?? process.env.GITHUB_SHA ?? (gitCommit() || baseline.commit)
  const buildInfo = createBuildInfo({
    version,
    commit,
    buildTime: option('build-time') ?? process.env.SCADA_BUILD_TIME,
    product: option('product') ?? baseline.product ?? 'Scada',
    sdk: option('sdk') ?? process.env.SCADA_SDK ?? readSdkVersion(REPO_ROOT)
  })
  writeBuildInfo(output, buildInfo)
  console.log(`[build-info] ${buildInfo.product} ${buildInfo.version} @ ${buildInfo.commit} -> ${output}（sdk ${buildInfo.sdk}，schema ${buildInfo.schema.config}/${buildInfo.schema.runtime}/${buildInfo.schema.history}）`)
}
