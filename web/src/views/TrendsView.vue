<template>
  <div class="page trends-page">
    <div class="panel">
      <div class="toolbar">
        <!-- 上千点位时 el-select 为每个点位渲染 DOM，展开即卡；改用虚拟列表，只绘制可见行 -->
        <el-select-v2
          v-model="selectedTags"
          :options="tagOptions"
          multiple
          filterable
          collapse-tags
          collapse-tags-tooltip
          :multiple-limit="50"
          :aria-label="$t('trendsView.selectTagsUp50')"
          :placeholder="$t('trendsView.selectTagsUp50')"
          class="trend-tag-picker"
          data-test="tag-picker"
        />
        <span class="tiny muted" data-test="selected-count">{{ $t('trendsView.selectedCount', [selectedTags.length]) }}</span>
        <span v-if="selectedTags.length >= 50" class="tiny trend-limit-hint" data-test="tag-limit-hint">{{ $t('trendsUx.limitReached') }}</span>
        <el-button v-if="selectedTags.length" text data-test="clear-tags" @click="clearTags">{{ $t('trendsView.clearTags') }}</el-button>
        <el-button-group>
          <el-button
            v-for="preset in presets"
            :key="preset.hours"
            :type="activePreset === preset.hours ? 'primary' : 'default'"
            @click="applyPreset(preset.hours)"
          >
            {{ preset.label }}
          </el-button>
        </el-button-group>
        <el-date-picker
          v-model="customRange"
          type="datetimerange"
          :start-placeholder="$t('trendsView.startTime')"
          :end-placeholder="$t('trendsView.endTime')"
          :aria-label="$t('common.timeRange')"
          class="trend-date-range"
          popper-class="trend-date-popper"
          @change="onRangeChange"
        />
        <el-button type="primary" :icon="Search" :loading="loading" @click="startQuery">{{ $t('trendsView.query') }}</el-button>
        <span class="spacer" />
        <el-switch v-model="autoRefresh" :active-text="$t('trendsView.autoRefresh')" data-test="auto-refresh" />
        <el-button :icon="Download" :loading="exporting" :disabled="!hasData || pendingConditions || loading || exporting" data-test="trend-export" @click="exportData">{{ $t('trendsView.exportCsv') }}</el-button>
        <el-button :disabled="diffTraces.length < 2" data-test="trend-diff-open" @click="diffOpen = true">{{ $t('trendDiff.title') }}</el-button>
        <el-button :disabled="!selectedTags.length" data-test="trend-drift-open" @click="driftOpen = true">{{ $t('trendDrift.title') }}</el-button>
      </div>
      <PageStatusBar :issues="pageIssues" @action="onStatusAction" />
      <p v-if="showBackToAlarms" class="tiny" data-test="trend-back-alarms">
        <el-button link type="primary" @click="backToAlarms">{{ $t('trendsUx.backToAlarms') }}</el-button>
      </p>
      <p v-if="resolution || totalPoints" class="trend-meta tiny muted" role="status">
        <span v-if="resolution" data-test="trend-source">{{ $t('trendsView.source', [resolutionLabel]) }}</span>
        <span v-if="totalPoints" data-test="point-count">{{ $t('trendsView.pointCount', [totalPoints, series.length]) }}</span>
        <span v-if="chartModel.pixelSampled" data-test="trend-pixel-sampled">{{ $t('trendsView.pixelSampled', [chartModel.pixelOriginal, chartModel.pixelKept]) }}</span>
        <span v-if="isAggregated && hasData" data-test="trend-granularity">{{ granularityNote }}</span>
      </p>
      <el-tag v-if="staleData" type="warning" effect="dark" size="small" class="trend-stale-badge" data-test="trend-stale-badge">
        {{ $t('trendsView.staleDataBadge') }}
      </el-tag>
      <p v-if="displayedQuery" id="trend-result-context" class="trend-result-context muted tiny" role="status" data-test="trend-result-context">{{ $t('trendsView.resultContext', [formatTime(displayedQuery.from), formatTime(displayedQuery.to), displayedQuery.tagIds.length]) }}</p>
      <p v-if="zoomRange" class="tiny zoom-banner" role="status" data-test="trend-zoom-banner">
        <span data-test="trend-zoom-state">{{ $t('trendsView.zoomDrilled', [formatTime(zoomRange.from), formatTime(zoomRange.to), resolutionLabel]) }}</span>
        <el-button link type="primary" data-test="trend-zoom-reset" @click="resetZoom">{{ $t('trendsView.zoomReset') }}</el-button>
      </p>
      <p v-if="hasData" class="tiny muted" data-test="trend-axis-hint">{{ $t('trendsView.axisGroupingHint') }}</p>
      <p v-if="hasData" class="tiny muted" data-test="trend-line-style-note">{{ $t('trendsView.lineStyleNote') }}</p>
      <p v-if="hasData" class="tiny muted quality-legend" data-test="trend-quality-legend">
        <span>{{ $t('trendsView.qualityLegendTitle') }}</span>
        <span class="quality-legend-item"><i class="quality-swatch bad-swatch" />{{ $t('trendsView.qualityLegendBad') }}</span>
        <span class="quality-legend-item"><i class="quality-swatch sim-swatch" />{{ $t('trendsView.qualityLegendSim') }}</span>
        <span class="quality-legend-item"><i class="quality-swatch gap-swatch" />{{ $t('trendsView.qualityLegendGap') }}</span>
      </p>
      <p v-if="alarmMarks.length" class="tiny muted" data-test="trend-alarm-marks">{{ $t('trendsUx.alarmMarks') }}</p>

      <div class="chart-wrap" :data-presence="pagePresence">
        <div ref="chartRef" class="chart-box" :style="{ height: `${chartModel.height}px` }" role="img" :aria-describedby="displayedQuery ? 'trend-result-context' : undefined" :aria-label="chartDescription" data-test="trend-chart" />
        <div v-if="emptyHint" class="chart-empty" data-test="chart-empty">
          <el-empty :description="emptyHint" :image-size="80">
            <el-button v-if="queryError && totalPoints === 0" data-test="trend-empty-retry" @click="startQuery()">{{ $t('common.retry') }}</el-button>
            <el-button v-if="queried && totalPoints === 0 && unarchivedSelected.length" data-test="trend-empty-archive" @click="router.push('/config/tags')">{{ $t('trendsView.viewArchiveStatus') }}</el-button>
          </el-empty>
        </div>
      </div>

      <div v-if="historyGaps.length" class="gap-layer" data-test="trend-gap-layer">
        <span class="tiny muted">{{ $t('trendsView.gapLayerTitle') }}:</span>
        <span v-for="item in gapLegend" :key="item.kind" class="gap-legend-item tiny" :data-test="`gap-legend-${item.kind}`">
          <i class="gap-swatch" :style="{ background: item.color }" />{{ gapKindLabel(item.kind) }} × {{ item.count }}
        </span>
        <span v-if="hasEstimatedGap" class="tiny muted" data-test="gap-layer-estimated">{{ $t('trendsView.gapLegendEstimated') }}</span>
        <span v-if="hasRecoveredGap" class="tiny muted" data-test="gap-layer-recovered">{{ $t('trendsView.gapLegendRecovered') }}</span>
      </div>

      <div v-if="hasData" class="raw-tools" data-test="raw-segment-tools">
        <el-button v-if="isAggregated" size="small" :type="selectingRaw ? 'primary' : 'default'" data-test="raw-select-start" @click="toggleRawSelection">
          {{ selectingRaw ? $t('trendsView.selectingRange') : $t('trendsView.selectRange') }}
        </el-button>
        <el-button v-if="rawFullRangeAvailable" size="small" data-test="raw-open-range" @click="openFullRawRange">{{ $t('trendsView.viewRawRange') }}</el-button>
        <template v-if="selectedRawRange">
          <span class="tiny mono" data-test="raw-selected-range">{{ formatTime(selectedRawRange.from) }} ~ {{ formatTime(selectedRawRange.to) }}</span>
          <el-button size="small" type="primary" :loading="rawLoading" data-test="raw-open" @click="loadRawSegment">{{ $t('trendsView.viewRawSegment') }}</el-button>
          <el-button text size="small" data-test="raw-clear" @click="clearRawSelection">{{ $t('trendsView.rawSegmentClear') }}</el-button>
        </template>
        <span class="tiny muted">{{ $t('trendsView.rawSegmentHint') }}</span>
      </div>

      <div v-if="rawPanelOpen" v-loading="rawLoading" class="raw-panel" data-test="raw-segment-panel">
        <div class="raw-head">
          <span class="raw-title">{{ $t('trendsView.rawSegmentTitle') }}</span>
          <span v-if="rawQueryRange" class="tiny mono muted" data-test="raw-panel-range">{{ formatTime(rawQueryRange.from) }} ~ {{ formatTime(rawQueryRange.to) }}</span>
        </div>
        <template v-if="!rawLoading">
          <el-alert v-if="rawError" :title="rawError" type="warning" :closable="false" show-icon data-test="raw-segment-message" />
          <el-alert v-else-if="rawUnavailable" :title="rawUnavailable" type="warning" :closable="false" show-icon data-test="raw-segment-message" />
          <el-alert v-else-if="!rawPointCount" :title="$t('trendsView.rawSegmentEmpty')" type="info" :closable="false" show-icon data-test="raw-segment-message" />
          <template v-else>
            <p class="tiny muted" data-test="raw-segment-count">
              {{ $t('trendsView.rawSegmentCount', [rawPointCount, rawTagCount]) }}
              <span data-test="raw-loaded-count"> · {{ $t('trendsView.rawRowsLoaded', [rawRows.length]) }}</span>
              <span v-if="rawLoadingMore"> · {{ $t('trendsView.rawRowsLoadingMore') }}</span>
            </p>
            <p v-if="rawCapped" class="tiny muted" data-test="raw-segment-truncated">{{ $t('trendsView.rawRowsCapped', [RAW_ROW_CAP]) }}</p>
            <!-- 100,000 行原始记录表：只挂载视口附近的几十行，滚动接近已加载末尾时按 nextCursor 追加下一页 -->
            <div
              ref="rawScrollRef"
              class="raw-table-wrap raw-virtual"
              role="table"
              :aria-rowcount="rawRows.length"
              data-test="raw-virtual-table"
              @scroll.passive="onRawScroll"
            >
              <div class="raw-virtual-header raw-grid" role="row">
                <span role="columnheader">{{ $t('trendsView.time') }}</span>
                <span role="columnheader">{{ $t('trendsView.tags') }}</span>
                <span role="columnheader">{{ $t('trendsView.value') }}</span>
                <span role="columnheader">{{ $t('trendsView.quality') }}</span>
                <span role="columnheader">{{ $t('trendsView.sourceColumn') }}</span>
              </div>
              <div class="raw-virtual-canvas" role="rowgroup" :style="{ height: `${rawWindow.totalHeight}px` }">
                <div
                  v-for="(row, index) in visibleRawRows"
                  :key="row.key"
                  class="raw-virtual-row raw-grid"
                  role="row"
                  data-test="raw-row"
                  :style="{ transform: `translateY(${rawWindow.offset + index * RAW_ROW_HEIGHT}px)`, height: `${RAW_ROW_HEIGHT}px` }"
                >
                  <span class="mono" role="cell">{{ formatTime(row.ts) }}</span>
                  <span role="cell">{{ row.tag }}</span>
                  <span class="mono" role="cell">{{ row.displayValue }}</span>
                  <span role="cell">{{ row.quality }}</span>
                  <span role="cell">{{ row.source }}</span>
                </div>
              </div>
            </div>
          </template>
        </template>
      </div>

      <!-- 画布上的报警圆点只能点击，键盘无法选中；列表给同一条报警一个可聚焦、可核对的入口 -->
      <details v-if="alarmRows.length" class="trend-alarm-list" data-test="trend-alarm-list">
        <summary data-test="trend-alarm-summary">{{ $t('trendsUx.alarmListTitle', [alarmRows.length]) }}</summary>
        <p class="tiny muted alarm-list-hint">{{ $t('trendsUx.alarmListHint') }}</p>
        <ul class="alarm-rows">
          <li v-for="alarm in visibleAlarmRows" :key="alarm.id">
            <button type="button" class="alarm-row" data-test="trend-alarm-row" @click="openAlarm(alarm)">
              <time :datetime="isoTime(alarm.startTs)">{{ formatTime(alarm.startTs) }}</time>
              <el-tag :type="levelType(alarm.level)" size="small" effect="plain">{{ levelLabel(alarm.level) }}</el-tag>
              <span class="alarm-tag">{{ alarm.tagId ? tagName(alarm.tagId) : $t('trendsUx.alarmNoTag') }}</span>
              <span class="alarm-text">{{ alarm.message }}</span>
            </button>
          </li>
        </ul>
        <el-button v-if="alarmRows.length > visibleAlarmRows.length" link type="primary" data-test="trend-alarm-more" @click="alarmListLimit += 50">
          {{ $t('trendsUx.alarmListMore', [alarmRows.length - visibleAlarmRows.length]) }}
        </el-button>
      </details>

      <TrendPlaybackBar
        v-if="hasData"
        :playing="playing"
        :cursor-ts="cursorTs"
        :display-from="displayFrom"
        :display-to="displayTo"
        :play-step="playStep"
        :speed="speed"
        :cursor-values="cursorValues"
        :compare-enabled="compareEnabled"
        :compare-a="compareA"
        :compare-values="compareValues"
        @toggle="togglePlay"
        @reset="seek(displayFrom)"
        @seek="onSeek"
        @update:speed="speed = $event"
        @toggle-compare="toggleCompare"
        @set-compare-a="setCompareA"
      />

      <TrendAnalysisPanel
        :show="!!displayedQuery && series.length > 0"
        :loading="analysisLoading"
        :error="analysisError"
        :can-analyze="canAnalyze"
        :coverage-summary="coverageSummary"
        :scope-hint="analysisScopeHint"
        :qualities="qualities"
        :rows="analysisRows"
        :display-from="displayFrom"
        :display-to="displayTo"
        :gaps="analysisGaps"
        :holds="analysisHolds"
      />
      <TrendDriftPanel
        v-model="driftOpen"
        :tags="selectedTagRows.map(tag => ({ id: tag.id, name: tag.name }))"
        :from="displayedQuery?.from ?? Date.now() - 24 * 3600_000"
        :to="displayedQuery?.to ?? Date.now()"
      />
      <TrendDiffPanel
        v-model="diffOpen"
        :traces="diffTraces"
        :from="displayFrom"
        :to="displayTo"
        :gaps="historyGaps"
        :resolution-label="resolutionLabel"
      />
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Download, Search } from '@element-plus/icons-vue'
import * as echarts from '../charts'
import { alarmApi, deviceApi, historyApi, tagApi } from '../api'
import { errorMessage } from '../api/http'
import type { AlarmEvent, Device, HistoryAnalysisResult, HistoryGap, HistoryPoint, HistoryQualityInterval, HistoryRawRow, HistorySeries, Tag, TagQuality } from '../types'
import { exportCsv, formatTime, levelLabel, levelType, qualityLabels } from '../utils'
import { formatValue } from '../utils'
import { usePolling } from '../composables/usePolling'
import { useVirtualRows } from '../composables/useVirtualRows'
import { derivePagePresence, isForbiddenError, useBrowserOnline } from '../composables/pagePresence'
import { tr } from '../i18n'
import { chartPalette, onThemeChanged } from '../theme'
import { positiveQueryId } from '../nav/query'
import { visibleNavItems } from '../nav/catalog'
import { useAuthStore } from '../stores/auth'
import { readLastNumber, readLastText, rememberNumber, rememberText } from '../composables/lastChoice'
import { createQuerySync } from '../composables/routeQuery'
import TrendPlaybackBar from '../components/TrendPlaybackBar.vue'
import TrendAnalysisPanel from '../components/TrendAnalysisPanel.vue'
import TrendDriftPanel from '../components/TrendDriftPanel.vue'
import TrendDiffPanel from '../components/TrendDiffPanel.vue'
import PageStatusBar, { type PageIssue } from '../components/PageStatusBar.vue'
import { buildTrendChart, formatTrendValue, type TrendAlarmMark, type TrendChartLabels, type TrendTrace } from '../components/trendChart'
import { compareTrendReadings, pointAtOrBefore, readTrendCursor, type TrendCompareReason, type TrendCompareValue, type TrendCursorReading, type TrendCursorValue } from '../components/trendCursor'

