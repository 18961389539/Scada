<template>
  <div class="console" :class="{ 'is-fullscreen': fullscreen }" role="main" data-test="console" :inert="!!previewLayout">
    <LicenseGuard embedded />

    <div class="console-chrome">
    <div class="console-controls">
    <header class="console-bar">
      <h1 class="console-title" :title="layout?.name">{{ layout?.name ?? $t('workbench.navTitle') }}</h1>
      <el-tag
        v-if="layout"
        :disable-transitions="true"
        size="small"
        :class="{ 'version-quiet': !previewLayout && !pendingLayout }"
        :type="previewLayout ? 'warning' : pendingLayout ? (updateDanger ? 'danger' : 'warning') : undefined"
        :title="pendingLayout ? $t('layoutMonitor.updatePendingTitle', [pendingLayout.revision]) : $t('layoutMonitor.runningVersionHint')"
        data-test="console-version"
      >{{ previewLayout ? $t('screenRuntime.draftPreviewControlActionsDisabled') : $t('layoutMonitor.runningVersion', [layout.revision]) }}</el-tag>
      <el-radio-group v-if="layout && layout.document.monitors.length > 1" :model-value="monitorIndex" size="small" data-test="console-monitor" @change="router.replace({ query: { monitor: $event } })">
        <el-radio-button v-for="(m, i) in layout.document.monitors" :key="i" :value="i" :title="m.name">{{ m.name || $t('consoleView.monitor', [i + 1]) }}</el-radio-button>
      </el-radio-group>
      <el-tag
        v-if="station" size="small" effect="plain" :class="{ 'station-quiet': station.allowControl }"
        :type="station.allowControl ? undefined : 'warning'" data-test="console-station"
      >{{ $t('consoleView.workstation', [station.name, station.allowControl ? '' : $t('consoleView.monitorOnly')]) }}</el-tag>
      <el-tag v-if="temporaryLayout" size="small" type="warning" data-test="console-layout-temporary" :title="$t('workbenchTips.runtimeLayoutLocked', [assignedLayoutName])">{{ $t('consoleUx.layoutTemporary', [assignedLayoutName]) }}</el-tag>
      <el-button v-if="temporaryLayout" size="small" link data-test="console-layout-return" @click="returnAssignedLayout">{{ $t('consoleUx.layoutReturn') }}</el-button>
      <el-popover v-if="popupWindows.length" placement="bottom-start" :width="320" trigger="click" popper-class="console-popup-popover">
        <template #reference>
          <el-button size="small" plain :type="blockedPopupCount ? 'danger' : undefined" data-test="console-popup-status">{{ $t('consoleUx.popupStatus', [openPopupCount, blockedPopupCount]) }}</el-button>
        </template>
        <ul class="console-popup-list" data-test="console-popup-list">
          <li v-for="item in popupWindows" :key="item.key" class="console-popup-item" data-test="console-popup-item" :data-state="item.state">
            <div class="console-popup-meta"><strong>{{ item.label }}</strong><span>{{ item.monitorLabel }}</span></div>
            <el-tag size="small" :type="item.state === 'blocked' ? 'danger' : undefined" :class="{ 'tag-quiet': item.state === 'open' }">{{ $t(item.state === 'blocked' ? 'consoleUx.popupBlocked' : 'consoleUx.popupOpen') }}</el-tag>
            <el-button v-if="item.state === 'open'" size="small" link type="primary" data-test="console-popup-focus" @click="focusPopup(item.key)">{{ $t('monitorImprovements.findWindow') }}</el-button>
            <el-button v-else size="small" link data-test="console-popup-dismiss" @click="dismissPopup(item.key)">{{ $t('consoleUx.popupDismiss') }}</el-button>
          </li>
        </ul>
      </el-popover>
      <span class="spacer" />
      <ServiceStatusChips
        :health-abnormal="healthAbnormal"
        :health-error="healthError"
        :health-hint="healthHint"
        :hub-issue="hubIssue"
        :is-standby="isStandby"
        :primary-url="primaryUrl"
        :allow-primary-link="!previewLayout"
        test-id="console-header-status"
      />
      <el-button
        v-if="!previewLayout && pendingCount > 0"
        size="small"
        type="warning"
        plain
        class="console-pending"
        data-test="console-pending-count"
        :title="$t('pendingApprovals.countTitle', [pendingCount])"
        @click="router.push(pendingApprovalsPath)"
      >{{ $t('pendingApprovals.count', [pendingCount > 99 ? '99+' : pendingCount]) }}</el-button>
      <span
        v-else-if="previewLayout && pendingCount > 0"
        class="console-pending"
        data-test="console-pending-count"
      >{{ $t('pendingApprovals.count', [pendingCount > 99 ? '99+' : pendingCount]) }}</span>
      <WorkbenchTooltip v-if="layouts.length" :content="layoutSelectTip"><el-select :model-value="layout?.id" :aria-label="$t('workbench.navTitle')" size="small" class="layout-select" data-test="console-layout" :disabled="layoutSwitchLocked" @change="selectLayout">
        <el-option v-for="l in layouts" :key="l.id" :value="l.id" :label="l.name" />
      </el-select></WorkbenchTooltip>
      <el-tag v-if="layoutSwitchLocked" size="small" effect="plain" class="version-quiet" data-test="console-layout-locked">{{ $t('consoleUx.layoutLocked') }}</el-tag>
      <label v-if="screenRegions.length" class="target-region"><span>{{ $t('consoleImprovements.openInto') }}</span>
      <WorkbenchTooltip :content="$t('workbenchTips.targetRegion')"><el-select v-model="activeRegionId" :aria-label="$t('layoutMonitor.targetRegion')" size="small" class="layout-select" data-test="console-target-region">
        <el-option v-for="region in screenRegions" :key="region.id" :value="region.id" :label="region.title || region.id" />
      </el-select></WorkbenchTooltip></label>
      <WorkbenchTooltip :content="$t('workbenchTips.monitorOnly')"><el-switch :model-value="monitorMode" :active-text="$t('consoleImprovements.monitorOnly')" data-test="console-monitor-mode" @change="setMonitorMode" /></WorkbenchTooltip>
      <el-button size="small" :loading="loading || refreshing" :title="$t('workbenchTips.refreshRuntime')" data-test="console-refresh" @click="refreshConsole">{{ $t('layoutsView.refresh') }}</el-button>
      <PageHelpButton v-if="!previewLayout" help-key="console" compact />
      <el-button v-if="!previewLayout && !soundEnabled" type="warning" plain size="small" data-test="console-sound-muted" @click="soundEnabled = true">{{ $t('uxShell.soundMuted') }}</el-button>
      <el-tooltip v-if="!previewLayout" :content="$t('appLayout.soundHint')" placement="bottom">
        <el-switch v-model="soundEnabled" size="small" data-test="console-sound-switch" :aria-label="$t('appLayout.soundHint')" />
      </el-tooltip>
      <el-button size="small" data-test="console-more" :aria-expanded="moreOpen" @click="moreOpen = !moreOpen">{{ $t('consoleUx.more') }}</el-button>
    </header>
    <div v-show="moreOpen" class="console-more-panel" data-test="console-more-panel">
      <div class="console-more-actions">
        <el-button v-if="layout && layout.document.monitors.length > 1 && !previewLayout" size="small" data-test="console-open-monitors" @click="openMonitorsFromMore">{{ $t('consoleUx.openMonitors') }}</el-button>
        <el-button v-if="!previewLayout" size="small" data-test="console-handover" @click="runMore('handover')">{{ $t('consoleUx.handover') }}</el-button>
        <el-button v-if="canOpenAnnunciator" size="small" data-test="console-annunciator" @click="runMore('annunciator')">{{ $t('consoleUx.annunciatorTest') }}</el-button>
        <el-button v-if="canConfigure" size="small" data-test="console-configure" @click="runMore('configure')">{{ $t('workbench.configure') }}</el-button>
        <el-button v-if="layout && layout.document.monitors.length > 1" size="small" data-test="console-open-all" @click="runMore('monitors')">{{ $t('consoleView.openEachMonitor') }}</el-button>
        <el-button size="small" data-test="console-fullscreen" @click="runMore('fullscreen')">{{ $t('consoleView.fullscreen') }}</el-button>
        <el-button size="small" data-test="console-overview" @click="runMore('overview')">{{ $t('consoleView.back') }}</el-button>
      </div>
    </div>
    <div v-if="statusItems.length" class="console-status" data-test="console-status">
      <p v-for="item in statusItems" :key="item.test" class="console-status-item" :data-test="item.test">{{ item.text }}</p>
    </div>
    <div v-if="pendingLayout" class="update-notice" :class="{ 'is-danger': updateDanger }" :role="updateDanger ? 'alert' : undefined" data-test="console-update" :data-risk="updateAssessment?.risk">
      <strong v-if="updateDanger">{{ $t('consoleUx.updateDangerTitle', [pendingLayout.revision]) }}</strong>
      <span v-else>{{ $t('layoutMonitor.updateAvailable', [pendingLayout.revision]) }}</span>
      <span v-if="updateDanger" class="update-danger-detail" data-test="console-update-risk">{{ updateDangerDetail }}</span>
      <WorkbenchTooltip :content="$t('workbenchTips.applyUpdate')"><el-button size="small" :type="updateDanger ? 'danger' : 'primary'" data-test="console-apply-update" @click="applyUpdate">{{ $t('layoutMonitor.applyUpdate') }}</el-button></WorkbenchTooltip>
    </div>
    <div v-if="missedCriticalNotice && !previewLayout" class="missed-critical-notice" data-test="console-missed-critical" role="alert">
      <strong>{{ $t('alarmReconnect.missedTitle') }}</strong>
      <span>{{ $t('alarmReconnect.missedBody', [missedCriticalNotice.count]) }}</span>
      <span class="spacer" />
      <el-button size="small" type="primary" data-test="console-missed-open" @click="openMissedCritical">{{ $t('alarmReconnect.open') }}</el-button>
      <el-button size="small" data-test="console-missed-dismiss" @click="dismissMissedCriticalNotice">{{ $t('alarmReconnect.dismiss') }}</el-button>
    </div>
    </div>
        <div class="banner global-banner" :class="!alarmsUnavailable && topAlarm && topAlarm.endTs == null ? `lvl-${topAlarm.level}` : ''" data-test="alarm-banner" role="status">
          <button v-if="!alarmsUnavailable && topAlarm" type="button" class="banner-jump" data-test="alarm-banner-jump" :aria-label="$t('consoleUx.bannerJump')" @click="focusTopAlarm" @keydown="onBannerKey">
            <strong data-test="alarm-banner-level">{{ levelLabel(topAlarm.level) }}</strong>
            <span data-test="alarm-banner-state">{{ alarmStateLabel(topAlarm) }}</span>
            <span class="alarm-message" :title="alarmMessage(topAlarm)">{{ alarmMessage(topAlarm) }}</span>
            <span class="muted">{{ formatTime(topAlarm.startTs) }}</span>
          </button>
          <span v-else-if="alarmsUnavailable" data-test="console-alarm-error">{{ alarmError || $t('layoutMonitor.alarmsStale') }}</span>
          <span v-else>{{ $t('consoleView.noActiveAlarms') }}</span>
          <span class="spacer" />
          <span v-if="silenceUntil > now" class="banner-silence" data-test="console-silence-until">{{ $t('consoleUx.silenceUntil', [formatTime(silenceUntil)]) }}</span>
          <el-button v-if="fullscreen" size="small" link data-test="console-exit-fullscreen" @click="toggleFullscreen">{{ $t('consoleUx.exitFullscreen') }}</el-button>
          <el-button v-if="!previewLayout" size="small" link :disabled="mobileBlocked" data-test="console-silence" @click="silenceBanner">{{ $t('consoleUx.silence') }}</el-button>
          <span class="banner-scope" data-test="alarm-banner-scope" :title="$t('layoutMonitor.bannerScopeHint')">{{ $t('layoutMonitor.scopePlant') }}</span>
          <span class="banner-counts" data-test="alarm-banner-count">
            <RouterLink v-if="!previewLayout" class="banner-count-link" :to="{ name: 'alarms', query: { state: 'unack' } }" data-test="console-unack-link">{{ $t('alarmUx.activeUnackCount', [unackShown]) }}</RouterLink>
            <span v-else>{{ $t('alarmUx.activeUnackCount', [unackShown]) }}</span>
            <RouterLink v-if="!previewLayout" class="banner-count-link" :to="{ name: 'alarms', query: { state: 'active' } }" data-test="console-active-link">{{ $t('alarmUx.activeCount', [activeShown]) }}</RouterLink>
            <span v-else>{{ $t('alarmUx.activeCount', [activeShown]) }}</span>
          </span>
          <RouterLink v-if="!previewLayout" class="banner-count-link" :to="{ name: 'alarms', query: { state: 'rtnUnack' } }" data-test="alarm-returned-count">{{ $t('layoutMonitor.returnedCount', [returnedShown]) }}</RouterLink>
          <span v-else data-test="alarm-returned-count">{{ $t('layoutMonitor.returnedCount', [returnedShown]) }}</span>
          <span v-if="truncated" data-test="alarm-truncated">{{ $t('consoleView.truncated', [ALARM_LIMIT]) }}</span>
          <span v-if="layout" class="banner-fresh" data-test="console-freshness">{{ $t('consoleUx.freshness', [alarmListAt ? formatTime(alarmListAt) : '--']) }}</span>
        </div>
    </div>
    <div v-if="controlLock" class="control-lock" data-test="console-control-lock">{{ controlLock }}</div>
    <div v-if="monitor" class="console-workspace" data-test="console-workspace">
    <div class="grid" :class="{ 'is-focused': !!focusedRegionId }" :style="{ gridTemplateColumns: `repeat(${monitor.columns}, 1fr)`, gridTemplateRows: `repeat(${monitor.rows}, 1fr)` }">
      <section
        v-for="r in monitor.regions" v-show="!focusedRegionId || focusedRegionId === r.id"
        :key="`${layout?.id}-${monitorIndex}-${r.id}`" class="region"
        :class="{ 'is-active': r.kind === 'screen' && activeRegionId === r.id, 'is-focused': focusedRegionId === r.id }"
        :style="regionStyle(r)" @pointerdown.capture="r.kind === 'screen' && (activeRegionId = r.id)"
        @focusin="r.kind === 'screen' && (activeRegionId = r.id)">
        <span v-if="r.kind === 'screen' && activeRegionId === r.id" class="region-mark" data-test="region-active-name">{{ r.title || r.id }}</span>
        <RegionScreen
          v-if="r.kind === 'screen' && r.screenId" :ref="el => setRegionRef(r.id, el)" :region="r" :layout-id="layout?.id"
          :monitor-index="monitorIndex" :screen-name="screenName" :monitor-mode="monitorMode" :as-of-ts="previewAsOf"
          :screen-revisions="previewScreenRevisions" :use-shared-replay="!!previewLayout" :shared-replay-at="previewReplayAt"
          :focused="focusedRegionId === r.id" @screen-change="setRegionScreen(r.id, $event)" @screen-loaded="recordScreenLoaded" @popup="openFaceplate"
          @detach="id => detach(id)" @focus="toggleRegionFocus(r.id)" />
        <ConsoleAlarmList
          v-else-if="r.kind === 'alarmList'" v-model:focused-alarm-id="focusedAlarmId" :region-id="r.id"
          :context="alarmScopeLabel(r) || r.title || ''" :scope-bound="alarmScopeBound(r)" :alarms="alarmsFor(r)" :ackable-count="ackableFor(r).length"
          :scope-problem="alarmScopeProblem(r)" :truncated="truncated && !alarmScopeBound(r)" :limit="ALARM_LIMIT"
          :unavailable="alarmsUnavailable" :error="alarmError" :ack-busy="ackBusy" :preview="!!previewLayout" :can-ack="canAckAlarm"
          :ack-progress="ackRegionId === r.id ? ackProgress : ''" :ack-stopping="ackRegionId === r.id && ackCancel"
          :ack-outcome="ackRegionId === r.id ? ackOutcome : null"
          @ack-visible="ackVisible(r)" @stop-ack="stopConsoleAck" @dismiss-ack-outcome="dismissConsoleOutcome"
          @ack="ack" @open-screen="openAlarmHere" @keydown="onAlarmKey($event, r)" />
        <div v-else-if="r.kind === 'navigation'">
          <p v-if="foldersError" class="alarm-error" data-test="console-folders-error">{{ foldersError }}</p>
          <ScreenDirectory :screens="screens" :folders="folders" :active-screen-id="activeScreenId" :storage-key="directoryKey" :target-label="activeRegionLabel" @navigate="navigateMain" />
        </div>
      </section>
    </div>
    <FaceplateWorkspace ref="faceplateWorkspace" :screen-name="screenName" :monitor-mode="monitorMode" :memory-key="panelMemoryKey" :screens-ready="screensLoaded" :verify-screens="!screensError" :known-screen-ids="screens.map(item => item.id)" @detach="detach" @error="clientError = $event" />
    </div>
    <div v-else-if="!loading" class="console-empty-workspace" data-test="console-empty-workspace">
      <el-empty data-test="console-layout-error" :description="layoutError || $t('workbench.emptyTitle')" :image-size="64">
        <p v-if="!layoutError" class="empty-help">{{ $t('workbench.emptyHelp') }}</p>
        <p v-if="!canConfigure && !previewLayout" class="empty-help">{{ $t('workbench.contactAdmin') }}</p>
        <div v-if="!previewLayout" class="empty-actions">
          <WorkbenchTooltip v-if="canConfigure" :content="$t('workbenchTips.quickCreate')"><el-button type="primary" data-test="console-create-workbench" @click="quickCreate?.open()">{{ $t('workbench.create') }}</el-button></WorkbenchTooltip>
          <WorkbenchTooltip v-if="canConfigure" :content="$t('workbenchTips.configure')"><el-button data-test="console-empty-configure" @click="router.push('/config/layouts')">{{ $t('workbench.configure') }}</el-button></WorkbenchTooltip>
          <WorkbenchTooltip :content="$t('workbenchTips.openScreen')"><el-button data-test="console-open-screens" @click="router.push('/screens')">{{ $t('workbench.openScreens') }}</el-button></WorkbenchTooltip>
          <el-button v-if="layoutError" data-test="console-layout-retry" @click="refreshConsole">{{ $t('workbench.retry') }}</el-button>
        </div>
      </el-empty>
    </div>
    <QuickLayoutCreate v-if="canConfigure" ref="quickCreate" @published="id => router.push(`/console/${id}`)" />
    <MonitorWindows v-if="layout" ref="monitorWindows" :key="layout.id" :layout="layout" :monitor-index="monitorIndex" :station-key="workstationKey" />
    <el-dialog v-model="screenPicker" :title="$t('alarmUx.pickScreen')" class="monitor-dialog" data-test="console-screen-picker">
      <el-radio-group v-model="pickedScreenId" style="display: flex; flex-direction: column; align-items: flex-start">
        <el-radio v-for="item in screenChoices" :key="item.id" :value="item.id">{{ item.name }}</el-radio>
      </el-radio-group>
      <template #footer>
        <el-button @click="screenPicker = false">{{ $t('consoleView.cancel') }}</el-button>
        <el-button type="primary" data-test="console-screen-open" :disabled="pickedScreenId == null" @click="pickedScreenId != null && showAlarmScreen(pickedScreenId)">{{ $t('alarmUx.openScreen') }}</el-button>
      </template>
    </el-dialog>
    <AlarmAckDialog
      v-if="!previewLayout" v-model:visible="singleAck.visible" v-model:note="singleAck.note"
      :alarm="singleAck.alarm" :saving="singleAck.saving" :error="singleAck.error"
      :source="devices.find(device => device.id === singleAck.alarm?.deviceId)?.name"
      error-test-id="console-ack-error" @submit="submitSingleAck"
    />
    <el-drawer v-model="timelineVisible" :title="$t('alarmsView.alarmHandlingRecords')" size="min(440px, 100%)" append-to-body data-test="alarm-timeline">
      <div v-if="timelineAlarm" class="alarm-dialog-context"><strong>{{ alarmMessage(timelineAlarm) }}</strong></div>
      <div v-if="timelineLoading" v-loading="true" style="min-height: 80px" data-test="alarm-timeline-loading" />
      <el-alert v-if="timelineError" :title="timelineError" type="error" :closable="false" show-icon data-test="alarm-timeline-error" />
      <el-timeline v-if="timeline">
        <el-timeline-item :timestamp="formatTime(timeline.alarm.startTs)" type="danger">{{ alarmMessage(timeline.alarm) }}</el-timeline-item>
        <el-timeline-item v-for="item in timeline.activities" :key="item.id" :timestamp="formatTime(item.ts)" data-test="timeline-item">{{ item.action }}</el-timeline-item>
      </el-timeline>
    </el-drawer>
    <el-dialog v-model="monitorPick" :title="$t('consoleView.selectMonitor')" class="monitor-dialog">
      <p class="tiny muted">{{ windowManagementSupported() ? $t('consoleView.browserProvidedMonitorInformation') : $t('consoleView.browserDoesNotSupportWindow') }}</p>
      <el-alert v-if="windowError" :title="windowError" type="warning" :closable="false" show-icon data-test="console-window-error" />
      <el-alert v-else-if="monitorNotice" :title="$t(monitorNotice === 'denied' ? 'screenUx.monitorsDenied' : 'screenUx.monitorsUnavailable')" type="info" :closable="false" show-icon data-test="console-monitor-notice" />
      <el-radio-group v-model="pickIndex" style="display: flex; flex-direction: column; align-items: flex-start">
        <el-radio v-for="(m, i) in monitors" :key="i" :value="i">{{ m.label }}（{{ m.width }}×{{ m.height }}{{ m.isPrimary ? $t('consoleView.primaryMonitor') : '' }}）</el-radio>
      </el-radio-group>
      <template #footer>
        <el-button @click="monitorPick = false">{{ $t('consoleView.cancel') }}</el-button>
        <WorkbenchTooltip :content="$t('workbenchTips.detach')">
          <el-button type="primary" data-test="monitor-open" @click="confirmDetach()">{{ $t('consoleView.open') }}</el-button>
        </WorkbenchTooltip>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import LicenseGuard from '../components/LicenseGuard.vue'
