<template>
  <el-dialog
    :model-value="modelValue" :title="$t('screenDesignerView.previewTitle', [name])" width="94%" destroy-on-close
    data-test="preview-dialog" @update:model-value="(value: boolean) => emit('update:modelValue', value)" @closed="stopTimer"
  >
    <div class="preview-bar">
      <el-radio-group v-model="mode" size="small" data-test="preview-mode">
        <el-radio-button value="offline">{{ $t('designerEfficiency.previewOffline') }}</el-radio-button>
        <el-radio-button value="live">{{ $t('designerEfficiency.previewLive') }}</el-radio-button>
      </el-radio-group>
      <span class="muted tiny">{{ mode === 'offline' ? $t('designerEfficiency.previewOfflineHint') : $t('designerEfficiency.previewLiveHint') }}</span>
      <span class="spacer" />
      <el-tag v-if="lastMs !== null" size="small" type="info" data-test="preview-render-cost">{{ $t('designerEfficiency.measuredRefresh', [lastMs]) }}</el-tag>
      <el-tag v-if="mode === 'offline'" size="small" type="success">{{ $t('designerEfficiency.previewSimulatedTags', [simulatedCount]) }}</el-tag>
    </div>
    <div class="preview-stage">
      <ScreenRuntime
        v-if="modelValue && mode === 'offline'"
        :preview-document="document" :preview-name="name" offline-simulation :simulation-values="simulationValues"
        @render-cost="onRenderCost"
      />
      <ScreenRuntime
        v-else-if="modelValue"
        :preview-document="document" :preview-name="name"
        @render-cost="onRenderCost"
      />
    </div>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import ScreenRuntime from './ScreenRuntime.vue'
import type { LibraryItem, ScreenDocument } from '../screens/model'
import type { Tag } from '../types'
import { boundTagIds, simulateScreenValues } from '../screens/offlineSimulation'
import { averageRefreshMs } from '../screens/perfAnalysis'

const props = withDefaults(defineProps<{
  modelValue: boolean
  document: ScreenDocument
  name: string
  tags?: Tag[]
  library?: LibraryItem[]
}>(), { tags: () => [], library: () => [] })
const emit = defineEmits<{ 'update:modelValue': [value: boolean]; 'render-cost': [ms: number] }>()

const mode = ref<'offline' | 'live'>('offline')
const elapsed = ref(0)
const lastMs = ref<number | null>(null)
let startedAt = 0
let timer: number | undefined

const simulatedCount = computed(() => boundTagIds(props.document, props.library).length)
const simulationValues = computed(() => simulateScreenValues(props.document, props.tags, props.library, elapsed.value, Date.now()))

function tick(): void { elapsed.value = Date.now() - startedAt }
function startTimer(): void {
  stopTimer()
  startedAt = Date.now(); elapsed.value = 0; lastMs.value = null
  timer = window.setInterval(tick, 400)
}
function stopTimer(): void {
  if (timer !== undefined) { window.clearInterval(timer); timer = undefined }
}
function onRenderCost(ms: number): void {
  lastMs.value = lastMs.value === null ? ms : averageRefreshMs([lastMs.value], ms)
  emit('render-cost', ms)
}
watch(() => props.modelValue, visible => { if (visible) startTimer(); else stopTimer() })
watch(() => props.document, () => { if (props.modelValue) tick() })
onBeforeUnmount(stopTimer)
</script>

<style scoped>
.preview-bar { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; margin-bottom: 8px; }
.preview-bar .spacer { flex: 1; }
.muted { color: var(--scada-text-muted); }
.tiny { font-size: 12px; }
.preview-stage { min-height: 420px; }
</style>