<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Refresh } from '@element-plus/icons-vue'
import { alarmApi, areaApi, deviceApi } from '../api'
import { aiDiagnosisApi, type AiAlarmContextAnswer, type AiFaultDiagnosisReport } from '../api/aiDiagnosis'
import { actionTimingApi, type ActionOutcome, type ActionTimingSnapshot } from '../api/actionTiming'
import { errorMessage } from '../api/http'
import { incidentReplayApi, type IncidentManifest } from '../api/incidentReplay'
import { lineTaktApi, type LineTaktReport } from '../api/lineTakt'
import { projectQuery } from '../composables/routeQuery'
import { formatTime, levelLabel, levelType, alarmMessage, alarmTrendQuery } from '../utils'
import type { AlarmEvent, AlarmLevel, Area, Device } from '../types'
import { tr } from '../i18n'
import {
  formatMs,
  formatPercentValue,
  formatRatioPercent,
  formatSignedPercent,
  matchActionForAlarm,
  matchIncidentsForAlarm,
  matchStationForDevice,
  rankSignalChanges,
  summarizeSameFaults
} from './faultAnalysis'

type TagType = 'primary' | 'success' | 'info' | 'warning' | 'danger'

interface AnalysisRow {
  key: string
  label: string
  text?: string
  sub?: string
  muted?: boolean
  tags?: { label: string; type?: TagType }[]
  items?: string[]
  links?: { label: string; to: string }[]
  test: string
}

const DAY_MS = 24 * 3600_000
const HISTORY_DAYS = 30
const CONTEXT_WINDOW_MINUTES = 10

const route = useRoute()
const router = useRouter()

const devices = ref<Device[]>([])
const areas = ref<Area[]>([])
const alarms = ref<AlarmEvent[]>([])
const alarmsLoading = ref(false)
const alarmsError = ref('')
const selectedAlarmId = ref<number | null>(null)
const deviceFilter = ref<number | null>(null)
const keyword = ref('')

const context = ref<AiAlarmContextAnswer | null>(null)
const contextLoading = ref(false)
const contextError = ref('')
const aiReport = ref<AiFaultDiagnosisReport | null>(null)
const aiLoading = ref(false)
const aiError = ref('')
const snapshot = ref<ActionTimingSnapshot | null>(null)
const snapshotError = ref('')
const incidents = ref<IncidentManifest[]>([])
const incidentsError = ref('')
const takt = ref<LineTaktReport | null>(null)
const taktError = ref('')
const historyAlarms = ref<AlarmEvent[] | null>(null)
const historyLoading = ref(false)
const historyError = ref('')
const historyAnchorTs = ref(Date.now())

let disposed = false
let analysisSeq = 0
let supportLoaded = false
let historyRequested = false

const filteredAlarms = computed(() => {
  const text = keyword.value.trim().toLowerCase()
  return alarms.value.filter(a => {
    if (deviceFilter.value != null && a.deviceId !== deviceFilter.value) return false
    if (!text) return true
    const haystack = `${a.id} ${a.message} ${a.messageEn ?? ''} ${deviceName(a.deviceId)} ${a.tagId ?? ''}`.toLowerCase()
    return haystack.includes(text)
  })
})

const selectedAlarm = computed<AlarmEvent | null>(() => {
  const id = selectedAlarmId.value
  if (id == null) return null
  return alarms.value.find(a => a.id === id) ?? alarmFromContext(context.value)
})

const deviceNameMap = computed(() => new Map(devices.value.map(d => [d.id, d.name])))
const areaNameMap = computed(() => new Map(areas.value.map(a => [a.id, a.name])))

const alarmDeviceName = computed(() => {
  const alarm = selectedAlarm.value
  if (!alarm) return ''
  const fromContext = context.value?.devices.find(d => d.id === alarm.deviceId)?.name
  return fromContext || deviceName(alarm.deviceId) || tr('faultAnalysis.unknownDevice')
})

const alarmAreaName = computed(() => {
  const alarm = selectedAlarm.value
  if (!alarm) return ''
  const fromContext = context.value?.devices.find(d => d.id === alarm.deviceId)?.areaName
  if (fromContext) return fromContext
  const device = devices.value.find(d => d.id === alarm.deviceId)
  return device?.areaId != null ? areaNameMap.value.get(device.areaId) ?? '' : ''
})

const actionMatch = computed(() => {
  const alarm = selectedAlarm.value
  return alarm ? matchActionForAlarm(alarm, snapshot.value) : null
})

const signalChanges = computed(() => rankSignalChanges(context.value?.signals ?? []))

const sameFaults = computed(() => {
  const alarm = selectedAlarm.value
  if (!alarm || !historyAlarms.value) return null
  const to = historyAnchorTs.value
  return summarizeSameFaults(historyAlarms.value, alarm, to - HISTORY_DAYS * DAY_MS, to)
})

const matchedIncidents = computed(() => {
  const alarm = selectedAlarm.value
  return alarm ? matchIncidentsForAlarm(incidents.value, alarm) : []
})

const stationMatch = computed(() => matchStationForDevice(takt.value, selectedAlarm.value?.deviceId))

const outcomeLabel = (outcome: ActionOutcome): string => ({
  Normal: tr('faultAnalysis.outcomeNormal'),
  Warning: tr('faultAnalysis.outcomeWarning'),
  Timeout: tr('faultAnalysis.outcomeTimeout'),
  Aborted: tr('faultAnalysis.outcomeAborted')
})[outcome]

const outcomeType = (outcome: ActionOutcome): TagType =>
  outcome === 'Timeout' ? 'danger' : outcome === 'Warning' ? 'warning' : outcome === 'Aborted' ? 'info' : 'success'

const categoryLabel = (category: string): string => (({
  Motion: tr('faultAnalysis.categoryMotion'),
  Sensor: tr('faultAnalysis.categorySensor'),
  Wait: tr('faultAnalysis.categoryWait')
} as Record<string, string>)[category] ?? category)