import WorkbenchTooltip from '../components/console/WorkbenchTooltip.vue'
import PageHelpButton from '../components/PageHelpButton.vue'
import ServiceStatusChips from '../components/ServiceStatusChips.vue'
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch, type ComponentPublicInstance } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import AlarmAckDialog from '../components/AlarmAckDialog.vue'
import RegionScreen from '../components/console/RegionScreen.vue'
import FaceplateWorkspace from '../components/console/FaceplateWorkspace.vue'
import ScreenDirectory from '../components/console/ScreenDirectory.vue'
import ConsoleAlarmList from '../components/console/ConsoleAlarmList.vue'
import MonitorWindows from '../components/console/MonitorWindows.vue'
import QuickLayoutCreate from '../components/console/QuickLayoutCreate.vue'
import { canGlobal, allows } from '../access/policies'
import { hmiLayoutApi, getLocalWorkstation, WORKSTATION_ID_KEY, WORKSTATION_KEY, type HmiLayout, type HmiRegion, type HmiWorkstation } from '../api/hmiLayouts'
import { alarmApi, areaApi, deviceApi } from '../api'
import { annunciatorApi } from '../api/annunciators'
import { screenApi, type ScreenFolder } from '../api/screens'
import { useWorkstationHeartbeat } from '../composables/useWorkstationHeartbeat'
import { errorMessage, setMonitorOnlyClient, setMonitorOnlySession } from '../api/http'
import { queryMonitors, openOnMonitor, windowManagementSupported, type MonitorInfo, type MonitorNotice } from '../components/console/windowing'
import { usePolling } from '../composables/usePolling'
import { useNowTicker } from '../composables/useNowTicker'
import { refreshActiveAlarms } from '../composables/useActiveAlarms'
import { runAlarmAckBatch, type AlarmBatchOutcome } from '../composables/alarmAckBatch'
import { useAuthStore } from '../stores/auth'
import { onCriticalAlarmRaise, useAlarmSession } from '../composables/useAlarmSession'
import { useServiceStatus } from '../composables/useServiceStatus'
import { onHubEvent, onHubReconnected } from '../realtime/hub'
import { pendingApprovalsPath, usePendingApprovals } from '../composables/pendingApprovals'
import { alarmAckFeedback, alarmMessage, alarmStateLabel, canAckAlarmEvent, formatTime, levelLabel } from '../utils'
import type { AlarmEvent, AlarmSummary, AlarmTimeline, Area, Device } from '../types'
import type { ScreenSummary } from '../screens/model'
import { tr } from '../i18n'
import { controlBlockedOnMobile, loadClientPolicy } from '../mobile'
import { contentMonitor } from '../components/console/layoutGeometry'
import { alarmMatchesScope, alarmScopeBound } from '../components/console/alarmScope'
import { applyConsoleAlarmPush, CONSOLE_ALARM_RECONCILE_MS, CONSOLE_ALARM_STALE_MS, enqueueConsoleAlarmPush, rankConsoleAlarms } from '../components/console/alarmPush'
import { assessLayoutUpdate } from '../components/console/layoutUpdateRisk'
import { blockedPopupCount, dismissPopupWindow, focusPopupWindow, openPopupCount, refreshPopupWindows, trackPopupWindow, trackedPopupWindows } from '../components/console/windowTracker'
import { collectScreenTags } from '../screens/screenTags'
import { loadPublishedScreenIndex } from '../screens/screenTagIndex'
import { readLastNumber, rememberNumber } from '../composables/lastChoice'
import { registerShortcuts } from '../shortcuts/registry'
import { modalOpen } from '../ui/overlay'

