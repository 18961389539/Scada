#!/usr/bin/env node
// 真实双机演练编排器自测：用两台本地 HTTP 假节点验证完整编排、证据摘要、
// 失败不伪通过、双主检测与 manual-attested 标记。
import { createServer } from 'node:http'
import { mkdtempSync, readFileSync, rmSync, writeFileSync, appendFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import {
  REQUIRED_REAL_SCENARIOS, runRealHostDrill, verifyRealDrillBundle
} from './ha-real-drill.mjs'

function listen(server) {
  return new Promise((resolvePromise, rejectPromise) => {
    server.once('error', rejectPromise)
    server.listen(0, '127.0.0.1', () => resolvePromise(server.address().port))
  })
}
function close(server) {
  return new Promise(resolvePromise => server.close(() => resolvePromise()))
}
async function readBody(req) {
  const chunks = []
  for await (const chunk of req) chunks.push(chunk)
  const text = Buffer.concat(chunks).toString('utf8')
  if (!text) return null
  try { return JSON.parse(text) } catch { return null }
}
function send(res, status, body, headers = {}) {
  const text = body === undefined ? '' : JSON.stringify(body)
  res.writeHead(status, { 'Content-Type': 'application/json', ...headers })
  res.end(text)
}

class FakeCluster {
  constructor(options = {}) {
    this.options = options
    this.nodes = {
      a: { key: 'a', id: 'node-a', up: true, role: 'Primary', term: 1, generation: 1, takeovers: [{ id: '1', reasonKind: 'initial_election', term: 1 }] },
      b: { key: 'b', id: 'node-b', up: true, role: 'Standby', term: 0, generation: 0, takeovers: [] }
    }
    this.commands = new Map()
    this.pendingUnknown = new Set()
    this.verified = new Map()
    this.pendingRunning = new Map()
    this.dualPrimaryUntil = 0
    this.preWitnessStandbyKey = null
    this.takeoverSeq = 2
    this.servers = []
    this.urls = {}
  }

  async start() {
    for (const key of ['a', 'b']) {
      const server = createServer((req, res) => this.handle(key, req, res))
      this.servers.push(server)
      const port = await listen(server)
      this.urls[key] = `http://127.0.0.1:${port}`
    }
  }
  async stop() {
    await Promise.all(this.servers.map(close))
  }
  effectiveRole(node) {
    if (!node.up) return null
    if (Date.now() < this.dualPrimaryUntil) return 'Primary'
    return node.role
  }
  promote(key, reason = 'lease_expired') {
    for (const node of Object.values(this.nodes)) if (node.role === 'Primary') node.role = 'Standby'
    const node = this.nodes[key]
    node.role = 'Primary'
    node.term += 1
    node.generation += 1
    node.takeovers.push({ id: String(this.takeoverSeq++), reasonKind: reason, term: node.term })
    for (const [id, meta] of this.pendingRunning) {
      if (meta.nodeKey === key) continue
      this.commands.set(id, { ...this.commands.get(id), state: 'Unknown', manualCheckRequired: true })
      this.pendingUnknown.add(id)
    }
    this.pendingRunning.clear()
  }

  async handle(nodeKey, req, res) {
    const node = this.nodes[nodeKey]
    const url = new URL(req.url, 'http://fake')
    if (!node.up) {
      send(res, 503, { title: '节点未运行' })
      return
    }
    if (url.pathname === '/api/auth/login' && req.method === 'POST') {
      await readBody(req)
      send(res, 200, { token: 'fake-token', user: { id: 1, userName: 'admin', displayName: 'Admin', role: 'Admin' } })
      return
    }
    if (url.pathname === '/api/ha/role') {
      send(res, 200, { enabled: true, node: node.id, role: this.effectiveRole(node), primaryUrl: null })
      return
    }
    const auth = req.headers.authorization
    if (auth !== 'Bearer fake-token') {
      send(res, 401, { title: '未授权' })
      return
    }
    if (url.pathname === '/api/ha/preflight') {
      send(res, 200, {
        enabled: true, ready: true,
        checks: [
          { code: 'peer_transport_protection', ok: true, detail: 'HTTPS' },
          { code: 'shared_key', ok: true, detail: '32+' },
          { code: 'witness_directory', ok: true, detail: 'shared' }
        ]
      })
      return
    }
    if (url.pathname === '/api/ha/status') {
      const role = this.effectiveRole(node) ?? 'Standby'
      send(res, 200, {
        enabled: true, nodeId: node.id, role, term: node.term, generation: node.generation,
        witness: '共享见证目录', autoFailover: true,
        control: { allowed: role === 'Primary', reason: role === 'Primary' ? 'ok' : 'standby' },
        qualification: { qualified: role === 'Primary', state: role === 'Primary' ? 'primary' : 'standby' },
        replication: { historyRowsBehind: 0, runtimeRowsBehind: 0 },
        pending: { unknownCommands: this.pendingUnknown.size, verifiedCommands: this.verified.size },
        historyBacklog: { spoolApproxCount: 0, spoolBytes: 0, spoolSegments: 0, spoolFrom: null, spoolTo: null, lossWindows: 0 },
        takeovers: node.takeovers
      })
      return
    }
    if (url.pathname.startsWith('/api/tags/')) {
      send(res, 200, { id: Number(url.pathname.split('/').pop()), deviceId: 10, name: '演练测点' })
      return
    }
    if (url.pathname === '/api/control/check' && req.method === 'POST') {
      await readBody(req)
      if (this.effectiveRole(node) !== 'Primary') {
        send(res, 503, { title: '备机只读', code: 'standby_read_only' }, { 'X-Scada-Ha-Role': 'standby' })
        return
      }
      send(res, 200, { tagId: 77, refusals: [], requireConfirm: true })
      return
    }
    if (url.pathname === '/api/commands' && req.method === 'POST') {
      const body = await readBody(req)
      if (this.effectiveRole(node) !== 'Primary') {
        send(res, 503, { title: '备机只读', code: 'standby_read_only' }, { 'X-Scada-Ha-Role': 'standby' })
        return
      }
      const id = String(body?.requestId ?? '')
      const existing = this.commands.get(id)
      if (existing) {
        if (existing.state === 'Completed') {
          send(res, 200, { success: true, message: '回放首次结果', commandId: id, outcome: 'Confirmed', idempotentReplay: true })
        } else if (existing.state === 'Unknown') {
          send(res, 200, { success: false, message: '结果未知，不自动重发', commandId: id, outcome: 'Unknown', idempotentReplay: false })
        } else {
          send(res, 200, { success: false, message: '命令仍在执行', commandId: id, outcome: 'Unknown', idempotentReplay: false })
        }
        return
      }
      this.commands.set(id, {
        id, source: 'Local', payloadType: body?.text ? 'Text' : 'Number', deviceId: 10,
        tagId: body?.tagId ?? 77, value: body?.value ?? 0, text: body?.text ?? null,
        state: 'Completed', manualCheckRequired: false, createdTs: Date.now(), expiresTs: null,
        completedTs: Date.now(), result: { outcome: 'Confirmed', message: 'ok', readBack: body?.value },
        approval: null, feedback: [{ ts: Date.now(), userName: 'admin', action: '控制写入 演练测点', result: '成功' }],
        errorCode: null, correlationId: id, resultCode: null, executedAt: Date.now()
      })
      send(res, 200, { success: true, message: 'ok', readBack: body?.value, commandId: id, outcome: 'Confirmed', idempotentReplay: false })
      return
    }
    if (url.pathname.startsWith('/api/commands/') && req.method === 'GET') {
      const id = decodeURIComponent(url.pathname.split('/').pop())
      const command = this.commands.get(id)
      if (!command) { send(res, 404, { title: '命令不存在' }); return }
      send(res, 200, command)
      return
    }
    if (url.pathname === '/api/health') {
      send(res, 200, {
        takeoverReview: {
          unknownCommands: this.pendingUnknown.size,
          verifiedCommands: this.verified.size,
          interruptedSequences: 0, interruptedRecipes: 0, interruptedBatches: 0, unreleasedMomentary: 0,
          items: [...this.pendingUnknown].map(id => ({ kind: 'command', id, name: '演练注入命令', message: '结果未知', ts: Date.now() }))
        }
      })
      return
    }
    const reviewMatch = /^\/api\/ha\/takeover-review\/commands\/([^/]+)\/verify$/.exec(url.pathname)
    if (reviewMatch && req.method === 'POST') {
      const id = decodeURIComponent(reviewMatch[1])
      if (this.effectiveRole(node) !== 'Primary') {
        send(res, 503, { title: '备机只读' }, { 'X-Scada-Ha-Role': 'standby' })
        return
      }
      if (!this.pendingUnknown.has(id)) {
        send(res, this.verified.has(id) ? 409 : 404, { title: this.verified.has(id) ? '已确认' : '未找到' })
        return
      }
      const body = await readBody(req)
      const result = String(body?.result ?? '')
      if (result !== 'unresolved') {
        this.pendingUnknown.delete(id)
        this.verified.set(id, result)
      }
      send(res, 200, {
        commandId: id, result, note: body?.note ?? '', verifiedTs: Date.now(), verifiedBy: 'admin',
        pendingUnknownCommands: this.pendingUnknown.size, verifiedCommands: this.verified.size
      })
      return
    }
    send(res, 404, { title: '未实现测试路由', path: url.pathname })
  }

  actionRunner = async ({ actionName, nodeKey, vars }) => {
    if (actionName === 'kill') {
      const node = this.nodes[nodeKey]
      const wasPrimary = node.role === 'Primary'
      node.up = false
      node.role = 'Standby'
      if (wasPrimary) {
        const otherKey = nodeKey === 'a' ? 'b' : 'a'
        this.promote(otherKey, 'lease_expired')
      }
      return { mode: 'manual-attested', detail: `manual-attested：停止 ${node.id}` }
    }
    if (actionName === 'start') {
      const node = this.nodes[nodeKey]
      node.up = true
      node.role = 'Standby'
      return { mode: 'manual-attested', detail: `manual-attested：启动 ${node.id}` }
    }
    if (actionName === 'isolate') {
      const node = this.nodes[nodeKey]
      const otherKey = nodeKey === 'a' ? 'b' : 'a'
      node.role = 'Standby'
      this.promote(otherKey, 'lease_expired')
      return { mode: 'manual-attested', detail: `manual-attested：隔离 ${node.id} 对端与见证` }
    }
    if (actionName === 'heal') {
      return { mode: 'manual-attested', detail: `manual-attested：恢复 ${this.nodes[nodeKey].id} 网络` }
    }
    if (actionName === 'breakWitness') {
      const standby = Object.values(this.nodes).find(node => node.role === 'Standby')
      this.preWitnessStandbyKey = standby?.key ?? 'b'
      for (const node of Object.values(this.nodes)) node.role = 'Standby'
      return { mode: 'manual-attested', detail: 'manual-attested：使共享见证目录不可用' }
    }
    if (actionName === 'restoreWitness') {
      this.promote(this.preWitnessStandbyKey ?? 'b', 'lease_expired')
      if (this.options.dualPrimaryAfterRestoreWitness) this.dualPrimaryUntil = Date.now() + 180
      return { mode: 'manual-attested', detail: 'manual-attested：恢复共享见证目录' }
    }
    if (actionName === 'seedPendingCommand') {
      const id = vars.pendingCommandId
      this.pendingRunning.set(id, { nodeKey })
      this.commands.set(id, {
        id, source: 'Local', payloadType: 'Number', deviceId: Number(vars.controlDeviceId) || 10,
        tagId: Number(vars.controlTagId) || 77, value: Number(vars.controlValue) || 0, text: null,
        state: 'Running', manualCheckRequired: false, createdTs: Date.now(), expiresTs: null,
        completedTs: null, result: null, approval: null, feedback: [], errorCode: null,
        correlationId: id, resultCode: null, executedAt: Date.now()
      })
      return { mode: 'manual-attested', detail: `manual-attested：在 ${nodeKey} 注入 Running 命令 ${id}` }
    }
    throw new Error(`测试动作未实现：${actionName}`)
  }
}

function actionDef(label) {
  return { manual: true, instruction: label }
}

function makeConfig(cluster, overrides = {}) {
  const node = (label, extra = {}) => ({
    url: cluster.urls[label],
    kill: actionDef('停止节点'), start: actionDef('启动节点'),
    isolate: actionDef('隔离节点'), heal: actionDef('恢复节点网络'),
    seedPendingCommand: actionDef('注入 Running 命令'),
    ...extra
  })
  const config = {
    id: 'HA-REAL-SIM-001',
    operator: '自动化测试执行人',
    witnessPerson: '自动化测试见证人',
    nodes: {
      a: node('a'),
      b: node('b')
    },
    actions: {
      breakWitness: actionDef('破坏见证目录'),
      restoreWitness: actionDef('恢复见证目录')
    },
    auth: { username: 'admin', password: 'test-password' },
    control: { tagId: 77, value: 3 },
    review: { result: 'not_executed', note: '演练注入的未执行测试命令' },
    options: {
      pollIntervalMs: 20, leaseTimeoutMs: 1200, recoveryTimeoutMs: 3000,
      commandReplicationTimeoutMs: 1500, requestTimeoutMs: 1200, settleMs: 15
    }
  }
  return { ...config, ...overrides }
}

async function runCase(name, fakeOptions, mutateConfig) {
  const fake = new FakeCluster(fakeOptions)
  await fake.start()
  const outDir = mkdtempSync(join(tmpdir(), 'scada-ha-real-drill-test-'))
  try {
    const config = makeConfig(fake)
    if (mutateConfig) mutateConfig(config)
    const logs = []
    const result = await runRealHostDrill(config, {
      overrides: { outDir }, runAction: fake.actionRunner, logSink: line => logs.push(line)
    })
    return { result, outDir, logs, fake }
  } catch (error) {
    await fake.stop()
    rmSync(outDir, { recursive: true, force: true })
    throw error
  }
}

const tests = []
const test = (name, fn) => tests.push({ name, fn })
function assert(condition, message) { if (!condition) throw new Error(message) }

test('完整真实双机演练通过并生成可校验证据包', async () => {
  const { result, outDir, fake } = await runCase('pass')
  try {
    assert(result.verdict === 'pass', `演练未通过：${result.report.summary}\n${result.report.scenarios.flatMap(s => s.checks.filter(c => !c.passed).map(c => `${s.id}/${c.code}: ${c.detail}`)).join('\n')}`)
    assert(result.report.ok === true, '报告 ok 不为 true')
    const ids = new Set(result.report.scenarios.map(s => s.id))
    for (const id of REQUIRED_REAL_SCENARIOS) assert(ids.has(id), `缺少必测场景 ${id}`)
    assert(result.monitor.dualPrimaryCount === 0, `双主采样 ${result.monitor.dualPrimaryCount}`)
    assert(result.report.scenarios.some(s => s.checks.some(c => String(c.detail).includes('manual-attested'))), '未记录 manual-attested 人工见证动作')
    assert(result.report.summary.includes('manual-attested'), '报告摘要未声明 manual-attested')
    const verification = verifyRealDrillBundle(outDir)
    assert(verification.verdict === 'pass', `离线校验失败：${verification.problems.join('；')}`)
    assert(verification.integrityOk === true, '摘要完整性失败')
    assert(readFileSync(join(outDir, 'checksums.sha256'), 'utf8').includes('ha-fault-drill.json'), '缺少 JSON 摘要')
  } finally {
    await fake.stop()
    rmSync(outDir, { recursive: true, force: true })
  }
})

test('篡改证据文件后离线校验阻断', async () => {
  const { result, outDir, fake } = await runCase('tamper')
  try {
    assert(result.verdict === 'pass', '前置演练未通过')
    appendFileSync(join(outDir, 'ha-fault-drill.md'), '\n篡改内容\n', 'utf8')
    const verification = verifyRealDrillBundle(outDir)
    assert(verification.verdict === 'fail', '篡改后仍通过')
    assert(verification.integrityOk === false, '篡改后 integrityOk 仍为 true')
    assert(verification.problems.some(problem => problem.includes('摘要不符')), '未报告摘要不符')
  } finally {
    await fake.stop()
    rmSync(outDir, { recursive: true, force: true })
  }
})

test('缺失真实故障动作时失败且不会伪通过', async () => {
  const { result, outDir, fake } = await runCase('missing-action', {}, config => {
    delete config.actions.breakWitness
  })
  try {
    assert(result.verdict === 'fail', '缺失动作仍判通过')
    assert(result.report.ok === false, '缺失动作报告 ok 仍为 true')
    assert(result.report.scenarios.some(s => s.id === 'witness_unavailable' && !s.passed), '见证场景未标记失败')
    const verification = verifyRealDrillBundle(outDir)
    assert(verification.integrityOk === true, `失败演练的证据包应完整可校验：${verification.problems.join('；')}`)
    assert(verification.verdict === 'fail', '失败演练被离线校验判通过')
  } finally {
    await fake.stop()
    rmSync(outDir, { recursive: true, force: true })
  }
})

test('角色采样出现双主时立即判定失败', async () => {
  const { result, outDir, fake } = await runCase('dual-primary', { dualPrimaryAfterRestoreWitness: true })
  try {
    assert(result.verdict === 'fail', '出现双主仍判通过')
    assert(result.monitor.dualPrimaryCount > 0, '未采样到双主')
    const dualCheck = result.report.scenarios.flatMap(s => s.checks).find(c => c.code === 'dual_primary_zero')
    assert(dualCheck && dualCheck.passed === false, 'dual_primary_zero 未标记失败')
    assert(result.report.ok === false, '双主报告 ok 仍为 true')
  } finally {
    await fake.stop()
    rmSync(outDir, { recursive: true, force: true })
  }
})

let failed = 0
for (const item of tests) {
  try {
    await item.fn()
    console.log(`ok - ${item.name}`)
  } catch (error) {
    failed++
    console.error(`not ok - ${item.name}: ${error.stack ?? error.message}`)
  }
}
if (failed) {
  console.error(`${failed}/${tests.length} failed`)
  process.exit(1)
}
console.log(`[ha-real-drill] ${tests.length}/${tests.length} 通过`)
