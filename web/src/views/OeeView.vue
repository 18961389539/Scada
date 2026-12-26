<template>
  <div class="page">
    <el-alert v-if="metaError" :title="metaError" type="error" :closable="false" show-icon data-test="oee-meta-error" />
    <el-button v-if="metaError" data-test="oee-meta-retry" @click="refreshMeta">{{ $t('common.retry') }}</el-button>
    <el-alert v-if="queryError" :title="queryError" type="error" :closable="false" show-icon data-test="oee-query-error" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="oee-action-error" />
    <div class="panel oee-panel" v-loading="loading">
      <ShiftTimeZoneBar readonly />
      <div class="oee-actions">
        <router-link v-if="can(auth.user, 'Control')" :to="productionEventsLocation"><el-button data-test="oee-production-events">{{ $t('ux.events.title') }}</el-button></router-link>
        <el-button size="small" :icon="Download" :disabled="!canExport" :loading="exporting" data-test="oee-export-xlsx" @click="exportAs('xlsx')">{{ $t('oee.exportExcel') }}</el-button>
        <el-button size="small" :icon="Download" :disabled="!canExport" :loading="exporting" data-test="oee-export-pdf" @click="exportAs('pdf')">{{ $t('oee.exportPdf') }}</el-button>
      </div>
          <div class="toolbar wrap">
            <el-date-picker v-model="range" type="datetimerange" style="width: 340px" :aria-label="$t('common.timeRange')" data-test="oee-range" @change="onRangeChange" />
            <el-button-group>
              <el-button :type="activeQuick === 24 ? 'primary' : 'default'" data-test="oee-quick-24" @click="setQuick(24)">{{ $t('oee.range24h') }}</el-button>
              <el-button :type="activeQuick === 24 * 7 ? 'primary' : 'default'" data-test="oee-quick-168" @click="setQuick(24 * 7)">{{ $t('oee.range7d') }}</el-button>
              <el-button :type="activeQuick === 24 * 30 ? 'primary' : 'default'" data-test="oee-quick-720" @click="setQuick(24 * 30)">{{ $t('oee.range30d') }}</el-button>
            </el-button-group>
            <el-select v-model="areaId" clearable :aria-label="$t('oee.area')" :placeholder="$t('oee.allAreas')" style="width: 140px" data-test="oee-area">
              <el-option v-for="a in areas" :key="a.id" :value="a.id" :label="a.name" />
            </el-select>
            <el-select v-model="lineId" clearable filterable :aria-label="$t('oee.line')" :placeholder="$t('oee.allLines')" style="width: 160px" data-test="oee-line">
              <el-option v-for="l in filteredLines" :key="l.id" :value="l.id" :label="l.name" />
            </el-select>
            <el-select v-model="productId" clearable filterable :aria-label="$t('oee.product')" :placeholder="$t('oee.allProducts')" style="width: 140px">
              <el-option v-for="p in products" :key="p.id" :value="p.id" :label="p.name" />
            </el-select>
            <el-select v-model="shiftId" clearable :aria-label="$t('oee.shift')" :placeholder="$t('oee.allShifts')" style="width: 140px">
              <el-option v-for="s in shifts" :key="s.id" :value="s.id" :label="s.name" />
            </el-select>
            <el-button type="primary" :loading="loading" data-test="oee-query" @click="load">{{ $t('oee.query') }}</el-button>
          </div>
          <el-button v-if="drillOrigin" :disabled="loading || exporting" class="drill-back" data-test="oee-back-to-range" @click="restoreRange">{{ $t('oeeHierarchy.backToRange') }}</el-button>
          <el-alert v-if="pendingConditions" type="warning" :closable="false" show-icon class="note" data-test="oee-pending-conditions" :title="$t('oeeReview.conditionsChanged')" />
          <p v-if="lastFilter" class="tiny muted" role="status" data-test="oee-result-context">
            {{ $t('oeeReview.resultContext', [
              formatTime(lastFilter.from), formatTime(lastFilter.to), areaName(lastFilter.areaId),
              lineName(lastFilter.lineId), productName(lastFilter.productId), shiftName(lastFilter.shiftId)
            ]) }}
          </p>
          <el-alert v-if="report?.usedRollups" type="info" :closable="false" show-icon class="note" data-test="oee-rollup-note" :title="$t(report.faultCountsStored ? 'oee.rollupCountNote' : 'oee.rollupNote', [formatTime(report.detailFrom)])" />
          <p class="tiny muted" data-test="oee-caliber">{{ $t('oee.caliberHint') }}</p>
          <section v-if="report?.provenance" class="provenance-panel" data-test="oee-provenance" :aria-label="$t('businessSemantics.provenance.title')">
            <h3>{{ $t('businessSemantics.provenance.title') }}</h3>
            <dl>
              <div><dt>{{ $t('businessSemantics.provenance.timeZone') }}</dt><dd data-test="oee-provenance-timezone">{{ report.provenance.timeZoneId }}</dd></div>
              <div><dt>{{ $t('businessSemantics.provenance.calendarVersion') }}</dt><dd data-test="oee-provenance-calendar">v{{ report.provenance.calendarVersion }}</dd></div>
              <div><dt>{{ $t('businessSemantics.provenance.computedAt') }}</dt><dd>{{ formatTime(report.provenance.computedAtTs) }}</dd></div>
              <div><dt>{{ $t('businessSemantics.provenance.sources') }}</dt><dd>{{ $t('businessSemantics.provenance.sourceCounts', [report.provenance.downtimeEventCount, report.provenance.excludedIntervalCount, report.provenance.correctionCount, report.provenance.rollupCount]) }}</dd></div>
              <div class="wide"><dt>{{ $t('businessSemantics.provenance.ruleHash') }}</dt><dd><code data-test="oee-provenance-rule-hash">{{ report.provenance.ruleSetHash }}</code></dd></div>
              <div class="wide"><dt>{{ $t('businessSemantics.provenance.inputDigest') }}</dt><dd><code>{{ report.provenance.inputDigest }}</code></dd></div>
              <div class="wide"><dt>{{ $t('businessSemantics.provenance.resultHash') }}</dt><dd><code data-test="oee-provenance-result-hash">{{ report.provenance.resultHash }}</code></dd></div>
            </dl>
          </section>
          <el-alert v-if="plannedDowntimeCount" type="info" :closable="false" show-icon class="note" data-test="oee-planned-excluded" :title="$t('oee.plannedExcluded', [plannedDowntimeCount])" />
          <!-- 数据不完整：把「哪条线、哪段时间、为什么不可信」摆到指标旁边，避免用户看到数字却不知它是估算或漏计。 -->
          <el-alert v-if="dataGaps.length" type="warning" :closable="false" show-icon class="note" data-test="oee-data-gaps" :title="$t('oee.dataGapsTitle', [dataGaps.length])">
            <ul class="gap-list">
              <li v-for="(gap, index) in dataGaps" :key="index">{{ gapText(gap) }}</li>
            </ul>
          </el-alert>
          <el-alert v-if="unmappedCodes.length" type="warning" :closable="false" show-icon class="note" data-test="oee-unmapped-codes" :title="$t('oee.unmappedCodesTitle', [unmappedCodes.length])">
            <ul class="gap-list">
              <li v-for="(code, index) in unmappedCodes" :key="index">{{ unmappedCodeText(code) }}</li>
            </ul>
          </el-alert>
          <el-alert v-if="counterEvents.length" type="warning" :closable="false" show-icon class="note" data-test="oee-counter-events" :title="$t('oee.counterEventsTitle', [counterEvents.length])">
            <ul class="gap-list">
              <li v-for="(event, index) in counterEvents" :key="event.id ?? index">{{ counterEventText(event) }}</li>
            </ul>
          </el-alert>
          <!-- 没有任何计划生产时间与产量时，A/P/Q/OEE 全是「—」。不解释的话会被当成系统故障。 -->
          <el-alert v-if="kpi && !kpi.plannedMs && !kpi.total" type="warning" :closable="false" show-icon class="note" data-test="oee-empty" :title="$t('oee.noData')" />
          <el-alert v-if="selectedLine?.freezeReason" type="warning" :closable="false" show-icon class="note" data-test="oee-freeze" :title="$t('oeeFreeze.reason', [selectedLine.freezeReason])" />
          <template v-if="kpi">
            <section aria-labelledby="oee-core-title" class="kpi-section">
              <h2 id="oee-core-title" class="kpi-section-title">{{ $t('oeeHierarchy.coreMetrics') }}</h2>
              <div class="core-cards" data-test="oee-core-metrics">
                <article v-for="metric in coreMetrics" :key="metric.id" class="card core-card" :class="[pctClass(metric.value, metric.target), { 'oee-primary': metric.id === 'oee' }]" :data-test="`kpi-${metric.id}`">
                  <h3 class="label">{{ metric.label }}</h3>
                  <div class="value">{{ pct(metric.value) }}</div>
                  <div class="metric-target">{{ $t('oeeHierarchy.target', [targetPct(metric.target)]) }}</div>
                  <!-- 分子/分母同屏：让用户一眼看出这个百分比是怎么来的，而不是只能接受一个数。 -->
                  <div v-if="metric.detail" class="metric-detail" :data-test="`kpi-${metric.id}-basis`">{{ metric.detail }}</div>
                  <span class="metric-status" :class="pctClass(metric.value, metric.target)" data-test="oee-target-status">{{ metricStatus(metric.value, metric.target) }}</span>
                  <!-- 因果下钻：可用率直接进停机事件明细（沿用当前筛选），性能率定位到本页趋势，省去返回后重新筛选。 -->
                  <div v-if="hasProduction && (metric.id === 'a' || metric.id === 'p')" class="metric-drill">
                    <router-link v-if="metric.id === 'a' && can(auth.user, 'Control')" :to="productionEventsLocation" data-test="kpi-a-drill">{{ $t('oeeHierarchy.drillDowntime') }}</router-link>
                    <el-button v-else-if="metric.id === 'p'" link type="primary" size="small" data-test="kpi-p-drill" @click="focusTrend">{{ $t('oeeHierarchy.drillTrend') }}</el-button>
                  </div>
                </article>
              </div>
            </section>
            <section aria-labelledby="oee-supporting-title" class="kpi-section supporting-section">
              <h2 id="oee-supporting-title" class="kpi-section-title">{{ $t('oeeHierarchy.supportingMetrics') }}</h2>
              <dl class="supporting-metrics" data-test="oee-supporting-metrics">
                <div data-test="kpi-good"><dt>{{ $t('oee.good') }}</dt><dd class="value">{{ num(kpi.good) }}</dd></div>
                <div><dt>{{ $t('oee.scrapRate') }}</dt><dd class="value">{{ pct(kpi.scrapRate) }}</dd></div>
                <div><dt>{{ $t('oee.runPlanned') }}</dt><dd class="value">{{ hours(kpi.runMs) }} / {{ hours(kpi.plannedMs) }}</dd></div>
                <div data-test="kpi-excluded"><dt>{{ $t('oee.excluded') }}</dt><dd class="value">{{ hours(kpi.excludedMs ?? 0) }}</dd></div>
                <div data-test="kpi-reliability"><dt>MTBF / MTTR (h)</dt><dd class="value">{{ num(kpi.mtbfHours) }} / {{ num(kpi.mttrHours) }}<span v-if="report?.usedRollups && !report.faultCountsStored" data-test="oee-approx"> {{ $t('oee.approximate') }}</span></dd></div>
                <div><dt>{{ $t('oee.faults') }}</dt><dd class="value">{{ count(kpi.faultCount) }}<span v-if="report?.usedRollups && !report.faultCountsStored"> {{ $t('oee.approximate') }}</span></dd></div>
                <div><dt>{{ $t('oee.vsTarget') }}</dt><dd class="value">{{ ratioPct(kpi.productionVsTargetPercent) }}</dd></div>
              </dl>
            </section>
            <section v-if="comparisonRows.length" aria-labelledby="oee-caliber-title" class="kpi-section" data-test="oee-caliber-compare">
              <h2 id="oee-caliber-title" class="kpi-section-title">{{ $t('oee.caliberCompare') }}</h2>
              <el-table :data="comparisonRows" size="small">
                <el-table-column :label="$t('oee.caliber')" width="110"><template #default="{ row }">{{ labelOf(modeLabels, row.mode) }}</template></el-table-column>
                <el-table-column :label="$t('oee.availability')" width="100"><template #default="{ row }">{{ pctPlain(row.availability) }}</template></el-table-column>
                <el-table-column :label="$t('oee.performance')" width="100"><template #default="{ row }">{{ pctPlain(row.performance) }}</template></el-table-column>
                <el-table-column :label="$t('oee.quality')" width="100"><template #default="{ row }">{{ pctPlain(row.quality) }}</template></el-table-column>
                <el-table-column label="OEE" width="100"><template #default="{ row }">{{ pctPlain(row.oee) }}</template></el-table-column>
                <el-table-column :label="$t('oee.runPlanned')" min-width="130"><template #default="{ row }">{{ hoursPlain(row.runMs) }} / {{ hoursPlain(row.plannedMs) }}</template></el-table-column>
                <el-table-column :label="$t('oee.excluded')" width="100"><template #default="{ row }">{{ hoursPlain(row.excludedMs) }}</template></el-table-column>
                <el-table-column :label="$t('oee.good')" width="90"><template #default="{ row }">{{ fmtQty(row.good) }}</template></el-table-column>
                <el-table-column :label="$t('oee.total')" width="90"><template #default="{ row }">{{ fmtQty(row.total) }}</template></el-table-column>
              </el-table>
              <p class="tiny muted mt">{{ $t('oee.caliberCompareHint') }}</p>
            </section>
            <el-row :gutter="16">
              <el-col :span="12"><h4 id="oee-trend-title">{{ $t('oee.trend') }}</h4>
                <div class="chart-wrap">
                  <div ref="trendRef" class="chart" role="img" aria-labelledby="oee-trend-title" data-test="oee-trend-chart" />
                  <div v-if="!hasProduction" class="chart-empty">{{ $t('oee.chartEmpty') }}</div>
                </div>
              </el-col>
              <el-col :span="12"><h4 id="oee-pareto-title">{{ $t('oee.pareto') }}<span v-if="report?.usedRollups"> {{ $t('oee.approximate') }}</span></h4>
                <div class="chart-wrap">
                  <div ref="paretoRef" class="chart" role="img" aria-labelledby="oee-pareto-title" data-test="oee-pareto-chart" />
                  <!-- 停机图按「是否有停机记录」判断空态：零产量不代表零停机，两者不能共用一个条件。 -->
                  <div v-if="!hasDowntime" class="chart-empty">{{ $t('oee.downtimeEmpty') }}</div>
                </div>
              </el-col>
            </el-row>
            <el-tabs v-model="tab">
              <el-tab-pane :label="$t('oee.tabPareto')" name="pareto">
                <!-- 默认只看「影响 OEE」的损失；计划停机不拉低 OEE，需要时再切到「全部停机」。 -->
                <el-radio-group v-model="paretoScope" size="small" class="pareto-scope" data-test="oee-pareto-scope" :aria-label="$t('oee.paretoScope')">
                  <el-radio-button value="impact">{{ $t('oee.paretoImpact') }}</el-radio-button>
                  <el-radio-button value="all">{{ $t('oee.paretoAll') }}</el-radio-button>
                </el-radio-group>
                <el-table :data="pareto" size="small" data-test="oee-pareto-table">
                  <el-table-column prop="code" :label="$t('oee.code')" width="100" show-overflow-tooltip />
                  <el-table-column :label="$t('oee.name')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ row.isOther ? $t('designReview2.paretoOther') : row.name }}</template></el-table-column>
                  <el-table-column :label="$t('oee.category')" width="110" show-overflow-tooltip><template #default="{ row }">{{ labelOf(categoryLabels, row.category) }}</template></el-table-column>
                  <el-table-column :label="$t('oee.planned')" width="100" show-overflow-tooltip><template #default="{ row }">{{ row.isPlanned ? $t('oee.yes') : $t('oee.no') }}</template></el-table-column>
                  <el-table-column prop="hours" :label="$t('oee.hours')" width="90" show-overflow-tooltip />
                  <el-table-column prop="count" :label="$t('oee.count')" width="80" show-overflow-tooltip />
                  <el-table-column prop="percent" label="%" width="80" show-overflow-tooltip />
                  <el-table-column prop="cumulativePercent" :label="$t('oee.cumulative')" width="90" show-overflow-tooltip />
                </el-table>
              </el-tab-pane>
              <el-tab-pane :label="$t('oee.tabShift')" name="shift">
                <el-table :data="kpi.byShift" size="small" data-test="oee-by-shift">
                  <el-table-column prop="shiftName" :label="$t('oee.shift')" min-width="120" show-overflow-tooltip />
                  <el-table-column label="OEE" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.oee) }}</template></el-table-column>
                  <el-table-column label="A" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.availability) }}</template></el-table-column>
                  <el-table-column label="P" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.performance) }}</template></el-table-column>
                  <el-table-column label="Q" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.quality) }}</template></el-table-column>
                  <el-table-column prop="good" :label="$t('oee.good')" width="90" show-overflow-tooltip />
                </el-table>
              </el-tab-pane>
              <el-tab-pane :label="$t('oee.tabProduct')" name="product">
                <el-table :data="kpi.byProduct" size="small" data-test="oee-by-product">
                  <el-table-column prop="productName" :label="$t('oee.product')" min-width="120" show-overflow-tooltip />
                  <el-table-column label="OEE" width="110" show-overflow-tooltip><template #default="{ row }">{{ pct(row.oee) }}<span v-if="row.runTimeUnattributed"> *</span></template></el-table-column>
                  <el-table-column prop="good" :label="$t('oee.good')" width="90" show-overflow-tooltip />
                  <el-table-column prop="total" :label="$t('oee.total')" width="90" show-overflow-tooltip />
                </el-table>
                <p v-if="hasUnattributedProduct" class="tiny muted mt" data-test="oee-product-unattributed">{{ $t('oee.runTimeUnattributed') }}</p>
              </el-tab-pane>
              <el-tab-pane :label="$t('oee.tabDay')" name="day">
                <el-table :data="kpi.byDay" size="small" data-test="oee-by-day">
                  <el-table-column prop="label" :label="$t('oee.date')" width="120" show-overflow-tooltip />
                  <el-table-column label="OEE" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.oee) }}</template></el-table-column>
                  <el-table-column label="A" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.availability) }}</template></el-table-column>
                  <el-table-column label="P" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.performance) }}</template></el-table-column>
                  <el-table-column label="Q" width="90" show-overflow-tooltip><template #default="{ row }">{{ pct(row.quality) }}</template></el-table-column>
                  <el-table-column prop="good" :label="$t('oee.good')" width="90" show-overflow-tooltip />
                  <el-table-column label="MTBF (h)" width="100" show-overflow-tooltip><template #default="{ row }">{{ num(row.mtbfHours) }}</template></el-table-column>
                  <el-table-column :label="$t('oeeHierarchy.viewDay')" min-width="120" show-overflow-tooltip>
                    <template #default="{ row }">
                      <el-button link type="primary" :disabled="loading || exporting || pendingConditions" data-test="oee-view-day" @click="drillDay(row)">{{ $t('oeeHierarchy.viewDay') }}</el-button>
                    </template>
                  </el-table-column>
                </el-table>
              </el-tab-pane>
              <el-tab-pane :label="$t('oee.tabLoss')" name="loss">
                <div v-loading="lossLoading" class="loss-pane" data-test="oee-loss-pane">
                  <el-alert v-if="lossError" :title="lossError" type="error" :closable="false" show-icon class="note" data-test="oee-loss-error" />
                  <div class="loss-toolbar">
                    <el-switch v-model="comparePrev" :active-text="$t('oeeLoss.comparePrev')" data-test="oee-loss-compare-prev" />
                    <span class="tiny muted">{{ $t('oeeLoss.comparePrevHint') }}</span>
                  </div>
                  <template v-if="loss">
                    <el-alert v-if="loss.usedRollups" type="info" :closable="false" show-icon class="note" data-test="oee-loss-rollup-note" :title="$t('oeeLoss.rollupNote', [formatTime(loss.detailFrom)])" />
                    <el-alert v-if="loss.dataGaps.length" type="warning" :closable="false" show-icon class="note" data-test="oee-loss-data-gaps" :title="$t('oee.dataGapsTitle', [loss.dataGaps.length])">
                      <ul class="gap-list">
                        <li v-for="(gap, index) in loss.dataGaps" :key="index">{{ lossGapText(gap) }}</li>
                      </ul>
                    </el-alert>
                    <div class="loss-metrics" data-test="oee-loss-metrics">
                      <div class="loss-metric">
                        <span>{{ $t('oeeLoss.totalLossTime') }}</span>
                        <strong data-test="oee-loss-total-time">{{ fmtDuration(loss.metrics.lossMs) }}</strong>
                        <small>{{ $t('oeeLoss.ofPlanned', [lossPct(loss.metrics.lossTimePercentOfPlanned)]) }}</small>
                      </div>
                      <div class="loss-metric">
                        <span>{{ $t('oeeLoss.estimatedLostUnits') }}</span>
                        <strong data-test="oee-loss-total-units">{{ fmtQty(loss.metrics.estimatedLostUnits) }}</strong>
                        <small>{{ $t('oeeLoss.units') }}</small>
                      </div>
                      <div class="loss-metric">
                        <span>OEE</span>
                        <strong data-test="oee-loss-oee">{{ pctPlain(loss.metrics.oee) }}</strong>
                        <small>{{ $t('oeeLoss.oeeBasis', [lossPct((loss.metrics.availability ?? 0) * 100), lossPct((loss.metrics.performance ?? 0) * 100), lossPct((loss.metrics.quality ?? 0) * 100)]) }}</small>
                      </div>
                      <div class="loss-metric">
                        <span>{{ $t('oeeLoss.microStops') }}</span>
                        <strong data-test="oee-loss-micro-total">{{ loss.metrics.microStopCount }} · {{ fmtDuration(loss.metrics.microStopMs) }}</strong>
                        <small>{{ $t('oeeLoss.microThreshold', [Math.round(loss.microStops.thresholdMs / 1000)]) }}</small>
                      </div>
                      <div class="loss-metric">
                        <span>{{ $t('oeeLoss.speedLoss') }}</span>
                        <strong data-test="oee-loss-speed">{{ fmtDuration(loss.metrics.speedLossMs) }} · {{ fmtQty(loss.metrics.speedLostUnits) }}</strong>
                        <small>{{ $t('oeeLoss.units') }}</small>
                      </div>
                    </div>

                    <section class="loss-section" data-test="oee-loss-top3">
                      <h4>{{ $t('oeeLoss.top3Title') }}</h4>
                      <p v-if="!loss.top3.length" class="tiny muted">{{ $t('oeeLoss.empty') }}</p>
                      <div v-else class="loss-top3">
                        <article v-for="row in loss.top3" :key="row.key" class="loss-top-card">
                          <div class="loss-top-rank">#{{ row.rank }}</div>
                          <div class="loss-top-name">{{ lossRowLabel(row) }}</div>
                          <div class="loss-top-nums">{{ fmtDuration(row.durationMs) }} · {{ fmtQty(row.estimatedLostUnits) }} {{ $t('oeeLoss.units') }}</div>
                          <div class="loss-top-pct">{{ lossPct(row.percent) }}</div>
                        </article>
                      </div>
                    </section>

                    <section class="loss-section">
                      <h4>{{ $t('oeeLoss.mainTableTitle') }}</h4>
                      <el-table :data="loss.byKind" size="small" data-test="oee-loss-main-table">
                        <el-table-column :label="$t('oeeLoss.colReason')" min-width="180">
                          <template #default="{ row }">{{ lossKindLabel(row.lossKind) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTime')" width="120">
                          <template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="140">
                          <template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colPercent')" width="150">
                          <template #default="{ row }">{{ lossPct(row.percent) }}<span class="muted"> ({{ lossPct(row.lostUnitsPercent) }})</span></template>
                        </el-table-column>
                      </el-table>
                    </section>

                    <section class="loss-section">
                      <h4>{{ $t('oeeLoss.breakdownTitle') }}</h4>
                      <el-table :data="loss.breakdown" size="small" max-height="360" data-test="oee-loss-breakdown-table">
                        <el-table-column :label="$t('oeeLoss.colReason')" min-width="200" show-overflow-tooltip>
                          <template #default="{ row }">{{ lossRowLabel(row) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colType')" width="110">
                          <template #default="{ row }">{{ lossKindLabel(row.lossKind) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colStation')" min-width="120" show-overflow-tooltip>
                          <template #default="{ row }">{{ row.stations?.join('、') || '—' }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTime')" width="100">
                          <template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="110">
                          <template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colPercent')" width="90">
                          <template #default="{ row }">{{ lossPct(row.percent) }}</template>
                        </el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTrace')" width="150">
                          <template #default="{ row }">
                            <el-button v-if="row.eventIds?.length" link type="primary" size="small" :disabled="!row.eventIds.length" data-test="oee-loss-trace-btn" @click="openTrace(row)">{{ $t('oeeLoss.viewEvents', [row.eventIds.length]) }}</el-button>
                            <span v-else class="muted">—</span>
                          </template>
                        </el-table-column>
                      </el-table>
                    </section>

                    <section class="loss-section" data-test="oee-loss-micro">
                      <h4>{{ $t('oeeLoss.microTitle') }}</h4>
                      <div class="loss-micro-grid">
                        <div><span>{{ $t('oeeLoss.microCount') }}</span><strong>{{ loss.microStops.count }}</strong></div>
                        <div><span>{{ $t('oeeLoss.microTotal') }}</span><strong>{{ fmtDuration(loss.microStops.totalMs) }}</strong></div>
                        <div><span>{{ $t('oeeLoss.microAvg') }}</span><strong>{{ fmtDuration(loss.microStops.avgMs) }}</strong></div>
                        <div><span>{{ $t('oeeLoss.microMax') }}</span><strong>{{ fmtDuration(loss.microStops.maxMs) }}</strong></div>
                        <div><span>{{ $t('oeeLoss.microLostUnits') }}</span><strong>{{ fmtQty(loss.microStops.estimatedLostUnits) }}</strong></div>
                        <div><span>{{ $t('oeeLoss.microShare') }}</span><strong>{{ lossPct(loss.microStops.percentOfLossTime) }}</strong></div>
                      </div>
                      <p v-if="!loss.microStops.recent.length" class="tiny muted">{{ $t('oeeLoss.empty') }}</p>
                      <el-table v-else :data="loss.microStops.recent" size="small" data-test="oee-loss-micro-table">
                        <el-table-column :label="$t('oeeLoss.colFrom')" width="150"><template #default="{ row }">{{ formatTime(row.from) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTo')" width="150"><template #default="{ row }">{{ formatTime(row.to) }}</template></el-table-column>
                        <el-table-column prop="lineName" :label="$t('oee.line')" min-width="110" show-overflow-tooltip />
                        <el-table-column prop="station" :label="$t('oeeLoss.colStation')" min-width="110" show-overflow-tooltip />
                        <el-table-column :label="$t('oeeLoss.colReason')" min-width="150" show-overflow-tooltip><template #default="{ row }">{{ lossRowLabel(row) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTime')" width="90"><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="100"><template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template></el-table-column>
                      </el-table>
                    </section>

                    <section class="loss-section" data-test="oee-loss-bottlenecks">
                      <h4>{{ $t('oeeLoss.bottleneckTitle') }}</h4>
                      <p v-if="!loss.bottlenecks.length" class="tiny muted">{{ $t('oeeLoss.empty') }}</p>
                      <el-table v-else :data="loss.bottlenecks" size="small">
                        <el-table-column prop="rank" :label="$t('oeeLoss.colRank')" width="60" />
                        <el-table-column :label="$t('oeeLoss.colStation')" min-width="150" show-overflow-tooltip>
                          <template #default="{ row }">{{ row.station }}<span v-if="!row.stationAttributed" class="muted"> ({{ $t('oeeLoss.wholeLine') }})</span></template>
                        </el-table-column>
                        <el-table-column prop="lineName" :label="$t('oee.line')" min-width="110" show-overflow-tooltip />
                        <el-table-column :label="$t('oeeLoss.topLossKind')" width="110"><template #default="{ row }">{{ row.topLossKind ? lossKindLabel(row.topLossKind) : '—' }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.topReason')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ row.topReason || '—' }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTime')" width="100"><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="110"><template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colPercent')" width="90"><template #default="{ row }">{{ lossPct(row.percent) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colMicro')" width="90"><template #default="{ row }">{{ row.microStopCount }}</template></el-table-column>
                        <el-table-column label="OEE" width="90"><template #default="{ row }">{{ pctPlain(row.oee) }}</template></el-table-column>
                      </el-table>
                    </section>

                    <section class="loss-section" data-test="oee-loss-devices">
                      <h4>{{ $t('oeeLoss.deviceTitle') }}</h4>
                      <p v-if="!loss.byDevice.length" class="tiny muted">{{ $t('oeeLoss.empty') }}</p>
                      <el-table v-else :data="loss.byDevice" size="small">
                        <el-table-column prop="rank" :label="$t('oeeLoss.colRank')" width="60" />
                        <el-table-column prop="deviceName" :label="$t('oeeLoss.colDevice')" min-width="150" show-overflow-tooltip />
                        <el-table-column :label="$t('oee.line')" min-width="120" show-overflow-tooltip><template #default="{ row }">{{ row.lineNames?.join('、') }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.topLossKind')" width="110"><template #default="{ row }">{{ row.topLossKind ? lossKindLabel(row.topLossKind) : '—' }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTime')" width="100"><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="110"><template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colPercent')" width="90"><template #default="{ row }">{{ lossPct(row.percent) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colMicro')" width="90"><template #default="{ row }">{{ row.microStopCount }}</template></el-table-column>
                        <el-table-column label="OEE" width="90"><template #default="{ row }">{{ pctPlain(row.oee) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colGoodTotal')" width="140"><template #default="{ row }">{{ fmtQty(row.good) }} / {{ fmtQty(row.total) }}</template></el-table-column>
                      </el-table>
                    </section>

                    <section class="loss-section" data-test="oee-loss-daily">
                      <h4>{{ $t('oeeLoss.dailyTitle') }}</h4>
                      <p v-if="!lossDailyRows.length" class="tiny muted">{{ $t('oeeLoss.empty') }}</p>
                      <el-table v-else :data="lossDailyRows" size="small" max-height="360">
                        <el-table-column prop="day" :label="$t('oeeLoss.colDay')" width="110" />
                        <el-table-column prop="rank" :label="$t('oeeLoss.colRank')" width="60" />
                        <el-table-column :label="$t('oeeLoss.colReason')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ lossRowLabel(row) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTime')" width="100"><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="110"><template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colPercent')" width="90"><template #default="{ row }">{{ lossPct(row.percent) }}</template></el-table-column>
                        <el-table-column label="OEE" width="90"><template #default="{ row }">{{ pctPlain(row.dayOee) }}</template></el-table-column>
                      </el-table>
                    </section>

                    <section class="loss-section" data-test="oee-loss-time-buckets">
                      <h4>{{ $t('oeeLoss.timeBucketTitle') }}</h4>
                      <el-table :data="loss.timeBuckets" size="small" max-height="300">
                        <el-table-column prop="label" :label="$t('oeeLoss.colBucket')" min-width="120" />
                        <el-table-column :label="$t('oeeLoss.topLossKind')" width="110"><template #default="{ row }">{{ row.topLossKind ? lossKindLabel(row.topLossKind) : '—' }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colTime')" width="100"><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="100"><template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colPercent')" width="80"><template #default="{ row }">{{ lossPct(row.percent) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colMicro')" width="80"><template #default="{ row }">{{ row.microStopCount }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colComposition')" min-width="200" show-overflow-tooltip>
                          <template #default="{ row }">{{ bucketComposition(row) }}</template>
                        </el-table-column>
                      </el-table>
                    </section>

                    <section v-if="loss.byShift.length" class="loss-section" data-test="oee-loss-shifts">
                      <h4>{{ $t('oeeLoss.shiftTitle') }}</h4>
                      <el-table :data="loss.byShift" size="small">
                        <el-table-column prop="shiftName" :label="$t('oee.shift')" min-width="120" />
                        <el-table-column :label="$t('oeeLoss.colTime')" width="110"><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colLostUnits')" width="120"><template #default="{ row }">{{ fmtQty(row.estimatedLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colPercent')" width="90"><template #default="{ row }">{{ lossPct(row.percent) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colMicro')" width="90"><template #default="{ row }">{{ row.microStopCount }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colComposition')" min-width="220" show-overflow-tooltip>
                          <template #default="{ row }">{{ shiftComposition(row) }}</template>
                        </el-table-column>
                      </el-table>
                    </section>

                    <section v-if="loss.comparison" class="loss-section" data-test="oee-loss-comparison">
                      <h4>{{ $t('oeeLoss.compareTitle') }}</h4>
                      <el-alert :type="loss.comparison.improved ? 'success' : 'warning'" :closable="false" show-icon class="note"
                        :title="loss.comparison.improved ? $t('oeeLoss.improved') : $t('oeeLoss.worsened')" data-test="oee-loss-compare-banner" />
                      <el-table :data="comparisonSummaryRows" size="small" class="loss-compare-summary">
                        <el-table-column prop="label" :label="$t('oeeLoss.colMetric')" min-width="130" />
                        <el-table-column prop="baseline" :label="$t('oeeLoss.colBaseline')" min-width="130" />
                        <el-table-column prop="current" :label="$t('oeeLoss.colCurrent')" min-width="130" />
                        <el-table-column prop="delta" :label="$t('oeeLoss.colDelta')" min-width="120" />
                      </el-table>
                      <el-table :data="loss.comparison.rows" size="small" max-height="320" data-test="oee-loss-compare-rows">
                        <el-table-column :label="$t('oeeLoss.colReason')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ lossRowLabel(row) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colBaseline')" width="100"><template #default="{ row }">{{ fmtQty(row.baselineLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colCurrent')" width="100"><template #default="{ row }">{{ fmtQty(row.currentLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colDelta')" width="100"><template #default="{ row }">{{ signedQty(row.deltaLostUnits) }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colChangePct')" width="100"><template #default="{ row }">{{ row.changePercent == null ? '—' : `${row.changePercent > 0 ? '+' : ''}${Number(row.changePercent.toFixed(1))}%` }}</template></el-table-column>
                        <el-table-column :label="$t('oeeLoss.colStatus')" width="110"><template #default="{ row }">{{ comparisonStatusLabel(row.status) }}</template></el-table-column>
                      </el-table>
                    </section>
                  </template>
                  <div v-else-if="!lossLoading && !lossError" class="tiny muted" data-test="oee-loss-empty">{{ $t('oeeLoss.empty') }}</div>
                </div>
                <el-dialog v-model="traceDlg" :title="$t('oeeLoss.traceTitle')" width="900px" data-test="oee-loss-trace-dialog">
                  <p class="tiny muted">{{ $t('oeeLoss.traceHint', [traceRows.length]) }}</p>
                  <el-table :data="traceRows" size="small" max-height="420" data-test="oee-loss-trace-table">
                    <el-table-column prop="id" :label="$t('oeeLoss.traceId')" width="80" />
                    <el-table-column prop="lineName" :label="$t('oee.line')" min-width="100" show-overflow-tooltip />
                    <el-table-column :label="$t('oeeLoss.colFrom')" width="150"><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
                    <el-table-column :label="$t('oeeLoss.colTo')" width="150"><template #default="{ row }">{{ formatTime(row.endTs ?? loss?.to ?? 0) }}</template></el-table-column>
                    <el-table-column prop="state" :label="$t('oeeLoss.traceState')" width="90" />
                    <el-table-column prop="source" :label="$t('oeeLoss.traceSource')" width="80" />
                    <el-table-column :label="$t('oeeLoss.colReason')" min-width="150" show-overflow-tooltip><template #default="{ row }">{{ row.reasonName || row.reasonCode || '—' }}</template></el-table-column>
                    <el-table-column prop="note" :label="$t('oeeLoss.traceNote')" min-width="140" show-overflow-tooltip />
                    <el-table-column :label="$t('oeeLoss.traceConfirmed')" width="80"><template #default="{ row }">{{ row.confirmed ? $t('oee.yes') : $t('oee.no') }}</template></el-table-column>
                    <el-table-column prop="createdBy" :label="$t('oeeLoss.traceCreatedBy')" min-width="90" show-overflow-tooltip />
                  </el-table>
                  <template #footer>
                    <router-link v-if="can(auth.user, 'Control')" :to="{ path: '/production/events', query: { from: loss?.from, to: loss?.to, lineId: lastFilter?.lineId } }">
                      <el-button data-test="oee-loss-trace-open-events">{{ $t('oeeLoss.openEventPage') }}</el-button>
                    </router-link>
                  </template>
                </el-dialog>
              </el-tab-pane>
            </el-tabs>
          </template>
    </div>

  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Download } from '@element-plus/icons-vue'
