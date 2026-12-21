<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { systemHealthApi, type SystemHealthOverview } from '../api/systemHealth'
import HealthMetricCard from '../components/HealthMetricCard.vue'
import HealthIssueTable from '../components/HealthIssueTable.vue'
import { healthStatusLabel, healthStatusTagType } from '../components/healthFormat'
import { downloadBlob, formatTime } from '../utils'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'

const REFRESH_KEY = 'scada_health_refresh_seconds'
const PRESET_OPTIONS = [2, 5, 10, 30, 60]
const MIN_INTERVAL_SECONDS = 1
const MAX_INTERVAL_SECONDS = 300

const router = useRouter()
const overview = ref<SystemHealthOverview | null>(null)
const loading = ref(false)
const exporting = ref(false)
const error = ref('')
const refreshSeconds = ref(readStoredInterval() ?? 5)
let serverDefault: number | null = null
let timer: number | undefined
let inflight = false
let disposed = false
let lastLoadedAt = 0
let applyingServerDefault = false

const refreshOptions = computed(() => [...new Set([...PRESET_OPTIONS, refreshSeconds.value])].sort((a, b) => a - b))
const modules = computed(() => overview.value?.modules ?? [])
const issues = computed(() => overview.value?.issues ?? [])
const errorCount = computed(() => issues.value.filter(x => x.severity === 'error').length)
const warningCount = computed(() => issues.value.filter(x => x.severity === 'warning').length)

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

async function load(showLoading = true): Promise<void> {
  if (inflight) return
  inflight = true
  if (showLoading) loading.value = true
  try {
    const data = await systemHealthApi.overview()
    if (disposed) return
    overview.value = data
    error.value = ''
    lastLoadedAt = Date.now()
    if (serverDefault === null) {
      serverDefault = clampInterval(data.refreshIntervalSeconds)
      if (readStoredInterval() === null && serverDefault !== refreshSeconds.value) {
        applyingServerDefault = true
        refreshSeconds.value = serverDefault
      }
    }
  } catch (e) {
    if (!disposed) error.value = errorMessage(e, tr('healthCenter.loadFailed'))
  } finally {
    inflight = false
    if (!disposed) loading.value = false
  }
}

function schedule(): void {
  if (timer !== undefined) window.clearInterval(timer)
  timer = window.setInterval(() => {
    if (!document.hidden) void load(false)
  }, refreshSeconds.value * 1000)
}

function onVisibilityChange(): void {
  if (document.hidden) return
  if (Date.now() - lastLoadedAt >= refreshSeconds.value * 1000) void load(false)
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
    schedule()
    return
  }
  try { localStorage.setItem(REFRESH_KEY, String(next)) } catch { /* storage may be unavailable in private mode */ }
  schedule()
})

onMounted(async () => {
  await load()
  if (disposed) return
  schedule()
  document.addEventListener('visibilitychange', onVisibilityChange)
})

onBeforeUnmount(() => {
  disposed = true
  if (timer !== undefined) window.clearInterval(timer)
  document.removeEventListener('visibilitychange', onVisibilityChange)
})
</script>

<template>
  <div class="page health-page">
    <div class="toolbar health-toolbar">
      <div class="health-heading">
        <h2>{{ $t('healthCenter.title') }}</h2>
        <span class="tiny muted">{{ $t('healthCenter.subtitle') }}</span>
      </div>
      <span class="spacer" />
      <div class="health-actions">
        <el-tag
          :type="healthStatusTagType(overview?.status)"
          effect="dark"
          data-test="health-overall"
        >{{ healthStatusLabel(overview?.status) }}</el-tag>
        <span class="tiny muted" data-test="health-generated-at">
          {{ $t('healthCenter.lastUpdated') }}: {{ overview ? formatTime(overview.generatedAt) : '—' }}
        </span>
        <el-select v-model="refreshSeconds" size="small" class="refresh-select" data-test="health-refresh-interval">
          <el-option
            v-for="option in refreshOptions"
            :key="option"
            :label="$t('healthCenter.refreshEvery', [option])"
            :value="option"
          />
        </el-select>
        <el-button size="small" :loading="loading" data-test="health-refresh-now" @click="load()">
          {{ $t('healthCenter.refreshNow') }}
        </el-button>
        <el-button size="small" type="primary" :loading="exporting" data-test="health-export" @click="exportReport">
          {{ $t('healthCenter.exportReport') }}
        </el-button>
      </div>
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
@media (max-width: 720px) {
  .health-grid { grid-template-columns: 1fr; }
}
</style>