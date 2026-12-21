<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Download, Refresh, RefreshLeft, Search } from '@element-plus/icons-vue'
import {
  projectAcceptanceApi,
  type ProjectAcceptanceCheckResult,
  type ProjectAcceptanceComparison,
  type ProjectAcceptanceExportFormat,
  type ProjectAcceptanceFinding,
  type ProjectAcceptanceFindingDelta,
  type ProjectAcceptanceReport,
  type ProjectAcceptanceReportSummary,
  type ProjectAcceptanceWriteTestReport
} from '../api/projectAcceptance'
import { errorMessage } from '../api/http'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { downloadBlob, formatTime } from '../utils'
import { tr } from '../i18n'

const router = useRouter()
const auth = useAuthStore()

const reports = ref<ProjectAcceptanceReportSummary[]>([])
const report = ref<ProjectAcceptanceReport | null>(null)
const loading = ref(false)
const reportLoading = ref(false)
const running = ref(false)
const exportingFormat = ref<ProjectAcceptanceExportFormat | ''>('')
const recheckingKey = ref('')
const activeCategory = ref('all')
const error = ref('')

const compareFrom = ref('')
const compareTo = ref('')
const comparing = ref(false)
const comparison = ref<ProjectAcceptanceComparison | null>(null)

const writeTests = ref<ProjectAcceptanceWriteTestReport[]>([])
const writeTestSubmitting = ref(false)
const lastWriteTest = ref<ProjectAcceptanceWriteTestReport | null>(null)
const writeTestForm = reactive<{ tagId: number | undefined; value: number; confirm: boolean }>({
  tagId: undefined,
  value: 0,
  confirm: false
})

const canControl = computed(() => can(auth.user, 'Control'))
const categories = computed(() => report.value?.categories ?? [])
const visibleCategories = computed(() =>
  activeCategory.value === 'all' ? categories.value : categories.value.filter(item => item.key === activeCategory.value)
)
const allChecks = computed(() => categories.value.flatMap(item => item.checks))
const failedChecks = computed(() => allChecks.value.filter(check => isNonPass(check.status)))
const recheckAllLoading = computed(() => recheckingKey.value === '__all__')

const compareVerdict = computed<{ type: 'success' | 'warning' | 'danger' | 'info'; text: string } | null>(() => {
  const current = comparison.value
  if (!current) return null
  const summary = current.summary
  if (current.sameResults) return { type: 'success', text: tr('projectAcceptance.compareVerdictSame') }
  if (num(summary.regressed) > 0) {
    return {
      type: 'danger',
      text: tr('projectAcceptance.compareVerdictRegressed', {
        regressed: num(summary.regressed),
        added: num(summary.newFindings)
      })
    }
  }
  if (num(summary.improved) > 0 || num(summary.resolvedFindings) > 0) {
    return {
      type: 'success',
      text: tr('projectAcceptance.compareVerdictImproved', {
        improved: num(summary.improved),
        resolved: num(summary.resolvedFindings)
      })
    }
  }
  return {
    type: 'warning',
    text: tr('projectAcceptance.compareVerdictChanged', {
      added: num(summary.newFindings),
      resolved: num(summary.resolvedFindings)
    })
  }
})

function num(value: number | string | null | undefined): number {
  const parsed = Number(value ?? 0)
  return Number.isFinite(parsed) ? parsed : 0
}

function shortHash(value: string): string {
  return value.length > 18 ? `${value.slice(0, 18)}…` : value
}

function statusKey(status: string): 'pass' | 'warning' | 'fail' {
  const value = (status || '').toLowerCase()
  if (value === 'fail' || value === 'failed' || value === 'error') return 'fail'
  if (value === 'warning' || value === 'warn') return 'warning'
  return 'pass'
}

function isNonPass(status: string): boolean {
  return statusKey(status) !== 'pass'
}

function statusLabel(status: string): string {
  const key = statusKey(status)
  return tr(`projectAcceptance.status${key === 'pass' ? 'Pass' : key === 'warning' ? 'Warning' : 'Fail'}`)
}

function resultLabel(status: string): string {
  const key = statusKey(status)
  return tr(`projectAcceptance.result${key === 'pass' ? 'Pass' : key === 'warning' ? 'Warning' : 'Fail'}`)
}

function statusTagType(status: string): 'success' | 'warning' | 'danger' {
  const key = statusKey(status)
  return key === 'pass' ? 'success' : key === 'warning' ? 'warning' : 'danger'
}

function statusClass(status: string): string {
  return `is-${statusKey(status)}`
}

function kindLabel(kind: string): string {
  return kind === 'recheck' ? tr('projectAcceptance.kindRecheck') : tr('projectAcceptance.kindAcceptance')
}

function severityLabel(severity: string): string {
  return severity === 'error' ? tr('projectAcceptance.severityError') : tr('projectAcceptance.severityWarning')
}

function severityType(severity: string): 'danger' | 'warning' {
  return severity === 'error' ? 'danger' : 'warning'
}

function changeLabel(change: string): string {
  const map: Record<string, string> = {
    unchanged: 'changeUnchanged',
    improved: 'changeImproved',
    regressed: 'changeRegressed',
    changed: 'changeChanged',
    added: 'changeAdded',
    removed: 'changeRemoved'
  }
  return tr(`projectAcceptance.${map[change] ?? 'changeChanged'}`)
}

function changeTagType(change: string): 'success' | 'warning' | 'danger' | 'info' | 'primary' {
  if (change === 'improved' || change === 'added') return 'success'
  if (change === 'regressed' || change === 'removed') return 'danger'
  if (change === 'changed') return 'warning'
  return 'info'
}

function targetText(finding: Pick<ProjectAcceptanceFinding | ProjectAcceptanceFindingDelta, 'targetType' | 'targetId' | 'targetName'>): string {
  const parts: string[] = []
  if (finding.targetType) parts.push(finding.targetType)
  if (finding.targetName) parts.push(finding.targetName)
  if (finding.targetId !== null && finding.targetId !== undefined && finding.targetId !== '') parts.push(`#${finding.targetId}`)
  return parts.join(' · ')
}

