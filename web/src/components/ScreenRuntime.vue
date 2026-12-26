<template>
  <div class="runtime" data-testid="screen-runtime" :data-presence="pagePresence">
    <div class="runtime-toolbar" :class="{ compact, embedded: toolbarMode === 'embedded' }">
      <slot name="toolbar-start" />
      <strong v-if="toolbarMode !== 'embedded'">{{ previewTargetId ? detail?.name : previewName ?? detail?.name ?? $t('screenRuntime.loadingScreen') }}</strong>
      <el-tag v-if="isPreview" type="warning">{{ $t('screenRuntime.draftPreviewControlActionsDisabled') }}</el-tag>
      <el-tag v-if="offlineSimulation" type="success" size="small" data-test="runtime-offline-simulation">{{ $t('designerEfficiency.previewOfflineBadge') }}</el-tag>
      <el-tag v-if="lockoutSummaryCount" type="danger" size="small" data-test="runtime-lockout-summary">{{ $t('controlLockout.screenSummary', [lockoutSummaryCount]) }}</el-tag>
      <el-tag v-if="monitorMode" type="info" size="small" data-test="runtime-monitor-mode">{{ $t('runtimeImprovements.monitorReadOnly') }}</el-tag>
      <el-tag v-if="controlLinkBlocked && !offlineSimulation" type="warning" size="small" data-test="runtime-control-blocked">{{ $t('controlLink.paused') }}</el-tag>
      <el-tag v-if="mobileReadOnly" type="info" size="small" data-test="mobile-readonly">{{ $t('screenRuntime.mobileReadOnly') }}</el-tag>
      <template v-if="!offlineSimulation">
        <el-tag v-if="replayMode" type="warning" size="small" data-test="runtime-replay-mode">{{ $t('screenReplay.active', [formatTime(replayAt ?? 0)]) }}</el-tag>
        <el-tag v-else-if="resuming" type="info" size="small" data-test="runtime-resuming">{{ $t('screenRuntime.resuming') }}</el-tag>
        <span v-else-if="connected" class="runtime-live">{{ $t('screenRuntime.live') }}</span>
        <el-tag v-else type="warning" size="small">{{ $t('screenRuntime.reconnectingSnapshotRefresh') }}</el-tag>
      </template>
      <el-tag v-if="!isPreview && detail?.publishedRevision != null" class="tag-quiet" :type="undefined" :disable-transitions="true" size="small" data-test="runtime-version">{{ $t('screenRuntime.runtimeVersion', [detail.publishedRevision]) }}</el-tag>
      <DataTrustBadge v-if="boundIds.length && !replayMode" :state="dataTrustState" :last-success-at="lastSuccessAt" :count="missingCount" />
      <span class="spacer" />
      <el-button v-if="previewTargetId && previewDocument" @click="previewHome">{{ $t('screenRuntime.backToPreviewHome') }}</el-button>
      <slot name="toolbar" />
      <el-popover placement="bottom-end" :width="280" trigger="click" :title="$t('runtimeImprovements.screenOptions')">
        <template #reference><el-button :size="toolbarMode === 'embedded' ? 'small' : 'default'" data-test="runtime-more" :aria-label="$t('runtimeImprovements.screenOptions')">{{ $t('runtimeImprovements.more') }}</el-button></template>
        <div class="runtime-options">
          <el-tag v-if="usesAlarms" class="tag-quiet" :type="undefined" :disable-transitions="true" size="small" data-test="runtime-alarm-scope">{{ $t('screenMonitor.systemAlarms') }}</el-tag>
          <label class="runtime-zoom-option">
            <span>{{ $t('screenRuntime.screenZoom') }}</span>
            <el-select v-model="zoomChoice" :aria-label="$t('screenRuntime.screenZoom')" data-test="runtime-zoom">
              <el-option :label="$t('screenRuntime.fit')" value="fit" />
              <el-option v-for="z in zoomOptions" :key="z" :label="`${Math.round(z * 100)}%`" :value="z" />
            </el-select>
          </label>
          <el-button v-if="toolbarMode === 'embedded'" :loading="loading" :disabled="anyBusy" data-test="runtime-local-refresh" @click="refresh">{{ $t('runtimeImprovements.refreshScreen') }}</el-button>
          <el-button v-else :loading="loading" :disabled="anyBusy" data-test="runtime-refresh" @click="refresh">{{ $t('screenRuntime.refresh') }}</el-button>
          <el-button v-if="editLocation && !monitorMode" data-test="runtime-edit" @click="router.push(editLocation)">{{ $t('screenRuntime.editCurrentScreen') }}</el-button>
          <slot name="options" />
        </div>
      </el-popover>
    </div>
    <div v-if="hasStatus" class="runtime-status" data-test="runtime-status">
      <p v-if="versionDrift" class="runtime-status-item warn" data-test="runtime-version-drift">{{ versionDriftMessage }}</p>
      <p v-if="error" class="runtime-status-item danger" data-test="runtime-screen-error">{{ error }}</p>
      <p v-if="replayMode" class="runtime-status-item warn" data-test="runtime-replay-hint">{{ $t('screenReplay.alarmHint') }}</p>
      <p v-if="valueError" class="runtime-status-item danger" data-test="runtime-value-error">{{ valueError }}</p>
      <p v-if="alarmError" class="runtime-status-item danger" data-test="runtime-alarm-error">{{ alarmError }}</p>
      <p v-if="alarmLimited" class="runtime-status-item warn" data-test="runtime-alarm-limited">{{ $t('screenMonitor.alarmsLimited') }}</p>
      <p v-if="historyError" class="runtime-status-item danger" data-test="runtime-history-error">{{ historyError }}</p>
      <p v-if="oeeError" class="runtime-status-item danger" data-test="runtime-oee-error">{{ oeeError }}</p>
      <p v-if="library.error && usesLibrary" class="runtime-status-item danger" data-test="runtime-library-error">{{ library.error }}</p>
      <p v-if="deviceError && needsDeviceCatalog" class="runtime-status-item danger" data-test="runtime-device-error">{{ deviceError }}</p>
      <p v-if="tagError" class="runtime-status-item danger" data-test="runtime-tag-error">{{ tagError }}</p>
      <p v-if="pathSwitching" class="runtime-status-item warn" data-test="runtime-path-switching">{{ $t('screenUx.pathSwitching') }}</p>
      <p v-if="deniedCount" class="runtime-status-item danger" data-test="runtime-tag-denied">{{ $t('screenUx.tagsDenied', [deniedCount]) }}</p>
      <p v-if="acquisitionError" class="runtime-status-item warn" data-test="runtime-acquisition-error">
        <span>{{ acquisitionError }}</span>
        <el-button size="small" data-test="runtime-acquisition-retry" @click="loadAcquisition(true)">{{ $t('common.retry') }}</el-button>
      </p>
      <p v-if="unverifiedCount" class="runtime-status-item warn" data-test="runtime-quality">{{ $t('screenUx.unverifiedTags', [unverifiedCount]) }}</p>
      <p v-if="sequenceError" class="runtime-status-item danger" data-test="runtime-sequence-error">{{ sequenceError }}</p>
      <p v-if="recipeError" class="runtime-status-item danger" data-test="runtime-recipe-error">{{ recipeError }}</p>
      <p v-if="commandError" class="runtime-status-item danger" data-test="runtime-command-error">{{ commandError }}</p>
      <p v-if="controlLinkBlocked && !offlineSimulation" class="runtime-status-item warn" data-test="runtime-control-link-blocked">{{ controlLinkMessage }}</p>
      <p v-if="newerRevision" class="runtime-status-item info" data-test="runtime-new-version">
        <span>{{ $t('screenRuntime.newVersion', [newerRevision]) }}</span>
        <span class="tiny">{{ $t('screenHandoff.controlsPaused') }}</span>
        <el-button size="small" data-test="runtime-reload-version" @click="load()">{{ $t('screenRuntime.reloadVersion') }}</el-button>
      </p>
    </div>
    <div v-if="sequenceWatches.length" class="runtime-sequence-runs" data-test="runtime-sequence-runs">
      <div v-for="item in sequenceWatches" :key="item.runId" class="runtime-sequence-run" :data-test="`runtime-sequence-run-${item.runId}`">
        <span>{{ item.text }}</span>
        <el-button size="small" link data-test="runtime-sequence-view" @click="viewSequenceRun(item.runId)">{{ $t('hmi.sequenceViewFlow') }}</el-button>
        <el-button v-if="item.abortable && !mobileReadOnly" size="small" link type="danger" data-test="runtime-sequence-abort" @click="abortSequenceRun(item)">{{ $t('hmi.sequenceAbort') }}</el-button>
      </div>
    </div>
    <CommandReceipt v-if="receiptId" :id="receiptId" />
    <ControlConfirmDialog ref="confirmDialog" />
    <ScreenTrendDialog v-model="trendVisible" :title="trendTitle" :series="trendSeries" :unavailable="historyUnavailable" />
    <RecipeDownloadDialog v-model="recipeDialogVisible" :recipe="recipeTarget" @completed="onRecipeDownloaded" />
    <div v-if="document" ref="stage" v-loading="loading" class="runtime-stage" :class="{ fill: fill, touch: isMobile }" :data-zoom="zoom" data-test="runtime-stage">
      <ScreenCanvas
        :document="document" :highlight-tag-ids="highlightTagIds" :values="values" :sample-max-age="sampleMaxAge"
        :history="history" :alarm-events="alarmEvents" :alarm-unavailable="alarmUnavailable" :alarm-limited="alarmLimited"
        :history-unavailable="historyUnavailable" :oee-unavailable="oeeUnavailable" :tag-meta="tagMeta" :oee="oeeByLine"
        :zoom="zoom" :viewport="viewport" :library="runtimeLibrary" :library-failed="usesLibrary && !!library.error"
        :can-command="canCommandTag" :control-busy="readOnly" :replay-at="replayMode ? replayAt : null"
        :lockouts="tagLockoutsMap"
        :busy-node-ids="busyNodeIds" :command-feedback="commandFeedback" :recipe-templates="recipeTemplates" :recipes="recipes"
        :can-recipe="canControlRecipeTemplate" :render-tick="renderTick" :on-render-cost="handleRenderCost"
        @activate="activate" @command="activateCommand" @momentary="activateMomentary"
        @trend="openTrend" @trend-tag="openTagTrend" @recipe="openRecipeDownload" />
    </div>
    <el-empty v-else-if="!loading && !error" :description="$t('screenRuntime.noScreenToRun')" />
    <Teleport to="body">
    <div v-if="popupVisible && popupId" class="runtime-popup" role="dialog" aria-modal="false" :aria-labelledby="popupLabelId" data-test="runtime-popup" :style="{ left: `${popupPos.x}px`, top: `${popupPos.y}px` }">
      <div class="runtime-popup-head" @pointerdown="startPopupMove">
        <strong :id="popupLabelId" data-test="runtime-popup-title">{{ popupTitle || $t('screenRuntime.loadingScreen') }}</strong>
        <button type="button" class="runtime-popup-close" :aria-label="$t('screenUx.closeDialog')" @click="popupVisible = false">×</button>
      </div>
      <div class="runtime-popup-body">
        <ScreenRuntime
          v-if="popupId" :key="popupId" :screen-id="popupId" :preview="isPreview" :published-preview="publishedPreview"
          :as-of-ts="asOfTs" :historic-revision="null" :depth="depth + 1" :monitor-mode="monitorMode"
          :replay-at="replayMode ? replayAt : null" toolbar-mode="embedded"
          :navigate-mode="navigateMode === 'tabs' ? 'tabs' : 'router'" @navigate="onPopupNavigate" @screen-loaded="onPopupLoaded" />
      </div>
    </div>
    </Teleport>
  </div>
