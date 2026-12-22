<template>
  <el-dialog
    :model-value="modelValue" :title="$t('designerEfficiency.tagReplaceTitle')" width="860px" destroy-on-close
    data-test="tag-replace-dialog" @update:model-value="(value: boolean) => emit('update:modelValue', value)"
  >
    <el-form label-width="96px" size="small">
      <el-form-item :label="$t('designerEfficiency.mappingMode')">
        <el-radio-group v-model="kind" data-test="tag-replace-kind">
          <el-radio-button value="prefix">{{ $t('designerEfficiency.modePrefix') }}</el-radio-button>
          <el-radio-button value="device">{{ $t('designerEfficiency.modeDevice') }}</el-radio-button>
          <el-radio-button value="station">{{ $t('designerEfficiency.modeStation') }}</el-radio-button>
        </el-radio-group>
      </el-form-item>
      <el-form-item :label="$t('designerEfficiency.source')">
        <el-select v-if="kind === 'device'" v-model="source" filterable :aria-label="$t('designerEfficiency.source')" data-test="tag-replace-source">
          <el-option v-for="device in devices" :key="device.id" :value="String(device.id)" :label="`${device.name} (#${device.id})`" />
        </el-select>
        <el-select v-else-if="kind === 'station'" v-model="source" filterable :aria-label="$t('designerEfficiency.source')" data-test="tag-replace-source">
          <el-option v-for="station in stations" :key="station" :value="String(station)" :label="$t('designerEfficiency.stationOption', [station])" />
        </el-select>
        <el-input v-else v-model="source" :placeholder="$t('designerEfficiency.prefixPlaceholder')" :aria-label="$t('designerEfficiency.source')" data-test="tag-replace-source" />
      </el-form-item>
      <el-form-item :label="$t('designerEfficiency.target')">
        <el-select v-if="kind === 'device'" v-model="target" filterable :aria-label="$t('designerEfficiency.target')" data-test="tag-replace-target">
          <el-option v-for="device in devices" :key="device.id" :value="String(device.id)" :label="`${device.name} (#${device.id})`" />
        </el-select>
        <el-select v-else-if="kind === 'station'" v-model="target" filterable :aria-label="$t('designerEfficiency.target')" data-test="tag-replace-target">
          <el-option v-for="station in stations" :key="station" :value="String(station)" :label="$t('designerEfficiency.stationOption', [station])" />
        </el-select>
        <el-input v-else v-model="target" :placeholder="$t('designerEfficiency.targetPrefixPlaceholder')" :aria-label="$t('designerEfficiency.target')" data-test="tag-replace-target" />
      </el-form-item>
    </el-form>

    <el-alert v-if="ruleReady && !result.pairs.length" :title="$t('designerEfficiency.noMappedTags')" type="warning" :closable="false" show-icon data-test="tag-replace-empty" />
    <template v-else-if="ruleReady">
      <div class="summary-row">
        <el-tag type="primary">{{ $t('designerEfficiency.mappedTags', [result.pairs.length]) }}</el-tag>
        <el-tag :type="plan.changes.length ? 'warning' : 'info'" data-test="tag-replace-change-count">{{ $t('designerEfficiency.affectedReferences', [plan.nodeIds.length, plan.changes.length]) }}</el-tag>
        <el-tag v-if="result.unresolved.length" type="danger" data-test="tag-replace-unresolved">{{ $t('designerEfficiency.unresolvedTags', [result.unresolved.length]) }}</el-tag>
      </div>
      <div v-if="plan.changes.length" class="preview-wrap" data-test="tag-replace-preview">
        <table class="preview-table">
          <thead>
            <tr>
              <th>{{ $t('designerEfficiency.control') }}</th>
              <th>{{ $t('designerEfficiency.reference') }}</th>
              <th>{{ $t('designerEfficiency.before') }}</th>
              <th>{{ $t('designerEfficiency.after') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(change, index) in plan.changes" :key="`${change.nodeId}-${change.slot}-${change.detail}-${index}`" :data-slot="change.slot">
              <td>{{ change.nodeLabel }}</td>
              <td>{{ $t(`designerEfficiency.slot.${change.slot}`) }}<template v-if="change.detail"> · {{ change.detail }}</template></td>
              <td>{{ tagName(change.fromTagId) }}</td>
              <td>{{ tagName(change.toTagId) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-if="result.unresolved.length" class="unresolved" data-test="tag-replace-unresolved-list">
        <p class="muted tiny">{{ $t('designerEfficiency.unresolvedHint') }}</p>
        <ul>
          <li v-for="item in result.unresolved.slice(0, 8)" :key="item.tag.id">{{ item.tag.name }} · {{ $t(`designerEfficiency.unresolved.${item.reason}`) }}</li>
          <li v-if="result.unresolved.length > 8">… {{ $t('designerEfficiency.moreItems', [result.unresolved.length - 8]) }}</li>
        </ul>
      </div>
      <p class="muted tiny">{{ $t('designerEfficiency.tagReplaceHint') }}</p>
    </template>
    <template #footer>
      <el-button @click="emit('update:modelValue', false)">{{ $t('screenDesignerView.cancel') }}</el-button>
      <el-button type="primary" :disabled="!plan.changes.length" data-test="tag-replace-apply" @click="apply">{{ $t('designerEfficiency.applyReplace') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { Device, Tag } from '../types'
import type { ScreenDocument } from '../screens/model'
import { buildTagMapping, planTagReplace, type TagReplaceKind } from '../screens/tagBatchReplace'

const props = withDefaults(defineProps<{
  modelValue: boolean
  document: ScreenDocument
  tags?: Tag[]
  devices?: Device[]
}>(), { tags: () => [], devices: () => [] })
const emit = defineEmits<{ 'update:modelValue': [value: boolean]; apply: [mapping: Record<number, number>] }>()

const kind = ref<TagReplaceKind>('prefix')
const source = ref('')
const target = ref('')
const stations = computed(() => [...new Set(props.devices.map(device => device.stationNumber))].sort((a, b) => a - b))
const ruleReady = computed(() => source.value.trim().length > 0 && target.value.trim().length > 0 && source.value.trim() !== target.value.trim())
const result = computed(() => ruleReady.value
  ? buildTagMapping(props.tags, props.devices, { kind: kind.value, source: source.value, target: target.value })
  : { mapping: {}, pairs: [], unresolved: [] })
const plan = computed(() => planTagReplace(props.document, result.value.mapping, props.tags))
const tagNames = computed(() => new Map(props.tags.map(tag => [tag.id, tag.name])))
function tagName(id: number): string { return tagNames.value.get(id) ?? `#${id}` }
function apply(): void {
  if (!plan.value.changes.length) return
  emit('apply', { ...result.value.mapping })
  emit('update:modelValue', false)
}
watch(kind, () => { source.value = ''; target.value = '' })
</script>

<style scoped>
.summary-row { display: flex; flex-wrap: wrap; gap: 8px; margin: 4px 0 8px; }
.preview-wrap { max-height: 300px; overflow: auto; border: 1px solid var(--scada-border); border-radius: 6px; }
.preview-table { width: 100%; border-collapse: collapse; font-size: 12px; }
.preview-table th, .preview-table td { padding: 4px 8px; border-bottom: 1px solid var(--scada-border); text-align: left; }
.preview-table th { position: sticky; top: 0; background: var(--scada-panel-muted); z-index: 1; }
.unresolved ul { margin: 4px 0 0; padding-left: 18px; font-size: 12px; color: var(--scada-warning); }
.muted { color: var(--scada-text-muted); }
.tiny { font-size: 12px; }
</style>