function locate(linkPath: string): void {
  if (!linkPath) return
  void router.push(linkPath)
}

function sortSummaries(list: ProjectAcceptanceReportSummary[]): ProjectAcceptanceReportSummary[] {
  return [...list].sort((left, right) => {
    const timeDiff = num(right.checkedTs) - num(left.checkedTs)
    if (timeDiff !== 0) return timeDiff
    return num(right.sequence) - num(left.sequence)
  })
}

function reportOptionLabel(item: ProjectAcceptanceReportSummary): string {
  return `#${item.sequence} · ${formatTime(num(item.checkedTs))} · ${resultLabel(item.status)}`
}

function syncCompareDefaults(): void {
  const ids = reports.value.map(item => item.id)
  if (!reports.value.length) {
    compareFrom.value = ''
    compareTo.value = ''
    return
  }
  if (!ids.includes(compareTo.value)) compareTo.value = reports.value[0].id
  if (!ids.includes(compareFrom.value) || compareFrom.value === compareTo.value) {
    const other = reports.value.find(item => item.id !== compareTo.value)
    compareFrom.value = other?.id ?? ''
  }
}

async function fetchReports(): Promise<void> {
  const list = await projectAcceptanceApi.reports(50)
  reports.value = sortSummaries(list)
  syncCompareDefaults()
}

async function fetchWriteTests(): Promise<void> {
  if (!canControl.value) return
  try {
    writeTests.value = await projectAcceptanceApi.writeTests(30)
  } catch {
    // Write-test history is auxiliary; keep the rest of the page usable.
  }
}

async function selectReport(id: string, silent = false): Promise<void> {
  if (!id) return
  reportLoading.value = true
  try {
    const next = await projectAcceptanceApi.report(id)
    report.value = next
    activeCategory.value = 'all'
    error.value = ''
    if (!silent) comparison.value = null
  } catch (e) {
    const message = errorMessage(e, tr('projectAcceptance.loadFailed'))
    error.value = message
    if (!silent) ElMessage.error(message)
  } finally {
    reportLoading.value = false
  }
}

async function loadInitial(): Promise<void> {
  if (loading.value || running.value) return
  loading.value = true
  error.value = ''
  try {
    await fetchReports()
    const latest = reports.value[0]
    if (latest) {
      if (report.value?.id !== latest.id) await selectReport(latest.id, true)
    } else {
      report.value = null
    }
  } catch (e) {
    error.value = errorMessage(e, tr('projectAcceptance.loadFailed'))
  } finally {
    loading.value = false
  }
  await fetchWriteTests()
}

async function runAcceptance(): Promise<void> {
  if (running.value) return
  running.value = true
  error.value = ''
  try {
    const created = await projectAcceptanceApi.run()
    report.value = created
    activeCategory.value = 'all'
    comparison.value = null
    await fetchReports()
    compareTo.value = created.id
    const previous = created.previousReportId ?? reports.value.find(item => item.id !== created.id)?.id ?? ''
    compareFrom.value = previous
    syncCompareDefaults()
    ElMessage.success(tr('projectAcceptance.runSuccess', { result: resultLabel(created.summary.status) }))
  } catch (e) {
    const message = errorMessage(e, tr('projectAcceptance.runFailed'))
    error.value = message
    ElMessage.error(message)
  } finally {
    running.value = false
  }
}

async function recheckRules(ruleKeys?: string[]): Promise<void> {
  const current = report.value
  if (!current || recheckingKey.value) return
  const key = ruleKeys && ruleKeys.length ? ruleKeys.length === 1 ? ruleKeys[0] : '__all__' : '__all__'
  recheckingKey.value = key
  try {
    const updated = await projectAcceptanceApi.recheck(current.id, ruleKeys)
    report.value = updated
    comparison.value = null
    await fetchReports()
    compareTo.value = updated.id
    compareFrom.value = updated.previousReportId ?? reports.value.find(item => item.id !== updated.id)?.id ?? ''
    syncCompareDefaults()
    ElMessage.success(tr('projectAcceptance.recheckSuccess'))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('projectAcceptance.recheckFailed')))
  } finally {
    recheckingKey.value = ''
  }
}

async function recheckAllFailed(): Promise<void> {
  if (!failedChecks.value.length) {
    ElMessage.info(tr('projectAcceptance.noFailedToRecheck'))
    return
  }
  await recheckRules(failedChecks.value.map(check => check.ruleKey))
}

function onCheckRecheck(check: ProjectAcceptanceCheckResult): void {
  void recheckRules([check.ruleKey])
}

async function exportReport(format: ProjectAcceptanceExportFormat): Promise<void> {
  const current = report.value
  if (!current || exportingFormat.value) return
  exportingFormat.value = format
  try {
    const blob = await projectAcceptanceApi.exportReport(current.id, format)
    const stamp = `${num(current.sequence)}-${new Date(num(current.checkedTs) || Date.now()).toISOString().slice(0, 10).replace(/-/g, '')}`
    downloadBlob(blob, `project-acceptance-${stamp}.${format}`)
    ElMessage.success(tr('projectAcceptance.exportSuccess'))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('projectAcceptance.exportFailed')))
  } finally {
    exportingFormat.value = ''
  }
}

async function runCompare(): Promise<void> {
  if (reports.value.length < 2) {
    ElMessage.info(tr('projectAcceptance.compareNeedTwo'))
    return
  }
  if (!compareFrom.value || !compareTo.value || compareFrom.value === compareTo.value) return
  comparing.value = true
  try {
    comparison.value = await projectAcceptanceApi.compare(compareFrom.value, compareTo.value)
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('projectAcceptance.compareFailed')))
  } finally {
    comparing.value = false
  }
}

