<template>
  <el-dialog
    v-model="dialog"
    :title="$t(editId ? 'traceability.edit' : 'traceability.add')"
    width="min(680px, calc(100vw - 24px))"
    :before-close="editGuard.beforeClose"
    :close-on-click-modal="false"
    :close-on-press-escape="!saving"
    :show-close="!saving"
    @keydown="editGuard.onKey"
  >
    <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon data-test="trace-form-error" />
    <el-alert v-if="listenOpenWarning" :title="$t('traceability.listenOpenWarning')" type="warning" :closable="false" show-icon data-test="trace-listen-open" />
    <el-form label-position="top" @submit.prevent="save">
      <div class="trace-form-grid">
        <el-form-item :label="$t('traceability.job')" required>
          <el-input v-model="form.name" maxlength="100" data-test="trace-name" />
        </el-form-item>
        <el-form-item :label="$t('traceability.enabled')">
          <el-switch v-model="form.enabled" data-test="trace-enabled" />
        </el-form-item>
        <el-form-item :label="$t('traceability.device')" required>
          <el-select v-model="formDeviceId" filterable data-test="trace-device" @change="deviceChanged">
            <el-option
              v-for="device in deviceChoices"
              :key="device.id"
              :label="traceLabel(device)"
              :value="device.id"
              :disabled="!!traceBlock(device)"
            />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('traceability.trigger')" required>
          <el-select v-model="form.triggerTagId" filterable data-test="trace-trigger">
            <el-option v-for="tag in triggerTags" :key="tag.id" :label="tag.name" :value="tag.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('traceability.cycleTag')">
          <el-select v-model="form.cycleTagId" clearable filterable data-test="trace-cycle-tag">
            <el-option v-for="tag in cycleTags" :key="tag.id" :label="tag.name" :value="tag.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('traceability.duplicateCheck')">
          <el-switch v-model="form.duplicateCheckEnabled" data-test="trace-duplicate-check" />
        </el-form-item>
      </div>
      <template v-if="form.duplicateCheckEnabled">
        <el-form-item :label="$t('traceability.duplicateCheckWindow')">
          <el-input-number v-model="form.duplicateCheckWindowDays" :min="1" :max="3650" :step="1" data-test="trace-duplicate-window" />
        </el-form-item>
        <p class="tiny muted">{{ $t('traceability.duplicateCheckHint') }}</p>
      </template>
      <el-form-item :label="$t('traceability.snSource')" required>
        <el-radio-group v-model="form.snSource" class="trace-source-options" data-test="trace-source" @change="sourceChanged">
          <el-radio-button v-for="source in snSources" :key="source" :value="source">{{ sourceLabel(source) }}</el-radio-button>
        </el-radio-group>
      </el-form-item>
      <template v-if="form.snSource === 'Plc'">
        <el-form-item :label="$t('traceability.snFormat')">
          <el-select v-model="form.snFormat" data-test="trace-sn-format" @change="form.snTagIds = []">
            <el-option value="Numeric" :label="$t('traceability.numeric')" />
            <el-option value="AsciiLowByteFirst" :label="$t('traceability.asciiLow')" />
            <el-option value="AsciiHighByteFirst" :label="$t('traceability.asciiHigh')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('traceability.snRegisters')" required>
          <el-select
            v-if="form.snFormat === 'Numeric'"
            :model-value="form.snTagIds[0]"
            filterable
            data-test="trace-sn-registers"
            @update:model-value="form.snTagIds = [$event]"
          >
            <el-option v-for="tag in dataTags" :key="tag.id" :label="tag.name" :value="tag.id" />
          </el-select>
          <el-select v-else v-model="form.snTagIds" multiple filterable data-test="trace-sn-registers">
            <el-option v-for="tag in asciiTags" :key="tag.id" :label="tag.name" :value="tag.id" />
          </el-select>
        </el-form-item>
      </template>
      <el-form-item v-else :label="$t('traceability.scanExpiry')">
        <el-input-number v-model="form.scanExpirySeconds" :min="5" :max="3600" :step="30" />
      </el-form-item>
      <template v-if="isScanner(form.snSource)">
        <el-form-item v-if="form.snSource === 'Tcp'" :label="$t('traceability.tcpMode')">
          <el-radio-group v-model="form.scanner.tcpMode" data-test="trace-tcp-mode">
            <el-radio-button value="Client">{{ $t('traceability.tcpClient') }}</el-radio-button>
            <el-radio-button value="Server">{{ $t('traceability.tcpServer') }}</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <div class="trace-form-grid">
          <template v-if="form.snSource === 'Tcp'">
            <el-form-item :label="$t(form.scanner.tcpMode === 'Client' ? 'traceability.tcpHost' : 'traceability.listenHost')" required>
              <el-input v-model="form.scanner.host" maxlength="253" data-test="trace-tcp-host" />
            </el-form-item>
            <el-form-item :label="$t('traceability.port')" required>
              <el-input-number v-model="form.scanner.port" :min="1" :max="65535" data-test="trace-tcp-port" />
            </el-form-item>
            <el-form-item v-if="form.scanner.tcpMode === 'Server'" :label="$t('traceability.allowedSources')" class="trace-allow-span">
              <el-input v-model="allowedSourcesText" type="textarea" :rows="3" :placeholder="$t('traceability.allowedSourcesHint')" data-test="trace-allowed-sources" />
              <p class="tiny muted">{{ $t('traceability.allowedSourcesHint') }}</p>
            </el-form-item>
          </template>
          <template v-else>
            <el-form-item :label="$t('traceability.serialPort')" required>
              <el-input v-model="form.scanner.serialPort" maxlength="128" data-test="trace-serial-port" />
            </el-form-item>
            <el-form-item :label="$t('traceability.baudRate')" required>
              <el-input-number v-model="form.scanner.baudRate" :min="300" :max="921600" data-test="trace-baud-rate" />
            </el-form-item>
            <el-form-item :label="$t('traceability.dataBits')">
              <el-select v-model="form.scanner.dataBits">
                <el-option v-for="bits in [5, 6, 7, 8]" :key="bits" :value="bits" :label="String(bits)" />
              </el-select>
            </el-form-item>
            <el-form-item :label="$t('traceability.parity')">
              <el-select v-model="form.scanner.parity">
                <el-option v-for="parity in ['None', 'Odd', 'Even']" :key="parity" :value="parity" :label="$t('traceability.parity' + parity)" />
              </el-select>
            </el-form-item>
            <el-form-item :label="$t('traceability.stopBits')">
              <el-select v-model="form.scanner.stopBits">
                <el-option value="One" label="1" /><el-option value="Two" label="2" />
              </el-select>
            </el-form-item>
          </template>
          <el-form-item :label="$t('traceability.terminator')">
            <el-select v-model="form.scanner.terminator" data-test="trace-terminator">
              <el-option value="CrLf" label="CRLF" /><el-option value="Lf" label="LF" /><el-option value="Cr" label="CR" />
            </el-select>
          </el-form-item>
          <el-form-item :label="$t('traceability.encoding')">
            <el-select v-model="form.scanner.encoding">
              <el-option value="Utf8" label="UTF-8" /><el-option value="Ascii" label="ASCII" />
            </el-select>
          </el-form-item>
        </div>
      </template>
      <div class="trace-field-heading">
        <h3>{{ $t('traceability.fields') }}</h3>
        <el-tooltip :content="$t('traceability.addField')">
          <el-button
            :icon="Plus"
            :disabled="form.fields.length >= 64"
            :aria-label="$t('traceability.addField')"
            data-test="trace-add-field"
            @click="form.fields.push({ name: '', tagId: 0 })"
          />
        </el-tooltip>
      </div>
      <div v-for="(field, index) in form.fields" :key="index" class="trace-field-row">
        <el-input
          v-model="field.name"
          maxlength="100"
          :placeholder="$t('traceability.fieldName')"
          :aria-label="$t('traceability.fieldName')"
          :data-test="'trace-field-name-' + index"
        />
        <el-select
          v-model="field.tagId"
          filterable
          :placeholder="$t('traceability.tag')"
          :aria-label="$t('traceability.tag')"
          :data-test="'trace-field-tag-' + index"
        >
          <el-option v-for="tag in dataTags" :key="tag.id" :label="tag.name" :value="tag.id" />
        </el-select>
        <el-tooltip :content="$t('traceability.remove')">
          <el-button :icon="Delete" :aria-label="$t('traceability.remove')" @click="removeField(index)" />
        </el-tooltip>
      </div>
      <h3>{{ $t('ux.trace.mappingTitle') }}</h3>
      <p class="tiny muted">{{ $t('ux.trace.mappingHint') }}</p>
      <el-form-item :label="$t('ux.trace.resultField')">
        <el-select
          v-model="outcomeFieldIndex"
          clearable
          :placeholder="$t('ux.trace.noMapping')"
          :aria-label="$t('ux.trace.resultField')"
          data-test="trace-outcome-field"
        >
          <el-option
            v-for="(field, index) in form.fields"
            :key="index"
            :value="index"
            :label="field.name || $t('ux.trace.unnamedField', [index + 1])"
            :disabled="!field.name.trim() || !field.tagId"
          />
        </el-select>
      </el-form-item>
      <div v-if="outcomeFieldIndex !== undefined" class="trace-form-grid">
        <el-form-item :label="$t('ux.trace.passValue')" required>
          <el-input-number v-model="outcomePassValue" data-test="trace-pass-value" />
        </el-form-item>
        <el-form-item :label="$t('ux.trace.failValue')" required>
          <el-input-number v-model="outcomeFailValue" data-test="trace-fail-value" />
        </el-form-item>
      </div>
    </el-form>
    <template #footer>
      <el-button :disabled="saving" @click="editGuard.close()">{{ $t('traceability.cancel') }}</el-button>
      <el-button :icon="Check" type="primary" :loading="saving" data-test="trace-save" @click="save">
        {{ $t('traceability.save') }}
      </el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { Check, Delete, Plus } from '@element-plus/icons-vue'
