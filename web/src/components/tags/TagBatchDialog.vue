<template>
  <el-dialog v-model="visible" :title="$t('tagsView.batchCreateTags')" width="760px" data-test="tag-batch-dialog" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="guard.beforeClose" @keydown="guard.onKey">
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon style="margin-bottom: 12px" data-test="tag-batch-error" />
    <el-form :disabled="saving" label-width="90px" @submit.prevent="save">
      <el-row :gutter="12">
        <el-col :xs="24" :sm="12">
          <el-form-item :label="$t('tagsView.device')" required>
            <el-select v-model="form.deviceId" data-test="tag-batch-device" style="width: 100%" @change="selectDevice">
              <el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" />
            </el-select>
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="12">
          <el-form-item :label="$t('tagsView.tagArea')">
            <el-select v-model="form.area" data-test="tag-batch-area" style="width: 100%" @change="syncWritableByArea">
              <el-option v-for="(label, value) in areas" :key="value" :label="label" :value="value" />
            </el-select>
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="8">
          <el-form-item :label="$t('tagsView.startAddress')">
            <el-input-number v-model="form.startAddress" :min="0" :max="65535" :controls="false" style="width: 100%" data-test="tag-batch-start" />
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="8">
          <el-form-item :label="$t('tagsView.count')">
            <el-input-number v-model="form.count" :min="1" :max="500" style="width: 100%" data-test="tag-batch-count" />
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="8">
          <el-form-item :label="$t('tagsView.step')">
            <el-input-number v-model="form.step" :min="1" :max="1000" style="width: 100%" data-test="tag-batch-step" />
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="8">
          <el-form-item :label="$t('tagsView.namePrefix')">
            <el-input v-model="form.prefix" maxlength="40" data-test="tag-batch-prefix" />
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="8">
          <el-form-item :label="$t('tagsView.startIndex')">
            <el-input-number v-model="form.startIndex" :min="1" :max="999999" style="width: 100%" data-test="tag-batch-index" />
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="8">
          <el-form-item :label="$t('tagsView.indexDigits')">
            <el-input-number v-model="form.pad" :min="0" :max="6" style="width: 100%" data-test="tag-batch-pad" />
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="12">
          <el-form-item :label="$t('tagsView.dataType')">
            <el-select v-model="form.dataType" data-test="tag-batch-data-type" style="width: 100%">
              <el-option v-for="(label, value) in dataTypeLabels" :key="value" :label="label" :value="value" />
            </el-select>
          </el-form-item>
        </el-col>
        <el-col v-if="form.dataType !== 'Bool'" :xs="24" :sm="12">
          <el-form-item :label="$t('tagsView.unit')">
            <el-input v-model="form.unit" maxlength="32" placeholder="℃ / MPa" />
          </el-form-item>
        </el-col>
        <el-col v-if="isS7 && form.area === 'DataBlock'" :xs="24" :sm="12">
          <el-form-item :label="$t('tagsView.dbNumber')">
            <el-input-number v-model="form.dbNumber" :min="1" :max="65535" style="width: 100%" data-test="tag-batch-db" />
          </el-form-item>
        </el-col>
        <el-col :xs="24" :sm="12">
          <el-form-item :label="$t('tagsView.archiveMode')">
            <el-select v-model="form.archiveMode" data-test="tag-batch-archive" style="width: 100%">
              <el-option v-for="(label, value) in archiveModeLabels" :key="value" :label="label" :value="value" />
            </el-select>
          </el-form-item>
        </el-col>
        <el-col v-if="!readOnlyArea" :xs="24" :sm="12">
          <el-form-item :label="$t('tagsView.writable')">
            <el-switch v-model="form.writable" data-test="tag-batch-writable" />
          </el-form-item>
        </el-col>
      </el-row>
    </el-form>
    <el-alert v-if="addressOverflow" :title="$t('tagsView.addressExceeds65535ReduceCount')" type="warning" :closable="false" show-icon style="margin-bottom: 8px" />
    <el-alert v-if="nameError" :title="nameError" type="warning" :closable="false" show-icon style="margin-bottom: 8px" />
    <el-alert v-if="existingError" :title="existingError" type="warning" :closable="false" show-icon style="margin-bottom: 8px" data-test="tag-batch-existing-error" />
    <el-alert v-if="conflicts.length" :title="$t('tagsView.batchConflictSummary', [conflictRows.size])" type="error" :closable="false" show-icon style="margin-bottom: 8px" data-test="tag-batch-conflict" />
    <el-alert v-if="stepTooSmall" :title="$t('tagsView.batchStepSuggestion', [dataTypeLabels[form.dataType], suggestedStep, addressUnitLabel, form.step])" type="warning" :closable="false" show-icon style="margin-bottom: 8px" data-test="tag-batch-step-hint" />
    <p class="tiny muted">{{ $t('tagsView.tagsWillCreatedEditNames', [rows.length]) }}</p>
    <el-table :data="rows" size="small" max-height="260" data-test="tag-batch-preview" :row-class-name="rowClassName">
      <el-table-column type="index" label="#" width="50" />
      <el-table-column :label="$t('tagsView.name')" min-width="220">
        <template #default="{ row }"><el-input v-model="row.name" size="small" maxlength="100" :data-test="`tag-batch-name-${row.address}`" /></template>
      </el-table-column>
      <el-table-column :label="$t('tagsView.address')" width="100" show-overflow-tooltip><template #default="{ row }"><span class="mono">{{ row.address }}</span></template></el-table-column>
      <el-table-column :label="$t('tagsView.occupiedAddress')" width="150" show-overflow-tooltip>
        <template #default="{ row, $index }">
          <span class="mono">{{ rowFootprint(row) }}</span>
          <el-tag v-if="conflictsByRow.get($index)?.length" type="danger" size="small" class="conflict-tag">{{ $t('tagsView.addressConflict') }}</el-tag>
          <div v-if="conflictsByRow.get($index)?.length" class="tiny conflict-reason">{{ conflictText($index) }}</div>
        </template>
      </el-table-column>
      <el-table-column :label="$t('tagsView.area')" width="120" show-overflow-tooltip><template #default>{{ areaLabels[form.area] }}</template></el-table-column>
      <el-table-column :label="$t('tagsView.dataType')" width="100" show-overflow-tooltip><template #default>{{ dataTypeLabels[form.dataType] }}</template></el-table-column>
    </el-table>
    <template #footer>
      <el-button :disabled="saving" @click="guard.close">{{ $t('tagsView.cancel') }}</el-button>
      <el-button type="primary" :loading="saving" :disabled="!canSave" data-test="tag-batch-save" @click="save">{{ $t('tagsView.createTags', [rows.length]) }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { tagApi } from '../../api'
import { errorMessage } from '../../api/http'
import { serverFormErrors } from '../../composables/formErrors'
import type { Device, Tag, TagInput } from '../../types'
import { areaLabels, archiveModeLabels, dataTypeLabels, protocolAreas } from '../../utils'
import { tr } from '../../i18n'
import { readLastNumber, readLastText, rememberNumber, rememberText } from '../../composables/lastChoice'
import { useEditDialog } from '../../composables/useEditDialog'
import { emptyTagInput } from './tagInput'
import {
  findBatchAddressConflicts, footprintLabel, footprintOf, isByteArea, minimumStep,
  type AddressConflictInfo, type BatchAddressRow
} from './tagAddress'

const props = defineProps<{ devices: Device[]; initialDeviceId?: number | null }>()
const emit = defineEmits<{ saved: [deviceId: number, created: number] }>()

const visible = ref(false)
const saving = ref(false)
const error = ref('')
const form = reactive({
  deviceId: 0,
  area: 'HoldingRegister' as TagInput['area'],
  startAddress: 0,
  count: 10,
  step: 1,
  dataType: 'Float' as TagInput['dataType'],
  prefix: '',
  startIndex: 1,
  pad: 0,
  unit: '',
  archiveMode: 'OnChange' as TagInput['archiveMode'],
  writable: false,
  dbNumber: 1
})
const rows = ref<{ name: string; address: number }[]>([])
const existingTags = ref<Tag[]>([])
const existingError = ref('')
let existingVersion = 0

const addressRows = computed<BatchAddressRow[]>(() => rows.value.map(row => ({
  area: form.area,
  address: row.address,
  dbNumber: form.dbNumber,
  dataType: form.dataType,
  textLength: form.dataType === 'String' ? 32 : 0,
  writable: readOnlyArea.value ? false : form.writable
})))
const conflicts = computed(() => findBatchAddressConflicts(addressRows.value, existingTags.value))
const conflictsByRow = computed(() => {
  const map = new Map<number, AddressConflictInfo[]>()
  for (const conflict of conflicts.value) {
    const items = map.get(conflict.rowIndex) ?? []
    items.push(conflict)
    map.set(conflict.rowIndex, items)
  }
  return map
})
const conflictRows = computed(() => new Set(conflicts.value.map(conflict => conflict.rowIndex)))
const suggestedStep = computed(() => minimumStep(form.area, form.dataType, form.dataType === 'String' ? 32 : 0))
const stepTooSmall = computed(() => rows.value.length > 1 && form.step < suggestedStep.value)
const addressUnitLabel = computed(() => isByteArea(form.area) ? tr('tagsView.addressUnitByte') : tr('tagsView.addressUnitRegister'))

function rowFootprint(row: { address: number }): string {
  return footprintLabel(footprintOf({
    area: form.area,
    address: row.address,
    dataType: form.dataType,
    textLength: form.dataType === 'String' ? 32 : 0
  }))
}

function conflictText(index: number): string {
  return (conflictsByRow.value.get(index) ?? []).map(conflict => conflict.kind === 'internal'
    ? tr('tagsView.batchConflictInternal', [(conflict.otherRowIndex ?? 0) + 1])
    : tr('tagsView.batchConflictExisting', [conflict.otherName ?? '', conflict.otherTagId ?? 0]))
    .join('；')
}

function rowClassName({ rowIndex }: { rowIndex: number }): string {
  return conflictRows.value.has(rowIndex) ? 'tag-batch-row-conflict' : ''
}

async function loadExistingTags(): Promise<void> {
  const deviceId = form.deviceId
  const version = ++existingVersion
  existingError.value = ''
  if (!deviceId) { existingTags.value = []; return }
  try {
    const list = await tagApi.list({ deviceId })
    if (version === existingVersion && form.deviceId === deviceId) {
      existingTags.value = list.filter(tag => tag.kind === 'Physical')
    }
  } catch (reason) {
    if (version === existingVersion && form.deviceId === deviceId) {
      existingTags.value = []
      existingError.value = tr('tagsView.batchExistingLoadFailed', [errorMessage(reason, tr('tagsView.failedLoadTags'))])
    }
  }
}

// 批量建点是一屏多字段 + 可逐行改名的表单，误按 Esc 丢掉整批配置代价很高
const guard = useEditDialog({
  visible,
  saving,
  snapshot: () => JSON.stringify({ form, names: rows.value.map(row => row.name) }),
  save
})

const device = computed(() => props.devices.find(item => item.id === form.deviceId))
const isS7 = computed(() => device.value?.protocol === 'SiemensS7')
const areas = computed(() => protocolAreas(device.value?.protocol))
const addressOverflow = computed(() => rows.value.some(row => row.address > 65535))
const nameError = computed(() => {
  const names = rows.value.map(row => row.name.trim())
  if (names.some(name => !name)) return tr('tagsView.tagNameCannotEmpty')
  if (names.some(name => name.length > 100)) return tr('tagsView.tagNameCannotExceed100')
  if (new Set(names).size !== names.length) return tr('tagsView.tagNamesDuplicatedAdjustPrefix')
  return ''
})
const canSave = computed(() => rows.value.length > 0 && !addressOverflow.value && !nameError.value && !conflicts.value.length && form.deviceId > 0)
// 只读区域（离散输入、输入寄存器、S7 输入）不允许设置可写，隐藏开关并在保存时强制为否。
const readOnlyAreas = ['DiscreteInput', 'InputRegister', 'Input']
const readOnlyArea = computed(() => readOnlyAreas.includes(form.area))

function generateRows(): void {
  const count = Math.max(1, Math.min(500, Math.floor(Number(form.count) || 0)))
  const generated: { name: string; address: number }[] = []
  for (let i = 0; i < count; i++) {
    const sequence = form.startIndex + i
    const suffix = form.pad > 0 ? String(sequence).padStart(form.pad, '0') : String(sequence)
    generated.push({ name: `${form.prefix}${suffix}`, address: form.startAddress + i * form.step })
  }
  rows.value = generated
}

function selectDevice(): void {
  form.area = (Object.keys(protocolAreas(device.value?.protocol))[0] ?? 'HoldingRegister') as TagInput['area']
  syncWritableByArea()
  form.startAddress = 0
  error.value = ''
  generateRows()
  void loadExistingTags()
}

function syncWritableByArea(): void { if (readOnlyArea.value) form.writable = false }

function open(): void {
  error.value = ''
  const rememberedDevice = readLastNumber('tag-batch-device')
  const initial = props.initialDeviceId
  form.deviceId = (initial && props.devices.some(item => item.id === initial)
    ? initial
    : rememberedDevice != null && props.devices.some(item => item.id === rememberedDevice) ? rememberedDevice : props.devices[0]?.id) ?? 0
  form.count = 10
  form.step = 1
  form.dataType = 'Float'
  form.prefix = readLastText('tag-batch-prefix')
  form.startIndex = 1
  form.pad = 0
  form.unit = ''
  form.archiveMode = 'OnChange'
  form.writable = false
  form.dbNumber = 1
  selectDevice()
  visible.value = true
}

async function save(): Promise<void> {
  if (!canSave.value || saving.value) return
  saving.value = true
  error.value = ''
  try {
    const base = emptyTagInput()
    const payload = rows.value.map(row => ({
      ...base,
      deviceId: form.deviceId,
      name: row.name.trim(),
      address: row.address,
      area: form.area,
      dbNumber: isS7.value && form.area === 'DataBlock' ? form.dbNumber : 1,
      dataType: form.dataType,
      textLength: form.dataType === 'String' ? 32 : 0,
      unit: form.unit,
      writable: readOnlyArea.value ? false : form.writable,
      archiveMode: form.archiveMode
    }))
    const result = await tagApi.batchCreate(form.deviceId, payload)
    rememberNumber('tag-batch-device', form.deviceId)
    rememberText('tag-batch-prefix', form.prefix)
    visible.value = false
    emit('saved', form.deviceId, result.created)
  } catch (reason) {
    const mapped = serverFormErrors(reason, tr('tagsView.batchCreationFailedCheckParameters'))
    const rowIssues = mapped.issues.filter(issue => issue.row != null && issue.message)
    error.value = rowIssues.length > 0
      ? rowIssues.slice(0, 5).map(issue => tr('tagsUx.batchRowError', [issue.row!, issue.message!])).join('；')
      : mapped.message
  } finally {
    saving.value = false
  }
}

watch(() => [form.startAddress, form.count, form.step, form.prefix, form.startIndex, form.pad], generateRows)

defineExpose({ open })
</script>
<style scoped>
.conflict-tag { margin-left: 4px; }
.conflict-reason { color: var(--el-color-danger); }
:deep(.tag-batch-row-conflict > td) { background: var(--el-color-danger-light-9); }
</style>
