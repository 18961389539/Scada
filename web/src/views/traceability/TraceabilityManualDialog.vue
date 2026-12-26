<template>
  <el-dialog
    :model-value="modelValue"
    :title="$t('traceability.addManual')"
    width="min(680px, calc(100vw - 24px))"
    :close-on-click-modal="false"
    data-test="trace-manual-dialog"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <p class="tiny muted">{{ $t('traceability.manualHint') }}</p>
    <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon data-test="trace-manual-error" />
    <el-form label-position="top" @submit.prevent="saveManual">
      <div class="trace-form-grid">
        <el-form-item label="SN" required>
          <el-input v-model="form.sn" maxlength="200" data-test="trace-manual-sn" />
        </el-form-item>
        <el-form-item :label="$t('traceability.job')" required>
          <el-select v-model="form.jobId" filterable data-test="trace-manual-job">
            <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('traceability.time')" required>
          <el-date-picker v-model="form.capturedAt" type="datetime" data-test="trace-manual-time" />
        </el-form-item>
        <el-form-item :label="$t('traceability.cycleNo')">
          <el-input v-model="form.cycleNo" maxlength="100" data-test="trace-manual-cycle" />
        </el-form-item>
        <el-form-item :label="$t('traceability.originalRecord')">
          <el-input-number v-model="form.originalRecordId" :min="1" :controls="false" data-test="trace-manual-original" />
        </el-form-item>
      </div>
      <el-form-item :label="$t('traceability.manualReason')" required>
        <el-input v-model="form.reason" type="textarea" :rows="2" maxlength="500" data-test="trace-manual-reason" />
      </el-form-item>
      <el-form-item :label="$t('traceability.manualSource')">
        <el-select v-model="form.source" data-test="trace-manual-source">
          <el-option value="Manual" :label="$t('traceability.manualSources.Manual')" />
          <el-option value="Import" :label="$t('traceability.manualSources.Import')" />
          <el-option value="DeviceRecovery" :label="$t('traceability.manualSources.DeviceRecovery')" />
        </el-select>
      </el-form-item>
      <el-form-item :label="$t('businessSemantics.requireApproval')">
        <el-switch v-model="form.requireApproval" data-test="trace-manual-require-approval" />
        <span class="tiny muted">{{ $t('businessSemantics.approvalHint') }}</span>
      </el-form-item>
      <div class="trace-field-heading">
        <h3>{{ $t('traceability.values') }}</h3>
        <el-button
          :icon="Plus"
          :aria-label="$t('traceability.addField')"
          @click="form.values.push({ name: '', tagId: 0, value: 0, unit: '' })"
        />
      </div>
      <div v-for="(value, index) in form.values" :key="index" class="trace-field-row trace-manual-row">
        <el-input v-model="value.name" maxlength="100" :placeholder="$t('traceability.fieldName')" data-test="trace-manual-field-name" />
        <el-select v-model="value.tagId" filterable :placeholder="$t('traceability.tag')" data-test="trace-manual-field-tag">
          <el-option v-for="tag in manualTags" :key="tag.id" :value="tag.id" :label="tag.name" />
        </el-select>
        <el-input-number v-model="value.value" :controls="false" data-test="trace-manual-field-value" />
        <el-input v-model="value.unit" maxlength="20" :placeholder="$t('traceability.unit')" />
        <el-tooltip :content="$t('traceability.remove')">
          <el-button :icon="Delete" :aria-label="$t('traceability.remove')" @click="form.values.splice(index, 1)" />
        </el-tooltip>
      </div>
    </el-form>
    <template #footer>
      <el-button :disabled="saving" @click="emit('update:modelValue', false)">{{ $t('traceability.cancel') }}</el-button>
      <el-button type="primary" :loading="saving" data-test="trace-manual-save" @click="saveManual">
        {{ $t('traceability.save') }}
      </el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { Delete, Plus } from '@element-plus/icons-vue'
import { errorMessage } from '../../api/http'
import { traceabilityApi, type TraceabilityJob } from '../../api/traceability'
import { tr } from '../../i18n'
import type { Tag } from '../../types'
import { createManualRecordForm, type ManualRecordFormModel } from './traceability.types'

const props = withDefaults(defineProps<{
  modelValue: boolean
  jobs: TraceabilityJob[]
  tags: Tag[]
  defaultSn?: string
  defaultJobId?: number
}>(), {
  defaultSn: '',
  defaultJobId: undefined
})

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  saved: [sn: string]
}>()

const form = reactive<ManualRecordFormModel>(createManualRecordForm())
const saving = ref(false)
const formError = ref('')

const manualTags = computed(() => {
  const job = props.jobs.find(item => item.id === form.jobId)
  const deviceId = props.tags.find(tag => tag.id === job?.triggerTagId)?.deviceId
  return props.tags.filter(tag => tag.deviceId === deviceId && (!tag.kind || tag.kind === 'Physical'))
})

watch(() => props.modelValue, visible => {
  if (!visible) return
  Object.assign(form, createManualRecordForm(), {
    sn: props.defaultSn.trim(),
    jobId: props.defaultJobId ?? props.jobs[0]?.id,
    capturedAt: new Date()
  })
  formError.value = ''
}, { immediate: true })

async function saveManual(): Promise<void> {
  if (saving.value) return
  if (!form.sn.trim() || !form.jobId || !form.reason.trim()
    || form.values.some(value => !value.name.trim() || !value.tagId || !Number.isFinite(value.value))) {
    formError.value = tr('traceability.manualRequired')
    return
  }
  saving.value = true
  formError.value = ''
  try {
    const sn = form.sn.trim()
    await traceabilityApi.createManualRecord({
      sn,
      jobId: form.jobId,
      ts: form.capturedAt.getTime(),
      values: form.values.map(value => ({
        name: value.name.trim(),
        tagId: value.tagId,
        value: value.value,
        unit: value.unit.trim() || null
      })),
      outcome: 'NotEvaluated',
      source: form.source,
      reason: form.reason.trim(),
      originalRecordId: form.originalRecordId ?? null,
      cycleNo: form.cycleNo.trim() || null,
      requireApproval: form.requireApproval
    })
    emit('update:modelValue', false)
    ElMessage.success(tr('traceability.manualSaved'))
    emit('saved', sn)
  } catch (requestError) {
    formError.value = errorMessage(requestError, tr('traceability.manualFailed'))
  } finally {
    saving.value = false
  }
}
</script>
