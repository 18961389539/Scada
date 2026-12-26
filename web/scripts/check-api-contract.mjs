#!/usr/bin/env node
// 契约漂移门禁：拉起一个临时服务端，拉取 /openapi/v1.json，重新生成 contract.ts 并与仓库版本比对。
// 服务端产物需先构建：npm run test:e2e:build（CI 里由前一步完成）。
// 用法：node scripts/check-api-contract.mjs [--update]
import { spawn, execFileSync } from 'node:child_process'
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { join, relative, resolve } from 'node:path'
import { generateFromSchema } from './api-contract-generator.mjs'

const update = process.argv.includes('--update')
const serverDll = resolve('../src/Scada.Server/bin/Release/net10.0/Scada.Server.dll')
const contractRoot = resolve('src/api')
if (!existsSync(serverDll)) {
  console.error(`[api-contract] 缺少 ${serverDll}；先运行 npm run test:e2e:build`)
  process.exit(1)
}

const freePort = () => new Promise((done, reject) => {
  const probe = createServer()
  probe.once('error', reject)
  probe.listen({ port: 0, host: '127.0.0.1', exclusive: true }, () => {
    const { port } = probe.address()
    probe.close(error => error ? reject(error) : done(port))
  })
})

const port = await freePort()
const root = mkdtempSync(join(tmpdir(), 'scada-contract-'))
const child = spawn('dotnet', [serverDll,
  `--urls`, `http://127.0.0.1:${port}`,
  `--Scada:DataRoot=${root}`,
  `--Scada:ConfigDbPath=${join(root, 'config.db')}`,
  `--Scada:RuntimeDbPath=${join(root, 'runtime.db')}`,
  `--Scada:HistoryRoot=${join(root, 'history')}`,
  `--Scada:BackupRoot=${join(root, 'backups')}`,
  `--Scada:LogRoot=${join(root, 'logs')}`,
  '--Scada:SeedDemoData=false',
  '--Scada:RequirePasswordChangeOnFirstLogin=false'
], {
  windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'],
  env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development', SCADA_NO_TRAY: '1', SCADA_NO_BROWSER: '1' }
})

let log = ''
const collect = data => { log = (log + String(data)).slice(-16384) }
child.stdout.on('data', collect)
child.stderr.on('data', collect)

