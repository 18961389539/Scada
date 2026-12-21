<template>
  <div class="kiosk" role="main">
    <h1 class="kiosk-title">{{ $t('common.kiosk') }}</h1>
    <LicenseGuard embedded />
    <RuntimeBanners :health="health" />
    <div v-if="playlistLoadError" class="kiosk-error" role="alert" data-test="kiosk-playlist-error">{{ playlistLoadError }}</div>
    <div v-else-if="invalidId" class="kiosk-error" role="alert" data-test="kiosk-invalid-id">
      {{ $t('screenUx.invalidScreen') }}
    </div>
    <ScreenRuntime
      v-else
      :key="current"
      :screen-id="current"
      :monitor-mode="monitorOnly"
      fill
      initial-zoom="fit"
      auto-refresh
      @screen-loaded="onScreenLoaded"
      @data-trust="onDataTrust"
    />
    <div class="kiosk-hud" role="status" data-test="kiosk-hud">
      <span data-test="kiosk-hud-site"><span class="kiosk-hud-label">{{ $t('kioskUx.hudSite') }}</span>{{ siteLabel }}</span>
      <span data-test="kiosk-hud-version"><span class="kiosk-hud-label">{{ $t('kioskUx.hudScreenVersion') }}</span>{{ screenVersionLabel }}</span>
      <span data-test="kiosk-hud-last-data"><span class="kiosk-hud-label">{{ $t('kioskUx.hudLastValidData') }}</span>{{ lastValidLabel }}</span>
      <span
        class="kiosk-hud-online"
        :class="{ offline: !online }"
        data-test="kiosk-hud-online"
        :data-online="online ? 'true' : 'false'"
      >{{ online ? $t('kioskUx.online') : $t('kioskUx.offline') }}</span>
    </div>
    <div v-if="showStatusBar" class="kiosk-status-bar" role="status" data-test="kiosk-status-bar">
      <span v-if="hubIssue" data-test="kiosk-hub-issue">{{ hubIssue }}</span>
      <span v-if="isStandby" data-test="kiosk-standby">{{ $t('kioskStatus.standby') }}<template v-if="primaryUrl"> · {{ $t('kioskStatus.primary', [primaryUrl]) }}</template>
        <el-button v-if="primaryUrl" link type="primary" data-test="kiosk-open-primary" @click="openPrimary">{{ $t('runtimeBanners.openPrimary') }}</el-button></span>
      <span v-else-if="healthAbnormal" data-test="kiosk-health">{{ $t('kioskStatus.healthIssue') }}</span>
    </div>
    <div v-if="criticalBanner" class="kiosk-critical-banner" role="alert" data-test="kiosk-critical-banner">
      <strong>{{ $t('kioskUx.criticalTitle') }}</strong>
      <span>{{ criticalBanner }}</span>
      <span v-if="focusedAlarmScreenId != null" data-test="kiosk-alarm-focus">{{ $t('kioskUx.alarmFocusLocated') }}</span>
      <el-button
        v-if="alarmPaused"
        size="small"
        type="danger"
        data-test="kiosk-resume-carousel"
        @click="resumeCarousel"
      >{{ $t('kioskUx.resumeCarousel') }}</el-button>
    </div>
    <div v-if="missedCriticalNotice" class="kiosk-critical-banner" role="alert" data-test="kiosk-missed-critical">
      <strong>{{ $t('alarmReconnect.missedTitle') }}</strong>
      <span>{{ $t('alarmReconnect.missedBody', [missedCriticalNotice.count]) }}</span>
    </div>
    <div v-if="alarmsHydrateError" class="kiosk-critical-banner" role="alert" data-test="kiosk-alarms-hydrate-error">
      <strong>{{ alarmsHydrateError }}</strong>
      <el-button link type="primary" data-test="kiosk-alarms-hydrate-retry" @click="hydrateActiveAlarms">{{ $t('common.retry') }}</el-button>
    </div>
    <div v-if="dutyError" class="kiosk-critical-banner" role="alert" data-test="kiosk-duty-error">
      <strong>{{ dutyError }}</strong>
      <el-button link type="primary" data-test="kiosk-duty-retry" @click="retryDuty">{{ $t('common.retry') }}</el-button>
    </div>
    <div class="kiosk-chrome">
      <span v-if="confirmNotice" class="kiosk-confirm-note" data-test="kiosk-confirm-notice">{{ confirmNotice }}</span>
      <span v-if="confirmError" class="kiosk-confirm-note error" role="alert" data-test="kiosk-confirm-error">{{ confirmError }}</span>
      <template v-if="savedPlaylist && !invalidId">
        <span v-if="!needsConfirm" class="kiosk-confirm-state" data-test="kiosk-confirm-status">{{ $t('kioskUx.confirmedBy', [savedPlaylist.ackBy || '—', formatTime(savedPlaylist.ackTs)]) }}</span>
        <button
          v-else
          type="button"
          class="kiosk-confirm"
          data-test="kiosk-confirm"
          :disabled="confirmBusy"
          @click="confirmPlaylist"
        >{{ confirmBusy ? $t('kioskUx.confirming') : $t('kioskUx.confirm') }}</button>
      </template>
      <button
        type="button"
        class="kiosk-mute"
        data-test="kiosk-sound-switch"
        :aria-pressed="!soundEnabled"
        :aria-label="$t('appLayout.soundHint')"
        @click="soundEnabled = !soundEnabled"
      >{{ soundEnabled ? $t('kioskUx.soundOn') : $t('kioskUx.soundMuted') }}</button>
      <div v-if="!invalidId && (playlist.length > 1 || alarmPaused)" class="kiosk-playlist" aria-live="polite" data-test="kiosk-playlist">
        <span v-if="playlist.length > 1">{{ currentIndex + 1 }} / {{ playlist.length }}</span>
        <span v-if="alarmPaused" data-test="kiosk-alarm-paused">{{ $t('kioskUx.alarmPaused') }}</span>
      </div>
    </div>
  </div>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import ScreenRuntime from '../components/ScreenRuntime.vue'
