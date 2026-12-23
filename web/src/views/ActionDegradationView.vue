<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import {
  actionDegradationApi,
  type ActionDegradationDetail,
  type ActionDegradationItem,
  type ActionDegradationReport,
  type ActionOperatingContext,
  type ActionHealthStatus
} from '../api/actionDegradation'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'
import { formatTime } from '../utils'

type Source = 'live' | 'demo'

const REFRESH_MS = 15_000
const PENALTY_CODES = new Set(['degradation', 'trend', 'tail', 'shift', 'variability', 'timeout'])
const STATUS_META: Record<ActionHealthStatus, { emoji: string; tone: string; color: string }> = {
  Normal: { emoji: '🟢', tone: 'normal', color: '#22c55e' },
  Watch: { emoji: '🟡', tone: 'watch', color: '#eab308' },
  Warning: { emoji: '🟠', tone: 'warning', color: '#f97316' },
  Critical: { emoji: '🔴', tone: 'critical', color: '#ef4444' },
  NoData: { emoji: '⚪', tone: 'nodata', color: '#94a3b8' }
}

const source = ref<Source>('live')
const autoRefresh = ref(true)
const loading = ref(false)
const error = ref('')
const report = ref<ActionDegradationReport | null>(null)
const drawerOpen = ref(false)
const selectedRow = ref<ActionDegradationItem | null>(null)
const detail = ref<ActionDegradationDetail | null>(null)
const detailLoading = ref(false)
let timer: number | undefined
let disposed = false
let requestSeq = 0

const items = computed(() => report.value?.items ?? [])
const summary = computed(() => report.value?.summary ?? null)
const activeItem = computed(() => detail.value?.item ?? selectedRow.value)
const isDemo = computed(() => source.value === 'demo' || report.value?.basis === 'demo-synthetic')
const generatedText = computed(() =>
  report.value ? tr('actionDegradation.generatedAt', [formatTime(report.value.generatedTs)]) : '')

const sparkline = computed(() => {
  const item = activeItem.value
  const values = item?.recentDurationsMs ?? []
  if (!item || values.length === 0) return null
  const width = 600
  const height = 140
  const pad = 10
  const ewma = item.ewmaSeriesMs ?? []
  const all = [...values, ...ewma, item.baseline.baselineMs].filter(v => Number.isFinite(v))
  let min = Math.min(...all)
  let max = Math.max(...all)
  if (max - min < 1e-6) {
    max += 1
    min -= 1
  }
  const span = max - min
  const x = (i: number, n: number) => pad + (n <= 1 ? 0 : (i * (width - pad * 2)) / (n - 1))
  const y = (v: number) => pad + ((max - v) / span) * (height - pad * 2)
  const points = values.map((v, i) => `${x(i, values.length).toFixed(1)},${y(v).toFixed(1)}`).join(' ')
  const ewmaPoints = ewma.length
    ? ewma.map((v, i) => `${x(i, ewma.length).toFixed(1)},${y(v).toFixed(1)}`).join(' ')
    : ''
  return { width, height, points, ewmaPoints, baselineY: y(item.baseline.baselineMs), min, max }
})

function statusMeta(status: ActionHealthStatus) {
  return STATUS_META[status] ?? STATUS_META.NoData
}

function statusLabel(status: ActionHealthStatus) {
  return tr(`actionDegradation.status.${status}`)
}

function baselineMatchLabel(level: string) {
  return tr(`actionDegradation.baselineMatch.${level}`)
}

function penaltyLabel(code: string) {
  return tr(PENALTY_CODES.has(code) ? `actionDegradation.detail.penalty.${code}` : 'actionDegradation.detail.unknownPenalty')
}

function formatMs(value: number | null | undefined): string {
  return value != null && Number.isFinite(value) ? `${Math.round(value)} ms` : '—'
}

function formatMs1(value: number | null | undefined): string {
  return value != null && Number.isFinite(value) ? `${value.toFixed(1)} ms` : '—'
}

