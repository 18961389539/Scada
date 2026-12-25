<template>
  <div class="quality-dashboard">
    <div class="toolbar filter-row">
      <el-select v-model="days" style="width: 130px" data-test="quality-dashboard-range" @change="loadSummary">
        <el-option :label="$t('quality.lastDays', [7])" :value="7" />
        <el-option :label="$t('quality.lastDays', [30])" :value="30" />
        <el-option :label="$t('quality.lastDays', [90])" :value="90" />
      </el-select>
      <el-select v-model="areaId" clearable :placeholder="$t('quality.allAreas')" style="width: 130px" data-test="quality-dashboard-area" @change="loadSummary">
        <el-option v-for="area in areas" :key="area.id" :label="area.name" :value="area.id" />
      </el-select>
      <el-select v-model="productId" clearable filterable :placeholder="$t('quality.allProducts')" style="width: 160px" data-test="quality-dashboard-product" @change="loadSummary">
        <el-option v-for="item in products" :key="item.id" :label="item.name" :value="item.id" />
      </el-select>
      <el-input v-model="batchNo" :placeholder="$t('quality.batchNo')" clearable style="width: 140px" @keyup.enter="loadSummary" @clear="loadSummary" />
      <el-select v-model="deviceId" clearable filterable :placeholder="$t('quality.allDevices')" style="width: 150px" data-test="quality-dashboard-device" @change="loadSummary">
        <el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" />
      </el-select>
      <el-button @click="loadSummary">{{ $t('quality.query') }}</el-button>
      <span class="spacer" />
      <el-button :loading="exporting === 'dashboard'" data-test="quality-export-summary" @click="emit('export', 'dashboard', 'xlsx')">
        {{ $t('quality.exportExcel') }}
      </el-button>
      <el-button :loading="exporting === 'dashboard-pdf'" data-test="quality-export-summary-pdf" @click="emit('export', 'dashboard', 'pdf')">
        {{ $t('quality.exportPdf') }}
      </el-button>
    </div>
    <el-alert v-if="summaryError || exportError" :title="summaryError || exportError" type="error" :closable="false" show-icon data-test="quality-summary-error" />
    <template v-if="summary">
      <div class="kpi-row">
        <div class="kpi-card" data-test="quality-production-units-kpi">
          <span class="kpi-label">{{ $t('quality.productionUnits') }}</span><strong>{{ summary.productionUnits }}</strong>
        </div>
        <div class="kpi-card"><span class="kpi-label">{{ $t('quality.total') }}</span><strong>{{ summary.total }}</strong></div>
        <div class="kpi-card" data-test="quality-first-pass-yield">
          <span class="kpi-label">{{ $t('quality.firstPassYield') }} <el-tooltip :content="$t('quality.firstPassHint')"><span class="info-dot">i</span></el-tooltip></span>
          <strong>{{ formatPercent(summary.firstPassYield) }}</strong>
          <span class="tiny muted">{{ summary.firstPassPassed }}/{{ summary.firstPassTotal }}</span>
          <span class="tiny muted">{{ $t('quality.firstPassFailed') }} {{ summary.firstPassFailed }}</span>
          <span class="tiny muted">{{ $t('quality.firstPassHint') }}</span>
        </div>
        <div class="kpi-card" data-test="quality-pass-rate">
          <span class="kpi-label">{{ $t('quality.yield') }} <el-tooltip :content="$t('quality.passRateHint')"><span class="info-dot">i</span></el-tooltip></span>
          <strong>{{ formatPercent(summary.yield) }}</strong>
          <span class="tiny muted">{{ summary.passed }}/{{ summary.total }}</span>
          <span class="tiny muted">{{ $t('quality.passRateHint') }}</span>
        </div>
        <div class="kpi-card" data-test="quality-product-final-yield">
          <span class="kpi-label">{{ $t('quality.finalProductYield') }} <el-tooltip :content="$t('quality.finalProductHint')"><span class="info-dot">i</span></el-tooltip></span>
          <strong>{{ formatPercent(summary.finalProductYield) }}</strong>
          <span class="tiny muted">{{ summary.finalProductPassed }}/{{ summary.finalProductSettled }}</span>
          <span class="tiny muted">{{ $t('quality.finalProductFailed') }} {{ summary.finalProductFailed }}</span>
          <span class="tiny muted">{{ $t('quality.finalProductHint') }}</span>
        </div>
        <div class="kpi-card" data-test="quality-pending-units-kpi">
          <span class="kpi-label">{{ $t('quality.pendingUnits') }}</span><strong>{{ summary.pendingUnits }}</strong>
        </div>
        <div class="kpi-card">
          <span class="kpi-label">{{ $t('quality.defectRate') }}</span><strong>{{ formatPercent(summary.defectRate) }}</strong>
          <span class="tiny muted">{{ summary.failed + summary.rework + summary.scrap }}/{{ summary.total }}</span>
        </div>
        <div class="kpi-card">
          <span class="kpi-label">{{ $t('quality.scrapRate') }}</span><strong>{{ formatPercent(summary.scrapRate) }}</strong>
          <span class="tiny muted">{{ summary.scrap }}/{{ summary.total }}</span>
        </div>
        <div class="kpi-card clickable" data-test="quality-pending-kpi" @click="emit('open-pending', false)">
          <span class="kpi-label">{{ $t('quality.periodOpen') }}</span><strong :class="{ danger: summary.pendingDispositions > 0 }">{{ summary.pendingDispositions }}</strong>
        </div>
        <div class="kpi-card clickable" data-test="quality-open-all-kpi" @click="emit('open-pending', true)">
          <span class="kpi-label">{{ $t('quality.allOpen') }}</span><strong :class="{ danger: summary.openDispositionsAll > 0 }">{{ summary.openDispositionsAll }}</strong>
        </div>
        <div class="kpi-card clickable" data-test="quality-overdue-kpi" @click="emit('open-overdue', false)">
          <span class="kpi-label">{{ $t('quality.periodOverdue') }}</span><strong :class="{ danger: summary.overdueDispositions > 0 }">{{ summary.overdueDispositions }}</strong>
        </div>
        <div class="kpi-card clickable" data-test="quality-overdue-all-kpi" @click="emit('open-overdue', true)">
          <span class="kpi-label">{{ $t('quality.allOverdue') }}</span><strong :class="{ danger: summary.overdueDispositionsAll > 0 }">{{ summary.overdueDispositionsAll }}</strong>
        </div>
      </div>
      <div class="chart-grid">
        <div><div class="panel-subtitle">{{ $t('quality.yieldTrend') }}</div><div ref="trendChartRef" class="quality-chart" data-test="quality-trend-chart" /></div>
        <div><div class="panel-subtitle">{{ $t('quality.pareto') }} <span class="muted tiny">{{ $t('quality.paretoHint') }}</span></div><div ref="paretoChartRef" class="quality-chart" data-test="quality-pareto-chart" /></div>
      </div>
      <div class="panel-subtitle">{{ $t('quality.byDefect') }}</div>
      <el-table :data="summary.byDefect" size="small" :empty-text="$t('quality.noData')" data-test="quality-by-defect">
        <el-table-column prop="name" :label="$t('quality.defectName')" min-width="160" show-overflow-tooltip />
        <el-table-column prop="category" :label="$t('quality.defectCategory')" min-width="120" show-overflow-tooltip />
        <el-table-column prop="uniqueUnits" :label="$t('quality.uniqueUnits')" width="120" />
        <el-table-column prop="count" :label="$t('quality.occurrences')" width="120" />
      </el-table>
      <div class="panel-subtitle">{{ $t('quality.byDevice') }}</div>
      <el-table :data="summary.byDevice" size="small" :empty-text="$t('quality.noData')" data-test="quality-by-device" @row-click="onDeviceRow">
        <el-table-column prop="deviceName" :label="$t('quality.device')" min-width="160" show-overflow-tooltip />
        <el-table-column prop="total" :label="$t('quality.total')" width="100" />
        <el-table-column prop="passed" :label="$t('quality.passed')" width="100" />
        <el-table-column prop="failed" :label="$t('quality.failed')" width="100" />
        <el-table-column :label="$t('quality.yield')" width="120">
          <template #default="{ row }">{{ formatPercent(row.yield) }}</template>
        </el-table-column>
      </el-table>
      <div class="panel-subtitle">{{ $t('quality.byArea') }}</div>
      <el-table :data="summary.byArea" size="small" :empty-text="$t('quality.noData')" data-test="quality-by-area">
        <el-table-column prop="areaName" :label="$t('quality.area')" min-width="160" show-overflow-tooltip />
        <el-table-column prop="total" :label="$t('quality.total')" width="100" />
        <el-table-column prop="passed" :label="$t('quality.passed')" width="100" />
        <el-table-column prop="failed" :label="$t('quality.failed')" width="100" />
        <el-table-column :label="$t('quality.yield')" width="120">
          <template #default="{ row }">{{ formatPercent(row.yield) }}</template>
        </el-table-column>
      </el-table>
      <div class="panel-subtitle">{{ $t('quality.byProcessUnit') }}</div>
      <el-table :data="summary.byProcessUnit" size="small" :empty-text="$t('quality.noData')" data-test="quality-by-process-unit" @row-click="onProcessUnitRow">
        <el-table-column prop="processUnitName" :label="$t('quality.processUnit')" min-width="160" show-overflow-tooltip />
        <el-table-column prop="total" :label="$t('quality.total')" width="100" />
        <el-table-column prop="passed" :label="$t('quality.passed')" width="100" />
        <el-table-column prop="failed" :label="$t('quality.failed')" width="100" />
        <el-table-column :label="$t('quality.yield')" width="120">
          <template #default="{ row }">{{ formatPercent(row.yield) }}</template>
        </el-table-column>
      </el-table>
    </template>
  </div>