const severityLabel = (severity: string): string => {
  if (severity === 'critical') return tr('faultAnalysis.severityCritical')
  if (severity === 'warning') return tr('faultAnalysis.severityWarning')
  if (severity === 'insufficient') return tr('faultAnalysis.severityInsufficient')
  return tr('faultAnalysis.severityInfo')
}
const severityType = (severity: string): TagType => {
  if (severity === 'critical') return 'danger'
  if (severity === 'warning') return 'warning'
  if (severity === 'insufficient') return 'info'
  return 'info'
}

const verdictLabel = computed(() => {
  const verdict = aiReport.value?.verdict
  if (verdict === 'answered') return tr('faultAnalysis.verdictAnswered')
  if (verdict === 'partial') return tr('faultAnalysis.verdictPartial')
  if (verdict === 'insufficient_data') return tr('faultAnalysis.verdictInsufficient')
  return verdict ?? ''
})
const verdictType = computed<TagType>(() => {
  const verdict = aiReport.value?.verdict
  if (verdict === 'answered') return 'success'
  if (verdict === 'partial') return 'warning'
  return 'info'
})

const triggerKindLabel = (kind: string): string => (({
  manual: tr('faultAnalysis.triggerManual'),
  alarm: tr('faultAnalysis.triggerAlarm'),
  downtime: tr('faultAnalysis.triggerDowntime')
} as Record<string, string>)[kind] ?? kind)

const confidenceLabel = (confidence: string): string => (({
  high: tr('faultAnalysis.confidenceHigh'),
  medium: tr('faultAnalysis.confidenceMedium'),
  low: tr('faultAnalysis.confidenceLow')
} as Record<string, string>)[confidence] ?? confidence)

const eventKindLabel = (kind: string): string => (({
  alarm_raised: tr('faultAnalysis.eventAlarmRaised'),
  alarm_acked: tr('faultAnalysis.eventAlarmAcked'),
  alarm_recovered: tr('faultAnalysis.eventAlarmRecovered'),
  related_alarm_raised: tr('faultAnalysis.eventRelatedAlarmRaised'),
  related_alarm_recovered: tr('faultAnalysis.eventRelatedAlarmRecovered'),
  quality_change: tr('faultAnalysis.eventQualityChange')
} as Record<string, string>)[kind] ?? kind)

const contextWindowText = computed(() => {
  const range = context.value?.timeRange
  if (!range) return ''
  return tr('faultAnalysis.contextWindow', [formatTime(range.from), formatTime(range.to), context.value?.answer.windowMinutes ?? CONTEXT_WINDOW_MINUTES])
})

function deviceName(id?: number | null): string {
  if (id == null) return ''
  return deviceNameMap.value.get(id) ?? `#${id}`
}

function alarmFromContext(value: AiAlarmContextAnswer | null): AlarmEvent | null {
  const item = value?.answer?.alarm
  if (!item) return null
  return {
    id: item.id,
    tagId: item.tagId ?? null,
    deviceId: item.deviceId ?? null,
    ruleId: item.ruleId ?? null,
    level: item.level as AlarmLevel,
    value: item.value,
    startTs: item.startTs,
    endTs: item.endTs ?? null,
    ackUser: item.ackUser ?? null,
    ackTs: item.ackTs ?? null,
    message: item.message,
    simulated: item.simulated,
    shelved: item.shelved,
    suppressed: item.suppressed
  }
}

function signalValue(signal: { unit?: string | null }, value?: number | null): string {
  if (value == null || !Number.isFinite(value)) return '—'
  const text = Number.isInteger(value) ? String(value) : value.toFixed(2)
  return signal.unit ? `${text} ${signal.unit}` : text
}

function signalChangeText(change: (typeof signalChanges.value)[number]): string {
  const s = change.signal
  const first = signalValue(s, s.firstValue)
  const last = signalValue(s, s.lastValue)
  if (s.firstValue != null && s.lastValue != null && s.firstValue !== 0) {
    return tr('faultAnalysis.signalChange', [s.name, first, last, formatSignedPercent(change.changePct)])
  }
  return tr('faultAnalysis.signalLatest', [s.name, last])
}