</template>

<script setup lang="ts">
import ControlConfirmDialog from './ControlConfirmDialog.vue'
import { isMomentaryPressBlockedByConfirm } from '../screens/momentaryConfirm'
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { attachPinch, controlBlockedOnMobile, isMobile, isMobileClient, loadClientPolicy, mobileControl } from '../mobile'
const confirmDialog = ref<InstanceType<typeof ControlConfirmDialog> | null>(null)
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import ScreenCanvas from './ScreenCanvas.vue'
import DataTrustBadge from './DataTrustBadge.vue'
import { deriveDataTrustState } from './dataTrust'
import type { WorkspaceTrustSnapshot } from '../screens/workspaceTrust'
import { isSampleStale } from './sampleFreshness'
import { commandFeedbackKey, feedbackForCommandError, feedbackForCommandResult, type CommandFeedbackState } from './commandFeedback'
import ScreenTrendDialog from './ScreenTrendDialog.vue'
import RecipeDownloadDialog from './RecipeDownloadDialog.vue'
import { screenApi } from '../api/screens'
import { annunciatorApi } from '../api/annunciators'
import { realtimeApi, historyApi, deviceApi } from '../api'
import { recipeApi, type Recipe, type RecipeDownload } from '../api/recipes'

import CommandReceipt from './CommandReceipt.vue'
import { createCommandId } from '../api/commandTypes'
import { commandErrorMessage, errorMessage } from '../api/http'
import { controlApi, type ControlCheck, type ControlRun } from '../api/control'
import { lockoutBlocks, lockoutKindLabel, lockoutsFor, useActiveLockouts } from '../composables/useControlLockouts'
import { notifySubmittedForApproval } from '../composables/pendingApprovalToast'
import { describeSequenceRun } from '../composables/sequenceRunFeedback'
import { calcJobApi } from '../api/calcJobs'
import type { ScreenDetail, ScreenDocument, ScreenNode } from '../screens/model'
import { expandNodes } from '../screens/model'
import { seriesColor } from '../screens/chartColors'
import { runtimeReturnPath, screenRunLocation, trailIds } from '../screens/navigation'
import { useLibraryStore } from '../stores/library'
import type { HistoryPoint, TagValue } from '../types'
import { useAuthStore } from '../stores/auth'
import { can, canGlobal } from '../access/policies'
import { hubState as realtimeHubState, onHubEvent, onHubReconnected, onTagSubscriptionStateChange, retryDeniedSubscriptions, subscribeTags, tagSubscriptionState, type TagSubscription } from '../realtime/hub'
import { useControlLink } from '../realtime/controlLink'
import { createFrameBatcher } from '../realtime/frameBatcher'
import { usePolling } from '../composables/usePolling'
import { derivePagePresence, isForbiddenError, useBrowserOnline } from '../composables/pagePresence'
import { shouldRefreshScreenSnapshot } from './screenSnapshot'
import { useNowTicker } from '../composables/useNowTicker'
import { useScreenCatalogs } from '../screens/useScreenCatalogs'
import { useScreenAuxData } from '../screens/useScreenAuxData'
import { tr } from '../i18n'
import { formatTime } from '../utils'
import { isAcquisitionPathSwitching } from '../composables/acquisitionPathHint'
import type { DeviceAcquisitionInfo } from '../types'

// 多个运行区域/弹窗共享发布版本查询，避免每个区域各自轮询画面目录。
let publishedCache: { at: number; items: { id: number; publishedRevision: number | null }[] } | null = null
let publishedInflight: Promise<{ id: number; publishedRevision: number | null }[]> | null = null
async function publishedRevisions(): Promise<{ id: number; publishedRevision: number | null }[]> {
  if (publishedCache && Date.now() - publishedCache.at < 5000) return publishedCache.items
  if (!publishedInflight) {
    publishedInflight = screenApi.list(false)
      .then(list => {
        const items = list.map(item => ({ id: item.id, publishedRevision: item.publishedRevision }))
        publishedCache = { at: Date.now(), items }
        return items
      })
      .finally(() => { publishedInflight = null })
  }
  return publishedInflight
}
const props = withDefaults(defineProps<{ screenId?: number; previewDocument?: ScreenDocument; previewName?: string; preview?: boolean; publishedPreview?: boolean; asOfTs?: number | null; historicRevision?: number | null; depth?: number
  // emit：导航与弹窗交给外层（运行布局的区域历史与浮动面板窗口）处理。
  // tabs：导航交给外层标签页宿主，弹窗仍在本实例内处理。
  navigateMode?: 'router' | 'emit' | 'tabs'; compact?: boolean; fill?: boolean; initialZoom?: number | 'fit'; editReturnTo?: string
  toolbarMode?: 'default' | 'embedded'; monitorMode?: boolean; replayAt?: number | null; autoRefresh?: boolean
  // 多页面宿主切换到其他标签时置为 true，关闭当前实例的浮动弹窗，避免残留到其他页面。
  suspended?: boolean; highlightTagIds?: number[]; expectedRevision?: number | null
  // 离线预览：用父组件生成的仿真快照运行，不订阅、不轮询、不读写任何真实设备。
  offlineSimulation?: boolean; simulationValues?: Record<number, TagValue> }>(), { expectedRevision: null, depth: 0, preview: false, publishedPreview: false, asOfTs: null, historicRevision: null, navigateMode: 'router', compact: false, fill: false, initialZoom: .75, toolbarMode: 'default', monitorMode: false, replayAt: null, autoRefresh: false, suspended: false, highlightTagIds: () => [], offlineSimulation: false, simulationValues: () => ({}) })
const emit = defineEmits<{ navigate: [screenId: number]; popup: [screenId: number]; 'screen-loaded': [screen: { id: number; name: string; tagIds: number[]; publishedRevision: number | null } | null]; 'data-trust': [snapshot: WorkspaceTrustSnapshot]; 'render-cost': [ms: number] }>()
const route = useRoute(), router = useRouter(), auth = useAuthStore()
const { blocked: controlLinkBlocked, message: controlLinkMessage } = useControlLink()
const highlightTagIds = computed(() => props.highlightTagIds ?? [])
const commandError = ref('')
const detail = ref<ScreenDetail | null>(null), loading = ref(false), error = ref(''), valueError = ref('')
// 从后台标签切回时画面仍显示暂停前的快照；首个快照到达前用这个标记，避免把旧值当成当前值。
const resuming = ref(false)
const newerRevision = ref<number | null>(null)
// 画面列表点「运行 Vn」带到运行页的版本号与实际发布版本不一致时的说明。
const versionDrift = ref<{ expected: number; actual: number } | null>(null)
const versionDriftMessage = computed(() => {
  const drift = versionDrift.value
  if (!drift) return ''
  return drift.actual > drift.expected
    ? tr('screenRuntime.expectedVersionNewer', [drift.expected, drift.actual])
    : tr('screenRuntime.expectedVersionOlder', [drift.expected, drift.actual])
})
let revisionTimer: ReturnType<typeof setInterval> | undefined

