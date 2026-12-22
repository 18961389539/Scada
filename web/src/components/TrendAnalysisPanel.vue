<template>
  <div v-if="show" v-loading="loading" class="analysis" data-test="history-analysis">
    <div class="analysis-head">
      <span class="analysis-title">{{ $t('trendsView.analysisTitle') }}</span>
      <span class="tiny muted">{{ $t('trendsView.analysisHint') }}</span>
      <span class="spacer" />
      <el-tag v-if="rows.length" class="tag-quiet" :type="undefined" size="small">{{ $t('trendsView.coverageSummary', [coverageSummary]) }}</el-tag>
    </div>
    <p v-if="scopeHint" class="tiny muted" data-test="trend-analysis-scope">{{ scopeHint }}</p>

    <el-alert v-if="!canAnalyze" :title="$t('trendsView.analysisLimit')" type="info" :closable="false" show-icon />
    <template v-else>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="trend-analysis-error" />
      <el-table v-if="rows.length" :data="rows" size="small" class="analysis-table" data-test="analysis-table">
        <el-table-column :label="$t('trendsView.tag')" min-width="210" show-overflow-tooltip>
          <template #default="{ row }">
            <span class="pv-dot" :style="{ background: row.color }" />
            {{ row.name }}
          </template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.weightedAvg')" width="130" align="right" show-overflow-tooltip>
          <template #default="{ row }">
            <span class="mono">{{ row.timeWeightedAvg === null ? '-' : formatValue(row.timeWeightedAvg, 3) }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.min')" width="100" align="right" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ formatValue(row.min, 3) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.max')" width="100" align="right" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ formatValue(row.max, 3) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.integral')" width="140" align="right" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ formatValue(row.integralHours, 4) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.coverage')" width="100" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ row.coverage }}%</template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.simulatedDuration')" width="120" align="right" show-overflow-tooltip>
          <template #default="{ row }">
            <span class="mono">{{ row.simulatedMs ? (row.simulatedMs / 1000).toFixed(1) + ' s' : '-' }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.samples')" width="110" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ row.goodSamples }} / {{ row.samples }}</template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.stdDev')" width="110" align="right" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ row.stdDev === null ? '-' : formatValue(row.stdDev, 4) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.slopePerHour')" width="120" align="right" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ row.slopePerHour === null ? '-' : formatValue(row.slopePerHour, 4) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('trendsView.maxRatePerMinute')" width="140" align="right" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ row.maxRatePerMinute === null ? '-' : formatValue(row.maxRatePerMinute, 4) }}</span></template>
        </el-table-column>
      </el-table>

      <div v-if="gaps.length" class="analysis-gaps" data-test="analysis-gaps">
        <div class="tiny muted">{{ $t('trendsView.gapLayerTitle') }} · {{ gapLayerSummary }}</div>
        <ul>
          <li v-for="(gap, index) in gaps" :key="index" :data-test="`analysis-gap-${gap.kind}`">
            {{ gapKindLabel(gap.kind) }}
            <span class="mono">{{ formatTime(gap.from) }} ~ {{ formatTime(gap.to) }}</span>
            <el-tag v-if="gap.rangeConfidence === 'Estimated'" size="small" type="warning" data-test="gap-estimated">{{ $t('trendsView.gapRangeEstimatedShort') }}</el-tag>
            <el-tag v-if="gap.recoveryStatus === 'Completed'" size="small" type="success" data-test="gap-recovered">{{ $t('trendsView.gapRecovered') }}</el-tag>
            <el-tag v-else-if="gap.recoveryStatus === 'Pending'" size="small" type="danger" data-test="gap-recovery-pending">{{ $t('trendsView.gapRecoveryPendingShort') }}</el-tag>
            <span v-if="gap.lostSamples != null" class="tiny muted">{{ $t('trendsView.gapLostSamples', [gap.lostSamples]) }}</span>
            <span v-if="gap.diagnosticEvents" class="tiny muted">{{ $t('trendsView.gapDiagnosticEvents', [gap.diagnosticEvents]) }}</span>
            <span v-if="gap.tagId != null" class="tiny muted">#{{ gap.tagId }}</span>
            <span v-if="gap.deviceId != null" class="tiny muted">{{ $t('trendsView.tag') }} D{{ gap.deviceId }}</span>
            <span v-if="gap.rangeConfidence === 'Estimated'" class="tiny muted" data-test="gap-estimated-hint">（{{ $t('trendsView.gapRangeEstimated') }}）</span>
            <span v-if="gap.detail" class="tiny muted">{{ gap.detail }}</span>
            <span v-if="gap.eventId" class="tiny muted">{{ gap.eventId }}</span>
          </li>
        </ul>
        <p class="tiny muted">{{ $t('trendsView.lossGapsHint') }}</p>
        <p class="tiny muted">{{ $t('trendsView.gapLegendEstimated') }} · {{ $t('trendsView.gapLegendRecovered') }}</p>
      </div>

      <div v-if="holds.length" class="analysis-holds" data-test="analysis-holds">
        <div class="tiny muted">{{ $t('trendsView.holdEvidenceTitle') }}</div>
        <ul>
          <li v-for="(hold, index) in holds" :key="index">
            {{ holdEvidenceLabel(hold) }}
          </li>
        </ul>
        <p class="tiny muted">{{ $t('trendsView.holdEvidenceHint') }}</p>
      </div>

      <template v-if="rows.length">
        <div class="quality-legend-line">
          <span v-for="item in qualities" :key="item"><i class="quality-swatch" :class="`q-${item}`" />{{ qualityLabels[item] }}</span>
          <span><i class="quality-swatch q-Simulated" />{{ $t('trendsView.qualitySimulated') }}</span>
          <span class="spacer" />
          <span>{{ $t('trendsView.qualityHint') }}</span>
        </div>
        <div v-for="row in rows" :key="row.tagId" class="quality-row" :data-test="`quality-${row.tagId}`">
          <span class="quality-name" :title="row.name">{{ row.name }}</span>
          <div class="quality-strip">
            <span
              v-for="(interval, index) in row.quality"
              :key="index"
              class="quality-seg"
              :class="interval.simulated ? 'q-Simulated' : `q-${interval.quality}`"
              :style="{ left: percent(interval.from), width: qualityWidth(interval.from, interval.to) }"
              :title="`${interval.simulated ? $t('trendsView.qualitySimulated') : qualityLabels[interval.quality]} · ${formatTime(interval.from)} ~ ${formatTime(interval.to)}`"
            />
          </div>
          <span v-if="row.qualityTruncated" class="tiny muted">{{ $t('trendsView.qualityTruncated') }}</span>
        </div>
      </template>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { HistoryGap, HistoryHoldEvidence, HistoryQualityInterval, TagQuality } from '../types'
