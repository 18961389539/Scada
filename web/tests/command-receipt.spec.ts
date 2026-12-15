import { test, expect, applySession, loginApi, type APIRequestContext } from './fixtures'

type Auth = Awaited<ReturnType<typeof loginApi>>

async function createCommandScreen(request: APIRequestContext, auth: Auth, suffix: string) {
  const device = await (await request.post('/api/devices', {
    headers: auth.headers,
    data: { name: `回执设备-${suffix}`, protocol: 'ModbusTcp', host: '127.0.0.1', port: 1502, stationNumber: 1, byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 1000, enabled: false, areaId: 1 }
  })).json()
  const tag = await (await request.post('/api/tags', {
    headers: auth.headers,
    data: { deviceId: device.id, name: `回执测点-${suffix}`, area: 'HoldingRegister', address: 10, dataType: 'UInt16', scale: 1, offset: 0, writable: true, archiveMode: 'None', deadband: 0, archivePeriodSec: 60 }
  })).json()
  const screen = await (await request.post('/api/screens', { headers: auth.headers, data: { name: `回执画面-${suffix}` } })).json()
  const document = {
    schemaVersion: 1, width: 800, height: 600, background: '#101b2d',
    nodes: [{
      id: 'cmd', type: 'button', x: 40, y: 40, width: 160, height: 60, rotation: 0, text: '执行',
      color: '#7394b8', activeColor: '#34d399', unit: '', decimals: 1, min: 0, max: 100, activeThreshold: 0.5,
      tagId: tag.id, action: { type: 'command', tagId: tag.id, screenId: null, value: 1 }
    }]
  }
  const saved = await (await request.put(`/api/screens/${screen.id}`, {
    headers: auth.headers,
    data: { name: `回执画面-${suffix}`, revision: screen.revision, document }
  })).json()
  expect((await request.post(`/api/screens/${screen.id}/publish`, { headers: auth.headers, data: { revision: saved.revision } })).ok()).toBeTruthy()
  return { device, tag, screen }
}

async function prepare(page: Parameters<typeof applySession>[0], auth: Auth, deviceId: number, screenId: number) {
  await applySession(page, auth)
  await page.route(url => url.pathname === '/api/devices', route => route.fulfill({
    json: [{ id: deviceId, name: '回执设备', areaId: 1, protocol: 'ModbusTcp', enabled: true, gatewayId: 1 }]
  }))
  await page.route('**/api/control/check', route => route.fulfill({
    json: { tagId: 0, tagName: '回执测点', current: 0, refusals: [], requireConfirm: false, dualApproval: false, limitMin: null, limitMax: null, maxStep: null, feedback: null, mode: 'Remote', lockouts: [] }
  }))
  await page.goto(`/screens/${screenId}`)
  await expect(page.locator('[data-node-id="cmd"]')).toBeVisible()
}

test('画面命令明确拒绝时显示拒绝，不显示结果未知', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const created = await createCommandScreen(request, auth, suffix)
  await prepare(page, auth, created.device.id, created.screen.id)
  await page.route(url => url.pathname === `/api/screens/${created.screen.id}/actions/cmd`, route => route.fulfill({
    json: { success: false, message: '超出量程', readBack: null, outcome: 'NotSent', refusals: ['超出量程'] }
  }))

  await page.locator('[data-node-id="cmd"]').click()

  const feedback = page.locator('[data-node-id="cmd"] [data-test="node-command-feedback"]')
  await expect(feedback).toHaveAttribute('data-feedback-state', 'rejected')
  await expect(feedback).toContainText('明确拒绝')
  await expect(feedback).not.toContainText('结果未知')
})

test('画面命令响应丢失时保留编号并可在稍后查到已确认', async ({ page, request }) => {
  const auth = await loginApi(request)
  const suffix = `${Date.now()}`
  const created = await createCommandScreen(request, auth, suffix)
  await prepare(page, auth, created.device.id, created.screen.id)
  let posts = 0, gets = 0
  await page.route(url => url.pathname === `/api/screens/${created.screen.id}/actions/cmd`, route => {
    if (route.request().method() !== 'POST') return route.continue()
    posts += 1
    return route.abort('failed')
  })
  await page.route(url => url.pathname.startsWith('/api/commands/'), route => {
    gets += 1
    const requested = new URL(route.request().url())
    return route.fulfill({
      json: {
        id: requested.pathname.split('/').pop(), gatewayId: 1, deviceId: created.device.id, tagId: created.tag.id, value: 1,
        state: 'Confirmed', createdTs: Date.now(), expiresTs: Date.now() + 60_000, completedTs: Date.now(),
        result: { outcome: 'Confirmed', message: '写入及回读成功', readBack: 1 }
      }
    })
  })

  await page.locator('[data-node-id="cmd"]').click()

  const feedback = page.locator('[data-node-id="cmd"] [data-test="node-command-feedback"]')
  await expect(feedback).toHaveAttribute('data-feedback-state', 'unknown')
  await expect(feedback).toContainText('结果未知')
  await expect(page.locator('[data-test="command-outcome"]')).toContainText('现场确认')
  expect(posts).toBe(1)
  expect(gets).toBeGreaterThan(0)
})