const stop = () => new Promise(done => {
  if (child.exitCode !== null || child.signalCode !== null) return done()
  const timer = setTimeout(() => {
    if (process.platform === 'win32' && child.pid) {
      try { execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore' }) } catch { }
    }
    done()
  }, 5000)
  child.once('exit', () => { clearTimeout(timer); done() })
  child.kill()
})

try {
  const deadline = Date.now() + 60000
  let healthy = false
  while (Date.now() < deadline && !healthy) {
    if (child.exitCode !== null) break
    try {
      // /health 需要登录，且连续轮询会触发限流；/health/live 是匿名、不限流的存活探针。
      const response = await fetch(`http://127.0.0.1:${port}/health/live`, { signal: AbortSignal.timeout(1000) })
      healthy = response.ok
    } catch { }
    if (!healthy) await new Promise(done => setTimeout(done, 200))
  }
  if (!healthy) throw new Error(`临时服务端未就绪：\n${log}`)

  const response = await fetch(`http://127.0.0.1:${port}/openapi/v1.json`)
  if (!response.ok) throw new Error(`GET /openapi/v1.json 返回 ${response.status}`)
  const schema = await response.json()

  // 内部 API 兼容策略：当前版本必须出现在可机读元数据与变更日志中，
  // 任何已弃用版本都必须给出明确 Sunset 日期（至少 180 天公告期）。
  const compatibilityResponse = await fetch(`http://127.0.0.1:${port}/api/system/api-compatibility`)
  if (!compatibilityResponse.ok)
    throw new Error(`GET /api/system/api-compatibility 返回 ${compatibilityResponse.status}`)
  const compatibility = await compatibilityResponse.json()
  const apiVersion = typeof compatibility.apiVersion === 'string' ? compatibility.apiVersion : ''
  if (!apiVersion) throw new Error('api-compatibility 缺少 apiVersion')
  const currentVersion = (compatibility.supportedVersions ?? []).find(version => version.version === apiVersion)
  if (!currentVersion || currentVersion.status !== 'active')
    throw new Error(`api-compatibility 未把当前版本 v${apiVersion} 标为 active`)
  for (const version of compatibility.supportedVersions ?? []) {
    if (version.status === 'deprecated' && !version.sunsetOn)
      throw new Error(`API v${version.version} 已弃用但缺少 sunsetOn`)
  }
  if ((compatibility.deprecation?.minimumNoticeDays ?? 0) < 180)
    throw new Error('内部 API 弃用公告期少于 180 天')
  const changelogPath = resolve('../docs/api-changelog.md')
  if (!existsSync(changelogPath)) throw new Error('缺少 API 变更日志 docs/api-changelog.md')
  const changelog = readFileSync(changelogPath, 'utf8')
  const versionHeading = `## Internal API v${apiVersion}`
  if (!changelog.includes(versionHeading))
    throw new Error(`docs/api-changelog.md 缺少当前版本章节：${versionHeading}`)

  // 响应契约覆盖棘轮：历史端点先不强制改造，但新增端点必须声明响应类型，
  // 已声明的响应也不能悄悄退回 anonymous。否则 types.ts 会继续与后端字段各写各的。
  const operations = Object.values(schema.paths ?? {})
    .flatMap(path => Object.values(path))
    .filter(operation => operation && typeof operation === 'object' && operation.responses)
  const withResponse = operations.filter(operation =>
    Object.values(operation.responses).some(item => item?.content && Object.keys(item.content).length > 0)).length
  const coveragePath = resolve('contract-coverage.json')
  const baseline = existsSync(coveragePath)
    ? JSON.parse(readFileSync(coveragePath, 'utf8'))
    : { operations: 0, withResponse: 0 }

  const generated = await generateFromSchema(schema)

  const required = baseline.withResponse + Math.max(0, operations.length - baseline.operations)
  if (update) {
    for (const [relative, content] of generated) {
      const target = resolve(contractRoot, relative)
      const folder = resolve(target, '..')
      if (!existsSync(folder)) { const { mkdirSync } = await import('node:fs'); mkdirSync(folder, { recursive: true }) }
      writeFileSync(target, content, 'utf8')
    }
    // 更新契约时也不能顺手放过新增的匿名响应端点：只有覆盖达标才写回基线。
    if (withResponse < required) {
      console.error(`[api-contract] 已更新 ${generated.size} 个契约文件，但响应契约覆盖 ${withResponse}/${operations.length} 低于要求 ${required}。`)
      console.error('  新增端点须先声明 TypedResults<T> 或 .Produces<T>()；确实要移除声明时请手工改 contract-coverage.json。')
      process.exitCode = 1
    } else {
      writeFileSync(coveragePath, `${JSON.stringify({ operations: operations.length, withResponse }, null, 2)}\n`, 'utf8')
      console.log(`[api-contract] 已更新 ${generated.size} 个契约文件；响应契约覆盖 ${withResponse}/${operations.length}`)
    }
  } else {
    const mismatches = [...generated].filter(([relative, content]) => {
      const target = resolve(contractRoot, relative)
      return !existsSync(target) || readFileSync(target, 'utf8') !== content
    }).map(([relative]) => relative)
    if (mismatches.length) {
      console.error(`[api-contract] ${mismatches.length} 个契约文件与当前服务端契约不一致：${mismatches.slice(0, 8).join(', ')}`)
      console.error('  确认是有意的接口变更后，运行：npm run api:types:update（需要已构建的服务端）')
      process.exitCode = 1
    } else {
      console.log(`[api-contract] ${generated.size} 个拆分契约文件一致`)
    }

    if (withResponse < required) {
      console.error(`[api-contract] 响应契约覆盖不足：${withResponse}/${operations.length}，要求至少 ${required}。`)
      console.error('  新增端点请用 TypedResults<T> 或 .Produces<T>() 声明响应类型；有意移除声明时同步更新 contract-coverage.json。')
      process.exitCode = 1
    } else {
      console.log(`[api-contract] 响应契约覆盖 ${withResponse}/${operations.length}（新增端点须声明响应类型）`)
    }
  }

  // 手写 DTO 覆盖门禁：与 OpenAPI schema 同名的前端导出类型必须登记在 contractDrift.ts，
  // 否则新增的手写类型会绕过编译期漂移检查（contractDrift 只检查登记过的类型）。
  const schemaNames = new Set(Object.keys(schema.components?.schemas ?? {}))
  const handwritten = new Map()
  const scanTypes = file => {
    const text = readFileSync(file, 'utf8')
    for (const match of text.matchAll(/^export\s+(?:interface|type)\s+([A-Z]\w*)/gm)) {
      // 已经从 contract 生成的别名（ApiSchema['X'] / components['schemas']['X']）本身不会漂移。
      const declaration = text.slice(match.index, match.index + 240)
      if (/\b(?:ApiSchema|Schema)\[|components\[["']schemas["']\]/.test(declaration)) continue
      handwritten.set(match[1], file)
    }
  }
  scanTypes(resolve('src/types.ts'))
  scanTypes(resolve('src/screens/model.ts'))
  const apiDir = resolve('src/api')
  for (const name of readdirSync(apiDir)) {
    if (!name.endsWith('.ts') || name === 'contract.ts' || name === 'contractDrift.ts' || name.endsWith('.test.ts')) continue
    scanTypes(join(apiDir, name))
  }
  const driftSource = readFileSync(resolve(apiDir, 'contractDrift.ts'), 'utf8')
  const registered = new Set([...driftSource.matchAll(/Schema\['([^']+)'\]/g)].map(match => match[1]))
  const unchecked = [...handwritten].filter(([name]) => schemaNames.has(name) && !registered.has(name))
  if (unchecked.length) {
    console.error(`[api-contract] ${unchecked.length} 个手写 DTO 与 OpenAPI schema 同名但未登记漂移检查：`)
    for (const [name, file] of unchecked) console.error(`  ${name} (${relative(process.cwd(), file)})`)
    console.error("  请在 src/api/contractDrift.ts 增加 Drift<本地类型, Schema['同名']>，或改掉本地类型名。")
    process.exitCode = 1
  } else {
    console.log(`[api-contract] ${[...handwritten.keys()].filter(name => schemaNames.has(name)).length} 个同名手写 DTO 均已登记漂移检查`)
  }
  console.log(`[api-contract] 兼容策略与变更日志一致（内部 API v${apiVersion}）`)
} catch (error) {
  console.error(`[api-contract] ${error.message}`)
  process.exitCode = 1
} finally {
  await stop()
  rmSync(root, { recursive: true, force: true, maxRetries: 3, retryDelay: 300 })
}