const props = defineProps<{ previewLayout?: HmiLayout; previewMonitor?: number; previewAsOf?: number | null; previewScreenRevisions?: Record<number, number> | null; previewReplayAt?: number | null }>()
const previewAsOf = computed(() => props.previewAsOf ?? null)
const previewScreenRevisions = computed(() => props.previewScreenRevisions ?? null)
const previewReplayAt = computed(() => props.previewReplayAt ?? null)
const route = useRoute(), router = useRouter(), auth = useAuthStore()
const { soundEnabled, missedCriticalNotice, dismissMissedCriticalNotice } = useAlarmSession()
function openMissedCritical() {
  dismissMissedCriticalNotice()
  void router.push({ path: '/alarms', query: { state: 'unack' } })
}
const { pendingCount } = usePendingApprovals()
const { healthError, healthAbnormal, healthHint, hubIssue, isStandby, primaryUrl, refreshHealth } = useServiceStatus()
const canConfigure = computed(() => !props.previewLayout && canGlobal(auth.user, 'Configure'))
const canOpenAnnunciator = computed(() => !props.previewLayout && allows(auth.user, 'annunciator'))
const quickCreate = ref<InstanceType<typeof QuickLayoutCreate>>()
const layouts = ref<HmiLayout[]>([]), layout = ref<HmiLayout | null>(null), station = ref<HmiWorkstation | null>(null), loading = ref(true), layoutError = ref('')
const screens = ref<ScreenSummary[]>([]), screensLoaded = ref(false)
const folders = ref<ScreenFolder[]>([])
const foldersError = ref('')
const areas = ref<Area[]>([]), devices = ref<Device[]>([])
const screensError = ref(''), versionError = ref(''), pendingLayout = ref<HmiLayout | null>(null)
const devicesError = ref(''), areasError = ref('')
const fullscreen = ref(typeof document !== 'undefined' && document.fullscreenElement === document.documentElement)
const panelMemoryKey = computed(() => `scada-console-panels:${auth.user?.id ?? auth.user?.userName ?? 'unknown'}:${layout.value?.id ?? 'none'}`)
const refreshing = ref(false)
let loadSequence = 0, detachSequence = 0, disposed = false
const monitorIndex = computed(() => {
  const requested = Number(props.previewLayout ? props.previewMonitor ?? 0 : route.query.monitor ?? 0)
  const index = Number.isInteger(requested) ? requested : 0
  return Math.max(0, Math.min(index, (layout.value?.document.monitors.length ?? 1) - 1))
})
const monitor = computed(() => {
  const current = layout.value?.document.monitors[monitorIndex.value]
  return current ? contentMonitor(current) : null
})
const screenRegions = computed(() => monitor.value?.regions.filter(region => region.kind === 'screen' && region.screenId) ?? [])
const activeRegionId = ref('')
const focusedRegionId = ref('')
const regionScreens = ref<Record<string, number>>({})
watch(monitor, () => { activeRegionId.value = screenRegions.value[0]?.id ?? ''; regionScreens.value = {}; focusedRegionId.value = '' })
const activeRegionLabel = computed(() => {
  const region = screenRegions.value.find(item => item.id === activeRegionId.value) ?? screenRegions.value[0]
  return region ? (region.title || region.id) : ''
})
function regionStyle(region: HmiRegion): Record<string, string> {
  if (focusedRegionId.value === region.id) return { gridColumn: '1 / -1', gridRow: '1 / -1' }
  return { gridColumn: `${region.col} / span ${region.colSpan}`, gridRow: `${region.row} / span ${region.rowSpan}` }
}
function toggleRegionFocus(id: string): void { focusedRegionId.value = focusedRegionId.value === id ? '' : id }
function monitorMemoryKey(layoutId: number): string { return `scada-console-monitor:${auth.user?.id ?? auth.user?.userName ?? 'unknown'}:${layoutId}` }
const assignedLayoutId = computed(() => station.value?.layoutId ?? null)
const stationLayoutBound = computed(() => !props.previewLayout && station.value != null && assignedLayoutId.value != null)
const temporaryLayout = computed(() => stationLayoutBound.value && layout.value != null && layout.value.id !== assignedLayoutId.value)
const layoutSwitchLocked = computed(() => stationLayoutBound.value && !canConfigure.value)
const assignedLayoutName = computed(() => layouts.value.find(item => item.id === assignedLayoutId.value)?.name ?? station.value?.layoutName ?? `#${assignedLayoutId.value ?? ''}`)
const layoutSelectTip = computed(() => {
  if (layoutSwitchLocked.value) return tr('workbenchTips.runtimeLayoutLocked', [assignedLayoutName.value])
  if (temporaryLayout.value) return tr('consoleUx.layoutTemporary', [assignedLayoutName.value])
  return tr('workbenchTips.runtimeLayout')
})
async function selectLayout(id: number): Promise<void> {
  if (id === layout.value?.id) return
  if (stationLayoutBound.value && id !== assignedLayoutId.value) {
    // 绑定工作站后默认锁定分配布局；只有具备全局配置权限的用户可在确认后临时切换。
    if (!canConfigure.value) return
    const targetName = layouts.value.find(item => item.id === id)?.name ?? `#${id}`
    try {
      await ElMessageBox.confirm(
        tr('consoleUx.layoutSwitchConfirm', [station.value?.name ?? '', assignedLayoutName.value, targetName]),
        tr('consoleUx.layoutSwitchTitle'),
        { type: 'warning', confirmButtonText: tr('consoleUx.layoutSwitchConfirmButton'), cancelButtonText: tr('common.cancel') }
      )
    } catch { return }
  }
  let remembered = 0
  try {
    const saved = Number(localStorage.getItem(monitorMemoryKey(id)))
    if (Number.isInteger(saved) && saved >= 0) remembered = saved
  } catch { /* a layout without a saved display opens on the first one */ }
  void router.push(`/console/${id}?monitor=${remembered}`)
}
function returnAssignedLayout(): void { void router.push('/console') }
watch([monitorIndex, () => layout.value?.id], () => {
  const id = Number(route.params.layoutId)
  if (props.previewLayout || !layout.value || layout.value.id !== id) return
  try { localStorage.setItem(monitorMemoryKey(id), String(monitorIndex.value)) } catch { /* the choice stays in this window */ }
})
function setRegionScreen(regionId: string, screenId: number): void { regionScreens.value[regionId] = screenId }
const activeScreenId = computed(() => regionScreens.value[activeRegionId.value] ?? screenRegions.value.find(region => region.id === activeRegionId.value)?.screenId ?? undefined)
const workstationKey = computed(() => { const binding = getLocalWorkstation(); return station.value ? `station-${station.value.id}` : binding.id ? `station-${binding.id}` : binding.name ? `legacy-${binding.name}` : 'unassigned' })
const directoryKey = computed(() => `${auth.user?.id ?? auth.user?.userName ?? 'unknown'}:${workstationKey.value}:${layout.value?.id ?? ''}`)
const monitorModeKey = computed(() => `scada-console-monitor-mode:${auth.user?.id ?? auth.user?.userName ?? 'unknown'}`)
const mobileBlocked = computed(() => controlBlockedOnMobile())
const monitorMode = ref(!!props.previewLayout || localStorage.getItem(monitorModeKey.value) === 'true')
watch(monitorModeKey, key => { if (!props.previewLayout) monitorMode.value = localStorage.getItem(key) === 'true' })
watch(monitorMode, value => {
  if (props.previewLayout) {
    setMonitorOnlySession(true)
    return
  }
  setMonitorOnlySession(null)
  try { localStorage.setItem(monitorModeKey.value, String(value)) } catch { /* This preference remains available for the current window. */ }
  setMonitorOnlyClient(value)
}, { immediate: true })
watch(() => props.previewLayout, preview => {
  if (preview) setMonitorOnlySession(true)
  else {
    setMonitorOnlySession(null)
    setMonitorOnlyClient(monitorMode.value)
  }
})
onBeforeUnmount(() => {
  if (props.previewLayout) setMonitorOnlySession(null)
})
const controlLock = computed(() => {
  if (monitorMode.value) return tr('consoleUx.monitorOnlyLock')
  if (station.value && !station.value.allowControl) return tr('consoleUx.stationLock', [station.value.name])
  return ''
})
async function setMonitorMode(value: boolean | string | number): Promise<void> {
  const next = value === true
  if (props.previewLayout || next === monitorMode.value) return
  if (!next) {
    try { await ElMessageBox.confirm(tr('consoleUx.enableControlConfirm'), tr('consoleUx.enableControlTitle'), { type: 'warning' }) }
    catch { return }
  }
  monitorMode.value = next
}
const moreOpen = ref(false)
function onMoreClick(event: Event): void {
  if (!moreOpen.value) return
  const target = event.target
  if (!(target instanceof Element)) return
  if (target.closest('.console-more-panel, [data-test="console-more"], .el-popper')) return
  moreOpen.value = false
}
function runMore(command: string | number): void {
  moreOpen.value = false
  if (command === 'configure') void router.push('/config/layouts')
  else if (command === 'monitors') void monitorWindows.value?.prepare()
  else if (command === 'fullscreen') toggleFullscreen()
  else if (command === 'overview') void router.push('/overview')
  else if (command === 'handover') void router.push({ name: 'handover' })
  else if (command === 'annunciator') void router.push({ name: 'annunciators' })
}
function openMonitorsFromMore(): void {
  moreOpen.value = false
  void monitorWindows.value?.openPublished()
}
const faceplateWorkspace = ref<InstanceType<typeof FaceplateWorkspace>>()
const monitorWindows = ref<InstanceType<typeof MonitorWindows>>()
const screenName = (id: number) => screens.value.find(s => s.id === id)?.name ?? tr('consoleView.screen', [id])
const deviceAreas = ref<Map<number, number>>(new Map())
function canAckAlarm(alarm: AlarmEvent): boolean {
  return !props.previewLayout && canAckAlarmEvent(auth.user, alarm, deviceAreas.value)
}