const analysisRows = computed<AnalysisRow[]>(() => {
  const alarm = selectedAlarm.value
  if (!alarm) return []
  const rows: AnalysisRow[] = []
  const match = actionMatch.value
  const stats = match?.stats ?? null
  const record = match?.record ?? null
  const anomaly = match?.anomaly ?? null
  const station = stationMatch.value

  rows.push({
    key: 'station',
    label: tr('faultAnalysis.itemStation'),
    text: alarmAreaName.value ? tr('faultAnalysis.stationWithArea', [alarmDeviceName.value, alarmAreaName.value]) : alarmDeviceName.value,
    sub: station ? tr('faultAnalysis.stationTakt', [station.station.name, station.isConstraint ? tr('faultAnalysis.stationIsBottleneck') : tr('faultAnalysis.stationNormal')]) : '',
    test: 'fault-row-station'
  })

  if (match) {
    rows.push({
      key: 'action',
      label: tr('faultAnalysis.itemAction'),
      text: match.definition.name,
      sub: tr('faultAnalysis.actionMeta', [categoryLabel(match.definition.category), match.definition.sequence]),
      tags: anomaly ? [{ label: anomaly.title, type: severityType(anomaly.severity) }] : [],
      test: 'fault-row-action'
    })
    rows.push({
      key: 'normal',
      label: tr('faultAnalysis.itemNormalMs'),
      text: formatMs(match.normalMs),
      sub: stats ? tr('faultAnalysis.normalSub', [formatMs(stats.p50Ms), formatMs(stats.p95Ms)]) : '',
      test: 'fault-row-normal'
    })
    rows.push({
      key: 'current',
      label: tr('faultAnalysis.itemCurrentMs'),
      text: formatMs(match.currentMs),
      tags: record ? [{ label: outcomeLabel(record.outcome), type: outcomeType(record.outcome) }] : [],
      sub: record && match.normalMs > 0
        ? tr('faultAnalysis.currentDeviation', [formatRatioPercent(record.durationMs / match.normalMs - 1)])
        : anomaly ? anomaly.detail : '',
      test: 'fault-row-current'
    })
    const trend = stats?.trend
    rows.push({
      key: 'recent',
      label: tr('faultAnalysis.itemRecentChange'),
      text: !trend
        ? tr('faultAnalysis.noTrend')
        : trend.degrading
          ? tr('faultAnalysis.trendDegrading', [formatSignedPercent(trend.slopePctPer100OfStandard), formatMs(Math.abs(trend.slopeMsPer100))])
          : tr('faultAnalysis.trendStable', [formatSignedPercent(trend.slopePctPer100OfStandard)]),
      sub: trend?.note ?? '',
      muted: !trend,
      tags: trend?.degrading ? [{ label: tr('faultAnalysis.trendDegradingTag'), type: 'warning' }] : [],
      test: 'fault-row-recent'
    })
  } else {
    rows.push({ key: 'action', label: tr('faultAnalysis.itemAction'), text: tr('faultAnalysis.noActionMatch'), muted: true, test: 'fault-row-action' })
    rows.push({ key: 'normal', label: tr('faultAnalysis.itemNormalMs'), text: '—', muted: true, test: 'fault-row-normal' })
    rows.push({ key: 'current', label: tr('faultAnalysis.itemCurrentMs'), text: '—', muted: true, test: 'fault-row-current' })
    rows.push({ key: 'recent', label: tr('faultAnalysis.itemRecentChange'), text: '—', muted: true, test: 'fault-row-recent' })
  }

  const changes = signalChanges.value.slice(0, 3)
  rows.push({
    key: 'signals',
    label: tr('faultAnalysis.itemSignals'),
    items: changes.length ? changes.map(signalChangeText) : undefined,
    text: changes.length ? undefined : tr('faultAnalysis.noSignals'),
    muted: !changes.length,
    test: 'fault-row-signals'
  })

  if (historyLoading.value && historyAlarms.value == null) {
    rows.push({ key: 'sameFaults', label: tr('faultAnalysis.itemSameFaults'), text: tr('faultAnalysis.sameFaultsLoading'), muted: true, test: 'fault-row-same' })
  } else if (historyError.value && historyAlarms.value == null) {
    rows.push({ key: 'sameFaults', label: tr('faultAnalysis.itemSameFaults'), text: tr('faultAnalysis.sameFaultsUnavailable'), muted: true, test: 'fault-row-same' })
  } else if (sameFaults.value) {
    rows.push({
      key: 'sameFaults',
      label: tr('faultAnalysis.itemSameFaults'),
      text: sameFaults.value.count > 0
        ? tr('faultAnalysis.sameFaultsCount', [sameFaults.value.count, HISTORY_DAYS])
        : tr('faultAnalysis.sameFaultsNone', [HISTORY_DAYS]),
      sub: sameFaults.value.lastTs ? tr('faultAnalysis.sameFaultsLatest', [formatTime(sameFaults.value.lastTs)]) : '',
      test: 'fault-row-same'
    })
  } else {
    rows.push({ key: 'sameFaults', label: tr('faultAnalysis.itemSameFaults'), text: '—', muted: true, test: 'fault-row-same' })
  }

  const checks: string[] = []
  for (const candidate of context.value?.checkCandidates ?? []) {
    if (candidate.topic && !checks.includes(candidate.topic)) checks.push(candidate.topic)
  }
  for (const step of aiReport.value?.checkSteps ?? []) {
    if (step.action && !checks.includes(step.action)) checks.push(step.action)
  }
  const ruleAction = context.value?.answer.alarm.action?.trim()
  if (!checks.length && ruleAction) checks.push(ruleAction)
  rows.push({
    key: 'checks',
    label: tr('faultAnalysis.itemChecks'),
    items: checks.slice(0, 4),
    text: checks.length ? undefined : tr('faultAnalysis.noChecks'),
    muted: !checks.length,
    test: 'fault-row-checks'
  })

  const links: { label: string; to: string }[] = []
  if (alarm.tagId) {
    const target = alarmTrendQuery({ tagId: alarm.tagId, startTs: alarm.startTs, endTs: alarm.endTs })
    const params = new URLSearchParams(target.query).toString()
    links.push({ label: tr('faultAnalysis.evidenceTrend'), to: `${target.path}?${params}` })
  }
  links.push({
    label: tr('faultAnalysis.evidenceTiming'),
    to: match ? `/action-timing?actionId=${encodeURIComponent(match.definition.id)}` : '/action-timing'
  })
  links.push({
    label: tr('faultAnalysis.evidenceReplay'),
    to: matchedIncidents.value.length ? `/incident-replay?id=${encodeURIComponent(matchedIncidents.value[0].manifest.id)}` : '/incident-replay'
  })
  links.push({ label: tr('faultAnalysis.evidenceTakt'), to: '/line-takt' })
  rows.push({ key: 'evidence', label: tr('faultAnalysis.itemEvidence'), links, test: 'fault-row-evidence' })

  return rows
})

async function loadCatalog(): Promise<void> {
  const [deviceResult, areaResult] = await Promise.allSettled([deviceApi.list(), areaApi.list()])
  if (disposed) return
  if (deviceResult.status === 'fulfilled') devices.value = deviceResult.value
  if (areaResult.status === 'fulfilled') areas.value = areaResult.value
}

async function loadAlarms(): Promise<void> {
  if (disposed || alarmsLoading.value) return
  alarmsLoading.value = true
  alarmsError.value = ''
  try {
    const [live, recent] = await Promise.all([
      alarmApi.query({ activeOnly: true, limit: 200, priorityFirst: true }),
      alarmApi.query({ limit: 200, priorityFirst: true })
    ])
    if (disposed) return
    const merged = new Map<number, AlarmEvent>()
    for (const item of [...live, ...recent]) if (!merged.has(item.id)) merged.set(item.id, item)
    alarms.value = [...merged.values()].sort((a, b) => {
      const aActive = a.endTs == null
      const bActive = b.endTs == null
      if (aActive !== bActive) return aActive ? -1 : 1
      return b.startTs - a.startTs
    })
  } catch (error) {
    if (!disposed) alarmsError.value = errorMessage(error, tr('faultAnalysis.alarmsLoadFailed'))
  } finally {
    if (!disposed) alarmsLoading.value = false
  }
}