async function submitWriteTest(): Promise<void> {
  if (writeTestSubmitting.value) return
  const tagId = Number(writeTestForm.tagId)
  if (!Number.isInteger(tagId) || tagId <= 0) {
    ElMessage.warning(tr('projectAcceptance.writeTestNeedTag'))
    return
  }
  if (!writeTestForm.confirm) {
    ElMessage.warning(tr('projectAcceptance.writeTestNeedConfirm'))
    return
  }
  if (!Number.isFinite(Number(writeTestForm.value))) return
  writeTestSubmitting.value = true
  lastWriteTest.value = null
  try {
    const result = await projectAcceptanceApi.runWriteTest({
      tagId,
      value: Number(writeTestForm.value),
      confirm: true
    })
    lastWriteTest.value = result
    if (result.success) ElMessage.success(tr('projectAcceptance.writeTestSuccess'))
    else ElMessage.error(result.message || tr('projectAcceptance.writeTestFailed'))
    writeTestForm.confirm = false
    await fetchWriteTests()
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('projectAcceptance.writeTestFailed')))
  } finally {
    writeTestSubmitting.value = false
  }
}

function onRowClick(row: ProjectAcceptanceReportSummary): void {
  if (!reportLoading.value) void selectReport(row.id)
}

function compareRowClass({ row }: { row: { change: string } }): string {
  if (row.change === 'regressed' || row.change === 'removed') return 'row-regressed'
  if (row.change === 'improved') return 'row-improved'
  return ''
}

onMounted(() => {
  void loadInitial()
})
</script>

