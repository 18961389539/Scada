<template>
  <div class="page page--fill">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('ux.reports.statistics') }}</h3><span class="spacer" />
        <router-link to="/report-center"><el-button data-test="reports-business-link">{{ $t('ux.reports.business') }}</el-button></router-link>
      </div>
      <p class="tiny muted">{{ $t('ux.reports.statisticsHint') }}</p>
      <ShiftTimeZoneBar readonly />
      <div class="toolbar">
        <el-radio-group v-model="reportType" :disabled="exporting" :aria-label="$t('reportsView.reportType')" @change="onTypeChange">
          <el-radio-button value="daily">{{ $t('reportsView.dailyReport') }}</el-radio-button>
          <el-radio-button value="monthly">{{ $t('reportsView.monthlyReport') }}</el-radio-button>
        </el-radio-group>
        <el-date-picker
          v-model="range"
          :type="reportType === 'daily' ? 'daterange' : 'monthrange'"
          :start-placeholder="reportType === 'daily' ? $t('reportsView.startDate') : $t('reportsView.startMonth')"
          :end-placeholder="reportType === 'daily' ? $t('reportsView.endDate') : $t('reportsView.endMonth')"
          :disabled="exporting"
          :shortcuts="rangeShortcuts"
          :aria-label="$t('reportsView.dateRange')"
          data-test="reports-range"
          style="width: 300px"
        />
        <el-select
          v-model="selectedTags"
          multiple
          clearable
          filterable
          collapse-tags
          collapse-tags-tooltip
          :placeholder="$t('reportsView.selectTag')"
          :aria-label="$t('reportsView.selectTag')"
          :disabled="catalogLoading || !!catalogError || exporting"
          :loading="catalogLoading"
          data-test="reports-tags"
          style="min-width: 280px; max-width: 480px"
        >
          <el-option
            v-for="tag in tags"
            :key="tag.id"
            :label="tagLabel(tag.id)"
            :value="tag.id"
          />
        </el-select>
        <el-button type="primary" :icon="Search" :loading="loading" :disabled="!canQuery || exporting" data-test="reports-query" @click="query">{{ $t('reportsView.generateReport') }}</el-button>
      </div>
      <el-alert v-if="catalogError" :title="catalogError" type="error" :closable="false" show-icon data-test="reports-catalog-error">
        <el-button link type="primary" :loading="catalogLoading" data-test="reports-catalog-retry" @click="loadCatalogs">{{ $t('reportsView.retryCatalog') }}</el-button>
      </el-alert>
      <p class="muted report-hint" role="status" data-test="reports-selection-status">{{ catalogLoading ? $t('reportsView.loadingCatalog') : validationMessage || $t('reportsView.selectionCount', [selectedTags.length, tags.length]) }}</p>

      <div class="report-summary">
        <div v-if="displayedQuery" class="muted result-context" role="status" data-test="reports-result-context">
          <span>{{ displayedQuery.type === 'daily' ? $t('reportsView.dailyReport') : $t('reportsView.monthlyReport') }} · {{ rangeLabel }} · {{ $t('reportsView.aggregateRows', [rows.length]) }}</span>
          <small data-test="reports-coverage">{{ $t('reportsView.sampleCoverage', [displayedQuery.tagIds.length, displayedQuery.effectiveCount]) }}</small>
          <small>{{ $t('reportsView.resultContext', [displayedQuery.tagIds.length, formatTime(displayedQuery.generatedAt)]) }}</small>
          <small v-if="displayedQuery.type === 'daily'" data-test="reports-daily-grain">{{ $t('designReview2.dailyIsHourly') }}</small>
        </div>
        <span class="spacer" />
        <el-button :icon="Download" :disabled="!canExport" :loading="exporting" data-test="reports-export" @click="exportExcel">{{ $t('reportsView.exportExcel') }}</el-button>
      </div>
      <el-alert v-if="pendingConditions" :title="$t('reportsView.conditionsChanged')" type="warning" :closable="false" show-icon data-test="reports-pending-conditions" />
      <el-alert v-if="queryError && rows.length" type="error" :closable="false" show-icon :title="queryError" data-test="reports-query-error" />
      <el-alert v-if="exportError" type="error" :closable="false" show-icon :title="exportError" data-test="reports-export-error" />

      <el-empty
        v-if="!loading && rows.length === 0"
        data-test="reports-empty"
        :description="queryError || catalogError || (!catalogLoading && !tags.length ? $t('reportsView.noTags') : displayedQuery ? $t('reportsView.noArchivedDataSelectedRange') : $t('reportsView.notQueried'))"
      />
      <el-table v-else :data="rows" v-loading="loading" border stripe class="report-table" height="100%" data-test="reports-table" :row-class-name="rowClass" @row-click="openRawTrend">
        <el-table-column prop="ts" :label="$t('reportsView.time')" width="180" sortable show-overflow-tooltip>
          <template #default="{ row }">{{ row.noData ? '--' : formatTime(row.ts) }}</template>
        </el-table-column>
        <el-table-column prop="tagName" :label="$t('reportsView.tags')" min-width="220" show-overflow-tooltip />
        <el-table-column width="150" align="right" show-overflow-tooltip>
          <template #header>
            <el-tooltip :content="$t('reportsView.averageBasis')" placement="top">
              <span class="col-hint">{{ $t('reportsView.sampleAverage') }}</span>
            </el-tooltip>
          </template>
          <template #default="{ row }">{{ cell(row.avg) }}</template>
        </el-table-column>
        <el-table-column :label="$t('reportsView.minimum')" width="140" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ cell(row.min) }}</template>
        </el-table-column>
        <el-table-column :label="$t('reportsView.maximum')" width="140" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ cell(row.max) }}</template>
        </el-table-column>
        <el-table-column :label="$t('reportsView.samples')" width="160" align="right" show-overflow-tooltip>
          <template #default="{ row }">
            <span :class="{ 'no-data-note': row.noData }">{{ row.noData ? noDataText(row.noDataReason) : row.count }}</span>
          </template>
        </el-table-column>
      </el-table>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { Download, Search } from '@element-plus/icons-vue'
