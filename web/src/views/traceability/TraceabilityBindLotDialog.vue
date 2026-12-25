<template>
  <el-dialog
    :model-value="modelValue"
    :title="$t('traceability.bindMaterialLot')"
    width="min(600px, calc(100vw - 24px))"
    :close-on-click-modal="false"
    data-test="trace-bind-lot-dialog"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <p class="tiny muted">{{ $t('traceability.bindLotHint') }}</p>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="trace-bind-lot-error" />
    <el-form label-position="top" @submit.prevent="save">
      <div class="trace-form-grid">
        <el-form-item :label="$t('traceability.lotNo')" required>
          <el-input v-model="form.lotNo" maxlength="100" data-test="trace-bind-lot-no" />
        </el-form-item>
        <el-form-item :label="$t('traceability.materialCode')">
          <el-input v-model="form.materialCode" maxlength="100" data-test="trace-bind-material-code" />
        </el-form-item>
        <el-form-item :label="$t('traceability.materialName')">
          <el-input v-model="form.materialName" maxlength="200" data-test="trace-bind-material-name" />
        </el-form-item>
        <el-form-item :label="$t('traceability.supplier')">
          <el-input v-model="form.supplier" maxlength="200" data-test="trace-bind-supplier" />
        </el-form-item>
        <el-form-item :label="$t('traceability.jobOptional')">
          <el-select v-model="form.jobId" clearable filterable :placeholder="$t('traceability.allJobs')">
            <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('traceability.quantity')">
          <el-input-number v-model="form.quantity" :min="0" :controls="false" data-test="trace-bind-quantity" />
        </el-form-item>
        <el-form-item :label="$t('traceability.unit')">
          <el-input v-model="form.unit" maxlength="20" />
        </el-form-item>
      </div>
      <el-form-item :label="$t('traceability.note')">
        <el-input v-model="form.note" type="textarea" :rows="2" maxlength="500" />
      </el-form-item>
    </el-form>
    <template #footer>
      <el-button :disabled="saving" @click="emit('update:modelValue', false)">{{ $t('traceability.cancel') }}</el-button>
      <el-button type="primary" :loading="saving" data-test="trace-bind-lot-save" @click="save">
        {{ $t('traceability.save') }}
      </el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { reactive, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { errorMessage } from '../../api/http'
import { traceabilityApi, type TraceabilityJob } from '../../api/traceability'
import { tr } from '../../i18n'
import { createBindLotForm, type BindLotFormModel } from './traceability.types'

const props = defineProps<{
  modelValue: boolean
  sn: string
  jobs: TraceabilityJob[]
}>()

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  saved: [sn: string]
}>()

const form = reactive<BindLotFormModel>(createBindLotForm())
const saving = ref(false)
const error = ref('')

watch(() => props.modelValue, visible => {
  if (!visible) return
  Object.assign(form, createBindLotForm())
  error.value = ''
}, { immediate: true })

async function save(): Promise<void> {
  const lotNo = form.lotNo.trim()
  const sn = props.sn.trim()
  if (!sn || !lotNo) {
    error.value = tr('traceability.bindRequired')
    return
  }
  saving.value = true
  error.value = ''
  try {
    await traceabilityApi.bindMaterialLot({
      lotNo,
      sn,
      jobId: form.jobId,
      materialCode: form.materialCode.trim() || null,
      materialName: form.materialName.trim() || null,
      supplier: form.supplier.trim() || null,
      quantity: form.quantity ?? null,
      unit: form.unit.trim() || null,
      note: form.note.trim() || null
    })
    emit('update:modelValue', false)
    ElMessage.success(tr('traceability.bindSaved'))
    emit('saved', sn)
  } catch (requestError) {
    error.value = errorMessage(requestError, tr('traceability.bindFailed'))
  } finally {
    saving.value = false
  }
}
</script>