async function loadFolders(isCurrent: () => boolean = () => true): Promise<void> {
  try {
    const list = await screenApi.folders()
    if (!isCurrent()) return
    folders.value = list
    foldersError.value = ''
  } catch (reason) {
    if (!isCurrent()) return
    foldersError.value = errorMessage(reason, tr('layoutMonitor.foldersFailed'))
  }
}
async function load(): Promise<void> {
  const sequence = ++loadSequence
  const requestedLayoutId = route.params.layoutId
  const isCurrent = () => !disposed && sequence === loadSequence
  loading.value = true
  faceplateWorkspace.value?.clear(false); monitorPick.value = false; windowError.value = ''; detachSequence++; pendingScreen.value = null; pendingFaceplate.value = null
  layout.value = null; station.value = null; pendingLayout.value = null; versionError.value = ''; clientError.value = ''
  loadedScreenRevisions.value = {}
  try {
    if (props.previewLayout) {
      layout.value = props.previewLayout
      layouts.value = [props.previewLayout]
      layoutError.value = ''
      try { screens.value = (await screenApi.list()).filter(screen => screen.publishedRevision != null); screensError.value = '' }
      catch (reason) { screensError.value = errorMessage(reason, tr('layoutMonitor.screensFailed')) }
      await loadFolders(isCurrent)
      screensLoaded.value = true
      return
    }
    const [layoutResult, screenResult] = await Promise.allSettled([hmiLayoutApi.list(), screenApi.list()])
    if (!isCurrent()) return
    if (screenResult.status === 'fulfilled') { screens.value = screenResult.value.filter(screen => screen.publishedRevision != null); screensError.value = '' }
    else screensError.value = errorMessage(screenResult.reason, tr('layoutMonitor.screensFailed'))
    await loadFolders(isCurrent)
    screensLoaded.value = true
    if (layoutResult.status === 'rejected') throw layoutResult.reason
    layouts.value = layoutResult.value
    void deviceApi.list().then(list => {
      if (!isCurrent()) return
      devices.value = list
      const map = new Map<number, number>()
      for (const d of list) if (d.areaId != null) map.set(d.id, d.areaId)
      deviceAreas.value = map
      devicesError.value = ''
    }).catch(reason => { if (isCurrent()) devicesError.value = errorMessage(reason, tr('layoutMonitor.devicesFailed')) })
    void areaApi.list().then(list => { if (isCurrent()) { areas.value = list; areasError.value = '' } }).catch(reason => { if (isCurrent()) areasError.value = errorMessage(reason, tr('layoutMonitor.areasFailed')) })
    const binding = getLocalWorkstation()
    const hasBinding = localStorage.getItem(WORKSTATION_ID_KEY) != null || !!binding.name
    station.value = null
    layout.value = null
    let lockedToAssigned = false
    if (hasBinding) {
      try {
        const resolved = await hmiLayoutApi.resolveLocal()
        if (!isCurrent()) return
        if (!resolved) throw new Error(tr('layoutMonitor.stationFailed'))
        station.value = resolved.workstation
        // 绑定工作站且没有全局配置权限时，始终锁定到分配布局；即使地址栏带了其它布局编号也不允许临时切换。
        lockedToAssigned = !canConfigure.value && resolved.workstation.layoutId != null
        if (!requestedLayoutId || lockedToAssigned) {
          if (!resolved.layout && resolved.workstation.layoutId == null) throw new Error(tr('layoutMonitor.unassigned'))
          layout.value = resolved.layout ?? layouts.value.find(item => item.id === resolved.workstation.layoutId) ?? null
          if (!layout.value) throw new Error(tr('layoutMonitor.unassigned'))
        }
      } catch (e) {
        if (!isCurrent()) return
        if (!requestedLayoutId) throw e
        clientError.value = errorMessage(e, tr('layoutMonitor.stationFailed'))
      }
    }
    if (requestedLayoutId && !lockedToAssigned) {
      const id = Number(requestedLayoutId)
      layout.value = layouts.value.find(item => item.id === id) ?? null
      if (!layout.value) throw new Error(tr('layoutMonitor.notFound'))
    } else if (!hasBinding) layout.value = layouts.value[0] ?? null
    layoutError.value = ''
  } catch (e) {
    if (!isCurrent()) return
    layout.value = null
    layoutError.value = errorMessage(e, tr('consoleView.failedLoadLayout'))
  } finally { if (sequence === loadSequence) loading.value = false }
}
watch(() => route.params.layoutId, () => void load())
async function refreshConsole(): Promise<void> {
  if (loading.value || refreshing.value) return
  refreshing.value = true
  const sequence = loadSequence
  try {
    if (!layout.value) { await Promise.all([load(), refreshAlarms()]); return }
    await Promise.all([
      checkVersion(), refreshAlarms(),
      screenApi.list().then(async list => {
        if (disposed || sequence !== loadSequence) return
        screens.value = list.filter(screen => screen.publishedRevision != null); screensError.value = ''; screensLoaded.value = true
        await loadFolders(() => !disposed && sequence === loadSequence)
      }).catch(error => {
        if (!disposed && sequence === loadSequence) screensError.value = errorMessage(error, tr('layoutMonitor.screensFailed'))
      })
    ])
  } finally { refreshing.value = false }
}
async function checkVersion(): Promise<void> {
  if (props.previewLayout) return
  const current = layout.value
  if (!current || loading.value) return
  try {
    // 心跳只拉版本号；确认有新版本后再取完整布局（原来每 10 秒传一次全量文档）。
    const metas = await hmiLayoutApi.publishedMeta()
    if (disposed || layout.value !== current) return
    const latest = metas.find(item => item.id === current.id)
    if (!latest) {
      pendingLayout.value = null
      versionError.value = tr('layoutMonitor.notFound')
      return
    }
    versionError.value = ''
    if (latest.revision === current.revision) {
      pendingLayout.value = null
      return
    }
    const full = await hmiLayoutApi.get(current.id)
    if (!disposed && layout.value === current) pendingLayout.value = full
  } catch (e) { if (!disposed && layout.value === current) versionError.value = errorMessage(e, tr('layoutMonitor.versionFailed')) }
}
const updateAssessment = computed(() => layout.value && pendingLayout.value ? assessLayoutUpdate(layout.value, pendingLayout.value, monitorIndex.value) : null)
const updateDanger = computed(() => updateAssessment.value?.risk === 'danger')
const updateDangerDetail = computed(() => {
  const assessment = updateAssessment.value
  if (!assessment || assessment.risk !== 'danger') return ''
  const parts: string[] = []
  if (assessment.monitorRemoved) parts.push(tr('consoleUx.updateMonitorRemoved'))
  if (assessment.closedRegions.length) parts.push(tr('consoleUx.updateClosedRegions', [assessment.closedRegions.join('、')]))
  if (assessment.changedRegions.length) parts.push(tr('consoleUx.updateChangedRegions', [assessment.changedRegions.join('、')]))
  parts.push(tr('consoleUx.updateDangerHint'))
  return parts.join(' ')
})
async function applyUpdate(): Promise<void> {
  const next = pendingLayout.value
  if (!layout.value || !next) return
  const nextRaw = next.document.monitors[Math.min(monitorIndex.value, Math.max(0, next.document.monitors.length - 1))]
  const nextIds = new Set((nextRaw ? contentMonitor(nextRaw).regions : []).map(region => region.id))
  const currentScreens = (monitor.value?.regions ?? []).filter(region => region.kind === 'screen')
  const label = (region: { title?: string | null; id: string }) => region.title || region.id
  const kept = currentScreens.filter(region => nextIds.has(region.id)).map(label)
  const closed = currentScreens.filter(region => !nextIds.has(region.id)).map(label)
  const detail = `${tr('layoutMonitor.applyConfirm')}\n${tr('consoleUx.applyDetail', [kept.join('、') || tr('consoleUx.none'), closed.join('、') || tr('consoleUx.none')])}`
  const danger = updateAssessment.value?.risk === 'danger'
  try {
    if (danger) {
      // 危险更新：必须明确选择确认或取消，不能点遮罩或按 Esc 顺手略过。
      await ElMessageBox.confirm(
        `${tr('consoleUx.updateDangerTitle', [next.revision])}\n${updateDangerDetail.value}\n${detail}`,
        tr('consoleUx.updateDangerConfirmTitle'),
        { type: 'error', confirmButtonText: tr('consoleUx.updateDangerConfirmButton'), cancelButtonText: tr('common.cancel'), closeOnClickModal: false, closeOnPressEscape: false, showClose: false, distinguishCancelAndClose: true }
      )
    } else {
      await ElMessageBox.confirm(detail, tr('layoutMonitor.applyUpdate'), { type: 'warning' })
    }
  } catch { return }
  const snapshot = new Map<string, { stack: number[]; index: number }>()
  for (const region of currentScreens) {
    if (!nextIds.has(region.id)) continue
    const history = regionRefs.get(region.id)?.history()
    if (history) snapshot.set(region.id, history)
  }
  faceplateWorkspace.value?.clear(false)
  await load()
  await nextTick()
  for (const [id, history] of snapshot) regionRefs.get(id)?.restore(history)
}