<template>
  <div class="acceptance-page" v-loading="loading">
    <el-card shadow="never" class="hero-card">
      <div class="hero">
        <div class="hero-copy">
          <h2>{{ $t('projectAcceptance.title') }}</h2>
          <p class="muted">{{ $t('projectAcceptance.subtitle') }}</p>
          <div class="hero-tags">
            <el-tag type="success" effect="plain">{{ $t('projectAcceptance.readOnly') }}</el-tag>
            <el-tag type="info" effect="plain">{{ $t('projectAcceptance.snapshotHint') }}</el-tag>
          </div>
        </div>
        <div class="hero-actions">
          <el-button
            type="primary"
            size="large"
            :icon="Search"
            :loading="running"
            :disabled="loading"
            data-testid="acceptance-run"
            @click="runAcceptance"
          >
            {{ running ? $t('projectAcceptance.running') : $t('projectAcceptance.run') }}
          </el-button>
          <el-button :icon="Refresh" :disabled="running || loading" @click="loadInitial">
            {{ $t('projectAcceptance.refresh') }}
          </el-button>
        </div>
      </div>
    </el-card>

    <el-alert v-if="error" type="error" show-icon :closable="false" :title="error" class="block-gap" />

    <el-empty v-if="!report && !loading" :description="$t('projectAcceptance.emptyHint')" class="empty-card">
      <el-button type="primary" size="large" :loading="running" :icon="Search" @click="runAcceptance">
        {{ running ? $t('projectAcceptance.running') : $t('projectAcceptance.run') }}
      </el-button>
    </el-empty>

    <template v-if="report">
      <el-card shadow="never" class="overview-card" v-loading="reportLoading">
        <div class="result-banner" :class="statusClass(report.summary.status)">
          <div class="result-main">
            <span class="result-caption">{{ $t('projectAcceptance.summaryTitle') }}</span>
            <strong class="result-text">{{ resultLabel(report.summary.status) }}</strong>
          </div>
          <div class="result-actions">
            <el-tag :type="report.readOnly ? 'success' : 'danger'" effect="dark">
              {{ $t('projectAcceptance.readOnly') }}
            </el-tag>
            <el-tag :type="report.kind === 'recheck' ? 'warning' : 'primary'" effect="plain">
              {{ kindLabel(report.kind) }}
            </el-tag>
            <el-button
              :icon="Download"
              :loading="exportingFormat === 'xlsx'"
              :disabled="!!exportingFormat"
              data-testid="acceptance-export-xlsx"
              @click="exportReport('xlsx')"
            >
              {{ $t('projectAcceptance.exportXlsx') }}
            </el-button>
            <el-button
              :icon="Download"
              :loading="exportingFormat === 'pdf'"
              :disabled="!!exportingFormat"
              data-testid="acceptance-export-pdf"
              @click="exportReport('pdf')"
            >
              {{ $t('projectAcceptance.exportPdf') }}
            </el-button>
          </div>
        </div>

        <div class="stat-grid">
          <div class="stat-item total">
            <span class="stat-value">{{ num(report.summary.checks) }}</span>
            <span class="stat-label">{{ $t('projectAcceptance.checks') }}</span>
          </div>
          <div class="stat-item pass">
            <span class="stat-value">{{ num(report.summary.passed) }}</span>
            <span class="stat-label">{{ $t('projectAcceptance.passed') }}</span>
          </div>
          <div class="stat-item warn">
            <span class="stat-value">{{ num(report.summary.warnings) }}</span>
            <span class="stat-label">{{ $t('projectAcceptance.warnings') }}</span>
          </div>
          <div class="stat-item fail">
            <span class="stat-value">{{ num(report.summary.failed) }}</span>
            <span class="stat-label">{{ $t('projectAcceptance.failed') }}</span>
          </div>
          <div class="stat-item fail">
            <span class="stat-value">{{ num(report.summary.errors) }}</span>
            <span class="stat-label">{{ $t('projectAcceptance.errors') }}</span>
          </div>
          <div class="stat-item warn">
            <span class="stat-value">{{ num(report.summary.warningFindings) }}</span>
            <span class="stat-label">{{ $t('projectAcceptance.warningFindings') }}</span>
          </div>
        </div>

        <el-descriptions :column="3" border size="small" class="meta-descriptions">
          <el-descriptions-item :label="$t('projectAcceptance.projectName')">{{ report.projectName }}</el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.productVersion')">{{ report.productVersion }}</el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.configVersion')">{{ report.configVersion }}</el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.checkedAt')">{{ formatTime(num(report.checkedTs)) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.checkedBy')">{{ report.checkedBy || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.columnId')">#{{ report.sequence }}</el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.duration')">{{ num(report.durationMs) }} ms</el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.snapshotHash')">
            <code :title="report.snapshotHash">{{ shortHash(report.snapshotHash) }}</code>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('projectAcceptance.resultHash')" :span="2">
            <code :title="report.resultHash">{{ shortHash(report.resultHash) }}</code>
          </el-descriptions-item>
          <el-descriptions-item v-if="report.previousReportId" :label="$t('projectAcceptance.previousReport')">
            <el-button link type="primary" size="small" @click="selectReport(report.previousReportId ?? '')">
              {{ report.previousReportId }}
            </el-button>
          </el-descriptions-item>
          <el-descriptions-item v-if="report.recheckedRuleKeys.length" :label="$t('projectAcceptance.recheckedRules')" :span="report.previousReportId ? 2 : 3">
            <div class="rule-chips">
              <el-tag v-for="key in report.recheckedRuleKeys" :key="key" size="small" type="info" effect="plain">{{ key }}</el-tag>
            </div>
          </el-descriptions-item>
        </el-descriptions>
        <p class="hint-line">{{ $t('projectAcceptance.recheckHint') }}</p>
      </el-card>

      <el-card shadow="never" class="category-overview-card">
        <div class="toolbar">
          <div class="toolbar-title">
            <strong>{{ $t('projectAcceptance.categories') }}</strong>
            <span class="muted">{{ $t('projectAcceptance.snapshotHint') }}</span>
          </div>
          <el-button
            :icon="RefreshLeft"
            :loading="recheckAllLoading"
            :disabled="!!recheckingKey || running || !failedChecks.length"
            data-testid="acceptance-recheck-all"
            @click="recheckAllFailed"
          >
            {{ recheckAllLoading ? $t('projectAcceptance.rechecking') : $t('projectAcceptance.recheckFailedOnly') }}
          </el-button>
        </div>
        <div class="category-grid">
          <button
            type="button"
            class="category-chip"
            :class="{ active: activeCategory === 'all' }"
            @click="activeCategory = 'all'"
          >
            <span class="chip-title">{{ $t('projectAcceptance.allCategories') }}</span>
            <span class="chip-meta">{{ allChecks.length }} / {{ categories.length }}</span>
          </button>
          <button
            v-for="category in categories"
            :key="category.key"
            type="button"
            class="category-chip"
            :class="[statusClass(category.status), { active: activeCategory === category.key }]"
            @click="activeCategory = category.key"
          >
            <span class="chip-title">
              <span class="status-dot" :class="statusClass(category.status)"></span>
              {{ category.name }}
            </span>
            <el-tag size="small" :type="statusTagType(category.status)" effect="light">{{ statusLabel(category.status) }}</el-tag>
            <span class="chip-meta">
              {{ $t('projectAcceptance.passed') }} {{ num(category.passed) }} ·
              {{ $t('projectAcceptance.warnings') }} {{ num(category.warnings) }} ·
              {{ $t('projectAcceptance.failed') }} {{ num(category.failed) }}
            </span>
          </button>
        </div>
      </el-card>

      <el-card
        v-for="category in visibleCategories"
        :key="category.key"
        shadow="never"
        class="category-card"
        :class="statusClass(category.status)"
      >
        <template #header>
          <div class="category-head">
            <div class="category-head-main">
              <span class="status-dot" :class="statusClass(category.status)"></span>
              <strong>{{ category.name }}</strong>
              <el-tag size="small" :type="statusTagType(category.status)" effect="light">{{ statusLabel(category.status) }}</el-tag>
              <span class="muted category-desc">{{ category.description }}</span>
            </div>
            <div class="category-head-counts">
              <el-tag size="small" type="success" effect="plain">{{ $t('projectAcceptance.passed') }} {{ num(category.passed) }}</el-tag>
              <el-tag size="small" type="warning" effect="plain">{{ $t('projectAcceptance.warnings') }} {{ num(category.warnings) }}</el-tag>
              <el-tag size="small" type="danger" effect="plain">{{ $t('projectAcceptance.failed') }} {{ num(category.failed) }}</el-tag>
            </div>
          </div>
        </template>

        <div v-for="check in category.checks" :key="check.ruleKey" class="check-row" :class="statusClass(check.status)">
          <div class="check-head">
            <div class="check-main">
              <el-tag :type="statusTagType(check.status)" size="small" effect="dark" class="check-status">
                {{ statusLabel(check.status) }}
              </el-tag>
              <div class="check-text">
                <div class="check-name">
                  {{ check.name }}
                  <code class="rule-key">{{ check.ruleKey }}</code>
                </div>
                <div class="check-desc">{{ check.description }}</div>
                <div class="check-summary">{{ check.summary }}</div>
              </div>
            </div>
            <div class="check-side">
              <span class="examined">{{ $t('projectAcceptance.checkExamined', { count: num(check.examined) }) }}</span>
              <span v-if="check.findings.length" class="finding-count">
                {{ $t('projectAcceptance.findingsCount', { count: check.findings.length }) }}
              </span>
              <el-button
                v-if="isNonPass(check.status)"
                size="small"
                :icon="RefreshLeft"
                :loading="recheckingKey === check.ruleKey"
                :disabled="!!recheckingKey || running"
                @click="onCheckRecheck(check)"
              >
                {{ recheckingKey === check.ruleKey ? $t('projectAcceptance.rechecking') : $t('projectAcceptance.recheck') }}
              </el-button>
            </div>
          </div>

          <div v-if="check.findings.length" class="findings">
            <div v-for="finding in check.findings" :key="finding.key" class="finding" :class="severityType(finding.severity)">
              <div class="finding-head">
                <el-tag size="small" :type="severityType(finding.severity)" effect="plain">{{ severityLabel(finding.severity) }}</el-tag>
                <span class="finding-title">{{ finding.title }}</span>
                <span v-if="targetText(finding)" class="finding-target">{{ targetText(finding) }}</span>
                <el-button
                  v-if="finding.linkPath"
                  link
                  type="primary"
                  size="small"
                  class="finding-link"
                  data-testid="acceptance-finding-link"
                  @click="locate(finding.linkPath)"
                >
                  {{ $t('projectAcceptance.findingLink') }}
                </el-button>
              </div>
              <div class="finding-detail">{{ finding.detail }}</div>
            </div>
          </div>
        </div>
      </el-card>

      <el-card shadow="never" class="section-card">
        <template #header>
          <div class="section-head">
            <div>
              <strong>{{ $t('projectAcceptance.compareTitle') }}</strong>
              <span class="muted section-hint">{{ $t('projectAcceptance.recheckHint') }}</span>
            </div>
          </div>
        </template>
        <div v-if="reports.length < 2" class="muted compare-empty">{{ $t('projectAcceptance.compareNeedTwo') }}</div>
        <template v-else>
          <div class="compare-bar">
            <div class="compare-pick">
              <span class="muted">{{ $t('projectAcceptance.compareFrom') }}</span>
              <el-select v-model="compareFrom" filterable class="compare-select" data-testid="acceptance-compare-from">
                <el-option v-for="item in reports" :key="item.id" :label="reportOptionLabel(item)" :value="item.id" />
              </el-select>
            </div>
            <div class="compare-pick">
              <span class="muted">{{ $t('projectAcceptance.compareTo') }}</span>
              <el-select v-model="compareTo" filterable class="compare-select" data-testid="acceptance-compare-to">
                <el-option v-for="item in reports" :key="item.id" :label="reportOptionLabel(item)" :value="item.id" />
              </el-select>
            </div>
            <el-button
              type="primary"
              plain
              :loading="comparing"
              :disabled="comparing || !compareFrom || !compareTo || compareFrom === compareTo"
              data-testid="acceptance-compare-run"
              @click="runCompare"
            >
              {{ $t('projectAcceptance.compareAction') }}
            </el-button>
          </div>

          <template v-if="comparison && compareVerdict">
            <div class="compare-result">
              <el-alert :type="compareVerdict.type" :title="compareVerdict.text" :closable="false" show-icon />
              <div class="same-tags">
                <el-tag :type="comparison.sameSnapshot ? 'success' : 'info'" effect="plain">
                  {{ $t('projectAcceptance.compareSameSnapshot') }}
                </el-tag>
                <el-tag :type="comparison.sameConfig ? 'success' : 'info'" effect="plain">
                  {{ $t('projectAcceptance.compareSameConfig') }}
                </el-tag>
                <el-tag :type="comparison.sameResults ? 'success' : 'info'" effect="plain">
                  {{ $t('projectAcceptance.compareSameResults') }}
                </el-tag>
              </div>
              <div class="compare-counts">
                <span><b>{{ num(comparison.summary.unchanged) }}</b> {{ $t('projectAcceptance.compareUnchanged') }}</span>
                <span class="ok"><b>{{ num(comparison.summary.improved) }}</b> {{ $t('projectAcceptance.compareImproved') }}</span>
                <span class="bad"><b>{{ num(comparison.summary.regressed) }}</b> {{ $t('projectAcceptance.compareRegressed') }}</span>
                <span><b>{{ num(comparison.summary.changed) }}</b> {{ $t('projectAcceptance.compareChanged') }}</span>
                <span><b>{{ num(comparison.summary.added) }}</b> {{ $t('projectAcceptance.compareAdded') }}</span>
                <span><b>{{ num(comparison.summary.removed) }}</b> {{ $t('projectAcceptance.compareRemoved') }}</span>
                <span class="bad"><b>{{ num(comparison.summary.newFindings) }}</b> {{ $t('projectAcceptance.compareNewFindings') }}</span>
                <span class="ok"><b>{{ num(comparison.summary.resolvedFindings) }}</b> {{ $t('projectAcceptance.compareResolvedFindings') }}</span>
              </div>
            </div>

            <el-table :data="comparison.checks" size="small" :row-class-name="compareRowClass" class="compare-table">
              <el-table-column type="expand">
                <template #default="{ row }">
                  <div class="delta-panel">
                    <div v-if="row.newFindings.length" class="delta-group">
                      <div class="delta-title is-new">+ {{ $t('projectAcceptance.deltaNew') }}</div>
                      <div v-for="delta in row.newFindings" :key="delta.key" class="delta-item">
                        <el-tag size="small" :type="severityType(delta.severity)" effect="plain">{{ severityLabel(delta.severity) }}</el-tag>
                        <span class="delta-text">{{ delta.title }}</span>
                        <span class="muted">{{ targetText(delta) }}</span>
                        <el-button v-if="delta.linkPath" link type="primary" size="small" @click="locate(delta.linkPath)">
                          {{ $t('projectAcceptance.findingLink') }}
                        </el-button>
                      </div>
                    </div>
                    <div v-if="row.resolvedFindings.length" class="delta-group">
                      <div class="delta-title is-resolved">- {{ $t('projectAcceptance.deltaResolved') }}</div>
                      <div v-for="delta in row.resolvedFindings" :key="delta.key" class="delta-item">
                        <el-tag size="small" type="info" effect="plain">{{ severityLabel(delta.severity) }}</el-tag>
                        <span class="delta-text">{{ delta.title }}</span>
                        <span class="muted">{{ targetText(delta) }}</span>
                      </div>
                    </div>
                    <div v-if="!row.newFindings.length && !row.resolvedFindings.length" class="muted">
                      {{ $t('projectAcceptance.compareFindingChanges') }}: {{ $t('projectAcceptance.compareUnchanged') }}
                    </div>
                  </div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('projectAcceptance.compareCheck')" min-width="240">
                <template #default="{ row }">
                  <div class="compare-check-name">{{ row.name }}</div>
                  <code class="rule-key">{{ row.ruleKey }}</code>
                </template>
              </el-table-column>
              <el-table-column :label="$t('projectAcceptance.compareFromStatus')" width="120" align="center">
                <template #default="{ row }">
                  <el-tag v-if="row.fromStatus" size="small" :type="statusTagType(row.fromStatus)" effect="light">
                    {{ statusLabel(row.fromStatus) }}
                  </el-tag>
                  <span v-else class="muted">-</span>
                </template>
              </el-table-column>
              <el-table-column :label="$t('projectAcceptance.compareToStatus')" width="120" align="center">
                <template #default="{ row }">
                  <el-tag v-if="row.toStatus" size="small" :type="statusTagType(row.toStatus)" effect="light">
                    {{ statusLabel(row.toStatus) }}
                  </el-tag>
                  <span v-else class="muted">-</span>
                </template>
              </el-table-column>
              <el-table-column :label="$t('projectAcceptance.compareChange')" width="130" align="center">
                <template #default="{ row }">
                  <el-tag size="small" :type="changeTagType(row.change)" effect="plain">{{ changeLabel(row.change) }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('projectAcceptance.columnFindings')" width="160" align="center">
                <template #default="{ row }">
                  <span>{{ num(row.fromFindings) }} → {{ num(row.toFindings) }}</span>
                  <span v-if="row.newFindings.length" class="delta-badge is-new">+{{ row.newFindings.length }}</span>
                  <span v-if="row.resolvedFindings.length" class="delta-badge is-resolved">-{{ row.resolvedFindings.length }}</span>
                </template>
              </el-table-column>
            </el-table>
          </template>
        </template>
      </el-card>

      <el-card shadow="never" class="section-card">
        <template #header>
          <div class="section-head">
            <div>
              <strong>{{ $t('projectAcceptance.history') }}</strong>
              <span class="muted section-hint">{{ $t('projectAcceptance.historyHint') }}</span>
            </div>
          </div>
        </template>
        <el-table
          :data="reports"
          size="small"
          max-height="340"
          highlight-current-row
          :current-row-key="report.id"
          row-key="id"
          class="history-table"
          @row-click="onRowClick"
        >
          <el-table-column prop="sequence" :label="$t('projectAcceptance.columnId')" width="90">
            <template #default="{ row }">#{{ row.sequence }}</template>
          </el-table-column>
          <el-table-column :label="$t('projectAcceptance.columnKind')" width="120">
            <template #default="{ row }">
              <el-tag size="small" :type="row.kind === 'recheck' ? 'warning' : 'primary'" effect="plain">
                {{ kindLabel(row.kind) }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('projectAcceptance.columnTime')" min-width="160">
            <template #default="{ row }">{{ formatTime(num(row.checkedTs)) }}</template>
          </el-table-column>
          <el-table-column :label="$t('projectAcceptance.columnResult')" width="120">
            <template #default="{ row }">
              <el-tag size="small" :type="statusTagType(row.status)" effect="light">{{ resultLabel(row.status) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('projectAcceptance.columnCounts')" width="150" align="center">
            <template #default="{ row }">
              <span class="count-pass">{{ num(row.passed) }}</span> /
              <span class="count-warn">{{ num(row.warnings) }}</span> /
              <span class="count-fail">{{ num(row.failed) }}</span>
            </template>
          </el-table-column>
          <el-table-column prop="checkedBy" :label="$t('projectAcceptance.columnBy')" min-width="110" />
          <el-table-column prop="configVersion" :label="$t('projectAcceptance.columnConfigVersion')" min-width="110" />
          <el-table-column :label="$t('projectAcceptance.columnActions')" width="110" align="center">
            <template #default="{ row }">
              <el-button link type="primary" size="small" :disabled="reportLoading" @click.stop="selectReport(row.id)">
                {{ $t('projectAcceptance.view') }}
              </el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-card>
    </template>

    <el-card v-if="canControl" shadow="never" class="section-card write-test-card">
      <template #header>
        <div class="section-head">
          <div>
            <strong>{{ $t('projectAcceptance.writeTestTitle') }}</strong>
            <span class="muted section-hint">{{ $t('projectAcceptance.writeTestHistory') }}</span>
          </div>
        </div>
      </template>
      <el-alert type="warning" show-icon :closable="false" :title="$t('projectAcceptance.writeTestWarning')" class="write-warning" />

      <div class="write-form">
        <div class="write-field">
          <label>{{ $t('projectAcceptance.writeTestTagId') }}</label>
          <el-input-number
            v-model="writeTestForm.tagId"
            :min="1"
            :step="1"
            :precision="0"
            controls-position="right"
            :placeholder="$t('projectAcceptance.writeTestTagId')"
            data-testid="acceptance-write-tag"
          />
        </div>
        <div class="write-field">
          <label>{{ $t('projectAcceptance.writeTestValue') }}</label>
          <el-input-number
            v-model="writeTestForm.value"
            :step="1"
            controls-position="right"
            data-testid="acceptance-write-value"
          />
        </div>
        <div class="write-confirm">
          <el-checkbox v-model="writeTestForm.confirm" data-testid="acceptance-write-confirm">
            {{ $t('projectAcceptance.writeTestConfirm') }}
          </el-checkbox>
        </div>
        <el-button
          type="danger"
          plain
          :loading="writeTestSubmitting"
          :disabled="writeTestSubmitting"
          data-testid="acceptance-write-submit"
          @click="submitWriteTest"
        >
          {{ writeTestSubmitting ? $t('projectAcceptance.writeTestSubmitting') : $t('projectAcceptance.writeTestSubmit') }}
        </el-button>
      </div>

      <el-alert
        v-if="lastWriteTest"
        :type="lastWriteTest.success ? 'success' : 'error'"
        show-icon
        :closable="false"
        class="write-result"
        :title="lastWriteTest.message || (lastWriteTest.success ? $t('projectAcceptance.writeTestSuccess') : $t('projectAcceptance.writeTestFailed'))"
      >
        <template #default>
          <span>{{ $t('projectAcceptance.writeTestDone') }}</span>
          <span v-if="lastWriteTest.readBack !== null && lastWriteTest.readBack !== undefined">
            · {{ $t('projectAcceptance.writeTestReadBack') }}: {{ lastWriteTest.readBack }}
          </span>
        </template>
      </el-alert>

      <el-table :data="writeTests" size="small" max-height="260" :empty-text="$t('projectAcceptance.writeTestNoHistory')">
        <el-table-column :label="$t('projectAcceptance.writeTestTime')" min-width="160">
          <template #default="{ row }">{{ formatTime(num(row.checkedTs)) }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectAcceptance.writeTestDevice')" min-width="140">
          <template #default="{ row }">#{{ row.deviceId }} {{ row.deviceName }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectAcceptance.writeTestTag')" min-width="140">
          <template #default="{ row }">#{{ row.tagId }} {{ row.tagName }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectAcceptance.writeTestValueCol')" width="100" align="right">
          <template #default="{ row }">{{ row.value }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectAcceptance.writeTestResult')" width="90" align="center">
          <template #default="{ row }">
            <el-tag size="small" :type="row.success ? 'success' : 'danger'" effect="light">
              {{ row.success ? $t('projectAcceptance.statusPass') : $t('projectAcceptance.writeTestFailed') }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectAcceptance.writeTestReadBack')" width="110" align="right">
          <template #default="{ row }">{{ row.readBack !== null && row.readBack !== undefined ? row.readBack : '-' }}</template>
        </el-table-column>
        <el-table-column prop="checkedBy" :label="$t('projectAcceptance.columnBy')" min-width="100" />
        <el-table-column :label="$t('projectAcceptance.writeTestMessage')" min-width="220" show-overflow-tooltip>
          <template #default="{ row }">{{ row.message }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectAcceptance.writeTestSource')" min-width="160" show-overflow-tooltip>
          <template #default="{ row }">{{ row.source }}</template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<style scoped>
.acceptance-page {
  display: flex;
  flex-direction: column;
  gap: 14px;
  padding-bottom: 24px;
}

.hero-card :deep(.el-card__body) {
  padding: 18px 20px;
}

.hero {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 18px;
  flex-wrap: wrap;
}

.hero-copy h2 {
  margin: 0 0 6px;
  font-size: 20px;
}

.hero-copy p {
  margin: 0 0 10px;
  max-width: 920px;
  line-height: 1.55;
}

.hero-tags {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}

.hero-actions {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}

.muted {
  color: var(--el-text-color-secondary);
  font-size: 12px;
}

.block-gap {
  margin-bottom: 0;
}

.empty-card {
  padding: 30px 0;
}

.overview-card :deep(.el-card__body) {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.result-banner {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 14px;
  flex-wrap: wrap;
  padding: 12px 16px;
  border-radius: 10px;
  border-left: 5px solid var(--el-color-success);
  background: var(--el-color-success-light-9);
}

.result-banner.is-warning {
  border-left-color: var(--el-color-warning);
  background: var(--el-color-warning-light-9);
}

.result-banner.is-fail {
  border-left-color: var(--el-color-danger);
  background: var(--el-color-danger-light-9);
}

.result-main {
  display: flex;
  align-items: baseline;
  gap: 10px;
}

.result-caption {
  font-size: 13px;
  color: var(--el-text-color-secondary);
}

.result-text {
  font-size: 22px;
  color: var(--el-color-success-dark-2);
}

.is-warning .result-text {
  color: var(--el-color-warning-dark-2);
}

.is-fail .result-text {
  color: var(--el-color-danger-dark-2);
}

.result-actions {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}

.stat-grid {
  display: grid;
  grid-template-columns: repeat(6, minmax(0, 1fr));
  gap: 10px;
}

.stat-item {
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: 10px 12px;
  border-radius: 8px;
  border: 1px solid var(--el-border-color-lighter);
  background: var(--el-fill-color-lighter);
}

.stat-value {
  font-size: 22px;
  font-weight: 700;
  line-height: 1.2;
}

.stat-label {
  font-size: 12px;
  color: var(--el-text-color-secondary);
}

.stat-item.pass .stat-value {
  color: var(--el-color-success);
}

.stat-item.warn .stat-value {
  color: var(--el-color-warning-dark-2);
}

.stat-item.fail .stat-value {
  color: var(--el-color-danger);
}

.meta-descriptions :deep(.el-descriptions__label) {
  white-space: nowrap;
}

.meta-descriptions code,
.rule-key {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 11px;
  color: var(--el-text-color-secondary);
  word-break: break-all;
}

.rule-chips {
  display: flex;
  gap: 6px;
  flex-wrap: wrap;
}

.hint-line {
  margin: 0;
  font-size: 12px;
  color: var(--el-text-color-secondary);
}

.category-overview-card :deep(.el-card__body) {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  flex-wrap: wrap;
}

.toolbar-title {
  display: flex;
  align-items: baseline;
  gap: 10px;
  flex-wrap: wrap;
}

.category-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(210px, 1fr));
  gap: 10px;
}

.category-chip {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 6px;
  padding: 10px 12px;
  border-radius: 8px;
  border: 1px solid var(--el-border-color-lighter);
  background: var(--el-bg-color);
  color: inherit;
  text-align: left;
  cursor: pointer;
  transition: border-color 0.15s, box-shadow 0.15s, background 0.15s;
}

.category-chip:hover {
  border-color: var(--el-color-primary-light-5);
}

.category-chip.active {
  border-color: var(--el-color-primary);
  box-shadow: 0 0 0 1px var(--el-color-primary-light-5);
  background: var(--el-color-primary-light-9);
}

.category-chip.is-fail {
  border-left: 4px solid var(--el-color-danger);
}

.category-chip.is-warning {
  border-left: 4px solid var(--el-color-warning);
}

.category-chip.is-pass {
  border-left: 4px solid var(--el-color-success);
}

.chip-title {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  font-weight: 600;
  font-size: 13px;
}

.chip-meta {
  font-size: 11px;
  color: var(--el-text-color-secondary);
}

.status-dot {
  display: inline-block;
  width: 9px;
  height: 9px;
  border-radius: 50%;
  flex: none;
  background: var(--el-color-success);
}

.status-dot.is-warning {
  background: var(--el-color-warning);
}

.status-dot.is-fail {
  background: var(--el-color-danger);
}

.category-card {
  border-left-width: 4px;
}

.category-card.is-pass {
  border-left-color: var(--el-color-success);
}

.category-card.is-warning {
  border-left-color: var(--el-color-warning);
}

.category-card.is-fail {
  border-left-color: var(--el-color-danger);
}

.category-card :deep(.el-card__header) {
  padding: 10px 16px;
}

.category-card :deep(.el-card__body) {
  padding: 0;
}

.category-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}

.category-head-main {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}

.category-desc {
  font-size: 12px;
}

.category-head-counts {
  display: flex;
  align-items: center;
  gap: 6px;
}

.check-row {
  padding: 10px 16px;
  border-top: 1px solid var(--el-border-color-extra-light);
}

.check-row:first-child {
  border-top: none;
}

.check-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px;
}

.check-main {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  min-width: 0;
}

.check-status {
  margin-top: 1px;
  flex: none;
}

.check-text {
  min-width: 0;
}

.check-name {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  font-weight: 600;
  font-size: 13px;
}

.check-desc {
  margin-top: 2px;
  font-size: 12px;
  color: var(--el-text-color-secondary);
}

.check-summary {
  margin-top: 3px;
  font-size: 13px;
  line-height: 1.45;
}

.check-side {
  display: flex;
  align-items: center;
  gap: 8px;
  flex: none;
  flex-wrap: wrap;
  justify-content: flex-end;
}

.examined,
.finding-count {
  font-size: 12px;
  color: var(--el-text-color-secondary);
}

.finding-count {
  color: var(--el-color-danger);
}

.check-row.is-warning .finding-count {
  color: var(--el-color-warning-dark-2);
}

.check-row.is-pass .finding-count {
  color: var(--el-text-color-secondary);
}

.findings {
  margin: 8px 0 0 62px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.finding {
  padding: 8px 10px;
  border-radius: 6px;
  background: var(--el-color-danger-light-9);
  border: 1px solid var(--el-color-danger-light-7);
  font-size: 12px;
}

.finding.warning {
  background: var(--el-color-warning-light-9);
  border-color: var(--el-color-warning-light-7);
}

.finding-head {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}

.finding-title {
  font-weight: 600;
}

.finding-target {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 11px;
  color: var(--el-text-color-secondary);
  background: var(--el-fill-color);
  padding: 1px 6px;
  border-radius: 4px;
}

.finding-link {
  margin-left: auto;
}

.finding-detail {
  margin-top: 4px;
  color: var(--el-text-color-regular);
  line-height: 1.5;
  word-break: break-word;
}

.section-card :deep(.el-card__header) {
  padding: 10px 16px;
}

.section-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}

.section-hint {
  margin-left: 10px;
}

.compare-empty {
  padding: 12px 0;
}

.compare-bar {
  display: flex;
  align-items: flex-end;
  gap: 12px;
  flex-wrap: wrap;
}

.compare-pick {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 220px;
}

.compare-select {
  width: 280px;
  max-width: 100%;
}

.compare-result {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin: 14px 0 10px;
}

.same-tags {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}

.compare-counts {
  display: flex;
  gap: 14px;
  flex-wrap: wrap;
  font-size: 12px;
  color: var(--el-text-color-secondary);
}

.compare-counts b {
  font-size: 15px;
  color: var(--el-text-color-primary);
}

.compare-counts .ok b {
  color: var(--el-color-success);
}

.compare-counts .bad b {
  color: var(--el-color-danger);
}

.compare-table :deep(.row-regressed) {
  --el-table-tr-bg-color: var(--el-color-danger-light-9);
}

.compare-table :deep(.row-improved) {
  --el-table-tr-bg-color: var(--el-color-success-light-9);
}

.compare-check-name {
  font-weight: 600;
  font-size: 12px;
}

.delta-badge {
  margin-left: 6px;
  font-size: 11px;
  font-weight: 600;
}

.delta-badge.is-new,
.delta-title.is-new {
  color: var(--el-color-danger);
}

.delta-badge.is-resolved,
.delta-title.is-resolved {
  color: var(--el-color-success);
}

.delta-panel {
  padding: 8px 14px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.delta-title {
  font-weight: 600;
  font-size: 12px;
  margin-bottom: 4px;
}

.delta-item {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  padding: 3px 0;
  font-size: 12px;
}

.delta-text {
  font-weight: 500;
}

.history-table :deep(.el-table__row) {
  cursor: pointer;
}

.count-pass {
  color: var(--el-color-success);
  font-weight: 600;
}

.count-warn {
  color: var(--el-color-warning-dark-2);
  font-weight: 600;
}

.count-fail {
  color: var(--el-color-danger);
  font-weight: 600;
}

.write-test-card {
  border-top: 3px solid var(--el-color-warning);
}

.write-warning {
  margin-bottom: 12px;
}

.write-form {
  display: flex;
  align-items: flex-end;
  gap: 14px;
  flex-wrap: wrap;
  margin-bottom: 12px;
}

.write-field {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.write-field label {
  font-size: 12px;
  color: var(--el-text-color-secondary);
}

.write-confirm {
  padding-bottom: 4px;
}

.write-result {
  margin-bottom: 12px;
}

@media (max-width: 900px) {
  .stat-grid {
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }

  .findings {
    margin-left: 0;
  }

  .check-head {
    flex-direction: column;
  }

  .check-side {
    justify-content: flex-start;
  }
}
</style>