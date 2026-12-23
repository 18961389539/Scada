<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Download, Refresh, VideoPlay } from '@element-plus/icons-vue'
import { tagApi } from '../api'
import { errorMessage } from '../api/http'
import {
  incidentReplayApi,
  type IncidentFrameItem,
  type IncidentManifest,
  type IncidentPackageResponse,
  type IncidentReplayFrameResponse,
  type IncidentRecordingTask,
  type IncidentTaskOverview,
  type IncidentTimelineEvent,
  type IncidentTrendResult,
  type IncidentTriggerAccepted
} from '../api/incidentReplay'
import { projectQuery } from '../composables/routeQuery'
import { usePolling } from '../composables/usePolling'
import { canGlobal } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { chartPalette, onThemeChanged } from '../theme'
import * as echarts from '../charts'
import { tr } from '../i18n'
import { downloadBlob, formatTime, qualityLabels } from '../utils'
import type { Tag, TagQuality } from '../types'
import { formatMs } from './faultAnalysis'

type TagType = 'primary' | 'success' | 'info' | 'warning' | 'danger'

const SERIES_COLORS = ['#5b8ff9', '#5ad8a6', '#f6bd16', '#e8684a', '#6dc8ec', '#9270ca', '#ff9d4d', '#269a99', '#ff99c3', '#78d3f8']

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const canConfigure = computed(() => canGlobal(auth.user, 'Configure'))

const incidents = ref<IncidentManifest[]>([])
const listLoading = ref(false)
const listError = ref('')
const selectedId = ref<string | null>(null)

const pkg = ref<IncidentPackageResponse | null>(null)
const pkgLoading = ref(false)
const pkgError = ref('')
const frame = ref<IncidentReplayFrameResponse | null>(null)
const frameLoading = ref(false)
const frameError = ref('')
const trends = ref<IncidentTrendResult | null>(null)
const trendsError = ref('')
const tagNames = ref<Map<number, Tag>>(new Map())

const playheadTs = ref(0)
const playing = ref(false)
const speed = ref(1)
const speeds = ref<number[]>([0.1, 0.5, 1, 5])

const reportOpen = ref(false)
const reportText = ref('')
const reportLoading = ref(false)
const reportError = ref('')
const exporting = ref(false)

const taskOverview = ref<IncidentTaskOverview | null>(null)
const lastAccepted = ref<IncidentTriggerAccepted | null>(null)
const triggerOpen = ref(false)
const triggerReason = ref('')
const triggerError = ref('')
const triggerSubmitting = ref(false)

const trendEl = ref<HTMLElement | null>(null)
let chart: echarts.ECharts | null = null
let disposeTheme: (() => void) | undefined
let disposed = false
let pkgSeq = 0
let rafId = 0
let lastTick = 0
let lastFrameFetch = 0
let frameInFlight = false
let pendingFrameTs: number | null = null

const manifest = computed(() => pkg.value?.manifest ?? null)
const timeline = computed<IncidentTimelineEvent[]>(() => pkg.value?.timeline ?? [])
const windowFrom = computed(() => manifest.value?.windowFromTs ?? 0)
const windowTo = computed(() => manifest.value?.windowToTs ?? 0)
const activeTasks = computed<IncidentRecordingTask[]>(() =>
  (taskOverview.value?.tasks ?? []).filter(t => t.status === 'recording' || t.status === 'pending-save' || t.status === 'interrupted')
)
const sortedFrameItems = computed<IncidentFrameItem[]>(() => {
  const items = frame.value?.items ?? []
  const rank = (item: IncidentFrameItem) => {
    const state = (item.state ?? '').toLowerCase()
    return state === 'missing' ? 2 : state === 'stale' ? 1 : 0
  }
  return items.slice().sort((a, b) => rank(b) - rank(a) || a.tagId - b.tagId)
})

function tagLabel(tagId: number): string {
  const tag = tagNames.value.get(tagId)
  return tag ? `${tag.name}` : `#${tagId}`
}

function tagUnit(tagId: number): string {
  return tagNames.value.get(tagId)?.unit ?? ''
}

function formatValue(item: IncidentFrameItem): string {
  if ((item.state ?? '').toLowerCase() === 'missing' && item.value == null) return '—'
  const raw = item.text != null && item.text !== '' ? item.text : item.value
  if (raw == null || !Number.isFinite(typeof raw === 'number' ? raw : NaN)) return String(raw ?? '—')
  const numeric = typeof raw === 'number' ? raw : Number(raw)
  const text = Number.isInteger(numeric) ? String(numeric) : numeric.toFixed(2)
  const unit = tagUnit(item.tagId)
  return unit ? `${text} ${unit}` : text
}

function signalStateLabel(state: string): string {
  const normalized = (state ?? '').toLowerCase()
  if (normalized === 'observed') return tr('incidentReplay.stateObserved')
  if (normalized === 'stale') return tr('incidentReplay.stateStale')
  if (normalized === 'missing') return tr('incidentReplay.stateMissing')
  return state
}
function signalStateType(state: string): TagType {
  const normalized = (state ?? '').toLowerCase()
  if (normalized === 'observed') return 'success'
  if (normalized === 'stale') return 'warning'
  if (normalized === 'missing') return 'danger'
  return 'info'
}