import { deviceApi, reportApi, tagApi } from '../api'
import { errorMessage, errorText } from '../api/http'
import type { Device, Tag } from '../types'
import { downloadBlob, formatTime, formatValue } from '../utils'
import { tr } from '../i18n'
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'

interface ReportRow {
  ts: number
  tagId: number
  tagName: string
  avg: number | null
  min: number | null
  max: number | null
  count: number
  noData: boolean
  noDataReason: string | null
}

const router = useRouter()
const devices = ref<Device[]>([])
const tags = ref<Tag[]>([])
const selectedTags = ref<number[]>([])
const reportType = ref<'daily' | 'monthly'>('daily')
const range = ref<[Date, Date] | null>(null)
const loading = ref(false)
const catalogLoading = ref(true), catalogReady = ref(false), exporting = ref(false)
const queryError = ref('')
const catalogError = ref('')
const exportError = ref('')
const rows = ref<ReportRow[]>([])
interface ReportQuery { type: 'daily' | 'monthly'; from: string; to: string; tagIds: number[] }
interface DisplayedQuery { type: 'daily' | 'monthly'; from: number; to: number; tagIds: number[]; key: string; generatedAt: number; rangeText: string; effectiveCount: number }
const displayedQuery = ref<DisplayedQuery | null>(null)
let querySeq = 0, catalogSeq = 0, disposed = false
const resolvedRange = computed(resolveRange)
const conditionKey = computed(() => JSON.stringify({ type: reportType.value, ...resolvedRange.value, tagIds: [...selectedTags.value].sort((a, b) => a - b) }))
const pendingConditions = computed(() => !!displayedQuery.value && displayedQuery.value.key !== conditionKey.value)
const validationMessage = computed(() => {
  if (!catalogReady.value) return ''
  if (!tags.value.length) return tr('reportsView.noTags')
  if (!selectedTags.value.length) return tr('reportsView.selectTagFirst')
  if (!range.value) return tr('reportsView.selectTimeRange')
  return resolvedRange.value ? '' : tr('reportsView.invalidRange')
})
const canQuery = computed(() => catalogReady.value && !catalogLoading.value && !catalogError.value && selectedTags.value.length > 0 && !!resolvedRange.value)
const canExport = computed(() => !!displayedQuery.value && rows.value.length > 0 && !pendingConditions.value && !loading.value && !exporting.value && !queryError.value)

