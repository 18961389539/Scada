import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { createQuerySync, queryNumber, queryRange, replaceQuery } from '../../composables/routeQuery'
import { tr } from '../../i18n'
import { errorMessage } from '../../api/http'
import type {
  TraceabilityDiagnosis,
  TraceabilityJob,
  TraceabilityOutcome,
  TraceabilityRecord
} from '../../api/traceability'
import { traceabilityGateway, type TraceabilityGateway } from './traceability.gateway'
import {
  buildResultContext,
  diagnosisTitleFor,
  diagnosisToneFor,
  outcomeLabel
} from './traceability.mapper'
import {
  DEFAULT_RECORD_FILTERS,
  OUTCOMES,
  type DisplayedQuery,
  type RecordConditions,
  type RecordFilterModel
} from './traceability.types'

export interface TraceabilityQueryOptions {
  jobs: () => TraceabilityJob[]
  gateway?: TraceabilityGateway
}

export function recordConditionsOf(filters: RecordFilterModel): RecordConditions {
  return {
    sn: filters.sn.trim() || undefined,
    cycleNo: filters.cycleNo.trim() || undefined,
    jobId: filters.jobId,
    from: filters.range?.[0]?.getTime(),
    to: filters.range?.[1]?.getTime(),
    outcome: filters.outcome || undefined,
    repeatedOnly: filters.repeatedOnly || undefined
  }
}

export function useTraceabilityQuery(options: TraceabilityQueryOptions) {
  const gateway = options.gateway ?? traceabilityGateway
  const route = useRoute()
  const router = useRouter()
  const querySync = createQuerySync(() => route.query, ['sn', 'cycleNo', 'jobId', 'outcome', 'from', 'to', 'page'])

  const filters = ref<RecordFilterModel>({ ...DEFAULT_RECORD_FILTERS })
  const records = ref<TraceabilityRecord[]>([])
  const total = ref(0)
  const page = ref(1)
  const loading = ref(false)
  const error = ref('')
  const diagnosis = ref<TraceabilityDiagnosis | null>(null)
  const displayedQuery = ref<DisplayedQuery | null>(null)
  let queryVersion = 0
  let disposed = false
  let inFlight: { key: string; promise: Promise<void> } | null = null

  const currentConditions = computed<RecordConditions>(() => recordConditionsOf(filters.value))
  const conditionKey = computed(() => JSON.stringify(currentConditions.value))
  const pendingConditions = computed(() =>
    !!displayedQuery.value && displayedQuery.value.key !== conditionKey.value)
  const diagnosisTone = computed(() => diagnosisToneFor(diagnosis.value?.state))
  const diagnosisTitle = computed(() => diagnosisTitleFor(diagnosis.value?.state))
  const resultContext = computed(() => buildResultContext(displayedQuery.value, page.value, total.value))

  // 草稿条件一旦变化，正在返回的旧查询不能再覆盖界面；用户重新点击查询时用新序号发起请求。
  watch(conditionKey, () => {
    queryVersion++
    inFlight = null
    loading.value = false
    error.value = ''
    diagnosis.value = null
  }, { flush: 'sync' })

  async function loadDiagnosis(sn: string, version: number): Promise<void> {
    try {
      const result = await gateway.history(sn, { limit: 5 })
      if (disposed || version !== queryVersion) return
      diagnosis.value = result.diagnosis
    } catch {
      if (disposed || version !== queryVersion) return
      diagnosis.value = null
    }
  }

  function syncRouteQuery(conditions: RecordConditions, nextPage: number): void {
    const patch = {
      sn: conditions.sn,
      cycleNo: conditions.cycleNo,
      jobId: conditions.jobId,
      outcome: conditions.outcome,
      from: conditions.from,
      to: conditions.to,
      page: nextPage > 1 ? nextPage : undefined
    }
    querySync.note(route.query, patch)
    replaceQuery(router, route.query, patch)
  }

  function queryRecords(conditions: RecordConditions, nextPage: number): Promise<void> {
    if (disposed) return Promise.resolve()
    const key = `${JSON.stringify(conditions)}|${nextPage}`
    if (inFlight?.key === key) return inFlight.promise

    const version = ++queryVersion
    const conditionKeyValue = JSON.stringify(conditions)
    const jobName = conditions.jobId == null
      ? tr('traceability.allJobs')
      : options.jobs().find(job => job.id === conditions.jobId)?.name ?? `#${conditions.jobId}`
    loading.value = true
    error.value = ''
    diagnosis.value = null

    const promise = (async () => {
      try {
        const result = await gateway.records({ ...conditions, page: nextPage, pageSize: 50 })
        if (disposed || version !== queryVersion) return
        records.value = result.items
        total.value = result.total
        page.value = nextPage
        displayedQuery.value = { conditions, key: conditionKeyValue, jobName, generatedAt: Date.now() }
        if (!result.items.length && conditions.sn) void loadDiagnosis(conditions.sn, version)
        syncRouteQuery(conditions, nextPage)
      } catch (requestError) {
        if (!disposed && version === queryVersion) {
          error.value = errorMessage(requestError, tr('traceability.queryFailed'))
        }
      } finally {
        if (!disposed && version === queryVersion) loading.value = false
      }
    })()

    const entry = { key, promise }
    inFlight = entry
    void promise.finally(() => {
      if (inFlight === entry) inFlight = null
    })
    return promise
  }

  function query(nextPage = 1): Promise<void> {
    if (disposed) return Promise.resolve()
    const conditions = { ...currentConditions.value }
    if (filters.value.range && (
      !Number.isFinite(conditions.from) || !Number.isFinite(conditions.to) || conditions.from! > conditions.to!
    )) {
      error.value = tr('traceQueryReview.invalidRange')
      return Promise.resolve()
    }
    return queryRecords(conditions, nextPage)
  }

  function changePage(nextPage: number): void {
    if (loading.value || pendingConditions.value || !displayedQuery.value || nextPage === page.value) return
    void queryRecords({ ...displayedQuery.value.conditions }, nextPage)
  }

  function applyRouteQuery(): number {
    const q = route.query
    const outcome = typeof q.outcome === 'string' && OUTCOMES.includes(q.outcome as TraceabilityOutcome)
      ? q.outcome as TraceabilityOutcome
      : ''
    filters.value = {
      sn: typeof q.sn === 'string' ? q.sn : '',
      cycleNo: typeof q.cycleNo === 'string' ? q.cycleNo : '',
      jobId: queryNumber(q.jobId),
      range: queryRange(q),
      outcome,
      repeatedOnly: filters.value.repeatedOnly
    }
    return Math.max(1, Math.trunc(queryNumber(q.page) ?? 1))
  }

  watch(() => route.fullPath, () => {
    if (!querySync.changed()) return
    void query(applyRouteQuery())
  })

  function dispose(): void {
    disposed = true
    queryVersion++
    inFlight = null
    loading.value = false
  }

  onBeforeUnmount(dispose)

  return {
    filters,
    records,
    total,
    page,
    loading,
    error,
    diagnosis,
    displayedQuery,
    pendingConditions,
    diagnosisTone,
    diagnosisTitle,
    resultContext,
    outcomes: OUTCOMES,
    outcomeLabel,
    query,
    queryRecords,
    changePage,
    applyRouteQuery,
    dispose
  }
}
