<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Refresh, Setting } from '@element-plus/icons-vue'
import { areaApi, deviceApi } from '../api'
import {
  actionTimingApi,
  type ActionAnomaly,
  type ActionDefinition,
  type ActionOutcome,
  type ActionTimingRecord,
  type ActionTimingSnapshot,
  type ActionTimingStats
} from '../api/actionTiming'
import { errorMessage } from '../api/http'
import { projectQuery } from '../composables/routeQuery'
import { usePolling } from '../composables/usePolling'
import { canGlobal } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { chartPalette, onThemeChanged } from '../theme'
import * as echarts from '../charts'
import { tr } from '../i18n'
import { formatTime } from '../utils'
import type { Area, Device } from '../types'
import { formatMs, formatRatioPercent, formatSignedPercent } from './faultAnalysis'

type TagType = 'primary' | 'success' | 'info' | 'warning' | 'danger'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const canConfigure = computed(() => canGlobal(auth.user, 'Configure'))

const snapshot = ref<ActionTimingSnapshot | null>(null)
const loading = ref(false)
const loadError = ref('')
const devices = ref<Device[]>([])
const areas = ref<Area[]>([])
const deviceFilter = ref<number | null>(null)
const onlyAnomalies = ref(false)
const selectedActionId = ref<string | null>(null)

const configOpen = ref(false)
const configText = ref('')
const configError = ref('')
const configSaving = ref(false)
const configLoadingExample = ref(false)

const histEl = ref<HTMLElement | null>(null)
let chart: echarts.ECharts | null = null
let disposeTheme: (() => void) | undefined
let disposed = false

const deviceNameMap = computed(() => new Map(devices.value.map(d => [d.id, d.name])))
const areaNameMap = computed(() => new Map(areas.value.map(a => [a.id, a.name])))

const anomalyActionIds = computed(() => new Set((snapshot.value?.anomalies ?? []).map(a => a.actionId)))
const anomalyCountByAction = computed(() => {
  const map = new Map<string, number>()
  for (const a of snapshot.value?.anomalies ?? []) map.set(a.actionId, (map.get(a.actionId) ?? 0) + 1)
  return map
})

const definitionById = computed(() => new Map((snapshot.value?.definitions ?? []).map(d => [d.id, d])))
const statsById = computed(() => new Map((snapshot.value?.stats ?? []).map(s => [s.actionId, s])))

const enabledDefinitions = computed(() => (snapshot.value?.definitions ?? []).filter(d => d.enabled))
const sampledCount = computed(() => (snapshot.value?.stats ?? []).filter(s => s.count > 0).length)
const warningTotal = computed(() => (snapshot.value?.stats ?? []).reduce((sum, s) => sum + s.warningCount, 0))
const timeoutTotal = computed(() => (snapshot.value?.stats ?? []).reduce((sum, s) => sum + s.timeoutCount, 0))

const filteredStats = computed(() => {
  const stats = snapshot.value?.stats ?? []
  return stats.filter(s => {
    const def = definitionById.value.get(s.actionId)
    if (deviceFilter.value != null && def?.deviceId !== deviceFilter.value) return false
    if (onlyAnomalies.value && !anomalyActionIds.value.has(s.actionId)) return false
    return true
  })
})

const selectedStats = computed(() => selectedActionId.value ? statsById.value.get(selectedActionId.value) ?? null : null)
const selectedDefinition = computed(() => selectedActionId.value ? definitionById.value.get(selectedActionId.value) ?? null : null)
const selectedAnomalies = computed<ActionAnomaly[]>(() =>
  (snapshot.value?.anomalies ?? []).filter(a => a.actionId === selectedActionId.value)
)
const selectedRecords = computed<ActionTimingRecord[]>(() =>
  (snapshot.value?.recentRecords ?? [])
    .filter(r => r.actionId === selectedActionId.value)
    .slice()
    .sort((a, b) => b.endTs - a.endTs)
)

function deviceName(id?: number | null): string {
  if (id == null) return '—'
  return deviceNameMap.value.get(id) ?? `#${id}`
}

function definitionDeviceLabel(def?: ActionDefinition | null): string {
  if (!def) return '—'
  if (def.deviceId != null) return deviceName(def.deviceId)
  if (def.areaId != null) return areaNameMap.value.get(def.areaId) ?? `#${def.areaId}`
  return tr('actionTiming.unbound')
}

