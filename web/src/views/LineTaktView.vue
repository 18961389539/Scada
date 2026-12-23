<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { Refresh, Setting, MagicStick } from '@element-plus/icons-vue'
import {
  lineTaktApi,
  type LineTaktReport,
  type StationCycleStats,
  type StationDefinition
} from '../api/lineTakt'
import { errorMessage } from '../api/http'
import { canGlobal } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { chartPalette, onThemeChanged } from '../theme'
import * as echarts from '../charts'
import { tr } from '../i18n'
import { formatTime } from '../utils'
import { formatMs, formatPercentValue, formatSignedPercent } from './faultAnalysis'

type TagType = 'primary' | 'success' | 'info' | 'warning' | 'danger'
type RangeKey = 'all' | '1h' | '24h' | '7d'

const HOUR_MS = 3600_000
const auth = useAuthStore()
const canConfigure = computed(() => canGlobal(auth.user, 'Configure'))

const report = ref<LineTaktReport | null>(null)
const loading = ref(false)
const loadError = ref('')
const rangeKey = ref<RangeKey>('all')
const selectedStationId = ref<string | null>(null)

const demoLoading = ref(false)
const demoError = ref('')

const configOpen = ref(false)
const configText = ref('')
const configError = ref('')
const configSaving = ref(false)
const configLoadingExample = ref(false)

const chartEl = ref<HTMLElement | null>(null)
let chart: echarts.ECharts | null = null
let disposeTheme: (() => void) | undefined
let disposed = false

const orderedStats = computed<StationCycleStats[]>(() => {
  const stats = report.value?.stats ?? []
  const order = new Map((report.value?.stations ?? []).map(s => [s.id, s.sequence]))
  return stats.slice().sort((a, b) => (order.get(a.stationId) ?? a.sequence) - (order.get(b.stationId) ?? b.sequence))
})

const selectedStats = computed(() => orderedStats.value.find(s => s.stationId === selectedStationId.value) ?? null)
const selectedStation = computed(() => (report.value?.stations ?? []).find(s => s.id === selectedStationId.value) ?? null)

const isEmpty = computed(() => {
  const r = report.value
  return !!r && (r.stations.length === 0 || r.totalSamples === 0)
})

const rangeOptions: { key: RangeKey; labelKey: string }[] = [
  { key: 'all', labelKey: 'lineTakt.rangeAll' },
  { key: '1h', labelKey: 'lineTakt.range1h' },
  { key: '24h', labelKey: 'lineTakt.range24h' },
  { key: '7d', labelKey: 'lineTakt.range7d' }
]

function judgementLabel(judgement: string): string {
  return (({
    normal: tr('lineTakt.judgementNormal'),
    bottleneck: tr('lineTakt.judgementBottleneck'),
    bottleneck_candidate: tr('lineTakt.judgementBottleneckCandidate'),
    waiting_upstream: tr('lineTakt.judgementWaitingUpstream'),
    waiting_downstream: tr('lineTakt.judgementWaitingDownstream'),
    manual_wait: tr('lineTakt.judgementManualWait'),
    p95_variance: tr('lineTakt.judgementVariance'),
    repeat_action: tr('lineTakt.judgementRepeatAction'),
    insufficient_data: tr('lineTakt.judgementInsufficient')
  } as Record<string, string>)[judgement] ?? judgement)
}

function judgementType(judgement: string): TagType {
  if (judgement === 'bottleneck') return 'danger'
  if (judgement === 'bottleneck_candidate' || judgement === 'p95_variance') return 'warning'
  if (judgement === 'insufficient_data') return 'info'
  if (judgement === 'normal') return 'success'
  return 'primary'
}

function confidenceLabel(confidence: string): string {
  return (({
    'observed-full': tr('lineTakt.confidenceObservedFull'),
    'partial-decomposition': tr('lineTakt.confidencePartialDecomposition'),
    'no-decomposition': tr('lineTakt.confidenceNoDecomposition'),
    'insufficient-data': tr('lineTakt.confidenceInsufficientData'),
    'capped-by-theoretical-bound': tr('lineTakt.confidenceCappedByBound'),
    'simulation-estimate': tr('lineTakt.estimateSimulation'),
    high: tr('actionTiming.confidenceHigh'),
    medium: tr('actionTiming.confidenceMedium'),
    low: tr('actionTiming.confidenceLow')
  } as Record<string, string>)[confidence] ?? confidence)
}

