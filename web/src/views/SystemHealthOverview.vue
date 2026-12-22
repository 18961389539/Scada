<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { systemHealthApi, type SystemHealthOverview } from '../api/systemHealth'
import HealthMetricCard from '../components/HealthMetricCard.vue'
import HealthIssueTable from '../components/HealthIssueTable.vue'
import { formatHealthDuration, healthStatusLabel, healthStatusTagType } from '../components/healthFormat'
import {
  deriveHealthSnapshotState,
  healthRetryDelayMs,
  healthSnapshotAgeSeconds,
  healthSnapshotTagType,
  isStaleHealthSnapshot,
  type HealthSnapshotState
} from '../components/healthFreshness'
import { useNowTicker } from '../composables/useNowTicker'
import { downloadBlob, formatTime } from '../utils'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'

const REFRESH_KEY = 'scada_health_refresh_seconds'
const PRESET_OPTIONS = [2, 5, 10, 30, 60]
const MIN_INTERVAL_SECONDS = 1
const MAX_INTERVAL_SECONDS = 300

const router = useRouter()
const { now } = useNowTicker()
const overview = ref<SystemHealthOverview | null>(null)
const loading = ref(false)
const inFlight = ref(false)
const exporting = ref(false)
const error = ref('')
const refreshSeconds = ref(readStoredInterval() ?? 5)
const lastSuccessAt = ref<number | null>(null)
const failureStreak = ref(0)
const nextRetryAt = ref(0)
let serverDefault: number | null = null
let timer: number | undefined
let disposed = false
let applyingServerDefault = false
let abortController: AbortController | null = null

const refreshOptions = computed(() => [...new Set([...PRESET_OPTIONS, refreshSeconds.value])].sort((a, b) => a - b))
const modules = computed(() => overview.value?.modules ?? [])
const issues = computed(() => overview.value?.issues ?? [])
const errorCount = computed(() => issues.value.filter(x => x.severity === 'error').length)
const warningCount = computed(() => issues.value.filter(x => x.severity === 'warning').length)

const refreshIntervalMs = computed(() => refreshSeconds.value * 1000)
const snapshotState = computed<HealthSnapshotState>(() => deriveHealthSnapshotState({
  lastSuccessAt: lastSuccessAt.value,
  now: now.value,
  intervalMs: refreshIntervalMs.value,
  failureStreak: failureStreak.value
}))
const snapshotStale = computed(() => isStaleHealthSnapshot(snapshotState.value))
const snapshotAgeSeconds = computed(() => healthSnapshotAgeSeconds(lastSuccessAt.value, now.value))
const snapshotAgeText = computed(() => snapshotAgeSeconds.value == null ? '—' : formatHealthDuration(snapshotAgeSeconds.value))
const snapshotLabel = computed(() => tr(`healthCenter.snapshot.${snapshotState.value}`))
const overallStatus = computed(() => {
  if (snapshotState.value === 'live' || snapshotState.value === 'unknown') {
    return {
      label: healthStatusLabel(overview.value?.status),
      type: healthStatusTagType(overview.value?.status)
    }
  }
  return { label: snapshotLabel.value, type: healthSnapshotTagType(snapshotState.value) }
})
const staleTitle = computed(() => {
  switch (snapshotState.value) {
    case 'delayed':
      return tr('healthCenter.stale.delayedTitle')
    case 'expired':
      return tr('healthCenter.stale.expiredTitle')
    case 'disconnected':
      return tr('healthCenter.stale.disconnectedTitle', [failureStreak.value])
    default:
      return ''
  }
})
const staleDescription = computed(() => {
  const last = lastSuccessAt.value == null ? '—' : formatTime(lastSuccessAt.value)
  const age = snapshotAgeText.value
  switch (snapshotState.value) {
    case 'delayed':
      return tr('healthCenter.stale.delayedDesc', [last, age])
    case 'expired':
      return tr('healthCenter.stale.expiredDesc', [last, age])
    case 'disconnected':
      return tr('healthCenter.stale.disconnectedDesc', [last, age])
    default:
      return ''
  }
})
const retryDelayText = computed(() => {
  if (failureStreak.value <= 0) return ''
  if (inFlight.value) return tr('healthCenter.stale.retrying')
  if (!nextRetryAt.value) return ''
  const seconds = Math.max(0, Math.ceil((nextRetryAt.value - now.value) / 1000))
  return tr('healthCenter.stale.retryIn', [seconds])
})

function clampInterval(value: number): number {
  if (!Number.isFinite(value)) return 5
  return Math.min(MAX_INTERVAL_SECONDS, Math.max(MIN_INTERVAL_SECONDS, Math.round(value)))
}

function readStoredInterval(): number | null {
  try {
    const raw = localStorage.getItem(REFRESH_KEY)
    if (!raw) return null
    const parsed = Number(raw)
    if (!Number.isFinite(parsed) || parsed < MIN_INTERVAL_SECONDS || parsed > MAX_INTERVAL_SECONDS) return null
    return Math.round(parsed)
  } catch {
    return null
  }
}