const categoryLabel = (category: string): string => (({
  Motion: tr('faultAnalysis.categoryMotion'),
  Sensor: tr('faultAnalysis.categorySensor'),
  Wait: tr('faultAnalysis.categoryWait')
} as Record<string, string>)[category] ?? category)

const outcomeLabel = (outcome: ActionOutcome): string => ({
  Normal: tr('faultAnalysis.outcomeNormal'),
  Warning: tr('faultAnalysis.outcomeWarning'),
  Timeout: tr('faultAnalysis.outcomeTimeout'),
  Aborted: tr('faultAnalysis.outcomeAborted')
})[outcome]

const outcomeType = (outcome: ActionOutcome): TagType =>
  outcome === 'Timeout' ? 'danger' : outcome === 'Warning' ? 'warning' : outcome === 'Aborted' ? 'info' : 'success'

const severityLabel = (severity: string): string => {
  if (severity === 'critical') return tr('faultAnalysis.severityCritical')
  if (severity === 'warning') return tr('faultAnalysis.severityWarning')
  return severity
}
const severityType = (severity: string): TagType => severity === 'critical' ? 'danger' : severity === 'warning' ? 'warning' : 'info'

const precisionLabel = (confidence: string): string => {
  if (confidence === 'high') return tr('actionTiming.confidenceHigh')
  if (confidence === 'medium') return tr('actionTiming.confidenceMedium')
  if (confidence === 'low') return tr('actionTiming.confidenceLow')
  return confidence
}

function selectAction(actionId: string, syncQuery = true): void {
  if (selectedActionId.value === actionId) return
  selectedActionId.value = actionId
  if (syncQuery) void router.replace({ query: projectQuery(route.query, { actionId }) })
}

function onRowClick(row: ActionTimingStats): void {
  selectAction(row.actionId)
}

function rowClassName({ row }: { row: ActionTimingStats }): string {
  return row.actionId === selectedActionId.value ? 'is-selected-row' : ''
}

function applyRouteAction(): void {
  const value = typeof route.query.actionId === 'string' ? route.query.actionId : ''
  if (value && definitionById.value.has(value)) selectedActionId.value = value
}

async function load(): Promise<void> {
  if (disposed || loading.value) return
  loading.value = true
  try {
    const data = await actionTimingApi.snapshot()
    if (disposed) return
    snapshot.value = data
    loadError.value = ''
    if (selectedActionId.value == null || !data.definitions.some(d => d.id === selectedActionId.value)) {
      const fromQuery = typeof route.query.actionId === 'string' ? route.query.actionId : ''
      const preferred = fromQuery && data.definitions.some(d => d.id === fromQuery)
        ? fromQuery
        : data.anomalies[0]?.actionId ?? data.stats[0]?.actionId ?? data.definitions[0]?.id ?? null
      selectedActionId.value = preferred
      if (preferred) void router.replace({ query: projectQuery(route.query, { actionId: preferred }) })
    }
  } catch (error) {
    if (!disposed) loadError.value = errorMessage(error, tr('faultAnalysis.timingLoadFailed'))
  } finally {
    if (!disposed) loading.value = false
  }
}

async function loadCatalog(): Promise<void> {
  const [deviceResult, areaResult] = await Promise.allSettled([deviceApi.list(), areaApi.list()])
  if (disposed) return
  if (deviceResult.status === 'fulfilled') devices.value = deviceResult.value
  if (areaResult.status === 'fulfilled') areas.value = areaResult.value
}

function renderChart(): void {
  const stats = selectedStats.value
  const el = histEl.value
  if (!stats || !el) {
    if (chart) {
      chart.dispose()
      chart = null
    }
    return
  }
  if (chart && chart.getDom() !== el) {
    chart.dispose()
    chart = null
  }
  if (!chart) chart = echarts.getInstanceByDom(el) ?? echarts.init(el)
  const p = chartPalette()
  const buckets = stats.histogram ?? []
  chart.setOption({
    textStyle: { color: p.text },
    grid: { left: 46, right: 16, top: 22, bottom: 34 },
    tooltip: { trigger: 'axis' },
    xAxis: {
      type: 'category',
      data: buckets.map(b => `${b.fromMs}–${b.toMs}`),
      axisLabel: { color: p.muted, interval: 'auto', hideOverlap: true }
    },
    yAxis: { type: 'value', minInterval: 1, axisLabel: { color: p.muted }, splitLine: { lineStyle: { color: p.split } } },
    series: [{
      type: 'bar',
      name: tr('actionTiming.histCount'),
      barMaxWidth: 22,
      data: buckets.map(b => b.count),
      itemStyle: {
        color: (params: unknown) => {
          const index = (params as { dataIndex?: number }).dataIndex ?? 0
          const bucket = buckets[index]
          if (!bucket) return '#5b8ff9'
          if (bucket.fromMs >= stats.timeoutMs) return '#d9534f'
          if (bucket.fromMs >= stats.warningMs) return '#e6a23c'
          return '#5b8ff9'
        }
      }
    }]
  }, true)
}

