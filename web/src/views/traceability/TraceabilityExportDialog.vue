<template>
  <el-dialog
    :model-value="modelValue"
    :title="$t('traceability.exportReportTitle')"
    width="min(460px, calc(100vw - 24px))"
    :close-on-click-modal="false"
    data-test="trace-export-dialog"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <p class="tiny muted">{{ $t('traceability.exportReportHint', [sn]) }}</p>
    <el-radio-group v-model="format" :disabled="exporting" data-test="trace-export-format">
      <el-radio value="pdf">PDF</el-radio>
      <el-radio value="xlsx">Excel</el-radio>
    </el-radio-group>
    <template #footer>
      <el-button :disabled="exporting" @click="emit('update:modelValue', false)">{{ $t('traceability.cancel') }}</el-button>
      <el-button
        type="primary"
        :loading="!!exporting"
        :disabled="!sn || !!exporting"
        data-test="trace-export-confirm"
        @click="exportReport"
      >
        {{ $t('traceability.export') }}
      </el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { errorMessage } from '../../api/http'
import { traceabilityApi } from '../../api/traceability'
import { tr } from '../../i18n'
import type { ExportFormat } from './traceability.types'

const props = withDefaults(defineProps<{
  modelValue: boolean
  sn: string
  initialFormat?: ExportFormat
}>(), {
  initialFormat: 'pdf'
})

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  exported: [format: ExportFormat]
}>()

const format = ref<ExportFormat>(props.initialFormat)
const exporting = ref<ExportFormat | ''>('')

watch(
  () => [props.modelValue, props.initialFormat] as const,
  ([visible, nextFormat]) => {
    if (visible) format.value = nextFormat
  },
  { immediate: true }
)

async function exportReport(): Promise<void> {
  const sn = props.sn.trim()
  if (!sn || exporting.value) return
  const selected = format.value
  exporting.value = selected
  try {
    const blob = await traceabilityApi.exportReport(sn, selected)
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = `traceability-${sn.replace(/[^A-Za-z0-9_-]/g, '_')}.${selected}`
    document.body.appendChild(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
    ElMessage.success(tr('traceability.reportGenerated'))
    emit('exported', selected)
    emit('update:modelValue', false)
  } catch (requestError) {
    ElMessage.error(errorMessage(requestError, tr('traceability.exportFailed')))
  } finally {
    exporting.value = ''
  }
}
</script>
