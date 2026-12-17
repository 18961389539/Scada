import { createServer, type Socket } from 'node:net'
import { test, expect, type APIRequestContext, type Page } from './fixtures'

async function plcSimulator() {
  const registers = new Uint16Array(256)
  const sockets = new Set<Socket>()
  const writes: number[] = []
  const server = createServer(socket => {
    sockets.add(socket)
    socket.on('close', () => sockets.delete(socket))
    socket.on('error', () => {})
    let buffered = Buffer.alloc(0)
    socket.on('data', chunk => {
      buffered = Buffer.concat([buffered, chunk])
      while (buffered.length >= 7 && buffered.length >= 6 + buffered.readUInt16BE(4)) {
        const length = 6 + buffered.readUInt16BE(4)
        const frame = buffered.subarray(0, length)
        buffered = buffered.subarray(length)
        const command = frame[7], address = frame.readUInt16BE(8)
        let payload: Buffer
        if (command === 3 || command === 4) {
          const count = frame.readUInt16BE(10)
          payload = Buffer.alloc(2 + count * 2); payload[0] = command; payload[1] = count * 2
          for (let index = 0; index < count; index++) payload.writeUInt16BE(registers[address + index] ?? 0, 2 + index * 2)
        } else if (command === 6) {
          registers[address] = frame.readUInt16BE(10)
          if (address === 100) writes.push(registers[address]!)
          payload = Buffer.from(frame.subarray(7, 12))
        } else if (command === 16) {
          const count = frame.readUInt16BE(10)
          for (let index = 0; index < count; index++) registers[address + index] = frame.readUInt16BE(13 + index * 2)
          if (address === 100) writes.push(registers[address]!)
          payload = Buffer.from(frame.subarray(7, 12))
        } else { payload = Buffer.from([command! | 128, 1]) }
        const response = Buffer.alloc(7 + payload.length)
        frame.copy(response, 0, 0, 7); response.writeUInt16BE(payload.length + 1, 4); payload.copy(response, 7)
        socket.write(response)
      }
    })
  })
  await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve))
  const address = server.address()
  if (!address || typeof address === 'string') throw new Error('No simulator port')
  return { registers, writes, port: address.port, close: async () => { for (const socket of sockets) socket.destroy(); await new Promise<void>(resolve => server.close(() => resolve())) } }
}

async function setup(request: APIRequestContext, page: Page, port: number) {
  const authResponse = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(authResponse.ok()).toBeTruthy()
  const auth = await authResponse.json()
  const headers = { Authorization: `Bearer ${auth.token}` }
  const post = async (url: string, data: unknown) => {
    const response = await request.post(url, { headers, data })
    expect(response.ok(), await response.text()).toBeTruthy()
    return response.json()
  }
  const device = await post('/api/devices', { name: `Trace-Evidence-${port}`, protocol: 'ModbusTcp', host: '127.0.0.1', port,
    stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 100, timeoutMs: 1000, enabled: true })
  const point = (name: string, address: number, writable = false) => post('/api/tags', { deviceId: device.id, name,
    area: 'HoldingRegister', address, dataType: 'UInt16', scale: 1, offset: 0, writable, archiveMode: 'None', deadband: 0, archivePeriodSec: 600 })
  const trigger = await point('D100', 100, true), current = await point('Current', 110), voltage = await point('Voltage', 111)
  await expect.poll(async () => {
    const result = await request.get(`/api/realtime?tagIds=${trigger.id}`, { headers })
    const values = await result.json(); return values[0]?.quality
  }, { timeout: 15000 }).toBe('Good')
  await page.addInitScript(({ token, user }) => { localStorage.setItem('scada_token', token); localStorage.setItem('scada_user', JSON.stringify(user)) }, auth)
  return { headers, device, trigger, current, voltage, post }
}

async function select(page: Page, selector: string, name: string) {
  const control = page.locator(`[data-test="${selector}"]`)
  await control.click()
  const listId = await control.getByRole('combobox').getAttribute('aria-controls')
  const option = page.locator(`[id="${listId}"]`).getByRole('option', { name: new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`) })
  await option.click()
  await expect(option).not.toBeVisible()
}

test('duplicate attempt is visible in capture exceptions and history opens', async ({ page, request }, testInfo) => {
  test.setTimeout(120000)
  const plc = await plcSimulator()
  try {
    plc.registers[110] = 12; plc.registers[111] = 220
    const fixture = await setup(request, page, plc.port)
    const job = await fixture.post('/api/traceability/jobs', {
      name: `Evidence-${plc.port}`, enabled: true, triggerTagId: fixture.trigger.id, snSource: 'WebScan',
      snFormat: 'Numeric', snTagIds: [], fields: [{ name: 'Current', tagId: fixture.current.id }, { name: 'Voltage', tagId: fixture.voltage.id }],
      scanExpirySeconds: 300, duplicateCheckEnabled: true, duplicateCheckWindowDays: 10
    })
    const sn = `EVID-${Date.now()}`
    await fixture.post(`/api/traceability/jobs/${job.id}/scan`, { sn })
    plc.registers[100] = 1
    await expect.poll(() => plc.registers[100], { timeout: 15000 }).toBe(2)
    await fixture.post(`/api/traceability/jobs/${job.id}/scan`, { sn })
    plc.registers[100] = 1
    await expect.poll(() => plc.registers[100], { timeout: 15000 }).toBe(3)
    await page.goto('/traceability')
    await page.getByRole('tab', { name: '采集异常', exact: true }).click()
    await page.locator('[data-test="trace-attempt-sn"]').fill(sn)
    await page.locator('[data-test="trace-attempt-query"]').click()
    await expect(page.locator('[data-test="trace-attempts"]')).toContainText('重码拦截')
    await expect(page.locator('[data-test="trace-attempts"]')).toContainText(sn)
    await expect(page.locator('[data-test="trace-attempts"]')).not.toContainText('产品不合格')
    await page.getByRole('tab', { name: '追溯查询', exact: true }).click()
    await page.locator('[data-test="trace-sn-query"]').fill(sn)
    await page.locator('[data-test="trace-query"]').click()
    await page.locator('[data-test="trace-sn-history"]').first().click()
    await expect(page.locator('[data-test="trace-history-drawer"]')).toBeVisible()
    await expect(page.locator('[data-test="trace-history-drawer"]')).toContainText('采集')
    await page.keyboard.press('Escape')
    await expect(page.locator('[data-test="trace-history-drawer"]')).toBeHidden()
    await page.locator('[data-test="trace-add-manual"]').click()
    await page.locator('[data-test="trace-manual-sn"]').fill(sn)
    await select(page, 'trace-manual-job', `Evidence-${plc.port}`)
    await page.locator('[data-test="trace-manual-reason"]').fill('现场仪表故障后补录')
    await page.locator('[data-test="trace-manual-field-name"]').fill('Current')
    await select(page, 'trace-manual-field-tag', 'Current')
    await page.locator('[data-test="trace-manual-field-value"] input').fill('12.3')
    await page.locator('[data-test="trace-manual-save"]').click()
    await expect(page.locator('[data-test="trace-manual-dialog"]')).toBeHidden()
    await expect(page.locator('[data-test="trace-history-drawer"]')).toContainText('人工补录')
    const manual = await (await request.get(`/api/traceability/manual-records?sn=${sn}`, { headers: fixture.headers })).json()
    expect(manual.total).toBe(1)
    expect(manual.items[0].reason).toBe('现场仪表故障后补录')
    await page.screenshot({ path: testInfo.outputPath('trace-evidence-desktop.png') })
  } finally { await plc.close() }
})