// 报警横幅与列表：轮询活动报警（3 秒）。
const ALARM_LIMIT = 200
const alarms = ref<AlarmEvent[]>([])
const summary = ref<AlarmSummary | null>(null)
const truncated = ref(false)
const alarmError = ref('')
const summaryError = ref(''), alarmListAt = ref(0), summaryAt = ref(0)
const { now } = useNowTicker()
let alarmsRefreshing = false
const alarmsUnavailable = computed(() => !!alarmError.value || !alarmListAt.value || now.value - alarmListAt.value > CONSOLE_ALARM_STALE_MS)
const summaryStale = computed(() => !summaryAt.value || now.value - summaryAt.value > CONSOLE_ALARM_STALE_MS)
const ackError = ref('')
const silenceError = ref('')
const silenceUntil = ref(0)
const clientError = ref(''), screenOpenError = ref('')
// 上报实际加载的布局/画面版本：与工作站绑定的已发布版本对照，区分下载失败、尚未重启与拓扑变化。
const loadedScreenRevisions = ref<Record<number, number>>({})
function recordScreenLoaded(screen: { id: number; name: string; publishedRevision: number | null } | null): void {
  if (!screen || screen.publishedRevision == null) return
  if (loadedScreenRevisions.value[screen.id] === screen.publishedRevision) return
  loadedScreenRevisions.value = { ...loadedScreenRevisions.value, [screen.id]: screen.publishedRevision }
}
const { beatNow } = useWorkstationHeartbeat(() => {
  if (props.previewLayout) return null
  if (!layout.value && loading.value) return null
  const loadError = versionError.value || (!layout.value ? layoutError.value : '')
  return {
    layoutId: layout.value?.id ?? null,
    loadedLayoutRevision: layout.value?.revision ?? null,
    loadedMonitorCount: layout.value?.document?.monitors?.length ?? null,
    loadedScreenRevisions: { ...loadedScreenRevisions.value },
    loadError: loadError || null
  }
})
watch([loading, () => layout.value?.id, () => layout.value?.revision, layoutError, versionError, loadedScreenRevisions], () => beatNow(), { flush: 'post' })
const windowError = ref('')
const monitorNotice = ref<MonitorNotice>('')
const statusItems = computed(() => {
  const items: { test: string; text: string }[] = []
  if (screensError.value) items.push({ test: 'console-screens-error', text: screensError.value })
  if (foldersError.value) items.push({ test: 'console-folders-error', text: foldersError.value })
  if (devicesError.value) items.push({ test: 'console-devices-error', text: devicesError.value })
  if (areasError.value) items.push({ test: 'console-areas-error', text: areasError.value })
  if (summaryError.value || summaryStale.value) items.push({ test: 'console-summary-error', text: summaryError.value || tr('layoutMonitor.summaryStale') })
  if (versionError.value) items.push({ test: 'console-version-error', text: versionError.value })
  if (ackError.value) items.push({ test: 'console-ack-error', text: ackError.value })
  if (silenceError.value) items.push({ test: 'console-silence-error', text: silenceError.value })
  if (clientError.value) items.push({ test: 'console-client-error', text: clientError.value })
  if (screenOpenError.value) items.push({ test: 'console-screen-error', text: screenOpenError.value })
  return items
})
const screenTags = ref(new Map<number, Set<number>>())
const screenTagState = ref(new Map<number, 'loading' | 'error'>())
function alarmScopeProblem(region: HmiRegion): string {
  const screenId = region.alarmScreenId
  if (!screenId) return ''
  const state = screenTagState.value.get(screenId)
  if (state === 'error') return tr('consoleUx.scopeFailed')
  if (!screenTags.value.has(screenId)) return tr('consoleUx.scopePending')
  return ''
}
function alarmScopeLabel(region: HmiRegion): string {
  if (region.alarmDeviceId) return tr('layoutMonitor.alarmRegion', [devices.value.find(item => item.id === region.alarmDeviceId)?.name || region.title || `#${region.alarmDeviceId}`])
  if (region.alarmAreaId) return tr('layoutMonitor.alarmRegion', [areas.value.find(item => item.id === region.alarmAreaId)?.name || region.title || `#${region.alarmAreaId}`])
  if (region.alarmScreenId) return tr('layoutMonitor.alarmRegion', [screens.value.find(item => item.id === region.alarmScreenId)?.name || region.title || `#${region.alarmScreenId}`])
  return ''
}
function alarmsFor(region: HmiRegion): AlarmEvent[] {
  if (alarmScopeProblem(region)) return []
  const tags = region.alarmScreenId ? screenTags.value.get(region.alarmScreenId) : null
  return alarms.value.filter(alarm => alarmMatchesScope(region, alarm, tags))
}
function ackableFor(region: HmiRegion): AlarmEvent[] {
  return alarmsFor(region).filter(alarm => !alarm.ackTs && alarm.level !== 'Critical' && canAckAlarm(alarm))
}
async function ensureScreenTags(screenId: number): Promise<void> {
  if (screenTags.value.has(screenId) || screenTagState.value.get(screenId) === 'loading') return
  screenTagState.value = new Map(screenTagState.value).set(screenId, 'loading')
  try {
    const detail = await screenApi.get(screenId)
    const tags = new Set<number>()
    for (const node of detail.document.nodes ?? []) collectScreenTags(node, tags)
    screenTags.value = new Map(screenTags.value).set(screenId, tags)
    const next = new Map(screenTagState.value); next.delete(screenId); screenTagState.value = next
  } catch {
    if (!disposed) screenTagState.value = new Map(screenTagState.value).set(screenId, 'error')
  }
}
watch(monitor, current => {
  for (const region of current?.regions ?? []) if (region.kind === 'alarmList' && region.alarmScreenId) void ensureScreenTags(region.alarmScreenId)
}, { immediate: true })
const unacked = computed(() => alarms.value.filter(a => !a.ackTs))
const topAlarm = computed(() => rankConsoleAlarms(unacked.value.length ? unacked.value : alarms.value)[0] ?? null)
const unackShown = computed(() => !summaryError.value && !summaryStale.value && summary.value ? summary.value.unack : '--')
const activeShown = computed(() => !summaryError.value && !summaryStale.value && summary.value ? summary.value.unack + summary.value.acked : '--')
const returnedShown = computed(() => !summaryError.value && !summaryStale.value && summary.value ? summary.value.rtnUnack : '--')
let alarmListReady = false
const queuedAlarmPushes: AlarmEvent[] = []
function commitAlarmPushes(items: AlarmEvent[]): void {
  if (!items.length) return
  let rows = alarms.value
  let nextTruncated = truncated.value
  for (const alarm of items) {
    const applied = applyConsoleAlarmPush(rows, alarm, ALARM_LIMIT)
    rows = applied.alarms
    nextTruncated = nextTruncated || applied.truncated
  }
  alarms.value = rows
  truncated.value = nextTruncated
  alarmListAt.value = Date.now()
}
function acceptAlarmPush(alarm: AlarmEvent): void {
  if (!alarmListReady || alarmsRefreshing) enqueueConsoleAlarmPush(queuedAlarmPushes, alarm, ALARM_LIMIT)
  else commitAlarmPushes([alarm])
}
function flushQueuedAlarmPushes(): void {
  if (!queuedAlarmPushes.length) return
  commitAlarmPushes(queuedAlarmPushes.splice(0))
}
let reconnectRefreshQueued = false
async function refreshAlarms(force = false): Promise<void> {
  if (alarmsRefreshing || disposed) {
    if (force && alarmsRefreshing && !disposed) reconnectRefreshQueued = true
    return
  }
  alarmsRefreshing = true
  try {
    const [list, sum] = await Promise.allSettled([
      // 与各区域画面共用同一份活动报警缓存：N 个区域同时刷新只发一次请求。重连时跳过缓存强制取最新快照。
      refreshActiveAlarms(force ? 0 : 2500),
      alarmApi.summary()
    ])
    if (disposed) return
    const at = Date.now()
    if (list.status === 'fulfilled') {
      truncated.value = list.value.length > ALARM_LIMIT
      alarms.value = rankConsoleAlarms(truncated.value ? list.value.slice(0, ALARM_LIMIT) : list.value)
      alarmListAt.value = at; alarmError.value = ''
      alarmListReady = true
    } else alarmError.value = errorMessage(list.reason, tr('consoleView.alarmError'))
    if (sum.status === 'fulfilled') { summary.value = sum.value; summaryAt.value = at; summaryError.value = '' }
    else summaryError.value = errorMessage(sum.reason, tr('layoutMonitor.summaryFailed'))
  } finally {
    alarmsRefreshing = false
    if (!disposed && alarmListReady) flushQueuedAlarmPushes()
    if (!disposed && reconnectRefreshQueued) {
      reconnectRefreshQueued = false
      void refreshAlarms(true)
    }
  }
}
const singleAck = reactive({ visible: false, alarm: null as AlarmEvent | null, note: '', saving: false, error: '' })
function ack(alarm: AlarmEvent): void {
  if (disposed || alarmsUnavailable.value || ackBusy.value || singleAck.visible || singleAck.saving || alarm.ackTs || !canAckAlarm(alarm)) return
  Object.assign(singleAck, { visible: true, alarm, note: '', error: '' })
}
async function submitSingleAck(): Promise<void> {
  const { alarm, visible, saving } = singleAck
  if (disposed || !visible || saving || !alarm || ackBusy.value) return
  if (alarmsUnavailable.value || !canAckAlarm(alarm)) {
    singleAck.error = tr(alarmsUnavailable.value ? 'layoutMonitor.alarmsStale' : 'layoutMonitor.ackUnavailable')
    return
  }
  const note = singleAck.note.trim()
  if (alarm.level === 'Critical' && !note) {
    singleAck.error = tr('alarmsView.criticalAlarmsRequireHandlingNote')
    return
  }
  singleAck.saving = true
  singleAck.error = ''
  try {
    const result = await alarmApi.ack(alarm.id, note)
    if (disposed) return
    ElMessage.success(alarmAckFeedback(result?.alarm))
    singleAck.visible = false
    await refreshAlarms()
  } catch (error) {
    if (!disposed) singleAck.error = errorMessage(error, tr('consoleView.confirmationFailed'))
  } finally {
    singleAck.saving = false
  }
}
function focusAlarmRow(alarm: AlarmEvent | undefined): void {
  if (!alarm) return
  focusedAlarmId.value = alarm.id
  void nextTick(() => {
    const row = document.querySelector(`[data-alarm-id="${alarm.id}"]`)
    if (!(row instanceof HTMLElement)) return
    row.scrollIntoView({ block: 'nearest' })
    const button = row.querySelector('button')
    if (button instanceof HTMLElement) button.focus()
    else row.focus()
  })
}
async function focusTopAlarm(): Promise<void> {
  const alarm = topAlarm.value
  if (!alarm) return
  const targetRegion = monitor.value?.regions.find(region =>
    region.kind === 'alarmList' && !alarmScopeProblem(region) && alarmsFor(region).some(row => row.id === alarm.id))
  if (!targetRegion) {
    // 当前显示器的报警列表都按区域/设备/画面筛选且不含这条全厂最严重报警时，跳到全厂报警页并聚焦，
    // 与横幅的全厂口径保持一致，避免在筛选列表里找不到行却没有任何反馈。
    await openAlarmHere(alarm, true)
    if (!props.previewLayout) void router.push({ name: 'alarms', query: { state: 'unack', focus: String(alarm.id) } })
    return
  }
  await openAlarmHere(alarm, true)
  focusAlarmRow(alarm)
}
function focusAlarmSurface(): void {
  if (props.previewLayout) return
  const banner = document.querySelector('[data-test="alarm-banner"]')
  if (banner instanceof HTMLElement) {
    banner.scrollIntoView({ block: 'nearest', inline: 'nearest' })
    const jump = banner.querySelector('[data-test="alarm-banner-jump"]')
    if (jump instanceof HTMLElement) jump.focus()
    else banner.focus()
  }
  void focusTopAlarm()
}
function onBannerKey(event: KeyboardEvent): void {
  if (event.key !== 'ArrowDown' && event.key !== 'j' && event.key !== 'J') return
  const top = topAlarm.value
  const regions = monitor.value?.regions.filter(item => item.kind === 'alarmList') ?? []
  const region = regions.find(item => !alarmScopeProblem(item) && (!top || alarmsFor(item).some(row => row.id === top.id))) ?? regions[0]
  if (!region) return
  event.preventDefault()
  const rows = alarmsFor(region)
  focusAlarmRow(top && rows.some(row => row.id === top.id) ? top : rows[0])
}
const ackBusy = ref(false)
const ackCancel = ref(false)
const ackProgress = ref('')
const ackOutcome = ref<AlarmBatchOutcome | null>(null)
const ackRegionId = ref('')
function skippedCriticalFor(region: HmiRegion): number {
  return alarmsFor(region).filter(alarm => !alarm.ackTs && alarm.level === 'Critical' && canAckAlarm(alarm)).length
}
function stopConsoleAck(): void { ackCancel.value = true }
function dismissConsoleOutcome(): void { ackOutcome.value = null }
async function ackVisible(region: HmiRegion): Promise<void> {
  const rows = ackableFor(region)
  if (!rows.length || alarmsUnavailable.value || ackBusy.value || singleAck.visible || singleAck.saving) return
  const ids = new Set(rows.map(row => row.id))
  const skipped = skippedCriticalFor(region)
  const scopeName = alarmScopeLabel(region) || region.title || region.id
  const scopeLabel = tr('consoleUx.thisRegion', [scopeName])
  try {
    await ElMessageBox.confirm(
      tr('consoleUx.ackVisibleConfirm', [scopeLabel, rows.length, skipped]),
      tr('consoleUx.ackVisible'),
      { type: 'warning' }
    )
  } catch { return }
  if (disposed || alarmsUnavailable.value) return
  ackBusy.value = true
  ackCancel.value = false
  ackProgress.value = ''
  ackOutcome.value = null
  ackRegionId.value = region.id
  ackError.value = ''
  try {
    const outcome = await runAlarmAckBatch({
      targets: ackableFor(region).filter(row => ids.has(row.id)),
      note: '',
      skipped,
      onProgress: (p) => { ackProgress.value = tr('alarmsView.batchAckProgress', [p.done + (p.current ? 1 : 0), p.total, p.current ? ` · ${p.current}` : '']) },
      shouldStop: () => ackCancel.value,
      isAborted: () => disposed
    })
    if (disposed) return
    ackOutcome.value = outcome
    if (outcome.failed.length === 0 && outcome.timeouts.length === 0 && !outcome.canceled) {
      ElMessage.success(tr('alarmsView.batchAckSummary', [outcome.ok, outcome.active, outcome.recovered]))
    }
    await refreshAlarms()
  } finally {
    ackBusy.value = false
    ackProgress.value = ''
    ackCancel.value = false
  }
}
async function silenceBanner(): Promise<void> {
  if (controlBlockedOnMobile()) { silenceError.value = tr('screenRuntime.mobileControlBlocked'); return }
  silenceError.value = ''
  try { await ElMessageBox.confirm(tr('consoleUx.silenceConfirm', [5]), tr('consoleUx.silence'), { type: 'warning' }) }
  catch { return }
  try {
    const result = await annunciatorApi.silenceVisible(5, tr('consoleUx.silenceNote'))
    if (!result.silenced) { silenceError.value = tr('consoleUx.silenceNone'); silenceUntil.value = 0; return }
    silenceUntil.value = Date.now() + 5 * 60_000
  } catch (error) { silenceError.value = errorMessage(error, tr('consoleUx.silenceNone')) }
}

