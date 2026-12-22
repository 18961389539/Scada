<script setup lang="ts">
import { computed } from 'vue'
import type { SystemHealthModule } from '../api/systemHealth'
import { formatTime } from '../utils'
import {
  formatHealthMetric,
  healthMetricLabel,
  healthModuleLabel,
  healthStatusLabel,
  healthStatusTagType
} from './healthFormat'
import { healthSnapshotTagType, isStaleHealthSnapshot, type HealthSnapshotState } from './healthFreshness'
import { tr } from '../i18n'

const props = withDefaults(defineProps<{ module: SystemHealthModule; snapshotState?: HealthSnapshotState }>(), {
  snapshotState: 'live'
})
defineEmits<{ (e: 'navigate', path: string): void }>()

const errorCount = computed(() => props.module.issues.filter(x => x.severity === 'error').length)
const warningCount = computed(() => props.module.issues.filter(x => x.severity === 'warning').length)
const snapshotStale = computed(() => isStaleHealthSnapshot(props.snapshotState))
const statusTagType = computed(() => snapshotStale.value
  ? healthSnapshotTagType(props.snapshotState)
  : healthStatusTagType(props.module.status))
const statusTagLabel = computed(() => snapshotStale.value
  ? tr(`healthCenter.snapshot.${props.snapshotState}`)
  : healthStatusLabel(props.module.status))
</script>

<template>
  <section
    class="health-card panel"
    :class="[`is-${module.status}`, snapshotStale ? `is-snapshot-${snapshotState}` : '']"
    :data-test="`health-module-${module.module}`"
    :data-snapshot-state="snapshotState"
  >
    <header class="card-head">
      <div class="card-title">
        <strong>{{ healthModuleLabel(module.module) }}</strong>
        <el-tag
          :type="statusTagType"
          size="small"
          effect="light"
          :title="snapshotStale ? healthStatusLabel(module.status) : undefined"
          :data-test="`health-module-status-${module.module}`"
        >
          {{ statusTagLabel }}
        </el-tag>
      </div>
      <el-button link type="primary" size="small" data-test="health-module-detail" @click="$emit('navigate', module.detailPath)">
        {{ $t('healthCenter.viewDetail') }}
      </el-button>
    </header>

    <div class="card-meta tiny muted">
      <span data-test="health-sampled-at">{{ $t('healthCenter.sampledAt') }}: {{ formatTime(module.sampledAt) }}</span>
      <span>· {{ $t('healthCenter.sampleDuration', [module.durationMs]) }}</span>
      <span v-if="module.timedOut" class="timeout-flag">· {{ $t('healthCenter.timedOut') }}</span>
    </div>

    <div v-if="module.metrics.length" class="metric-grid">
      <div
        v-for="metric in module.metrics"
        :key="metric.key"
        class="metric-tile"
        :class="[metric.kind === 'text' ? 'metric-wide' : '', metric.level ? `level-${metric.level}` : '']"
        :data-test="`health-metric-${metric.key}`"
      >
        <span class="metric-label tiny muted">{{ healthMetricLabel(metric.key) }}</span>
        <span class="metric-value">{{ formatHealthMetric(metric) }}</span>
      </div>
    </div>
    <div v-else class="tiny muted no-metrics">{{ $t('healthCenter.noMetrics') }}</div>

    <div v-if="module.issues.length" class="card-issues">
      <el-tag v-if="errorCount" type="danger" size="small" effect="plain">{{ $t('healthCenter.errorCount', [errorCount]) }}</el-tag>
      <el-tag v-if="warningCount" type="warning" size="small" effect="plain">{{ $t('healthCenter.warningCount', [warningCount]) }}</el-tag>
      <span class="tiny issue-preview">{{ module.issues[0].title }}</span>
    </div>
  </section>
</template>

<style scoped>
.health-card {
  display: flex;
  flex-direction: column;
  gap: 8px;
  border-top: 3px solid var(--el-border-color);
  min-width: 0;
}
.health-card.is-ok { border-top-color: var(--el-color-success); }
.health-card.is-warning { border-top-color: var(--el-color-warning); }
.health-card.is-error, .health-card.is-timeout { border-top-color: var(--el-color-danger); }
.health-card.is-snapshot-delayed {
  border-top-color: var(--el-color-warning);
  background: var(--el-color-warning-light-9);
}
.health-card.is-snapshot-expired {
  border-top-color: var(--el-color-info);
  background: var(--el-fill-color-light);
  filter: grayscale(1);
  opacity: .78;
}
.health-card.is-snapshot-disconnected {
  border-top-color: var(--el-color-danger);
  background: var(--el-color-danger-light-9);
}
.card-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.card-title { display: flex; align-items: center; gap: 8px; min-width: 0; }
.card-title strong { font-size: 15px; }
.card-meta { display: flex; flex-wrap: wrap; gap: 4px; }
.timeout-flag { color: var(--el-color-danger); }
.metric-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(128px, 1fr)); gap: 8px; }
.metric-tile {
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: 8px;
  border: 1px solid var(--el-border-color-lighter);
  border-radius: 6px;
  background: var(--el-fill-color-lighter);
  min-width: 0;
}
.metric-wide { grid-column: 1 / -1; }
.metric-label { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.metric-value { font-size: 14px; font-weight: 600; overflow-wrap: anywhere; }
.metric-tile.level-warning { border-color: var(--el-color-warning-light-5); background: var(--el-color-warning-light-9); }
.metric-tile.level-warning .metric-value { color: var(--el-color-warning-dark-2); }
.metric-tile.level-error { border-color: var(--el-color-danger-light-5); background: var(--el-color-danger-light-9); }
.metric-tile.level-error .metric-value { color: var(--el-color-danger); }
.no-metrics { padding: 6px 0; }
.card-issues { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; padding-top: 6px; border-top: 1px dashed var(--el-border-color-lighter); }
.issue-preview { flex: 1 1 120px; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>