</template>

<script setup lang="ts">
import { onMounted } from 'vue'
import type { Area, Device, ProductionProductItem } from '../../types'
import { formatPercent } from './quality.mapper'
import { useQualityCharts } from './useQualityCharts'

withDefaults(defineProps<{
  areas: Area[]
  products: ProductionProductItem[]
  devices: Device[]
  exporting?: string
  exportError?: string
}>(), {
  exporting: '',
  exportError: ''
})

const emit = defineEmits<{
  export: [scope: 'dashboard', format: 'xlsx' | 'pdf']
  'drill-defect': [defectCodeId: number]
  'drill-day': [startTs: number, endTs: number]
  'drill-device': [row: { deviceId: number }]
  'drill-process-unit': [row: { processUnitId: number }]
  'open-pending': [allTime: boolean]
  'open-overdue': [allTime: boolean]
}>()

const days = defineModel<number>('days', { required: true })
const areaId = defineModel<number | null>('areaId', { required: true })
const productId = defineModel<number | null>('productId', { required: true })
const batchNo = defineModel<string>('batchNo', { required: true })
const deviceId = defineModel<number | null>('deviceId', { required: true })

const {
  summary,
  summaryError,
  trendChartRef,
  paretoChartRef,
  loadSummary,
  renderSummary
} = useQualityCharts({
  getFilters: () => ({
    days: days.value,
    areaId: areaId.value,
    productId: productId.value,
    batchNo: batchNo.value,
    deviceId: deviceId.value
  }),
  onDefectDrill: defectCodeId => emit('drill-defect', defectCodeId),
  onDayDrill: (start, end) => emit('drill-day', start, end)
})