import RuntimeBanners from '../components/RuntimeBanners.vue'
import LicenseGuard from '../components/LicenseGuard.vue'
import { openUrl } from '../runtime/openUrl'
import { useAlarmSession } from '../composables/useAlarmSession'
import {
  activeKioskPauseAlarms,
  alarmFocusScreenId,
  applyKioskAlarmEvent,
  emptyKioskAlarmPause,
  isBlockingKioskAlarm,
  normalizeKioskPauseLevels,
  replaceKioskAlarms,
  summarizeKioskAlarmPause,
  type KioskAlarmPauseState,
  type KioskAlarmScreenBinding
} from '../composables/kioskAlarmPause'
import { CONSOLE_ALARM_RECONCILE_MS } from '../components/console/alarmPush'
import { usePolling } from '../composables/usePolling'
import { useSiteInfo } from '../composables/useSiteInfo'
import { kioskPlaylistApi, type KioskDwellEntry, type KioskPlaylist } from '../api/kioskPlaylists'
import { alarmApi } from '../api'
import { setMonitorOnlyClient, errorMessage } from '../api/http'
import { hubState, onHubEvent, onHubReconnected } from '../realtime/hub'
import { useServiceStatus } from '../composables/useServiceStatus'
import { useAuthStore } from '../stores/auth'
import { tr } from '../i18n'
import { alarmMessage, formatTime } from '../utils'
import type { AlarmEvent } from '../types'

type LoadedScreen = { id: number; name: string; tagIds: number[]; publishedRevision: number | null }
type DwellDraft = { entryId: string; screenId: number; screenRevision: number | null; playlistRevision: number; startedTs: number; trigger: string }
const TERMINAL_KEY = 'scada_kiosk_terminal'
const HEARTBEAT_MS = 15_000

