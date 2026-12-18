<template>
  <div class="kiosk" role="main">
    <h1 class="kiosk-title">{{ $t('common.kiosk') }}</h1>
    <LicenseGuard embedded />
    <RuntimeBanners :health="health" />
    <div v-if="playlistLoadError" class="kiosk-error" role="alert" data-test="kiosk-playlist-error">{{ playlistLoadError }}</div>
    <div v-else-if="invalidId" class="kiosk-error" role="alert" data-test="kiosk-invalid-id">
      {{ $t('screenUx.invalidScreen') }}
    </div>
    <ScreenRuntime v-else :key="current" :screen-id="current" :monitor-mode="monitorOnly" fill initial-zoom="fit" auto-refresh />
    <div v-if="showStatusBar" class="kiosk-status-bar" role="status" data-test="kiosk-status-bar">
      <span v-if="hubIssue" data-test="kiosk-hub-issue">{{ hubIssue }}</span>
      <span v-if="isStandby" data-test="kiosk-standby">{{ $t('kioskStatus.standby') }}<template v-if="primaryUrl"> · {{ $t('kioskStatus.primary', [primaryUrl]) }}</template>
        <el-button v-if="primaryUrl" link type="primary" data-test="kiosk-open-primary" @click="openPrimary">{{ $t('runtimeBanners.openPrimary') }}</el-button></span>
      <span v-else-if="healthAbnormal" data-test="kiosk-health">{{ $t('kioskStatus.healthIssue') }}</span>
    </div>
    <div v-if="criticalBanner" class="kiosk-critical-banner" role="alert" data-test="kiosk-critical-banner">
      <strong>{{ $t('kioskUx.criticalTitle') }}</strong>
      <span>{{ criticalBanner }}</span>
    </div>
    <div v-if="missedCriticalNotice" class="kiosk-critical-banner" role="alert" data-test="kiosk-missed-critical">
      <strong>{{ $t('alarmReconnect.missedTitle') }}</strong>
      <span>{{ $t('alarmReconnect.missedBody', [missedCriticalNotice.count]) }}</span>
    </div>
    <div v-if="alarmsHydrateError" class="kiosk-critical-banner" role="alert" data-test="kiosk-alarms-hydrate-error">
      <strong>{{ alarmsHydrateError }}</strong>
      <el-button link type="primary" data-test="kiosk-alarms-hydrate-retry" @click="hydrateActiveAlarms">{{ $t('common.retry') }}</el-button>
    </div>
    <div class="kiosk-chrome">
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
import { applyKioskAlarmEvent, emptyKioskAlarmPause, replaceKioskAlarms, type KioskAlarmPauseState } from '../composables/kioskAlarmPause'
import { CONSOLE_ALARM_RECONCILE_MS } from '../components/console/alarmPush'
import { usePolling } from '../composables/usePolling'
import { kioskPlaylistApi, type KioskPlaylist } from '../api/kioskPlaylists'
import { alarmApi } from '../api'
import { setMonitorOnlyClient } from '../api/http'
import { onHubEvent, onHubReconnected } from '../realtime/hub'
import { useServiceStatus } from '../composables/useServiceStatus'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'
import { alarmMessage } from '../utils'
import type { AlarmEvent } from '../types'

const route = useRoute()
const { soundEnabled, missedCriticalNotice } = useAlarmSession()
const { health, healthAbnormal, hubIssue, isStandby, primaryUrl, showServiceStatus, refreshHealth } = useServiceStatus()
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
onBeforeUnmount(() => {
  setMonitorOnlyClient(false)
  void leaveMonitorSession()
})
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
let openAlarms = new Map<number, AlarmEvent>()
let timer: number | undefined
let disposeAlarm: (() => void) | undefined
let hydrateSeq = 0
let hydrateInFlight = false
let pendingPushLog: { action: string; alarm: AlarmEvent }[] = []

