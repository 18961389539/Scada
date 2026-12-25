import { reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { qualityApi } from '../../api'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import type { QualitySnBinding, QualitySnBindingInput } from '../../types'

export interface QualityBindingsOptions {
  defaultAreaId: () => number | null
}

export function useQualityBindings(options: QualityBindingsOptions) {
  const bindings = ref<QualitySnBinding[]>([])
  const bindingLoading = ref(false)
  const bindingSaving = ref(false)
  const importing = ref(false)
  const bindingError = ref('')
  const bindingDialog = ref(false)
  const bindingRow = ref<QualitySnBinding | null>(null)
  const bindingSearch = ref('')
  const bindingAreaId = ref<number | null>(null)
  const bindingActiveOnly = ref(false)
  const importVisible = ref(false)
  const importCsv = ref('')
  const importResult = ref('')
  const bindingForm = reactive({
    id: 0,
    sn: '',
    batchNo: '',
    product: '',
    productId: null as number | null,
    areaId: null as number | null,
    deviceId: null as number | null,
    processUnitId: null as number | null,
    active: true,
    source: 'Manual'
  })

  async function loadBindings(): Promise<void> {
    bindingLoading.value = true
    try {
      bindings.value = await qualityApi.snBindings({
        search: bindingSearch.value.trim() || undefined,
        areaId: bindingAreaId.value ?? undefined,
        active: bindingActiveOnly.value || undefined
      })
      bindingError.value = ''
    } catch (error) {
      bindingError.value = errorMessage(error, tr('quality.loadFailed'))
    } finally {
      bindingLoading.value = false
    }
  }

  function openBinding(row?: QualitySnBinding): void {
    bindingRow.value = row ?? null
    bindingForm.id = row?.id ?? 0
    bindingForm.sn = row?.sn ?? ''
    bindingForm.batchNo = row?.batchNo ?? ''
    bindingForm.product = row?.product ?? ''
    bindingForm.productId = row?.productId ?? null
    bindingForm.areaId = row?.areaId ?? options.defaultAreaId()
    bindingForm.deviceId = row?.deviceId ?? null
    bindingForm.processUnitId = row?.processUnitId ?? null
    bindingForm.active = row?.active ?? true
    bindingForm.source = row?.source ?? 'Manual'
    bindingError.value = ''
    bindingDialog.value = true
  }

  async function saveBinding(): Promise<void> {
    if (!bindingForm.sn.trim() || !bindingForm.areaId) {
      bindingError.value = tr('quality.sn')
      return
    }
    bindingSaving.value = true
    bindingError.value = ''
    try {
      const input: QualitySnBindingInput = {
        sn: bindingForm.sn.trim(),
        batchNo: bindingForm.batchNo.trim(),
        product: bindingForm.product.trim(),
        productId: bindingForm.productId,
        areaId: bindingForm.areaId,
        deviceId: bindingForm.deviceId,
        processUnitId: bindingForm.processUnitId,
        active: bindingForm.active,
        source: bindingForm.source
      }
      if (bindingForm.id) await qualityApi.updateSnBinding(bindingForm.id, input)
      else await qualityApi.createSnBinding(input)
      bindingDialog.value = false
      await loadBindings()
      ElMessage.success(tr('quality.saved'))
    } catch (error) {
      bindingError.value = errorMessage(error, tr('quality.saveFailed'))
    } finally {
      bindingSaving.value = false
    }
  }

  async function removeBinding(row: QualitySnBinding): Promise<void> {
    try {
      await ElMessageBox.confirm(
        tr('quality.confirmDeleteBinding', [row.sn]),
        tr('quality.delete'),
        { type: 'warning' }
      )
      await qualityApi.removeSnBinding(row.id)
      await loadBindings()
      ElMessage.success(tr('quality.deleted'))
    } catch (error) {
      if (error !== 'cancel' && error !== 'close') {
        bindingError.value = errorMessage(error, tr('quality.deleteFailed'))
      }
    }
  }

  async function submitImport(): Promise<void> {
    if (!importCsv.value.trim()) {
      bindingError.value = tr('quality.importNoData')
      return
    }
    importing.value = true
    bindingError.value = ''
    importResult.value = ''
    try {
      const result = await qualityApi.importSnBindings(importCsv.value)
      importResult.value = tr('quality.importResult', [result.imported, result.updated, result.skipped])
      importCsv.value = ''
      await loadBindings()
    } catch (error) {
      bindingError.value = errorMessage(error, tr('quality.saveFailed'))
    } finally {
      importing.value = false
    }
  }

  return {
    bindings,
    bindingLoading,
    bindingSaving,
    importing,
    bindingError,
    bindingDialog,
    bindingRow,
    bindingSearch,
    bindingAreaId,
    bindingActiveOnly,
    importVisible,
    importCsv,
    importResult,
    bindingForm,
    loadBindings,
    openBinding,
    saveBinding,
    removeBinding,
    submitImport
  }
}