// 缩放：固定比例或“适应”（按区域大小等比缩放，窗口/区域尺寸变化时自动重算）。
const zoomChoice = ref<number | 'fit'>(props.initialZoom), stage = ref<HTMLDivElement>(), stageSize = reactive({ w: 0, h: 0 })
const zoom = computed(() => {
  if (zoomChoice.value !== 'fit') return zoomChoice.value
  const doc = document.value; if (!doc || !stageSize.w) return .75
  return Math.max(.1, Math.min((stageSize.w - 4) / doc.width, (stageSize.h > 40 ? (stageSize.h - 4) / doc.height : Infinity), 3))
})
let resizeObserver: ResizeObserver | undefined, detachPinch: (() => void) | undefined, detachScroll: (() => void) | undefined
const zoomOptions = computed(() => { const base = [.5, .75, 1, 1.25, 1.5]; const z = zoomChoice.value; return typeof z === 'number' && !base.includes(z) ? [...base, z].sort((a, b) => a - b) : base })
const mobileReadOnly = computed(() => isMobileClient.value && !mobileControl.value && !isPreview.value && can(auth.user, 'Control'))
if (isMobile.value && props.initialZoom !== 'fit' && !props.depth) zoomChoice.value = 'fit'
const viewport = reactive({ x: 0, y: 0, width: 0, height: 0 })
function updateViewport(el: HTMLDivElement): void {
  const z = zoom.value || 1
  viewport.x = el.scrollLeft / z
  viewport.y = el.scrollTop / z
  viewport.width = el.clientWidth / z
  viewport.height = el.clientHeight / z
}
watch(stage, el => {
  resizeObserver?.disconnect(); detachPinch?.(); detachScroll?.(); detachPinch = undefined; detachScroll = undefined
  if (!el) return
  detachPinch = attachPinch(el, () => zoom.value, z => { zoomChoice.value = z })
  const onScroll = () => updateViewport(el)
  el.addEventListener('scroll', onScroll, { passive: true })
  detachScroll = () => el.removeEventListener('scroll', onScroll)
  resizeObserver = new ResizeObserver(() => { stageSize.w = el.clientWidth; stageSize.h = el.clientHeight; updateViewport(el) }); resizeObserver.observe(el)
  updateViewport(el)
})
const values = reactive<Record<number, TagValue>>({}), popupId = ref<number>(), popupVisible = ref(false)
// 每次刷新写值后递增，ScreenCanvas 以它为准测量「从值变化到 DOM 补丁完成」的实测刷新耗时。
const renderTick = ref(0)
function handleRenderCost(ms: number): void { emit('render-cost', ms) }
function applySimulationValues(snapshot: Record<number, TagValue> | undefined = props.simulationValues): void {
  for (const key of Object.keys(values)) delete values[Number(key)]
  for (const value of Object.values(snapshot ?? {})) values[value.tagId] = value
  samplesReady.value = true; valueError.value = ''; renderTick.value++
}
const popupTitle = ref(''), popupPos = reactive({ x: 48, y: 64 }), samplesReady = ref(false), receivedSinceReconnect = ref(true)
const deniedTagIds = ref<Set<number>>(new Set())
let disposeSubscriptionState: (() => void) | undefined
function setDeniedTag(tagId: number, denied: boolean): void {
  if (deniedTagIds.value.has(tagId) === denied) return
  const next = new Set(deniedTagIds.value)
  if (denied) next.add(tagId)
  else next.delete(tagId)
  deniedTagIds.value = next
}
const { now } = useNowTicker()
const popupLabelId = `runtime-popup-title-${props.depth}`
const busyNodeIds = ref<string[]>([])
const commandFeedback = ref<Record<string, { state: CommandFeedbackState | 'pending' | 'ok'; text: string }>>({})
const anyBusy = computed(() => busyNodeIds.value.length > 0)
function nodeIsBusy(id: string): boolean { return busyNodeIds.value.includes(id) }
function setNodeBusy(id: string, on: boolean): void {
  busyNodeIds.value = on ? [...new Set([...busyNodeIds.value, id])] : busyNodeIds.value.filter(item => item !== id)
}
function setFeedback(id: string, state: CommandFeedbackState | 'pending' | 'ok', text: string): void {
  commandFeedback.value = { ...commandFeedback.value, [id]: { state, text } }
}
function feedbackText(state: CommandFeedbackState | 'pending' | 'ok', mode: 'write' | 'momentary', readBack?: number | null): string {
  if (state === 'pending') return tr('screenRuntime.dualApprovalPending')
  if (state === 'ok') return tr('screenUx.readBack', [readBack ?? ''])
  if (state === 'rejected' && mode === 'momentary') return tr('screenUx.rejected')
  return tr(commandFeedbackKey(state))
}
function clearFeedback(id: string): void {
  if (!commandFeedback.value[id]) return
  const next = { ...commandFeedback.value }
  delete next[id]
  commandFeedback.value = next
}
// 连接状态来自共享连接模块；画面可有多个实例（主画面 + 最多 3 层弹窗）共用一条连接
const hubState = realtimeHubState()
const connected = computed(() => hubState.value === 'connected')
const receiptId = ref<string | null>(null)
const previewTargetId = ref<number>()
const isHistorical = computed(() => (props.asOfTs != null && Number.isFinite(props.asOfTs)) || (props.historicRevision != null && props.historicRevision > 0))
const isPreview = computed(() => props.preview || props.publishedPreview || !!props.previewDocument || isHistorical.value)
const replayMode = computed(() => props.replayAt != null && Number.isFinite(props.replayAt))
const readOnly = computed(() => isPreview.value || props.monitorMode || replayMode.value || mobileReadOnly.value || newerRevision.value != null)
const stalePublication = computed(() => newerRevision.value != null)
function blockStale(): boolean {
  if (!stalePublication.value) return false
  commandError.value = tr('screenHandoff.reloadFirst')
  return true
}
const referenceNow = computed(() => replayMode.value ? props.replayAt! : now.value)
const draftPreview = computed(() => isPreview.value && !props.publishedPreview)
const editLocation = computed(() => {
  const screenId = detail.value?.id ?? props.screenId
  if (isPreview.value || screenId == null || !canGlobal(auth.user, 'Configure')) return null
  const source = props.editReturnTo ?? (route.path.startsWith('/console') ? `/screens/${screenId}` : route.fullPath)
  return { path: `/config/screens/${screenId}`, query: { returnTo: runtimeReturnPath(source, screenId) ?? `/screens/${screenId}` } }
})
const document = computed(() => previewTargetId.value ? detail.value?.document : props.previewDocument ?? detail.value?.document)
watch(zoom, () => { if (stage.value) updateViewport(stage.value) })
let generation = 0, disposed = false
let pollingGeneration: number | undefined
let lastSnapshot = 0
let subscription: TagSubscription | undefined
let subscriptionSeq = 0
let disposeReconnected: (() => void) | undefined
let disposePublished: (() => void) | undefined

const library = useLibraryStore()
const runtimeLibrary = computed(() => draftPreview.value ? library.items : [])
const runtimeNodes = computed(() => expandNodes(document.value?.nodes ?? [], runtimeLibrary.value))
const usesLibrary = computed(() => draftPreview.value && (document.value?.nodes ?? []).some(n => n.type === 'template' || !!n.symbol?.startsWith('user:')))
const catalogs = useScreenCatalogs({ isDisposed: () => disposed, monitorMode: () => props.monitorMode, runtimeNodes })
const { devices, deviceError, tagsById, tagError, freshnessError, canControlBoundTag, needsDeviceCatalog, tagMeta, sampleMaxAge, loadTags, loadDevices, deviceCatalogBlocks } = catalogs
const usesAlarms = computed(() => runtimeNodes.value.some(node => ['alarm-banner', 'alarm-list', 'alarm-stats'].includes(node.type)))
const boundIds = computed(() => [...new Set(runtimeNodes.value.flatMap(n => [n.tagId, n.alarmTagId, n.animation?.tagId, n.action.type === 'command' ? n.action.tagId : null, ...(n.commands ?? []).map(command => command.tagId), ...(n.tags ?? []), ...(n.componentBindings ?? []).map(binding => binding.tagId)].filter((x): x is number => !!x)))])
const { lockouts: activeLockouts } = useActiveLockouts()
const tagLockoutsMap = computed(() => {
  const map: Record<number, { kind: string; reason: string; placedBy?: string }[]> = {}
  for (const tagId of boundIds.value) {
    const tag = tagsById.value.get(tagId)
    const list = lockoutsFor({ id: tagId, deviceId: tag?.deviceId }, activeLockouts.value)
    if (list.length) map[tagId] = list.map(item => ({ kind: item.kind, reason: item.reason, placedBy: item.placedBy }))
  }
  return map
})
const lockoutSummaryCount = computed(() => {
  const ids = new Set<number>()
  for (const [tagId, list] of Object.entries(tagLockoutsMap.value)) if (list.length) ids.add(Number(tagId))
  return ids.size
})
// 画面与绑定测点一起上抛：多页面宿主用 tagIds 把全局未确认报警归到对应标签；
// 必须在 boundIds 之后注册，且 detail 或绑定变化都要重新告知（切画面/改绑定）。
watch([detail, boundIds], ([screen, ids]) => {
  emit('screen-loaded', screen ? { id: screen.id, name: screen.name, tagIds: [...ids], publishedRevision: screen.publishedRevision ?? null } : null)
}, { immediate: true })
const unverifiedCount = computed(() => {
  const ids = boundIds.value
  if (!ids.length) return 0
  let count = 0
  for (const id of ids) {
    const sample = values[id]
    if (!sample) { if (samplesReady.value) count++; continue }
    const maxAge = sampleMaxAge.value[id] ?? 15000
    if (sample.quality !== 'Good' || !Number.isFinite(sample.value) || isSampleStale(sample.ts, referenceNow.value, maxAge)) count++
  }
  return count
})
const missingCount = computed(() => boundIds.value.filter(id => values[id] == null).length)
const deniedCount = computed(() => boundIds.value.filter(id => deniedTagIds.value.has(id)).length)
const anyBadQuality = computed(() => boundIds.value.some(id => values[id] && values[id]!.quality !== 'Good'))
const anySimulated = computed(() => boundIds.value.some(id => values[id]?.simulated === true))
const anyStale = computed(() => boundIds.value.some(id => {
  const sample = values[id]
  if (!sample) return false
  const maxAge = sampleMaxAge.value[id] ?? 15000
  return isSampleStale(sample.ts, referenceNow.value, maxAge)
}))
const lastSuccessAt = computed(() => boundIds.value.reduce((max, id) => Math.max(max, values[id]?.ts ?? 0), 0) || null)
const dataTrustState = computed(() => deriveDataTrustState({
  hasValue: boundIds.value.some(id => values[id] != null),
  quality: anyBadQuality.value ? 'Bad' : 'Good',
  stale: anyStale.value,
  connected: connected.value,
  unreadCount: missingCount.value,
  unverified: !!freshnessError.value,
  receivedSinceReconnect: receivedSinceReconnect.value,
  simulated: anySimulated.value
}))
// 多标签宿主用这份快照在后台标签上保留“暂停前最后一帧”的可信状态；
// 订阅暂停后宿主会忽略新事件，切回时 load()/resubscribe() 会重新把状态刷成最新。
watch(dataTrustState, state => {
  emit('data-trust', { state, lastSuccessAt: lastSuccessAt.value, missing: missingCount.value })
}, { immediate: true })
// 统一存在态（与测点表/报警/趋势共用 pagePresence）：未授权、加载、空、失联、过期都以根节点 data-presence 暴露。
const loadForbidden = ref(false)
const online = useBrowserOnline(() => {
  if (!disposed && document.value && !replayMode.value && boundIds.value.length) void poll()
})
const pagePresence = computed(() => derivePagePresence({
  loading: loading.value,
  hasData: !!document.value,
  error: error.value || undefined,
  forbidden: loadForbidden.value,
  stale: !!document.value && (dataTrustState.value === 'stale' || dataTrustState.value === 'unverified' || dataTrustState.value === 'disconnected' || dataTrustState.value === 'partial'),
  disconnected: !!document.value && !online.value
}))
const acquisitionByDevice = ref<Record<number, DeviceAcquisitionInfo>>({})
const acquisitionError = ref('')
let lastAcquisitionLoad = 0
async function loadAcquisition(force = false): Promise<void> {
  if (replayMode.value || isPreview.value) { acquisitionError.value = ''; return }
  if (!force && Date.now() - lastAcquisitionLoad < 5000) return
  try {
    const rows = await deviceApi.acquisition()
    if (disposed) return
    acquisitionByDevice.value = Object.fromEntries(rows.map(row => [row.deviceId, row]))
    lastAcquisitionLoad = Date.now()
    acquisitionError.value = ''
  } catch (error) {
    if (disposed) return
    acquisitionError.value = errorMessage(error, tr('screenUx.acquisitionUnknown'))
  }
}
const pathSwitching = computed(() => {
  if (replayMode.value || isPreview.value) return false
  for (const id of boundIds.value) {
    const tag = tagsById.value.get(id)
    if (tag?.deviceId == null) continue
    const sample = values[id]
    if (sample?.quality === 'Good') continue
    if (isAcquisitionPathSwitching(acquisitionByDevice.value[tag.deviceId], referenceNow.value)) return true
  }
  return false
})
// 历史、报警、OEE、配方与顺控按画面引用按需拉取；失败只影响对应图元/控件。
const aux = useScreenAuxData({ isDisposed: () => disposed, generation: () => generation, runtimeNodes, replayAt: () => replayMode.value ? props.replayAt! : null })
const { history, alarmEvents, alarmLimited, oeeByLine, recipeTemplates, recipes, sequences, scriptJobs,
  alarmError, historyError, oeeError, recipeError, sequenceError, scriptError,
  alarmUnavailable, historyUnavailable, oeeUnavailable,
  lineTagIds, reset: resetAux,
  loadHistory, loadAlarms, loadAll: loadAux, startTimers: startAuxTimers, stopTimers: stopAuxTimers } = aux