import { formatTime, formatValue, qualityLabels } from '../utils'
import { tr } from '../i18n'

export interface TrendAnalysisRow {
  tagId: number
  name: string
  color: string
  timeWeightedAvg: number | null
  min: number | null
  max: number | null
  integralHours: number | null
  coverage: number
  goodSamples: number
  samples: number
  simulatedMs: number
  stdDev: number | null
  slopePerHour: number | null
  maxRatePerMinute: number | null
  quality: HistoryQualityInterval[]
  qualityTruncated: boolean
}

const props = defineProps<{
  show: boolean
  loading: boolean
  error: string
  canAnalyze: boolean
  coverageSummary: string
  scopeHint?: string
  qualities: TagQuality[]
  rows: TrendAnalysisRow[]
  displayFrom: number
  displayTo: number
  gaps?: HistoryGap[]
  holds?: HistoryHoldEvidence[]
}>()

const gaps = computed(() => props.gaps ?? [])
const holds = computed(() => props.holds ?? [])
const gapLayerSummary = computed(() => tr('trendsView.gapLayerSummary', [
  gaps.value.length,
  gaps.value.reduce((sum, gap) => sum + (gap.lostSamples ?? 0), 0),
  gaps.value.reduce((sum, gap) => sum + (gap.diagnosticEvents ?? 0), 0),
  gaps.value.filter(gap => gap.rangeConfidence === 'Estimated').length
]))
function gapKindLabel(kind: HistoryGap['kind']): string {
  const key = ({
    BadQuality: 'trendsView.gapBadQuality',
    InvalidQuality: 'trendsView.gapInvalidQuality',
    Missing: 'trendsView.gapMissing',
    Rejected: 'trendsView.gapRejected',
    SampleRejected: 'trendsView.gapSampleRejected',
    GapMarkerRejected: 'trendsView.gapGapMarkerRejected',
    SpoolDropped: 'trendsView.gapSpoolDropped',
    DatabaseFailure: 'trendsView.gapDatabaseFailure',
    DeviceOffline: 'trendsView.gapDeviceOffline',
    RecoveryPending: 'trendsView.gapRecoveryPending',
    RecoveryCompleted: 'trendsView.gapRecoveryCompleted',
    Quarantined: 'trendsView.gapQuarantined',
    Simulated: 'trendsGap.simulated',
    Disconnected: 'trendsView.gapDisconnected'
  } as const satisfies Record<HistoryGap['kind'], string>)[kind]
  return tr(key)
}
function holdEvidenceLabel(hold: HistoryHoldEvidence): string {
  return tr('trendsView.holdEvidenceItem', [hold.tagId, formatValue(hold.value, 3), formatTime(hold.from), formatTime(hold.to), formatTime(hold.sampleTs), hold.archiveMode])
}
function percent(ts: number): string {
  if (props.displayTo <= props.displayFrom) return '0%'
  return `${Math.min(100, Math.max(0, ((ts - props.displayFrom) / (props.displayTo - props.displayFrom)) * 100))}%`
}
function qualityWidth(start: number, end: number): string {
  const span = props.displayTo - props.displayFrom
  if (span <= 0) return '0%'
  const width = Math.min(props.displayTo, end) - Math.max(props.displayFrom, start)
  return `${Math.max(0, width / span * 100)}%`
}
</script>

