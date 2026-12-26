<template>
  <div class="page page--form traceability-page">
    <div class="trace-heading">
      <h2>{{ $t('traceability.title') }}</h2>
      <el-tooltip :content="$t('traceability.refresh')">
        <el-button :icon="Refresh" :loading="metaLoading" :aria-label="$t('traceability.refresh')" @click="loadMeta" />
      </el-tooltip>
    </div>
    <el-alert v-if="metaError" :title="metaError" type="error" :closable="false" show-icon />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon />

    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('traceability.deviceRecords')" name="records">
        <p class="tiny muted trace-page-hint" data-test="trace-records-hint">{{ $t('traceability.recordsHint') }}</p>
        <div v-if="canControl" class="trace-actions">
          <el-button :icon="Plus" plain type="primary" data-test="trace-add-manual" @click="manualOpen = true">
            {{ $t('traceability.addManual') }}
          </el-button>
        </div>
        <TraceabilityFilter
          v-model="filters"
          :jobs="jobs"
          :outcomes="outcomes"
          :loading="queryLoading"
          @submit="query(1)"
        />
        <el-alert
          v-if="pendingConditions"
          :title="$t('traceQueryReview.conditionsChanged')"
          type="warning"
          :closable="false"
          show-icon
          data-test="trace-pending-conditions"
        />
        <el-alert v-if="queryError" :title="queryError" type="error" :closable="false" show-icon data-test="trace-query-error">
          <p v-if="displayedQuery" class="trace-error-context">{{ $t('traceQueryReview.failedKeepsPrevious') }}</p>
        </el-alert>
        <p v-if="displayedQuery" class="trace-result-context" role="status" data-test="trace-result-context">
          {{ resultContext }}
        </p>
        <el-alert
          v-if="diagnosis"
          :title="diagnosisTitle"
          :type="diagnosisTone"
          :closable="false"
          show-icon
          class="trace-diagnosis"
          data-test="trace-diagnosis"
        >
          <p class="tiny">{{ diagnosis.reason }}</p>
          <ul v-if="diagnosis.facts?.length" class="trace-diagnosis-facts" data-test="trace-diagnosis-facts">
            <li v-for="(fact, index) in diagnosis.facts" :key="`${fact.kind}:${fact.ts}:${index}`">
              <el-tag size="small" :type="diagnosisFactType(fact)">{{ diagnosisFactLabel(fact) }}</el-tag>
              <span>{{ fact.jobName || $t('traceability.unknownStation') }} · {{ formatTime(fact.ts) }}</span>
              <span v-if="fact.detail" class="tiny muted">{{ fact.detail }}</span>
            </li>
          </ul>
          <p v-if="diagnosis.lastEventTitle" class="tiny muted">
            {{ $t('traceability.lastEvent') }}：{{ diagnosis.lastEventTitle }} · {{ diagnosis.lastEventTs ? formatTime(diagnosis.lastEventTs) : '-' }}<span v-if="diagnosis.lastEventDetail"> · {{ diagnosis.lastEventDetail }}</span>
          </p>
          <p v-if="diagnosis.suggestedSignal" class="tiny">{{ $t('traceability.suggestedSignal') }}：{{ diagnosis.suggestedSignal }}</p>
          <p v-if="diagnosis.suggestedArea" class="tiny muted">{{ diagnosis.suggestedArea }}</p>
          <p
            v-if="['NoScanReceived', 'UnableToDetermine', 'HistoryOnly', 'ScanWithoutCapture'].includes(diagnosis.state)"
            class="tiny muted"
          >
            {{ $t('traceability.scanScopeHint') }}
          </p>
        </el-alert>
        <TraceabilityTable
          :records="records"
          :total="total"
          :page="page"
          :loading="queryLoading"
          :error="queryError"
          :displayed-query="displayedQuery"
          :pending-conditions="pendingConditions"
          :can-configure="canConfigure"
          @history="openHistory"
          @version="openVersion"
          @page-change="changePage"
        />
      </el-tab-pane>

      <el-tab-pane :label="$t('traceability.lifecycleTab')" name="lifecycle" lazy>
        <TraceabilityLifecyclePanel
          v-model:overview-sn="overviewSn"
          :overview="overview"
          :loading="overviewLoading"
          :error="overviewError"
          :can-control="canControl"
          @load="loadOverview()"
          @export="openExport"
          @bind="bindOpen = true"
        />
      </el-tab-pane>

      <el-tab-pane :label="$t('traceability.lotReverseTab')" name="lotReverse" lazy>
        <TraceabilityLotReversePanel
          v-model:lot-query="lotQuery"
          :result="lotResult"
          :loading="lotLoading"
          :error="lotError"
          :searched="lotSearched"
          :page="lotPage"
          @search="searchLot"
          @open-lifecycle="openLifecycle"
        />
      </el-tab-pane>

      <el-tab-pane :label="$t('traceability.manualRecords')" name="manualRecords" lazy>
        <TraceabilityManualRecordsPanel
          v-model:filters="manualFilters"
          :jobs="jobs"
          :records="manualRecords"
          :total="manualTotal"
          :page="manualPage"
          :loading="manualLoading"
          :error="manualError"
          :can-approve="canApprove"
          @search="loadManualRecords"
          @approve="row => decideManual(row, true)"
          @reject="row => decideManual(row, false)"
        />
      </el-tab-pane>

      <el-tab-pane :label="$t('traceability.attempts')" name="attempts" lazy>
        <TraceabilityAttemptsPanel
          v-model:filters="attemptFilters"
          :jobs="jobs"
          :attempts="attempts"
          :total="attemptTotal"
          :page="attemptPage"
          :loading="attemptLoading"
          :error="attemptError"
          :attempt-id="attemptId"
          :focused-attempt="focusedAttempt"
          @search="loadAttempts"
          @clear-focus="clearAttemptFocus"
        />
      </el-tab-pane>

      <el-tab-pane :label="$t('traceability.scan')" name="scan" lazy>
        <TraceabilityScanPanel
          ref="scanPanelRef"
          v-model:job-id="scanJobId"
          v-model:sn="scanSn"
          v-model:cycle-no="scanCycleNo"
          v-model:run-kind="scanRunKind"
          v-model:original-record-id="scanOriginalRecordId"
          :scan-jobs="scanJobs"
          :selected-job="selectedScanJob"
          :pending-scans="pendingScans"
          :pending-sn="pendingSn"
          :state="scanState"
          :remaining-text="remainingText"
          :scanning="scanning"
          :original-choices="originalChoices"
          :meta-error="metaError"
          @bind="bindScan"
          @clear="clearScan"
        />
      </el-tab-pane>

      <el-tab-pane :label="$t('traceability.config')" name="config" lazy>
        <TraceabilityJobConfigPanel
          :jobs="jobs"
          :tag-name="tagName"
          :meta-error="metaError"
          :can-configure="canConfigure"
          @add="openJob()"
          @edit="openJob"
        />
      </el-tab-pane>
    </el-tabs>

    <TraceabilityVersionDialog
      v-if="versionOpen"
      v-model="versionOpen"
      :job-id="versionJobId"
      :revision="versionRevision"
    />
    <TraceabilityManualDialog
      v-if="manualOpen"
      v-model="manualOpen"
      :jobs="jobs"
      :tags="tags"
      :default-sn="filters.sn"
      :default-job-id="filters.jobId ?? jobs[0]?.id"
      @saved="onManualSaved"
    />
    <TraceabilityDetailDrawer
      v-if="historyOpen"
      v-model="historyOpen"
      :sn="historySn"
      :refresh-key="historyRefreshKey"
      @open-lifecycle="openLifecycle"
    />
    <TraceabilityJobDialog
      v-if="jobDialogOpen"
      v-model="jobDialogOpen"
      :job="editingJob"
      :devices="devices"
      :tags="tags"
      @saved="onJobSaved"
    />
    <TraceabilityBindLotDialog
      v-if="bindOpen"
      v-model="bindOpen"
      :sn="overview?.sn ?? overviewSn"
      :jobs="jobs"
      @saved="onBindSaved"
    />
    <TraceabilityExportDialog
      v-if="exportOpen"
      v-model="exportOpen"
      :sn="exportSn"
      :initial-format="exportFormat"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, defineAsyncComponent, onMounted, ref } from 'vue'
