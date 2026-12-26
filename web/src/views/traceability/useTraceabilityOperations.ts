import { computed, nextTick, onBeforeUnmount, ref, watch, type Ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessageBox } from 'element-plus'
import { errorMessage } from '../../api/http'
import { traceabilityApi } from '../../api/traceability'
import type {
  TraceabilityAttempt,
  TraceabilityFailureKind,
  TraceabilityJob,
  TraceabilityManualRecord,
  TraceabilityPendingScan,
  TraceabilityRecord,
  TraceabilityRunKind
} from '../../api/traceability'
import { tr } from '../../i18n'
import { replaceQuery } from '../../composables/routeQuery'
import { traceabilityGateway, type TraceabilityGateway } from './traceability.gateway'
import {
  pendingSnOf,
  remainingTextOf,
  scanStateOf
} from './traceability.mapper'
import {
  createAttemptFilters,
  createManualRecordFilters,
  type AttemptFilterModel,
  type ManualRecordFilterModel
} from './traceability.types'

export interface TraceabilityOperationsOptions {
  tab: Ref<string>
  jobs: Ref<TraceabilityJob[]>
  pendingScans: Ref<TraceabilityPendingScan[]>
  loadPendingScans: () => Promise<void>
  refreshMeta: () => Promise<void>
  clock: Ref<number>
  gateway?: TraceabilityGateway
  focusScanInput?: () => void
}

