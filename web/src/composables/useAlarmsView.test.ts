import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApp, h, nextTick, reactive } from 'vue'
import type { AlarmEvent, AuthUser, Tag } from '../types'
import { useAlarmsView } from './useAlarmsView'

const mocks = vi.hoisted(() => ({
  auth: { user: null as AuthUser | null },
  route: { name: 'alarms', query: {} as Record<string, unknown> },
  router: { replace: vi.fn(async () => {}) },
  queryPage: vi.fn(),
  summary: vi.fn(),
  ack: vi.fn(),
  note: vi.fn(),
  timeline: vi.fn(),
  shelves: vi.fn(),
  shelve: vi.fn(),
  unshelve: vi.fn(),
  devices: vi.fn(),
  tags: vi.fn(),
  annList: vi.fn(),
  annSilence: vi.fn(),
  screenList: vi.fn(),
  screenGet: vi.fn(),
  confirm: vi.fn(),
  prompt: vi.fn(),
  alert: vi.fn(),
  success: vi.fn(),
  registerShortcuts: vi.fn(() => () => {}),
  onHubEvent: vi.fn(() => () => {}),
  onHubReconnected: vi.fn((..._args: unknown[]) => () => {}),
  hubState: () => ({ value: 'connected' }),
  onHubStateChange: (listener: (next: string) => void) => { listener('connected'); return () => {} }
}))

vi.mock('../api', () => ({
  alarmApi: {
    queryPage: mocks.queryPage,
    summary: mocks.summary,
    ack: mocks.ack,
    note: mocks.note,
    timeline: mocks.timeline
  },
  deviceApi: { list: mocks.devices },
  ruleApi: { shelves: mocks.shelves, shelve: mocks.shelve, unshelve: mocks.unshelve },
  tagApi: { list: mocks.tags }
}))
vi.mock('../api/annunciators', () => ({
  annunciatorApi: { list: mocks.annList, silence: mocks.annSilence }
}))
vi.mock('../api/screens', () => ({
  screenApi: { list: mocks.screenList, get: mocks.screenGet }
}))
vi.mock('../api/http', () => ({
  errorMessage: (error: unknown, fallback?: string) => fallback ?? (error instanceof Error ? error.message : String(error))
}))
vi.mock('../stores/auth', () => ({ useAuthStore: () => mocks.auth }))
vi.mock('../realtime/hub', () => ({
  onHubEvent: mocks.onHubEvent,
  onHubReconnected: mocks.onHubReconnected,
  hubState: mocks.hubState,
  onHubStateChange: mocks.onHubStateChange
}))
vi.mock('../shortcuts/registry', () => ({
  registerShortcuts: mocks.registerShortcuts,
  openShortcutHelp: vi.fn()
}))
vi.mock('../ui/overlay', () => ({ modalOpen: () => false }))
vi.mock('./usePolling', () => ({ usePolling: vi.fn() }))
vi.mock('./useNowTicker', () => ({ useNowTicker: () => ({ now: { value: Date.now() } }) }))
vi.mock('vue-router', () => ({
  useRoute: () => reactive(mocks.route),
  useRouter: () => mocks.router
}))
vi.mock('element-plus', () => ({
  ElMessage: { success: mocks.success, warning: vi.fn(), error: vi.fn() },
  ElMessageBox: { confirm: mocks.confirm, prompt: mocks.prompt, alert: mocks.alert }
}))

function alarm(id: number, overrides: Partial<AlarmEvent> = {}): AlarmEvent {
  return {
    id,
    tagId: 11,
    deviceId: 7,
    ruleId: 5,
    level: 'Warning',
    value: 90,
    startTs: 1000,
    endTs: null,
    ackUser: null,
    ackTs: null,
    message: `Alarm ${id}`,
    ...overrides
  }
}

async function flush(times = 12): Promise<void> {
  for (let index = 0; index < times; index++) {
    await Promise.resolve()
    await nextTick()
  }
}

async function mountView() {
  let view!: ReturnType<typeof useAlarmsView>
  const host = document.createElement('div')
  document.body.appendChild(host)
  const app = createApp({
    setup() {
      view = useAlarmsView()
      return () => h('div')
    }
  })
  app.mount(host)
  await flush()
  return {
    view,
    unmount: () => {
      app.unmount()
      host.remove()
    }
  }
}