function qualityLabel(quality?: string | null): string {
  if (!quality) return '—'
  return qualityLabels[quality as TagQuality] ?? quality
}

function credibilityLabel(grade: string): string {
  return (({
    high: tr('incidentReplay.gradeHigh'),
    medium: tr('incidentReplay.gradeMedium'),
    low: tr('incidentReplay.gradeLow'),
    untrusted: tr('incidentReplay.gradeUntrusted')
  } as Record<string, string>)[grade.toLowerCase()] ?? grade)
}

function triggerKindLabel(kind: string): string {
  return (({
    manual: tr('faultAnalysis.triggerManual'),
    alarm: tr('faultAnalysis.triggerAlarm'),
    downtime: tr('faultAnalysis.triggerDowntime')
  } as Record<string, string>)[kind] ?? kind)
}

function taskStatusLabel(status: string): string {
  return ({
    recording: tr('incidentReplay.taskRecording'),
    'pending-save': tr('incidentReplay.taskPendingSave'),
    saved: tr('incidentReplay.taskSaved'),
    interrupted: tr('incidentReplay.taskInterrupted')
  } as Record<string, string>)[status] ?? status
}
function taskStatusType(status: string): TagType {
  if (status === 'recording') return 'warning'
  if (status === 'pending-save') return 'primary'
  if (status === 'saved') return 'success'
  return 'danger'
}

function timelineKindLabel(kind: string): string {
  return ({
    trigger: tr('incidentReplay.kindTrigger'),
    'trigger-merged': tr('incidentReplay.kindTriggerMerged'),
    alarm: tr('incidentReplay.kindAlarm'),
    'alarm-ack': tr('incidentReplay.kindAlarmAck'),
    'alarm-recover': tr('incidentReplay.kindAlarmRecover'),
    'equipment-stop': tr('incidentReplay.kindDowntime'),
    'operator-action': tr('incidentReplay.kindOperatorAction'),
    recipe: tr('incidentReplay.kindRecipeChange'),
    'data-gap': tr('incidentReplay.kindDataGap'),
    communication: tr('incidentReplay.kindCommunication'),
    'precision-note': tr('incidentReplay.kindPrecisionNote')
  } as Record<string, string>)[kind] ?? kind
}

function timelineKindType(kind: string): TagType {
  if (kind === 'alarm' || kind === 'trigger' || kind === 'trigger-merged') return 'danger'
  if (kind === 'equipment-stop' || kind === 'communication' || kind === 'data-gap') return 'warning'
  if (kind === 'operator-action' || kind === 'recipe') return 'primary'
  return 'info'
}

function formatOffset(ts: number): string {
  if (!manifest.value) return ''
  const diff = ts - manifest.value.trigger.triggerTs
  const sign = diff >= 0 ? '+' : '−'
  return `${sign}${(Math.abs(diff) / 1000).toFixed(2)} s`
}

async function loadList(selectFirst = false): Promise<void> {
  if (disposed || listLoading.value) return
  listLoading.value = true
  listError.value = ''
  try {
    const list = await incidentReplayApi.list()
    if (disposed) return
    incidents.value = list
    if (!selectedId.value && list.length && selectFirst) selectIncident(list[0].id)
  } catch (error) {
    if (!disposed) listError.value = errorMessage(error, tr('incidentReplay.listLoadFailed'))
  } finally {
    if (!disposed) listLoading.value = false
  }
}

async function loadTasks(): Promise<void> {
  if (disposed) return
  try {
    const overview = await incidentReplayApi.tasks()
    if (!disposed) taskOverview.value = overview
  } catch {
    // 任务状态只是辅助信息，失败不打断回放
  }
}

async function loadTags(tagIds: number[]): Promise<void> {
  if (!tagIds.length) return
  try {
    const tags = await tagApi.list({ ids: tagIds })
    if (disposed) return
    const map = new Map(tagNames.value)
    for (const tag of tags) map.set(tag.id, tag)
    tagNames.value = map
  } catch {
    // 测点名解析失败时退回 #ID，不影响回放
  }
}

function renderTrends(): void {
  const el = trendEl.value
  const data = trends.value
  if (!el || !data || !manifest.value) return
  if (chart && chart.getDom() !== el) {
    chart.dispose()
    chart = null
  }
  if (!chart) chart = echarts.getInstanceByDom(el) ?? echarts.init(el)
  const p = chartPalette()
  const triggerTs = manifest.value.trigger.triggerTs
  const series = data.series.filter(item => item.samples.length > 0)
  chart.setOption({
    textStyle: { color: p.text },
    grid: { left: 52, right: 18, top: 34, bottom: 42 },
    legend: { type: 'scroll', top: 0, textStyle: { color: p.text } },
    tooltip: { trigger: 'axis' },
    xAxis: { type: 'time', axisLabel: { color: p.muted } },
    yAxis: { type: 'value', scale: true, axisLabel: { color: p.muted }, splitLine: { lineStyle: { color: p.split } } },
    series: series.map((item, index) => ({
      type: 'line',
      name: tagLabel(item.tagId),
      showSymbol: false,
      connectNulls: false,
      lineStyle: { width: 1.6 },
      itemStyle: { color: SERIES_COLORS[index % SERIES_COLORS.length] },
      data: item.samples.map(sample => [sample.ts, sample.quality === 'Bad' ? null : sample.value]),
      markLine: index === 0 ? {
        symbol: 'none',
        silent: true,
        lineStyle: { color: '#d9534f', type: 'dashed' },
        label: { formatter: tr('incidentReplay.triggerMark'), color: p.annotationText, backgroundColor: p.annotationBg, padding: [2, 4] },
        data: [{ xAxis: triggerTs }]
      } : undefined
    }))
  }, true)
}