// 运行端异常上报：同一画面同一类型每次运行会话只报一次，服务端再做 30 秒节流并写健康/审计。
type RuntimeReportKind = 'loadFailed' | 'requiresRepublish' | 'valueReadFailed' | 'tagCatalogFailed' | 'alarmLoadFailed' | 'historyLoadFailed' | 'deviceCatalogFailed' | 'connectionLost' | 'clientError'
const reportedRuntime = new Set<string>()
function reportRuntime(kind: RuntimeReportKind, message: string): void {
  const screenId = previewTargetId.value ?? props.screenId
  if (!screenId || isPreview.value || replayMode.value || disposed || !message) return
  const key = `${screenId}:${kind}`
  if (reportedRuntime.has(key)) return
  reportedRuntime.add(key)
  void screenApi.reportRuntime(screenId, kind, message, detail.value?.publishedRevision ?? null).catch(() => { /* 上报失败不阻塞运行 */ })
}
watch(valueError, message => { if (message) reportRuntime('valueReadFailed', message) })
watch(tagError, message => { if (message) reportRuntime('tagCatalogFailed', message) })
watch(deviceError, message => { if (message && needsDeviceCatalog.value) reportRuntime('deviceCatalogFailed', message) })
watch(alarmError, message => { if (message) reportRuntime('alarmLoadFailed', message) })
watch(historyError, message => { if (message) reportRuntime('historyLoadFailed', message) })
watch(connected, (value, previous) => {
  if (value || !previous) return
  reportRuntime('connectionLost', tr('screenRuntime.reconnectingSnapshotRefresh'))
  if (!props.suspended && !replayMode.value) void poll()
})
const hasStatus = computed(() => !!(replayMode.value || error.value || valueError.value || alarmError.value || alarmLimited.value || historyError.value || oeeError.value || (library.error && usesLibrary.value) || (deviceError.value && needsDeviceCatalog.value) || tagError.value || pathSwitching.value || acquisitionError.value || unverifiedCount.value || deniedCount.value || sequenceError.value || recipeError.value || commandError.value || newerRevision.value || versionDrift.value || (controlLinkBlocked.value && !props.offlineSimulation)))
watch(boundIds, () => { if (props.suspended || props.offlineSimulation) return; void resubscribe(); void poll() })
watch(() => props.simulationValues, snapshot => { if (props.offlineSimulation && !disposed) applySimulationValues(snapshot) })
watch(lineTagIds, () => { void loadHistory() })
let replayAuxAt = 0
watch(() => props.replayAt, async (at, previous) => {
  if (disposed) return
  if (at == null) {
    replayAuxAt = 0
    if (previous != null && document.value) await load()
    return
  }
  if (previous == null) {
    releaseAllJogs()
    subscription?.dispose(); subscription = undefined; subscriptionSeq++
  }
  const jumped = previous == null || Math.abs(at - previous) >= 10000
  if (jumped || Date.now() - replayAuxAt >= 5000) {
    replayAuxAt = Date.now()
    await Promise.all([poll(), loadAux(false)])
  } else {
    await poll()
  }
})

// 订阅推送可能在一帧内到达数百个测点：先入队，按动画帧合并写入响应式 values，
// 一帧只触发一轮依赖更新。首屏快照/回放仍直接 applyValue，不必等下一帧。
const valueBatcher = createFrameBatcher<TagValue>((batch) => {
  if (disposed || !batch.length) return
  let applied = false
  for (const value of batch) {
    if (tagSubscriptionState(value.tagId) === 'denied') continue
    if (!values[value.tagId] || value.ts >= values[value.tagId]!.ts) {
      values[value.tagId] = value
      applied = true
    }
  }
  if (applied) { receivedSinceReconnect.value = true; renderTick.value++ }
})
function applyValue(value: TagValue): void {
  if (!disposed && tagSubscriptionState(value.tagId) !== 'denied' && (!values[value.tagId] || value.ts >= values[value.tagId]!.ts)) {
    values[value.tagId] = value
    receivedSinceReconnect.value = true
  }
}
function queueValue(value: TagValue): void {
  if (!disposed && tagSubscriptionState(value.tagId) !== 'denied') valueBatcher.push(value)
}