beforeEach(() => {
  localStorage.clear()
  mocks.auth.user = { id: 2, userName: 'operator', displayName: 'Operator', role: 'Operator' }
  reactive(mocks.route).query = {}
  mocks.queryPage.mockReset().mockResolvedValue({ items: [], total: 0, capped: false })
  mocks.summary.mockReset().mockResolvedValue({
    active: 0, unack: 0, critical: 0, warning: 0, info: 0, shelved: 0, suppressed: 0
  })
  mocks.ack.mockReset().mockResolvedValue(undefined)
  mocks.note.mockReset().mockResolvedValue(undefined)
  mocks.timeline.mockReset().mockResolvedValue({ alarm: alarm(1), entries: [] })
  mocks.shelves.mockReset().mockResolvedValue([])
  mocks.shelve.mockReset().mockResolvedValue(undefined)
  mocks.unshelve.mockReset().mockResolvedValue(undefined)
  mocks.devices.mockReset().mockResolvedValue([])
  mocks.tags.mockReset().mockResolvedValue([])
  mocks.annList.mockReset().mockResolvedValue([])
  mocks.annSilence.mockReset().mockResolvedValue({ silenceUntilTs: null })
  mocks.screenList.mockReset().mockResolvedValue([])
  mocks.screenGet.mockReset().mockResolvedValue({ document: { nodes: [] } })
  mocks.confirm.mockReset().mockResolvedValue('confirm')
  mocks.prompt.mockReset().mockResolvedValue({ value: 'handled' })
  mocks.alert.mockReset().mockResolvedValue('confirm')
  mocks.success.mockReset()
  mocks.router.replace.mockReset().mockResolvedValue(undefined)
})

afterEach(() => {
  vi.useRealTimers()
  localStorage.clear()
  document.body.innerHTML = ''
})