// 区域导航：画面目录点选时在当前选中的画面区域中打开。
type RegionHandle = { navigate: (id: number) => void; history: () => { stack: number[]; index: number }; restore: (state: { stack: number[]; index: number }) => void }
const regionRefs = new Map<string, RegionHandle>()
function setRegionRef(id: string, el: Element | ComponentPublicInstance | null): void { if (el) regionRefs.set(id, el as unknown as RegionHandle); else regionRefs.delete(id) }
watch([monitor, () => route.query.runtimeRegion, () => route.query.runtimeScreen], async () => {
  const regionId = route.query.runtimeRegion, rawId = route.query.runtimeScreen, activeMonitor = monitor.value
  if (typeof regionId !== 'string' || typeof rawId !== 'string' || !/^[1-9]\d*$/.test(rawId)) return
  const screenId = Number(rawId)
  if (!activeMonitor?.regions.some(r => r.id === regionId && r.kind === 'screen') || !screens.value.some(s => s.id === screenId)) return
  await nextTick()
  if (monitor.value === activeMonitor) regionRefs.get(regionId)?.navigate(screenId)
}, { flush: 'post' })
function navigateMain(id: number): void {
  const region = screenRegions.value.find(item => item.id === activeRegionId.value) ?? screenRegions.value[0]
  const target = region ? regionRefs.get(region.id) : null
  if (target) target.navigate(id); else openFaceplate(id)
}