// 共享连接按 tagId 只回传本画面订阅的测点；订阅走引用计数，
// 多个画面（主画面 + 弹窗）订阅同一测点时互不干扰，离开时只释放自己那份。
async function resubscribe(): Promise<void> {
  if (disposed || props.offlineSimulation) return
  if (replayMode.value) {
    subscription?.dispose(); subscription = undefined; subscriptionSeq++
    return
  }
  const seq = ++subscriptionSeq, currentGeneration = generation
  const next = await subscribeTags(boundIds.value, value => {
    if (currentGeneration === generation) queueValue(value)
  })
  if (disposed || seq !== subscriptionSeq || currentGeneration !== generation) { next.dispose(); return }
  // 先订阅新的再释放旧的：画面切换时重叠测点不会出现取消/重订抖动
  subscription?.dispose()
  subscription = next
  refreshDeniedTags()
}
function refreshDeniedTags(): void {
  const next = new Set<number>()
  for (const id of boundIds.value) {
    if (tagSubscriptionState(id) !== 'denied') continue
    next.add(id)
    delete values[id]
  }
  deniedTagIds.value = next
}
function canCommandTag(tagId: number | null): boolean { return !controlLinkBlocked.value && !replayMode.value && canControlBoundTag(tagId) }
// 配方控件按模板区域及全部参数测点的控制权限预判；服务端在预检查与下发时再次完整校验。
function canControlRecipeTemplate(templateId: number): boolean {
  if (props.monitorMode || replayMode.value || controlBlockedOnMobile() || controlLinkBlocked.value) return false
  const template = recipeTemplates.value.find(item => item.id === templateId)
  if (!template || !can(auth.user, 'Control', template.areaId)) return false
  return template.parameters.every(parameter => canControlBoundTag(parameter.tagId))
}
// 趋势详情弹窗：画布十字线点击、趋势图键盘回车或历史表格行双击打开。
interface TrendSeriesView { tagId: number; name: string; unit: string; color: string; points: HistoryPoint[] }
const trendVisible = ref(false), trendTitle = ref(''), trendTags = ref<number[]>([]), trendDecimals = ref(2)
const trendSeries = computed<TrendSeriesView[]>(() => trendTags.value.map((id, index) => ({
  tagId: id, name: tagMeta.value[id]?.name ?? `#${id}`, unit: tagMeta.value[id]?.unit ?? '', color: seriesColor(index), points: history[id] ?? []
})))
function openTrend(node: ScreenNode): void {
  const tags = node.tags ?? []
  if (!tags.length) return
  trendTags.value = tags; trendDecimals.value = node.decimals
  trendTitle.value = node.text ? `${node.text} · ${tr('hmi.trend')}` : tr('hmi.trend')
  trendVisible.value = true
}
function openTagTrend(node: ScreenNode, tagId: number): void {
  trendTags.value = [tagId]; trendDecimals.value = node.decimals
  const name = tagMeta.value[tagId]?.name ?? `#${tagId}`
  trendTitle.value = `${node.text ? `${node.text} · ` : ''}${name} · ${tr('hmi.trend')}`
  trendVisible.value = true
}
const recipeDialogVisible = ref(false), recipeTarget = ref<Recipe | null>(null)
let recipePollTimer: number | undefined
function openRecipeDownload(_node: ScreenNode, recipeId: number): void {
  if (blockStale()) return
  if (controlLinkBlocked.value) { commandError.value = controlLinkMessage.value; return }
  if (replayMode.value) { commandError.value = tr('screenReplay.readOnly'); return }
  if (isPreview.value) { commandError.value = tr('screenRuntime.previewModeHint'); return }
  if (props.monitorMode) { commandError.value = tr('runtimeImprovements.monitorReadOnly'); return }
  if (controlBlockedOnMobile()) { commandError.value = tr('screenRuntime.mobileControlBlocked'); return }
  const recipe = recipes.value.find(item => item.id === recipeId)
  if (!recipe) { recipeError.value = tr('hmi.recipeUnavailable'); return }
  if (!can(auth.user, 'Control', recipe.areaId)) { commandError.value = tr('hmi.recipeDenied'); return }
  recipeTarget.value = recipe; recipeDialogVisible.value = true
}
function onRecipeDownloaded(download: RecipeDownload): void {
  if (['Pending', 'Running'].includes(download.status)) void watchRecipeDownload(download.id)
}
async function watchRecipeDownload(id: number): Promise<void> {
  const deadline = Date.now() + 30000
  const tick = async (): Promise<void> => {
    if (disposed || Date.now() > deadline) return
    try {
      const download = await recipeApi.downloadStatus(id)
      if (['Completed', 'Failed', 'PartiallyApplied', 'Aborted', 'Rejected'].includes(download.status)) {
        if (download.status === 'Completed') ElMessage.success(tr('hmi.recipeCompleted'))
        else ElMessage.warning(download.message || tr('hmi.recipeUnfinished', [download.statusLabel]))
        await poll(); return
      }
    } catch { /* 轮询期间忽略瞬时错误，下一次继续 */ }
    recipePollTimer = window.setTimeout(() => void tick(), 2000)
  }
  window.clearTimeout(recipePollTimer)
  recipePollTimer = window.setTimeout(() => void tick(), 1500)
}
// 脚本动作：只运行已发布任务，区域控制权限由服务端复核。
async function startScript(node: ScreenNode): Promise<void> {
  if (blockStale()) return
  if (controlLinkBlocked.value) { commandError.value = controlLinkMessage.value; return }
  if (isPreview.value) { commandError.value = tr('screenRuntime.previewModeHint'); return }
  if (props.monitorMode) { commandError.value = tr('runtimeImprovements.monitorReadOnly'); return }
  if (nodeIsBusy(node.id)) return
  const job = scriptJobs.value.find(item => item.id === node.action.jobId)
  if (!job || !job.publishedRevision) { commandError.value = scriptError.value || tr('hmi.scriptUnavailable'); return }
  if (!can(auth.user, 'Control', job.areaId)) { commandError.value = tr('hmi.scriptDenied'); return }
  if (controlBlockedOnMobile()) { commandError.value = tr('screenRuntime.mobileControlBlocked'); return }
  try { await ElMessageBox.confirm(tr('hmi.scriptConfirm', [job.name, node.action.value]), tr('hmi.scriptAction'), { type: 'warning', confirmButtonText: tr('hmi.confirm'), cancelButtonText: tr('hmi.cancel') }) }
  catch { return }
  setNodeBusy(node.id, true); commandError.value = ''; setFeedback(node.id, 'pending', tr('screenUx.pending'))
  try {
    await calcJobApi.invoke(job.id, node.action.value)
    setFeedback(node.id, 'ok', tr('screenUx.done'))
    ElMessage.success(tr('hmi.scriptDone', [job.name]))
  } catch (e) { commandError.value = commandErrorMessage(e, tr('hmi.scriptFailed')); setFeedback(node.id, 'rejected', tr('screenUx.rejected')); ElMessage.error({ message: commandError.value, duration: 5000, showClose: true }) }
  finally { setNodeBusy(node.id, false) }
}
// 顺控动作：确认后走服务端顺控启动端点（区域控制权限、审批与审计由服务端执行）。
async function startSequence(node: ScreenNode): Promise<void> {
  if (blockStale()) return
  if (controlLinkBlocked.value) { commandError.value = controlLinkMessage.value; return }
  if (isPreview.value) { commandError.value = tr('screenRuntime.previewModeHint'); return }
  if (props.monitorMode) { commandError.value = tr('runtimeImprovements.monitorReadOnly'); return }
  if (nodeIsBusy(node.id)) return
  const sequence = sequences.value.find(item => item.id === node.action.sequenceId)
  if (!sequence) { commandError.value = tr('hmi.sequenceUnavailable'); return }
  if (!can(auth.user, 'Control', sequence.areaId)) { commandError.value = tr('hmi.sequenceDenied'); return }
  if (controlBlockedOnMobile()) { commandError.value = tr('screenRuntime.mobileControlBlocked'); return }
  try { await ElMessageBox.confirm(tr('hmi.sequenceConfirm', [sequence.name, sequence.steps.length]), tr('hmi.sequence'), { type: 'warning', confirmButtonText: tr('hmi.confirm'), cancelButtonText: tr('hmi.cancel') }) }
  catch { return }
  setNodeBusy(node.id, true); commandError.value = ''; setFeedback(node.id, 'pending', tr('screenUx.pending'))
  try {
    const result = await controlApi.start(sequence.id)
    if (result.pending) {
      setFeedback(node.id, 'pending', tr('hmi.sequencePending'))
      notifySubmittedForApproval(tr('hmi.sequencePending'), router)
    } else if (result.runId) {
      setFeedback(node.id, 'pending', tr('hmi.sequenceStepProgress', [1, sequence.steps.length]))
      ElMessage.success(tr('hmi.sequenceStarted', [result.runId]))
      watchSequenceRun(node.id, result.runId, sequence.name, sequence.steps.length)
    } else {
      setFeedback(node.id, 'pending', tr('screenUx.pending'))
      ElMessage.success(tr('hmi.sequenceStarted', [result.runId ?? '-']))
    }
  } catch (e) {
    commandError.value = commandErrorMessage(e, tr('hmi.sequenceFailed'))
    setFeedback(node.id, 'rejected', tr('screenUx.rejected'))
    ElMessage.error({ message: commandError.value, duration: 5000, showClose: true })
  } finally { setNodeBusy(node.id, false) }
}

type SequenceWatch = { nodeId: string; runId: number; name: string; totalSteps: number; text: string; abortable: boolean }
const sequenceWatches = ref<SequenceWatch[]>([])
function upsertSequenceWatch(entry: SequenceWatch): void {
  const list = sequenceWatches.value.filter(item => item.runId !== entry.runId)
  sequenceWatches.value = [...list, entry]
}
function applySequenceFeedback(nodeId: string, run: ControlRun, fallbackTotal: number): void {
  const feedback = describeSequenceRun(run)
  const total = feedback.totalSteps || fallbackTotal
  const current = feedback.currentStep?.name ?? String(Math.min(feedback.doneSteps + (feedback.running ? 1 : 0), total) || 1)
  if (feedback.failed) setFeedback(nodeId, 'rejected', tr('hmi.sequenceRunFailed', [run.message || feedback.currentStep?.message || '-']))
  else if (feedback.aborted) setFeedback(nodeId, 'rejected', tr('hmi.sequenceAborted'))
  else if (feedback.terminal) setFeedback(nodeId, 'ok', tr('screenUx.done'))
  else setFeedback(nodeId, 'pending', tr('hmi.sequenceStepProgress', [current, total]))
  upsertSequenceWatch({
    nodeId,
    runId: run.id,
    name: run.sequenceName,
    totalSteps: total,
    text: feedback.failed ? tr('hmi.sequenceRunFailed', [run.message || '-']) : feedback.aborted ? tr('hmi.sequenceAborted') : feedback.terminal ? tr('screenUx.done') : tr('hmi.sequenceStepProgress', [current, total]),
    abortable: feedback.running
  })
}
function watchSequenceRun(nodeId: string, runId: number, name: string, totalSteps: number): void {
  upsertSequenceWatch({ nodeId, runId, name, totalSteps, text: tr('hmi.sequenceStepProgress', [1, totalSteps]), abortable: true })
  void refreshSequenceRun(runId)
}
async function refreshSequenceRun(runId: number): Promise<void> {
  const watch = sequenceWatches.value.find(item => item.runId === runId)
  if (!watch) return
  try {
    const run = await controlApi.run(runId)
    applySequenceFeedback(watch.nodeId, run, watch.totalSteps)
  } catch {
    /* 下一次轮询再试，避免把启动成功误报成失败 */
  }
}
async function refreshSequenceRuns(): Promise<void> {
  const running = sequenceWatches.value.filter(item => item.abortable)
  await Promise.all(running.map(item => refreshSequenceRun(item.runId)))
}
function viewSequenceRun(runId: number): void {
  void router.push({ path: '/control', query: { tab: 'sequences', run: String(runId) } })
}
async function abortSequenceRun(item: SequenceWatch): Promise<void> {
  if (controlBlockedOnMobile()) { commandError.value = tr('screenRuntime.mobileControlBlocked'); return }
  try { await ElMessageBox.confirm(tr('controlView.stopsAfterCurrentWriteCompletes'), tr('controlView.abortRun', [item.runId]), { type: 'warning' }) } catch { return }
  try {
    await controlApi.abort(item.runId)
    await refreshSequenceRun(item.runId)
  } catch (e) {
    commandError.value = commandErrorMessage(e, tr('hmi.sequenceFailed'))
    ElMessage.error({ message: commandError.value, duration: 5000, showClose: true })
  }
}
usePolling(refreshSequenceRuns, 1000, { enabled: () => sequenceWatches.value.some(item => item.abortable) })

