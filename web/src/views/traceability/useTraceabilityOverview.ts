import { onBeforeUnmount, ref } from 'vue'
import { errorMessage } from '../../api/http'
import type { TraceabilityLotAffectedProducts, TraceabilityProductOverview } from '../../api/traceability'
import { tr } from '../../i18n'
import { traceabilityGateway, type TraceabilityGateway } from './traceability.gateway'

export interface TraceabilityOverviewOptions {
  gateway?: TraceabilityGateway
}

export function useTraceabilityOverview(options: TraceabilityOverviewOptions = {}) {
  const gateway = options.gateway ?? traceabilityGateway
  const overviewSn = ref('')
  const overview = ref<TraceabilityProductOverview | null>(null)
  const overviewLoading = ref(false)
  const overviewError = ref('')
  const lotQuery = ref('')
  const lotLoading = ref(false)
  const lotError = ref('')
  const lotSearched = ref(false)
  const lotPage = ref(1)
  const lotResult = ref<TraceabilityLotAffectedProducts | null>(null)
  let overviewVersion = 0
  let lotVersion = 0
  let disposed = false

  async function loadOverview(value?: string, force = false): Promise<void> {
    if (disposed) return
    const sn = (value ?? overviewSn.value).trim()
    if (!sn) return
    overviewSn.value = sn
    const version = ++overviewVersion
    overviewLoading.value = true
    overviewError.value = ''
    try {
      const result = await gateway.overview(sn, undefined, force)
      if (disposed || version !== overviewVersion) return
      overview.value = result
    } catch (requestError) {
      if (disposed || version !== overviewVersion) return
      overview.value = null
      overviewError.value = errorMessage(requestError, tr('traceability.overviewFailed'))
    } finally {
      if (!disposed && version === overviewVersion) overviewLoading.value = false
    }
  }

  async function searchLot(nextPage = 1): Promise<void> {
    if (disposed) return
    const lotNo = lotQuery.value.trim()
    if (!lotNo || lotLoading.value) return
    const version = ++lotVersion
    lotLoading.value = true
    lotError.value = ''
    lotSearched.value = true
    try {
      const result = await gateway.lotProducts(lotNo, { page: nextPage, pageSize: 20 })
      if (disposed || version !== lotVersion) return
      lotResult.value = result
      lotPage.value = nextPage
    } catch (requestError) {
      if (disposed || version !== lotVersion) return
      lotResult.value = null
      const status = (requestError as { response?: { status?: number } })?.response?.status
      lotError.value = status === 404
        ? tr('traceability.lotNotFound')
        : errorMessage(requestError, tr('traceability.lotSearchFailed'))
    } finally {
      if (!disposed && version === lotVersion) lotLoading.value = false
    }
  }

  function dispose(): void {
    disposed = true
    overviewVersion++
    lotVersion++
  }

  onBeforeUnmount(dispose)

  return {
    overviewSn,
    overview,
    overviewLoading,
    overviewError,
    lotQuery,
    lotLoading,
    lotError,
    lotSearched,
    lotPage,
    lotResult,
    loadOverview,
    searchLot,
    dispose
  }
}