const route = useRoute()
const router = useRouter()
const querySync = createQuerySync(() => route.query, ['tagIds', 'tagId', 'preset', 'from', 'to'])
const devices = ref<Device[]>([])
const tags = ref<Tag[]>([])
const selectedTags = ref<number[]>([])
const PRESET_HOURS = [1, 6, 24, 168, 720]
const rememberedPreset = readLastNumber('trends-preset')
const initialPreset = rememberedPreset != null && PRESET_HOURS.includes(rememberedPreset) ? rememberedPreset : 1
const customRange = ref<[Date, Date] | null>(null)
const driftOpen = ref(false)
const diffOpen = ref(false)
const exporting = ref(false)
const exportError = ref('')
// 局部放大后重新查询的高分辨率区间；null 表示当前显示用户选择的完整范围。
const zoomRange = ref<{ from: number; to: number } | null>(null)
const from = ref(Date.now() - initialPreset * 3600_000)
const to = ref(Date.now())
const loading = ref(false)
const resolution = ref('')
const downsampled = ref(false)
const series = ref<HistorySeries[]>([])
const historyGaps = ref<HistoryGap[]>([])
const chartRef = ref<HTMLDivElement>()
// 图表容器实际像素宽度：按像素保峰降采样依赖它，窗口缩放/侧栏收起时由 ResizeObserver 更新。
const chartWidth = ref(0)
let chart: echarts.ECharts | null = null
// 预置范围高亮：点了哪个按钮一眼可见；手动改日期后取消高亮
const activePreset = ref<number | null>(initialPreset)
const autoRefresh = ref(false)
// 是否已执行过查询：区分「还没查」和「查了但没数据」，空状态文案不同
const queried = ref(false)
const queryError = ref('')
const queryErrorForbidden = ref(false)
const backgroundRefreshing = ref(false)
const backgroundError = ref('')
// 浏览器恢复联网后自动补拉（失败过或条件已变时才需要），筛选条件和时间范围始终保留在 URL/控件里。
const online = useBrowserOnline(() => {
  if (!disposed && selectedTags.value.length && (queryError.value || backgroundError.value || pendingConditions.value)) void query(false, hasData.value)
})
const catalogError = ref('')
const catalogLoading = ref(false)
const contextError = ref('')
interface DisplayedQuery { tagIds: number[]; from: number; to: number; key: string }
const displayedQuery = ref<DisplayedQuery | null>(null)
const conditionKey = computed(() => JSON.stringify({
  tagIds: selectedTags.value,
  preset: activePreset.value,
  range: customRange.value?.map(date => date.getTime()) ?? (activePreset.value === null ? [from.value, to.value] : null)
}))
const pendingConditions = computed(() => !!displayedQuery.value && displayedQuery.value.key !== conditionKey.value)
const displayFrom = computed(() => displayedQuery.value?.from ?? from.value)
const displayTo = computed(() => displayedQuery.value?.to ?? to.value)

const analysis = ref<HistoryAnalysisResult | null>(null)
const gapLegendColors: Record<HistoryGap['kind'], string> = {
  BadQuality: 'rgba(200, 80, 80, 0.55)',
  InvalidQuality: 'rgba(200, 80, 80, 0.55)',
  Rejected: 'rgba(180, 120, 0, 0.65)',
  SampleRejected: 'rgba(180, 120, 0, 0.65)',
  GapMarkerRejected: 'rgba(120, 110, 90, 0.55)',
  SpoolDropped: 'rgba(160, 60, 160, 0.6)',
  Quarantined: 'rgba(200, 110, 30, 0.65)',
  Disconnected: 'rgba(170, 60, 30, 0.65)',
  DeviceOffline: 'rgba(170, 60, 30, 0.65)',
  DatabaseFailure: 'rgba(200, 40, 120, 0.55)',
  RecoveryPending: 'rgba(200, 40, 120, 0.4)',
  RecoveryCompleted: 'rgba(30, 150, 90, 0.5)',
  Simulated: 'rgba(30, 120, 180, 0.55)',
  Missing: 'rgba(120, 120, 120, 0.45)'
}
const gapLegend = computed(() => {
  const counts = new Map<HistoryGap['kind'], number>()
  for (const gap of historyGaps.value) counts.set(gap.kind, (counts.get(gap.kind) ?? 0) + 1)
  return [...counts.entries()].map(([kind, count]) => ({ kind, count, color: gapLegendColors[kind] }))
})
const hasEstimatedGap = computed(() => historyGaps.value.some(gap => gap.rangeConfidence === 'Estimated'))
const hasRecoveredGap = computed(() => historyGaps.value.some(gap => gap.recoveryStatus === 'Completed' || gap.kind === 'RecoveryCompleted'))
const analysisGaps = computed(() => analysis.value?.gaps ?? historyGaps.value)
const analysisHolds = computed(() => analysis.value?.holds ?? [])
const analysisLoading = ref(false)
const analysisError = ref('')
const cursorTs = ref(from.value)
const playing = ref(false)
// 1× 为实时速度；大倍速用于快速浏览长区间，300× 即 1 秒回放 5 分钟数据。

