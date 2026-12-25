import { createApp, h, nextTick, reactive, type App } from 'vue'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type {
  TraceabilityHistoryResponse,
  TraceabilityJob,
  TraceabilityRecord
} from '../../api/traceability'
import { createTraceabilityGateway, type TraceabilityGateway } from './traceability.gateway'
import { DEFAULT_RECORD_FILTERS, type RecordFilterModel } from './traceability.types'
import { useTraceabilityQuery } from './useTraceabilityQuery'

let app: App | null = null
let host: HTMLDivElement | null = null
let router: Router | null = null

const jobs: TraceabilityJob[] = []

function record(id: number, sn: string): TraceabilityRecord {
  return {
    id, jobId: 1, jobName: 'Job A', sn, capturedAt: '2026-10-01T08:00:00Z',
    sampledAt: null, acknowledged: true, outcome: 'Passed', values: []
  }
}

function history(sn: string): TraceabilityHistoryResponse {
  return {
    sn,
    binding: null,
    batch: {
      state: 'Unbound', reason: 'none', batchNumber: null, unitName: null,
      recipeName: null, recipeVersion: null, status: null,
      startedTs: null, endedTs: null
    },
    events: [],
    page: {
      hasMore: false, nextBeforeTs: null, nextBeforeType: null,
      nextBeforeEventKey: null, rangeStartTs: null, rangeEndTs: null, limit: 5
    },
    diagnosis: {
      state: 'NoScanReceived', reason: 'not captured', lastEventTs: null,
      lastEventTitle: null, lastEventDetail: null, jobId: null, jobName: null,
      suggestedArea: null, suggestedSignal: null, facts: []
    }
  }
}

async function flush(rounds = 8): Promise<void> {
  for (let index = 0; index < rounds; index++) {
    await Promise.resolve()
    await nextTick()
  }
}

async function mountQuery(
  gateway: TraceabilityGateway,
  initialUrl = '/traceability'
): Promise<ReturnType<typeof useTraceabilityQuery>> {
  let view!: ReturnType<typeof useTraceabilityQuery>
  router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/traceability', component: { render: () => null } }]
  })
  await router.push(initialUrl)
  await router.isReady()
  host = document.createElement('div')
  document.body.appendChild(host)
  app = createApp({
    setup() {
      view = useTraceabilityQuery({ jobs: () => jobs, gateway })
      return () => h('div')
    }
  })
  app.use(router)
  app.mount(host)
  await flush()
  return view
}

function unmount(): void {
  app?.unmount()
  app = null
  host?.remove()
  host = null
  router = null
}

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason?: unknown) => void
  const promise = new Promise<T>((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

beforeEach(() => {
  localStorage.clear()
})

afterEach(() => {
  unmount()
  localStorage.clear()
})

describe('useTraceabilityQuery', () => {
  it('loads route filters, keeps successful rows on failure, and labels the displayed query', async () => {
    const records = vi.fn()
      .mockResolvedValueOnce({ total: 1, items: [record(1, 'SN-ROUTE')] })
      .mockRejectedValueOnce(new Error('query down'))
    const gateway = createTraceabilityGateway({ records })
    const view = await mountQuery(gateway, '/traceability?sn=SN-ROUTE&outcome=Passed&page=2')

    const initialPage = view.applyRouteQuery()
    expect(initialPage).toBe(2)
    await view.query(initialPage)
    await flush()

    expect(view.filters.value.sn).toBe('SN-ROUTE')
    expect(view.filters.value.outcome).toBe('Passed')
    expect(view.records.value[0]?.sn).toBe('SN-ROUTE')
    expect(view.resultContext.value).toContain('SN-ROUTE')
    expect(view.resultContext.value).toContain('第 2 页')
    expect(router?.currentRoute.value.query.sn).toBe('SN-ROUTE')

    view.filters.value = { ...view.filters.value, sn: 'SN-FAILED' }
    expect(view.pendingConditions.value).toBe(true)
    await view.query(1)
    await flush()
    expect(view.error.value).toContain('query down')
    expect(view.records.value[0]?.sn).toBe('SN-ROUTE')
    expect(view.page.value).toBe(2)
    expect(view.resultContext.value).toContain('SN-ROUTE')
  })

  it('shares an identical in-flight query instead of requesting the same endpoint twice', async () => {
    const pending = deferred<{ total: number; items: TraceabilityRecord[] }>()
    const records = vi.fn(() => pending.promise)
    const gateway = createTraceabilityGateway({ records })
    const view = await mountQuery(gateway)
    view.filters.value = { ...DEFAULT_RECORD_FILTERS, sn: 'SN-SAME' }

    const first = view.query(1)
    const second = view.query(1)
    expect(second).toBe(first)
    expect(records).toHaveBeenCalledTimes(1)

    pending.resolve({ total: 1, items: [record(1, 'SN-SAME')] })
    await first
    await flush()
    expect(view.records.value[0]?.sn).toBe('SN-SAME')
  })

  it('ignores a late old response after newer filters have produced results', async () => {
    const oldRequest = deferred<{ total: number; items: TraceabilityRecord[] }>()
    const records = vi.fn((params: { sn?: string }) => {
      if (params.sn === 'OLD') return oldRequest.promise
      return Promise.resolve({ total: 1, items: [record(2, 'NEW-RESULT')] })
    })
    const gateway = createTraceabilityGateway({ records })
    const view = await mountQuery(gateway)

    view.filters.value = { ...DEFAULT_RECORD_FILTERS, sn: 'OLD' }
    const oldPromise = view.query(1)
    view.filters.value = { ...DEFAULT_RECORD_FILTERS, sn: 'NEW' }
    const newPromise = view.query(1)
    await newPromise
    await flush()
    expect(view.records.value[0]?.sn).toBe('NEW-RESULT')

    oldRequest.resolve({ total: 1, items: [record(1, 'STALE-RESULT')] })
    await oldPromise
    await flush()
    expect(view.records.value[0]?.sn).toBe('NEW-RESULT')
    expect(view.displayedQuery.value?.conditions.sn).toBe('NEW')
    expect(view.error.value).toBe('')
  })

  it('loads a diagnosis only for an empty exact-SN query and drops it after unmount', async () => {
    const records = vi.fn().mockResolvedValue({ total: 0, items: [] })
    const historyRequest = vi.fn().mockResolvedValue(history('SN-404'))
    const gateway = createTraceabilityGateway({ records, history: historyRequest })
    const view = await mountQuery(gateway)
    view.filters.value = reactive<RecordFilterModel>({ ...DEFAULT_RECORD_FILTERS, sn: 'SN-404' })

    await view.query(1)
    await flush()
    expect(historyRequest).toHaveBeenCalledTimes(1)
    expect(historyRequest).toHaveBeenCalledWith('SN-404', { limit: 5 })
    expect(view.diagnosis.value?.state).toBe('NoScanReceived')

    unmount()
    await flush()
    expect(view.loading.value).toBe(false)
    expect(view.diagnosis.value?.state).toBe('NoScanReceived')
  })
})
