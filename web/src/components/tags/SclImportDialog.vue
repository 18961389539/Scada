<template>
  <el-dialog
    :model-value="modelValue"
    :title="$t('tagsView.sclImportTitle')"
    width="920px"
    destroy-on-close
    data-test="scl-import-dialog"
    @update:model-value="$emit('update:modelValue', $event)"
    @closed="reset"
  >
    <p class="tiny muted">{{ $t('tagsView.sclImportHint') }}</p>
    <div class="toolbar">
      <el-select v-model="deviceId" filterable :placeholder="$t('tagsView.sclNeedDevice')" style="width: 240px" data-test="scl-device">
        <el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" />
      </el-select>
      <el-button data-test="scl-choose" @click="fileInput?.click()">{{ $t('tagsView.sclChooseFile') }}</el-button>
      <span class="tiny">{{ fileName || $t('tagsView.sclNoFile') }}</span>
      <el-button type="primary" :disabled="!file || !deviceId" :loading="parsing" data-test="scl-parse" @click="parse">{{ $t('tagsView.sclParse') }}</el-button>
      <input ref="fileInput" type="file" accept=".scd,.icd,.cid,.xml,application/xml,text/xml" class="hidden-file" @change="onFile">
    </div>
    <el-alert v-if="error" :title="error" type="error" show-icon :closable="false" style="margin: 8px 0" data-test="scl-error" />
    <p v-if="iedNames.length" class="tiny" data-test="scl-ieds">{{ $t('tagsView.sclIeds', [iedNames.join('、')]) }}</p>
    <div v-if="attributes.length" class="toolbar">
      <el-input v-model="filter" clearable :placeholder="$t('tagsView.sclFilter')" style="width: 220px" data-test="scl-filter" />
      <el-button data-test="scl-select-all" @click="selectFiltered">{{ $t('tagsView.sclSelectAll') }}</el-button>
      <el-button data-test="scl-clear" @click="selected = []">{{ $t('tagsView.sclClear') }}</el-button>
      <span class="tiny" data-test="scl-selected">{{ $t('tagsView.sclSelected', [selected.length, filtered.length]) }}</span>
    </div>
    <el-table
      v-if="attributes.length"
      :data="filtered"
      height="360"
      row-key="nodeId"
      data-test="scl-table"
      @selection-change="onSelect"
    >
      <el-table-column type="selection" width="42" />
      <el-table-column prop="iedName" :label="$t('tagsView.sclIed')" width="100" />
      <el-table-column prop="logicalDevice" :label="$t('tagsView.sclLd')" width="120" />
      <el-table-column prop="logicalNode" :label="$t('tagsView.sclLn')" width="110" />
      <el-table-column prop="fc" :label="$t('tagsView.sclFc')" width="70" />
      <el-table-column prop="path" :label="$t('tagsView.sclPath')" min-width="140" />
      <el-table-column prop="nodeId" :label="$t('tagsView.sclNodeId')" min-width="200" />
      <el-table-column :label="$t('tagsView.sclWritable')" width="70">
        <template #default="{ row }">{{ row.writable ? $t('tagsView.k30160a') : $t('tagsView.k8bf5c1') }}</template>
      </el-table-column>
    </el-table>
    <template #footer>
      <el-button @click="$emit('update:modelValue', false)">{{ $t('tagsView.k4d0b46') }}</el-button>
      <el-button type="primary" :disabled="!selected.length || !deviceId" :loading="creating" data-test="scl-generate" @click="generate">{{ $t('tagsView.sclGenerate') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { tagApi, type SclAttribute } from '../../api'
import { errorMessage } from '../../api/http'
import type { Device, TagInput } from '../../types'
import { tr } from '../../i18n'
import { emptyTagInput } from './tagInput'

const props = defineProps<{
  modelValue: boolean
  devices: Device[]
  defaultDeviceId?: number | null
}>()
const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  created: []
}>()

const deviceId = ref<number | undefined>()
const fileInput = ref<HTMLInputElement>()
const file = ref<File | null>(null)
const fileName = ref('')
const parsing = ref(false)
const creating = ref(false)
const error = ref('')
const iedNames = ref<string[]>([])
const attributes = ref<SclAttribute[]>([])
const selected = ref<SclAttribute[]>([])
const filter = ref('')

const filtered = computed(() => {
  const q = filter.value.trim().toLowerCase()
  if (!q) return attributes.value
  return attributes.value.filter(item =>
    `${item.iedName} ${item.logicalDevice} ${item.logicalNode} ${item.fc} ${item.path} ${item.nodeId}`.toLowerCase().includes(q)
  )
})

watch(() => props.modelValue, open => {
  if (open) deviceId.value = props.defaultDeviceId || props.devices[0]?.id
})

function reset(): void {
  file.value = null
  fileName.value = ''
  error.value = ''
  iedNames.value = []
  attributes.value = []
  selected.value = []
  filter.value = ''
  parsing.value = false
  creating.value = false
  if (fileInput.value) fileInput.value.value = ''
}

function onFile(event: Event): void {
  const input = event.target as HTMLInputElement
  file.value = input.files?.[0] ?? null
  fileName.value = file.value?.name ?? ''
}

function onSelect(rows: SclAttribute[]): void {
  selected.value = rows
}

function selectFiltered(): void {
  selected.value = filtered.value.slice()
}

async function parse(): Promise<void> {
  if (!file.value) return
  parsing.value = true
  error.value = ''
  attributes.value = []
  selected.value = []
  try {
    const result = await tagApi.parseScl(file.value)
    iedNames.value = result.iedNames
    attributes.value = result.attributes
    if (result.attributes.length === 0) error.value = tr('tagsView.sclEmpty')
  } catch (e) {
    error.value = errorMessage(e, tr('tagsView.sclEmpty'))
  } finally { parsing.value = false }
}

async function generate(): Promise<void> {
  if (!deviceId.value || selected.value.length === 0) return
  creating.value = true
  error.value = ''
  try {
    const existing = await tagApi.list({ deviceId: deviceId.value })
    const usedNames = new Set(existing.map(tag => tag.name.toLowerCase()))
    const usedNodes = new Set(existing.map(tag => tag.nodeId))
    const drafts: TagInput[] = []
    let skipped = 0
    for (const item of selected.value) {
      if (usedNodes.has(item.nodeId) || usedNames.has(item.suggestedName.toLowerCase())) {
        skipped++
        continue
      }
      drafts.push({
        ...emptyTagInput(),
        deviceId: deviceId.value,
        name: item.suggestedName,
        area: 'Address',
        address: 0,
        nodeId: item.nodeId,
        dataType: item.dataType as TagInput['dataType'],
        writable: item.writable
      })
      usedNames.add(item.suggestedName.toLowerCase())
      usedNodes.add(item.nodeId)
    }
    let created = 0
    for (let i = 0; i < drafts.length; i += 500) {
      const batch = drafts.slice(i, i + 500)
      const result = await tagApi.batchCreate(deviceId.value, batch)
      created += result.created
    }
    ElMessage.success([
      tr('tagsView.sclCreated', [created]),
      skipped ? tr('tagsView.sclSkipped', [skipped]) : ''
    ].filter(Boolean).join('；'))
    emit('created')
    emit('update:modelValue', false)
  } catch (e) {
    error.value = errorMessage(e, tr('tagsView.sclEmpty'))
  } finally { creating.value = false }
}
</script>

<style scoped>
.toolbar { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; margin: 8px 0; }
.hidden-file { display: none; }
.tiny { font-size: 12px; }
.muted { color: var(--el-text-color-secondary); }
</style>