function formatPct(value: number): string {
  if (!Number.isFinite(value)) return '0.0%'
  if (Math.abs(value) < 0.05) return '0.0%'
  return `${value > 0 ? '+' : ''}${value.toFixed(1)}%`
}

function formatRatio(value: number): string {
  return `${(value * 100).toFixed(1)}%`
}

function contextParts(context: ActionOperatingContext | null | undefined): string[] {
  if (!context) return [tr('actionDegradation.context.default')]
  const parts: string[] = []
  if (context.deviceModel) parts.push(`${tr('actionDegradation.context.deviceModel')} ${context.deviceModel}`)
  if (context.recipeId) parts.push(`${tr('actionDegradation.context.recipe')} ${context.recipeId}`)
  if (context.loadLevel) parts.push(`${tr('actionDegradation.context.load')} ${context.loadLevel}`)
  if (context.condition) parts.push(`${tr('actionDegradation.context.condition')} ${context.condition}`)
  return parts.length ? parts : [tr('actionDegradation.context.default')]
}

function degradationTone(row: ActionDegradationItem): string {
  if (row.status === 'Critical') return 'critical'
  if (row.status === 'Warning' && row.degradationPct >= 15) return 'warning'
  if (row.degradationPct > 5) return 'watch'
  if (row.degradationPct < -5) return 'improved'
  return 'normal'
}

function trendMeta(row: ActionDegradationItem): { arrow: string; label: string } {
  if (row.status === 'NoData' || row.recentSampleCount < 8 || Math.abs(row.trendSlopePctPer100) < 0.5) {
    return { arrow: '→', label: tr('actionDegradation.table.trendFlat') }
  }
  if (row.trendSlopePctPer100 > 0) return { arrow: '↑', label: tr('actionDegradation.table.trendUp') }
  return { arrow: '↓', label: tr('actionDegradation.table.trendDown') }
}

function trendText(row: ActionDegradationItem): string {
  if (row.status === 'NoData' || row.recentSampleCount < 8) return tr('actionDegradation.table.trendFlat')
  return tr('actionDegradation.table.trendValue', [formatPct(row.trendSlopePctPer100), row.trendRSquared.toFixed(2)])
}

function ewmaSignalText(item: ActionDegradationItem): string {
  return item.signals.ewmaDrift
    ? tr('actionDegradation.detail.ewmaDrift', [item.signals.ewmaZScore.toFixed(1)])
    : tr('actionDegradation.detail.ewmaNormal')
}

function cusumSignalText(item: ActionDegradationItem): string {
  return item.signals.cusumAlarm
    ? tr('actionDegradation.detail.cusumAlarm', [item.signals.cusumUpper.toFixed(0)])
    : tr('actionDegradation.detail.cusumNormal')
}

function forecastText(item: ActionDegradationItem): string {
  const f = item.forecast
  const noDays = tr('actionDegradation.detail.forecastNoDays')
  const days = (v: number | null | undefined) => (v == null ? noDays : v.toFixed(0))
  switch (f.note) {
    case 'projected':
      return tr('actionDegradation.detail.forecastProjected', [
        f.cyclesToWarning ?? '—', days(f.daysToWarning), f.cyclesToTimeout ?? '—'
      ])
    case 'already-above-warning':
      return tr('actionDegradation.detail.forecastAlreadyWarning', [f.cyclesToTimeout ?? '—', days(f.daysToTimeout)])
    case 'already-above-timeout':
      return tr('actionDegradation.detail.forecastAlreadyTimeout')
    case 'not-degrading':
      return tr('actionDegradation.detail.forecastNotDegrading')
    default:
      return tr('actionDegradation.detail.forecastInsufficient')
  }
}

