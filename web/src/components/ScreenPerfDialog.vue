<template>
  <el-dialog
    :model-value="modelValue" :title="$t('designerEfficiency.performanceTitle')" width="760px" destroy-on-close
    data-test="performance-dialog" @update:model-value="(value: boolean) => emit('update:modelValue', value)"
  >
    <div class="perf-stats" data-test="performance-stats">
      <div class="stat"><span>{{ $t('designerEfficiency.controlCount') }}</span><strong>{{ report.nodeCount }}</strong></div>
      <div class="stat"><span>{{ $t('designerEfficiency.expandedCount') }}</span><strong>{{ report.expandedNodeCount }}</strong></div>
      <div class="stat"><span>{{ $t('designerEfficiency.boundTags') }}</span><strong>{{ report.boundTagCount }}</strong></div>
      <div class="stat"><span>{{ $t('designerEfficiency.estimatedRefresh') }}</span><strong>{{ report.estimatedRefreshMs }} ms</strong></div>
      <div class="stat"><span>{{ $t('designerEfficiency.measuredRefreshLabel') }}</span><strong data-test="performance-measured">{{ measuredText }}</strong></div>
    </div>
    <p class="muted tiny">{{ $t('designerEfficiency.performanceHint') }}</p>
    <el-table :data="report.hotspots.slice(0, 20)" size="small" max-height="360" data-test="performance-hotspots">
      <el-table-column type="index" label="#" width="44" />
      <el-table-column :label="$t('designerEfficiency.control')" min-width="180">
        <template #default="{ row }">{{ row.label }} <small class="muted">#{{ row.nodeId.slice(0, 6) }}</small></template>
      </el-table-column>
      <el-table-column prop="type" :label="$t('designerEfficiency.type')" width="110" />
      <el-table-column :label="$t('designerEfficiency.estimateCost')" width="110">
        <template #default="{ row }">{{ row.costMs }} ms</template>
      </el-table-column>
      <el-table-column :label="$t('designerEfficiency.share')" width="80">
        <template #default="{ row }">{{ row.share }}%</template>
      </el-table-column>
      <el-table-column :label="$t('designerEfficiency.reasons')" min-width="180">
        <template #default="{ row }">
          <el-tag v-for="reason in row.reasons" :key="reason" size="small" type="info" class="reason-tag">{{ $t(`designerEfficiency.reason.${reason}`) }}</el-tag>
          <span v-if="!row.reasons.length" class="muted">—</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('designerEfficiency.locate')" width="80">
        <template #default="{ row }">
          <el-button link type="primary" size="small" :data-test="`performance-locate-${row.nodeId}`" @click="locate(row.nodeId)">{{ $t('designerEfficiency.locate') }}</el-button>
        </template>
      </el-table-column>
    </el-table>
    <p class="muted tiny">{{ $t('designerEfficiency.performanceHotspotsNote', [Math.min(20, report.hotspots.length), report.hotspots.length]) }}</p>
    <template #footer>
      <el-button @click="emit('update:modelValue', false)">{{ $t('publishValidation.close') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { LibraryItem, ScreenDocument } from '../screens/model'
import { analyzeScreenPerformance } from '../screens/perfAnalysis'

const props = withDefaults(defineProps<{
  modelValue: boolean
  document: ScreenDocument
  library?: LibraryItem[]
  measuredRefreshMs?: number | null
}>(), { library: () => [], measuredRefreshMs: null })
const emit = defineEmits<{ 'update:modelValue': [value: boolean]; locate: [nodeId: string] }>()

const report = computed(() => analyzeScreenPerformance(props.document, props.library))
const measuredText = computed(() => props.measuredRefreshMs == null ? '—' : `${props.measuredRefreshMs} ms`)
function locate(nodeId: string): void {
  emit('locate', nodeId)
  emit('update:modelValue', false)
}
</script>

<style scoped>
.perf-stats { display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); gap: 8px; margin-bottom: 8px; }
.stat { display: flex; flex-direction: column; gap: 4px; padding: 10px; border: 1px solid var(--scada-border); border-radius: 6px; background: var(--scada-panel-muted); }
.stat span { font-size: 12px; color: var(--scada-text-muted); }
.stat strong { font-size: 18px; }
.reason-tag { margin: 2px 4px 2px 0; }
.muted { color: var(--scada-text-muted); }
.tiny { font-size: 12px; }
</style>