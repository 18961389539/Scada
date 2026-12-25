#!/usr/bin/env node
// B5 现场演练编排器。
// rehearsal：在本机用临时数据目录启动真实服务，执行离线部署 → SAT 签收归档 → 断电重启 → 空白目录恢复 → 备用机启动，产出可复核证据。
// field：对真实站点/客户见证演练产物做离线复核与证据归档（归档校验、备份校验/演练/还原、断电重启见证与运行态核对）。
import { spawn, spawnSync } from 'node:child_process'
import { createHash, randomBytes } from 'node:crypto'
import {
  copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync
} from 'node:fs'
import { createServer } from 'node:net'
import { hostname, tmpdir, platform, release, arch, cpus, totalmem, freemem } from 'node:os'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { verifyDeliveryArchive, formatArchiveReport } from './delivery-archive.mjs'

const __dirname = dirname(fileURLToPath(import.meta.url))
const repoRoot = resolve(__dirname, '..', '..')
const BOOLEAN_FLAGS = new Set(['keep-data', 'skip-build-check', 'help'])

function parseArgs(argv) {
  const [mode, ...rest] = argv
  const flags = {}
  for (let i = 0; i < rest.length; i++) {
    const arg = rest[i]
    if (!arg.startsWith('--')) throw new Error(`无法识别的参数：${arg}`)
    const key = arg.slice(2)
    if (BOOLEAN_FLAGS.has(key)) { flags[key] = true; continue }
    const value = rest[i + 1]
    if (value === undefined || value.startsWith('--')) throw new Error(`参数 --${key} 缺少值`)
    flags[key] = value
    i++
  }
  return { mode, flags }
}