import { can } from '../../access/policies'
import { errorMessage } from '../../api/http'
import {
  traceabilityApi,
  type SnSource,
  type TraceabilityJob,
  type TraceabilityJobInput,
  type TraceabilityScannerOptions
} from '../../api/traceability'
import { useEditDialog } from '../../composables/useEditDialog'
import { tr } from '../../i18n'
import { useAuthStore } from '../../stores/auth'
import type { Device, Tag } from '../../types'
import {
  isScanner,
  sourceLabel,
  traceBlock,
  traceLabel
} from './traceability.mapper'

const props = defineProps<{
  modelValue: boolean
  job: TraceabilityJob | null
  devices: Device[]
  tags: Tag[]
}>()

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  saved: []
}>()

const auth = useAuthStore()
const dialog = computed({
  get: () => props.modelValue,
  set: (value: boolean) => emit('update:modelValue', value)
})
const editId = ref<number>()
const formDeviceId = ref<number>()
const outcomeFieldIndex = ref<number>()
const outcomePassValue = ref<number | undefined>(1)
const outcomeFailValue = ref<number | undefined>(2)
const saving = ref(false)
const formError = ref('')
const snSources: SnSource[] = ['Plc', 'WebScan', 'Tcp', 'Serial']

const scannerDefaults = (): TraceabilityScannerOptions => ({
  tcpMode: 'Client',
  host: '127.0.0.1',
  port: 9004,
  serialPort: 'COM1',
  baudRate: 9600,
  dataBits: 8,
  parity: 'None',
  stopBits: 'One',
  terminator: 'CrLf',
  encoding: 'Utf8',
  allowedSources: []
})