export function useTraceabilityOperations(options: TraceabilityOperationsOptions) {
  const gateway = options.gateway ?? traceabilityGateway
  const route = useRoute()
  const router = useRouter()
  const initialAttemptTab = options.tab.value === 'attempts'
  let disposed = false

  // 手工补录列表
  const manualFilters = ref<ManualRecordFilterModel>(createManualRecordFilters())
  const manualRecords = ref<TraceabilityManualRecord[]>([])
  const manualTotal = ref(0)
  const manualPage = ref(1)
  const manualLoading = ref(false)
  const manualError = ref('')
  let manualVersion = 0

  async function loadManualRecords(nextPage = 1): Promise<void> {
    if (disposed || manualLoading.value) return
    const version = ++manualVersion
    const query = manualFilters.value
    manualLoading.value = true
    manualError.value = ''
    try {
      const result = await gateway.manualRecords({
        sn: query.sn.trim() || undefined,
        cycleNo: query.cycleNo.trim() || undefined,
        jobId: query.jobId,
        from: query.range?.[0]?.getTime(),
        to: query.range?.[1]?.getTime(),
        status: query.status || undefined,
        page: nextPage,
        pageSize: 50
      })
      if (disposed || version !== manualVersion) return
      manualRecords.value = result.items
      manualTotal.value = result.total
      manualPage.value = nextPage
    } catch (requestError) {
      if (!disposed && version === manualVersion) {
        manualError.value = errorMessage(requestError, tr('traceability.loadFailed'))
      }
    } finally {
      if (!disposed && version === manualVersion) manualLoading.value = false
    }
  }

  // 采集异常列表
  const attemptFilters = ref<AttemptFilterModel>(createAttemptFilters())
  if (initialAttemptTab) {
    if (typeof route.query.attemptSn === 'string') attemptFilters.value.sn = route.query.attemptSn
  }
  const attemptId = ref<string | undefined>(
    initialAttemptTab && typeof route.query.attemptId === 'string' ? route.query.attemptId : undefined
  )
  const attempts = ref<TraceabilityAttempt[]>([])
  const attemptTotal = ref(0)
  const attemptPage = ref(1)
  const attemptLoading = ref(false)
  const attemptError = ref('')
  let attemptVersion = 0
  let attemptInFlight: { key: string; promise: Promise<void> } | null = null
  const focusedAttempt = computed(() =>
    attemptId.value ? attempts.value.find(row => row.id === attemptId.value) : undefined)

  function loadAttempts(nextPage = 1): Promise<void> {
    if (disposed) return Promise.resolve()
    const filters = attemptFilters.value
    const params = {
      sn: filters.sn.trim() || undefined,
      cycleNo: filters.cycleNo.trim() || undefined,
      jobId: filters.jobId,
      kind: (filters.kind || undefined) as TraceabilityFailureKind | undefined,
      attemptId: attemptId.value,
      from: filters.range?.[0]?.getTime(),
      to: filters.range?.[1]?.getTime(),
      page: nextPage,
      pageSize: 50
    }
    const key = `${JSON.stringify(params)}`
    if (attemptInFlight?.key === key) return attemptInFlight.promise
    const version = ++attemptVersion
    attemptLoading.value = true
    attemptError.value = ''
    const promise = (async () => {
      try {
        const result = await gateway.attempts(params)
        if (disposed || version !== attemptVersion) return
        attempts.value = result.items
        attemptTotal.value = result.total
        attemptPage.value = nextPage
      } catch (requestError) {
        if (!disposed && version === attemptVersion) {
          attemptError.value = errorMessage(requestError, tr('traceability.loadFailed'))
        }
      } finally {
        if (!disposed && version === attemptVersion) attemptLoading.value = false
      }
    })()
    const entry = { key, promise }
    attemptInFlight = entry
    void promise.finally(() => {
      if (attemptInFlight === entry) attemptInFlight = null
    })
    return promise
  }

  function clearAttemptFocus(): void {
    attemptId.value = undefined
    attemptFilters.value = { ...attemptFilters.value, sn: '' }
    replaceQuery(router, route.query, { attemptId: undefined, attemptSn: undefined })
    void loadAttempts(1)
  }

  // 扫码绑定与任务状态
  const scanJobId = ref<number>()
  const scanSn = ref('')
  const scanCycleNo = ref('')
  const scanRunKind = ref<TraceabilityRunKind>('Normal')
  const scanOriginalRecordId = ref<number>()
  const originalChoices = ref<TraceabilityRecord[]>([])
  const scanning = ref(false)
  const actionError = ref('')
  let originalVersion = 0

  const scanJobs = computed(() =>
    options.jobs.value.filter(job => job.enabled && job.snSource !== 'Plc' && job.canScan))
  const selectedScanJob = computed(() =>
    scanJobs.value.find(job => job.id === scanJobId.value))
  const pendingSn = computed(() => pendingSnOf(selectedScanJob.value, options.clock.value))
  const scanState = computed(() => scanStateOf(selectedScanJob.value))
  const remainingText = computed(() =>
    remainingTextOf(selectedScanJob.value?.status.scanExpiresTs, pendingSn.value, options.clock.value))

  async function loadOriginalChoices(): Promise<void> {
    const sn = pendingSn.value || scanSn.value.trim()
    const version = ++originalVersion
    if (!sn) {
      originalChoices.value = []
      return
    }
    try {
      const result = await gateway.records({
        sn,
        jobId: selectedScanJob.value?.id,
        page: 1,
        pageSize: 50
      })
      if (!disposed && version === originalVersion) originalChoices.value = result.items
    } catch {
      if (!disposed && version === originalVersion) originalChoices.value = []
    }
  }

  async function bindScan(): Promise<void> {
    const job = selectedScanJob.value
    if (!job || job.snSource !== 'WebScan' || pendingSn.value || !scanSn.value.trim() || scanning.value) return
    scanning.value = true
    actionError.value = ''
    try {
      job.status = await traceabilityApi.scan(
        job.id,
        scanSn.value.trim(),
        scanRunKind.value,
        scanOriginalRecordId.value ?? null,
        scanCycleNo.value.trim() || null
      )
      scanSn.value = ''
      void options.loadPendingScans()
    } catch (requestError) {
      actionError.value = errorMessage(requestError, tr('traceability.scanFailed'))
    } finally {
      scanning.value = false
    }
  }

  async function clearScan(): Promise<void> {
    const job = selectedScanJob.value
    if (!job || scanning.value) return
    try {
      await ElMessageBox.confirm(
        tr('traceability.clearConfirm', [job.status.pendingSn ?? '']),
        tr('traceability.clearScan'),
        { type: 'warning', confirmButtonText: tr('traceability.clear'), cancelButtonText: tr('traceability.cancel') }
      )
    } catch {
      return
    }
    scanning.value = true
    actionError.value = ''
    try {
      await traceabilityApi.clear(job.id)
      await options.refreshMeta()
      await nextTick()
      options.focusScanInput?.()
    } catch (requestError) {
      actionError.value = errorMessage(requestError, tr('traceability.scanFailed'))
    } finally {
      scanning.value = false
    }
  }

  watch(scanRunKind, kind => {
    if (kind === 'Normal') scanOriginalRecordId.value = undefined
    else void loadOriginalChoices()
  })

  watch(options.tab, async name => {
    scanSn.value = ''
    scanCycleNo.value = ''
    actionError.value = ''
    attemptError.value = ''
    await nextTick()
    if (name === 'scan') {
      options.focusScanInput?.()
      void options.loadPendingScans()
    }
    if (name === 'attempts') void loadAttempts(1)
    if (name === 'manualRecords') void loadManualRecords(1)
  }, { immediate: initialAttemptTab })

  watch(scanJobs, available => {
    if (!available.some(job => job.id === scanJobId.value)) scanJobId.value = available[0]?.id
  })

  watch(scanJobId, async () => {
    scanSn.value = ''
    scanCycleNo.value = ''
    actionError.value = ''
    await nextTick()
    if (options.tab.value === 'scan') {
      options.focusScanInput?.()
      void options.loadPendingScans()
    }
  })

  watch(pendingSn, async (value, previous) => {
    if (!value && previous) {
      await nextTick()
      options.focusScanInput?.()
    }
  })

  function dispose(): void {
    disposed = true
    manualVersion++
    attemptVersion++
    originalVersion++
  }

  onBeforeUnmount(dispose)

  return {
    manualFilters,
    manualRecords,
    manualTotal,
    manualPage,
    manualLoading,
    manualError,
    loadManualRecords,
    attemptFilters,
    attemptId,
    focusedAttempt,
    attempts,
    attemptTotal,
    attemptPage,
    attemptLoading,
    attemptError,
    loadAttempts,
    clearAttemptFocus,
    scanJobId,
    scanSn,
    scanCycleNo,
    scanRunKind,
    scanOriginalRecordId,
    originalChoices,
    scanning,
    actionError,
    scanJobs,
    selectedScanJob,
    pendingSn,
    scanState,
    remainingText,
    bindScan,
    clearScan,
    loadOriginalChoices,
    dispose
  }
}