const rangeLabel = computed(() => displayedQuery.value?.rangeText ?? '')
const rangeShortcuts = computed(() => reportType.value === 'daily' ? [
  { text: tr('reportsView.today'), value: () => defaultRange('daily') },
  { text: tr('reportsView.yesterday'), value: () => { const day = new Date(); day.setDate(day.getDate() - 1); return [day, day] } },
  { text: tr('reportsView.lastSevenDays'), value: () => { const end = new Date(), start = new Date(); start.setDate(start.getDate() - 6); return [start, end] } }
] : [
  { text: tr('reportsView.thisMonth'), value: () => defaultRange('monthly') },
  { text: tr('reportsView.lastMonth'), value: () => { const now = new Date(), month = new Date(now.getFullYear(), now.getMonth() - 1, 1); return [month, month] } },
  { text: tr('reportsView.lastThreeMonths'), value: () => { const now = new Date(); return [new Date(now.getFullYear(), now.getMonth() - 2, 1), new Date(now.getFullYear(), now.getMonth(), 1)] } }
])

function deviceName(id: number | null): string {
  if (id === null) return tr('reportsView.calculatedTags')
  return devices.value.find((x) => x.id === id)?.name ?? `#${id}`
}

function defaultRange(type: 'daily' | 'monthly'): [Date, Date] {
  const now = new Date()
  if (type === 'daily') {
    return [now, now]
  }
  return [new Date(now.getFullYear(), now.getMonth(), 1), new Date(now.getFullYear(), now.getMonth(), 1)]
}

function pad(value: number): string {
  return String(value).padStart(2, '0')
}