function clearTimer(): void {
  if (timer !== undefined) {
    window.clearTimeout(timer)
    timer = undefined
  }
  nextRetryAt.value = 0
}

function schedule(delayMs: number): void {
  clearTimer()
  if (disposed || document.hidden) return
  const delay = Math.max(0, delayMs)
  nextRetryAt.value = Date.now() + delay
  timer = window.setTimeout(() => {
    timer = undefined
    nextRetryAt.value = 0
    void load(false)
  }, delay)
}

function scheduleNext(): void {
  if (disposed || document.hidden) {
    clearTimer()
    return
  }
  const base = refreshSeconds.value * 1000
  if (failureStreak.value > 0) {
    schedule(healthRetryDelayMs(failureStreak.value, base))
    return
  }
  const last = lastSuccessAt.value
  const elapsed = last == null ? base : Math.max(0, Date.now() - last)
  schedule(Math.max(0, base - elapsed))
}

async function load(showLoading = true): Promise<void> {
  if (disposed || inFlight.value) return
  inFlight.value = true
  if (showLoading) loading.value = true
  clearTimer()
  const controller = typeof AbortController !== 'undefined' ? new AbortController() : null
  abortController = controller
  try {
    const data = await systemHealthApi.overview(controller?.signal)
    if (disposed) return
    overview.value = data
    error.value = ''
    lastSuccessAt.value = Date.now()
    failureStreak.value = 0
    if (serverDefault === null) {
      serverDefault = clampInterval(data.refreshIntervalSeconds)
      if (readStoredInterval() === null && serverDefault !== refreshSeconds.value) {
        applyingServerDefault = true
        refreshSeconds.value = serverDefault
      }
    }
  } catch (e) {
    if (!disposed) {
      failureStreak.value += 1
      error.value = errorMessage(e, tr('healthCenter.loadFailed'))
    }
  } finally {
    inFlight.value = false
    abortController = null
    if (!disposed) {
      loading.value = false
      scheduleNext()
    }
  }
}

function rescheduleForIntervalChange(): void {
  if (disposed || inFlight.value) return
  const base = refreshSeconds.value * 1000
  if (failureStreak.value > 0) {
    scheduleNext()
    return
  }
  const last = lastSuccessAt.value
  if (last != null && Date.now() - last >= base) {
    void load(false)
    return
  }
  scheduleNext()
}

function onVisibilityChange(): void {
  if (disposed) return
  if (document.hidden) {
    clearTimer()
    return
  }
  if (inFlight.value) return
  const base = refreshSeconds.value * 1000
  const last = lastSuccessAt.value
  if (failureStreak.value > 0 || last == null || Date.now() - last >= base) {
    void load(false)
  } else {
    scheduleNext()
  }
}

function onOnline(): void {
  if (disposed || document.hidden || inFlight.value) return
  if (failureStreak.value > 0 || lastSuccessAt.value == null) void load(false)
}

async function exportReport(): Promise<void> {
  if (exporting.value) return
  exporting.value = true
  try {
    const blob = await systemHealthApi.exportReport()
    const stamp = new Date().toISOString().replace(/[-:]/g, '').slice(0, 15)
    downloadBlob(blob, `system-health-${stamp}.json`)
    ElMessage.success(tr('healthCenter.exportSuccess'))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('healthCenter.exportFailed')))
  } finally {
    exporting.value = false
  }
}

function go(path: string): void {
  if (path) void router.push(path)
}

watch(refreshSeconds, value => {
  const next = clampInterval(value)
  if (next !== value) {
    refreshSeconds.value = next
    return
  }
  if (applyingServerDefault) {
    applyingServerDefault = false
    return
  }
  try { localStorage.setItem(REFRESH_KEY, String(next)) } catch { /* storage may be unavailable in private mode */ }
  rescheduleForIntervalChange()
})

onMounted(() => {
  document.addEventListener('visibilitychange', onVisibilityChange)
  window.addEventListener('online', onOnline)
  void load()
})

onBeforeUnmount(() => {
  disposed = true
  clearTimer()
  abortController?.abort()
  abortController = null
  document.removeEventListener('visibilitychange', onVisibilityChange)
  window.removeEventListener('online', onOnline)
})
</script>

