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
          <QualityDashboardPanel
            ref="dashboardRef"
            v-model:days="dashboardDays"
            v-model:area-id="dashboardAreaId"
            v-model:product-id="dashboardProductId"
            v-model:batch-no="dashboardBatchNo"
            v-model:device-id="dashboardDeviceId"
            :areas="areas"
            :products="products"
            :devices="devices"
            :exporting="exporting"
            :export-error="dashboardExportError"
            @export="exportCurrent"
            @drill-defect="drillDefect"
            @drill-day="drillDay"
            @drill-device="drillDevice"
            @drill-process-unit="drillProcessUnit"
            @open-pending="openPendingRecords"
            @open-overdue="openOverdueRecords"
          />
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
import { computed, nextTick, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { qualityApi } from '../api'
import { downloadExport } from '../api/exports'
import { errorMessage } from '../api/http'
import { can } from '../access/policies'
import { tr } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { formatTime, levelLabel, levelType } from '../utils'
import type {
  QualityDefectCode, QualityDefectCodeInput, QualityDisposition, QualityInspection,
  QualityInspectionInput, QualityResult, QualityRevision, QualityStandard, Tag
} from '../types'
import {
  actionLabel,
  candidateKey,
  diffRows as mapRevisionDiffRows,
  dispositionActionLabel,
  dispositionLabel,
  dispositionLabels,
  dispositionOptions,
  dispositionType,
  isRevised,
  itemPassed,
  resultLabel,
  resultLabels,
  resultOptions,
  resultType,
  revisionCorrupt,
  standardStatusLabel,
  standardStatusLabels,
  standardStatusType,
  standardStatuses,
  traceKindLabel,
  traceResultLabel,
  traceResultType,
  traceStatusLabel
} from './quality/quality.mapper'
import QualityDashboardPanel from './quality/QualityDashboardPanel.vue'
import { useQualityBindings } from './quality/useQualityBindings'
import { useQualityRecords } from './quality/useQualityRecords'
import { useQualitySnLookup } from './quality/useQualitySnLookup'
import { useQualityStandards } from './quality/useQualityStandards'

const auth = useAuthStore()
const router = useRouter()
const route = useRoute()
const tab = ref('records')
const {
  areas,
  devices,
  tags,
  products,
  units,
  defectCodes,
  records,
  recordLoading,
  defectLoading,
  recordError,
  defectError,
  catalogError,
  recordSearch,
  recordResult,
  recordDefectCodeId,
  recordAreaId,
  recordProductId,
  recordBatchNo,
  recordDeviceId,
  recordProcessUnitId,
  recordDispositionStatus,
  recordDispositionOpen,
  recordDispositionOverdue,
  recordAllTime,
  recordRange,
  recordPage,
  recordPageSize,
  recordTotal,
  includeDeleted,
  defectEnabledOnly,
  loadCatalogs,
  loadDefectCodes,
  loadRecords,
  queryRecords,
  onRecordStatusChange,
  onRecordRangeChange,
  clearOpenFilter,
  clearOverdueFilter,
  clearAllTimeFilter
} = useQualityRecords()
const saving = ref(false)
const dialogError = ref('')
const exporting = ref('')

const dashboardDays = ref(7), dashboardAreaId = ref<number | null>(null)
const dashboardProductId = ref<number | null>(null), dashboardBatchNo = ref(''), dashboardDeviceId = ref<number | null>(null)

const dashboardRef = ref<{ loadSummary: () => Promise<void>; renderSummary: () => void } | null>(null)
const dashboardExportError = ref('')
function refreshSummary(): Promise<void> {
  return dashboardRef.value?.loadSummary() ?? Promise.resolve()
}

const canConfigureAny = computed(() => can(auth.user, 'Configure'))
const canControlAny = computed(() => can(auth.user, 'Control'))
const controlAreas = computed(() => areas.value.filter(area => can(auth.user, 'Control', area.id)))
const canConfigureArea = (areaId: number) => can(auth.user, 'Configure', areaId)
const {
  standards,
  standardLoading,
  standardSaving,
  standardError,
  standardDialog,
  standardFilterProductId,
  standardFilterUnitId,
  standardFilterStatus,
  standardForm,
  standardUnitOptions,
  loadStandards,
  openStandard,
  onStandardProductChange,
  addStandardItem,
  saveStandard,
  publishStandard,
  retireStandard
} = useQualityStandards(products, units)
const {
  bindings,
  bindingLoading,
  bindingSaving,
  importing,
  bindingError,
  bindingDialog,
  bindingSearch,
  bindingAreaId,
  bindingActiveOnly,
  importVisible,
  importCsv,
  importResult,
  bindingForm,
  loadBindings,
  openBinding,
  saveBinding,
  removeBinding,
  submitImport
} = useQualityBindings({ defaultAreaId: () => controlAreas.value[0]?.id ?? null })

const inspectionDialog = ref(false), defectDialog = ref(false), revisionDialog = ref(false)
const dispositionDialog = ref(false), recheckDialog = ref(false)
const revisions = ref<QualityRevision[]>([])
const revisionLoading = ref(false), revisionError = ref('')
const disposition = ref<QualityDisposition | null>(null)
const dispositionRow = ref<QualityInspection | null>(null)
const dispositionError = ref(''), dispositionSaving = ref(false)
const recheckError = ref(''), recheckSaving = ref(false)
const versionConflict = ref(false)

const inspectionForm = reactive({
  id: 0, sn: '', batchNo: '', product: '', tsDate: new Date() as Date | null,
  areaId: null as number | null, deviceId: null as number | null, tagId: null as number | null,
  productId: null as number | null, processUnitId: null as number | null,
  result: '' as QualityResult | '', defectCodeId: null as number | null,
  inspector: '', instrument: '', note: '', amendmentReason: '', version: 0,
  matchSource: 'Manual' as QualityInspection['matchSource'], snBindingId: null as number | null
})
const {
  scanValue,
  scanStatus,
  scanCandidates,
  selectedCandidateId,
  scanAttempted,
  manualConfirmed,
  scanStatusText,
  contextOpen,
  contextLoading,
  contextError,
  context,
  openContext,
  openContextTrend,
  traceOpen,
  traceLoading,
  traceError,
  trace,
  openTrace,
  lookupSn,
  chooseCandidate
} = useQualitySnLookup({
  inspectionForm,
  loadStandard,
  setDialogError: message => { dialogError.value = message }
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

const inspectionAreaOptions = computed(() => areas.value.filter(area =>
  can(auth.user, 'Control', area.id) || (inspectionForm.id > 0 && can(auth.user, 'Configure', area.id))))
const inspectionDeviceOptions = computed(() => devices.value.filter(device =>
  !inspectionForm.areaId || device.areaId === inspectionForm.areaId))
const inspectionUnitOptions = computed(() => units.value.filter(unit =>
  !inspectionForm.areaId || unit.areaId === inspectionForm.areaId))
const inspectionTagOptions = computed(() => tags.value.filter(tag =>
  !inspectionForm.areaId || tagAreaId(tag) === inspectionForm.areaId))

function areaName(id: number): string { return areas.value.find(area => area.id === id)?.name ?? `#${id}` }
function deviceName(id: number | null): string { return id ? devices.value.find(item => item.id === id)?.name ?? `#${id}` : '-' }
function unitName(id: number | null): string { return id ? units.value.find(item => item.id === id)?.name ?? `#${id}` : '-' }
function diffRows(row: QualityRevision) { return mapRevisionDiffRows(row, areaName) }
function tagAreaId(tag: Tag): number | null {
  if (tag.areaId != null) return tag.areaId
  if (tag.deviceId != null) return devices.value.find(device => device.id === tag.deviceId)?.areaId ?? null
  return null
}
async function openRevisions(row: QualityInspection) {
  revisionDialog.value = true; revisionLoading.value = true; revisionError.value = ''
  try { revisions.value = await qualityApi.revisions(row.id) }
  catch (e) { revisions.value = []; revisionError.value = errorMessage(e, tr('quality.loadFailed')) }
  finally { revisionLoading.value = false }
}
async function exportCurrent(scope: 'records' | 'dashboard', format: 'xlsx' | 'pdf') {
  const key = format === 'pdf' ? `${scope}-pdf` : scope
  if (exporting.value) return
  exporting.value = key
  const targetError = scope === 'records' ? recordError : dashboardExportError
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
      const to = Date.now()
      params.to = to
      params.from = to - dashboardDays.value * 24 * 3600_000
      params.areaId = dashboardAreaId.value ?? undefined
      params.productId = dashboardProductId.value ?? undefined
      params.batchNo = dashboardBatchNo.value.trim() || undefined
      params.deviceId = dashboardDeviceId.value ?? undefined
    }
    const url = qualityApi.exportUrl(params)
    const token = auth.token
    await downloadExport(url, `quality.${format}`, token)
  } catch (e) {
    targetError.value = errorMessage(e, tr('quality.loadFailed'))
  } finally { exporting.value = '' }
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
  const to = Date.now()
  const from = to - dashboardDays.value * 24 * 3600_000
  recordRange.value = [new Date(from), new Date(to)]
}
function drillDefect(defectCodeId: number) {
  applyDashboardToRecords()
  recordDefectCodeId.value = defectCodeId
  recordDispositionStatus.value = ''
  tab.value = 'records'
  queryRecords()
}
function drillDay(start: number, end: number) {
  applyDashboardToRecords()
  recordRange.value = [new Date(start), new Date(end)]
  recordDispositionStatus.value = ''
  tab.value = 'records'
  queryRecords()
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
  if (value === 'dashboard') void nextTick().then(() => dashboardRef.value?.renderSummary())
  else if (value === 'defectCodes') void loadDefectCodes()
  else if (value === 'standards') void loadStandards()
  else if (value === 'bindings') void loadBindings()
})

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
    await Promise.all([loadRecords(), refreshSummary()])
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
    await Promise.all([loadRecords(), refreshSummary()])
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
    await Promise.all([loadRecords(), refreshSummary()])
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
    await Promise.all([loadRecords(), refreshSummary()])
    ElMessage.success(tr('quality.recheckSaved'))
  } catch (e) { recheckError.value = errorMessage(e, tr('quality.saveFailed')) }
  finally { recheckSaving.value = false }
}
async function closeDisposition() {
  if (!disposition.value) return
  dispositionSaving.value = true; dispositionError.value = ''
  try {
    disposition.value = await qualityApi.closeDisposition(disposition.value.id, dispositionForm.closeNote.trim())
    await Promise.all([loadRecords(), refreshSummary()])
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

function refreshActive() {
  if (tab.value === 'records') void loadRecords()
  else if (tab.value === 'dashboard') void dashboardRef.value?.loadSummary()
  else if (tab.value === 'standards') void loadStandards()
  else if (tab.value === 'bindings') void loadBindings()
  else void loadDefectCodes()
}
onMounted(async () => {
  if (route.query.tab === 'records') tab.value = 'records'
  if (typeof route.query.sn === 'string') recordSearch.value = route.query.sn
  await loadCatalogs()
  await Promise.all([loadDefectCodes(), loadRecords(), loadStandards(), loadBindings()])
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