async function loadHistory(): Promise<void> {
  if (historyRequested || historyLoading.value) return
  historyRequested = true
  historyLoading.value = true
  historyError.value = ''
  try {
    const to = Date.now()
    const items = await alarmApi.query({ from: to - HISTORY_DAYS * DAY_MS, to, limit: 5000 })
    if (disposed) return
    historyAnchorTs.value = to
    historyAlarms.value = items
  } catch (error) {
    if (!disposed) historyError.value = errorMessage(error, tr('faultAnalysis.historyLoadFailed'))
  } finally {
    if (!disposed) historyLoading.value = false
  }
}

async function loadSupport(force = false): Promise<void> {
  if (disposed) return
  if (supportLoaded && !force) return
  supportLoaded = true
  if (force || !snapshot.value) snapshotError.value = ''
  if (force || !incidents.value.length) incidentsError.value = ''
  if (force || !takt.value) taktError.value = ''
  const [snapshotResult, incidentResult, taktResult] = await Promise.allSettled([
    actionTimingApi.snapshot(),
    incidentReplayApi.list(),
    lineTaktApi.report()
  ])
  if (disposed) return
  if (snapshotResult.status === 'fulfilled') snapshot.value = snapshotResult.value
  else snapshotError.value = errorMessage(snapshotResult.reason, tr('faultAnalysis.timingLoadFailed'))
  if (incidentResult.status === 'fulfilled') incidents.value = incidentResult.value
  else incidentsError.value = errorMessage(incidentResult.reason, tr('faultAnalysis.incidentsLoadFailed'))
  if (taktResult.status === 'fulfilled') takt.value = taktResult.value
  else taktError.value = errorMessage(taktResult.reason, tr('faultAnalysis.taktError'))
}

async function loadAnalysis(): Promise<void> {
  const id = selectedAlarmId.value
  const seq = ++analysisSeq
  if (id == null) {
    context.value = null
    aiReport.value = null
    contextError.value = ''
    aiError.value = ''
    return
  }
  contextLoading.value = true
  contextError.value = ''
  aiLoading.value = true
  aiError.value = ''
  aiReport.value = null
  context.value = null

  const supportTask = loadSupport(true)
  const historyTask = loadHistory()
  try {
    const answer = await aiDiagnosisApi.alarmContext(id, CONTEXT_WINDOW_MINUTES)
    if (!disposed && seq === analysisSeq) context.value = answer
  } catch (error) {
    if (!disposed && seq === analysisSeq) contextError.value = errorMessage(error, tr('faultAnalysis.contextLoadFailed'))
  } finally {
    if (!disposed && seq === analysisSeq) contextLoading.value = false
  }
  if (disposed || seq !== analysisSeq) return

  const primary = context.value?.answer.alarm
  const deviceId = primary?.deviceId ?? selectedAlarm.value?.deviceId ?? null
  const ctxDevice = context.value?.devices.find(d => d.id === deviceId)
    ?? context.value?.devices.find(d => d.areaId != null)
    ?? context.value?.devices[0]
  const areaId = ctxDevice?.areaId ?? (deviceId != null ? devices.value.find(d => d.id === deviceId)?.areaId ?? null : null)
  if (deviceId == null || areaId == null) {
    aiLoading.value = false
    aiError.value = ''
    await Promise.allSettled([supportTask, historyTask])
    return
  }
  try {
    const report = await aiDiagnosisApi.alarmDiagnosis({ deviceId, areaId, top: 5 })
    if (disposed || seq !== analysisSeq) return
    aiReport.value = report
  } catch (error) {
    if (disposed || seq !== analysisSeq) return
    aiError.value = errorMessage(error, tr('faultAnalysis.aiErrorShort'))
  } finally {
    if (!disposed && seq === analysisSeq) aiLoading.value = false
  }
  await Promise.allSettled([supportTask, historyTask])
}

function selectAlarm(id: number): void {
  if (selectedAlarmId.value === id) return
  selectedAlarmId.value = id
  void router.replace({ query: projectQuery(route.query, { alarmId: id }) })
}

function refreshCurrent(): void {
  void loadAlarms()
  if (historyError.value) {
    historyRequested = false
    historyError.value = ''
  }
  void loadAnalysis()
}

function formatSource(source: { name: string; recordCount: number }): string {
  return tr('faultAnalysis.aiSourceItem', [source.name, source.recordCount])
}

const routeAlarmId = computed(() => {
  const value = Number(route.query.alarmId)
  return Number.isFinite(value) && value > 0 ? value : null
})

watch(routeAlarmId, value => {
  if (value != null && value !== selectedAlarmId.value) selectedAlarmId.value = value
})

watch(selectedAlarmId, (id, previous) => {
  if (id != null && id !== previous) {
    void loadAnalysis()
  } else if (id == null) {
    analysisSeq++
    context.value = null
    aiReport.value = null
    contextError.value = ''
    aiError.value = ''
    contextLoading.value = false
    aiLoading.value = false
  }
})

onMounted(async () => {
  const deviceParam = Number(route.query.deviceId)
  if (Number.isFinite(deviceParam) && deviceParam > 0) deviceFilter.value = deviceParam
  selectedAlarmId.value = routeAlarmId.value
  await Promise.all([loadCatalog(), loadAlarms()])
  if (disposed) return
  if (selectedAlarmId.value == null && alarms.value.length) {
    const preferred = alarms.value.find(a => deviceFilter.value == null || a.deviceId === deviceFilter.value)
    if (preferred) {
      selectedAlarmId.value = preferred.id
      void router.replace({ query: projectQuery(route.query, { alarmId: preferred.id }) })
    }
  }
})

onBeforeUnmount(() => {
  disposed = true
  analysisSeq++
})
</script>

