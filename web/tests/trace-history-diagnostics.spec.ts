import { test, expect, type Page, type APIRequestContext } from './fixtures'

const jobs = [{ id: 601, name: '检测任务甲', enabled: false, canScan: false, canConfigure: false,
  snSource: 'WebScan', status: { state: 'Idle' }, fields: [] }]

interface MockEvent {
  eventKey: string; type: string; ts: number; title: string; detail: string | null; recordId: number | null
  attemptId: string | null; inspectionId: number | null; dispositionId: number | null; jobId: number; jobName: string
  outcome: string | null; runKind: string | null; failureKind: string | null; status: string | null; source: string | null
}
interface MockPage {
  hasMore: boolean; nextBeforeTs: number | null; nextBeforeType: string | null; nextBeforeEventKey: string | null
  rangeStartTs: number | null; rangeEndTs: number | null; limit: number
}

const evt = (key: string, ts: number, title: string, status: string | null = null, outcome: string | null = null): MockEvent => ({
  eventKey: key, type: 'capture', ts, title, detail: null, recordId: null, attemptId: null, inspectionId: null,
  dispositionId: null, jobId: 601, jobName: '检测任务甲', outcome, runKind: 'Normal', failureKind: null, status, source: null
})
const pageInfo = (events: MockEvent[], extra: Partial<MockPage> = {}): MockPage => ({
  hasMore: false, nextBeforeTs: null, nextBeforeType: null, nextBeforeEventKey: null,
  rangeStartTs: events.length ? events[0]!.ts : null, rangeEndTs: events.length ? events[events.length - 1]!.ts : null,
  limit: 100, ...extra
})
const baseDiagnosis = {
  state: 'NoScanReceived', reason: '', lastEventTs: null, lastEventTitle: null, lastEventDetail: null,
  jobId: null, jobName: null, suggestedArea: null, suggestedSignal: null, facts: [] as unknown[]
}
const history = (sn: string, events: MockEvent[], diagnosis: Record<string, unknown> = {}, page: Partial<MockPage> = {}) => ({
  sn, binding: null,
  batch: { state: 'Unbound', reason: 'SN 未绑定批次号', batchNumber: null, unitName: null, recipeName: null,
    recipeVersion: null, status: null, startedTs: null, endedTs: null },
  events, page: pageInfo(events, page), diagnosis: { ...baseDiagnosis, ...diagnosis }
})

async function login(page: Page, request: APIRequestContext): Promise<void> {
  const response = await request.post('/api/auth/login', { data: { userName: 'admin', password: 'admin123' } })
  expect(response.ok()).toBeTruthy()
  await page.addInitScript(({ token, user }) => {
    localStorage.setItem('scada_token', token); localStorage.setItem('scada_user', JSON.stringify(user))
  }, await response.json())
}
async function mockMeta(page: Page): Promise<void> {
  await page.route(url => url.pathname === '/api/traceability/jobs', route => route.fulfill({ json: jobs }))
  await page.route(url => url.pathname === '/api/devices' || url.pathname === '/api/tags', route => route.fulfill({ json: [] }))
}

test('diagnosis lists the historical capture and the later failure side by side', async ({ page, request }) => {
  await login(page, request); await mockMeta(page)
  await page.route(url => url.pathname === '/api/traceability/records', route => route.fulfill({ json: { total: 0, items: [] } }))
  await page.route(url => url.pathname.startsWith('/api/traceability/sn/') && url.pathname.endsWith('/history'), route => {
    const sn = decodeURIComponent(new URL(route.request().url()).pathname.split('/')[4]!)
    return route.fulfill({ json: history(sn, [], {
      state: 'CaptureFailed', reason: '采集失败：读点超时',
      facts: [
        { kind: 'capture', state: 'Acknowledged', jobName: 'A工位', ts: 1000, title: '采集记录', detail: '结果 Passed', outcome: 'Passed' },
        { kind: 'captureFailure', state: 'Failed', jobName: 'B工位', ts: 2000, title: '采集异常', detail: '读点超时', outcome: null }
      ]
    }) })
  })
  await page.goto('/traceability')
  await page.locator('[data-test="trace-sn-query"]').fill('SN-SPLIT')
  await page.locator('[data-test="trace-query"]').click()
  await expect(page.locator('[data-test="trace-diagnosis"]')).toContainText('采集失败')
  const facts = page.locator('[data-test="trace-diagnosis-facts"]')
  await expect(facts).toContainText('已入库')
  await expect(facts).toContainText('A工位')
  await expect(facts).toContainText('采集失败')
  await expect(facts).toContainText('B工位')
})

test('history timeline shows capture status and quality outcome as separate tags', async ({ page, request }) => {
  await login(page, request); await mockMeta(page)
  const record = { id: 1, sn: 'SN-FAIL', jobId: 601, jobName: '检测任务甲', capturedAt: '2026-10-01T08:00:00Z',
    acknowledged: true, outcome: 'Failed', values: [] }
  await page.route(url => url.pathname === '/api/traceability/records', route => route.fulfill({ json: { total: 1, items: [record] } }))
  await page.route(url => url.pathname.startsWith('/api/traceability/sn/') && url.pathname.endsWith('/history'), route =>
    route.fulfill({ json: history('SN-FAIL', [evt('record:1', 1000, '检测任务甲', 'Acknowledged', 'Failed')]) }))
  await page.goto('/traceability')
  await page.locator('[data-test="trace-sn-history"]').first().click()
  await expect(page.locator('[data-test="trace-history-capture-status"]')).toHaveText('已入库')
  await expect(page.locator('[data-test="trace-history-outcome"]')).toHaveText('不合格')
})