const blank = (): TraceabilityJobInput => ({
  name: '',
  enabled: false,
  triggerTagId: 0,
  cycleTagId: null,
  snSource: 'Plc',
  snFormat: 'Numeric',
  snTagIds: [],
  fields: [{ name: '', tagId: 0 }],
  scanExpirySeconds: 300,
  revision: 0,
  scanner: scannerDefaults(),
  duplicateCheckEnabled: false,
  duplicateCheckWindowDays: 10
})

const form = reactive<TraceabilityJobInput>(blank())

const deviceChoices = computed(() => props.devices.filter(device =>
  can(auth.user, 'Configure', device.areaId) && can(auth.user, 'Control', device.areaId)))
const physicalTags = computed(() => props.tags.filter(tag =>
  tag.deviceId === formDeviceId.value && (!tag.kind || tag.kind === 'Physical')))
const triggerTags = computed(() => physicalTags.value.filter(tag =>
  tag.writable && tag.dataType !== 'Bool' && tag.scale === 1 && tag.offset === 0))
const cycleTags = computed(() => physicalTags.value.filter(tag =>
  tag.id !== form.triggerTagId && tag.dataType !== 'Bool' && tag.dataType !== 'String'))
const dataTags = computed(() => physicalTags.value.filter(tag => tag.id !== form.triggerTagId))
const asciiTags = computed(() => dataTags.value.filter(tag =>
  tag.dataType === 'UInt16' && tag.scale === 1 && tag.offset === 0))

const allowedSourcesText = computed({
  get: () => (form.scanner.allowedSources ?? []).join('\n'),
  set: (value: string) => {
    form.scanner.allowedSources = value.split(/[\s,;]+/).map(item => item.trim()).filter(Boolean)
  }
})
const isLoopbackHost = (host: string): boolean =>
  ['127.0.0.1', '::1', '0:0:0:0:0:0:0:1', 'localhost'].includes((host || '').trim().toLowerCase())
