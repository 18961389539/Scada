<template>
  <div class="ha-integrity">
    <el-card shadow="never">
      <div class="head">
        <div>
          <h2 class="title">{{ $t('haIntegrity.title') }}</h2>
          <p class="tiny muted">{{ $t('haIntegrity.subtitle') }}</p>
        </div>
        <div class="actions">
          <el-button :disabled="loading" @click="load">{{ $t('haIntegrity.refresh') }}</el-button>
          <el-button type="primary" plain @click="router.push('/ops')">{{ $t('haIntegrity.backToOps') }}</el-button>
        </div>
      </div>
      <el-alert v-if="error" type="error" :title="error" :closable="false" show-icon class="mt" />
      <el-alert type="info" :title="$t('haIntegrity.unknownCommandHint')" :closable="false" show-icon class="mt" />
    </el-card>

    <el-card shadow="never" class="mt">
      <template #header>
        <div class="card-head">
          <span>{{ $t('haIntegrity.listTitle') }}</span>
          <span class="tiny muted">{{ $t('haIntegrity.autoRefresh') }}</span>
        </div>
      </template>
      <el-table
        v-loading="loading"
        :data="reports"
        size="small"
        :empty-text="$t('haIntegrity.empty')"
        :row-class-name="reportRowClass"
        @row-click="selectReport"
      >
        <el-table-column :label="$t('haIntegrity.colTakeover')" min-width="160" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ row.takeoverId }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('haIntegrity.colNode')" min-width="110" show-overflow-tooltip prop="nodeId" />
        <el-table-column :label="$t('haIntegrity.colTime')" width="170" show-overflow-tooltip>
          <template #default="{ row }">{{ formatTime(row.takeoverTs) }}</template>
        </el-table-column>
        <el-table-column :label="$t('haIntegrity.colStatus')" width="130">
          <template #default="{ row }">
            <el-tag :type="statusTagType(row.status)" size="small">{{ statusText(row.status) }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('haIntegrity.colDiffs')" width="140">
          <template #default="{ row }">
            <span>{{ $t('haIntegrity.reviewCount', [reviewedCountOf(row), pendingReviewCountOf(row)]) }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('haIntegrity.colSummary')" min-width="260" show-overflow-tooltip>
          <template #default="{ row }">{{ row.summary || '—' }}</template>
        </el-table-column>
      </el-table>
      <p v-if="!loading && reports.length === 0" class="tiny muted mt">{{ $t('haIntegrity.emptyHint') }}</p>
    </el-card>

    <template v-if="selected">
      <el-card shadow="never" class="mt">
        <template #header>
          <div class="card-head">
            <div class="report-head">
              <span class="report-title">{{ $t('haIntegrity.reportTitle') }}</span>
              <span class="mono">{{ selected.takeoverId }}</span>
              <el-tag :type="statusTagType(selected.status)" size="small">{{ statusText(selected.status) }}</el-tag>
            </div>
            <el-button
              type="primary"
              size="small"
              :loading="rerunning"
              :disabled="selected.status === 'running'"
              @click="rerun"
            >{{ $t('haIntegrity.rerun') }}</el-button>
          </div>
        </template>
        <el-alert
          v-if="selected.status === 'not_recorded'"
          type="warning"
          :title="$t('haIntegrity.notRecordedHint')"
          :closable="false"
          show-icon
        />
        <el-alert
          v-if="selected.status === 'failed'"
          type="error"
          :title="selected.error ? `${$t('haIntegrity.errorLabel')}: ${selected.error}` : $t('haIntegrity.errorLabel')"
          :closable="false"
          show-icon
        />
        <el-alert
          v-if="selected.status !== 'not_recorded' && !selected.baseline"
          type="warning"
          :title="$t('haIntegrity.noBaselineHint')"
          :closable="false"
          show-icon
          class="mt"
        />
        <p class="tiny muted mt">{{ reportMeta(selected) }}</p>
        <p v-if="selected.summary" class="summary">{{ selected.summary }}</p>
      </el-card>

      <el-card shadow="never" class="mt">
        <template #header>{{ $t('haIntegrity.gapTitle') }}</template>
        <div v-if="!hasGap" class="tiny muted">{{ $t('haIntegrity.gapNone') }}</div>
        <el-descriptions v-else :column="2" border size="small">
          <el-descriptions-item :label="$t('haIntegrity.gapFrom')">{{ gapStartText(selected.gap) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('haIntegrity.gapTo')">{{ gapEndText(selected.gap) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('haIntegrity.gapOpen')">
            {{ selected.gap?.open ? $t('haIntegrity.gapOpenYes') : $t('haIntegrity.gapOpenNo') }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('haIntegrity.gapSources')">{{ gapSourcesText(selected.gap) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('haIntegrity.gapHistorySync')">{{ timeOrDash(selected.gap?.lastHistorySyncTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('haIntegrity.gapRuntimeSync')">{{ timeOrDash(selected.gap?.lastRuntimeSyncTs) }}</el-descriptions-item>
        </el-descriptions>
      </el-card>

      <el-card shadow="never" class="mt">
        <template #header>{{ $t('haIntegrity.modulesTitle') }}</template>
        <div v-if="selected.modules.length === 0" class="tiny muted">{{ $t('haIntegrity.noBaselineHint') }}</div>
        <el-collapse v-else v-model="expandedModules">
          <el-collapse-item v-for="m in selected.modules" :key="m.module" :name="m.module">
            <template #title>
              <div class="module-head">
                <span class="module-name">{{ moduleLabel(m.module) }}</span>
                <el-tag :type="statusTagType(m.status)" size="small">{{ statusText(m.status) }}</el-tag>
                <span class="tiny muted module-summary">{{ m.summary }}</span>
              </div>
            </template>
            <el-table :data="m.facts" size="small" :empty-text="$t('haIntegrity.factsEmpty')">
              <el-table-column :label="$t('haIntegrity.colFactKey')" min-width="170" show-overflow-tooltip>
                <template #default="{ row }">
                  <div class="mono">{{ row.key }}</div>
                  <div class="tiny muted">{{ row.label }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('haIntegrity.colBaseline')" min-width="150" show-overflow-tooltip>
                <template #default="{ row }">{{ factValue(row.baseline) }}</template>
              </el-table-column>
              <el-table-column :label="$t('haIntegrity.colCurrent')" min-width="150" show-overflow-tooltip>
                <template #default="{ row }">{{ factValue(row.current) }}</template>
              </el-table-column>
              <el-table-column :label="$t('haIntegrity.colFactResult')" width="100">
                <template #default="{ row }">
                  <el-tag :type="statusTagType(row.status)" size="small">{{ statusText(row.status) }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('haIntegrity.colDetail')" min-width="200" show-overflow-tooltip>
                <template #default="{ row }">{{ row.detail || '—' }}</template>
              </el-table-column>
            </el-table>
          </el-collapse-item>
        </el-collapse>
      </el-card>

      <el-card shadow="never" class="mt">
        <template #header>
          <div class="card-head">
            <span>{{ $t('haIntegrity.diffsTitle') }}</span>
            <span class="tiny muted">{{ $t('haIntegrity.reviewCount', [reviewedCountOf(selected), pendingReviewCountOf(selected)]) }}</span>
          </div>
        </template>
        <el-table :data="diffRows" size="small" :empty-text="$t('haIntegrity.diffsEmpty')">
          <el-table-column :label="$t('haIntegrity.colDiffModule')" width="100">
            <template #default="{ row }">{{ moduleLabel(row.module) }}</template>
          </el-table-column>
          <el-table-column :label="$t('haIntegrity.colDiffSeverity')" width="100">
            <template #default="{ row }">
              <el-tag :type="row.severity === 'diff' ? 'danger' : 'warning'" size="small">{{ severityText(row.severity) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('haIntegrity.colDiffTitle')" min-width="220" show-overflow-tooltip>
            <template #default="{ row }">
              <div>{{ row.title }}</div>
              <div class="tiny muted mono">{{ row.key }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('haIntegrity.colDiffDetail')" min-width="260" show-overflow-tooltip prop="detail" />
          <el-table-column :label="$t('haIntegrity.colReviewStatus')" min-width="170">
            <template #default="{ row }">
              <template v-if="row.review">
                <el-tag :type="reviewTagType(row.review.result)" size="small">{{ reviewText(row.review.result) }}</el-tag>
                <div class="tiny muted">{{ reviewMeta(row.review) }}</div>
              </template>
              <span v-else class="tiny muted">{{ $t('haIntegrity.reviewNone') }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('haIntegrity.colFactResult')" width="110" fixed="right">
            <template #default="{ row }">
              <el-button v-if="row.needsReview" link type="primary" size="small" @click="openReview(row)">
                {{ $t('haIntegrity.reviewButton') }}
              </el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-card>
    </template>

    <el-dialog v-model="reviewVisible" :title="$t('haIntegrity.reviewDialogTitle')" width="640px">
      <el-descriptions :column="1" border size="small">
        <el-descriptions-item :label="$t('haIntegrity.reviewDialogItem')">
          <div class="mono">{{ reviewForm.itemKey }}</div>
          <div class="tiny muted">{{ reviewTarget?.title ?? '' }}</div>
        </el-descriptions-item>
        <el-descriptions-item :label="$t('haIntegrity.reviewDialogBaseline')">{{ factValue(reviewTarget?.baseline) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('haIntegrity.reviewDialogCurrent')">{{ factValue(reviewTarget?.current) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('haIntegrity.colDiffDetail')">{{ reviewTarget?.detail || '—' }}</el-descriptions-item>
      </el-descriptions>
      <div class="mt">
        <div class="field-label">{{ $t('haIntegrity.reviewDialogResult') }}</div>
        <el-radio-group v-model="reviewForm.result">
          <el-radio-button value="confirmed">{{ $t('haIntegrity.reviewConfirmed') }}</el-radio-button>
          <el-radio-button value="issue">{{ $t('haIntegrity.reviewIssue') }}</el-radio-button>
          <el-radio-button value="ignored">{{ $t('haIntegrity.reviewIgnored') }}</el-radio-button>
        </el-radio-group>
        <div class="tiny muted mt-xs">{{ reviewResultHint }}</div>
      </div>
      <div class="mt">
        <div class="field-label">{{ $t('haIntegrity.reviewNote') }}</div>
        <el-input
          v-model="reviewForm.note"
          type="textarea"
          :rows="3"
          maxlength="500"
          show-word-limit
          :placeholder="$t('haIntegrity.reviewNotePlaceholder')"
        />
      </div>
      <template #footer>
        <el-button @click="reviewVisible = false">{{ $t('haIntegrity.cancel') }}</el-button>
        <el-button type="primary" :loading="reviewBusy" @click="submitReview">{{ $t('haIntegrity.reviewSubmit') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { opsApi } from '../api/ops'
import type { TakeoverIntegrityDiff, TakeoverIntegrityGap, TakeoverIntegrityReport, TakeoverIntegrityReview } from '../api/ops'
import { errorMessage } from '../api/http'
import { formatTime } from '../utils'
import { usePolling } from '../composables/usePolling'
import { tr } from '../i18n'

type TagType = 'success' | 'warning' | 'danger' | 'info'

const router = useRouter()
const reports = ref<TakeoverIntegrityReport[]>([])
const selectedId = ref('')
const selected = computed(() => reports.value.find(r => r.takeoverId === selectedId.value) ?? null)
const loading = ref(false)
const error = ref('')
const rerunning = ref(false)
const expandedModules = ref<string[]>([])

const hasActive = computed(() => reports.value.some(r => r.status === 'pending' || r.status === 'running'))
const hasGap = computed(() => {
  const g = selected.value?.gap
  if (!g) return false
  return Boolean(g.from || g.to || g.open || (g.sources && g.sources.length > 0))
})

function selectReport(row: TakeoverIntegrityReport): void {
  selectedId.value = row.takeoverId
}

function reportRowClass({ row }: { row: TakeoverIntegrityReport }): string {
  return row.takeoverId === selectedId.value ? 'selected-row' : ''
}

async function load(): Promise<void> {
  loading.value = true
  error.value = ''
  try {
    reports.value = await opsApi.takeoverIntegrityList()
    if (!reports.value.some(r => r.takeoverId === selectedId.value)) {
      selectedId.value = reports.value[0]?.takeoverId ?? ''
    }
  } catch (e) {
    error.value = errorMessage(e, tr('haIntegrity.loadFailed'))
  } finally {
    loading.value = false
  }
}

async function rerun(): Promise<void> {
  const report = selected.value
  if (!report) return
  try {
    await ElMessageBox.confirm(tr('haIntegrity.rerunConfirm'), tr('haIntegrity.rerun'), { type: 'warning' })
  } catch {
    return
  }
  rerunning.value = true
  try {
    const updated = await opsApi.rerunTakeoverIntegrity(report.takeoverId)
    replaceReport(updated)
    ElMessage.success(tr('haIntegrity.rerunDone'))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('haIntegrity.rerunFailed')))
  } finally {
    rerunning.value = false
  }
}

function replaceReport(updated: TakeoverIntegrityReport): void {
  const index = reports.value.findIndex(r => r.takeoverId === updated.takeoverId)
  if (index >= 0) reports.value.splice(index, 1, updated)
  else reports.value.unshift(updated)
}

watch(selected, (report) => {
  const modules = report?.modules ?? []
  expandedModules.value = modules.filter(m => m.status !== 'match').map(m => m.module)
}, { immediate: true })

onMounted(() => { void load() })
usePolling(load, 5000, { enabled: () => hasActive.value })

const MODULE_KEYS: Record<string, string> = {
  config: 'haIntegrity.moduleConfig',
  history: 'haIntegrity.moduleHistory',
  alarms: 'haIntegrity.moduleAlarms',
  control: 'haIntegrity.moduleControls',
  recipes: 'haIntegrity.moduleRecipes',
  batches: 'haIntegrity.moduleBatches',
  gateways: 'haIntegrity.moduleGateways'
}

function moduleLabel(module: string): string {
  const key = MODULE_KEYS[module]
  return key ? tr(key) : module
}

const STATUS_KEYS: Record<string, string> = {
  pending: 'haIntegrity.statusPending',
  running: 'haIntegrity.statusRunning',
  completed: 'haIntegrity.statusCompleted',
  failed: 'haIntegrity.statusFailed',
  not_recorded: 'haIntegrity.statusNotRecorded',
  match: 'haIntegrity.statusMatch',
  diff: 'haIntegrity.statusDiff',
  review: 'haIntegrity.statusReview',
  info: 'haIntegrity.statusInfo',
  error: 'haIntegrity.statusError'
}

function statusText(status: string): string {
  const key = STATUS_KEYS[status]
  return key ? tr(key) : status
}

function statusTagType(status: string): TagType {
  if (status === 'completed' || status === 'match') return 'success'
  if (status === 'failed' || status === 'diff' || status === 'error') return 'danger'
  if (status === 'pending' || status === 'running' || status === 'review') return 'warning'
  return 'info'
}

function severityText(severity: string): string {
  return severity === 'diff' ? tr('haIntegrity.severityDiff') : tr('haIntegrity.severityReview')
}

function factValue(value: string | null | undefined): string {
  return value === null || value === undefined || value === '' ? tr('haIntegrity.valueEmpty') : value
}

function timeOrDash(ts: number | null | undefined): string {
  return ts ? formatTime(ts) : tr('haIntegrity.valueEmpty')
}

function reportMeta(report: TakeoverIntegrityReport): string {
  return tr('haIntegrity.reportMeta', [
    report.takeoverId,
    report.nodeId || tr('haIntegrity.valueEmpty'),
    formatTime(report.createdTs),
    report.completedTs ? formatTime(report.completedTs) : tr('haIntegrity.neverCompleted')
  ]) + ' · ' + tr('haIntegrity.runCount', [report.runCount])
}

function gapStartText(gap: TakeoverIntegrityGap | null): string {
  if (!gap) return tr('haIntegrity.valueEmpty')
  return gap.from ? formatTime(gap.from) : tr('haIntegrity.gapNoStart')
}

function gapEndText(gap: TakeoverIntegrityGap | null): string {
  if (!gap) return tr('haIntegrity.valueEmpty')
  if (gap.to) return formatTime(gap.to)
  return gap.open ? tr('haIntegrity.gapStillOpen') : tr('haIntegrity.gapNoEnd')
}

function gapSourcesText(gap: TakeoverIntegrityGap | null): string {
  if (!gap || !gap.sources || gap.sources.length === 0) return tr('haIntegrity.valueEmpty')
  return gap.sources.join('; ')
}

interface DiffRow extends TakeoverIntegrityDiff { review?: TakeoverIntegrityReview }
const diffRows = computed<DiffRow[]>(() => {
  const report = selected.value
  if (!report) return []
  return report.diffs.map(d => ({ ...d, review: reviewOfIn(report, d.key) }))
})

function pendingReviewCountOf(report: TakeoverIntegrityReport): number {
  return report.diffs.filter(d => d.needsReview && !reviewOfIn(report, d.key)).length
}

function reviewedCountOf(report: TakeoverIntegrityReport): number {
  return report.reviews.length
}

function reviewOfIn(report: TakeoverIntegrityReport, itemKey: string): TakeoverIntegrityReview | undefined {
  let latest: TakeoverIntegrityReview | undefined
  for (const review of report.reviews) {
    if (review.itemKey !== itemKey) continue
    if (!latest || review.ts >= latest.ts) latest = review
  }
  return latest
}

function reviewText(result: string): string {
  if (result === 'confirmed') return tr('haIntegrity.reviewConfirmed')
  if (result === 'issue') return tr('haIntegrity.reviewIssue')
  if (result === 'ignored') return tr('haIntegrity.reviewIgnored')
  return result
}

function reviewTagType(result: string): TagType {
  if (result === 'confirmed') return 'success'
  if (result === 'issue') return 'danger'
  return 'info'
}

function reviewMeta(review: TakeoverIntegrityReview): string {
  const who = review.reviewer || tr('haIntegrity.valueEmpty')
  return tr('haIntegrity.reviewBy', [who, formatTime(review.ts)]) + (review.note ? ' · ' + review.note : '')
}

// 人工核实对话框：结果记录在报告 Reviews 与后端 OperationLog 审计中。
const reviewVisible = ref(false)
const reviewBusy = ref(false)
const reviewTarget = ref<TakeoverIntegrityDiff | null>(null)
const reviewForm = reactive({ itemKey: '', result: 'confirmed', note: '' })

const reviewResultHint = computed(() => {
  if (reviewForm.result === 'issue') return tr('haIntegrity.reviewResultIssueDesc')
  if (reviewForm.result === 'ignored') return tr('haIntegrity.reviewResultIgnoredDesc')
  return tr('haIntegrity.reviewResultConfirmedDesc')
})

function openReview(diff: TakeoverIntegrityDiff): void {
  reviewTarget.value = diff
  reviewForm.itemKey = diff.key
  reviewForm.result = 'confirmed'
  reviewForm.note = ''
  reviewVisible.value = true
}

async function submitReview(): Promise<void> {
  const report = selected.value
  if (!report || !reviewForm.itemKey) return
  const note = reviewForm.note.trim()
  if (!note) {
    ElMessage.warning(tr('haIntegrity.reviewNoteRequired'))
    return
  }
  reviewBusy.value = true
  try {
    const updated = await opsApi.reviewTakeoverIntegrity(report.takeoverId, {
      itemKey: reviewForm.itemKey,
      result: reviewForm.result,
      note
    })
    replaceReport(updated)
    reviewVisible.value = false
    ElMessage.success(tr('haIntegrity.reviewSubmitted'))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('haIntegrity.reviewFailed')))
  } finally {
    reviewBusy.value = false
  }
}
</script>

<style scoped>
.ha-integrity { padding: 4px 2px 24px; }
.head, .card-head { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
.report-head { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
.title { margin: 0 0 4px; font-size: 18px; }
.report-title { font-weight: 600; }
.actions { display: flex; gap: 8px; }
.mt { margin-top: 12px; }
.mt-xs { margin-top: 4px; }
.tiny { font-size: 12px; }
.muted { color: var(--el-text-color-secondary); }
.mono { font-family: var(--el-font-family-mono, monospace); word-break: break-all; }
.summary { margin: 8px 0 0; font-size: 13px; line-height: 1.6; white-space: pre-wrap; }
.module-head { display: flex; align-items: center; gap: 10px; min-width: 0; flex: 1; padding-right: 12px; }
.module-name { font-weight: 600; min-width: 76px; }
.module-summary { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.field-label { font-size: 13px; margin-bottom: 6px; font-weight: 600; }
:deep(.selected-row) { background: var(--el-color-primary-light-9); }
:deep(.el-collapse-item__header) { height: auto; min-height: 44px; line-height: 1.4; padding: 6px 0; }
:deep(.el-table .cell) { vertical-align: top; }
</style>