<template>
  <el-dialog
    :model-value="modelValue" :title="$t('designerEfficiency.deviceTemplateTitle')" width="960px" destroy-on-close
    data-test="device-template-dialog" @update:model-value="(value: boolean) => emit('update:modelValue', value)"
  >
    <el-form label-width="96px" size="small" class="template-form">
      <el-form-item :label="$t('designerEfficiency.template')">
        <el-select v-model="templateKey" filterable :aria-label="$t('designerEfficiency.template')" data-test="device-template-select">
          <el-option v-for="item in templateItems" :key="item.key" :value="item.key" :label="`${item.name} (${item.key})`" />
        </el-select>
        <span v-if="!templateItems.length" class="muted tiny">{{ $t('designerEfficiency.noTemplates') }}</span>
      </el-form-item>
      <template v-if="selectedTemplate">
        <el-form-item :label="$t('designerEfficiency.parameters')">
          <div class="param-chips" data-test="device-template-params">
            <el-tag v-for="param in parameters" :key="`${param.kind}-${param.key}`" size="small" :type="param.kind === 'tag' ? 'primary' : 'success'">
              {{ param.key }} · {{ param.kind === 'tag' ? $t('designerEfficiency.paramTag') : $t('designerEfficiency.paramText') }}
            </el-tag>
          </div>
        </el-form-item>
        <el-form-item :label="$t('designerEfficiency.autoMap')">
          <el-button size="small" data-test="device-template-automap" @click="autoMap">{{ $t('designerEfficiency.autoMapDevices', [devices.length]) }}</el-button>
          <el-button size="small" data-test="device-template-add-row" @click="addRow">{{ $t('designerEfficiency.addRow') }}</el-button>
          <el-button size="small" :disabled="!rows.length" data-test="device-template-clear" @click="rows = []">{{ $t('designerEfficiency.clearRows') }}</el-button>
          <span class="muted tiny">{{ $t('designerEfficiency.rowsSummary', [completeCount, rows.length]) }}</span>
        </el-form-item>
        <el-form-item :label="$t('designerEfficiency.layout')">
          <div class="layout-fields">
            <label>X <el-input-number v-model="layout.x" :min="0" :max="7600" :controls="false" /></label>
            <label>Y <el-input-number v-model="layout.y" :min="0" :max="4200" :controls="false" /></label>
            <label>{{ $t('designerEfficiency.columns') }} <el-input-number v-model="layout.columns" :min="1" :max="20" /></label>
            <label>{{ $t('designerEfficiency.gapX') }} <el-input-number v-model="layout.gapX" :min="0" :max="2000" :controls="false" /></label>
            <label>{{ $t('designerEfficiency.gapY') }} <el-input-number v-model="layout.gapY" :min="0" :max="2000" :controls="false" /></label>
          </div>
        </el-form-item>
      </template>
    </el-form>
    <div v-if="selectedTemplate" class="rows-wrap" data-test="device-template-rows">
      <table class="rows-table">
        <thead>
          <tr>
            <th>#</th>
            <th v-for="param in textParams" :key="param.key">{{ param.key }}</th>
            <th v-for="param in tagParams" :key="param.key">{{ param.key }}</th>
            <th />
          </tr>
        </thead>
        <tbody>
          <tr v-for="(row, index) in rows" :key="row.key" :class="{ incomplete: !isComplete(row) }" data-test="device-template-row">
            <td>{{ index + 1 }}</td>
            <td v-for="param in textParams" :key="param.key">
              <el-input :model-value="row.textParams[param.key] ?? ''" :aria-label="param.key" :data-test="`row-text-${param.key}`" @update:model-value="(value: string) => row.textParams[param.key] = value" />
            </td>
            <td v-for="param in tagParams" :key="param.key">
              <TagSelect
                :model-value="row.bindings[param.key] ?? null" :tags="tags" :devices="devices"
                :label-formatter="labelFormatter" :aria-label="param.key" :data-test="`row-tag-${param.key}`"
                @update:model-value="(value: number | null | undefined) => row.bindings[param.key] = value ?? null"
              />
            </td>
            <td><el-button link type="danger" :aria-label="$t('hmi.remove')" @click="rows.splice(index, 1)">×</el-button></td>
          </tr>
          <tr v-if="!rows.length"><td :colspan="parameters.length + 2" class="muted empty">{{ $t('designerEfficiency.noRowsHint') }}</td></tr>
        </tbody>
      </table>
    </div>
    <p v-if="message" class="muted tiny" data-test="device-template-message">{{ message }}</p>
    <p v-if="selectedTemplate" class="muted tiny">{{ $t('designerEfficiency.deviceTemplateHint') }}</p>
    <template #footer>
      <span class="footer-summary muted tiny">{{ $t('designerEfficiency.willGenerate', [completeCount]) }}</span>
      <el-button @click="emit('update:modelValue', false)">{{ $t('screenDesignerView.cancel') }}</el-button>
      <el-button type="primary" :disabled="!completeCount" data-test="device-template-generate" @click="generate">{{ $t('designerEfficiency.generateInstances') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import TagSelect from './TagSelect.vue'
import type { Device, Tag } from '../types'
import type { LibraryItem, ScreenDocument, ScreenNode } from '../screens/model'
import { generateTemplateInstances, rowComplete, suggestInstanceRows, emptyInstanceRow, type TemplateInstanceRow, type TemplateLayout } from '../screens/deviceTemplates'
import { templateParameters } from '../screens/templateParams'
import { tr } from '../i18n'

const props = withDefaults(defineProps<{
  modelValue: boolean
  templates: LibraryItem[]
  devices?: Device[]
  tags?: Tag[]
  document?: ScreenDocument | null
  selectedTemplateKey?: string | null
  tagLabel?: (tag: Tag) => string
}>(), { devices: () => [], tags: () => [], document: null, selectedTemplateKey: null })
const emit = defineEmits<{ 'update:modelValue': [value: boolean]; generate: [nodes: ScreenNode[]] }>()

const templateKey = ref('')
const rows = ref<TemplateInstanceRow[]>([])
const layout = ref<TemplateLayout>({ x: 40, y: 40, columns: 5, gapX: 24, gapY: 24 })
const message = ref('')
const templateItems = computed(() => props.templates.filter(item => item.kind === 'template' && item.document))
const selectedTemplate = computed(() => templateItems.value.find(item => item.key === templateKey.value) ?? null)
const parameters = computed(() => selectedTemplate.value ? templateParameters(selectedTemplate.value) : [])
const textParams = computed(() => parameters.value.filter(param => param.kind === 'text'))
const tagParams = computed(() => parameters.value.filter(param => param.kind === 'tag'))
const completeCount = computed(() => selectedTemplate.value ? rows.value.filter(row => rowComplete(selectedTemplate.value!, row)).length : 0)
const labelFormatter = (tag: Tag): string => props.tagLabel ? props.tagLabel(tag) : tag.name

function isComplete(row: TemplateInstanceRow): boolean { return !!selectedTemplate.value && rowComplete(selectedTemplate.value, row) }
function addRow(): void { if (selectedTemplate.value) rows.value.push(emptyInstanceRow(selectedTemplate.value)) }
function autoMap(): void {
  const template = selectedTemplate.value; if (!template) return
  rows.value = suggestInstanceRows(template, props.devices, props.tags)
  message.value = rows.value.length ? '' : tr('designerEfficiency.autoMapEmpty')
}
function generate(): void {
  const template = selectedTemplate.value; if (!template) return
  const complete = rows.value.filter(row => rowComplete(template, row))
  if (!complete.length) return
  emit('generate', generateTemplateInstances(template, complete, layout.value))
  emit('update:modelValue', false)
}
watch(() => props.modelValue, visible => {
  if (!visible) return
  const preferred = props.selectedTemplateKey && templateItems.value.some(item => item.key === props.selectedTemplateKey) ? props.selectedTemplateKey : templateItems.value[0]?.key ?? ''
  templateKey.value = templateItems.value.some(item => item.key === templateKey.value) ? templateKey.value : preferred
  message.value = ''
})
watch(templateKey, () => { rows.value = []; message.value = '' })
</script>

<style scoped>
.template-form :deep(.el-select) { width: 100%; }
.param-chips { display: flex; flex-wrap: wrap; gap: 4px; }
.layout-fields { display: flex; flex-wrap: wrap; gap: 8px; }
.layout-fields label { display: inline-flex; align-items: center; gap: 4px; font-size: 12px; color: var(--scada-text-muted); }
.layout-fields :deep(.el-input-number) { width: 84px; }
.rows-wrap { max-height: 340px; overflow: auto; border: 1px solid var(--scada-border); border-radius: 6px; margin-top: 8px; }
.rows-table { width: 100%; border-collapse: collapse; font-size: 12px; }
.rows-table th, .rows-table td { padding: 4px 6px; border-bottom: 1px solid var(--scada-border); text-align: left; vertical-align: middle; }
.rows-table th { position: sticky; top: 0; background: var(--scada-panel-muted); z-index: 1; white-space: nowrap; }
.rows-table tr.incomplete td { background: rgba(245, 159, 0, .08); }
.rows-table :deep(.el-select), .rows-table :deep(.el-input) { width: 100%; min-width: 120px; }
.empty { text-align: center; padding: 20px !important; }
.footer-summary { margin-right: 12px; }
.muted { color: var(--scada-text-muted); }
.tiny { font-size: 12px; }
</style>