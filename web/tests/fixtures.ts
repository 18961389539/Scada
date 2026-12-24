import { expect, test as base, type APIRequestContext, type Locator, type Page } from '@playwright/test'
import { execFileSync, fork } from 'node:child_process'
import { once } from 'node:events'
import { readFileSync } from 'node:fs'
import { createServer } from 'node:net'
import { resolve } from 'node:path'
import { OPC_PORT, SERVER_PORT, SERVER_URL } from './ports'

export * from '@playwright/test'

// 只有真正连接 OPC 模拟器的用例才拉起模拟器，其余用例省掉一段启动/关闭开销。
function needsOpcSimulator(specFile: string): boolean {
  try { return /18583|opc\.tcp|OPC_ENDPOINT/i.test(readFileSync(specFile, 'utf8')) } catch { return false }
}

// 串行用例复用同一 worker 端口：必须等上一服务真正释放监听，避免偶发 EADDRINUSE 被误报成功能失败。
async function canBindLoopback(port: number): Promise<boolean> {
  return new Promise<boolean>(resolve => {
    const probe = createServer()
    probe.once('error', () => resolve(false))
    probe.listen({ port, host: '127.0.0.1', exclusive: true }, () => probe.close(() => resolve(true)))
  })
}

async function waitForPortFree(port: number): Promise<void> {
  const deadline = Date.now() + 30_000
  while (Date.now() < deadline) {
    if (await canBindLoopback(port)) return
    await new Promise(resolve => setTimeout(resolve, 250))
  }
  throw new Error(`Test port ${port} did not become available`)
}

export const test = base.extend<{ isolatedServer: void }>({
  // 本机静音（scada_sound=off，很多用例为免出声这样设）时，每次整页加载都会弹「报警声当前为静音」确认框，
  // 遮罩挡住后续所有点击。它与被测流程无关，出现就按「保持静音」关掉。
  page: async ({ page }, use) => {
    const muteConfirm = page.locator('.el-message-box').filter({ hasText: /报警声当前为静音|Alarm sound is muted/ })
    await page.addLocatorHandler(muteConfirm, async box => {
      await box.getByRole('button', { name: /^(已知悉，保持静音|Keep muted)$/ }).click()
    })
    await use(page)
  },
  isolatedServer: [async ({}, use, testInfo) => {
    if (process.env.PW_BASE_URL && process.env.PW_BASE_URL !== SERVER_URL) {
      throw new Error('PW_BASE_URL must match the isolated worker server URL.')
    }
    await waitForPortFree(SERVER_PORT)
    const args = ['tests/start-server.mjs', `--server-port=${SERVER_PORT}`, `--opc-port=${OPC_PORT}`, ...(needsOpcSimulator(testInfo.file) ? ['--opc'] : []), ...(process.env.PW_PUSH_INTERVAL_MS ? [`--push-interval-ms=${process.env.PW_PUSH_INTERVAL_MS}`] : [])]
    const child = fork(resolve(args[0]), args.slice(1), { silent: true })
    let output = ''
    const maxOutput = 512 * 1024
    const collect = (data: Buffer) => { output = (output + data.toString()).slice(-maxOutput) }
    child.stdout?.on('data', collect)
    child.stderr?.on('data', collect)
    const exited = once(child, 'exit')
    let ready = false
    try {
      await new Promise<void>((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error(`Test server startup timed out:\n${output}`)), 120000)
        child.once('error', error => { clearTimeout(timer); reject(error) })
        child.once('exit', code => { clearTimeout(timer); reject(new Error(`Test server exited (${code}):\n${output}`)) })
        child.on('message', message => {
          if (message === 'ready') { clearTimeout(timer); ready = true; resolve() }
        })
      })
      await use()
    } finally {
      if (child.connected) child.send('stop')
      let forcedStop = false
      const timer = setTimeout(() => {
        forcedStop = true
        if (process.platform === 'win32' && child.pid) {
          execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { windowsHide: true })
        } else child.kill('SIGKILL')
      }, 20000)
      let code: number | null
      try { [code] = await exited } finally { clearTimeout(timer) }
      if (code !== 0 || forcedStop) output += `\n[isolatedServer] exitCode=${code} forcedStop=${forcedStop}\n`
      const failed = !ready || testInfo.status !== testInfo.expectedStatus
      if (failed) {
        await testInfo.attach('isolated-server.log', { body: output, contentType: 'text/plain' })
      }
      // 测试正文/取消/启动失败时不要用清理错误覆盖原始失败原因；仅测试成功但服务清理异常时显式报错。
      if ((forcedStop || code !== 0) && !failed) throw new Error(`Test server cleanup failed (${code}):\n${output}`)
    }
  }, { auto: true, timeout: 180000 }]
})

// 每个 worker 的端口不同，baseURL 必须在 fixtures 里覆盖（config 在 runner 进程解析，拿不到 worker 索引）。
test.use({ baseURL: SERVER_URL })

// 应用启动先取协议目录，空数组会触发整页「协议目录加载失败」阻断，组态页什么都看不到。
// 用 page.route('**/api/**') 全量兜底的用例，注册兜底之后调用 mockProtocolCatalog（后注册的路由优先）。
export const MOCK_PROTOCOL_CATALOG = [{
  value: 'ModbusTcp', label: 'Modbus TCP', defaultPort: 502, hostPort: true, credentials: false,
  fields: [], addressPlaceholder: '40001'
}]
export async function mockProtocolCatalog(page: Page): Promise<void> {
  await page.route(url => url.pathname === '/api/protocols', route => route.fulfill({ json: MOCK_PROTOCOL_CATALOG }))
}

export async function revealConsoleControl(page: Page, testId: string): Promise<Locator> {
  const control = page.locator(`[data-test="${testId}"]`)
  if (await control.isVisible()) return control
  await page.locator('[data-test="console-more"]').click()
  await expect(control).toBeVisible()
  return control
}

// 共享登录助手：返回完整登录结果并附带 Authorization 头，覆盖各用例对 token/user/headers 的取用。
export async function loginApi(request: APIRequestContext, userName = 'admin', password = 'admin123') {
  const response = await request.post(`${SERVER_URL}/api/auth/login`, { data: { userName, password } })
  expect(response.ok(), await response.text()).toBeTruthy()
  const result = await response.json()
  return { ...result, headers: { Authorization: `Bearer ${result.token}` } }
}

// 共享会话注入：在下一次导航前把令牌/用户写入 localStorage（addInitScript 时序）。
export async function applySession(page: Page, session: { token: string; user: unknown }): Promise<void> {
  await page.addInitScript((data) => {
    localStorage.setItem('scada_token', data.token)
    localStorage.setItem('scada_user', JSON.stringify(data.user))
  }, session)
}