function changePointText(cp: { index: number; beforeMs: number; afterMs: number; deltaPct: number }): string {
  return tr('actionDegradation.detail.changePointItem', [
    cp.index + 1, cp.beforeMs.toFixed(0), cp.afterMs.toFixed(0), formatPct(cp.deltaPct)
  ])
}

function directionLabel(direction: string): string {
  switch (direction) {
    case 'positive': return tr('actionDegradation.detail.direction.positive')
    case 'negative': return tr('actionDegradation.detail.direction.negative')
    default: return tr('actionDegradation.detail.direction.none')
  }
}

function strengthLabel(strength: string): string {
  switch (strength) {
    case 'strong': return tr('actionDegradation.detail.strength.strong')
    case 'moderate': return tr('actionDegradation.detail.strength.moderate')
    case 'weak': return tr('actionDegradation.detail.strength.weak')
    default: return tr('actionDegradation.detail.strength.none')
  }
}

async function load() {
  const seq = ++requestSeq
  loading.value = true
  error.value = ''
  try {
    const data = source.value === 'demo' ? await actionDegradationApi.example() : await actionDegradationApi.snapshot()
    if (disposed || seq !== requestSeq) return
    report.value = data
    if (selectedRow.value) {
      const updated = data.items.find(i => i.actionId === selectedRow.value?.actionId)
      selectedRow.value = updated ?? null
    }
  } catch (e) {
    if (disposed || seq !== requestSeq) return
    error.value = tr('actionDegradation.loadFailed', [errorMessage(e)])
  } finally {
    if (!disposed && seq === requestSeq) loading.value = false
  }
}

async function openDetail(row: ActionDegradationItem) {
  selectedRow.value = row
  detail.value = { item: row, recentRecords: [], factors: [], readOnly: true }
  drawerOpen.value = true
  if (source.value !== 'live') return
  detailLoading.value = true
  try {
    const data = await actionDegradationApi.detail(row.actionId)
    if (selectedRow.value?.actionId === row.actionId) detail.value = data
  } catch (e) {
    ElMessage.warning(errorMessage(e))
  } finally {
    detailLoading.value = false
  }
}

function openExample() {
  source.value = 'demo'
}

function startTimer() {
  stopTimer()
  if (source.value === 'live' && autoRefresh.value) {
    timer = window.setInterval(() => {
      if (!document.hidden && !loading.value) void load()
    }, REFRESH_MS)
  }
}

function stopTimer() {
  if (timer !== undefined) {
    window.clearInterval(timer)
    timer = undefined
  }
}

watch(source, () => {
  drawerOpen.value = false
  detail.value = null
  selectedRow.value = null
  void load()
  startTimer()
})

watch(autoRefresh, startTimer)

onMounted(() => {
  void load()
  startTimer()
})

onBeforeUnmount(() => {
  disposed = true
  stopTimer()
})
</script>

