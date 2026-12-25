import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { qualityApi } from '../../api'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import type {
  QualityInspection,
  QualityInspectionContext,
  QualityMatchStatus,
  QualitySnCandidate,
  QualitySnTrace
} from '../../types'
import { candidateKey } from './quality.mapper'

export interface QualityScanTarget {
  sn: string
  batchNo: string
  product: string
  productId: number | null
  areaId: number | null
  deviceId: number | null
  processUnitId: number | null
  snBindingId: number | null
  matchSource: QualityInspection['matchSource']
}

export interface QualitySnLookupOptions {
  inspectionForm: QualityScanTarget
  loadStandard: () => unknown
  setDialogError: (message: string) => void
}

export function useQualitySnLookup(options: QualitySnLookupOptions) {
  const router = useRouter()
  const scanValue = ref('')
  const scanStatus = ref<QualityMatchStatus | ''>('')
  const scanCandidates = ref<QualitySnCandidate[]>([])
  const selectedCandidateId = ref('')
  const scanAttempted = ref(false)
  const manualConfirmed = ref(false)
  const scanCandidate = computed(() =>
    scanCandidates.value.find(item => candidateKey(item) === selectedCandidateId.value) ?? null)
  const scanStatusText = computed(() => scanStatus.value === 'Unique'
    ? tr('quality.scanUnique', [scanCandidate.value?.batchNo ?? '', scanCandidate.value?.product ?? ''])
    : tr('quality.scanNone'))

  const contextOpen = ref(false)
  const contextLoading = ref(false)
  const contextError = ref('')
  const context = ref<QualityInspectionContext | null>(null)

  async function openContext(row: QualityInspection): Promise<void> {
    contextOpen.value = true
    contextLoading.value = true
    contextError.value = ''
    context.value = null
    try {
      context.value = await qualityApi.context(row.id)
    } catch (error) {
      contextError.value = errorMessage(error, tr('quality.loadFailed'))
    } finally {
      contextLoading.value = false
    }
  }

  function openContextTrend(): void {
    const value = context.value
    if (!value?.trendTagId) return
    void router.push({
      path: '/trends',
      query: { tagId: String(value.trendTagId), from: String(value.trendFrom), to: String(value.trendTo) }
    })
  }

  const traceOpen = ref(false)
  const traceLoading = ref(false)
  const traceError = ref('')
  const trace = ref<QualitySnTrace | null>(null)

  async function openTrace(sn: string): Promise<void> {
    traceOpen.value = true
    traceLoading.value = true
    traceError.value = ''
    trace.value = null
    try {
      trace.value = await qualityApi.snTrace(sn)
    } catch (error) {
      traceError.value = errorMessage(error, tr('quality.traceLoadFailed'))
    } finally {
      traceLoading.value = false
    }
  }

  function applyCandidate(candidate: QualitySnCandidate): void {
    options.inspectionForm.sn = candidate.sn
    options.inspectionForm.batchNo = candidate.batchNo
    options.inspectionForm.product = candidate.product
    options.inspectionForm.productId = candidate.productId
    options.inspectionForm.areaId = candidate.areaId
    options.inspectionForm.deviceId = candidate.deviceId
    options.inspectionForm.processUnitId = candidate.processUnitId
    options.inspectionForm.snBindingId = candidate.bindingId
    options.inspectionForm.matchSource = candidate.bindingId ? 'Scan' : 'ScanFallback'
    if (candidate.productId && candidate.processUnitId) void options.loadStandard()
  }

  async function lookupSn(): Promise<void> {
    const sn = scanValue.value.trim()
    if (!sn) return
    scanAttempted.value = true
    try {
      const result = await qualityApi.snMatch(sn)
      scanStatus.value = result.status
      scanCandidates.value = result.candidates
      selectedCandidateId.value = result.candidates.length === 1 ? candidateKey(result.candidates[0]!) : ''
      if (result.status === 'Unique' && result.candidates[0]) applyCandidate(result.candidates[0])
      else {
        options.inspectionForm.sn = sn
        options.inspectionForm.snBindingId = null
        options.inspectionForm.matchSource = 'Manual'
      }
    } catch (error) {
      options.setDialogError(errorMessage(error, tr('quality.loadFailed')))
    }
  }

  function chooseCandidate(row: QualitySnCandidate | null): void {
    if (!row) return
    selectedCandidateId.value = candidateKey(row)
    applyCandidate(row)
  }

  return {
    scanValue,
    scanStatus,
    scanCandidates,
    selectedCandidateId,
    scanAttempted,
    manualConfirmed,
    scanCandidate,
    scanStatusText,
    contextOpen,
    contextLoading,
    contextError,
    context,
    openContext,
    openContextTrend,
    traceOpen,
    traceLoading,
    traceError,
    trace,
    openTrace,
    applyCandidate,
    lookupSn,
    chooseCandidate
  }
}