import * as echarts from '../charts'
import { oeeApi, type LossKindKey, type LossKindSlice, type LossReport, type LossTraceEvent, type OeeCounterEventRow, type OeeDataGap, type OeeReport, type OeeUnmappedCode, type ProductionLine, type ProductionProduct, type ProductionShift } from '../api/oee'
import { areaApi } from '../api'
import { downloadExport } from '../api/exports'
import { useAuthStore } from '../stores/auth'
import { errorMessage } from '../api/http'
import { createQuerySync, queryNumber, queryRange, replaceQuery } from '../composables/routeQuery'
import { t } from '../i18n'
import { chartPalette, onThemeChanged } from '../theme'
import { formatTime } from '../utils'
import { can } from '../access/policies'
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'

const auth = useAuthStore()
const route = useRoute(), router = useRouter()
const querySync = createQuerySync(() => route.query, ['from', 'to', 'areaId', 'lineId', 'productId', 'shiftId'])
const categoryLabels: Record<string, string> = { Availability: t('oee.availability'), Performance: t('oee.performance'), Quality: t('oee.quality') }
function labelOf(map: Record<string, string>, value: string): string { return map[value] ?? value }
const tab = ref('pareto'), loading = ref(false)
// 停机排行默认只看影响 OEE 的损失；计划停机不拉低 OEE，切到 all 才显示。
const paretoScope = ref<'impact' | 'all'>('impact')
const actionError = ref('')
const range = ref<[Date, Date] | null>([new Date(Date.now() - 86400000), new Date()])
const activeQuick = ref<number | null>(24)
const drillOrigin = ref<{ range: [number, number]; quick: number | null } | null>(null)
const areaId = ref<number>(), lineId = ref<number>(), productId = ref<number>(), shiftId = ref<number>()
const selectedLine = computed(() => lines.value.find(line => line.id === lineId.value))
const areas = ref<{ id: number; name: string }[]>([]), lines = ref<ProductionLine[]>([]), products = ref<ProductionProduct[]>([])
const shifts = ref<ProductionShift[]>([])
const report = ref<OeeReport | null>(null)
const metaError = ref('')
const queryError = ref('')
const kpi = computed(() => report.value?.kpi ?? null)
// 计划停机不再出现在 downtimePareto，改从完整排行统计，否则计数恒为 0。
const plannedDowntimeCount = computed(() => kpi.value?.downtimeParetoAll?.filter(row => row.isPlanned).length ?? 0)
const pareto = computed(() => {
  const k = kpi.value
  if (!k) return []
  return paretoScope.value === 'all' ? (k.downtimeParetoAll ?? k.downtimePareto ?? []) : (k.downtimePareto ?? [])
})
const dataGaps = computed(() => kpi.value?.dataGaps ?? [])
const unmappedCodes = computed(() => report.value?.unmappedCodes ?? [])
const counterEvents = computed(() => report.value?.counterEvents ?? [])
const modeLabels: Record<string, string> = { strict: t('oee.strictMode'), loose: t('oee.looseMode') }
const counterKindLabels: Record<string, string> = {
  wrap: t('oee.counterWrap'), reset_declared: t('oee.counterResetDeclared'),
  reset_changeover: t('oee.counterResetChangeover'), abnormal_decrease: t('oee.counterAbnormalDecrease')
}
const comparisonRows = computed(() => {
  const comparison = report.value?.strictComparison
  return comparison ? [comparison.strict, comparison.loose] : []
})
const hasUnattributedProduct = computed(() => (kpi.value?.byProduct ?? []).some(row => row.runTimeUnattributed))
const gapReasons: Record<string, string> = {
  counts_outside_shift: 'oee.dataGapCountsOutsideShift',
  no_shift_configured: 'oee.dataGapNoShiftConfigured',
  counter_abnormal_decrease: 'oee.dataGapCounterAbnormalDecrease'
}
function gapText(gap: OeeDataGap): string {
  const reason = t(gapReasons[gap.reason] ?? 'oee.dataGapUnknown')
  return gap.lineName ? `${gap.lineName}：${reason}` : reason
}
const hoursPlain = (ms: number) => (ms / 3600000).toFixed(2)
const numPlain = (v: number) => Number(v.toFixed(2))
function unmappedCodeText(code: OeeUnmappedCode): string {
  return t('oee.unmappedCodeItem', [code.lineName ?? '', code.rawCode, hoursPlain(code.ms), code.count, code.strictExcluded ? t('oee.yes') : t('oee.no')])
}
function counterEventText(event: OeeCounterEventRow): string {
  return t('oee.counterEventItem', [formatTime(event.ts), event.lineName ?? '', event.counter, labelOf(counterKindLabels, event.kind),
    numPlain(event.prevValue), numPlain(event.curValue), numPlain(event.delta)])
}
const th = computed(() => report.value?.thresholds ?? { targetOee: 0.85, targetAvailability: 0.9, targetPerformance: 0.95, targetQuality: 0.99, clampPerformance: true, topN: 10, microStopMaxSec: 120 })
// 设备损失分析：独立懒加载，不阻塞 analytics；只拦截 /api/oee/analytics 的旧 e2e mock 切到损失页签时才会请求。
const loss = ref<LossReport | null>(null)
const lossError = ref(''), lossLoading = ref(false), lossKey = ref(''), comparePrev = ref(true)
const traceDlg = ref(false), traceIds = ref<number[]>([])
let lossSeq = 0
const lossKindLabel = (kind?: LossKindKey | null): string => kind ? t(`oeeLoss.kind${kind}`) : '—'
function lossRowLabel(row: { lossKind: LossKindKey; reasonName?: string | null; reasonCode?: string | null }): string {
  return row.reasonName || row.reasonCode || lossKindLabel(row.lossKind)
}
const fmtDuration = (ms: number) => {
  if (!Number.isFinite(ms) || ms <= 0) return '0min'
  const min = ms / 60000
  if (min < 60) return `${Number(min.toFixed(1))}min`
  const h = Math.floor(min / 60), rem = Math.round(min % 60)
  return rem ? `${h}h ${rem}min` : `${h}h`
}
const lossPct = (v: number) => `${Number((v ?? 0).toFixed(1))}%`
function bucketComposition(row: { byKind?: LossKindSlice[] }): string {
  return (row.byKind ?? []).map(x => `${lossKindLabel(x.lossKind)} ${lossPct(x.percent)}`).join(' · ')
}
function shiftComposition(row: { byKind?: LossKindSlice[] }): string {
  return (row.byKind ?? []).map(x => `${lossKindLabel(x.lossKind)} ${fmtDuration(x.durationMs)}`).join(' · ')
}
const signedQty = (v: number) => `${v > 0 ? '+' : ''}${fmtQty(v)}`
function lossGapText(gap: OeeDataGap): string {
  const map: Record<string, string> = {
    station_unattributed: 'oeeLoss.gapStationUnattributed',
    missing_ideal_cycle: 'oeeLoss.gapMissingIdealCycle',
    no_shift_configured: 'oee.dataGapNoShiftConfigured'
  }
  if (!map[gap.reason]) return gapText(gap)
  const reason = t(map[gap.reason])
  return gap.lineName ? `${gap.lineName}：${reason}` : reason
}
const comparisonStatusLabel = (status: string) => {
  const map: Record<string, string> = {
    new: 'oeeLoss.statusNew', removed: 'oeeLoss.statusRemoved', improved: 'oeeLoss.statusImproved',
    worsened: 'oeeLoss.statusWorsened', unchanged: 'oeeLoss.statusUnchanged'
  }
  return map[status] ? t(map[status]) : status
}
const lossDailyRows = computed(() => (loss.value?.dailyRankings ?? []).flatMap(day => day.ranking.map(row => ({ ...row, day: day.day, dayOee: day.oee ?? null }))))
const comparisonSummaryRows = computed(() => {
  const c = loss.value?.comparison
  if (!c) return []
  const b = c.baseline, cur = c.current
  return [
    { label: t('oeeLoss.colTime'), baseline: fmtDuration(b.lossMs), current: fmtDuration(cur.lossMs), delta: `${c.lossMsDelta > 0 ? '+' : c.lossMsDelta < 0 ? '-' : ''}${fmtDuration(Math.abs(c.lossMsDelta))}` },
    { label: t('oeeLoss.estimatedLostUnits'), baseline: fmtQty(b.lostUnits), current: fmtQty(cur.lostUnits), delta: signedQty(c.lostUnitsDelta) },
    { label: t('oeeLoss.perDay'), baseline: fmtQty(b.lostUnitsPerDay), current: fmtQty(cur.lostUnitsPerDay), delta: c.lostUnitsPerDayChangePercent == null ? '—' : `${c.lostUnitsPerDayChangePercent > 0 ? '+' : ''}${Number(c.lostUnitsPerDayChangePercent.toFixed(1))}%` },
    { label: 'OEE', baseline: pctPlain(b.oee), current: pctPlain(cur.oee), delta: c.oeeDelta == null ? '—' : `${c.oeeDelta > 0 ? '+' : ''}${(c.oeeDelta * 100).toFixed(2)}pp` },
    { label: t('oeeLoss.microStops'), baseline: `${b.microStopCount} · ${fmtDuration(b.microStopMs)}`, current: `${cur.microStopCount} · ${fmtDuration(cur.microStopMs)}`, delta: `${c.microStopCountDelta > 0 ? '+' : ''}${c.microStopCountDelta}` },
    { label: t('oeeLoss.speedLoss'), baseline: `${fmtDuration(b.speedLossMs)} · ${fmtQty(b.speedLostUnits)}`, current: `${fmtDuration(cur.speedLossMs)} · ${fmtQty(cur.speedLostUnits)}`, delta: signedQty(cur.speedLostUnits - b.speedLostUnits) }
  ]
})
const traceRows = computed(() => {
  const map = new Map((loss.value?.sourceEvents ?? []).map(event => [event.id, event]))
  const rows: LossTraceEvent[] = []
  for (const id of traceIds.value) { const event = map.get(id); if (event) rows.push(event) }
  return rows
})
function openTrace(row: { eventIds?: number[] | null }) {
  traceIds.value = row.eventIds ?? []
  traceDlg.value = true
}
const canComparePrev = computed(() => {
  const p = filter()
  return !!p && p.from - (p.to - p.from) > 0
})
async function loadLoss() {
  if (disposed) return
  const params = filter()
  if (!params || !Number.isFinite(params.from) || !Number.isFinite(params.to) || params.from >= params.to) {
    lossError.value = t('trendsView.invalidRange')
    return
  }
  const key = `${conditionKey.value}|${comparePrev.value ? 'cmp' : 'nocmp'}`
  if (loss.value && lossKey.value === key && !lossError.value) return
  const seq = ++lossSeq
  const req: Record<string, unknown> = { ...params }
  if (comparePrev.value && canComparePrev.value) {
    req.compareFrom = params.from - (params.to - params.from)
    req.compareTo = params.from
  }
  loss.value = null; lossKey.value = ''
  lossLoading.value = true
  lossError.value = ''
  try {
    const result = await oeeApi.lossAnalysis(req)
    if (disposed || seq !== lossSeq) return
    loss.value = result; lossKey.value = key
  } catch (error) {
    if (!disposed && seq === lossSeq) lossError.value = errorMessage(error, t('oee.loadFailed'))
  } finally {
    if (!disposed && seq === lossSeq) lossLoading.value = false
  }
}
watch(tab, value => {
  if (value === 'loss' && report.value && !pendingConditions.value) void loadLoss()
})
watch(comparePrev, () => { if (tab.value === 'loss' && report.value && !pendingConditions.value) void loadLoss() })
const filteredLines = computed(() => areaId.value ? lines.value.filter(l => l.areaId === areaId.value) : lines.value)
watch(filteredLines, available => { if (lineId.value != null && !available.some(line => line.id === lineId.value)) lineId.value = undefined }, { flush: 'sync' })
const trendRef = ref<HTMLDivElement>(), paretoRef = ref<HTMLDivElement>()
// 没有计划时间与产量时后端仍返回全 0 的 kpi；图表只剩坐标轴，需要盖一层说明
const hasProduction = computed(() => !!kpi.value && (kpi.value.plannedMs > 0 || kpi.value.total > 0))
// 停机图是否有记录，只取决于当前停机口径下的明细；与产量、计划时间无关，零产量也可能有停机。
const hasDowntime = computed(() => pareto.value.length > 0)
let trendChart: echarts.ECharts | null = null, paretoChart: echarts.ECharts | null = null
let querySeq = 0, metaSeq = 0, disposed = false
const lastFilter = ref<ReturnType<typeof filter>>(null), displayedKey = ref(''), exporting = ref(false)
const conditionKey = computed(() => JSON.stringify(filter()))
const pendingConditions = computed(() => !!lastFilter.value && displayedKey.value !== conditionKey.value)
const canExport = computed(() => !!report.value && !!lastFilter.value && !pendingConditions.value && !loading.value && !exporting.value && !queryError.value)
watch(conditionKey, () => {
  querySeq++; lossSeq++; loading.value = false; lossLoading.value = false
  queryError.value = ''; loss.value = null; lossKey.value = ''; lossError.value = ''
}, { flush: 'sync' })