async function loadPackage(id: string): Promise<void> {
  stopPlayback()
  const seq = ++pkgSeq
  if (chart) {
    chart.dispose()
    chart = null
  }
  frameInFlight = false
  pendingFrameTs = null
  lastFrameFetch = 0
  pkg.value = null
  frame.value = null
  frameLoading.value = false
  trends.value = null
  trendsError.value = ''
  pkgError.value = ''
  frameError.value = ''
  reportOpen.value = false
  reportLoading.value = false
  reportText.value = ''
  reportError.value = ''
  tagNames.value = new Map()
  pkgLoading.value = true
  try {
    const result = await incidentReplayApi.get(id)
    if (disposed || seq !== pkgSeq) return
    pkg.value = result
    playheadTs.value = result.manifest.trigger.triggerTs
    const tagIds = (result.manifest.tagProfiles ?? []).map(profile => profile.tagId)
    await Promise.allSettled([
      requestFrame(result.manifest.trigger.triggerTs, true),
      loadTrends(id, seq),
      loadTags(tagIds)
    ])
  } catch (error) {
    if (!disposed && seq === pkgSeq) pkgError.value = errorMessage(error, tr('incidentReplay.packageLoadFailed'))
  } finally {
    if (!disposed && seq === pkgSeq) pkgLoading.value = false
  }
}

async function loadTrends(id: string, seq: number): Promise<void> {
  try {
    const result = await incidentReplayApi.trends(id)
    if (disposed || seq !== pkgSeq) return
    trends.value = result
    const missingTagIds = result.series.map(item => item.tagId).filter(tagId => !tagNames.value.has(tagId))
    if (missingTagIds.length) await loadTags(missingTagIds)
    if (disposed || seq !== pkgSeq) return
    await nextTick()
    if (!disposed && seq === pkgSeq) renderTrends()
  } catch (error) {
    if (!disposed && seq === pkgSeq) trendsError.value = errorMessage(error, tr('incidentReplay.trendsLoadFailed'))
  }
}

function selectIncident(id: string): void {
  if (selectedId.value === id && pkg.value?.manifest.id === id) return
  selectedId.value = id
  void router.replace({ query: projectQuery(route.query, { id }) })
  void loadPackage(id)
}

async function sendFrame(id: string, ts: number, seq: number): Promise<void> {
  frameInFlight = true
  lastFrameFetch = performance.now()
  frameLoading.value = true
  try {
    const result = await incidentReplayApi.frame(id, { ts, speed: speed.value })
    if (disposed || seq !== pkgSeq || pkg.value?.manifest.id !== id) return
    frame.value = result
    frameError.value = ''
    if (result.supportedSpeeds?.length) speeds.value = result.supportedSpeeds
  } catch (error) {
    if (!disposed && seq === pkgSeq && pkg.value?.manifest.id === id) {
      frameError.value = errorMessage(error, tr('incidentReplay.frameLoadFailed'))
    }
  } finally {
    if (seq === pkgSeq) {
      frameInFlight = false
      if (!disposed) frameLoading.value = false
      if (pendingFrameTs != null && pkg.value) {
        const next = pendingFrameTs
        pendingFrameTs = null
        void sendFrame(id, next, seq)
      }
    }
  }
}

function requestFrame(ts: number, force = false): Promise<void> {
  const current = pkg.value
  if (!current) return Promise.resolve()
  const id = current.manifest.id
  const seq = pkgSeq
  const clamped = Math.min(Math.max(ts, current.manifest.windowFromTs), current.manifest.windowToTs)
  const now = performance.now()
  if (!force && (frameInFlight || now - lastFrameFetch < 180)) {
    pendingFrameTs = clamped
    return Promise.resolve()
  }
  if (frameInFlight) {
    pendingFrameTs = clamped
    return Promise.resolve()
  }
  pendingFrameTs = null
  return sendFrame(id, clamped, seq)
}

function playbackStep(now: number): void {
  const current = pkg.value
  if (!playing.value || !current) {
    rafId = 0
    return
  }
  if (!lastTick) lastTick = now
  const elapsed = Math.min(250, Math.max(0, now - lastTick))
  lastTick = now
  let next = playheadTs.value + elapsed * speed.value
  const end = current.manifest.windowToTs
  if (next >= end) {
    playheadTs.value = end
    playing.value = false
    rafId = 0
    void requestFrame(end, true)
    return
  }
  if (next < current.manifest.windowFromTs) next = current.manifest.windowFromTs
  playheadTs.value = Math.round(next)
  void requestFrame(playheadTs.value)
  rafId = requestAnimationFrame(playbackStep)
}