<template>
  <div class="page degradation-page" :aria-busy="loading">
    <div class="panel">
      <div class="toolbar degradation-toolbar">
        <h2>{{ $t('actionDegradation.title') }}</h2>
        <span class="hint">{{ $t('actionDegradation.subtitle') }}</span>
        <span class="spacer" />
        <el-radio-group v-model="source" size="small" data-test="degradation-source">
          <el-radio-button value="live">{{ $t('actionDegradation.sourceLive') }}</el-radio-button>
          <el-radio-button value="demo">{{ $t('actionDegradation.sourceDemo') }}</el-radio-button>
        </el-radio-group>
        <el-switch
          v-if="source === 'live'"
          v-model="autoRefresh"
          :active-text="$t('actionDegradation.autoRefresh')"
          data-test="degradation-auto-refresh"
        />
        <el-button :loading="loading" data-test="degradation-refresh" @click="load">
          {{ $t('actionDegradation.refresh') }}
        </el-button>
      </div>

      <div class="degradation-meta tiny muted">
        <span v-if="generatedText" data-test="degradation-generated">{{ generatedText }}</span>
        <span v-if="report">{{ report.basis }}</span>
      </div>

      <el-alert
        v-if="isDemo"
        :title="$t('actionDegradation.demoNotice')"
        type="info"
        :closable="false"
        show-icon
        data-test="degradation-demo-notice"
      />
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="degradation-error" />

      <div v-if="summary" class="stat-grid" data-test="degradation-summary">
        <div class="stat-card">
          <div class="label">{{ $t('actionDegradation.summary.total') }}</div>
          <div class="value">{{ summary.total }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('actionDegradation.summary.normal') }}</div>
          <div class="value score-normal">{{ summary.normal }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('actionDegradation.summary.watch') }}</div>
          <div class="value score-watch">{{ summary.watch }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('actionDegradation.summary.warning') }}</div>
          <div class="value score-warning">{{ summary.warning }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('actionDegradation.summary.critical') }}</div>
          <div class="value score-critical">{{ summary.critical }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('actionDegradation.summary.avgScore') }}</div>
          <div class="value">{{ summary.averageHealthScore.toFixed(1) }}</div>
        </div>
        <div class="stat-card stat-card-wide">
          <div class="label">{{ $t('actionDegradation.summary.worstAction') }}</div>
          <div class="value worst-value">{{ summary.worstActionName || $t('actionDegradation.summary.none') }}</div>
        </div>
      </div>

      <el-empty
        v-if="!loading && !error && items.length === 0"
        :description="$t('actionDegradation.emptyTitle')"
        data-test="degradation-empty"
      >
        <p class="page-desc">{{ $t('actionDegradation.emptyHint') }}</p>
        <el-button type="primary" data-test="degradation-load-example" @click="openExample">
          {{ $t('actionDegradation.loadExample') }}
        </el-button>
      </el-empty>

      <el-table
        v-if="items.length > 0"
        v-loading="loading"
        :data="items"
        row-key="actionId"
        class="degradation-table"
        data-test="degradation-table"
        @row-click="openDetail"
      >
        <el-table-column :label="$t('actionDegradation.columns.action')" min-width="250">
          <template #default="{ row }">
            <div class="action-name">{{ row.actionName }}</div>
            <div class="context-chips">
              <span v-for="part in contextParts(row.context)" :key="part" class="context-chip">{{ part }}</span>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('actionDegradation.columns.baseline')" width="180">
          <template #default="{ row }">
            <div class="metric-value">{{ formatMs(row.baseline.baselineMs) }}</div>
            <div class="tiny muted">{{ baselineMatchLabel(row.baselineMatch) }} · {{ $t('actionDegradation.table.samples', [row.baseline.sampleCount]) }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('actionDegradation.columns.current')" width="150">
          <template #default="{ row }">
            <div class="metric-value">{{ formatMs(row.currentMs) }}</div>
            <div class="tiny muted">{{ $t('actionDegradation.table.ewma', [row.currentEwmaMs.toFixed(1)]) }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('actionDegradation.columns.degradation')" width="120">
          <template #default="{ row }">
            <span class="deg-value" :class="`deg-${degradationTone(row)}`">{{ formatPct(row.degradationPct) }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('actionDegradation.columns.score')" width="170">
          <template #default="{ row }">
            <div class="score-cell">
              <span class="score-number">{{ row.healthScore }}</span>
              <el-progress
                :percentage="row.healthScore"
                :stroke-width="7"
                :show-text="false"
                :color="statusMeta(row.status).color"
                class="score-progress"
              />
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('actionDegradation.columns.status')" width="130">
          <template #default="{ row }">
            <span class="status-pill" :class="`status-${statusMeta(row.status).tone}`">
              <span class="status-emoji">{{ statusMeta(row.status).emoji }}</span>{{ statusLabel(row.status) }}
            </span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('actionDegradation.columns.trend')" width="180">
          <template #default="{ row }">
            <div class="trend-cell">
              <span class="trend-arrow" :class="`trend-${degradationTone(row)}`">{{ trendMeta(row).arrow }} {{ trendMeta(row).label }}</span>
              <span class="tiny muted">{{ trendText(row) }}</span>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('actionDegradation.columns.actions')" width="96" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" data-test="degradation-detail" @click.stop="openDetail(row)">
              {{ $t('actionDegradation.columns.detail') }}
            </el-button>
          </template>
        </el-table-column>
      </el-table>
    </div>

    <el-drawer v-model="drawerOpen" :title="$t('actionDegradation.detail.title')" size="660px" data-test="degradation-drawer">
      <div v-if="activeItem" v-loading="detailLoading" class="detail-body">
        <div class="detail-head">
          <div>
            <div class="detail-name">{{ activeItem.actionName }}</div>
            <div class="context-chips">
              <span v-for="part in contextParts(activeItem.context)" :key="part" class="context-chip">{{ part }}</span>
            </div>
            <div class="tiny muted">{{ baselineMatchLabel(activeItem.baselineMatch) }}</div>
          </div>
          <div class="detail-status">
            <span class="status-pill" :class="`status-${statusMeta(activeItem.status).tone}`">
              <span class="status-emoji">{{ statusMeta(activeItem.status).emoji }}</span>{{ statusLabel(activeItem.status) }}
            </span>
            <div class="detail-score" :class="`score-${statusMeta(activeItem.status).tone}`">{{ activeItem.healthScore }}</div>
          </div>
        </div>

        <div v-if="sparkline" class="sparkline" data-test="degradation-sparkline">
          <svg
            :viewBox="`0 0 ${sparkline.width} ${sparkline.height}`"
            preserveAspectRatio="none"
            role="img"
            :aria-label="$t('actionDegradation.detail.sparkline')"
          >
            <line
              class="spark-baseline"
              x1="0"
              :x2="sparkline.width"
              :y1="sparkline.baselineY"
              :y2="sparkline.baselineY"
              vector-effect="non-scaling-stroke"
            />
            <polyline
              v-if="sparkline.ewmaPoints"
              class="spark-ewma"
              :points="sparkline.ewmaPoints"
              vector-effect="non-scaling-stroke"
            />
            <polyline class="spark-duration" :points="sparkline.points" vector-effect="non-scaling-stroke" />
          </svg>
          <div class="spark-meta tiny muted">
            <span>{{ $t('actionDegradation.detail.sparkline') }}</span>
            <span>{{ sparkline.min.toFixed(0) }}–{{ sparkline.max.toFixed(0) }} ms</span>
          </div>
        </div>

        <div class="detail-grid">
          <div class="detail-item">
            <div class="label">{{ $t('actionDegradation.detail.baseline') }}</div>
            <div class="value">{{ formatMs(activeItem.baseline.baselineMs) }}</div>
            <div class="tiny muted">P95 {{ formatMs(activeItem.baselineP95Ms) }} · P99 {{ formatMs(activeItem.baselineP99Ms) }}</div>
          </div>
          <div class="detail-item">
            <div class="label">{{ $t('actionDegradation.detail.current') }}</div>
            <div class="value">{{ formatMs(activeItem.currentMs) }}</div>
            <div class="tiny muted">P95 {{ formatMs(activeItem.currentP95Ms) }} · P99 {{ formatMs(activeItem.currentP99Ms) }}</div>
          </div>
          <div class="detail-item">
            <div class="label">{{ $t('actionDegradation.detail.ewma') }}</div>
            <div class="value">{{ formatMs(activeItem.currentEwmaMs) }}</div>
            <div class="tiny muted">Z {{ activeItem.signals.ewmaZScore.toFixed(1) }} · {{ formatMs(activeItem.signals.ewmaLimitMs) }}</div>
          </div>
          <div class="detail-item">
            <div class="label">{{ $t('actionDegradation.detail.degradation') }}</div>
            <div class="value" :class="`deg-${degradationTone(activeItem)}`">{{ formatPct(activeItem.degradationPct) }}</div>
            <div class="tiny muted">{{ $t('actionDegradation.detail.mad') }} {{ formatMs1(activeItem.signals.madMs) }} · {{ $t('actionDegradation.detail.outlierRatio') }} {{ formatRatio(activeItem.madOutlierRatio) }}</div>
          </div>
          <div class="detail-item">
            <div class="label">{{ $t('actionDegradation.detail.trendSlope') }}</div>
            <div class="value">{{ $t('actionDegradation.detail.slopeUnit', [activeItem.trendSlopeMsPer100.toFixed(1), formatPct(activeItem.trendSlopePctPer100)]) }}</div>
            <div class="tiny muted">{{ $t('actionDegradation.detail.trendR2') }} {{ activeItem.trendRSquared.toFixed(2) }}</div>
          </div>
          <div class="detail-item">
            <div class="label">{{ $t('actionDegradation.detail.samples') }}</div>
            <div class="value">{{ $t('actionDegradation.detail.samplesValue', [activeItem.completedSampleCount, activeItem.timeoutCount, activeItem.abortedCount]) }}</div>
            <div class="tiny muted">{{ $t('actionDegradation.table.samples', [activeItem.recentSampleCount]) }}</div>
          </div>
        </div>

        <div class="detail-section">
          <div class="detail-section-title">{{ $t('actionDegradation.detail.forecast') }}</div>
          <p class="detail-forecast" data-test="degradation-forecast">{{ forecastText(activeItem) }}</p>
        </div>

        <div class="detail-section">
          <div class="detail-section-title">{{ $t('actionDegradation.detail.scoreBreakdown') }}</div>
          <div v-if="activeItem.scorePenalties.length === 0" class="tiny muted">{{ $t('actionDegradation.detail.scoreEmpty') }}</div>
          <div v-for="penalty in activeItem.scorePenalties" :key="penalty.code" class="penalty-row">
            <span class="penalty-name">{{ penaltyLabel(penalty.code) }}</span>
            <span class="tiny muted">({{ penalty.observed }})</span>
            <span class="spacer" />
            <span class="penalty-points">{{ $t('actionDegradation.detail.penaltyPoints', [penalty.points.toFixed(1)]) }}</span>
          </div>
        </div>

        <div class="detail-section">
          <div class="detail-section-title">{{ $t('actionDegradation.detail.signals') }}</div>
          <div class="signal-tags">
            <el-tag :type="activeItem.signals.ewmaDrift ? 'warning' : 'success'" size="small">{{ ewmaSignalText(activeItem) }}</el-tag>
            <el-tag :type="activeItem.signals.cusumAlarm ? 'warning' : 'success'" size="small">{{ cusumSignalText(activeItem) }}</el-tag>
            <el-tag :type="activeItem.changePoints.length ? 'danger' : 'info'" size="small">
              {{ $t('actionDegradation.detail.changePoints', [activeItem.changePoints.length]) }}
            </el-tag>
          </div>
          <div class="change-points">
            <div class="tiny muted">{{ $t('actionDegradation.detail.changePointTitle') }}</div>
            <div v-if="activeItem.changePoints.length === 0" class="tiny muted">{{ $t('actionDegradation.detail.changePointEmpty') }}</div>
            <div v-for="cp in activeItem.changePoints" :key="cp.index" class="change-point-row">
              <span>{{ changePointText(cp) }}</span>
              <span class="tiny muted">{{ $t('actionDegradation.detail.changePointT', [cp.tStatistic.toFixed(1)]) }}</span>
            </div>
          </div>
        </div>

        <div class="detail-section">
          <div class="detail-section-title">{{ $t('actionDegradation.detail.factorsTitle') }}</div>
          <div v-if="activeItem.factorCorrelations.length === 0" class="tiny muted">{{ $t('actionDegradation.detail.factorsEmpty') }}</div>
          <el-table v-else :data="activeItem.factorCorrelations" size="small" data-test="degradation-factors">
            <el-table-column :label="$t('actionDegradation.detail.factor')" min-width="110">
              <template #default="{ row }">
                {{ row.factorName }}<span v-if="row.unit" class="muted"> ({{ row.unit }})</span>
              </template>
            </el-table-column>
            <el-table-column prop="sampleCount" :label="$t('actionDegradation.detail.factorSamples')" width="72" />
            <el-table-column :label="$t('actionDegradation.detail.pearson')" width="96">
              <template #default="{ row }">{{ row.pearsonR.toFixed(3) }}</template>
            </el-table-column>
            <el-table-column :label="$t('actionDegradation.detail.spearman')" width="100">
              <template #default="{ row }">{{ row.spearmanRho.toFixed(3) }}</template>
            </el-table-column>
            <el-table-column :label="$t('actionDegradation.columns.status')" width="92">
              <template #default="{ row }">
                <el-tag :type="row.significant ? 'warning' : 'info'" size="small">
                  {{ row.significant ? $t('actionDegradation.detail.significant') : $t('actionDegradation.detail.notSignificant') }}
                </el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('actionDegradation.detail.factor')" min-width="120">
              <template #default="{ row }">{{ directionLabel(row.direction) }} · {{ strengthLabel(row.strength) }}</template>
            </el-table-column>
          </el-table>
        </div>

        <div v-if="detail?.recentRecords?.length" class="detail-section">
          <div class="detail-section-title">{{ $t('actionDegradation.detail.recordsTitle') }}</div>
          <el-table :data="detail.recentRecords.slice(-15).reverse()" size="small" max-height="240">
            <el-table-column :label="$t('actionDegradation.detail.recordTime')" min-width="150">
              <template #default="{ row }">{{ formatTime(row.endTs) }}</template>
            </el-table-column>
            <el-table-column :label="$t('actionDegradation.detail.recordDuration')" width="110">
              <template #default="{ row }">{{ row.durationMs.toFixed(1) }}</template>
            </el-table-column>
            <el-table-column :label="$t('actionDegradation.detail.recordDeviation')" width="100">
              <template #default="{ row }">{{ formatPct(row.deviationRatio * 100) }}</template>
            </el-table-column>
          </el-table>
        </div>
      </div>
    </el-drawer>
  </div>
</template>

<style scoped>
.degradation-page {
  display: flex;
  flex-direction: column;
  gap: var(--scada-space-4);
}

.degradation-toolbar {
  margin-bottom: var(--scada-space-3);
}

.degradation-meta {
  display: flex;
  gap: var(--scada-space-3);
  margin-bottom: var(--scada-space-3);
}

.stat-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
  gap: var(--scada-space-3);
  margin: var(--scada-space-4) 0;
}

.stat-card-wide {
  grid-column: span 2;
}

.stat-card .value.worst-value {
  font-size: 18px;
  font-family: inherit;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.score-normal { color: #16a34a; }
.score-watch { color: #ca8a04; }
.score-warning { color: #ea580c; }
.score-critical { color: #dc2626; }
.score-nodata { color: #64748b; }

.degradation-table :deep(.el-table__row) {
  cursor: pointer;
}

.action-name {
  font-weight: 600;
}

.context-chips {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  margin-top: 4px;
}

.context-chip {
  display: inline-block;
  padding: 0 6px;
  border-radius: 3px;
  background: var(--scada-panel-muted, rgba(148, 163, 184, 0.16));
  color: var(--scada-text-muted);
  font-size: 11px;
  line-height: 18px;
}

.metric-value {
  font-family: var(--scada-font-mono);
  font-variant-numeric: tabular-nums;
  font-weight: 600;
}

.deg-value {
  font-family: var(--scada-font-mono);
  font-variant-numeric: tabular-nums;
  font-weight: 600;
}

.deg-normal, .trend-normal { color: #16a34a; }
.deg-improved, .trend-improved { color: #2563eb; }
.deg-watch, .trend-watch { color: #ca8a04; }
.deg-warning, .trend-warning { color: #ea580c; }
.deg-critical, .trend-critical { color: #dc2626; }

.score-cell {
  display: flex;
  align-items: center;
  gap: 8px;
}

.score-number {
  min-width: 26px;
  font-family: var(--scada-font-mono);
  font-variant-numeric: tabular-nums;
  font-weight: 700;
}

.score-progress {
  flex: 1;
  min-width: 64px;
}

.status-pill {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 2px 8px;
  border-radius: 999px;
  font-size: 12px;
  font-weight: 600;
  white-space: nowrap;
}

.status-emoji {
  font-size: 12px;
  line-height: 1;
}

.status-normal { background: rgba(34, 197, 94, 0.14); color: #15803d; }
.status-watch { background: rgba(234, 179, 8, 0.16); color: #a16207; }
.status-warning { background: rgba(249, 115, 22, 0.16); color: #c2410c; }
.status-critical { background: rgba(239, 68, 68, 0.14); color: #b91c1c; }
.status-nodata { background: rgba(148, 163, 184, 0.16); color: #475569; }

.trend-cell {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.trend-arrow {
  font-weight: 600;
}

.detail-body {
  display: flex;
  flex-direction: column;
  gap: var(--scada-space-4);
}

.detail-head {
  display: flex;
  justify-content: space-between;
  gap: var(--scada-space-4);
}

.detail-name {
  font-size: 18px;
  font-weight: 700;
  margin-bottom: 4px;
}

.detail-status {
  display: flex;
  align-items: flex-start;
  gap: var(--scada-space-3);
}

.detail-score {
  font-family: var(--scada-font-mono);
  font-size: 34px;
  font-weight: 700;
  line-height: 1;
}

.sparkline {
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius);
  padding: var(--scada-space-3);
  background: var(--scada-panel-muted, rgba(148, 163, 184, 0.06));
}

.sparkline svg {
  display: block;
  width: 100%;
  height: 140px;
}

.spark-baseline {
  stroke: #94a3b8;
  stroke-width: 1.5;
  stroke-dasharray: 5 4;
}

.spark-duration {
  fill: none;
  stroke: #f97316;
  stroke-width: 2;
}

.spark-ewma {
  fill: none;
  stroke: #2563eb;
  stroke-width: 2.5;
}

.spark-meta {
  display: flex;
  justify-content: space-between;
  margin-top: 4px;
}

.detail-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
  gap: var(--scada-space-3);
}

.detail-item {
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius);
  padding: var(--scada-space-3);
}

.detail-item .label {
  color: var(--scada-text-muted);
  font-size: var(--scada-fs-caption);
}

.detail-item .value {
  font-family: var(--scada-font-mono);
  font-variant-numeric: tabular-nums;
  font-size: 16px;
  font-weight: 600;
  margin: 4px 0;
}

.detail-section {
  border-top: 1px solid var(--scada-border);
  padding-top: var(--scada-space-3);
}

.detail-section-title {
  font-weight: 600;
  margin-bottom: var(--scada-space-2);
}

.detail-forecast {
  margin: 0;
  line-height: 1.6;
}

.penalty-row {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 4px 0;
  border-bottom: 1px dashed var(--scada-border);
}

.penalty-row:last-child {
  border-bottom: none;
}

.penalty-points {
  font-family: var(--scada-font-mono);
  color: #dc2626;
}

.signal-tags {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-bottom: var(--scada-space-2);
}

.change-points {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.change-point-row {
  display: flex;
  justify-content: space-between;
  gap: 8px;
}

@media (max-width: 768px) {
  .stat-card-wide { grid-column: span 1; }
  .detail-head { flex-direction: column; }
}
</style>