<template>
  <div class="page fault-page">
    <div class="toolbar fault-toolbar">
      <div class="fault-heading">
        <h2>{{ $t('faultAnalysis.title') }}</h2>
        <span class="tiny muted">{{ $t('faultAnalysis.subtitle') }}</span>
      </div>
      <span class="spacer" />
      <el-button size="small" :icon="Refresh" :loading="alarmsLoading || contextLoading" data-test="fault-refresh" @click="refreshCurrent">
        {{ $t('faultAnalysis.refresh') }}
      </el-button>
    </div>

    <div class="fault-layout">
      <aside class="panel fault-side" :aria-label="$t('faultAnalysis.alarmList')">
        <div class="toolbar fault-side-head">
          <h3>{{ $t('faultAnalysis.alarmList') }}</h3>
          <el-tag size="small" effect="plain">{{ filteredAlarms.length }}</el-tag>
          <span class="spacer" />
          <router-link class="tiny" to="/alarms">{{ $t('faultAnalysis.backToAlarms') }}</router-link>
        </div>
        <div class="fault-filters">
          <el-select
            v-model="deviceFilter" clearable filterable size="small"
            :aria-label="$t('faultAnalysis.deviceFilter')" :placeholder="$t('faultAnalysis.allDevices')"
            data-test="fault-device-filter"
          >
            <el-option v-for="d in devices" :key="d.id" :label="d.name" :value="d.id" />
          </el-select>
          <el-input
            v-model="keyword" clearable size="small"
            :aria-label="$t('faultAnalysis.alarmSearch')" :placeholder="$t('faultAnalysis.alarmSearch')"
            data-test="fault-alarm-search"
          />
        </div>
        <el-alert v-if="alarmsError" :title="alarmsError" type="error" :closable="false" show-icon data-test="fault-alarms-error" />
        <p v-if="alarmsLoading && !alarms.length" class="tiny muted fault-placeholder">{{ $t('faultAnalysis.loadingAlarms') }}</p>
        <p v-else-if="!filteredAlarms.length" class="tiny muted fault-placeholder" data-test="fault-alarms-empty">{{ $t('faultAnalysis.noAlarms') }}</p>
        <div v-else class="fault-alarm-list" role="list">
          <button
            v-for="a in filteredAlarms" :key="a.id" type="button" role="listitem"
            class="fault-alarm-item" :class="{ 'is-active': a.id === selectedAlarmId }"
            :data-test="`fault-alarm-${a.id}`" @click="selectAlarm(a.id)"
          >
            <span class="fault-alarm-top">
              <el-tag size="small" :type="levelType(a.level)">{{ levelLabel(a.level) }}</el-tag>
              <span v-if="!a.endTs" class="fault-active-dot" :title="$t('faultAnalysis.ongoing')" />
              <span class="tiny muted">{{ formatTime(a.startTs) }}</span>
            </span>
            <span class="fault-alarm-msg">{{ alarmMessage(a) }}</span>
            <span class="tiny muted">{{ a.deviceId != null ? deviceName(a.deviceId) : $t('faultAnalysis.unknownDevice') }}</span>
          </button>
        </div>
      </aside>

      <section class="fault-main" :aria-label="$t('faultAnalysis.analysisTitle')">
        <div v-if="!selectedAlarm" class="panel fault-empty">
          <h3>{{ $t('faultAnalysis.selectAlarmTitle') }}</h3>
          <p class="tiny muted">{{ $t('faultAnalysis.selectAlarmHint') }}</p>
          <div class="fault-quick-links">
            <router-link to="/equipment-health">{{ $t('equipmentHealth.title') }}</router-link>
            <router-link to="/action-timing">{{ $t('actionTiming.title') }}</router-link>
            <router-link to="/incident-replay">{{ $t('incidentReplay.title') }}</router-link>
            <router-link to="/line-takt">{{ $t('lineTakt.title') }}</router-link>
          </div>
        </div>

        <template v-else>
          <div class="panel fault-alarm-head" data-test="fault-alarm-head">
            <div class="toolbar fault-alarm-title">
              <el-tag :type="levelType(selectedAlarm.level)" effect="dark">{{ levelLabel(selectedAlarm.level) }}</el-tag>
              <h3>{{ alarmMessage(selectedAlarm) }}</h3>
              <el-tag v-if="selectedAlarm.simulated" size="small" type="warning" effect="plain">{{ $t('faultAnalysis.simulated') }}</el-tag>
              <span class="spacer" />
              <el-button size="small" :loading="contextLoading || aiLoading" data-test="fault-refresh-analysis" @click="refreshCurrent">
                {{ $t('faultAnalysis.refreshAnalysis') }}
              </el-button>
            </div>
            <div class="tiny muted fault-alarm-meta">
              <span>#{{ selectedAlarm.id }}</span>
              <span>{{ formatTime(selectedAlarm.startTs) }} → {{ selectedAlarm.endTs ? formatTime(selectedAlarm.endTs) : $t('faultAnalysis.ongoing') }}</span>
              <span v-if="selectedAlarm.ackTs">{{ $t('faultAnalysis.ackedBy', [selectedAlarm.ackUser || '', formatTime(selectedAlarm.ackTs)]) }}</span>
              <span v-else>{{ $t('faultAnalysis.unacked') }}</span>
              <span>{{ alarmDeviceName }}</span>
            </div>
            <el-alert
              v-if="contextError" :title="$t('faultAnalysis.contextError', [contextError])"
              type="warning" :closable="false" show-icon data-test="fault-context-error"
            />
            <p v-if="context?.answer.summary" class="fault-summary" data-test="fault-summary">{{ context.answer.summary }}</p>
            <p v-else-if="contextLoading" class="tiny muted">{{ $t('faultAnalysis.loadingContext') }}</p>
          </div>

          <div class="panel" data-test="fault-analysis-panel">
            <div class="toolbar">
              <h3>{{ $t('faultAnalysis.analysisTitle') }}</h3>
              <span class="spacer" />
              <span class="tiny muted">{{ $t('faultAnalysis.readOnlyHint') }}</span>
            </div>
            <el-table :data="analysisRows" size="small" border class="fault-analysis-table" data-test="fault-analysis-table">
              <el-table-column :label="$t('faultAnalysis.colItem')" width="150">
                <template #default="{ row }"><span class="fault-row-label">{{ row.label }}</span></template>
              </el-table-column>
              <el-table-column :label="$t('faultAnalysis.colResult')">
                <template #default="{ row }">
                  <div :data-test="row.test" class="fault-row-value" :class="{ 'is-muted': row.muted }">
                    <span v-if="row.text">{{ row.text }}</span>
                    <span v-if="row.tags?.length" class="fault-row-tags">
                      <el-tag v-for="(tag, index) in row.tags" :key="index" size="small" :type="tag.type" effect="plain">{{ tag.label }}</el-tag>
                    </span>
                    <ul v-if="row.items?.length" class="fault-row-items">
                      <li v-for="(item, index) in row.items" :key="index">{{ item }}</li>
                    </ul>
                    <span v-if="row.links?.length" class="fault-row-links">
                      <router-link v-for="link in row.links" :key="link.to" :to="link.to">{{ link.label }}</router-link>
                    </span>
                    <div v-if="row.sub" class="tiny muted fault-row-sub">{{ row.sub }}</div>
                  </div>
                </template>
              </el-table-column>
            </el-table>
            <p v-if="snapshotError || incidentsError" class="tiny fault-support-warning" data-test="fault-support-warning">
              {{ $t('faultAnalysis.supportDegraded', [snapshotError || incidentsError]) }}
            </p>
          </div>

          <div class="panel" data-test="fault-ai-panel">
            <div class="toolbar">
              <h3>{{ $t('faultAnalysis.sectionAi') }}</h3>
              <el-tag v-if="aiReport" size="small" :type="verdictType" data-test="fault-ai-verdict">{{ verdictLabel }}</el-tag>
              <span class="spacer" />
              <span class="tiny muted">{{ $t('faultAnalysis.sectionAiSubtitle') }}</span>
            </div>
            <p v-if="aiLoading" class="tiny muted">{{ $t('faultAnalysis.loadingAi') }}</p>
            <el-alert v-else-if="aiError" :title="$t('faultAnalysis.aiError', [aiError])" type="warning" :closable="false" show-icon data-test="fault-ai-error" />
            <template v-else-if="aiReport">
              <p class="fault-ai-summary" data-test="fault-ai-summary">{{ aiReport.summary }}</p>
              <div class="fault-ai-grid">
                <div>
                  <h4>{{ $t('faultAnalysis.aiFindings') }}</h4>
                  <ul v-if="aiReport.findings.length" class="fault-list">
                    <li v-for="finding in aiReport.findings" :key="finding.code">
                      <el-tag size="small" :type="severityType(finding.severity)">{{ severityLabel(finding.severity) }}</el-tag>
                      <strong>{{ finding.title }}</strong>
                      <div class="tiny muted">{{ finding.detail }}</div>
                    </li>
                  </ul>
                  <p v-else class="tiny muted">{{ $t('faultCommon.noData') }}</p>
                </div>
                <div>
                  <h4>{{ $t('faultAnalysis.aiCauses') }}</h4>
                  <ol v-if="aiReport.possibleCauses.length" class="fault-list">
                    <li v-for="cause in aiReport.possibleCauses" :key="cause.rank">
                      <strong>{{ cause.cause }}</strong>
                      <el-tag size="small" type="info" effect="plain">{{ $t('faultAnalysis.aiConfidence', [confidenceLabel(cause.confidence)]) }}</el-tag>
                      <div class="tiny muted">{{ cause.basis }}</div>
                      <div v-if="cause.caveat" class="tiny">{{ cause.caveat }}</div>
                    </li>
                  </ol>
                  <p v-else class="tiny muted">{{ $t('faultCommon.noData') }}</p>
                </div>
                <div>
                  <h4>{{ $t('faultAnalysis.aiCheckSteps') }}</h4>
                  <ol v-if="aiReport.checkSteps.length" class="fault-list">
                    <li v-for="step in aiReport.checkSteps" :key="step.order">
                      {{ step.action }}
                      <div class="tiny muted">{{ step.purpose }}</div>
                    </li>
                  </ol>
                  <p v-else class="tiny muted">{{ $t('faultCommon.noData') }}</p>
                </div>
                <div>
                  <h4>{{ $t('faultAnalysis.aiConfirmations') }}</h4>
                  <ul v-if="aiReport.confirmations.length" class="fault-list">
                    <li v-for="(confirmation, index) in aiReport.confirmations" :key="index">
                      {{ confirmation.item }}
                      <div class="tiny muted">{{ confirmation.reason }}</div>
                    </li>
                  </ul>
                  <p v-else class="tiny muted">{{ $t('faultCommon.noData') }}</p>
                  <template v-if="aiReport.historicalCases?.length">
                    <h4>{{ $t('faultAnalysis.aiHistorical') }}</h4>
                    <ul class="fault-list" data-test="fault-ai-historical">
                      <li v-for="item in aiReport.historicalCases" :key="item.caseId">
                        <strong>{{ item.actualRootCause }}</strong>
                        <div>{{ $t('faultAnalysis.aiRepairSolution', [item.solution]) }}</div>
                        <div class="tiny muted">
                          {{ formatTime(item.recordedTs) }} · {{ $t('faultAnalysis.aiRepairMinutes', [item.repairMinutes]) }}
                        </div>
                      </li>
                    </ul>
                  </template>
                </div>
              </div>
              <div v-if="aiReport.gaps.length" class="fault-gaps" data-test="fault-ai-gaps">
                <h4>{{ $t('faultAnalysis.aiGaps') }}</h4>
                <ul class="fault-list">
                  <li v-for="(gap, index) in aiReport.gaps" :key="index" class="tiny">{{ gap.detail }}</li>
                </ul>
              </div>
              <p v-if="aiReport.dataSources.length" class="tiny muted fault-sources">
                {{ $t('faultAnalysis.aiDataSources') }}: {{ aiReport.dataSources.map(formatSource).join(' · ') }}
              </p>
            </template>
            <p v-else class="tiny muted">{{ $t('faultAnalysis.aiNoData') }}</p>
          </div>

          <div class="panel fault-context-panel" data-test="fault-context-panel">
            <div class="toolbar">
              <h3>{{ $t('faultAnalysis.sectionContext') }}</h3>
              <span class="spacer" />
              <span class="tiny muted">{{ contextWindowText }}</span>
            </div>
            <p v-if="contextLoading" class="tiny muted">{{ $t('faultAnalysis.loadingContext') }}</p>
            <template v-else-if="context">
              <div v-if="context.signals.length" class="fault-signal-grid">
                <div v-for="signal in context.signals" :key="signal.tagId" class="fault-signal-card" data-test="fault-signal">
                  <div class="fault-signal-name">
                    <strong>{{ signal.name }}</strong>
                    <el-tag v-if="signal.isPrimary" size="small" effect="plain">{{ $t('faultAnalysis.primarySignal') }}</el-tag>
                  </div>
                  <div class="fault-signal-value">{{ signalValue(signal, signal.lastValue) }}</div>
                  <div class="tiny muted">
                    {{ $t('faultAnalysis.signalRange', [signalValue(signal, signal.min), signalValue(signal, signal.max), signal.samples]) }}
                    <template v-if="signal.firstValue != null && signal.lastValue != null && signal.firstValue !== 0">
                      · {{ $t('faultAnalysis.signalWindowChange', [formatSignedPercent(((signal.lastValue - signal.firstValue) / Math.abs(signal.firstValue)) * 100)]) }}
                    </template>
                  </div>
                </div>
              </div>
              <p v-else class="tiny muted">{{ $t('faultAnalysis.noSignals') }}</p>

              <h4 v-if="context.verifiedSequence.length">{{ $t('faultAnalysis.contextSequence') }}</h4>
              <el-table v-if="context.verifiedSequence.length" :data="context.verifiedSequence" size="small" max-height="260" data-test="fault-sequence-table">
                <el-table-column :label="$t('faultAnalysis.time')" width="165">
                  <template #default="{ row }">{{ formatTime(row.ts) }}</template>
                </el-table-column>
                <el-table-column :label="$t('faultAnalysis.kind')" width="130">
                  <template #default="{ row }">{{ eventKindLabel(row.kind) }}</template>
                </el-table-column>
                <el-table-column :label="$t('faultAnalysis.eventTitle')" min-width="180" prop="title" show-overflow-tooltip />
                <el-table-column :label="$t('faultAnalysis.eventDetail')" min-width="220" prop="detail" show-overflow-tooltip />
              </el-table>

              <h4 v-if="context.relatedAlarms.length">{{ $t('faultAnalysis.contextRelatedAlarms') }}</h4>
              <el-table v-if="context.relatedAlarms.length" :data="context.relatedAlarms" size="small" max-height="220" data-test="fault-related-alarms">
                <el-table-column :label="$t('faultAnalysis.time')" width="165">
                  <template #default="{ row }">{{ formatTime(row.startTs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('faultAnalysis.level')" width="86">
                  <template #default="{ row }"><el-tag size="small" :type="levelType(row.level)">{{ levelLabel(row.level) }}</el-tag></template>
                </el-table-column>
                <el-table-column :label="$t('faultAnalysis.alarmMessage')" min-width="220" prop="message" show-overflow-tooltip />
                <el-table-column :label="$t('faultAnalysis.device')" min-width="140" prop="deviceName" show-overflow-tooltip />
              </el-table>

              <template v-if="context.checkCandidates.length">
                <h4>{{ $t('faultAnalysis.contextChecks') }}</h4>
                <ul class="fault-list" data-test="fault-check-candidates">
                  <li v-for="(candidate, index) in context.checkCandidates" :key="index">
                    <strong>{{ candidate.topic }}</strong>
                    <div class="tiny muted">{{ candidate.reason }}（{{ candidate.basis }}）</div>
                  </li>
                </ul>
              </template>

              <template v-if="context.gaps.length">
                <h4>{{ $t('faultAnalysis.aiGaps') }}</h4>
                <ul class="fault-list">
                  <li v-for="(gap, index) in context.gaps" :key="index" class="tiny">{{ gap.detail }}</li>
                </ul>
              </template>
            </template>
            <p v-else-if="!contextError" class="tiny muted">{{ $t('faultAnalysis.contextEmpty') }}</p>
          </div>

          <div class="fault-two-col">
            <div class="panel" data-test="fault-incidents-panel">
              <div class="toolbar">
                <h3>{{ $t('faultAnalysis.sectionIncidents') }}</h3>
                <span class="spacer" />
                <router-link class="tiny" to="/incident-replay">{{ $t('faultAnalysis.linkIncidentReplay') }}</router-link>
              </div>
              <p v-if="!matchedIncidents.length" class="tiny muted" data-test="fault-incidents-empty">{{ $t('faultAnalysis.incidentsEmpty') }}</p>
              <ul v-else class="fault-incident-list">
                <li v-for="item in matchedIncidents" :key="item.manifest.id" data-test="fault-incident-item">
                  <div class="fault-incident-top">
                    <strong>{{ item.manifest.trigger.reason }}</strong>
                    <el-tag size="small" :type="item.manifest.trigger.kind === 'alarm' ? 'danger' : 'info'" effect="plain">
                      {{ triggerKindLabel(item.manifest.trigger.kind) }}
                    </el-tag>
                  </div>
                  <div class="tiny muted">
                    {{ $t('faultAnalysis.incidentMeta', [item.manifest.id, formatTime(item.manifest.trigger.triggerTs), item.manifest.sampleCount]) }}
                  </div>
                  <router-link :to="{ path: '/incident-replay', query: { id: item.manifest.id } }">{{ $t('faultAnalysis.incidentsGo') }}</router-link>
                </li>
              </ul>
            </div>

            <div class="panel" data-test="fault-takt-panel">
              <div class="toolbar">
                <h3>{{ $t('faultAnalysis.sectionTakt') }}</h3>
                <span class="spacer" />
                <router-link class="tiny" to="/line-takt">{{ $t('faultAnalysis.taktView') }}</router-link>
              </div>
              <el-alert v-if="taktError" :title="taktError" type="info" :closable="false" show-icon data-test="fault-takt-error" />
              <p v-else-if="!stationMatch" class="tiny muted" data-test="fault-takt-empty">{{ $t('faultAnalysis.taktNoStation') }}</p>
              <div v-else class="fault-takt-body" data-test="fault-takt-body">
                <div class="fault-takt-head">
                  <strong>{{ stationMatch.station.name }}</strong>
                  <el-tag v-if="stationMatch.isConstraint" size="small" type="danger">{{ $t('faultAnalysis.taktBottleneck') }}</el-tag>
                </div>
                <div class="tiny muted">
                  {{ $t('faultAnalysis.taktStandard', [formatMs(stationMatch.station.standardCycleMs)]) }}
                  <template v-if="stationMatch.stats">
                    · {{ $t('faultAnalysis.taktMean', [formatMs(stationMatch.stats.meanCycleMs)]) }}
                    · {{ $t('faultAnalysis.taktP95', [formatMs(stationMatch.stats.p95CycleMs)]) }}
                    · {{ $t('faultAnalysis.taktUtilization', [formatPercentValue(stationMatch.stats.utilization)]) }}
                  </template>
                </div>
              </div>
            </div>
          </div>
        </template>
      </section>
    </div>
  </div>
