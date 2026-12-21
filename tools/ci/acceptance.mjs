#!/usr/bin/env node
// 可重复验收：全新安装 → 旧库升级 → 模拟采集（Modbus/OPC）→ 报警 → 控制写入 → 断网补传 → 备份恢复 → 程序回退。
// 归档 report.json/report.md、逐步日志、模拟输入、包版本与校验结果；失败区分构建环境/断言/超时/未执行。
import { spawn, spawnSync } from 'node:child_process'
import { createHash, randomUUID } from 'node:crypto'
import { createServer, Socket } from 'node:net'
import { once } from 'node:events'
import { cpSync, existsSync, mkdirSync, readFileSync, rmSync, writeFileSync, createWriteStream, readdirSync, statSync } from 'node:fs'
import { dirname, join, resolve, relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import os from 'node:os'

const REPO = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..')
const argv = process.argv.slice(2)
const arg = name => { const i = argv.indexOf(name); return i < 0 ? undefined : argv[i + 1] }
const has = name => argv.includes(name)
const outputDir = resolve(arg('--output') ?? join(REPO, 'TestResults', 'acceptance'))
const noBuild = has('--no-build')
const selfTest = has('--self-test')
const keepData = has('--keep-data')
const serverDir = resolve(arg('--server-dir') ?? join(REPO, 'src', 'Scada.Server', 'bin', 'Release', 'net10.0'))
const previousServerDir = arg('--previous-server-dir') ? resolve(arg('--previous-server-dir')) : undefined
const modbusDir = resolve(arg('--modbus-dir') ?? join(REPO, 'tools', 'Scada.ModbusSimulator', 'bin', 'Release', 'net10.0'))
const opcDir = resolve(arg('--opc-dir') ?? join(REPO, 'tools', 'Scada.OpcSimulator', 'bin', 'Release', 'net10.0'))
const backupToolDir = resolve(arg('--backup-tool-dir') ?? join(REPO, 'tools', 'Scada.BackupTool', 'bin', 'Release', 'net10.0'))

const categoryLabels = { environment: '构建环境', assertion: '断言失败', timeout: '超时', 'not-run': '未执行' }
class TimeoutError extends Error { constructor(message) { super(message); this.name = 'TimeoutError'; this.category = 'timeout' } }
class AcceptanceAssertion extends Error { constructor(message) { super(message); this.name = 'AssertionError'; this.category = 'assertion' } }
const assert = (condition, message) => { if (!condition) throw new AcceptanceAssertion(message) }
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))

function classify(error, stepId) {
  if (error?.category && categoryLabels[error.category]) return { category: error.category, label: categoryLabels[error.category] }
  const message = String(error?.message ?? error ?? '')
  if (error?.name === 'TimeoutError' || error?.name === 'AbortError' || error?.code === 'ETIMEDOUT' || /timed?\s*out|timeout|超时/i.test(message))
    return { category: 'timeout', label: categoryLabels.timeout }
  if (error?.name === 'AssertionError' || /断言|expected|assert/i.test(message) && !/spawn|ENOENT/i.test(message))
    return { category: 'assertion', label: categoryLabels.assertion }
  if (stepId === 'build' || error?.code === 'ENOENT' || error?.code === 'EACCES' || error?.code === 'EPERM' || /spawn|dotnet|nuget|SDK/i.test(message))
    return { category: 'environment', label: categoryLabels.environment }
  return { category: 'assertion', label: categoryLabels.assertion }
}

function resetOutput() {
  rmSync(outputDir, { recursive: true, force: true })
  mkdirSync(join(outputDir, 'logs'), { recursive: true })
  mkdirSync(join(outputDir, 'steps'), { recursive: true })
}
resetOutput()
const startedAt = new Date()
const steps = []
let activeStepLog = null
function logLine(line) {
  if (activeStepLog) activeStepLog.write(`${new Date().toISOString()} ${line}\n`)
  if (has('--verbose')) process.stdout.write(`${line}\n`)
}
async function runStep(id, name, fn, deps = [], timeoutMs = 120000) {
  const entry = {
    id, name, status: 'passed', category: null, failureLabel: null, error: null,
    startedTs: Date.now(), finishedTs: null, durationMs: null
  }
  steps.push(entry)
  const failedDeps = deps.filter(dep => steps.find(x => x.id === dep)?.status !== 'passed')
  if (failedDeps.length > 0) {
    entry.status = 'not-run'
    entry.category = 'not-run'
    entry.failureLabel = categoryLabels['not-run']
    entry.error = `前置步骤未通过：${failedDeps.join(', ')}`
    entry.finishedTs = Date.now(); entry.durationMs = entry.finishedTs - entry.startedTs
    writeFileSync(join(outputDir, 'steps', `${id}.log`), `${entry.error}\n`)
    return null
  }
  const logPath = join(outputDir, 'steps', `${id}.log`)
  activeStepLog = createWriteStream(logPath)
  logLine(`START ${id} ${name}`)
  try {
    const result = await withTimeout(Promise.resolve().then(() => fn()), timeoutMs, `${id} 超时（${timeoutMs}ms）`)
    entry.finishedTs = Date.now(); entry.durationMs = entry.finishedTs - entry.startedTs
    logLine(`PASS ${id} ${entry.durationMs}ms`)
    return result
  } catch (error) {
    const classified = classify(error, id)
    entry.status = 'failed'
    entry.category = classified.category
    entry.failureLabel = classified.label
    entry.error = String(error?.message ?? error)
    entry.finishedTs = Date.now(); entry.durationMs = entry.finishedTs - entry.startedTs
    logLine(`FAIL ${id} [${classified.category}] ${entry.error}`)
    if (error?.stack) logLine(error.stack)
    return null
  } finally {
    activeStepLog?.end()
    activeStepLog = null
  }
}
function withTimeout(promise, ms, message) {
  let timer
  return Promise.race([
    promise,
    new Promise((_, reject) => { timer = setTimeout(() => reject(new TimeoutError(message)), ms) })
  ]).finally(() => clearTimeout(timer))
}

