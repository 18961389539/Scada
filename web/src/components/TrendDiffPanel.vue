<template>
  <el-drawer v-model="visible" :title="$t('trendDiff.title')" size="min(720px, 100%)" data-test="trend-diff">
    <p class="tiny muted">{{ $t('trendDiff.hint') }}</p>
    <p v-if="resolutionLabel" class="tiny muted" data-test="trend-diff-resolution">{{ $t('trendDiff.resolutionNote', [resolutionLabel]) }}</p>
    <el-alert v-if="traces.length < 2" :title="$t('trendDiff.needTwo')" type="info" :closable="false" show-icon data-test="trend-diff-need-two" />
    <template v-else>
      <div class="diff-pickers">
        <label class="diff-field">
          <span class="tiny muted">{{ $t('trendDiff.curveA') }}</span>
          <el-select v-model="tagA" size="small" data-test="trend-diff-a">
            <el-option v-for="trace in traces" :key="trace.tagId" :label="trace.name" :value="trace.tagId" />
          </el-select>
        </label>
        <label class="diff-field">
          <span class="tiny muted">{{ $t('trendDiff.curveB') }}</span>
          <el-select v-model="tagB" size="small" data-test="trend-diff-b">
            <el-option v-for="trace in traces" :key="trace.tagId" :label="trace.name" :value="trace.tagId" />
          </el-select>
        </label>
      </div>
      <el-alert v-if="sameCurve" :title="$t('trendDiff.sameCurve')" type="info" :closable="false" show-icon data-test="trend-diff-same" />
      <el-alert v-else-if="booleanSelected" :title="$t('trendDiff.booleanNoDiff')" type="warning" :closable="false" show-icon data-test="trend-diff-boolean" />
      <el-alert v-else-if="unitMismatch" :title="$t('trendDiff.unitMismatch', [traceA?.unit || '—', traceB?.unit || '—'])" type="warning" :closable="false" show-icon data-test="trend-diff-unit-mismatch" />

      <template v-if="!sameCurve && !booleanSelected">
        <div class="panel-subtitle">{{ $t('trendDiff.valueDiff') }}</div>
        <el-alert v-if="!diffPoints.length" :title="$t('trendDiff.noOverlap')" type="info" :closable="false" show-icon data-test="trend-diff-empty" />
        <el-descriptions v-else :column="2" border size="small" data-test="trend-diff-summary">
          <el-descriptions-item :label="$t('trendDiff.samples')"><span data-test="trend-diff-count">{{ summary.count }}</span></el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.mean')"><span data-test="trend-diff-mean">{{ signed(summary.mean) }}</span></el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.meanAbs')">{{ formatNumber(summary.meanAbs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.maxAbs')"><span data-test="trend-diff-max-abs">{{ formatNumber(summary.maxAbs) }}</span></el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.min')">{{ signed(summary.min) }}<span v-if="summary.minTs != null" class="tiny muted"> · {{ formatTime(summary.minTs) }}</span></el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.max')">{{ signed(summary.max) }}<span v-if="summary.maxTs != null" class="tiny muted"> · {{ formatTime(summary.maxTs) }}</span></el-descriptions-item>
        </el-descriptions>

        <div class="panel-subtitle">{{ $t('trendDiff.lagAnalysis') }}</div>
        <el-alert v-if="!lag.reliable" :title="$t('trendDiff.lagUnavailable')" :description="lagReasonText" type="info" :closable="false" show-icon data-test="trend-diff-lag-unavailable" />
        <el-descriptions v-else :column="2" border size="small" data-test="trend-diff-lag">
          <el-descriptions-item :label="$t('trendDiff.lag')">
            <strong data-test="trend-diff-lag-value">{{ formatNumber(Math.abs(lag.lagMs ?? 0) / 1000) }} s</strong>
            <span class="lag-direction" data-test="trend-diff-lag-direction">{{ lagDirectionText }}</span>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.correlation')"><span data-test="trend-diff-correlation">{{ formatNumber(lag.correlation ?? 0) }}</span></el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.zeroCorrelation')">{{ formatNumber(lag.zeroLagCorrelation ?? 0) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.pairs')">{{ lag.samples }}</el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.gridStep')">{{ formatNumber(lag.gridStepMs / 1000) }} s</el-descriptions-item>
          <el-descriptions-item :label="$t('trendDiff.maxLag')">{{ formatNumber(lag.maxLagMs / 1000) }} s</el-descriptions-item>
        </el-descriptions>
        <p class="tiny muted diff-note" data-test="trend-diff-lag-note">{{ $t('trendDiff.lagNote') }}</p>
      </template>
    </template>
  </el-drawer>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { HistoryGap, HistoryPoint } from '../types'