const listenOpenWarning = computed(() =>
  form.snSource === 'Tcp'
  && form.scanner.tcpMode === 'Server'
  && !isLoopbackHost(form.scanner.host)
  && !(form.scanner.allowedSources ?? []).length)

// 必须先于 useEditDialog 注册：弹窗打开的同一拍先把表单填充好，未保存基线才不会误判为脏。
watch(() => props.modelValue, visible => {
  if (!visible) return
  const job = props.job
  editId.value = job?.id
  formError.value = ''
  Object.assign(form, job
    ? {
        name: job.name,
        enabled: job.enabled,
        triggerTagId: job.triggerTagId,
        cycleTagId: job.cycleTagId ?? null,
        snSource: job.snSource,
        snFormat: job.snFormat,
        snTagIds: [...job.snTagIds],
        fields: job.fields.map(field => ({ ...field })),
        scanExpirySeconds: job.scanExpirySeconds,
        revision: job.revision,
        scanner: {
          ...scannerDefaults(),
          ...job.scanner,
          allowedSources: [...(job.scanner?.allowedSources ?? [])]
        },
        duplicateCheckEnabled: job.duplicateCheckEnabled,
        duplicateCheckWindowDays: job.duplicateCheckWindowDays || 10
      }
    : blank())
  const mappedIndex = form.fields.findIndex(field => field.outcomeMapping)
  outcomeFieldIndex.value = mappedIndex < 0 ? undefined : mappedIndex
  outcomePassValue.value = form.fields[mappedIndex]?.outcomeMapping?.passValue ?? 1
  outcomeFailValue.value = form.fields[mappedIndex]?.outcomeMapping?.failValue ?? 2
  formDeviceId.value = job
    ? props.tags.find(tag => tag.id === job.triggerTagId)?.deviceId ?? undefined
    : undefined
}, { flush: 'sync', immediate: true })

function deviceChanged(): void {
  form.triggerTagId = 0
  form.cycleTagId = null
  form.snTagIds = []
  form.fields = [{ name: '', tagId: 0 }]
  outcomeFieldIndex.value = undefined
}

function removeField(index: number): void {
  form.fields.splice(index, 1)
  if (outcomeFieldIndex.value === index) outcomeFieldIndex.value = undefined
  else if (outcomeFieldIndex.value !== undefined && outcomeFieldIndex.value > index) outcomeFieldIndex.value--
}

function sourceChanged(): void {
  form.snTagIds = []
  form.snFormat = 'Numeric'
}

async function save(): Promise<void> {
  if (saving.value) return
  formError.value = ''
  if (
    !form.name.trim()
    || !form.triggerTagId
    || !form.fields.length
    || form.fields.some(field => !field.tagId || !field.name.trim())
    || (form.snSource === 'Plc' && !form.snTagIds.length)
  ) {
    formError.value = tr('traceability.required')
    return
  }
  const resultIndex = outcomeFieldIndex.value
  const passValue = outcomePassValue.value
  const failValue = outcomeFailValue.value
  if (resultIndex !== undefined && (
    !form.fields[resultIndex]
    || typeof passValue !== 'number'
    || typeof failValue !== 'number'
    || !Number.isFinite(passValue)
    || !Number.isFinite(failValue)
    || passValue === failValue
  )) {
    formError.value = tr('ux.trace.invalidMapping')
    return
  }
  const fields = form.fields.map((field, index) => ({
    name: field.name.trim(),
    tagId: field.tagId,
    ...(index === resultIndex && typeof passValue === 'number' && typeof failValue === 'number'
      ? { outcomeMapping: { passValue, failValue } }
      : {})
  }))
  saving.value = true
  try {
    await traceabilityApi.save(editId.value, {
      ...form,
      name: form.name.trim(),
      snTagIds: form.snSource === 'Plc' ? [...form.snTagIds] : [],
      fields
    })
    emit('update:modelValue', false)
    emit('saved')
  } catch (requestError) {
    formError.value = errorMessage(requestError, tr('traceability.saveFailed'))
  } finally {
    saving.value = false
  }
}

const editGuard = useEditDialog({
  visible: dialog,
  saving,
  snapshot: () => JSON.stringify({
    editId: editId.value,
    deviceId: formDeviceId.value,
    form,
    outcomeFieldIndex: outcomeFieldIndex.value,
    outcomePassValue: outcomePassValue.value,
    outcomeFailValue: outcomeFailValue.value
  }),
  save
})
</script>
