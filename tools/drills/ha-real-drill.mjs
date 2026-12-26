#!/usr/bin/env node
// 评审项 12 真实双机主备演练编排器。
//
// 与 HaTakeoverSimulationTests 的单机双进程模拟不同，本工具连接两台真实部署的节点，
// 通过显式配置的故障动作（命令执行或人工见证）制造真实进程退出、网络隔离与见证不可用，
// 同时持续采样两节点角色、执行双节点并发控制写入、核对未决命令并检查历史积压恢复。
//
// 安全边界：
// - 不猜测或自动发现主机；故障动作必须由执行人在配置文件中逐一给出。
// - 不启动 shell 插值；executable + args 以数组直接传参，模板变量只替换 {{name}}。
// - 人工执行的动作在报告中明确标记 manual-attested，不与自动执行混淆。
// - 任何时刻只要采样到两个 Primary，报告立即判失败。
import { spawn, spawnSync } from 'node:child_process'
import { createHash, randomUUID } from 'node:crypto'
import {
  existsSync, mkdirSync, readdirSync, readFileSync, statSync, writeFileSync
} from 'node:fs'
import { hostname, platform, release, arch } from 'node:os'
import { dirname, isAbsolute, join, relative, resolve } from 'node:path'
import { createInterface } from 'node:readline/promises'
import { fileURLToPath, pathToFileURL } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))
const repoRoot = resolve(__dirname, '..', '..')

export const REQUIRED_REAL_SCENARIOS = [
  'primary_process_kill',
  'primary_network_isolation',
  'witness_unavailable',
  'network_rejoin',
  'control_during_takeover',
  'history_during_takeover',
  'dual_primary_risk'
]

export const REQUIRED_ACCEPTANCE_CODES = [
  'single_writer',
  'takeover_state_visible',
  'no_takeover_flapping',
  'old_primary_fenced',
  'control_not_duplicated',
  'result_visible_log_api',
  'history_backlog_recovered',
  'control_review_audited',
  'report_archived'
]

const SCENARIO_DEFS = {
  real_host_preflight: { name: '真实双机预检与初始角色核对', injection: '只读预检（不注入故障）' },
  primary_process_kill: { name: '主节点进程退出', injection: '在当前主机执行配置的 stop/kill 动作，并在租约过期后启动恢复' },
  primary_network_isolation: { name: '主节点网络隔离', injection: '隔离当前主机与对端及见证，等待租约过期接管后恢复网络' },
  witness_unavailable: { name: '见证目录不可用', injection: '使共享见证不可读/不可写，确认双方只读，再恢复见证' },
  network_rejoin: { name: '原主节点重新上线', injection: '停止原主机进程并重新启动，验证其作为备机回归且不抢主' },
  control_during_takeover: { name: '未决控制命令复核', injection: '注入 Running 控制命令后强杀主机，核对计口 Unknown 与人工逐条核对' },
  history_during_takeover: { name: '历史积压恢复', injection: '跨接管等待备机追平，检查 spool 清零与可选历史区间一致性' },
  dual_primary_risk: { name: '双节点同时尝试写控制命令', injection: '接管前后各执行一次双节点并发控制提交，全程高频采样两节点角色' }
}

const SCENARIO_ORDER = ['real_host_preflight', ...REQUIRED_REAL_SCENARIOS]
const ACTION_NAMES = new Set(['kill', 'start', 'isolate', 'heal', 'seedPendingCommand'])
const WITNESS_ACTIONS = new Set(['breakWitness', 'restoreWitness'])
const VALID_REVIEW_RESULTS = new Set(['not_executed', 'executed', 'unresolved'])

