<template>
  <div class="page page--form traceability-page">
    <div class="trace-heading"><h2>{{ $t('traceability.title') }}</h2>
      <el-tooltip :content="$t('traceability.refresh')"><el-button :icon="Refresh" :loading="metaLoading" :aria-label="$t('traceability.refresh')" @click="loadMeta" /></el-tooltip>
    </div>
    <el-alert v-if="metaError" :title="metaError" type="error" :closable="false" show-icon />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon />
    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('traceability.deviceRecords')" name="records">
        <p class="tiny muted trace-page-hint" data-test="trace-records-hint">{{ $t('traceability.recordsHint') }}</p>
        <div v-if="canControl" class="trace-actions">
          <el-button :icon="Plus" plain type="primary" data-test="trace-add-manual" @click="openManual">{{ $t('traceability.addManual') }}</el-button>
        </div>
        <form class="toolbar trace-filters" @submit.prevent="query(1)">
          <el-input v-model="snQuery" clearable maxlength="200" :prefix-icon="Search" :placeholder="$t('traceability.snQuery')" :aria-label="$t('traceability.snQuery')" data-test="trace-sn-query" />
          <el-input v-model="cycleNoQuery" clearable maxlength="100" :placeholder="$t('traceability.cycleNo')" :aria-label="$t('traceability.cycleNo')" data-test="trace-cycle-query" />
          <el-select v-model="queryJobId" clearable filterable :placeholder="$t('traceability.allJobs')" :aria-label="$t('traceability.allJobs')" data-test="trace-job-filter">
            <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
          </el-select>
          <el-select v-model="queryOutcome" :aria-label="$t('ux.trace.result')" data-test="trace-outcome-filter">
            <el-option value="" :label="$t('ux.trace.allOutcomes')" />
            <el-option v-for="outcome in outcomes" :key="outcome" :value="outcome" :label="outcomeLabel(outcome)" />
          </el-select>
          <el-date-picker v-model="range" type="datetimerange" :start-placeholder="$t('traceability.from')" :end-placeholder="$t('traceability.to')" :aria-label="$t('common.timeRange')" data-test="trace-range" />
          <el-checkbox v-model="repeatedOnly" data-test="trace-repeated-filter">{{ $t('traceability.repeatedOnly') }}</el-checkbox>
          <el-button native-type="submit" type="primary" :icon="Search" :loading="queryLoading" data-test="trace-query">{{ $t('traceability.query') }}</el-button>
        </form>
        <el-alert v-if="pendingConditions" :title="$t('traceQueryReview.conditionsChanged')" type="warning" :closable="false" show-icon data-test="trace-pending-conditions" />
        <el-alert v-if="queryError" :title="queryError" type="error" :closable="false" show-icon data-test="trace-query-error">
          <p v-if="displayedQuery" class="trace-error-context">{{ $t('traceQueryReview.failedKeepsPrevious') }}</p>
        </el-alert>
        <p v-if="displayedQuery" class="trace-result-context" role="status" data-test="trace-result-context">{{ resultContext }}</p>
        <el-alert v-if="diagnosis" :title="diagnosisTitle" :type="diagnosisTone" :closable="false" show-icon class="trace-diagnosis" data-test="trace-diagnosis">
          <p class="tiny">{{ diagnosis.reason }}</p>
          <ul v-if="diagnosis.facts?.length" class="trace-diagnosis-facts" data-test="trace-diagnosis-facts">
            <li v-for="(fact, index) in diagnosis.facts" :key="`${fact.kind}:${fact.ts}:${index}`">
              <el-tag size="small" :type="diagnosisFactType(fact)">{{ diagnosisFactLabel(fact) }}</el-tag>
              <span>{{ fact.jobName || $t('traceability.unknownStation') }} · {{ formatTime(fact.ts) }}</span>
              <span v-if="fact.detail" class="tiny muted">{{ fact.detail }}</span>
            </li>
          </ul>
          <p v-if="diagnosis.lastEventTitle" class="tiny muted">{{ $t('traceability.lastEvent') }}：{{ diagnosis.lastEventTitle }} · {{ diagnosis.lastEventTs ? formatTime(diagnosis.lastEventTs) : '-' }}<span v-if="diagnosis.lastEventDetail"> · {{ diagnosis.lastEventDetail }}</span></p>
          <p v-if="diagnosis.suggestedSignal" class="tiny">{{ $t('traceability.suggestedSignal') }}：{{ diagnosis.suggestedSignal }}</p>
          <p v-if="diagnosis.suggestedArea" class="tiny muted">{{ diagnosis.suggestedArea }}</p>
          <p v-if="diagnosis.state === 'NoScanReceived' || diagnosis.state === 'UnableToDetermine' || diagnosis.state === 'HistoryOnly' || diagnosis.state === 'ScanWithoutCapture'" class="tiny muted">{{ $t('traceability.scanScopeHint') }}</p>
        </el-alert>
        <el-table
          :data="records" v-loading="queryLoading" row-key="id" data-test="trace-records"
          :empty-text="queryError || (displayedQuery ? (displayedQuery.conditions.sn ? $t('designReview2.traceSnNotFound', [displayedQuery.conditions.sn]) : $t('traceability.empty')) : $t('traceQueryReview.notQueried'))">
          <el-table-column type="expand"><template #default="{ row }">
            <el-table :data="row.values" class="trace-values" size="small">
              <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
              <el-table-column prop="value" :label="$t('traceability.value')" min-width="120" show-overflow-tooltip />
              <el-table-column prop="unit" :label="$t('traceability.unit')" min-width="80" show-overflow-tooltip />
              <el-table-column :label="$t('ux.trace.result')" min-width="110" show-overflow-tooltip><template #default="{ row: value }"><el-tag v-if="value.outcome" :type="outcomeType(value.outcome)">{{ outcomeLabel(value.outcome) }}</el-tag><span v-else>-</span></template></el-table-column>
              <el-table-column :label="$t('traceability.sampledAt')" min-width="150" show-overflow-tooltip><template #default="{ row: value }">{{ value.ts ? formatTime(value.ts) : '-' }}</template></el-table-column>
              <el-table-column :label="$t('traceability.quality')" width="100" show-overflow-tooltip><template #default="{ row: value }">{{ value.quality ?? '-' }}</template></el-table-column>
            </el-table>
          </template></el-table-column>
          <el-table-column prop="sn" label="SN" min-width="210" show-overflow-tooltip>
            <template #default="{ row }">
              <el-button link type="primary" class="trace-sn-link" data-test="trace-sn-history" @click="openHistory(row.sn)">{{ row.sn }}</el-button>
              <el-tag v-if="(row.occurrenceCount ?? 1) > 1" size="small" type="warning" class="trace-occurrence">{{ $t('traceability.occurrence', [row.occurrenceCount]) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('traceability.cycleNo')" width="140" show-overflow-tooltip><template #default="{ row }">{{ row.cycleNo || '-' }}</template></el-table-column>
          <el-table-column :label="$t('traceability.rawSn')" min-width="160" show-overflow-tooltip>
            <template #default="{ row }">
              <span>{{ row.rawSn || row.sn }}</span>
              <span v-if="row.snPath" class="tiny muted"> · {{ row.snPath }}</span>
            </template>
          </el-table-column>
          <el-table-column prop="jobName" :label="$t('traceability.job')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('traceability.runKind')" width="110" show-overflow-tooltip>
            <template #default="{ row }"><el-tag v-if="row.runKind && row.runKind !== 'Normal'" size="small" type="warning">{{ runKindLabel(row.runKind) }}</el-tag><span v-else>-</span></template>
          </el-table-column>
          <el-table-column :label="$t('ux.trace.result')" width="120" show-overflow-tooltip><template #default="{ row }"><el-tag :type="outcomeType(row.outcome)" :data-test="'trace-outcome-' + row.id">{{ outcomeLabel(row.outcome) }}</el-tag></template></el-table-column>
          <el-table-column :label="$t('traceability.time')" min-width="170" show-overflow-tooltip><template #default="{ row }"><div>{{ formatTime(Date.parse(row.capturedAt)) }}</div><span class="tiny muted">{{ $t('ux.trace.saved') }}</span></template></el-table-column>
          <el-table-column :label="$t('traceability.sampledAt')" min-width="170" show-overflow-tooltip><template #default="{ row }">{{ row.sampledAt ? formatTime(row.sampledAt) : '-' }}</template></el-table-column>
          <el-table-column :label="$t('traceability.jobRevision')" width="120" show-overflow-tooltip>
            <template #default="{ row }">
              <el-button v-if="row.jobRevision && canConfigure" link type="primary" data-test="trace-view-version" @click="openVersion(row.jobId, row.jobRevision)">{{ 'r' + row.jobRevision }}</el-button>
              <span v-else>{{ row.jobRevision ? 'r' + row.jobRevision : '-' }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('traceability.snSource')" width="120" show-overflow-tooltip><template #default="{ row }">{{ row.snSource ? sourceLabel(row.snSource) : '-' }}</template></el-table-column>
          <el-table-column :label="$t('traceability.ack')" width="140" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag :class="{ 'tag-quiet': row.acknowledged }" :type="row.acknowledged ? undefined : 'warning'">{{ $t(row.acknowledged ? 'traceability.acknowledged' : 'traceability.awaitingReply') }}</el-tag>
            </template>
          </el-table-column>
        </el-table>
        <p class="tiny muted" data-test="trace-outcome-hint">{{ $t('ux.trace.historyHint') }}</p>
        <el-pagination :current-page="page" :page-size="50" :total="total" :disabled="queryLoading || pendingConditions || !displayedQuery" layout="prev, pager, next, total" data-test="trace-pagination" @current-change="changePage" />
      </el-tab-pane>
      <el-tab-pane :label="$t('traceability.lifecycleTab')" name="lifecycle">
        <p class="tiny muted trace-page-hint" data-test="trace-lifecycle-hint">{{ $t('traceability.lifecycleHint') }}</p>
        <form class="toolbar trace-filters" @submit.prevent="loadOverview()">
          <el-input v-model="overviewSn" clearable maxlength="200" :prefix-icon="Search" :placeholder="$t('traceability.snQuery')" :aria-label="$t('traceability.snQuery')" data-test="trace-overview-sn" />
          <el-button native-type="submit" type="primary" :icon="Search" :loading="overviewLoading" :disabled="!overviewSn.trim()" data-test="trace-overview-load">{{ $t('traceability.loadLifecycle') }}</el-button>
          <template v-if="overview?.found">
            <el-button :icon="Download" :loading="reportLoading === 'pdf'" :disabled="!!reportLoading" data-test="trace-overview-export-pdf" @click="exportOverview('pdf')">{{ $t('traceability.exportPdf') }}</el-button>
            <el-button :icon="Download" :loading="reportLoading === 'xlsx'" :disabled="!!reportLoading" data-test="trace-overview-export-xlsx" @click="exportOverview('xlsx')">{{ $t('traceability.exportXlsx') }}</el-button>
            <el-button v-if="canControl" :icon="Plus" plain type="primary" data-test="trace-open-bind-lot" @click="openBindLot">{{ $t('traceability.bindMaterialLot') }}</el-button>
          </template>
        </form>
        <el-alert v-if="overviewError" :title="overviewError" type="error" :closable="false" show-icon data-test="trace-overview-error" />
        <div v-if="overviewLoading" v-loading="true" class="trace-history-loading" />
        <template v-else-if="overview">
          <el-empty v-if="!overview.found" :description="$t('traceability.overviewEmpty', [overview.sn])" data-test="trace-overview-empty" />
          <div v-else class="trace-overview" data-test="trace-overview">
            <section class="trace-overview-hero">
              <div class="trace-overview-hero-head">
                <div>
                  <div class="tiny muted">{{ $t('traceability.lifecycleTab') }}</div>
                  <h3>{{ overview.sn }}</h3>
                </div>
                <el-tag size="large" :type="outcomeTagType(overview.summary.finalResult)" data-test="trace-overview-final">{{ outcomeStatusLabel(overview.summary.finalResult) }}</el-tag>
              </div>
              <el-descriptions :column="3" border data-test="trace-overview-identity">
                <el-descriptions-item :label="$t('traceability.productModel')">{{ overview.product.productModel || '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.productCode')">{{ overview.product.productCode || '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.batch')">{{ overview.product.bindingBatchNo || '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.recipe')">{{ overview.batch?.recipeName || '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.recipeVersion')">{{ overview.batch?.recipeVersion ?? '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.unitName')">{{ overview.batch?.unitName || '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.firstRecord')">{{ overview.summary.firstTs ? formatTime(overview.summary.firstTs) : '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.lastRecord')">{{ overview.summary.lastTs ? formatTime(overview.summary.lastTs) : '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('traceability.recordCount')">{{ overview.summary.recordCount }}</el-descriptions-item>
              </el-descriptions>
              <div class="trace-overview-stats">
                <el-tag type="success" effect="plain">{{ $t('traceability.passed') }} {{ overview.summary.passedRecordCount }}</el-tag>
                <el-tag type="danger" effect="plain">{{ $t('traceability.failed') }} {{ overview.summary.failedRecordCount }}</el-tag>
                <el-tag type="warning" effect="plain">{{ $t('traceability.reworkCount') }} {{ overview.summary.reworkCount }}</el-tag>
                <el-tag type="warning" effect="plain">{{ $t('traceability.retestCount') }} {{ overview.summary.retestCount }}</el-tag>
                <el-tag type="info" effect="plain">{{ $t('traceability.materialLotCount') }} {{ overview.summary.materialLotCount }}</el-tag>
                <el-tag type="info" effect="plain">{{ $t('traceability.inspectionCount') }} {{ overview.summary.inspectionCount }}</el-tag>
                <el-tag type="info" effect="plain">{{ $t('traceability.alarmCount') }} {{ overview.summary.alarmCount }}</el-tag>
                <el-tag type="info" effect="plain">{{ $t('traceability.operatorCount') }} {{ overview.summary.operatorCount }}</el-tag>
                <el-tag type="info" effect="plain">{{ $t('traceability.curveCount') }} {{ overview.summary.curveCount }}</el-tag>
              </div>
            </section>

            <section class="trace-overview-section" data-test="trace-overview-station-summary">
              <h4>{{ $t('traceability.stationSummary') }}</h4>
              <div v-if="overview.stationSummaries.length" class="trace-station-strip">
                <div v-for="station in overview.stationSummaries" :key="station.jobId" class="trace-station-chip">
                  <strong>{{ station.stationName }}</strong>
                  <el-tag size="small" :type="outcomeTagType(station.latestOutcome)">{{ outcomeStatusLabel(station.latestOutcome) }}</el-tag>
                  <span class="tiny muted">{{ $t('traceability.visits', [station.visits]) }} · {{ $t('traceability.stationPassFail', [station.passed, station.failed]) }}</span>
                </div>
              </div>
              <el-empty v-else :image-size="42" :description="$t('traceability.noStations')" />
            </section>

            <section class="trace-overview-section" data-test="trace-overview-materials">
              <h4>{{ $t('traceability.materialLot') }} <span class="tiny muted">{{ overview.materialLots.length }}</span></h4>
              <el-table v-if="overview.materialLots.length" :data="overview.materialLots" size="small" data-test="trace-overview-material-table">
                <el-table-column prop="lotNo" :label="$t('traceability.lotNo')" min-width="140" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.materialName')" min-width="160" show-overflow-tooltip>
                  <template #default="{ row }">{{ row.materialName || '-' }}<span v-if="row.materialCode" class="tiny muted"> · {{ row.materialCode }}</span></template>
                </el-table-column>
                <el-table-column prop="supplier" :label="$t('traceability.supplier')" min-width="120" show-overflow-tooltip />
                <el-table-column prop="jobName" :label="$t('traceability.station')" min-width="120" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.quantity')" width="100"><template #default="{ row }">{{ row.quantity != null ? `${formatNumber(row.quantity)}${row.unit || ''}` : '-' }}</template></el-table-column>
                <el-table-column :label="$t('traceability.boundAt')" min-width="150"><template #default="{ row }">{{ formatTime(row.boundTs) }}</template></el-table-column>
                <el-table-column prop="operator" :label="$t('traceability.operator')" width="110" show-overflow-tooltip />
              </el-table>
              <el-empty v-else :image-size="42" :description="$t('traceability.noMaterialLot')" />
            </section>

            <section class="trace-overview-section" data-test="trace-overview-stations">
              <h4>{{ $t('traceability.stationJourney') }} <span class="tiny muted">{{ overview.stations.length }}</span></h4>
              <p class="tiny muted">{{ $t('traceability.stationJourneyHint') }}</p>
              <el-empty v-if="!overview.stations.length" :image-size="42" :description="$t('traceability.noStations')" />
              <div v-else class="trace-lifecycle-stations">
                <article v-for="station in overview.stations" :key="station.id" class="trace-lifecycle-station" :data-test="'trace-overview-station-' + station.id">
                  <header class="trace-lifecycle-station-head">
                    <div class="trace-lifecycle-station-title">
                      <strong>{{ station.stationName }}</strong>
                      <el-tag size="small" :type="outcomeTagType(station.outcome)">{{ outcomeStatusLabel(station.outcome) }}</el-tag>
                      <el-tag v-if="station.runKind !== 'Normal'" size="small" type="warning">{{ runKindLabel(station.runKind) }}<span v-if="station.round"> #{{ station.round }}</span></el-tag>
                      <el-tag v-if="station.simulated" size="small" type="info">{{ $t('traceability.simulated') }}</el-tag>
                    </div>
                    <div class="tiny muted">{{ formatTime(station.ts) }} · #{{ station.id }}<span v-if="station.cycleNo"> · {{ $t('traceability.cycleNo') }} {{ station.cycleNo }}</span></div>
                  </header>
                  <div class="trace-lifecycle-meta tiny muted">
                    <span v-if="station.areaName">{{ station.areaName }}</span>
                    <span v-if="station.deviceName">{{ station.deviceName }}</span>
                    <span>{{ $t('traceability.jobRevision') }} r{{ station.jobRevision }}</span>
                    <span>{{ $t('traceability.ack') }}: {{ station.acknowledged ? $t('traceability.acknowledged') : $t('traceability.awaitingReply') }}</span>
                    <span v-if="station.originalRecordId">
                      {{ $t('traceability.originalRecordRef') }} #{{ station.originalRecordId }}<template v-if="station.originalStationName"> · {{ station.originalStationName }}</template><template v-if="station.originalOutcome"> · {{ outcomeStatusLabel(station.originalOutcome) }}</template>
                    </span>
                  </div>
                  <el-table v-if="station.parameters.length" :data="station.parameters" size="small" class="trace-lifecycle-params">
                    <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
                    <el-table-column :label="$t('traceability.value')" width="130"><template #default="{ row }">{{ formatNumber(row.value) }} {{ row.unit || '' }}</template></el-table-column>
                    <el-table-column :label="$t('ux.trace.result')" width="100"><template #default="{ row }"><el-tag v-if="row.outcome" size="small" :type="outcomeTagType(row.outcome)">{{ outcomeStatusLabel(row.outcome) }}</el-tag><span v-else>-</span></template></el-table-column>
                    <el-table-column :label="$t('traceability.sampledAt')" min-width="150"><template #default="{ row }">{{ row.ts ? formatTime(row.ts) : '-' }}</template></el-table-column>
                    <el-table-column :label="$t('traceability.quality')" width="90"><template #default="{ row }">{{ row.quality || '-' }}</template></el-table-column>
                  </el-table>
                </article>
              </div>
            </section>

            <section class="trace-overview-section" data-test="trace-overview-vision">
              <h4>{{ $t('traceability.visionSection') }} <span class="tiny muted">{{ overview.visionResults.length }}</span></h4>
              <p class="tiny muted">{{ $t('traceability.visionSectionHint') }}</p>
              <el-empty v-if="!overview.visionResults.length" :image-size="42" :description="$t('traceability.noVision')" />
              <div v-else class="trace-vision-list">
                <article v-for="item in overview.visionResults" :key="`${item.source}-${item.sourceId}`" class="trace-lifecycle-station">
                  <header class="trace-lifecycle-station-head">
                    <div class="trace-lifecycle-station-title">
                      <strong>{{ item.stationName || '-' }}</strong>
                      <el-tag size="small" type="info">{{ visionSourceLabel(item.source) }}</el-tag>
                      <el-tag size="small" :type="outcomeTagType(item.result)">{{ outcomeStatusLabel(item.result) }}</el-tag>
                      <el-tag v-if="item.inspector" size="small" type="info">{{ item.inspector }}</el-tag>
                    </div>
                    <div class="tiny muted">{{ formatTime(item.ts) }}<span v-if="item.instrument"> · {{ item.instrument }}</span></div>
                  </header>
                  <p v-if="item.note" class="tiny muted">{{ item.note }}</p>
                  <el-table v-if="item.items.length" :data="item.items" size="small">
                    <el-table-column prop="name" :label="$t('traceability.inspectionItems')" min-width="140" show-overflow-tooltip />
                    <el-table-column :label="$t('traceability.measuredValue')" width="120"><template #default="{ row }">{{ formatNumber(row.measuredValue) }} {{ row.unit || '' }}</template></el-table-column>
                    <el-table-column :label="$t('traceability.nominalValue')" width="110"><template #default="{ row }">{{ formatNumber(row.nominal) }}</template></el-table-column>
                    <el-table-column :label="$t('traceability.tolerance')" width="130"><template #default="{ row }">{{ toleranceText(row) }}</template></el-table-column>
                    <el-table-column :label="$t('ux.trace.result')" width="90"><template #default="{ row }"><el-tag size="small" :type="row.passed ? 'success' : 'danger'">{{ $t(row.passed ? 'traceability.passed' : 'traceability.failed') }}</el-tag></template></el-table-column>
                  </el-table>
                  <el-table v-if="item.parameters.length" :data="item.parameters" size="small">
                    <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
                    <el-table-column :label="$t('traceability.value')" width="130"><template #default="{ row }">{{ formatNumber(row.value) }} {{ row.unit || '' }}</template></el-table-column>
                    <el-table-column :label="$t('ux.trace.result')" width="100"><template #default="{ row }"><el-tag v-if="row.outcome" size="small" :type="outcomeTagType(row.outcome)">{{ outcomeStatusLabel(row.outcome) }}</el-tag><span v-else>-</span></template></el-table-column>
                    <el-table-column :label="$t('traceability.sampledAt')" min-width="150"><template #default="{ row }">{{ row.ts ? formatTime(row.ts) : '-' }}</template></el-table-column>
                  </el-table>
                </article>
              </div>
            </section>

            <section class="trace-overview-section" data-test="trace-overview-curves">
              <h4>{{ $t('traceability.curvesSection') }} <span class="tiny muted">{{ overview.summary.curveCount }}</span></h4>
              <p class="tiny muted">{{ $t('traceability.curvesSectionHint') }}</p>
              <el-empty v-if="!overview.testData.some(row => row.curves.length)" :image-size="42" :description="$t('traceability.noCurves')" />
              <div v-else class="trace-curve-grid">
                <template v-for="row in overview.testData" :key="row.recordId">
                  <div v-for="(curve, index) in row.curves" :key="`${row.recordId}-${curve.tagId}-${index}`" class="trace-curve-card" :data-test="'trace-curve-' + curve.tagId">
                    <div class="trace-curve-head">
                      <strong>{{ curve.name }}</strong>
                      <span class="tiny muted">{{ curve.stationName }} · {{ formatTime(curve.capturedTs) }}</span>
                    </div>
                    <svg v-if="curve.points.length > 1" class="trace-curve-svg" viewBox="0 0 240 60" role="img" :aria-label="curve.name">
                      <path :d="curvePath(curve.points)" fill="none" stroke="currentColor" stroke-width="2" vector-effect="non-scaling-stroke" />
                    </svg>
                    <div v-else class="trace-curve-single tiny muted">{{ $t('traceability.curveSourceCapture') }}</div>
                    <div class="trace-curve-stats">
                      <span>{{ $t('traceability.curveCaptured') }}: <strong>{{ formatNumber(curve.capturedValue) }} {{ curve.unit || '' }}</strong></span>
                      <span>{{ $t('traceability.curveRange') }}: {{ formatNumber(curve.min) }} ~ {{ formatNumber(curve.max) }}</span>
                      <span>{{ $t('traceability.curveAvg') }}: {{ formatNumber(curve.avg) }}</span>
                      <span>{{ $t('traceability.curvePoints', [curve.pointCount]) }}</span>
                      <el-tag size="small" type="info">{{ curve.source === 'History' ? $t('traceability.curveSourceHistory') : $t('traceability.curveSourceCapture') }}</el-tag>
                    </div>
                  </div>
                </template>
              </div>
            </section>

            <section class="trace-overview-section" data-test="trace-overview-operators">
              <h4>{{ $t('traceability.operatorsSection') }} <span class="tiny muted">{{ overview.operators.length }}</span></h4>
              <div v-if="overview.operators.length" class="trace-operator-list">
                <div v-for="operator in overview.operators" :key="operator.name" class="trace-operator-chip">
                  <strong>{{ operator.name }}</strong>
                  <el-tag v-for="role in operator.roles" :key="role" size="small" type="info">{{ operatorRoleLabel(role) }}</el-tag>
                  <span class="tiny muted">{{ operator.eventCount }} · {{ operator.lastTs ? formatTime(operator.lastTs) : '-' }}</span>
                </div>
              </div>
              <el-empty v-else :image-size="42" :description="$t('traceability.noOperators')" />
            </section>

            <section class="trace-overview-section" data-test="trace-overview-recipes">
              <h4>{{ $t('traceability.recipesSection') }} <span class="tiny muted">{{ overview.recipes.length }}</span></h4>
              <el-table v-if="overview.recipes.length" :data="overview.recipes" size="small">
                <el-table-column prop="recipeName" :label="$t('traceability.recipe')" min-width="140" show-overflow-tooltip />
                <el-table-column prop="version" :label="$t('traceability.recipeVersion')" width="90" />
                <el-table-column prop="status" :label="$t('traceability.recipeStatus')" min-width="120" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.recipeDownload')" width="100"><template #default="{ row }">{{ row.downloadId ? '#' + row.downloadId : '-' }}</template></el-table-column>
                <el-table-column prop="requestedBy" :label="$t('traceability.recipeRequestedBy')" width="110" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.recipeApprovedBy')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.approvedBy || '-' }}</template></el-table-column>
                <el-table-column :label="$t('traceability.boundAt')" min-width="150"><template #default="{ row }">{{ row.startedTs ? formatTime(row.startedTs) : '-' }}</template></el-table-column>
                <el-table-column prop="written" :label="$t('traceability.recipeWritten')" width="100" />
              </el-table>
              <el-empty v-else :image-size="42" :description="$t('traceability.noRecipes')" />
            </section>

            <section class="trace-overview-section" data-test="trace-overview-alarms">
              <h4>{{ $t('traceability.alarmsSection') }} <span class="tiny muted">{{ overview.alarms.length }}</span></h4>
              <p class="tiny muted">{{ $t('traceability.alarmsSectionHint') }}</p>
              <el-table v-if="overview.alarms.length" :data="overview.alarms" size="small">
                <el-table-column :label="$t('traceability.time')" min-width="150"><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
                <el-table-column :label="$t('traceability.station')" min-width="120" show-overflow-tooltip><template #default="{ row }">{{ row.stationName || row.deviceName || '-' }}</template></el-table-column>
                <el-table-column prop="message" :label="$t('traceability.alarmMessage')" min-width="200" show-overflow-tooltip />
                <el-table-column prop="level" :label="$t('traceability.alarmLevel')" width="90" />
                <el-table-column prop="state" :label="$t('traceability.alarmState')" width="100" />
                <el-table-column :label="$t('traceability.alarmAckBy')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.ackUser || '-' }}</template></el-table-column>
              </el-table>
              <el-empty v-else :image-size="42" :description="$t('traceability.noAlarms')" />
            </section>

            <section class="trace-overview-section" data-test="trace-overview-rework">
              <h4>{{ $t('traceability.reworkSection') }} <span class="tiny muted">{{ overview.reworkRetests.length }}</span></h4>
              <p class="tiny muted">{{ $t('traceability.reworkSectionHint') }}</p>
              <el-alert :title="$t('traceability.historyOriginalRetained')" type="info" :closable="false" show-icon />
              <el-table v-if="overview.reworkRetests.length" :data="overview.reworkRetests" size="small" data-test="trace-overview-rework-table">
                <el-table-column :label="$t('traceability.time')" min-width="150"><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
                <el-table-column prop="stationName" :label="$t('traceability.station')" min-width="130" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.reworkType')" width="100"><template #default="{ row }">{{ reworkTypeLabel(row.type) }}</template></el-table-column>
                <el-table-column :label="$t('ux.trace.result')" width="100"><template #default="{ row }"><el-tag size="small" :type="outcomeTagType(row.result)">{{ outcomeStatusLabel(row.result) }}</el-tag></template></el-table-column>
                <el-table-column :label="$t('traceability.originalRecordRef')" min-width="180" show-overflow-tooltip>
                  <template #default="{ row }">
                    <span v-if="row.originalRecordId">#{{ row.originalRecordId }}<template v-if="row.originalStationName"> · {{ row.originalStationName }}</template><template v-if="row.originalResult"> · {{ outcomeStatusLabel(row.originalResult) }}</template></span>
                    <span v-else>-</span>
                  </template>
                </el-table-column>
                <el-table-column prop="round" :label="$t('traceability.reworkRound')" width="70" />
                <el-table-column prop="cycleNo" :label="$t('traceability.cycleNo')" width="120" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.operator')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.operator || '-' }}</template></el-table-column>
                <el-table-column :label="$t('traceability.note')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ row.note || '-' }}</template></el-table-column>
              </el-table>
              <el-empty v-else :image-size="42" :description="$t('traceability.noRework')" />
            </section>

            <el-collapse class="trace-overview-extra">
              <el-collapse-item :title="`${$t('traceability.manualSection')} (${overview.manualRecords.length})`" name="manual">
                <el-table v-if="overview.manualRecords.length" :data="overview.manualRecords" size="small">
                  <el-table-column :label="$t('traceability.time')" min-width="150"><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
                  <el-table-column prop="jobName" :label="$t('traceability.station')" min-width="130" />
                  <el-table-column prop="operator" :label="$t('traceability.operator')" width="110" />
                  <el-table-column prop="reason" :label="$t('traceability.reason')" min-width="160" show-overflow-tooltip />
                  <el-table-column :label="$t('ux.trace.result')" width="100"><template #default="{ row }"><el-tag size="small" :type="outcomeTagType(row.outcome)">{{ outcomeStatusLabel(row.outcome) }}</el-tag></template></el-table-column>
                </el-table>
                <el-empty v-else :image-size="42" :description="$t('traceability.noManual')" />
              </el-collapse-item>
              <el-collapse-item :title="`${$t('traceability.dispositionSection')} (${overview.dispositions.length})`" name="disposition">
                <el-table v-if="overview.dispositions.length" :data="overview.dispositions" size="small">
                  <el-table-column :label="$t('traceability.time')" min-width="150"><template #default="{ row }">{{ formatTime(row.openedTs) }}</template></el-table-column>
                  <el-table-column prop="status" :label="$t('traceability.alarmState')" width="100" />
                  <el-table-column prop="method" :label="$t('traceability.reworkType')" width="100" />
                  <el-table-column prop="owner" :label="$t('traceability.operator')" width="110" />
                  <el-table-column prop="closeNote" :label="$t('traceability.note')" min-width="160" show-overflow-tooltip />
                </el-table>
                <el-empty v-else :image-size="42" :description="$t('traceability.noDisposition')" />
              </el-collapse-item>
            </el-collapse>
          </div>
        </template>
      </el-tab-pane>
      <el-tab-pane :label="$t('traceability.lotReverseTab')" name="lotReverse">
        <p class="tiny muted trace-page-hint" data-test="trace-lot-hint">{{ $t('traceability.lotReverseHint') }}</p>
        <form class="toolbar trace-filters" @submit.prevent="searchLot(1)">
          <el-input v-model="lotQuery" clearable maxlength="100" :prefix-icon="Search" :placeholder="$t('traceability.lotQuery')" :aria-label="$t('traceability.lotQuery')" data-test="trace-lot-query" />
          <el-button native-type="submit" type="primary" :icon="Search" :loading="lotLoading" :disabled="!lotQuery.trim()" data-test="trace-lot-search">{{ $t('traceability.lotSearch') }}</el-button>
        </form>
        <el-alert v-if="lotError" :title="lotError" type="error" :closable="false" show-icon data-test="trace-lot-error" />
        <div v-if="lotLoading" v-loading="true" class="trace-history-loading" />
        <template v-else-if="lotResult">
          <el-descriptions :column="3" border class="trace-lot-info" data-test="trace-lot-info">
            <el-descriptions-item :label="$t('traceability.lotNo')">{{ lotResult.lot.lotNo }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.materialName')">{{ lotResult.lot.materialName || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.materialCode')">{{ lotResult.lot.materialCode || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.supplier')">{{ lotResult.lot.supplier || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.area')">{{ lotResult.lot.areaName || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.lotAffectedCount')">{{ lotResult.total }}</el-descriptions-item>
          </el-descriptions>
          <el-table :data="lotResult.items" size="small" data-test="trace-lot-products" :empty-text="$t('traceability.empty')">
            <el-table-column label="SN" min-width="180" show-overflow-tooltip>
              <template #default="{ row }"><el-button link type="primary" class="trace-sn-link" data-test="trace-lot-product-sn" @click="openLifecycle(row.sn)">{{ row.sn }}</el-button></template>
            </el-table-column>
            <el-table-column :label="$t('traceability.productModel')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ row.productModel || '-' }}<span v-if="row.productCode" class="tiny muted"> · {{ row.productCode }}</span></template></el-table-column>
            <el-table-column prop="batchNumber" :label="$t('traceability.batch')" min-width="120" show-overflow-tooltip />
            <el-table-column :label="$t('traceability.stations')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ row.stationNames.join(' → ') || '-' }}</template></el-table-column>
            <el-table-column prop="recordCount" :label="$t('traceability.recordCount')" width="100" />
            <el-table-column :label="$t('traceability.latestResult')" width="110"><template #default="{ row }"><el-tag size="small" :type="outcomeTagType(row.latestResult)">{{ outcomeStatusLabel(row.latestResult) }}</el-tag></template></el-table-column>
            <el-table-column prop="bindingCount" :label="$t('traceability.bindingCount')" width="100" />
            <el-table-column :label="$t('traceability.lastBound')" min-width="150"><template #default="{ row }">{{ formatTime(row.lastBoundTs) }}</template></el-table-column>
            <el-table-column :label="$t('traceability.reworkType')" width="110"><template #default="{ row }"><el-tag v-if="row.hasReworkRetest" size="small" type="warning">{{ $t('traceability.hasReworkRetest') }}</el-tag><span v-else>-</span></template></el-table-column>
          </el-table>
          <el-pagination :current-page="lotPage" :page-size="20" :total="lotResult.total" :disabled="lotLoading" layout="prev, pager, next, total" data-test="trace-lot-pagination" @current-change="searchLot" />
        </template>
        <el-empty v-else-if="lotSearched && !lotError" :description="$t('traceability.lotNotFound')" />
      </el-tab-pane>
      <el-tab-pane :label="$t('traceability.manualRecords')" name="manualRecords">
        <p class="tiny muted trace-page-hint" data-test="trace-manual-records-hint">{{ $t('traceability.manualRecordsHint') }}</p>
        <form class="toolbar trace-filters" @submit.prevent="loadManualRecords(1)">
          <el-input v-model="manualQuerySn" clearable maxlength="200" :prefix-icon="Search" :placeholder="$t('traceability.snQuery')" data-test="trace-manual-query-sn" />
          <el-input v-model="manualQueryCycleNo" clearable maxlength="100" :placeholder="$t('traceability.cycleNo')" data-test="trace-manual-query-cycle" />
          <el-select v-model="manualQueryJobId" clearable filterable :placeholder="$t('traceability.allJobs')" data-test="trace-manual-query-job">
            <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
          </el-select>
          <el-date-picker v-model="manualQueryRange" type="datetimerange" :start-placeholder="$t('traceability.from')" :end-placeholder="$t('traceability.to')" :aria-label="$t('common.timeRange')" />
          <el-button native-type="submit" type="primary" :icon="Search" :loading="manualLoading" data-test="trace-manual-query">{{ $t('traceability.query') }}</el-button>
        </form>
        <el-alert v-if="manualError" :title="manualError" type="error" :closable="false" show-icon />
        <el-table :data="manualRecords" v-loading="manualLoading" row-key="id" data-test="trace-manual-records" :empty-text="$t('traceability.empty')">
          <el-table-column type="expand"><template #default="{ row }">
            <el-table :data="row.values" class="trace-values" size="small">
              <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
              <el-table-column prop="value" :label="$t('traceability.value')" min-width="120" show-overflow-tooltip />
              <el-table-column prop="unit" :label="$t('traceability.unit')" min-width="80" show-overflow-tooltip />
            </el-table>
          </template></el-table-column>
          <el-table-column label="SN" min-width="190" show-overflow-tooltip>
            <template #default="{ row }">
              <div>{{ row.normalizedSn || row.sn }}</div>
              <div v-if="row.rawSn && row.rawSn !== (row.normalizedSn || row.sn)" class="tiny muted">{{ $t('traceability.rawSn') }}: {{ row.rawSn }}</div>
            </template>
          </el-table-column>
          <el-table-column prop="jobName" :label="$t('traceability.job')" min-width="150" show-overflow-tooltip />
          <el-table-column :label="$t('traceability.cycleNo')" width="130" show-overflow-tooltip><template #default="{ row }">{{ row.cycleNo || '-' }}</template></el-table-column>
          <el-table-column :label="$t('traceability.time')" min-width="165" show-overflow-tooltip><template #default="{ row }">{{ formatTime(Date.parse(row.capturedAt)) }}</template></el-table-column>
          <el-table-column :label="$t('traceability.manualSource')" width="120" show-overflow-tooltip><template #default="{ row }">{{ manualSourceLabel(row.source) }}</template></el-table-column>
          <el-table-column prop="reason" :label="$t('traceability.reason')" min-width="180" show-overflow-tooltip />
          <el-table-column prop="operator" :label="$t('traceability.operator')" width="120" show-overflow-tooltip />
          <el-table-column :label="$t('ux.trace.result')" width="100" show-overflow-tooltip><template #default="{ row }"><el-tag :type="outcomeType(row.outcome)">{{ outcomeLabel(row.outcome) }}</el-tag></template></el-table-column>
        </el-table>
        <el-pagination :current-page="manualPage" :page-size="50" :total="manualTotal" :disabled="manualLoading" layout="prev, pager, next, total" data-test="trace-manual-pagination" @current-change="loadManualRecords" />
      </el-tab-pane>
      <el-tab-pane :label="$t('traceability.attempts')" name="attempts">
        <p class="tiny muted trace-page-hint" data-test="trace-attempts-hint">{{ $t('traceability.attemptsHint') }}</p>
        <el-alert v-if="attemptId" :title="$t('traceability.attemptFocus', [shortId(attemptId)])" type="info" :closable="false" show-icon data-test="trace-attempt-focus">
          <p v-if="focusedAttempt" class="tiny">{{ focusedAttempt.jobName }} · {{ focusedAttempt.sn || $t('traceability.unlinkedSn') }} · {{ formatTime(Date.parse(focusedAttempt.startedAt)) }}</p>
          <el-button link type="primary" data-test="trace-attempt-show-all" @click="clearAttemptFocus">{{ $t('traceability.showAllAttempts') }}</el-button>
        </el-alert>
        <form class="toolbar trace-filters" @submit.prevent="loadAttempts(1)">
          <el-input v-model="attemptSn" clearable maxlength="200" :prefix-icon="Search" :placeholder="$t('traceability.snQuery')" data-test="trace-attempt-sn" />
          <el-input v-model="attemptCycleNo" clearable maxlength="100" :placeholder="$t('traceability.cycleNo')" data-test="trace-attempt-cycle" />
          <el-select v-model="attemptJobId" clearable filterable :placeholder="$t('traceability.allJobs')" data-test="trace-attempt-job">
            <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
          </el-select>
          <el-select v-model="attemptKind" clearable :placeholder="$t('traceability.failureKind')" data-test="trace-attempt-kind">
            <el-option v-for="kind in failureKinds" :key="kind" :value="kind" :label="failureKindLabel(kind)" />
          </el-select>
          <el-date-picker v-model="attemptRange" type="datetimerange" :start-placeholder="$t('traceability.from')" :end-placeholder="$t('traceability.to')" :aria-label="$t('common.timeRange')" data-test="trace-attempt-range" />
          <el-button native-type="submit" type="primary" :icon="Search" :loading="attemptLoading" data-test="trace-attempt-query">{{ $t('traceability.query') }}</el-button>
        </form>
        <el-alert v-if="attemptError" :title="attemptError" type="error" :closable="false" show-icon />
        <el-table :data="attempts" v-loading="attemptLoading" row-key="id" data-test="trace-attempts" :empty-text="$t('traceability.empty')">
          <el-table-column :label="$t('traceability.attemptId')" width="120"><template #default="{ row }"><span class="mono">{{ shortId(row.id) }}</span></template></el-table-column>
          <el-table-column :label="$t('traceability.time')" min-width="170"><template #default="{ row }">{{ formatTime(Date.parse(row.startedAt)) }}</template></el-table-column>
          <el-table-column prop="jobName" :label="$t('traceability.station')" min-width="150" show-overflow-tooltip />
          <el-table-column :label="$t('traceability.cycleNo')" width="130" show-overflow-tooltip><template #default="{ row }">{{ row.cycleNo || '-' }}</template></el-table-column>
          <el-table-column :label="$t('traceability.attemptKind')" width="125" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag size="small" :type="row.kind && row.kind !== 'Capture' ? 'warning' : 'info'">{{ attemptKindLabel(row.kind) }}</el-tag>
              <span v-if="row.retryCount" class="tiny muted"> ×{{ row.retryCount }}</span>
            </template>
          </el-table-column>
          <el-table-column label="SN" min-width="160" show-overflow-tooltip>
            <template #default="{ row }">
              <span v-if="row.sn">{{ row.sn }}</span><span v-else class="muted">{{ $t('traceability.unlinkedSn') }}</span>
              <div v-if="row.rawSn && row.rawSn !== row.sn" class="tiny muted">{{ $t('traceability.rawSn') }}: {{ row.rawSn }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('traceability.failureKind')" width="130">
            <template #default="{ row }"><el-tag v-if="row.awaitingPlc || row.failureKind !== 'None'" :type="failureTagType(row)">{{ failureKindLabel(row.awaitingPlc ? 'AwaitingPlc' : row.failureKind) }}</el-tag><span v-else>-</span></template>
          </el-table-column>
          <el-table-column :label="$t('traceability.plcReply')" width="130"><template #default="{ row }"><span>{{ row.awaitingPlc ? $t('traceability.awaitingPlc') : $t('traceability.replyValue', [row.reply]) }}</span></template></el-table-column>
          <el-table-column :label="$t('traceability.detail')" min-width="240" show-overflow-tooltip>
            <template #default="{ row }">
              <span>{{ row.error || row.reason || '-' }}</span>
              <span v-if="row.retryOfRecordId" class="tiny muted"> · {{ $t('traceability.retryOfRecord') }} #{{ row.retryOfRecordId }}</span>
            </template>
          </el-table-column>
        </el-table>
        <el-pagination :current-page="attemptPage" :page-size="50" :total="attemptTotal" :disabled="attemptLoading" layout="prev, pager, next, total" @current-change="loadAttempts" />
      </el-tab-pane>
      <el-tab-pane :label="$t('traceability.scan')" name="scan">
        <div class="trace-scan">
          <el-select v-model="scanJobId" filterable :placeholder="$t('traceability.job')" :aria-label="$t('traceability.job')" data-test="trace-scan-job">
            <el-option v-for="job in scanJobs" :key="job.id" :value="job.id" :label="job.name" />
          </el-select>
          <form v-if="selectedScanJob?.snSource === 'WebScan'" class="trace-scan-input" @submit.prevent="bindScan">
            <el-input ref="scanInput" v-model="scanSn" :disabled="!selectedScanJob || !!pendingSn || scanning" maxlength="200" :placeholder="$t('traceability.scanSn')" :aria-label="$t('traceability.scanSn')" data-test="trace-scan-input" />
            <el-button native-type="submit" :icon="Link" type="primary" :loading="scanning" :disabled="!selectedScanJob || !!pendingSn || !scanSn.trim()" data-test="trace-bind">{{ $t('traceability.bind') }}</el-button>
          </form>
          <el-select v-if="selectedScanJob" v-model="scanRunKind" data-test="trace-scan-run-kind" :aria-label="$t('traceability.runKind')">
            <el-option value="Normal" :label="$t('traceability.runKinds.Normal')" />
            <el-option value="Rework" :label="$t('traceability.runKinds.Rework')" />
            <el-option value="Retest" :label="$t('traceability.runKinds.Retest')" />
          </el-select>
          <el-select v-if="selectedScanJob && scanRunKind !== 'Normal'" v-model="scanOriginalRecordId" filterable clearable data-test="trace-scan-original-record" :placeholder="$t('traceability.originalRecord')">
            <el-option v-for="record in originalChoices" :key="record.id" :value="record.id" :label="`#${record.id} ${formatTime(Date.parse(record.capturedAt))}`" />
          </el-select>
          <el-input v-if="selectedScanJob?.snSource === 'WebScan'" v-model="scanCycleNo" clearable maxlength="100" :placeholder="$t('traceability.cycleNoOptional')" data-test="trace-scan-cycle" />
          <div v-if="selectedScanJob" class="trace-status-card" :class="'is-' + scanState.tone">
            <div class="trace-status-head">
              <div><div class="trace-status-title">{{ scanState.title }}</div><div class="tiny muted">{{ scanState.hint }}</div></div>
              <el-tag :type="scanState.tagType">{{ scanState.badge }}</el-tag>
            </div>
            <div class="trace-status-grid">
              <div><span class="tiny muted">{{ $t('traceability.pendingSn') }}</span><strong data-test="trace-pending-sn">{{ pendingSn || '-' }}</strong></div>
              <div v-if="selectedScanJob.status.cycleNo"><span class="tiny muted">{{ $t('traceability.cycleNo') }}</span><strong data-test="trace-pending-cycle">{{ selectedScanJob.status.cycleNo }}</strong></div>
              <div><span class="tiny muted">{{ $t('traceability.remaining') }}</span><strong data-test="trace-remaining">{{ remainingText }}</strong></div>
              <div><span class="tiny muted">{{ $t('traceability.snSource') }}</span><strong>{{ sourceLabel(selectedScanJob.snSource) }}</strong></div>
              <div><span class="tiny muted">{{ $t('traceability.state') }}</span><strong>{{ stateLabel(selectedScanJob.status.state) }}</strong></div>
              <div v-if="isScanner(selectedScanJob.snSource)"><span class="tiny muted">{{ $t('traceability.connection') }}</span><strong data-test="trace-scanner-state">{{ scannerStateLabel(selectedScanJob.scannerStatus?.state) }}</strong></div>
              <div v-if="selectedScanJob.status.reply != null"><span class="tiny muted">{{ $t('traceability.reply') }}</span><strong>{{ selectedScanJob.status.reply }}</strong></div>
            </div>
            <el-button v-if="pendingSn" :icon="Delete" :disabled="scanning" type="danger" plain data-test="trace-clear-scan" @click="clearScan">{{ $t('traceability.clearScan') }}</el-button>
          </div>
          <div v-if="pendingScans.length" class="trace-pending-scans" data-test="trace-pending-scans">
            <h4>{{ $t('traceability.pendingScans') }}</h4>
            <el-table :data="pendingScans" size="small">
              <el-table-column prop="jobName" :label="$t('traceability.job')" min-width="140" show-overflow-tooltip />
              <el-table-column prop="sn" label="SN" min-width="150" show-overflow-tooltip />
              <el-table-column :label="$t('traceability.cycleNo')" width="120" show-overflow-tooltip><template #default="{ row }">{{ row.cycleNo || '-' }}</template></el-table-column>
              <el-table-column prop="triggerTagName" :label="$t('traceability.trigger')" min-width="140" show-overflow-tooltip />
              <el-table-column :label="$t('traceability.expiresAt')" min-width="150"><template #default="{ row }">{{ formatTime(Date.parse(row.expiresAt)) }}</template></el-table-column>
            </el-table>
          </div>
          <el-alert v-if="selectedScanJob?.status.error" :title="selectedScanJob.status.error" type="warning" :closable="false" show-icon />
          <el-alert v-if="isScanner(selectedScanJob?.snSource) && selectedScanJob?.scannerStatus?.error" :title="selectedScanJob.scannerStatus.error" type="warning" :closable="false" show-icon data-test="trace-scanner-error" />
          <el-alert v-if="selectedScanJob?.warning" :title="selectedScanJob.warning" type="warning" :closable="false" show-icon data-test="trace-job-warning" />
          <el-empty v-if="!scanJobs.length && !metaError" :description="$t('traceability.noScanJobs')" />
        </div>
      </el-tab-pane>
      <el-tab-pane :label="$t('traceability.config')" name="config">
        <el-button v-if="canConfigure" :icon="Plus" type="primary" data-test="trace-add" @click="edit()">{{ $t('traceability.add') }}</el-button>
        <el-table :data="jobs" data-test="trace-jobs" :empty-text="metaError || $t('traceability.empty')">
          <el-table-column prop="name" :label="$t('traceability.job')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('traceability.trigger')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ tagName(row.triggerTagId) }}</template></el-table-column>
          <el-table-column :label="$t('traceability.snSource')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ sourceLabel(row.snSource) }}</template></el-table-column>
          <el-table-column :label="$t('traceability.enabled')" width="100" show-overflow-tooltip><template #default="{ row }">{{ $t(row.enabled ? 'traceability.yes' : 'traceability.no') }}</template></el-table-column>
          <el-table-column :label="$t('traceability.state')" min-width="160" show-overflow-tooltip><template #default="{ row }"><el-tooltip :content="row.status.error || stateLabel(row.status.state)"><span>{{ stateLabel(row.status.state) }}</span></el-tooltip></template></el-table-column>
          <el-table-column :label="$t('traceability.connection')" min-width="140" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tooltip v-if="isScanner(row.snSource)" :content="row.scannerStatus?.error || scannerStateLabel(row.scannerStatus?.state)">
                <span>{{ scannerStateLabel(row.scannerStatus?.state) }}</span>
              </el-tooltip>
              <span v-else>-</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('traceability.warning')" min-width="200" show-overflow-tooltip><template #default="{ row }"><span v-if="row.warning" data-test="trace-job-warning">{{ row.warning }}</span><span v-else>-</span></template></el-table-column>
          <el-table-column width="70"><template #default="{ row }"><el-tooltip :content="$t('traceability.edit')"><el-button v-if="row.canConfigure" :icon="Edit" :aria-label="$t('traceability.edit')" data-test="trace-edit" @click="edit(row)" /></el-tooltip></template></el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>
    <el-dialog v-model="versionOpen" :title="$t('traceability.versionTitle', [versionJobId, versionRevision])" width="min(720px, calc(100vw - 24px))" data-test="trace-version-dialog">
      <div v-if="versionLoading" v-loading="true" class="trace-history-loading" />
      <pre v-else class="trace-version-snapshot">{{ versionSnapshot }}</pre>
    </el-dialog>
    <el-dialog v-model="manualOpen" :title="$t('traceability.addManual')" width="min(680px, calc(100vw - 24px))" :close-on-click-modal="false" data-test="trace-manual-dialog">
      <p class="tiny muted">{{ $t('traceability.manualHint') }}</p>
      <el-form label-position="top">
        <div class="trace-form-grid">
          <el-form-item label="SN" required><el-input v-model="manualForm.sn" maxlength="200" data-test="trace-manual-sn" /></el-form-item>
          <el-form-item :label="$t('traceability.job')" required>
            <el-select v-model="manualForm.jobId" filterable data-test="trace-manual-job"><el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" /></el-select>
          </el-form-item>
          <el-form-item :label="$t('traceability.time')" required><el-date-picker v-model="manualForm.capturedAt" type="datetime" data-test="trace-manual-time" /></el-form-item>
          <el-form-item :label="$t('traceability.cycleNo')"><el-input v-model="manualForm.cycleNo" maxlength="100" data-test="trace-manual-cycle" /></el-form-item>
          <el-form-item :label="$t('traceability.originalRecord')"><el-input-number v-model="manualForm.originalRecordId" :min="1" :controls="false" data-test="trace-manual-original" /></el-form-item>
        </div>
        <el-form-item :label="$t('traceability.manualReason')" required><el-input v-model="manualForm.reason" type="textarea" :rows="2" maxlength="500" data-test="trace-manual-reason" /></el-form-item>
        <el-form-item :label="$t('traceability.manualSource')">
          <el-select v-model="manualForm.source" data-test="trace-manual-source">
            <el-option value="Manual" :label="$t('traceability.manualSources.Manual')" />
            <el-option value="Import" :label="$t('traceability.manualSources.Import')" />
            <el-option value="DeviceRecovery" :label="$t('traceability.manualSources.DeviceRecovery')" />
          </el-select>
        </el-form-item>
        <div class="trace-field-heading"><h3>{{ $t('traceability.values') }}</h3><el-button :icon="Plus" :aria-label="$t('traceability.addField')" @click="manualForm.values.push({ name: '', tagId: 0, value: 0, unit: '' })" /></div>
        <div v-for="(value, index) in manualForm.values" :key="index" class="trace-field-row trace-manual-row">
          <el-input v-model="value.name" maxlength="100" :placeholder="$t('traceability.fieldName')" data-test="trace-manual-field-name" />
          <el-select v-model="value.tagId" filterable :placeholder="$t('traceability.tag')" data-test="trace-manual-field-tag"><el-option v-for="tag in manualTags" :key="tag.id" :value="tag.id" :label="tag.name" /></el-select>
          <el-input-number v-model="value.value" :controls="false" data-test="trace-manual-field-value" />
          <el-input v-model="value.unit" maxlength="20" :placeholder="$t('traceability.unit')" />
          <el-tooltip :content="$t('traceability.remove')"><el-button :icon="Delete" :aria-label="$t('traceability.remove')" @click="manualForm.values.splice(index, 1)" /></el-tooltip>
        </div>
      </el-form>
      <template #footer>
        <el-button :disabled="manualSaving" @click="manualOpen = false">{{ $t('traceability.cancel') }}</el-button>
        <el-button type="primary" :loading="manualSaving" data-test="trace-manual-save" @click="saveManual">{{ $t('traceability.save') }}</el-button>
      </template>
    </el-dialog>
    <el-drawer v-model="historyOpen" :title="$t('traceability.historyTitle', [historySn])" size="min(720px, 100%)" data-test="trace-history-drawer">
      <div v-if="historyLoading" v-loading="true" class="trace-history-loading" />
      <template v-else>
        <el-alert v-if="historyError" :title="historyError" type="error" :closable="false" show-icon data-test="trace-history-error" />
        <template v-else-if="history">
          <div class="trace-history-actions">
            <el-button link type="primary" :icon="Search" data-test="trace-history-open-overview" @click="openLifecycle(historySn)">{{ $t('traceability.viewLifecycle') }}</el-button>
          </div>
          <p class="tiny muted">{{ $t('traceability.historyHint') }}</p>
          <p v-if="historyRange" class="tiny muted" data-test="trace-history-range">{{ $t('traceability.historyRange', [formatTime(historyRange.start), formatTime(historyRange.end), history.events.length]) }}</p>
          <el-alert v-if="history.batch.state !== 'Bound'" :title="$t('traceability.batchUnlinked', [history.batch.reason])" type="warning" :closable="false" show-icon />
          <el-descriptions v-else :column="2" border class="trace-history-batch">
            <el-descriptions-item :label="$t('traceability.batch')">{{ history.batch.batchNumber }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.batchStatus')">{{ history.batch.status }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.recipe')">{{ history.batch.recipeName || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.recipeVersion')">{{ history.batch.recipeVersion ?? '-' }}</el-descriptions-item>
          </el-descriptions>
          <el-timeline class="trace-history-timeline">
            <el-timeline-item v-for="event in history.events" :key="event.eventKey" :timestamp="formatTime(event.ts)" placement="top">
              <div class="trace-history-event">
                <strong>{{ event.title }}</strong>
                <el-tag size="small" :type="historyEventType(event)">{{ $t(`traceability.eventTypes.${event.type}`) }}</el-tag>
                <el-tag v-if="event.type === 'capture' && event.status" size="small" :type="event.status === 'Acknowledged' ? 'success' : 'warning'" data-test="trace-history-capture-status">
                  {{ $t(`traceability.captureStates.${event.status}`) }}
                </el-tag>
                <el-tag v-if="event.outcome != null" size="small" :type="outcomeType(event.outcome)" data-test="trace-history-outcome">
                  {{ historyOutcomeLabel(event.outcome) }}
                </el-tag>
              </div>
              <div class="tiny muted">{{ event.detail }}</div>
            </el-timeline-item>
          </el-timeline>
          <el-empty v-if="!history.events.length" :description="$t('traceability.historyEmpty')" />
          <p v-if="historyOlderError" class="tiny danger" data-test="trace-history-older-error">{{ historyOlderError }}</p>
          <div v-if="history.page.hasMore" class="trace-history-older">
            <el-button :loading="historyLoadingOlder" data-test="trace-history-load-older" @click="loadOlder">{{ $t('traceability.loadOlder') }}</el-button>
          </div>
          <p v-else class="tiny muted" data-test="trace-history-complete">{{ $t('traceability.historyComplete') }}</p>
        </template>
      </template>
    </el-drawer>
    <el-dialog v-model="dialog" :title="$t(editId ? 'traceability.edit' : 'traceability.add')" width="min(680px, calc(100vw - 24px))" :before-close="editGuard.beforeClose" :close-on-click-modal="false" :close-on-press-escape="!saving" :show-close="!saving" @keydown="editGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon data-test="trace-form-error" />
      <el-alert v-if="listenOpenWarning" :title="$t('traceability.listenOpenWarning')" type="warning" :closable="false" show-icon data-test="trace-listen-open" />
      <el-form label-position="top" @submit.prevent="save">
        <div class="trace-form-grid">
          <el-form-item :label="$t('traceability.job')" required><el-input v-model="form.name" maxlength="100" data-test="trace-name" /></el-form-item>
          <el-form-item :label="$t('traceability.enabled')"><el-switch v-model="form.enabled" data-test="trace-enabled" /></el-form-item>
          <el-form-item :label="$t('traceability.device')" required>
            <el-select v-model="formDeviceId" filterable data-test="trace-device" @change="deviceChanged">
              <el-option v-for="device in deviceChoices" :key="device.id" :label="traceLabel(device)" :value="device.id" :disabled="!!traceBlock(device)" />
            </el-select>
          </el-form-item>
          <el-form-item :label="$t('traceability.trigger')" required><el-select v-model="form.triggerTagId" filterable data-test="trace-trigger"><el-option v-for="tag in triggerTags" :key="tag.id" :label="tag.name" :value="tag.id" /></el-select></el-form-item>
          <el-form-item :label="$t('traceability.cycleTag')">
            <el-select v-model="form.cycleTagId" clearable filterable data-test="trace-cycle-tag">
              <el-option v-for="tag in cycleTags" :key="tag.id" :label="tag.name" :value="tag.id" />
            </el-select>
          </el-form-item>
          <el-form-item :label="$t('traceability.duplicateCheck')"><el-switch v-model="form.duplicateCheckEnabled" data-test="trace-duplicate-check" /></el-form-item>
        </div>
        <template v-if="form.duplicateCheckEnabled">
          <el-form-item :label="$t('traceability.duplicateCheckWindow')"><el-input-number v-model="form.duplicateCheckWindowDays" :min="1" :max="3650" :step="1" data-test="trace-duplicate-window" /></el-form-item>
          <p class="tiny muted">{{ $t('traceability.duplicateCheckHint') }}</p>
        </template>
        <el-form-item :label="$t('traceability.snSource')" required>
          <el-radio-group v-model="form.snSource" class="trace-source-options" data-test="trace-source" @change="sourceChanged"><el-radio-button v-for="source in snSources" :key="source" :value="source">{{ sourceLabel(source) }}</el-radio-button></el-radio-group>
        </el-form-item>
        <template v-if="form.snSource === 'Plc'">
          <el-form-item :label="$t('traceability.snFormat')">
            <el-select v-model="form.snFormat" data-test="trace-sn-format" @change="form.snTagIds = []">
              <el-option value="Numeric" :label="$t('traceability.numeric')" />
              <el-option value="AsciiLowByteFirst" :label="$t('traceability.asciiLow')" />
              <el-option value="AsciiHighByteFirst" :label="$t('traceability.asciiHigh')" />
            </el-select>
          </el-form-item>
          <el-form-item :label="$t('traceability.snRegisters')" required>
            <el-select v-if="form.snFormat === 'Numeric'" :model-value="form.snTagIds[0]" filterable data-test="trace-sn-registers" @update:model-value="form.snTagIds = [$event]"><el-option v-for="tag in dataTags" :key="tag.id" :label="tag.name" :value="tag.id" /></el-select>
            <el-select v-else v-model="form.snTagIds" multiple filterable data-test="trace-sn-registers"><el-option v-for="tag in asciiTags" :key="tag.id" :label="tag.name" :value="tag.id" /></el-select>
          </el-form-item>
        </template>
        <el-form-item v-else :label="$t('traceability.scanExpiry')"><el-input-number v-model="form.scanExpirySeconds" :min="5" :max="3600" :step="30" /></el-form-item>
        <template v-if="isScanner(form.snSource)">
          <el-form-item v-if="form.snSource === 'Tcp'" :label="$t('traceability.tcpMode')">
            <el-radio-group v-model="form.scanner.tcpMode" data-test="trace-tcp-mode">
              <el-radio-button value="Client">{{ $t('traceability.tcpClient') }}</el-radio-button>
              <el-radio-button value="Server">{{ $t('traceability.tcpServer') }}</el-radio-button>
            </el-radio-group>
          </el-form-item>
          <div class="trace-form-grid">
            <template v-if="form.snSource === 'Tcp'">
              <el-form-item :label="$t(form.scanner.tcpMode === 'Client' ? 'traceability.tcpHost' : 'traceability.listenHost')" required><el-input v-model="form.scanner.host" maxlength="253" data-test="trace-tcp-host" /></el-form-item>
              <el-form-item :label="$t('traceability.port')" required><el-input-number v-model="form.scanner.port" :min="1" :max="65535" data-test="trace-tcp-port" /></el-form-item>
              <el-form-item v-if="form.scanner.tcpMode === 'Server'" :label="$t('traceability.allowedSources')" class="trace-allow-span">
                <el-input v-model="allowedSourcesText" type="textarea" :rows="3" :placeholder="$t('traceability.allowedSourcesHint')" data-test="trace-allowed-sources" />
                <p class="tiny muted">{{ $t('traceability.allowedSourcesHint') }}</p>
              </el-form-item>
            </template>
            <template v-else>
              <el-form-item :label="$t('traceability.serialPort')" required><el-input v-model="form.scanner.serialPort" maxlength="128" data-test="trace-serial-port" /></el-form-item>
              <el-form-item :label="$t('traceability.baudRate')" required><el-input-number v-model="form.scanner.baudRate" :min="300" :max="921600" data-test="trace-baud-rate" /></el-form-item>
              <el-form-item :label="$t('traceability.dataBits')"><el-select v-model="form.scanner.dataBits"><el-option v-for="bits in [5, 6, 7, 8]" :key="bits" :value="bits" :label="String(bits)" /></el-select></el-form-item>
              <el-form-item :label="$t('traceability.parity')"><el-select v-model="form.scanner.parity"><el-option v-for="parity in ['None', 'Odd', 'Even']" :key="parity" :value="parity" :label="$t('traceability.parity' + parity)" /></el-select></el-form-item>
              <el-form-item :label="$t('traceability.stopBits')"><el-select v-model="form.scanner.stopBits"><el-option value="One" label="1" /><el-option value="Two" label="2" /></el-select></el-form-item>
            </template>
            <el-form-item :label="$t('traceability.terminator')"><el-select v-model="form.scanner.terminator" data-test="trace-terminator"><el-option value="CrLf" label="CRLF" /><el-option value="Lf" label="LF" /><el-option value="Cr" label="CR" /></el-select></el-form-item>
            <el-form-item :label="$t('traceability.encoding')"><el-select v-model="form.scanner.encoding"><el-option value="Utf8" label="UTF-8" /><el-option value="Ascii" label="ASCII" /></el-select></el-form-item>
          </div>
        </template>
        <div class="trace-field-heading">
          <h3>{{ $t('traceability.fields') }}</h3>
          <el-tooltip :content="$t('traceability.addField')">
            <el-button
              :icon="Plus" :disabled="form.fields.length >= 64" :aria-label="$t('traceability.addField')" data-test="trace-add-field"
              @click="form.fields.push({ name: '', tagId: 0 })" />
          </el-tooltip>
        </div>
        <div v-for="(field, index) in form.fields" :key="index" class="trace-field-row">
          <el-input v-model="field.name" maxlength="100" :placeholder="$t('traceability.fieldName')" :aria-label="$t('traceability.fieldName')" :data-test="'trace-field-name-' + index" />
          <el-select v-model="field.tagId" filterable :placeholder="$t('traceability.tag')" :aria-label="$t('traceability.tag')" :data-test="'trace-field-tag-' + index"><el-option v-for="tag in dataTags" :key="tag.id" :label="tag.name" :value="tag.id" /></el-select>
          <el-tooltip :content="$t('traceability.remove')"><el-button :icon="Delete" :aria-label="$t('traceability.remove')" @click="removeField(index)" /></el-tooltip>
        </div>
        <h3>{{ $t('ux.trace.mappingTitle') }}</h3>
        <p class="tiny muted">{{ $t('ux.trace.mappingHint') }}</p>
        <el-form-item :label="$t('ux.trace.resultField')">
          <el-select v-model="outcomeFieldIndex" clearable :placeholder="$t('ux.trace.noMapping')" :aria-label="$t('ux.trace.resultField')" data-test="trace-outcome-field">
            <el-option v-for="(field, index) in form.fields" :key="index" :value="index" :label="field.name || $t('ux.trace.unnamedField', [index + 1])" :disabled="!field.name.trim() || !field.tagId" />
          </el-select>
        </el-form-item>
        <div v-if="outcomeFieldIndex !== undefined" class="trace-form-grid">
          <el-form-item :label="$t('ux.trace.passValue')" required><el-input-number v-model="outcomePassValue" data-test="trace-pass-value" /></el-form-item>
          <el-form-item :label="$t('ux.trace.failValue')" required><el-input-number v-model="outcomeFailValue" data-test="trace-fail-value" /></el-form-item>
        </div>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="editGuard.close()">{{ $t('traceability.cancel') }}</el-button><el-button :icon="Check" type="primary" :loading="saving" data-test="trace-save" @click="save">{{ $t('traceability.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="bindOpen" :title="$t('traceability.bindMaterialLot')" width="min(600px, calc(100vw - 24px))" :close-on-click-modal="false" data-test="trace-bind-lot-dialog">
      <p class="tiny muted">{{ $t('traceability.bindLotHint') }}</p>
      <el-alert v-if="bindError" :title="bindError" type="error" :closable="false" show-icon data-test="trace-bind-lot-error" />
      <el-form label-position="top" @submit.prevent="saveBindLot">
        <div class="trace-form-grid">
          <el-form-item :label="$t('traceability.lotNo')" required><el-input v-model="bindForm.lotNo" maxlength="100" data-test="trace-bind-lot-no" /></el-form-item>
          <el-form-item :label="$t('traceability.materialCode')"><el-input v-model="bindForm.materialCode" maxlength="100" data-test="trace-bind-material-code" /></el-form-item>
          <el-form-item :label="$t('traceability.materialName')"><el-input v-model="bindForm.materialName" maxlength="200" data-test="trace-bind-material-name" /></el-form-item>
          <el-form-item :label="$t('traceability.supplier')"><el-input v-model="bindForm.supplier" maxlength="200" data-test="trace-bind-supplier" /></el-form-item>
          <el-form-item :label="$t('traceability.jobOptional')">
            <el-select v-model="bindForm.jobId" clearable filterable :placeholder="$t('traceability.allJobs')">
              <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
            </el-select>
          </el-form-item>
          <el-form-item :label="$t('traceability.quantity')"><el-input-number v-model="bindForm.quantity" :min="0" :controls="false" data-test="trace-bind-quantity" /></el-form-item>
          <el-form-item :label="$t('traceability.unit')"><el-input v-model="bindForm.unit" maxlength="20" /></el-form-item>
        </div>
        <el-form-item :label="$t('traceability.note')"><el-input v-model="bindForm.note" type="textarea" :rows="2" maxlength="500" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button :disabled="bindSaving" @click="bindOpen = false">{{ $t('traceability.cancel') }}</el-button>
        <el-button type="primary" :loading="bindSaving" data-test="trace-bind-lot-save" @click="saveBindLot">{{ $t('traceability.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { Check, Delete, Download, Edit, Link, Plus, Refresh, Search } from '@element-plus/icons-vue'
import { ElMessage, ElMessageBox, type InputInstance } from 'element-plus'
import { useRoute, useRouter } from 'vue-router'
import { deviceApi, tagApi } from '../api'
import { errorMessage } from '../api/http'
import { useEditDialog } from '../composables/useEditDialog'
import { createQuerySync, queryNumber, queryRange, replaceQuery } from '../composables/routeQuery'
import {
  traceabilityApi, type SnSource, type TraceabilityAttempt, type TraceabilityDiagnosis,
  type TraceabilityDiagnosisFact, type TraceabilityFailureKind, type TraceabilityHistoryResponse, type TraceabilityJob, type TraceabilityJobInput,
  type TraceabilityPendingScan, type TraceabilityRecord, type TraceabilityRunKind, type TraceabilityScannerOptions,
  type TraceabilityOutcome, type TraceabilityQuery, type TraceabilityManualRecord,
  type TraceabilityCurvePoint, type TraceabilityInspectionItemView, type TraceabilityLotAffectedProducts,
  type TraceabilityProductOverview
} from '../api/traceability'
import { tr } from '../i18n'
import { useAuthStore } from '../stores/auth'
import type { Device, Tag } from '../types'
import { formatTime } from '../utils'
import { can } from '../access/policies'

const auth = useAuthStore()
const route = useRoute(), router = useRouter()
const querySync = createQuerySync(() => route.query, ['sn', 'cycleNo', 'jobId', 'outcome', 'from', 'to', 'page'])
const tab = ref('records')
const jobs = ref<TraceabilityJob[]>([]), devices = ref<Device[]>([]), tags = ref<Tag[]>([])
const metaError = ref(''), actionError = ref(''), queryError = ref(''), formError = ref('')
const metaLoading = ref(false), queryLoading = ref(false), saving = ref(false), scanning = ref(false)
const snQuery = ref(''), cycleNoQuery = ref(''), queryJobId = ref<number>(), range = ref<[Date, Date] | null>(null)
const queryOutcome = ref<TraceabilityOutcome | ''>('')
const repeatedOnly = ref(false)
const outcomes: TraceabilityOutcome[] = ['Passed', 'Failed', 'Unknown', 'NotEvaluated']
const failureKinds: TraceabilityFailureKind[] = ['MissingSn', 'Duplicate', 'ReadFailed', 'AwaitingPlc', 'PersistenceFailed', 'Interrupted', 'Other']
const outcomeFieldIndex = ref<number>()
const outcomePassValue = ref<number | undefined>(1), outcomeFailValue = ref<number | undefined>(2)
const outcomeLabel = (outcome: TraceabilityOutcome) => tr(`ux.trace.outcomes.${outcome}`)
const outcomeType = (outcome?: TraceabilityOutcome | null) => outcome === 'Passed' ? 'success' : outcome === 'Failed' ? 'danger' : outcome === 'Unknown' ? 'warning' : 'info'
const historyOutcomeLabel = (outcome: TraceabilityOutcome) => tr(`traceability.historyOutcomes.${outcome}`)
const runKindLabel = (kind: string) => tr(`traceability.runKinds.${kind}`)
const attemptKindLabel = (kind?: string) => tr(`traceability.attemptKinds.${kind || 'Capture'}`)
const manualSourceLabel = (source: string) => tr(`traceability.manualSources.${source}`)
const shortId = (id: string) => id.replace(/-/g, '').slice(0, 8)
const failureKindLabel = (kind: TraceabilityFailureKind) => tr(`traceability.failureKinds.${kind}`)
const failureTagType = (row: TraceabilityAttempt) => row.awaitingPlc ? 'warning' : row.failureKind === 'Duplicate' ? 'danger' : row.failureKind === 'MissingSn' ? 'warning' : 'info'
const historyEventType = (event: { type: string }) => event.type === 'captureFailure' ? 'danger' : event.type === 'disposition' ? 'warning' : 'info'
const diagnosisFactType = (fact: TraceabilityDiagnosisFact): 'success' | 'warning' | 'danger' | 'info' => {
  if (fact.kind === 'capture') return fact.state === 'Acknowledged' ? 'success' : 'warning'
  if (fact.kind === 'captureFailure') return fact.state === 'AwaitingPlc' ? 'warning' : 'danger'
  return fact.outcome === 'Passed' ? 'success' : fact.outcome === 'Failed' ? 'danger' : 'warning'
}
const diagnosisFactLabel = (fact: TraceabilityDiagnosisFact): string => {
  if (fact.kind === 'capture') return tr(`traceability.factStates.capture.${fact.state}`)
  if (fact.kind === 'captureFailure') return tr(`traceability.factStates.captureFailure.${fact.state}`)
  if (fact.kind === 'inspection') return tr('traceability.factInspection', [historyOutcomeLabel(fact.outcome ?? 'Unknown')])
  if (fact.kind === 'manual') return tr('traceability.factManual', [historyOutcomeLabel(fact.outcome ?? 'NotEvaluated')])
  return fact.title ?? fact.state
}
async function openHistory(sn: string): Promise<void> {
  const version = ++historyVersion
  historyOpen.value = true; historyLoading.value = true; historyError.value = ''; historyOlderError.value = ''
  historySn.value = sn; history.value = undefined
  try {
    const result = await traceabilityApi.history(sn, { limit: 100 })
    if (disposed || version !== historyVersion) return
    history.value = result
  } catch (error) {
    if (disposed || version !== historyVersion) return
    const detail = errorMessage(error, '')
    const title = tr('traceability.historyFailedFor', [sn])
    historyError.value = detail ? `${title}：${detail}` : title
  } finally {
    if (!disposed && version === historyVersion) historyLoading.value = false
  }
}
async function loadOlder(): Promise<void> {
  const current = history.value
  if (!current?.page.hasMore || historyLoadingOlder.value) return
  const version = historyVersion
  historyLoadingOlder.value = true; historyOlderError.value = ''
  try {
    const result = await traceabilityApi.history(historySn.value, {
      beforeTs: current.page.nextBeforeTs ?? undefined,
      beforeType: current.page.nextBeforeType ?? undefined,
      beforeEventKey: current.page.nextBeforeEventKey ?? undefined,
      limit: current.page.limit
    })
    if (disposed || version !== historyVersion) return
    const seen = new Set(current.events.map(event => event.eventKey))
    const older = result.events.filter(event => {
      if (seen.has(event.eventKey)) return false
      seen.add(event.eventKey); return true
    })
    history.value = { ...result, events: [...older, ...current.events] }
  } catch (error) {
    if (disposed || version !== historyVersion) return
    historyOlderError.value = errorMessage(error, tr('traceability.historyOlderFailed'))
  } finally {
    if (!disposed && version === historyVersion) historyLoadingOlder.value = false
  }
}
const versionOpen = ref(false), versionLoading = ref(false), versionSnapshot = ref('')
const versionJobId = ref(0), versionRevision = ref(0)
async function openVersion(jobId: number, revision: number): Promise<void> {
  versionJobId.value = jobId; versionRevision.value = revision; versionOpen.value = true
  versionLoading.value = true; versionSnapshot.value = ''
  try {
    const versions = await traceabilityApi.versions(jobId)
    const found = versions.find(item => item.revision === revision)
    versionSnapshot.value = found ? JSON.stringify(found.snapshot, null, 2) : tr('traceability.versionMissing')
  } catch (error) { versionSnapshot.value = errorMessage(error, tr('traceability.versionMissing')) }
  finally { versionLoading.value = false }
}
const records = ref<TraceabilityRecord[]>([]), total = ref(0), page = ref(1)
const manualRecords = ref<TraceabilityManualRecord[]>([]), manualTotal = ref(0), manualPage = ref(1)
const manualQuerySn = ref(''), manualQueryCycleNo = ref(''), manualQueryJobId = ref<number>()
const manualQueryRange = ref<[Date, Date] | null>(null)
const manualLoading = ref(false), manualError = ref('')
async function loadManualRecords(nextPage = 1): Promise<void> {
  if (disposed || manualLoading.value) return
  manualLoading.value = true; manualError.value = ''
  try {
    const result = await traceabilityApi.manualRecords({
      sn: manualQuerySn.value.trim() || undefined, cycleNo: manualQueryCycleNo.value.trim() || undefined,
      jobId: manualQueryJobId.value, from: manualQueryRange.value?.[0]?.getTime(),
      to: manualQueryRange.value?.[1]?.getTime(), page: nextPage, pageSize: 50
    })
    if (disposed) return
    manualRecords.value = result.items; manualTotal.value = result.total; manualPage.value = nextPage
  } catch (error) {
    if (!disposed) manualError.value = errorMessage(error, tr('traceability.loadFailed'))
  } finally {
    if (!disposed) manualLoading.value = false
  }
}
const diagnosis = ref<TraceabilityDiagnosis | null>(null)
const diagnosisTone = computed<'success' | 'warning' | 'danger' | 'info'>(() => {
  switch (diagnosis.value?.state) {
    case 'RecordFound': return 'success'
    case 'SavedAwaitingPlc': return 'warning'
    case 'DuplicateBlocked': return 'danger'
    case 'ScanReceivedNotTriggered': return 'warning'
    case 'CaptureFailed': return 'danger'
    case 'HistoryOnly': return 'warning'
    case 'ScanWithoutCapture': return 'warning'
    default: return 'info'
  }
})
const diagnosisTitle = computed(() => diagnosis.value ? tr(`traceability.diagnosisStates.${diagnosis.value.state}`) : '')
const pendingScans = ref<TraceabilityPendingScan[]>([])
async function loadDiagnosis(sn: string, version: number): Promise<void> {
  try {
    const result = await traceabilityApi.history(sn, { limit: 5 })
    if (disposed || version !== queryVersion) return
    diagnosis.value = result.diagnosis
  } catch {
    if (disposed || version !== queryVersion) return
    diagnosis.value = null
  }
}
async function loadPendingScans(): Promise<void> {
  try { pendingScans.value = await traceabilityApi.pendingScans() } catch { pendingScans.value = [] }
}
const attempts = ref<TraceabilityAttempt[]>([]), attemptTotal = ref(0), attemptPage = ref(1)
const attemptSn = ref(''), attemptCycleNo = ref(''), attemptJobId = ref<number>(), attemptKind = ref<TraceabilityFailureKind | ''>('')
const attemptId = ref<string>()
const focusedAttempt = computed(() => attemptId.value ? attempts.value.find(row => row.id === attemptId.value) : undefined)
const attemptRange = ref<[Date, Date] | null>(null), attemptLoading = ref(false), attemptError = ref('')
let attemptVersion = 0
type RecordConditions = Omit<TraceabilityQuery, 'page' | 'pageSize'>
interface DisplayedQuery { conditions: RecordConditions; key: string; jobName: string; generatedAt: number }
const currentConditions = computed<RecordConditions>(() => ({
  sn: snQuery.value.trim() || undefined, cycleNo: cycleNoQuery.value.trim() || undefined, jobId: queryJobId.value,
  from: range.value?.[0]?.getTime(), to: range.value?.[1]?.getTime(), outcome: queryOutcome.value || undefined,
  repeatedOnly: repeatedOnly.value || undefined
}))
const conditionKey = computed(() => JSON.stringify(currentConditions.value))
const displayedQuery = ref<DisplayedQuery | null>(null)
const pendingConditions = computed(() => !!displayedQuery.value && displayedQuery.value.key !== conditionKey.value)
const resultContext = computed(() => {
  const result = displayedQuery.value
  if (!result) return ''
  const { sn, cycleNo, from, to, outcome } = result.conditions
  const time = from == null || to == null ? tr('traceQueryReview.allTime') : `${formatTime(from)} ~ ${formatTime(to)}`
  const snLabel = sn ?? tr('traceQueryReview.allSn')
  return tr('traceQueryReview.resultContext', [cycleNo ? `${snLabel} · ${cycleNo}` : snLabel, result.jobName,
    outcome ? outcomeLabel(outcome) : tr('ux.trace.allOutcomes'), time, page.value, total.value, formatTime(result.generatedAt)])
})
const scanJobId = ref<number>(), scanSn = ref(''), scanCycleNo = ref(''), scanInput = ref<InputInstance>()
const scanRunKind = ref<TraceabilityRunKind>('Normal'), scanOriginalRecordId = ref<number>()
const originalChoices = ref<TraceabilityRecord[]>([])
const historyOpen = ref(false), historyLoading = ref(false), history = ref<TraceabilityHistoryResponse>()
const historySn = ref(''), historyError = ref(''), historyOlderError = ref(''), historyLoadingOlder = ref(false)
let historyVersion = 0
const overviewSn = ref(''), overview = ref<TraceabilityProductOverview | null>(null)
const overviewLoading = ref(false), overviewError = ref(''), reportLoading = ref<'' | 'pdf' | 'xlsx'>('')
let overviewVersion = 0
const bindOpen = ref(false), bindSaving = ref(false), bindError = ref('')
const bindForm = reactive({
  lotNo: '', materialCode: '', materialName: '', supplier: '',
  jobId: undefined as number | undefined, quantity: undefined as number | undefined, unit: '', note: ''
})
const lotQuery = ref(''), lotLoading = ref(false), lotError = ref(''), lotSearched = ref(false), lotPage = ref(1)
const lotResult = ref<TraceabilityLotAffectedProducts | null>(null)
const formatNumber = (value: number | null | undefined): string => {
  if (value == null || !Number.isFinite(value)) return '-'
  if (Number.isInteger(value)) return String(value)
  return value.toFixed(4).replace(/0+$/, '').replace(/\.$/, '')
}
const outcomeStatusLabel = (value?: string | null): string => tr(`traceability.outcomeStatuses.${value || 'Unknown'}`)
const outcomeTagType = (value?: string | null): 'success' | 'danger' | 'warning' | 'info' => {
  if (value === 'Passed') return 'success'
  if (value === 'Failed' || value === 'Scrap') return 'danger'
  if (value === 'Rework' || value === 'Pending' || value === 'NotEvaluated' || value === 'Unknown') return 'warning'
  return 'info'
}
const operatorRoleLabel = (role: string): string => {
  const key = `traceability.operatorRoles.${role}`
  const label = tr(key)
  return label === key ? tr('traceability.operatorRoles.other') : label
}
const reworkTypeLabel = (type: string): string => {
  const key = `traceability.reworkTypes.${type}`
  const label = tr(key)
  return label === key ? type : label
}
const visionSourceLabel = (source: string): string => source === 'Capture' ? tr('traceability.visionSourceCapture') : tr('traceability.visionSourceInspection')
const toleranceText = (item: TraceabilityInspectionItemView): string => {
  const lower = item.lowerTolerance, upper = item.upperTolerance
  if (lower == null && upper == null) return '-'
  if (lower != null && upper != null) return `${formatNumber(lower)} ~ ${formatNumber(upper)}`
  return lower != null ? `≥ ${formatNumber(lower)}` : `≤ ${formatNumber(upper)}`
}
function curvePath(points: TraceabilityCurvePoint[]): string {
  if (!points.length) return ''
  const values = points.map(point => point.value)
  const min = Math.min(...values), max = Math.max(...values), span = max - min || 1
  return points.map((point, index) => {
    const x = points.length === 1 ? 120 : index * 240 / (points.length - 1)
    const y = 54 - ((point.value - min) / span) * 46
    return `${index === 0 ? 'M' : 'L'}${x.toFixed(1)},${y.toFixed(1)}`
  }).join(' ')
}
async function loadOverview(value?: string): Promise<void> {
  const sn = (value ?? overviewSn.value).trim()
  if (!sn) return
  overviewSn.value = sn
  const version = ++overviewVersion
  overviewLoading.value = true; overviewError.value = ''
  try {
    const result = await traceabilityApi.overview(sn)
    if (disposed || version !== overviewVersion) return
    overview.value = result
  } catch (error) {
    if (disposed || version !== overviewVersion) return
    overview.value = null
    overviewError.value = errorMessage(error, tr('traceability.overviewFailed'))
  } finally {
    if (!disposed && version === overviewVersion) overviewLoading.value = false
  }
}
async function openLifecycle(sn: string): Promise<void> {
  historyOpen.value = false
  tab.value = 'lifecycle'
  overviewSn.value = sn
  await loadOverview(sn)
}
async function exportOverview(format: 'pdf' | 'xlsx'): Promise<void> {
  const current = overview.value
  if (!current?.found || reportLoading.value) return
  reportLoading.value = format
  try {
    const blob = await traceabilityApi.exportReport(current.sn, format)
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = `traceability-${current.sn.replace(/[^A-Za-z0-9_-]/g, '_')}.${format}`
    document.body.appendChild(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
    ElMessage.success(tr('traceability.reportGenerated'))
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('traceability.exportFailed')))
  } finally {
    reportLoading.value = ''
  }
}
function openBindLot(): void {
  bindError.value = ''
  bindForm.lotNo = ''; bindForm.materialCode = ''; bindForm.materialName = ''; bindForm.supplier = ''
  bindForm.jobId = undefined; bindForm.quantity = undefined; bindForm.unit = ''; bindForm.note = ''
  bindOpen.value = true
}
async function saveBindLot(): Promise<void> {
  const current = overview.value
  const lotNo = bindForm.lotNo.trim()
  if (!current?.found || !lotNo) {
    bindError.value = tr('traceability.bindRequired')
    return
  }
  bindSaving.value = true; bindError.value = ''
  try {
    await traceabilityApi.bindMaterialLot({
      lotNo, sn: current.sn, jobId: bindForm.jobId,
      materialCode: bindForm.materialCode.trim() || null, materialName: bindForm.materialName.trim() || null,
      supplier: bindForm.supplier.trim() || null, quantity: bindForm.quantity ?? null,
      unit: bindForm.unit.trim() || null, note: bindForm.note.trim() || null
    })
    bindOpen.value = false
    ElMessage.success(tr('traceability.bindSaved'))
    await loadOverview(current.sn)
  } catch (error) {
    bindError.value = errorMessage(error, tr('traceability.bindFailed'))
  } finally {
    bindSaving.value = false
  }
}
async function searchLot(nextPage = 1): Promise<void> {
  const lotNo = lotQuery.value.trim()
  if (!lotNo || lotLoading.value) return
  lotLoading.value = true; lotError.value = ''; lotSearched.value = true
  try {
    const result = await traceabilityApi.lotProducts(lotNo, { page: nextPage, pageSize: 20 })
    if (disposed) return
    lotResult.value = result; lotPage.value = nextPage
  } catch (error) {
    if (disposed) return
    lotResult.value = null
    const status = (error as { response?: { status?: number } })?.response?.status
    lotError.value = status === 404 ? tr('traceability.lotNotFound') : errorMessage(error, tr('traceability.lotSearchFailed'))
  } finally {
    if (!disposed) lotLoading.value = false
  }
}
const historyRange = computed(() => {
  const events = history.value?.events ?? []
  if (!events.length) return null
  return { start: events[0]!.ts, end: events[events.length - 1]!.ts }
})
function clearAttemptFocus(): void {
  attemptId.value = undefined; attemptSn.value = ''
  replaceQuery(router, route.query, { attemptId: undefined, attemptSn: undefined })
  void loadAttempts(1)
}
const clock = ref(Date.now())
const scanJobs = computed(() => jobs.value.filter(job => job.enabled && job.snSource !== 'Plc' && job.canScan))
const selectedScanJob = computed(() => scanJobs.value.find(job => job.id === scanJobId.value))
const pendingSn = computed(() => selectedScanJob.value?.status.scanExpiresTs && selectedScanJob.value.status.scanExpiresTs > clock.value ? selectedScanJob.value.status.pendingSn : null)
type ScanTone = 'idle' | 'ready' | 'active' | 'success' | 'warning' | 'danger'
type TagType = 'primary' | 'success' | 'info' | 'warning' | 'danger'
const scanState = computed(() => {
  const state = selectedScanJob.value?.status.state ?? 'idle'
  const fallback: { title: string; hint: string; badge: string; tagType: TagType; tone: ScanTone } = {
    title: tr('traceability.scanStates.idle.title'), hint: tr('traceability.scanStates.idle.hint'),
    badge: tr('traceability.scanStates.idle.badge'), tagType: 'info', tone: 'idle'
  }
  const map: Record<string, typeof fallback> = {
    idle: fallback,
    ready: { title: tr('traceability.scanStates.ready.title'), hint: tr('traceability.scanStates.ready.hint'), badge: tr('traceability.scanStates.ready.badge'), tagType: 'primary', tone: 'ready' },
    capturing: { title: tr('traceability.scanStates.capturing.title'), hint: tr('traceability.scanStates.capturing.hint'), badge: tr('traceability.scanStates.capturing.badge'), tagType: 'warning', tone: 'active' },
    awaitingReply: { title: tr('traceability.scanStates.awaitingReply.title'), hint: tr('traceability.scanStates.awaitingReply.hint'), badge: tr('traceability.scanStates.awaitingReply.badge'), tagType: 'warning', tone: 'active' },
    completed: { title: tr('traceability.scanStates.completed.title'), hint: tr('traceability.scanStates.completed.hint'), badge: tr('traceability.scanStates.completed.badge'), tagType: 'success', tone: 'success' },
    failed: { title: tr('traceability.scanStates.failed.title'), hint: tr('traceability.scanStates.failed.hint'), badge: tr('traceability.scanStates.failed.badge'), tagType: 'danger', tone: 'danger' },
    error: { title: tr('traceability.scanStates.error.title'), hint: tr('traceability.scanStates.error.hint'), badge: tr('traceability.scanStates.error.badge'), tagType: 'danger', tone: 'danger' },
    offline: { title: tr('traceability.scanStates.offline.title'), hint: tr('traceability.scanStates.offline.hint'), badge: tr('traceability.scanStates.offline.badge'), tagType: 'warning', tone: 'warning' }
  }
  return map[state] ?? fallback
})
const remainingText = computed(() => {
  const expires = selectedScanJob.value?.status.scanExpiresTs
  if (!pendingSn.value || expires == null) return '-'
  const remain = Math.max(0, expires - clock.value)
  if (remain <= 0) return tr('traceability.expired')
  const seconds = Math.ceil(remain / 1000)
  return `${String(Math.floor(seconds / 60)).padStart(2, '0')}:${String(seconds % 60).padStart(2, '0')}`
})
const canConfigure = computed(() => can(auth.user, 'Configure') && can(auth.user, 'Control'))
const canControl = computed(() => can(auth.user, 'Control'))
const traceProtocols = ['ModbusTcp', 'ModbusRtu', 'ModbusAscii', 'ModbusRtuOverTcp', 'SiemensS7', 'MitsubishiMc', 'OmronFins', 'EtherNetIp', 'Inovance', 'Xinje', 'Delta']
const deviceChoices = computed(() => devices.value.filter(device => can(auth.user, 'Configure', device.areaId) && can(auth.user, 'Control', device.areaId)))
function traceBlock(device: { id: number; protocol: string; gatewayId?: number | null }): string {
  if (traceProtocols.includes(device.protocol)) return ''
  return tr('traceability.blocked', [device.id, device.protocol, device.gatewayId ? tr('traceability.viaGateway', [device.gatewayId]) : ''])
}
function traceLabel(device: { id: number; name: string; protocol: string; gatewayId?: number | null }): string {
  const block = traceBlock(device)
  return block ? `${device.name}（${tr('traceability.collectible')}）— ${block}` : `${device.name}（${tr('traceability.traceable')}）`
}
const dialog = ref(false), editId = ref<number>(), formDeviceId = ref<number>()
const snSources: SnSource[] = ['Plc', 'WebScan', 'Tcp', 'Serial']
const scannerDefaults = (): TraceabilityScannerOptions => ({ tcpMode: 'Client', host: '127.0.0.1', port: 9004, serialPort: 'COM1', baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One', terminator: 'CrLf', encoding: 'Utf8', allowedSources: [] })
const blank = (): TraceabilityJobInput => ({ name: '', enabled: false, triggerTagId: 0, cycleTagId: null, snSource: 'Plc', snFormat: 'Numeric', snTagIds: [], fields: [{ name: '', tagId: 0 }], scanExpirySeconds: 300, revision: 0, scanner: scannerDefaults(), duplicateCheckEnabled: false, duplicateCheckWindowDays: 10 })
const form = reactive<TraceabilityJobInput>(blank())
const manualOpen = ref(false), manualSaving = ref(false)
const manualForm = reactive<{
  sn: string; jobId?: number; capturedAt: Date; cycleNo: string; reason: string; source: string; originalRecordId?: number
  values: { name: string; tagId: number; value: number; unit: string }[]
}>({ sn: '', capturedAt: new Date(), cycleNo: '', reason: '', source: 'Manual', values: [{ name: '', tagId: 0, value: 0, unit: '' }] })
const manualTags = computed(() => {
  const job = jobs.value.find(item => item.id === manualForm.jobId)
  const deviceId = tags.value.find(tag => tag.id === job?.triggerTagId)?.deviceId
  return tags.value.filter(tag => tag.deviceId === deviceId && (!tag.kind || tag.kind === 'Physical'))
})
function openManual(): void {
  manualForm.sn = snQuery.value.trim(); manualForm.jobId = queryJobId.value ?? jobs.value[0]?.id
  manualForm.capturedAt = new Date(); manualForm.cycleNo = ''; manualForm.reason = ''; manualForm.source = 'Manual'; manualForm.originalRecordId = undefined
  manualForm.values = [{ name: '', tagId: 0, value: 0, unit: '' }]
  manualOpen.value = true
}
async function saveManual(): Promise<void> {
  if (manualSaving.value) return
  if (!manualForm.sn.trim() || !manualForm.jobId || !manualForm.reason.trim()
    || manualForm.values.some(value => !value.name.trim() || !value.tagId || !Number.isFinite(value.value))) {
    actionError.value = tr('traceability.manualRequired'); return
  }
  manualSaving.value = true; actionError.value = ''
  try {
    await traceabilityApi.createManualRecord({
      sn: manualForm.sn.trim(), jobId: manualForm.jobId, ts: manualForm.capturedAt.getTime(),
      values: manualForm.values.map(value => ({ name: value.name.trim(), tagId: value.tagId, value: value.value, unit: value.unit.trim() || null })),
      outcome: 'NotEvaluated', source: manualForm.source, reason: manualForm.reason.trim(),
      originalRecordId: manualForm.originalRecordId ?? null, cycleNo: manualForm.cycleNo.trim() || null
    })
    manualOpen.value = false
    ElMessage.success(tr('traceability.manualSaved'))
    if (tab.value === 'manualRecords') void loadManualRecords(1)
    await openHistory(manualForm.sn.trim())
  } catch (error) { actionError.value = errorMessage(error, tr('traceability.manualFailed')) }
  finally { manualSaving.value = false }
}

const allowedSourcesText = computed({
  get: () => (form.scanner.allowedSources ?? []).join('\n'),
  set: (value: string) => { form.scanner.allowedSources = value.split(/[\s,;]+/).map(item => item.trim()).filter(Boolean) }
})
const isLoopbackHost = (host: string) => ['127.0.0.1', '::1', '0:0:0:0:0:0:0:1', 'localhost'].includes((host || '').trim().toLowerCase())
const listenOpenWarning = computed(() => form.snSource === 'Tcp' && form.scanner.tcpMode === 'Server' && !isLoopbackHost(form.scanner.host) && !(form.scanner.allowedSources ?? []).length)

const physicalTags = computed(() => tags.value.filter(tag => tag.deviceId === formDeviceId.value && (!tag.kind || tag.kind === 'Physical')))
const triggerTags = computed(() => physicalTags.value.filter(tag => tag.writable && tag.dataType !== 'Bool' && tag.scale === 1 && tag.offset === 0))
const cycleTags = computed(() => physicalTags.value.filter(tag => tag.id !== form.triggerTagId && tag.dataType !== 'Bool' && tag.dataType !== 'String'))
const dataTags = computed(() => physicalTags.value.filter(tag => tag.id !== form.triggerTagId))
const asciiTags = computed(() => dataTags.value.filter(tag => tag.dataType === 'UInt16' && tag.scale === 1 && tag.offset === 0))
const tagName = (id: number) => tags.value.find(tag => tag.id === id)?.name ?? `#${id}`
const stateLabel = (state: string) => tr(`traceability.states.${state}`)
const sourceLabel = (source: SnSource) => tr(`traceability.${({ Plc: 'plc', WebScan: 'webScan', Tcp: 'tcp', Serial: 'serial' })[source]}`)
const isScanner = (source?: SnSource) => source === 'Tcp' || source === 'Serial'
const scannerStateLabel = (state?: string) => tr(`traceability.scannerStates.${state || 'stopped'}`)
let timer: ReturnType<typeof setTimeout> | undefined
let disposed = false
let queryVersion = 0

async function loadMeta() {
  if (metaLoading.value) return
  metaLoading.value = true
  try {
    const [nextJobs, nextDevices, nextTags] = await Promise.all([traceabilityApi.jobs(), deviceApi.list(), tagApi.list()])
    jobs.value = nextJobs; devices.value = nextDevices; tags.value = nextTags
    metaError.value = ''; clock.value = Date.now()
    if (!scanJobs.value.some(job => job.id === scanJobId.value)) scanJobId.value = scanJobs.value[0]?.id
    void loadPendingScans()
  } catch (error) { metaError.value = errorMessage(error, tr('traceability.loadFailed')) }
  finally { metaLoading.value = false }
}
async function poll() {
  if (disposed) return
  if (tab.value !== 'records' && !metaLoading.value) {
    try { jobs.value = await traceabilityApi.jobs(); metaError.value = ''; clock.value = Date.now() }
    catch (error) { metaError.value = errorMessage(error, tr('traceability.loadFailed')) }
  }
  if (!disposed) timer = setTimeout(poll, 2000)
}
watch(conditionKey, () => {
  queryVersion++; queryLoading.value = false; queryError.value = ''; diagnosis.value = null
}, { flush: 'sync' })
async function query(nextPage = 1) {
  if (disposed || queryLoading.value) return
  const conditions = { ...currentConditions.value }
  if (range.value && (!Number.isFinite(conditions.from) || !Number.isFinite(conditions.to) || conditions.from! > conditions.to!)) {
    queryError.value = tr('traceQueryReview.invalidRange'); return
  }
  await queryRecords(conditions, nextPage)
}
function changePage(nextPage: number): void {
  if (queryLoading.value || pendingConditions.value || !displayedQuery.value || nextPage === page.value) return
  void queryRecords({ ...displayedQuery.value.conditions }, nextPage)
}
async function queryRecords(conditions: RecordConditions, nextPage: number) {
  if (disposed) return
  const version = ++queryVersion
  const key = JSON.stringify(conditions)
  const jobName = conditions.jobId == null ? tr('traceability.allJobs') : jobs.value.find(job => job.id === conditions.jobId)?.name ?? `#${conditions.jobId}`
  queryLoading.value = true; queryError.value = ''; diagnosis.value = null
  try {
    const result = await traceabilityApi.records({ ...conditions, page: nextPage, pageSize: 50 })
    if (disposed || version !== queryVersion) return
    records.value = result.items; total.value = result.total; page.value = nextPage
    displayedQuery.value = { conditions, key, jobName, generatedAt: Date.now() }
    if (!result.items.length && conditions.sn) void loadDiagnosis(conditions.sn, version)
    syncRouteQuery(conditions, nextPage)
  } catch (error) { if (!disposed && version === queryVersion) queryError.value = errorMessage(error, tr('traceability.queryFailed')) }
  finally { if (!disposed && version === queryVersion) queryLoading.value = false }
}
async function bindScan() {
  const job = selectedScanJob.value
  if (!job || job.snSource !== 'WebScan' || pendingSn.value || !scanSn.value.trim() || scanning.value) return
  scanning.value = true; actionError.value = ''
  try {
    job.status = await traceabilityApi.scan(job.id, scanSn.value.trim(), scanRunKind.value, scanOriginalRecordId.value ?? null, scanCycleNo.value.trim() || null)
    scanSn.value = ''; clock.value = Date.now(); void loadPendingScans()
  }
  catch (error) { actionError.value = errorMessage(error, tr('traceability.scanFailed')) }
  finally { scanning.value = false }
}
async function loadAttempts(nextPage = 1): Promise<void> {
  if (disposed) return
  const version = ++attemptVersion
  attemptLoading.value = true; attemptError.value = ''
  try {
    const result = await traceabilityApi.attempts({
      sn: attemptSn.value.trim() || undefined, cycleNo: attemptCycleNo.value.trim() || undefined,
      jobId: attemptJobId.value, kind: attemptKind.value || undefined,
      attemptId: attemptId.value,
      from: attemptRange.value?.[0]?.getTime(), to: attemptRange.value?.[1]?.getTime(), page: nextPage, pageSize: 50
    })
    if (disposed || version !== attemptVersion) return
    attempts.value = result.items; attemptTotal.value = result.total; attemptPage.value = nextPage
  } catch (error) {
    if (!disposed && version === attemptVersion) attemptError.value = errorMessage(error, tr('traceability.loadFailed'))
  } finally {
    if (!disposed && version === attemptVersion) attemptLoading.value = false
  }
}
async function loadOriginalChoices(): Promise<void> {
  const sn = pendingSn.value || scanSn.value.trim()
  if (!sn) { originalChoices.value = []; return }
  try {
    const result = await traceabilityApi.records({ sn, jobId: selectedScanJob.value?.id, page: 1, pageSize: 50 })
    originalChoices.value = result.items
  } catch { originalChoices.value = [] }
}
async function clearScan() {
  const job = selectedScanJob.value
  if (!job || scanning.value) return
  try {
    await ElMessageBox.confirm(tr('traceability.clearConfirm', [job.status.pendingSn ?? '']), tr('traceability.clearScan'),
      { type: 'warning', confirmButtonText: tr('traceability.clear'), cancelButtonText: tr('traceability.cancel') })
  } catch { return }
  scanning.value = true; actionError.value = ''
  try { await traceabilityApi.clear(job.id); await loadMeta(); await nextTick(); scanInput.value?.focus() }
  catch (error) { actionError.value = errorMessage(error, tr('traceability.scanFailed')) }
  finally { scanning.value = false }
}
function edit(job?: TraceabilityJob) {
  formError.value = ''; editId.value = job?.id
  Object.assign(form, job ? { name: job.name, enabled: job.enabled, triggerTagId: job.triggerTagId, cycleTagId: job.cycleTagId ?? null, snSource: job.snSource, snFormat: job.snFormat, snTagIds: [...job.snTagIds], fields: job.fields.map(field => ({ ...field })), scanExpirySeconds: job.scanExpirySeconds, revision: job.revision, scanner: { ...scannerDefaults(), ...job.scanner, allowedSources: [...(job.scanner?.allowedSources ?? [])] }, duplicateCheckEnabled: job.duplicateCheckEnabled, duplicateCheckWindowDays: job.duplicateCheckWindowDays || 10 } : blank())
  const mappedIndex = form.fields.findIndex(field => field.outcomeMapping)
  outcomeFieldIndex.value = mappedIndex < 0 ? undefined : mappedIndex
  outcomePassValue.value = form.fields[mappedIndex]?.outcomeMapping?.passValue ?? 1
  outcomeFailValue.value = form.fields[mappedIndex]?.outcomeMapping?.failValue ?? 2
  formDeviceId.value = job ? tags.value.find(tag => tag.id === job.triggerTagId)?.deviceId ?? undefined : undefined
  dialog.value = true
}
function deviceChanged() { form.triggerTagId = 0; form.cycleTagId = null; form.snTagIds = []; form.fields = [{ name: '', tagId: 0 }]; outcomeFieldIndex.value = undefined }
function removeField(index: number) {
  form.fields.splice(index, 1)
  if (outcomeFieldIndex.value === index) outcomeFieldIndex.value = undefined
  else if (outcomeFieldIndex.value !== undefined && outcomeFieldIndex.value > index) outcomeFieldIndex.value--
}
function sourceChanged() { form.snTagIds = []; form.snFormat = 'Numeric' }
// 追溯任务字段多，误关弹窗代价高：接入未保存确认与 Ctrl+Enter 保存。
const editGuard = useEditDialog({
  visible: dialog,
  saving,
  snapshot: () => JSON.stringify({ editId: editId.value, deviceId: formDeviceId.value, form, outcomeFieldIndex: outcomeFieldIndex.value, outcomePassValue: outcomePassValue.value, outcomeFailValue: outcomeFailValue.value }),
  save
})
async function save() {
  if (saving.value) return
  formError.value = ''
  if (!form.name.trim() || !form.triggerTagId || !form.fields.length || form.fields.some(field => !field.tagId || !field.name.trim()) || form.snSource === 'Plc' && !form.snTagIds.length) { formError.value = tr('traceability.required'); return }
  const resultIndex = outcomeFieldIndex.value, passValue = outcomePassValue.value, failValue = outcomeFailValue.value
  if (resultIndex !== undefined && (!form.fields[resultIndex] || typeof passValue !== 'number' || typeof failValue !== 'number' || !Number.isFinite(passValue) || !Number.isFinite(failValue) || passValue === failValue)) {
    formError.value = tr('ux.trace.invalidMapping'); return
  }
  const fields = form.fields.map((field, index) => ({ name: field.name.trim(), tagId: field.tagId,
    ...(index === resultIndex && typeof passValue === 'number' && typeof failValue === 'number' ? { outcomeMapping: { passValue, failValue } } : {}) }))
  saving.value = true
  try {
    await traceabilityApi.save(editId.value, { ...form, name: form.name.trim(), snTagIds: form.snSource === 'Plc' ? [...form.snTagIds] : [], fields })
    dialog.value = false; await loadMeta()
  } catch (error) { formError.value = errorMessage(error, tr('traceability.saveFailed')) }
  finally { saving.value = false }
}
watch(scanRunKind, (kind) => { if (kind === 'Normal') scanOriginalRecordId.value = undefined; else void loadOriginalChoices() })
watch([tab, scanJobId], async () => {
  scanSn.value = ''; scanCycleNo.value = ''; actionError.value = ''; attemptError.value = ''
  await nextTick()
  if (tab.value === 'scan') { scanInput.value?.focus(); void loadPendingScans() }
  if (tab.value === 'attempts') void loadAttempts(1)
  if (tab.value === 'manualRecords') void loadManualRecords(1)
})
watch(scanJobs, available => { if (!available.some(job => job.id === scanJobId.value)) scanJobId.value = available[0]?.id })
watch(pendingSn, async (value, previous) => { if (!value && previous) { await nextTick(); scanInput.value?.focus() } })
function applyRouteQuery(): number {
  const q = route.query
  if (typeof q.sn === 'string') snQuery.value = q.sn
  cycleNoQuery.value = typeof q.cycleNo === 'string' ? q.cycleNo : ''
  queryJobId.value = queryNumber(q.jobId)
  queryOutcome.value = outcomes.includes(q.outcome as TraceabilityOutcome) ? q.outcome as TraceabilityOutcome : ''
  range.value = queryRange(q)
  return Math.max(1, Math.trunc(queryNumber(q.page) ?? 1))
}
function syncRouteQuery(conditions: RecordConditions, nextPage: number): void {
  const patch = { sn: conditions.sn, cycleNo: conditions.cycleNo, jobId: conditions.jobId, outcome: conditions.outcome,
    from: conditions.from, to: conditions.to, page: nextPage > 1 ? nextPage : undefined }
  querySync.note(route.query, patch)
  replaceQuery(router, route.query, patch)
}
watch(() => route.fullPath, () => {
  if (!querySync.changed()) return
  void query(applyRouteQuery())
})
let clockTimer: ReturnType<typeof setInterval> | undefined
onMounted(async () => {
  if (route.query.tab === 'attempts') {
    tab.value = 'attempts'
    if (typeof route.query.attemptSn === 'string') attemptSn.value = route.query.attemptSn
    if (typeof route.query.attemptId === 'string') attemptId.value = route.query.attemptId
  }
  const initialPage = applyRouteQuery()
  await Promise.all([loadMeta(), query(initialPage)])
  if (!disposed) { timer = setTimeout(poll, 2000); clockTimer = setInterval(() => { clock.value = Date.now() }, 1000) }
  if (route.query.history === '1' && typeof route.query.sn === 'string') void openHistory(route.query.sn)
  if (route.query.tab === 'lifecycle') {
    tab.value = 'lifecycle'
    if (typeof route.query.sn === 'string' && route.query.sn.trim()) {
      overviewSn.value = route.query.sn.trim()
      void loadOverview(overviewSn.value)
    }
  }
})
onBeforeUnmount(() => { disposed = true; if (timer) clearTimeout(timer); if (clockTimer) clearInterval(clockTimer); queryVersion++; overviewVersion++ })
</script>

<style scoped>
.traceability-page { min-width: 0; }
.trace-heading, .trace-field-heading { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
.trace-heading h2 { margin: 0; font-size: 20px; }
.trace-field-heading h3 { font-size: 15px; }
.trace-filters { display: flex; flex-wrap: wrap; gap: 10px; margin-bottom: 16px; }
.trace-filters > .el-input { width: 260px; }
.trace-filters > .el-select { width: 200px; }
.trace-filters :deep(.el-date-editor) { max-width: 100%; width: 360px; flex-grow: 0; }
.trace-result-context { margin: 0 0 12px; color: var(--scada-text-secondary); overflow-wrap: anywhere; }
.trace-error-context { margin: 4px 0 0; }
.trace-actions { display: flex; gap: 8px; margin-bottom: 10px; }
.trace-page-hint { margin: 0 0 10px; }
.trace-status-card { border: 1px solid var(--el-border-color); border-radius: 8px; padding: 14px; display: grid; gap: 12px; }
.trace-status-card.is-ready { border-color: var(--el-color-primary); }
.trace-status-card.is-warning { border-color: var(--el-color-warning); }
.trace-status-card.is-danger { border-color: var(--el-color-danger); }
.trace-status-head { display: flex; justify-content: space-between; gap: 12px; align-items: flex-start; }
.trace-status-title { font-size: 16px; font-weight: 600; }
.trace-status-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 10px 16px; }
.trace-status-grid > div { display: flex; flex-direction: column; gap: 2px; }
.trace-manual-row { grid-template-columns: minmax(0, 1.1fr) minmax(0, 1.1fr) minmax(0, 0.8fr) minmax(0, 0.6fr) 40px; }
.trace-history-loading { min-height: 160px; }
.trace-history-batch { margin-bottom: 16px; }
.trace-history-timeline { padding-top: 8px; }
.trace-history-event { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.trace-history-older { margin-top: 12px; }
.trace-diagnosis-facts { margin: 6px 0 0; padding-left: 0; list-style: none; display: grid; gap: 6px; }
.trace-diagnosis-facts li { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.trace-occurrence { margin-left: 6px; }
.trace-sn-link { padding: 0; }
.trace-scan { display: grid; gap: 16px; max-width: 640px; padding: 8px 0; }
.trace-scan-input { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 10px; }
.trace-form-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 0 16px; }
.trace-form-grid > * { min-width: 0; }
.trace-form-grid :deep(.el-input-number) { width: 100%; }
.trace-source-options { display: flex; flex-wrap: wrap; row-gap: 8px; }
.trace-field-row { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr) 40px; gap: 8px; margin: 10px 0; }
.trace-values { width: calc(100% - 48px); margin: 8px 24px; }
.trace-overview { display: grid; gap: 18px; }
.trace-overview-hero { border: 1px solid var(--el-border-color); border-radius: 8px; padding: 14px; display: grid; gap: 12px; }
.trace-overview-hero-head { display: flex; justify-content: space-between; align-items: flex-start; gap: 12px; }
.trace-overview-hero-head h3 { margin: 2px 0 0; font-size: 18px; overflow-wrap: anywhere; }
.trace-overview-stats { display: flex; flex-wrap: wrap; gap: 8px; }
.trace-overview-section { border: 1px solid var(--el-border-color); border-radius: 8px; padding: 14px; display: grid; gap: 10px; min-width: 0; }
.trace-overview-section h4 { margin: 0; font-size: 15px; display: flex; align-items: center; gap: 6px; }
.trace-station-strip { display: flex; flex-wrap: wrap; gap: 8px; }
.trace-station-chip { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; padding: 6px 10px; border: 1px solid var(--el-border-color-lighter); border-radius: 6px; }
.trace-lifecycle-stations, .trace-vision-list { display: grid; gap: 12px; }
.trace-lifecycle-station { border: 1px solid var(--el-border-color-lighter); border-radius: 6px; padding: 10px; display: grid; gap: 8px; min-width: 0; }
.trace-lifecycle-station-head { display: flex; justify-content: space-between; align-items: flex-start; gap: 8px; flex-wrap: wrap; }
.trace-lifecycle-station-title { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.trace-lifecycle-meta { display: flex; flex-wrap: wrap; gap: 4px 12px; }
.trace-lifecycle-params { min-width: 0; }
.trace-curve-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(230px, 1fr)); gap: 10px; }
.trace-curve-card { border: 1px solid var(--el-border-color-lighter); border-radius: 6px; padding: 10px; display: grid; gap: 6px; min-width: 0; }
.trace-curve-head { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
.trace-curve-head strong { overflow-wrap: anywhere; }
.trace-curve-svg { width: 100%; height: 60px; color: var(--el-color-primary); display: block; }
.trace-curve-single { padding: 20px 0; text-align: center; }
.trace-curve-stats { display: flex; flex-wrap: wrap; gap: 4px 10px; font-size: 12px; color: var(--scada-text-secondary); align-items: center; }
.trace-operator-list { display: flex; flex-wrap: wrap; gap: 8px; }
.trace-operator-chip { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; padding: 6px 10px; border: 1px solid var(--el-border-color-lighter); border-radius: 6px; }
.trace-overview-extra { border: 1px solid var(--el-border-color); border-radius: 8px; padding: 0 12px; }
.trace-lot-info { margin-bottom: 12px; }
.trace-history-actions { display: flex; justify-content: flex-end; margin-bottom: 4px; }
.el-select { width: 100%; }
.el-pagination { margin-top: 16px; max-width: 100%; overflow-x: auto; }
.el-alert { margin-bottom: 12px; }
@media (max-width: 640px) {
  .trace-filters > .el-input, .trace-filters > .el-select, .trace-filters :deep(.el-date-editor) { width: 100%; }
  .trace-form-grid { grid-template-columns: minmax(0, 1fr); }
  .trace-status-grid { grid-template-columns: minmax(0, 1fr); }
  .trace-field-row, .trace-manual-row { grid-template-columns: minmax(0, 1fr) 40px; }
  .trace-field-row > .el-input { grid-column: 1 / -1; }
  .trace-scan :deep(.el-descriptions__content) { overflow-wrap: anywhere; }
  .trace-overview-hero :deep(.el-descriptions__body), .trace-lot-info :deep(.el-descriptions__body) { overflow-x: auto; }
}
</style>