import { Plus, Refresh } from '@element-plus/icons-vue'
import { useRoute } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { can } from '../access/policies'
import { traceabilityApi, type TraceabilityJob, type TraceabilityManualRecord } from '../api/traceability'
import { useAuthStore } from '../stores/auth'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'
import { formatTime } from '../utils'
import TraceabilityFilter from './traceability/TraceabilityFilter.vue'
import TraceabilityTable from './traceability/TraceabilityTable.vue'
import { diagnosisFactLabel, diagnosisFactType } from './traceability/traceability.mapper'
import type { ExportFormat } from './traceability/traceability.types'
import { useTraceabilityMeta } from './traceability/useTraceabilityMeta'
import { useTraceabilityOperations } from './traceability/useTraceabilityOperations'
import { useTraceabilityOverview } from './traceability/useTraceabilityOverview'
import { useTraceabilityQuery } from './traceability/useTraceabilityQuery'
import { useTraceabilityRealtime } from './traceability/useTraceabilityRealtime'
import './traceability/traceability.css'

const TraceabilityLifecyclePanel = defineAsyncComponent(() => import('./traceability/TraceabilityLifecyclePanel.vue'))
const TraceabilityLotReversePanel = defineAsyncComponent(() => import('./traceability/TraceabilityLotReversePanel.vue'))
const TraceabilityManualRecordsPanel = defineAsyncComponent(() => import('./traceability/TraceabilityManualRecordsPanel.vue'))
const TraceabilityAttemptsPanel = defineAsyncComponent(() => import('./traceability/TraceabilityAttemptsPanel.vue'))
const TraceabilityScanPanel = defineAsyncComponent(() => import('./traceability/TraceabilityScanPanel.vue'))
const TraceabilityJobConfigPanel = defineAsyncComponent(() => import('./traceability/TraceabilityJobConfigPanel.vue'))
const TraceabilityDetailDrawer = defineAsyncComponent(() => import('./traceability/TraceabilityDetailDrawer.vue'))
const TraceabilityExportDialog = defineAsyncComponent(() => import('./traceability/TraceabilityExportDialog.vue'))
const TraceabilityManualDialog = defineAsyncComponent(() => import('./traceability/TraceabilityManualDialog.vue'))
const TraceabilityBindLotDialog = defineAsyncComponent(() => import('./traceability/TraceabilityBindLotDialog.vue'))
const TraceabilityVersionDialog = defineAsyncComponent(() => import('./traceability/TraceabilityVersionDialog.vue'))
const TraceabilityJobDialog = defineAsyncComponent(() => import('./traceability/TraceabilityJobDialog.vue'))