function onResize(): void {
  chart?.resize()
}

watch(
  () => [
    selectedActionId.value,
    selectedStats.value?.histogram,
    selectedStats.value?.warningMs,
    selectedStats.value?.timeoutMs
  ],
  async () => {
    await nextTick()
    if (!disposed) renderChart()
  },
  { flush: 'post' }
)

watch(() => route.query.actionId, value => {
  if (typeof value === 'string' && value && definitionById.value.has(value) && value !== selectedActionId.value) {
    selectedActionId.value = value
  }
})

async function openConfig(): Promise<void> {
  if (!canConfigure.value) return
  configError.value = ''
  try {
    const list = snapshot.value?.definitions?.length ? snapshot.value.definitions : await actionTimingApi.definitions()
    configText.value = JSON.stringify(list, null, 2)
    configOpen.value = true
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('faultAnalysis.timingLoadFailed')))
  }
}

async function loadExample(): Promise<void> {
  if (configLoadingExample.value) return
  configLoadingExample.value = true
  configError.value = ''
  try {
    const example = await actionTimingApi.example()
    configText.value = JSON.stringify(example, null, 2)
  } catch (error) {
    configError.value = errorMessage(error, tr('actionTiming.exampleFailed'))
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
    await actionTimingApi.saveDefinitions(parsed as ActionDefinition[])
    if (disposed) return
    configOpen.value = false
    ElMessage.success(tr('actionTiming.saved'))
    await load()
  } catch (error) {
    configError.value = errorMessage(error, tr('actionTiming.saveFailed'))
  } finally {
    if (!disposed) configSaving.value = false
  }
}

usePolling(load, 5000, { enabled: () => !configOpen.value })