async function poll(): Promise<void> {
  if (props.offlineSimulation) return
  if (pollingGeneration === generation || !document.value || disposed) return
  if (replayMode.value) { await pollReplay(); return }
  const ids = boundIds.value
  if (!ids.length) return
  const currentGeneration = generation
  pollingGeneration = currentGeneration
  try {
    const incoming = await realtimeApi.get(ids)
    if (generation === currentGeneration && !disposed) {
      for (const value of incoming) applyValue(value)
      if (incoming.length) receivedSinceReconnect.value = true
      lastSnapshot = Date.now()
      valueError.value = ''
      samplesReady.value = true
      void loadAcquisition()
    }
  } catch (e) {
    if (generation === currentGeneration && !disposed) valueError.value = errorMessage(e, tr('screenRuntime.valueReadFailed'))
  } finally { if (pollingGeneration === currentGeneration) pollingGeneration = undefined }
}
// 历史复盘：按回放时刻取每个测点最后一条历史采样；ts 使用回放时刻，sourceTs 保留真实采样时间。
let replayPollSeq = 0
async function pollReplay(): Promise<void> {
  const at = props.replayAt
  if (at == null || !document.value || disposed) return
  const seq = ++replayPollSeq
  const ids = boundIds.value
  const currentGeneration = generation
  try {
    const result = ids.length ? await historyApi.snapshot(ids, at) : { ts: at, items: [] }
    if (seq !== replayPollSeq || generation !== currentGeneration || disposed) return
    for (const key of Object.keys(values)) delete values[Number(key)]
    for (const item of result.items) {
      const quality: TagValue['quality'] = item.value == null ? 'Bad' : item.quality ?? 'Bad'
      values[item.tagId] = {
        tagId: item.tagId,
        value: item.value ?? 0,
        quality,
        ts: at,
        sourceTs: item.sourceTs ?? null,
        error: item.error ?? (item.value == null ? tr('screenReplay.noData') : null),
        text: item.text ?? null,
        simulated: item.simulated === true
      }
    }
    samplesReady.value = true
    valueError.value = ''
  } catch (e) {
    if (generation === currentGeneration && !disposed) valueError.value = errorMessage(e, tr('screenReplay.loadFailed'))
  }
}
function refresh(): void { void retryDeniedSubscriptions(); void load(true) }
async function checkNewerRevision(): Promise<void> {
  if (replayMode.value) return
  const screenId = previewTargetId.value ?? props.screenId
  if (isPreview.value || !screenId) return
  try {
    const latest = (await publishedRevisions()).find(item => item.id === screenId)?.publishedRevision ?? null
    const current = detail.value?.publishedRevision ?? null
    if (latest == null || current == null || latest <= current) { newerRevision.value = null; return }
    if (props.monitorMode || props.autoRefresh) { void load(); return }
    newerRevision.value = latest
  } catch { /* 版本检查失败不阻塞运行 */ }
}
// 发布通知只加速版本感知；真正是否过期仍以服务端返回的 publishedRevision 为依据。
function onScreenPublished(payload: { screenId?: number; publishedRevision?: number } | null | undefined): void {
  if (disposed || loading.value || isPreview.value || replayMode.value || !detail.value) return
  const screenId = previewTargetId.value ?? props.screenId
  const revision = payload?.publishedRevision
  if (!screenId || payload?.screenId !== screenId || typeof revision !== 'number' || !Number.isInteger(revision)) return
  const current = detail.value.publishedRevision
  if (current == null || revision <= current) return
  if (props.monitorMode || props.autoRefresh) { void load(); return }
  newerRevision.value = revision
}
async function load(retryCatalogs = false): Promise<void> {
  releaseAllJogs()
  const currentGeneration = ++generation
  newerRevision.value = null
  versionDrift.value = null
  const screenId = previewTargetId.value ?? props.screenId
  loading.value = true
  error.value = ''; loadForbidden.value = false; detail.value = null
  valueError.value = ''; lastSnapshot = 0; samplesReady.value = false
  resetAux()
  // 画面切换/重载：丢弃尚未刷新的旧订阅值，避免它们在清空 values 后回填到新画面。
  valueBatcher.clear()
  for (const key of Object.keys(values)) delete values[Number(key)]
  // 离线预览：只写父组件给的仿真快照，不访问画面/测点/报警/历史接口。
  if (props.offlineSimulation) { detail.value = null; applySimulationValues(); loading.value = false; return }
  try {
    if (retryCatalogs) await Promise.all([draftPreview.value ? library.reload() : undefined, loadDevices(), loadTags()])
    if (disposed || generation !== currentGeneration) return
    if (props.previewDocument && !previewTargetId.value) { await Promise.all([poll(), resubscribe(), loadAux(retryCatalogs), loadTags(), loadAcquisition(true)]); return }
    if (!screenId) return
    const incoming = await screenApi.get(screenId, draftPreview.value && !isHistorical.value, isHistorical.value ? { asOf: props.asOfTs, revision: props.historicRevision } : undefined)
    if (generation !== currentGeneration || disposed) return
    if (incoming.requiresRepublish) { error.value = incoming.message ?? tr('screenRuntime.failedToLoadScreen'); reportRuntime('requiresRepublish', error.value); return }
    detail.value = incoming
    const expected = props.expectedRevision
    if (expected != null && !isPreview.value && incoming.publishedRevision != null && incoming.publishedRevision !== expected) {
      // 列表显示的版本和实际加载的版本不同：提示用户，但加载的已是最新发布，不阻塞运行。
      versionDrift.value = { expected, actual: incoming.publishedRevision }
    }
    await Promise.all([poll(), resubscribe(), loadAux(retryCatalogs), loadTags(), loadAcquisition(true)])
  }
  catch (e) {
    if (!disposed && generation === currentGeneration) {
      error.value = errorMessage(e, tr('screenRuntime.failedToLoadScreen'))
      loadForbidden.value = isForbiddenError(e)
      reportRuntime('loadFailed', error.value)
    }
  }
  finally { if (generation === currentGeneration) loading.value = false }
}
async function activate(node: ScreenNode): Promise<void> {
  // 历史复盘只允许浏览和导航，任何控制、复位、消音、配方、顺控都拒绝。
  const navigation = node.action.type === 'navigate' || node.action.type === 'popup'
  // 离线预览只运行当前画面的仿真数据，不跳转/弹窗加载其他画面，避免触发任何网络读取。
  if (props.offlineSimulation) { if (navigation) commandError.value = tr('designerEfficiency.offlinePreviewNoNavigation'); return }
  if (replayMode.value && !navigation) { commandError.value = tr('screenReplay.readOnly'); return }
  if (stalePublication.value && !navigation) { blockStale(); return }
  // 复位（报警）与消音按当前用户可见范围批量执行，走报警/声光端点而不是画面控制闭环。
  if (node.type === 'reset' && node.resetMode !== 'tag') { await resetVisibleAlarms(); return }
  if (node.type === 'silence') { await silenceVisibleAnnunciators(node); return }
  if (node.action.type === 'sequence') { await startSequence(node); return }
  if (node.action.type === 'script') { await startScript(node); return }
  if (node.action.type === 'recipe') { if (node.action.recipeId) openRecipeDownload(node, node.action.recipeId); return }
  if (isPreview.value && node.action.type === 'command') { commandError.value = tr('screenRuntime.previewModeHint'); return }
  if (props.navigateMode !== 'router' && !isPreview.value && node.action.type === 'navigate' && node.action.screenId) {
    emit('navigate', node.action.screenId)
    return
  }
  if (props.navigateMode === 'emit' && !isPreview.value && node.action.type === 'popup' && node.action.screenId) {
    emit('popup', node.action.screenId)
    return
  }
  if (node.action.type === 'navigate' && node.action.screenId) {
    if (isPreview.value) { previewTargetId.value = node.action.screenId; await load() }
    else if (route.path.startsWith('/kiosk/screens/')) {
      await router.push({ path: `/kiosk/screens/${node.action.screenId}`, query: props.monitorMode ? { monitorOnly: '1' } : {} })
    } else {
      const current = Number(route.params.id)
      const previous = [...trailIds(route.query), current].filter(item => Number.isInteger(item) && item > 0 && item !== node.action.screenId).slice(-8)
      await router.push(screenRunLocation(node.action.screenId, route.query, previous))
    }
    popupVisible.value = false
  }
  if (node.action.type === 'popup' && node.action.screenId) {
    if (props.depth >= 3) { commandError.value = tr('screenRuntime.popupsCanNestAtMostThreeLevels'); return }
    popupId.value = node.action.screenId
    popupTitle.value = ''
    const width = Math.min(640, window.innerWidth - 32)
    popupPos.x = Math.max(16, window.innerWidth - width - 16)
    popupPos.y = 64 + props.depth * 28
    popupVisible.value = true
  }
  if (node.action.type !== 'command') return
  await activateCommand(node, node.action.value, undefined, node.type === 'pulse' ? 'pulse' : undefined)
}
// 复位/消音：服务端逐面板按区域校验确认权限并审计；前端只做入口权限提示与结果反馈。
async function announceAckDenied(): Promise<boolean> {
  if (!can(auth.user, 'AckAlarm')) { commandError.value = tr('hmi.ackDenied'); ElMessage.error(commandError.value); return true }
  return false
}
async function resetVisibleAlarms(): Promise<void> {
  if (blockStale()) return
  if (isPreview.value) { commandError.value = tr('screenRuntime.previewModeHint'); return }
  if (props.monitorMode) { commandError.value = tr('runtimeImprovements.monitorReadOnly'); return }
  if (await announceAckDenied()) return
  try { await ElMessageBox.confirm(tr('hmi.resetConfirm'), tr('hmi.reset'), { type: 'warning', confirmButtonText: tr('hmi.confirm'), cancelButtonText: tr('hmi.cancel') }) }
  catch { return }
  try {
    const result = await annunciatorApi.ackVisible(tr('hmi.resetNote'))
    ElMessage.success(tr('hmi.resetDone', [result.acked, result.total]))
    await loadAlarms(true)
  } catch (e) { commandError.value = errorMessage(e, tr('hmi.resetFailed')); ElMessage.error({ message: commandError.value, duration: 5000, showClose: true }) }
}
async function silenceVisibleAnnunciators(node: ScreenNode): Promise<void> {
  if (blockStale()) return
  if (isPreview.value) { commandError.value = tr('screenRuntime.previewModeHint'); return }
  if (props.monitorMode) { commandError.value = tr('runtimeImprovements.monitorReadOnly'); return }
  if (controlBlockedOnMobile()) { commandError.value = tr('screenRuntime.mobileControlBlocked'); return }
  if (await announceAckDenied()) return
  const minutes = node.silenceMinutes ?? 5
  try { await ElMessageBox.confirm(tr('hmi.silenceConfirm', [minutes]), tr('hmi.silence'), { type: 'warning', confirmButtonText: tr('hmi.confirm'), cancelButtonText: tr('hmi.cancel') }) }
  catch { return }
  try {
    const result = await annunciatorApi.silenceVisible(minutes, tr('hmi.silenceNote'))
    ElMessage.success(tr('hmi.silenceDone', [result.silenced, result.total]))
  } catch (e) { commandError.value = errorMessage(e, tr('hmi.silenceFailed')); ElMessage.error({ message: commandError.value, duration: 5000, showClose: true }) }
}
// 点动：按下持有租约，松开立即释放；请求编号在按下前生成并作为租约编号，释放严格复用同一编号。
// 服务端只按租约编号匹配并校验测点，不回退按测点查找，过期释放不会误释放后续新点动。
// 松开早于按下响应时先发一次释放并向服务端登记，按下完成后再补发一次，覆盖请求乱序。
interface JogState { requestId: string; pressing: boolean; released: boolean }
const jogStates = reactive<Record<string, JogState>>({})
async function activateMomentary(node: ScreenNode, phase: 'press' | 'release'): Promise<void> {
  if (replayMode.value) { commandError.value = tr('screenReplay.readOnly'); return }
  if (phase === 'press') { if (!jogStates[node.id]) void pressJog(node); return }
  const state = jogStates[node.id]
  if (!state || state.released) return
  state.released = true
  if (!state.pressing) delete jogStates[node.id]
  await releaseJog(node, state)
}
async function pressJog(node: ScreenNode): Promise<void> {
  const requestId = createCommandId()
  const state: JogState = { requestId, pressing: true, released: false }
  jogStates[node.id] = state
  await activateCommand(node, node.action.value, undefined, 'press', requestId, 'momentary')
  state.pressing = false
  if (jogStates[node.id] === state) delete jogStates[node.id]
  // 松开早于按下响应（包括按下结果未确认）：按下流程结束后立即用同一租约编号补发释放；
  // 若租约未建立，服务端返回幂等的 LeaseExpired，不会影响其他租约。
  if (state.released) await releaseJog(node, state)
}
async function releaseJog(node: ScreenNode, state: JogState): Promise<void> {
  if (!detail.value) return
  let failure: string
  try {
    const result = await screenApi.command(detail.value.id, node.id, detail.value.publishedRevision!, state.requestId, true, undefined, undefined, 'release')
    if (result.success) { await poll(); return }
    failure = result.message || tr('hmi.jogReleaseFailed')
  } catch (e) {
    failure = (e as { response?: unknown }).response ? errorMessage(e, tr('hmi.jogReleaseFailed')) : tr('commandUx.jogReleaseUnknown')
  }
  commandError.value = failure
  ElMessage.error({ message: failure, duration: 5000, showClose: true })
}
// 窗口失焦/页面隐藏/卸载时没有任何 pointerup 可用，主动释放所有保持中的点动；服务端看门狗兜底。
function releaseAllJogs(): void {
  const nodes = new Map(runtimeNodes.value.map(node => [node.id, node]))
  for (const [nodeId, state] of Object.entries(jogStates)) {
    const node = nodes.get(nodeId)
    if (!state.released) { state.released = true; if (!state.pressing) delete jogStates[nodeId] }
    if (node) void releaseJog(node, state)
  }
}
function onVisibilityChange(): void { if (window.document.visibilityState === 'hidden') releaseAllJogs() }
// 写交互控件（开关/滑块/步进）下发运行期取值；与固定值按钮共用同一控制闭环。
// 默认静默预检查后直接下发，结果用非阻塞通知呈现；仅控制点显式要求“操作确认”时才弹确认框。
async function activateCommand(node: ScreenNode, value: number, operation?: string, phase?: string, fixedRequestId?: string, mode: 'write' | 'momentary' = 'write'): Promise<{ ok: boolean; requestId?: string }> {
  if (blockStale()) return { ok: false }
  if (controlLinkBlocked.value) {
    commandError.value = controlLinkMessage.value
    setFeedback(node.id, 'rejected', tr('screenUx.rejected'))
    return { ok: false }
  }
  if (replayMode.value) { commandError.value = tr('screenReplay.readOnly'); return { ok: false } }
  if (isPreview.value) { commandError.value = tr('screenRuntime.previewModeHint'); return { ok: false } }
  if (props.monitorMode) { commandError.value = tr('runtimeImprovements.monitorReadOnly'); return { ok: false } }
  const command = operation ? node.commands?.find(item => item.key === operation) : undefined
  const tagId = operation ? command?.tagId : node.action.tagId
  if (nodeIsBusy(node.id) || !detail.value || tagId == null || !Number.isFinite(value)) return { ok: false }
  if (controlBlockedOnMobile()) { commandError.value = tr('screenRuntime.mobileControlBlocked'); setFeedback(node.id, 'rejected', tr('screenUx.rejected')); return { ok: false } }
  const tag = tagsById.value.get(tagId)
  const device = tag?.deviceId != null ? devices.value.find(item => item.id === tag.deviceId) : undefined
  if (tag && deviceCatalogBlocks(tag)) { commandError.value = deviceError.value; setFeedback(node.id, 'rejected', tr('screenUx.rejected')); return { ok: false } }
  if (!canControlBoundTag(tagId)) {
    commandError.value = !tag ? tr('screenRuntime.tagMissing') : !tag.writable || tag.kind !== 'Physical' ? tr('screenRuntime.tagNotWritable') : tr('screenRuntime.currentUserHasNoControlPermission')
    setFeedback(node.id, 'rejected', tr('screenUx.rejected'))
    return { ok: false }
  }
  const tagLockouts = lockoutsFor({ id: tagId, deviceId: tag?.deviceId }, activeLockouts.value)
  const blockingLockout = tagLockouts.find(item => lockoutBlocks(item, auth.user?.id))
  if (blockingLockout) {
    commandError.value = tr('controlLockout.commandBlocked', [lockoutKindLabel(blockingLockout.kind), blockingLockout.placedBy, blockingLockout.reason])
    setFeedback(node.id, 'rejected', tr('screenUx.rejected'))
    ElMessage.error({ message: commandError.value, duration: 5000, showClose: true })
    return { ok: false }
  }
  setNodeBusy(node.id, true)
  commandError.value = ''
  setFeedback(node.id, 'pending', tr('screenUx.pending'))
  const label = `${node.text || node.id}${command ? ` / ${command.label}` : ''}`
  let check: ControlCheck
  try {
    // 服务端预检查（限幅、变化率、许可、就地/远程、挂牌），拒绝原因以非阻塞通知呈现。
    check = await controlApi.check(tagId, value)
  } catch (e) {
    setNodeBusy(node.id, false)
    commandError.value = tr('commandUx.checkFailed', [errorMessage(e, tr('controlConfirmDialog.controlCheckFailed'))])
    setFeedback(node.id, 'rejected', tr('screenUx.rejected'))
    ElMessage.error({ message: commandError.value, duration: 5000, showClose: true })
    return { ok: false }
  }
  if (check.refusals.length) {
    setNodeBusy(node.id, false)
    commandError.value = check.refusals.join('；')
    setFeedback(node.id, 'rejected', tr('screenUx.rejected'))
    ElMessage.error({ message: commandError.value, duration: 5000, showClose: true })
    return { ok: false }
  }
  const needsConfirm = !!check.requireConfirm
  if (isMomentaryPressBlockedByConfirm(phase, needsConfirm)) {
    setNodeBusy(node.id, false)
    commandError.value = tr('hmi.momentaryConfirmBlocked')
    setFeedback(node.id, 'rejected', tr('screenUx.rejected'))
    ElMessage.error({ message: commandError.value, duration: 5000, showClose: true })
    return { ok: false }
  }
  const confirmed = needsConfirm ? await confirmDialog.value?.open(tagId, value, label, check) ?? false : false
  if (needsConfirm && !confirmed) { setNodeBusy(node.id, false); clearFeedback(node.id); return { ok: false } }
  let requestId: string | undefined
  let ok = false
  try {
    requestId = fixedRequestId ?? createCommandId()
    const result = await screenApi.command(detail.value.id, node.id, detail.value.publishedRevision!, requestId, confirmed, value, operation, phase)
    if (device?.gatewayId != null) receiptId.value = result.commandId ?? requestId ?? null
    ok = result.success
    if (result.pending) {
      const state = feedbackForCommandResult(result, mode)
      setFeedback(node.id, state, feedbackText(state, mode, result.readBack))
      notifySubmittedForApproval(tr('screenRuntime.dualApprovalPending'), router)
    } else if (result.success) {
      const state = feedbackForCommandResult(result, mode)
      setFeedback(node.id, state, feedbackText(state, mode, result.readBack))
      if (result.persistenceOk === false) {
        // 设备已动作但租约激活记录同步失败：不能按完全成功提示，明确展示服务端告警文案并保留后台对账。
        commandError.value = result.message || tr('screenRuntime.controlFailed')
        ElMessage.warning({ message: commandError.value, duration: 6000, showClose: true })
      } else {
        ElMessage.success(tr('screenRuntime.executedReadBack', [result.readBack]))
      }
    } else {
      const state = feedbackForCommandResult(result, mode)
      commandError.value = result.message || tr('screenRuntime.controlFailed')
      setFeedback(node.id, state, feedbackText(state, mode, result.readBack))
    }
    await poll()
  } catch (e) {
    if (e !== 'cancel' && e !== 'close') {
      if (device?.gatewayId != null) receiptId.value = requestId ?? null
      commandError.value = commandErrorMessage(e, tr('screenRuntime.controlFailed'))
      const state = feedbackForCommandError(e, mode)
      setFeedback(node.id, state, feedbackText(state, mode))
    }
  }
  finally { setNodeBusy(node.id, false) }
  return { ok, requestId }
}
function onPopupLoaded(screen: { id: number; name: string } | null): void {
  if (screen && screen.id === popupId.value) popupTitle.value = screen.name
}
function onPopupNavigate(screenId: number): void {
  popupVisible.value = false
  emit('navigate', screenId)
}
function startRevisionPolling(): void {
  if (disposed || revisionTimer) return
  revisionTimer = setInterval(() => void checkNewerRevision(), 20000)
}
function stopRevisionPolling(): void {
  clearInterval(revisionTimer)
  revisionTimer = undefined
}
// 多页面宿主切到其他标签时暂停实时订阅、轮询和辅助定时器；返回时重新拉取快照后恢复。
watch(() => props.suspended, suspended => {
  if (suspended) {
    resuming.value = false
    popupVisible.value = false
    subscription?.dispose()
    subscription = undefined
    subscriptionSeq++
    stopRevisionPolling()
    stopAuxTimers()
    return
  }
  if (disposed) return
  resuming.value = true
  void (async () => {
    // 无论成功失败都要收起"刷新中"，否则一次加载失败会让角标一直挂着。
    await load().finally(() => { if (!disposed && !props.suspended) resuming.value = false })
    if (disposed) return
    if (props.suspended) {
      subscription?.dispose()
      subscription = undefined
      subscriptionSeq++
      return
    }
    startAuxTimers()
    startRevisionPolling()
  })()
})
function startPopupMove(event: PointerEvent): void {
  if ((event.target as HTMLElement).closest('button')) return
  const handle = event.currentTarget as HTMLElement
  const startX = event.clientX, startY = event.clientY, originX = popupPos.x, originY = popupPos.y
  const move = (e: PointerEvent) => {
    popupPos.x = Math.min(window.innerWidth - 120, Math.max(0, originX + e.clientX - startX))
    popupPos.y = Math.min(window.innerHeight - 80, Math.max(0, originY + e.clientY - startY))
  }
  const stop = () => { handle.removeEventListener('pointermove', move); handle.removeEventListener('pointerup', stop) }
  handle.setPointerCapture(event.pointerId)
  handle.addEventListener('pointermove', move)
  handle.addEventListener('pointerup', stop)
}
async function previewHome(): Promise<void> { previewTargetId.value = undefined; await load() }
watch(() => props.screenId, () => { popupVisible.value = false; void load() })
// 兜底轮询：断开时每秒拉一次，连上后 30 秒补一次漏。重连由 onHubReconnected 立刻拉。画面切到后台自动暂停。
usePolling(() => { if (replayMode.value || props.offlineSimulation) return; if (shouldRefreshScreenSnapshot(connected.value, lastSnapshot, Date.now())) return poll() }, 1000, { enabled: () => !props.suspended })

