<template>
  <div class="page quality-page">
    <div class="panel">
      <div class="toolbar">
        <span class="hint">{{ $t('quality.subtitle') }}</span>
        <span class="spacer" />
        <el-button data-test="quality-refresh" @click="refreshActive">{{ $t('quality.refresh') }}</el-button>
      </div>
      <ShiftTimeZoneBar />
      <el-alert v-if="catalogError" :title="catalogError" type="error" :closable="false" show-icon data-test="quality-catalog-error" />

      <el-tabs v-model="tab" class="quality-tabs">
        <el-tab-pane :label="$t('quality.tabs.records')" name="records">
          <div class="toolbar filter-row">
            <el-input v-model="recordSearch" :placeholder="$t('quality.search')" clearable style="width: 220px" data-test="quality-search" @keyup.enter="queryRecords" @clear="queryRecords" />
            <el-select v-model="recordResult" clearable :placeholder="$t('quality.allResults')" style="width: 120px" data-test="quality-result-filter" @change="queryRecords">
              <el-option v-for="result in resultOptions" :key="result" :label="resultLabels[result]" :value="result" />
            </el-select>
            <el-select v-model="recordDefectCodeId" clearable filterable :placeholder="$t('quality.defectCode')" style="width: 160px" data-test="quality-defect-filter" @change="queryRecords">
              <el-option v-for="code in defectCodes" :key="code.id" :label="`${code.code} ${code.name}`" :value="code.id" />
            </el-select>
            <el-select v-model="recordAreaId" clearable :placeholder="$t('quality.allAreas')" style="width: 120px" data-test="quality-area-filter" @change="queryRecords">
              <el-option v-for="area in areas" :key="area.id" :label="area.name" :value="area.id" />
            </el-select>
            <el-select v-model="recordProductId" clearable filterable :placeholder="$t('quality.allProducts')" style="width: 150px" data-test="quality-product-filter" @change="queryRecords">
              <el-option v-for="item in products" :key="item.id" :label="item.name" :value="item.id" />
            </el-select>
            <el-input v-model="recordBatchNo" :placeholder="$t('quality.batchNo')" clearable style="width: 130px" data-test="quality-batch-filter" @keyup.enter="queryRecords" @clear="queryRecords" />
            <el-select v-model="recordDeviceId" clearable filterable :placeholder="$t('quality.allDevices')" style="width: 150px" data-test="quality-device-filter" @change="queryRecords">
              <el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" />
            </el-select>
            <el-select v-model="recordProcessUnitId" clearable filterable :placeholder="$t('quality.processUnit')" style="width: 140px" data-test="quality-process-unit-filter" @change="queryRecords">
              <el-option v-for="unit in units" :key="unit.id" :label="unit.name" :value="unit.id" />
            </el-select>
            <el-select v-model="recordDispositionStatus" clearable :placeholder="$t('quality.dispositionStatus')" style="width: 140px" data-test="quality-disposition-filter" @change="onRecordStatusChange">
              <el-option v-for="status in dispositionOptions" :key="status" :label="dispositionLabels[status]" :value="status" />
            </el-select>
            <el-date-picker v-model="recordRange" type="datetimerange" :start-placeholder="$t('quality.from')" :end-placeholder="$t('quality.to')" :aria-label="$t('common.timeRange')" style="width: 320px" @change="onRecordRangeChange" />
            <el-tag v-if="recordDispositionOpen" closable data-test="quality-open-filter" @close="clearOpenFilter">{{ $t('quality.openOnly') }}</el-tag>
            <el-tag v-if="recordDispositionOverdue" closable data-test="quality-overdue-filter" @close="clearOverdueFilter">{{ $t('quality.overdueOnly') }}</el-tag>
            <el-tag v-if="recordAllTime" closable data-test="quality-all-time-filter" @close="clearAllTimeFilter">{{ $t('quality.allTime') }}</el-tag>
            <el-checkbox v-model="includeDeleted" data-test="quality-include-deleted" @change="queryRecords">{{ $t('quality.includeDeleted') }}</el-checkbox>
            <span class="spacer" />
            <el-button :loading="exporting === 'records'" data-test="quality-export-records" @click="exportCurrent('records', 'xlsx')">{{ $t('quality.exportExcel') }}</el-button>
            <el-button :loading="exporting === 'records-pdf'" data-test="quality-export-records-pdf" @click="exportCurrent('records', 'pdf')">{{ $t('quality.exportPdf') }}</el-button>
            <el-button v-if="canControlAny" type="primary" data-test="quality-add" @click="openInspection()">{{ $t('quality.addInspection') }}</el-button>
          </div>
          <el-alert v-if="recordError" :title="recordError" type="error" :closable="false" show-icon data-test="quality-record-error" />
          <el-alert v-if="recordAllTime" :title="$t('quality.allTimeHint')" type="info" :closable="false" show-icon data-test="quality-all-time-hint" />
          <el-table :data="records" size="small" v-loading="recordLoading" :empty-text="$t('quality.empty')" data-test="quality-records">
            <el-table-column :label="$t('quality.time')" width="150">
              <template #default="{ row }">{{ formatTime(row.ts) }}</template>
            </el-table-column>
            <el-table-column :label="$t('quality.sn')" width="130" show-overflow-tooltip>
              <template #default="{ row }">
                <router-link v-if="row.sn" :to="{ path: '/traceability', query: { sn: row.sn } }" class="link">{{ row.sn }}</router-link>
                <span v-else class="muted">-</span>
                <el-button v-if="row.sn" link type="primary" size="small" data-test="quality-sn-trace" @click="openTrace(row.sn)">{{ $t('quality.trace') }}</el-button>
                <el-tag v-if="row.recheckOfId" type="info" size="small" class="tag-gap">{{ $t('quality.recheckOf') }} #{{ row.recheckOfId }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column prop="batchNo" :label="$t('quality.batchNo')" width="110" show-overflow-tooltip />
            <el-table-column :label="$t('quality.product')" width="120" show-overflow-tooltip>
              <template #default="{ row }">{{ row.productName || row.product || '-' }}</template>
            </el-table-column>
            <el-table-column :label="$t('quality.area')" width="90" show-overflow-tooltip>
              <template #default="{ row }">{{ areaName(row.areaId) }}</template>
            </el-table-column>
            <el-table-column prop="processUnitName" :label="$t('quality.processUnit')" width="110" show-overflow-tooltip />
            <el-table-column :label="$t('quality.result')" width="85">
              <template #default="{ row }"><el-tag :type="resultType(row.result)" size="small">{{ resultLabel(row.result) }}</el-tag></template>
            </el-table-column>
            <el-table-column :label="$t('quality.dispositionStatus')" width="95">
              <template #default="{ row }">
                <el-tag v-if="row.dispositionStatus" :type="dispositionType(row.dispositionStatus)" size="small">{{ dispositionLabel(row.dispositionStatus) }}</el-tag>
                <span v-else class="muted">-</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('quality.defectCode')" min-width="120" show-overflow-tooltip>
              <template #default="{ row }">{{ row.defectCode ? `${row.defectCode} ${row.defectName}` : '-' }}</template>
            </el-table-column>
            <el-table-column prop="deviceName" :label="$t('quality.device')" width="110" show-overflow-tooltip />
            <el-table-column prop="inspector" :label="$t('quality.inspector')" width="90" show-overflow-tooltip />
            <el-table-column :label="$t('quality.updated')" width="180" show-overflow-tooltip>
              <template #default="{ row }">
                <span>{{ row.updatedTs ? formatTime(row.updatedTs) : '—' }}</span>
                <span v-if="row.updatedBy" class="muted"> {{ row.updatedBy }}</span>
                <el-tag v-if="isRevised(row)" type="warning" size="small" class="revised" data-test="quality-revised">{{ $t('quality.revised') }}</el-tag>
                <el-tag v-if="row.deletedTs" type="info" size="small" data-test="quality-deleted">{{ $t('quality.deletedTag') }}</el-tag>
                <div v-if="row.amendmentReason || row.deleteReason" class="tiny muted">{{ row.deleteReason || row.amendmentReason }}</div>
              </template>
            </el-table-column>
            <el-table-column :label="$t('quality.actions')" width="330" fixed="right">
              <template #default="{ row }">
                <el-button v-if="row.tagId" link type="primary" data-test="quality-trend" @click="openTrend(row)">{{ $t('quality.viewTrend') }}</el-button>
                <el-button link type="primary" data-test="quality-context" @click="openContext(row)">{{ $t('quality.context') }}</el-button>
                <el-button link data-test="quality-history" @click="openRevisions(row)">{{ $t('quality.history') }}</el-button>
                <el-button v-if="row.result !== 'Passed'" link type="warning" data-test="quality-disposition" @click="openDisposition(row)">
                  {{ row.dispositionId ? $t('quality.disposition') : $t('quality.openDisposition') }}
                </el-button>
                <el-button v-if="canConfigureArea(row.areaId) && !row.deletedTs" link data-test="quality-edit" @click="openInspection(row)">{{ $t('quality.edit') }}</el-button>
                <el-button v-if="canConfigureArea(row.areaId) && !row.deletedTs" link type="danger" data-test="quality-delete" @click="removeInspection(row)">{{ $t('quality.delete') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
          <el-pagination v-if="recordTotal > 0" v-model:current-page="recordPage" :page-size="recordPageSize" :total="recordTotal"
            layout="total, prev, pager, next" class="pager" data-test="quality-pager" @current-change="loadRecords" />
        </el-tab-pane>

        <el-tab-pane :label="$t('quality.tabs.dashboard')" name="dashboard">
          <div class="toolbar filter-row">
            <el-select v-model="dashboardDays" style="width: 130px" data-test="quality-dashboard-range" @change="loadSummary">
              <el-option :label="$t('quality.lastDays', [7])" :value="7" />
              <el-option :label="$t('quality.lastDays', [30])" :value="30" />
              <el-option :label="$t('quality.lastDays', [90])" :value="90" />
            </el-select>
            <el-select v-model="dashboardAreaId" clearable :placeholder="$t('quality.allAreas')" style="width: 130px" data-test="quality-dashboard-area" @change="loadSummary">
              <el-option v-for="area in areas" :key="area.id" :label="area.name" :value="area.id" />
            </el-select>
            <el-select v-model="dashboardProductId" clearable filterable :placeholder="$t('quality.allProducts')" style="width: 160px" data-test="quality-dashboard-product" @change="loadSummary">
              <el-option v-for="item in products" :key="item.id" :label="item.name" :value="item.id" />
            </el-select>
            <el-input v-model="dashboardBatchNo" :placeholder="$t('quality.batchNo')" clearable style="width: 140px" @keyup.enter="loadSummary" @clear="loadSummary" />
            <el-select v-model="dashboardDeviceId" clearable filterable :placeholder="$t('quality.allDevices')" style="width: 150px" data-test="quality-dashboard-device" @change="loadSummary">
              <el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" />
            </el-select>
            <el-button @click="loadSummary">{{ $t('quality.query') }}</el-button>
            <span class="spacer" />
            <el-button :loading="exporting === 'dashboard'" data-test="quality-export-summary" @click="exportCurrent('dashboard', 'xlsx')">{{ $t('quality.exportExcel') }}</el-button>
            <el-button :loading="exporting === 'dashboard-pdf'" data-test="quality-export-summary-pdf" @click="exportCurrent('dashboard', 'pdf')">{{ $t('quality.exportPdf') }}</el-button>
          </div>
          <el-alert v-if="summaryError" :title="summaryError" type="error" :closable="false" show-icon data-test="quality-summary-error" />
          <template v-if="summary">
            <div class="kpi-row">
              <div class="kpi-card" data-test="quality-production-units-kpi"><span class="kpi-label">{{ $t('quality.productionUnits') }}</span><strong>{{ summary.productionUnits }}</strong></div>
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
              <div class="kpi-card clickable" data-test="quality-pending-kpi" @click="openPendingRecords(false)">
                <span class="kpi-label">{{ $t('quality.periodOpen') }}</span><strong :class="{ danger: summary.pendingDispositions > 0 }">{{ summary.pendingDispositions }}</strong>
              </div>
              <div class="kpi-card clickable" data-test="quality-open-all-kpi" @click="openPendingRecords(true)">
                <span class="kpi-label">{{ $t('quality.allOpen') }}</span><strong :class="{ danger: summary.openDispositionsAll > 0 }">{{ summary.openDispositionsAll }}</strong>
              </div>
              <div class="kpi-card clickable" data-test="quality-overdue-kpi" @click="openOverdueRecords(false)">
                <span class="kpi-label">{{ $t('quality.periodOverdue') }}</span><strong :class="{ danger: summary.overdueDispositions > 0 }">{{ summary.overdueDispositions }}</strong>
              </div>
              <div class="kpi-card clickable" data-test="quality-overdue-all-kpi" @click="openOverdueRecords(true)">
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
            <el-table :data="summary.byDevice" size="small" :empty-text="$t('quality.noData')" data-test="quality-by-device" @row-click="drillDevice">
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
            <el-table :data="summary.byProcessUnit" size="small" :empty-text="$t('quality.noData')" data-test="quality-by-process-unit" @row-click="drillProcessUnit">
              <el-table-column prop="processUnitName" :label="$t('quality.processUnit')" min-width="160" show-overflow-tooltip />
              <el-table-column prop="total" :label="$t('quality.total')" width="100" />
              <el-table-column prop="passed" :label="$t('quality.passed')" width="100" />
              <el-table-column prop="failed" :label="$t('quality.failed')" width="100" />
              <el-table-column :label="$t('quality.yield')" width="120">
                <template #default="{ row }">{{ formatPercent(row.yield) }}</template>
              </el-table-column>
            </el-table>
          </template>
        </el-tab-pane>

        <el-tab-pane :label="$t('quality.tabs.standards')" name="standards">
          <div class="toolbar filter-row">
            <el-select v-model="standardFilterProductId" clearable filterable :placeholder="$t('quality.allProducts')" style="width: 170px" data-test="quality-standard-product-filter" @change="loadStandards">
              <el-option v-for="item in products" :key="item.id" :label="item.name" :value="item.id" />
            </el-select>
            <el-select v-model="standardFilterUnitId" clearable filterable :placeholder="$t('quality.processUnit')" style="width: 160px" @change="loadStandards">
              <el-option v-for="unit in units" :key="unit.id" :label="unit.name" :value="unit.id" />
            </el-select>
            <el-select v-model="standardFilterStatus" clearable :placeholder="$t('quality.standardStatus')" style="width: 130px" @change="loadStandards">
              <el-option v-for="status in standardStatuses" :key="status" :label="standardStatusLabels[status]" :value="status" />
            </el-select>
            <span class="spacer" />
            <el-button v-if="canConfigureAny" type="primary" data-test="quality-standard-add" @click="openStandard()">{{ $t('quality.addStandard') }}</el-button>
          </div>
          <el-alert v-if="standardError" :title="standardError" type="error" :closable="false" show-icon />
          <el-table :data="standards" size="small" v-loading="standardLoading" :empty-text="$t('quality.noStandards')" data-test="quality-standards">
            <el-table-column prop="name" :label="$t('quality.standardName')" min-width="160" show-overflow-tooltip />
            <el-table-column prop="productName" :label="$t('quality.product')" width="140" show-overflow-tooltip />
            <el-table-column prop="processUnitName" :label="$t('quality.processUnit')" width="140" show-overflow-tooltip />
            <el-table-column prop="version" :label="$t('quality.standardVersion')" width="80" />
            <el-table-column :label="$t('quality.standardStatus')" width="100">
              <template #default="{ row }"><el-tag :type="standardStatusType(row.status)" size="small">{{ standardStatusLabel(row.status) }}</el-tag></template>
            </el-table-column>
            <el-table-column :label="$t('quality.time')" width="160">
              <template #default="{ row }">{{ row.effectiveFrom ? formatTime(row.effectiveFrom) : '-' }}</template>
            </el-table-column>
            <el-table-column :label="$t('quality.actions')" width="220" fixed="right">
              <template #default="{ row }">
                <el-button v-if="canConfigureAny && row.status === 'Draft'" link type="primary" @click="openStandard(row)">{{ $t('quality.edit') }}</el-button>
                <el-button v-if="canConfigureAny && row.status === 'Draft'" link type="success" data-test="quality-standard-publish" @click="publishStandard(row)">{{ $t('quality.publishStandard') }}</el-button>
                <el-button v-if="canConfigureAny && row.status === 'Active'" link type="danger" @click="retireStandard(row)">{{ $t('quality.retireStandard') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="$t('quality.tabs.defectCodes')" name="defectCodes">
          <div class="toolbar filter-row">
            <el-checkbox v-model="defectEnabledOnly" data-test="quality-defect-enabled" @change="loadDefectCodes">{{ $t('quality.enabledOnly') }}</el-checkbox>
            <span class="spacer" />
            <el-button v-if="canConfigureAny" type="primary" data-test="quality-defect-add" @click="openDefectCode()">{{ $t('quality.addDefectCode') }}</el-button>
          </div>
          <el-alert v-if="defectError" :title="defectError" type="error" :closable="false" show-icon data-test="quality-defect-error" />
          <el-table :data="defectCodes" size="small" v-loading="defectLoading" :empty-text="$t('quality.noDefectCodes')" data-test="quality-defect-table">
            <el-table-column prop="code" :label="$t('quality.defectCodeShort')" width="130" show-overflow-tooltip />
            <el-table-column prop="name" :label="$t('quality.defectName')" min-width="160" show-overflow-tooltip />
            <el-table-column prop="category" :label="$t('quality.defectCategory')" width="130" show-overflow-tooltip />
            <el-table-column prop="description" :label="$t('quality.description')" min-width="200" show-overflow-tooltip />
            <el-table-column :label="$t('quality.enabled')" width="80">
              <template #default="{ row }">{{ row.enabled ? $t('quality.yes') : $t('quality.no') }}</template>
            </el-table-column>
            <el-table-column :label="$t('quality.actions')" width="150" fixed="right">
              <template #default="{ row }">
                <el-button v-if="canConfigureAny" link type="primary" data-test="quality-defect-edit" @click="openDefectCode(row)">{{ $t('quality.edit') }}</el-button>
                <el-popconfirm v-if="canConfigureAny" :title="$t('quality.confirmDeleteDefect', [row.code])" @confirm="removeDefectCode(row)">
                  <template #reference><el-button link type="danger">{{ $t('quality.delete') }}</el-button></template>
                </el-popconfirm>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="$t('quality.tabs.bindings')" name="bindings">
          <div class="toolbar filter-row">
            <el-input v-model="bindingSearch" :placeholder="$t('quality.search')" clearable style="width: 220px" @keyup.enter="loadBindings" @clear="loadBindings" />
            <el-select v-model="bindingAreaId" clearable :placeholder="$t('quality.allAreas')" style="width: 130px" @change="loadBindings">
              <el-option v-for="area in areas" :key="area.id" :label="area.name" :value="area.id" />
            </el-select>
            <el-checkbox v-model="bindingActiveOnly" @change="loadBindings">{{ $t('quality.bindingActive') }}</el-checkbox>
            <span class="spacer" />
            <el-button v-if="canControlAny" data-test="quality-import" @click="importVisible = true">{{ $t('quality.importCsv') }}</el-button>
            <el-button v-if="canControlAny" type="primary" data-test="quality-binding-add" @click="openBinding()">{{ $t('quality.addBinding') }}</el-button>
          </div>
          <el-alert v-if="bindingError" :title="bindingError" type="error" :closable="false" show-icon />
          <el-table :data="bindings" size="small" v-loading="bindingLoading" :empty-text="$t('quality.noData')" data-test="quality-bindings">
            <el-table-column prop="sn" :label="$t('quality.sn')" width="170" show-overflow-tooltip />
            <el-table-column prop="batchNo" :label="$t('quality.batchNo')" width="130" show-overflow-tooltip />
            <el-table-column prop="product" :label="$t('quality.product')" width="140" show-overflow-tooltip />
            <el-table-column :label="$t('quality.area')" width="100"><template #default="{ row }">{{ areaName(row.areaId) }}</template></el-table-column>
            <el-table-column :label="$t('quality.device')" width="130"><template #default="{ row }">{{ deviceName(row.deviceId) }}</template></el-table-column>
            <el-table-column :label="$t('quality.processUnit')" width="130"><template #default="{ row }">{{ unitName(row.processUnitId) }}</template></el-table-column>
            <el-table-column :label="$t('quality.bindingActive')" width="80"><template #default="{ row }">{{ row.active ? $t('quality.yes') : $t('quality.no') }}</template></el-table-column>
            <el-table-column prop="source" :label="$t('quality.bindingSource')" width="100" />
            <el-table-column :label="$t('quality.updated')" width="160"><template #default="{ row }">{{ formatTime(row.updatedTs) }}</template></el-table-column>
            <el-table-column :label="$t('quality.actions')" width="150" fixed="right">
              <template #default="{ row }">
                <el-button v-if="canControlAny" link type="primary" @click="openBinding(row)">{{ $t('quality.edit') }}</el-button>
                <el-button v-if="canControlAny" link type="danger" @click="removeBinding(row)">{{ $t('quality.delete') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>
      </el-tabs>
    </div>

    <el-dialog v-model="inspectionDialog" :title="inspectionForm.id ? $t('quality.editInspection') : $t('quality.addInspection')" width="900px" destroy-on-close>
      <el-alert v-if="dialogError" :title="dialogError" type="error" :closable="false" show-icon data-test="quality-save-error" />
      <el-alert v-if="versionConflict" :title="$t('quality.expectedVersionConflict')" type="warning" :closable="false" show-icon data-test="quality-version-conflict">
        <el-button size="small" @click="reloadEditing">{{ $t('quality.refreshLatest') }}</el-button>
      </el-alert>
      <el-form label-width="110px" size="small">
        <el-row :gutter="12">
          <el-col v-if="!inspectionForm.id" :span="24">
            <el-form-item :label="$t('quality.scanSn')">
              <el-input v-model="scanValue" :placeholder="$t('quality.scanHint')" clearable data-test="quality-scan" @keyup.enter="lookupSn">
                <template #append><el-button data-test="quality-scan-query" @click="lookupSn">{{ $t('quality.query') }}</el-button></template>
              </el-input>
            </el-form-item>
            <el-alert v-if="scanStatus && scanStatus !== 'Ambiguous'" :title="scanStatusText"
              :type="scanStatus === 'Unique' ? 'success' : 'warning'" :closable="false" show-icon data-test="quality-scan-status" />
            <div v-if="scanStatus === 'Ambiguous'" class="candidate-box" data-test="quality-candidates">
              <div class="panel-subtitle">{{ $t('quality.scanAmbiguous') }}</div>
              <el-table :data="scanCandidates" size="small" highlight-current-row @current-change="chooseCandidate">
                <el-table-column :label="$t('quality.selectCandidate')" width="60"><template #default="{ row }"><el-radio v-model="selectedCandidateId" :value="candidateKey(row)"><span /></el-radio></template></el-table-column>
                <el-table-column prop="source" :label="$t('quality.candidateSource')" width="100" />
                <el-table-column prop="batchNo" :label="$t('quality.candidateBatch')" width="130" />
                <el-table-column prop="product" :label="$t('quality.candidateProduct')" width="150" />
                <el-table-column :label="$t('quality.area')"><template #default="{ row }">{{ areaName(row.areaId) }}</template></el-table-column>
              </el-table>
            </div>
            <el-checkbox v-if="scanAttempted && scanStatus === 'None'" v-model="manualConfirmed" data-test="quality-manual-confirm">{{ $t('quality.scanManualConfirm') }}</el-checkbox>
          </el-col>
          <el-col :span="8"><el-form-item :label="$t('quality.sn')"><el-input v-model="inspectionForm.sn" data-test="quality-sn" /></el-form-item></el-col>
          <el-col :span="8"><el-form-item :label="$t('quality.batchNo')"><el-input v-model="inspectionForm.batchNo" data-test="quality-batch" /></el-form-item></el-col>
          <el-col :span="8"><el-form-item :label="$t('quality.product')"><el-input v-model="inspectionForm.product" /></el-form-item></el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.productCatalog')">
              <el-select v-model="inspectionForm.productId" clearable filterable style="width: 100%" @change="onProductChange">
                <el-option v-for="item in products" :key="item.id" :label="item.name" :value="item.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.processUnit')">
              <el-select v-model="inspectionForm.processUnitId" clearable filterable style="width: 100%" @change="onProcessUnitChange">
                <el-option v-for="unit in inspectionUnitOptions" :key="unit.id" :label="unit.name" :value="unit.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.time')">
              <el-date-picker v-model="inspectionForm.tsDate" type="datetime" style="width: 100%" data-test="quality-ts" />
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.area')">
              <el-select v-model="inspectionForm.areaId" style="width: 100%" data-test="quality-area" @change="onInspectionAreaChange">
                <el-option v-for="area in inspectionAreaOptions" :key="area.id" :label="area.name" :value="area.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.device')">
              <el-select v-model="inspectionForm.deviceId" clearable filterable :placeholder="$t('quality.none')" style="width: 100%">
                <el-option v-for="device in inspectionDeviceOptions" :key="device.id" :label="device.name" :value="device.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.tag')">
              <el-select v-model="inspectionForm.tagId" clearable filterable :placeholder="$t('quality.none')" style="width: 100%">
                <el-option v-for="tag in inspectionTagOptions" :key="tag.id" :label="`#${tag.id} ${tag.name}`" :value="tag.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.result')" required>
              <el-select v-model="inspectionForm.result" style="width: 100%" data-test="quality-result" @change="onResultChange">
                <el-option v-for="result in resultOptions" :key="result" :label="resultLabels[result]" :value="result" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('quality.defectCode')" :required="inspectionForm.result !== '' && inspectionForm.result !== 'Passed'">
              <el-select v-model="inspectionForm.defectCodeId" clearable filterable :placeholder="$t('quality.none')" style="width: 100%" data-test="quality-defect">
                <el-option v-for="code in defectCodes.filter(item => item.enabled)" :key="code.id" :label="`${code.code} ${code.name}`" :value="code.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8"><el-form-item :label="$t('quality.inspector')"><el-input v-model="inspectionForm.inspector" /></el-form-item></el-col>
          <el-col :span="8"><el-form-item :label="$t('quality.instrument')"><el-input v-model="inspectionForm.instrument" /></el-form-item></el-col>
          <el-col :span="24"><el-form-item :label="$t('quality.note')"><el-input v-model="inspectionForm.note" type="textarea" :rows="2" /></el-form-item></el-col>
          <el-col v-if="inspectionForm.id" :span="24">
            <el-form-item :label="$t('quality.amendmentReason')" required>
              <el-input v-model="inspectionForm.amendmentReason" type="textarea" :rows="2" maxlength="500" show-word-limit data-test="quality-amendment-reason" />
            </el-form-item>
          </el-col>
        </el-row>
        <div v-if="inspectionForm.productId && inspectionForm.processUnitId" class="standard-box">
          <div class="panel-subtitle">
            {{ $t('quality.standard') }}
            <span v-if="standardLoadState === 'loading'" class="muted tiny">{{ $t('quality.standardLoading') }}</span>
            <span v-else-if="inspectionStandard" class="muted tiny">v{{ inspectionStandard.version }} · {{ standardStatusLabel(inspectionStandard.status) }}</span>
            <span v-else-if="standardLoadState === 'none'" class="muted tiny">{{ $t('quality.noApplicableStandard') }}</span>
            <span v-else-if="standardLoadState === 'error'" class="muted tiny danger">{{ $t('quality.standardLoadFailed') }}</span>
            <span v-else class="muted tiny">{{ $t('quality.standardSelectProductUnit') }}</span>
          </div>
          <el-alert v-if="standardLoadState === 'error'" :title="standardLoadError || $t('quality.standardLoadFailed')" type="error" :closable="false" show-icon data-test="quality-standard-load-error">
            <template #default><el-button size="small" data-test="quality-standard-retry" @click="loadStandard">{{ $t('quality.retry') }}</el-button></template>
          </el-alert>
          <el-table v-if="inspectionItems.length" :data="inspectionItems" size="small" data-test="quality-standard-items">
            <el-table-column prop="seq" :label="'#'" width="50" />
            <el-table-column :label="$t('quality.itemName')" min-width="150">
              <template #default="{ row }">
                {{ row.name }}
                <el-tag v-if="row.required" type="warning" size="small">{{ $t('quality.requiredItem') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column prop="unit" :label="$t('quality.itemUnit')" width="70" />
            <el-table-column :label="$t('quality.nominal')" width="80"><template #default="{ row }">{{ row.nominal ?? '-' }}</template></el-table-column>
            <el-table-column :label="$t('quality.lowerTolerance')" width="90"><template #default="{ row }">{{ row.lowerTolerance ?? '-' }}</template></el-table-column>
            <el-table-column :label="$t('quality.upperTolerance')" width="90"><template #default="{ row }">{{ row.upperTolerance ?? '-' }}</template></el-table-column>
            <el-table-column :label="$t('quality.instrument')" width="120">
              <template #default="{ row }"><el-input v-model="row.instrument" size="small" /></template>
            </el-table-column>
            <el-table-column :label="$t('quality.rawReading')" width="110">
              <template #default="{ row }"><el-input-number v-model="row.rawReading" :controls="false" size="small" style="width: 90px" /></template>
            </el-table-column>
            <el-table-column :label="$t('quality.measuredValue')" width="150">
              <template #default="{ row, $index }"><el-input-number v-model="row.measuredValue" :controls="false" size="small" style="width: 110px" :data-test="`quality-item-measured-${$index}`" /></template>
            </el-table-column>
            <el-table-column :label="$t('quality.result')" width="90">
              <template #default="{ row }">
                <el-tag v-if="row.measuredValue == null" type="info" size="small" data-test="quality-item-not-measured">{{ $t('quality.itemNotMeasured') }}</el-tag>
                <el-tag v-else :type="itemPassed(row) ? 'success' : 'danger'" size="small">{{ itemPassed(row) ? $t('quality.itemPassed') : $t('quality.itemFailed') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('quality.note')" min-width="120"><template #default="{ row }"><el-input v-model="row.note" size="small" /></template></el-table-column>
            <el-table-column :label="$t('quality.actions')" width="100">
              <template #default="{ row }">
                <el-button v-if="row.tagId" link type="primary" @click="openItemTrend(row)">{{ $t('quality.viewTrend') }}</el-button>
                <el-button v-if="row.tagId" link type="primary" @click="openItemSpc(row)">{{ $t('quality.viewSpc') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
          <el-alert v-if="missingRequiredItems.length" :title="$t('quality.requiredItemsMissing', [missingRequiredItems.join('、')])" type="warning" :closable="false" show-icon data-test="quality-required-missing" />
          <el-alert v-if="inspectionItems.some(item => item.measuredValue != null && !itemPassed(item))" :title="$t('quality.outOfTolerance')" type="error" :closable="false" show-icon />
        </div>
      </el-form>
      <template #footer>
        <el-button @click="inspectionDialog = false">{{ $t('quality.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" data-test="quality-save" @click="saveInspection">{{ $t('quality.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="revisionDialog" :title="$t('quality.historyTitle')" width="900px" destroy-on-close>
      <el-alert v-if="revisionError" :title="revisionError" type="error" :closable="false" show-icon />
      <el-table :data="revisions" size="small" v-loading="revisionLoading" :empty-text="$t('quality.noRevisions')" data-test="quality-revisions">
        <el-table-column :label="$t('quality.time')" width="150"><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
        <el-table-column :label="$t('quality.historyAction')" width="80"><template #default="{ row }">{{ actionLabel(row.action) }}</template></el-table-column>
        <el-table-column prop="user" :label="$t('quality.inspector')" width="100" show-overflow-tooltip />
        <el-table-column prop="reason" :label="$t('quality.amendmentReason')" width="150" show-overflow-tooltip />
        <el-table-column :label="$t('quality.revisionBefore') + ' → ' + $t('quality.revisionAfter')" min-width="300">
          <template #default="{ row }">
            <div v-if="revisionCorrupt(row)" class="danger" data-test="quality-revision-corrupt">{{ $t('quality.revisionSnapshotCorrupt') }}</div>
            <div v-else-if="diffRows(row).length" data-test="quality-revision-diff">
              <div v-for="diff in diffRows(row)" :key="diff.field" class="diff-row">{{ diff.field }}：{{ diff.before }} → {{ diff.after }}</div>
            </div>
            <span v-else class="muted">{{ $t('quality.revisionNoDiff') }}</span>
          </template>
        </el-table-column>
      </el-table>
    </el-dialog>

    <el-dialog v-model="dispositionDialog" :title="$t('quality.dispositionTitle')" width="760px" destroy-on-close>
      <el-alert v-if="dispositionError" :title="dispositionError" type="error" :closable="false" show-icon />
      <template v-if="dispositionRow">
        <p class="tiny muted">{{ dispositionRow.sn }} · {{ dispositionRow.batchNo }} · {{ dispositionRow.product }} · {{ resultLabel(dispositionRow.result) }}</p>
        <el-descriptions v-if="disposition" :column="2" size="small" border>
          <el-descriptions-item :label="$t('quality.dispositionStatus')"><el-tag :type="dispositionType(disposition.status)" size="small">{{ dispositionLabel(disposition.status) }}</el-tag></el-descriptions-item>
          <el-descriptions-item :label="$t('quality.dispositionOwner')">{{ disposition.owner || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.dispositionBasis')">{{ disposition.basis || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.dispositionDue')">{{ disposition.dueTs ? formatTime(disposition.dueTs) : '-' }}</el-descriptions-item>
        </el-descriptions>
        <div v-if="!disposition" class="form-block">
          <el-form label-width="100px" size="small">
            <el-form-item :label="$t('quality.dispositionOwner')" required><el-input v-model="dispositionForm.owner" /></el-form-item>
            <el-form-item :label="$t('quality.dispositionBasis')" required><el-input v-model="dispositionForm.basis" type="textarea" :rows="2" data-test="quality-disposition-basis" /></el-form-item>
            <el-form-item :label="$t('quality.dispositionDue')"><el-date-picker v-model="dispositionForm.dueDate" type="datetime" style="width: 100%" /></el-form-item>
          </el-form>
          <el-button type="primary" :loading="dispositionSaving" data-test="quality-disposition-submit" @click="openDispositionRecord">{{ $t('quality.openDisposition') }}</el-button>
        </div>
        <div v-else class="form-block">
          <el-form v-if="disposition.status === 'Pending'" label-width="100px" size="small">
            <el-form-item :label="$t('quality.disposition')" required>
              <el-radio-group v-model="dispositionForm.method">
                <el-radio value="Rework">{{ $t('quality.decideRework') }}</el-radio>
                <el-radio value="Scrap">{{ $t('quality.decideScrap') }}</el-radio>
              </el-radio-group>
            </el-form-item>
            <el-form-item :label="$t('quality.dispositionOwner')" required><el-input v-model="dispositionForm.owner" /></el-form-item>
            <el-form-item :label="$t('quality.dispositionBasis')" required><el-input v-model="dispositionForm.basis" type="textarea" :rows="2" /></el-form-item>
            <el-button type="primary" :loading="dispositionSaving" data-test="quality-disposition-decide" @click="decideDisposition">{{ $t('quality.save') }}</el-button>
          </el-form>
          <div v-if="disposition.status === 'Rework'" class="toolbar">
            <el-button type="primary" data-test="quality-recheck" @click="openRecheck">{{ $t('quality.recheck') }}</el-button>
          </div>
          <div v-if="disposition.status === 'Recheck'" class="toolbar">
            <el-input v-model="dispositionForm.closeNote" :placeholder="$t('quality.dispositionCloseNote')" style="width: 360px" />
            <el-button type="success" :loading="dispositionSaving" data-test="quality-disposition-close" @click="closeDisposition">{{ $t('quality.closeDisposition') }}</el-button>
          </div>
          <div v-if="disposition.recheckInspectionId" class="tiny muted">
            {{ $t('quality.recheckLink') }} #{{ disposition.recheckInspectionId }}
          </div>
        </div>
        <div v-if="disposition" class="timeline-box">
          <div class="panel-subtitle">{{ $t('quality.dispositionTimeline') }}</div>
          <el-timeline>
            <el-timeline-item v-for="event in disposition.events" :key="event.id" :timestamp="formatTime(event.ts)">
              {{ event.user }} · {{ dispositionActionLabel(event.action) }} · {{ event.basis || event.note }}
            </el-timeline-item>
          </el-timeline>
        </div>
      </template>
    </el-dialog>

    <el-dialog v-model="recheckDialog" :title="$t('quality.recheckTitle')" width="760px" destroy-on-close>
      <el-alert v-if="recheckError" :title="recheckError" type="error" :closable="false" show-icon />
      <el-form label-width="100px" size="small">
        <el-form-item :label="$t('quality.recheckResult')" required>
          <el-select v-model="recheckForm.result" style="width: 100%" data-test="quality-recheck-result">
            <el-option v-for="result in resultOptions" :key="result" :label="resultLabels[result]" :value="result" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('quality.defectCode')" :required="recheckForm.result !== '' && recheckForm.result !== 'Passed'">
          <el-select v-model="recheckForm.defectCodeId" clearable filterable style="width: 100%">
            <el-option v-for="code in defectCodes.filter(item => item.enabled)" :key="code.id" :label="`${code.code} ${code.name}`" :value="code.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('quality.inspector')"><el-input v-model="recheckForm.inspector" /></el-form-item>
        <el-form-item :label="$t('quality.instrument')"><el-input v-model="recheckForm.instrument" /></el-form-item>
        <el-form-item :label="$t('quality.time')"><el-date-picker v-model="recheckForm.tsDate" type="datetime" style="width: 100%" /></el-form-item>
        <el-form-item :label="$t('quality.note')"><el-input v-model="recheckForm.note" type="textarea" :rows="2" /></el-form-item>
      </el-form>
      <el-table v-if="recheckItems.length" :data="recheckItems" size="small">
        <el-table-column :label="$t('quality.itemName')" min-width="150">
          <template #default="{ row }">
            {{ row.name }}
            <el-tag v-if="row.required" type="warning" size="small">{{ $t('quality.requiredItem') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column prop="unit" :label="$t('quality.itemUnit')" width="70" />
        <el-table-column :label="$t('quality.nominal')" width="80"><template #default="{ row }">{{ row.nominal ?? '-' }}</template></el-table-column>
        <el-table-column :label="$t('quality.lowerTolerance')" width="90"><template #default="{ row }">{{ row.lowerTolerance ?? '-' }}</template></el-table-column>
        <el-table-column :label="$t('quality.upperTolerance')" width="90"><template #default="{ row }">{{ row.upperTolerance ?? '-' }}</template></el-table-column>
        <el-table-column :label="$t('quality.instrument')" width="110">
          <template #default="{ row }"><el-input v-model="row.instrument" size="small" /></template>
        </el-table-column>
        <el-table-column :label="$t('quality.rawReading')" width="110">
          <template #default="{ row }"><el-input-number v-model="row.rawReading" :controls="false" size="small" style="width: 90px" /></template>
        </el-table-column>
        <el-table-column :label="$t('quality.measuredValue')" width="160">
          <template #default="{ row, $index }"><el-input-number v-model="row.measuredValue" :controls="false" size="small" :data-test="`quality-recheck-measured-${$index}`" /></template>
        </el-table-column>
        <el-table-column :label="$t('quality.result')" width="90">
          <template #default="{ row }">
            <el-tag v-if="row.measuredValue == null" type="info" size="small">{{ $t('quality.itemNotMeasured') }}</el-tag>
            <el-tag v-else :type="itemPassed(row) ? 'success' : 'danger'" size="small">{{ itemPassed(row) ? $t('quality.itemPassed') : $t('quality.itemFailed') }}</el-tag>
          </template>
        </el-table-column>
      </el-table>
      <template #footer>
        <el-button @click="recheckDialog = false">{{ $t('quality.cancel') }}</el-button>
        <el-button type="primary" :loading="recheckSaving" data-test="quality-recheck-save" @click="saveRecheck">{{ $t('quality.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="defectDialog" :title="defectForm.id ? $t('quality.editDefectCode') : $t('quality.addDefectCode')" width="560px" destroy-on-close>
      <el-alert v-if="dialogError" :title="dialogError" type="error" :closable="false" show-icon data-test="quality-defect-save-error" />
      <el-form label-width="100px" size="small">
        <el-form-item :label="$t('quality.defectCodeShort')"><el-input v-model="defectForm.code" data-test="quality-defect-code" /></el-form-item>
        <el-form-item :label="$t('quality.defectName')"><el-input v-model="defectForm.name" data-test="quality-defect-name" /></el-form-item>
        <el-form-item :label="$t('quality.defectCategory')"><el-input v-model="defectForm.category" /></el-form-item>
        <el-form-item :label="$t('quality.description')"><el-input v-model="defectForm.description" type="textarea" :rows="2" /></el-form-item>
        <el-form-item :label="$t('quality.enabled')"><el-switch v-model="defectForm.enabled" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="defectDialog = false">{{ $t('quality.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" data-test="quality-defect-save" @click="saveDefectCode">{{ $t('quality.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="standardDialog" :title="standardForm.id ? $t('quality.editStandard') : $t('quality.addStandard')" width="980px" destroy-on-close>
      <el-alert v-if="standardError" :title="standardError" type="error" :closable="false" show-icon />
      <el-form label-width="100px" size="small">
        <el-row :gutter="12">
          <el-col :span="12"><el-form-item :label="$t('quality.standardName')" required><el-input v-model="standardForm.name" data-test="quality-standard-name" /></el-form-item></el-col>
          <el-col :span="6">
            <el-form-item :label="$t('quality.product')" required>
              <el-select v-model="standardForm.productId" filterable style="width: 100%" @change="onStandardProductChange">
                <el-option v-for="item in products" :key="item.id" :label="item.name" :value="item.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="6">
            <el-form-item :label="$t('quality.processUnit')" required>
              <el-select v-model="standardForm.processUnitId" filterable style="width: 100%">
                <el-option v-for="unit in standardUnitOptions" :key="unit.id" :label="unit.name" :value="unit.id" />
              </el-select>
            </el-form-item>
          </el-col>
        </el-row>
        <el-form-item :label="$t('quality.description')"><el-input v-model="standardForm.description" type="textarea" :rows="2" /></el-form-item>
        <div class="panel-subtitle">{{ $t('quality.standardItems') }} <span class="muted tiny">{{ $t('quality.standardVersionHint') }}</span></div>
        <el-table :data="standardForm.items" size="small" data-test="quality-standard-items-edit">
          <el-table-column :label="'#'" width="45"><template #default="{ $index }">{{ $index + 1 }}</template></el-table-column>
          <el-table-column :label="$t('quality.itemName')" min-width="140"><template #default="{ row, $index }"><el-input v-model="row.name" size="small" :data-test="`quality-standard-item-name-${$index}`" /></template></el-table-column>
          <el-table-column :label="$t('quality.itemUnit')" width="80"><template #default="{ row, $index }"><el-input v-model="row.unit" size="small" :data-test="`quality-standard-item-unit-${$index}`" /></template></el-table-column>
          <el-table-column :label="$t('quality.nominal')" width="100"><template #default="{ row, $index }"><el-input-number v-model="row.nominal" :controls="false" size="small" style="width: 80px" :data-test="`quality-standard-item-nominal-${$index}`" /></template></el-table-column>
          <el-table-column :label="$t('quality.lowerTolerance')" width="100"><template #default="{ row, $index }"><el-input-number v-model="row.lowerTolerance" :controls="false" size="small" style="width: 80px" :data-test="`quality-standard-item-lower-${$index}`" /></template></el-table-column>
          <el-table-column :label="$t('quality.upperTolerance')" width="100"><template #default="{ row, $index }"><el-input-number v-model="row.upperTolerance" :controls="false" size="small" style="width: 80px" :data-test="`quality-standard-item-upper-${$index}`" /></template></el-table-column>
          <el-table-column :label="$t('quality.requiredItem')" width="70"><template #default="{ row }"><el-switch v-model="row.required" size="small" /></template></el-table-column>
          <el-table-column :label="$t('quality.method')" width="120"><template #default="{ row }"><el-input v-model="row.method" size="small" /></template></el-table-column>
          <el-table-column :label="$t('quality.actions')" width="70"><template #default="{ $index }"><el-button link type="danger" @click="standardForm.items.splice($index, 1)">{{ $t('quality.removeItem') }}</el-button></template></el-table-column>
        </el-table>
        <el-button class="add-item" data-test="quality-item-add" @click="addStandardItem">{{ $t('quality.addItem') }}</el-button>
      </el-form>
      <template #footer>
        <el-button @click="standardDialog = false">{{ $t('quality.cancel') }}</el-button>
        <el-button type="primary" :loading="standardSaving" data-test="quality-standard-save" @click="saveStandard">{{ $t('quality.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="bindingDialog" :title="bindingForm.id ? $t('quality.editBinding') : $t('quality.addBinding')" width="620px" destroy-on-close>
      <el-alert v-if="bindingError" :title="bindingError" type="error" :closable="false" show-icon />
      <el-form label-width="100px" size="small">
        <el-form-item :label="$t('quality.sn')" required><el-input v-model="bindingForm.sn" data-test="quality-binding-sn" /></el-form-item>
        <el-form-item :label="$t('quality.batchNo')"><el-input v-model="bindingForm.batchNo" data-test="quality-binding-batch" /></el-form-item>
        <el-form-item :label="$t('quality.product')"><el-input v-model="bindingForm.product" data-test="quality-binding-product" /></el-form-item>
        <el-form-item :label="$t('quality.productCatalog')"><el-select v-model="bindingForm.productId" clearable filterable style="width: 100%"><el-option v-for="item in products" :key="item.id" :label="item.name" :value="item.id" /></el-select></el-form-item>
        <el-form-item :label="$t('quality.area')" required><el-select v-model="bindingForm.areaId" style="width: 100%"><el-option v-for="area in controlAreas" :key="area.id" :label="area.name" :value="area.id" /></el-select></el-form-item>
        <el-form-item :label="$t('quality.device')"><el-select v-model="bindingForm.deviceId" clearable filterable style="width: 100%"><el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" /></el-select></el-form-item>
        <el-form-item :label="$t('quality.processUnit')"><el-select v-model="bindingForm.processUnitId" clearable filterable style="width: 100%"><el-option v-for="unit in units" :key="unit.id" :label="unit.name" :value="unit.id" /></el-select></el-form-item>
        <el-form-item :label="$t('quality.bindingActive')"><el-switch v-model="bindingForm.active" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="bindingDialog = false">{{ $t('quality.cancel') }}</el-button>
        <el-button type="primary" :loading="bindingSaving" data-test="quality-binding-save" @click="saveBinding">{{ $t('quality.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="importVisible" :title="$t('quality.importCsv')" width="620px" destroy-on-close>
      <p class="tiny muted">{{ $t('quality.importCsvHint') }}</p>
      <el-input v-model="importCsv" type="textarea" :rows="10" data-test="quality-import-csv" />
      <el-alert v-if="importResult" :title="importResult" type="success" :closable="false" show-icon />
      <template #footer>
        <el-button @click="importVisible = false">{{ $t('quality.cancel') }}</el-button>
        <el-button type="primary" :loading="importing" data-test="quality-import-submit" @click="submitImport">{{ $t('quality.save') }}</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="contextOpen" :title="$t('quality.contextTitle', [context?.sn ?? ''])" size="min(720px, 100%)" data-test="quality-context-drawer">
      <div v-if="contextLoading" v-loading="true" style="min-height: 120px" data-test="quality-context-loading" />
      <el-alert v-if="contextError" :title="contextError" type="error" :closable="false" show-icon data-test="quality-context-error" />
      <template v-else-if="context">
        <el-descriptions :column="2" border size="small">
          <el-descriptions-item :label="$t('quality.processUnit')">{{ context.processUnitName || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.defectCode')">{{ context.defectCode ? `${context.defectCode} ${context.defectName}` : '-' }}</el-descriptions-item>
          <el-descriptions-item label="SN">{{ context.sn }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.time')">{{ formatTime(context.ts) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.recipeVersion')" :span="2">
            <template v-if="context.recipe">{{ context.recipe.recipeName }} v{{ context.recipe.recipeVersion }} · {{ context.recipe.batchNo }} · {{ context.recipe.status }}</template>
            <span v-else class="muted">{{ $t('quality.noRecipeLink') }}</span>
          </el-descriptions-item>
        </el-descriptions>
        <div class="panel-subtitle">{{ $t('quality.relatedAlarms') }}</div>
        <el-table :data="context.alarms" size="small" :empty-text="$t('quality.noRelatedAlarms')" data-test="quality-context-alarms">
          <el-table-column :label="$t('quality.time')" width="160" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
          <el-table-column prop="message" :label="$t('quality.alarm')" min-width="180" show-overflow-tooltip />
          <el-table-column :label="$t('quality.result')" width="95" show-overflow-tooltip><template #default="{ row }"><el-tag :type="levelType(row.level)" size="small">{{ levelLabel(row.level) }}</el-tag></template></el-table-column>
          <el-table-column :label="$t('quality.dispositionStatus')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.endTs ? $t('quality.recovered') : $t('quality.active') }}</template></el-table-column>
        </el-table>
        <el-button v-if="context.trendTagId" class="context-trend" type="primary" plain data-test="quality-context-trend" @click="openContextTrend">{{ $t('quality.viewTrend') }}</el-button>
      </template>
    </el-drawer>

    <el-drawer v-model="traceOpen" :title="$t('quality.traceTitle', [trace?.sn ?? ''])" size="min(760px, 100%)" data-test="quality-trace-drawer">
      <div v-if="traceLoading" v-loading="true" style="min-height: 120px" data-test="quality-trace-loading" />
      <el-alert v-if="traceError" :title="traceError" type="error" :closable="false" show-icon data-test="quality-trace-error" />
      <template v-else-if="trace">
        <el-descriptions :column="2" border size="small" data-test="quality-trace-summary">
          <el-descriptions-item label="SN">{{ trace.sn }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.traceFinalStatus')">
            <el-tag :type="trace.finalStatus === 'Released' ? 'success' : trace.finalStatus === 'Rejected' ? 'danger' : 'warning'" size="small">{{ traceStatusLabel(trace.finalStatus) }}</el-tag>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('quality.product')">{{ trace.product || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.batchNo')">{{ trace.batchNo || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.traceFirstPass')">{{ trace.firstPassed ? $t('quality.resultPassed') : $t('quality.resultFailed') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('quality.traceCounts')">{{ $t('quality.traceCountsValue', [trace.firstPassCount, trace.recheckCount, trace.dispositionCount]) }}</el-descriptions-item>
        </el-descriptions>
        <div class="panel-subtitle">{{ $t('quality.traceTimeline') }}</div>
        <el-timeline data-test="quality-trace-timeline">
          <el-timeline-item v-for="(event, index) in trace.timeline" :key="index" :timestamp="formatTime(event.ts)"
            :type="event.kind === 'final_release' ? 'success' : event.kind === 'scrap' || event.result === 'Failed' || event.result === 'Scrap' ? 'danger' : event.kind === 'rework' ? 'warning' : 'primary'">
            <div class="trace-event-head">
              <strong>{{ traceKindLabel(event.kind) }}</strong>
              <el-tag v-if="event.result" :type="traceResultType(event.result)" size="small">{{ traceResultLabel(event.result) }}</el-tag>
              <span v-if="event.standardVersion" class="tiny muted">{{ $t('quality.standardVersion') }} v{{ event.standardVersion }}{{ event.standardName ? ` · ${event.standardName}` : '' }}</span>
            </div>
            <div class="tiny muted">{{ event.title }}<template v-if="event.actor"> · {{ event.actor }}</template><template v-if="event.note"> · {{ event.note }}</template></div>
            <div v-if="event.items?.length" class="trace-items">
              <div v-for="item in event.items" :key="item.id" class="tiny">
                {{ item.name }}: {{ item.measuredValue ?? '-' }} {{ item.unit }}
                ({{ $t('quality.lowerTolerance') }} {{ item.lowerTolerance ?? '-' }} / {{ $t('quality.upperTolerance') }} {{ item.upperTolerance ?? '-' }})
                <span v-if="item.instrument"> · {{ item.instrument }}</span>
                <span v-if="item.rawReading != null"> · {{ $t('quality.rawReading') }} {{ item.rawReading }}</span>
                <el-tag :type="item.passed ? 'success' : 'danger'" size="small">{{ item.passed ? $t('quality.itemPassed') : $t('quality.itemFailed') }}</el-tag>
              </div>
            </div>
          </el-timeline-item>
        </el-timeline>
      </template>
    </el-drawer>
  </div>
</template>

<script setup lang="ts">
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'
import { computed, nextTick, onMounted, onUnmounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import * as echarts from '../charts'
import { areaApi, deviceApi, processUnitApi, productionProductApi, qualityApi, tagApi } from '../api'
import { errorMessage } from '../api/http'
import { can } from '../access/policies'
import { tr } from '../i18n'
import { chartPalette, onThemeChanged } from '../theme'
import { useAuthStore } from '../stores/auth'
import { downloadBlob, formatTime, levelLabel, levelType } from '../utils'
import type {
  Area, Device, ProcessUnitItem, ProductionProductItem, QualityDefectCode, QualityDefectCodeInput,
  QualityDisposition, QualityDispositionState, QualityInspection, QualityInspectionContext, QualityInspectionInput,
  QualityMatchStatus, QualityResult, QualityRevision, QualitySnBinding,
  QualitySnBindingInput, QualitySnCandidate, QualitySnTrace, QualityStandard, QualityStandardItemInput,
  QualityStandardState, QualitySummary, Tag
} from '../types'

const auth = useAuthStore()
const router = useRouter()
const route = useRoute()
const tab = ref('records')
const areas = ref<Area[]>([])
const devices = ref<Device[]>([])
const tags = ref<Tag[]>([])
const products = ref<ProductionProductItem[]>([])
const units = ref<ProcessUnitItem[]>([])
const defectCodes = ref<QualityDefectCode[]>([])
const records = ref<QualityInspection[]>([])
const summary = ref<QualitySummary | null>(null)
const standards = ref<QualityStandard[]>([])
const bindings = ref<QualitySnBinding[]>([])
const recordLoading = ref(false), defectLoading = ref(false), saving = ref(false)
const standardLoading = ref(false), standardSaving = ref(false)
const bindingLoading = ref(false), bindingSaving = ref(false), importing = ref(false)
const recordError = ref(''), summaryError = ref(''), defectError = ref(''), catalogError = ref(''), dialogError = ref('')
const standardError = ref(''), bindingError = ref('')
const exporting = ref('')

const recordSearch = ref('')
const recordResult = ref<QualityResult | ''>('')
const recordDefectCodeId = ref<number | null>(null)
const recordAreaId = ref<number | null>(null)
const recordProductId = ref<number | null>(null)
const recordBatchNo = ref('')
const recordDeviceId = ref<number | null>(null)
const recordProcessUnitId = ref<number | null>(null)
const recordDispositionStatus = ref<QualityDispositionState | ''>('')
const recordDispositionOpen = ref(false), recordDispositionOverdue = ref(false), recordAllTime = ref(false)
const recordRange = ref<[Date, Date]>([new Date(Date.now() - 7 * 24 * 3600_000), new Date()])
const recordPage = ref(1), recordPageSize = 50, recordTotal = ref(0)
const includeDeleted = ref(false)
const dashboardDays = ref(7), dashboardAreaId = ref<number | null>(null)
const dashboardProductId = ref<number | null>(null), dashboardBatchNo = ref(''), dashboardDeviceId = ref<number | null>(null)
const defectEnabledOnly = ref(false)
const standardFilterProductId = ref<number | null>(null), standardFilterUnitId = ref<number | null>(null)
const standardFilterStatus = ref<QualityStandardState | ''>('')
const bindingSearch = ref(''), bindingAreaId = ref<number | null>(null), bindingActiveOnly = ref(false)

const resultOptions: QualityResult[] = ['Passed', 'Failed', 'Rework', 'Scrap']
const resultLabels: Record<QualityResult, string> = {
  Passed: tr('quality.resultPassed'), Failed: tr('quality.resultFailed'),
  Rework: tr('quality.resultRework'), Scrap: tr('quality.resultScrap')
}
const dispositionOptions: QualityDispositionState[] = ['Pending', 'Rework', 'Scrap', 'Recheck', 'Closed']
const dispositionLabels: Record<QualityDispositionState, string> = {
  Pending: tr('quality.statusPending'), Rework: tr('quality.statusRework'), Scrap: tr('quality.statusScrap'),
  Recheck: tr('quality.statusRecheck'), Closed: tr('quality.statusClosed')
}
const standardStatuses: QualityStandardState[] = ['Draft', 'Active', 'Retired']
const standardStatusLabels: Record<QualityStandardState, string> = {
  Draft: tr('quality.standardDraft'), Active: tr('quality.standardActive'), Retired: tr('quality.standardRetired')
}
const canConfigureAny = computed(() => can(auth.user, 'Configure'))
const canControlAny = computed(() => can(auth.user, 'Control'))
const controlAreas = computed(() => areas.value.filter(area => can(auth.user, 'Control', area.id)))
const canConfigureArea = (areaId: number) => can(auth.user, 'Configure', areaId)

const inspectionDialog = ref(false), defectDialog = ref(false), revisionDialog = ref(false)
const dispositionDialog = ref(false), recheckDialog = ref(false)
const standardDialog = ref(false), bindingDialog = ref(false), importVisible = ref(false)
const revisions = ref<QualityRevision[]>([])
const revisionLoading = ref(false), revisionError = ref('')
const disposition = ref<QualityDisposition | null>(null)
const dispositionRow = ref<QualityInspection | null>(null)
const dispositionError = ref(''), dispositionSaving = ref(false)
const recheckError = ref(''), recheckSaving = ref(false)
const standardRow = ref<QualityStandard | null>(null)
const bindingRow = ref<QualitySnBinding | null>(null)
const importCsv = ref(''), importResult = ref('')
const versionConflict = ref(false)

const scanValue = ref(''), scanStatus = ref<QualityMatchStatus | ''>('')
const scanCandidates = ref<QualitySnCandidate[]>([]), selectedCandidateId = ref('')
const scanAttempted = ref(false), manualConfirmed = ref(false)
const scanCandidate = computed(() => scanCandidates.value.find(item => candidateKey(item) === selectedCandidateId.value) ?? null)
const scanStatusText = computed(() => scanStatus.value === 'Unique'
  ? tr('quality.scanUnique', [scanCandidate.value?.batchNo ?? '', scanCandidate.value?.product ?? ''])
  : tr('quality.scanNone'))

const inspectionForm = reactive({
  id: 0, sn: '', batchNo: '', product: '', tsDate: new Date() as Date | null,
  areaId: null as number | null, deviceId: null as number | null, tagId: null as number | null,
  productId: null as number | null, processUnitId: null as number | null,
  result: '' as QualityResult | '', defectCodeId: null as number | null,
  inspector: '', instrument: '', note: '', amendmentReason: '', version: 0,
  matchSource: 'Manual' as QualityInspection['matchSource'], snBindingId: null as number | null
})
const inspectionStandard = ref<QualityStandard | null>(null)
const standardLoadState = ref<'idle' | 'loading' | 'none' | 'loaded' | 'error'>('idle')
const standardLoadError = ref('')
const missingRequiredItems = computed(() => inspectionItems.value
  .filter(item => item.required && item.measuredValue == null).map(item => item.name))
const inspectionItems = ref<Array<{
  standardItemId: number | null; tagId: number | null; seq: number; name: string; unit: string; nominal: number | null;
  lowerTolerance: number | null; upperTolerance: number | null; required: boolean;
  measuredValue: number | null; instrument: string; rawReading: number | null; note: string
}>>([])
const originalKey = ref<{ sn: string; result: QualityResult; ts: number; areaId: number } | null>(null)

const dispositionForm = reactive({
  owner: '', basis: '', dueDate: null as Date | null, method: 'Rework' as 'Rework' | 'Scrap', closeNote: ''
})
const recheckForm = reactive({
  result: '' as QualityResult | '', defectCodeId: null as number | null,
  inspector: '', instrument: '', tsDate: new Date() as Date | null, note: ''
})
const recheckItems = ref<Array<{
  standardItemId: number | null; seq: number; name: string; unit: string;
  nominal: number | null; lowerTolerance: number | null; upperTolerance: number | null;
  required: boolean; measuredValue: number | null; instrument: string; rawReading: number | null; note: string
}>>([])

const defectForm = reactive({ id: 0, code: '', name: '', category: '', description: '', enabled: true })
const standardForm = reactive({
  id: 0, name: '', productId: null as number | null, processUnitId: null as number | null,
  description: '', revision: 0,
  items: [] as QualityStandardItemInput[]
})
const bindingForm = reactive({
  id: 0, sn: '', batchNo: '', product: '', productId: null as number | null,
  areaId: null as number | null, deviceId: null as number | null, processUnitId: null as number | null,
  active: true, source: 'Manual'
})

const inspectionAreaOptions = computed(() => areas.value.filter(area =>
  can(auth.user, 'Control', area.id) || (inspectionForm.id > 0 && can(auth.user, 'Configure', area.id))))
const inspectionDeviceOptions = computed(() => devices.value.filter(device =>
  !inspectionForm.areaId || device.areaId === inspectionForm.areaId))
const inspectionUnitOptions = computed(() => units.value.filter(unit =>
  !inspectionForm.areaId || unit.areaId === inspectionForm.areaId))
const inspectionTagOptions = computed(() => tags.value.filter(tag =>
  !inspectionForm.areaId || tagAreaId(tag) === inspectionForm.areaId))
const standardUnitOptions = computed(() => {
  const product = products.value.find(item => item.id === standardForm.productId)
  return units.value.filter(unit => !product?.areaId || unit.areaId === product.areaId)
})

let trendChart: echarts.ECharts | null = null
let paretoChart: echarts.ECharts | null = null
const trendChartRef = ref<HTMLDivElement>(), paretoChartRef = ref<HTMLDivElement>()

function areaName(id: number): string { return areas.value.find(area => area.id === id)?.name ?? `#${id}` }
function deviceName(id: number | null): string { return id ? devices.value.find(item => item.id === id)?.name ?? `#${id}` : '-' }
function unitName(id: number | null): string { return id ? units.value.find(item => item.id === id)?.name ?? `#${id}` : '-' }
function formatPercent(value: number | null): string { return value == null ? '-' : `${(value * 100).toFixed(1)}%` }
function resultLabel(result: QualityResult): string { return resultLabels[result] }
function resultType(result: QualityResult): string {
  return result === 'Passed' ? 'success' : result === 'Failed' ? 'danger' : result === 'Rework' ? 'warning' : 'info'
}
function dispositionLabel(status: QualityDispositionState): string { return dispositionLabels[status] }
function dispositionType(status: QualityDispositionState): string {
  return status === 'Closed' ? 'success' : status === 'Pending' ? 'danger' : status === 'Recheck' ? 'warning' : 'info'
}
function standardStatusLabel(status: QualityStandardState): string { return standardStatusLabels[status] }
function standardStatusType(status: QualityStandardState): string {
  return status === 'Active' ? 'success' : status === 'Draft' ? 'info' : 'info'
}
function tagAreaId(tag: Tag): number | null {
  if (tag.areaId != null) return tag.areaId
  if (tag.deviceId != null) return devices.value.find(device => device.id === tag.deviceId)?.areaId ?? null
  return null
}
function itemPassed(row: { measuredValue: number | null; nominal: number | null; lowerTolerance: number | null; upperTolerance: number | null }): boolean {
  if (row.measuredValue == null || row.nominal == null) return true
  const min = row.nominal + (row.lowerTolerance ?? Number.NEGATIVE_INFINITY)
  const max = row.nominal + (row.upperTolerance ?? Number.POSITIVE_INFINITY)
  return row.measuredValue >= min && row.measuredValue <= max
}

async function loadCatalogs() {
  try {
    const [areaList, deviceList, tagList, productList, unitList] = await Promise.all([
      areaApi.list(), deviceApi.list(), tagApi.list(), productionProductApi.list(), processUnitApi.list()
    ])
    areas.value = areaList; devices.value = deviceList; tags.value = tagList
    products.value = productList; units.value = unitList
    catalogError.value = ''
  } catch (e) {
    catalogError.value = errorMessage(e, tr('quality.loadFailed'))
  }
}
async function loadDefectCodes() {
  defectLoading.value = true
  try {
    defectCodes.value = await qualityApi.defectCodes({ enabled: defectEnabledOnly.value || undefined })
    defectError.value = ''
  } catch (e) {
    defectError.value = errorMessage(e, tr('quality.loadFailed'))
  } finally { defectLoading.value = false }
}
let recordsSeq = 0, summarySeq = 0
async function loadRecords() {
  const seq = ++recordsSeq
  recordLoading.value = true
  try {
    const from = recordRange.value?.[0]?.getTime()
    const to = recordRange.value?.[1]?.getTime()
    const page = await qualityApi.inspections({
      search: recordSearch.value.trim() || undefined,
      result: recordResult.value || undefined,
      defectCodeId: recordDefectCodeId.value ?? undefined,
      areaId: recordAreaId.value ?? undefined,
      productId: recordProductId.value ?? undefined,
      batchNo: recordBatchNo.value.trim() || undefined,
      deviceId: recordDeviceId.value ?? undefined,
      processUnitId: recordProcessUnitId.value ?? undefined,
      dispositionStatus: recordDispositionStatus.value || undefined,
      dispositionOpen: recordDispositionOpen.value || undefined,
      dispositionOverdue: recordDispositionOverdue.value || undefined,
      allTime: recordAllTime.value || undefined,
      from, to, page: recordPage.value, pageSize: recordPageSize,
      includeDeleted: includeDeleted.value || undefined
    })
    if (seq !== recordsSeq) return
    records.value = page.items
    recordTotal.value = page.total
    recordError.value = ''
  } catch (e) {
    if (seq !== recordsSeq) return
    recordError.value = errorMessage(e, tr('quality.loadFailed'))
  } finally { if (seq === recordsSeq) recordLoading.value = false }
}
function queryRecords() { recordPage.value = 1; void loadRecords() }
function onRecordStatusChange() {
  recordDispositionOpen.value = false
  recordDispositionOverdue.value = false
  recordAllTime.value = false
  queryRecords()
}
function onRecordRangeChange() {
  recordAllTime.value = false
  queryRecords()
}
function clearOpenFilter() { recordDispositionOpen.value = false; queryRecords() }
function clearOverdueFilter() { recordDispositionOverdue.value = false; queryRecords() }
function clearAllTimeFilter() { recordAllTime.value = false; queryRecords() }
function isRevised(row: QualityInspection): boolean {
  return !!row.amendmentReason || (!!row.updatedTs && row.updatedTs > (row.createdTs || 0) && !row.deletedTs)
}
function actionLabel(action: string): string {
  if (action === 'create') return tr('quality.actionCreate')
  if (action === 'update') return tr('quality.actionUpdate')
  if (action === 'delete') return tr('quality.actionDelete')
  return action
}
function dispositionActionLabel(action: string): string {
  const labels: Record<string, string> = {
    open: tr('quality.actionOpen'), rework: tr('quality.actionRework'), 'scrap-close': tr('quality.actionScrap'),
    'recheck-pass': tr('quality.actionRecheckPass'), 'recheck-fail': tr('quality.actionRecheckFail'), close: tr('quality.actionClose')
  }
  return labels[action] ?? action
}
async function openRevisions(row: QualityInspection) {
  revisionDialog.value = true; revisionLoading.value = true; revisionError.value = ''
  try { revisions.value = await qualityApi.revisions(row.id) }
  catch (e) { revisions.value = []; revisionError.value = errorMessage(e, tr('quality.loadFailed')) }
  finally { revisionLoading.value = false }
}
function readField(obj: Record<string, unknown> | null, key: string): unknown {
  if (!obj) return undefined
  const found = Object.keys(obj).find(name => name.toLowerCase() === key.toLowerCase())
  return found ? obj[found] : undefined
}
function diffValue(value: unknown, field: string): string {
  if (value === null || value === undefined || value === '') return '-'
  if (field === 'result') return resultLabels[value as QualityResult] ?? String(value)
  if (field === 'ts' && typeof value === 'number') return formatTime(value)
  if (field === 'areaId' && typeof value === 'number') return areaName(value)
  return String(value)
}
// 区分「没有快照」与「快照损坏」：损坏时必须提示无法核对，不能把缺字段当成新增/删除。
function parseSnapshotJson(raw?: string | null): { value: Record<string, unknown> | null; corrupt: boolean } {
  if (!raw) return { value: null, corrupt: false }
  try {
    const parsed = JSON.parse(raw)
    return { value: parsed && typeof parsed === 'object' ? parsed as Record<string, unknown> : null, corrupt: false }
  } catch { return { value: null, corrupt: true } }
}
function revisionCorrupt(row: QualityRevision): boolean {
  return parseSnapshotJson(row.beforeJson).corrupt || parseSnapshotJson(row.afterJson).corrupt
}
function diffRows(row: QualityRevision): Array<{ field: string; before: string; after: string }> {
  const before = parseSnapshotJson(row.beforeJson), after = parseSnapshotJson(row.afterJson)
  // 任一侧快照损坏时不做字段级对比，避免生成推测性的差异。
  if (before.corrupt || after.corrupt) return []
  if (!before.value && !after.value) return []
  const fields: Array<[string, string]> = [
    ['sn', tr('quality.sn')], ['batchNo', tr('quality.batchNo')], ['product', tr('quality.product')],
    ['areaId', tr('quality.area')], ['result', tr('quality.result')], ['defectCodeId', tr('quality.defectCode')],
    ['inspector', tr('quality.inspector')], ['ts', tr('quality.time')], ['note', tr('quality.note')],
    ['standardVersion', tr('quality.standardVersion')], ['matchSource', tr('quality.scanMatchSource')]
  ]
  return fields.flatMap(([key, label]) => {
    const oldValue = readField(before.value, key), newValue = readField(after.value, key)
    if (JSON.stringify(oldValue ?? null) === JSON.stringify(newValue ?? null)) return []
    return [{ field: label, before: diffValue(oldValue, key), after: diffValue(newValue, key) }]
  })
}
async function exportCurrent(scope: 'records' | 'dashboard', format: 'xlsx' | 'pdf') {
  const key = format === 'pdf' ? `${scope}-pdf` : scope
  if (exporting.value) return
  exporting.value = key
  const targetError = scope === 'records' ? recordError : summaryError
  targetError.value = ''
  try {
    const params: Record<string, unknown> = { format }
    if (scope === 'records') {
      params.search = recordSearch.value.trim() || undefined
      params.result = recordResult.value || undefined
      params.defectCodeId = recordDefectCodeId.value ?? undefined
      params.areaId = recordAreaId.value ?? undefined
      params.productId = recordProductId.value ?? undefined
      params.batchNo = recordBatchNo.value.trim() || undefined
      params.deviceId = recordDeviceId.value ?? undefined
      params.processUnitId = recordProcessUnitId.value ?? undefined
      params.dispositionOpen = recordDispositionOpen.value || undefined
      params.dispositionOverdue = recordDispositionOverdue.value || undefined
      params.allTime = recordAllTime.value || undefined
      params.from = recordRange.value?.[0]?.getTime()
      params.to = recordRange.value?.[1]?.getTime()
    } else {
      const to = summary.value?.toTs ?? Date.now()
      params.to = to
      params.from = summary.value?.fromTs ?? to - dashboardDays.value * 24 * 3600_000
      params.areaId = dashboardAreaId.value ?? undefined
      params.productId = dashboardProductId.value ?? undefined
      params.batchNo = dashboardBatchNo.value.trim() || undefined
      params.deviceId = dashboardDeviceId.value ?? undefined
    }
    const url = qualityApi.exportUrl(params)
    const token = auth.token
    const r = await fetch(url, { headers: token ? { Authorization: `Bearer ${token}` } : {} })
    if (!r.ok) {
      const body = await r.text().catch(() => '')
      let detail = body
      try { detail = (JSON.parse(body) as { message?: string }).message ?? body } catch { /* 非 JSON 就按原文 */ }
      targetError.value = detail.slice(0, 200) || tr('quality.loadFailed')
      return
    }
    downloadBlob(await r.blob(), `quality.${format}`)
  } catch (e) {
    targetError.value = errorMessage(e, tr('quality.loadFailed'))
  } finally { exporting.value = '' }
}
async function loadSummary() {
  const seq = ++summarySeq
  try {
    const to = Date.now()
    const from = to - dashboardDays.value * 24 * 3600_000
    const result = await qualityApi.summary({
      from, to, areaId: dashboardAreaId.value ?? undefined,
      productId: dashboardProductId.value ?? undefined,
      batchNo: dashboardBatchNo.value.trim() || undefined,
      deviceId: dashboardDeviceId.value ?? undefined
    })
    if (seq !== summarySeq) return
    summary.value = result
    summaryError.value = ''
    await nextTick()
    if (seq !== summarySeq) return
    renderSummary()
  } catch (e) {
    if (seq !== summarySeq) return
    summaryError.value = errorMessage(e, tr('quality.loadFailed'))
  }
}
function renderSummary() {
  if (!summary.value) return
  if (trendChartRef.value && !trendChart) trendChart = echarts.init(trendChartRef.value)
  if (paretoChartRef.value && !paretoChart) paretoChart = echarts.init(paretoChartRef.value)
  const data = summary.value
  const p = chartPalette()
  const tooltip = { backgroundColor: p.annotationBg, borderColor: p.split, textStyle: { color: p.annotationText } }
  const split = { lineStyle: { color: p.split } }
  const trendTooltip = {
    trigger: 'axis',
    ...tooltip,
    formatter: (params: unknown) => {
      const list = Array.isArray(params) ? params as Array<{ dataIndex?: number }> : [params as { dataIndex?: number }]
      const day = list[0]?.dataIndex == null ? null : data.byDay[list[0].dataIndex]
      if (!day) return ''
      if (day.total === 0) return `${day.date}<br/>${tr('quality.noInspectionRecord')}`
      return `${day.date}<br/>${tr('quality.passed')} ${day.passed} / ${tr('quality.total')} ${day.total}<br/>${tr('quality.yield')} ${formatPercent(day.yield)}`
    }
  }
  trendChart?.setOption({
    textStyle: { color: p.text },
    tooltip: trendTooltip,
    grid: { left: 50, right: 20, top: 20, bottom: 34 },
    xAxis: { type: 'category', data: data.byDay.map(day => day.date), axisLabel: { color: p.muted }, splitLine: split },
    yAxis: { type: 'value', min: 0, max: 100, axisLabel: { formatter: '{value}%', color: p.muted }, splitLine: split },
    series: [{ name: tr('quality.yield'), type: 'line', smooth: true, showSymbol: true, connectNulls: false,
      data: data.byDay.map(day => day.yield == null ? null : Number((day.yield * 100).toFixed(2))) }]
  }, true)
  const totalDefects = data.byDefect.reduce((sum, point) => sum + point.count, 0)
  let running = 0
  paretoChart?.setOption({
    textStyle: { color: p.text },
    tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' }, ...tooltip },
    grid: { left: 50, right: 50, top: 20, bottom: 60 },
    xAxis: { type: 'category', data: data.byDefect.map(point => point.name), axisLabel: { interval: 0, rotate: 25, color: p.muted }, splitLine: split },
    yAxis: [
      { type: 'value', name: tr('quality.defectCount'), nameTextStyle: { color: p.muted }, axisLabel: { color: p.muted }, splitLine: split },
      { type: 'value', min: 0, max: 100, axisLabel: { formatter: '{value}%', color: p.muted }, splitLine: split }
    ],
    series: [
      { name: tr('quality.defectCount'), type: 'bar', data: data.byDefect.map(point => point.count), barMaxWidth: 28 },
      { name: tr('quality.cumulative'), type: 'line', yAxisIndex: 1, smooth: false, showSymbol: true,
        data: data.byDefect.map(point => { running += point.count; return totalDefects > 0 ? Number((running / totalDefects * 100).toFixed(2)) : 0 }) }
    ]
  }, true)
  type ChartClickParams = { componentType?: string; seriesType?: string; dataIndex?: number }
  paretoChart?.off('click')
  paretoChart?.on('click', params => {
    const event = params as ChartClickParams
    if (event.componentType !== 'series' || event.seriesType !== 'bar' || event.dataIndex == null) return
    const point = data.byDefect[event.dataIndex]
    if (!point?.defectCodeId) return
    applyDashboardToRecords()
    recordDefectCodeId.value = point.defectCodeId
    recordDispositionStatus.value = ''
    tab.value = 'records'; queryRecords()
  })
  trendChart?.off('click')
  trendChart?.on('click', params => {
    const event = params as ChartClickParams
    if (event.componentType !== 'series' || event.dataIndex == null) return
    const day = data.byDay[event.dataIndex]
    if (!day || day.total === 0) return
    const start = Math.max(day.startTs, data.fromTs)
    const end = Math.min(day.endTs, data.toTs)
    if (start > end) return
    applyDashboardToRecords()
    recordRange.value = [new Date(start), new Date(end)]
    recordDispositionStatus.value = ''
    tab.value = 'records'; queryRecords()
  })
}
function applyDashboardToRecords() {
  recordAreaId.value = dashboardAreaId.value
  recordProductId.value = dashboardProductId.value
  recordBatchNo.value = dashboardBatchNo.value.trim()
  recordDeviceId.value = dashboardDeviceId.value
  recordProcessUnitId.value = null
  recordSearch.value = ''
  recordResult.value = ''
  recordDefectCodeId.value = null
  recordDispositionStatus.value = ''
  recordDispositionOpen.value = false
  recordDispositionOverdue.value = false
  recordAllTime.value = false
  const to = summary.value?.toTs ?? Date.now()
  const from = summary.value?.fromTs ?? to - dashboardDays.value * 24 * 3600_000
  recordRange.value = [new Date(from), new Date(to)]
}
function drillDevice(row: { deviceId: number }) {
  applyDashboardToRecords()
  recordDeviceId.value = row.deviceId
  recordDispositionStatus.value = ''
  tab.value = 'records'; queryRecords()
}
function drillProcessUnit(row: { processUnitId: number }) {
  applyDashboardToRecords()
  recordProcessUnitId.value = row.processUnitId
  recordDispositionStatus.value = ''
  tab.value = 'records'; queryRecords()
}
const contextOpen = ref(false), contextLoading = ref(false), contextError = ref('')
const context = ref<QualityInspectionContext | null>(null)
async function openContext(row: QualityInspection): Promise<void> {
  contextOpen.value = true; contextLoading.value = true; contextError.value = ''; context.value = null
  try { context.value = await qualityApi.context(row.id) }
  catch (e) { contextError.value = errorMessage(e, tr('quality.loadFailed')) }
  finally { contextLoading.value = false }
}
function openContextTrend(): void {
  const value = context.value
  if (!value?.trendTagId) return
  void router.push({ path: '/trends', query: { tagId: String(value.trendTagId), from: String(value.trendFrom), to: String(value.trendTo) } })
}
const traceOpen = ref(false), traceLoading = ref(false), traceError = ref('')
const trace = ref<QualitySnTrace | null>(null)
async function openTrace(sn: string): Promise<void> {
  traceOpen.value = true; traceLoading.value = true; traceError.value = ''; trace.value = null
  try { trace.value = await qualityApi.snTrace(sn) }
  catch (e) { traceError.value = errorMessage(e, tr('quality.traceLoadFailed')) }
  finally { traceLoading.value = false }
}
function traceStatusLabel(status: QualitySnTrace['finalStatus']): string {
  if (status === 'Released') return tr('quality.traceReleased')
  if (status === 'Rejected') return tr('quality.traceRejected')
  return tr('quality.tracePending')
}
function traceKindLabel(kind: string): string {
  const labels: Record<string, string> = {
    first: tr('quality.traceKindFirst'), recheck: tr('quality.traceKindRecheck'),
    disposition_open: tr('quality.traceKindDispositionOpen'), rework: tr('quality.traceKindRework'),
    recheck_pass: tr('quality.traceKindRecheckPass'), recheck_fail: tr('quality.traceKindRecheckFail'),
    final_release: tr('quality.traceKindFinalRelease'), scrap: tr('quality.traceKindScrap')
  }
  return labels[kind] ?? kind
}
function traceResultLabel(result: string): string {
  return resultLabels[result as QualityResult] ?? result
}
function traceResultType(result: string): string {
  if (result === 'Passed') return 'success'
  if (result === 'Failed' || result === 'Scrap') return 'danger'
  if (result === 'Rework') return 'warning'
  return 'info'
}
function openPendingRecords(allTime: boolean) {
  applyDashboardToRecords()
  recordDispositionOpen.value = true
  recordAllTime.value = allTime
  tab.value = 'records'; queryRecords()
}
function openOverdueRecords(allTime: boolean) {
  applyDashboardToRecords()
  recordDispositionOpen.value = true
  recordDispositionOverdue.value = true
  recordAllTime.value = allTime
  tab.value = 'records'; queryRecords()
}
watch(tab, value => {
  if (value === 'dashboard') void nextTick().then(renderSummary)
  else if (value === 'defectCodes') void loadDefectCodes()
  else if (value === 'standards') void loadStandards()
  else if (value === 'bindings') void loadBindings()
})

function candidateKey(candidate: QualitySnCandidate): string {
  return `${candidate.source}-${candidate.bindingId ?? candidate.batchNo}-${candidate.product}-${candidate.areaId}`
}
async function lookupSn() {
  const sn = scanValue.value.trim()
  if (!sn) return
  scanAttempted.value = true
  try {
    const result = await qualityApi.snMatch(sn)
    scanStatus.value = result.status
    scanCandidates.value = result.candidates
    selectedCandidateId.value = result.candidates.length === 1 ? candidateKey(result.candidates[0]) : ''
    if (result.status === 'Unique' && result.candidates[0]) applyCandidate(result.candidates[0])
    else { inspectionForm.sn = sn; inspectionForm.snBindingId = null; inspectionForm.matchSource = 'Manual' }
  } catch (e) {
    dialogError.value = errorMessage(e, tr('quality.loadFailed'))
  }
}
function chooseCandidate(row: QualitySnCandidate | null) {
  if (!row) return
  selectedCandidateId.value = candidateKey(row)
  applyCandidate(row)
}
function applyCandidate(candidate: QualitySnCandidate) {
  inspectionForm.sn = candidate.sn
  inspectionForm.batchNo = candidate.batchNo
  inspectionForm.product = candidate.product
  inspectionForm.productId = candidate.productId
  inspectionForm.areaId = candidate.areaId
  inspectionForm.deviceId = candidate.deviceId
  inspectionForm.processUnitId = candidate.processUnitId
  inspectionForm.snBindingId = candidate.bindingId
  inspectionForm.matchSource = candidate.bindingId ? 'Scan' : 'ScanFallback'
  if (candidate.productId && candidate.processUnitId) void loadStandard()
}
function openInspection(row?: QualityInspection) {
  inspectionForm.id = row?.id ?? 0
  inspectionForm.sn = row?.sn ?? ''
  inspectionForm.batchNo = row?.batchNo ?? ''
  inspectionForm.product = row?.product ?? ''
  inspectionForm.tsDate = row ? new Date(row.ts) : new Date()
  inspectionForm.areaId = row?.areaId ?? controlAreas.value[0]?.id ?? null
  inspectionForm.deviceId = row?.deviceId ?? null
  inspectionForm.tagId = row?.tagId ?? null
  inspectionForm.productId = row?.productId ?? null
  inspectionForm.processUnitId = row?.processUnitId ?? null
  inspectionForm.result = row?.result ?? ''
  inspectionForm.defectCodeId = row?.defectCodeId ?? null
  inspectionForm.inspector = row?.inspector ?? ''
  inspectionForm.instrument = row?.instrument ?? ''
  inspectionForm.note = row?.note ?? ''
  inspectionForm.amendmentReason = ''
  inspectionForm.version = row?.version ?? 0
  inspectionForm.matchSource = row?.matchSource ?? 'Manual'
  inspectionForm.snBindingId = row?.snBindingId ?? null
  scanValue.value = ''; scanStatus.value = ''; scanCandidates.value = []; scanAttempted.value = false; manualConfirmed.value = false
  inspectionStandard.value = null
  standardLoadState.value = row?.standardId ? 'loaded' : 'idle'
  standardLoadError.value = ''
  inspectionItems.value = (row?.items ?? []).map(item => ({
    standardItemId: item.standardItemId, tagId: item.tagId, seq: item.seq, name: item.name, unit: item.unit,
    nominal: item.nominal, lowerTolerance: item.lowerTolerance, upperTolerance: item.upperTolerance,
    required: true, measuredValue: item.measuredValue, instrument: item.instrument ?? '', rawReading: item.rawReading ?? null, note: item.note
  }))
  originalKey.value = row ? { sn: row.sn, result: row.result, ts: row.ts, areaId: row.areaId } : null
  dialogError.value = ''; versionConflict.value = false
  inspectionDialog.value = true
  if (row?.standardId) {
    const existing = standards.value.find(item => item.id === row.standardId)
    if (existing) inspectionStandard.value = existing
  } else if (row?.productId && row?.processUnitId) {
    void loadStandard()
  }
}
function reloadEditing() {
  const row = records.value.find(item => item.id === inspectionForm.id)
  if (row) openInspection(row)
}
function onInspectionAreaChange() {
  const device = devices.value.find(item => item.id === inspectionForm.deviceId)
  if (device && device.areaId !== inspectionForm.areaId) inspectionForm.deviceId = null
  const tag = tags.value.find(item => item.id === inspectionForm.tagId)
  if (tag && tagAreaId(tag) !== inspectionForm.areaId) inspectionForm.tagId = null
  if (inspectionForm.processUnitId && !inspectionUnitOptions.value.some(unit => unit.id === inspectionForm.processUnitId)) {
    inspectionForm.processUnitId = null
    inspectionStandard.value = null
    inspectionItems.value = []
    standardLoadState.value = 'idle'
  }
}
function onProductChange() {
  const product = products.value.find(item => item.id === inspectionForm.productId)
  if (product) inspectionForm.product = product.name
  inspectionStandard.value = null
  inspectionItems.value = []
  standardLoadState.value = 'idle'
  if (inspectionForm.processUnitId) void loadStandard()
}
function onResultChange() {
  if (inspectionForm.result === 'Passed') inspectionForm.defectCodeId = null
}
async function loadStandard() {
  standardLoadError.value = ''
  if (!inspectionForm.productId || !inspectionForm.processUnitId) {
    standardLoadState.value = 'idle'
    return
  }
  standardLoadState.value = 'loading'
  try {
    const standard = await qualityApi.activeStandard(inspectionForm.productId, inspectionForm.processUnitId)
    inspectionStandard.value = standard
    inspectionItems.value = standard.items.map(item => ({
      standardItemId: item.id, tagId: item.tagId, seq: item.seq, name: item.name, unit: item.unit,
      nominal: item.nominal, lowerTolerance: item.lowerTolerance, upperTolerance: item.upperTolerance,
      required: item.required, measuredValue: null, instrument: '', rawReading: null, note: ''
    }))
    standardLoadState.value = 'loaded'
  } catch (e) {
    const status = (e as { response?: { status?: number } }).response?.status
    if (status === 404) {
      inspectionStandard.value = null
      standardLoadState.value = 'none'
      // 新记录已确认没有适用标准；历史记录保留原检验项目作为证据。
      if (inspectionForm.id === 0) inspectionItems.value = []
    } else {
      standardLoadState.value = 'error'
      standardLoadError.value = errorMessage(e, tr('quality.standardLoadFailed'))
    }
  }
}
function onProcessUnitChange() {
  inspectionStandard.value = null
  if (inspectionForm.id === 0) inspectionItems.value = []
  void loadStandard()
}
async function saveInspection() {
  if (inspectionForm.areaId == null) { dialogError.value = tr('quality.noAreas'); return }
  if (!inspectionForm.result) { dialogError.value = tr('quality.resultRequired'); return }
  if (inspectionForm.result === 'Passed') {
    if (standardLoadState.value === 'loading') { dialogError.value = tr('quality.standardLoadingWait'); return }
    if (standardLoadState.value === 'error') { dialogError.value = tr('quality.standardLoadFailedCannotPass'); return }
    if (missingRequiredItems.value.length) {
      dialogError.value = tr('quality.requiredItemsMissing', [missingRequiredItems.value.join('、')]); return
    }
  }
  if (inspectionForm.result !== 'Passed' && inspectionForm.defectCodeId == null) { dialogError.value = tr('quality.defectRequired'); return }
  if (scanAttempted.value && scanStatus.value === 'None' && !manualConfirmed.value) { dialogError.value = tr('quality.scanNone'); return }
  if (inspectionForm.id && !inspectionForm.amendmentReason.trim()) { dialogError.value = tr('quality.reasonRequired'); return }
  const nextTs = inspectionForm.tsDate?.getTime() ?? null
  const keyChanged = !!(inspectionForm.id && originalKey.value && (
    inspectionForm.sn.trim() !== originalKey.value.sn || inspectionForm.result !== originalKey.value.result
    || inspectionForm.areaId !== originalKey.value.areaId || nextTs !== originalKey.value.ts))
  if (keyChanged) {
    try { await ElMessageBox.confirm(tr('quality.confirmKeyChange'), tr('quality.editInspection'), { type: 'warning' }) }
    catch { return }
  }
  saving.value = true; dialogError.value = ''; versionConflict.value = false
  try {
    const input: QualityInspectionInput = {
      sn: inspectionForm.sn.trim(), batchNo: inspectionForm.batchNo.trim(), product: inspectionForm.product.trim(),
      areaId: inspectionForm.areaId, deviceId: inspectionForm.deviceId, tagId: inspectionForm.tagId,
      result: inspectionForm.result, defectCodeId: inspectionForm.defectCodeId,
      inspector: inspectionForm.inspector.trim(), instrument: inspectionForm.instrument.trim(),
      ts: nextTs, note: inspectionForm.note.trim(),
      productId: inspectionForm.productId, processUnitId: inspectionForm.processUnitId,
      standardId: inspectionStandard.value?.id ?? null, standardVersion: inspectionStandard.value?.version ?? null,
      matchSource: inspectionForm.matchSource, snBindingId: inspectionForm.snBindingId,
      items: inspectionItems.value.map(item => ({
        standardItemId: item.standardItemId, name: item.name, unit: item.unit, nominal: item.nominal,
        lowerTolerance: item.lowerTolerance, upperTolerance: item.upperTolerance,
        measuredValue: item.measuredValue, instrument: item.instrument.trim(), rawReading: item.rawReading,
        note: item.note, seq: item.seq
      })),
      amendmentReason: inspectionForm.id ? inspectionForm.amendmentReason.trim() : undefined
    }
    if (inspectionForm.id) {
      input.expectedVersion = inspectionForm.version
      await qualityApi.updateInspection(inspectionForm.id, input)
    } else {
      await qualityApi.createInspection(input)
      const now = Date.now()
      if (recordRange.value?.[1] && recordRange.value[1].getTime() < now) {
        recordRange.value = [recordRange.value[0], new Date(now + 60_000)]
      }
    }
    inspectionDialog.value = false
    await Promise.all([loadRecords(), loadSummary()])
    ElMessage.success(tr('quality.saved'))
  } catch (e) {
    const status = (e as { response?: { status?: number } }).response?.status
    if (status === 409) versionConflict.value = true
    else dialogError.value = errorMessage(e, tr('quality.saveFailed'))
  } finally { saving.value = false }
}
async function removeInspection(row: QualityInspection) {
  recordError.value = ''
  try {
    const { value } = await ElMessageBox.prompt(tr('quality.confirmDeleteInspection', [row.sn || row.id]), tr('quality.delete'),
      { inputPlaceholder: tr('quality.deleteReason'), inputValidator: (text: string) => !!text?.trim() || tr('quality.reasonRequired'), type: 'warning' })
    await qualityApi.removeInspection(row.id, String(value).trim(), row.version)
    await Promise.all([loadRecords(), loadSummary()])
    ElMessage.success(tr('quality.deleted'))
  } catch (e) {
    if (e === 'cancel' || e === 'close') return
    recordError.value = errorMessage(e, tr('quality.deleteFailed'))
  }
}
function openTrend(row: QualityInspection) {
  if (!row.tagId) return
  void router.push({ path: '/trends', query: { tagId: String(row.tagId), from: String(row.ts - 10 * 60_000), to: String(row.ts + 10 * 60_000) } })
}
function openItemTrend(row: { tagId: number | null }) {
  if (!row.tagId) return
  const ts = inspectionForm.tsDate?.getTime() ?? Date.now()
  void router.push({ path: '/trends', query: { tagId: String(row.tagId), from: String(ts - 10 * 60_000), to: String(ts + 10 * 60_000) } })
}
function openItemSpc(row: { tagId: number | null }) {
  if (!row.tagId) return
  void router.push({ path: '/spc', query: { tagId: String(row.tagId) } })
}

async function openDisposition(row: QualityInspection) {
  dispositionRow.value = row
  disposition.value = null
  dispositionError.value = ''
  dispositionForm.owner = auth.user?.displayName || auth.user?.userName || ''
  dispositionForm.basis = ''
  dispositionForm.dueDate = null
  dispositionForm.method = 'Rework'
  dispositionForm.closeNote = ''
  dispositionDialog.value = true
  if (row.dispositionId) {
    try { disposition.value = await qualityApi.disposition(row.dispositionId) }
    catch (e) { dispositionError.value = errorMessage(e, tr('quality.loadFailed')) }
  }
}
async function openDispositionRecord() {
  if (!dispositionRow.value) return
  if (!dispositionForm.owner.trim() || !dispositionForm.basis.trim()) { dispositionError.value = tr('quality.dispositionRequired'); return }
  dispositionSaving.value = true; dispositionError.value = ''
  try {
    disposition.value = await qualityApi.openDisposition(dispositionRow.value.id, {
      owner: dispositionForm.owner.trim(), basis: dispositionForm.basis.trim(),
      dueTs: dispositionForm.dueDate?.getTime() ?? null
    })
    await loadRecords()
  } catch (e) { dispositionError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { dispositionSaving.value = false }
}
async function decideDisposition() {
  if (!disposition.value) return
  if (!dispositionForm.owner.trim() || !dispositionForm.basis.trim()) { dispositionError.value = tr('quality.dispositionRequired'); return }
  dispositionSaving.value = true; dispositionError.value = ''
  try {
    disposition.value = await qualityApi.decideDisposition(disposition.value.id, {
      method: dispositionForm.method, owner: dispositionForm.owner.trim(), basis: dispositionForm.basis.trim(),
      dueTs: dispositionForm.dueDate?.getTime() ?? null
    })
    await Promise.all([loadRecords(), loadSummary()])
    if (disposition.value.status === 'Closed') ElMessage.success(tr('quality.dispositionClosedMessage'))
  } catch (e) { dispositionError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { dispositionSaving.value = false }
}
function openRecheck() {
  if (!disposition.value) return
  recheckForm.result = ''; recheckForm.defectCodeId = null; recheckForm.inspector = auth.user?.displayName || ''
  recheckForm.instrument = dispositionRow.value?.instrument ?? ''
  recheckForm.tsDate = new Date(); recheckForm.note = ''; recheckError.value = ''
  recheckItems.value = (dispositionRow.value?.items ?? []).map(item => ({
    standardItemId: item.standardItemId, seq: item.seq, name: item.name, unit: item.unit,
    nominal: item.nominal, lowerTolerance: item.lowerTolerance, upperTolerance: item.upperTolerance,
    required: item.required, measuredValue: null, instrument: recheckForm.instrument, rawReading: null, note: ''
  }))
  recheckDialog.value = true
}
async function saveRecheck() {
  if (!disposition.value) return
  if (!recheckForm.result) { recheckError.value = tr('quality.resultRequired'); return }
  if (recheckForm.result === 'Passed') {
    const missing = recheckItems.value.filter(item => item.required && item.measuredValue == null).map(item => item.name)
    if (missing.length) { recheckError.value = tr('quality.requiredItemsMissing', [missing.join('、')]); return }
  }
  if (recheckForm.result !== 'Passed' && recheckForm.defectCodeId == null) { recheckError.value = tr('quality.defectRequired'); return }
  recheckSaving.value = true; recheckError.value = ''
  try {
    disposition.value = await qualityApi.recheckDisposition(disposition.value.id, {
      result: recheckForm.result, defectCodeId: recheckForm.defectCodeId,
      inspector: recheckForm.inspector.trim(), instrument: recheckForm.instrument.trim(),
      ts: recheckForm.tsDate?.getTime() ?? null,
      note: recheckForm.note.trim(),
      items: recheckItems.value.map(item => ({
        standardItemId: item.standardItemId, measuredValue: item.measuredValue,
        instrument: item.instrument.trim(), rawReading: item.rawReading, note: item.note, seq: item.seq
      }))
    })
    recheckDialog.value = false
    await Promise.all([loadRecords(), loadSummary()])
    ElMessage.success(tr('quality.recheckSaved'))
  } catch (e) { recheckError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { recheckSaving.value = false }
}
async function closeDisposition() {
  if (!disposition.value) return
  dispositionSaving.value = true; dispositionError.value = ''
  try {
    disposition.value = await qualityApi.closeDisposition(disposition.value.id, dispositionForm.closeNote.trim())
    await Promise.all([loadRecords(), loadSummary()])
    ElMessage.success(tr('quality.dispositionClosedMessage'))
  } catch (e) { dispositionError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { dispositionSaving.value = false }
}

function openDefectCode(row?: QualityDefectCode) {
  defectForm.id = row?.id ?? 0; defectForm.code = row?.code ?? ''; defectForm.name = row?.name ?? ''
  defectForm.category = row?.category ?? ''; defectForm.description = row?.description ?? ''
  defectForm.enabled = row?.enabled ?? true
  dialogError.value = ''; defectDialog.value = true
}
async function saveDefectCode() {
  saving.value = true; dialogError.value = ''
  try {
    const input: QualityDefectCodeInput = {
      code: defectForm.code.trim(), name: defectForm.name.trim(), category: defectForm.category.trim(),
      description: defectForm.description.trim(), enabled: defectForm.enabled
    }
    if (defectForm.id) await qualityApi.updateDefectCode(defectForm.id, input)
    else await qualityApi.createDefectCode(input)
    defectDialog.value = false
    await loadDefectCodes()
    ElMessage.success(tr('quality.saved'))
  } catch (e) { dialogError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { saving.value = false }
}
async function removeDefectCode(row: QualityDefectCode) {
  defectError.value = ''
  try { await qualityApi.removeDefectCode(row.id); await loadDefectCodes(); ElMessage.success(tr('quality.deleted')) }
  catch (e) { defectError.value = errorMessage(e, tr('quality.deleteFailed')) }
}

async function loadStandards() {
  standardLoading.value = true
  try {
    standards.value = await qualityApi.standards({
      productId: standardFilterProductId.value ?? undefined,
      processUnitId: standardFilterUnitId.value ?? undefined,
      status: standardFilterStatus.value || undefined
    })
    standardError.value = ''
  } catch (e) { standardError.value = errorMessage(e, tr('quality.loadFailed')) }
  finally { standardLoading.value = false }
}
function openStandard(row?: QualityStandard) {
  standardRow.value = row ?? null
  standardForm.id = row?.id ?? 0
  standardForm.name = row?.name ?? ''
  standardForm.productId = row?.productId ?? null
  standardForm.processUnitId = row?.processUnitId ?? null
  standardForm.description = row?.description ?? ''
  standardForm.revision = row?.revision ?? 0
  standardForm.items = (row?.items ?? []).map(item => ({
    id: item.id, seq: item.seq, name: item.name, unit: item.unit, nominal: item.nominal,
    lowerTolerance: item.lowerTolerance, upperTolerance: item.upperTolerance,
    required: item.required, method: item.method ?? '', tagId: item.tagId, description: item.description ?? ''
  }))
  if (!standardForm.items.length) addStandardItem()
  standardError.value = ''; standardDialog.value = true
}
function onStandardProductChange() {
  if (standardForm.processUnitId && !standardUnitOptions.value.some(unit => unit.id === standardForm.processUnitId)) standardForm.processUnitId = null
}
function addStandardItem() {
  standardForm.items.push({
    id: null, seq: standardForm.items.length + 1, name: '', unit: '', nominal: null,
    lowerTolerance: null, upperTolerance: null, required: true, method: '', tagId: null, description: ''
  })
}
async function saveStandard() {
  if (!standardForm.name.trim() || !standardForm.productId || !standardForm.processUnitId) {
    standardError.value = tr('quality.standardSelectProductUnit'); return
  }
  standardSaving.value = true; standardError.value = ''
  try {
    const input = {
      name: standardForm.name.trim(), productId: standardForm.productId, processUnitId: standardForm.processUnitId,
      description: standardForm.description.trim(), revision: standardForm.id ? standardForm.revision : null,
      items: standardForm.items.map((item, index) => ({ ...item, seq: index + 1 }))
    }
    if (standardForm.id) await qualityApi.updateStandard(standardForm.id, input)
    else await qualityApi.createStandard(input)
    standardDialog.value = false
    await loadStandards()
    ElMessage.success(tr('quality.standardSaved'))
  } catch (e) { standardError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { standardSaving.value = false }
}
async function publishStandard(row: QualityStandard) {
  try { await qualityApi.publishStandard(row.id); await loadStandards(); ElMessage.success(tr('quality.standardPublished')) }
  catch (e) { standardError.value = errorMessage(e, tr('quality.saveFailed')) }
}
async function retireStandard(row: QualityStandard) {
  try { await qualityApi.retireStandard(row.id); await loadStandards(); ElMessage.success(tr('quality.standardRetiredMessage')) }
  catch (e) { standardError.value = errorMessage(e, tr('quality.saveFailed')) }
}

async function loadBindings() {
  bindingLoading.value = true
  try {
    bindings.value = await qualityApi.snBindings({
      search: bindingSearch.value.trim() || undefined,
      areaId: bindingAreaId.value ?? undefined,
      active: bindingActiveOnly.value || undefined
    })
    bindingError.value = ''
  } catch (e) { bindingError.value = errorMessage(e, tr('quality.loadFailed')) }
  finally { bindingLoading.value = false }
}
function openBinding(row?: QualitySnBinding) {
  bindingRow.value = row ?? null
  bindingForm.id = row?.id ?? 0
  bindingForm.sn = row?.sn ?? ''
  bindingForm.batchNo = row?.batchNo ?? ''
  bindingForm.product = row?.product ?? ''
  bindingForm.productId = row?.productId ?? null
  bindingForm.areaId = row?.areaId ?? controlAreas.value[0]?.id ?? null
  bindingForm.deviceId = row?.deviceId ?? null
  bindingForm.processUnitId = row?.processUnitId ?? null
  bindingForm.active = row?.active ?? true
  bindingForm.source = row?.source ?? 'Manual'
  bindingError.value = ''; bindingDialog.value = true
}
async function saveBinding() {
  if (!bindingForm.sn.trim() || !bindingForm.areaId) { bindingError.value = tr('quality.sn'); return }
  bindingSaving.value = true; bindingError.value = ''
  try {
    const input: QualitySnBindingInput = {
      sn: bindingForm.sn.trim(), batchNo: bindingForm.batchNo.trim(), product: bindingForm.product.trim(),
      productId: bindingForm.productId, areaId: bindingForm.areaId, deviceId: bindingForm.deviceId,
      processUnitId: bindingForm.processUnitId, active: bindingForm.active, source: bindingForm.source
    }
    if (bindingForm.id) await qualityApi.updateSnBinding(bindingForm.id, input)
    else await qualityApi.createSnBinding(input)
    bindingDialog.value = false
    await loadBindings()
    ElMessage.success(tr('quality.saved'))
  } catch (e) { bindingError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { bindingSaving.value = false }
}
async function removeBinding(row: QualitySnBinding) {
  try {
    await ElMessageBox.confirm(tr('quality.confirmDeleteBinding', [row.sn]), tr('quality.delete'), { type: 'warning' })
    await qualityApi.removeSnBinding(row.id)
    await loadBindings()
    ElMessage.success(tr('quality.deleted'))
  } catch (e) { if (e !== 'cancel' && e !== 'close') bindingError.value = errorMessage(e, tr('quality.deleteFailed')) }
}
async function submitImport() {
  if (!importCsv.value.trim()) { bindingError.value = tr('quality.importNoData'); return }
  importing.value = true; bindingError.value = ''; importResult.value = ''
  try {
    const result = await qualityApi.importSnBindings(importCsv.value)
    importResult.value = tr('quality.importResult', [result.imported, result.updated, result.skipped])
    importCsv.value = ''
    await loadBindings()
  } catch (e) { bindingError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { importing.value = false }
}

function refreshActive() {
  if (tab.value === 'records') void loadRecords()
  else if (tab.value === 'dashboard') void loadSummary()
  else if (tab.value === 'standards') void loadStandards()
  else if (tab.value === 'bindings') void loadBindings()
  else void loadDefectCodes()
}
function resize() { trendChart?.resize(); paretoChart?.resize() }
let disposeTheme: (() => void) | undefined
onMounted(async () => {
  if (route.query.tab === 'records') tab.value = 'records'
  if (typeof route.query.sn === 'string') recordSearch.value = route.query.sn
  await loadCatalogs()
  await Promise.all([loadDefectCodes(), loadRecords(), loadSummary(), loadStandards(), loadBindings()])
  window.addEventListener('resize', resize)
  disposeTheme = onThemeChanged(() => renderSummary())
})
onUnmounted(() => {
  disposeTheme?.()
  window.removeEventListener('resize', resize)
  trendChart?.dispose(); paretoChart?.dispose()
  trendChart = null; paretoChart = null
})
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
.pager { margin-top: 10px; justify-content: flex-end; }
.link { color: var(--el-color-primary); text-decoration: none; }
.tag-gap { margin-left: 4px; }
.revised { margin-left: 4px; }
.candidate-box { margin: 8px 0; }
.standard-box { border-top: 1px solid var(--el-border-color); margin-top: 8px; padding-top: 4px; }
.form-block { margin-top: 12px; }
.timeline-box { margin-top: 16px; }
.trace-event-head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.trace-items { margin-top: 4px; line-height: 20px; }
.diff-row { line-height: 20px; }
.add-item { margin-top: 8px; }
</style>