function categoryLabel(category: string): string {
  return (({
    bottleneck_cycle: tr('lineTakt.catBottleneckCycle'),
    repeat_action: tr('lineTakt.catRepeatAction'),
    upstream_starvation: tr('lineTakt.catUpstreamStarvation'),
    downstream_blocking: tr('lineTakt.catDownstreamBlocking'),
    p95_variance: tr('lineTakt.catP95Variance'),
    manual_wait: tr('lineTakt.catManualWait')
  } as Record<string, string>)[category] ?? category)
}

function estimateKindLabel(kind: string): string {
  return (({
    'simulation-estimate': tr('lineTakt.estimateSimulation'),
    'theoretical-upper-bound': tr('lineTakt.estimateTheoretical'),
    'actual-realized': tr('lineTakt.estimateActual')
  } as Record<string, string>)[kind] ?? kind)
}

function priorityType(priority: string): TagType {
  if (priority === 'high' || priority === 'P0' || priority === 'critical') return 'danger'
  if (priority === 'medium' || priority === 'P1') return 'warning'
  return 'info'
}

function priorityLabel(priority: string): string {
  return (({
    high: tr('lineTakt.priorityHigh'),
    medium: tr('lineTakt.priorityMedium'),
    low: tr('lineTakt.priorityLow'),
    critical: tr('lineTakt.priorityCritical'),
    P0: tr('lineTakt.priorityP0'),
    P1: tr('lineTakt.priorityP1'),
    P2: tr('lineTakt.priorityP2')
  } as Record<string, string>)[priority] ?? priority)
}

function numberText(value?: number | null, digits = 0): string {
  if (value == null || !Number.isFinite(value)) return '—'
  return value.toFixed(digits)
}

function reportParams(): { from?: number; to?: number } | undefined {
  if (rangeKey.value === 'all') return undefined
  const to = Date.now()
  const span = rangeKey.value === '1h' ? HOUR_MS : rangeKey.value === '24h' ? 24 * HOUR_MS : 7 * 24 * HOUR_MS
  return { from: to - span, to }
}

function renderChart(): void {
  const el = chartEl.value
  const r = report.value
  if (!el || !r || !orderedStats.value.length) return
  if (chart && chart.getDom() !== el) {
    chart.dispose()
    chart = null
  }
  if (!chart) chart = echarts.getInstanceByDom(el) ?? echarts.init(el)
  const p = chartPalette()
  const stats = orderedStats.value
  chart.setOption({
    textStyle: { color: p.text },
    grid: { left: 56, right: 18, top: 36, bottom: 42 },
    legend: { top: 0, textStyle: { color: p.text } },
    tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', data: stats.map(s => s.name), axisLabel: { color: p.muted, interval: 0, hideOverlap: true } },
    yAxis: { type: 'value', axisLabel: { color: p.muted }, splitLine: { lineStyle: { color: p.split } } },
    series: [
      {
        type: 'bar', name: tr('lineTakt.chartMean'), barMaxWidth: 26,
        itemStyle: { color: '#5b8ff9' }, data: stats.map(s => Math.round(s.meanCycleMs))
      },
      {
        type: 'bar', name: tr('lineTakt.chartP95'), barMaxWidth: 26,
        itemStyle: { color: '#f6bd16' }, data: stats.map(s => Math.round(s.p95CycleMs))
      },
      {
        type: 'line', name: tr('lineTakt.chartStandard'), symbol: 'circle', symbolSize: 7,
        lineStyle: { color: '#5ad8a6', width: 2 }, itemStyle: { color: '#5ad8a6' },
        data: stats.map(s => s.standardCycleMs)
      }
    ]
  }, true)
}