onMounted(async () => {
  window.addEventListener('resize', onResize)
  disposeTheme = onThemeChanged(() => { if (!disposed) renderChart() })
  const deviceParam = Number(route.query.deviceId)
  if (Number.isFinite(deviceParam) && deviceParam > 0) deviceFilter.value = deviceParam
  await loadCatalog()
  await load()
  applyRouteAction()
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
  <div class="page timing-page">
    <div class="toolbar timing-toolbar">
      <div class="timing-heading">
        <h2>{{ $t('actionTiming.title') }}</h2>
        <span class="tiny muted">{{ $t('actionTiming.subtitle') }}</span>
      </div>
      <span class="spacer" />
      <el-button size="small" :icon="Refresh" :loading="loading" data-test="timing-refresh" @click="load">{{ $t('faultCommon.refresh') }}</el-button>
      <el-button v-if="canConfigure" size="small" :icon="Setting" data-test="timing-config" @click="openConfig">{{ $t('actionTiming.config') }}</el-button>
    </div>

    <el-alert v-if="loadError" :title="loadError" type="warning" :closable="false" show-icon data-test="timing-error" />

    <div class="timing-kpis">
      <div class="timing-kpi"><span class="tiny muted">{{ $t('actionTiming.kpiDefinitions') }}</span><strong>{{ enabledDefinitions.length }}</strong></div>
      <div class="timing-kpi"><span class="tiny muted">{{ $t('actionTiming.kpiSampled') }}</span><strong>{{ sampledCount }}</strong></div>
      <div class="timing-kpi"><span class="tiny muted">{{ $t('actionTiming.kpiWarnings') }}</span><strong>{{ warningTotal }}</strong></div>
      <div class="timing-kpi"><span class="tiny muted">{{ $t('actionTiming.kpiTimeouts') }}</span><strong>{{ timeoutTotal }}</strong></div>
      <div class="timing-kpi"><span class="tiny muted">{{ $t('actionTiming.kpiAnomalies') }}</span><strong>{{ snapshot?.anomalies.length ?? 0 }}</strong></div>
    </div>

    <div v-if="!snapshot && loading" class="panel tiny muted">{{ $t('faultCommon.loading') }}</div>

    <div v-else-if="snapshot && !snapshot.definitions.length" class="panel timing-empty" data-test="timing-empty">
      <h3>{{ $t('actionTiming.emptyTitle') }}</h3>
      <p class="tiny muted">{{ $t('actionTiming.empty') }}</p>
      <el-button v-if="canConfigure" size="small" @click="openConfig">{{ $t('actionTiming.config') }}</el-button>
    </div>

    <template v-else-if="snapshot">
      <div class="panel" data-test="timing-anomalies">
        <div class="toolbar">
          <h3>{{ $t('actionTiming.anomaliesTitle') }}</h3>
          <el-tag size="small" :type="snapshot.anomalies.length ? 'warning' : 'info'" effect="plain">{{ snapshot.anomalies.length }}</el-tag>
          <span class="spacer" />
          <span class="tiny muted">{{ $t('actionTiming.generatedAt', [formatTime(snapshot.generatedTs)]) }}</span>
        </div>
        <p v-if="!snapshot.anomalies.length" class="tiny muted">{{ $t('actionTiming.noAnomalies') }}</p>
        <div v-else class="timing-anomaly-grid">
          <button
            v-for="(anomaly, index) in snapshot.anomalies" :key="index" type="button"
            class="timing-anomaly-card" :class="{ 'is-active': anomaly.actionId === selectedActionId }"
            data-test="timing-anomaly-card" @click="selectAction(anomaly.actionId)"
          >
            <div class="timing-anomaly-top">
              <el-tag size="small" :type="severityType(anomaly.severity)">{{ severityLabel(anomaly.severity) }}</el-tag>
              <strong>{{ anomaly.title }}</strong>
            </div>
            <div class="tiny">{{ anomaly.actionName }} · {{ anomaly.detail }}</div>
            <div class="tiny muted">{{ anomaly.basis }}</div>
            <div v-if="anomaly.observedMs != null || anomaly.expectedMs != null" class="tiny">
              {{ $t('actionTiming.anomalyObserved', [formatMs(anomaly.observedMs), formatMs(anomaly.expectedMs)]) }}
              <template v-if="anomaly.deviationPct != null"> · {{ formatSignedPercent(anomaly.deviationPct) }}</template>
            </div>
          </button>
        </div>
      </div>

      <div class="panel">
        <div class="toolbar">
          <h3>{{ $t('actionTiming.statsTitle') }}</h3>
          <span class="spacer" />
          <el-select v-model="deviceFilter" clearable filterable size="small" :placeholder="$t('actionTiming.allDevices')" data-test="timing-device-filter">
            <el-option v-for="d in devices" :key="d.id" :label="d.name" :value="d.id" />
          </el-select>
          <el-checkbox v-model="onlyAnomalies" size="small" data-test="timing-only-anomalies">{{ $t('actionTiming.onlyAnomalies') }}</el-checkbox>
        </div>
        <p v-if="!filteredStats.length" class="tiny muted">{{ $t('actionTiming.noStats') }}</p>
        <el-table
          v-else :data="filteredStats" size="small" highlight-current-row
          :row-class-name="rowClassName"
          data-test="timing-stats-table" @row-click="onRowClick"
        >
          <el-table-column :label="$t('actionTiming.colAction')" min-width="190">
            <template #default="{ row }">
              <div class="timing-action-cell">
                <strong>{{ row.actionName }}</strong>
                <el-tag size="small" effect="plain">{{ categoryLabel(row.category) }}</el-tag>
                <el-tag v-if="anomalyCountByAction.get(row.actionId)" size="small" type="warning" effect="plain">!</el-tag>
              </div>
              <div class="tiny muted">{{ definitionDeviceLabel(definitionById.get(row.actionId)) }} · #{{ row.sequence }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colStandard')" width="92">
            <template #default="{ row }">{{ formatMs(row.standardMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colMean')" width="92">
            <template #default="{ row }">{{ formatMs(row.meanMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colP95')" width="92">
            <template #default="{ row }">{{ formatMs(row.p95Ms) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colLatest')" width="92">
            <template #default="{ row }">{{ formatMs(row.latestMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colCount')" width="72" prop="count" />
          <el-table-column :label="$t('actionTiming.colOutcomes')" width="104">
            <template #default="{ row }">
              <span class="tiny">{{ $t('actionTiming.outcomeSummary', [row.warningCount, row.timeoutCount]) }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colTrend')" width="120">
            <template #default="{ row }">
              <el-tag v-if="row.trend?.degrading" size="small" type="warning">{{ $t('faultAnalysis.trendDegradingTag') }}</el-tag>
              <el-tag v-else size="small" type="success" effect="plain">{{ $t('actionTiming.trendStable') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colOps')" width="84">
            <template #default="{ row }">
              <el-button link type="primary" size="small" @click.stop="selectAction(row.actionId)">{{ $t('actionTiming.viewDetail') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </div>

      <div v-if="selectedStats" class="panel timing-detail" data-test="timing-detail">
        <div class="toolbar timing-detail-head">
          <h3>{{ selectedStats.actionName }}</h3>
          <el-tag size="small" effect="plain">{{ categoryLabel(selectedStats.category) }}</el-tag>
          <span class="tiny muted">{{ definitionDeviceLabel(selectedDefinition) }} · #{{ selectedStats.sequence }} · {{ selectedStats.actionId }}</span>
          <span class="spacer" />
          <el-tag v-if="selectedStats.trend?.degrading" size="small" type="warning">{{ $t('faultAnalysis.trendDegradingTag') }}</el-tag>
        </div>

        <div class="timing-metric-grid">
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colMean') }}</span><strong>{{ formatMs(selectedStats.meanMs) }}</strong></div>
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colP50') }}</span><strong>{{ formatMs(selectedStats.p50Ms) }}</strong></div>
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colP95') }}</span><strong>{{ formatMs(selectedStats.p95Ms) }}</strong></div>
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colP99') }}</span><strong>{{ formatMs(selectedStats.p99Ms) }}</strong></div>
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colMinMax') }}</span><strong>{{ formatMs(selectedStats.minMs) }} – {{ formatMs(selectedStats.maxMs) }}</strong></div>
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colStdDev') }}</span><strong>{{ formatMs(selectedStats.stdDevMs) }}</strong></div>
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colLatest') }}</span><strong>{{ formatMs(selectedStats.latestMs) }}</strong></div>
          <div class="timing-metric"><span class="tiny muted">{{ $t('actionTiming.colDeviation') }}</span><strong>{{ formatRatioPercent(selectedStats.latestDeviationRatio) }}</strong></div>
        </div>
        <p class="tiny muted timing-thresholds">
          {{ $t('actionTiming.thresholdsInfo', [formatMs(selectedStats.standardMs), formatMs(selectedStats.warningMs), formatMs(selectedStats.timeoutMs), selectedStats.windowSize]) }}
        </p>

        <h4>{{ $t('actionTiming.histTitle') }}</h4>
        <div v-show="selectedStats.histogram?.length" ref="histEl" class="timing-chart" data-test="timing-hist-chart" />
        <p v-if="!selectedStats.histogram?.length" class="tiny muted">{{ $t('actionTiming.noHistogram') }}</p>

        <h4>{{ $t('actionTiming.trendTitle') }}</h4>
        <div v-if="selectedStats.trend" class="timing-trend" data-test="timing-trend">
          <div class="timing-segments">
            <div v-for="(value, index) in selectedStats.trend.segmentMeansMs" :key="index" class="timing-segment">
              <span class="tiny muted">{{ $t('actionTiming.segmentLabel', [index + 1]) }}</span>
              <strong>{{ formatMs(value) }}</strong>
            </div>
          </div>
          <p class="tiny">
            {{ $t('actionTiming.trendSlope', [formatSignedPercent(selectedStats.trend.slopePctPer100OfStandard), formatMs(selectedStats.trend.slopeMsPer100)]) }}
            <span v-if="selectedStats.trend.note"> · {{ selectedStats.trend.note }}</span>
          </p>
        </div>
        <p v-else class="tiny muted">{{ $t('faultAnalysis.noTrend') }}</p>

        <p class="tiny muted timing-precision">
          {{ $t('actionTiming.precisionNote', [
            selectedStats.precision?.timestampSource ?? '',
            precisionLabel(selectedStats.precision?.confidence ?? ''),
            formatMs(selectedStats.precision?.maxMeasurementErrorMs),
            selectedStats.precision?.note ?? ''
          ]) }}
        </p>

        <h4>{{ $t('actionTiming.recordsTitle') }}</h4>
        <p v-if="!selectedRecords.length" class="tiny muted">{{ $t('actionTiming.noRecords') }}</p>
        <el-table v-else :data="selectedRecords" size="small" max-height="320" data-test="timing-records-table">
          <el-table-column :label="$t('faultAnalysis.time')" width="165">
            <template #default="{ row }">{{ formatTime(row.startTs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colDuration')" width="96">
            <template #default="{ row }">{{ formatMs(row.durationMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colDeviation')" width="96">
            <template #default="{ row }">{{ formatRatioPercent(row.deviationRatio) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colOutcome')" width="92">
            <template #default="{ row }"><el-tag size="small" :type="outcomeType(row.outcome)">{{ outcomeLabel(row.outcome) }}</el-tag></template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colConfidence')" width="120">
            <template #default="{ row }">{{ precisionLabel(row.timingConfidence) }} · ±{{ formatMs(row.maxMeasurementErrorMs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('actionTiming.colDetail')" min-width="160" prop="detail" show-overflow-tooltip />
        </el-table>

        <template v-if="selectedAnomalies.length">
          <h4>{{ $t('actionTiming.actionAnomalies') }}</h4>
          <ul class="timing-anomaly-list">
            <li v-for="(anomaly, index) in selectedAnomalies" :key="index">
              <el-tag size="small" :type="severityType(anomaly.severity)">{{ severityLabel(anomaly.severity) }}</el-tag>
              <strong>{{ anomaly.title }}</strong> · {{ anomaly.detail }}
              <div class="tiny muted">{{ anomaly.basis }}</div>
            </li>
          </ul>
        </template>
      </div>
    </template>

    <el-dialog v-model="configOpen" :title="$t('actionTiming.configTitle')" width="760px" destroy-on-close>
      <p class="tiny muted">{{ $t('actionTiming.configHint') }}</p>
      <div class="toolbar timing-config-tools">
        <el-button size="small" :loading="configLoadingExample" data-test="timing-load-example" @click="loadExample">{{ $t('actionTiming.loadExample') }}</el-button>
        <span class="tiny muted">{{ $t('actionTiming.loadExampleHint') }}</span>
      </div>
      <el-input v-model="configText" type="textarea" :rows="18" spellcheck="false" data-test="timing-config-text" />
      <el-alert v-if="configError" :title="configError" type="error" :closable="false" show-icon class="timing-config-error" data-test="timing-config-error" />
      <template #footer>
        <el-button @click="configOpen = false">{{ $t('faultCommon.cancel') }}</el-button>
        <el-button type="primary" :loading="configSaving" data-test="timing-config-save" @click="saveConfig">{{ $t('faultCommon.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.timing-page { display: flex; flex-direction: column; gap: 12px; }
.timing-toolbar { flex-wrap: wrap; align-items: center; gap: 8px; }
.timing-heading { display: flex; flex-direction: column; gap: 2px; }
.timing-heading h2 { margin: 0; font-size: 18px; }
.timing-kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(130px, 1fr)); gap: 10px; }
.timing-kpi {
  display: flex; flex-direction: column; gap: 4px; padding: 10px 12px;
  border: 1px solid var(--el-border-color-lighter); border-radius: 8px; background: var(--el-bg-color);
}
.timing-kpi strong { font-size: 22px; line-height: 1.1; }
.timing-empty { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
.timing-anomaly-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(280px, 1fr)); gap: 8px; }
.timing-anomaly-card {
  display: flex; flex-direction: column; gap: 4px; text-align: left; padding: 10px;
  border: 1px solid var(--el-border-color-light); border-radius: 8px; background: var(--el-bg-color); color: inherit; cursor: pointer;
}
.timing-anomaly-card:hover { border-color: var(--el-color-primary-light-5); }
.timing-anomaly-card.is-active { border-color: var(--el-color-primary); background: var(--el-color-primary-light-9); }
.timing-anomaly-top { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.timing-action-cell { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.timing-page :deep(.is-selected-row) { background: var(--el-color-primary-light-9); }
.timing-detail h4 { margin: 14px 0 6px; font-size: 13px; }
.timing-detail-head { flex-wrap: wrap; margin-bottom: 8px; }
.timing-metric-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(120px, 1fr)); gap: 8px; }
.timing-metric {
  display: flex; flex-direction: column; gap: 2px; padding: 8px 10px;
  border: 1px solid var(--el-border-color-lighter); border-radius: 6px;
}
.timing-metric strong { font-size: 15px; }
.timing-thresholds, .timing-precision { margin: 8px 0 0; line-height: 1.5; }
.timing-chart { width: 100%; height: 220px; }
.timing-segments { display: flex; flex-wrap: wrap; gap: 8px; }
.timing-segment {
  display: flex; flex-direction: column; gap: 2px; padding: 6px 10px;
  border: 1px solid var(--el-border-color-lighter); border-radius: 6px;
}
.timing-trend p { margin: 8px 0 0; }
.timing-anomaly-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
.timing-config-tools { margin: 8px 0; flex-wrap: wrap; }
.timing-config-error { margin-top: 8px; }
</style>