describe('useAlarmsView', () => {
  it('queries active alarms with live pagination by default', async () => {
    const { view, unmount } = await mountView()

    expect(view.stateFilter.value).toBe('active')
    expect(mocks.queryPage).toHaveBeenCalledTimes(1)
    expect(mocks.queryPage).toHaveBeenCalledWith(expect.objectContaining({
      live: true,
      state: 'active',
      priorityFirst: true,
      offset: 0,
      limit: 100
    }))
    unmount()
  })

  it('returns from history to the live unacknowledged list when opening the bell link', async () => {
    const route = reactive(mocks.route)
    route.query = { tab: 'history', level: 'Critical' }
    const { view, unmount } = await mountView()
    expect(view.tab.value).toBe('history')
    mocks.queryPage.mockClear()
    mocks.router.replace.mockClear()

    route.query = { state: 'unack' }
    await flush()

    expect(view.tab.value).toBe('live')
    expect(view.levelFilter.value).toBe('')
    expect(view.stateFilter.value).toBe('unack')
    expect(mocks.queryPage).toHaveBeenLastCalledWith(expect.objectContaining({ live: true, state: 'unack' }))
    expect(mocks.router.replace).not.toHaveBeenCalled()
    unmount()
  })

  it('uses the server result when an alarm recovers before acknowledgement', async () => {
    const { view, unmount } = await mountView()
    mocks.ack.mockResolvedValue({ success: true, alarm: alarm(1, { endTs: 2000 }) })

    view.openAck(alarm(1))
    await view.submitAck()

    expect(mocks.success).toHaveBeenCalledWith('已确认，报警已恢复')
    unmount()
  })

  it('reloads immediately for level filters and writes the filter to the URL', async () => {
    const { view, unmount } = await mountView()
    mocks.queryPage.mockClear()
    mocks.router.replace.mockClear()

    view.levelFilter.value = 'Critical'
    await flush()

    expect(mocks.queryPage).toHaveBeenCalledTimes(1)
    expect(mocks.queryPage).toHaveBeenCalledWith(expect.objectContaining({ level: 'Critical', offset: 0 }))
    expect(mocks.router.replace).toHaveBeenCalledWith({ query: expect.objectContaining({ level: 'Critical' }) })
    unmount()
  })

  it('debounces keyword input for 250ms without duplicate requests', async () => {
    vi.useFakeTimers()
    const { view, unmount } = await mountView()
    mocks.queryPage.mockClear()

    view.keyword.value = 'pump'
    await nextTick()
    expect(mocks.queryPage).not.toHaveBeenCalled()

    await vi.advanceTimersByTimeAsync(250)
    await flush()
    expect(mocks.queryPage).toHaveBeenCalledTimes(1)
    expect(mocks.queryPage).toHaveBeenCalledWith(expect.objectContaining({ keyword: 'pump', offset: 0 }))
    unmount()
  })

  it('falls back to the default page size when the remembered value is not offered', async () => {
    localStorage.setItem('scada_last_:alarms-live-page-size', '123')
    const first = await mountView()
    expect(first.view.livePageSize.value).toBe(100)
    first.unmount()
    localStorage.clear()

    localStorage.setItem('scada_last_:alarms-live-page-size', '200')
    const second = await mountView()
    expect(second.view.livePageSize.value).toBe(200)
    second.unmount()
  })

  it('returns to page one, remembers the page size and reloads with it', async () => {
    const { view, unmount } = await mountView()
    mocks.queryPage.mockClear()

    view.onLiveSizeChange(200)
    await flush()

    expect(view.livePageSize.value).toBe(200)
    expect(localStorage.getItem('scada_last_:alarms-live-page-size')).toBe('200')
    expect(mocks.queryPage).toHaveBeenCalledWith(expect.objectContaining({ offset: 0, limit: 200 }))
    unmount()
  })

  it('skips acknowledged rows, records failures and keeps them for retry', async () => {
    const { view, unmount } = await mountView()
    const rows = [alarm(1), alarm(2, { ackTs: 5 }), alarm(3)]
    view.alarms.value = rows
    view.selected.value = rows
    mocks.queryPage.mockResolvedValue({ items: rows, total: rows.length, capped: false })
    mocks.ack.mockImplementation(async (id: number) => {
      if (id === 3) throw new Error('device offline')
    })

    await view.batchAck()

    expect(mocks.ack).toHaveBeenCalledTimes(2)
    expect(mocks.ack).toHaveBeenCalledWith(1, '')
    expect(mocks.ack).toHaveBeenCalledWith(3, '')
    expect(view.batchOutcome.value?.ok).toBe(1)
    expect(view.batchOutcome.value?.failedIds).toEqual([3])
    expect(view.batchOutcome.value?.skipped).toBe(0)
    expect(view.retryRows.value.map(row => row.id)).toEqual([3])
    unmount()
  })

  it('reports confirmed counts by active/recovered state and keeps rejected ids retryable', async () => {
    const { view, unmount } = await mountView()
    const rows = [alarm(1), alarm(2), alarm(3)]
    view.alarms.value = rows
    view.selected.value = rows
    mocks.queryPage.mockResolvedValue({ items: rows, total: rows.length, capped: false })
    mocks.ack.mockImplementation(async (id: number) => {
      if (id === 2) return { success: true, alarm: alarm(2, { ackTs: 10, endTs: 20 }) }
      if (id === 3) throw new Error('server rejected')
      return { success: true, alarm: alarm(1, { ackTs: 10 }) }
    })

    await view.batchAck()

    expect(view.batchOutcome.value?.ok).toBe(2)
    expect(view.batchOutcome.value?.active).toBe(1)
    expect(view.batchOutcome.value?.recovered).toBe(1)
    expect(view.batchOutcome.value?.failedIds).toEqual([3])
    expect(view.batchOutcome.value?.timeouts).toEqual([])
    unmount()
  })

  it('pauses acknowledge-and-next when refresh fails and resumes after the list loads', async () => {
    const { view, unmount } = await mountView()
    const rows = [alarm(1), alarm(2)]
    view.alarms.value = rows
    mocks.queryPage.mockRejectedValueOnce(new Error('refresh failed'))
    view.openAck(rows[0])
    await view.submitAck(true)

    expect(view.ackDialog.visible).toBe(false)
    expect(view.ackPaused.value).toMatchObject({ alarmId: 1, receipt: expect.stringContaining('已确认') })
    expect(view.loadError.value).toBeTruthy()

    mocks.queryPage.mockResolvedValue({ items: [rows[1]], total: 1, capped: false })
    await view.resumePausedAck()

    expect(view.ackPaused.value).toBeNull()
    expect(view.ackDialog.visible).toBe(true)
    expect(view.ackDialog.alarm?.id).toBe(2)
    unmount()
  })

  it('opens the ack dialog with keyboard A only for unacknowledged alarms', async () => {
    const { view, unmount } = await mountView()
    view.alarms.value = [alarm(1), alarm(2, { ackTs: 5 })]

    view.focusedId.value = 2
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }))
    expect(view.ackDialog.visible).toBe(false)

    view.focusedId.value = 1
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }))
    expect(view.ackDialog.visible).toBe(true)
    unmount()
  })

  it('leaves a pending update notice on reconnect when the history tab is open', async () => {
    const { view, unmount } = await mountView()
    view.tab.value = 'history'
    const handler = mocks.onHubReconnected.mock.calls.at(-1)?.[0] as (() => void) | undefined
    expect(handler).toEqual(expect.any(Function))
    handler?.()
    expect(view.pendingNotice.value).toBe('update')
    expect(view.tab.value).toBe('history')
    await view.applyPendingPush()
    expect(view.tab.value).toBe('live')
    expect(view.pendingNotice.value).toBe('')
    unmount()
  })

  it('shows units for numeric alarms and raw 0/1 for boolean alarms', async () => {
    const { view, unmount } = await mountView()
    view.sourceTags.value = new Map([
      [11, { id: 11, deviceId: 7, dataType: 'Bool', unit: '℃' } as unknown as Tag],
      [12, { id: 12, deviceId: 7, dataType: 'Float32', unit: 'kPa' } as unknown as Tag]
    ])

    expect(view.alarmValueText(alarm(1, { tagId: 11, value: 1 }))).toBe('1')
    expect(view.alarmValueText(alarm(2, { tagId: 12, value: 500 }))).toBe('500.00 kPa')
    unmount()
  })

  it('restores history page/size from the URL and keeps them in the URL when paging', async () => {
    const route = reactive(mocks.route)
    route.query = { tab: 'history', hpage: '3', hsize: '200', from: '1000', to: '2000' }
    mocks.queryPage.mockResolvedValue({ items: [alarm(1)], total: 1000, capped: false })
    const { view, unmount } = await mountView()

    expect(view.historyPage.value).toBe(3)
    expect(view.historyPageSize.value).toBe(200)
    expect(mocks.queryPage).toHaveBeenCalledWith(expect.objectContaining({ from: 1000, to: 2000, offset: 400, limit: 200 }))

    mocks.router.replace.mockClear()
    mocks.queryPage.mockClear()
    view.onHistoryPageChange(2)
    await flush()

    expect(mocks.queryPage).toHaveBeenCalledWith(expect.objectContaining({ offset: 200, limit: 200 }))
    expect(mocks.router.replace).toHaveBeenCalledWith({ query: expect.objectContaining({ hpage: '2', hsize: '200', tab: 'history' }) })
    unmount()
  })

  it('keeps rows and marks the page stale when a refresh fails; 403 without data is forbidden', async () => {
    const { view, unmount } = await mountView()
    mocks.queryPage.mockResolvedValueOnce({ items: [alarm(1)], total: 1, capped: false })
    await view.reload()
    await flush()
    expect(view.pagePresence.value).toBe('ready')

    mocks.queryPage.mockRejectedValueOnce({ response: { status: 503 } })
    await view.reload()
    await flush()
    expect(view.alarms.value).toHaveLength(1)
    expect(view.pagePresence.value).toBe('stale')
    expect(view.pageIssues.value.some(issue => issue.test === 'alarms-load-error' && issue.level === 'error')).toBe(true)
    unmount()

    mocks.queryPage.mockRejectedValue({ response: { status: 403 } })
    const denied = await mountView()
    expect(denied.view.alarms.value).toHaveLength(0)
    expect(denied.view.pagePresence.value).toBe('forbidden')
    denied.unmount()
  })

  it('exposes background refresh without clearing rows or blocking the list', async () => {
    const { view, unmount } = await mountView()
    mocks.queryPage.mockResolvedValueOnce({ items: [alarm(1)], total: 1, capped: false })
    await view.reload()
    await flush()

    let finish!: (value: unknown) => void
    mocks.queryPage.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
    const refresh = view.backgroundRefresh()
    await flush()

    expect(view.loading.value).toBe(false)
    expect(view.alarms.value).toHaveLength(1)
    expect(view.pagePresence.value).toBe('refreshing')
    expect(view.pageIssues.value.some(issue => issue.test === 'alarms-refreshing' && issue.level === 'info')).toBe(true)

    finish({ items: [alarm(1)], total: 1, capped: false })
    await refresh
    await flush()
    expect(view.pagePresence.value).toBe('ready')
    expect(view.pageIssues.value.some(issue => issue.test === 'alarms-refreshing')).toBe(false)
    unmount()
  })
})