onMounted(async () => {
  if (isMobileClient.value) void loadClientPolicy()
  disposeSubscriptionState = onTagSubscriptionStateChange(({ tagId, state }) => {
    if (state === 'denied') {
      // 无权限测点不保留旧值，避免画面继续展示已撤销权限的数据。
      delete values[tagId]
      setDeniedTag(tagId, true)
    } else {
      setDeniedTag(tagId, false)
    }
  })
  disposePublished = onHubEvent('screenPublished', onScreenPublished)
  if (props.offlineSimulation) await (draftPreview.value ? library.ensure() : Promise.resolve())
  else await Promise.all([draftPreview.value ? library.ensure() : undefined, loadTags(), loadDevices()])
  if (disposed) return
  await load(); if (disposed) return
  await resubscribe()
  if (disposed) return
  if (props.suspended) {
    subscription?.dispose()
    subscription = undefined
    subscriptionSeq++
  } else if (!props.offlineSimulation) {
    startAuxTimers()
    startRevisionPolling()
  }
  // 重连后共享模块已恢复订阅，这里只补快照，避免断线期间的值缺口
  disposeReconnected = onHubReconnected(() => {
    if (disposed || props.suspended) return
    receivedSinceReconnect.value = false
    void poll()
  })
  window.addEventListener('blur', releaseAllJogs)
  window.addEventListener('pagehide', releaseAllJogs)
  window.document.addEventListener('visibilitychange', onVisibilityChange)
})
onBeforeUnmount(() => { releaseAllJogs(); window.clearTimeout(recipePollTimer); window.removeEventListener('blur', releaseAllJogs); window.removeEventListener('pagehide', releaseAllJogs); window.document.removeEventListener('visibilitychange', onVisibilityChange); resizeObserver?.disconnect(); detachPinch?.(); detachScroll?.(); disposed = true; generation++; valueBatcher.dispose(); subscription?.dispose(); disposeReconnected?.(); disposePublished?.(); disposeSubscriptionState?.(); stopAuxTimers(); clearInterval(revisionTimer) })
</script>