function openFaceplate(screenId: number): void { faceplateWorkspace.value?.open(screenId) }
const focusedAlarmId = ref<number | null>(null)
const screenPicker = ref(false), screenChoices = ref<{ id: number; name: string }[]>([]), pickedScreenId = ref<number | null>(null)
let screenPickTagId: number | null = null
const timelineVisible = ref(false), timelineLoading = ref(false), timelineError = ref(''), timeline = ref<AlarmTimeline | null>(null), timelineAlarm = ref<AlarmEvent | null>(null)
let timelineSeq = 0
let screenIndex: Map<number, { id: number; name: string }[]> | null = null
let screenIndexPromise: Promise<void> | null = null
function isTypingTarget(target: EventTarget | null): boolean {
  const element = target as HTMLElement | null
  return !!element && (element.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(element.tagName))
}
function alarmKeysBlocked(): boolean {
  // Element Plus 把 .el-overlay 常驻 DOM（关闭时只是 display:none），按「元素存在」判断会恒为真，
  // 整页报警快捷键会被自己屏蔽。统一走 ui/overlay 的可见性判断。
  return singleAck.visible || timelineVisible.value || screenPicker.value || modalOpen()
}
async function ensureScreenIndex(): Promise<void> {
  if (screenIndex) return
  if (!screenIndexPromise) screenIndexPromise = loadPublishedScreenIndex()
    .then(index => { screenIndex = index })
    .catch(error => { screenIndexPromise = null; throw error })
  await screenIndexPromise
}
function showAlarmScreen(screenId: number): void {
  if (screenPickTagId != null) rememberNumber(`alarm_screen_${screenPickTagId}`, screenId)
  screenPickTagId = null
  screenPicker.value = false
  const region = screenRegions.value.find(item => item.id === activeRegionId.value) ?? screenRegions.value[0]
  const target = region ? regionRefs.get(region.id) : null
  if (target) target.navigate(screenId)
  else openFaceplate(screenId)
}
async function openAlarmHere(alarm: AlarmEvent, quiet = false): Promise<boolean> {
  if (!quiet) screenOpenError.value = ''
  if (!alarm.tagId) { if (!quiet) screenOpenError.value = tr('alarmUx.noScreen'); return false }
  try { await ensureScreenIndex() }
  catch (error) { if (!quiet) screenOpenError.value = errorMessage(error, tr('alarmUx.screenLookupFailed')); return false }
  const matches = screenIndex?.get(alarm.tagId) ?? []
  if (!matches.length) { if (!quiet) screenOpenError.value = tr('alarmUx.noScreen'); return false }
  const openIds = new Set(screenRegions.value.map(region => regionScreens.value[region.id] ?? region.screenId).filter((id): id is number => id != null))
  const last = readLastNumber(`alarm_screen_${alarm.tagId}`)
  const preferred = matches.find(item => openIds.has(item.id))
    ?? (matches.length === 1 ? matches[0] : null)
    ?? matches.find(item => item.id === last)
    ?? null
  if (!preferred) {
    if (quiet) return false
    screenPickTagId = alarm.tagId
    screenChoices.value = matches
    pickedScreenId.value = matches.find(item => item.id === last)?.id ?? matches[0]?.id ?? null
    screenPicker.value = true
    return false
  }
  screenPickTagId = alarm.tagId
  showAlarmScreen(preferred.id)
  return true
}
async function openTimeline(alarm: AlarmEvent): Promise<void> {
  const seq = ++timelineSeq
  timelineAlarm.value = alarm
  timeline.value = null
  timelineError.value = ''
  timelineLoading.value = true
  timelineVisible.value = true
  try {
    const result = await alarmApi.timeline(alarm.id)
    if (!disposed && seq === timelineSeq) timeline.value = result
  } catch (error) {
    if (!disposed && seq === timelineSeq) timelineError.value = errorMessage(error, tr('alarmsView.failedLoadHandlingRecords'))
  } finally { if (!disposed && seq === timelineSeq) timelineLoading.value = false }
}
function onAlarmKey(event: KeyboardEvent, region: HmiRegion): void {
  if (disposed || event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey || isTypingTarget(event.target) || alarmKeysBlocked()) return
  if (window.matchMedia?.('(max-width: 768px)').matches) return
  const rows = alarmsFor(region)
  const index = rows.findIndex(alarm => alarm.id === focusedAlarmId.value)
  const move = (next: number) => { event.preventDefault(); focusAlarmRow(rows[next]) }
  if (event.key === 'ArrowDown' || event.key === 'j' || event.key === 'J') { if (rows.length) move(index < 0 ? 0 : Math.min(rows.length - 1, index + 1)); return }
  if (event.key === 'ArrowUp' || event.key === 'k' || event.key === 'K') { if (rows.length) move(index < 0 ? rows.length - 1 : Math.max(0, index - 1)); return }
  const alarm = rows[index]
  if (!alarm) return
  if (event.key === 't' || event.key === 'T') { event.preventDefault(); void openTimeline(alarm); return }
  if ((event.key === 'a' || event.key === 'A') && !alarm.ackTs && canAckAlarm(alarm)) { event.preventDefault(); void ack(alarm) }
}

// 新窗口/多显示器
const monitors = ref<MonitorInfo[]>([]), monitorPick = ref(false), pickIndex = ref(0), pendingScreen = ref<number | null>(null), pendingFaceplate = ref<number | null>(null)
watch(monitorPick, open => { if (!open) windowError.value = '' })
async function detach(screenId: number, faceplateKey?: number): Promise<void> {
  const sequence = ++detachSequence, currentLayout = layout.value
  windowError.value = ''; monitorNotice.value = ''
  const available = await queryMonitors()
  if (disposed || sequence !== detachSequence || layout.value !== currentLayout) return
  monitors.value = available.monitors
  monitorNotice.value = available.notice
  pendingScreen.value = screenId
  pendingFaceplate.value = faceplateKey ?? null
  const saved = readLastNumber('detach_monitor')
  pickIndex.value = saved != null && saved >= 0 && saved < monitors.value.length ? saved : Math.min(1, monitors.value.length - 1)
  monitorPick.value = true
}
function confirmDetach(): void {
  if (pendingScreen.value == null) return
  const screenId = pendingScreen.value
  const monitor = monitors.value[pickIndex.value]
  rememberNumber('detach_monitor', pickIndex.value)
  const opened = openOnMonitor(`/kiosk/screens/${screenId}${monitorMode.value ? '?monitorOnly=1' : ''}`, `scada-screen-${screenId}`, monitor)
  const tracked = trackPopupWindow(`screen:${screenId}`, {
    kind: 'screen',
    label: screenName(screenId),
    monitorLabel: monitor ? `${monitor.label} (${monitor.width}×${monitor.height})` : tr('layoutMonitor.regularWindow'),
    handle: opened
  })
  if (!tracked) {
    windowError.value = tr('consoleView.browserBlockedNewWindowAllow')
    return
  }
  if (pendingFaceplate.value != null) faceplateWorkspace.value?.close(pendingFaceplate.value)
  pendingFaceplate.value = null
  monitorPick.value = false
}
const popupWindows = trackedPopupWindows
function focusPopup(key: string): void {
  if (!focusPopupWindow(key)) ElMessage.warning(tr('monitorImprovements.focusFailed'))
}
function dismissPopup(key: string): void { dismissPopupWindow(key) }
function toggleFullscreen(): void { if (document.fullscreenElement) void document.exitFullscreen(); else void document.documentElement.requestFullscreen?.() }
function syncPreferences(event: StorageEvent): void {
  if (props.previewLayout) return
  if (event.key === monitorModeKey.value) monitorMode.value = event.newValue === 'true'
  if (event.key === WORKSTATION_ID_KEY || event.key === WORKSTATION_KEY) void load()
}