const speed = ref(60)
let playTimer: number | undefined
let querySeq = 0
let disposed = false, catalogLoaded = false
// 过期请求取消：新查询发出时中止旧请求，避免旧响应晚到覆盖新数据或长期占用服务端查询槽位。
let activeQuery: AbortController | null = null
let activeRaw: AbortController | null = null
let activeExport: AbortController | null = null
let activeAnalysis: AbortController | null = null
let activeAlarmMarks: AbortController | null = null
let zoomTimer: number | undefined
let suppressZoomUntil = 0
function abortActiveQuery(): void {
  if (activeQuery) { activeQuery.abort(); activeQuery = null }
}
function abortAuxiliaryQueries(): void {
  activeAnalysis?.abort(); activeAnalysis = null
  activeAlarmMarks?.abort(); activeAlarmMarks = null
}
function isCancelError(error: unknown): boolean {
  const err = error as { code?: string; name?: string } | null
  return err?.code === 'ERR_CANCELED' || err?.name === 'CanceledError' || err?.name === 'AbortError'
}

const seriesColors = ['#1668dc', '#1e9e6a', '#d48806', '#d4380d', '#722ed1', '#13c2c2', '#eb2f96', '#fa8c16']
const BAD_QUALITY_COLOR = '#cf1322'
const SIMULATED_COLOR = '#722ed1'
// 原始采样查询上限与后端一致：≤6h 自动返回原始分辨率；放大到 ≤6h 即重新查询原始数据。
const RAW_LIMIT_MS = 6 * 3600_000
const FIVE_MINUTE_LIMIT_MS = 7 * 24 * 3600_000
const RAW_EXPORT_CHUNK_MS = 6 * 3600_000
const qualities: TagQuality[] = ['Good', 'Uncertain', 'Bad', 'CommFailure']
const valueLabels: TrendChartLabels = {
  unitless: tr('trendsView.unitlessAxis'), boolean: tr('trendsView.booleanAxis'),
  aggregateBoolean: tr('trendsView.aggregateBooleanAxis'),
  zero: tr('realtimeMonitor.bitZero'), one: tr('realtimeMonitor.bitOne'),
  formatNumber: value => formatValue(value, 3),
  badQualityStyle: tr('trendsView.badQualityLine'), simulatedStyle: tr('trendsView.simulatedLine'),
  badQualityColor: BAD_QUALITY_COLOR, simulatedColor: SIMULATED_COLOR
}
const chartTraces = computed<TrendTrace[]>(() => series.value.map(item => {
  const tag = tags.value.find(tag => tag.id === item.tagId)
  return { ...item, name: tagName(item.tagId), unit: tag?.unit?.trim() ?? '', isBoolean: tag?.dataType === 'Bool', color: colorFor(item.tagId) }
}))
const diffTraces = computed(() => chartTraces.value.map(trace => ({
  tagId: trace.tagId, name: trace.name, unit: trace.unit, isBoolean: trace.isBoolean, points: trace.points
})))
const auth = useAuthStore()
const alarmMarkLimit = 500
const alarmMarks = ref<TrendAlarmMark[]>([])
const alarmMarksCapped = ref(false)
const alarmMarksError = ref('')
const trendAlarms = ref<AlarmEvent[]>([])
// 图表只能点圆点，键盘和读屏用户需要等价的列表入口；默认先给 20 条，避免一次铺满整页。
const alarmListLimit = ref(20)
const alarmRows = computed(() => [...trendAlarms.value].sort((a, b) => b.startTs - a.startTs))
const visibleAlarmRows = computed(() => alarmRows.value.slice(0, alarmListLimit.value))
function isoTime(ts: number): string { return new Date(ts).toISOString() }
function openAlarm(alarm: AlarmEvent): void { void router.push(alarmPageQuery(alarm)) }
const showBackToAlarms = computed(() => {
  const back = window.history.state?.back
  return typeof back === 'string' && back.startsWith('/alarms')
})
function backToAlarms(): void {
  if (showBackToAlarms.value) router.back()
  else void router.push('/alarms?state=unack')
}
const canViewAlarms = computed(() => visibleNavItems(auth.user).some(item => item.path === '/alarms'))
// chartPalette 读取 localStorage，不是响应式数据；主题切换时递增版本号让图表配置重新构建。
const themeVersion = ref(0)
const chartModel = computed(() => {
  void themeVersion.value
  return buildTrendChart(chartTraces.value, { gaps: historyGaps.value,
    from: displayFrom.value, to: displayTo.value, resolution: resolution.value, palette: chartPalette(), labels: valueLabels,
    marks: alarmMarks.value, pixelWidth: chartWidth.value || undefined
  })
})
const hasBooleanTraces = computed(() => chartTraces.value.some(trace => trace.isBoolean && trace.points.length))
const hasAggregatedBooleans = computed(() => hasBooleanTraces.value && resolution.value !== 'Raw')
// 页面级错误/提示统一走状态条：单条时原位显示，多条时折叠，避免把图表推到首屏之外。
const selectedTagRows = computed(() => selectedTags.value
  .map(id => tags.value.find(tag => tag.id === id))
  .filter((tag): tag is Tag => !!tag))
const unarchivedSelected = computed(() => selectedTagRows.value.filter(tag => tag.archiveMode === 'None'))
const pageIssues = computed<PageIssue[]>(() => {
  const issues: PageIssue[] = []
  if (catalogError.value) issues.push({ id: 'catalog', test: 'trend-catalog-error', level: 'error', message: catalogError.value, action: tr('common.retry'), actionTest: 'trend-catalog-retry' })
  if (!online.value && hasData.value) issues.push({ id: 'offline', test: 'trend-offline', level: 'warning', message: tr('pageState.offline') })
  if (backgroundRefreshing.value && hasData.value) issues.push({ id: 'refreshing', test: 'trend-refreshing', level: 'info', message: tr('pageState.refreshing') })
  if (backgroundError.value && hasData.value) issues.push({ id: 'background', test: 'trend-stale', level: 'warning', message: tr('pageState.stale'), detail: backgroundError.value, action: tr('common.retry'), actionTest: 'trend-stale-retry' })
  if (queryError.value) issues.push({ id: 'query', test: 'trend-query-error', level: 'error', message: queryError.value, detail: hasData.value ? tr('pageState.staleRefresh') : undefined, action: tr('common.retry'), actionTest: 'trend-query-retry' })
  if (contextError.value) issues.push({ id: 'context', test: 'trend-context-error', level: 'warning', message: contextError.value })
  if (pendingConditions.value) issues.push({ id: 'pending', test: 'trend-pending-conditions', level: 'warning', message: tr('trendsView.conditionsChanged') })
  if (hasAggregatedBooleans.value) issues.push({ id: 'boolean', test: 'trend-boolean-aggregate', level: 'warning', message: tr('trendsView.aggregateBooleanHint') })
  else if (hasBooleanTraces.value && downsampled.value) issues.push({ id: 'sampled', test: 'trend-boolean-sampled', level: 'warning', message: tr('trendsView.sampledBooleanHint') })
  if (unarchivedSelected.value.length) issues.push({ id: 'unarchived', test: 'trend-unarchived', level: 'warning', message: tr('trendsView.unarchivedSelected', [unarchivedSelected.value.map(tag => tag.name).join('、')]), action: tr('trendsView.viewArchiveStatus'), actionTest: 'trend-unarchived-action' })
  if (alarmMarksCapped.value) issues.push({ id: 'marks-capped', test: 'trend-alarm-marks-capped', level: 'warning', message: tr('trendsUx.alarmMarksCapped', [alarmMarkLimit]) })
  if (alarmMarksError.value) issues.push({ id: 'marks-error', test: 'trend-alarm-marks-error', level: 'warning', message: alarmMarksError.value })
  if (exportError.value) issues.push({ id: 'export', test: 'trend-export-error', level: 'error', message: exportError.value })
  return issues
})
function onStatusAction(id: string): void {
  if (id === 'catalog') void loadCatalog()
  if (id === 'query' || id === 'background' || id === 'offline') void query()
  if (id === 'unarchived') void router.push('/config/tags')
}
// 统一存在态：未授权 / 首次加载 / 无数据失败 / 失联 / 过期 / 后台刷新 / 空 / 正常。
const pagePresence = computed(() => derivePagePresence({
  loading: loading.value,
  refreshing: backgroundRefreshing.value,
  hasData: hasData.value,
  error: queryError.value || undefined,
  forbidden: queryErrorForbidden.value,
  stale: (!!backgroundError.value || !!queryError.value) && hasData.value,
  disconnected: !online.value
}))
const chartDescription = computed(() => [tr('model.lineChart'), ...chartModel.value.tracks.map(track => track.label)].join(' · '))

// 最近使用测点：上千点位的站点里，靠全量下拉翻找太慢；按用户记在本机，不进服务端配置
const RECENT_TAG_KEY = 'trend_recent_tags'
const RECENT_TAG_LIMIT = 8
function readRecentTagIds(): number[] {
  return readLastText(RECENT_TAG_KEY)
    .split(',')
    .map(part => positiveQueryId(part.trim()))
    .filter((id): id is number => id !== undefined)
    .slice(0, RECENT_TAG_LIMIT)
}
const recentTagIds = ref<number[]>(readRecentTagIds())
const recentTags = computed(() => recentTagIds.value
  .map(id => tags.value.find(tag => tag.id === id))
  .filter((tag): tag is Tag => !!tag && tag.dataType !== 'String'))