function isoNow() { return new Date().toISOString() }
function localTime(date = new Date()) {
  const pad = n => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`
}
function stamp(date = new Date()) {
  const pad = n => String(n).padStart(2, '0')
  return `${date.getFullYear()}${pad(date.getMonth() + 1)}${pad(date.getDate())}-${pad(date.getHours())}${pad(date.getMinutes())}${pad(date.getSeconds())}`
}
function dateFolder(date = new Date()) {
  const pad = n => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}
function sha256(bytes) { return createHash('sha256').update(bytes).digest('hex') }
function sha256File(file) { return sha256(readFileSync(file)) }
function sleep(ms) { return new Promise(done => setTimeout(done, ms)) }
function clip(text, max = 600) { const value = String(text ?? ''); return value.length <= max ? value : value.slice(0, max) + '…' }
function fmtMs(ms) { return ms >= 1000 ? `${(ms / 1000).toFixed(1)}s` : `${ms}ms` }

function resolveRootPath(value, fallback) {
  const target = value ? resolve(value) : fallback
  return target
}

function gitInfo() {
  try {
    const head = spawnSync('git', ['-C', repoRoot, 'rev-parse', 'HEAD'], { encoding: 'utf8', windowsHide: true })
    const status = spawnSync('git', ['-C', repoRoot, 'status', '--porcelain'], { encoding: 'utf8', windowsHide: true })
    return {
      head: head.status === 0 ? head.stdout.trim() : null,
      dirty: status.status === 0 ? status.stdout.trim().length > 0 : null
    }
  } catch { return { head: null, dirty: null } }
}

let statfsSync = null
try {
  const fs = await import('node:fs')
  statfsSync = fs.statfsSync ?? null
} catch { statfsSync = null }

function statFreeBytes(dir) {
  if (!statfsSync) return null
  try {
    const stats = statfsSync(dir)
    return Number(stats.bavail) * Number(stats.bsize)
  } catch { return null }
}

function getFreePort() {
  return new Promise((resolvePort, reject) => {
    const server = createServer()
    server.once('error', reject)
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address()
      server.close(error => error ? reject(error) : resolvePort(port))
    })
  })
}

function listFilesRecursive(rootDir, limit = 400) {
  const result = []
  const walk = dir => {
    if (result.length >= limit || !existsSync(dir)) return
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const full = join(dir, entry.name)
      if (entry.isDirectory()) { if (entry.name === 'node_modules' || entry.name === '.git') continue; walk(full) }
      else {
        try { result.push({ path: relative(rootDir, full).replace(/\\/g, '/'), size: statSync(full).size }) } catch { /* ignore */ }
        if (result.length >= limit) return
      }
    }
  }
  walk(rootDir)
  return result
}

class Drill {
  constructor({ mode, drillId, outDir, operator, witness, serverDir, backupTool, baseUrl, dataRoot }) {
    this.mode = mode
    this.drillId = drillId
    this.outDir = outDir
    this.operator = operator
    this.witness = witness
    this.serverDir = serverDir
    this.backupTool = backupTool
    this.baseUrl = baseUrl
    this.dataRoot = dataRoot
    this.startedAt = isoNow()
    this.finishedAt = null
    this.checks = []
    this.phases = []
    this.artifacts = []
    this.transcript = []
    this.error = null
    this.meta = {}
    mkdirSync(join(outDir, 'artifacts'), { recursive: true })
    mkdirSync(join(outDir, 'logs'), { recursive: true })
  }

  log(line) {
    this.transcript.push(`[${localTime()}] ${line}`)
    console.log(line)
  }

  async phase(id, name, fn) {
    const started = Date.now()
    const record = { id, name, startedAt: isoNow(), durationMs: 0, ok: false, error: null }
    this.phases.push(record)
    this.log(`\n== ${id} ${name} ==`)
    try {
      await fn()
      record.ok = true
    } catch (error) {
      record.error = error?.message ?? String(error)
      this.log(`[阶段失败] ${id} ${name}：${record.error}`)
      throw error
    } finally {
      record.durationMs = Date.now() - started
      this.log(`-- ${id} 结束：${record.ok ? '完成' : '失败'}，耗时 ${fmtMs(record.durationMs)}`)
    }
  }

  check(id, name, ok, detail = '') {
    const item = { id, name, ok: !!ok, detail: String(detail ?? '') }
    this.checks.push(item)
    this.log(`[${item.ok ? '通过' : '失败'}] ${id} ${name}${item.detail ? ` — ${item.detail}` : ''}`)
    return item.ok
  }

  must(id, name, ok, detail = '') {
    if (!this.check(id, name, ok, detail)) throw new Error(`${id} ${name}：${detail}`)
    return true
  }

  addArtifact(name, data, saveAs = null) {
    const filePath = saveAs ? join(this.outDir, saveAs) : join(this.outDir, 'artifacts', name)
    mkdirSync(dirname(filePath), { recursive: true })
    if (Buffer.isBuffer(data)) writeFileSync(filePath, data)
    const bytes = statSync(filePath).size
    const record = {
      name, path: relative(this.outDir, filePath).replace(/\\/g, '/'), bytes,
      sha256: sha256File(filePath)
    }
    this.artifacts.push(record)
    return record
  }

  copyArtifact(name, sourcePath) {
    const target = join(this.outDir, 'artifacts', name)
    copyFileSync(sourcePath, target)
    return this.addArtifact(name, target)
  }

  writeLog(name, content) {
    const filePath = join(this.outDir, 'logs', name)
    writeFileSync(filePath, String(content ?? ''), 'utf8')
    return relative(this.outDir, filePath).replace(/\\/g, '/')
  }
}

function createApi(baseUrl) {
  let token = null
  async function request(method, path, options = {}) {
    const { body, raw = false, timeoutMs = 120000, auth = true, headers = {} } = options
    const requestHeaders = { ...headers }
    if (body !== undefined) requestHeaders['Content-Type'] = 'application/json'
    if (auth && token) requestHeaders.Authorization = `Bearer ${token}`
    const response = await fetch(baseUrl + path, {
      method, headers: requestHeaders,
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: AbortSignal.timeout(timeoutMs)
    })
    const buffer = Buffer.from(await response.arrayBuffer())
    return {
      status: response.status, headers: response.headers, buffer,
      text: () => buffer.toString('utf8'),
      json: () => JSON.parse(buffer.toString('utf8'))
    }
  }
  const api = {
    baseUrl,
    get token() { return token },
    raw: request,
    get: (path, options) => request('GET', path, options),
    post: (path, body, options) => request('POST', path, { ...options, body }),
    async login(userName, password) {
      const res = await request('POST', '/api/auth/login', { body: { userName, password }, auth: false })
      if (res.status !== 200) throw new Error(`登录失败 HTTP ${res.status}：${clip(res.text(), 300)}`)
      const data = res.json()
      if (!data.token) throw new Error('登录响应缺少 token')
      token = data.token
      return data
    }
  }
  return api
}

function requireStatus(res, expected, label) {
  const allowed = Array.isArray(expected) ? expected : [expected]
  if (!allowed.includes(res.status)) {
    throw new Error(`${label} 失败：HTTP ${res.status} ${clip(res.text(), 500)}`)
  }
  return res
}

function startServerProcess({ serverDir, dataRoot, baseUrl, logFile }) {
  const exe = join(serverDir, process.platform === 'win32' ? 'Scada.Server.exe' : 'Scada.Server')
  const args = [
    '--environment=Production',
    `--Scada:DataRoot=${dataRoot}`,
    `--Kestrel:Endpoints:Http:Url=${baseUrl}`,
    '--Scada:SeedDemoData=false',
    '--Scada:RequirePasswordChangeOnFirstLogin=false',
    '--Scada:OpenBrowserOnStart=false',
    '--Scada:ReportSchedulerEnabled=false',
    '--Scada:FullBackupIntervalHours=0'
  ]
  const child = spawn(exe, args, {
    cwd: serverDir, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'],
    env: {
      ...process.env, SCADA_NO_BROWSER: '1', SCADA_NO_TRAY: '1',
      // 演练机只监听本机回环 HTTP：密钥经环境变量注入，明文传输风险开关显式打开。
      SCADA_SECRET_JWT_KEY: randomBytes(48).toString('base64'),
      Security__AllowInsecureHttp: 'true',
      Jwt__RequireSecureCookies: 'false'
    }
  })
  let output = ''
  const append = chunk => { output = (output + chunk.toString('utf8')).slice(-262144) }
  child.stdout.on('data', append)
  child.stderr.on('data', append)
  const exitPromise = new Promise(done => child.once('exit', (code, signal) => done({ code, signal, ts: isoNow() })))
  return {
    child, exitPromise, logFile, baseUrl,
    isExited: () => child.exitCode !== null || child.signalCode !== null,
    logText: () => output,
    dumpLog: () => { try { writeFileSync(logFile, output, 'utf8') } catch { /* ignore */ } }
  }
}

async function waitHealth(baseUrl, server, timeoutMs = 90000) {
  const started = Date.now()
  while (Date.now() - started < timeoutMs) {
    if (server.isExited()) {
      server.dumpLog()
      throw new Error(`服务进程提前退出（exit ${server.child.exitCode}），日志见 ${server.logFile}`)
    }
    try {
      const res = await fetch(baseUrl + '/api/health/live', { signal: AbortSignal.timeout(1000) })
      if (res.ok) return Date.now() - started
    } catch { /* not ready */ }
    await sleep(300)
  }
  server.dumpLog()
  throw new Error(`等待健康检查超时（${timeoutMs}ms），日志见 ${server.logFile}`)
}

async function stopServer(server, { force = false, timeoutMs = 15000 } = {}) {
  if (!server || server.isExited()) return { alreadyExited: true }
  if (force) server.child.kill('SIGKILL')
  else {
    server.child.kill()
    const timer = setTimeout(() => { try { if (!server.isExited()) server.child.kill('SIGKILL') } catch { /* ignore */ } }, 3000)
    timer.unref?.()
  }
  const result = await Promise.race([server.exitPromise, sleep(timeoutMs).then(() => null)])
  server.dumpLog()
  if (!result) {
    try { server.child.kill('SIGKILL') } catch { /* ignore */ }
    throw new Error(`服务进程未在 ${timeoutMs}ms 内退出`)
  }
  return result
}

function runTool(command, args, { logFile, timeoutMs = 300000, cwd } = {}) {
  const started = Date.now()
  const result = spawnSync(command, args, { encoding: 'utf8', timeout: timeoutMs, windowsHide: true, cwd: cwd ?? repoRoot })
  const text = [result.stdout ?? '', result.stderr ?? ''].filter(Boolean).join('\n')
  if (logFile) {
    writeFileSync(logFile, `$ ${command} ${args.join(' ')}\n[exit] ${result.status ?? 'null'} ${result.error ? result.error.message : ''}\n${text}\n`, 'utf8')
  }
  return { status: result.status, stdout: result.stdout ?? '', stderr: result.stderr ?? '', text, durationMs: Date.now() - started, error: result.error ?? null }
}

function findWalFiles(dataRoot) {
  return listFilesRecursive(dataRoot).filter(item => /-(wal|shm)$|\.wal$|\.shm$/i.test(item.path) || /-journal$/i.test(item.path))
}

// 离线备份校验、演练与还原到空目录（rehearsal 与 field 共用）。
async function offlineBackupRecovery(drill, ctx, { backupPath, prefix, label }) {
  const out = drill.outDir
  const verifyLog = join(out, 'logs', `${prefix.toLowerCase()}-verify.log`)
  const verify = runTool('dotnet', [ctx.backupTool, 'verify', '--backup', backupPath], { logFile: verifyLog })
  drill.must(`${prefix}-01`, `${label}完整备份离线校验通过`, verify.status === 0 && verify.stdout.includes('校验通过'),
    `exit=${verify.status}，耗时 ${fmtMs(verify.durationMs)}；${clip(verify.stdout.trim().split(/\r?\n/).slice(0, 2).join(' / '), 240)}`)

  const drillReportPath = join(out, 'artifacts', `${prefix.toLowerCase()}-backup-drill.json`)
  const drillRun = runTool('dotnet', [ctx.backupTool, 'drill', '--backup', backupPath, '--report', drillReportPath],
    { logFile: join(out, 'logs', `${prefix.toLowerCase()}-drill.log`) })
  let drillReport = null
  if (existsSync(drillReportPath)) {
    drill.addArtifact(`${prefix.toLowerCase()}-backup-drill.json`, drillReportPath)
    try { drillReport = JSON.parse(readFileSync(drillReportPath, 'utf8')) } catch { drillReport = null }
  }
  drill.must(`${prefix}-02`, `${label}备份恢复演练通过（完整性/数量/结构/抽查）`,
    drillRun.status === 0 && drillReport?.ok === true && (drillReport?.problems?.length ?? 0) === 0,
    `exit=${drillRun.status}，耗时 ${drillReport?.durationMs ?? '?'}ms，设备 ${drillReport?.devices ?? '?'}，测点 ${drillReport?.tags ?? '?'}，历史库 ${drillReport?.historyFiles ?? '?'}`
    + (drillReport?.problems?.length ? `；问题：${clip(drillReport.problems.join('；'), 240)}` : ''))
  if (drillReport) {
    const spot = drillReport.spotChecks ?? null
    const spotText = spot
      ? ['history', 'report', 'traceability', 'recovery'].map(key => `${key}:${spot[key] ? (spot[key].ok ? '通过' : '失败') : '无样本'}`).join('，')
      : '无抽查结果'
    const spotOk = !spot || ['history', 'report', 'traceability', 'recovery'].every(key => !spot[key] || spot[key].ok === true)
    drill.must(`${prefix}-03`, `${label}备份后抽查无失败项`, spotOk, spotText)
  }

  const restoreTarget = join(ctx.tmpRoot, `${prefix.toLowerCase()}-restored`)
  rmSync(restoreTarget, { recursive: true, force: true })
  const restoreReportPath = join(out, 'artifacts', `${prefix.toLowerCase()}-backup-restore.json`)
  const restoreRun = runTool('dotnet', [ctx.backupTool, 'restore', '--backup', backupPath, '--target', restoreTarget, '--report', restoreReportPath],
    { logFile: join(out, 'logs', `${prefix.toLowerCase()}-restore.log`) })
  let restoreReport = null
  if (existsSync(restoreReportPath)) {
    drill.addArtifact(`${prefix.toLowerCase()}-backup-restore.json`, restoreReportPath)
    try { restoreReport = JSON.parse(readFileSync(restoreReportPath, 'utf8')) } catch { restoreReport = null }
  }
  const restoredDb = join(restoreTarget, 'scada.db')
  drill.must(`${prefix}-04`, `${label}备份可还原到空目录且数据库文件齐全`,
    restoreRun.status === 0 && !!restoreReport && restoreReport.files > 0 && existsSync(restoredDb),
    `exit=${restoreRun.status}，耗时 ${restoreReport?.durationMs ?? '?'}ms，文件 ${restoreReport?.files ?? '?'} 个，设备 ${restoreReport?.devices ?? '?'}，测点 ${restoreReport?.tags ?? '?'}，数据时间点 ${restoreReport?.dataThroughTs ?? '无'}`
    + (restoreReport?.deploymentRemaining?.length ? `；切换前仍需补齐部署配置 ${restoreReport.deploymentRemaining.length} 项` : ''))
  return { node: drillReport, drill: drillReport, restore: restoreReport, restoreTarget, verifyLog }
}

function pickAutoReport(report) {
  return {
    id: report?.id ?? null, kind: report?.kind ?? null, phase: report?.phase ?? null,
    productVersion: report?.productVersion ?? null, configVersion: report?.configVersion ?? null,
    configContentHash: report?.configContentHash ?? null, snapshotHash: report?.snapshotHash ?? null,
    resultHash: report?.resultHash ?? null, checkedTs: report?.checkedTs ?? null,
    status: report?.summary?.status ?? null, resultText: report?.summary?.resultText ?? null,
    checks: report?.summary?.checks ?? null, passed: report?.summary?.passed ?? null,
    failed: report?.summary?.failed ?? null, warnings: report?.summary?.warnings ?? null,
    notExecuted: report?.summary?.notExecuted ?? null
  }
}

function tinyPng() {
  // 1x1 透明 PNG，仅作为纸质签认扫描件的演练占位文件。
  return Buffer.from('89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d49444154789c6360000002000154a24f9d0000000049454e44ae426082', 'hex')
}

const SAT_ACTUAL = {
  'SAT-01': '演练站核对：设备通信接口与状态查询可用（演练记录，不替代现场实测）',
  'SAT-02': '演练站抽查：测点质量与时间戳正常（演练记录，不替代现场实测）',
  'SAT-03': '演练站核对：报警确认流程可用（演练记录，不替代现场实测）',
  'SAT-05': '断电重启演练：强制终止并重启后锁定验收运行与归档保持一致',
  'SAT-06': '演练站核对：双签认独立身份校验与锁定后拒改可用（演练记录）',
  'SAT-07': '演练站核对：完整备份可离线校验并还原到空目录（演练记录）',
  'SAT-08': '演练站核对：操作手册离线输出与分层验收归档可移交（演练记录）'
}

async function rehearse(flags) {
  const startedAt = new Date()
  const mode = 'rehearsal'
  const serverDir = resolveRootPath(flags['server-dir'], join(repoRoot, 'src', 'Scada.Server', 'bin', 'Release', 'net10.0'))
  const backupTool = resolveRootPath(flags['backup-tool'], join(repoRoot, 'tools', 'Scada.BackupTool', 'bin', 'Release', 'net10.0', 'Scada.BackupTool.dll'))
  const outDir = resolveRootPath(flags.out, join(repoRoot, 'docs', 'quality', 'drills', `${dateFolder(startedAt)}-rehearsal`))
  const operator = flags.operator ?? process.env.USERNAME ?? process.env.USER ?? 'unknown'
  const witness = flags.witness ?? '演练见证人（非客户）'
  const drillId = flags['drill-id'] ?? `DLR-${stamp(startedAt)}-REHEARSAL`
  const tmpRoot = mkdtempSync(join(tmpdir(), 'scada-b5-'))
  const dataRoot = join(tmpRoot, 'site-data')
  const port = flags.port ? Number(flags.port) : await getFreePort()
  const baseUrl = `http://127.0.0.1:${port}`
  const drill = new Drill({ mode, drillId, outDir, operator, witness, serverDir, backupTool, baseUrl, dataRoot })
  const ctx = { repoRoot, tmpRoot, dataRoot, serverDir, backupTool, baseUrl, port, outDir }
  const servers = []
  let mainServer = null

  const serverExe = join(serverDir, 'Scada.Server.exe')
  const git = gitInfo()

  try {
    await drill.phase('F0', '离线部署预检', async () => {
      drill.meta = {
        mode, drillId, operator, witness, host: hostname(), platform: platform(), release: release(), arch: arch(),
        cpus: cpus().length, totalMemory: totalmem(), freeMemory: freemem(), node: process.version,
        serverDir, serverExe, serverExeSha256: existsSync(serverExe) ? sha256File(serverExe) : null,
        backupTool, backupToolSha256: existsSync(backupTool) ? sha256File(backupTool) : null,
        baseUrl, port, dataRoot, git
      }
      drill.must('F0-01', '服务端离线发布包可执行文件存在', existsSync(serverExe), existsSync(serverExe) ? `${serverExe}（SHA-256 ${drill.meta.serverExeSha256.slice(0, 16)}…）` : `缺少 ${serverExe}`)
      drill.must('F0-02', '离线备份工具存在', existsSync(backupTool), existsSync(backupTool) ? `${backupTool}（SHA-256 ${drill.meta.backupToolSha256.slice(0, 16)}…）` : `缺少 ${backupTool}`)
      const siteConfig = join(serverDir, 'appsettings.Site.json')
      drill.must('F0-03', '发布包不含站点配置（离线包纯净，不携带现场身份）', !existsSync(siteConfig), existsSync(siteConfig) ? `发现 ${siteConfig}，请改用干净发布包` : '未发现 appsettings.Site.json')
      mkdirSync(dataRoot, { recursive: true })
      const initial = readdirSync(dataRoot)
      drill.must('F0-04', '目标数据目录为空（首次离线部署）', initial.length === 0, initial.length === 0 ? dataRoot : `目录已有 ${initial.length} 项：${initial.slice(0, 5).join(',')}`)
      const free = statFreeBytes(dataRoot)
      const enough = free === null || free >= 1024 * 1024 * 1024
      drill.check('F0-05', '目标盘可用空间满足演练要求（≥1GB）', enough, free === null ? '当前平台不支持 statfs，跳过容量断言' : `${(free / 1024 / 1024 / 1024).toFixed(2)} GB 可用`)
      drill.check('F0-06', '演练环境与源码基线已记录', !!git.head || git.dirty !== null, `git ${git.head ? git.head.slice(0, 12) : '-'}${git.dirty ? '（工作树含未提交改动）' : ''}；OS ${platform()} ${release()} ${arch()}；Node ${process.version}；执行人 ${operator}；见证 ${witness}`)
      drill.writeLog('environment.json', JSON.stringify({ ...drill.meta, startedAt: drill.startedAt }, null, 2))
    })

    await drill.phase('F1', '离线部署与首次启动', async () => {
      const logFile = join(outDir, 'logs', 'server-start.log')
      const started = Date.now()
      mainServer = startServerProcess({ serverDir, dataRoot, baseUrl, logFile })
      servers.push(mainServer)
      const healthMs = await waitHealth(baseUrl, mainServer)
      drill.must('F1-01', '服务在隔离数据目录首次启动并通过存活探针', true, `启动并健康耗时 ${fmtMs(Date.now() - started)}（探针等待 ${fmtMs(healthMs)}）`)
      const api = createApi(baseUrl)
      const login = await api.login('admin', 'admin123')
      drill.must('F1-02', '初始管理员可登录（首次登录不强制改密模式开启）', !!api.token, `用户 admin，mustChangePassword=${login.mustChangePassword ?? false}`)
      const live = await api.get('/api/health/live', { auth: false })
      drill.must('F1-03', '存活探针匿名可访问且不泄露现场信息', live.status === 200, `HTTP ${live.status} ${clip(live.text().trim(), 80)}`)
      drill.meta.healthResponse = clip(live.text().trim(), 200)
      ctx.mainServer = mainServer
      ctx.api = api
    })

    await drill.phase('F2', '客户见证 SAT 与签收归档', async () => {
      const api = ctx.api
      // 1) 自动 SAT 只读验收报告（作为 SAT 运行证据来源与版本绑定核对）。
      const autoRes = await api.post('/api/project-acceptance/runs?phase=sat')
      requireStatus(autoRes, 200, '生成 SAT 自动验收报告')
      const autoReport = autoRes.json()
      const reportPick = pickAutoReport(autoReport)
      drill.must('F2-01', '自动 SAT 只读验收报告已生成并绑定当前版本', typeof autoReport.id === 'string' && autoReport.id.length > 0 && autoReport.phase === 'sat',
        `报告 ${autoReport.id}，判定 ${reportPick.status}/${reportPick.resultText}，软件 ${reportPick.productVersion}，配置 ${reportPick.configVersion}（${String(reportPick.configContentHash ?? '').slice(0, 12)}…），检查 ${reportPick.checks ?? '?'} 项（通过 ${reportPick.passed ?? '?'}，失败 ${reportPick.failed ?? '?'}，未执行 ${reportPick.notExecuted ?? '?'}）`)
      drill.meta.autoReport = reportPick

      // 2) 创建 SAT 分层验收运行；若自动报告版本绑定与当前配置不一致（理论上不应出现），退化为不绑定并记录。
      const createBody = {
        phase: 'sat', environment: 'site', title: `${drillId} 现场验收演练`,
        note: `模式 ${mode}：本运行由演练脚本创建，SAT-04 按不适用记录；现场客户见证签收需按 runbook 使用真实写入测试与客户签字扫描件。`,
        acceptanceReportId: autoReport.id
      }
      let createRes = await api.post('/api/project-acceptance/case-runs', createBody)
      let linked = true
      if (createRes.status === 400) {
        const firstMessage = createRes.text()
        linked = false
        createRes = await api.post('/api/project-acceptance/case-runs', { ...createBody, acceptanceReportId: undefined })
        drill.check('F2-02a', '自动验收报告版本绑定（不一致时退化未绑定）', false, `绑定被拒绝：${clip(firstMessage, 240)}`)
      }
      requireStatus(createRes, 200, '创建 SAT 验收运行')
      let run = createRes.json()
      const runId = run.id
      ctx.runId = runId
      drill.must('F2-02', 'SAT 分层验收运行已创建（site 环境，8 条用例）', typeof runId === 'string' && run.phase === 'sat' && run.environment === 'site' && Array.isArray(run.cases) && run.cases.length === 8 && run.productVersion && run.configVersion,
        `运行 ${runId}，环境 ${run.environment}，软件 ${run.productVersion}，配置 ${run.configVersion}${linked ? `，已绑定自动报告 ${autoReport.id}` : '，未绑定自动报告'}`)

      const postJson = async (path, body, label, expected = 200) => {
        const res = await api.post(path, body)
        requireStatus(res, expected, label)
        return res.json()
      }
      const addEvidence = async (caseKey, body) => postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/cases/${encodeURIComponent(caseKey)}/evidence`, body, `添加 ${caseKey} 证据`)
      const recordCase = async (caseKey, body) => postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/cases/${encodeURIComponent(caseKey)}/record`, body, `记录 ${caseKey} 结果`)

      // 3) 逐条执行 SAT 用例（演练站：SAT-04 真实动作按不适用记录并注明原因）。
      const cases = [...run.cases].sort((a, b) => String(a.caseKey).localeCompare(String(b.caseKey)))
      for (const item of cases) {
        const key = item.caseKey
        let recordBody
        if (key === 'SAT-04') {
          recordBody = {
            status: 'not-applicable',
            actual: '演练站无现场 PLC、无真实写入授权与现场条件确认，按不适用记录；现场演练必须以真实 write-test 证据记为通过',
            note: '演练不替代现场真实动作；现场必须完成写入与回读'
          }
        } else {
          recordBody = { status: 'pass', actual: SAT_ACTUAL[key] ?? `演练站核对通过（${item.title}）`, note: 'rehearsal 演练记录' }
        }
        run = await recordCase(key, recordBody)
        const after = run.cases.find(entry => entry.caseKey === key)
        if (!after || after.status !== recordBody.status) throw new Error(`用例 ${key} 记录后状态不符：${after?.status}`)

        let evidenceBody
        const evidenceText = `SAT 演练证据 ${key}：${recordBody.actual}（演练编号 ${drillId}，时间 ${isoNow()}）`
        if (key === 'SAT-01' && linked) {
          evidenceBody = { kind: 'acceptance-report', sourceRecordId: autoReport.id, summary: `自动 SAT 验收报告 ${autoReport.id}` }
        } else if (key === 'SAT-02') {
          evidenceBody = { kind: 'measurement', fileName: `${key.toLowerCase()}-rehearsal-measurement.txt`, contentType: 'text/plain; charset=utf-8', contentBase64: Buffer.from(evidenceText, 'utf8').toString('base64'), summary: evidenceText }
        } else {
          evidenceBody = { kind: 'note', fileName: `${key.toLowerCase()}-rehearsal-note.txt`, contentType: 'text/plain; charset=utf-8', contentBase64: Buffer.from(evidenceText, 'utf8').toString('base64'), summary: evidenceText }
        }
        run = await addEvidence(key, evidenceBody)
        const withEvidence = run.cases.find(entry => entry.caseKey === key)
        const evidenceOk = withEvidence?.status === recordBody.status && Array.isArray(withEvidence.evidence) && withEvidence.evidence.length >= 1
        drill.must(`F2-03-${cases.indexOf(item) + 1}`, `用例 ${key} 结果与证据记录成功`, evidenceOk,
          `状态 ${withEvidence?.status ?? '-'}，证据 ${withEvidence?.evidence?.length ?? 0} 条${key === 'SAT-04' ? '（真实动作演练按不适用）' : ''}`)
      }
      run = (await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}`)).json()
      drill.must('F2-03', 'SAT 用例全部通过/不适用（通过 7、不适用 1、未执行 0、失败 0）',
        run.counts.passed === 7 && run.counts.notApplicable === 1 && run.counts.notExecuted === 0 && run.counts.failed === 0,
        `通过 ${run.counts.passed}，不适用 ${run.counts.notApplicable}，未执行 ${run.counts.notExecuted}，失败 ${run.counts.failed}，待核实 ${run.counts.pendingVerification}`)

      // 4) 问题登记 → 首次复验失败 → 二次复验通过。
      let withFinding = await postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/findings`, {
        severity: 'P1', title: '演练问题：SAT-02 抽查备注缺少复核签名',
        description: '演练站构造的问题项，用于验证问题登记、复验失败与复验通过闭环。', owner: '交付工程师'
      }, '登记验收问题')
      const findingId = withFinding.findings[withFinding.findings.length - 1].id
      await postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/findings/${findingId}/retest`, { result: 'fail', note: '首次复验：备注仍缺复核签名' }, '首次复验')
      withFinding = await postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/findings/${findingId}/retest`, { result: 'pass', note: '第二次复验：已补充复核签名' }, '二次复验')
      const finding = withFinding.findings.find(entry => entry.id === findingId)
      drill.must('F2-04', '问题登记与复验闭环（首次失败、二次通过）', finding?.status === 'verified' && Array.isArray(finding.retests) && finding.retests.length === 2 && finding.retests[0].result === 'fail' && finding.retests[1].result === 'pass',
        `问题 #${findingId} ${finding?.severity} ${finding?.title}：状态 ${finding?.status}，复验 ${finding?.retests?.map(r => r.result).join('→')}`)

      // 5) 双签认（演练使用演练身份，生产必须由交付方与客户方两名独立身份人员签署）。
      const deliveryName = flags['delivery-name'] ?? operator
      const customerName = flags['customer-name'] ?? witness
      await postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/signoffs`, {
        signerRole: 'delivery', signerName: deliveryName, signerIdentity: 'REHEARSAL-DELIVERY-001',
        signatureNote: '演练：交付材料齐全，同意签认（非客户见证）'
      }, '交付方签认')
      const signed = await postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/signoffs`, {
        signerRole: 'customer', signerName: customerName, signerIdentity: 'REHEARSAL-WITNESS-002',
        signatureNote: '演练：见证签认（非现场客户签收）'
      }, '客户方签认')
      const delivery = signed.signoffs.find(item => item.signerRole === 'delivery')
      const customer = signed.signoffs.find(item => item.signerRole === 'customer')
      drill.must('F2-05', '双签认由两名独立不同身份人员签署', !!delivery && !!customer && delivery.signerIdentity !== customer.signerIdentity,
        `交付方 ${delivery?.signerName}/${delivery?.signerIdentity}，客户方 ${customer?.signerName}/${customer?.signerIdentity}`)

      // 6) 纸质签认扫描件（演练用 1x1 PNG 占位）。
      const scanBuffer = tinyPng()
      run = await postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/scan`, {
        fileName: 'sat-paper-signoff-rehearsal.png', contentType: 'image/png', contentBase64: scanBuffer.toString('base64')
      }, '上传签认扫描件')
      drill.must('F2-06', '纸质签认扫描件已上传并记录摘要', run.hasScan === true && run.scanSha256 === sha256(scanBuffer) && run.scanSha256.length === 64,
        `文件 ${run.scanFileName}，SHA-256 ${run.scanSha256}`)

      // 7) 就绪检查与签收锁定。
      const readyRes = await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}`)
      const readyRun = requireStatus(readyRes, 200, '读取验收运行').json()
      drill.must('F2-07', '签收前就绪检查通过（无阻塞项）', readyRun.readiness?.ready === true && (readyRun.readiness?.blockers?.length ?? 0) === 0,
        readyRun.readiness?.ready ? `用例 ${readyRun.counts.totalCases}，证据 ${readyRun.counts.evidence}，签认 ${readyRun.counts.signoffs}` : `阻塞项：${(readyRun.readiness?.blockers ?? []).join('；')}`)
      const locked = await postJson(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/lock`, {}, '签收锁定')
      drill.must('F2-08', '双签认后签收锁定（状态 signed、原件只读）', locked.locked === true && locked.status === 'signed' && typeof locked.signatureHash === 'string' && /^[0-9a-f]{64}$/.test(locked.signatureHash),
        `签名摘要 ${locked.signatureHash}，锁定时间 ${locked.lockedTs}`)
      ctx.lockedRun = locked

      // 8) 导出交付归档并离线校验。
      const archiveRes = await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/archive`)
      requireStatus(archiveRes, 200, '导出交付归档')
      const headerSha = (archiveRes.headers.get('x-archive-sha256') ?? '').toLowerCase()
      const headerManifestSha = (archiveRes.headers.get('x-archive-manifest-sha256') ?? '').toLowerCase()
      const archiveArtifact = drill.addArtifact(`acceptance-${runId}.zip`, archiveRes.buffer)
      drill.must('F2-09', '交付归档 ZIP 已导出且响应摘要与文件一致', headerSha === archiveArtifact.sha256 && /^[0-9a-f]{64}$/.test(headerManifestSha),
        `${archiveArtifact.path}（${archiveArtifact.bytes} 字节，SHA-256 ${archiveArtifact.sha256}，manifest ${headerManifestSha.slice(0, 16)}…）`)
      ctx.archiveSha256 = archiveArtifact.sha256
      ctx.archiveArtifact = archiveArtifact
      const archiveVerify = verifyDeliveryArchive(join(outDir, archiveArtifact.path), {
        expectedSha256: archiveArtifact.sha256, expectedRunId: runId, expectedPhase: 'sat'
      })
      const verifyJson = Buffer.from(JSON.stringify(archiveVerify, null, 2) + '\n', 'utf8')
      drill.addArtifact('archive-verification.json', verifyJson)
      drill.writeLog('archive-verification.txt', formatArchiveReport(archiveVerify) + '\n')
      drill.must('F2-10', '交付归档离线校验通过（七类材料/摘要/签认/证据/计数）', archiveVerify.verdict === 'pass',
        archiveVerify.verdict === 'pass' ? `17 项检查全部通过；运行 ${archiveVerify.summary.runId} / ${archiveVerify.summary.phase}` : `问题：${clip(archiveVerify.problems.join('；'), 400)}`)
      const manifestRunSha = archiveVerify.summary.signatureHash
      drill.must('F2-11', '归档清单与签收运行签名摘要一致', manifestRunSha === locked.signatureHash && archiveVerify.summary.scanSha256 === run.scanSha256,
        `清单 signatureHash=${manifestRunSha?.slice(0, 16)}…，运行 signatureHash=${locked.signatureHash.slice(0, 16)}…`)
      drill.writeLog('sat-run.json', JSON.stringify({ runId, productVersion: locked.productVersion, configVersion: locked.configVersion, configContentHash: locked.configContentHash, planSha256: locked.planSha256, signatureHash: locked.signatureHash, lockedTs: locked.lockedTs, scanSha256: locked.scanSha256, counts: locked.counts }, null, 2))
    })

    await drill.phase('F3', '断电重启恢复', async () => {
      const api = ctx.api
      const runId = ctx.runId
      // 1) 生成完整备份（作为断电前后一致性与空白机恢复的源包）。
      const backupRes = await api.post('/api/maintenance/backups')
      requireStatus(backupRes, 200, '创建完整备份')
      const backup = backupRes.json()
      const backupPath = existsSync(backup.path ?? '') ? backup.path : join(dataRoot, 'backups', backup.fileName)
      drill.must('F3-01', '演练前完整备份生成成功', existsSync(backupPath) && statSync(backupPath).size > 0,
        `${backup.fileName}（${statSync(backupPath).size} 字节）`)
      const backupSha = sha256File(backupPath)
      ctx.backupPath = backupPath
      ctx.backupSha256 = backupSha
      ctx.backupFileName = backup.fileName
      drill.log(`备份文件：${backupPath}（SHA-256 ${backupSha}）`)
      const beforeKill = (await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}`)).json()
      const walBefore = findWalFiles(dataRoot)
      drill.log(`断电前锁定运行签名 ${beforeKill.signatureHash}；WAL/共享内存文件 ${walBefore.length} 个${walBefore.length ? '：' + walBefore.map(f => f.path).join(', ') : ''}`)

      // 2) 强制终止进程模拟工控机断电（不做优雅停机、不等待落盘）。
      const killStarted = Date.now()
      const exit = await stopServer(mainServer, { force: true })
      drill.must('F3-02', '服务进程被强制终止（模拟工控机突然断电）', !!exit && (exit.alreadyExited || exit.code !== undefined || exit.signal !== undefined),
        `exit code=${exit?.code ?? 'null'}，signal=${exit?.signal ?? 'null'}，终止等待 ${fmtMs(Date.now() - killStarted)}`)
      await sleep(800)

      // 3) 同一数据目录重启并核对锁定运行、归档与只读锁定。
      const restartLog = join(outDir, 'logs', 'server-restart.log')
      const restartStarted = Date.now()
      mainServer = startServerProcess({ serverDir, dataRoot, baseUrl, logFile: restartLog })
      servers.push(mainServer)
      ctx.mainServer = mainServer
      await waitHealth(baseUrl, mainServer)
      const restartMs = Date.now() - restartStarted
      const api2 = createApi(baseUrl)
      await api2.login('admin', 'admin123')
      ctx.api = api2
      drill.must('F3-03', '断电后同一数据目录重启并恢复服务', true, `重启并健康耗时 ${fmtMs(restartMs)}`)
      const afterRunRes = await api2.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}`)
      requireStatus(afterRunRes, 200, '重启后读取锁定验收运行')
      const afterRun = afterRunRes.json()
      drill.must('F3-04', '重启后锁定验收运行完整（签名/锁定/计数不变）',
        afterRun.locked === true && afterRun.status === 'signed' && afterRun.signatureHash === beforeKill.signatureHash
        && JSON.stringify(afterRun.counts) === JSON.stringify(beforeKill.counts) && afterRun.scanSha256 === beforeKill.scanSha256,
        `签名 ${afterRun.signatureHash?.slice(0, 16)}…，锁定 ${afterRun.locked}，用例 ${afterRun.counts.passed}/${afterRun.counts.totalCases}，证据 ${afterRun.counts.evidence}`)
      const listAfter = (await api2.get('/api/project-acceptance/case-runs?phase=sat')).json()
      drill.must('F3-05', '重启后验收运行仍在列表中且保持锁定', Array.isArray(listAfter) && listAfter.some(item => item.id === runId && item.locked === true),
        `SAT 运行 ${listAfter.length} 个，目标 ${runId} 存在=${Array.isArray(listAfter) && listAfter.some(item => item.id === runId)}`)

      const afterArchiveRes = await api2.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/archive`)
      requireStatus(afterArchiveRes, 200, '重启后再次导出归档')
      const afterArchiveArtifact = drill.addArtifact(`acceptance-${runId}-after-poweroff.zip`, afterArchiveRes.buffer)
      const afterVerify = verifyDeliveryArchive(join(outDir, afterArchiveArtifact.path), { expectedSha256: afterArchiveArtifact.sha256, expectedRunId: runId, expectedPhase: 'sat' })
      drill.addArtifact('archive-verification-after-poweroff.json', Buffer.from(JSON.stringify(afterVerify, null, 2) + '\n', 'utf8'))
      drill.must('F3-06', '重启后导出归档仍通过离线校验且签名一致', afterVerify.verdict === 'pass' && afterVerify.summary.signatureHash === beforeKill.signatureHash,
        afterVerify.verdict === 'pass' ? `归档 ${afterArchiveArtifact.sha256.slice(0, 16)}… 校验通过，签名一致` : `问题：${clip(afterVerify.problems.join('；'), 300)}`)

      const lockedMutation = await api2.post(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/cases/SAT-01/evidence`, {
        kind: 'note', fileName: 'should-be-rejected.txt', contentBase64: Buffer.from('锁定后修改', 'utf8').toString('base64'), summary: '锁定后修改应被拒绝'
      })
      drill.must('F3-07', '锁定后修改原件被拒绝（409）', lockedMutation.status === 409, `HTTP ${lockedMutation.status} ${clip(lockedMutation.text(), 160)}`)
      drill.must('F3-08', '断电重启后备份文件仍可读取且摘要不变', existsSync(backupPath) && sha256File(backupPath) === backupSha,
        `${backup.fileName} SHA-256 ${ctx.backupSha256.slice(0, 16)}…`)
      const afterWal = findWalFiles(dataRoot)
      drill.log(`重启后 WAL/共享内存文件 ${afterWal.length} 个${afterWal.length ? '：' + afterWal.map(f => f.path).join(', ') : ''}`)
      const finalRun = (await api2.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}`)).json()
      ctx.finalRun = finalRun
      ctx.powerOff = { exit, walBefore, restartMs, beforeSignature: beforeKill.signatureHash, afterSignature: afterRun.signatureHash }
    })

    await drill.phase('F4', '空白目录恢复与备用机启动', async () => {
      // 主服务已完成断电重启核对，先停掉再验证离线恢复包。
      if (mainServer) { await stopServer(mainServer).catch(() => {}); mainServer = null }
      const recovery = await offlineBackupRecovery(drill, ctx, { backupPath: ctx.backupPath, prefix: 'F4', label: '演练前' })
      ctx.recovery = {
        drill: recovery.node, restore: recovery.restore, restoreTarget: recovery.restoreTarget,
        deploymentRemaining: recovery.restore?.deploymentRemaining ?? []
      }
      // 备用机：同一发布包指向还原后的空目录启动，验证数据与锁定运行可读。
      const standbyBase = `http://127.0.0.1:${await getFreePort()}`
      const standbyLog = join(outDir, 'logs', 'server-standby.log')
      const standby = startServerProcess({ serverDir, dataRoot: recovery.restoreTarget, baseUrl: standbyBase, logFile: standbyLog })
      servers.push(standby)
      await waitHealth(standbyBase, standby)
      const standbyApi = createApi(standbyBase)
      await standbyApi.login('admin', 'admin123')
      const standbyRun = requireStatus(await standbyApi.get(`/api/project-acceptance/case-runs/${encodeURIComponent(ctx.runId)}`), 200, '备用机读取锁定运行').json()
      drill.must('F4-05', '备用机从还原目录启动并可读取锁定验收运行',
        standbyRun.locked === true && standbyRun.signatureHash === ctx.finalRun.signatureHash && standbyRun.status === 'signed',
        `备用机 ${standbyBase}，运行 ${ctx.runId}，签名 ${standbyRun.signatureHash?.slice(0, 16)}…，锁定 ${standbyRun.locked}`)
      const standbyArchiveRes = await standbyApi.get(`/api/project-acceptance/case-runs/${encodeURIComponent(ctx.runId)}/archive`)
      requireStatus(standbyArchiveRes, 200, '备用机导出归档')
      const standbyArtifact = drill.addArtifact(`acceptance-${ctx.runId}-standby.zip`, standbyArchiveRes.buffer)
      const standbyVerify = verifyDeliveryArchive(join(outDir, standbyArtifact.path), { expectedSha256: standbyArtifact.sha256, expectedRunId: ctx.runId, expectedPhase: 'sat' })
      drill.addArtifact('archive-verification-standby.json', Buffer.from(JSON.stringify(standbyVerify, null, 2) + '\n', 'utf8'))
      drill.must('F4-06', '备用机还原数据可再次导出并通过归档离线校验', standbyVerify.verdict === 'pass' && standbyVerify.summary.signatureHash === ctx.finalRun.signatureHash,
        standbyVerify.verdict === 'pass' ? `归档 ${standbyArtifact.sha256.slice(0, 16)}… 校验通过` : `问题：${clip(standbyVerify.problems.join('；'), 300)}`)
      drill.meta.standby = { url: standbyBase, dataRoot: recovery.restoreTarget, signatureHash: standbyRun.signatureHash }
      await stopServer(standby).catch(() => {})
    })
  } catch (error) {
    drill.error = error?.message ?? String(error)
    drill.log(`\n[演练中止] ${drill.error}`)
  } finally {
    for (const server of servers) {
      if (server && !server.isExited()) { try { await stopServer(server, { timeoutMs: 8000 }) } catch { /* ignore */ } }
    }
    ctx.walAfterShutdown = findWalFiles(dataRoot)
    writeOutputs(drill, { tmpRoot, cleanup: !flags['keep-data'] })
    if (!flags['keep-data']) { try { rmSync(tmpRoot, { recursive: true, force: true }) } catch { /* ignore */ } }
    else drill.log(`保留临时数据目录：${tmpRoot}`)
  }
  return drill
}

