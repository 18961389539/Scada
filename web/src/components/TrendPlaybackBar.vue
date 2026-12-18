<template>
  <div v-if="cursorValues.length" class="playback-bar" data-test="playback-bar">
    <el-button
      circle
      size="small"
      :icon="playing ? VideoPause : VideoPlay"
      :title="playing ? $t('trendsView.pause') : $t('trendsView.play')"
      :aria-label="playing ? $t('trendsView.pause') : $t('trendsView.play')"
      data-test="playback-toggle"
      @click="emit('toggle')"
    />
    <el-button text size="small" :icon="RefreshLeft" :title="$t('trendsView.playbackReset')" data-test="playback-reset" @click="emit('reset')" />
    <el-slider
      :model-value="cursorTs"
      class="playback-slider"
      :min="displayFrom"
      :max="displayTo"
      :step="playStep"
      :format-tooltip="formatTime"
      data-test="playback-slider"
      @input="onSlider"
    />
    <span class="mono tiny cursor-time" data-test="cursor-time">{{ formatTime(cursorTs) }}</span>
    <el-button
      size="small"
      :type="compareEnabled ? 'primary' : 'default'"
      :title="$t('trendsView.compareToggleHint')"
      data-test="ab-toggle"
      @click="emit('toggle-compare')"
    >
      {{ $t('trendsView.compareToggle') }}
    </el-button>
    <el-select :model-value="speed" class="playback-speed" size="small" style="width: 92px" data-test="playback-speed" @update:model-value="onSpeed">
      <el-option v-for="item in speeds" :key="item" :label="`${item}×`" :value="item" />
    </el-select>
  </div>

  <div v-if="cursorValues.length && compareEnabled && compareA != null" class="compare-bar" data-test="ab-summary">
    <span class="mono tiny">A {{ formatTime(compareA) }}</span>
    <span class="mono tiny">→ B {{ formatTime(cursorTs) }}</span>
    <span class="mono tiny" data-test="ab-delta">Δt {{ formatSpan(cursorTs - compareA) }}</span>
    <el-button text size="small" data-test="ab-set-a" @click="emit('set-compare-a')">{{ $t('trendsView.compareSetA') }}</el-button>
  </div>

  <div v-if="cursorValues.length" class="playback-values" data-test="playback-values">
    <div v-for="item in cursorValues" :key="item.tagId" class="pv-item" :class="{ 'pv-gap': item.unreliable }" :data-test="`cursor-item-${item.tagId}`">
      <span class="pv-dot" :style="{ background: item.color }" />
      <span class="pv-name">{{ item.name }}</span>
      <span class="pv-value mono" :class="{ 'pv-no-reading': item.unreliable }" data-test="cursor-value">{{ item.displayValue ?? (item.value === null ? '-' : formatValue(item.value, 3)) }}</span>
      <el-tag v-if="item.quality && !item.unreliable" :class="{ 'tag-quiet': item.quality === 'Good' }" :type="qualityType(item.quality)" size="small" effect="plain">{{ qualityLabels[item.quality] }}</el-tag>
      <el-tag v-if="item.sourceLabel" size="small" effect="plain" class="tag-quiet" data-test="cursor-source">{{ item.sourceLabel }}</el-tag>
      <span v-if="item.sourceTime" class="tiny muted mono" data-test="cursor-source-time">{{ item.sourceTime }}</span>
      <span v-if="item.reference" class="tiny muted pv-ref" data-test="cursor-reference">{{ item.reference }}</span>
    </div>
  </div>

  <div v-if="cursorValues.length && compareEnabled && compareValues?.length" class="compare-values" data-test="ab-values">
    <div v-for="item in compareValues" :key="item.tagId" class="cv-item" :data-test="`ab-item-${item.tagId}`">
      <span class="pv-dot" :style="{ background: item.color }" />
      <span class="pv-name">{{ item.name }}</span>
      <span class="mono tiny cv-values">A {{ item.aDisplay }} → B {{ item.bDisplay }}</span>
      <span v-if="item.diffDisplay" class="mono tiny cv-diff" data-test="ab-diff">Δ {{ item.diffDisplay }}</span>
      <span v-else class="tiny muted" data-test="ab-reason">{{ item.reason }}</span>
    </div>
  </div>
</template>

<script setup lang="ts">
import { RefreshLeft, VideoPause, VideoPlay } from '@element-plus/icons-vue'
import type { TrendCompareValue, TrendCursorValue } from './trendCursor'
import { formatTime, formatValue, qualityLabels, qualityType } from '../utils'

const props = defineProps<{
  playing: boolean
  cursorTs: number
  displayFrom: number
  displayTo: number
  playStep: number
  speed: number
  cursorValues: TrendCursorValue[]
  compareEnabled?: boolean
  compareA?: number | null
  compareValues?: TrendCompareValue[]
}>()

const emit = defineEmits<{
  (event: 'toggle'): void
  (event: 'reset'): void
  (event: 'seek', value: number): void
  (event: 'update:speed', value: number): void
  (event: 'toggle-compare'): void
  (event: 'set-compare-a'): void
}>()

const speeds = [1, 10, 60, 300]

function onSlider(value: number | number[]): void {
  emit('seek', Array.isArray(value) ? value[0] : value)
}
function onSpeed(value: number): void {
  emit('update:speed', value)
}
function formatSpan(ms: number): string {
  const total = Math.max(0, Math.round(Math.abs(ms) / 1000))
  const days = Math.floor(total / 86400)
  const pad = (n: number) => String(n).padStart(2, '0')
  const clock = `${pad(Math.floor((total % 86400) / 3600))}:${pad(Math.floor((total % 3600) / 60))}:${pad(total % 60)}`
  return days ? `${days}d ${clock}` : clock
}
void props
</script>
<style scoped>
.playback-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-top: 8px;
  padding: 4px 10px;
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius);
  background: var(--scada-panel-muted);
}
.playback-slider {
  flex: 1;
  min-width: 100px;
  margin: 0 10px;
}
.cursor-time {
  min-width: 150px;
  text-align: right;
}
.compare-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px 12px;
  margin-top: 6px;
  padding: 2px 10px;
  border: 1px dashed var(--scada-border);
  border-radius: var(--scada-radius);
}
.playback-values {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 18px;
  padding: 8px 4px 2px;
}
.pv-item {
  display: inline-flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 4px 6px;
  min-width: 220px;
  max-width: 100%;
}
.pv-dot {
  display: inline-block;
  width: 8px;
  height: 8px;
  border-radius: 50%;
  flex: none;
}
.pv-name {
  color: var(--scada-text-secondary);
  font-size: var(--scada-fs-caption);
}
.pv-value {
  font-weight: 600;
  min-width: 64px;
}
.pv-no-reading { color: var(--scada-warning); }
.pv-ref { flex-basis: 100%; padding-left: 14px; }
.compare-values {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 18px;
  padding: 4px 4px 2px;
}
.cv-item {
  display: inline-flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 4px 6px;
  min-width: 240px;
}
.cv-values { color: var(--scada-text-secondary); }
.cv-diff { font-weight: 600; color: var(--scada-accent-ink); }
@media (max-width: 600px) {
  .playback-bar { display: grid; grid-template-columns: 28px 28px minmax(0, 1fr); }
  .playback-bar > .el-button { margin-left: 0; }
  .playback-slider { grid-column: 1 / -1; grid-row: 2; min-width: 0; width: auto; }
  .cursor-time { grid-column: 1 / -1; grid-row: 3; min-width: 0; text-align: left; }
  .playback-speed { grid-column: 3; grid-row: 1; justify-self: end; }
}
</style>