function filter() {
  if (!range.value) return null
  return { from: range.value[0].getTime(), to: range.value[1].getTime(), areaId: areaId.value, lineId: lineId.value, productId: productId.value, shiftId: shiftId.value }
}
const productionEventsLocation = computed(() => {
  const params = lastFilter.value ?? filter()
  return { path: '/production/events', query: { from: params?.from, to: params?.to, lineId: params?.lineId } }
})

// 无计划时间/产量时服务端仍返回全 0：0% 的 OEE 会被误读成「真的停了」，统一显示 —。
const pct = (v?: number | null) => !hasProduction.value || v == null ? '—' : (v * 100).toFixed(1) + '%'
const targetPct = (v: number) => (v * 100).toFixed(1) + '%'
// 封顶前的原始百分比：不经过 hasProduction 的省略逻辑，专门用来解释「封顶 100% 但实际更高」。
const pctPlain = (v?: number | null) => v == null ? '—' : (v * 100).toFixed(1) + '%'
const fmtQty = (v: number) => Number(v.toFixed(0)).toLocaleString()
// 结果摘要里把「区域/产线/产品/班次」都写清楚，避免用户换了筛选却不知道当前结果对应哪组条件。
const areaName = (id?: number) => id == null ? t('oee.allAreas') : (areas.value.find(a => a.id === id)?.name ?? `#${id}`)
const lineName = (id?: number) => id == null ? t('oee.allLines') : (lines.value.find(l => l.id === id)?.name ?? `#${id}`)
const productName = (id?: number) => id == null ? t('oee.allProducts') : (products.value.find(p => p.id === id)?.name ?? `#${id}`)
const shiftName = (id?: number) => id == null ? t('oee.allShifts') : (shifts.value.find(s => s.id === id)?.name ?? `#${id}`)
const coreMetrics = computed(() => {
  const k = kpi.value
  const ready = !!k && hasProduction.value
  const perfRaw = k?.performanceRaw != null && k.performanceClamped ? t('oee.performanceRawNote', [pctPlain(k.performanceRaw)]) : ''
  return [
    { id: 'oee', label: 'OEE', value: k?.oee, target: th.value.targetOee, detail: ready ? 'A × P × Q' : '' },
    { id: 'a', label: t('oee.availability'), value: k?.availability, target: th.value.targetAvailability, detail: ready ? t('oee.numeratorRun', [hours(k!.runMs), hours(k!.plannedMs)]) : '' },
    { id: 'p', label: t('oee.performance') + (k?.performanceClamped ? ' *' : ''), value: k?.performance, target: th.value.targetPerformance, detail: perfRaw || (ready ? t('oee.numeratorPerformance', [fmtQty(k!.idealSeconds ?? 0), fmtQty(k!.runMs / 1000)]) : '') },
    { id: 'q', label: t('oee.quality'), value: k?.quality, target: th.value.targetQuality, detail: ready ? t('oee.numeratorQuality', [fmtQty(k!.good), fmtQty(k!.total)]) : '' }
  ]
})
const metricStatus = (v: number | null | undefined, target: number) => t(!hasProduction.value || v == null ? 'oeeHierarchy.noData' : v >= target ? 'oeeHierarchy.onTarget' : 'oeeHierarchy.belowTarget')
const num = (v?: number | null) => !hasProduction.value || v == null ? '—' : Number(v.toFixed(2))
const count = (v: number) => hasProduction.value ? String(v) : '—'
const ratioPct = (v?: number | null) => !hasProduction.value || v == null ? '—' : `${Number(v.toFixed(2))}%`
const hours = (ms: number) => !hasProduction.value ? '—' : (ms / 3600000).toFixed(2)
const pctClass = (v: number | null | undefined, target: number) => !hasProduction.value || v == null ? '' : v >= target ? '' : v >= target * 0.85 ? 'warn' : 'bad'