async function fieldDrill(flags) {
  const startedAt = new Date()
  const required = ['server-url', 'run-id', 'archive', 'backup', 'power-cycle-attested-by', 'witness']
  const missing = required.filter(key => !flags[key])
  if (missing.length) throw new Error(`field 模式缺少参数：${missing.map(key => '--' + key).join('、')}`)
  const outDir = resolveRootPath(flags.out, join(repoRoot, 'docs', 'quality', 'drills', `${dateFolder(startedAt)}-${stamp(startedAt)}-field`))
  const operator = flags.operator ?? process.env.USERNAME ?? process.env.USER ?? 'unknown'
  const witness = flags.witness
  const serverDir = resolveRootPath(flags['server-dir'], join(repoRoot, 'src', 'Scada.Server', 'bin', 'Release', 'net10.0'))
  const backupTool = resolveRootPath(flags['backup-tool'], join(repoRoot, 'tools', 'Scada.BackupTool', 'bin', 'Release', 'net10.0', 'Scada.BackupTool.dll'))
  const baseUrl = String(flags['server-url']).replace(/\/+$/, '')
  const runId = String(flags['run-id'])
  const archivePath = resolve(String(flags.archive))
  const backupPath = resolve(String(flags.backup))
  const tmpRoot = mkdtempSync(join(tmpdir(), 'scada-b5-field-'))
  const drillId = flags['drill-id'] ?? `DLR-${stamp(startedAt)}-FIELD`
  const drill = new Drill({ mode: 'field', drillId, outDir, operator, witness, serverDir, backupTool, baseUrl, dataRoot: null })
  const ctx = { repoRoot, tmpRoot, serverDir, backupTool, outDir }
  let run = null
  const serverExe = join(serverDir, 'Scada.Server.exe')
  const git = gitInfo()

  try {
    await drill.phase('F0', '现场资料与指纹核对', async () => {
      drill.meta = {
        mode: 'field', drillId, operator, witness, host: hostname(), platform: platform(), release: release(), arch: arch(),
        node: process.version, serverUrl: baseUrl, runId, archivePath, backupPath,
        serverExeSha256: existsSync(serverExe) ? sha256File(serverExe) : null,
        backupToolSha256: existsSync(backupTool) ? sha256File(backupTool) : null, git
      }
      drill.must('F0-01', '现场交付归档文件存在', existsSync(archivePath), existsSync(archivePath) ? `${archivePath}（SHA-256 ${sha256File(archivePath)}）` : `缺少 ${archivePath}`)
      drill.must('F0-02', '现场完整备份文件存在', existsSync(backupPath), existsSync(backupPath) ? `${backupPath}（SHA-256 ${sha256File(backupPath)}）` : `缺少 ${backupPath}`)
      drill.must('F0-03', '离线备份工具存在', existsSync(backupTool), existsSync(backupTool) ? backupTool : `缺少 ${backupTool}`)
      drill.check('F0-04', '现场执行环境已记录', true, `OS ${platform()} ${release()} ${arch()}；Node ${process.version}；git ${git.head ? git.head.slice(0, 12) : '-'}；执行人 ${operator}；见证人 ${witness}`)
      drill.writeLog('environment.json', JSON.stringify({ ...drill.meta, startedAt: drill.startedAt }, null, 2))
    })

    await drill.phase('F1', '现场站点运行态核对', async () => {
      const api = createApi(baseUrl)
      const health = await api.get('/api/health/live', { auth: false })
      drill.must('F1-01', '现场站点存活探针可访问', health.status === 200, `${baseUrl}/api/health/live → HTTP ${health.status}`)
      await api.login(flags.user ?? 'admin', flags.password ?? process.env.SCADA_B5_PASSWORD ?? 'admin123')
      drill.must('F1-02', '现场站点管理员可登录', !!api.token, `用户 ${flags.user ?? 'admin'}`)
      const runRes = await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}`)
      requireStatus(runRes, 200, '读取现场验收运行')
      run = runRes.json()
      const signoffs = Array.isArray(run.signoffs) ? run.signoffs : []
      const delivery = signoffs.find(item => item.signerRole === 'delivery')
      const customer = signoffs.find(item => item.signerRole === 'customer')
      drill.must('F1-03', '现场验收运行已双签认并锁定（原件只读）',
        run.id === runId && run.phase === 'sat' && run.environment === 'site' && run.locked === true && run.status === 'signed'
        && /^[0-9a-f]{64}$/.test(run.signatureHash ?? '') && run.readiness?.ready === true && run.hasScan === true
        && !!delivery && !!customer && delivery.signerIdentity?.toLowerCase() !== customer.signerIdentity?.toLowerCase(),
        `运行 ${run.id}，软件 ${run.productVersion}，配置 ${run.configVersion}，签名 ${String(run.signatureHash ?? '').slice(0, 16)}…，签认 ${delivery?.signerName ?? '-'}/${customer?.signerName ?? '-'}，用例 ${run.counts?.passed}/${run.counts?.totalCases}`)
      drill.must('F1-04', '现场 SAT 运行无用例未执行、失败或待核实',
        (run.counts?.failed ?? 0) === 0 && (run.counts?.notExecuted ?? 0) === 0 && (run.counts?.pendingVerification ?? 0) === 0,
        `通过 ${run.counts?.passed}，不适用 ${run.counts?.notApplicable}，失败 ${run.counts?.failed}，未执行 ${run.counts?.notExecuted}，待核实 ${run.counts?.pendingVerification}`)
      const liveArchiveRes = await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/archive`)
      requireStatus(liveArchiveRes, 200, '现场站点导出归档')
      const liveArtifact = drill.addArtifact(`field-live-archive-${runId}.zip`, liveArchiveRes.buffer)
      const liveVerify = verifyDeliveryArchive(join(outDir, liveArtifact.path), { expectedSha256: liveArtifact.sha256, expectedRunId: runId, expectedPhase: 'sat' })
      drill.addArtifact('field-live-archive-verification.json', Buffer.from(JSON.stringify(liveVerify, null, 2) + '\n', 'utf8'))
      drill.must('F1-05', '现场站点当前导出的归档通过离线校验并与运行签名一致',
        liveVerify.verdict === 'pass' && liveVerify.summary.signatureHash === run.signatureHash,
        liveVerify.verdict === 'pass' ? `归档 ${liveArtifact.sha256.slice(0, 16)}… 校验通过` : `问题：${clip(liveVerify.problems.join('；'), 300)}`)
      ctx.run = run
    })

    await drill.phase('F2', '现场交付归档离线复核', async () => {
      const archiveVerify = verifyDeliveryArchive(archivePath, {
        expectedSha256: flags['archive-sha256'], expectedRunId: runId, expectedPhase: 'sat'
      })
      const artifactCopy = drill.copyArtifact(`field-acceptance-${runId}.zip`, archivePath)
      drill.addArtifact('field-archive-verification.json', Buffer.from(JSON.stringify(archiveVerify, null, 2) + '\n', 'utf8'))
      drill.writeLog('field-archive-verification.txt', formatArchiveReport(archiveVerify) + '\n')
      drill.must('F2-01', '现场交付归档离线校验通过（七类材料/摘要/签认/证据/计数）', archiveVerify.verdict === 'pass',
        archiveVerify.verdict === 'pass' ? `17 项检查通过；${artifactCopy.path}（${artifactCopy.sha256}）` : `问题：${clip(archiveVerify.problems.join('；'), 400)}`)
      drill.must('F2-02', '现场归档与现场运行签名/扫描件摘要一致',
        archiveVerify.summary.signatureHash === run.signatureHash && archiveVerify.summary.scanSha256 === run.scanSha256,
        `归档签名 ${String(archiveVerify.summary.signatureHash ?? '').slice(0, 16)}… / 运行签名 ${String(run.signatureHash ?? '').slice(0, 16)}…`)
    })

    await drill.phase('F3', '现场完整备份离线校验、演练与空白目录还原', async () => {
      // 备份工具按 full_*.zip 命名规范识别备份包，校验/演练/还原必须使用原始文件名；
      // 另存到证据目录的副本仅用于留档与摘要记录，不参与工具调用。
      const copied = drill.copyArtifact(`field-backup-${runId}.zip`, backupPath)
      const recovery = await offlineBackupRecovery(drill, ctx, { backupPath, prefix: 'F3', label: '现场' })
      ctx.recovery = { drill: recovery.node, restore: recovery.restore, restoreTarget: recovery.restoreTarget, artifact: copied }
      drill.meta.deploymentRemaining = recovery.restore?.deploymentRemaining ?? []
    })

    await drill.phase('F4', '断电重启见证与恢复后核对', async () => {
      const attestation = {
        powerCycleAttestedBy: flags['power-cycle-attested-by'], witness,
        powerCycleNote: flags['power-cycle-note'] ?? '', recordedAt: isoNow(), operator
      }
      drill.meta.attestation = attestation
      drill.must('F4-01', '断电重启已由现场执行人与见证人确认',
        String(flags['power-cycle-attested-by']).trim().length > 0 && String(witness).trim().length > 0 && String(flags['power-cycle-attested-by']).trim() !== String(witness).trim(),
        `执行人 ${flags['power-cycle-attested-by']}，见证人 ${witness}${attestation.powerCycleNote ? `，备注：${attestation.powerCycleNote}` : ''}`)
      const api = createApi(baseUrl)
      await api.login(flags.user ?? 'admin', flags.password ?? process.env.SCADA_B5_PASSWORD ?? 'admin123')
      const runAfter = requireStatus(await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}`), 200, '重启后读取运行').json()
      drill.must('F4-02', '断电重启后现场运行保持锁定且签名不变',
        runAfter.locked === true && runAfter.status === 'signed' && runAfter.signatureHash === run.signatureHash
        && JSON.stringify(runAfter.counts) === JSON.stringify(run.counts),
        `签名 ${String(runAfter.signatureHash ?? '').slice(0, 16)}…，锁定 ${runAfter.locked}，证据 ${runAfter.counts?.evidence}`)
      const archiveAfter = await api.get(`/api/project-acceptance/case-runs/${encodeURIComponent(runId)}/archive`)
      requireStatus(archiveAfter, 200, '重启后导出归档')
      const afterArtifact = drill.addArtifact(`field-archive-after-powercycle-${runId}.zip`, archiveAfter.buffer)
      const afterVerify = verifyDeliveryArchive(join(outDir, afterArtifact.path), { expectedSha256: afterArtifact.sha256, expectedRunId: runId, expectedPhase: 'sat' })
      drill.addArtifact('field-archive-after-powercycle-verification.json', Buffer.from(JSON.stringify(afterVerify, null, 2) + '\n', 'utf8'))
      drill.must('F4-03', '断电重启后现场导出归档仍通过离线校验且签名不变',
        afterVerify.verdict === 'pass' && afterVerify.summary.signatureHash === run.signatureHash,
        afterVerify.verdict === 'pass' ? `归档 ${afterArtifact.sha256.slice(0, 16)}… 校验通过，签名一致` : `问题：${clip(afterVerify.problems.join('；'), 300)}`)
    })
  } catch (error) {
    drill.error = error?.message ?? String(error)
    drill.log(`\n[现场演练中止] ${drill.error}`)
  } finally {
    writeOutputs(drill, { tmpRoot, cleanup: true })
    try { rmSync(tmpRoot, { recursive: true, force: true }) } catch { /* ignore */ }
  }
  return drill
}

function writeOutputs(drill, extra = {}) {
  drill.finishedAt = isoNow()
  const durationMs = new Date(drill.finishedAt).getTime() - new Date(drill.startedAt).getTime()
  const passed = drill.checks.filter(item => item.ok).length
  const failed = drill.checks.length - passed
  const verdict = !drill.error && drill.checks.length > 0 && failed === 0 ? 'pass' : 'fail'
  const evidence = {
    schemaVersion: 1, tool: 'scada-field-drill', drillId: drill.drillId, mode: drill.mode,
    verdict, startedAt: drill.startedAt, finishedAt: drill.finishedAt, durationMs,
    operator: drill.operator, witness: drill.witness,
    environment: drill.meta, phases: drill.phases, checks: drill.checks,
    artifacts: drill.artifacts, summary: { total: drill.checks.length, passed, failed, error: drill.error },
    extra: { ...extra, tmpRemoved: extra.cleanup === true }
  }
  delete evidence.extra.cleanup
  writeFileSync(join(drill.outDir, 'evidence.json'), JSON.stringify(evidence, null, 2) + '\n', 'utf8')

  const lines = []
  lines.push(`# B5 现场演练证据报告（${drill.mode}）`)
  lines.push('')
  lines.push(`- 演练编号：${drill.drillId}`)
  lines.push(`- 模式：${drill.mode === 'rehearsal' ? '本机演练（rehearsal，非客户现场签收）' : '现场见证演练（field）'}`)
  lines.push(`- 结论：**${verdict === 'pass' ? 'PASS（全部检查通过）' : 'FAIL（存在阻断项）'}**`)
  lines.push(`- 开始：${drill.startedAt}　结束：${drill.finishedAt}　总耗时：${fmtMs(durationMs)}`)
  lines.push(`- 执行人：${drill.operator}　见证人：${drill.witness}`)
  const env = drill.meta ?? {}
  lines.push('')
  lines.push('## 环境与指纹')
  lines.push('')
  lines.push('| 项 | 值 |')
  lines.push('|---|---|')
  if (env.host) lines.push(`| 主机 | ${env.host} / ${env.platform} ${env.release} ${env.arch} / Node ${env.node} |`)
  if (env.serverExeSha256) lines.push(`| 服务端可执行文件 SHA-256 | \`${env.serverExeSha256}\` |`)
  if (env.backupToolSha256) lines.push(`| 离线备份工具 SHA-256 | \`${env.backupToolSha256}\` |`)
  if (env.baseUrl) lines.push(`| 演练站点 | ${env.baseUrl} |`)
  if (env.serverUrl) lines.push(`| 现场站点 | ${env.serverUrl} |`)
  if (env.git) lines.push(`| 源码基线 | ${env.git.head ?? '-'}${env.git.dirty ? '（工作树含未提交改动）' : ''} |`)
  if (drill.mode === 'rehearsal') lines.push('| 数据目录 | 演练临时目录（结束后清理） |')
  lines.push('')
  lines.push('## 检查清单')
  lines.push('')
  lines.push('| 阶段 | 检查项 | 结果 | 说明 |')
  lines.push('|---|---|---|---|')
  for (const item of drill.checks) {
    lines.push(`| ${item.id} | ${item.name} | ${item.ok ? '通过' : '失败'} | ${String(item.detail).replace(/\|/g, '\\|')} |`)
  }
  if (drill.error) {
    lines.push('')
    lines.push(`> 演练中止原因：${drill.error}`)
  }
  lines.push('')
  lines.push('## 阶段耗时')
  lines.push('')
  lines.push('| 阶段 | 名称 | 结果 | 耗时 |')
  lines.push('|---|---|---|---|')
  for (const phase of drill.phases) lines.push(`| ${phase.id} | ${phase.name} | ${phase.ok ? '完成' : '失败'} | ${fmtMs(phase.durationMs)} |`)
  lines.push('')
  lines.push('## 产物与摘要')
  lines.push('')
  lines.push('| 文件 | 字节 | SHA-256 |')
  lines.push('|---|---:|---|')
  for (const artifact of drill.artifacts) lines.push(`| \`${artifact.path}\` | ${artifact.bytes} | \`${artifact.sha256}\` |`)
  lines.push('')
  lines.push('## 口径与边界')
  lines.push('')
  if (drill.mode === 'rehearsal') {
    lines.push('- 本演练在本机以临时数据目录启动真实 `Scada.Server` 进程，覆盖离线部署、SAT 用例与双签归档、强制终止（模拟断电）、重启恢复、完整备份离线演练与空白目录还原、备用机启动。')
    lines.push('- SAT-04 为真实动作用例：演练站无现场 PLC、真实写入授权与现场条件确认，按“不适用”记录并在结果中注明；正式现场演练必须执行真实写入并取得 `write-test` 记录，否则签收会被阻塞。')
    lines.push('- 双签认姓名与身份带演练标记（`REHEARSAL-*`），签认意见注明“演练（非客户见证）”，不构成客户验收结论；现场演练必须由交付方与客户方两名独立身份人员签署并上传纸质签认扫描件。')
    lines.push('- 完整备份还原后 `deploymentRemaining` 列出的站点部署项（站点文件、JWT 密钥、驱动插件、网关身份、许可）仍需在备用机补齐，见 `docs/recovery-checklist.md`。')
  } else {
    lines.push('- 本报告核对现场站点运行态与离线产物：交付归档 17 项离线校验、完整备份离线校验/演练/还原、断电重启见证与重启后运行/归档一致性。')
    lines.push('- 断电重启由现场执行人与见证人确认并记录；现场真实写入测试（SAT-04）的授权、现场条件确认与回读结果以签收运行内证据为准。')
    lines.push('- 完整备份还原后 `deploymentRemaining` 列出仍需在备用机补齐的部署配置，切换前必须逐项补齐。')
  }
  lines.push('')
  lines.push('## 检查输出记录')
  lines.push('')
  lines.push('```text')
  for (const line of drill.transcript) lines.push(line)
  lines.push('```')
  writeFileSync(join(drill.outDir, 'report.md'), lines.join('\n') + '\n', 'utf8')
  writeFileSync(join(drill.outDir, 'logs', 'drill.log'), drill.transcript.join('\n') + '\n', 'utf8')

  console.log('')
  console.log(`演练结论：${verdict === 'pass' ? 'PASS' : 'FAIL'}（检查 ${passed}/${drill.checks.length} 通过，耗时 ${fmtMs(durationMs)}）`)
  console.log(`证据目录：${drill.outDir}`)
  console.log(`  - evidence.json`)
  console.log(`  - report.md`)
  if (failed > 0) {
    for (const item of drill.checks.filter(c => !c.ok)) console.log(`  [阻断] ${item.id} ${item.name}：${item.detail}`)
  }
  process.exitCode = verdict === 'pass' ? 0 : 1
}

function printHelp() {
  console.log(`B5 现场演练工具

用法：
  node tools/drills/field-drill.mjs rehearsal [--out <目录>] [--port <端口>] [--operator <姓名>] [--witness <姓名>] [--keep-data] [--server-dir <发布目录>] [--backup-tool <dll>]
  node tools/drills/field-drill.mjs field --server-url <http://站点:端口> --run-id <SAT-运行号> --archive <交付归档.zip> --backup <完整备份.zip> --power-cycle-attested-by <执行人> --witness <见证人>
        [--user admin] [--password <口令或 SCADA_B5_PASSWORD>] [--out <目录>] [--archive-sha256 <hex>] [--power-cycle-note <说明>] [--operator <姓名>]

rehearsal 在本机临时数据目录启动真实服务，依次执行离线部署预检、SAT 签收归档、断电重启、完整备份离线演练与空白目录还原、备用机启动；
field 对现场演练产物做离线复核：站点运行态、交付归档 17 项校验、备份校验/演练/还原、断电重启见证与重启后归档一致性。`)
}

const parsed = parseArgs(process.argv.slice(2))
if (!parsed.mode || parsed.flags.help || parsed.mode === '--help') {
  printHelp()
  process.exit(parsed.mode ? 0 : 2)
}
try {
  if (parsed.mode === 'rehearsal') await rehearse(parsed.flags)
  else if (parsed.mode === 'field') await fieldDrill(parsed.flags)
  else { console.error(`未知模式：${parsed.mode}`); printHelp(); process.exit(2) }
} catch (error) {
  console.error(`演练工具执行失败：${error?.stack ?? error}`)
  process.exit(1)
}