// 已出现在「最近使用」里的测点不再重复列进全量组，避免同一测点出现两次
const otherTags = computed(() => {
  const recent = new Set(recentTags.value.map(tag => tag.id))
  return tags.value.filter(tag => tag.dataType !== 'String' && !recent.has(tag.id))
})
// select-v2 的 options：分组结构与原来的 el-option-group 一致，标签在这里一次算好，
// 避免每次展开下拉都逐条 find 设备名
const deviceNames = computed(() => new Map(devices.value.map(device => [device.id, device.name])))
const tagOptions = computed(() => {
  if (!tags.value.length) return []
  const toOption = (tag: Tag) => ({
    value: tag.id,
    label: `${deviceNames.value.get(tag.deviceId ?? -1) ?? (tag.deviceId ? `#${tag.deviceId}` : tr('trendsView.calculatedTags'))} / ${tag.name}${tag.archiveMode === 'None' ? tr('trendsView.unarchivedSuffix') : ''}`
  })
  const groups: { label: string; options: { value: number; label: string }[] }[] = []
  if (recentTags.value.length) groups.push({ label: tr('trendsUx.recentTags'), options: recentTags.value.map(toOption) })
  groups.push({ label: tr('trendsUx.allTags'), options: otherTags.value.map(toOption) })
  return groups
})
function rememberRecentTags(ids: number[]): void {
  if (!ids.length) return
  const next = [...new Set([...ids, ...recentTagIds.value])].slice(0, RECENT_TAG_LIMIT)
  recentTagIds.value = next
  rememberText(RECENT_TAG_KEY, next.join(','))
}

const presets = [
  { label: tr('trendsView.text1Hour'), hours: 1 },
  { label: tr('trendsView.text6Hours'), hours: 6 },
  { label: tr('trendsView.text24Hours'), hours: 24 },
  { label: tr('trendsView.text7Days'), hours: 24 * 7 },
  { label: tr('trendsView.text30Days'), hours: 24 * 30 }
]

const resolutionLabel = computed(() => {
  const base = resolution.value === 'Raw' ? tr('trendsView.rawData')
    : resolution.value === 'FiveMinute' ? tr('trendsView.text5MinuteAggregates')
      : resolution.value === 'Hour' ? tr('trendsView.hourlyAggregates')
        : resolution.value
  if (resolution.value === 'Raw' && downsampled.value) return tr('trendsView.rawDownsampled')
  return downsampled.value ? tr('trendsView.downsampledSource', [base]) : base
})

const totalPoints = computed(() => series.value.reduce((sum, item) => sum + item.points.length, 0))
const hasData = computed(() => totalPoints.value > 0)
// 过期数据明显标识：已有曲线但刷新失败/离线时保留旧曲线并亮出警告徽标（与 PageStatusBar/页存在态一致）。
const staleData = computed(() => hasData.value && (!!backgroundError.value || !!queryError.value || !online.value))
const canAnalyze = computed(() => !!displayedQuery.value && displayedQuery.value.tagIds.length <= 20 && displayTo.value - displayFrom.value <= 24 * 3600_000)
const playStep = computed(() => Math.max(1, Math.round((displayTo.value - displayFrom.value) / 2000)))

// 查询前 / 无数据时给出明确提示，避免图表区只是一片空白
const emptyHint = computed(() => {
  if (loading.value) return ''
  if (catalogError.value && !catalogLoaded) return catalogError.value
  if (queryErrorForbidden.value && totalPoints.value === 0) return tr('pageState.forbidden')
  if (queryError.value && totalPoints.value === 0) return queryError.value
  if (contextError.value && selectedTags.value.length === 0) return contextError.value
  if (selectedTags.value.length === 0) return tr('trendsView.selectTagFirst')
  if (queried.value && totalPoints.value === 0) {
    if (unarchivedSelected.value.length === selectedTagRows.value.length && selectedTagRows.value.length)
      return tr('trendsView.emptyUnarchived')
    if (unarchivedSelected.value.length)
      return tr('trendsView.emptyMixedUnarchived', [unarchivedSelected.value.map(tag => tag.name).join('、')])
    return tr('trendsView.emptyNoData')
  }
  if (!queried.value) return tr('trendsView.readyToQuery')
  return ''
})
const analysisScopeHint = computed(() => {
  if (!canAnalyze.value || !resolution.value) return ''
  if (resolution.value === 'Raw' && !downsampled.value) return ''
  return tr('trendsView.analysisScopeHint', [resolutionLabel.value])
})