function sha256File(file) {
  if (!existsSync(file)) return null
  return createHash('sha256').update(readFileSync(file)).digest('hex')
}
function gitInfo() {
  const run = args => {
    const result = spawnSync('git', args, { cwd: REPO, encoding: 'utf8' })
    return result.status === 0 ? result.stdout.trim() : null
  }
  const commit = run(['rev-parse', 'HEAD'])
  const status = run(['status', '--porcelain'])
  return { commit, shortCommit: commit?.slice(0, 12) ?? null, branch: run(['rev-parse', '--abbrev-ref', 'HEAD']), dirty: Boolean(status) }
}
function packageInfo() {
  const git = gitInfo()
  const files = {
    server: join(serverDir, 'Scada.Server.dll'),
    modbusSimulator: join(modbusDir, 'Scada.ModbusSimulator.dll'),
    opcSimulator: join(opcDir, 'Scada.OpcSimulator.dll'),
    backupTool: join(backupToolDir, 'Scada.BackupTool.dll')
  }
  const checksums = Object.fromEntries(Object.entries(files).map(([key, file]) => [key, {
    file: relative(REPO, file), exists: existsSync(file), bytes: existsSync(file) ? statSync(file).size : 0, sha256: sha256File(file)
  }]))
  const version = process.env.SCADA_PACKAGE_VERSION ?? git.shortCommit ?? 'unknown'
  return { version, git, checksums }
}

const simulatorInput = {
  modbus: {
    port: null, unitId: 1, device: { name: 'acceptance-modbus', protocol: 'ModbusTcp', host: '127.0.0.1', stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 200, timeoutMs: 1000 },
    tag: { name: 'acceptance-modbus-value', area: 'HoldingRegister', address: 5, dataType: 'Float', scale: 1, offset: 0, writable: true },
    write: { tag: 'acceptance-modbus-value', value: 77 }
  },
  opc: {
    endpoint: null, pkiDir: null, device: { name: 'acceptance-opc', protocol: 'OpcUa', pollIntervalMs: 500, timeoutMs: 15000, securityMode: 'None', securityPolicy: 'None' },
    folder: 'Scada', node: 'Temperature', expectedValue: 23.5
  },
  alarm: { tag: 'acceptance-modbus-value', ruleType: 'High', threshold: 20, level: 'Critical', message: 'acceptance-high-alarm' },
  offlineBackfill: { onlineValue: 12.5, offlineValue: 999, offlineOffsetMs: -3600000, tagName: 'acceptance-edge-value' }
}

const processes = []
function logStream(name) {
  return createWriteStream(join(outputDir, 'logs', name), { flags: 'a' })
}
function startProcess(command, args, { cwd = REPO, env = {}, logName, onOutput } = {}) {
  const out = logStream(logName)
  const child = spawn(command, args, { cwd, env: { ...process.env, ...env }, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] })
  const record = { child, command, args, logName, exited: false, exitCode: null }
  child.on('error', error => { out.write(`SPAWN ERROR: ${error.stack ?? error}\n`); record.spawnError = error })
  child.on('exit', (code, signal) => { record.exited = true; record.exitCode = code; out.write(`EXIT code=${code} signal=${signal}\n`); out.end() })
  for (const stream of [child.stdout, child.stderr]) {
    stream.on('data', data => {
      const text = data.toString()
      out.write(text)
      onOutput?.(text)
    })
  }
  processes.push(record)
  return record
}
async function stopProcess(record) {
  if (!record || record.exited || record.child.exitCode !== null || record.child.signalCode !== null) return
  const exited = once(record.child, 'exit')
  try { record.child.kill() } catch { }
  await Promise.race([exited, sleep(5000)])
  if (!record.exited) { try { record.child.kill('SIGKILL') } catch { } }
}
async function stopAll() {
  for (const record of [...processes].reverse()) await stopProcess(record)
  processes.length = 0
}
function freePort() {
  return new Promise((resolve, reject) => {
    const probe = createServer()
    probe.once('error', reject)
    probe.listen(0, '127.0.0.1', () => {
      const port = probe.address().port
      probe.close(error => error ? reject(error) : resolve(port))
    })
  })
}
async function waitTcp(port, timeoutMs = 15000) {
  const deadline = Date.now() + timeoutMs
  while (Date.now() < deadline) {
    try {
      await new Promise((resolve, reject) => {
        const probe = new Socket()
        probe.setTimeout(1000)
        probe.once('connect', () => { probe.destroy(); resolve() })
        probe.once('timeout', () => { probe.destroy(); reject(new Error('connect timeout')) })
        probe.once('error', error => { probe.destroy(); reject(error) })
        probe.connect(port, '127.0.0.1')
      })
      return
    } catch { await sleep(150) }
  }
  throw new TimeoutError(`等待端口 ${port} 监听超时`)
}