const auth = useAuthStore()
const route = useRoute()
const tab = ref(route.query.tab === 'attempts' ? 'attempts' : 'records')
const scanPanelRef = ref<{ focus?: () => void } | null>(null)

const {
  jobs,
  devices,
  tags,
  pendingScans,
  loading: metaLoading,
  error: metaError,
  loadMeta,
  refreshJobs,
  loadPendingScans
} = useTraceabilityMeta()

const {
  filters,
  records,
  total,
  page,
  loading: queryLoading,
  error: queryError,
  diagnosis,
  displayedQuery,
  pendingConditions,
  diagnosisTone,
  diagnosisTitle,
  resultContext,
  outcomes,
  query,
  changePage,
  applyRouteQuery
} = useTraceabilityQuery({ jobs: () => jobs.value })

const {
  overviewSn,
  overview,
  overviewLoading,
  overviewError,
  lotQuery,
  lotLoading,
  lotError,
  lotSearched,
  lotPage,
  lotResult,
  loadOverview,
  searchLot
} = useTraceabilityOverview()

const realtime = useTraceabilityRealtime({
  active: () => tab.value !== 'records' && !metaLoading.value,
  pollJobs: refreshJobs
})

const {
  manualFilters,
  manualRecords,
  manualTotal,
  manualPage,
  manualLoading,
  manualError,
  loadManualRecords,
  attemptFilters,
  attemptId,
  focusedAttempt,
  attempts,
  attemptTotal,
  attemptPage,
  attemptLoading,
  attemptError,
  loadAttempts,
  clearAttemptFocus,
  scanJobId,
  scanSn,
  scanCycleNo,
  scanRunKind,
  scanOriginalRecordId,
  originalChoices,
  scanning,
  actionError,
  scanJobs,
  selectedScanJob,
  pendingSn,
  scanState,
  remainingText,
  bindScan,
  clearScan
} = useTraceabilityOperations({
  tab,
  jobs,
  pendingScans,
  loadPendingScans,
  refreshMeta: loadMeta,
  clock: realtime.clock,
  focusScanInput: () => scanPanelRef.value?.focus?.()
})

