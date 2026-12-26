<template>
  <div class="page spc-page" :aria-busy="loading">
    <div class="panel">
      <ShiftTimeZoneBar readonly />
      <div class="toolbar filter-row">
        <span class="hint">{{ $t('spc.subtitle') }}</span>
        <span class="spacer" />
        <el-select v-model="selectedId" :placeholder="$t('spc.selectChart')" style="width: 260px" data-test="spc-chart-select">
          <el-option v-for="chart in charts" :key="chart.id" :label="chart.name" :value="chart.id" />
        </el-select>
        <el-select v-model="rangeHours" style="width: 130px" data-test="spc-range">
          <el-option v-for="hours in rangeOptions" :key="hours" :label="hours >= 24 ? $t('spc.days', [hours / 24]) : $t('spc.hours', [hours])" :value="hours" />
        </el-select>
        <el-button data-test="spc-refresh" @click="loadAll">{{ $t('spc.refresh') }}</el-button>
        <el-button v-if="canConfigureAny" type="primary" data-test="spc-add" @click="openChart()">{{ $t('spc.addChart') }}</el-button>
        <el-button v-if="selectedChart && canConfigureArea(selectedChart.areaId)" data-test="spc-edit" @click="openChart(selectedChart)">{{ $t('spc.editChart') }}</el-button>
        <el-button v-if="selectedChart && canConfigureArea(selectedChart.areaId)" data-test="spc-reset" @click="resetLimits">{{ $t('spc.resetLimits') }}</el-button>
        <el-popconfirm v-if="selectedChart && canConfigureArea(selectedChart.areaId)" :title="$t('spc.confirmDelete', [selectedChart.name])" @confirm="removeChart">
          <template #reference><el-button type="danger" plain data-test="spc-delete">{{ $t('spc.delete') }}</el-button></template>
        </el-popconfirm>
      </div>
      <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="spc-error" />
      <el-alert v-if="selectedChart?.skipReason" :title="$t('spcSkip.reason', [selectedChart.skipReason])" type="warning" :closable="false" show-icon data-test="spc-skip-reason" />
      <el-empty v-if="!charts.length && !loadError" :description="$t('spc.noCharts')" />

      <template v-if="selectedChart">
        <div class="spc-summary">
          <span>{{ selectedChart.tagName }}<span v-if="selectedChart.unit" class="muted"> · {{ selectedChart.unit }}</span></span>
          <span class="muted">{{ selectedChart.chartType === 'Individuals' ? $t('spc.typeIndividuals') : $t('spc.typeXbarR') }}</span>
          <span class="muted">{{ $t('spc.samplingMode') }}: {{ samplingModeLabel(selectedChart.samplingMode) }}</span>
          <span v-if="selectedChart.processVersion" class="muted">{{ $t('spc.processVersion') }}: {{ selectedChart.processVersion }}</span>
          <span class="muted">{{ $t('spc.samplesCount', [samples.length]) }}</span>
          <span class="muted">{{ $t('spc.validSubgroups', [selectedChart.validSubgroups]) }}</span>
          <span class="muted" data-test="spc-rule-version">{{ $t('businessSemantics.ruleVersion') }}: v{{ selectedChart.ruleVersion ?? selectedChart.revision }}</span>
          <span v-if="selectedChart.ruleSetHash" class="muted" data-test="spc-rule-hash">{{ $t('businessSemantics.ruleHash') }}: <code>{{ shortHash(selectedChart.ruleSetHash) }}</code></span>
          <el-tag v-for="rule in selectedChart.activeRules" :key="rule" :type="warningRules.includes(rule) ? 'warning' : 'danger'" size="small">{{ ruleLabel(rule) }}</el-tag>
          <span v-if="!selectedChart.activeRules.length" class="muted">{{ $t('spc.noActiveRules') }}</span>
          <span class="spacer" />
          <template v-if="selectedChart.latestSample">
            <span class="muted">{{ $t('spc.mean') }} {{ formatQty(selectedChart.latestSample.mean) }}</span>
            <span class="muted">{{ $t('spc.rangeValue') }} {{ selectedChart.latestSample.rangeValid ? formatQty(selectedChart.latestSample.range) : '--' }}</span>
            <span class="muted">{{ $t('spc.baselineCp') }} {{ selectedChart.latestSample.cp == null ? '-' : formatQty(selectedChart.latestSample.cp) }}</span>
            <span class="muted">{{ $t('spc.baselineCpk') }} {{ selectedChart.latestSample.cpk == null ? '-' : formatQty(selectedChart.latestSample.cpk) }}</span>
          </template>
        </div>
        <p class="tiny muted" data-test="spc-capability-hint">{{ $t('spc.capabilityHint') }}</p>
        <p v-if="periodCapability" class="tiny muted" data-test="spc-period-capability">
          {{ $t('spc.periodCapability') }}：Cp {{ formatQty(periodCapability.cp) }} · Cpk {{ formatQty(periodCapability.cpk) }} ·
          {{ $t('spc.periodCapabilityMeta', [periodCapability.count, formatTime(periodCapability.from), formatTime(periodCapability.to)]) }} ·
          {{ periodCapability.hasViolation ? $t('spc.periodHasViolation') : $t('spc.periodNoViolation') }}
        </p>
        <p v-else-if="selectedChart && selectedChart.specUpperLimit == null && selectedChart.specLowerLimit == null" class="tiny muted">{{ $t('spc.periodNeedSpec') }}</p>
        <p v-if="sampleCoverage" class="tiny muted" data-test="spc-coverage">{{ $t('spc.coverageHint', [formatTime(sampleCoverage.from), formatTime(sampleCoverage.to)]) }}</p>
        <el-alert v-if="limitsHint" :title="limitsHint" type="warning" :closable="false" show-icon data-test="spc-limits-hint" />
        <el-alert v-if="baselineIncomplete" :title="$t('spc.sampleInsufficient', [selectedChart!.validSubgroups, selectedChart!.baselineSubgroups])" type="warning" :closable="false" show-icon data-test="spc-sample-insufficient" />
        <el-alert v-if="selectedChart.activeRules.length" :title="$t('spc.activeRulesHint')" type="error" :closable="false" show-icon data-test="spc-active-hint" />
        <el-alert v-if="samplesTruncated" :title="$t('spc.samplesTruncated', [SAMPLE_TAKE])" type="warning" :closable="false" show-icon data-test="spc-samples-truncated" />
        <el-alert v-if="violationsTruncated" :title="$t('spc.violationsTruncated', [VIOLATION_TAKE])" type="warning" :closable="false" show-icon data-test="spc-violations-truncated" />

        <div v-loading="loading" class="spc-charts" data-test="spc-charts">
          <div ref="meanChartRef" class="spc-chart" data-test="spc-mean-chart" />
          <div ref="rangeChartRef" class="spc-chart" data-test="spc-range-chart" />
        </div>

        <div class="panel-subtitle">{{ $t('spc.violations') }}</div>
        <el-table :data="violations" size="small" :empty-text="$t('spc.noViolations')" data-test="spc-violations">
          <el-table-column :label="$t('spc.violationTime')" width="160">
            <template #default="{ row }">{{ formatTime(row.ts) }}</template>
          </el-table-column>
          <el-table-column :label="$t('spc.violationRule')" width="220">
            <template #default="{ row }">{{ ruleLabel(row.rule) }}</template>
          </el-table-column>
          <el-table-column :label="$t('spc.violationType')" width="100">
            <template #default="{ row }">
              <el-tag :type="row.isProvisional ? 'warning' : 'danger'" size="small">{{ row.isProvisional ? $t('spc.provisionalWarning') : $t('spc.formalViolation') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="message" :label="$t('spc.violationMessage')" min-width="280" show-overflow-tooltip />
          <el-table-column :label="$t('spc.violationStatus')" width="100">
            <template #default="{ row }">
              <el-tag :type="row.recoveredTs ? 'info' : 'danger'" size="small">{{ row.recoveredTs ? $t('spc.recovered') : $t('spc.active') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('spc.alarm')" width="100">
            <template #default="{ row }">
              <router-link v-if="row.alarmEventId" :to="`/alarms?focus=${row.alarmEventId}`" class="link">#{{ row.alarmEventId }}</router-link>
              <span v-else class="muted">-</span>
            </template>
          </el-table-column>
        </el-table>
      </template>
    </div>

    <el-dialog v-model="chartDialog" :title="chartForm.id ? $t('spc.editChart') : $t('spc.addChart')" width="760px" destroy-on-close>
      <el-alert v-if="dialogError" :title="dialogError" type="error" :closable="false" show-icon data-test="spc-save-error" />
      <el-form label-width="120px" size="small">
        <el-row :gutter="12">
          <el-col :span="12"><el-form-item :label="$t('spc.name')"><el-input v-model="chartForm.name" data-test="spc-name" /></el-form-item></el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.area')">
              <el-select v-model="chartForm.areaId" style="width: 100%" data-test="spc-area" @change="onAreaChange">
                <el-option v-for="area in configurableAreas" :key="area.id" :label="area.name" :value="area.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.tag')">
              <el-select v-model="chartForm.tagId" filterable style="width: 100%" data-test="spc-tag" :placeholder="$t('spc.tag')">
                <el-option v-for="tag in tagOptions" :key="tag.id" :label="`#${tag.id} ${tag.name}${tag.unit ? ' (' + tag.unit + ')' : ''}`" :value="tag.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.chartType')">
              <el-select v-model="chartForm.chartType" style="width: 100%" @change="onChartTypeChange">
                <el-option :label="$t('spc.typeIndividuals')" value="Individuals" />
                <el-option :label="$t('spc.typeXbarR')" value="XbarR" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.subgroupSize')">
              <el-input-number v-model="chartForm.subgroupSize" :min="1" :max="10" :disabled="chartForm.chartType === 'Individuals'" style="width: 100%" />
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.samplingMode')">
              <el-select v-model="chartForm.samplingMode" style="width: 100%" data-test="spc-sampling-mode">
                <el-option :label="$t('spc.samplingTimer')" value="Timer" />
                <el-option :label="$t('spc.samplingPerPiece')" value="PerPiece" />
                <el-option :label="$t('spc.samplingPerNewSample')" value="PerNewSample" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.samplingInterval')">
              <el-input-number v-model="chartForm.samplingIntervalSec" :min="5" :max="86400" :disabled="chartForm.samplingMode !== 'Timer'" style="width: 100%" />
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('spc.productId')">
              <el-input-number v-model="chartForm.productId" :min="1" :controls="false" style="width: 100%" data-test="spc-product-id" />
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('spc.deviceId')">
              <el-input-number v-model="chartForm.deviceId" :min="1" :controls="false" style="width: 100%" data-test="spc-device-id" />
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="$t('spc.processVersion')">
              <el-input v-model="chartForm.processVersion" maxlength="100" data-test="spc-process-version" />
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.baselineSubgroups')">
              <el-input-number v-model="chartForm.baselineSubgroups" :min="5" :max="100" style="width: 100%" />
            </el-form-item>
          </el-col>
          <el-col :span="12"><el-form-item :label="$t('spc.autoLimits')"><el-switch v-model="chartForm.autoLimits" /></el-form-item></el-col>
          <template v-if="!chartForm.autoLimits">
            <el-col :span="8"><el-form-item :label="$t('spc.ucl')"><el-input-number v-model="chartForm.upperControlLimit" style="width: 100%" /></el-form-item></el-col>
            <el-col :span="8"><el-form-item :label="$t('spc.centerLine')"><el-input-number v-model="chartForm.centerLine" style="width: 100%" /></el-form-item></el-col>
            <el-col :span="8"><el-form-item :label="$t('spc.lcl')"><el-input-number v-model="chartForm.lowerControlLimit" style="width: 100%" /></el-form-item></el-col>
          </template>
          <el-col :span="12"><el-form-item :label="$t('spc.specUpper')"><el-input-number v-model="chartForm.specUpperLimit" style="width: 100%" /></el-form-item></el-col>
          <el-col :span="12"><el-form-item :label="$t('spc.specLower')"><el-input-number v-model="chartForm.specLowerLimit" style="width: 100%" /></el-form-item></el-col>
          <el-col :span="24">
            <el-form-item :label="$t('spc.rules')">
              <el-checkbox v-for="option in ruleOptions" :key="option.rule" v-model="chartForm[option.key]">{{ ruleLabel(option.rule) }}</el-checkbox>
            </el-form-item>
          </el-col>
          <el-col :span="12"><el-form-item :label="$t('spc.alarmDuringBaseline')"><el-switch v-model="chartForm.alarmDuringBaseline" /></el-form-item></el-col>
          <el-col :span="12">
            <el-form-item :label="$t('spc.formalAlarmLevel')">
              <el-select v-model="chartForm.formalAlarmLevel" style="width: 100%" clearable>
                <el-option :label="$t('spc.alarmLevelDefault')" :value="null" />
                <el-option :label="$t('spc.alarmLevelWarning')" value="Warning" />
                <el-option :label="$t('spc.alarmLevelCritical')" value="Critical" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="24"><el-alert :title="$t('spc.baselineAlarmHint')" type="info" :closable="false" show-icon /></el-col>
          <el-col :span="24">
            <el-form-item :label="$t('spc.description')"><el-input v-model="chartForm.description" type="textarea" :rows="2" /></el-form-item>
          </el-col>
        </el-row>
      </el-form>
      <template #footer>
        <el-button @click="chartDialog = false">{{ $t('spc.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" data-test="spc-save" @click="saveChart">{{ $t('spc.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="detailOpen" :title="$t('spc.reviewTitle')" width="760px" data-test="spc-review-dialog">
      <template v-if="detailSample">
        <p class="tiny muted" data-test="spc-review-time">
          {{ formatTime(detailSample.ts) }} · {{ detailSample.limitsProvisional ? $t('spc.reviewProvisional') : $t('spc.reviewFormal') }}
        </p>
        <p v-if="detailSample.ruleVersion || detailSample.ruleSetHash" class="tiny muted" data-test="spc-review-provenance">
          {{ $t('businessSemantics.ruleVersion') }}: v{{ detailSample.ruleVersion ?? 0 }}
          <span v-if="detailSample.ruleSetHash"> · {{ $t('businessSemantics.ruleHash') }}: {{ detailSample.ruleSetHash }}</span>
        </p>
        <div class="review-block">
          <div class="panel-subtitle">{{ $t('spc.reviewValues') }}</div>
          <p class="tiny">{{ detailValues.length ? detailValues.map(formatQty).join(' · ') : $t('spc.reviewNoValues') }}</p>
        </div>
        <div class="review-block">
          <div class="panel-subtitle">{{ $t('spc.reviewRules') }}</div>
          <p class="tiny" data-test="spc-review-rules">{{ detailRules.length ? detailRules.map(ruleLabel).join(' · ') : $t('spc.reviewNoRules') }}</p>
        </div>
        <div class="review-block">
          <div class="panel-subtitle">{{ $t('spc.reviewLimits') }}</div>
          <p class="tiny" data-test="spc-review-limits">
            {{ $t('spc.reviewMeanLimits') }}: {{ formatLimit(detailSample.lowerControlLimit) }} / {{ formatQty(detailSample.centerLine) }} / {{ formatLimit(detailSample.upperControlLimit) }} ·
            {{ $t('spc.reviewRangeLimits') }}: {{ formatLimit(detailSample.rangeLowerControlLimit) }} / {{ formatLimit(detailSample.rangeCenter) }} / {{ formatLimit(detailSample.rangeUpperControlLimit) }}
          </p>
        </div>
        <div class="review-block">
          <div class="panel-subtitle">{{ $t('spc.reviewParticipants') }}</div>
          <el-table :data="detailParticipants" size="small" data-test="spc-review-participants">
            <el-table-column :label="$t('spc.reviewTime')" width="160">
              <template #default="{ row }">{{ formatTime(row.ts) }}</template>
            </el-table-column>
            <el-table-column :label="$t('spc.reviewMean')">
              <template #default="{ row }">{{ formatQty(row.mean) }}</template>
            </el-table-column>
            <el-table-column :label="$t('spc.reviewRange')">
              <template #default="{ row }">{{ row.rangeValid ? formatQty(row.range) : '--' }}</template>
            </el-table-column>
            <el-table-column :label="$t('spc.reviewCodes')" min-width="200">
              <template #default="{ row }">{{ row.codes.length ? row.codes.map(ruleLabel).join('、') : '-' }}</template>
            </el-table-column>
          </el-table>
        </div>
      </template>
      <template #footer><el-button @click="detailOpen = false">{{ $t('spc.cancel') }}</el-button></template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import * as echarts from '../charts'
import { areaApi, deviceApi, spcApi, tagApi } from '../api'
import { errorMessage } from '../api/http'
import { can } from '../access/policies'
import { tr } from '../i18n'
import { usePolling } from '../composables/usePolling'
import { useAuthStore } from '../stores/auth'
import { formatTime } from '../utils'
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'
import { chartPalette, onThemeChanged } from '../theme'
import type { Area, Device, SpcChart, SpcChartInput, SpcChartType, SpcSample, SpcSamplingMode, SpcViolation, SpcViolationRule, Tag } from '../types'

const auth = useAuthStore()
const route = useRoute()
const shortHash = (value: string): string => value.length > 16 ? `${value.slice(0, 16)}…` : value
const charts = ref<SpcChart[]>([])
const areas = ref<Area[]>([])
const devices = ref<Device[]>([])
const tags = ref<Tag[]>([])
const samples = ref<SpcSample[]>([])
const violations = ref<SpcViolation[]>([])
const selectedId = ref<number>()
const rangeHours = ref(8)
const rangeOptions = [2, 8, 24, 72, 168]
// 服务端一次返回的条数上限：达到上限说明所选时段被截断，必须显式提示，避免误读为「完整时段」。
const SAMPLE_TAKE = 2000, VIOLATION_TAKE = 200
const loading = ref(false), saving = ref(false)
const loadError = ref(''), dialogError = ref('')
const chartDialog = ref(false)
const detailOpen = ref(false)
const detailSample = ref<SpcSample | null>(null)
const detailValues = ref<number[]>([])
const detailRules = ref<SpcViolationRule[]>([])
const detailParticipants = ref<{ ts: number; mean: number; range: number; rangeValid: boolean; codes: SpcViolationRule[] }[]>([])
const meanChartRef = ref<HTMLDivElement>()
const rangeChartRef = ref<HTMLDivElement>()
let meanChart: echarts.ECharts | null = null
let rangeChart: echarts.ECharts | null = null
const AUTO_REFRESH_MS = 30000
const SERIES_DEBOUNCE_MS = 200
// 图表数据点 -> 样本序号；插入的断线点映射为 -1。
let meanClickMap: number[] = []
let rangeClickMap: number[] = []
let meanClickBound = false, rangeClickBound = false
const warningRules = computed<SpcViolationRule[]>(() => {
  const provisional = new Set(violations.value.filter(row => row.isProvisional && !row.recoveredTs).map(row => row.rule))
  return (selectedChart.value?.activeRules ?? []).filter(rule => provisional.has(rule))
})

const canConfigureAny = computed(() => can(auth.user, 'Configure'))
const configurableAreas = computed(() => areas.value.filter(area => can(auth.user, 'Configure', area.id)))
const canConfigureArea = (areaId: number) => can(auth.user, 'Configure', areaId)
const selectedChart = computed(() => charts.value.find(chart => chart.id === selectedId.value) ?? null)
const limitsHint = computed(() => {
  const chart = selectedChart.value
  if (!chart || !chart.autoLimits || !chart.limitsProvisional) return ''
  return tr('spc.limitsProvisional', [chart.validSubgroups, chart.baselineSubgroups])
})
const baselineIncomplete = computed(() => {
  const chart = selectedChart.value
  return !!chart && chart.autoLimits && !chart.limitsEstablishedTs && chart.validSubgroups < chart.baselineSubgroups
})

const D2: Record<number, number> = { 2: 1.128, 3: 1.693, 4: 2.059, 5: 2.326, 6: 2.534, 7: 2.704, 8: 2.847, 9: 2.970, 10: 3.078 }
function sampleCodes(sample: SpcSample): SpcViolationRule[] {
  return sample.ruleCodes.split(',').map(code => code.trim()).filter(Boolean) as SpcViolationRule[]
}
function formatLimit(value: number | null | undefined): string {
  return value == null || !Number.isFinite(value) ? tr('spc.reviewNoLimits') : formatQty(value)
}
// 所选时段能力：用窗口内有效样本重新估计组内波动，并同时给出样本数、时段与失控信号。
const periodCapability = computed(() => {
  const chart = selectedChart.value
  if (!chart || (chart.specUpperLimit == null && chart.specLowerLimit == null) || !samples.value.length) return null
  const means = samples.value.map(row => row.mean)
  const mean = means.reduce((sum, value) => sum + value, 0) / means.length
  const rangeValues = chart.chartType === 'Individuals'
    ? samples.value.filter((row, index) => index > 0 && !row.gapBefore && row.rangeValid).map(row => row.range)
    : samples.value.filter(row => row.rangeValid).map(row => row.range)
  if (!rangeValues.length) return null
  const rBar = rangeValues.reduce((sum, value) => sum + value, 0) / rangeValues.length
  const sigma = rBar / (chart.chartType === 'Individuals' ? D2[2] : (D2[chart.subgroupSize] ?? D2[2]))
  if (!Number.isFinite(sigma) || sigma <= 0) return null
  const usl = chart.specUpperLimit, lsl = chart.specLowerLimit
  const cp = usl != null && lsl != null ? (usl - lsl) / (6 * sigma) : null
  const cpk = usl != null && lsl != null
    ? Math.min(usl - mean, mean - lsl) / (3 * sigma)
    : usl != null ? (usl - mean) / (3 * sigma) : lsl != null ? (mean - lsl) / (3 * sigma) : null
  const from = samples.value[0].ts, to = samples.value[samples.value.length - 1].ts
  const hasViolation = samples.value.some(row => row.ruleCodes.length > 0) ||
    violations.value.some(row => !row.recoveredTs && row.ts >= from && row.ts <= to)
  return { cp, cpk, count: samples.value.length, from, to, hasViolation }
})

const sampleCoverage = computed(() => {
  const rows = samples.value
  if (!rows.length) return null
  let from = rows[0].ts, to = rows[0].ts
  for (const row of rows) { if (row.ts < from) from = row.ts; else if (row.ts > to) to = row.ts }
  return { from, to }
})
const samplesTruncated = computed(() => samples.value.length >= SAMPLE_TAKE)
const violationsTruncated = computed(() => violations.value.length >= VIOLATION_TAKE)

const ruleOptions: { key: 'ruleBeyond3Sigma' | 'ruleTwoOfThreeBeyond2Sigma' | 'ruleFourOfFiveBeyond1Sigma' | 'ruleEightOnOneSide' | 'ruleRangeBeyondLimit'; rule: SpcViolationRule }[] = [
  { key: 'ruleBeyond3Sigma', rule: 'Beyond3Sigma' },
  { key: 'ruleTwoOfThreeBeyond2Sigma', rule: 'TwoOfThreeBeyond2Sigma' },
  { key: 'ruleFourOfFiveBeyond1Sigma', rule: 'FourOfFiveBeyond1Sigma' },
  { key: 'ruleEightOnOneSide', rule: 'EightOnOneSide' },
  { key: 'ruleRangeBeyondLimit', rule: 'RangeBeyondLimit' }
]
const ruleLabels: Record<SpcViolationRule, string> = {
  Beyond3Sigma: tr('spc.rule.Beyond3Sigma'),
  TwoOfThreeBeyond2Sigma: tr('spc.rule.TwoOfThreeBeyond2Sigma'),
  FourOfFiveBeyond1Sigma: tr('spc.rule.FourOfFiveBeyond1Sigma'),
  EightOnOneSide: tr('spc.rule.EightOnOneSide'),
  RangeBeyondLimit: tr('spc.rule.RangeBeyondLimit')
}
function ruleLabel(rule: SpcViolationRule): string { return ruleLabels[rule] }
const samplingModeLabels: Record<SpcSamplingMode, string> = {
  Timer: tr('spc.samplingTimer'),
  PerPiece: tr('spc.samplingPerPiece'),
  PerNewSample: tr('spc.samplingPerNewSample')
}
function samplingModeLabel(mode: SpcSamplingMode): string { return samplingModeLabels[mode] ?? mode }

const chartForm = reactive({
  id: 0,
  revision: 0,
  name: '',
  enabled: true,
  areaId: null as number | null,
  tagId: null as number | null,
  chartType: 'Individuals' as SpcChartType,
  subgroupSize: 1,
  samplingMode: 'Timer' as SpcSamplingMode,
  samplingIntervalSec: 60,
  productId: null as number | null,
  deviceId: null as number | null,
  processVersion: '',
  baselineSubgroups: 25,
  autoLimits: true,
  centerLine: null as number | null,
  upperControlLimit: null as number | null,
  lowerControlLimit: null as number | null,
  specUpperLimit: null as number | null,
  specLowerLimit: null as number | null,
  ruleBeyond3Sigma: true,
  ruleTwoOfThreeBeyond2Sigma: true,
  ruleFourOfFiveBeyond1Sigma: true,
  ruleEightOnOneSide: true,
  ruleRangeBeyondLimit: true,
  alarmDuringBaseline: false,
  formalAlarmLevel: null as 'Warning' | 'Critical' | null,
  description: ''
})

function tagAreaId(tag: Tag): number | null {
  if (tag.areaId != null) return tag.areaId
  if (tag.deviceId != null) return devices.value.find(device => device.id === tag.deviceId)?.areaId ?? null
  return null
}
const tagOptions = computed(() => tags.value.filter(tag =>
  tag.dataType !== 'Bool' && tag.dataType !== 'String' && (!chartForm.areaId || tagAreaId(tag) === chartForm.areaId)))
function formatQty(value: number | null | undefined): string {
  if (value == null || !Number.isFinite(value)) return '-'
  return value.toLocaleString(undefined, { maximumFractionDigits: 4 })
}

async function loadCatalogs() {
  try {
    const [areaList, deviceList, tagList] = await Promise.all([areaApi.list(), deviceApi.list(), tagApi.list()])
    areas.value = areaList
    devices.value = deviceList
    tags.value = tagList
  } catch (e) {
    loadError.value = errorMessage(e, tr('spc.loadFailed'))
  }
}
async function loadCharts() {
  try {
    charts.value = await spcApi.charts()
    const tagId = Number(route.query.tagId)
    const matched = Number.isInteger(tagId) && tagId > 0 ? charts.value.find(chart => chart.tagId === tagId) : undefined
    if (matched) selectedId.value = matched.id
    else if (!selectedId.value || !charts.value.some(chart => chart.id === selectedId.value)) {
      selectedId.value = charts.value[0]?.id
    }
    loadError.value = ''
  } catch (e) {
    loadError.value = errorMessage(e, tr('spc.loadFailed'))
  }
}
let seriesSeq = 0
let seriesController: AbortController | undefined
let seriesTimer: number | undefined
// 递增后触发 watch：手动刷新、保存、重置限值、删除后的统一重载入口。
const reloadToken = ref(0)
async function loadAll() {
  await loadCharts()
  // 查询条件变化统一由 watch 防抖调度；这里只推进重载令牌，不直接发请求，避免和 watch 各发一组。
  reloadToken.value++
}
function clearSeriesTimer() {
  if (seriesTimer != null) {
    window.clearTimeout(seriesTimer)
    seriesTimer = undefined
  }
}
// 作废在途请求：序号递增保证过期响应被丢弃，AbortController 让上一次请求真正被取消。
function invalidateSeries() {
  seriesSeq++
  seriesController?.abort()
  seriesController = undefined
}
function clearSeriesView() {
  samples.value = []
  violations.value = []
  loading.value = false
  renderCharts()
}
async function loadSeries() {
  clearSeriesTimer()
  invalidateSeries()
  const chart = selectedChart.value
  if (!chart) {
    // 无选中控制图：复位数据与加载状态，避免旧请求的 loading 卡住。
    clearSeriesView()
    return
  }
  const seq = ++seriesSeq
  const controller = seriesController = new AbortController()
  loading.value = true
  try {
    const to = Date.now()
    const from = to - rangeHours.value * 3600_000
    const [sampleRows, violationRows, chartView] = await Promise.all([
      spcApi.samples(chart.id, { from, to, take: SAMPLE_TAKE }, controller.signal),
      spcApi.violations(chart.id, { from, to, take: VIOLATION_TAKE }, controller.signal),
      spcApi.chart(chart.id, controller.signal)
    ])
    if (seq !== seriesSeq || controller.signal.aborted || chart.id !== selectedId.value) return
    samples.value = sampleRows
    violations.value = violationRows
    const index = charts.value.findIndex(item => item.id === chart.id)
    if (index >= 0) charts.value[index] = chartView
    loadError.value = ''
    await nextTick()
    if (seq !== seriesSeq || controller.signal.aborted || chart.id !== selectedId.value) return
    renderCharts()
  } catch (e) {
    if (seq !== seriesSeq || controller.signal.aborted) return
    loadError.value = errorMessage(e, tr('spc.loadFailed'))
  } finally {
    if (seq === seriesSeq) loading.value = false
  }
}

type SeriesPoint = [number, number | null]
// 缺口处插入空点断线；map 记录每个绘图点对应的样本序号，供点击复核定位。
function buildPlotData(pick: (sample: SpcSample) => number | null): { data: SeriesPoint[]; map: number[] } {
  const data: SeriesPoint[] = []
  const map: number[] = []
  samples.value.forEach((sample, index) => {
    if (sample.gapBefore && index > 0) { data.push([sample.ts - 1, null]); map.push(-1) }
    const value = pick(sample)
    data.push([sample.ts, value])
    map.push(index)
  })
  return { data, map }
}
function limitStepSeries(field: 'centerLine' | 'upperControlLimit' | 'lowerControlLimit' | 'rangeCenter' | 'rangeUpperControlLimit' | 'rangeLowerControlLimit',
  name: string, color: string) {
  return {
    name, type: 'line' as const, step: 'end' as const, showSymbol: false, silent: true,
    data: samples.value.map(sample => [sample.ts, sample[field] ?? null]),
    lineStyle: { color, type: 'dashed' as const, width: 1 }, tooltip: { show: false }, z: 1
  }
}
function renderCharts() {
  if (!meanChartRef.value || !rangeChartRef.value) return
  // 切换/清空控制图时容器可能被重建，旧实例绑在已卸载的 DOM 上，必须按容器重新初始化。
  if (meanChart && meanChart.getDom() !== meanChartRef.value) { meanChart.dispose(); meanChart = null; meanClickBound = false }
  if (rangeChart && rangeChart.getDom() !== rangeChartRef.value) { rangeChart.dispose(); rangeChart = null; rangeClickBound = false }
  if (!meanChart) meanChart = echarts.init(meanChartRef.value)
  if (!rangeChart) rangeChart = echarts.init(rangeChartRef.value)
  if (!meanClickBound && meanChart) { onChartClick(meanChart, 'mean'); meanClickBound = true }
  if (!rangeClickBound && rangeChart) { onChartClick(rangeChart, 'range'); rangeClickBound = true }
  const p = chartPalette()
  const chart = selectedChart.value
  const meanPlot = buildPlotData(sample => sample.mean)
  const rangePlot = buildPlotData(sample => sample.rangeValid ? sample.range : null)
  meanClickMap = meanPlot.map
  rangeClickMap = rangePlot.map
  // 极差规则只标在极差图；两类规则同时命中时各自独立标记。
  const violatingMeans = samples.value
    .filter(sample => sampleCodes(sample).some(code => code !== 'RangeBeyondLimit'))
    .map(sample => ({ coord: [sample.ts, sample.mean], value: tr('spc.violationMark') }))
  const violatingRanges = samples.value
    .filter(sample => sampleCodes(sample).includes('RangeBeyondLimit'))
    .map(sample => ({ coord: [sample.ts, sample.range], value: tr('spc.violationMark') }))
  const axisStyle = { axisLabel: { color: p.muted }, splitLine: { lineStyle: { color: p.split } }, nameTextStyle: { color: p.muted } }
  const base = {
    textStyle: { color: p.text },
    tooltip: { trigger: 'axis' as const, backgroundColor: p.annotationBg, textStyle: { color: p.annotationText } },
    grid: { left: 58, right: 18, top: 28, bottom: 48 },
    xAxis: { type: 'time' as const, ...axisStyle },
    dataZoom: [{ type: 'inside' as const }, { type: 'slider' as const, height: 16, bottom: 8, ...p.zoom }],
    animation: false
  }
  const markPoint = (data: { coord: number[]; value: string }[]) => ({
    symbolSize: 34, data, itemStyle: { color: '#e03131' }, label: { fontSize: 9, color: '#fff' }
  })
  meanChart.setOption({
    ...base,
    title: { text: tr('spc.meanChart'), left: 10, top: 2, textStyle: { fontSize: 13, fontWeight: 'normal', color: p.text } },
    yAxis: { type: 'value' as const, name: chart?.unit ?? '', scale: true, ...axisStyle },
    series: [
      limitStepSeries('upperControlLimit', 'UCL', '#e03131'),
      limitStepSeries('centerLine', 'CL', '#2f9e44'),
      limitStepSeries('lowerControlLimit', 'LCL', '#e03131'),
      {
        name: tr('spc.mean'), type: 'line' as const, showSymbol: true, symbolSize: 5, data: meanPlot.data,
        lineStyle: { width: 1.5 }, z: 3, markPoint: markPoint(violatingMeans)
      }
    ]
  } as echarts.EChartsOption, true)
  rangeChart.setOption({
    ...base,
    title: { text: tr('spc.rangeChart'), left: 10, top: 2, textStyle: { fontSize: 13, fontWeight: 'normal', color: p.text } },
    yAxis: { type: 'value' as const, name: chart?.unit ?? '', scale: true, ...axisStyle },
    series: [
      limitStepSeries('rangeUpperControlLimit', 'R-UCL', '#e03131'),
      limitStepSeries('rangeCenter', 'R-CL', '#2f9e44'),
      limitStepSeries('rangeLowerControlLimit', 'R-LCL', '#e03131'),
      {
        name: tr('spc.rangeValue'), type: 'line' as const, showSymbol: true, symbolSize: 5, data: rangePlot.data,
        lineStyle: { width: 1.5 }, z: 3, markPoint: markPoint(violatingRanges)
      }
    ]
  } as echarts.EChartsOption, true)
}

function openReview(sample: SpcSample) {
  detailSample.value = sample
  detailValues.value = (() => {
    try {
      const parsed = JSON.parse(sample.valuesJson)
      return Array.isArray(parsed) ? parsed.filter((value): value is number => typeof value === 'number' && Number.isFinite(value)) : []
    } catch { return [] }
  })()
  const rules = sampleCodes(sample)
  detailRules.value = rules
  const index = samples.value.findIndex(row => row.id === sample.id)
  const window = rules.includes('EightOnOneSide') ? 8 : rules.includes('FourOfFiveBeyond1Sigma') ? 5
    : rules.includes('TwoOfThreeBeyond2Sigma') ? 3 : 1
  const participants: { ts: number; mean: number; range: number; rangeValid: boolean; codes: SpcViolationRule[] }[] = []
  for (let i = index; i >= 0 && participants.length < window; i--) {
    const row = samples.value[i]
    if (i !== index && row.gapBefore) break
    participants.unshift({ ts: row.ts, mean: row.mean, range: row.range, rangeValid: row.rangeValid, codes: sampleCodes(row) })
  }
  detailParticipants.value = participants
  detailOpen.value = true
}
function onChartClick(instance: echarts.ECharts, which: 'mean' | 'range') {
  instance.on('click', params => {
    const hit = params as { componentType?: string; dataIndex?: number; data?: { coord?: number[] } }
    let sample: SpcSample | undefined
    if (hit.componentType === 'markPoint' && hit.data?.coord?.length) {
      const ts = hit.data.coord[0]
      sample = samples.value.find(row => row.ts === ts)
    } else {
      const map = which === 'mean' ? meanClickMap : rangeClickMap
      const index = map[hit.dataIndex ?? -1] ?? -1
      if (index >= 0) sample = samples.value[index]
    }
    if (sample) openReview(sample)
  })
}

function onAreaChange() {
  const tag = tags.value.find(item => item.id === chartForm.tagId)
  if (tag && tagAreaId(tag) !== chartForm.areaId) chartForm.tagId = null
}
function onChartTypeChange() {
  if (chartForm.chartType === 'Individuals') chartForm.subgroupSize = 1
  else if (chartForm.subgroupSize < 2) chartForm.subgroupSize = 5
}
function openChart(chart?: SpcChart) {
  chartForm.id = chart?.id ?? 0
  chartForm.revision = chart?.revision ?? 0
  chartForm.name = chart?.name ?? ''
  chartForm.enabled = chart?.enabled ?? true
  chartForm.areaId = chart?.areaId ?? configurableAreas.value[0]?.id ?? null
  chartForm.tagId = chart?.tagId ?? null
  chartForm.chartType = chart?.chartType ?? 'Individuals'
  chartForm.subgroupSize = chart?.subgroupSize ?? 1
  chartForm.samplingMode = chart?.samplingMode ?? 'Timer'
  chartForm.samplingIntervalSec = chart?.samplingIntervalSec ?? 60
  chartForm.productId = chart?.productId ?? null
  chartForm.deviceId = chart?.deviceId ?? null
  chartForm.processVersion = chart?.processVersion ?? ''
  chartForm.baselineSubgroups = chart?.baselineSubgroups ?? 25
  chartForm.autoLimits = chart?.autoLimits ?? true
  chartForm.centerLine = chart?.centerLine ?? null
  chartForm.upperControlLimit = chart?.upperControlLimit ?? null
  chartForm.lowerControlLimit = chart?.lowerControlLimit ?? null
  chartForm.specUpperLimit = chart?.specUpperLimit ?? null
  chartForm.specLowerLimit = chart?.specLowerLimit ?? null
  chartForm.ruleBeyond3Sigma = chart?.ruleBeyond3Sigma ?? true
  chartForm.ruleTwoOfThreeBeyond2Sigma = chart?.ruleTwoOfThreeBeyond2Sigma ?? true
  chartForm.ruleFourOfFiveBeyond1Sigma = chart?.ruleFourOfFiveBeyond1Sigma ?? true
  chartForm.ruleEightOnOneSide = chart?.ruleEightOnOneSide ?? true
  chartForm.ruleRangeBeyondLimit = chart?.ruleRangeBeyondLimit ?? true
  chartForm.alarmDuringBaseline = chart?.alarmDuringBaseline ?? false
  chartForm.formalAlarmLevel = chart?.formalAlarmLevel === 'Info' ? null : (chart?.formalAlarmLevel ?? null)
  chartForm.description = chart?.description ?? ''
  dialogError.value = ''
  chartDialog.value = true
}
async function saveChart() {
  if (chartForm.areaId == null || chartForm.tagId == null) {
    dialogError.value = tr('spc.required')
    return
  }
  saving.value = true
  dialogError.value = ''
  try {
    const input: SpcChartInput = {
      name: chartForm.name.trim(), enabled: chartForm.enabled, areaId: chartForm.areaId, tagId: chartForm.tagId,
      chartType: chartForm.chartType, subgroupSize: chartForm.subgroupSize,
      samplingMode: chartForm.samplingMode, productId: chartForm.productId ?? null,
      deviceId: chartForm.deviceId ?? null, processVersion: chartForm.processVersion.trim(),
      samplingIntervalSec: chartForm.samplingIntervalSec, baselineSubgroups: chartForm.baselineSubgroups,
      autoLimits: chartForm.autoLimits, centerLine: chartForm.autoLimits ? null : chartForm.centerLine,
      upperControlLimit: chartForm.autoLimits ? null : chartForm.upperControlLimit,
      lowerControlLimit: chartForm.autoLimits ? null : chartForm.lowerControlLimit,
      specUpperLimit: chartForm.specUpperLimit, specLowerLimit: chartForm.specLowerLimit,
      ruleBeyond3Sigma: chartForm.ruleBeyond3Sigma, ruleTwoOfThreeBeyond2Sigma: chartForm.ruleTwoOfThreeBeyond2Sigma,
      ruleFourOfFiveBeyond1Sigma: chartForm.ruleFourOfFiveBeyond1Sigma,
      ruleEightOnOneSide: chartForm.ruleEightOnOneSide, ruleRangeBeyondLimit: chartForm.ruleRangeBeyondLimit,
      description: chartForm.description.trim(), revision: chartForm.revision,
      alarmDuringBaseline: chartForm.alarmDuringBaseline, formalAlarmLevel: chartForm.formalAlarmLevel
    }
    const saved = chartForm.id ? await spcApi.update(chartForm.id, input) : await spcApi.create(input)
    chartDialog.value = false
    selectedId.value = saved.id
    await loadCharts()
    reloadToken.value++
    ElMessage.success(tr('spc.saved'))
  } catch (e) {
    dialogError.value = errorMessage(e, tr('spc.saveFailed'))
  } finally {
    saving.value = false
  }
}
async function resetLimits() {
  const chart = selectedChart.value
  if (!chart) return
  try {
    await ElMessageBox.confirm(tr('spc.confirmReset', [chart.name]), tr('spc.resetLimits'), { type: 'warning' })
  } catch { return }
  try {
    const updated = await spcApi.resetLimits(chart.id)
    selectedId.value = updated.id
    await loadCharts()
    reloadToken.value++
    ElMessage.success(tr('spc.saved'))
  } catch (e) {
    loadError.value = errorMessage(e, tr('spc.actionFailed'))
  }
}
async function removeChart() {
  const chart = selectedChart.value
  if (!chart) return
  try {
    await spcApi.remove(chart.id)
    selectedId.value = undefined
    await loadCharts()
    reloadToken.value++
    ElMessage.success(tr('spc.deleted'))
  } catch (e) {
    loadError.value = errorMessage(e, tr('spc.deleteFailed'))
  }
}

// 查询条件（控制图、时间范围）与重载令牌统一由 watch 合并处理：条件变化时立即作废在途请求，防抖窗口结束后只发最后一组。
watch([selectedId, rangeHours, reloadToken], () => {
  if (!selectedChart.value) {
    void loadSeries()
    return
  }
  clearSeriesTimer()
  invalidateSeries()
  seriesTimer = window.setTimeout(() => {
    seriesTimer = undefined
    void loadSeries()
  }, SERIES_DEBOUNCE_MS)
})

// 30 秒兜底刷新：页面隐藏时由 usePolling 暂停，编辑弹窗打开、未选控制图或上一轮未完成时跳过。
usePolling(() => loadSeries(), AUTO_REFRESH_MS, {
  enabled: () => !chartDialog.value && !!selectedChart.value && !loading.value
})

function resize() {
  meanChart?.resize()
  rangeChart?.resize()
}
let disposeTheme: (() => void) | undefined
onMounted(async () => {
  await loadCatalogs()
  await loadAll()
  window.addEventListener('resize', resize)
  disposeTheme = onThemeChanged(() => renderCharts())
})
onUnmounted(() => {
  disposeTheme?.()
  clearSeriesTimer()
  invalidateSeries()
  window.removeEventListener('resize', resize)
  meanChart?.dispose()
  rangeChart?.dispose()
  meanChart = null
  rangeChart = null
  meanClickBound = false
  rangeClickBound = false
})
</script>

<style scoped>
.filter-row { flex-wrap: wrap; }
.spc-summary { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; margin: 4px 0 10px; }
.panel-subtitle { margin: 14px 0 6px; font-weight: 600; }
.spc-chart { width: 100%; height: 300px; margin-top: 6px; }
.review-block { margin-top: 8px; }
.review-block .panel-subtitle { margin: 6px 0 4px; font-size: 13px; }
.link { color: var(--el-color-primary); text-decoration: none; }
</style>