// 推送更新单条；20s 对账补漏并纠正汇总。隐藏时暂停，回到前台补一次。
usePolling(refreshAlarms, CONSOLE_ALARM_RECONCILE_MS)
usePolling(checkVersion, 10000)
usePolling(refreshHealth, 30000, { immediate: true })
usePolling(refreshPopupWindows, 1000)
const disposeHealthReconnect = onHubReconnected(() => {
  // 重连后丢弃断线期间排队的旧推送并跳过缓存强制刷新，避免旧条目混入恢复后的列表。
  queuedAlarmPushes.length = 0
  void refreshHealth()
  void refreshAlarms(true)
})
const disposeAlarmPush = onHubEvent<{ action?: string; alarm?: AlarmEvent }>('alarm', (payload) => {
  if (payload?.alarm) acceptAlarmPush(payload.alarm)
})

function onFullscreenChange(): void { fullscreen.value = document.fullscreenElement === document.documentElement }
let unregisterShortcuts = () => {}
let disposeCriticalRaise: (() => void) | undefined
onMounted(async () => {
  void loadClientPolicy()
  window.addEventListener('storage', syncPreferences)
  disposeCriticalRaise = onCriticalAlarmRaise(() => { focusAlarmSurface() })
  document.addEventListener('click', onMoreClick, true)
  document.addEventListener('fullscreenchange', onFullscreenChange)
  unregisterShortcuts = registerShortcuts({
    id: 'console-alarms',
    titleKey: 'shortcuts.alarms',
    items: [
      { keys: ['↓', 'J'], descKey: 'shortcuts.alarmDown' },
      { keys: ['↑', 'K'], descKey: 'shortcuts.alarmUp' },
      { keys: ['A'], descKey: 'shortcuts.alarmAck' },
      { keys: ['T'], descKey: 'shortcuts.alarmTimeline' }
    ]
  })
  await load(); await refreshAlarms()
})
onBeforeUnmount(() => {
  disposeAlarmPush(); disposeHealthReconnect(); disposed = true; detachSequence++; timelineSeq++; unregisterShortcuts(); disposeCriticalRaise?.(); window.removeEventListener('storage', syncPreferences); document.removeEventListener('click', onMoreClick, true); document.removeEventListener('fullscreenchange', onFullscreenChange) })
</script>

<style scoped>
.console { height: 100vh; display: flex; flex-direction: column; background: var(--console-bg); color: var(--console-text); overflow: hidden; }
.console.is-fullscreen .console-bar { display: none; }
.console-chrome { position: relative; z-index: 2; flex: 0 0 auto; background: var(--console-bg); }
.console-controls { max-height: 38dvh; overflow: auto; }
.console-workspace { position: relative; flex: 1; min-height: 0; isolation: isolate; overflow: hidden; }
.console-empty-workspace { flex: 1; min-height: 0; overflow: auto; padding: 24px 16px; }
.console-empty-workspace :deep(.el-empty) { max-width: 760px; margin: 0 auto; padding: 16px 0; }
.empty-help { margin: 0 0 16px; color: var(--console-text-secondary); font-size: 14px; line-height: 1.7; overflow-wrap: anywhere; }
.empty-actions { display: flex; flex-wrap: wrap; justify-content: center; gap: 10px; }
.empty-actions :deep(.el-button) { margin: 0; }
.target-region { display: flex; align-items: center; gap: 6px; font-size: 12px; min-width: 0; flex: 0 0 auto; white-space: nowrap; }
.target-region > span { flex-shrink: 0; }
.console-bar :deep(.el-switch__label) { color: var(--console-text); }
.console-bar { display: flex; align-items: center; gap: 10px; padding: 6px 10px; background: var(--console-panel); border-bottom: 1px solid var(--console-border); flex-wrap: wrap; }
.station-quiet, .version-quiet { --el-tag-bg-color: transparent; --el-tag-border-color: var(--console-border-strong); --el-tag-text-color: var(--console-text); }
.console-more-panel { display: flex; flex-direction: column; align-items: stretch; gap: 10px; padding: 8px 10px 10px; background: var(--console-panel); border-bottom: 1px solid var(--console-border); color: var(--console-text); }
.console-more-panel :deep(.el-switch__label) { color: var(--console-text); }
.console-more-panel .layout-select,
.console-more-panel .target-region { width: 100%; }
.console-more-actions { display: flex; flex-wrap: wrap; gap: 8px; }
.console-more-actions :deep(.el-button) { margin: 0; }
.console-bar > .console-title { margin: 0; font-size: 14px; font-weight: 600; min-width: 0; max-width: min(360px, calc(100vw - 20px)); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.console-bar :deep(.el-radio-group) { max-width: 100%; flex-wrap: wrap; }
.console-bar :deep(.el-radio-button__inner) { display: block; max-width: 180px; overflow: hidden; text-overflow: ellipsis; }
.console :deep(.runtime-toolbar > strong) { min-width: 0; max-width: min(280px, 100%); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.spacer { flex: 1; }
.layout-select { width: 180px; }
.update-notice { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; padding: 4px 10px; font-size: 12px; background: var(--console-warning-bg); }
.update-notice.is-danger { background: #5c2020; color: var(--console-danger-ink); border-bottom: 1px solid #7d3535; }
.update-notice.is-danger strong { color: #ffe1e1; }
.update-danger-detail { flex: 1 1 240px; overflow-wrap: anywhere; }
.banner-scope { display: inline-block; padding: 0 5px; border: 1px solid currentColor; border-radius: 3px; font-size: 11px; line-height: 18px; white-space: nowrap; opacity: 0.9; }
.console-popup-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
.console-popup-item { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; font-size: 12px; }
.console-popup-meta { display: flex; flex-direction: column; min-width: 0; flex: 1 1 120px; }
.console-popup-meta span { color: var(--scada-text-muted); font-size: 11px; overflow-wrap: anywhere; }
.missed-critical-notice { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; padding: 6px 10px; font-size: 12px; background: #5c2020; color: var(--console-danger-ink); }
.console-status { display: flex; flex-wrap: wrap; gap: 4px 12px; padding: 4px 10px; background: var(--console-notice-bg); color: var(--console-notice-ink); font-size: 12px; }
.console-status-item { margin: 0; overflow-wrap: anywhere; }
.control-lock { padding: 4px 10px; background: var(--console-notice-bg); color: var(--console-notice-ink); font-size: 12px; }
.region { position: relative; }
.region.is-active { outline: 3px solid var(--console-accent); outline-offset: -3px; }
.region-mark { position: absolute; z-index: 3; top: 4px; right: 6px; max-width: 40%; padding: 1px 6px; border-radius: 3px; background: #14634a; color: #e7fff6; font-size: 11px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; pointer-events: none; }
.grid { height: 100%; display: grid; gap: 4px; padding: 4px; min-height: 0; }
.region { background: var(--console-panel); border: 1px solid var(--console-border); border-radius: 4px; overflow: hidden; min-height: 0; min-width: 0; }
.banner { height: 100%; display: flex; align-items: center; align-content: center; flex-wrap: wrap; gap: 4px 10px; padding: 4px 8px; overflow: auto; font-size: 14px; background: var(--console-banner); }
.banner-counts { display: inline-flex; align-items: baseline; gap: 6px; }
.banner-count-link { color: inherit; text-decoration: underline; text-underline-offset: 3px; }
.banner-count-link:focus-visible { outline: 2px solid currentColor; outline-offset: 2px; }
.banner-jump { display: flex; align-items: center; gap: 10px; min-width: 0; flex: 1 1 180px; margin: 0; padding: 0; border: 0; background: transparent; color: inherit; font: inherit; text-align: left; cursor: pointer; }
.banner-fresh, .banner-silence { font-size: 12px; color: #e6edf5; white-space: nowrap; }
.global-banner { height: auto; min-height: 48px; max-height: 112px; border-bottom: 1px solid var(--console-border-strong); }
.alarm-message { flex: 1 1 160px; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.banner .muted { color: #e6edf5; }
.banner.lvl-Critical { background: var(--scada-alarm-critical-solid); } .banner.lvl-Warning { background: var(--scada-alarm-warning-solid); } .banner.lvl-Info { background: var(--scada-alarm-info-solid); }
.alarm-error { margin: 0; padding: 4px 8px; color: #ffc9c9; background: #5c1a1a; }
.muted { color: #8796a8; }
.console :deep(.el-empty__description p) { color: var(--console-text-secondary); line-height: 1.6; overflow-wrap: anywhere; }
.console :deep(.el-empty__image) { opacity: 0.45; }
:global(.monitor-dialog) { width: min(460px, calc(100vw - 24px)); max-height: calc(100dvh - 32px); overflow: auto; }
@media (max-width: 760px) {
  .console { height: 100dvh; }
  .console-bar { gap: 6px; }
  .console-bar > .spacer { display: none; }
  .target-region { width: 100%; }
  .target-region .layout-select { flex: 1; min-width: 0; width: auto; }
  .console-bar > .console-title { min-width: 0; overflow-wrap: anywhere; }
  .layout-select { width: min(180px, 100%); }
  .grid { display: flex; flex-direction: column; overflow: auto; }
  .region { flex-shrink: 0; }
  .region:has(.region-screen) { height: 65dvh; }
  .banner { flex-wrap: wrap; height: auto; min-height: 48px; padding: 6px 8px; }
  .region:has(.screen-directory) { height: 240px; }
  .alarm-list { max-height: 40dvh; }
  .alarm-keys { display: none; }
}
</style>