function commandFailure(message, detail) {
  const error = new Error(`${message}${detail ? `\n${detail}` : ''}`)
  error.category = 'environment'
  return error
}
function runCommand(command, args, { cwd = REPO, timeoutMs = 300000, logName = 'build' } = {}) {
  const out = logStream(logName)
  const result = spawnSync(command, args, { cwd, encoding: 'utf8', timeout: timeoutMs, windowsHide: true, shell: false })
  out.write(`$ ${command} ${args.join(' ')}\n${result.stdout ?? ''}${result.stderr ?? ''}`)
  out.end()
  if (result.error) {
    if (result.error.code === 'ETIMEDOUT') throw new TimeoutError(`命令超时（${timeoutMs}ms）：${command} ${args.join(' ')}`)
    throw commandFailure(`命令启动失败：${command}`, result.error.message)
  }
  if (result.status !== 0) throw commandFailure(`命令失败（退出码 ${result.status}）：${command} ${args.join(' ')}`, `${result.stdout ?? ''}${result.stderr ?? ''}`.slice(-4000))
  return result
}

async function http(baseUrl, path, { method = 'GET', body, token, rawBody, headers = {}, timeoutMs = 30000, expectOk = true } = {}) {
  let response
  try {
    response = await fetch(baseUrl + path, {
      method,
      signal: AbortSignal.timeout(timeoutMs),
      headers: {
        ...(rawBody !== undefined || body !== undefined ? { 'Content-Type': 'application/json' } : {}),
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
        ...headers
      },
      body: rawBody !== undefined ? rawBody : body === undefined ? undefined : JSON.stringify(body)
    })
  } catch (error) {
    if (error?.name === 'TimeoutError' || error?.name === 'AbortError') throw new TimeoutError(`HTTP ${method} ${path} 超时`)
    if (error?.cause?.code === 'ECONNREFUSED' || error?.code === 'ECONNREFUSED') {
      const envError = new Error(`HTTP ${method} ${path} 连接失败：${error.message}`); envError.category = 'environment'; throw envError
    }
    throw error
  }
  if (!response.ok && expectOk) {
    const text = await response.text().catch(() => '')
    throw new AcceptanceAssertion(`${method} ${path} 返回 ${response.status}：${text.slice(0, 1000)}`)
  }
  return response
}
async function jsonRequest(baseUrl, path, options = {}) {
  const response = await http(baseUrl, path, options)
  const text = await response.text()
  if (!text) return null
  try { return JSON.parse(text) } catch { return text }
}
async function waitFor(description, fn, timeoutMs = 25000, intervalMs = 200) {
  const deadline = Date.now() + timeoutMs
  let last
  while (Date.now() < deadline) {
    try {
      const value = await fn()
      if (value) return value
    } catch (error) {
      if (error instanceof TimeoutError || error?.category === 'environment' || error?.category === 'assertion') throw error
      last = error
    }
    await sleep(intervalMs)
  }
  throw new TimeoutError(`等待超时：${description}${last ? `（最后错误：${last.message}）` : ''}`)
}

function copyRelease(source, target) {
  assert(existsSync(join(source, 'Scada.Server.dll')), `缺少服务端程序：${join(source, 'Scada.Server.dll')}`)
  mkdirSync(target, { recursive: true })
  cpSync(source, target, {
    recursive: true,
    filter: path => {
      const rel = relative(source, path).replaceAll('\\', '/')
      if (!rel) return true
      if (rel === 'appsettings.Site.json') return false
      if (/^(data|logs|backups|reports|diagnostics|history)(\/|$)/.test(rel)) return false
      if (rel.endsWith('.pdb')) return false
      return true
    }
  })
}

async function selfTestRun() {
  await runStep('pass-step', '通过步骤', async () => { await sleep(10); return true })
  await runStep('assert-step', '断言失败示例', async () => { assert(false, '预期值与实际值不一致') })
  await runStep('timeout-step', '超时示例', async () => { await sleep(500) }, [], 50)
  await runStep('environment-step', '构建环境示例', async () => { throw commandFailure('模拟构建环境失败') })
  await runStep('not-run-step', '未执行示例', async () => { return true }, ['assert-step'])
}