<style scoped>
.pv-dot {
  display: inline-block;
  width: 8px;
  height: 8px;
  border-radius: 50%;
  flex: none;
}
.analysis {
  margin-top: 12px;
  padding-top: 10px;
  border-top: 1px solid var(--scada-border);
}
.analysis-head {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-bottom: 6px;
}
.analysis-title { font-weight: 600; }
.analysis-table { margin-bottom: 8px; }
.quality-legend-line {
  display: flex;
  align-items: center;
  gap: 14px;
  margin: 2px 0 6px;
  color: var(--scada-text-muted);
  font-size: var(--scada-fs-caption);
}
.quality-swatch {
  display: inline-block;
  width: 10px;
  height: 10px;
  border-radius: 2px;
  margin-right: 4px;
  vertical-align: -1px;
}
.quality-row {
  display: flex;
  align-items: center;
  gap: 10px;
  margin: 3px 0;
}
.quality-name {
  width: 210px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: var(--scada-fs-caption);
}
.quality-strip {
  position: relative;
  flex: 1;
  height: 12px;
  border-radius: 2px;
  overflow: hidden;
  background: var(--scada-panel-muted);
}
.quality-seg {
  position: absolute;
  top: 0;
  bottom: 0;
  min-width: 1px;
}
.q-Good { background: var(--scada-border-strong); }
.q-Bad { background: #d4380d; }
.q-CommFailure { background: #722ed1; }
.q-Uncertain { background: #d48806; }
.q-Simulated { background: #0ea5e9; }
</style>