function onRangeChange() { activeQuick.value = null; drillOrigin.value = null }
function setQuick(h: number) {
  if (exporting.value) return
  drillOrigin.value = null; activeQuick.value = h; range.value = [new Date(Date.now() - h * 3600000), new Date()]
  void load()
}
async function refreshMeta() {
  if (disposed) return
  const seq = ++metaSeq
  try {
    const [a, l, p, s] = await Promise.all([areaApi.list(), oeeApi.lines(), oeeApi.products(), oeeApi.shifts()])
    if (disposed || seq !== metaSeq) return
    areas.value = a; lines.value = l; products.value = p; shifts.value = s
    metaError.value = ''
  } catch (error) {
    if (!disposed && seq === metaSeq) metaError.value = errorMessage(error, t('oee.loadFailed'))
  }
}
async function load() {
  if (disposed || loading.value || exporting.value) return
  const params = filter(), key = conditionKey.value, seq = ++querySeq
  if (!params || !Number.isFinite(params.from) || !Number.isFinite(params.to) || params.from >= params.to) { queryError.value = t('trendsView.invalidRange'); return }
  loading.value = true
  queryError.value = ''
  try {
    const result = await oeeApi.analytics(params)
    if (disposed || seq !== querySeq) return
    report.value = result; lastFilter.value = params; displayedKey.value = key
    const patch = { from: params.from, to: params.to, areaId: params.areaId, lineId: params.lineId, productId: params.productId, shiftId: params.shiftId }
    querySync.note(route.query, patch)
    replaceQuery(router, route.query, patch)
    await nextTick(); if (!disposed) renderCharts()
    if (tab.value === 'loss') void loadLoss()
    queryError.value = ''
  } catch (error) {
    if (!disposed && seq === querySeq) queryError.value = errorMessage(error, t('oee.loadFailed'))
  } finally { if (!disposed && seq === querySeq) loading.value = false }
}
function renderCharts() {
  if (!report.value || !trendRef.value || !paretoRef.value) return
  trendChart ??= echarts.init(trendRef.value); paretoChart ??= echarts.init(paretoRef.value)
  const p = chartPalette()
  const trend = report.value.trend
  trendChart.setOption({
    textStyle: { color: p.text },
    grid: { left: 8, right: 12, top: 60, bottom: 24, containLabel: true },
    tooltip: { trigger: 'axis' },
    legend: { data: ['OEE', 'A', 'P', 'Q'], textStyle: { color: p.text } },
    xAxis: { type: 'category', data: trend.map(x => x.label), axisLabel: { color: p.muted } },
    yAxis: { type: 'value', max: 100, axisLabel: { formatter: '{value}%', color: p.muted }, splitLine: { lineStyle: { color: p.split } } },
    series: [
      { name: 'OEE', type: 'line', data: trend.map(x => x.oee == null ? null : +(x.oee * 100).toFixed(2)) },
      { name: 'A', type: 'line', data: trend.map(x => x.availability == null ? null : +(x.availability * 100).toFixed(2)) },
      { name: 'P', type: 'line', data: trend.map(x => x.performance == null ? null : +(x.performance * 100).toFixed(2)) },
      { name: 'Q', type: 'line', data: trend.map(x => x.quality == null ? null : +(x.quality * 100).toFixed(2)) }
    ]
  })
  const bars = pareto.value
  paretoChart.setOption({
    textStyle: { color: p.text },
    grid: { left: 8, right: 8, top: 40, bottom: 24, containLabel: true },
    tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', data: bars.map(x => x.isOther ? t('designReview2.paretoOther') : x.code), axisLabel: { color: p.muted } },
    yAxis: [
      { type: 'value', name: 'h', axisLabel: { color: p.muted }, splitLine: { lineStyle: { color: p.split } } },
      { type: 'value', max: 100, axisLabel: { formatter: '{value}%', color: p.muted }, splitLine: { lineStyle: { color: p.split } } }
    ],
    series: [
      { type: 'bar', data: bars.map(x => +x.hours.toFixed(2)) },
      { type: 'line', yAxisIndex: 1, data: bars.map(x => x.cumulativePercent) }
    ]
  })
}
function drillDay(row: { from: number; to: number }) {
  if (loading.value || exporting.value || pendingConditions.value || !range.value) return
  drillOrigin.value ??= { range: [range.value[0].getTime(), range.value[1].getTime()], quick: activeQuick.value }
  activeQuick.value = null
  range.value = [new Date(row.from), new Date(row.to)]; void load()
}
function restoreRange() {
  if (loading.value || exporting.value || !drillOrigin.value) return
  const origin = drillOrigin.value
  range.value = [new Date(origin.range[0]), new Date(origin.range[1])]
  activeQuick.value = origin.quick
  drillOrigin.value = null
  void load()
}
// 性能率下钻到本页产量/OEE 趋势：不跳转、不改筛选，返回后无需重设条件。
function focusTrend() { trendRef.value?.scrollIntoView({ behavior: 'smooth', block: 'center' }) }
async function exportAs(format: 'xlsx' | 'pdf') {
  if (disposed || !canExport.value || !lastFilter.value) return
  const url = oeeApi.exportUrl({ ...lastFilter.value, format })
  const token = auth.token
  exporting.value = true
  actionError.value = ''
  try {
    await downloadExport(url, `oee.${format}`, token)
  } catch (error) {
    if (!disposed) actionError.value = errorMessage(error, t('oee.loadFailed'))
  } finally { if (!disposed) exporting.value = false }
}