let workDir = null
let baseUrl = null
let token = null
let server = null
let modbusSim = null
let opcSim = null
let markerDeviceName = 'acceptance-marker'
let modbusDevice = null, modbusTag = null, opcDevice = null, opcTag = null
const releases = {}

async function startServer(directory, dataRoot) {
  const port = await freePort()
  const url = `http://127.0.0.1:${port}`
  server = startProcess('dotnet', [
    join(directory, 'Scada.Server.dll'),
    '--environment=Production', `--contentRoot=${directory}`, `--Scada:DataRoot=${dataRoot}`,
    `--Kestrel:Endpoints:Http:Url=${url}`, '--Scada:SeedDemoData=false', '--Scada:OpenBrowserOnStart=false',
    '--Scada:RequirePasswordChangeOnFirstLogin=false', '--Scada:HealthAnonymous=true', '--Gateway:AllowLoopbackHttp=true'
  ], { cwd: workDir, env: { SCADA_NO_BROWSER: '1', SCADA_NO_TRAY: '1' }, logName: `server-${Date.now()}.log` })
  baseUrl = url
  await waitFor(`服务端 ${url} 启动`, async () => {
    if (server.exited) throw commandFailure(`服务端提前退出（code=${server.exitCode}）`)
    if (server.spawnError) throw commandFailure(`服务端启动失败：${server.spawnError.message}`)
    try {
      const response = await fetch(`${url}/health/live`, { signal: AbortSignal.timeout(1500) })
      return response.ok
    } catch (error) {
      if (error?.name === 'TimeoutError' || error?.name === 'AbortError' || error?.cause?.code === 'ECONNREFUSED') return false
      throw error
    }
  }, 30000, 400)
  const loginOnce = async password => {
    const response = await http(url, '/api/auth/login', { method: 'POST', body: { userName: 'admin', password }, expectOk: false })
    return response.status === 200 ? await response.json() : null
  }
  let session = await loginOnce('admin123')
  let usedPassword = 'admin123'
  if (!session) { session = await loginOnce('Acceptance#12345'); usedPassword = 'Acceptance#12345' }
  assert(Boolean(session?.token), '登录失败')
  if (session.mustChangePassword || session.user?.mustChangePassword) {
    await jsonRequest(url, '/api/auth/password', {
      method: 'POST', token: session.token, body: { currentPassword: usedPassword, newPassword: 'Acceptance#12345' }
    })
    session = await loginOnce('Acceptance#12345')
    assert(Boolean(session?.token), '修改默认密码后登录失败')
  }
  token = session.token
}
async function stopServer() {
  await stopProcess(server)
  server = null
}
async function startModbusSimulator() {
  const port = await freePort()
  simulatorInput.modbus.port = port
  modbusSim = startProcess('dotnet', [join(modbusDir, 'Scada.ModbusSimulator.dll'), String(port), '1'], { logName: 'sim-modbus.log' })
  await waitTcp(port, 15000)
  assert(!modbusSim.exited, 'Modbus 模拟器启动后退出')
  return port
}
async function startOpcSimulator() {
  const port = await freePort()
  const pki = join(workDir, 'opc-pki')
  mkdirSync(pki, { recursive: true })
  const endpoint = `opc.tcp://localhost:${port}/ScadaSimulator`
  simulatorInput.opc.endpoint = endpoint
  simulatorInput.opc.pkiDir = pki
  opcSim = startProcess('dotnet', [join(opcDir, 'Scada.OpcSimulator.dll'), `--endpoint=${endpoint}`, `--pki=${pki}`, '--accept-test-clients=true'], { logName: 'sim-opc.log' })
  await waitTcp(port, 20000)
  await waitFor('OPC UA 模拟器就绪', async () => {
    assert(!opcSim.exited, 'OPC UA 模拟器启动后退出')
    const log = readFileSync(join(outputDir, 'logs', 'sim-opc.log'), 'utf8')
    return log.includes('OPC UA server listening at')
  }, 20000, 100)
  return { port, endpoint, pki }
}