watch(() => route.fullPath, () => { void loadSavedPlaylist() })
watch(id, value => { if (Number.isFinite(value)) current.value = value })
watch(playlist, () => {
  if (playlist.value.length && !playlist.value.includes(current.value)) current.value = playlist.value[0]!
  startTimer()
})
watch(intervalSec, startTimer)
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
    current.value = ids[(ids.indexOf(current.value) + 1) % ids.length]!
  }, intervalSec.value * 1000)
}
function applyPendingPlaylist(): void {
  const next = pendingPlaylist
  if (!next) return
  const previous = savedPlaylist.value
  pendingPlaylist = null
  savedPlaylist.value = next
  if (!next.screenIds.includes(current.value)) current.value = next.screenIds[0] ?? current.value
  if (!previous || previous.monitorOnly !== next.monitorOnly) void enterMonitorSession(next)
  void acknowledgePlaylist(next)
}
async function acknowledgePlaylist(playlist: KioskPlaylist): Promise<void> {
  try { await kioskPlaylistApi.ack(playlist.id, playlist.revision) } catch { /* 回执失败不中断播放，下次切换或重连后再报 */ }
}
async function checkPlaylistRevision(): Promise<void> {
  const currentPlaylist = savedPlaylist.value
  if (!currentPlaylist || playlistSyncInFlight) return
  playlistSyncInFlight = true
  try {
    const latest = await kioskPlaylistApi.get(currentPlaylist.id)
    if (savedPlaylist.value?.id === currentPlaylist.id && latest.revision !== savedPlaylist.value.revision) pendingPlaylist = latest
  } catch { /* 读取失败时继续播当前版本，下一轮再核对 */ }
  finally { playlistSyncInFlight = false }
}
function applyPause(state: KioskAlarmPauseState): void {
  alarmPaused.value = state.paused
  criticalBanner.value = state.banner
}
function onAlarmEvent(action: string, alarm: AlarmEvent): void {
  const applied = applyKioskAlarmEvent(openAlarms, action, alarm, alarmMessage)
  openAlarms = applied.open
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
    let applied = replaceKioskAlarms(page.items, alarmMessage)
    for (const entry of pendingPushLog) applied = applyKioskAlarmEvent(applied.open, entry.action, entry.alarm, alarmMessage)
    openAlarms = applied.open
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
let disposeStatusReconnect: (() => void) | undefined
async function loadSavedPlaylist(): Promise<void> {
  const raw = Number(route.params.id)
  const fromPlaylistRoute = route.path.startsWith('/kiosk/playlists/')
  pendingPlaylist = null
  if (!fromPlaylistRoute || !Number.isSafeInteger(raw) || raw <= 0) { savedPlaylist.value = null; playlistLoadError.value = ''; void leaveMonitorSession(); return }
  try {
    const loaded = await kioskPlaylistApi.get(raw)
    savedPlaylist.value = loaded
    playlistLoadError.value = ''
    if (savedPlaylist.value.screenIds[0]) current.value = savedPlaylist.value.screenIds[0]
    await enterMonitorSession(savedPlaylist.value)
    void acknowledgePlaylist(savedPlaylist.value)
  } catch (reason) {
    savedPlaylist.value = null
    playlistLoadError.value = errorMessage(reason, tr('kioskPlaylists.loadFailed'))
  }
}
onMounted(() => {
  void loadSavedPlaylist()
  startTimer()
  void refreshHealth()
  playlistSyncTimer = window.setInterval(() => { void checkPlaylistRevision() }, PLAYLIST_SYNC_MS)
  // 重连后先补健康状态，再按最新快照重置报警集合，防止断线期间的旧报警残留；播放列表也重新核对修订号。
  disposeStatusReconnect = onHubReconnected(() => { void refreshHealth(); void hydrateActiveAlarms(); void checkPlaylistRevision() })
  // 无人值守大屏在紧急/警告活动期间停在当前画面并保持横幅，恢复或确认后再继续轮播。
  disposeAlarm = onHubEvent('alarm', (payload: { action?: string; alarm?: AlarmEvent } | null) => {
    if (payload?.action && payload.alarm) onAlarmEvent(payload.action, payload.alarm)
  })
  void hydrateActiveAlarms()
})
// 定期按快照对账，补上漏掉的恢复/确认事件；隐藏页签自动暂停，回到前台补一次。
usePolling(hydrateActiveAlarms, CONSOLE_ALARM_RECONCILE_MS)
onBeforeUnmount(() => {
  stopTimer()
  if (playlistSyncTimer !== undefined) window.clearInterval(playlistSyncTimer)
  playlistSyncTimer = undefined
  pendingPlaylist = null
  disposeStatusReconnect?.()
  disposeAlarm?.()
  openAlarms = new Map()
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
.kiosk-status-bar { position: absolute; top: 8px; left: 8px; z-index: 5; display: flex; flex-wrap: wrap; gap: 8px; max-width: min(640px, calc(100% - 24px)); padding: 6px 10px; border: 1px solid #8a6a2b; border-radius: 6px; background: #2a2214cc; color: #f0d48a; font-size: 12px; }
.kiosk-critical-banner { position: absolute; top: 8px; left: 50%; transform: translateX(-50%); z-index: 5; display: flex; gap: 8px; max-width: min(920px, calc(100% - 24px)); padding: 8px 14px; border: 1px solid #7d3535; border-radius: 6px; background: #341b20; color: var(--console-danger-ink); font-size: 13px; }
.kiosk-chrome { position: absolute; right: 14px; bottom: 10px; display: flex; align-items: center; gap: 8px; z-index: 5; }
.kiosk-mute { padding: 3px 8px; border: 1px solid #36516f; border-radius: 10px; background: #0b1624cc; color: #9fb3c8; font-size: 11px; cursor: pointer; }
.kiosk-mute[aria-pressed="true"] { border-color: #8a6a2b; color: #f0d48a; }
.kiosk-playlist { display: flex; gap: 8px; padding: 3px 8px; border: 1px solid #36516f; border-radius: 10px; background: #0b1624cc; color: #9fb3c8; font-size: 11px; pointer-events: none; }
</style>