function startPlayback(): void {
  const current = pkg.value
  if (!current || playing.value) return
  if (playheadTs.value >= current.manifest.windowToTs - 1) playheadTs.value = current.manifest.windowFromTs
  playing.value = true
  lastTick = 0
  rafId = requestAnimationFrame(playbackStep)
}

function stopPlayback(): void {
  playing.value = false
  if (rafId) cancelAnimationFrame(rafId)
  rafId = 0
  lastTick = 0
}

function togglePlayback(): void {
  if (playing.value) stopPlayback()
  else startPlayback()
}

function onScrub(value: number | number[]): void {
  const ts = Array.isArray(value) ? value[0] : value
  if (!Number.isFinite(ts)) return
  stopPlayback()
  playheadTs.value = ts
  void requestFrame(ts, true)
}

function jumpTo(ts: number): void {
  if (!pkg.value) return
  stopPlayback()
  playheadTs.value = Math.min(Math.max(ts, pkg.value.manifest.windowFromTs), pkg.value.manifest.windowToTs)
  void requestFrame(playheadTs.value, true)
}

function changeSpeed(next: number): void {
  speed.value = next
  if (pkg.value) void requestFrame(playheadTs.value, true)
}

async function toggleReport(): Promise<void> {
  if (!pkg.value) return
  if (reportOpen.value) {
    reportOpen.value = false
    return
  }
  reportOpen.value = true
  if (reportText.value) return
  const id = pkg.value.manifest.id
  const seq = pkgSeq
  reportLoading.value = true
  reportError.value = ''
  try {
    const text = await incidentReplayApi.report(id)
    if (!disposed && seq === pkgSeq) reportText.value = text
  } catch (error) {
    if (!disposed && seq === pkgSeq) reportError.value = errorMessage(error, tr('incidentReplay.reportLoadFailed'))
  } finally {
    if (!disposed && seq === pkgSeq) reportLoading.value = false
  }
}

async function exportPackage(): Promise<void> {
  if (!pkg.value || exporting.value) return
  const id = pkg.value.manifest.id
  exporting.value = true
  try {
    const blob = await incidentReplayApi.exportPackage(id)
    if (!disposed) downloadBlob(blob, `${id}-offline.zip`)
  } catch (error) {
    if (!disposed) ElMessage.error(errorMessage(error, tr('incidentReplay.exportFailed')))
  } finally {
    if (!disposed) exporting.value = false
  }
}

function openTrigger(): void {
  if (!canConfigure.value) return
  triggerReason.value = ''
  triggerError.value = ''
  triggerOpen.value = true
}

async function submitTrigger(): Promise<void> {
  if (!canConfigure.value || triggerSubmitting.value) return
  const reason = triggerReason.value.trim()
  if (!reason) {
    triggerError.value = tr('incidentReplay.triggerReasonRequired')
    return
  }
  triggerSubmitting.value = true
  triggerError.value = ''
  try {
    const accepted = await incidentReplayApi.trigger(reason)
    if (disposed) return
    lastAccepted.value = accepted
    triggerOpen.value = false
    ElMessage.success(tr('incidentReplay.triggerAccepted', [formatTime(accepted.windowToTs)]))
    await loadTasks()
  } catch (error) {
    if (!disposed) triggerError.value = errorMessage(error, tr('incidentReplay.triggerFailed'))
  } finally {
    if (!disposed) triggerSubmitting.value = false
  }
}

function onResize(): void {
  chart?.resize()
}

watch(() => route.query.id, value => {
  if (typeof value === 'string' && value && value !== selectedId.value) {
    selectedId.value = value
    void loadPackage(value)
  }
})

usePolling(async () => {
  await loadTasks()
  const known = new Set(incidents.value.map(m => m.id))
  const newlySaved = (taskOverview.value?.tasks ?? []).find(t => t.incidentId && !known.has(t.incidentId))
  if (newlySaved && selectedId.value) await loadList(false)
}, 4000)

onMounted(async () => {
  window.addEventListener('resize', onResize)
  disposeTheme = onThemeChanged(() => { if (!disposed) renderTrends() })
  void loadTasks()
  const queryId = typeof route.query.id === 'string' ? route.query.id : ''
  if (queryId) selectedId.value = queryId
  if (selectedId.value) void loadPackage(selectedId.value)
  await loadList(!selectedId.value)
})

onBeforeUnmount(() => {
  disposed = true
  pkgSeq++
  stopPlayback()
  window.removeEventListener('resize', onResize)
  disposeTheme?.()
  chart?.dispose()
  chart = null
})
</script>