<style scoped>
.runtime-toolbar { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; padding: 12px 0; }
.runtime-toolbar > .el-tag,
.runtime-live { flex-shrink: 0; }
.runtime-live { font-size: 12px; line-height: 20px; opacity: 0.8; }
.runtime-toolbar > strong { min-width: 0; overflow-wrap: anywhere; }
@media (max-width: 600px) { .runtime-toolbar > strong { flex-basis: 100%; } .runtime-toolbar .spacer { display: none; } }
.spacer { flex: 1; }
.runtime-status { display: flex; flex-wrap: wrap; gap: 6px; max-height: 72px; overflow: auto; margin-bottom: 6px; }
.runtime-status-item { flex: 1 1 220px; min-width: 0; margin: 0; padding: 4px 8px; border-radius: 6px; font-size: 12px; line-height: 1.4; }
.runtime-status-item.danger { background: color-mix(in srgb, var(--el-color-danger) 14%, transparent); color: var(--el-color-danger); }
.runtime-status-item.warn { background: color-mix(in srgb, var(--el-color-warning) 16%, transparent); color: var(--el-color-warning); }
.runtime-status-item.info { display: flex; align-items: center; gap: 8px; background: color-mix(in srgb, var(--el-color-info) 14%, transparent); color: var(--el-color-info); }
.runtime-stage { overflow: auto; max-height: 75vh; border-radius: 8px; border: 1px solid #294260; }
.runtime-stage.fill { max-height: none; flex: 1; min-height: 0; }
.runtime { display: flex; flex-direction: column; min-height: 0; height: 100%; }
.runtime-stage.touch { max-height: none; -webkit-overflow-scrolling: touch; }
.runtime-stage.touch :deep(.screen-canvas) { touch-action: pan-x pan-y; }
.runtime-toolbar.compact { padding: 4px 0; gap: 6px; font-size: 12px; }
.runtime-toolbar.embedded { min-height: 28px; padding: 2px 0 4px; gap: 6px; }
.runtime-toolbar.embedded :deep(.el-tag) { font-size: 11px; }
.runtime-options { display: flex; flex-direction: column; align-items: stretch; gap: 12px; }
.runtime-options > .el-tag { align-self: flex-start; }
.runtime-options > .el-button { margin-left: 0; }
.runtime-zoom-option { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
.runtime-zoom-option > .el-select { width: 120px; }
.runtime-popup { position: fixed; z-index: 4100; width: min(640px, calc(100vw - 32px)); height: min(480px, calc(100vh - 96px)); display: flex; flex-direction: column; background: var(--el-bg-color-overlay, #132033); color: var(--el-text-color-primary, #dce6f0); border: 1px solid var(--scada-border, #294260); border-radius: 8px; box-shadow: 0 12px 40px rgb(0 0 0 / 35%); overflow: hidden; }
.runtime-popup-head { display: flex; align-items: center; gap: 8px; padding: 8px 8px 8px 12px; cursor: grab; user-select: none; border-bottom: 1px solid var(--scada-border, #294260); }
.runtime-popup-head strong { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.runtime-popup-close { width: 32px; height: 32px; border: 0; border-radius: 6px; background: transparent; color: inherit; font: inherit; cursor: pointer; }
.runtime-popup-body { flex: 1; min-height: 0; overflow: auto; padding: 0 12px 12px; }
.runtime-popup-body :deep(.runtime) { height: 100%; }
</style>