async function runAcceptance() {
  workDir = join(outputDir, 'work')
  mkdirSync(workDir, { recursive: true })
  const dataDir = join(workDir, 'data')
  const v1Dir = join(workDir, 'releases', 'v1')
  const v2Dir = join(workDir, 'releases', 'v2')
  mkdirSync(dirname(v1Dir), { recursive: true })

  await runStep('build', '构建服务端、模拟器与备份工具', async () => {
    if (noBuild) {
      assert(existsSync(join(serverDir, 'Scada.Server.dll')), `缺少服务端构建产物：${serverDir}`)
      assert(existsSync(join(modbusDir, 'Scada.ModbusSimulator.dll')), `缺少 Modbus 模拟器构建产物：${modbusDir}`)
      assert(existsSync(join(opcDir, 'Scada.OpcSimulator.dll')), `缺少 OPC 模拟器构建产物：${opcDir}`)
      assert(existsSync(join(backupToolDir, 'Scada.BackupTool.dll')), `缺少备份工具构建产物：${backupToolDir}`)
      return { skipped: true }
    }
    const props = ['-c', 'Release', '-p:SuppressTfmSupportBuildWarnings=true', '-p:UseSharedCompilation=false', '-m:1']
    for (const project of [
      'src/Scada.Server/Scada.Server.csproj',
      'tools/Scada.ModbusSimulator/Scada.ModbusSimulator.csproj',
      'tools/Scada.OpcSimulator/Scada.OpcSimulator.csproj',
      'tools/Scada.BackupTool/Scada.BackupTool.csproj'
    ]) runCommand('dotnet', ['build', project, ...props], { logName: `build-${project.split('/').pop()}.log` })
    return { skipped: false }
  }, [], 600000)

  await runStep('prepare-releases', '准备可回退的发布目录', async () => {
    copyRelease(previousServerDir ?? serverDir, v1Dir)
    copyRelease(serverDir, v2Dir)
    releases.v1 = v1Dir; releases.v2 = v2Dir
    return { v1: v1Dir, v2: v2Dir, previousProvided: Boolean(previousServerDir) }
  }, ['build'])

  await runStep('fresh-install', '全新安装（独立数据目录）', async () => {
    await startServer(v1Dir, dataDir)
    const devices = await jsonRequest(baseUrl, '/api/devices', { token })
    assert(Array.isArray(devices), '设备列表格式不正确')
    const created = await jsonRequest(baseUrl, '/api/devices', {
      method: 'POST', token,
      body: { name: markerDeviceName, protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502, stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 500, enabled: false }
    })
    assert(created?.id > 0, '全新安装后无法创建设备')
    assert(existsSync(join(dataDir, 'appsettings.Site.json')), '全新数据目录未生成站点配置')
    return { dataDir, markerDeviceId: created.id }
  }, ['prepare-releases'])

  await runStep('legacy-upgrade', '旧库升级（保留既有数据）', async () => {
    await stopServer()
    await startServer(v2Dir, dataDir)
    const devices = await jsonRequest(baseUrl, '/api/devices', { token })
    assert(devices.some(x => x.name === markerDeviceName), '升级后既有设备数据丢失')
    return { release: v2Dir }
  }, ['fresh-install'])

  await runStep('simulator-collect', '模拟采集（Modbus + OPC UA）', async () => {
    const modbusPort = await startModbusSimulator()
    const opc = await startOpcSimulator()
    simulatorInput.modbus.device.port = modbusPort
    modbusDevice = await jsonRequest(baseUrl, '/api/devices', {
      method: 'POST', token,
      body: { ...simulatorInput.modbus.device, port: modbusPort, enabled: true, areaId: 1 }
    })
    assert(modbusDevice?.id > 0, 'Modbus 设备创建失败')
    modbusTag = await jsonRequest(baseUrl, '/api/tags', {
      method: 'POST', token,
      body: { deviceId: modbusDevice.id, ...simulatorInput.modbus.tag, archiveMode: 'Periodic', archivePeriodSec: 1, deadband: 0 }
    })
    assert(modbusTag?.id > 0, 'Modbus 测点创建失败')
    await waitFor('Modbus 模拟值采集', async () => {
      const rows = await jsonRequest(baseUrl, `/api/realtime?tagIds=${modbusTag.id}`, { token })
      return Array.isArray(rows) && rows[0]?.quality === 'Good' && rows[0]?.value !== null
    }, 25000)

    const opcInput = {
      name: simulatorInput.opc.device.name, protocol: 'OpcUa', host: '', port: 502, stationNumber: 1,
      byteOrder: 'ABCD', pollIntervalMs: 500, timeoutMs: 15000, enabled: false, areaId: 1,
      opcEndpointUrl: opc.endpoint, opcSecurityMode: 'None', opcSecurityPolicy: 'None', opcUserName: ''
    }
    opcDevice = await jsonRequest(baseUrl, '/api/devices', { method: 'POST', token, body: opcInput })
    assert(opcDevice?.id > 0, 'OPC UA 设备创建失败')
    const root = await jsonRequest(baseUrl, `/api/devices/${opcDevice.id}/opc/browse`, { method: 'POST', token, body: { nodeId: 'i=85', limit: 100 } })
    const folder = root.nodes?.find(x => x.displayName === simulatorInput.opc.folder)
    assert(folder, 'OPC 模拟器未暴露 Scada 目录')
    const page = await jsonRequest(baseUrl, `/api/devices/${opcDevice.id}/opc/browse`, { method: 'POST', token, body: { nodeId: folder.nodeId, limit: 100 } })
    const node = page.nodes?.find(x => x.displayName === simulatorInput.opc.node)
    assert(node?.nodeId, 'OPC 模拟器未暴露 Temperature 节点')
    opcTag = await jsonRequest(baseUrl, '/api/tags', {
      method: 'POST', token,
      body: {
        deviceId: opcDevice.id, name: 'acceptance-opc-temperature', area: 'OpcNode', nodeId: node.nodeId,
        address: 0, dataType: 'Float', scale: 1, offset: 0, writable: false, archiveMode: 'Periodic', archivePeriodSec: 1, deadband: 0.1
      }
    })
    assert(opcTag?.id > 0, 'OPC 测点创建失败')
    const updated = await jsonRequest(baseUrl, `/api/devices/${opcDevice.id}`, {
      method: 'PUT', token, body: { ...opcInput, enabled: true, opcPassword: null }
    })
    assert(updated?.id === opcDevice.id, 'OPC 设备启用失败')
    await waitFor('OPC 模拟值采集', async () => {
      const rows = await jsonRequest(baseUrl, `/api/realtime?tagIds=${opcTag.id}`, { token })
      return Array.isArray(rows) && rows[0]?.quality === 'Good' && Math.abs((rows[0]?.value ?? 0) - simulatorInput.opc.expectedValue) < 0.01
    }, 30000)
    return { modbusPort, modbusTagId: modbusTag.id, opcEndpoint: opc.endpoint, opcTagId: opcTag.id }
  }, ['legacy-upgrade'])

  await runStep('alarm-once', '触发一次报警', async () => {
    const rule = await jsonRequest(baseUrl, '/api/alarm-rules', {
      method: 'POST', token,
      body: {
        tagId: modbusTag.id, type: simulatorInput.alarm.ruleType, threshold: simulatorInput.alarm.threshold,
        level: simulatorInput.alarm.level, delaySec: 0, recoverDeadband: 0, enabled: true, message: simulatorInput.alarm.message
      }
    })
    assert(rule?.id > 0, '报警规则创建失败')
    const alarm = await waitFor('报警产生', async () => {
      const list = await jsonRequest(baseUrl, '/api/alarms?live=true', { token })
      return Array.isArray(list) ? list.find(x => x.ruleId === rule.id && x.state === 'Unack') : null
    }, 25000)
    return { ruleId: rule.id, tagId: modbusTag.id, alarmId: alarm.id, state: alarm.state }
  }, ['simulator-collect'])

  await runStep('control-write', '执行一次写入', async () => {
    const point = await jsonRequest(baseUrl, `/api/control/points/${modbusTag.id}`, {
      method: 'PUT', token,
      body: { requireConfirm: false, dualApproval: false, approvalTimeoutSec: 300, permitExpression: null, permitMessage: null, limitMin: null, limitMax: null, maxStep: null, feedbackExpression: null, feedbackTimeoutMs: 5000 }
    })
    assert(point, '控制点配置失败')
    await jsonRequest(baseUrl, '/api/control/check', { method: 'POST', token, body: { tagId: modbusTag.id, value: simulatorInput.modbus.write.value } })
    const command = await jsonRequest(baseUrl, '/api/commands', {
      method: 'POST', token,
      body: { tagId: modbusTag.id, value: simulatorInput.modbus.write.value, requestId: randomUUID(), confirmed: true }
    })
    assert(command?.success === true, `写入命令未成功：${JSON.stringify(command)}`)
    await waitFor('写入回读', async () => {
      const rows = await jsonRequest(baseUrl, `/api/realtime?tagIds=${modbusTag.id}`, { token })
      return Array.isArray(rows) && Math.abs((rows[0]?.value ?? -1) - simulatorInput.modbus.write.value) < 0.5
    }, 15000)
    return { commandId: command.commandId ?? command.id ?? null, value: simulatorInput.modbus.write.value }
  }, ['simulator-collect'])

  await runStep('offline-backfill', '断网补传（旧时间戳回补且不覆盖实时值）', async () => {
    const gatewayIdentity = await jsonRequest(baseUrl, '/api/gateways', { method: 'POST', token, body: { name: `acceptance-gateway-${Date.now()}` } })
    assert(gatewayIdentity?.id > 0 && gatewayIdentity.token, '网关身份创建失败')
    const gatewayHeaders = { Authorization: `Gateway ${gatewayIdentity.id}:${gatewayIdentity.token}` }
    const remoteInput = {
      name: 'acceptance-edge-device', protocol: 'OpcUa', host: '', port: 502, stationNumber: 1, byteOrder: 'ABCD',
      pollIntervalMs: 1000, timeoutMs: 3000, enabled: false, areaId: 1,
      opcEndpointUrl: 'opc.tcp://unreachable-edge-only:4840', opcSecurityMode: 'SignAndEncrypt', opcSecurityPolicy: 'Basic256Sha256',
      opcUserName: 'operator', opcPassword: 'remote-config-private-password'
    }
    const remoteDevice = await jsonRequest(baseUrl, '/api/devices', { method: 'POST', token, body: remoteInput })
    assert(remoteDevice?.id > 0, '远程设备创建失败')
    const remoteTag = await jsonRequest(baseUrl, '/api/tags', {
      method: 'POST', token,
      body: {
        deviceId: remoteDevice.id, name: simulatorInput.offlineBackfill.tagName, area: 'OpcNode', nodeId: 'nsu=urn:edge;s=Temperature',
        address: 0, dataType: 'Float', scale: 1, offset: 0, writable: true, archiveMode: 'Periodic', archivePeriodSec: 600, deadband: 0.1
      }
    })
    assert(remoteTag?.id > 0, '远程测点创建失败')
    await jsonRequest(baseUrl, `/api/gateways/assignments/${remoteDevice.id}`, { method: 'POST', token, body: { gatewayId: gatewayIdentity.id } })
    await jsonRequest(baseUrl, `/api/devices/${remoteDevice.id}`, { method: 'PUT', token, body: { ...remoteInput, enabled: true, opcPassword: null } })
    const streamId = randomUUID(), instanceId = randomUUID()
    const session = await jsonRequest(baseUrl, '/api/gateway-agent/hello', {
      method: 'POST', headers: gatewayHeaders, body: { version: 1, streamId, instanceId, agentVersion: 'acceptance' }
    })
    assert(session?.sessionId, '网关会话建立失败')
    const sessionHeaders = { ...gatewayHeaders, 'X-Scada-Session': session.sessionId }
    const config = await jsonRequest(baseUrl, '/api/gateway-agent/configuration', { headers: sessionHeaders })
    assert(config?.revision, '网关配置获取失败')
    await jsonRequest(baseUrl, '/api/gateway-agent/heartbeat', {
      method: 'POST', headers: sessionHeaders, body: { appliedRevision: config.revision, pendingBatches: 1, pendingBytes: 512 }
    })
    const postPacket = async packet => {
      const text = JSON.stringify(packet)
      const hash = createHash('sha256').update(text).digest('hex')
      return http(baseUrl, '/api/gateway-agent/telemetry', {
        method: 'POST', headers: { ...sessionHeaders, 'X-Scada-Payload-Sha256': hash }, rawBody: text
      })
    }
    const now = Date.now()
    const base = { version: 1, streamId, deviceId: remoteDevice.id, configurationRevision: config.revision, createdTs: now }
    await postPacket({ ...base, sequence: 1, values: [{ tagId: remoteTag.id, value: simulatorInput.offlineBackfill.onlineValue, quality: 'Good', ts: now, sourceTs: now - 1 }] })
    await waitFor('网关实时值', async () => {
      const rows = await jsonRequest(baseUrl, `/api/realtime?tagIds=${remoteTag.id}`, { token })
      return Array.isArray(rows) && Math.abs((rows[0]?.value ?? 0) - simulatorInput.offlineBackfill.onlineValue) < 0.01
    }, 15000)
    await postPacket({
      ...base, sequence: 2,
      values: [{ tagId: remoteTag.id, value: simulatorInput.offlineBackfill.offlineValue, quality: 'Good', ts: now + simulatorInput.offlineBackfill.offlineOffsetMs }]
    })
    const query = `/api/history?tagIds=${remoteTag.id}&from=${now - 3_700_000}&to=${Date.now() + 5000}`
    await waitFor('补传历史点', async () => {
      const history = await jsonRequest(baseUrl, query, { token })
      return history?.series?.[0]?.points?.length === 2
    }, 15000)
    const realtime = await jsonRequest(baseUrl, `/api/realtime?tagIds=${remoteTag.id}`, { token })
    assert(Math.abs((realtime[0]?.value ?? 0) - simulatorInput.offlineBackfill.onlineValue) < 0.01, '补传旧数据覆盖了实时值')
    return { gatewayId: gatewayIdentity.id, remoteTagId: remoteTag.id, points: 2 }
  }, ['legacy-upgrade'])

  await runStep('backup-restore', '备份与恢复', async () => {
    const backup = await jsonRequest(baseUrl, '/api/maintenance/backups', { method: 'POST', token, body: {} })
    assert(backup?.fileName, '创建备份失败')
    const verified = await jsonRequest(baseUrl, `/api/maintenance/backups/${encodeURIComponent(backup.fileName)}/verify`, { method: 'POST', token, body: {} })
    assert(verified?.valid === true, `备份校验失败：${JSON.stringify(verified)}`)
    const download = await http(baseUrl, `/api/maintenance/backups/${encodeURIComponent(backup.fileName)}`, { token })
    assert(download.ok, `下载备份失败：HTTP ${download.status}`)
    // 离线工具按 full_*.zip(.enc) 校验文件名，落盘时保留服务端生成的文件名。
    const zipPath = join(workDir, backup.fileName)
    writeFileSync(zipPath, Buffer.from(await download.arrayBuffer()))
    const restoreDir = join(workDir, 'restored')
    const restoreReport = join(workDir, 'restore-report.json')
    runCommand('dotnet', [join(backupToolDir, 'Scada.BackupTool.dll'), 'restore', '--backup', zipPath, '--target', restoreDir, '--report', restoreReport], { logName: 'backup-restore.log', timeoutMs: 120000 })
    assert(existsSync(restoreReport), '恢复未生成报告')
    const dbFiles = []
    const walk = dir => {
      if (!existsSync(dir)) return
      for (const name of readdirSync(dir)) {
        const file = join(dir, name)
        const stat = statSync(file)
        if (stat.isDirectory()) walk(file)
        else if (name.endsWith('.db')) dbFiles.push(file)
      }
    }
    walk(restoreDir)
    assert(dbFiles.length > 0, '恢复目录中未找到数据库文件')
    return { backup: backup.fileName, verified: true, restoredDatabases: dbFiles.map(x => relative(workDir, x)) }
  }, ['control-write'])

  await runStep('program-rollback', '程序回退（切回上一发布并保留数据）', async () => {
    await stopServer()
    await startServer(v1Dir, dataDir)
    const devices = await jsonRequest(baseUrl, '/api/devices', { token })
    assert(devices.some(x => x.name === markerDeviceName), '回退后既有设备数据丢失')
    assert(devices.some(x => x.name === simulatorInput.modbus.device.name), '回退后新版本写入的设备数据丢失')
    const health = await jsonRequest(baseUrl, '/health/live')
    assert(health, '回退后健康检查失败')
    await stopServer()
    return { rolledBackTo: v1Dir }
  }, ['backup-restore'])
}