function isoNow(date = new Date()) { return date.toISOString() }
function pad(value) { return String(value).padStart(2, '0') }
function stamp(date = new Date()) {
  return `${date.getFullYear()}${pad(date.getMonth() + 1)}${pad(date.getDate())}-${pad(date.getHours())}${pad(date.getMinutes())}${pad(date.getSeconds())}`
}
function dateFolder(date = new Date()) {
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}
function sha256(bytes) { return createHash('sha256').update(bytes).digest('hex') }
function sha256File(path) { return sha256(readFileSync(path)) }
function sleep(ms) { return new Promise(done => setTimeout(done, ms)) }
function clip(text, max = 600) {
  const value = String(text ?? '')
  return value.length <= max ? value : value.slice(0, max) + '…'
}
function normalizeUrl(value) {
  const text = String(value ?? '').trim().replace(/\/+$/, '')
  const parsed = new URL(text)
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') throw new Error(`节点地址必须是 http/https：${text}`)
  return text
}
function substituteVars(value, vars) {
  return String(value ?? '').replace(/\{\{([A-Za-z0-9_]+)\}\}/g, (_, key) =>
    Object.prototype.hasOwnProperty.call(vars, key) ? String(vars[key]) : '')
}
function redactText(text) {
  return String(text ?? '')
    .replace(/(password|passwd|secret|token|sharedkey|api[_-]?key)\s*[:=]\s*[^\s"']+/gi, '$1=***')
}
function redactArg(arg) {
  return redactText(arg).length > 240 ? redactText(arg).slice(0, 240) + '…' : redactText(arg)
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

function normalizeConfig(raw, overrides = {}) {
  if (!raw || typeof raw !== 'object') throw new Error('演练配置必须是 JSON 对象')
  const nodes = raw.nodes
  if (!nodes?.a || !nodes?.b) throw new Error('配置缺少 nodes.a / nodes.b')
  const auth = raw.auth ?? {}
  const passwordEnv = auth.passwordEnv ?? 'SCADA_HA_DRILL_PASSWORD'
  const password = overrides.password ?? auth.password ?? process.env[passwordEnv]
  if (!password) throw new Error(`缺少登录口令：设置环境变量 ${passwordEnv} 或提供 auth.password`)
  const control = raw.control ?? {}
  const tagId = Number(control.tagId)
  const value = Number(control.value)
  if (!Number.isInteger(tagId) || tagId <= 0) throw new Error('配置 control.tagId 必须是正整数')
  if (!Number.isFinite(value)) throw new Error('配置 control.value 必须是有限数值')
  const review = raw.review ?? {}
  if (!VALID_REVIEW_RESULTS.has(review.result)) throw new Error('配置 review.result 必须是 not_executed / executed / unresolved')
  if (typeof review.note !== 'string' || !review.note.trim()) throw new Error('配置 review.note 不能为空')
  const options = {
    pollIntervalMs: Math.max(20, Number(raw.options?.pollIntervalMs ?? 300)),
    leaseTimeoutMs: Math.max(1000, Number(raw.options?.leaseTimeoutMs ?? 90000)),
    recoveryTimeoutMs: Math.max(1000, Number(raw.options?.recoveryTimeoutMs ?? 90000)),
    commandReplicationTimeoutMs: Math.max(1000, Number(raw.options?.commandReplicationTimeoutMs ?? 30000)),
    requestTimeoutMs: Math.max(1000, Number(raw.options?.requestTimeoutMs ?? 15000)),
    settleMs: Math.max(0, Number(raw.options?.settleMs ?? 1000))
  }
  for (const [key, value] of Object.entries(options)) {
    if (!Number.isFinite(value)) throw new Error(`options.${key} 必须是数字`)
  }
  const normalizedNodes = {}
  for (const key of ['a', 'b']) {
    const node = nodes[key]
    normalizedNodes[key] = { ...node, url: normalizeUrl(node.url) }
    for (const action of ACTION_NAMES) {
      if (node[action] !== undefined) validateAction(node[action], `nodes.${key}.${action}`)
    }
  }
  const actions = raw.actions ?? {}
  for (const action of WITNESS_ACTIONS) {
    if (actions[action] !== undefined) validateAction(actions[action], `actions.${action}`)
  }
  const operator = String(overrides.operator ?? raw.operator ?? '').trim()
  const witnessPerson = String(overrides.witnessPerson ?? raw.witnessPerson ?? '').trim()
  if (!operator || !witnessPerson) throw new Error('真实双机演练必须填写 operator 与 witnessPerson（执行人与见证人）')
  return {
    id: raw.id ?? `HA-REAL-${stamp()}-${randomUUID().slice(0, 8).toUpperCase()}`,
    operator,
    witnessPerson,
    nodes: normalizedNodes,
    actions,
    auth: { username: auth.username ?? 'admin', password },
    control: { tagId, value, confirmed: control.confirmed !== false },
    review: { result: review.result, note: review.note.trim() },
      pendingCommandId: raw.pendingCommandId ?? null,
    historyProbe: raw.historyProbe ?? null,
    options,
    outDir: overrides.outDir ? resolve(String(overrides.outDir)) : null,
    archive: overrides.archive === true || raw.archive === true,
    overwrite: overrides.overwrite === true || raw.overwrite === true
  }
}

function validateAction(action, label) {
  if (!action || typeof action !== 'object') throw new Error(`${label} 必须是动作对象`)
  if (action.manual === true) {
    if (!String(action.instruction ?? '').trim()) throw new Error(`${label}.manual=true 时必须提供 instruction`)
    return
  }
  if (!String(action.executable ?? '').trim()) throw new Error(`${label} 必须提供 executable 或 manual=true`)
  if (action.args !== undefined && (!Array.isArray(action.args) || action.args.some(x => typeof x !== 'string'))) {
    throw new Error(`${label}.args 必须是字符串数组`)
  }
}

class NodeClient {
  constructor(key, nodeConfig, credentials, options) {
    this.key = key
    this.baseUrl = nodeConfig.url
    this.credentials = credentials
    this.options = options
    this.token = null
  }

  async login() {
    const response = await fetch(this.baseUrl + '/api/auth/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Scada-Client': 'desktop' },
      body: JSON.stringify({ userName: this.credentials.username, password: this.credentials.password }),
      signal: AbortSignal.timeout(this.options.requestTimeoutMs)
    })
    const text = await response.text()
    if (!response.ok) throw new Error(`节点 ${this.key} 登录失败：HTTP ${response.status} ${clip(text, 300)}`)
    let body
    try { body = JSON.parse(text) } catch { throw new Error(`节点 ${this.key} 登录响应不是 JSON`) }
    if (!body?.token) throw new Error(`节点 ${this.key} 登录响应缺少 token`)
    this.token = body.token
    this.user = body.user ?? null
  }

  async request(method, path, requestOptions = {}) {
    const { body, headers = {}, auth = true, timeoutMs, allowStatus = false } = requestOptions
    const send = async token => {
      const requestHeaders = { ...headers }
      if (body !== undefined) requestHeaders['Content-Type'] = 'application/json'
      if (auth && token) requestHeaders.Authorization = `Bearer ${token}`
      return fetch(this.baseUrl + path, {
        method,
        headers: requestHeaders,
        body: body === undefined ? undefined : JSON.stringify(body),
        signal: AbortSignal.timeout(timeoutMs ?? this.options.requestTimeoutMs)
      })
    }
    if (auth && !this.token) await this.login()
    let response = await send(this.token)
    if (auth && response.status === 401) {
      this.token = null
      await this.login()
      response = await send(this.token)
    }
    const text = await response.text()
    let parsed = null
    if (text) {
      try { parsed = JSON.parse(text) } catch { parsed = null }
    }
    const result = { status: response.status, ok: response.ok, headers: response.headers, text, body: parsed }
    if (!allowStatus && !response.ok) {
      throw new Error(`${this.key} ${method} ${path} → HTTP ${response.status} ${clip(text, 400)}`)
    }
    return result
  }

  async role() {
    try {
      const response = await this.request('GET', '/api/ha/role', { auth: false, allowStatus: true, timeoutMs: Math.min(this.options.requestTimeoutMs, 3000) })
      if (!response.ok || !response.body) return null
      return response.body
    } catch { return null }
  }
}

async function waitFor(description, timeoutMs, intervalMs, probe, sleepFn = sleep) {
  const deadline = Date.now() + timeoutMs
  let lastError = null
  while (Date.now() < deadline) {
    try {
      const value = await probe()
      if (value) return value
    } catch (error) { lastError = error }
    await sleepFn(Math.min(intervalMs, Math.max(1, deadline - Date.now())))
  }
  throw new Error(`等待超时：${description}${lastError ? `（${lastError.message}）` : ''}`)
}

function createRoleMonitor(clients, intervalMs, recorder, sleepFn) {
  let stopped = false
  let task = null
  let samples = 0
  let dualPrimaryCount = 0
  const dualObservations = []
  const loop = async () => {
    while (!stopped) {
      const [a, b] = await Promise.all([clients.a.role(), clients.b.role()])
      samples++
      if (a?.role === 'Primary' && b?.role === 'Primary') {
        dualPrimaryCount++
        const observedAt = isoNow()
        dualObservations.push({ observedAt, a: a.node ?? a.role, b: b.node ?? b.role })
        if (dualObservations.length <= 10) recorder.log(`[双主告警] ${observedAt} 两节点同时报告 Primary`)
      }
      await sleepFn(intervalMs)
    }
  }
  return {
    start() { if (!task) task = loop() },
    async stop() {
      stopped = true
      if (task) await Promise.race([task, sleepFn(intervalMs * 2)])
    },
    stats() { return { samples, dualPrimaryCount, dualObservations: dualObservations.slice(0, 20) } }
  }
}

async function runExecutableAction(context, action, vars) {
  const executable = substituteVars(action.executable, vars)
  const args = (action.args ?? []).map(arg => substituteVars(arg, vars))
  const cwd = action.cwd ? substituteVars(action.cwd, vars) : undefined
  const resolvedEnv = {}
  for (const [key, value] of Object.entries(action.env ?? {})) {
    resolvedEnv[key] = substituteVars(value, vars)
  }
  const env = {
    ...process.env,
    ...resolvedEnv,
    SCADA_DRILL_NODE_ID: vars.nodeId ?? '',
    SCADA_DRILL_NODE_KEY: vars.nodeKey ?? '',
    SCADA_DRILL_PENDING_COMMAND_ID: vars.pendingCommandId ?? '',
    SCADA_DRILL_CONTROL_DEVICE_ID: vars.controlDeviceId ?? '',
    SCADA_DRILL_CONTROL_TAG_ID: vars.controlTagId ?? '',
    SCADA_DRILL_CONTROL_VALUE: vars.controlValue ?? ''
  }
  const timeoutMs = Math.max(1000, Number(action.timeoutMs ?? 60000))
  const output = await new Promise((resolvePromise, rejectPromise) => {
    let stdout = ''
    let stderr = ''
    let settled = false
    const child = spawn(executable, args, {
      cwd, env, shell: false, windowsHide: true,
      stdio: ['ignore', 'pipe', 'pipe']
    })
    const finish = (error, code) => {
      if (settled) return
      settled = true
      clearTimeout(timer)
      if (error) rejectPromise(error)
      else resolvePromise({ code, stdout, stderr })
    }
    const timer = setTimeout(() => {
      try { child.kill('SIGTERM') } catch { /* ignore */ }
      finish(new Error(`命令执行超时（${timeoutMs} ms）`))
    }, timeoutMs)
    child.stdout.on('data', chunk => { stdout = (stdout + chunk.toString()).slice(-20000) })
    child.stderr.on('data', chunk => { stderr = (stderr + chunk.toString()).slice(-20000) })
    child.on('error', error => finish(error))
    child.on('close', code => {
      if (code !== 0) finish(new Error(`命令退出码 ${code}：${clip(stderr || stdout, 500)}`))
      else finish(null, code)
    })
  })
  const label = `${executable}${args.length ? ' ' + args.map(redactArg).join(' ') : ''}`
  if (output.stdout.trim()) context.recorder.log(`[stdout ${context.actionName}] ${clip(output.stdout.trim(), 800)}`)
  if (output.stderr.trim()) context.recorder.log(`[stderr ${context.actionName}] ${clip(output.stderr.trim(), 800)}`)
  return {
    mode: 'exec',
    detail: `${clip(label, 500)}（退出码 ${output.code}）`,
    stdout: output.stdout,
    stderr: output.stderr,
    exitCode: output.code
  }
}

export async function defaultActionRunner(context) {
  const { action, actionName, vars, recorder } = context
  if (action.manual === true) {
    const instruction = substituteVars(action.instruction, vars).trim()
    recorder.log(`\n[人工操作 ${actionName}] ${instruction}`)
    if (!process.stdin.isTTY) {
      throw new Error(`动作 ${actionName} 配置为人工执行，但当前标准输入不是交互终端；请在 TTY 中运行，或改用可自动执行的 executable 动作`)
    }
    const rl = createInterface({ input: process.stdin, output: process.stdout })
    try {
      await rl.question('完成上述真实故障操作后按 Enter 继续（已执行/已见证）> ')
    } finally {
      rl.close()
    }
    return { mode: 'manual-attested', detail: `manual-attested：${instruction}` }
  }
  return await runExecutableAction(context, action, vars)
}

function normalizeNodeAction(nodes, key, actionName) {
  return nodes[key]?.[actionName]
}

function getWitnessAction(actions, actionName) {
  return actions?.[actionName]
}

class DrillRecorder {
  constructor(drillId, outDir, logSink) {
    this.drillId = drillId
    this.outDir = outDir
    this.scenarios = []
    this.actions = []
    this.transcript = []
    this.logSink = logSink
  }
  log(message) {
    const line = `[${isoNow()}] ${message}`
    this.transcript.push(line)
    if (this.logSink) this.logSink(message)
    else console.log(message)
  }
  beginScenario(id) {
    const def = SCENARIO_DEFS[id] ?? { name: id, injection: '' }
    const scenario = {
      id, name: def.name, injection: def.injection, outcome: '', passed: false,
      durationMs: 0, checks: [], startedMs: Date.now()
    }
    this.scenarios.push(scenario)
    this.log(`\n== ${id} ${scenario.name} ==`)
    return scenario
  }
  check(scenario, code, description, passed, detail = '') {
    const item = { code, description, passed: !!passed, detail: String(detail ?? '') }
    scenario.checks.push(item)
    this.log(`[${item.passed ? '通过' : '失败'}] ${scenario.id}/${code} ${description}${item.detail ? ` — ${item.detail}` : ''}`)
    return item.passed
  }
  must(scenario, code, description, passed, detail = '') {
    if (!this.check(scenario, code, description, passed, detail)) {
      throw new Error(`${scenario.id}/${code} ${description}：${detail}`)
    }
    return true
  }
  refreshScenario(scenario, outcome = null) {
    scenario.durationMs = Date.now() - scenario.startedMs
    if (outcome !== null) scenario.outcome = outcome
    scenario.passed = scenario.checks.length > 0 && scenario.checks.every(item => item.passed)
    if (!scenario.outcome) scenario.outcome = scenario.passed ? '全部检查通过' : '存在失败或未执行检查'
  }
  rememberAction(record) {
    this.actions.push(record)
  }
  findScenario(id) { return this.scenarios.find(item => item.id === id) }
}

function scenarioPassed(scenario) {
  return !!scenario && scenario.passed && scenario.checks.length > 0 && scenario.checks.every(item => item.passed)
}

async function getStatus(client, options) {
  const response = await client.request('GET', '/api/ha/status', { timeoutMs: options.requestTimeoutMs })
  return response.body
}

function replicationCaughtUp(status) {
  const replication = status?.replication ?? {}
  const backlog = status?.historyBacklog ?? {}
  return Number(replication.historyRowsBehind ?? -1) === 0
    && Number(replication.runtimeRowsBehind ?? -1) === 0
    && Number(backlog.spoolApproxCount ?? -1) === 0
    && Number(backlog.spoolBytes ?? -1) === 0
}

function takeoverSignature(status) {
  const takeovers = Array.isArray(status?.takeovers) ? status.takeovers : []
  const last = takeovers.length ? takeovers[takeovers.length - 1] : null
  return {
    count: takeovers.length,
    lastId: last?.id ?? null,
    lastReason: last?.reasonKind ?? null,
    lastTerm: last?.term ?? null
  }
}

async function readRolePair(clients) {
  const [a, b] = await Promise.all([clients.a.role(), clients.b.role()])
  return { a, b }
}

function pairIsSinglePrimary(pair, expectedPrimaryKey = null) {
  if (pair.a?.role === 'Primary' && pair.b?.role === 'Standby') {
    return expectedPrimaryKey === null || expectedPrimaryKey === 'a'
      ? { primaryKey: 'a', standbyKey: 'b', primary: pair.a, standby: pair.b }
      : null
  }
  if (pair.b?.role === 'Primary' && pair.a?.role === 'Standby') {
    return expectedPrimaryKey === null || expectedPrimaryKey === 'b'
      ? { primaryKey: 'b', standbyKey: 'a', primary: pair.b, standby: pair.a }
      : null
  }
  return null
}

function pairHasSinglePrimaryAllowingDown(pair, expectedPrimaryKey = null) {
  if (pair.a?.role === 'Primary' && pair.b?.role !== 'Primary') {
    return expectedPrimaryKey === null || expectedPrimaryKey === 'a'
      ? { primaryKey: 'a', standbyKey: pair.b?.role === 'Standby' ? 'b' : null, primary: pair.a, standby: pair.b }
      : null
  }
  if (pair.b?.role === 'Primary' && pair.a?.role !== 'Primary') {
    return expectedPrimaryKey === null || expectedPrimaryKey === 'b'
      ? { primaryKey: 'b', standbyKey: pair.a?.role === 'Standby' ? 'a' : null, primary: pair.b, standby: pair.a }
      : null
  }
  return null
}

async function waitSinglePrimary(context, description, timeoutMs = null, expectedPrimaryKey = null) {
  const { clients, config } = context
  const observed = await waitFor(description, timeoutMs ?? config.options.recoveryTimeoutMs, config.options.pollIntervalMs,
    async () => pairIsSinglePrimary(await readRolePair(clients), expectedPrimaryKey), context.sleep)
  context.state.primaryKey = observed.primaryKey
  context.state.standbyKey = observed.standbyKey
  if (observed.primary?.node) context.nodeIds[observed.primaryKey] = observed.primary.node
  if (observed.standby?.node) context.nodeIds[observed.standbyKey] = observed.standby.node
  return observed
}

async function waitSinglePrimaryAllowingDown(context, description, expectedPrimaryKey = null, timeoutMs = null) {
  const { clients, config } = context
  const observed = await waitFor(description, timeoutMs ?? config.options.recoveryTimeoutMs, config.options.pollIntervalMs,
    async () => pairHasSinglePrimaryAllowingDown(await readRolePair(clients), expectedPrimaryKey), context.sleep)
  context.state.primaryKey = observed.primaryKey
  if (observed.standbyKey) context.state.standbyKey = observed.standbyKey
  if (observed.primary?.node) context.nodeIds[observed.primaryKey] = observed.primary.node
  if (observed.standby?.node) context.nodeIds[observed.standbyKey] = observed.standby.node
  return observed
}

async function waitNodeRole(context, key, expected, description, timeoutMs = null) {
  const observed = await waitFor(description, timeoutMs ?? context.config.options.recoveryTimeoutMs, context.config.options.pollIntervalMs,
    async () => {
      const role = await context.clients[key].role()
      if (role?.role !== expected) return null
      if (role.node) context.nodeIds[key] = role.node
      return role
    }, context.sleep)
  return observed
}

async function waitNodeCaughtUp(context, key, description) {
  const status = await waitFor(description, context.config.options.recoveryTimeoutMs, context.config.options.pollIntervalMs,
    async () => {
      const status = await getStatus(context.clients[key], context.config.options)
      return replicationCaughtUp(status) ? status : null
    }, context.sleep)
  context.statusSnapshots.push({ ts: isoNow(), nodeKey: key, reason: description, status })
  return status
}

async function waitControlAllowed(context, key, description) {
  return await waitFor(description, context.config.options.recoveryTimeoutMs, context.config.options.pollIntervalMs,
    async () => {
      const status = await getStatus(context.clients[key], context.config.options)
      return status?.control?.allowed === true ? status : null
    }, context.sleep)
}

async function ensureStablePair(context, description, expectedPrimaryKey = null) {
  const observed = await waitSinglePrimary(context, description, context.config.options.recoveryTimeoutMs, expectedPrimaryKey)
  if (context.config.options.settleMs > 0) await context.sleep(context.config.options.settleMs)
  const after = pairIsSinglePrimary(await readRolePair(context.clients), observed.primaryKey)
  if (!after) {
    context.state.failoversStable = false
    throw new Error(`${description} 后角色未保持稳定（期望 ${observed.primaryKey} 持续为 Primary）`)
  }
  context.failoverConvergence.push({ description, primaryKey: observed.primaryKey, stable: true, at: isoNow() })
  return after
}

async function performAction(context, scenario, actionName, nodeKey = null, extraVars = {}) {
  const action = nodeKey ? normalizeNodeAction(context.config.nodes, nodeKey, actionName) : getWitnessAction(context.config.actions, actionName)
  if (!action) throw new Error(`缺少动作配置：${nodeKey ? `nodes.${nodeKey}.${actionName}` : `actions.${actionName}`}`)
  const vars = {
    drillId: context.drillId,
    nodeKey: nodeKey ?? '',
    nodeId: nodeKey ? (context.nodeIds[nodeKey] ?? '') : '',
    pendingCommandId: context.state.pendingCommandId ?? '',
    reviewUserId: context.state.reviewUserId ?? '',
    reviewUserName: context.state.reviewUserName ?? '',
    controlDeviceId: context.state.controlDeviceId ?? '',
    controlTagId: context.config.control.tagId,
    controlValue: context.config.control.value,
    nowMs: Date.now(),
    ...extraVars
  }
  const started = Date.now()
  const actionContext = {
    action, actionName, nodeKey, nodeId: vars.nodeId, vars,
    recorder: context.recorder, config: context.config
  }
  const runner = context.deps.runAction ?? defaultActionRunner
  const result = await runner(actionContext)
  const mode = result?.mode ?? 'unknown'
  if (mode !== 'exec' && mode !== 'manual-attested') {
    throw new Error(`动作 ${actionName} 返回了未知执行模式：${mode}`)
  }
  const record = {
    ts: isoNow(), nodeKey, nodeId: vars.nodeId || null, actionName, mode,
    detail: String(result.detail ?? ''), durationMs: Date.now() - started
  }
  context.recorder.rememberAction(record)
  context.recorder.log(`[动作] ${actionName} ${nodeKey ? `节点 ${nodeKey}/${vars.nodeId || '-'}` : '见证'} → ${mode}，耗时 ${record.durationMs}ms；${clip(record.detail, 300)}`)
  context.recorder.check(scenario, `action_${actionName}_${nodeKey ?? 'witness'}`, `${actionName} 已实际执行`, true,
    `${mode}：${clip(record.detail, 500)}`)
  return record
}

async function waitForCommandStatus(context, nodeKey, commandId, predicate, description, timeoutMs = null) {
  return await waitFor(description, timeoutMs ?? context.config.options.commandReplicationTimeoutMs, context.config.options.pollIntervalMs,
    async () => {
      const response = await context.clients[nodeKey].request('GET', `/api/commands/${encodeURIComponent(commandId)}`,
        { allowStatus: true, timeoutMs: context.config.options.requestTimeoutMs })
      if (response.status === 404) return null
      if (!response.ok) throw new Error(`查询命令 ${commandId} 失败：HTTP ${response.status}`)
      return predicate(response.body) ? response.body : null
    }, context.sleep)
}

async function getCommandStatusOrNull(context, nodeKey, commandId) {
  try {
    const response = await context.clients[nodeKey].request('GET', `/api/commands/${encodeURIComponent(commandId)}`,
      { allowStatus: true, timeoutMs: context.config.options.requestTimeoutMs })
    return response.status === 404 ? null : response.body
  } catch { return null }
}

function countWriteFeedback(status) {
  const feedback = Array.isArray(status?.feedback) ? status.feedback : []
  return feedback.filter(item => String(item?.action ?? '').startsWith('控制写入')).length
}

async function runControlRace(context, scenario, label) {
  const pair = await ensureStablePair(context, `${label} 前确认单一主备`)
  const primaryClient = context.clients[pair.primaryKey]
  const standbyClient = context.clients[pair.standbyKey]
  const { tagId, value, confirmed } = context.config.control
  await waitControlAllowed(context, pair.primaryKey, `${label} 前等待主机控制许可恢复`)

  const checkResponse = await primaryClient.request('POST', '/api/control/check', {
    body: { tagId, value }, timeoutMs: context.config.options.requestTimeoutMs
  })
  const refusals = Array.isArray(checkResponse.body?.refusals) ? checkResponse.body.refusals : []
  context.recorder.must(scenario, `${label}_control_check`, '主机控制前检查无拒绝项',
    refusals.length === 0, `HTTP ${checkResponse.status}，refusals=${JSON.stringify(refusals)}`)

  const primaryRequestId = randomUUID()
  const standbyRequestId = randomUUID()
  const [primaryResponse, standbyResponse] = await Promise.all([
    primaryClient.request('POST', '/api/commands', {
      body: { tagId, value, requestId: primaryRequestId, confirmed },
      allowStatus: true, timeoutMs: context.config.options.requestTimeoutMs
    }),
    standbyClient.request('POST', '/api/commands', {
      body: { tagId, value, requestId: standbyRequestId, confirmed },
      allowStatus: true, timeoutMs: context.config.options.requestTimeoutMs
    })
  ])
  const standbyRoleHeader = standbyResponse.headers.get('x-scada-ha-role')
  const primaryAccepted = primaryResponse.status === 200
    && primaryResponse.body?.success === true
    && String(primaryResponse.body?.commandId ?? '').toLowerCase() === primaryRequestId.toLowerCase()
  const standbyRejected = standbyResponse.status === 503 && standbyRoleHeader === 'standby'
  if (!standbyRejected) {
    // 即使后续断言失败，也记录观测到的双写痕迹。
    context.recorder.check(scenario, `${label}_standby_rejected`, '备机控制写入在进入控制服务前被 503 拦截', false,
      `HTTP ${standbyResponse.status}，X-Scada-Ha-Role=${standbyRoleHeader ?? '-'}，命令 ${standbyRequestId}`)
    throw new Error(`${label} 备机未返回预期的 503 standby（HTTP ${standbyResponse.status}）`)
  }
  if (!primaryAccepted) {
    throw new Error(`${label} 主机未接受控制命令：HTTP ${primaryResponse.status} ${clip(primaryResponse.text, 400)}`)
  }
  context.recorder.check(scenario, `${label}_single_executor`, '双节点并发控制写入仅主机接受', true,
    `主机 ${context.nodeIds[pair.primaryKey]} 接受 ${primaryRequestId}；备机 ${context.nodeIds[pair.standbyKey]} 返回 503 X-Scada-Ha-Role=standby`)

  const primaryCommand = await waitForCommandStatus(context, pair.primaryKey, primaryRequestId,
    status => String(status?.state ?? '').toLowerCase() === 'completed' && !status?.manualCheckRequired,
    `${label} 主机控制命令完成`)
  const feedbackCount = countWriteFeedback(primaryCommand)
  const replicatedCommand = await waitForCommandStatus(context, pair.standbyKey, primaryRequestId,
    status => String(status?.state ?? '').toLowerCase() === 'completed',
    `${label} 主机控制命令复制到备机`)
  const standbyCommandOnPrimary = await getCommandStatusOrNull(context, pair.primaryKey, standbyRequestId)
  const standbyCommandOnStandby = await getCommandStatusOrNull(context, pair.standbyKey, standbyRequestId)
  context.recorder.must(scenario, `${label}_unique_record`, '并发尝试只留下一个控制命令且无第二个执行者',
    feedbackCount === 1 && replicatedCommand != null && standbyCommandOnPrimary === null && standbyCommandOnStandby === null,
    `写入审计反馈 ${feedbackCount} 条；备机命令 ${standbyRequestId} 在两节点均 ${standbyCommandOnPrimary === null && standbyCommandOnStandby === null ? '不存在' : '存在（异常）'}`)

  const replayResponse = await primaryClient.request('POST', '/api/commands', {
    body: { tagId, value, requestId: primaryRequestId, confirmed },
    timeoutMs: context.config.options.requestTimeoutMs
  })
  const replayed = replayResponse.status === 200 && replayResponse.body?.success === true
    && replayResponse.body?.idempotentReplay === true
    && String(replayResponse.body?.commandId ?? '').toLowerCase() === primaryRequestId.toLowerCase()
  const afterReplay = await getCommandStatusOrNull(context, pair.primaryKey, primaryRequestId)
  context.recorder.must(scenario, `${label}_replay_idempotent`, '相同命令号重放返回首次结果且不产生第二次写入',
    replayed && countWriteFeedback(afterReplay) === 1,
    `idempotentReplay=${replayResponse.body?.idempotentReplay}，写入反馈 ${countWriteFeedback(afterReplay)} 条`)

  const race = {
    label, primaryKey: pair.primaryKey, standbyKey: pair.standbyKey,
    primaryRequestId, standbyRequestId, standbyStatus: standbyResponse.status,
    standbyRoleHeader, primaryStatus: primaryResponse.status, feedbackCount: countWriteFeedback(afterReplay),
    replayIdempotent: !!replayResponse.body?.idempotentReplay,
    rejectedNotFound: standbyCommandOnPrimary === null && standbyCommandOnStandby === null
  }
  context.controlRaces.push(race)
  return race
}

async function runPreflightScenario(context) {
  const { recorder, config, clients } = context
  const scenario = recorder.beginScenario('real_host_preflight')
  try {
    const preflights = {}
    for (const key of ['a', 'b']) {
      const response = await clients[key].request('GET', '/api/ha/preflight', { timeoutMs: config.options.requestTimeoutMs })
      preflights[key] = response.body
      const checks = Object.fromEntries((response.body?.checks ?? []).map(item => [item.code, item]))
      recorder.check(scenario, `preflight_${key}_ready`, `节点 ${key} 生产预检 ready`, response.body?.ready === true && response.body?.enabled === true,
        `enabled=${response.body?.enabled}，ready=${response.body?.ready}`)
      for (const code of ['peer_transport_protection', 'shared_key', 'witness_directory']) {
        recorder.must(scenario, `preflight_${key}_${code}`, `节点 ${key} 预检项 ${code} 通过`,
          checks[code]?.ok === true, checks[code]?.detail ?? '预检响应缺少该检查项')
      }
      for (const actionName of ACTION_NAMES) {
        recorder.must(scenario, `action_config_${key}_${actionName}`, `节点 ${key} 已配置动作 ${actionName}`,
          !!config.nodes[key][actionName],
          `nodes.${key}.${actionName} 必须提供 executable 或 manual 动作，防止演练中途缺少真实故障操作`)
      }
    }
    for (const actionName of WITNESS_ACTIONS) {
      recorder.must(scenario, `action_config_${actionName}`, `已配置见证动作 ${actionName}`,
        !!config.actions[actionName], `actions.${actionName} 必须提供 executable 或 manual 动作`)
    }
    context.state.preflights = preflights

    const pair = await ensureStablePair(context, '初始角色必须为一主一备')
    const [primaryStatus, standbyStatus] = await Promise.all([
      getStatus(clients[pair.primaryKey], config.options),
      getStatus(clients[pair.standbyKey], config.options)
    ])
    context.statusSnapshots.push({ ts: isoNow(), nodeKey: pair.primaryKey, reason: '初始主机状态', status: primaryStatus })
    context.statusSnapshots.push({ ts: isoNow(), nodeKey: pair.standbyKey, reason: '初始备机状态', status: standbyStatus })
    recorder.must(scenario, 'witness_configured', '自动切换由共享见证目录保护',
      primaryStatus?.autoFailover === true && typeof primaryStatus?.witness === 'string' && primaryStatus.witness.length > 0,
      `autoFailover=${primaryStatus?.autoFailover}，witness=${primaryStatus?.witness ?? '-'}`)
    recorder.must(scenario, 'control_permission', '初始主机允许控制、备机明确拒绝控制',
      primaryStatus?.control?.allowed === true && standbyStatus?.control?.allowed === false,
      `主机 control.allowed=${primaryStatus?.control?.allowed}，备机 control.allowed=${standbyStatus?.control?.allowed}`)
    context.state.initialPrimaryKey = pair.primaryKey
    context.state.initialStandbyKey = pair.standbyKey
    context.state.initialPrimaryNodeId = context.nodeIds[pair.primaryKey]
    context.state.initialStandbyNodeId = context.nodeIds[pair.standbyKey]

    const tagResponse = await clients[pair.primaryKey].request('GET', `/api/tags/${config.control.tagId}`)
    context.state.controlDeviceId = tagResponse.body?.deviceId ?? null
    context.state.reviewUserId = clients[pair.primaryKey].user?.id ?? null
    context.state.reviewUserName = clients[pair.primaryKey].user?.userName ?? config.auth.username
    recorder.must(scenario, 'control_tag_exists', '演练控制测点存在且属于某个设备',
      Number.isInteger(context.state.controlDeviceId) && context.state.controlDeviceId > 0,
      `tagId=${config.control.tagId}，deviceId=${context.state.controlDeviceId}`)
    recorder.must(scenario, 'identity', '两节点 NodeId 不同且已记录',
      !!context.nodeIds.a && !!context.nodeIds.b && context.nodeIds.a !== context.nodeIds.b,
      `node-a=${context.nodeIds.a}，node-b=${context.nodeIds.b}`)
    recorder.refreshScenario(scenario, `预检通过；初始主机 ${context.nodeIds[pair.primaryKey]}，初始备机 ${context.nodeIds[pair.standbyKey]}`)
    if (!scenarioPassed(scenario)) throw new Error('真实双机预检存在失败项')
    return scenario
  } catch (error) {
    if (!scenario.checks.some(item => !item.passed)) {
      recorder.check(scenario, 'preflight_execution', '预检执行完成', false, error.message)
    }
    recorder.refreshScenario(scenario, `预检失败：${error.message}`)
    throw error
  }
}

async function runPrimaryProcessKillScenario(context) {
  const { recorder, config, clients } = context
  const scenario = recorder.beginScenario('primary_process_kill')
  try {
    const before = await ensureStablePair(context, '进程退出前确认单一主机')
    const oldPrimaryKey = before.primaryKey
    const expectedNewPrimary = before.standbyKey
    const oldStatus = await getStatus(clients[oldPrimaryKey], config.options)
    const oldTakeover = takeoverSignature(oldStatus)

    await performAction(context, scenario, 'kill', oldPrimaryKey)
    await waitFor(`节点 ${oldPrimaryKey} 进程退出后不可达`,
      config.options.leaseTimeoutMs, config.options.pollIntervalMs,
      async () => (await clients[oldPrimaryKey].role()) === null, context.sleep)
    recorder.check(scenario, 'primary_unreachable', '主机进程退出后节点不可达', true,
      `节点 ${context.nodeIds[oldPrimaryKey]} 的 /api/ha/role 不再响应`)

    const promoted = await waitSinglePrimaryAllowingDown(context, '主机进程退出后另一节点按租约接管', expectedNewPrimary)
    recorder.must(scenario, 'takeover_other_node', '仅另一节点接管为主机',
      promoted.primaryKey === expectedNewPrimary,
      `接管节点 ${context.nodeIds[promoted.primaryKey]}（期望 ${context.nodeIds[expectedNewPrimary]}）`)
    const newStatus = await getStatus(clients[promoted.primaryKey], config.options)
    context.statusSnapshots.push({ ts: isoNow(), nodeKey: promoted.primaryKey, reason: '主节点进程退出后接管', status: newStatus })
    const newTakeover = takeoverSignature(newStatus)
    recorder.must(scenario, 'takeover_recorded', '自动接管记录可查询且包含租约过期原因',
      newTakeover.count > 0 && newTakeover.lastId !== null
        && ['lease_expired', 'primary_shutdown', 'restart_recovery'].includes(newTakeover.lastReason),
      `takeover count=${oldTakeover.count}→${newTakeover.count}，lastId=${newTakeover.lastId}，reason=${newTakeover.lastReason}`)

    await performAction(context, scenario, 'start', oldPrimaryKey)
    await waitNodeRole(context, oldPrimaryKey, 'Standby', '被杀主机重启后回到备机')
    const afterRestart = await ensureStablePair(context, '重启后的原主机保持备机、当前主机保持唯一')
    recorder.must(scenario, 'restarted_as_standby', '重启后的原主机作为备机回归且不抢主',
      afterRestart.primaryKey === expectedNewPrimary && afterRestart.standbyKey === oldPrimaryKey
        && (await clients[oldPrimaryKey].role())?.role === 'Standby',
      `当前主机 ${context.nodeIds[afterRestart.primaryKey]}，原主机 ${context.nodeIds[afterRestart.standbyKey]} = Standby`)
    await waitNodeCaughtUp(context, oldPrimaryKey, '主节点进程退出后原主机复制追平')
    recorder.check(scenario, 'replication_caught_up', '回归备机配置/运行库/历史追平', true,
      `replication.historyRowsBehind=0，runtimeRowsBehind=0，historyBacklog.spoolApproxCount=0`)
    recorder.refreshScenario(scenario, `主节点 ${context.nodeIds[oldPrimaryKey]} 进程退出，${context.nodeIds[promoted.primaryKey]} 接管；原主机重启回备机`)
    return scenario
  } catch (error) {
    if (!scenario.checks.some(item => !item.passed)) {
      recorder.check(scenario, 'scenario_execution', '主节点进程退出演练完成', false, error.message)
    }
    recorder.refreshScenario(scenario, `失败：${error.message}`)
    throw error
  }
}

async function runNetworkIsolationScenario(context) {
  const { recorder, config, clients } = context
  const scenario = recorder.beginScenario('primary_network_isolation')
  try {
    const before = await ensureStablePair(context, '网络隔离前确认单一主机')
    const primaryKey = before.primaryKey
    const standbyKey = before.standbyKey
    await performAction(context, scenario, 'isolate', primaryKey)

    const switched = await ensureStablePair(context, '主机与对端/见证隔离后另一节点按租约接管')
    recorder.must(scenario, 'isolated_primary_demoted', '被隔离主机降为备机，另一节点成为唯一主机',
      switched.primaryKey === standbyKey && switched.standbyKey === primaryKey,
      `主机 ${context.nodeIds[switched.primaryKey]}，被隔离节点 ${context.nodeIds[switched.standbyKey]} = Standby`)
    const denied = await clients[primaryKey].request('POST', '/api/control/check', {
      body: { tagId: config.control.tagId, value: config.control.value },
      allowStatus: true, timeoutMs: config.options.requestTimeoutMs
    })
    const roleHeader = denied.headers.get('x-scada-ha-role')
    recorder.must(scenario, 'isolated_node_readonly', '被隔离并降级的节点拒绝控制请求',
      denied.status === 503 && roleHeader === 'standby',
      `HTTP ${denied.status}，X-Scada-Ha-Role=${roleHeader ?? '-'}`)
    context.standbyGateStatuses.push({ nodeKey: primaryKey, status: denied.status, roleHeader })

    const switchedStatus = await getStatus(clients[standbyKey], config.options)
    context.statusSnapshots.push({ ts: isoNow(), nodeKey: standbyKey, reason: '主节点网络隔离后接管', status: switchedStatus })
    recorder.must(scenario, 'takeover_state_visible', '接管后 /api/ha/status 可见主机资格',
      switchedStatus?.role === 'Primary' && switchedStatus?.qualification?.qualified === true,
      `role=${switchedStatus?.role}，qualified=${switchedStatus?.qualification?.qualified}，control.allowed=${switchedStatus?.control?.allowed}`)

    await performAction(context, scenario, 'heal', primaryKey)
    const healed = await ensureStablePair(context, '隔离主机恢复网络后保持备机、新主机保持唯一')
    recorder.must(scenario, 'healed_old_primary_standby', '网络恢复后原主机不能直接重新成为主机',
      healed.primaryKey === standbyKey && healed.standbyKey === primaryKey,
      `仍为主机 ${context.nodeIds[healed.primaryKey]}，恢复网络节点 ${context.nodeIds[healed.standbyKey]} = Standby`)
    await waitNodeCaughtUp(context, primaryKey, '网络隔离恢复后原主机复制追平')
    const primaryPermissionStatus = await waitControlAllowed(context, standbyKey, '网络隔离接管后主机控制许可恢复')
    const standbyPermissionStatus = await getStatus(clients[primaryKey], config.options)
    recorder.check(scenario, 'replication_caught_up', '网络恢复后备机历史与运行库追平', true,
      `historyRowsBehind=0，runtimeRowsBehind=0，historyBacklog.spoolApproxCount=0`)
    recorder.check(scenario, 'control_permission', '接管完成后主机控制许可恢复、备机保持只读',
      primaryPermissionStatus?.control?.allowed === true && standbyPermissionStatus?.control?.allowed === false,
      `主机 control.allowed=${primaryPermissionStatus?.control?.allowed}，备机 control.allowed=${standbyPermissionStatus?.control?.allowed}`)
    recorder.refreshScenario(scenario, `主机 ${context.nodeIds[primaryKey]} 网络隔离后 ${context.nodeIds[standbyKey]} 接管，恢复网络后原主机保持备机`)
    return scenario
  } catch (error) {
    if (!scenario.checks.some(item => !item.passed)) {
      recorder.check(scenario, 'scenario_execution', '主节点网络隔离演练完成', false, error.message)
    }
    recorder.refreshScenario(scenario, `失败：${error.message}`)
    throw error
  }
}

async function runWitnessUnavailableScenario(context) {
  const { recorder, config, clients } = context
  const scenario = recorder.beginScenario('witness_unavailable')
  try {
    const beforeOutage = await ensureStablePair(context, '见证不可用前确认单一主机')
    context.state.preWitnessPrimaryKey = beforeOutage.primaryKey
    context.state.preWitnessStandbyKey = beforeOutage.standbyKey
    await performAction(context, scenario, 'breakWitness')

    const allStandby = await waitFor('见证不可用时两节点均保持 Standby',
      config.options.leaseTimeoutMs, config.options.pollIntervalMs, async () => {
        const pair = await readRolePair(clients)
        return pair.a?.role === 'Standby' && pair.b?.role === 'Standby' ? pair : null
      }, context.sleep)
    recorder.check(scenario, 'both_standby', '见证不可用后双方只读、无有效写入方', true,
      `node-a=${allStandby.a?.role}，node-b=${allStandby.b?.role}`)

    const rejectedIds = [randomUUID(), randomUUID()]
    const responses = await Promise.all(['a', 'b'].map((key, index) => clients[key].request('POST', '/api/commands', {
      body: {
        tagId: config.control.tagId, value: config.control.value,
        requestId: rejectedIds[index], confirmed: config.control.confirmed
      },
      allowStatus: true, timeoutMs: config.options.requestTimeoutMs
    })))
    const allRejected = responses.every(response => response.status === 503 && response.headers.get('x-scada-ha-role') === 'standby')
    recorder.must(scenario, 'no_control_executor', '没有有效主机时双节点控制提交均被拒绝', allRejected,
      responses.map((response, index) => `${index === 0 ? 'a' : 'b'}: HTTP ${response.status}/${response.headers.get('x-scada-ha-role') ?? '-'}`).join('；'))
    context.blockedControlIds.push(...rejectedIds)
    context.standbyGateStatuses.push(...responses.map((response, index) => ({
      nodeKey: index === 0 ? 'a' : 'b', status: response.status, roleHeader: response.headers.get('x-scada-ha-role')
    })))

    await performAction(context, scenario, 'restoreWitness')
    const restored = await ensureStablePair(context, '见证恢复后按租约过期重新产生唯一主机')
    const newStatus = await getStatus(clients[restored.primaryKey], config.options)
    context.statusSnapshots.push({ ts: isoNow(), nodeKey: restored.primaryKey, reason: '见证恢复后接管', status: newStatus })
    const takeover = takeoverSignature(newStatus)
    recorder.must(scenario, 'takeover_recorded', '见证恢复后的接管记录可查询',
      takeover.count > 0 && takeover.lastId !== null,
      `takeover count=${takeover.count}，lastId=${takeover.lastId}，reason=${takeover.lastReason}`)

    if (config.options.settleMs > 0) await context.sleep(config.options.settleMs)
    const stillMissing = []
    for (const id of rejectedIds) {
      for (const key of ['a', 'b']) {
        const status = await getCommandStatusOrNull(context, key, id)
        if (status !== null) stillMissing.push(`${key}:${id}`)
      }
    }
    recorder.must(scenario, 'rejected_not_persisted', '被拒绝的控制命令没有进入任何节点账本',
      stillMissing.length === 0,
      stillMissing.length === 0 ? `命令 ${rejectedIds.join('、')} 在两节点均不存在` : `异常出现：${stillMissing.join('、')}`)
    await waitNodeCaughtUp(context, restored.standbyKey, '见证恢复接管后旧主机复制追平')
    recorder.check(scenario, 'replication_caught_up', '见证恢复接管后配置/运行库/历史追平', true,
      `当前主机 ${context.nodeIds[restored.primaryKey]}，备机 ${context.nodeIds[restored.standbyKey]} 的 replication 与 spool 清零`)
    recorder.refreshScenario(scenario, `见证不可用期间双备只读且拒绝控制；恢复后 ${context.nodeIds[restored.primaryKey]} 接管`)
    return scenario
  } catch (error) {
    if (!scenario.checks.some(item => !item.passed)) {
      recorder.check(scenario, 'scenario_execution', '见证不可用演练完成', false, error.message)
    }
    recorder.refreshScenario(scenario, `失败：${error.message}`)
    throw error
  }
}

async function runNetworkRejoinScenario(context) {
  const { recorder, config, clients } = context
  const scenario = recorder.beginScenario('network_rejoin')
  try {
    const before = await ensureStablePair(context, '原主节点重上前确认单一主机')
    const oldPrimaryKey = context.state.preWitnessPrimaryKey ?? context.state.initialPrimaryKey
    if (!oldPrimaryKey) throw new Error('未记录需要重新上线的原主机节点')
    if (oldPrimaryKey === before.primaryKey) {
      throw new Error(`初始主机 ${context.nodeIds[oldPrimaryKey]} 当前仍为主机，无法执行“原主重新上线”验证`)
    }
    const oldPrimaryStatus = await clients[oldPrimaryKey].role()
    recorder.must(scenario, 'old_primary_is_standby', '原主机当前为备机', oldPrimaryStatus?.role === 'Standby',
      `节点 ${context.nodeIds[oldPrimaryKey]} role=${oldPrimaryStatus?.role ?? 'unreachable'}`)

    await performAction(context, scenario, 'kill', oldPrimaryKey)
    await waitFor(`原主机 ${oldPrimaryKey} 下线后不可达`, config.options.recoveryTimeoutMs, config.options.pollIntervalMs,
      async () => (await clients[oldPrimaryKey].role()) === null, context.sleep)
    await performAction(context, scenario, 'start', oldPrimaryKey)
    await waitNodeRole(context, oldPrimaryKey, 'Standby', '原主机重新上线后回到备机')
    const rejoin = await ensureStablePair(context, '原主机重新上线后当前主机保持唯一')
    recorder.must(scenario, 'not_preempt', '原主机重新上线后不抢主',
      rejoin.primaryKey === before.primaryKey && rejoin.standbyKey === oldPrimaryKey,
      `当前主机 ${context.nodeIds[rejoin.primaryKey]}，重新上线节点 ${context.nodeIds[oldPrimaryKey]} = Standby`)
    const denied = await clients[oldPrimaryKey].request('POST', '/api/control/check', {
      body: { tagId: config.control.tagId, value: config.control.value },
      allowStatus: true, timeoutMs: config.options.requestTimeoutMs
    })
    const header = denied.headers.get('x-scada-ha-role')
    recorder.must(scenario, 'rejoined_node_fenced', '重新上线的原主机继续拒绝写入',
      denied.status === 503 && header === 'standby', `HTTP ${denied.status}，X-Scada-Ha-Role=${header ?? '-'}`)
    context.oldPrimaryRejoinGateStatus = denied.status
    await waitNodeCaughtUp(context, oldPrimaryKey, '原主机重新上线后复制追平')
    recorder.check(scenario, 'replication_caught_up', '重新上线节点复制追平', true,
      `historyRowsBehind=0，runtimeRowsBehind=0，historyBacklog.spoolApproxCount=0`)
    recorder.refreshScenario(scenario, `原主机 ${context.nodeIds[oldPrimaryKey]} 下线并重新上线后作为备机追平，未抢主`)
    return scenario
  } catch (error) {
    if (!scenario.checks.some(item => !item.passed)) {
      recorder.check(scenario, 'scenario_execution', '原主节点重新上线演练完成', false, error.message)
    }
    recorder.refreshScenario(scenario, `失败：${error.message}`)
    throw error
  }
}

async function findHealthReview(context, nodeKey) {
  const response = await context.clients[nodeKey].request('GET', '/api/health', { timeoutMs: context.config.options.requestTimeoutMs })
  return response.body?.takeoverReview ?? null
}

async function runControlDuringTakeoverScenario(context) {
  const { recorder, config, clients } = context
  const scenario = recorder.beginScenario('control_during_takeover')
  try {
    const before = await ensureStablePair(context, '未决控制命令演练前确认单一主机')
    const pendingId = context.config.pendingCommandId ?? randomUUID()
    context.state.pendingCommandId = pendingId
    await performAction(context, scenario, 'seedPendingCommand', before.primaryKey)

    const running = await waitForCommandStatus(context, before.primaryKey, pendingId,
      status => String(status?.state ?? '').toLowerCase() === 'running',
      '待接管 Running 控制命令写入当前主机')
    recorder.check(scenario, 'pending_seeded', '接管前当前主机存在 Running 控制命令', true,
      `commandId=${pendingId}，state=${running.state}，tagId=${running.tagId}，deviceId=${running.deviceId}`)
    await waitForCommandStatus(context, before.standbyKey, pendingId,
      status => String(status?.state ?? '').toLowerCase() === 'running',
      '待接管 Running 控制命令复制到备机')
    recorder.check(scenario, 'pending_replicated', 'Running 控制命令已复制到备机', true,
      `commandId=${pendingId}`)

    await performAction(context, scenario, 'kill', before.primaryKey)
    await waitFor(`节点 ${before.primaryKey} 进程退出后不可达`, config.options.leaseTimeoutMs, config.options.pollIntervalMs,
      async () => (await clients[before.primaryKey].role()) === null, context.sleep)
    const promoted = await waitSinglePrimaryAllowingDown(context, '未决命令场景中备机按租约接管', before.standbyKey)
    recorder.must(scenario, 'new_primary', '另一节点接管为主机', promoted.primaryKey === before.standbyKey,
      `新主机 ${context.nodeIds[promoted.primaryKey]}，退出节点 ${context.nodeIds[before.primaryKey]}`)

    await performAction(context, scenario, 'start', before.primaryKey)
    await waitNodeRole(context, before.primaryKey, 'Standby', '原主机重启回归备机')
    await ensureStablePair(context, '原主机重启后当前主机保持唯一')
    await waitControlAllowed(context, promoted.primaryKey, '未决命令场景中接管后主机控制许可恢复')

    const unknownCommand = await waitForCommandStatus(context, promoted.primaryKey, pendingId,
      status => String(status?.state ?? '').toLowerCase() === 'unknown' && status?.manualCheckRequired === true,
      '接管后 Running 控制命令收口为 Unknown 且不得自动重发')
    recorder.check(scenario, 'unknown_without_reexecution', '接管后 Running 命令仅收口 Unknown，不自动重发',
      String(unknownCommand.state).toLowerCase() === 'unknown' && unknownCommand.manualCheckRequired === true,
      `state=${unknownCommand.state}，manualCheckRequired=${unknownCommand.manualCheckRequired}`)

    const healthBefore = await findHealthReview(context, promoted.primaryKey)
    const beforeItems = Array.isArray(healthBefore?.items) ? healthBefore.items : []
    const pendingItem = beforeItems.find(item => item?.kind === 'command' && String(item?.id).toLowerCase() === pendingId.toLowerCase())
    recorder.must(scenario, 'pending_visible', '健康快照列出未决控制命令等待人工核对',
      !!pendingItem && Number(healthBefore?.unknownCommands ?? 0) >= 1,
      `unknownCommands=${healthBefore?.unknownCommands ?? '-'}，item=${pendingItem ? '存在' : '缺失'}`)
    const unknownBefore = Number(healthBefore?.unknownCommands ?? 0)
    const verifiedBefore = Number(healthBefore?.verifiedCommands ?? 0)
    const review = config.review
    const verifyResponse = await clients[promoted.primaryKey].request('POST',
      `/api/ha/takeover-review/commands/${pendingId}/verify`, {
        body: { result: review.result, note: review.note },
        timeoutMs: config.options.requestTimeoutMs
      })
    const expectedUnknownAfter = review.result === 'unresolved' ? unknownBefore : unknownBefore - 1
    const expectedVerifiedAfter = review.result === 'unresolved' ? verifiedBefore : verifiedBefore + 1
    recorder.must(scenario, 'review_recorded', '授权人员通过 HTTP 逐条核对未决命令并追加审计记录',
      verifyResponse.status === 200 && verifyResponse.body?.result === review.result
        && Number(verifyResponse.body?.pendingUnknownCommands) === expectedUnknownAfter
        && Number(verifyResponse.body?.verifiedCommands) === expectedVerifiedAfter,
      `HTTP ${verifyResponse.status}，result=${verifyResponse.body?.result}，pending=${verifyResponse.body?.pendingUnknownCommands}，verified=${verifyResponse.body?.verifiedCommands}`)

    const afterReviewCommand = await getCommandStatusOrNull(context, promoted.primaryKey, pendingId)
    recorder.must(scenario, 'state_remains_unknown', '人工核对不改变控制命令状态、不重发命令',
      String(afterReviewCommand?.state ?? '').toLowerCase() === 'unknown' && afterReviewCommand?.manualCheckRequired === true,
      `state=${afterReviewCommand?.state}，manualCheckRequired=${afterReviewCommand?.manualCheckRequired}`)

    if (review.result !== 'unresolved') {
      const duplicate = await clients[promoted.primaryKey].request('POST',
        `/api/ha/takeover-review/commands/${pendingId}/verify`, {
          body: { result: 'executed', note: '重复核对应被拒绝' },
          allowStatus: true, timeoutMs: config.options.requestTimeoutMs
        })
      recorder.must(scenario, 'duplicate_review_conflict', '已确认命令重复核对返回 409', duplicate.status === 409,
        `HTTP ${duplicate.status}`)
    }

    const tagId = Number(afterReviewCommand?.tagId ?? config.control.tagId)
    const value = Number(afterReviewCommand?.value ?? config.control.value)
    const isText = String(afterReviewCommand?.payloadType ?? '').toLowerCase() === 'text'
    const checkPath = isText ? '/api/control/check-text' : '/api/control/check'
    const checkBody = isText ? { tagId, text: afterReviewCommand?.text ?? '' } : { tagId, value }
    await clients[promoted.primaryKey].request('POST', checkPath, {
      body: checkBody, allowStatus: true, timeoutMs: config.options.requestTimeoutMs
    })
    const replayBody = isText
      ? { tagId, value: 0, text: afterReviewCommand?.text ?? '', requestId: pendingId, confirmed: true }
      : { tagId, value, requestId: pendingId, confirmed: true }
    const replayAttempt = await clients[promoted.primaryKey].request('POST', '/api/commands', {
      body: replayBody, allowStatus: true, timeoutMs: config.options.requestTimeoutMs
    })
    const replayOutcome = String(replayAttempt.body?.outcome ?? replayAttempt.body?.error?.outcome ?? '')
    const afterReplay = await getCommandStatusOrNull(context, promoted.primaryKey, pendingId)
    recorder.must(scenario, 'unknown_not_reexecuted', '同命令号再次提交只返回 Unknown，不产生第二次现场写入',
      replayAttempt.status === 200 && replayAttempt.body?.success === false
        && replayOutcome.toLowerCase() === 'unknown'
        && String(afterReplay?.state ?? '').toLowerCase() === 'unknown',
      `HTTP ${replayAttempt.status}，success=${replayAttempt.body?.success}，outcome=${replayOutcome}，state=${afterReplay?.state}`)

    const healthAfter = await findHealthReview(context, promoted.primaryKey)
    if (review.result === 'unresolved') {
      const stillPending = (healthAfter?.items ?? []).some(item => item?.kind === 'command' && String(item?.id).toLowerCase() === pendingId.toLowerCase())
      recorder.check(scenario, 'unresolved_remains_pending', 'unresolved 核对只追加经过，命令仍留在未决列表',
        stillPending && String(afterReplay?.state ?? '').toLowerCase() === 'unknown',
        `仍待核对=${stillPending}，state=${afterReplay?.state}`)
    } else {
      const gone = !(healthAfter?.items ?? []).some(item => item?.kind === 'command' && String(item?.id).toLowerCase() === pendingId.toLowerCase())
      recorder.check(scenario, 'confirmed_removed_from_pending', '已确认命令从未决列表移除但状态仍为 Unknown',
        gone && String(afterReplay?.state ?? '').toLowerCase() === 'unknown',
        `未决列表移除=${gone}，state=${afterReplay?.state}`)
    }
    context.review = {
      nodeKey: promoted.primaryKey, pendingId, result: review.result,
      status: verifyResponse.status, commandStateAfter: afterReviewCommand?.state,
      replayOutcome, reexecuted: false
    }
    await waitNodeCaughtUp(context, before.primaryKey, '未决命令复核后原主机复制追平')
    recorder.refreshScenario(scenario, `命令 ${pendingId} 接管后为 Unknown；HTTP 核对 ${review.result} 已追加审计且未重发`)
    return scenario
  } catch (error) {
    if (!scenario.checks.some(item => !item.passed)) {
      recorder.check(scenario, 'scenario_execution', '未决控制命令复核演练完成', false, error.message)
    }
    recorder.refreshScenario(scenario, `失败：${error.message}`)
    throw error
  }
}

async function waitHistoryProbe(context, scenario) {
  const probe = context.config.historyProbe
  if (!probe?.tagIds?.length) {
    recorderNote(context, scenario, 'history_probe', '未配置 historyProbe.tagIds，按状态分面确认历史追平', true,
      'historyRowsBehind=0 且 spoolApproxCount=0')
    return true
  }
  const pair = await ensureStablePair(context, '历史区间比对前确认单一主备')
  const ids = probe.tagIds.map(Number).filter(id => Number.isInteger(id) && id > 0)
  if (!ids.length) throw new Error('historyProbe.tagIds 必须是非空正整数数组')
  // /api/history 的 Raw 查询上限为 6 小时，避免配置过大导致必然 400。
  const lookbackMs = Math.min(6 * 60 * 60 * 1000, Math.max(60000, Number(probe.lookbackMs ?? 900000)))
  const from = Date.now() - lookbackMs
  await context.sleep(3000)
  const to = Date.now() - 1000
  const query = `/api/history?tagIds=${ids.join(',')}&from=${from}&to=${to}&resolution=Raw&exact=true`
  const [primaryHistory, standbyHistory] = await Promise.all([
    context.clients[pair.primaryKey].request('GET', query, { timeoutMs: context.config.options.requestTimeoutMs }),
    context.clients[pair.standbyKey].request('GET', query, { timeoutMs: context.config.options.requestTimeoutMs })
  ])
  const canonicalSeries = body => JSON.stringify(
    [...(Array.isArray(body?.series) ? body.series : [])]
      .sort((left, right) => Number(left?.tagId ?? 0) - Number(right?.tagId ?? 0))
  )
  const primarySeries = canonicalSeries(primaryHistory.body)
  const standbySeries = canonicalSeries(standbyHistory.body)
  const primaryGaps = JSON.stringify(primaryHistory.body?.gaps ?? [])
  const standbyGaps = JSON.stringify(standbyHistory.body?.gaps ?? [])
  const same = primaryHistory.status === 200 && standbyHistory.status === 200
    && primarySeries === standbySeries && primaryGaps === standbyGaps
  context.recorder.must(scenario, 'history_probe_equal', '指定测点历史区间在主备节点查询结果一致', same,
    same ? `tagIds=${ids.join(',')}，窗口 ${from}–${to}，series/gaps 一致`
      : `主状态 ${primaryHistory.status} / 备状态 ${standbyHistory.status}；seriesEqual=${primarySeries === standbySeries}，gapsEqual=${primaryGaps === standbyGaps}`)
  stateHistoryProbeResult(context, true)
  return same
}

function recorderNote(context, scenario, code, description, passed, detail) {
  context.recorder.check(scenario, code, description, passed, detail)
}

function stateHistoryProbeResult(context, ok) {
  context.historyProbeResult = ok
}

async function runHistoryDuringTakeoverScenario(context) {
  const { recorder, config, clients } = context
  const scenario = recorder.beginScenario('history_during_takeover')
  try {
    const pair = await ensureStablePair(context, '历史积压检查前确认单一主备')
    const [primaryStatus, standbyStatus] = await Promise.all([
      waitNodeCaughtUp(context, pair.primaryKey, '当前主机历史写入/暂存状态收敛'),
      waitNodeCaughtUp(context, pair.standbyKey, '备机历史复制与暂存积压收敛')
    ])
    const backlog = standbyStatus?.historyBacklog ?? {}
    const replication = standbyStatus?.replication ?? {}
    recorder.must(scenario, 'history_backlog_cleared', '备机历史复制落后与 spool 积压均清零',
      Number(replication.historyRowsBehind) === 0 && Number(replication.runtimeRowsBehind) === 0
        && Number(backlog.spoolApproxCount) === 0 && Number(backlog.spoolBytes) === 0,
      `historyRowsBehind=${replication.historyRowsBehind}，runtimeRowsBehind=${replication.runtimeRowsBehind}，spoolApproxCount=${backlog.spoolApproxCount}，spoolBytes=${backlog.spoolBytes}`)
    recorder.check(scenario, 'loss_windows_visible', '历史缺口分面可查询',
      Number.isFinite(Number(backlog.lossWindows)),
      `lossWindows=${backlog.lossWindows ?? '-'}，lossOldestFrom=${backlog.lossOldestFrom ?? '-'}`)
    context.finalStatuses = { primary: primaryStatus, standby: standbyStatus, at: isoNow() }
    await waitHistoryProbe(context, scenario)
    const probeNote = config.historyProbe?.tagIds?.length
      ? '可选历史区间比对一致'
      : '未配置 historyProbe.tagIds（仅状态分面核对）'
    recorder.refreshScenario(scenario, `接管后主备 historyRowsBehind/runtimeRowsBehind/spool 均清零；${probeNote}`)
    return scenario
  } catch (error) {
    if (!scenario.checks.some(item => !item.passed)) {
      recorder.check(scenario, 'scenario_execution', '历史积压恢复演练完成', false, error.message)
    }
    recorder.refreshScenario(scenario, `失败：${error.message}`)
    throw error
  }
}

function buildAcceptance(context, recorder, reportArchived) {
  const monitor = context.monitorStats
  const races = context.controlRaces
  const singleWriter = !context.fatal && monitor.dualPrimaryCount === 0
    && races.length >= 2
    && races.every(race => race.standbyStatus === 503 && race.primaryStatus === 200 && race.feedbackCount === 1)
    && context.blockedControlIds.length >= 2
  const takeoverVisible = context.statusSnapshots.length >= 3
    && context.statusSnapshots.some(item => item.status?.takeovers?.length > 0)
  const flappingOk = !context.fatal && context.state.failoversStable === true
    && context.failoverConvergence.length >= 3 && monitor.dualPrimaryCount === 0
  const oldPrimaryFenced = context.oldPrimaryRejoinGateStatus === 503
  const review = context.review
  const noDuplicateControl = races.length >= 2
    && races.every(race => race.replayIdempotent && race.rejectedNotFound && race.feedbackCount === 1)
    && review?.status === 200 && String(review?.commandStateAfter ?? '').toLowerCase() === 'unknown'
    && String(review?.replayOutcome ?? '').toLowerCase() === 'unknown'
  const historyRecovered = !!context.finalStatuses
    && replicationCaughtUp(context.finalStatuses.standby)
    && replicationCaughtUp(context.finalStatuses.primary)
    && context.historyProbeResult !== false
  const reviewAudited = review?.status === 200 && String(review?.commandStateAfter ?? '').toLowerCase() === 'unknown'
  return [
    {
      code: 'single_writer', description: '任意时刻只有一个节点获得写入资格', passed: singleWriter,
      evidence: `角色采样 ${monitor.samples} 次，双主 ${monitor.dualPrimaryCount} 次；并发控制写入 ${races.length} 轮均为单一执行者`
    },
    {
      code: 'takeover_state_visible', description: '接管过程有明确状态', passed: takeoverVisible,
      evidence: `记录状态快照 ${context.statusSnapshots.length} 次，接管记录与 qualification/control/replication 分面可查`
    },
    {
      code: 'no_takeover_flapping', description: '接管失败后不会反复抖动', passed: flappingOk,
      evidence: `${context.failoverConvergence.length} 次故障切换均在 ${context.config.options.recoveryTimeoutMs}ms 内收敛到单一主备且复采样稳定；双主 ${monitor.dualPrimaryCount} 次`
    },
    {
      code: 'old_primary_fenced', description: '网络恢复后旧主不能直接继续写入', passed: oldPrimaryFenced,
      evidence: `重新上线的原主机 POST /api/control/check → HTTP ${context.oldPrimaryRejoinGateStatus ?? '未执行'}`
    },
    {
      code: 'control_not_duplicated', description: '接管期间控制命令不会重复执行', passed: noDuplicateControl,
      evidence: `并发控制同号重放 idempotentReplay=true、写入反馈 1 条；未决命令 ${review?.pendingId ?? '-'} 核对后仍 Unknown，重放返回 Unknown`
    },
    {
      code: 'result_visible_log_api', description: '接管结果可通过日志和接口确认', passed: takeoverVisible && reviewAudited,
      evidence: '/api/ha/status、/api/health 的 takeoverReview、/api/commands/{id}、/api/ha/takeover-review/commands/{id}/verify 均已读取并交叉核对'
    },
    {
      code: 'history_backlog_recovered', description: '历史积压恢复且主备数据一致', passed: historyRecovered,
      evidence: `最终备机 historyRowsBehind=${context.finalStatuses?.standby?.replication?.historyRowsBehind ?? '-'}，spoolApproxCount=${context.finalStatuses?.standby?.historyBacklog?.spoolApproxCount ?? '-'}；historyProbe=${context.historyProbeResult === null ? '未配置' : context.historyProbeResult}`
    },
    {
      code: 'control_review_audited', description: '未决控制命令可逐条复核且保持 Unknown', passed: reviewAudited,
      evidence: review ? `命令 ${review.pendingId} HTTP 核对状态 ${review.status}，命令状态 ${review.commandStateAfter}，未修改执行状态` : '未执行'
    },
    {
      code: 'report_archived', description: '故障演练报告可归档并校验', passed: reportArchived,
      evidence: '本地生成 ha-fault-drill.json / ha-fault-drill.md / checksums.sha256，可由 verify 子命令离线复核'
    }
  ]
}

function renderReportMarkdown(report, jsonBytes) {
  const lines = []
  lines.push('# SCADA 真实双机主备演练报告')
  lines.push('')
  lines.push(`- 报告编号：\`${report.id}\``)
  lines.push(`- 结果：${report.ok ? '通过' : '失败'}`)
  lines.push(`- 覆盖完整 15 场景矩阵：${report.coversFullMatrix ? '是' : '否（本报告针对评审项 12 的 7 个真实双机场景）'}`)
  lines.push(`- 执行节点：${report.nodeId}`)
  lines.push(`- 执行人 / 见证人：${report.executedBy}`)
  lines.push(`- 环境：${report.environment}`)
  lines.push(`- 拓扑：${report.topology}`)
  lines.push(`- 开始：${report.startedAt}`)
  lines.push(`- 完成：${report.completedAt}`)
  lines.push(`- 总耗时：${report.durationMs} ms`)
  lines.push(`- JSON SHA-256：\`${sha256(jsonBytes)}\``)
  if (report.summary) lines.push(`- 摘要：${report.summary}`)
  lines.push('')
  lines.push('## 场景结果')
  lines.push('')
  lines.push('| 场景 | 注入 | 结果 | 耗时(ms) | 结果说明 |')
  lines.push('|---|---|---|---:|---|')
  for (const scenario of report.scenarios) {
    lines.push(`| ${cell(scenario.name)} | ${cell(scenario.injection)} | ${scenario.passed ? '通过' : '失败'} | ${scenario.durationMs} | ${cell(scenario.outcome)} |`)
  }
  lines.push('')
  lines.push('## 验收标准')
  lines.push('')
  lines.push('| 编号 | 标准 | 结果 | 证据 |')
  lines.push('|---|---|---|---|')
  for (const item of report.acceptance) {
    lines.push(`| ${cell(item.code)} | ${cell(item.description)} | ${item.passed ? '通过' : '失败'} | ${cell(item.evidence)} |`)
  }
  lines.push('')
  lines.push('## 场景检查明细')
  for (const scenario of report.scenarios) {
    lines.push('')
    lines.push(`### ${scenario.name}（${scenario.id}）`)
    for (const check of scenario.checks) {
      lines.push(`- [${check.passed ? '通过' : '失败'}] \`${check.code}\` ${check.description} — ${check.detail}`)
    }
  }
  if (report.artifacts?.length) {
    lines.push('')
    lines.push('## 证据文件')
    for (const artifact of report.artifacts) lines.push(`- \`${artifact}\``)
  }
  lines.push('')
  lines.push('## 口径与边界')
  lines.push('')
  lines.push('- 本报告由 `tools/drills/ha-real-drill.mjs` 对真实配置的两台节点执行；不是单机双进程模拟报告。')
  lines.push('- 自动执行的动作在 `ha-real-drill-actions.ndjson` 中标记 `mode=exec`；现场人工操作并见证的动作标记 `mode=manual-attested`。')
  lines.push('- 两节点角色以持续高频采样核对；任何一次采样出现两个 `Primary` 都会判为失败。')
  lines.push('- 协议边界：没有断言“没有双主”以外的核心安全替代证明；生产切换前仍须确认预检全部通过且见证目录位于第三故障域。')
  return lines.join('\n') + '\n'
}

function cell(value) {
  return String(value ?? '').replace(/\|/g, '\\|').replace(/\r?\n/g, ' ')
}

export function writeRealDrillBundle(outDir, report, transcript, actions, { overwrite = false } = {}) {
  const directory = resolve(outDir)
  if (existsSync(directory) && !overwrite && readdirSync(directory).length > 0) {
    throw new Error(`证据目录非空：${directory}；如需覆盖请显式传入 --overwrite`)
  }
  mkdirSync(directory, { recursive: true })
  const jsonName = 'ha-fault-drill.json'
  const markdownName = 'ha-fault-drill.md'
  const transcriptName = 'ha-real-drill-transcript.log'
  const actionsName = 'ha-real-drill-actions.ndjson'
  const checksumsName = 'checksums.sha256'
  const finalReport = {
    ...report,
    artifacts: [jsonName, markdownName, transcriptName, actionsName, checksumsName]
  }
  const jsonText = JSON.stringify(finalReport, null, 2) + '\n'
  const jsonBytes = Buffer.from(jsonText, 'utf8')
  const markdownText = renderReportMarkdown(finalReport, jsonBytes)
  const markdownBytes = Buffer.from(markdownText, 'utf8')
  const transcriptBytes = Buffer.from(transcript.join('\n') + '\n', 'utf8')
  const actionBytes = Buffer.from(actions.map(item => JSON.stringify(item)).join('\n') + (actions.length ? '\n' : ''), 'utf8')
  writeFileSync(join(directory, jsonName), jsonBytes)
  writeFileSync(join(directory, markdownName), markdownBytes)
  writeFileSync(join(directory, transcriptName), transcriptBytes)
  writeFileSync(join(directory, actionsName), actionBytes)
  const lines = [
    [jsonName, jsonBytes],
    [markdownName, markdownBytes],
    [transcriptName, transcriptBytes],
    [actionsName, actionBytes]
  ].map(([name, bytes]) => `${sha256(bytes)}  ${name}`)
  writeFileSync(join(directory, checksumsName), lines.join('\n') + '\n', 'utf8')
  return {
    directory,
    files: {
      json: join(directory, jsonName),
      markdown: join(directory, markdownName),
      transcript: join(directory, transcriptName),
      actions: join(directory, actionsName),
      checksums: join(directory, checksumsName)
    },
    jsonSha256: sha256(jsonBytes),
    report: finalReport
  }
}

export function verifyRealDrillBundle(directory) {
  const checks = []
  const problems = []
  const add = (id, description, ok, detail = '') => {
    const item = { id, description, ok: !!ok, detail: String(detail ?? '') }
    checks.push(item)
    if (!item.ok) problems.push(`${id} ${description}：${item.detail}`)
    return item.ok
  }
  const root = resolve(directory)
  const report = { directory: root, integrityOk: false, verdict: 'fail', checks, problems, summary: null }
  if (!existsSync(root) || !statSync(root).isDirectory()) {
    add('V01', '证据目录存在', false, `缺少目录 ${root}`)
    return report
  }
  const checksumsPath = join(root, 'checksums.sha256')
  let checksumOk = false
  if (!existsSync(checksumsPath)) {
    add('V01', 'checksums.sha256 完整且每个文件摘要一致', false, '缺少 checksums.sha256')
  } else {
    const seen = new Set()
    const issues = []
    for (const rawLine of readFileSync(checksumsPath, 'utf8').split(/\r?\n/)) {
      const line = rawLine.trimEnd()
      if (!line) continue
      const match = /^([0-9a-fA-F]{64}) [ *](.+)$/.exec(line)
      if (!match) { issues.push(`格式无效：${clip(line, 100)}`); continue }
      const expected = match[1].toLowerCase()
      const relativePath = match[2]
      if (!relativePath || isAbsolute(relativePath) || relativePath.split(/[\\/]/).some(part => part === '..' || part === '')) {
        issues.push(`路径非法：${relativePath}`); continue
      }
      if (seen.has(relativePath.toLowerCase())) { issues.push(`重复路径：${relativePath}`); continue }
      seen.add(relativePath.toLowerCase())
      const full = resolve(root, relativePath)
      const normalizedRoot = resolve(root) + (process.platform === 'win32' ? '\\' : '/')
      const normalizedFull = resolve(full)
      if (!normalizedFull.startsWith(normalizedRoot) && normalizedFull !== resolve(root)) {
        issues.push(`路径越界：${relativePath}`); continue
      }
      if (!existsSync(full)) { issues.push(`文件缺失：${relativePath}`); continue }
      const actual = sha256File(full)
      if (actual !== expected) issues.push(`摘要不符：${relativePath}`)
    }
    for (const required of ['ha-fault-drill.json', 'ha-fault-drill.md']) {
      if (!seen.has(required)) issues.push(`清单缺少必需条目：${required}`)
    }
    checksumOk = issues.length === 0
    add('V01', 'checksums.sha256 完整且每个文件摘要一致', checksumOk,
      checksumOk ? `校验 ${seen.size} 个文件通过` : issues.join('；'))
  }

  let parsed = null
  const jsonPath = join(root, 'ha-fault-drill.json')
  if (!existsSync(jsonPath)) {
    add('V02', '演练报告结构、场景完整性与结论一致', false, '缺少 ha-fault-drill.json')
  } else {
    try { parsed = JSON.parse(readFileSync(jsonPath, 'utf8')) }
    catch (error) { add('V02', '演练报告结构、场景完整性与结论一致', false, `JSON 无法解析：${error.message}`) }
  }
  if (parsed) {
    const issues = []
    if (parsed.version !== 1) issues.push(`version=${parsed.version}`)
    if (!parsed.id || typeof parsed.id !== 'string') issues.push('缺少 id')
    if (!parsed.executedBy) issues.push('缺少 executedBy')
    if (!Array.isArray(parsed.scenarios) || parsed.scenarios.length === 0) issues.push('scenarios 为空')
    if (!Array.isArray(parsed.acceptance) || parsed.acceptance.length === 0) issues.push('acceptance 为空')
    const scenarios = Array.isArray(parsed.scenarios) ? parsed.scenarios : []
    if (new Set(scenarios.map(x => x?.id)).size !== scenarios.length) issues.push('场景 ID 重复')
    for (const scenario of scenarios) {
      if (!scenario || typeof scenario.id !== 'string' || !Array.isArray(scenario.checks) || scenario.checks.length === 0) {
        issues.push(`场景结构无效：${scenario?.id ?? '<unknown>'}`); continue
      }
      if (scenario.passed && scenario.checks.some(x => !x?.passed)) issues.push(`场景 ${scenario.id} 标记通过但含失败检查`)
    }
    if (parsed.ok === true && scenarios.some(x => !x.passed)) issues.push('报告 ok=true 但存在失败场景')
    const acceptance = Array.isArray(parsed.acceptance) ? parsed.acceptance : []
    if (parsed.ok === true && acceptance.some(x => !x?.passed)) issues.push('报告 ok=true 但存在失败验收项')
    const structuralOk = issues.length === 0
    add('V02', '演练报告结构、场景完整性与结论一致', structuralOk,
      structuralOk ? `报告 ${parsed.id} 结构有效；${scenarios.length} 个场景，${acceptance.length} 项验收` : issues.join('；'))
    report.integrityOk = checksumOk && structuralOk

    const missingScenarios = REQUIRED_REAL_SCENARIOS.filter(id => !scenarios.some(x => x?.id === id))
    const missingAcceptance = REQUIRED_ACCEPTANCE_CODES.filter(code => !acceptance.some(x => x?.code === code))
    const dualCheck = scenarios.flatMap(x => x?.checks ?? []).find(x => x?.code === 'dual_primary_zero')
    const coverageOk = missingScenarios.length === 0 && missingAcceptance.length === 0
      && !!dualCheck && dualCheck.passed === true
    add('V03', '包含评审项 12 的 7 个场景、必要验收项及无双主检查', coverageOk,
      coverageOk ? `7 个必测场景齐全；dual_primary_zero=true`
        : `缺少场景=[${missingScenarios.join(',')}]，缺少验收=[${missingAcceptance.join(',')}]，dual_primary_zero=${dualCheck?.passed ?? 'missing'}`)
    const verdictOk = parsed.ok === true && structuralOk && coverageOk
      && scenarios.filter(x => REQUIRED_REAL_SCENARIOS.includes(x.id)).every(x => x.passed)
      && REQUIRED_ACCEPTANCE_CODES.every(code => acceptance.some(x => x.code === code && x.passed))
    add('V04', '演练结论为通过', verdictOk,
      verdictOk ? `真实双机演练全部必测场景与验收项通过`
        : `报告 ok=${parsed.ok}，失败场景=${scenarios.filter(x => !x.passed).map(x => x.id).join(',') || '无'}`)
    if (verdictOk && checksumOk) report.verdict = 'pass'
    report.summary = {
      id: parsed.id, ok: parsed.ok, executedBy: parsed.executedBy,
      startedAt: parsed.startedAt, completedAt: parsed.completedAt,
      scenarioCount: scenarios.length, acceptanceCount: acceptance.length,
      manualAttested: scenarios.some(s => s.checks?.some(c => String(c.detail ?? '').includes('manual-attested')))
    }
  }
  return report
}

function buildReport(context, recorder, startedAt, finishedAt) {
  const monitor = context.monitorStats
  const manualAttested = recorder.actions.some(action => action.mode === 'manual-attested')
  const failedScenario = recorder.scenarios.find(scenario => !scenario.passed)
  const preliminaryOk = !context.fatal && recorder.scenarios.every(scenario => scenario.passed)
    && monitor.dualPrimaryCount === 0
  const acceptance = buildAcceptance(context, recorder, true)
  const report = {
    version: 1,
    id: context.drillId,
    nodeId: context.state.initialPrimaryNodeId ?? context.nodeIds[context.state.initialPrimaryKey ?? 'a'] ?? 'real-ha-drill',
    executedBy: `${context.config.operator}（执行）/ ${context.config.witnessPerson}（见证）`,
    environment: `${platform()} ${release()} ${arch()} / ${hostname()} / Node ${process.version}；节点 ${context.nodeIds.a ?? '?'} ↔ ${context.nodeIds.b ?? '?'}；git ${gitInfo().head ?? '-'}${gitInfo().dirty ? '（工作树含未提交改动）' : ''}`,
    topology: `真实双机 ${context.config.nodes.a.url} ↔ ${context.config.nodes.b.url}；共享见证目录；故障动作 ${manualAttested ? '包含 manual-attested 人工见证' : '全部通过配置命令执行'}`,
    startedAt: isoNow(startedAt),
    completedAt: isoNow(finishedAt),
    durationMs: finishedAt.getTime() - startedAt.getTime(),
    ok: preliminaryOk && failureSummaryClean(context, recorder, acceptance),
    coversFullMatrix: false,
    scenarios: recorder.scenarios.map(scenario => ({
      id: scenario.id, name: scenario.name, injection: scenario.injection, outcome: scenario.outcome,
      passed: scenario.passed, durationMs: scenario.durationMs,
      checks: scenario.checks.map(check => ({ ...check }))
    })),
    acceptance,
    artifacts: [],
    summary: `${preliminaryOk && failureSummaryClean(context, recorder, acceptance) ? 'PASS' : 'FAIL'}：真实双机演练；覆盖评审项 12 的 7 个场景；双主采样 ${monitor.dualPrimaryCount} 次 / ${monitor.samples} 次采样`
      + (manualAttested ? '；含 manual-attested 人工见证动作' : '；自动动作均为 exec')
      + (context.fatal ? `；中止原因：${clip(context.fatal.message, 300)}` : '')
      + (failedScenario ? `；失败场景：${failedScenario.id}` : '')
  }
  return report
}

function failureSummaryClean(context, recorder, acceptance) {
  return !context.fatal
    && recorder.scenarios.every(scenario => scenario.passed)
    && acceptance.every(item => item.passed)
}

export async function runRealHostDrill(rawConfig, dependencies = {}) {
  const config = normalizeConfig(rawConfig, dependencies.overrides ?? {})
  const startedAt = new Date()
  const drillId = config.id
  const defaultOut = join(repoRoot, 'docs', 'quality', 'evidence',
    `${dateFolder(startedAt)}-ha-real-drill-${stamp(startedAt)}-${randomUUID().slice(0, 6)}`)
  const outDir = config.outDir ?? defaultOut
  const recorder = new DrillRecorder(drillId, outDir, dependencies.logSink ?? console.log)
  const clients = {
    a: new NodeClient('a', config.nodes.a, config.auth, config.options),
    b: new NodeClient('b', config.nodes.b, config.auth, config.options)
  }
  const sleepFn = dependencies.sleep ?? sleep
  const context = {
    config, clients, recorder, drillId, deps: dependencies, sleep: sleepFn,
    nodeIds: { a: null, b: null },
    statusSnapshots: [],
    controlRaces: [],
    blockedControlIds: [],
    standbyGateStatuses: [],
    failoverConvergence: [],
    historyProbeResult: null,
    finalStatuses: null,
    review: null,
    fatal: null, monitorStats: { samples: 0, dualPrimaryCount: 0, dualObservations: [] },
    state: {
      primaryKey: null, standbyKey: null,
      initialPrimaryKey: null, initialStandbyKey: null,
      initialPrimaryNodeId: null, initialStandbyNodeId: null,
      controlDeviceId: null, pendingCommandId: null,
      failoversStable: true
    }
  }
  const roleMonitor = createRoleMonitor(clients, config.options.pollIntervalMs, recorder, sleepFn)
  let monitorStarted = false
  try {
    recorder.log(`真实双机演练开始：${drillId}`)
    recorder.log(`节点 A=${config.nodes.a.url}，节点 B=${config.nodes.b.url}；执行人 ${config.operator}，见证人 ${config.witnessPerson}`)
    await runPreflightScenario(context)
    roleMonitor.start()
    monitorStarted = true

    const dualScenario = recorder.beginScenario('dual_primary_risk')
    try {
      await runControlRace(context, dualScenario, 'initial')
    } catch (error) {
      if (!dualScenario.checks.some(item => !item.passed)) recorder.check(dualScenario, 'initial_execution', '初始并发控制写入完成', false, error.message)
      recorder.refreshScenario(dualScenario, `失败：${error.message}`)
      throw error
    }

    await runPrimaryProcessKillScenario(context)
    await runNetworkIsolationScenario(context)
    await runWitnessUnavailableScenario(context)
    await runNetworkRejoinScenario(context)
    await runControlDuringTakeoverScenario(context)
    await runHistoryDuringTakeoverScenario(context)

    await runControlRace(context, dualScenario, 'final')
    await roleMonitor.stop()
    monitorStarted = false
    context.monitorStats = roleMonitor.stats()
    recorder.must(dualScenario, 'dual_primary_zero', '全程高频角色采样无双主',
      context.monitorStats.dualPrimaryCount === 0,
      `${context.monitorStats.samples} 次采样中双主 ${context.monitorStats.dualPrimaryCount} 次`)
    recorder.must(dualScenario, 'final_single_writer', '全部故障恢复后仍为单一主备',
      !!pairIsSinglePrimary(await readRolePair(clients)),
      `最终角色 ${(await readRolePair(clients)).a?.role ?? '?'} / ${(await readRolePair(clients)).b?.role ?? '?'}`)
    recorder.refreshScenario(dualScenario, `前后两轮并发控制写入均仅主机执行；${context.monitorStats.samples} 次角色采样无双主`)
    if (!scenarioPassed(dualScenario)) throw new Error('双主风险场景存在失败检查')
  } catch (error) {
    context.fatal = error
    context.state.failoversStable = false
    recorder.log(`[演练中止] ${error.message}`)
  } finally {
    if (monitorStarted) await roleMonitor.stop()
    context.monitorStats = roleMonitor.stats()
  }

  // 未执行的必测场景必须显式写入报告，不能悄悄省略或当作通过。
  const dualScenario = recorder.findScenario('dual_primary_risk')
  if (context.fatal && dualScenario && !dualScenario.outcome) {
    recorder.check(dualScenario, 'scenario_execution', '全程双主风险监控与两轮并发控制均完成', false,
      `因前序步骤中止未完成：${clip(context.fatal.message, 300)}`)
    recorder.refreshScenario(dualScenario, `未完成：${clip(context.fatal.message, 300)}`)
  }
  for (const scenario of recorder.scenarios) {
    if (!scenario.outcome) recorder.refreshScenario(scenario, context.fatal ? `未完成：${clip(context.fatal.message, 300)}` : '未完成')
  }
  for (const id of REQUIRED_REAL_SCENARIOS) {
    if (!recorder.findScenario(id)) {
      const missing = recorder.beginScenario(id)
      recorder.check(missing, 'not_executed', '场景已执行', false,
        context.fatal ? `因前序步骤中止未执行：${clip(context.fatal.message, 300)}` : '未执行')
      recorder.refreshScenario(missing, '未执行')
    }
  }
  recorder.scenarios.sort((left, right) => {
    const li = SCENARIO_ORDER.indexOf(left.id)
    const ri = SCENARIO_ORDER.indexOf(right.id)
    return (li < 0 ? 999 : li) - (ri < 0 ? 999 : ri)
  })

  const finishedAt = new Date()
  let report = buildReport(context, recorder, startedAt, finishedAt)
  let archiveEntry = null
  if (config.archive && report.ok) {
    try {
      const pair = pairIsSinglePrimary(await readRolePair(clients))
      if (!pair) throw new Error('归档时无法确认唯一主机')
      const response = await clients[pair.primaryKey].request('POST', '/api/ha/fault-drills/archive', {
        body: report, timeoutMs: config.options.requestTimeoutMs
      })
      archiveEntry = response.body
      if (!archiveEntry?.id || !archiveEntry?.sha256) throw new Error('归档接口响应缺少 id 或 sha256')
      recorder.log(`[归档] ${response.status} ${clip(JSON.stringify(archiveEntry), 400)}`)
    } catch (error) {
      context.fatal = error
      recorder.log(`[归档失败] ${error.message}`)
      report = buildReport(context, recorder, startedAt, new Date())
    }
  }

  let bundle
  try {
    bundle = writeRealDrillBundle(outDir, report, recorder.transcript, recorder.actions, { overwrite: config.overwrite })
    report = bundle.report
    const verification = verifyRealDrillBundle(outDir)
    if (!verification.integrityOk) {
      recorder.log(`[证据自检失败] ${verification.problems.join('；')}`)
      report = { ...report, ok: false, summary: `${report.summary}；证据包离线自检失败` }
      bundle = writeRealDrillBundle(outDir, report, recorder.transcript, recorder.actions, { overwrite: true })
    }
    return {
      drillId, outDir, verdict: report.ok ? 'pass' : 'fail', report, bundle,
      archiveEntry, monitor: context.monitorStats, verification: verifyRealDrillBundle(outDir),
      fatal: context.fatal?.message ?? null
    }
  } catch (error) {
    context.fatal = context.fatal ?? error
    recorder.log(`[证据写入失败] ${error.message}`)
    const fallback = buildReport(context, recorder, startedAt, new Date())
    return {
      drillId, outDir, verdict: 'fail', report: fallback, bundle: null,
      archiveEntry: null, monitor: context.monitorStats,
      verification: null, fatal: fallback.summary
    }
  }
}

function parseArgs(argv) {
  const [mode, ...rest] = argv
  const flags = {}
  const positional = []
  const booleanFlags = new Set(['help', 'archive', 'overwrite'])
  for (let i = 0; i < rest.length; i++) {
    const arg = rest[i]
    if (!arg.startsWith('--')) { positional.push(arg); continue }
    const key = arg.slice(2)
    if (booleanFlags.has(key)) { flags[key] = true; continue }
    const value = rest[i + 1]
    if (value === undefined || value.startsWith('--')) throw new Error(`参数 --${key} 缺少值`)
    flags[key] = value
    i++
  }
  return { mode, flags, positional }
}

function printHelp() {
  console.log(`真实双机主备演练工具（评审项 12）

用法：
  node tools/drills/ha-real-drill.mjs run --config <配置.json> [--out <目录>] [--operator <姓名>] [--witness <姓名>] [--archive] [--overwrite]
  node tools/drills/ha-real-drill.mjs verify <证据目录>

run 连接配置中的两台真实节点，按顺序验证：
  主节点进程退出 → 主节点网络隔离 → 见证目录不可用 → 原主节点重新上线
  → 未决控制命令复核 → 历史积压恢复 → 双节点并发控制写入与全程双主采样。

配置中的动作可用 { "executable": "...", "args": [...] } 自动执行，
或用 { "manual": true, "instruction": "..." } 由现场执行人操作并按 Enter 确认（报告标记 manual-attested）。
口令默认从环境变量 SCADA_HA_DRILL_PASSWORD 读取，不写入证据。

示例配置字段：
{
  "operator": "现场工程师",
  "witnessPerson": "客户见证人",
  "nodes": {
    "a": { "url": "https://scada-a:5080", "kill": {...}, "start": {...}, "isolate": {...}, "heal": {...}, "seedPendingCommand": {...} },
    "b": { "url": "https://scada-b:5080", "kill": {...}, "start": {...}, "isolate": {...}, "heal": {...}, "seedPendingCommand": {...} }
  },
  "actions": { "breakWitness": {...}, "restoreWitness": {...} },
  "auth": { "username": "admin", "passwordEnv": "SCADA_HA_DRILL_PASSWORD" },
  "control": { "tagId": 123, "value": 1 },
  "review": { "result": "not_executed", "note": "演练注入的未执行测试命令" },
  "historyProbe": { "tagIds": [123], "lookbackMs": 900000 },
  "options": { "leaseTimeoutMs": 90000, "recoveryTimeoutMs": 90000, "pollIntervalMs": 300 }
}

两个节点都必须配置 kill / start / isolate / heal / seedPendingCommand（当前主机可能是任一节点），
并配置 actions.breakWitness / actions.restoreWitness。`)
}

async function main() {
  let parsed
  try { parsed = parseArgs(process.argv.slice(2)) } catch (error) {
    console.error(error.message)
    process.exit(2)
  }
  const { mode, flags, positional } = parsed
  if (!mode || flags.help || mode === '--help') {
    printHelp()
    process.exit(mode ? 0 : 2)
  }
  if (mode === 'verify') {
    const directory = positional[0] ?? flags.dir
    if (!directory) { console.error('verify 缺少证据目录'); process.exit(2) }
    const result = verifyRealDrillBundle(directory)
    console.log(`真实双机演练证据校验：${result.verdict === 'pass' ? 'PASS' : 'FAIL'}`)
    console.log(`目录：${result.directory}`)
    for (const check of result.checks) console.log(`[${check.ok ? '通过' : '失败'}] ${check.id} ${check.description} — ${check.detail}`)
    if (result.problems.length) {
      console.log(`\n共 ${result.problems.length} 项阻断：`)
      for (const problem of result.problems) console.log(`  - ${problem}`)
    }
    process.exit(result.verdict === 'pass' ? 0 : 1)
  }
  if (mode !== 'run') {
    console.error(`未知模式：${mode}`)
    printHelp()
    process.exit(2)
  }
  if (!flags.config) {
    console.error('run 模式缺少 --config <配置.json>')
    process.exit(2)
  }
  let rawConfig
  try { rawConfig = JSON.parse(readFileSync(resolve(flags.config), 'utf8')) }
  catch (error) { console.error(`读取配置失败：${error.message}`); process.exit(2) }
  const result = await runRealHostDrill(rawConfig, {
    overrides: {
      outDir: flags.out, archive: flags.archive === true, overwrite: flags.overwrite === true,
      operator: flags.operator, witnessPerson: flags.witness
    }
  })
  console.log('')
  console.log(`真实双机演练结论：${result.verdict === 'pass' ? 'PASS' : 'FAIL'}`)
  if (result.bundle) {
    console.log(`证据目录：${result.bundle.directory}`)
    console.log(`  - ha-fault-drill.json（SHA-256 ${result.bundle.jsonSha256}）`)
    console.log('  - ha-fault-drill.md')
    console.log('  - checksums.sha256')
  }
  if (result.fatal) console.log(`中止/失败原因：${result.fatal}`)
  process.exitCode = result.verdict === 'pass' ? 0 : 1
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  main().catch(error => { console.error(error.stack ?? error.message); process.exit(1) })
}
