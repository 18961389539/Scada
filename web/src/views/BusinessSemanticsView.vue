<template>
  <div class="page business-semantics-page">
    <div class="sem-heading">
      <div>
        <h2>{{ $t('businessSemantics.title') }}</h2>
        <p class="tiny muted">{{ $t('businessSemantics.subtitle') }}</p>
      </div>
      <el-button :icon="Refresh" :loading="loading" data-test="semantics-refresh" @click="loadAll">
        {{ $t('common.refresh') }}
      </el-button>
    </div>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="semantics-error" />

    <el-tabs v-model="tab" class="semantics-tabs">
      <el-tab-pane :label="$t('businessSemantics.tabs.versions')" name="versions">
        <div class="sem-toolbar">
          <el-select v-model="versionDomain" clearable :placeholder="$t('businessSemantics.domain')" :aria-label="$t('businessSemantics.domain')" style="width: 170px" data-test="semantics-domain-filter" @change="loadVersions">
            <el-option v-for="domain in domainNames" :key="domain" :value="domain" :label="domainLabel(domain)" />
          </el-select>
          <span class="spacer" />
          <el-button type="primary" :loading="publishing" data-test="semantics-publish-oee" @click="publishOee">
            {{ $t('businessSemantics.publishCurrentOee') }}
          </el-button>
        </div>
        <el-table v-loading="loading" :data="versions" size="small" :empty-text="$t('businessSemantics.empty')" data-test="semantics-versions">
          <el-table-column :label="$t('businessSemantics.domain')" width="105" show-overflow-tooltip>
            <template #default="{ row }">{{ domainLabel(row.domain) }}</template>
          </el-table-column>
          <el-table-column prop="scope" :label="$t('businessSemantics.scope')" min-width="120" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.version')" width="85" show-overflow-tooltip>
            <template #default="{ row }">v{{ row.version }}</template>
          </el-table-column>
          <el-table-column :label="$t('businessSemantics.status')" width="100" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag size="small" :type="row.status === 'active' ? 'success' : 'info'">{{ statusLabel(row.status) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('businessSemantics.calendarVersion')" width="100" show-overflow-tooltip>
            <template #default="{ row }">v{{ row.calendarVersion }}</template>
          </el-table-column>
          <el-table-column prop="timeZoneId" :label="$t('businessSemantics.timeZone')" width="150" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.hash')" width="140" show-overflow-tooltip>
            <template #default="{ row }"><code :title="row.definitionHash">{{ shortHash(row.definitionHash) }}</code></template>
          </el-table-column>
          <el-table-column prop="createdBy" :label="$t('businessSemantics.createdBy')" width="110" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.createdAt')" width="160" show-overflow-tooltip>
            <template #default="{ row }">{{ formatTime(row.createdTs) }}</template>
          </el-table-column>
          <el-table-column prop="note" :label="$t('businessSemantics.note')" min-width="150" show-overflow-tooltip />
          <el-table-column :label="$t('common.actions')" width="80" fixed="right">
            <template #default="{ row }">
              <el-button link type="primary" size="small" data-test="semantics-view-version" @click="openVersion(row)">{{ $t('businessSemantics.view') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane :label="$t('businessSemantics.tabs.calendar')" name="calendar">
        <div class="sem-toolbar">
          <span class="tiny muted">{{ $t('businessSemantics.calendarHint') }}</span>
          <span class="spacer" />
          <el-button type="primary" :loading="publishing" data-test="semantics-publish-calendar" @click="publishCalendar">
            {{ $t('businessSemantics.publishCurrentCalendar') }}
          </el-button>
        </div>
        <el-table v-loading="loading" :data="calendarVersions" size="small" :empty-text="$t('businessSemantics.empty')" data-test="semantics-calendar-versions">
          <el-table-column :label="$t('businessSemantics.version')" width="90"><template #default="{ row }">v{{ row.version }}</template></el-table-column>
          <el-table-column prop="timeZoneId" :label="$t('businessSemantics.timeZone')" min-width="170" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.sourceRevision')" width="110"><template #default="{ row }">r{{ row.sourceRevision }}</template></el-table-column>
          <el-table-column :label="$t('businessSemantics.hash')" width="150" show-overflow-tooltip>
            <template #default="{ row }"><code :title="row.definitionHash">{{ shortHash(row.definitionHash) }}</code></template>
          </el-table-column>
          <el-table-column prop="createdBy" :label="$t('businessSemantics.createdBy')" width="110" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.createdAt')" width="165" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.createdTs) }}</template></el-table-column>
          <el-table-column prop="note" :label="$t('businessSemantics.note')" min-width="150" show-overflow-tooltip />
          <el-table-column :label="$t('common.actions')" width="80" fixed="right">
            <template #default="{ row }">
              <el-button link type="primary" size="small" data-test="semantics-view-calendar" @click="openCalendar(row)">{{ $t('businessSemantics.view') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane :label="$t('businessSemantics.tabs.recompute')" name="recompute">
        <section class="sem-card">
          <h3>{{ $t('businessSemantics.recompute.title') }}</h3>
          <el-form label-position="top" class="sem-form" @submit.prevent="runRecompute">
            <el-form-item :label="$t('businessSemantics.domain')">
              <el-select v-model="recomputeDomain" data-test="semantics-recompute-domain">
                <el-option value="oee" :label="domainLabel('oee')" />
                <el-option value="spc" :label="domainLabel('spc')" />
                <el-option value="traceability" :label="domainLabel('traceability')" />
              </el-select>
            </el-form-item>
            <el-form-item v-if="recomputeDomain === 'oee'" :label="$t('businessSemantics.recompute.area')">
              <el-select v-model="oeeAreaId" clearable :placeholder="$t('businessSemantics.recompute.allAreas')" data-test="semantics-recompute-area">
                <el-option v-for="area in areas" :key="area.id" :value="area.id" :label="area.name" />
              </el-select>
            </el-form-item>
            <el-form-item v-if="recomputeDomain === 'oee'" :label="$t('businessSemantics.recompute.targetLine')">
              <el-select v-model="oeeLineId" clearable filterable :placeholder="$t('businessSemantics.recompute.allLines')" data-test="semantics-recompute-line">
                <el-option v-for="line in filteredLines" :key="line.id" :value="line.id" :label="line.name" />
              </el-select>
            </el-form-item>
            <el-form-item v-if="recomputeDomain === 'spc'" :label="$t('businessSemantics.recompute.chart')">
              <el-select v-model="spcChartId" filterable :placeholder="$t('businessSemantics.recompute.selectTarget')" data-test="semantics-recompute-chart">
                <el-option v-for="chart in spcCharts" :key="chart.id" :value="chart.id" :label="chart.name" />
              </el-select>
            </el-form-item>
            <el-form-item v-if="recomputeDomain === 'traceability'" :label="$t('businessSemantics.recompute.job')">
              <el-select v-model="traceabilityJobId" filterable :placeholder="$t('businessSemantics.recompute.selectTarget')" data-test="semantics-recompute-job">
                <el-option v-for="job in traceabilityJobs" :key="job.id" :value="job.id" :label="job.name" />
              </el-select>
            </el-form-item>
            <el-form-item :label="$t('businessSemantics.recompute.range')" class="wide-item">
              <el-date-picker v-model="recomputeRange" type="datetimerange" :aria-label="$t('businessSemantics.recompute.range')" data-test="semantics-recompute-range" />
            </el-form-item>
            <el-form-item :label="$t('businessSemantics.recompute.baseline')">
              <el-select v-model="baselineVersionId" clearable :placeholder="$t('businessSemantics.recompute.latestBefore')" data-test="semantics-recompute-baseline">
                <el-option v-for="version in versionOptions" :key="version.id" :value="version.id" :label="`v${version.version} · ${shortHash(version.definitionHash)}`" />
              </el-select>
            </el-form-item>
            <el-form-item :label="$t('businessSemantics.recompute.candidate')">
              <el-select v-model="candidateVersionId" clearable :placeholder="$t('businessSemantics.recompute.candidateHint')" data-test="semantics-recompute-candidate">
                <el-option v-for="version in versionOptions" :key="version.id" :value="version.id" :label="`v${version.version} · ${shortHash(version.definitionHash)}`" />
              </el-select>
            </el-form-item>
          </el-form>
          <div class="sem-actions">
            <el-button :loading="publishing" data-test="semantics-publish-current" @click="publishCurrent">{{ $t('businessSemantics.publishCurrent') }}</el-button>
            <el-button type="primary" :loading="running" data-test="semantics-recompute-run" @click="runRecompute">{{ $t('businessSemantics.recompute.run') }}</el-button>
          </div>
        </section>

        <div class="sem-subtitle">{{ $t('businessSemantics.recompute.runs') }}</div>
        <el-table v-loading="loading" :data="runs" size="small" :empty-text="$t('businessSemantics.recompute.noRuns')" data-test="semantics-runs">
          <el-table-column prop="id" label="#" width="65" />
          <el-table-column :label="$t('businessSemantics.domain')" width="100"><template #default="{ row }">{{ domainLabel(row.domain) }}</template></el-table-column>
          <el-table-column prop="scope" :label="$t('businessSemantics.scope')" min-width="120" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.recompute.range')" min-width="190" show-overflow-tooltip>
            <template #default="{ row }">{{ formatTime(row.fromTs) }} – {{ formatTime(row.toTs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('businessSemantics.recompute.versions')" width="100">
            <template #default="{ row }">v{{ row.baselineVersion ?? '?' }} → v{{ row.candidateVersion ?? '?' }}</template>
          </el-table-column>
          <el-table-column :label="$t('businessSemantics.recompute.diffCount')" width="85">
            <template #default="{ row }">{{ row.differences?.length ?? 0 }}</template>
          </el-table-column>
          <el-table-column prop="summary" :label="$t('businessSemantics.recompute.summary')" min-width="260" show-overflow-tooltip />
          <el-table-column prop="createdBy" :label="$t('businessSemantics.createdBy')" width="100" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.createdAt')" width="160" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.createdTs) }}</template></el-table-column>
          <el-table-column :label="$t('common.actions')" width="80" fixed="right">
            <template #default="{ row }">
              <el-button link type="primary" size="small" data-test="semantics-view-run" @click="openRun(row)">{{ $t('businessSemantics.view') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>

    <el-dialog v-model="detailOpen" :title="detailTitle" width="860px" data-test="semantics-detail-dialog">
      <pre class="sem-json">{{ detailJson }}</pre>
      <template #footer><el-button @click="detailOpen = false">{{ $t('common.close') }}</el-button></template>
    </el-dialog>

    <el-drawer v-model="runOpen" :title="$t('businessSemantics.recompute.runDetail')" size="62%" data-test="semantics-run-drawer">
      <template v-if="selectedRun">
        <p class="sem-run-summary">{{ selectedRun.summary }}</p>
        <dl class="sem-meta">
          <div><dt>ID</dt><dd>#{{ selectedRun.id }}</dd></div>
          <div><dt>{{ $t('businessSemantics.domain') }}</dt><dd>{{ domainLabel(selectedRun.domain) }}</dd></div>
          <div><dt>{{ $t('businessSemantics.scope') }}</dt><dd>{{ selectedRun.scope }}</dd></div>
          <div><dt>{{ $t('businessSemantics.recompute.versions') }}</dt><dd>v{{ selectedRun.baselineVersion ?? '?' }} → v{{ selectedRun.candidateVersion ?? '?' }}</dd></div>
          <div><dt>{{ $t('businessSemantics.calendarVersion') }}</dt><dd>v{{ selectedRun.calendarVersion }}</dd></div>
          <div><dt>{{ $t('businessSemantics.timeZone') }}</dt><dd>{{ selectedRun.timeZoneId }}</dd></div>
          <div><dt>{{ $t('businessSemantics.recompute.duration') }}</dt><dd>{{ selectedRun.durationMs }} ms</dd></div>
          <div><dt>{{ $t('businessSemantics.createdBy') }}</dt><dd>{{ selectedRun.createdBy }}</dd></div>
          <div class="wide"><dt>{{ $t('businessSemantics.recompute.inputDigest') }}</dt><dd><code>{{ selectedRun.inputDigest }}</code></dd></div>
          <div class="wide"><dt>{{ $t('businessSemantics.recompute.beforeHash') }}</dt><dd><code>{{ selectedRun.beforeHash }}</code></dd></div>
          <div class="wide"><dt>{{ $t('businessSemantics.recompute.afterHash') }}</dt><dd><code>{{ selectedRun.afterHash }}</code></dd></div>
        </dl>
        <div class="sem-subtitle">{{ $t('businessSemantics.recompute.differences') }}</div>
        <el-table :data="selectedRun.differences" size="small" :empty-text="$t('businessSemantics.recompute.noDifferences')" data-test="semantics-run-differences">
          <el-table-column prop="scope" :label="$t('businessSemantics.recompute.scope')" width="110" show-overflow-tooltip />
          <el-table-column prop="metric" :label="$t('businessSemantics.recompute.metric')" min-width="150" show-overflow-tooltip />
          <el-table-column prop="key" :label="$t('businessSemantics.recompute.key')" min-width="120" show-overflow-tooltip />
          <el-table-column :label="$t('businessSemantics.recompute.beforeValue')" min-width="110" show-overflow-tooltip>
            <template #default="{ row }">{{ diffText(row.before, row.beforeText) }}</template>
          </el-table-column>
          <el-table-column :label="$t('businessSemantics.recompute.afterValue')" min-width="110" show-overflow-tooltip>
            <template #default="{ row }">{{ diffText(row.after, row.afterText) }}</template>
          </el-table-column>
          <el-table-column :label="$t('businessSemantics.recompute.delta')" width="100" show-overflow-tooltip>
            <template #default="{ row }">{{ deltaText(row) }}</template>
          </el-table-column>
          <el-table-column prop="detail" :label="$t('businessSemantics.recompute.detail')" min-width="150" show-overflow-tooltip />
        </el-table>
        <el-collapse class="sem-collapse">
          <el-collapse-item :title="$t('businessSemantics.recompute.before')" name="before">
            <pre class="sem-json">{{ pretty(selectedRun.before) }}</pre>
          </el-collapse-item>
          <el-collapse-item :title="$t('businessSemantics.recompute.after')" name="after">
            <pre class="sem-json">{{ pretty(selectedRun.after) }}</pre>
          </el-collapse-item>
        </el-collapse>
      </template>
    </el-drawer>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { Refresh } from '@element-plus/icons-vue'
import { ElMessage } from 'element-plus'
import { areaApi, spcApi } from '../api'
import { businessSemanticsApi, type BusinessRuleVersionView, type FactoryCalendarVersionView, type RecomputeRunView } from '../api/businessSemantics'
import { errorMessage } from '../api/http'
import { oeeApi, type ProductionLine } from '../api/oee'
import { traceabilityApi, type TraceabilityJob } from '../api/traceability'
import { t } from '../i18n'
import type { Area, SpcChart } from '../types'
import { formatTime } from '../utils'

type RecomputeDomain = 'oee' | 'spc' | 'traceability'
const domainNames = ['oee', 'spc', 'traceability']

const tab = ref('versions')
const loading = ref(false)
const publishing = ref(false)
const running = ref(false)
const error = ref('')

const versions = ref<BusinessRuleVersionView[]>([])
const calendarVersions = ref<FactoryCalendarVersionView[]>([])
const runs = ref<RecomputeRunView[]>([])
const versionDomain = ref('')
const areas = ref<Area[]>([])
const lines = ref<ProductionLine[]>([])
const spcCharts = ref<SpcChart[]>([])
const traceabilityJobs = ref<TraceabilityJob[]>([])

const recomputeDomain = ref<RecomputeDomain>('oee')
const recomputeRange = ref<[Date, Date] | null>([new Date(Date.now() - 86_400_000), new Date()])
const oeeAreaId = ref<number>()
const oeeLineId = ref<number>()
const spcChartId = ref<number>()
const traceabilityJobId = ref<number>()
const baselineVersionId = ref<number>()
const candidateVersionId = ref<number>()

const detailOpen = ref(false)
const detailTitle = ref('')
const detailJson = ref('')
const runOpen = ref(false)
const selectedRun = ref<RecomputeRunView | null>(null)

const filteredLines = computed(() => oeeAreaId.value ? lines.value.filter(line => line.areaId === oeeAreaId.value) : lines.value)
const versionOptions = computed(() => {
  const domain = recomputeDomain.value
  const scope = domain === 'oee' ? 'global'
    : domain === 'spc' && spcChartId.value ? `chart:${spcChartId.value}`
      : domain === 'traceability' && traceabilityJobId.value ? `job:${traceabilityJobId.value}` : ''
  if (!scope) return []
  return versions.value.filter(row => row.domain === domain && row.scope === scope).sort((left, right) => right.version - left.version)
})

watch(oeeAreaId, () => {
  if (oeeLineId.value && !filteredLines.value.some(line => line.id === oeeLineId.value)) oeeLineId.value = undefined
})
watch([recomputeDomain, spcChartId, traceabilityJobId], () => {
  if (baselineVersionId.value && !versionOptions.value.some(row => row.id === baselineVersionId.value)) baselineVersionId.value = undefined
  if (candidateVersionId.value && !versionOptions.value.some(row => row.id === candidateVersionId.value)) candidateVersionId.value = undefined
})

function shortHash(value?: string | null): string {
  return value ? `${value.slice(0, 12)}…` : '—'
}
function domainLabel(domain: string): string {
  const key = `businessSemantics.domains.${domain}`
  const value = t(key)
  return value === key ? domain : value
}
function statusLabel(status: string): string {
  const key = `businessSemantics.statuses.${status}`
  const value = t(key)
  return value === key ? status : value
}
function pretty(value: unknown): string {
  try { return JSON.stringify(value ?? {}, null, 2) } catch { return String(value ?? '') }
}
function diffText(numberValue?: number | null, textValue?: string | null): string {
  if (numberValue != null) return Number(numberValue.toFixed(6)).toString()
  if (textValue != null && textValue !== '') return textValue
  return '—'
}
function deltaText(row: { delta?: number | null; relativePercent?: number | null }): string {
  if (row.delta == null) return '—'
  const signed = `${row.delta > 0 ? '+' : ''}${Number(row.delta.toFixed(6))}`
  return row.relativePercent == null ? signed : `${signed} (${row.relativePercent > 0 ? '+' : ''}${Number(row.relativePercent.toFixed(2))}%)`
}

async function loadVersions(): Promise<void> {
  versions.value = await businessSemanticsApi.versions({ domain: versionDomain.value || undefined, take: 500 })
}
async function loadAll(): Promise<void> {
  if (loading.value) return
  loading.value = true
  error.value = ''
  try {
    const [nextVersions, calendars, nextRuns, nextAreas, nextLines, nextCharts, nextJobs] = await Promise.all([
      businessSemanticsApi.versions({ take: 500 }),
      businessSemanticsApi.calendarVersions(100),
      businessSemanticsApi.runs({ take: 200 }),
      areaApi.list(),
      oeeApi.lines(),
      spcApi.charts(),
      traceabilityApi.jobs()
    ])
    versions.value = nextVersions
    calendarVersions.value = calendars
    runs.value = nextRuns
    areas.value = nextAreas
    lines.value = nextLines
    spcCharts.value = nextCharts
    traceabilityJobs.value = nextJobs
  } catch (requestError) {
    error.value = errorMessage(requestError, t('common.loadFailed'))
  } finally {
    loading.value = false
  }
}

function openVersion(row: BusinessRuleVersionView): void {
  detailTitle.value = `${domainLabel(row.domain)} ${row.scope} v${row.version}`
  detailJson.value = pretty(row.definition)
  detailOpen.value = true
}
function openCalendar(row: FactoryCalendarVersionView): void {
  detailTitle.value = `${t('businessSemantics.tabs.calendar')} v${row.version}`
  detailJson.value = pretty(row.shifts)
  detailOpen.value = true
}
async function openRun(row: RecomputeRunView): Promise<void> {
  try {
    selectedRun.value = await businessSemanticsApi.run(row.id)
    runOpen.value = true
  } catch (requestError) {
    error.value = errorMessage(requestError, t('common.loadFailed'))
  }
}

async function publishOee(): Promise<void> {
  if (publishing.value) return
  publishing.value = true
  error.value = ''
  try {
    await businessSemanticsApi.publishOeeRules(t('businessSemantics.publishNote'))
    await loadVersions()
    ElMessage.success(t('businessSemantics.published'))
  } catch (requestError) {
    error.value = errorMessage(requestError, t('common.saveFailed'))
  } finally {
    publishing.value = false
  }
}
async function publishCalendar(): Promise<void> {
  if (publishing.value) return
  publishing.value = true
  error.value = ''
  try {
    await businessSemanticsApi.publishCalendar(t('businessSemantics.publishNote'))
    await loadAll()
    ElMessage.success(t('businessSemantics.published'))
  } catch (requestError) {
    error.value = errorMessage(requestError, t('common.saveFailed'))
  } finally {
    publishing.value = false
  }
}
async function publishCurrent(): Promise<void> {
  if (publishing.value) return
  if (recomputeDomain.value === 'spc' && !spcChartId.value) {
    error.value = t('businessSemantics.recompute.selectTarget')
    return
  }
  if (recomputeDomain.value === 'traceability' && !traceabilityJobId.value) {
    error.value = t('businessSemantics.recompute.selectTarget')
    return
  }
  publishing.value = true
  error.value = ''
  try {
    const note = t('businessSemantics.publishNote')
    if (recomputeDomain.value === 'oee') await businessSemanticsApi.publishOeeRules(note)
    else if (recomputeDomain.value === 'spc') await businessSemanticsApi.publishSpcRules(spcChartId.value!, note)
    else await businessSemanticsApi.publishTraceabilityRules(traceabilityJobId.value!, note)
    await loadVersions()
    ElMessage.success(t('businessSemantics.published'))
  } catch (requestError) {
    error.value = errorMessage(requestError, t('common.saveFailed'))
  } finally {
    publishing.value = false
  }
}

async function runRecompute(): Promise<void> {
  if (running.value) return
  const range = recomputeRange.value
  if (!range || !Number.isFinite(range[0].getTime()) || !Number.isFinite(range[1].getTime()) || range[1].getTime() <= range[0].getTime()) {
    error.value = t('businessSemantics.recompute.selectRange')
    return
  }
  if (recomputeDomain.value === 'spc' && !spcChartId.value) {
    error.value = t('businessSemantics.recompute.selectTarget')
    return
  }
  if (recomputeDomain.value === 'traceability' && !traceabilityJobId.value) {
    error.value = t('businessSemantics.recompute.selectTarget')
    return
  }
  running.value = true
  error.value = ''
  try {
    const from = range[0].getTime()
    const to = range[1].getTime()
    const baseline = baselineVersionId.value
    const candidate = candidateVersionId.value
    const result = recomputeDomain.value === 'oee'
      ? await businessSemanticsApi.recomputeOee({
          from: String(from), to: String(to), areaId: oeeAreaId.value, lineId: oeeLineId.value,
          baselineVersionId: baseline, candidateVersionId: candidate
        })
      : recomputeDomain.value === 'spc'
        ? await businessSemanticsApi.recomputeSpc({ chartId: spcChartId.value!, from, to, baselineVersionId: baseline, candidateVersionId: candidate })
        : await businessSemanticsApi.recomputeTraceability({ jobId: traceabilityJobId.value!, from, to, baselineVersionId: baseline, candidateVersionId: candidate })
    runs.value = await businessSemanticsApi.runs({ take: 200 })
    selectedRun.value = result
    runOpen.value = true
    ElMessage.success(t('businessSemantics.recompute.success'))
  } catch (requestError) {
    error.value = errorMessage(requestError, t('businessSemantics.recompute.failed'))
  } finally {
    running.value = false
  }
}

onMounted(() => { void loadAll() })
</script>

<style scoped>
.business-semantics-page { display: grid; gap: 12px; }
.sem-heading { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; }
.sem-heading h2 { margin: 0 0 4px; }
.sem-heading p { margin: 0; }
.semantics-tabs { background: var(--scada-panel); border: 1px solid var(--scada-border); border-radius: var(--scada-radius); padding: 4px 14px 14px; }
.sem-toolbar, .sem-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 10px; }
.sem-toolbar { justify-content: flex-start; }
.spacer { flex: 1; }
.sem-card { padding: 14px; margin-bottom: 14px; background: var(--scada-panel-muted); border: 1px solid var(--scada-border); border-radius: var(--scada-radius); }
.sem-card h3 { margin: 0 0 10px; font-size: 14px; }
.sem-form { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 4px 12px; }
.sem-form :deep(.el-form-item) { margin-bottom: 8px; }
.sem-form :deep(.el-select), .sem-form :deep(.el-date-editor) { width: 100%; }
.wide-item { grid-column: span 2; }
.sem-subtitle { font-weight: 600; margin: 14px 0 8px; font-size: 14px; }
.sem-run-summary { margin: 0 0 12px; line-height: 1.6; }
.sem-meta { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 10px 14px; margin: 0 0 8px; }
.sem-meta > div { min-width: 0; }
.sem-meta > div.wide { grid-column: span 2; }
.sem-meta dt { font-size: 11px; color: var(--scada-text-muted); }
.sem-meta dd { margin: 2px 0 0; overflow-wrap: anywhere; font-size: 12px; }
.sem-meta code { font-family: var(--scada-font-mono); font-size: 11px; }
.sem-json { max-height: 60vh; overflow: auto; margin: 0; padding: 12px; background: var(--scada-panel-muted); border: 1px solid var(--scada-border); border-radius: var(--scada-radius-sm); font-family: var(--scada-font-mono); font-size: 12px; white-space: pre-wrap; overflow-wrap: anywhere; }
.sem-collapse { margin-top: 12px; }
@media (max-width: 1100px) { .sem-form, .sem-meta { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
@media (max-width: 768px) { .sem-form, .sem-meta { grid-template-columns: 1fr; } .wide-item, .sem-meta > div.wide { grid-column: auto; } }
</style>
