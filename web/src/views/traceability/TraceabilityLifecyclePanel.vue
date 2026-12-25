<template>
  <div class="traceability-lifecycle">
    <p class="tiny muted trace-page-hint" data-test="trace-lifecycle-hint">{{ $t('traceability.lifecycleHint') }}</p>
    <form class="toolbar trace-filters" @submit.prevent="emit('load')">
      <el-input
        v-model="overviewSnModel"
        clearable
        maxlength="200"
        :prefix-icon="Search"
        :placeholder="$t('traceability.snQuery')"
        :aria-label="$t('traceability.snQuery')"
        data-test="trace-overview-sn"
      />
      <el-button
        native-type="submit"
        type="primary"
        :icon="Search"
        :loading="loading"
        :disabled="!overviewSnModel.trim()"
        data-test="trace-overview-load"
      >
        {{ $t('traceability.loadLifecycle') }}
      </el-button>
      <template v-if="overview?.found">
        <el-button :icon="Download" data-test="trace-overview-export-pdf" @click="emit('export', 'pdf')">
          {{ $t('traceability.exportPdf') }}
        </el-button>
        <el-button :icon="Download" data-test="trace-overview-export-xlsx" @click="emit('export', 'xlsx')">
          {{ $t('traceability.exportXlsx') }}
        </el-button>
        <el-button v-if="canControl" :icon="Plus" plain type="primary" data-test="trace-open-bind-lot" @click="emit('bind')">
          {{ $t('traceability.bindMaterialLot') }}
        </el-button>
      </template>
    </form>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="trace-overview-error" />
    <div v-if="loading" v-loading="true" class="trace-history-loading" />
    <template v-else-if="overview">
      <el-empty v-if="!overview.found" :description="$t('traceability.overviewEmpty', [overview.sn])" data-test="trace-overview-empty" />
      <div v-else class="trace-overview" data-test="trace-overview">
        <section class="trace-overview-hero">
          <div class="trace-overview-hero-head">
            <div>
              <div class="tiny muted">{{ $t('traceability.lifecycleTab') }}</div>
              <h3>{{ overview.sn }}</h3>
            </div>
            <el-tag size="large" :type="outcomeTagType(overview.summary.finalResult)" data-test="trace-overview-final">
              {{ outcomeStatusLabel(overview.summary.finalResult) }}
            </el-tag>
          </div>
          <el-descriptions :column="3" border data-test="trace-overview-identity">
            <el-descriptions-item :label="$t('traceability.productModel')">{{ overview.product.productModel || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.productCode')">{{ overview.product.productCode || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.batch')">{{ overview.product.bindingBatchNo || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.recipe')">{{ overview.batch?.recipeName || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.recipeVersion')">{{ overview.batch?.recipeVersion ?? '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.unitName')">{{ overview.batch?.unitName || '-' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.firstRecord')">
              {{ overview.summary.firstTs ? formatTime(overview.summary.firstTs) : '-' }}
            </el-descriptions-item>
            <el-descriptions-item :label="$t('traceability.lastRecord')">
              {{ overview.summary.lastTs ? formatTime(overview.summary.lastTs) : '-' }}
            </el-descriptions-item>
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
              <span class="tiny muted">
                {{ $t('traceability.visits', [station.visits]) }} · {{ $t('traceability.stationPassFail', [station.passed, station.failed]) }}
              </span>
            </div>
          </div>
          <el-empty v-else :image-size="42" :description="$t('traceability.noStations')" />
        </section>

        <section class="trace-overview-section" data-test="trace-overview-materials">
          <h4>{{ $t('traceability.materialLot') }} <span class="tiny muted">{{ overview.materialLots.length }}</span></h4>
          <el-table v-if="overview.materialLots.length" :data="overview.materialLots" size="small" data-test="trace-overview-material-table">
            <el-table-column prop="lotNo" :label="$t('traceability.lotNo')" min-width="140" show-overflow-tooltip />
            <el-table-column :label="$t('traceability.materialName')" min-width="160" show-overflow-tooltip>
              <template #default="{ row }">
                {{ row.materialName || '-' }}<span v-if="row.materialCode" class="tiny muted"> · {{ row.materialCode }}</span>
              </template>
            </el-table-column>
            <el-table-column prop="supplier" :label="$t('traceability.supplier')" min-width="120" show-overflow-tooltip />
            <el-table-column prop="jobName" :label="$t('traceability.station')" min-width="120" show-overflow-tooltip />
            <el-table-column :label="$t('traceability.quantity')" width="100">
              <template #default="{ row }">{{ row.quantity != null ? `${formatNumber(row.quantity)}${row.unit || ''}` : '-' }}</template>
            </el-table-column>
            <el-table-column :label="$t('traceability.boundAt')" min-width="150">
              <template #default="{ row }">{{ formatTime(row.boundTs) }}</template>
            </el-table-column>
            <el-table-column prop="operator" :label="$t('traceability.operator')" width="110" show-overflow-tooltip />
          </el-table>
          <el-empty v-else :image-size="42" :description="$t('traceability.noMaterialLot')" />
        </section>

        <section class="trace-overview-section" data-test="trace-overview-stations">
          <h4>{{ $t('traceability.stationJourney') }} <span class="tiny muted">{{ overview.stations.length }}</span></h4>
          <p class="tiny muted">{{ $t('traceability.stationJourneyHint') }}</p>
          <el-empty v-if="!overview.stations.length" :image-size="42" :description="$t('traceability.noStations')" />
          <div v-else class="trace-lifecycle-stations">
            <article
              v-for="station in overview.stations"
              :key="station.id"
              class="trace-lifecycle-station"
              :data-test="'trace-overview-station-' + station.id"
            >
              <header class="trace-lifecycle-station-head">
                <div class="trace-lifecycle-station-title">
                  <strong>{{ station.stationName }}</strong>
                  <el-tag size="small" :type="outcomeTagType(station.outcome)">{{ outcomeStatusLabel(station.outcome) }}</el-tag>
                  <el-tag v-if="station.runKind !== 'Normal'" size="small" type="warning">
                    {{ runKindLabel(station.runKind) }}<span v-if="station.round"> #{{ station.round }}</span>
                  </el-tag>
                  <el-tag v-if="station.simulated" size="small" type="info">{{ $t('traceability.simulated') }}</el-tag>
                </div>
                <div class="tiny muted">
                  {{ formatTime(station.ts) }} · #{{ station.id }}
                  <span v-if="station.cycleNo"> · {{ $t('traceability.cycleNo') }} {{ station.cycleNo }}</span>
                </div>
              </header>
              <div class="trace-lifecycle-meta tiny muted">
                <span v-if="station.areaName">{{ station.areaName }}</span>
                <span v-if="station.deviceName">{{ station.deviceName }}</span>
                <span>{{ $t('traceability.jobRevision') }} r{{ station.jobRevision }}</span>
                <span>
                  {{ $t('traceability.ack') }}:
                  {{ station.acknowledged ? $t('traceability.acknowledged') : $t('traceability.awaitingReply') }}
                </span>
                <span v-if="station.originalRecordId">
                  {{ $t('traceability.originalRecordRef') }} #{{ station.originalRecordId }}
                  <template v-if="station.originalStationName"> · {{ station.originalStationName }}</template>
                  <template v-if="station.originalOutcome"> · {{ outcomeStatusLabel(station.originalOutcome) }}</template>
                </span>
              </div>
              <el-table v-if="station.parameters.length" :data="station.parameters" size="small" class="trace-lifecycle-params">
                <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.value')" width="130">
                  <template #default="{ row }">{{ formatNumber(row.value) }} {{ row.unit || '' }}</template>
                </el-table-column>
                <el-table-column :label="$t('ux.trace.result')" width="100">
                  <template #default="{ row }">
                    <el-tag v-if="row.outcome" size="small" :type="outcomeTagType(row.outcome)">{{ outcomeStatusLabel(row.outcome) }}</el-tag>
                    <span v-else>-</span>
                  </template>
                </el-table-column>
                <el-table-column :label="$t('traceability.sampledAt')" min-width="150">
                  <template #default="{ row }">{{ row.ts ? formatTime(row.ts) : '-' }}</template>
                </el-table-column>
                <el-table-column :label="$t('traceability.quality')" width="90">
                  <template #default="{ row }">{{ row.quality || '-' }}</template>
                </el-table-column>
              </el-table>
            </article>
          </div>
        </section>

        <section class="trace-overview-section" data-test="trace-overview-vision">
          <h4>{{ $t('traceability.visionSection') }} <span class="tiny muted">{{ overview.visionResults.length }}</span></h4>
          <p class="tiny muted">{{ $t('traceability.visionSectionHint') }}</p>
          <el-empty v-if="!overview.visionResults.length" :image-size="42" :description="$t('traceability.noVision')" />
          <div v-else class="trace-vision-list">
            <article
              v-for="item in overview.visionResults"
              :key="`${item.source}-${item.sourceId}`"
              class="trace-lifecycle-station"
            >
              <header class="trace-lifecycle-station-head">
                <div class="trace-lifecycle-station-title">
                  <strong>{{ item.stationName || '-' }}</strong>
                  <el-tag size="small" type="info">{{ visionSourceLabel(item.source) }}</el-tag>
                  <el-tag size="small" :type="outcomeTagType(item.result)">{{ outcomeStatusLabel(item.result) }}</el-tag>
                  <el-tag v-if="item.inspector" size="small" type="info">{{ item.inspector }}</el-tag>
                </div>
                <div class="tiny muted">
                  {{ formatTime(item.ts) }}<span v-if="item.instrument"> · {{ item.instrument }}</span>
                </div>
              </header>
              <p v-if="item.note" class="tiny muted">{{ item.note }}</p>
              <el-table v-if="item.items.length" :data="item.items" size="small">
                <el-table-column prop="name" :label="$t('traceability.inspectionItems')" min-width="140" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.measuredValue')" width="120">
                  <template #default="{ row }">{{ formatNumber(row.measuredValue) }} {{ row.unit || '' }}</template>
                </el-table-column>
                <el-table-column :label="$t('traceability.nominalValue')" width="110">
                  <template #default="{ row }">{{ formatNumber(row.nominal) }}</template>
                </el-table-column>
                <el-table-column :label="$t('traceability.tolerance')" width="130">
                  <template #default="{ row }">{{ toleranceText(row) }}</template>
                </el-table-column>
                <el-table-column :label="$t('ux.trace.result')" width="90">
                  <template #default="{ row }">
                    <el-tag size="small" :type="row.passed ? 'success' : 'danger'">
                      {{ $t(row.passed ? 'traceability.passed' : 'traceability.failed') }}
                    </el-tag>
                  </template>
                </el-table-column>
              </el-table>
              <el-table v-if="item.parameters.length" :data="item.parameters" size="small">
                <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
                <el-table-column :label="$t('traceability.value')" width="130">
                  <template #default="{ row }">{{ formatNumber(row.value) }} {{ row.unit || '' }}</template>
                </el-table-column>
                <el-table-column :label="$t('ux.trace.result')" width="100">
                  <template #default="{ row }">
                    <el-tag v-if="row.outcome" size="small" :type="outcomeTagType(row.outcome)">{{ outcomeStatusLabel(row.outcome) }}</el-tag>
                    <span v-else>-</span>
                  </template>
                </el-table-column>
                <el-table-column :label="$t('traceability.sampledAt')" min-width="150">
                  <template #default="{ row }">{{ row.ts ? formatTime(row.ts) : '-' }}</template>
                </el-table-column>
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
              <div
                v-for="(curve, index) in row.curves"
                :key="`${row.recordId}-${curve.tagId}-${index}`"
                class="trace-curve-card"
                :data-test="'trace-curve-' + curve.tagId"
              >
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
                  <el-tag size="small" type="info">
                    {{ curve.source === 'History' ? $t('traceability.curveSourceHistory') : $t('traceability.curveSourceCapture') }}
                  </el-tag>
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
            <el-table-column :label="$t('traceability.recipeDownload')" width="100">
              <template #default="{ row }">{{ row.downloadId ? '#' + row.downloadId : '-' }}</template>
            </el-table-column>
            <el-table-column prop="requestedBy" :label="$t('traceability.recipeRequestedBy')" width="110" show-overflow-tooltip />
            <el-table-column :label="$t('traceability.recipeApprovedBy')" width="110" show-overflow-tooltip>
              <template #default="{ row }">{{ row.approvedBy || '-' }}</template>
            </el-table-column>
            <el-table-column :label="$t('traceability.boundAt')" min-width="150">
              <template #default="{ row }">{{ row.startedTs ? formatTime(row.startedTs) : '-' }}</template>
            </el-table-column>
            <el-table-column prop="written" :label="$t('traceability.recipeWritten')" width="100" />
          </el-table>
          <el-empty v-else :image-size="42" :description="$t('traceability.noRecipes')" />
        </section>

        <section class="trace-overview-section" data-test="trace-overview-alarms">
          <h4>{{ $t('traceability.alarmsSection') }} <span class="tiny muted">{{ overview.alarms.length }}</span></h4>
          <p class="tiny muted">{{ $t('traceability.alarmsSectionHint') }}</p>
          <el-table v-if="overview.alarms.length" :data="overview.alarms" size="small">
            <el-table-column :label="$t('traceability.time')" min-width="150">
              <template #default="{ row }">{{ formatTime(row.startTs) }}</template>
            </el-table-column>
            <el-table-column :label="$t('traceability.station')" min-width="120" show-overflow-tooltip>
              <template #default="{ row }">{{ row.stationName || row.deviceName || '-' }}</template>
            </el-table-column>
            <el-table-column prop="message" :label="$t('traceability.alarmMessage')" min-width="200" show-overflow-tooltip />
            <el-table-column prop="level" :label="$t('traceability.alarmLevel')" width="90" />
            <el-table-column prop="state" :label="$t('traceability.alarmState')" width="100" />
            <el-table-column :label="$t('traceability.alarmAckBy')" width="110" show-overflow-tooltip>
              <template #default="{ row }">{{ row.ackUser || '-' }}</template>
            </el-table-column>
          </el-table>
          <el-empty v-else :image-size="42" :description="$t('traceability.noAlarms')" />
        </section>

        <section class="trace-overview-section" data-test="trace-overview-rework">
          <h4>{{ $t('traceability.reworkSection') }} <span class="tiny muted">{{ overview.reworkRetests.length }}</span></h4>
          <p class="tiny muted">{{ $t('traceability.reworkSectionHint') }}</p>
          <el-alert :title="$t('traceability.historyOriginalRetained')" type="info" :closable="false" show-icon />
          <el-table
            v-if="overview.reworkRetests.length"
            :data="overview.reworkRetests"
            size="small"
            data-test="trace-overview-rework-table"
          >
            <el-table-column :label="$t('traceability.time')" min-width="150">
              <template #default="{ row }">{{ formatTime(row.ts) }}</template>
            </el-table-column>
            <el-table-column prop="stationName" :label="$t('traceability.station')" min-width="130" show-overflow-tooltip />
            <el-table-column :label="$t('traceability.reworkType')" width="100">
              <template #default="{ row }">{{ reworkTypeLabel(row.type) }}</template>
            </el-table-column>
            <el-table-column :label="$t('ux.trace.result')" width="100">
              <template #default="{ row }">
                <el-tag size="small" :type="outcomeTagType(row.result)">{{ outcomeStatusLabel(row.result) }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('traceability.originalRecordRef')" min-width="180" show-overflow-tooltip>
              <template #default="{ row }">
                <span v-if="row.originalRecordId">
                  #{{ row.originalRecordId }}
                  <template v-if="row.originalStationName"> · {{ row.originalStationName }}</template>
                  <template v-if="row.originalResult"> · {{ outcomeStatusLabel(row.originalResult) }}</template>
                </span>
                <span v-else>-</span>
              </template>
            </el-table-column>
            <el-table-column prop="round" :label="$t('traceability.reworkRound')" width="70" />
            <el-table-column prop="cycleNo" :label="$t('traceability.cycleNo')" width="120" show-overflow-tooltip />
            <el-table-column :label="$t('traceability.operator')" width="110" show-overflow-tooltip>
              <template #default="{ row }">{{ row.operator || '-' }}</template>
            </el-table-column>
            <el-table-column :label="$t('traceability.note')" min-width="140" show-overflow-tooltip>
              <template #default="{ row }">{{ row.note || '-' }}</template>
            </el-table-column>
          </el-table>
          <el-empty v-else :image-size="42" :description="$t('traceability.noRework')" />
        </section>

        <el-collapse class="trace-overview-extra">
          <el-collapse-item :title="`${$t('traceability.manualSection')} (${overview.manualRecords.length})`" name="manual">
            <el-table v-if="overview.manualRecords.length" :data="overview.manualRecords" size="small">
              <el-table-column :label="$t('traceability.time')" min-width="150">
                <template #default="{ row }">{{ formatTime(row.ts) }}</template>
              </el-table-column>
              <el-table-column prop="jobName" :label="$t('traceability.station')" min-width="130" />
              <el-table-column prop="operator" :label="$t('traceability.operator')" width="110" />
              <el-table-column prop="reason" :label="$t('traceability.reason')" min-width="160" show-overflow-tooltip />
              <el-table-column :label="$t('ux.trace.result')" width="100">
                <template #default="{ row }">
                  <el-tag size="small" :type="outcomeTagType(row.outcome)">{{ outcomeStatusLabel(row.outcome) }}</el-tag>
                </template>
              </el-table-column>
            </el-table>
            <el-empty v-else :image-size="42" :description="$t('traceability.noManual')" />
          </el-collapse-item>
          <el-collapse-item :title="`${$t('traceability.dispositionSection')} (${overview.dispositions.length})`" name="disposition">
            <el-table v-if="overview.dispositions.length" :data="overview.dispositions" size="small">
              <el-table-column :label="$t('traceability.time')" min-width="150">
                <template #default="{ row }">{{ formatTime(row.openedTs) }}</template>
              </el-table-column>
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
  </div>
</template>

<script setup lang="ts">
import { Download, Plus, Search } from '@element-plus/icons-vue'
import type { TraceabilityProductOverview } from '../../api/traceability'
import { formatTime } from '../../utils'
import {
  curvePath,
  formatNumber,
  operatorRoleLabel,
  outcomeStatusLabel,
  outcomeTagType,
  reworkTypeLabel,
  runKindLabel,
  toleranceText,
  visionSourceLabel
} from './traceability.mapper'
import type { ExportFormat } from './traceability.types'

withDefaults(defineProps<{
  overview: TraceabilityProductOverview | null
  loading?: boolean
  error?: string
  canControl?: boolean
}>(), {
  loading: false,
  error: '',
  canControl: false
})

const overviewSnModel = defineModel<string>('overviewSn', { required: true })

const emit = defineEmits<{
  load: []
  export: [format: ExportFormat]
  bind: []
}>()
</script>