import { formatTime } from '../utils'
import { tr } from '../i18n'
import { buildValueDiff, estimateTimeLag, summarizeDiff, type TrendLagReason } from './trendDiff'

interface DiffTrace {
  tagId: number
  name: string
  unit: string
  isBoolean: boolean
  points: HistoryPoint[]
}

const props = defineProps<{
  modelValue: boolean
  traces: DiffTrace[]
  from: number
  to: number
  gaps: HistoryGap[]
  resolutionLabel: string
}>()
const emit = defineEmits<{ 'update:modelValue': [boolean] }>()
const visible = computed({ get: () => props.modelValue, set: value => emit('update:modelValue', value) })
const tagA = ref<number | null>(null)
const tagB = ref<number | null>(null)

function ensureSelection(): void {
  const ids = props.traces.map(trace => trace.tagId)
  if (tagA.value == null || !ids.includes(tagA.value)) tagA.value = ids[0] ?? null
  if (tagB.value == null || !ids.includes(tagB.value) || tagB.value === tagA.value) {
    tagB.value = ids.find(id => id !== tagA.value) ?? ids[1] ?? null
  }
}
watch(() => [props.modelValue, props.traces.map(trace => trace.tagId).join(',')], ensureSelection, { immediate: true })
watch(tagA, (value) => {
  if (value != null && tagB.value === value) tagB.value = props.traces.find(trace => trace.tagId !== value)?.tagId ?? null
})

const traceA = computed(() => props.traces.find(trace => trace.tagId === tagA.value))
const traceB = computed(() => props.traces.find(trace => trace.tagId === tagB.value))
const sameCurve = computed(() => tagA.value != null && tagA.value === tagB.value)
const booleanSelected = computed(() => traceA.value?.isBoolean === true || traceB.value?.isBoolean === true)
const unitMismatch = computed(() => {
  if (!traceA.value || !traceB.value) return false
  return (traceA.value.unit.trim() || '—') !== (traceB.value.unit.trim() || '—')
})

const diffPoints = computed(() => {
  if (sameCurve.value || booleanSelected.value || !traceA.value || !traceB.value) return []
  return buildValueDiff(traceA.value.points, traceB.value.points, {
    from: props.from, to: props.to, gaps: props.gaps, tagIdA: traceA.value.tagId, tagIdB: traceB.value.tagId
  })
})
const summary = computed(() => summarizeDiff(diffPoints.value))
const lag = computed(() => {
  if (sameCurve.value || booleanSelected.value || !traceA.value || !traceB.value) {
    return { lagMs: null, correlation: null, zeroLagCorrelation: null, samples: 0, gridStepMs: 0, maxLagMs: 0, reliable: false, reason: 'insufficient' as TrendLagReason }
  }
  return estimateTimeLag(traceA.value.points, traceB.value.points, {
    from: props.from, to: props.to, gaps: props.gaps, tagIdA: traceA.value.tagId, tagIdB: traceB.value.tagId
  })
})

const lagDirectionText = computed(() => {
  const lagMs = lag.value.lagMs ?? 0
  if (Math.abs(lagMs) < Math.max(1, lag.value.gridStepMs / 2)) return tr('trendDiff.lagMeaningZero')
  return lagMs > 0 ? tr('trendDiff.lagMeaningPositive') : tr('trendDiff.lagMeaningNegative')
})
const lagReasonText = computed(() => {
  const reason = lag.value.reason
  if (reason === 'constant') return tr('trendDiff.reasonConstant')
  if (reason === 'uncorrelated') return tr('trendDiff.reasonUncorrelated')
  return tr('trendDiff.reasonInsufficient')
})

function formatNumber(value: number): string {
  if (!Number.isFinite(value)) return '—'
  return Number(value.toFixed(3)).toString()
}
function signed(value: number): string {
  const text = formatNumber(value)
  return value > 0 ? `+${text}` : text
}
</script>

<style scoped>
.diff-pickers { display: flex; flex-wrap: wrap; gap: 10px 16px; margin: 10px 0; }
.diff-field { display: flex; flex-direction: column; gap: 4px; min-width: 200px; flex: 1 1 220px; }
.panel-subtitle { margin: 14px 0 6px; font-weight: 600; }
.lag-direction { margin-left: 8px; }
.diff-note { margin-top: 8px; }
</style>