function writeReport() {
  const finishedAt = new Date()
  const packageMeta = packageInfo()
  const summary = {
    total: steps.length,
    passed: steps.filter(x => x.status === 'passed').length,
    failed: steps.filter(x => x.status === 'failed').length,
    notRun: steps.filter(x => x.status === 'not-run').length,
    byCategory: Object.fromEntries(Object.keys(categoryLabels).map(category => [category, steps.filter(x => x.category === category).length]))
  }
  const report = {
    schemaVersion: 1,
    commit: packageMeta.git.commit,
    branch: packageMeta.git.branch,
    dirty: packageMeta.git.dirty,
    startedAt: startedAt.toISOString(),
    finishedAt: finishedAt.toISOString(),
    durationMs: finishedAt - startedAt,
    ok: summary.failed === 0 && summary.notRun === 0,
    summary,
    environment: {
      platform: process.platform, release: os.release(), arch: process.arch, node: process.version,
      hostname: os.hostname(), repo: REPO, outputDir, serverDir, modbusDir, opcDir, backupToolDir
    },
    package: packageMeta,
    simulatorInput,
    steps,
    artifacts: ['report.json', 'report.md', 'environment.json', 'package.json', 'simulator-input.json', 'steps/', 'logs/']
  }
  writeFileSync(join(outputDir, 'report.json'), JSON.stringify(report, null, 2))
  writeFileSync(join(outputDir, 'environment.json'), JSON.stringify(report.environment, null, 2))
  writeFileSync(join(outputDir, 'package.json'), JSON.stringify(packageMeta, null, 2))
  writeFileSync(join(outputDir, 'simulator-input.json'), JSON.stringify(simulatorInput, null, 2))
  const md = [
    `# Acceptance Report`,
    ``,
    `- Commit: \`${report.commit ?? 'unknown'}\` (${report.branch ?? 'unknown'}${report.dirty ? ', dirty' : ''})`,
    `- Package version: \`${packageMeta.version}\``,
    `- Result: **${report.ok ? 'PASS' : 'FAIL'}**`,
    `- Summary: total=${summary.total}, passed=${summary.passed}, failed=${summary.failed}, notRun=${summary.notRun}`,
    `- Categories: ${Object.entries(summary.byCategory).map(([k, v]) => `${categoryLabels[k]}=${v}`).join(', ')}`,
    ``,
    `| Step | Name | Status | Category | Duration | Error |`,
    `| --- | --- | --- | --- | ---: | --- |`,
    ...steps.map(step => `| ${step.id} | ${step.name} | ${step.status} | ${step.failureLabel ?? '-'} | ${step.durationMs ?? '-'}ms | ${(step.error ?? '').replaceAll('|', '\\|').replaceAll('\n', ' ').slice(0, 300)} |`)
  ].join('\n')
  writeFileSync(join(outputDir, 'report.md'), md)
  return report
}

let exitCode = 0
try {
  if (selfTest) await selfTestRun()
  else await runAcceptance()
} catch (error) {
  console.error(error)
  exitCode = 1
} finally {
  await stopAll()
  const report = writeReport()
  if (!selfTest && report.ok && !keepData) {
    try { rmSync(join(outputDir, 'work'), { recursive: true, force: true, maxRetries: 3, retryDelay: 200 }) } catch { }
  }
  console.log(JSON.stringify({ ok: report.ok, summary: report.summary, outputDir, report: join(outputDir, 'report.json') }, null, 2))
  if (!selfTest && !report.ok) exitCode = 1
  if (selfTest && (!report.summary || report.summary.passed < 1 || report.summary.failed < 1 || report.summary.notRun < 1)) exitCode = 1
}
process.exit(exitCode)