interface AnalysisRow {
  tagId: number
  name: string
  color: string
  timeWeightedAvg: number | null
  min: number | null
  max: number | null
  integralHours: number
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

const analysisRows = computed<AnalysisRow[]>(() => {
  if (!analysis.value) return []
  return analysis.value.tags.map((item) => ({
    tagId: item.tagId,
    name: tagLabel(item.tagId),
    color: colorFor(item.tagId),
    timeWeightedAvg: item.timeWeightedAvg,
    min: item.min,
    max: item.max,
    integralHours: item.integralHours,
    coverage: item.coverage,
    goodSamples: item.goodSamples,
    samples: item.samples,
    simulatedMs: item.simulatedMs ?? 0,
    stdDev: item.stdDev ?? null,
    slopePerHour: item.slopePerHour ?? null,
    maxRatePerMinute: item.maxRatePerMinute ?? null,
    quality: item.quality,
    qualityTruncated: item.qualityTruncated
  }))
})

const coverageSummary = computed(() => {
  if (!analysisRows.value.length) return '0'
  return (analysisRows.value.reduce((sum, item) => sum + item.coverage, 0) / analysisRows.value.length).toFixed(2)
})

const cursorValues = computed<TrendCursorValue[]>(() =>
  series.value.map((item) => {
    const tag = tags.value.find(tag => tag.id === item.tagId)
    const isBoolean = tag?.dataType === 'Bool'
    const unit = tag?.unit ?? ''
    const aggregated = resolution.value !== 'Raw'
    const reading = readingFor(item, cursorTs.value)
    const base = {
      tagId: item.tagId, name: tagName(item.tagId), color: colorFor(item.tagId),
      value: reading.value, quality: reading.quality, source: reading.source
    }
    if (reading.source === 'gap') {
      const gapName = gapKindLabel(reading.gapKind ?? 'Missing')
      const reference = reading.referenceTs != null && reading.referenceValue != null
        ? `${tr('trendsView.cursorReference')} ${compactTime(reading.referenceTs, cursorTs.value)} · ${formatTrendValue(reading.referenceValue, { unit, isBoolean }, aggregated, valueLabels)}${reading.referenceSimulated ? ` · ${tr('trendsView.qualitySimulated')}` : reading.referenceQuality && reading.referenceQuality !== 'Good' ? ` · ${qualityLabels[reading.referenceQuality]}` : ''}`
        : undefined
      return {
        ...base,
        displayValue: tr('trendsView.noReliableReading'),
        sourceLabel: tr('trendsView.cursorGapLabel', [gapName]),
        reference,
        unreliable: true
      }
    }
    if (reading.source === 'none') {
      if (reading.referenceTs == null) {
        return { ...base, displayValue: '-', sourceLabel: tr('trendsView.noPointBefore') }
      }
      return { ...base, displayValue: '-', sourceLabel: tr('trendsView.cursorSourceNone') }
    }
    const displayValue = reading.value == null ? undefined : formatTrendValue(reading.value, { unit, isBoolean }, aggregated, valueLabels)
    if (reading.source === 'aggregate') {
      return {
        ...base, displayValue,
        sourceLabel: tr('trendsView.cursorSourceAggregate'),
        sourceTime: `${compactTime(reading.bucketFrom ?? reading.sourceTs ?? cursorTs.value, cursorTs.value)}–${compactTime(reading.bucketTo ?? cursorTs.value, cursorTs.value)}`
      }
    }
    return {
      ...base, displayValue,
      sourceLabel: tr(reading.source === 'sample' ? 'trendsView.cursorSourceSample' : 'trendsView.cursorSourcePrevious'),
      sourceTime: reading.sourceTs != null ? compactTime(reading.sourceTs, cursorTs.value) : undefined
    }
  })
)

function readingFor(item: HistorySeries, ts: number): TrendCursorReading {
  const tag = tags.value.find(tag => tag.id === item.tagId)
  return readTrendCursor({
    tagId: item.tagId, points: item.points, ts, resolution: resolution.value,
    gaps: historyGaps.value, isBoolean: tag?.dataType === 'Bool'
  })
}

function compactTime(ts: number, base: number): string {
  const a = new Date(ts)
  const b = new Date(base)
  const pad = (n: number) => String(n).padStart(2, '0')
  const clock = `${pad(a.getHours())}:${pad(a.getMinutes())}:${pad(a.getSeconds())}`
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate()
    ? clock : formatTime(ts)
}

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

const compareEnabled = ref(false)
const compareA = ref<number | null>(null)
function toggleCompare(): void {
  compareEnabled.value = !compareEnabled.value
  compareA.value = compareEnabled.value ? cursorTs.value : null
}
function setCompareA(): void {
  compareA.value = cursorTs.value
}
const compareValues = computed<TrendCompareValue[]>(() => {
  if (!compareEnabled.value || compareA.value == null) return []
  const aTs = compareA.value
  return series.value.map((item) => {
    const tag = tags.value.find(tag => tag.id === item.tagId)
    const isBoolean = tag?.dataType === 'Bool'
    const unit = tag?.unit ?? ''
    const aggregated = resolution.value !== 'Raw'
    const a = readingFor(item, aTs)
    const b = readingFor(item, cursorTs.value)
    const comparison = compareTrendReadings(a, b, { isBoolean })
    const display = (reading: TrendCursorReading) => reading.source === 'gap' || reading.source === 'none' || reading.value == null
      ? (reading.source === 'gap' ? tr('trendsView.noReliableReading') : '-')
      : formatTrendValue(reading.value, { unit, isBoolean }, aggregated, valueLabels)
    const diffDisplay = comparison.comparable && comparison.diff != null
      ? `${comparison.diff > 0 ? '+' : comparison.diff < 0 ? '-' : ''}${formatTrendValue(Math.abs(comparison.diff), { unit, isBoolean: false }, false, valueLabels)}`
      : null
    return {
      tagId: item.tagId, name: tagName(item.tagId), color: colorFor(item.tagId),
      aDisplay: display(a), bDisplay: display(b),
      diffDisplay, reason: compareReasonLabel(comparison.reason)
    }
  })
})
function compareReasonLabel(reason: TrendCompareReason): string {
  const keys: Record<TrendCompareReason, string> = {
    ok: '',
    gap: 'trendsView.compareReasonGap',
    'no-reading': 'trendsView.compareReasonNoReading',
    quality: 'trendsView.compareReasonQuality',
    'same-record': 'trendsView.compareReasonSameRecord',
    boolean: 'trendsView.compareReasonBoolean'
  }
  return keys[reason] ? tr(keys[reason]) : tr('trendsView.compareReasonIncompatible')
}

const isAggregated = computed(() => resolution.value !== '' && resolution.value !== 'Raw')
const granularityNote = computed(() => {
  if (!isAggregated.value) return ''
  const label = resolution.value === 'FiveMinute' ? tr('trendsView.aggregateFiveMinute')
    : resolution.value === 'Hour' ? tr('trendsView.aggregateHour')
      : resolution.value
  return tr('trendsView.granularityNote', [label])
})

const RAW_PAGE_LIMIT = 5000
const RAW_ROW_CAP = 100_000
const RAW_ROW_HEIGHT = 28
const selectingRaw = ref(false)
const selectedRawRange = ref<{ from: number; to: number } | null>(null)
const rawPanelOpen = ref(false)
const rawLoading = ref(false)
const rawLoadingMore = ref(false)
const rawError = ref('')
const rawUnavailable = ref('')
const rawQueryRange = ref<{ from: number; to: number } | null>(null)
const rawRows = ref<RawRow[]>([])
const rawNextCursor = ref<string | null>(null)
const rawHasMore = ref(false)
const rawCapped = ref(false)
const rawTotal = ref<number | null>(null)
let rawSeq = 0

interface RawRow { key: string; tagId: number; ts: number; tag: string; displayValue: string; quality: string; source: string }
const rawPointCount = computed(() => rawTotal.value ?? rawRows.value.length)
const rawTagCount = computed(() => new Set(rawRows.value.map(row => row.tagId)).size)
function toRawRow(item: HistoryRawRow): RawRow {
  const tag = tags.value.find(tag => tag.id === item.tagId)
  const unit = tag?.unit ?? ''
  const isBoolean = tag?.dataType === 'Bool'
  return {
    key: `${item.tagId}-${item.ts}`,
    tagId: item.tagId,
    ts: item.ts,
    tag: tagName(item.tagId),
    displayValue: formatTrendValue(item.value, { unit, isBoolean }, false, valueLabels),
    quality: qualityLabels[item.quality],
    source: item.simulated ? tr('trendsView.sourceSimulation') : tr('trendsView.sourceField')
  }
}
const { containerRef: rawScrollRef, window: rawWindow, onScroll: trackRawScroll, reset: resetRawScroll } =
  useVirtualRows(() => rawRows.value.length, { rowHeight: RAW_ROW_HEIGHT, overscan: 8, fallbackViewportHeight: 280 })
const visibleRawRows = computed(() => rawRows.value.slice(rawWindow.value.start, rawWindow.value.end))
const rawFullRangeAvailable = computed(() => !!displayedQuery.value && displayTo.value - displayFrom.value <= RAW_LIMIT_MS)

function extractBrushRange(params: unknown): { from: number; to: number } | null {
  const payload = params as { areas?: { coordRange?: unknown; coordRanges?: unknown }[]; batch?: { areas?: { coordRange?: unknown; coordRanges?: unknown }[] }[] }
  const areas = payload.areas ?? payload.batch?.[0]?.areas ?? []
  for (const area of areas) {
    const numbers: number[] = []
    const walk = (value: unknown): void => {
      if (typeof value === 'number' && Number.isFinite(value)) numbers.push(value)
      else if (Array.isArray(value)) value.forEach(walk)
    }
    walk(area.coordRange ?? area.coordRanges)
    if (numbers.length >= 2) {
      const from = Math.max(displayFrom.value, Math.min(displayTo.value, Math.min(...numbers)))
      const to = Math.max(displayFrom.value, Math.min(displayTo.value, Math.max(...numbers)))
      if (to > from) return { from, to }
    }
  }
  return null
}

function deactivateBrush(): void {
  selectingRaw.value = false
  if (!chart) return
  chart.dispatchAction({ type: 'takeGlobalCursor', key: 'brush', brushOption: { brushType: false } })
  chart.dispatchAction({ type: 'brush', areas: [] })
}

function toggleRawSelection(): void {
  if (!chart || !isAggregated.value) return
  if (selectingRaw.value) { deactivateBrush(); return }
  selectingRaw.value = true
  chart.dispatchAction({ type: 'takeGlobalCursor', key: 'brush', brushOption: { brushType: 'lineX', brushMode: 'single' } })
}

function onBrushEnd(params: unknown): void {
  if (!selectingRaw.value) return
  const range = extractBrushRange(params)
  if (!range) return
  selectedRawRange.value = range
  rawPanelOpen.value = false
  rawError.value = ''
  rawUnavailable.value = ''
  rawRows.value = []
  rawNextCursor.value = null
  rawHasMore.value = false
  rawCapped.value = false
  rawTotal.value = null
  deactivateBrush()
}

function clearRawSelection(): void {
  rawSeq++
  activeRaw?.abort()
  activeRaw = null
  selectedRawRange.value = null
  rawPanelOpen.value = false
  rawLoading.value = false
  rawLoadingMore.value = false
  rawError.value = ''
  rawUnavailable.value = ''
  rawQueryRange.value = null
  rawRows.value = []
  rawNextCursor.value = null
  rawHasMore.value = false
  rawCapped.value = false
  rawTotal.value = null
  resetRawScroll()
  if (selectingRaw.value) deactivateBrush()
}

function openFullRawRange(): void {
  if (!rawFullRangeAvailable.value || !displayedQuery.value) return
  const range = { from: displayedQuery.value.from, to: displayedQuery.value.to }
  selectedRawRange.value = range
  void loadRawRange(range)
}

function loadRawSegment(): void {
  if (selectedRawRange.value) void loadRawRange(selectedRawRange.value)
}

async function loadRawRange(range: { from: number; to: number }): Promise<void> {
  if (rawLoading.value) return
  const seq = ++rawSeq
  activeRaw?.abort()
  const controller = new AbortController()
  activeRaw = controller
  rawPanelOpen.value = true
  rawLoading.value = true
  rawLoadingMore.value = false
  rawError.value = ''
  rawUnavailable.value = ''
  rawQueryRange.value = range
  rawRows.value = []
  rawNextCursor.value = null
  rawHasMore.value = false
  rawCapped.value = false
  rawTotal.value = null
  resetRawScroll()
  try {
    if (range.to - range.from > RAW_LIMIT_MS) {
      rawError.value = tr('trendsView.rawSegmentTooLong')
      return
    }
    const tagIds = displayedQuery.value?.tagIds ?? selectedTags.value
    const page = await historyApi.rawRowsPage(tagIds, range.from, range.to, { limit: RAW_PAGE_LIMIT, signal: controller.signal })
    if (seq !== rawSeq || controller.signal.aborted) return
    applyRawPage(page.items)
    rawNextCursor.value = page.nextCursor
    rawHasMore.value = page.hasMore && rawRows.value.length < RAW_ROW_CAP
    rawCapped.value = page.hasMore && rawRows.value.length >= RAW_ROW_CAP
    rawTotal.value = page.total ?? null
  } catch (error) {
    if (seq === rawSeq && !controller.signal.aborted && !isCancelError(error)) {
      rawError.value = errorMessage(error, tr('trendsView.rawSegmentFailed'))
    }
  } finally {
    if (seq === rawSeq) {
      rawLoading.value = false
    }
  }
}

function applyRawPage(items: HistoryRawRow[]): void {
  if (!items.length) return
  rawRows.value.push(...items.map(toRawRow))
}

function onRawScroll(): void {
  trackRawScroll()
  maybeLoadMoreRaw()
}

function maybeLoadMoreRaw(): void {
  if (!rawPanelOpen.value || !rawHasMore.value || rawLoadingMore.value || rawLoading.value) return
  const window = rawWindow.value
  if (window.total > 0 && window.end >= window.total - 10) void loadMoreRawRows()
}

async function loadMoreRawRows(): Promise<void> {
  const cursor = rawNextCursor.value
  const range = rawQueryRange.value
  const tagIds = displayedQuery.value?.tagIds ?? selectedTags.value
  const controller = activeRaw
  if (!cursor || !range || !tagIds.length || rawLoadingMore.value || !rawHasMore.value) return
  if (!controller || controller.signal.aborted) return
  const seq = rawSeq
  rawLoadingMore.value = true
  try {
    const page = await historyApi.rawRowsPage(tagIds, range.from, range.to, { cursor, limit: RAW_PAGE_LIMIT, signal: controller.signal })
    if (seq !== rawSeq || controller.signal.aborted) return
    applyRawPage(page.items)
    rawNextCursor.value = page.nextCursor
    rawHasMore.value = page.hasMore && rawRows.value.length < RAW_ROW_CAP
    rawCapped.value = page.hasMore && rawRows.value.length >= RAW_ROW_CAP
    if (page.total != null) rawTotal.value = page.total
  } catch (error) {
    if (seq === rawSeq && !controller.signal.aborted && !isCancelError(error)) {
      rawError.value = errorMessage(error, tr('trendsView.rawSegmentFailed'))
    }
  } finally {
    if (seq === rawSeq) rawLoadingMore.value = false
  }
}

function deviceName(id: number | null): string {
  if (id === null) return tr('trendsView.calculatedTags')
  return devices.value.find((x) => x.id === id)?.name ?? `#${id}`
}

// 图例和导出必须带设备名：不同设备下常有同名测点（如「温度 1」），只显示测点名无法区分
function tagName(id: number): string {
  const tag = tags.value.find((x) => x.id === id)
  return tag ? `${deviceName(tag.deviceId)} / ${tag.name}` : `#${id}`
}

function tagLabel(id: number): string {
  const unit = tags.value.find(tag => tag.id === id)?.unit?.trim()
  return unit ? `${tagName(id)} [${unit}]` : tagName(id)
}

function colorFor(tagId: number): string {
  const index = series.value.findIndex(item => item.tagId === tagId)
  return seriesColors[(index < 0 ? 0 : index) % seriesColors.length]
}

function applyPreset(hours: number): void {
  zoomRange.value = null
  activePreset.value = hours
  customRange.value = null
  rememberNumber('trends-preset', hours)
  to.value = Date.now()
  from.value = to.value - hours * 3600_000
  void query()
}

// 手动改日期后脱离预置；与预置按钮保持一致：选完即查
function onRangeChange(): void {
  zoomRange.value = null
  if (!customRange.value) { applyPreset(1); return }
  activePreset.value = null
  // 自定义区间不记忆具体时间戳（隔天再打开会变成陈旧区间），只清除预置偏好
  rememberNumber('trends-preset', null)
  void query()
}

// 工具栏/重试按钮显式查询：退出局部放大，回到用户选择的完整范围。
function startQuery(): void {
  zoomRange.value = null
  void query()
}

function resetZoom(): void {
  if (!zoomRange.value) return
  zoomRange.value = null
  void query()
}

function invalidateQuery(): void {
  querySeq++
  abortAuxiliaryQueries()
  loading.value = false
  backgroundRefreshing.value = false
  analysisLoading.value = false
  playing.value = false
  if (zoomTimer !== undefined) { window.clearTimeout(zoomTimer); zoomTimer = undefined }
}

function clearResults(): void {
  invalidateQuery()
  series.value = []
  analysis.value = null
  analysisError.value = ''
  alarmMarks.value = []
  alarmMarksCapped.value = false
  alarmMarksError.value = ''
  trendAlarms.value = []
  resolution.value = ''
  downsampled.value = false
  displayedQuery.value = null
  zoomRange.value = null
  queried.value = false
  queryError.value = ''
  queryErrorForbidden.value = false
  backgroundError.value = ''
  exportError.value = ''
  activeExport?.abort()
  activeExport = null
  exporting.value = false
  compareEnabled.value = false
  compareA.value = null
  clearRawSelection()
  chart?.clear()
}

function clearTags(): void {
  selectedTags.value = []
  contextError.value = ''
  clearResults()
  // 空选择也要写回（tagIds 为空串），否则刷新会恢复上一次的测点
  syncUrl()
}

watch(selectedTags, () => {
  zoomRange.value = null
  contextError.value = ''
  if (!selectedTags.value.length) clearResults()
  else invalidateQuery()
}, { deep: true, flush: 'sync' })

async function query(resetPlayback = true, background = false): Promise<void> {
  if (disposed || selectedTags.value.length === 0) return
  if (background && pendingConditions.value) return

  let requestFrom: number
  let requestTo: number
  if (zoomRange.value) {
    // 局部放大期间不修改用户的时间控件与地址栏，只查询放大后的高分辨率区间。
    requestFrom = zoomRange.value.from
    requestTo = zoomRange.value.to
  } else {
    if (customRange.value) {
      from.value = customRange.value[0].getTime()
      to.value = customRange.value[1].getTime()
    } else if (activePreset.value !== null) {
      to.value = Date.now()
      from.value = to.value - activePreset.value * 3600_000
    }
    requestFrom = from.value
    requestTo = to.value
  }

  const requestTags = [...selectedTags.value]
  if (!Number.isFinite(requestFrom) || !Number.isFinite(requestTo) || requestFrom >= requestTo) {
    invalidateQuery()
    queryError.value = tr('trendsView.invalidRange')
    return
  }
  const requestKey = conditionKey.value
  const seq = ++querySeq
  // 新查询开始前取消仍在上一个查询请求（快速切换时间范围/测点时旧请求立即中止）。
  abortActiveQuery()
  abortAuxiliaryQueries()
  const controller = new AbortController()
  activeQuery = controller
  // 后台自动刷新不点亮全页 loading、不清空已有曲线；失败进入「过期」提示而不是把图变成错误页。
  if (background) {
    backgroundRefreshing.value = true
  } else {
    loading.value = true
    backgroundRefreshing.value = false
    backgroundError.value = ''
  }
  analysisLoading.value = false
  if (resetPlayback) playing.value = false
  if (!background) queryError.value = ''
  // 返回点数由时间跨度和图表绘图区像素宽度决定（服务端每像素最多 2 点、单曲线上限 5000 点）。
  const plotPixelWidth = Math.max(0, Math.floor(chartWidth.value) - 88)
  try {
    const result = await historyApi.query(requestTags, requestFrom, requestTo, {
      pixelWidth: plotPixelWidth > 0 ? plotPixelWidth : undefined,
      signal: controller.signal
    })
    if (seq !== querySeq || controller.signal.aborted) return
    queryError.value = ''
    queryErrorForbidden.value = false
    backgroundError.value = ''
    analysis.value = null
    analysisError.value = ''
    queried.value = true
    resolution.value = result.resolution
    downsampled.value = result.downsampled === true
    series.value = result.series
    historyGaps.value = result.gaps ?? []
    displayedQuery.value = { tagIds: requestTags, from: requestFrom, to: requestTo, key: requestKey }
    syncUrl()
    rememberRecentTags(requestTags)
    if (resetPlayback) {
      playing.value = false
      cursorTs.value = requestFrom
      compareEnabled.value = false
      compareA.value = null
      clearRawSelection()
      deactivateBrush()
    } else {
      cursorTs.value = Math.min(requestTo, Math.max(requestFrom, cursorTs.value))
    }
    render()
    const marksController = new AbortController()
    activeAlarmMarks = marksController
    void loadAlarmMarks(seq, requestTags, requestFrom, requestTo, marksController.signal)
    if (requestTags.length <= 20 && requestTo - requestFrom <= 24 * 3600_000) {
      const analysisController = new AbortController()
      activeAnalysis = analysisController
      void loadAnalysis(seq, requestTags, requestFrom, requestTo, analysisController.signal)
    }
  } catch (error) {
    if (seq !== querySeq || controller.signal.aborted || isCancelError(error)) return
    const message = errorMessage(error, tr('trendsView.queryFailed'))
    if (background && hasData.value) {
      backgroundError.value = message
    } else {
      queryError.value = message
      queryErrorForbidden.value = isForbiddenError(error)
    }
  } finally {
    if (activeQuery === controller) activeQuery = null
    if (seq === querySeq) {
      loading.value = false
      backgroundRefreshing.value = false
    }
  }
}

/** 放大局部区域时重新查询：若当前为聚合/抽稀数据，则对可见区间发起更高分辨率查询（≤6h 自动为原始采样）。 */
function onDataZoom(params: unknown): void {
  if (disposed || loading.value || selectingRaw.value || !displayedQuery.value) return
  if (performance.now() < suppressZoomUntil) return
  const payload = params as { start?: number; end?: number; batch?: { start?: number; end?: number }[] } | undefined
  const part = payload?.batch?.[0] ?? payload
  let start = Number(part?.start)
  let end = Number(part?.end)
  if (!Number.isFinite(start) || !Number.isFinite(end)) {
    const option = chart?.getOption() as { dataZoom?: { start?: number; end?: number }[] } | undefined
    start = Number(option?.dataZoom?.[0]?.start ?? 0)
    end = Number(option?.dataZoom?.[0]?.end ?? 100)
  }
  if (!Number.isFinite(start) || !Number.isFinite(end)) return
  if (start <= 0.01 && end >= 99.99) return
  const baseFrom = displayedQuery.value.from
  const baseTo = displayedQuery.value.to
  const span = baseTo - baseFrom
  if (span <= 0) return
  const clampedStart = Math.max(0, Math.min(100, start))
  const clampedEnd = Math.max(0, Math.min(100, end))
  const visibleFrom = Math.round(baseFrom + span * clampedStart / 100)
  const visibleTo = Math.round(baseFrom + span * clampedEnd / 100)
  const visibleSpan = visibleTo - visibleFrom
  if (visibleSpan <= 0 || visibleSpan >= span * 0.85) return
  // 只有存在更高分辨率可查询（聚合→5 分钟/原始、抽稀→未抽稀）时才重新查询。
  const canRaiseResolution = (visibleSpan <= RAW_LIMIT_MS && resolution.value !== 'Raw')
    || (visibleSpan <= FIVE_MINUTE_LIMIT_MS && resolution.value === 'Hour')
    || ((resolution.value === 'Raw' || resolution.value === 'FiveMinute') && downsampled.value)
  if (!canRaiseResolution) return
  if (Math.abs(baseFrom - visibleFrom) <= Math.max(1000, span * 0.01) && Math.abs(baseTo - visibleTo) <= Math.max(1000, span * 0.01)) return
  if (zoomTimer !== undefined) window.clearTimeout(zoomTimer)
  zoomTimer = window.setTimeout(() => {
    zoomTimer = undefined
    if (disposed || loading.value || !displayedQuery.value) return
    if (visibleFrom < displayedQuery.value.from || visibleTo > displayedQuery.value.to) return
    if (Math.abs(displayedQuery.value.from - visibleFrom) <= Math.max(1000, span * 0.01)
      && Math.abs(displayedQuery.value.to - visibleTo) <= Math.max(1000, span * 0.01)) return
    zoomRange.value = { from: visibleFrom, to: visibleTo }
    void query(true, false)
  }, 260)
}

function exactSampleValue(points: HistoryPoint[], ts: number): number | undefined {
  const point = pointAtOrBefore(points, ts)
  return point && point.ts === ts && point.quality === 'Good' && !point.simulated ? point.value : undefined
}

function alarmPageQuery(alarm: AlarmEvent): { path: string; query: Record<string, string> } {
  const query: Record<string, string> = { focus: String(alarm.id) }
  if (alarm.tagId) query.tagId = String(alarm.tagId)
  // 已恢复且仍搁置或抑制的报警不在“恢复未确认”里，实时筛选会把它滤掉。
  const ended = alarm.endTs != null
  if (ended && (alarm.ackTs != null || alarm.shelved || alarm.suppressed)) {
    const endTs = alarm.endTs ?? alarm.startTs
    const ackTs = alarm.ackTs ?? alarm.startTs
    query.tab = 'history'
    query.from = String(Math.min(alarm.startTs, ackTs, endTs) - 1000)
    query.to = String(Math.max(alarm.startTs, ackTs, endTs) + 1000)
    return { path: '/alarms', query }
  }
  query.state = alarm.shelved && !alarm.endTs ? 'shelved'
    : alarm.suppressed && !alarm.endTs ? 'suppressed'
      : alarm.endTs && !alarm.ackTs ? 'rtnUnack'
        : alarm.ackTs ? 'acked' : 'unack'
  return { path: '/alarms', query }
}

async function loadAlarmMarks(seq: number, tagIds: number[], requestFrom: number, requestTo: number, signal: AbortSignal): Promise<void> {
  alarmMarksError.value = ''
  alarmMarksCapped.value = false
  if (!canViewAlarms.value) { alarmMarks.value = []; trendAlarms.value = []; return }
  try {
    const alarms = await alarmApi.query({ from: requestFrom, to: requestTo, tagIds, touch: true, limit: alarmMarkLimit, includeShelved: true }, signal)
    if (seq !== querySeq || signal.aborted) return
    trendAlarms.value = alarms
    alarmListLimit.value = 20
    alarmMarksCapped.value = alarms.length >= alarmMarkLimit
    const byTag = new Map(series.value.map(item => [item.tagId, item.points]))
    const marks: TrendAlarmMark[] = []
    for (const alarm of alarms) {
      if (!alarm.tagId) continue
      const points = byTag.get(alarm.tagId) ?? []
      const add = (ts: number | null, kind: 'start' | 'ack' | 'return') => {
        if (ts == null || ts < requestFrom || ts > requestTo) return
        const sample = exactSampleValue(points, ts)
        // Occurrence uses the recorded alarm value; ack/return use only an exact valid sample at that instant.
        const y = kind === 'start'
          ? (Number.isFinite(alarm.value) ? alarm.value : sample)
          : sample
        const eventLabel = tr(kind === 'start' ? 'trendsUx.alarmMarkStart' : kind === 'ack' ? 'trendsUx.alarmMarkAck' : 'trendsUx.alarmMarkReturn')
        marks.push({
          tagId: alarm.tagId!,
          alarmId: alarm.id,
          ts,
          y,
          kind,
          shortLabel: eventLabel,
          label: `${eventLabel} · ${alarm.message}${y == null ? ` · ${tr('trendsUx.alarmMarkTimeOnly')}` : ''}`,
          color: kind === 'start' ? '#d4380d' : kind === 'ack' ? '#d48806' : '#389e0d'
        })
      }
      add(alarm.startTs, 'start')
      add(alarm.ackTs, 'ack')
      if (alarm.endTs !== alarm.startTs) add(alarm.endTs, 'return')
    }
    alarmMarks.value = marks
    render()
  } catch (error) {
    if (seq !== querySeq || signal.aborted || isCancelError(error)) return
    alarmMarks.value = []
    trendAlarms.value = []
    alarmListLimit.value = 20
    alarmMarksError.value = errorMessage(error, tr('trendsUx.alarmMarksFailed'))
  } finally { if (activeAlarmMarks?.signal === signal) activeAlarmMarks = null }
}

function onMarkClick(params: unknown): void {
  const click = params as { componentType?: string; data?: { alarmId?: number } }
  const id = click.componentType === 'markPoint' || click.componentType === 'markLine' ? click.data?.alarmId : undefined
  const alarm = id == null ? undefined : trendAlarms.value.find(item => item.id === id)
  if (!alarm) return
  void router.push(alarmPageQuery(alarm))
}

async function loadAnalysis(seq: number, tagIds: number[], requestFrom: number, requestTo: number, signal: AbortSignal): Promise<void> {
  analysisLoading.value = true
  try {
    const result = await historyApi.analyze(tagIds, requestFrom, requestTo, signal)
    if (seq === querySeq && !signal.aborted) analysis.value = result
  } catch (error) {
    if (seq === querySeq && !signal.aborted && !isCancelError(error)) analysisError.value = errorMessage(error, tr('trendsView.analysisFailed'))
  } finally {
    if (seq === querySeq) {
      analysisLoading.value = false
      if (activeAnalysis?.signal === signal) activeAnalysis = null
    }
  }
}

// 自动刷新：默认关闭，避免后台页面持续查询；间隔 30s（实时页为 10s，两者不同）
const autoPolling = usePolling(() => query(false, true), 30000, {
  enabled: () => autoRefresh.value && !loading.value && !backgroundRefreshing.value && !pendingConditions.value && selectedTags.value.length > 0
})
// 刚打开开关时立刻补一次，不必等满 30s
watch(autoRefresh, (on) => { if (on) void autoPolling.run() })

function markerItem(ts: number, label: string, color: string, showLabel: boolean): Record<string, unknown> {
  const p = chartPalette()
  return {
    xAxis: ts,
    lineStyle: { color, width: 1, type: 'dashed' },
    label: {
      show: showLabel,
      formatter: label,
      position: 'insideEndTop',
      color: p.annotationText,
      backgroundColor: p.annotationBg,
      padding: [2, 4],
      borderRadius: 3
    }
  }
}

function mergeMarkLines(base: unknown, extra: Record<string, unknown>[]): Record<string, unknown> | undefined {
  const baseObj = base && typeof base === 'object' ? base as { data?: unknown[] } : null
  const data = [...(Array.isArray(baseObj?.data) ? baseObj!.data : []), ...extra]
  if (!data.length) return undefined
  return { symbol: 'none', silent: false, animation: false, data }
}

function render(): void {
  if (!chart) return
  if (!series.value.some((item) => item.points.length)) {
    chart.clear()
    return
  }
  // 程序化重绘期间忽略 dataZoom 事件，避免把重置缩放误判为用户放大而循环重查。
  suppressZoomUntil = performance.now() + 300
  chart.resize({ height: chartModel.value.height })
  chart.setOption(chartModel.value.option, true)
  drawCursor()
}

function drawCursor(): void {
  if (!chart || !hasData.value) return
  const optionSeries = chartModel.value.option.series
  const list = Array.isArray(optionSeries) ? optionSeries : []
  const byId = new Map(list.map(item => [String(item.id), item]))
  const updates = chartModel.value.tracks.flatMap((track, trackIndex) =>
    track.traces.map((trace, traceIndex) => {
      const id = String(trace.tagId)
      const base = byId.get(id) as { markLine?: unknown; markPoint?: unknown } | undefined
      const extra: Record<string, unknown>[] = []
      if (traceIndex === 0) {
        if (compareEnabled.value && compareA.value != null) {
          extra.push(markerItem(compareA.value, `A ${formatTime(compareA.value)}`, '#1668dc', trackIndex === 0))
        }
        extra.push(markerItem(
          cursorTs.value,
          compareEnabled.value ? `B ${formatTime(cursorTs.value)}` : formatTime(cursorTs.value),
          '#d4380d',
          trackIndex === 0
        ))
      }
      return { id, markLine: mergeMarkLines(base?.markLine, extra), markPoint: base?.markPoint }
    })
  )
  chart.setOption({ series: updates }, { lazyUpdate: true })
}

function togglePlay(): void {
  if (playing.value) {
    playing.value = false
    return
  }
  if (cursorTs.value >= displayTo.value) cursorTs.value = displayFrom.value
  playing.value = true
}

function seek(ts: number): void {
  playing.value = false
  cursorTs.value = Math.min(displayTo.value, Math.max(displayFrom.value, ts))
}

function onSeek(value: number): void {
  playing.value = false
  seek(value)
}

watch(playing, (on) => {
  if (playTimer !== undefined) {
    window.clearInterval(playTimer)
    playTimer = undefined
  }
  if (!on) return
  let last = performance.now()
  playTimer = window.setInterval(() => {
    const now = performance.now()
    const delta = now - last
    last = now
    cursorTs.value = Math.min(displayTo.value, cursorTs.value + delta * speed.value)
    if (cursorTs.value >= displayTo.value) playing.value = false
  }, 100)
})

watch(cursorTs, () => drawCursor(), { flush: 'post' })
watch([compareEnabled, compareA], () => drawCursor(), { flush: 'post' })

function isAlarmMarkTarget(target: unknown): boolean {
  let node = target as { ecData?: { dataModel?: { mainType?: string; type?: string } }; parent?: unknown } | null
  for (let depth = 0; node && depth < 8; depth += 1) {
    const kind = node.ecData?.dataModel?.mainType ?? node.ecData?.dataModel?.type
    if (kind === 'markPoint') return true
    node = (node.parent ?? null) as typeof node
  }
  return false
}

function onChartClick(event: { offsetX: number; target?: unknown }): void {
  // 图表点击在画布点击之后才发出，不能靠标志位挡住同一次定位。
  if (isAlarmMarkTarget(event.target)) return
  if (!chart) return
  // finder 只带 xAxisIndex 时 ECharts 走单轴换算，参数必须是标量像素；传 [x, y] 会算出 NaN
  const ts = Number(chart.convertFromPixel({ xAxisIndex: 0 }, event.offsetX))
  if (!Number.isFinite(ts)) return
  seek(ts)
}

// 导出原始采样：不受页面聚合/抽稀限制。按 ≤6h 分块向服务端精确读取 Raw 分辨率，
// 任一分块未返回未抽稀的原始数据就取消导出，绝不悄悄用页面上的降采样数据冒充原始数据。
async function fetchRawByTag(tagIds: number[], rangeFrom: number, rangeTo: number, signal: AbortSignal): Promise<Map<number, HistoryPoint[]>> {
  const byTag = new Map<number, HistoryPoint[]>()
  for (const tagId of tagIds) byTag.set(tagId, [])
  for (let chunkFrom = rangeFrom; chunkFrom <= rangeTo;) {
    signal.throwIfAborted()
    const chunkTo = Math.min(rangeTo, chunkFrom + RAW_EXPORT_CHUNK_MS)
    const chunk = await historyApi.queryRaw(tagIds, chunkFrom, chunkTo, { signal, exact: true })
    if (chunk.resolution !== 'Raw' || chunk.downsampled) throw new Error('raw-unavailable')
    for (const item of chunk.series ?? []) {
      const list = byTag.get(item.tagId)
      if (!list) continue
      for (const point of item.points) list.push(point)
    }
    if (chunkTo >= rangeTo) break
    chunkFrom = chunkTo + 1
  }
  return byTag
}

async function exportData(): Promise<void> {
  if (!hasData.value || pendingConditions.value || loading.value || exporting.value) return
  const info = displayedQuery.value
  if (!info) return
  exportError.value = ''
  exporting.value = true
  activeExport?.abort()
  const controller = new AbortController()
  activeExport = controller
  try {
    const byTag = await fetchRawByTag(info.tagIds, info.from, info.to, controller.signal)
    if (disposed || controller.signal.aborted) return
    const rows: (string | number)[][] = []
    const exportedTags = info.tagIds.filter(tagId => byTag.has(tagId))
    for (const tagId of exportedTags) {
      for (const point of byTag.get(tagId) ?? []) {
        rows.push([formatTime(point.ts), tagName(tagId), point.value, point.quality, point.simulated ? tr('trendsView.sourceSimulation') : tr('trendsView.sourceField')])
      }
    }
    const range = `${formatTime(info.from)} ~ ${formatTime(info.to)}`
    const preamble = [
      tr('trendsView.exportSource', [tr('trendsView.rawData'), range, String(exportedTags.length)]),
      tr('trendsView.exportRawPreamble'),
      tr('trendsView.exportExactRaw')
    ]
    exportCsv(
      `trend_${new Date().toISOString().slice(0, 10)}.csv`,
      [tr('trendsView.time'), tr('trendsView.tags'), tr('trendsView.value'), tr('trendsView.quality'), tr('trendsView.sourceColumn')],
      rows,
      preamble
    )
  } catch (error) {
    if (disposed || controller.signal.aborted || isCancelError(error)) return
    if (error instanceof Error && error.message === 'raw-unavailable') {
      exportError.value = tr('trendsView.exportRawUnavailable')
    } else {
      exportError.value = `${tr('trendsView.exportRawFailed')}: ${errorMessage(error, tr('trendsView.queryFailed'))}`
    }
  } finally {
    if (activeExport === controller) activeExport = null
    if (!disposed) exporting.value = false
  }
}

let chartWidthObserver: ResizeObserver | undefined
function resize(): void {
  if (!chart) return
  const width = chartRef.value?.clientWidth ?? 0
  const changed = width > 0 && Math.abs(width - chartWidth.value) >= 8
  if (changed) chartWidth.value = width
  chart.resize()
  // 宽度变化会改变按像素降采样的分桶，需要按新配置重绘一次。
  if (changed && hasData.value) render()
}

function parseTagIds(value: unknown): number[] {
  if (typeof value !== 'string' || !value) return []
  const ids = value.split(',').map(part => positiveQueryId(part.trim())).filter((id): id is number => id !== undefined)
  // 过滤已删除的测点，避免地址栏残留导致空图
  return [...new Set(ids)].filter(id => tags.value.some(tag => tag.id === id))
}

// 测点与时间范围写回地址栏：多测点视图才能被复制、被交接班复用。
// tagId 保持不动——它由报警页等入口写入，改动它会触发下面的上下文重建。
function syncUrl(): void {
  if (disposed) return
  const query: Record<string, string> = { tagIds: selectedTags.value.join(',') }
  if (typeof route.query.tagId === 'string') query.tagId = route.query.tagId
  if (activePreset.value !== null) query.preset = String(activePreset.value)
  else {
    query.from = String(from.value)
    query.to = String(to.value)
  }
  const current = route.query
  const unchanged = Object.keys(query).length === Object.keys(current).length &&
    Object.entries(query).every(([key, value]) => current[key] === value)
  if (unchanged) return
  // note the exact query written below so our own replace never re-applies it
  querySync.note({}, query)
  void router.replace({ query })
}

function applyTagContext(): void {
  clearResults()
  const id = positiveQueryId(route.query.tagId)
  const multi = parseTagIds(route.query.tagIds)
  // 空字符串代表用户主动清空过选择，不再回落到默认测点
  const explicitList = route.query.tagIds !== undefined
  if (multi.length) {
    selectedTags.value = multi
    contextError.value = ''
  } else if (explicitList) {
    selectedTags.value = []
    contextError.value = ''
  } else if (route.query.tagId === undefined) {
    selectedTags.value = tags.value.slice(0, 3).map(tag => tag.id)
    contextError.value = ''
  } else if (id && tags.value.some(tag => tag.id === id)) {
    selectedTags.value = [id]
    contextError.value = ''
  } else {
    selectedTags.value = []
    contextError.value = tr('trendsView.unavailableTag')
  }
}

// 时间范围同样从地址栏恢复：preset 优先于显式区间
function applyRangeContext(): void {
  const preset = Number(route.query.preset)
  if (Number.isFinite(preset) && preset > 0) {
    activePreset.value = preset
    customRange.value = null
    return
  }
  const fromTs = Number(route.query.from)
  const toTs = Number(route.query.to)
  if (Number.isFinite(fromTs) && Number.isFinite(toTs) && fromTs > 0 && toTs > fromTs) {
    activePreset.value = null
    customRange.value = [new Date(fromTs), new Date(toTs)]
    from.value = fromTs
    to.value = toTs
  }
}

watch(() => route.fullPath, () => {
  if (!querySync.changed()) return
  if (!catalogLoaded || disposed) return
  applyRangeContext()
  applyTagContext()
  if (selectedTags.value.length) void query()
})

async function loadCatalog(): Promise<void> {
  if (disposed || catalogLoading.value) return
  catalogLoading.value = true
  try {
    const [deviceList, tagList] = await Promise.all([deviceApi.list(), tagApi.list()])
    if (disposed) return
    devices.value = deviceList
    tags.value = tagList
    catalogLoaded = true
    applyTagContext()
    catalogError.value = ''
    if (selectedTags.value.length > 0) await query()
  } catch (error) {
    if (disposed) return
    catalogError.value = errorMessage(error, tr('trendsView.failedLoadTags'))
  } finally {
    if (!disposed) catalogLoading.value = false
  }
}

let disposeTheme: (() => void) | undefined
onMounted(async () => {
  await nextTick()
  if (disposed) return
  if (chartRef.value) {
    chart = echarts.init(chartRef.value)
    chart.on('click', onMarkClick)
    chart.on('brushEnd', onBrushEnd)
    chart.on('dataZoom', onDataZoom)
    chart.getZr().on('click', onChartClick)
    window.addEventListener('resize', resize)
    chartWidth.value = chartRef.value.clientWidth
    if (typeof ResizeObserver !== 'undefined') {
      chartWidthObserver = new ResizeObserver(() => resize())
      chartWidthObserver.observe(chartRef.value)
    }
  }
  disposeTheme = onThemeChanged(() => {
    themeVersion.value++
    void nextTick(() => { if (!disposed) render() })
  })

  applyRangeContext()
  await loadCatalog()
})

onBeforeUnmount(() => {
  disposed = true
  disposeTheme?.()
  abortActiveQuery()
  abortAuxiliaryQueries()
  activeRaw?.abort()
  activeExport?.abort()
  if (zoomTimer !== undefined) window.clearTimeout(zoomTimer)
  invalidateQuery()
  window.removeEventListener('resize', resize)
  chartWidthObserver?.disconnect()
  if (playTimer !== undefined) window.clearInterval(playTimer)
  chart?.off('click', onMarkClick)
  chart?.off('brushEnd', onBrushEnd)
  chart?.off('dataZoom', onDataZoom)
  chart?.getZr().off('click', onChartClick)
  chart?.dispose()
})
</script>

<style scoped>
.trend-tag-picker { min-width: 320px; max-width: 520px; }
.trend-limit-hint { color: var(--scada-warning); white-space: nowrap; }
/* 与报警页一致：小屏可收缩，不在工具栏里撑出横向滚动 */
.trend-date-range { flex: 0 1 360px; width: 360px; min-width: 240px; max-width: 100%; }
@media (max-width: 600px) {
  .trend-tag-picker { min-width: 0; width: 100%; max-width: 100%; }
  .trend-date-range { flex-basis: 100%; width: 100%; min-width: 0; }
  :global(.trend-date-popper .el-date-range-picker) { width: calc(100vw - 24px); max-height: calc(100vh - 24px); overflow: auto; }
  :global(.trend-date-popper .el-picker-panel__body) { min-width: 0; }
  :global(.trend-date-popper .el-date-range-picker__content) { width: 100%; padding: 12px; }
}
.trends-page .chart-box {
  min-height: 300px;
}
.trend-result-context { margin: 10px 0; }
.trend-stale-badge { margin-top: 6px; }
.trend-meta { display: flex; flex-wrap: wrap; gap: 4px 14px; margin: 8px 0 0; }
.zoom-banner { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin: 6px 0; color: var(--scada-text-secondary); }
.quality-legend { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 12px; margin: 4px 0 0; }
.quality-legend-item { display: inline-flex; align-items: center; gap: 4px; }
.quality-swatch { display: inline-block; width: 18px; height: 0; border-top: 2px solid transparent; vertical-align: middle; }
.bad-swatch { border-top: 2px dashed #cf1322; }
.sim-swatch { border-top: 2px dotted #722ed1; }
.gap-swatch { height: 10px; border: 1px solid #8c8c8c; background: rgba(120, 120, 120, 0.22); border-radius: 2px; }
.gap-layer { display: flex; flex-wrap: wrap; align-items: center; gap: 6px 14px; margin: 8px 0 0; }
.gap-legend-item { display: inline-flex; align-items: center; gap: 4px; }
.gap-layer .gap-swatch { width: 14px; border: 0; }

/* 查询前 / 无数据时覆盖图表区，避免只看到空白 */
.chart-wrap {
  position: relative;
}
.chart-empty {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  pointer-events: none;
}

/* 报警列表：默认折叠，展开后行本身是按钮，Tab/Enter 即可直达报警详情 */
.trend-alarm-list {
  margin: 10px 0 12px;
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius-sm);
  background: var(--scada-panel);
}
.trend-alarm-list > summary {
  padding: 8px 12px;
  font-size: 12px;
  font-weight: 600;
  color: var(--scada-text);
  cursor: pointer;
}
.trend-alarm-list > summary:focus-visible { outline: 2px solid var(--scada-accent-ink); outline-offset: -2px; }
.alarm-list-hint { margin: 0 12px 6px; }
.alarm-rows { list-style: none; margin: 0; padding: 0 6px 6px; max-height: 280px; overflow: auto; }
.alarm-row {
  display: grid;
  grid-template-columns: 76px auto minmax(90px, 1fr) minmax(160px, 2fr);
  align-items: center;
  gap: 8px;
  width: 100%;
  padding: 6px 8px;
  border: 0;
  border-radius: 4px;
  background: transparent;
  color: inherit;
  font: inherit;
  font-size: 12px;
  text-align: left;
  cursor: pointer;
}
.alarm-row:hover { background: var(--scada-panel-muted); }
.alarm-row:focus-visible { outline: 2px solid var(--scada-accent-ink); outline-offset: -2px; }
.alarm-row time { font-family: var(--scada-font-mono); font-size: 11px; color: var(--scada-text-secondary); }
.alarm-row .alarm-tag { color: var(--scada-text-secondary); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.alarm-row .alarm-text { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
@media (max-width: 640px) {
  .alarm-row { grid-template-columns: 68px auto 1fr; }
  .alarm-row .alarm-text { grid-column: 1 / -1; }
}

.raw-tools {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 10px;
  margin: 8px 0;
}
.raw-panel {
  margin: 8px 0 12px;
  padding: 10px 12px;
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius-sm);
  background: var(--scada-panel);
}
.raw-head {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 4px 12px;
  margin-bottom: 6px;
}
.raw-title { font-weight: 600; font-size: 13px; }
.raw-table-wrap { height: 360px; overflow: auto; border: 1px solid var(--scada-border); border-radius: 4px; }
.raw-grid { display: grid; grid-template-columns: 180px minmax(160px, 1.4fr) minmax(90px, 1fr) 90px 80px; align-items: center; column-gap: 8px; padding: 0 8px; }
.raw-virtual-header { position: sticky; top: 0; z-index: 1; height: 30px; background: var(--scada-panel-muted); color: var(--scada-text-secondary); font-size: 12px; font-weight: 600; border-bottom: 1px solid var(--scada-border); }
.raw-virtual-canvas { position: relative; }
.raw-virtual-row { position: absolute; left: 0; right: 0; top: 0; font-size: 12px; border-bottom: 1px solid var(--scada-border); white-space: nowrap; }
.raw-virtual-row > span { overflow: hidden; text-overflow: ellipsis; }
</style>