function resize() { trendChart?.resize(); paretoChart?.resize() }
function applyRouteQuery(): void {
  const q = route.query
  const restored = queryRange(q)
  if (restored) range.value = restored
  else range.value = [new Date(Date.now() - 86400000), new Date()]
  activeQuick.value = restored ? null : 24
  drillOrigin.value = null
  areaId.value = queryNumber(q.areaId)
  lineId.value = queryNumber(q.lineId)
  productId.value = queryNumber(q.productId)
  shiftId.value = queryNumber(q.shiftId)
}
watch(() => route.fullPath, () => {
  if (!querySync.changed()) return
  applyRouteQuery()
  void load()
})
let disposeTheme: (() => void) | undefined
onMounted(async () => {
  window.addEventListener('resize', resize)
  disposeTheme = onThemeChanged(() => { if (!disposed) renderCharts() })
  applyRouteQuery(); await refreshMeta(); if (!disposed) await load()
})
onBeforeUnmount(() => { disposed = true; querySeq++; window.removeEventListener('resize', resize); disposeTheme?.(); trendChart?.dispose(); paretoChart?.dispose() })
</script>

<style scoped>
.oee-panel { position: relative; }
.oee-actions {
  display: flex;
  justify-content: flex-end;
  gap: 8px;
  margin-bottom: 8px;
}
.toolbar { display: flex; gap: 8px; align-items: center; margin-bottom: 12px; }
.wrap { flex-wrap: wrap; }
.spacer { flex: 1; }
.kpi-section { margin: 20px 0; }
.kpi-section-title { margin: 0 0 10px; font-size: var(--scada-fs-section); font-weight: 600; }
.core-cards { display: grid; grid-template-columns: minmax(210px, 1.3fr) repeat(3, minmax(0, 1fr)); gap: 12px; }
.card {
  background: var(--scada-panel);
  border: 1px solid var(--scada-border);
  border-left: 3px solid var(--scada-border-strong);
  border-radius: var(--scada-radius);
  padding: 18px;
  box-shadow: var(--scada-shadow-sm);
}
.card .value {
  font-family: var(--scada-font-mono);
  font-variant-numeric: tabular-nums;
  font-size: 28px;
  font-weight: 600;
  color: var(--scada-text);
}
.card .label { font-size: 14px; color: var(--scada-text-secondary); margin: 0 0 10px; font-weight: 500; }
.oee-primary { background: var(--scada-primary-soft); }
.oee-primary .label { font-weight: 600; }
.oee-primary .value { font-size: 38px; line-height: 1.25; }
.metric-target { margin-top: 10px; color: var(--scada-text-secondary); font-size: 13px; }
.metric-status { display: inline-block; margin-top: 8px; font-size: 13px; font-weight: 600; color: var(--scada-text-secondary); }
.metric-status.warn { color: var(--scada-warning); }
.metric-status.bad { color: var(--scada-danger); }
.supporting-section { padding: 16px; background: var(--scada-panel-muted); border-radius: var(--scada-radius); }
.supporting-metrics { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 18px 24px; margin: 0; }
.supporting-metrics > div { min-width: 0; }
.supporting-metrics dt { color: var(--scada-text-secondary); font-size: 13px; }
.supporting-metrics dd { margin: 6px 0 0; font-size: 18px; font-family: var(--scada-font-mono); font-variant-numeric: tabular-nums; overflow-wrap: anywhere; }
.drill-back { margin-bottom: 8px; }
.card.warn { border-left-color: var(--scada-warning); }
.card.bad { border-left-color: var(--scada-danger); }
.chart { height: 280px; }
.chart-wrap { position: relative; }
.chart-empty {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: var(--scada-space-6);
  text-align: center;
  color: var(--scada-text-muted);
  font-size: 13px;
  background: var(--scada-panel);
  border: 1px dashed var(--scada-border);
  border-radius: var(--scada-radius-sm);
}
.metric-detail { margin-top: 6px; color: var(--scada-text-muted); font-size: 12px; font-family: var(--scada-font-mono); font-variant-numeric: tabular-nums; overflow-wrap: anywhere; }
.pareto-scope { margin-bottom: 12px; }
.gap-list { margin: 4px 0 0; padding-left: 18px; }
.gap-list > li { font-size: 13px; line-height: 1.6; }
.note { margin-bottom: 8px; }
.mt { margin-top: 8px; }
.provenance-panel { margin: 10px 0 12px; padding: 12px 14px; border: 1px solid var(--scada-border); border-radius: var(--scada-radius); background: var(--scada-panel-muted); }
.provenance-panel h3 { margin: 0 0 8px; font-size: 13px; color: var(--scada-text-secondary); font-weight: 600; }
.provenance-panel dl { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 8px 14px; margin: 0; }
.provenance-panel dl > div { min-width: 0; }
.provenance-panel dl > div.wide { grid-column: span 2; }
.provenance-panel dt { font-size: 11px; color: var(--scada-text-muted); }
.provenance-panel dd { margin: 2px 0 0; font-size: 12px; overflow-wrap: anywhere; }
.provenance-panel code { font-family: var(--scada-font-mono); font-size: 11px; color: var(--scada-text-secondary); }
.loss-pane { min-height: 120px; }
.loss-toolbar { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; margin-bottom: 10px; }
.loss-section { margin: 16px 0 20px; }
.loss-section h4 { margin: 0 0 8px; font-size: 15px; font-weight: 600; }
.loss-metrics { display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); gap: 10px; margin: 10px 0 4px; }
.loss-metric { display: flex; flex-direction: column; gap: 4px; min-width: 0; padding: 12px; background: var(--scada-panel-muted); border: 1px solid var(--scada-border); border-radius: var(--scada-radius); }
.loss-metric span { font-size: 12px; color: var(--scada-text-secondary); }
.loss-metric strong { font-family: var(--scada-font-mono); font-variant-numeric: tabular-nums; font-size: 18px; overflow-wrap: anywhere; }
.loss-metric small { font-size: 11px; color: var(--scada-text-muted); }
.loss-top3 { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px; }
.loss-top-card { position: relative; padding: 14px; background: var(--scada-panel); border: 1px solid var(--scada-border); border-left: 3px solid var(--scada-primary); border-radius: var(--scada-radius); }
.loss-top-rank { font-size: 12px; color: var(--scada-text-muted); }
.loss-top-name { margin: 4px 0; font-weight: 600; overflow-wrap: anywhere; }
.loss-top-nums { font-size: 13px; color: var(--scada-text-secondary); }
.loss-top-pct { margin-top: 4px; font-family: var(--scada-font-mono); font-size: 20px; font-weight: 600; }
.loss-micro-grid { display: grid; grid-template-columns: repeat(6, minmax(0, 1fr)); gap: 8px; margin-bottom: 10px; }
.loss-micro-grid > div { display: flex; flex-direction: column; gap: 4px; padding: 10px; background: var(--scada-panel-muted); border-radius: var(--scada-radius-sm); }
.loss-micro-grid span { font-size: 12px; color: var(--scada-text-secondary); }
.loss-micro-grid strong { font-family: var(--scada-font-mono); font-variant-numeric: tabular-nums; font-size: 15px; overflow-wrap: anywhere; }
.loss-compare-summary { margin-bottom: 10px; }