function onDeviceRow(row: { deviceId: number }): void {
  emit('drill-device', row)
}

function onProcessUnitRow(row: { processUnitId: number }): void {
  emit('drill-process-unit', row)
}

onMounted(() => { void loadSummary() })

defineExpose({ loadSummary, renderSummary })
</script>

<style scoped>
.filter-row { flex-wrap: wrap; }
.kpi-row { display: flex; gap: 12px; flex-wrap: wrap; margin-bottom: 10px; }
.kpi-card { flex: 1 1 150px; border: 1px solid var(--el-border-color); border-radius: 8px; padding: 12px 14px; display: flex; flex-direction: column; gap: 4px; }
.kpi-card.clickable { cursor: pointer; }
.kpi-card strong { font-size: 22px; }
.kpi-card strong.danger { color: var(--el-color-danger); }
.kpi-label { color: var(--el-text-color-secondary); font-size: 12px; }
.info-dot { display: inline-flex; width: 14px; height: 14px; border-radius: 50%; border: 1px solid var(--el-text-color-secondary); align-items: center; justify-content: center; font-size: 10px; }
.chart-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(360px, 1fr)); gap: 12px; }
.quality-chart { width: 100%; height: 300px; }
.panel-subtitle { margin: 12px 0 6px; font-weight: 600; }
</style>