<template>
  <div class="page health-page" :class="`snapshot-${snapshotState}`" :data-snapshot-state="snapshotState">
    <div class="toolbar health-toolbar">
      <div class="health-heading">
        <h2>{{ $t('healthCenter.title') }}</h2>
        <span class="tiny muted">{{ $t('healthCenter.subtitle') }}</span>
      </div>
      <span class="spacer" />
      <div class="health-actions">
        <el-tag
          :type="overallStatus.type"
          effect="dark"
          data-test="health-overall"
          :data-snapshot-state="snapshotState"
        >{{ overallStatus.label }}</el-tag>
        <el-tag
          size="small"
          effect="plain"
          :type="healthSnapshotTagType(snapshotState)"
          data-test="health-snapshot-state"
          :data-state="snapshotState"
        >{{ snapshotLabel }}</el-tag>
        <span class="tiny muted" data-test="health-generated-at">
          {{ $t('healthCenter.lastUpdated') }}: {{ overview ? formatTime(overview.generatedAt) : '—' }}
        </span>
        <span class="tiny muted" data-test="health-last-success">
          {{ $t('healthCenter.lastSuccessAt') }}: {{ lastSuccessAt ? formatTime(lastSuccessAt) : '—' }}
        </span>
        <span class="tiny health-age" :class="`age-${snapshotState}`" data-test="health-data-age" :data-state="snapshotState">
          {{ $t('healthCenter.dataAge', [snapshotAgeText]) }}
        </span>
        <el-select v-model="refreshSeconds" size="small" class="refresh-select" data-test="health-refresh-interval">
          <el-option
            v-for="option in refreshOptions"
            :key="option"
            :label="$t('healthCenter.refreshEvery', [option])"
            :value="option"
          />
        </el-select>
        <el-button size="small" :loading="loading" :disabled="inFlight" data-test="health-refresh-now" @click="load()">
          {{ $t('healthCenter.refreshNow') }}
        </el-button>
        <el-button size="small" type="primary" :loading="exporting" data-test="health-export" @click="exportReport">
          {{ $t('healthCenter.exportReport') }}
        </el-button>
      </div>
    </div>

    <el-alert
      v-if="overview && snapshotStale"
      :type="snapshotState === 'disconnected' ? 'error' : 'warning'"
      :title="staleTitle"
      :description="staleDescription"
      :closable="false"
      show-icon
      data-test="health-stale-banner"
      :data-state="snapshotState"
    />
    <div v-if="overview && failureStreak > 0 && retryDelayText" class="tiny stale-retry" data-test="health-retry-countdown">
      {{ retryDelayText }}
    </div>
    <el-alert v-if="error" type="error" :title="error" :closable="false" show-icon data-test="health-load-error" />
    <el-alert
      v-if="overview?.redacted"
      type="info"
      :title="$t('healthCenter.redactedNotice')"
      :closable="false"
      show-icon
      data-test="health-redacted"
    />

    <div v-if="!overview && loading" class="panel health-loading tiny muted">{{ $t('healthCenter.loading') }}</div>

    <template v-if="overview">
      <div class="panel issues-panel">
        <div class="toolbar">
          <h3>{{ $t('healthCenter.issuesTitle') }}</h3>
          <el-tag v-if="errorCount" type="danger" size="small" effect="dark">{{ $t('healthCenter.errorCount', [errorCount]) }}</el-tag>
          <el-tag v-if="warningCount" type="warning" size="small" effect="dark">{{ $t('healthCenter.warningCount', [warningCount]) }}</el-tag>
          <span class="spacer" />
          <span class="tiny muted">{{ $t('healthCenter.issuesHint') }}</span>
        </div>
        <HealthIssueTable :issues="issues" @navigate="go" />
      </div>

      <div class="toolbar">
        <h3>{{ $t('healthCenter.modulesTitle') }}</h3>
        <span class="tiny muted">{{ $t('healthCenter.modulesHint', [overview.moduleTimeoutMs]) }}</span>
      </div>
      <div class="health-grid" data-test="health-modules">
        <HealthMetricCard
          v-for="module in modules"
          :key="module.module"
          :module="module"
          :snapshot-state="snapshotState"
          @navigate="go"
        />
      </div>
    </template>

    <div v-else-if="!loading && !error" class="panel health-loading tiny muted">{{ $t('healthCenter.empty') }}</div>
  </div>
</template>

<style scoped>
.health-page { display: flex; flex-direction: column; gap: 12px; }
.health-toolbar { flex-wrap: wrap; gap: 10px; align-items: center; }
.health-heading { display: flex; flex-direction: column; gap: 2px; }
.health-heading h2 { margin: 0; font-size: 18px; }
.health-actions { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.refresh-select { width: 140px; }
.issues-panel { display: flex; flex-direction: column; gap: 8px; }
.health-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(360px, 1fr));
  gap: 12px;
  align-items: start;
}
.health-loading { padding: 18px; text-align: center; }
.health-age.age-delayed { color: var(--el-color-warning-dark-2); font-weight: 600; }
.health-age.age-expired { color: var(--el-color-info-dark-2, var(--el-text-color-secondary)); font-weight: 600; }
.health-age.age-disconnected { color: var(--el-color-danger); font-weight: 600; }
.stale-retry { color: var(--el-color-danger); }
.health-page.snapshot-expired .issues-panel { filter: grayscale(1); opacity: .78; }
.health-page.snapshot-delayed .issues-panel { border-color: var(--el-color-warning-light-5); }
.health-page.snapshot-disconnected .issues-panel { border-color: var(--el-color-danger-light-5); }
@media (max-width: 720px) {
  .health-grid { grid-template-columns: 1fr; }
}
</style>