import { computed, reactive, ref, type Ref } from 'vue'
import { ElMessage } from 'element-plus'
import { qualityApi } from '../../api'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import type {
  ProcessUnitItem,
  ProductionProductItem,
  QualityStandard,
  QualityStandardItemInput,
  QualityStandardState
} from '../../types'

export function useQualityStandards(
  products: Ref<ProductionProductItem[]>,
  units: Ref<ProcessUnitItem[]>
) {
  const standards = ref<QualityStandard[]>([])
  const standardLoading = ref(false)
  const standardSaving = ref(false)
  const standardError = ref('')
  const standardDialog = ref(false)
  const standardRow = ref<QualityStandard | null>(null)
  const standardFilterProductId = ref<number | null>(null)
  const standardFilterUnitId = ref<number | null>(null)
  const standardFilterStatus = ref<QualityStandardState | ''>('')
  const standardForm = reactive({
    id: 0,
    name: '',
    productId: null as number | null,
    processUnitId: null as number | null,
    description: '',
    revision: 0,
    items: [] as QualityStandardItemInput[]
  })

  const standardUnitOptions = computed(() => {
    const product = products.value.find(item => item.id === standardForm.productId)
    return units.value.filter(unit => !product?.areaId || unit.areaId === product.areaId)
  })

  async function loadStandards(): Promise<void> {
    standardLoading.value = true
    try {
      standards.value = await qualityApi.standards({
        productId: standardFilterProductId.value ?? undefined,
        processUnitId: standardFilterUnitId.value ?? undefined,
        status: standardFilterStatus.value || undefined
      })
      standardError.value = ''
    } catch (error) {
      standardError.value = errorMessage(error, tr('quality.loadFailed'))
    } finally {
      standardLoading.value = false
    }
  }

  function openStandard(row?: QualityStandard): void {
    standardRow.value = row ?? null
    standardForm.id = row?.id ?? 0
    standardForm.name = row?.name ?? ''
    standardForm.productId = row?.productId ?? null
    standardForm.processUnitId = row?.processUnitId ?? null
    standardForm.description = row?.description ?? ''
    standardForm.revision = row?.revision ?? 0
    standardForm.items = (row?.items ?? []).map(item => ({
      id: item.id,
      seq: item.seq,
      name: item.name,
      unit: item.unit,
      nominal: item.nominal,
      lowerTolerance: item.lowerTolerance,
      upperTolerance: item.upperTolerance,
      required: item.required,
      method: item.method ?? '',
      tagId: item.tagId,
      description: item.description ?? ''
    }))
    if (!standardForm.items.length) addStandardItem()
    standardError.value = ''
    standardDialog.value = true
  }

  function onStandardProductChange(): void {
    if (standardForm.processUnitId
      && !standardUnitOptions.value.some(unit => unit.id === standardForm.processUnitId)) {
      standardForm.processUnitId = null
    }
  }

  function addStandardItem(): void {
    standardForm.items.push({
      id: null,
      seq: standardForm.items.length + 1,
      name: '',
      unit: '',
      nominal: null,
      lowerTolerance: null,
      upperTolerance: null,
      required: true,
      method: '',
      tagId: null,
      description: ''
    })
  }

  async function saveStandard(): Promise<void> {
    if (!standardForm.name.trim() || !standardForm.productId || !standardForm.processUnitId) {
      standardError.value = tr('quality.standardSelectProductUnit')
      return
    }
    standardSaving.value = true
    standardError.value = ''
    try {
      const input = {
        name: standardForm.name.trim(),
        productId: standardForm.productId,
        processUnitId: standardForm.processUnitId,
        description: standardForm.description.trim(),
        revision: standardForm.id ? standardForm.revision : null,
        items: standardForm.items.map((item, index) => ({ ...item, seq: index + 1 }))
      }
      if (standardForm.id) await qualityApi.updateStandard(standardForm.id, input)
      else await qualityApi.createStandard(input)
      standardDialog.value = false
      await loadStandards()
      ElMessage.success(tr('quality.standardSaved'))
    } catch (error) {
      standardError.value = errorMessage(error, tr('quality.saveFailed'))
    } finally {
      standardSaving.value = false
    }
  }

  async function publishStandard(row: QualityStandard): Promise<void> {
    try {
      await qualityApi.publishStandard(row.id)
      await loadStandards()
      ElMessage.success(tr('quality.standardPublished'))
    } catch (error) {
      standardError.value = errorMessage(error, tr('quality.saveFailed'))
    }
  }

  async function retireStandard(row: QualityStandard): Promise<void> {
    try {
      await qualityApi.retireStandard(row.id)
      await loadStandards()
      ElMessage.success(tr('quality.standardRetiredMessage'))
    } catch (error) {
      standardError.value = errorMessage(error, tr('quality.saveFailed'))
    }
  }

  return {
    standards,
    standardLoading,
    standardSaving,
    standardError,
    standardDialog,
    standardRow,
    standardFilterProductId,
    standardFilterUnitId,
    standardFilterStatus,
    standardForm,
    standardUnitOptions,
    loadStandards,
    openStandard,
    onStandardProductChange,
    addStandardItem,
    saveStandard,
    publishStandard,
    retireStandard
  }
}