async function loadReport(): Promise<void> {
  if (disposed || loading.value) return
  loading.value = true
  loadError.value = ''
  try {
    const data = await lineTaktApi.report(reportParams())
    if (disposed) return
    report.value = data
    const constraint = data.bottleneck.constraintStationId
    if (selectedStationId.value == null || !data.stations.some(s => s.id === selectedStationId.value)) {
      selectedStationId.value = constraint ?? orderedStats.value[0]?.stationId ?? data.stations[0]?.id ?? null
    }
    await nextTick()
    if (!disposed) renderChart()
  } catch (error) {
    if (!disposed) loadError.value = errorMessage(error, tr('lineTakt.loadFailed'))
  } finally {
    if (!disposed) loading.value = false
  }
}

function selectStation(stationId: string): void {
  selectedStationId.value = stationId
}

function onRowClick(row: StationCycleStats): void {
  selectStation(row.stationId)
}

function rowClassName({ row }: { row: StationCycleStats }): string {
  return row.stationId === selectedStationId.value ? 'is-selected-row' : ''
}

async function loadDemo(): Promise<void> {
  if (!canConfigure.value || demoLoading.value) return
  demoLoading.value = true
  demoError.value = ''
  try {
    const example = await lineTaktApi.example()
    await lineTaktApi.saveDefinitions(example.definitions)
    await lineTaktApi.importSamples(example.samples)
    if (disposed) return
    ElMessage.success(tr('lineTakt.demoLoaded', [example.samples.length]))
    rangeKey.value = 'all'
    selectedStationId.value = null
    await loadReport()
  } catch (error) {
    if (!disposed) demoError.value = errorMessage(error, tr('lineTakt.demoFailed'))
  } finally {
    if (!disposed) demoLoading.value = false
  }
}

async function openConfig(): Promise<void> {
  if (!canConfigure.value) return
  configError.value = ''
  try {
    const list = report.value?.stations?.length ? report.value.stations : await lineTaktApi.definitions()
    configText.value = JSON.stringify(list, null, 2)
    configOpen.value = true
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('lineTakt.loadFailed')))
  }
}

async function loadExampleDefinitions(): Promise<void> {
  if (configLoadingExample.value) return
  configLoadingExample.value = true
  configError.value = ''
  try {
    const example = await lineTaktApi.example()
    configText.value = JSON.stringify(example.definitions, null, 2)
  } catch (error) {
    configError.value = errorMessage(error, tr('lineTakt.exampleFailed'))
  } finally {
    configLoadingExample.value = false
  }
}

async function saveConfig(): Promise<void> {
  if (!canConfigure.value || configSaving.value) return
  let parsed: unknown
  try {
    parsed = JSON.parse(configText.value)
  } catch {
    configError.value = tr('actionTiming.invalidJson')
    return
  }
  if (!Array.isArray(parsed)) {
    configError.value = tr('actionTiming.expectArray')
    return
  }
  configSaving.value = true
  configError.value = ''
  try {
    await lineTaktApi.saveDefinitions(parsed as StationDefinition[])
    if (disposed) return
    configOpen.value = false
    ElMessage.success(tr('actionTiming.saved'))
    await loadReport()
  } catch (error) {
    configError.value = errorMessage(error, tr('actionTiming.saveFailed'))
  } finally {
    if (!disposed) configSaving.value = false
  }
}

function onResize(): void {
  chart?.resize()
}

watch(rangeKey, () => {
  selectedStationId.value = null
  void loadReport()
})

onMounted(async () => {
  window.addEventListener('resize', onResize)
  disposeTheme = onThemeChanged(() => { if (!disposed) renderChart() })
  await loadReport()
})

onBeforeUnmount(() => {
  disposed = true
  window.removeEventListener('resize', onResize)
  disposeTheme?.()
  chart?.dispose()
  chart = null
})
</script>