test('a late history response or a failed new SN cannot replace the drawer content', async ({ page, request }) => {
  await login(page, request); await mockMeta(page)
  const oldRecord = { id: 1, sn: 'SN-OLD', jobId: 601, jobName: '检测任务甲', capturedAt: '2026-10-01T08:00:00Z',
    acknowledged: true, outcome: 'Passed', values: [] }
  const newRecord = { ...oldRecord, id: 2, sn: 'SN-NEW' }
  await page.route(url => url.pathname === '/api/traceability/records', route => {
    const sn = new URL(route.request().url()).searchParams.get('sn')
    const items = sn === 'SN-OLD' ? [oldRecord] : sn === 'SN-NEW' ? [newRecord] : [oldRecord, newRecord]
    return route.fulfill({ json: { total: items.length, items } })
  })
  let releaseOld!: () => void
  const oldPending = new Promise<void>(resolve => { releaseOld = resolve })
  await page.route(url => url.pathname.startsWith('/api/traceability/sn/') && url.pathname.endsWith('/history'), async route => {
    const sn = decodeURIComponent(new URL(route.request().url()).pathname.split('/')[4]!)
    if (sn === 'SN-OLD') {
      await oldPending
      return route.fulfill({ json: history('SN-OLD', [evt('record:1', 1000, 'OLD-EVENT', 'Acknowledged', 'Passed')]) })
    }
    if (sn === 'SN-NEW') return route.fulfill({ status: 500, json: { message: '新 SN 履历不可用' } })
    return route.fulfill({ json: history(sn, []) })
  })
  await page.goto('/traceability')
  await page.locator('[data-test="trace-sn-history"]').filter({ hasText: 'SN-OLD' }).click()
  await page.keyboard.press('Escape')
  await expect(page.locator('[data-test="trace-history-drawer"]')).toBeHidden()
  await page.locator('[data-test="trace-sn-history"]').filter({ hasText: 'SN-NEW' }).click()
  await expect(page.locator('[data-test="trace-history-drawer"]')).toContainText('SN-NEW')
  await expect(page.locator('[data-test="trace-history-error"]')).toContainText('SN-NEW 履历加载失败')
  releaseOld()
  await page.waitForTimeout(300)
  await expect(page.locator('[data-test="trace-history-error"]')).toContainText('SN-NEW 履历加载失败')
  await expect(page.locator('[data-test="trace-history-drawer"]')).not.toContainText('OLD-EVENT')
})

test('history loads earlier events with the stable cursor and shows the displayed range', async ({ page, request }) => {
  await login(page, request); await mockMeta(page)
  const record = { id: 1, sn: 'SN-PAGE', jobId: 601, jobName: '检测任务甲', capturedAt: '2026-10-01T08:00:00Z',
    acknowledged: true, outcome: 'Passed', values: [] }
  await page.route(url => url.pathname === '/api/traceability/records', route => route.fulfill({ json: { total: 1, items: [record] } }))
  const queries: URLSearchParams[] = []
  await page.route(url => url.pathname.startsWith('/api/traceability/sn/') && url.pathname.endsWith('/history'), route => {
    const params = new URL(route.request().url()).searchParams
    queries.push(params)
    if (!params.has('beforeTs')) {
      return route.fulfill({ json: history('SN-PAGE', [evt('record:3', 300, '近端事件', 'Acknowledged', 'Passed'), evt('record:4', 400, '最新事件', 'Acknowledged', 'Passed')], {}, {
        hasMore: true, nextBeforeTs: 200, nextBeforeType: 'capture', nextBeforeEventKey: 'record:2'
      }) })
    }
    return route.fulfill({ json: history('SN-PAGE', [evt('record:1', 100, '首检事件', 'Acknowledged', 'Passed')]) })
  })
  await page.goto('/traceability')
  await page.locator('[data-test="trace-sn-history"]').first().click()
  await expect(page.locator('[data-test="trace-history-range"]')).toContainText('当前展示范围')
  await page.locator('[data-test="trace-history-load-older"]').click()
  await expect(page.locator('[data-test="trace-history-drawer"]')).toContainText('首检事件')
  expect(queries.at(-1)?.get('beforeTs')).toBe('200')
  expect(queries.at(-1)?.get('beforeType')).toBe('capture')
  expect(queries.at(-1)?.get('beforeEventKey')).toBe('record:2')
  await expect(page.locator('[data-test="trace-history-complete"]')).toBeVisible()
})

test('capture exception deep link filters by attempt id, including a missing SN', async ({ page, request }) => {
  await login(page, request); await mockMeta(page)
  const attemptId = '11111111-1111-1111-1111-111111111111'
  const queries: URLSearchParams[] = []
  await page.route(url => url.pathname === '/api/traceability/attempts', route => {
    const params = new URL(route.request().url()).searchParams
    queries.push(params)
    const items = params.get('attemptId') === attemptId ? [{
      id: attemptId, jobId: 601, jobName: 'A工位', areaId: 1, deviceId: null, sn: null,
      startedAt: '2026-10-01T08:00:00Z', closedAt: null, reply: 0, acknowledged: false,
      failureKind: 'MissingSn', awaitingPlc: true, duplicateOfRecordId: null, windowDays: null, error: '缺少 SN'
    }] : []
    return route.fulfill({ json: { total: items.length, page: 1, pageSize: 50, items } })
  })
  await page.goto(`/traceability?tab=attempts&attemptId=${attemptId}`)
  await expect(page.locator('[data-test="trace-attempt-focus"]')).toContainText('11111111')
  await expect(page.locator('[data-test="trace-attempts"]')).toContainText('缺少 SN')
  expect(queries.at(-1)?.get('attemptId')).toBe(attemptId)
})