const canConfigure = computed(() => can(auth.user, 'Configure') && can(auth.user, 'Control'))
const canApprove = computed(() => can(auth.user, 'Configure'))
const canControl = computed(() => can(auth.user, 'Control'))
const tagName = (id: number): string => tags.value.find(tag => tag.id === id)?.name ?? `#${id}`

const versionOpen = ref(false)
const versionJobId = ref(0)
const versionRevision = ref(0)
const manualOpen = ref(false)
const bindOpen = ref(false)
const jobDialogOpen = ref(false)
const editingJob = ref<TraceabilityJob | null>(null)
const historyOpen = ref(false)
const historySn = ref('')
const historyRefreshKey = ref(0)
const exportOpen = ref(false)
const exportSn = ref('')
const exportFormat = ref<ExportFormat>('pdf')

function openVersion(row: { jobId: number; jobRevision?: number }): void {
  if (!row.jobRevision) return
  versionJobId.value = row.jobId
  versionRevision.value = row.jobRevision
  versionOpen.value = true
}

function openJob(job?: TraceabilityJob): void {
  editingJob.value = job ?? null
  jobDialogOpen.value = true
}

function openHistory(sn: string): void {
  historySn.value = sn
  historyRefreshKey.value++
  historyOpen.value = true
}

function onManualSaved(sn: string): void {
  if (tab.value === 'manualRecords') void loadManualRecords(1)
  openHistory(sn)
}

async function decideManual(row: TraceabilityManualRecord, approve: boolean): Promise<void> {
  let note = ''
  try {
    const result = await ElMessageBox.prompt(
      tr(approve ? 'businessSemantics.approvalNotePrompt' : 'businessSemantics.rejectionNotePrompt'),
      tr(approve ? 'businessSemantics.approve' : 'businessSemantics.reject'),
      {
        confirmButtonText: tr(approve ? 'businessSemantics.approve' : 'businessSemantics.reject'),
        cancelButtonText: tr('common.cancel'),
        inputPlaceholder: tr('businessSemantics.approvalNote')
      }
    )
    note = result.value ?? ''
  } catch {
    return
  }
  try {
    if (approve) await traceabilityApi.approveManualRecord(row.id, note || undefined)
    else await traceabilityApi.rejectManualRecord(row.id, note || undefined)
    ElMessage.success(tr(approve ? 'businessSemantics.approved' : 'businessSemantics.rejected'))
    await loadManualRecords(manualPage.value)
  } catch (requestError) {
    manualError.value = errorMessage(requestError, tr('traceability.saveFailed'))
  }
}

function onJobSaved(): void {
  void loadMeta()
}

function onBindSaved(sn: string): void {
  void loadOverview(sn, true)
}

async function openLifecycle(sn: string): Promise<void> {
  historyOpen.value = false
  tab.value = 'lifecycle'
  overviewSn.value = sn
  await loadOverview(sn)
}

function openExport(format: ExportFormat): void {
  const current = overview.value
  if (!current?.found) return
  exportSn.value = current.sn
  exportFormat.value = format
  exportOpen.value = true
}

onMounted(async () => {
  const initialPage = applyRouteQuery()
  await Promise.all([loadMeta(), query(initialPage)])
  if (route.query.history === '1' && typeof route.query.sn === 'string') openHistory(route.query.sn)
  if (route.query.tab === 'lifecycle') {
    tab.value = 'lifecycle'
    if (typeof route.query.sn === 'string' && route.query.sn.trim()) {
      overviewSn.value = route.query.sn.trim()
      void loadOverview(overviewSn.value)
    }
  }
})
</script>
