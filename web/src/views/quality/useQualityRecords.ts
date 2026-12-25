import { onBeforeUnmount, ref } from 'vue'
import {
  areaApi,
  deviceApi,
  processUnitApi,
  productionProductApi,
  qualityApi,
  tagApi
} from '../../api'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import type {
  Area,
  Device,
  ProcessUnitItem,
  ProductionProductItem,
  QualityDefectCode,
  QualityDispositionState,
  QualityInspection,
  QualityResult,
  Tag
} from '../../types'

export function useQualityRecords() {
  const areas = ref<Area[]>([])
  const devices = ref<Device[]>([])
  const tags = ref<Tag[]>([])
  const products = ref<ProductionProductItem[]>([])
  const units = ref<ProcessUnitItem[]>([])
  const defectCodes = ref<QualityDefectCode[]>([])
  const records = ref<QualityInspection[]>([])

  const recordLoading = ref(false)
  const defectLoading = ref(false)
  const recordError = ref('')
  const defectError = ref('')
  const catalogError = ref('')

  const recordSearch = ref('')
  const recordResult = ref<QualityResult | ''>('')
  const recordDefectCodeId = ref<number | null>(null)
  const recordAreaId = ref<number | null>(null)
  const recordProductId = ref<number | null>(null)
  const recordBatchNo = ref('')
  const recordDeviceId = ref<number | null>(null)
  const recordProcessUnitId = ref<number | null>(null)
  const recordDispositionStatus = ref<QualityDispositionState | ''>('')
  const recordDispositionOpen = ref(false)
  const recordDispositionOverdue = ref(false)
  const recordAllTime = ref(false)
  const recordRange = ref<[Date, Date]>([new Date(Date.now() - 7 * 24 * 3600_000), new Date()])
  const recordPage = ref(1)
  const recordPageSize = 50
  const recordTotal = ref(0)
  const includeDeleted = ref(false)
  const defectEnabledOnly = ref(false)

  let recordsSeq = 0
  let disposed = false

  async function loadCatalogs(): Promise<void> {
    try {
      const [areaList, deviceList, tagList, productList, unitList] = await Promise.all([
        areaApi.list(),
        deviceApi.list(),
        tagApi.list(),
        productionProductApi.list(),
        processUnitApi.list()
      ])
      if (disposed) return
      areas.value = areaList
      devices.value = deviceList
      tags.value = tagList
      products.value = productList
      units.value = unitList
      catalogError.value = ''
    } catch (error) {
      if (!disposed) catalogError.value = errorMessage(error, tr('quality.loadFailed'))
    }
  }

  async function loadDefectCodes(): Promise<void> {
    defectLoading.value = true
    try {
      const list = await qualityApi.defectCodes({ enabled: defectEnabledOnly.value || undefined })
      if (disposed) return
      defectCodes.value = list
      defectError.value = ''
    } catch (error) {
      if (!disposed) defectError.value = errorMessage(error, tr('quality.loadFailed'))
    } finally {
      if (!disposed) defectLoading.value = false
    }
  }

  async function loadRecords(): Promise<void> {
    if (disposed) return
    const seq = ++recordsSeq
    recordLoading.value = true
    try {
      const from = recordRange.value?.[0]?.getTime()
      const to = recordRange.value?.[1]?.getTime()
      const page = await qualityApi.inspections({
        search: recordSearch.value.trim() || undefined,
        result: recordResult.value || undefined,
        defectCodeId: recordDefectCodeId.value ?? undefined,
        areaId: recordAreaId.value ?? undefined,
        productId: recordProductId.value ?? undefined,
        batchNo: recordBatchNo.value.trim() || undefined,
        deviceId: recordDeviceId.value ?? undefined,
        processUnitId: recordProcessUnitId.value ?? undefined,
        dispositionStatus: recordDispositionStatus.value || undefined,
        dispositionOpen: recordDispositionOpen.value || undefined,
        dispositionOverdue: recordDispositionOverdue.value || undefined,
        allTime: recordAllTime.value || undefined,
        from,
        to,
        page: recordPage.value,
        pageSize: recordPageSize,
        includeDeleted: includeDeleted.value || undefined
      })
      if (disposed || seq !== recordsSeq) return
      records.value = page.items
      recordTotal.value = page.total
      recordError.value = ''
    } catch (error) {
      if (!disposed && seq === recordsSeq) {
        recordError.value = errorMessage(error, tr('quality.loadFailed'))
      }
    } finally {
      if (!disposed && seq === recordsSeq) recordLoading.value = false
    }
  }

  function queryRecords(): void {
    recordPage.value = 1
    void loadRecords()
  }

  function onRecordStatusChange(): void {
    recordDispositionOpen.value = false
    recordDispositionOverdue.value = false
    recordAllTime.value = false
    queryRecords()
  }

  function onRecordRangeChange(): void {
    recordAllTime.value = false
    queryRecords()
  }

  function clearOpenFilter(): void {
    recordDispositionOpen.value = false
    queryRecords()
  }

  function clearOverdueFilter(): void {
    recordDispositionOverdue.value = false
    queryRecords()
  }

  function clearAllTimeFilter(): void {
    recordAllTime.value = false
    queryRecords()
  }

  onBeforeUnmount(() => {
    disposed = true
    recordsSeq++
  })

  return {
    areas,
    devices,
    tags,
    products,
    units,
    defectCodes,
    records,
    recordLoading,
    defectLoading,
    recordError,
    defectError,
    catalogError,
    recordSearch,
    recordResult,
    recordDefectCodeId,
    recordAreaId,
    recordProductId,
    recordBatchNo,
    recordDeviceId,
    recordProcessUnitId,
    recordDispositionStatus,
    recordDispositionOpen,
    recordDispositionOverdue,
    recordAllTime,
    recordRange,
    recordPage,
    recordPageSize,
    recordTotal,
    includeDeleted,
    defectEnabledOnly,
    loadCatalogs,
    loadDefectCodes,
    loadRecords,
    queryRecords,
    onRecordStatusChange,
    onRecordRangeChange,
    clearOpenFilter,
    clearOverdueFilter,
    clearAllTimeFilter
  }
}