@media (max-width: 1100px) {
  .loss-metrics { grid-template-columns: repeat(3, minmax(0, 1fr)); }
  .loss-micro-grid { grid-template-columns: repeat(3, minmax(0, 1fr)); }
}
@media (max-width: 768px) {
  .provenance-panel dl { grid-template-columns: 1fr; }
  .provenance-panel dl > div.wide { grid-column: auto; }
  .loss-metrics, .loss-top3, .loss-micro-grid { grid-template-columns: 1fr; }
}

@media (max-width: 1100px) {
  .core-cards { grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 768px) {
  .supporting-metrics { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; }
  .card { padding: 14px; }
  .oee-primary { grid-column: 1 / -1; }
  .core-card:last-child { grid-column: 1 / -1; }
  :deep(.el-row .el-col) { flex: 0 0 100%; max-width: 100%; }
  :deep(.toolbar .el-date-editor) { display: grid; grid-template-columns: 16px minmax(0, 1fr) 16px; gap: 4px; height: auto; width: 100% !important; flex: 0 0 100%; }
  :deep(.toolbar .el-range-input) { grid-column: 2; width: 100%; height: 28px; text-align: left; }
  :deep(.toolbar .el-range-separator) { display: none; }
  :deep(.toolbar .el-range__icon) { grid-area: 1 / 1 / 3 / 2; margin: 0; align-self: center; }
  :deep(.toolbar .el-range__close-icon) { grid-area: 1 / 3 / 3 / 4; margin: 0; align-self: center; }
}
</style>