</template>

<style scoped>
.fault-page { display: flex; flex-direction: column; gap: 12px; }
.fault-toolbar { flex-wrap: wrap; gap: 10px; align-items: center; }
.fault-heading { display: flex; flex-direction: column; gap: 2px; }
.fault-heading h2 { margin: 0; font-size: 18px; }
.fault-layout { display: grid; grid-template-columns: minmax(260px, 320px) minmax(0, 1fr); gap: 12px; align-items: start; }
.fault-side { display: flex; flex-direction: column; gap: 8px; position: sticky; top: 8px; max-height: calc(100vh - 120px); }
.fault-side-head { margin-bottom: 0; }
.fault-filters { display: flex; flex-direction: column; gap: 6px; }
.fault-placeholder { padding: 10px 2px; }
.fault-alarm-list { display: flex; flex-direction: column; gap: 6px; overflow: auto; padding-right: 2px; }
.fault-alarm-item {
  display: flex; flex-direction: column; gap: 3px; width: 100%; padding: 8px 10px; text-align: left;
  border: 1px solid var(--el-border-color-light); border-radius: 6px; background: var(--el-bg-color); color: inherit; cursor: pointer;
}
.fault-alarm-item:hover { border-color: var(--el-color-primary-light-5); }
.fault-alarm-item.is-active { border-color: var(--el-color-primary); background: var(--el-color-primary-light-9); }
.fault-alarm-top { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.fault-alarm-msg { font-size: 13px; line-height: 1.35; overflow-wrap: anywhere; }
.fault-active-dot { width: 7px; height: 7px; border-radius: 50%; background: var(--el-color-danger); display: inline-block; }
.fault-main { display: flex; flex-direction: column; gap: 12px; min-width: 0; }
.fault-empty { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
.fault-quick-links { display: flex; flex-wrap: wrap; gap: 12px; font-size: 13px; }
.fault-alarm-head { display: flex; flex-direction: column; gap: 6px; }
.fault-alarm-title { margin-bottom: 0; flex-wrap: wrap; }
.fault-alarm-title h3 { margin: 0; font-size: 16px; }
.fault-alarm-meta { display: flex; flex-wrap: wrap; gap: 4px 14px; }
.fault-summary { margin: 4px 0 0; font-size: 13px; line-height: 1.55; }
.fault-analysis-table :deep(.cell) { white-space: normal; overflow-wrap: anywhere; }
.fault-row-label { font-weight: 600; }
.fault-row-value { display: flex; flex-direction: column; gap: 3px; align-items: flex-start; }
.fault-row-value.is-muted { color: var(--el-text-color-secondary); }
.fault-row-tags { display: inline-flex; flex-wrap: wrap; gap: 4px; }
.fault-row-items { margin: 0; padding-left: 18px; }
.fault-row-links { display: inline-flex; flex-wrap: wrap; gap: 10px; }
.fault-row-sub { line-height: 1.4; }
.fault-support-warning { margin: 6px 0 0; color: var(--el-color-warning-dark-2); }
.fault-ai-summary { margin: 0 0 10px; font-size: 13px; line-height: 1.55; }
.fault-ai-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(280px, 1fr)); gap: 12px; }
.fault-ai-grid h4, .fault-context-panel h4, .fault-main h4 { margin: 10px 0 6px; font-size: 13px; }
.fault-list { margin: 0; padding-left: 18px; display: flex; flex-direction: column; gap: 6px; font-size: 13px; line-height: 1.5; }
.fault-gaps { margin-top: 8px; }
.fault-sources { margin: 8px 0 0; }
.fault-signal-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(200px, 1fr)); gap: 8px; margin-bottom: 8px; }
.fault-signal-card { border: 1px solid var(--el-border-color-lighter); border-radius: 6px; padding: 8px 10px; display: flex; flex-direction: column; gap: 2px; }
.fault-signal-name { display: flex; align-items: center; gap: 6px; font-size: 13px; flex-wrap: wrap; }
.fault-signal-value { font-size: 18px; font-weight: 600; }
.fault-two-col { display: grid; grid-template-columns: repeat(auto-fit, minmax(300px, 1fr)); gap: 12px; }
.fault-incident-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
.fault-incident-top { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.fault-takt-head { display: flex; align-items: center; gap: 8px; margin-bottom: 4px; }
@media (max-width: 960px) {
  .fault-layout { grid-template-columns: 1fr; }
  .fault-side { position: static; max-height: none; }
  .fault-alarm-list { max-height: 240px; }
}
</style>