const route = useRoute()
const auth = useAuthStore()
const { soundEnabled, missedCriticalNotice } = useAlarmSession()
const { health, healthAbnormal, hubIssue, isStandby, primaryUrl, showServiceStatus, refreshHealth } = useServiceStatus()
const { siteInfo, reload: reloadSiteInfo } = useSiteInfo()
const hub = hubState()
const online = computed(() => hub.value === 'connected')
const showStatusBar = showServiceStatus
const PLAYLIST_SYNC_MS = 10_000
const routeId = computed(() => {
  const value = Number(route.params.id)
  return Number.isSafeInteger(value) && value > 0 ? value : Number.NaN
})
// playlist 为逗号分隔的画面编号；第一个画面仍由路由参数提供，便于保持现有单画面地址兼容。
const savedPlaylist = ref<KioskPlaylist | null>(null)
const playlistLoadError = ref('')
let pendingPlaylist: KioskPlaylist | null = null
let playlistSyncTimer: number | undefined
let heartbeatTimer: number | undefined
let playlistSyncInFlight = false
const playlistIds = computed(() => {
  if (savedPlaylist.value) return savedPlaylist.value.screenIds
  const raw = typeof route.query.playlist === 'string' ? route.query.playlist : ''
  return [...new Set(raw.split(',').map(value => Number(value.trim())).filter(value => Number.isSafeInteger(value) && value > 0))]
})
const id = computed(() => Number.isFinite(routeId.value) ? routeId.value : playlistIds.value[0] ?? Number.NaN)
const invalidId = computed(() => !Number.isFinite(id.value) && !playlistLoadError.value)
const monitorOnly = computed(() => savedPlaylist.value?.monitorOnly === true || route.query.monitorOnly === '1')
const enteredMonitorSession = ref(false)
watch(monitorOnly, value => { setMonitorOnlyClient(value) }, { immediate: true })
async function enterMonitorSession(playlist: KioskPlaylist): Promise<void> {
  if (!playlist.monitorOnly) {
    if (enteredMonitorSession.value) {
      try { await kioskPlaylistApi.leaveMonitor() } catch { /* 离开失败不阻断播放 */ }
      enteredMonitorSession.value = false
    }
    return
  }
  try {
    await kioskPlaylistApi.enterMonitor(playlist.id)
    enteredMonitorSession.value = true
  } catch { /* 服务端会话失败时仍靠请求头做客户端只读 */ }
}
async function leaveMonitorSession(): Promise<void> {
  if (!enteredMonitorSession.value) return
  try { await kioskPlaylistApi.leaveMonitor() } catch { /* 关闭窗口时尽力离开 */ }
  enteredMonitorSession.value = false
}
const intervalSec = computed(() => {
  if (savedPlaylist.value) return Math.max(2, Math.min(600, savedPlaylist.value.intervalSeconds))
  const value = Number(route.query.interval)
  return Number.isFinite(value) ? Math.max(2, Math.min(600, Math.round(value))) : 20
})
const playlist = computed(() => {
  const ids = Number.isFinite(routeId.value) ? [routeId.value, ...playlistIds.value] : playlistIds.value
  return [...new Set(ids)]
})
const current = ref(Number.isFinite(id.value) ? id.value : 0)
const currentIndex = computed(() => Math.max(0, playlist.value.indexOf(current.value)))
const alarmPaused = ref(false)
const criticalBanner = ref('')
const alarmsHydrateError = ref('')
const focusedAlarmScreenId = ref<number | null>(null)
let openAlarms = new Map<number, AlarmEvent>()
let resumedAlarmIds = new Set<number>()
let timer: number | undefined
let disposeAlarm: (() => void) | undefined
let disposeStatusReconnect: (() => void) | undefined
let hydrateSeq = 0
let hydrateInFlight = false
let pendingPushLog: { action: string; alarm: AlarmEvent }[] = []

// 每块屏的状态：站点、当前画面版本、最后有效数据时间、在线状态。
const loadedScreen = ref<LoadedScreen | null>(null)
const lastValidDataTs = ref<number | null>(null)
const siteLabel = computed(() => siteInfo.value?.siteName?.trim() || '—')
const screenRevision = computed<number | null>(() => loadedScreen.value?.publishedRevision ?? null)
const screenVersionLabel = computed(() => screenRevision.value != null ? `v${screenRevision.value}` : '—')
const lastValidLabel = computed(() => lastValidDataTs.value ? formatTime(lastValidDataTs.value) : '—')

// 值守会话：绑定当前终端与账号，切换账号/重启客户端后旧资格由服务端自动吊销。
const terminalId = ensureTerminalId()
const dutyId = ref('')
const dutyError = ref('')
const needsConfirm = computed(() => {
  const playlistValue = savedPlaylist.value
  return !!playlistValue && !(playlistValue.ackRevision != null && playlistValue.ackRevision === playlistValue.revision)
})
const confirmBusy = ref(false)
const confirmError = ref('')
const confirmNotice = ref('')