<template>
  <div class="page replay-page">
    <div class="toolbar replay-toolbar">
      <div class="replay-heading">
        <h2>{{ $t('incidentReplay.title') }}</h2>
        <span class="tiny muted">{{ $t('incidentReplay.subtitle') }}</span>
      </div>
      <span class="spacer" />
      <el-button size="small" :icon="Refresh" :loading="listLoading" data-test="replay-refresh" @click="loadList()">{{ $t('faultCommon.refresh') }}</el-button>
      <el-button v-if="canConfigure" size="small" type="primary" :icon="VideoPlay" data-test="replay-trigger" @click="openTrigger">
        {{ $t('incidentReplay.triggerManual') }}
      </el-button>
    </div>

    <el-alert v-if="lastAccepted" type="success" :closable="true" show-icon data-test="replay-accepted" @close="lastAccepted = null">
      <template #title>
        {{ $t('incidentReplay.triggerAcceptedDetail', [lastAccepted.captureId, formatTime(lastAccepted.windowFromTs), formatTime(lastAccepted.windowToTs)]) }}
      </template>
    </el-alert>

    <div v-if="activeTasks.length || (taskOverview && (taskOverview.pendingSave > 0 || taskOverview.interrupted > 0))" class="panel" data-test="replay-tasks">
      <div class="toolbar">
        <h3>{{ $t('incidentReplay.tasksTitle') }}</h3>
        <span class="spacer" />
        <span class="tiny muted">{{ $t('incidentReplay.tasksSummary', [taskOverview?.recording ?? 0, taskOverview?.pendingSave ?? 0, taskOverview?.interrupted ?? 0]) }}</span>
      </div>
      <div class="replay-task-list">
        <div v-for="task in activeTasks" :key="task.captureId" class="replay-task">
          <el-tag size="small" :type="taskStatusType(task.status)">{{ taskStatusLabel(task.status) }}</el-tag>
          <span>{{ task.trigger.reason }}</span>
          <span class="tiny muted">{{ formatTime(task.windowFromTs) }} → {{ formatTime(task.windowToTs) }}</span>
          <span v-if="task.lastError" class="tiny replay-task-error">{{ task.lastError }}</span>
        </div>
      </div>
    </div>

    <div class="replay-layout">
      <aside class="panel replay-side" :aria-label="$t('incidentReplay.packageList')">
        <div class="toolbar replay-side-head">
          <h3>{{ $t('incidentReplay.packageList') }}</h3>
          <el-tag size="small" effect="plain">{{ incidents.length }}</el-tag>
        </div>
        <el-alert v-if="listError" :title="listError" type="warning" :closable="false" show-icon data-test="replay-list-error" />
        <p v-if="listLoading && !incidents.length" class="tiny muted">{{ $t('faultCommon.loading') }}</p>
        <p v-else-if="!incidents.length" class="tiny muted replay-placeholder" data-test="replay-empty">{{ $t('incidentReplay.empty') }}</p>
        <div v-else class="replay-list" role="list">
          <button
            v-for="item in incidents" :key="item.id" type="button" role="listitem"
            class="replay-item" :class="{ 'is-active': item.id === selectedId }"
            :data-test="`replay-item-${item.id}`" @click="selectIncident(item.id)"
          >
            <span class="replay-item-top">
              <el-tag size="small" :type="item.trigger.kind === 'alarm' ? 'danger' : item.trigger.kind === 'downtime' ? 'warning' : 'info'" effect="plain">
                {{ triggerKindLabel(item.trigger.kind) }}
              </el-tag>
              <span class="tiny muted">{{ formatTime(item.createdTs) }}</span>
            </span>
            <span class="replay-item-reason">{{ item.trigger.reason }}</span>
            <span class="tiny muted">{{ $t('incidentReplay.itemMeta', [item.sampleCount, item.tagCount, formatMs(item.windowToTs - item.windowFromTs)]) }}</span>
          </button>
        </div>
      </aside>

      <section class="replay-main">
        <div v-if="pkgLoading && !pkg" class="panel tiny muted">{{ $t('incidentReplay.loadingPackage') }}</div>
        <div v-else-if="pkgError" class="panel">
          <el-alert :title="pkgError" type="warning" :closable="false" show-icon data-test="replay-pkg-error" />
        </div>
        <div v-else-if="!manifest" class="panel replay-blank">
          <h3>{{ $t('incidentReplay.selectTitle') }}</h3>
          <p class="tiny muted">{{ $t('incidentReplay.selectHint') }}</p>
        </div>

        <template v-else>
          <div class="panel replay-head" data-test="replay-head">
            <div class="toolbar replay-head-top">
              <el-tag :type="manifest.trigger.kind === 'alarm' ? 'danger' : manifest.trigger.kind === 'downtime' ? 'warning' : 'info'" effect="dark">
                {{ triggerKindLabel(manifest.trigger.kind) }}
              </el-tag>
              <h3>{{ manifest.trigger.reason }}</h3>
              <el-tag v-if="manifest.mergedTriggers?.length && manifest.mergedTriggers.length > 1" size="small" effect="plain">
                {{ $t('incidentReplay.mergedTriggers', [manifest.mergedTriggers.length]) }}
              </el-tag>
              <span class="spacer" />
              <el-button size="small" :loading="reportLoading" data-test="replay-report-toggle" @click="toggleReport">
                {{ reportOpen ? $t('incidentReplay.hideReport') : $t('incidentReplay.showReport') }}
              </el-button>
              <el-button size="small" :icon="Download" :loading="exporting" data-test="replay-export" @click="exportPackage">
                {{ $t('incidentReplay.exportPackage') }}
              </el-button>
            </div>
            <div class="tiny muted replay-head-meta">
              <span>{{ manifest.id }}</span>
              <span>{{ $t('incidentReplay.triggerAt', [formatTime(manifest.trigger.triggerTs)]) }}</span>
              <span>{{ $t('incidentReplay.windowRange', [formatTime(manifest.windowFromTs), formatTime(manifest.windowToTs)]) }}</span>
              <span v-if="manifest.trigger.operator">{{ $t('incidentReplay.operator', [manifest.trigger.operator]) }}</span>
            </div>
            <div class="replay-meta-grid">
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaSamples') }}</span><strong>{{ manifest.sampleCount }}</strong></div>
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaTags') }}</span><strong>{{ manifest.tagCount }}</strong></div>
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaEvents') }}</span><strong>{{ manifest.timelineEventCount }}</strong></div>
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaInterval') }}</span><strong>{{ formatMs(manifest.precision.actualMedianIntervalMs ?? manifest.precision.nominalSampleIntervalMs) }}</strong></div>
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaTimestamp') }}</span><strong>{{ manifest.precision.timestampSource }}</strong></div>
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaGaps') }}</span><strong>{{ manifest.gaps.length }}</strong></div>
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaSite') }}</span><strong>{{ manifest.engineering.siteName || '—' }}</strong></div>
              <div class="replay-meta"><span class="tiny muted">{{ $t('incidentReplay.metaProduct') }}</span><strong>{{ manifest.engineering.productVersion || '—' }}</strong></div>
            </div>
            <p class="tiny muted replay-precision">{{ manifest.precision.note }}</p>
            <div v-if="manifest.gaps.length" class="replay-gaps">
              <el-tag v-for="(gap, index) in manifest.gaps" :key="index" size="small" type="warning" effect="plain">
                {{ $t('incidentReplay.gapItem', [formatTime(gap.fromTs), formatTime(gap.toTs), gap.reason]) }}
              </el-tag>
            </div>
          </div>

          <div class="panel replay-player" data-test="replay-player">
            <div class="toolbar replay-controls">
              <el-button type="primary" size="small" data-test="replay-play" @click="togglePlayback">
                {{ playing ? $t('incidentReplay.pause') : $t('incidentReplay.play') }}
              </el-button>
              <el-button size="small" data-test="replay-jump-trigger" @click="jumpTo(manifest.trigger.triggerTs)">{{ $t('incidentReplay.jumpTrigger') }}</el-button>
              <div class="replay-speeds" role="group" :aria-label="$t('incidentReplay.speed')">
                <el-button
                  v-for="option in speeds" :key="option" size="small" round
                  :type="speed === option ? 'primary' : 'default'" :plain="speed !== option"
                  :data-test="`replay-speed-${option}`" @click="changeSpeed(option)"
                >{{ option }}×</el-button>
              </div>
              <span class="spacer" />
              <span class="replay-clock" data-test="replay-clock">{{ formatTime(playheadTs) }}</span>
              <span class="tiny muted" data-test="replay-offset">{{ formatOffset(playheadTs) }}</span>
              <span class="tiny muted" :class="{ 'replay-live-dot': playing }">{{ playing ? $t('incidentReplay.playing') : $t('incidentReplay.paused') }}</span>
            </div>
            <el-slider
              :model-value="playheadTs" :min="windowFrom" :max="windowTo" :step="100" :show-tooltip="true"
              :format-tooltip="(value: number) => formatTime(value)" data-test="replay-slider" @input="onScrub"
            />
            <div class="tiny muted replay-range-labels">
              <span>{{ formatTime(windowFrom) }}</span>
              <span>{{ $t('incidentReplay.frameSpeedHint', [manifest.precision.interpolated ? $t('incidentReplay.interpolated') : $t('incidentReplay.noInterpolation')]) }}</span>
              <span>{{ formatTime(windowTo) }}</span>
            </div>
            <el-alert v-if="frameError" :title="frameError" type="warning" :closable="false" show-icon data-test="replay-frame-error" />
            <div v-if="frame?.activeGaps?.length" class="replay-active-gaps">
              <el-tag v-for="(gap, index) in frame.activeGaps" :key="index" size="small" type="warning">
                {{ $t('incidentReplay.activeGap', [gap.reason]) }}
              </el-tag>
            </div>

            <div class="replay-frame-head">
              <h4>{{ $t('incidentReplay.frameTitle', [formatTime(frame?.ts ?? playheadTs)]) }}</h4>
              <span v-if="frameLoading" class="tiny muted">{{ $t('faultCommon.loading') }}</span>
            </div>
            <el-table v-if="frame?.items?.length" :data="sortedFrameItems" size="small" max-height="320" data-test="replay-frame-table">
              <el-table-column :label="$t('incidentReplay.colTag')" min-width="150">
                <template #default="{ row }">
                  <strong>{{ tagLabel(row.tagId) }}</strong>
                  <span class="tiny muted"> #{{ row.tagId }}</span>
                </template>
              </el-table-column>
              <el-table-column :label="$t('incidentReplay.colValue')" width="110" data-test="replay-value">
                <template #default="{ row }">{{ formatValue(row) }}</template>
              </el-table-column>
              <el-table-column :label="$t('incidentReplay.colState')" width="104">
                <template #default="{ row }">
                  <el-tag size="small" :type="signalStateType(row.state)" effect="plain">{{ signalStateLabel(row.state) }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('incidentReplay.colSampleTs')" width="165">
                <template #default="{ row }">{{ row.sampleTs ? formatTime(row.sampleTs) : '—' }}</template>
              </el-table-column>
              <el-table-column :label="$t('incidentReplay.colAge')" width="92">
                <template #default="{ row }">{{ row.ageMs != null ? formatMs(row.ageMs) : '—' }}</template>
              </el-table-column>
              <el-table-column :label="$t('incidentReplay.colQuality')" width="110">
                <template #default="{ row }">
                  <span class="tiny">{{ qualityLabel(row.quality) }}</span>
                  <el-tag v-if="row.simulated" size="small" type="warning" effect="plain">{{ $t('faultAnalysis.simulated') }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('incidentReplay.colCredibility')" width="110">
                <template #default="{ row }">
                  <span class="tiny">{{ row.credibilityGrade ? credibilityLabel(row.credibilityGrade) : '—' }}<template v-if="row.credibilityScore != null"> · {{ row.credibilityScore }}</template></span>
                </template>
              </el-table-column>
            </el-table>
            <p v-else-if="!frameLoading" class="tiny muted">{{ $t('incidentReplay.noFrame') }}</p>

            <template v-if="frame?.alarmsSoFar?.length">
              <h4>{{ $t('incidentReplay.alarmsSoFar') }}</h4>
              <div class="replay-alarm-sofar">
                <el-tag v-for="(alarm, index) in frame.alarmsSoFar.slice(-6)" :key="index" size="small" type="danger" effect="plain">
                  {{ formatOffset(alarm.ts) }} · {{ alarm.title }}
                </el-tag>
              </div>
            </template>
          </div>

          <div class="panel" data-test="replay-trends-panel">
            <div class="toolbar">
              <h3>{{ $t('incidentReplay.trendsTitle') }}</h3>
              <span class="spacer" />
              <span v-if="trends" class="tiny muted">{{ $t('incidentReplay.trendsMeta', [trends.series.length, trends.series.reduce((sum, item) => sum + item.samples.length, 0)]) }}</span>
            </div>
            <el-alert v-if="trendsError" :title="trendsError" type="info" :closable="false" show-icon />
            <div v-show="trends?.series?.some(item => item.samples.length)" ref="trendEl" class="replay-chart" data-test="replay-trend-chart" />
            <p v-if="!trends && !trendsError" class="tiny muted">{{ $t('faultCommon.loading') }}</p>
            <p v-else-if="trends && !trends.series.some(item => item.samples.length)" class="tiny muted">{{ $t('incidentReplay.noTrends') }}</p>
            <p v-if="trends?.precision?.note" class="tiny muted replay-precision">{{ trends.precision.note }}</p>
          </div>

          <div v-if="reportOpen" class="panel" data-test="replay-report-panel">
            <div class="toolbar"><h3>{{ $t('incidentReplay.reportTitle') }}</h3></div>
            <p v-if="reportError" class="tiny replay-task-error">{{ reportError }}</p>
            <pre v-else-if="reportText" class="replay-report" data-test="replay-report-text">{{ reportText }}</pre>
            <p v-else-if="!reportLoading" class="tiny muted">{{ $t('incidentReplay.reportEmpty') }}</p>
          </div>

          <div class="panel" data-test="replay-timeline-panel">
            <div class="toolbar">
              <h3>{{ $t('incidentReplay.timelineTitle') }}</h3>
              <el-tag size="small" effect="plain">{{ timeline.length }}</el-tag>
              <span class="spacer" />
              <span class="tiny muted">{{ $t('incidentReplay.timelineHint') }}</span>
            </div>
            <p v-if="!timeline.length" class="tiny muted">{{ $t('incidentReplay.noTimeline') }}</p>
            <el-table v-else :data="timeline" size="small" max-height="340" data-test="replay-timeline-table">
              <el-table-column :label="$t('faultAnalysis.time')" width="180">
                <template #default="{ row }">
                  <span class="tiny muted">{{ formatOffset(row.ts) }}</span>
                  <div class="tiny">{{ formatTime(row.ts) }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('faultAnalysis.kind')" width="112">
                <template #default="{ row }">
                  <el-tag size="small" :type="timelineKindType(row.kind)" effect="plain">{{ timelineKindLabel(row.kind) }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('faultAnalysis.eventTitle')" min-width="170" prop="title" show-overflow-tooltip />
              <el-table-column :label="$t('faultAnalysis.eventDetail')" min-width="200" prop="detail" show-overflow-tooltip />
              <el-table-column :label="$t('incidentReplay.colOps')" width="86">
                <template #default="{ row }">
                  <el-button link type="primary" size="small" data-test="replay-jump-event" @click="jumpTo(row.ts)">
                    {{ $t('incidentReplay.jumpHere') }}
                  </el-button>
                </template>
              </el-table-column>
            </el-table>
          </div>
        </template>
      </section>
    </div>

    <el-dialog v-model="triggerOpen" :title="$t('incidentReplay.triggerManual')" width="480px" destroy-on-close>
      <p class="tiny muted">{{ $t('incidentReplay.triggerHint') }}</p>
      <el-input v-model="triggerReason" :placeholder="$t('incidentReplay.triggerReasonPlaceholder')" maxlength="120" show-word-limit data-test="replay-trigger-reason" />
      <el-alert v-if="triggerError" :title="triggerError" type="error" :closable="false" show-icon class="replay-trigger-error" data-test="replay-trigger-error" />
      <template #footer>
        <el-button @click="triggerOpen = false">{{ $t('faultCommon.cancel') }}</el-button>
        <el-button type="primary" :loading="triggerSubmitting" data-test="replay-trigger-submit" @click="submitTrigger">{{ $t('incidentReplay.triggerSubmit') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.replay-page { display: flex; flex-direction: column; gap: 12px; }
.replay-toolbar { flex-wrap: wrap; gap: 8px; align-items: center; }
.replay-heading { display: flex; flex-direction: column; gap: 2px; }
.replay-heading h2 { margin: 0; font-size: 18px; }
.replay-layout { display: grid; grid-template-columns: minmax(250px, 300px) minmax(0, 1fr); gap: 12px; align-items: start; }
.replay-side { display: flex; flex-direction: column; gap: 8px; position: sticky; top: 8px; max-height: calc(100vh - 120px); }
.replay-side-head { margin-bottom: 0; }
.replay-placeholder { padding: 10px 2px; }
.replay-list { display: flex; flex-direction: column; gap: 6px; overflow: auto; padding-right: 2px; }
.replay-item {
  display: flex; flex-direction: column; gap: 3px; width: 100%; padding: 8px 10px; text-align: left;
  border: 1px solid var(--el-border-color-light); border-radius: 6px; background: var(--el-bg-color); color: inherit; cursor: pointer;
}
.replay-item:hover { border-color: var(--el-color-primary-light-5); }
.replay-item.is-active { border-color: var(--el-color-primary); background: var(--el-color-primary-light-9); }
.replay-item-top { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.replay-item-reason { font-size: 13px; overflow-wrap: anywhere; }
.replay-main { display: flex; flex-direction: column; gap: 12px; min-width: 0; }
.replay-blank { display: flex; flex-direction: column; gap: 6px; }
.replay-head { display: flex; flex-direction: column; gap: 6px; }
.replay-head-top { flex-wrap: wrap; margin-bottom: 0; }
.replay-head-top h3 { margin: 0; font-size: 16px; }
.replay-head-meta { display: flex; flex-wrap: wrap; gap: 4px 14px; }
.replay-meta-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(140px, 1fr)); gap: 8px; margin-top: 4px; }
.replay-meta { display: flex; flex-direction: column; gap: 2px; padding: 6px 10px; border: 1px solid var(--el-border-color-lighter); border-radius: 6px; }
.replay-precision { margin: 4px 0 0; line-height: 1.5; }
.replay-gaps { display: flex; flex-wrap: wrap; gap: 6px; }
.replay-controls { flex-wrap: wrap; gap: 8px; margin-bottom: 4px; }
.replay-speeds { display: inline-flex; gap: 4px; flex-wrap: wrap; }
.replay-speeds :deep(.el-button + .el-button) { margin-left: 0; }
.replay-clock { font-size: 15px; font-weight: 600; font-variant-numeric: tabular-nums; }
.replay-live-dot { color: var(--el-color-primary); }
.replay-range-labels { display: flex; justify-content: space-between; gap: 8px; flex-wrap: wrap; }
.replay-active-gaps { display: flex; flex-wrap: wrap; gap: 6px; margin: 6px 0; }
.replay-frame-head { display: flex; align-items: center; gap: 8px; margin-top: 8px; }
.replay-frame-head h4 { margin: 0 0 6px; font-size: 13px; }
.replay-player h4 { margin: 12px 0 6px; font-size: 13px; }
.replay-alarm-sofar { display: flex; flex-wrap: wrap; gap: 6px; }
.replay-chart { width: 100%; height: 300px; }
.replay-report {
  margin: 0; max-height: 420px; overflow: auto; padding: 10px 12px; font-size: 12px; line-height: 1.55;
  white-space: pre-wrap; overflow-wrap: anywhere; border: 1px solid var(--el-border-color-lighter); border-radius: 6px;
  background: var(--el-fill-color-lighter); color: var(--el-text-color-regular);
}
.replay-task-list { display: flex; flex-direction: column; gap: 6px; }
.replay-task { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; font-size: 13px; }
.replay-task-error { color: var(--el-color-danger); }
.replay-trigger-error { margin-top: 8px; }
@media (max-width: 960px) {
  .replay-layout { grid-template-columns: 1fr; }
  .replay-side { position: static; max-height: none; }
  .replay-list { max-height: 240px; }
}
</style>