<template>
  <div class="page takt-page">
    <div class="toolbar takt-toolbar">
      <div class="takt-heading">
        <h2>{{ $t('lineTakt.title') }}</h2>
        <span class="tiny muted">{{ $t('lineTakt.subtitle') }}</span>
      </div>
      <span class="spacer" />
      <el-radio-group v-model="rangeKey" size="small" data-test="takt-range">
        <el-radio-button v-for="item in rangeOptions" :key="item.key" :value="item.key">{{ $t(item.labelKey) }}</el-radio-button>
      </el-radio-group>
      <el-button size="small" :icon="Refresh" :loading="loading" data-test="takt-refresh" @click="loadReport">{{ $t('faultCommon.refresh') }}</el-button>
      <el-button v-if="canConfigure" size="small" :icon="MagicStick" :loading="demoLoading" data-test="takt-demo" @click="loadDemo">{{ $t('lineTakt.demoLoad') }}</el-button>
      <el-button v-if="canConfigure" size="small" :icon="Setting" data-test="takt-config" @click="openConfig">{{ $t('lineTakt.config') }}</el-button>
    </div>

    <el-alert v-if="loadError" :title="loadError" type="warning" :closable="false" show-icon data-test="takt-error" />
    <el-alert v-if="demoError" :title="demoError" type="error" :closable="false" show-icon data-test="takt-demo-error" />

    <div v-if="!report && loading" class="panel tiny muted">{{ $t('faultCommon.loading') }}</div>

    <div v-else-if="isEmpty" class="panel takt-empty" data-test="takt-empty">
      <h3>{{ $t('lineTakt.emptyTitle') }}</h3>
      <p class="tiny muted">{{ $t('lineTakt.emptyHint') }}</p>
      <el-button v-if="canConfigure" size="small" type="primary" :icon="MagicStick" :loading="demoLoading" data-test="takt-demo-empty" @click="loadDemo">
        {{ $t('lineTakt.demoLoad') }}
      </el-button>
    </div>

    <template v-else-if="report">
      <div class="takt-kpis">
        <div class="takt-kpi"><span class="tiny muted">{{ $t('lineTakt.kpiStations') }}</span><strong>{{ report.stations.length }}</strong></div>
        <div class="takt-kpi"><span class="tiny muted">{{ $t('lineTakt.kpiSamples') }}</span><strong>{{ report.totalSamples }}</strong></div>
        <div class="takt-kpi"><span class="tiny muted">{{ $t('lineTakt.kpiRejected') }}</span><strong>{{ report.rejectedSamples }}</strong></div>
        <div class="takt-kpi"><span class="tiny muted">{{ $t('lineTakt.kpiConstraint') }}</span><strong>{{ report.bottleneck.constraintStationName || '—' }}</strong></div>
        <div class="takt-kpi"><span class="tiny muted">{{ $t('lineTakt.kpiEffective') }}</span><strong>{{ formatMs(report.capacity.effectiveLineCycleMs) }}</strong></div>
        <div class="takt-kpi"><span class="tiny muted">{{ $t('lineTakt.kpiBaseline') }}</span><strong>{{ numberText(report.capacity.baselineUnitsPerHour, 1) }}</strong></div>
      </div>

      <div class="panel" data-test="takt-bottleneck">
        <div class="toolbar">
          <h3>{{ $t('lineTakt.bottleneckTitle') }}</h3>
          <el-tag v-if="report.bottleneck.constraintStationName" size="small" type="danger" effect="dark">{{ report.bottleneck.constraintStationName }}</el-tag>
          <el-tag size="small" effect="plain">{{ $t('lineTakt.bottleneckConfidence', [confidenceLabel(report.bottleneck.confidence)]) }}</el-tag>
          <span class="spacer" />
          <span class="tiny muted">{{ $t('lineTakt.generatedAt', [formatTime(report.generatedTs)]) }}</span>
        </div>
        <p class="takt-bottleneck-text" data-test="takt-bottleneck-explanation">{{ report.bottleneck.explanation || $t('lineTakt.bottleneckNone') }}</p>
        <p class="tiny muted">{{ $t('lineTakt.bottleneckBasis', [report.bottleneck.basis || '—']) }}</p>
        <div v-if="report.bottleneck.nextBottleneckAfterImprovementName" class="takt-next">
          <el-tag size="small" type="info" effect="plain">
            {{ $t('lineTakt.nextBottleneck', [report.bottleneck.nextBottleneckAfterImprovementName]) }}
          </el-tag>
        </div>

        <template v-if="report.bottleneck.upstreamStarvation.length || report.bottleneck.downstreamBlocking.length">
          <h4>{{ $t('lineTakt.waitTitle') }}</h4>
          <div class="takt-wait-grid">
            <div v-if="report.bottleneck.upstreamStarvation.length">
              <div class="tiny muted">{{ $t('lineTakt.waitUpstream') }}</div>
              <el-table :data="report.bottleneck.upstreamStarvation" size="small" data-test="takt-upstream-wait">
                <el-table-column :label="$t('lineTakt.colStation')" min-width="110" prop="stationName" />
                <el-table-column :label="$t('lineTakt.colWaitMean')" width="92">
                  <template #default="{ row }">{{ formatMs(row.meanWaitMs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('lineTakt.colWaitShare')" width="86">
                  <template #default="{ row }">{{ formatPercentValue(row.shareOfTotalWait) }}</template>
                </el-table-column>
                <el-table-column :label="$t('lineTakt.colConstraint')" min-width="110" prop="likelyConstraintStationName" />
              </el-table>
            </div>
            <div v-if="report.bottleneck.downstreamBlocking.length">
              <div class="tiny muted">{{ $t('lineTakt.waitDownstream') }}</div>
              <el-table :data="report.bottleneck.downstreamBlocking" size="small" data-test="takt-downstream-wait">
                <el-table-column :label="$t('lineTakt.colStation')" min-width="110" prop="stationName" />
                <el-table-column :label="$t('lineTakt.colWaitMean')" width="92">
                  <template #default="{ row }">{{ formatMs(row.meanWaitMs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('lineTakt.colWaitShare')" width="86">
                  <template #default="{ row }">{{ formatPercentValue(row.shareOfTotalWait) }}</template>
                </el-table-column>
                <el-table-column :label="$t('lineTakt.colConstraint')" min-width="110" prop="likelyConstraintStationName" />
              </el-table>
            </div>
          </div>
        </template>
      </div>

      <div class="panel" data-test="takt-stations">
        <div class="toolbar">
          <h3>{{ $t('lineTakt.stationsTitle') }}</h3>
          <span class="spacer" />
          <span class="tiny muted">{{ $t('lineTakt.stationsHint') }}</span>
        </div>
        <div v-show="orderedStats.length" ref="chartEl" class="takt-chart" data-test="takt-chart" />
        <el-table
          :data="orderedStats" size="small" highlight-current-row data-test="takt-stats-table"
          :row-class-name="rowClassName"
          @row-click="onRowClick"
        >
          <el-table-column :label="$t('lineTakt.colSeq')" width="58" prop="sequence" />
          <el-table-column :label="$t('lineTakt.colStation')" min-width="120">
            <template #default="{ row }">
              <strong>{{ row.name }}</strong>
              <el-tag v-if="row.stationId === report.bottleneck.constraintStationId" size="small" type="danger" effect="plain">{{ $t('lineTakt.constraintTag') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('lineTakt.colSamples')" width="70" prop="sampleCount" />
          <el-table-column :label="$t('lineTakt.colStandard')" width="86">
            <template #default="{ row }">{{ formatMs(row.standardCycleMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('lineTakt.colMean')" width="86">
            <template #default="{ row }">{{ formatMs(row.meanCycleMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('lineTakt.colP50')" width="86">
            <template #default="{ row }">{{ formatMs(row.p50CycleMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('lineTakt.colP95')" width="86">
            <template #default="{ row }">{{ formatMs(row.p95CycleMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('lineTakt.colOccupied')" width="94">
            <template #default="{ row }">{{ formatMs(row.meanOccupiedCycleMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('lineTakt.colUtilization')" width="86">
            <template #default="{ row }">{{ formatPercentValue(row.utilization) }}</template>
          </el-table-column>
          <el-table-column :label="$t('lineTakt.colJudgement')" width="116">
            <template #default="{ row }">
              <el-tag size="small" :type="judgementType(row.judgement)" effect="plain">{{ judgementLabel(row.judgement) }}</el-tag>
            </template>
          </el-table-column>
        </el-table>

        <div v-if="selectedStats" class="takt-station-detail" data-test="takt-station-detail">
          <div class="toolbar">
            <h4>{{ $t('lineTakt.detailTitle', [selectedStats.name]) }}</h4>
            <span class="spacer" />
            <span class="tiny muted">{{ selectedStation ? $t('lineTakt.detailStandard', [formatMs(selectedStation.standardCycleMs)]) : '' }}</span>
          </div>
          <p class="tiny takt-station-basis">{{ selectedStats.basis }}</p>
          <div class="takt-metric-grid">
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.colP99') }}</span><strong>{{ formatMs(selectedStats.p99CycleMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.colMinMax') }}</span><strong>{{ formatMs(selectedStats.minCycleMs) }} – {{ formatMs(selectedStats.maxCycleMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailStdDev') }}</span><strong>{{ formatMs(selectedStats.stdDevMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailMachine') }}</span><strong>{{ formatMs(selectedStats.meanMachineMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailStarved') }}</span><strong>{{ formatMs(selectedStats.meanStarvedMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailBlocked') }}</span><strong>{{ formatMs(selectedStats.meanBlockedMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailManual') }}</span><strong>{{ formatMs(selectedStats.meanManualWaitMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailRepeat') }}</span><strong>{{ formatMs(selectedStats.meanRepeatActionMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailUnattributed') }}</span><strong>{{ formatMs(selectedStats.meanUnattributedMs) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailRepeatRate') }}</span><strong>{{ formatPercentValue(selectedStats.repeatActionRate) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailPassiveRatio') }}</span><strong>{{ formatPercentValue(selectedStats.passiveWaitRatio) }}</strong></div>
            <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.detailP95Excess') }}</span><strong>{{ formatSignedPercent(selectedStats.p95ExcessRatio * 100) }}</strong></div>
          </div>
          <p v-if="selectedStats.occupiedTrendMsPer100 != null" class="tiny muted takt-station-trend">
            {{ $t('lineTakt.detailTrend', [formatMs(selectedStats.occupiedTrendMsPer100)]) }}
          </p>
          <template v-if="selectedStats.evidences.length">
            <h4>{{ $t('lineTakt.detailEvidences') }}</h4>
            <ul class="takt-list">
              <li v-for="(evidence, index) in selectedStats.evidences" :key="index" class="tiny">{{ evidence }}</li>
            </ul>
          </template>
          <template v-if="selectedStats.dataGaps.length">
            <h4>{{ $t('lineTakt.detailGaps') }}</h4>
            <ul class="takt-list">
              <li v-for="(gap, index) in selectedStats.dataGaps" :key="index" class="tiny">{{ gap }}</li>
            </ul>
          </template>
        </div>
      </div>

      <div class="panel" data-test="takt-capacity">
        <div class="toolbar">
          <h3>{{ $t('lineTakt.capacityTitle') }}</h3>
          <span class="spacer" />
          <span class="tiny muted">{{ $t('lineTakt.capacityNote') }}</span>
        </div>
        <div class="takt-capacity-summary">
          <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.colObservedLine') }}</span><strong>{{ formatMs(report.capacity.observedLineCycleMs) }}</strong></div>
          <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.colEffectiveLine') }}</span><strong>{{ formatMs(report.capacity.effectiveLineCycleMs) }}</strong></div>
          <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.colTheoreticalMax') }}</span><strong>{{ numberText(report.capacity.theoreticalMaxUnitsPerHour, 1) }}</strong></div>
          <div class="takt-metric"><span class="tiny muted">{{ $t('lineTakt.colBaselineUnits') }}</span><strong>{{ numberText(report.capacity.baselineUnitsPerHour, 1) }}</strong></div>
        </div>
        <p class="tiny muted takt-capacity-note">{{ report.capacity.estimateVsActualNote }}</p>
        <div v-if="report.capacity.scenarios.length" class="takt-scenario-grid">
          <div v-for="scenario in report.capacity.scenarios" :key="scenario.id" class="takt-scenario" data-test="takt-scenario">
            <div class="takt-scenario-top">
              <strong>{{ scenario.name }}</strong>
              <el-tag size="small" type="info" effect="plain">{{ estimateKindLabel(scenario.estimateKind) }}</el-tag>
            </div>
            <p class="tiny muted">{{ scenario.description }}</p>
            <div class="takt-scenario-numbers">
              <span>{{ $t('lineTakt.scenarioBaseline', [numberText(scenario.baselineUnitsPerHour, 1)]) }}</span>
              <span>{{ $t('lineTakt.scenarioSimulated', [numberText(scenario.simulatedUnitsPerHour, 1)]) }}</span>
              <strong>{{ $t('lineTakt.scenarioGain', [numberText(scenario.gainUnitsPerHour, 1), formatSignedPercent(scenario.gainPercent)]) }}</strong>
            </div>
            <div class="tiny muted">
              {{ $t('lineTakt.scenarioUpperBound', [formatPercentValue(scenario.theoreticalUpperBoundPercent / 100, 1), confidenceLabel(scenario.confidence)]) }}
              <template v-if="scenario.newBottleneckStationName">
                · {{ scenario.bottleneckShifted ? $t('lineTakt.scenarioShifted', [scenario.newBottleneckStationName]) : $t('lineTakt.scenarioNewBottleneck', [scenario.newBottleneckStationName]) }}
              </template>
            </div>
            <ul v-if="scenario.assumptions.length" class="takt-list">
              <li v-for="(assumption, index) in scenario.assumptions" :key="index" class="tiny">{{ assumption }}</li>
            </ul>
          </div>
        </div>
        <div v-if="report.capacity.realizationRisks.length || report.capacity.validationPlan.length" class="takt-capacity-lists">
          <div v-if="report.capacity.realizationRisks.length">
            <h4>{{ $t('lineTakt.capacityRisks') }}</h4>
            <ul class="takt-list"><li v-for="(risk, index) in report.capacity.realizationRisks" :key="index" class="tiny">{{ risk }}</li></ul>
          </div>
          <div v-if="report.capacity.validationPlan.length">
            <h4>{{ $t('lineTakt.capacityValidation') }}</h4>
            <ul class="takt-list"><li v-for="(step, index) in report.capacity.validationPlan" :key="index" class="tiny">{{ step }}</li></ul>
          </div>
        </div>
      </div>

      <div class="panel" data-test="takt-recommendations">
        <div class="toolbar">
          <h3>{{ $t('lineTakt.recommendTitle') }}</h3>
          <el-tag size="small" effect="plain">{{ report.recommendations.length }}</el-tag>
        </div>
        <p v-if="!report.recommendations.length" class="tiny muted">{{ $t('lineTakt.recommendEmpty') }}</p>
        <ol v-else class="takt-recommend-list">
          <li v-for="item in report.recommendations" :key="item.rank" class="takt-recommend" data-test="takt-recommend-item">
            <div class="takt-recommend-top">
              <el-tag size="small" :type="priorityType(item.priority)" effect="dark">{{ priorityLabel(item.priority) }}</el-tag>
              <strong>{{ item.stationName || item.stationId }} · {{ categoryLabel(item.category) }}</strong>
              <span v-if="item.estimatedGainPercent != null" class="takt-recommend-gain">
                {{ $t('lineTakt.recommendGain', [formatSignedPercent(item.estimatedGainPercent), estimateKindLabel(item.estimateKind)]) }}
              </span>
            </div>
            <div>{{ $t('lineTakt.recommendFinding', [item.finding]) }}</div>
            <div><strong>{{ $t('lineTakt.recommendActionLabel') }}</strong>{{ item.action }}</div>
            <div class="tiny muted">{{ $t('lineTakt.recommendValidation', [item.validationMethod]) }}</div>
            <div v-if="item.evidences.length" class="tiny muted">{{ $t('lineTakt.recommendEvidence', [item.evidences.join(' · ')]) }}</div>
          </li>
        </ol>
      </div>

      <div class="panel" data-test="takt-quality">
        <div class="toolbar">
          <h3>{{ $t('lineTakt.dataQualityTitle') }}</h3>
          <span class="spacer" />
          <span class="tiny muted">{{ $t('lineTakt.precisionNote', [report.precisionNote || '—']) }}</span>
        </div>
        <div class="tiny muted">{{ $t('lineTakt.qualityCounts', [report.totalSamples, report.rejectedSamples]) }}</div>
        <ul v-if="report.dataGaps.length" class="takt-list">
          <li v-for="(gap, index) in report.dataGaps" :key="index" class="tiny">{{ gap }}</li>
        </ul>
        <p v-else class="tiny muted">{{ $t('lineTakt.dataGapsNone') }}</p>
      </div>
    </template>

    <el-dialog v-model="configOpen" :title="$t('lineTakt.configTitle')" width="760px" destroy-on-close>
      <p class="tiny muted">{{ $t('lineTakt.configHint') }}</p>
      <div class="toolbar takt-config-tools">
        <el-button size="small" :loading="configLoadingExample" data-test="takt-config-example" @click="loadExampleDefinitions">{{ $t('lineTakt.loadExample') }}</el-button>
        <span class="tiny muted">{{ $t('lineTakt.loadExampleHint') }}</span>
      </div>
      <el-input v-model="configText" type="textarea" :rows="18" spellcheck="false" data-test="takt-config-text" />
      <el-alert v-if="configError" :title="configError" type="error" :closable="false" show-icon class="takt-config-error" data-test="takt-config-error" />
      <template #footer>
        <el-button @click="configOpen = false">{{ $t('faultCommon.cancel') }}</el-button>
        <el-button type="primary" :loading="configSaving" data-test="takt-config-save" @click="saveConfig">{{ $t('faultCommon.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.takt-page { display: flex; flex-direction: column; gap: 12px; }
.takt-toolbar { flex-wrap: wrap; gap: 8px; align-items: center; }
.takt-heading { display: flex; flex-direction: column; gap: 2px; }
.takt-heading h2 { margin: 0; font-size: 18px; }
.takt-empty { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
.takt-kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(140px, 1fr)); gap: 10px; }
.takt-kpi {
  display: flex; flex-direction: column; gap: 4px; padding: 10px 12px;
  border: 1px solid var(--el-border-color-lighter); border-radius: 8px; background: var(--el-bg-color);
}
.takt-kpi strong { font-size: 20px; line-height: 1.15; overflow-wrap: anywhere; }
.takt-bottleneck-text { margin: 0 0 4px; font-size: 14px; line-height: 1.55; }
.takt-next { margin-top: 6px; }
.takt-page h4 { margin: 12px 0 6px; font-size: 13px; }
.takt-wait-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(320px, 1fr)); gap: 12px; }
.takt-chart { width: 100%; height: 260px; margin-bottom: 8px; }
.takt-page :deep(.is-selected-row) { background: var(--el-color-primary-light-9); }
.takt-station-detail { margin-top: 12px; border-top: 1px solid var(--el-border-color-lighter); padding-top: 10px; }
.takt-station-detail h4 { margin: 0; }
.takt-station-basis { margin: 4px 0 8px; line-height: 1.5; }
.takt-metric-grid, .takt-capacity-summary { display: grid; grid-template-columns: repeat(auto-fill, minmax(130px, 1fr)); gap: 8px; }
.takt-metric {
  display: flex; flex-direction: column; gap: 2px; padding: 8px 10px;
  border: 1px solid var(--el-border-color-lighter); border-radius: 6px;
}
.takt-metric strong { font-size: 15px; }
.takt-station-trend { margin: 8px 0 0; }
.takt-list { margin: 4px 0 0; padding-left: 18px; display: flex; flex-direction: column; gap: 3px; line-height: 1.5; }
.takt-capacity-note { margin: 8px 0; line-height: 1.5; }
.takt-scenario-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(300px, 1fr)); gap: 10px; }
.takt-scenario {
  display: flex; flex-direction: column; gap: 5px; padding: 10px 12px;
  border: 1px solid var(--el-border-color-lighter); border-radius: 8px;
}
.takt-scenario-top { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.takt-scenario p { margin: 0; }
.takt-scenario-numbers { display: flex; flex-wrap: wrap; gap: 4px 12px; font-size: 13px; }
.takt-capacity-lists { display: grid; grid-template-columns: repeat(auto-fit, minmax(300px, 1fr)); gap: 12px; margin-top: 6px; }
.takt-recommend-list { margin: 0; padding-left: 20px; display: flex; flex-direction: column; gap: 12px; }
.takt-recommend { font-size: 13px; line-height: 1.55; display: flex; flex-direction: column; gap: 3px; }
.takt-recommend-top { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.takt-recommend-gain { color: var(--el-color-primary); font-weight: 600; }
.takt-config-tools { margin: 8px 0; flex-wrap: wrap; }
.takt-config-error { margin-top: 8px; }
</style>