function ymd(date: Date): string {
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

// 只传“工厂日期”，由后端按工厂时区解析成绝对起止时刻；页面不再用浏览器本地零点，
// 保证异地查看时页面与 Excel 对“同一天”的理解一致。
function resolveRange(): { from: string; to: string } | null {
  if (!range.value || range.value.length !== 2 || !range.value.every(d => d instanceof Date && Number.isFinite(d.getTime()))) return null

  const [start, end] = range.value
  if (reportType.value === 'daily') {
    const from = ymd(start)
    const to = ymd(new Date(end.getFullYear(), end.getMonth(), end.getDate() + 1))
    return from < to ? { from, to } : null
  }
  const from = `${start.getFullYear()}-${pad(start.getMonth() + 1)}-01`
  const next = new Date(end.getFullYear(), end.getMonth() + 1, 1)
  const to = `${next.getFullYear()}-${pad(next.getMonth() + 1)}-01`
  return from < to ? { from, to } : null
}

function rangeText(type: 'daily' | 'monthly', from: string, to: string): string {
  if (type === 'monthly') return `${from.slice(0, 7)} ~ ${to.slice(0, 7)}`
  const end = new Date(new Date(`${to}T00:00:00`).getTime() - 86400000)
  return `${from} ~ ${Number.isFinite(end.getTime()) ? ymd(end) : to}`
}

function tagLabel(tagId: number): string {
  const tag = tags.value.find((x) => x.id === tagId)
  if (!tag) return `#${tagId}`
  return `#${tag.id} · ${deviceName(tag.deviceId)} / ${tag.name}`
}

function cell(value: number | null): string {
  return value === null || value === undefined ? '--' : formatValue(value, 3)
}

function noDataText(reason: string | null): string {
  if (reason === 'simulated') return tr('reportsView.noDataSimulated')
  if (reason === 'badQuality') return tr('reportsView.noDataBadQuality')
  return tr('reportsView.noDataEmpty')
}

function rowClass({ row }: { row: ReportRow }): string {
  return row.noData ? 'report-row--nodata' : ''
}

// 点击行直达该小时/当天的原始趋势，便于判断高频采样是否影响了“样本均值”。
function openRawTrend(row: ReportRow): void {
  if (row.noData || !displayedQuery.value) return
  const span = displayedQuery.value.type === 'monthly' ? 86400000 : 3600000
  void router.push({ path: '/trends', query: { tagId: String(row.tagId), from: String(row.ts), to: String(row.ts + span) } })
}

function onTypeChange(): void {
  range.value = defaultRange(reportType.value)
}
watch(conditionKey, () => {
  querySeq++; loading.value = false; queryError.value = ''; exportError.value = ''
}, { flush: 'sync' })

async function query(): Promise<void> {
  if (disposed || loading.value || exporting.value || !canQuery.value || !resolvedRange.value) return
  const params: ReportQuery = { type: reportType.value, ...resolvedRange.value, tagIds: [...selectedTags.value] }
  const key = conditionKey.value, seq = ++querySeq
  const names = new Map(params.tagIds.map(id => [id, tagLabel(id)]))
  loading.value = true; queryError.value = ''; exportError.value = ''
  try {
    const result = await reportApi.query(params)
    if (disposed || seq !== querySeq) return

    const byTag = new Map(result.series.map((series) => [series.tagId, series]))
    const next: ReportRow[] = []
    // 请求中的每个测点都保留结果：无有效样本的写占位行（数值 --、样本数写明原因），不静默丢弃。
    for (const tagId of params.tagIds) {
      const series = byTag.get(tagId)
      const tagName = names.get(tagId) ?? `#${tagId}`
      if (!series || series.points.length === 0) {
        next.push({ ts: 0, tagId, tagName, avg: null, min: null, max: null, count: 0, noData: true, noDataReason: series?.noDataReason ?? 'empty' })
        continue
      }
      for (const point of series.points) {
        next.push({ ts: point.ts, tagId, tagName, avg: point.avg, min: point.min, max: point.max, count: point.count, noData: false, noDataReason: null })
      }
    }
    next.sort((a, b) => (a.noData === b.noData
      ? a.ts - b.ts || a.tagName.localeCompare(b.tagName)
      : (a.noData ? 1 : -1)))
    rows.value = next
    queryError.value = ''
    displayedQuery.value = {
      type: params.type,
      from: result.from,
      to: result.to,
      tagIds: params.tagIds,
      key,
      generatedAt: Date.now(),
      rangeText: rangeText(params.type, params.from, params.to),
      effectiveCount: result.withData ?? result.series.filter((series) => series.points.length > 0).length
    }
  } catch (error) {
    if (!disposed && seq === querySeq) queryError.value = errorMessage(error, tr('reportsView.reportQueryFailed'))
  } finally {
    if (!disposed && seq === querySeq) loading.value = false
  }
}

async function exportExcel(): Promise<void> {
  if (disposed || !canExport.value || !displayedQuery.value) return
  const { type, from, to, tagIds } = displayedQuery.value
  exporting.value = true; exportError.value = ''
  try {
    // 与页面共用同一次查询返回的实际起止时刻，Excel 与页面口径一致；文件名用含首含尾的日期。
    const blob = await reportApi.export({ type, from, to, tagIds: [...tagIds] })
    if (disposed) return
    const date = (ts: number) => formatTime(ts).slice(0, type === 'daily' ? 10 : 7).replace(/-/g, '')
    downloadBlob(blob, `report_${type}_${date(from)}_${date(to - 1)}.xlsx`)
  } catch (error) {
    const message = await errorText(error, tr('reportsView.exportFailed'))
    if (!disposed) exportError.value = message
  } finally {
    if (!disposed) exporting.value = false
  }
}

async function loadCatalogs(): Promise<void> {
  if (disposed || (catalogLoading.value && catalogSeq > 0)) return
  const seq = ++catalogSeq
  catalogLoading.value = true
  try {
    const [allDevices, allTags] = await Promise.all([deviceApi.list(), tagApi.list()])
    if (disposed || seq !== catalogSeq) return
    devices.value = allDevices; tags.value = allTags.filter(t => t.dataType !== 'String')
    if (!catalogReady.value) selectedTags.value = tags.value.slice(0, 3).map(t => t.id)
    catalogReady.value = true; catalogError.value = ''
  } catch (error) {
    if (!disposed && seq === catalogSeq) catalogError.value = errorMessage(error, tr('reportsView.failedLoadTags'))
  } finally {
    if (!disposed && seq === catalogSeq) catalogLoading.value = false
  }
}
onMounted(() => {
  range.value = defaultRange(reportType.value)
  void loadCatalogs()
})
onBeforeUnmount(() => { disposed = true; querySeq++; catalogSeq++ })
</script>

<style scoped>
.report-summary {
  display: flex;
  align-items: center;
  gap: var(--scada-space-3);
  flex-wrap: wrap;
  margin-bottom: var(--scada-space-3);
}
.report-summary .spacer {
  flex: 1;
}
.report-hint { margin: 0 0 12px; font-size: 13px; }
.result-context { display: flex; flex-direction: column; gap: 5px; line-height: 1.6; }
.report-table { min-height: 220px; }
.report-table :deep(.el-table__empty-block) {
  min-height: 180px;
}
.col-hint { border-bottom: 1px dashed var(--el-border-color); cursor: help; }
.no-data-note { color: var(--el-text-color-secondary); }
.report-table :deep(.report-row--nodata) { color: var(--el-text-color-secondary); }
</style>