// 轮播停留：每段画面停留单独上报（按 entryId 幂等），与人工确认分开记录。
let dwellReady = false
let activeDwell: DwellDraft | null = null
let switchTrigger = 'initial'
let switchReason = 'jump'
const pendingDwells: Required<KioskDwellEntry>[] = []
let dwellFlushPromise: Promise<void> | null = null

const pauseLevels = computed(() => normalizeKioskPauseLevels(savedPlaylist.value?.pauseAlarmLevels, savedPlaylist.value?.pauseOnAlarm))
const alarmScreens = computed<KioskAlarmScreenBinding[]>(() => {
  const fromPlaylist = savedPlaylist.value?.screens
  if (fromPlaylist && fromPlaylist.length > 0) return fromPlaylist.map(screen => ({ id: screen.id, tagIds: screen.tagIds ?? [] }))
  const loaded = loadedScreen.value
  return loaded ? [{ id: loaded.id, tagIds: loaded.tagIds ?? [] }] : []
})

function alarmOptions(): { levels: string[]; resumed: Set<number> } {
  return { levels: pauseLevels.value, resumed: resumedAlarmIds }
}
function isDutyInvalid(reason: unknown): boolean {
  const response = (reason as { response?: { status?: number; data?: { code?: string } } } | null)?.response
  return response?.status === 409 && response.data?.code === 'kiosk_duty_invalid'
}
function newId(): string {
  try { if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') return crypto.randomUUID() } catch { /* 回退 */ }
  return `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`
}
function ensureTerminalId(): string {
  try {
    let value = localStorage.getItem(TERMINAL_KEY)
    if (!value) {
      value = newId()
      localStorage.setItem(TERMINAL_KEY, value)
    }
    return value
  } catch {
    return newId()
  }
}

watch(() => route.fullPath, () => { void loadSavedPlaylist() })
watch(id, value => {
  if (route.path.startsWith('/kiosk/playlists/')) return
  if (Number.isFinite(value)) setScreen(value, 'restored', 'jump')
})
watch(playlist, () => {
  if (dwellReady && playlist.value.length && !playlist.value.includes(current.value)) setScreen(playlist.value[0]!, 'restored', 'jump')
  startTimer()
})
watch(intervalSec, startTimer)
watch(current, (next, previous) => {
  if (previous === next) return
  if (dwellReady) {
    if (previous > 0 && activeDwell) endActiveDwell(switchReason)
    if (next > 0) startDwell(next, switchTrigger)
  }
  switchTrigger = 'carousel'
  switchReason = 'rotated'
  loadedScreen.value = null
  lastValidDataTs.value = null
})
watch(() => auth.user?.id, (next, previous) => {
  if (previous == null || next === previous) return
  // 切换账号：丢弃旧账号尚未上报的停留队列，并以新账号重新登记值守资格。
  pendingDwells.length = 0
  dutyId.value = ''
  dutyError.value = ''
  confirmError.value = ''
  confirmNotice.value = ''
  resumedAlarmIds = new Set<number>()
  if (next != null && savedPlaylist.value) void registerDuty()
})

function setScreen(screenId: number, trigger: string, reason: string): void {
  if (screenId === current.value) return
  switchTrigger = trigger
  switchReason = reason
  current.value = screenId
}
function stopTimer(): void {
  if (timer !== undefined) window.clearInterval(timer)
  timer = undefined
}
function startTimer(): void {
  stopTimer()
  if (!playlist.value.length) return
  timer = window.setInterval(() => {
    if (alarmPaused.value) return
    applyPendingPlaylist()
    const ids = playlist.value
    if (ids.length < 2) return
    setScreen(ids[(ids.indexOf(current.value) + 1) % ids.length]!, 'carousel', 'rotated')
  }, intervalSec.value * 1000)
}
function onScreenLoaded(screen: LoadedScreen | null): void {
  loadedScreen.value = screen
  if (screen && activeDwell && activeDwell.screenId === screen.id) activeDwell.screenRevision = screen.publishedRevision ?? null
}
function onDataTrust(snapshot: { state?: string; lastSuccessAt?: number | null } | null): void {
  lastValidDataTs.value = snapshot && typeof snapshot.lastSuccessAt === 'number' && snapshot.lastSuccessAt > 0 ? snapshot.lastSuccessAt : null
}
function startDwell(screenId: number, trigger: string): void {
  const playlistValue = savedPlaylist.value
  activeDwell = {
    entryId: newId(),
    screenId,
    screenRevision: loadedScreen.value?.id === screenId ? loadedScreen.value.publishedRevision ?? null : null,
    playlistRevision: playlistValue?.revision ?? 0,
    startedTs: Date.now(),
    trigger
  }
}
function endActiveDwell(reason: string): void {
  const dwell = activeDwell
  activeDwell = null
  if (!dwell) return
  const endedTs = Date.now()
  if (endedTs <= dwell.startedTs) return
  pendingDwells.push({ ...dwell, endedTs, endReason: reason })
  if (pendingDwells.length > 100) pendingDwells.splice(0, pendingDwells.length - 100)
  void flushDwells()
}
function flushDwells(): Promise<void> {
  if (dwellFlushPromise) return dwellFlushPromise
  const playlistValue = savedPlaylist.value
  const currentDuty = dutyId.value
  if (!playlistValue || !currentDuty || pendingDwells.length === 0 || !online.value) return Promise.resolve()
  const batch = pendingDwells.slice(0, 50)
  dwellFlushPromise = (async () => {
    let succeeded = false
    try {
      await kioskPlaylistApi.reportDwells(playlistValue.id, currentDuty, batch)
      const sent = new Set(batch.map(entry => entry.entryId))
      for (let index = pendingDwells.length - 1; index >= 0; index--) {
        if (sent.has(pendingDwells[index]!.entryId)) pendingDwells.splice(index, 1)
      }
      succeeded = true
    } catch (reason) {
      if (isDutyInvalid(reason)) pendingDwells.length = 0
      // 其他失败（断网等）保留队列，待心跳或重连后重传；entryId 幂等不会重复记账。
    } finally {
      dwellFlushPromise = null
    }
    if (succeeded && pendingDwells.length > 0 && online.value) void flushDwells()
  })()
  return dwellFlushPromise
}
async function registerDuty(): Promise<boolean> {
  const playlistValue = savedPlaylist.value
  if (!playlistValue) return false
  try {
    const duty = await kioskPlaylistApi.registerDuty(playlistValue.id, {
      terminalId,
      screenId: current.value > 0 ? current.value : null,
      screenRevision: screenRevision.value,
      lastValidDataTs: lastValidDataTs.value
    })
    dutyId.value = duty.dutyId
    dutyError.value = ''
    return true
  } catch (reason) {
    dutyId.value = ''
    dutyError.value = errorMessage(reason, tr('kioskUx.dutyFailed'))
    return false
  }
}
async function endDuty(): Promise<void> {
  const playlistValue = savedPlaylist.value
  const currentDuty = dutyId.value
  dutyId.value = ''
  if (!playlistValue || !currentDuty) return
  try { await kioskPlaylistApi.endDuty(playlistValue.id, currentDuty) } catch { /* 离开失败由过期/下次登记吊销 */ }
}
async function retryDuty(): Promise<void> {
  dutyError.value = ''
  if (await registerDuty()) void heartbeat()
}
async function heartbeat(): Promise<void> {
  const playlistValue = savedPlaylist.value
  if (!playlistValue || !dutyId.value || !online.value) return
  try {
    await kioskPlaylistApi.heartbeatDuty(playlistValue.id, dutyId.value, {
      screenId: current.value > 0 ? current.value : null,
      screenRevision: screenRevision.value,
      lastValidDataTs: lastValidDataTs.value
    })
    dutyError.value = ''
    void flushDwells()
  } catch (reason) {
    if (isDutyInvalid(reason)) {
      // 资格已被同终端的新登录/重启接管：不自动抢回，清掉旧队列并提示重新进入值守。
      dutyId.value = ''
      pendingDwells.length = 0
      dutyError.value = errorMessage(reason, tr('kioskUx.dutyInvalid'))
    }
  }
}
async function confirmPlaylist(): Promise<void> {
  const playlistValue = savedPlaylist.value
  if (!playlistValue || confirmBusy.value) return
  confirmError.value = ''
  confirmNotice.value = ''
  confirmBusy.value = true
  try {
    if (!dutyId.value) await registerDuty()
    if (!dutyId.value) {
      confirmError.value = dutyError.value || tr('kioskUx.confirmNoDuty')
      return
    }
    const result = await kioskPlaylistApi.confirm(playlistValue.id, {
      revision: playlistValue.revision,
      dutyId: dutyId.value,
      requestId: newId(),
      screenId: current.value > 0 ? current.value : null,
      screenRevision: screenRevision.value
    })
    if (savedPlaylist.value?.id === playlistValue.id) {
      savedPlaylist.value = {
        ...savedPlaylist.value,
        ackRevision: result.ackRevision,
        ackTs: result.ackTs,
        ackBy: result.ackBy
      }
    }
    confirmNotice.value = result.alreadyConfirmed ? tr('kioskUx.confirmAlready') : tr('kioskUx.confirmDone')
  } catch (reason) {
    if (isDutyInvalid(reason)) dutyId.value = ''
    confirmError.value = errorMessage(reason, tr('kioskUx.confirmFailed'))
  } finally {
    confirmBusy.value = false
  }
}
function applyPendingPlaylist(): void {
  const next = pendingPlaylist
  if (!next) return
  const previous = savedPlaylist.value
  pendingPlaylist = null
  savedPlaylist.value = next
  if (!next.screenIds.includes(current.value)) setScreen(next.screenIds[0] ?? current.value, 'restored', 'jump')
  if (!previous || previous.monitorOnly !== next.monitorOnly) void enterMonitorSession(next)
  // 报警暂停配置可能随新修订号变化：按新配置重新对账报警快照。
  void hydrateActiveAlarms()
  void heartbeat()
}
async function checkPlaylistRevision(applyNow = false): Promise<void> {
  const currentPlaylist = savedPlaylist.value
  if (!currentPlaylist || playlistSyncInFlight) return
  playlistSyncInFlight = true
  try {
    const latest = await kioskPlaylistApi.get(currentPlaylist.id)
    const mine = savedPlaylist.value
    if (!mine || mine.id !== currentPlaylist.id) return
    if (latest.revision !== mine.revision) {
      pendingPlaylist = latest
      if (applyNow && !alarmPaused.value) applyPendingPlaylist()
    } else {
      // 修订号没变也可能更新了画面发布版本：刷新画面版本/测点绑定等元数据，不打断当前画面。
      savedPlaylist.value = latest
    }
  } catch { /* 读取失败时继续播当前版本，下一轮再核对 */ }
  finally { playlistSyncInFlight = false }
}
function pruneResumed(): void {
  for (const alarmId of [...resumedAlarmIds]) {
    const alarm = openAlarms.get(alarmId)
    if (!alarm || !isBlockingKioskAlarm(alarm, pauseLevels.value)) resumedAlarmIds.delete(alarmId)
  }
}
function applyPause(state: KioskAlarmPauseState): void {
  alarmPaused.value = state.paused
  criticalBanner.value = state.banner
  if (!state.paused) {
    focusedAlarmScreenId.value = null
    return
  }
  const target = alarmFocusScreenId(state.alarm, alarmScreens.value, current.value)
  if (target != null && target !== current.value) {
    setScreen(target, 'alarm-focus', 'alarm-focus')
    focusedAlarmScreenId.value = target
  } else {
    focusedAlarmScreenId.value = null
  }
}
function resumeCarousel(): void {
  for (const alarm of activeKioskPauseAlarms(openAlarms, pauseLevels.value)) resumedAlarmIds.add(alarm.id)
  applyPause(summarizeKioskAlarmPause(openAlarms, alarmMessage, alarmOptions()))
  if (!alarmPaused.value) applyPendingPlaylist()
}
function onAlarmEvent(action: string, alarm: AlarmEvent): void {
  const applied = applyKioskAlarmEvent(openAlarms, action, alarm, alarmMessage, alarmOptions())
  openAlarms = applied.open
  pruneResumed()
  applyPause(applied.state)
  // 对账请求在途时到达的推送先记下来，快照返回后按顺序重放，避免旧快照覆盖更新的推送。
  if (hydrateInFlight) {
    pendingPushLog.push({ action, alarm })
    if (pendingPushLog.length > 200) pendingPushLog.splice(0, pendingPushLog.length - 200)
  }
}
async function hydrateActiveAlarms(): Promise<void> {
  const seq = ++hydrateSeq
  hydrateInFlight = true
  pendingPushLog = []
  try {
    const page = await alarmApi.queryPage({ live: true, state: 'unack', offset: 0, limit: 200 })
    if (seq !== hydrateSeq) return
    // 用服务器快照整体替换本地暂停集合：漏推、断线或长时间无人值守后，已恢复/已确认的报警不会继续挂在横幅上。
    let applied = replaceKioskAlarms(page.items, alarmMessage, alarmOptions())
    for (const entry of pendingPushLog) applied = applyKioskAlarmEvent(applied.open, entry.action, entry.alarm, alarmMessage, alarmOptions())
    openAlarms = applied.open
    pruneResumed()
    applyPause(applied.state)
    alarmsHydrateError.value = ''
  } catch (reason) {
    if (seq !== hydrateSeq) return
    // 失败时不把当前态势当成没有未确认报警：已收到的推送保留，并给出可重试的非阻断提示。
    alarmsHydrateError.value = errorMessage(reason, tr('kioskUx.alarmsHydrateFailed'))
  } finally {
    if (seq === hydrateSeq) {
      hydrateInFlight = false
      pendingPushLog = []
    }
  }
}
let resyncInFlight: Promise<void> | null = null
function resyncAfterReconnect(): Promise<void> {
  if (resyncInFlight) return resyncInFlight
  resyncInFlight = (async () => {
    void refreshHealth()
    void reloadSiteInfo()
    await checkPlaylistRevision(true)
    if (savedPlaylist.value) {
      await registerDuty()
      await heartbeat()
    }
    void hydrateActiveAlarms()
    void flushDwells()
  })().finally(() => { resyncInFlight = null })
  return resyncInFlight
}
function onBrowserOnline(): void { void resyncAfterReconnect() }
async function loadSavedPlaylist(): Promise<void> {
  const raw = Number(route.params.id)
  const fromPlaylistRoute = route.path.startsWith('/kiosk/playlists/')
  pendingPlaylist = null
  if (!fromPlaylistRoute || !Number.isSafeInteger(raw) || raw <= 0) {
    savedPlaylist.value = null
    playlistLoadError.value = ''
    dutyId.value = ''
    void leaveMonitorSession()
    return
  }
  try {
    const loaded = await kioskPlaylistApi.get(raw)
    savedPlaylist.value = loaded
    playlistLoadError.value = ''
    dwellReady = true
    const first = loaded.screenIds[0]
    if (first) {
      if (current.value !== first) setScreen(first, 'initial', 'jump')
      else if (!activeDwell) startDwell(first, 'initial')
    }
    await enterMonitorSession(loaded)
    await registerDuty()
    void heartbeat()
    if (pendingDwells.length) void flushDwells()
  } catch (reason) {
    savedPlaylist.value = null
    playlistLoadError.value = errorMessage(reason, tr('kioskPlaylists.loadFailed'))
  }
}
onMounted(() => {
  void loadSavedPlaylist()
  if (!route.path.startsWith('/kiosk/playlists/') && Number.isFinite(id.value)) {
    dwellReady = true
    startDwell(id.value, 'initial')
  }
  startTimer()
  void refreshHealth()
  playlistSyncTimer = window.setInterval(() => { void checkPlaylistRevision() }, PLAYLIST_SYNC_MS)
  heartbeatTimer = window.setInterval(() => { void heartbeat() }, HEARTBEAT_MS)
  // 重连后先补健康状态，再按最新快照重置报警集合，防止断线期间的旧报警残留；播放列表也重新核对修订号。
  disposeStatusReconnect = onHubReconnected(() => { void resyncAfterReconnect() })
  window.addEventListener('online', onBrowserOnline)
  // 无人值守大屏在按配置的报警级别活动期间停在当前画面并保持横幅，恢复/确认或点“恢复轮播”后再继续轮播。
  disposeAlarm = onHubEvent('alarm', (payload: { action?: string; alarm?: AlarmEvent } | null) => {
    if (payload?.action && payload.alarm) onAlarmEvent(payload.action, payload.alarm)
  })
  void hydrateActiveAlarms()
})
// 定期按快照对账，补上漏掉的恢复/确认事件；隐藏页签自动暂停，回到前台补一次。
usePolling(hydrateActiveAlarms, CONSOLE_ALARM_RECONCILE_MS)
onBeforeUnmount(() => {
  dwellReady = false
  endActiveDwell('left')
  stopTimer()
  if (playlistSyncTimer !== undefined) window.clearInterval(playlistSyncTimer)
  playlistSyncTimer = undefined
  if (heartbeatTimer !== undefined) window.clearInterval(heartbeatTimer)
  heartbeatTimer = undefined
  window.removeEventListener('online', onBrowserOnline)
  pendingPlaylist = null
  disposeStatusReconnect?.()
  disposeAlarm?.()
  const livePlaylist = savedPlaylist.value
  const liveDuty = dutyId.value
  const flushPromise = flushDwells()
  dutyId.value = ''
  if (livePlaylist && liveDuty) {
    void flushPromise.finally(() => { void kioskPlaylistApi.endDuty(livePlaylist.id, liveDuty).catch(() => {}) })
  }
  void leaveMonitorSession()
  setMonitorOnlyClient(false)
  openAlarms = new Map()
  resumedAlarmIds = new Set<number>()
  applyPause(emptyKioskAlarmPause())
})

async function openPrimary(): Promise<void> {
  if (primaryUrl.value) await openUrl(primaryUrl.value)
}
</script>
<style scoped>
.kiosk { position: relative; height: 100vh; padding: 4px 8px; background: var(--console-bg); color: var(--console-text); display: flex; flex-direction: column; }
.kiosk-title { position: absolute; width: 1px; height: 1px; padding: 0; margin: -1px; overflow: hidden; clip: rect(0, 0, 0, 0); white-space: nowrap; border: 0; }
.kiosk-error { margin: 16px auto; max-width: 640px; padding: 12px 16px; border: 1px solid #7d3535; border-radius: 6px; background: #341b20; color: var(--console-danger-ink); }
.kiosk-hud { position: absolute; left: 8px; bottom: 10px; z-index: 5; display: flex; flex-wrap: wrap; gap: 10px; max-width: min(760px, calc(100% - 360px)); padding: 4px 10px; border: 1px solid #2c4258; border-radius: 10px; background: #0b1624cc; color: #b9c9da; font-size: 11px; pointer-events: none; }
.kiosk-hud-label { margin-right: 4px; color: #7d94ab; }
.kiosk-hud-online { color: #7fd39b; }
.kiosk-hud-online.offline { color: #f0a48a; }
.kiosk-status-bar { position: absolute; top: 8px; left: 8px; z-index: 5; display: flex; flex-wrap: wrap; gap: 8px; max-width: min(640px, calc(100% - 24px)); padding: 6px 10px; border: 1px solid #8a6a2b; border-radius: 6px; background: #2a2214cc; color: #f0d48a; font-size: 12px; }
.kiosk-critical-banner { position: absolute; top: 8px; left: 50%; transform: translateX(-50%); z-index: 5; display: flex; align-items: center; flex-wrap: wrap; gap: 8px; max-width: min(920px, calc(100% - 24px)); padding: 8px 14px; border: 1px solid #7d3535; border-radius: 6px; background: #341b20; color: var(--console-danger-ink); font-size: 13px; }
.kiosk-chrome { position: absolute; right: 14px; bottom: 10px; display: flex; align-items: center; gap: 8px; z-index: 5; }
.kiosk-mute { padding: 3px 8px; border: 1px solid #36516f; border-radius: 10px; background: #0b1624cc; color: #9fb3c8; font-size: 11px; cursor: pointer; }
.kiosk-mute[aria-pressed="true"] { border-color: #8a6a2b; color: #f0d48a; }
.kiosk-confirm { padding: 3px 10px; border: 1px solid #8a6a2b; border-radius: 10px; background: #2a2214cc; color: #f0d48a; font-size: 11px; cursor: pointer; }
.kiosk-confirm:disabled { opacity: .6; cursor: default; }
.kiosk-confirm-state { padding: 3px 8px; border: 1px solid #2f5e43; border-radius: 10px; background: #102519cc; color: #8fd3a8; font-size: 11px; }
.kiosk-confirm-note { padding: 3px 8px; border-radius: 10px; background: #0b1624cc; color: #9fb3c8; font-size: 11px; }
.kiosk-confirm-note.error { border: 1px solid #7d3535; color: var(--console-danger-ink); }
.kiosk-playlist { display: flex; gap: 8px; padding: 3px 8px; border: 1px solid #36516f; border-radius: 10px; background: #0b1624cc; color: #9fb3c8; font-size: 11px; pointer-events: none; }
</style>