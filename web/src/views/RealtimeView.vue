<template>
  <div class="page page--fill page--workspace">
    <div class="monitor-controls">
      <div class="toolbar monitor-filters">
        <el-select v-model="filterDevice" clearable filterable :aria-label="$t('realtimeView.allDevices')" :placeholder="$t('realtimeView.allDevices')" class="device-filter" data-test="device-filter">
          <el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" />
        </el-select>
        <el-input v-model="search" clearable :aria-label="$t('realtimeView.searchTags')" :placeholder="$t('realtimeView.searchTags')" class="tag-search" data-test="realtime-search" />
        <el-select v-model="qualityFilter" size="small" :aria-label="$t('realtimeMonitor.quality')" class="quality-filter" data-test="quality-filter">
          <el-option :label="$t('realtimeView.qualityAll')" value="all" />
          <el-option :label="$t('realtimeView.qualityAbnormal')" value="abnormal" />
          <el-option :label="$t('realtimeView.qualityGood')" value="good" />
        </el-select>
        <el-tag v-if="deviceState === 'offline'" type="warning" closable data-test="realtime-offline-devices" @close="deviceState = ''">{{ $t('realtimeMonitor.offlineDevices') }}</el-tag>
        <el-select v-model="sortOrder" size="small" class="sort-filter" :aria-label="$t('realtimeMonitor.sort')" data-test="realtime-sort">
          <el-option :label="$t('realtimeMonitor.configurationOrder')" value="configuration" />
          <el-option :label="$t('realtimeMonitor.abnormalFirst')" value="abnormal" />
        </el-select>
        <el-button v-if="hasFilters" :icon="Close" size="small" @click="resetFilters" data-test="realtime-reset">{{ $t('realtimeMonitor.clearFilters') }}</el-button>
        <el-select v-model="activeViewId" clearable size="small" class="view-filter" :placeholder="$t('realtimeView.savedViews')" data-test="tag-view-select" @change="applySavedView">
          <el-option v-for="view in savedViews" :key="view.id" :label="view.name" :value="view.id" />
        </el-select>
        <el-button size="small" data-test="tag-view-save" @click="saveCurrentView">{{ $t('realtimeView.saveView') }}</el-button>
        <el-button v-if="activeViewId" size="small" text data-test="tag-view-delete" @click="deleteActiveView">{{ $t('realtimeView.deleteView') }}</el-button>
        <el-button size="small" data-test="tag-anomaly-open" @click="anomalyVisible = true">{{ $t('realtimeView.anomalyPanelTitle') }}</el-button>
        <span class="spacer" />
        <el-tag :class="{ 'tag-quiet': hubState === 'connected' }" :type="hubState === 'connected' ? undefined : 'warning'" size="small" data-test="realtime-connection">
          {{ connectionLabel }}
        </el-tag>
        <DataTrustBadge :state="realtimeTrustState" :last-success-at="lastDataAt" :count="missingCount" />
        <el-button size="small" :icon="frozen ? VideoPlay : VideoPause" :type="frozen ? 'warning' : 'default'" data-test="freeze-toggle" @click="toggleFreeze">
          {{ frozen ? $t('realtimeView.resume') : $t('realtimeView.pause') }}
        </el-button>
        <el-button size="small" :icon="Refresh" :loading="configLoading || snapshotLoading" :disabled="frozen" data-test="snapshot-refresh" @click="manualRefresh">{{ $t(loadError || configError ? 'realtimeMonitor.retry' : 'realtimeView.refreshSnapshot') }}</el-button>
      </div>
      <el-alert v-if="frozen" type="warning" :closable="false" show-icon :title="$t('realtimeView.frozenHint', [formatTime(frozenAt)])" data-test="realtime-frozen">
        <el-button link type="primary" @click="toggleFreeze">{{ $t('realtimeView.resume') }}</el-button>
      </el-alert>
      <el-alert v-if="controlOperateBlocked && !frozen" type="warning" :closable="false" show-icon :title="controlOperateMessage" data-test="realtime-control-blocked" />
      <div class="muted tiny refresh-status" data-test="realtime-verified">{{ $t('realtimeMonitor.verified', [lastSnapshotAt ? formatTime(lastSnapshotAt) : '--']) }}</div>
    </div>
    <PageStatusBar :issues="pageIssues" @action="onStatusAction" />

    <section class="monitor-results">
      <div class="toolbar">
        <strong>{{ $t('realtimeView.liveTags') }}</strong>
        <span class="spacer" />
        <el-tag class="tag-quiet" :type="undefined" size="small">{{ $t('realtimeView.points', [totalCount]) }}</el-tag>
        <template v-if="totalCount > 0 && anomalyCountsKnown && !snapshotError">
          <el-tag v-if="abnormalTotal > 0" class="tag-quiet" type="danger" size="small" data-test="abnormal-count">{{ $t('realtimeView.abnormalCount', [abnormalTotal]) }}</el-tag>
          <el-tag class="anomaly-chip" :effect="stateFilter === 'bad' ? 'dark' : 'plain'" type="danger" size="small" :title="$t('realtimeView.anomalyScope')" data-test="realtime-bad-count" @click="toggleState('bad')">{{ $t('realtimeView.badQualityCount', [badQualityTotal]) }}</el-tag>
          <el-tag class="anomaly-chip" :effect="stateFilter === 'stale' ? 'dark' : 'plain'" type="warning" size="small" :title="$t('realtimeView.anomalyScope')" data-test="realtime-stale-count" @click="toggleState('stale')">{{ $t('realtimeView.staleCountFilter', [staleTotal]) }}</el-tag>
          <el-tag class="anomaly-chip" :effect="stateFilter === 'missing' ? 'dark' : 'plain'" type="warning" size="small" :title="$t('realtimeView.anomalyScope')" data-test="realtime-missing-count" @click="toggleState('missing')">{{ $t('realtimeView.missingCountFilter', [missingTotal]) }}</el-tag>
          <el-tag
            class="anomaly-chip" :effect="deviceState === 'offline' ? 'dark' : 'plain'" type="warning"
            size="small" :title="$t('realtimeView.anomalyScope')" data-test="realtime-offline-count"
            @click="toggleOffline"
          >{{ offlineDeviceCount === null ? $t('realtimeView.anomalyUnknown') : $t('realtimeView.offlineDeviceCount', [offlineDeviceCount]) }}</el-tag>
        </template>
        <el-tag v-else type="info" size="small" data-test="realtime-anomaly-unknown">{{ $t('realtimeView.anomalyUnknown') }}</el-tag>
        <el-tag v-if="scopedAlarmCount" type="danger" size="small" data-test="realtime-alarm-count">{{ $t('realtimeMonitor.alarmCount', [scopedAlarmCount]) }}</el-tag>
      </div>
      <el-table v-if="!narrowMonitor" class="monitor-table" :data="tags" row-key="id" size="small" height="100%" :row-class-name="rowClass" data-test="realtime-table" @row-contextmenu="onTagRowContextMenu">
        <template #empty>
          <PageState :state="tableState" :description="emptyText" :retry-text="$t('common.retry')" compact @retry="manualRefresh()" />
        </template>
        <el-table-column :label="$t('realtimeView.device')" width="120" show-overflow-tooltip>
          <template #default="{ row }">{{ deviceName(row.deviceId) }}</template>
        </el-table-column>
        <el-table-column prop="name" :label="$t('realtimeView.tags')" min-width="130" show-overflow-tooltip>
          <template #default="{ row }">
            <span>{{ row.name }}</span>
            <el-tooltip v-for="lock in lockoutsOf(row)" :key="lock.id" :content="lockoutTooltip(lock)" placement="top">
              <el-tag size="small" :type="lock.kind === 'NoOperate' ? 'danger' : 'warning'" data-test="realtime-lockout">
                {{ lock.kind === 'NoOperate' ? $t('controlView.doNotOperate') : $t('controlView.underMaintenance') }}
              </el-tag>
            </el-tooltip>
            <router-link :to="{ path: '/tags/diagnostics', query: { tagId: String(row.id) } }" class="tiny td-entry" data-test="realtime-diagnostics">{{ $t('tagDiagnostics.open') }}</router-link>
          </template>
        </el-table-column>
        <el-table-column :label="$t('realtimeView.value')" width="150" align="right" show-overflow-tooltip>
          <template #default="{ row }">
            <span class="value-strong" :class="valueClass(row.id)">
              {{ displayTag(row) }} <span class="muted tiny">{{ row.unit }}</span>
            </span>
            <el-tag v-if="isDenied(row.id)" class="value-state" type="danger" size="small" data-test="realtime-subscription-denied">
              {{ $t('realtimeView.subscriptionDenied') }}
            </el-tag>
            <el-tag v-else-if="valueStateOf(row) !== 'live'" class="value-state" :type="valueStateOf(row) === 'bad-quality' ? 'danger' : 'warning'" size="small" data-test="realtime-value-state">
              {{ valueStateLabel(row) }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('realtimeMonitor.quality')" width="120" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag v-if="isDenied(row.id)" type="danger" size="small" data-test="realtime-quality-denied">{{ $t('realtimeView.subscriptionDenied') }}</el-tag>
            <el-tag v-else-if="unread(row.id)" type="info" size="small" data-test="quality-unread">{{ $t('realtimeView.unread') }}</el-tag>
            <el-tag v-else :class="{ 'tag-quiet': qualityOf(row.id) === 'Good' }" :type="qualityType(qualityOf(row.id))" size="small">
              {{ qualityText(row) }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('realtimeMonitor.activeAlarm')" min-width="135" show-overflow-tooltip>
          <template #default="{ row }"><el-button v-if="alarmsFor(row.id).length && canViewAlarms" link type="danger" data-test="realtime-alarm" @click="openAlarms(row)">{{ alarmText(row) }}</el-button><span v-else class="muted tiny">{{ alarmText(row) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('realtimeMonitor.sampleTime')" width="170" show-overflow-tooltip>
          <template #default="{ row }"><div>{{ formatTime(valueOf(row.id)?.ts) }}</div><el-tag v-if="sampleStale(row)" type="warning" size="small">{{ $t('realtimeMonitor.stale') }}</el-tag></template>
        </el-table-column>
        <el-table-column :label="$t('realtimeView.description')" min-width="160" show-overflow-tooltip>
          <template #default="{ row }"><div>{{ row.description }}</div><div v-if="valueOf(row.id)?.error" class="tiny tag-fail" data-test="realtime-point-error">{{ valueOf(row.id)?.error }}</div></template>
        </el-table-column>
        <el-table-column :label="$t('realtimeView.actions')" width="220" fixed="right">
          <template #default="{ row }"><div class="row-actions">
            <el-button v-if="canViewScreens" link data-test="realtime-screen" @click="openScreen(row)">{{ $t('alarmUx.openScreen') }}</el-button>
            <router-link v-if="canViewTrends" :to="{ path: '/trends', query: { tagId: String(row.id) } }" data-test="realtime-trend">{{ $t('realtimeView.viewTrend') }}</router-link>
            <el-button v-if="row.writable && canControlTag(row)" link type="primary" :disabled="frozen || controlOperateBlocked" data-test="realtime-write" @click="openWrite(row)">
              {{ $t('realtimeView.writeValue') }}
            </el-button>
            <span v-else class="muted tiny">{{ row.writable ? $t('realtimeView.viewerReadOnly') : $t('realtimeView.readOnly') }}</span>
          </div></template>
        </el-table-column>
      </el-table>
      <div v-else class="monitor-mobile-list" data-test="realtime-mobile-list">
        <article v-for="tag in tags" :key="tag.id" class="monitor-point" :class="rowClass({ row: tag })">
          <div class="point-heading">
            <strong>{{ tag.name }}</strong>
            <el-tag
              v-for="lock in lockoutsOf(tag)" :key="lock.id" size="small"
              :type="lock.kind === 'NoOperate' ? 'danger' : 'warning'" :title="lockoutTooltip(lock)"
              data-test="realtime-lockout"
            >{{ lock.kind === 'NoOperate' ? $t('controlView.doNotOperate') : $t('controlView.underMaintenance') }}</el-tag>
            <span class="point-value" :class="valueClass(tag.id)">
              {{ displayTag(tag) }} <small>{{ tag.unit }}</small>
              <el-tag v-if="isDenied(tag.id)" class="value-state" type="danger" size="small" data-test="realtime-subscription-denied">{{ $t('realtimeView.subscriptionDenied') }}</el-tag>
              <el-tag
                v-else-if="valueStateOf(tag) !== 'live'" class="value-state"
                :type="valueStateOf(tag) === 'bad-quality' ? 'danger' : 'warning'" size="small"
                data-test="realtime-value-state"
              >{{ valueStateLabel(tag) }}</el-tag>
            </span>
          </div>
          <div class="point-status">
            <span>{{ deviceName(tag.deviceId) }}</span>
            <span>{{ $t('realtimeMonitor.quality') }}</span>
            <el-tag v-if="isDenied(tag.id)" type="danger" size="small" data-test="realtime-quality-denied">{{ $t('realtimeView.subscriptionDenied') }}</el-tag>
            <el-tag v-else :class="{ 'tag-quiet': !unread(tag.id) && qualityOf(tag.id) === 'Good' }" :type="unread(tag.id) ? 'info' : qualityType(qualityOf(tag.id))" size="small">{{ unread(tag.id) ? $t('realtimeView.unread') : qualityText(tag) }}</el-tag>
            <el-tag v-if="sampleStale(tag)" type="warning" size="small">{{ $t('realtimeMonitor.stale') }}</el-tag>
          </div>
          <div class="point-alarm">
            <span class="muted tiny">{{ $t('realtimeMonitor.activeAlarm') }}</span>
            <el-button v-if="alarmsFor(tag.id).length && canViewAlarms" link type="danger" @click="openAlarms(tag)">{{ alarmText(tag) }}</el-button>
            <span v-else class="muted tiny">{{ alarmText(tag) }}</span>
          </div>
          <p v-if="valueOf(tag.id)?.error" class="tiny tag-fail" data-test="realtime-mobile-error">{{ valueOf(tag.id)?.error }}</p>
          <p v-else-if="tag.description !== tag.name" class="muted tiny">{{ tag.description }}</p>
          <div class="point-footer">
            <span class="muted tiny">{{ $t('realtimeMonitor.sampleTime') }} {{ formatTime(valueOf(tag.id)?.ts) }}</span>
            <el-button v-if="canViewScreens" link @click="openScreen(tag)">{{ $t('alarmUx.openScreen') }}</el-button>
            <router-link v-if="canViewTrends" :to="{ path: '/trends', query: { tagId: String(tag.id) } }" class="tiny">{{ $t('realtimeView.viewTrend') }}</router-link>
            <router-link :to="{ path: '/tags/diagnostics', query: { tagId: String(tag.id) } }" class="tiny" data-test="realtime-mobile-diagnostics">{{ $t('tagDiagnostics.open') }}</router-link>
            <el-button v-if="tag.writable && canControlTag(tag)" link type="primary" :disabled="frozen || controlOperateBlocked" @click="openWrite(tag)">{{ $t('realtimeView.writeValue') }}</el-button>
          </div>
        </article>
        <PageState v-if="!tags.length" :state="tableState" :description="emptyText" :retry-text="$t('common.retry')" compact @retry="manualRefresh()" />
      </div>
      <el-pagination :current-page="page" :page-size="100" :total="totalCount" :pager-count="5" layout="total, prev, pager, next" hide-on-single-page data-test="tag-pagination" @update:current-page="page = $event" />
    </section>

    <TagAnomalyDrawer
      v-model:visible="anomalyVisible" :device-id="filterDevice"
      :search="search.trim() || undefined" :quality="qualityFilter === 'all' ? undefined : qualityFilter"
      :state="stateFilter" @select-device="onSelectAnomalyDevice"
    />
    <CommandReceipt v-if="receiptId && !writeVisible" :id="receiptId" />
    <TagContextMenu
      :visible="contextMenu.visible"
      :x="contextMenu.x"
      :y="contextMenu.y"
      :tag="contextMenu.tag"
      @diagnose="openTagDiagnostics"
      @track="(tag) => openTagDiagnostics(tag, true)"
      @close="closeTagContextMenu"
    />
    <ControlConfirmDialog ref="confirmDialog" />
    <el-dialog v-model="writeVisible" :title="$t('realtimeView.writeTag', [writeTag?.name ?? ''])" width="420px" :close-on-click-modal="!writing" :close-on-press-escape="!writing" :show-close="!writing" data-test="realtime-write-dialog">
      <el-form label-width="90px">
        <el-form-item :label="$t('realtimeView.currentValue')">
          <span class="value-strong">{{ writeTag ? displayTag(writeTag) : '--' }}{{ writeTag && writeTag.dataType !== 'Bool' && writeTag.dataType !== 'String' ? ` ${writeTag.unit ?? ''}` : '' }}</span>
          <div class="muted tiny">{{ $t('realtimeMonitor.sampleTime') }} {{ formatTime(writeTag ? valueOf(writeTag.id)?.ts : null) }}</div>
        </el-form-item>
        <el-form-item :label="$t('realtimeView.targetValue')">
          <el-input v-if="writeTag?.dataType === 'String'" v-model="writeText" :disabled="writing || !!writeRequestId" :aria-label="$t('realtimeView.targetValue')" style="width: 100%" data-test="write-text" />
          <el-switch v-else-if="writeTag?.dataType === 'Bool'" v-model="writeValue" :active-value="1" :inactive-value="0" :disabled="writing || !!writeRequestId" :active-text="$t('realtimeMonitor.bitOne')" :inactive-text="$t('realtimeMonitor.bitZero')" data-test="write-boolean" />
          <el-input-number v-else v-model="writeValue" :disabled="writing || !!writeRequestId" :min="writeTag?.minValue ?? undefined" :max="writeTag?.maxValue ?? undefined" :aria-label="$t('realtimeView.targetValue')" style="width: 100%" data-test="write-number" />
          <div v-if="writeTag?.dataType === 'String'" class="tiny muted" style="width: 100%; margin-top: 4px" data-test="write-text-hint">
            {{ $t('realtimeView.writeTextHint', [writeTag?.textLength ?? 0]) }} · {{ $t('realtimeView.writeCurrent', [writeCurrentValue, '']) }}
          </div>
          <div v-else-if="writeTag?.dataType !== 'Bool'" class="tiny muted" style="width: 100%; margin-top: 4px" data-test="write-hints">
            {{ $t('realtimeView.writeRange', [writeTag?.minValue ?? '-', writeTag?.maxValue ?? '-', writeTag?.unit ?? '']) }}
            · {{ $t('realtimeView.writeCurrent', [writeCurrentValue, writeTag?.unit ?? '']) }}
          </div>
          <div v-if="writeTag && !writeTargetReady && !writing" class="tiny" style="width: 100%; margin-top: 4px" data-test="write-target-required">
            {{ $t('realtimeView.writeTargetRequired') }}
          </div>
        </el-form-item>
        <el-alert v-if="writeLockoutItems.length" :type="writeBlockedByLockout ? 'error' : 'warning'" :closable="false" show-icon :title="writeLockoutMessage" data-test="write-lockout-blocked" style="margin-bottom: 8px">
          <ul class="write-lockout-list">
            <li v-for="lock in writeLockoutItems" :key="lock.id" class="tiny">{{ lockoutKindLabel(lock.kind) }}：{{ lock.reason }}（{{ lock.placedBy }}）</li>
          </ul>
        </el-alert>
        <el-alert v-if="writeTag && unread(writeTag.id)" type="warning" :closable="false" show-icon :title="$t('realtimeView.writeReferenceMissing')" data-test="write-reference-missing" />
        <el-alert v-else-if="writeTag && !unread(writeTag.id) && tagPathSwitching(writeTag)" type="warning" :closable="false" show-icon :title="$t('realtimeMonitor.pathSwitching')" data-test="write-path-switching" />
        <el-alert v-else-if="writeTag && !unread(writeTag.id) && acquisitionError" type="warning" :closable="false" show-icon :title="$t('realtimeMonitor.acquisitionUnknown')" data-test="write-path-unknown" />
        <el-alert v-else-if="writeTag && !unread(writeTag.id) && (sampleStale(writeTag) || qualityOf(writeTag.id) !== 'Good')" type="warning" :closable="false" show-icon :title="$t('realtimeMonitor.writeReferenceWarning')" data-test="write-reference-warning" />
        <el-alert type="warning" :closable="false" show-icon :title="writeRequestId ? $t('realtimeView.operationKeepsOriginalCommandId') : $t('realtimeView.limitsInterlocksTagsOutControl')" />
        <el-alert v-if="writeError" type="error" :closable="false" show-icon :title="writeError" style="margin-top: 8px" data-test="realtime-write-error" />
        <div v-if="writeStatus" class="write-status" data-test="write-status">
          <el-tag :type="writeStatus === 'readback-confirmed' ? 'success' : writeStatus === 'unknown' ? 'warning' : 'info'" size="small">
            {{ $t(writeStatusKeys[writeStatus]) }}
          </el-tag>
        </div>
        <CommandReceipt v-if="receiptId && writeVisible" :id="receiptId" />
      </el-form>
      <template #footer>
        <el-button v-if="writeStatus === 'unknown' && writeRequestId" :disabled="writing" data-test="write-restart" @click="restartWrite">{{ $t('realtimeView.confirmResend') }}</el-button>
        <el-button :disabled="writing" @click="writeVisible = false">{{ $t('realtimeView.cancel') }}</el-button>
        <el-button type="primary" :loading="writing" :disabled="writing || writeBlockedByLockout || controlOperateBlocked" @click="submitWrite">{{ $t('realtimeView.download') }}</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="screenPicker" :title="$t('alarmUx.pickScreen')" width="420px" data-test="realtime-screen-picker">
      <div class="screen-picker">
        <el-button v-for="screen in screenMatches" :key="screen.id" data-test="realtime-screen-choice" @click="goScreen(screen.id)">{{ screen.name }}</el-button>
      </div>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import CommandReceipt from '../components/CommandReceipt.vue'
import TagContextMenu from '../components/tags/TagContextMenu.vue'
import DataTrustBadge from '../components/DataTrustBadge.vue'
import TagAnomalyDrawer from '../components/TagAnomalyDrawer.vue'
import { deriveDataTrustState } from '../components/dataTrust'
import { writeFeedbackForError, writeFeedbackForResult, type WriteFeedbackState } from '../components/commandFeedback'
import { deriveTagValueState, tagValueStateLabelKeys, type TagValueState } from '../components/tagValueState'
import { isSampleStale } from '../components/sampleFreshness'
import PageState from '../components/PageState.vue'
import { createCommandId } from '../api/commandTypes'
import { Close, Refresh, VideoPause, VideoPlay } from '@element-plus/icons-vue'
import { hubState as realtimeHubState, onHubReconnected, onTagSubscriptionStateChange, retryDeniedSubscriptions, subscribeTags, tagSubscriptionState, type TagSubscription } from '../realtime/hub'
import { useControlLink } from '../realtime/controlLink'
import { alarmApi, commandApi, deviceApi, healthApi, realtimeApi, tagApi } from '../api'
import { loadPublishedScreenIndex } from '../screens/screenTagIndex'
import ControlConfirmDialog from '../components/ControlConfirmDialog.vue'
import PageStatusBar, { type PageIssue } from '../components/PageStatusBar.vue'
import { controlApi, type ControlCheck } from '../api/control'
import { commandErrorMessage, errorMessage } from '../api/http'
import { useAuthStore } from '../stores/auth'
import type { AlarmEvent, Device, Tag, TagQuality, TagValue } from '../types'
import {
  canActOnDevice,
  formatTime,
  formatValue,
  qualityLabels,
  withSimulationLabel,
  qualityType
} from '../utils'
import { tr } from '../i18n'
import { usePolling } from '../composables/usePolling'
import { useNowTicker } from '../composables/useNowTicker'
import { lockoutBlocks, lockoutKindLabel, lockoutTooltip, lockoutsFor, useActiveLockouts } from '../composables/useControlLockouts'
import type { ControlLockout } from '../api/control'
import { isAcquisitionPathSwitching } from '../composables/acquisitionPathHint'
import { visibleNavItems } from '../nav/catalog'
import { positiveQueryId } from '../nav/query'
import { addTagView, loadTagViews, removeTagView, type TagView, type TagViewFilters } from '../composables/tagViews'

const auth = useAuthStore()
const router = useRouter()

const contextMenu = reactive<{ visible: boolean; x: number; y: number; tag: { id: number; name: string } | null }>({ visible: false, x: 0, y: 0, tag: null })
function openTagContextMenu(tag: { id: number; name: string }, event: MouseEvent): void {
  event.preventDefault()
  contextMenu.tag = { id: tag.id, name: tag.name }
  contextMenu.x = Math.max(8, Math.min(event.clientX, window.innerWidth - 200))
  contextMenu.y = Math.max(8, Math.min(event.clientY, window.innerHeight - 120))
  contextMenu.visible = true
}
function onTagRowContextMenu(row: Tag, _column: unknown, event: MouseEvent): void {
  openTagContextMenu(row, event)
}
function closeTagContextMenu(): void {
  contextMenu.visible = false
}
function openTagDiagnostics(tag: { id: number; name: string }, track = false): void {
  contextMenu.visible = false
  void router.push({
    path: '/tags/diagnostics',
    query: track ? { tagId: String(tag.id), track: '60' } : { tagId: String(tag.id) }
  })
}
const { lockouts: activeLockouts } = useActiveLockouts()
const lockoutMap = computed(() => {
  const map = new Map<number, ControlLockout[]>()
  for (const tag of tags.value) {
    const list = lockoutsFor(tag, activeLockouts.value)
    if (list.length) map.set(tag.id, list)
  }
  return map
})
function lockoutsOf(tag: Tag): ControlLockout[] { return lockoutMap.value.get(tag.id) ?? [] }
function lockoutClass(tag: Tag): string {
  const list = lockoutsOf(tag)
  if (!list.length) return ''
  return list.some(item => item.kind === 'NoOperate') ? 'row-lockout' : 'row-lockout-maintenance'
}
// 7 列表格在 769–960px 的窄桌面会被压到不可读；比全局 isMobile 提前切换为卡片列表。
const narrowQuery = window.matchMedia('(max-width: 960px), (pointer: coarse) and (max-width: 1024px)')
const narrowMonitor = ref(narrowQuery.matches)
function onNarrowChange(event: MediaQueryListEvent): void { narrowMonitor.value = event.matches }
const canViewAlarms = computed(() => visibleNavItems(auth.user).some(item => item.path === '/alarms'))
const canViewTrends = computed(() => visibleNavItems(auth.user).some(item => item.path === '/trends'))
const canViewScreens = computed(() => visibleNavItems(auth.user).some(item => item.path === '/screens'))
const alarms = ref<AlarmEvent[]>([]), alarmError = ref(''), alarmsLoaded = ref(false), alarmsCapped = ref(false)
const alarmIndex = computed(() => {
  const index = new Map<number, AlarmEvent[]>()
  for (const alarm of alarms.value) {
    if (!alarm.tagId || alarm.endTs) continue
    index.set(alarm.tagId, [...(index.get(alarm.tagId) ?? []), alarm])
  }
  return index
})
const devices = ref<Device[]>([])
const tags = ref<Tag[]>([])
const totalCount = ref(0)
const abnormalTotal = ref(0)
const badQualityTotal = ref(0)
const staleTotal = ref(0)
const missingTotal = ref(0)
const anomalyCountsKnown = ref(true)
const offlineDeviceCount = ref<number | null>(null)
const deviceIndex = computed(() => new Map(devices.value.map(device => [device.id, device])))
const acquisitionByDevice = ref<Record<number, import('../types').DeviceAcquisitionInfo>>({})
const acquisitionError = ref('')
async function loadAcquisition(): Promise<void> {
  try {
    const rows = await deviceApi.acquisition()
    acquisitionByDevice.value = Object.fromEntries(rows.map(row => [row.deviceId, row]))
    acquisitionError.value = ''
  } catch (error) {
    acquisitionError.value = errorMessage(error, tr('realtimeMonitor.acquisitionUnknown'))
  }
}
function tagPathSwitching(tag: Tag): boolean {
  if (tag.deviceId == null) return false
  return isAcquisitionPathSwitching(acquisitionByDevice.value[tag.deviceId], now.value)
}
const loadError = ref('')
const configError = ref('')
const snapshotError = ref('')
const freshnessAfterMs = ref<Record<number, number>>({})
const freshnessError = ref(''), freshnessReady = ref(false), reconnectAt = ref(0)
const configReady = ref(false), configLoading = ref(false), lastSnapshotAt = ref(0), lastConfigAt = ref(0)
const { now } = useNowTicker()
function canControlTag(tag: Tag): boolean {
  return canActOnDevice(auth.user, 'Control', devices.value, tag.deviceId)
}
const route = useRoute()
const initialQuery = route.query
const filterDevice = ref<number | undefined>(positiveQueryId(initialQuery.deviceId))
const deviceState = ref<'offline' | ''>(initialQuery.deviceState === 'offline' ? 'offline' : '')
const attentionDeviceIds = ref<Set<number>>(new Set())
const attentionReady = ref(initialQuery.deviceState !== 'offline')
const attentionError = ref('')
const search = ref(typeof initialQuery.search === 'string' ? initialQuery.search : '')
// 现场排查时先看坏质量：按质量筛选 + 异常行高亮，比逐个扫表快得多
const qualityFilter = ref<'all' | 'abnormal' | 'good'>(
  initialQuery.quality === 'abnormal' || initialQuery.quality === 'good' ? initialQuery.quality : 'all'
)
const stateFilter = ref<'bad' | 'stale' | 'missing' | ''>(
  initialQuery.state === 'bad' || initialQuery.state === 'stale' || initialQuery.state === 'missing' ? initialQuery.state : ''
)
const sortOrder = ref<'configuration' | 'abnormal'>(initialQuery.sort === 'abnormal' ? 'abnormal' : 'configuration')
watch(() => route.query.deviceId, value => {
  filterDevice.value = positiveQueryId(value)
}, { immediate: true })
watch(() => route.query.deviceState, value => {
  deviceState.value = value === 'offline' ? 'offline' : ''
})
watch(deviceState, () => { if (deviceState.value === 'offline') attentionReady.value = false })
const hasFilters = computed(() => !!filterDevice.value || !!search.value || qualityFilter.value !== 'all' || !!stateFilter.value || deviceState.value === 'offline')
function resetFilters(): void { filterDevice.value = undefined; search.value = ''; qualityFilter.value = 'all'; stateFilter.value = ''; deviceState.value = '' }
const savedViews = ref<TagView[]>([])
const activeViewId = ref('')
let applyingView = false
const anomalyVisible = ref(false)
function onSelectAnomalyDevice(deviceId: number): void {
  filterDevice.value = deviceId
}
function currentViewFilters(): TagViewFilters {
  return {
    deviceId: filterDevice.value,
    search: search.value,
    quality: qualityFilter.value,
    state: stateFilter.value,
    sort: sortOrder.value,
    deviceState: deviceState.value
  }
}
async function saveCurrentView(): Promise<void> {
  try {
    const result = await ElMessageBox.prompt(tr('realtimeView.viewNamePrompt'), tr('realtimeView.saveView'), {
      inputPlaceholder: tr('realtimeView.viewNamePlaceholder'),
      confirmButtonText: tr('common.confirm'),
      cancelButtonText: tr('common.cancel')
    })
    const name = result.value?.trim()
    if (!name) return
    savedViews.value = addTagView(auth.user?.userName, name, currentViewFilters())
    activeViewId.value = savedViews.value[0]?.id ?? ''
    ElMessage.success(tr('realtimeView.viewSaved'))
  } catch {
    /* prompt cancelled */
  }
}
function applySavedView(id: string): void {
  const view = savedViews.value.find(item => item.id === id)
  if (!view) return
  applyingView = true
  filterDevice.value = view.filters.deviceId
  search.value = view.filters.search ?? ''
  qualityFilter.value = view.filters.quality
  stateFilter.value = view.filters.state
  sortOrder.value = view.filters.sort
  deviceState.value = view.filters.deviceState
  page.value = 1
  void nextTick(() => { applyingView = false })
}
function deleteActiveView(): void {
  if (!activeViewId.value) return
  savedViews.value = removeTagView(auth.user?.userName, activeViewId.value)
  activeViewId.value = ''
  ElMessage.success(tr('realtimeView.viewDeleted'))
}
function toggleState(state: 'bad' | 'stale' | 'missing'): void {
  if (stateFilter.value === state) {
    stateFilter.value = ''
    return
  }
  stateFilter.value = state
  qualityFilter.value = 'all'
}
function toggleOffline(): void {
  deviceState.value = deviceState.value === 'offline' ? '' : 'offline'
}
// 暂停刷新：数值不断变化时冻结表格，便于读数与截图
const frozen = ref(false)
const frozenAt = ref<number | null>(null), snapshotLoading = ref(false)
let snapshotSeq = 0, tagQuerySeq = 0, disposed = false
let snapshotTask: Promise<void> | null = null
let lastCatalogKey = ''
const values = reactive<Record<number, TagValue>>({})
// 连接恢复不等于数据恢复：只有重连之后收到的新样本才清除「断线后待核验」。
const receivedSinceReconnect = computed(() => tags.value.every(tag => {
  const value = values[tag.id]
  return !value || reconnectAt.value === 0 || value.ts >= reconnectAt.value
}))
const pendingValues = new Map<number, TagValue>()
let valueFrame = 0
function flushPendingValues(): void {
  valueFrame = 0
  for (const value of pendingValues.values()) {
    if (!values[value.tagId] || value.ts >= values[value.tagId].ts) values[value.tagId] = value
  }
  pendingValues.clear()
}
function scheduleValueFlush(): void {
  if (!valueFrame) valueFrame = window.requestAnimationFrame(flushPendingValues)
}
// 连接状态由共享连接模块统一维护（disconnected / connecting / connected / reconnecting）
const hubState = realtimeHubState()
const { blocked: controlLinkBlocked, message: controlLinkMessage } = useControlLink()
// 实时页的写操作还要求共享实时连接已对齐快照（hubState=connected），避免断线/重连对齐期间对过期值下发控制。
const controlOperateBlocked = computed(() => controlLinkBlocked.value || hubState.value !== 'connected')
const controlOperateMessage = computed(() => controlLinkBlocked.value ? controlLinkMessage.value : tr('controlLink.blockedRealtime'))
const connectionLabel = computed(() => ({
  connected: tr('realtimeMonitor.connection.connected'),
  connecting: tr('realtimeMonitor.connection.connecting'),
  reconnecting: tr('realtimeMonitor.connection.reconnecting'),
  disconnected: tr('realtimeMonitor.connection.disconnected')
})[hubState.value])

let subscription: TagSubscription | undefined
let disposeReconnected: (() => void) | undefined
let disposeSubscriptionState: (() => void) | undefined
let subscriptionKey = ''

const page = ref(positiveQueryId(initialQuery.page) ?? 1)
// 筛选、排序和页码都是排查上下文：下钻返回、刷新或分享链接后应回到同一张列表。
function syncUrl(): void {
  if (route.path !== '/realtime') return
  const query = {
    ...route.query,
    deviceId: filterDevice.value ? String(filterDevice.value) : undefined,
    search: search.value || undefined,
    quality: qualityFilter.value === 'all' ? undefined : qualityFilter.value,
    state: stateFilter.value || undefined,
    sort: sortOrder.value === 'configuration' ? undefined : sortOrder.value,
    deviceState: deviceState.value === 'offline' ? 'offline' : undefined,
    page: page.value > 1 ? String(page.value) : undefined
  }
  const keys = ['deviceId', 'search', 'quality', 'state', 'sort', 'deviceState', 'page'] as const
  if (keys.every(key => query[key] === route.query[key])) return
  void router.replace({ query })
}
watch([filterDevice, search, qualityFilter, stateFilter, sortOrder, deviceState], () => {
  page.value = 1
  if (!applyingView) activeViewId.value = ''
}, { flush: 'sync' })
watch([filterDevice, search, qualityFilter, stateFilter, sortOrder, deviceState, page], syncUrl)
watch(totalCount, total => {
  const last = Math.max(1, Math.ceil(total / 100))
  if (page.value > last) page.value = last
})

// 当前筛选范围内质量非良好的测点数（未采集到值的测点也算），用于顶部一眼可见
// 快照整体失败时所有测点都会显示“未读取”，此时异常计数没有参考意义，直接隐藏。
const abnormalCount = computed(() => anomalyCountsKnown.value ? abnormalTotal.value : null)
const staleCount = computed(() => tags.value.filter(sampleStale).length)
const missingCount = computed(() => tags.value.filter(tag => !values[tag.id]).length)
const lastDataAt = computed(() => Object.values(values).reduce((max, value) => Math.max(max, value.ts), 0) || lastSnapshotAt.value || null)
const realtimeTrustState = computed(() => deriveDataTrustState({
  hasValue: tags.value.length > 0 && missingCount.value < tags.value.length,
  quality: tags.value.some(tag => values[tag.id] && values[tag.id]!.quality !== 'Good') ? 'Bad' : 'Good',
  stale: staleCount.value > 0,
  unverified: !freshnessReady.value || !!snapshotError.value || !!freshnessError.value,
  connected: hubState.value === 'connected',
  unreadCount: missingCount.value,
  receivedSinceReconnect: receivedSinceReconnect.value
}))
// 实时页同时可能出现配置、快照、报警、画面索引和过期数据五类提示：统一交给状态条折叠展示。
const pageIssues = computed<PageIssue[]>(() => {
  const issues: PageIssue[] = []
  if (loadError.value) issues.push({ id: 'load', test: 'realtime-load-error', level: 'error', message: loadError.value, action: tr('realtimeMonitor.retry'), actionTest: 'realtime-load-retry' })
  if (configError.value) issues.push({ id: 'config', test: 'realtime-config-error', level: 'warning', message: configError.value, action: tr('realtimeMonitor.retry'), actionTest: 'realtime-config-retry' })
  if (snapshotError.value) issues.push({ id: 'snapshot', test: 'realtime-snapshot-error', level: 'error', message: snapshotError.value, action: tr('realtimeMonitor.retry'), actionTest: 'realtime-snapshot-retry' })
  if (freshnessError.value) issues.push({ id: 'freshness', test: 'realtime-freshness-error', level: 'warning', message: freshnessError.value, action: tr('realtimeMonitor.retry'), actionTest: 'realtime-freshness-retry' })
  if (alarmError.value) issues.push({ id: 'alarms', test: 'realtime-alarm-error', level: 'warning', message: alarmError.value })
  if (alarmsCapped.value && !alarmError.value) issues.push({ id: 'capped', test: 'realtime-alarm-capped', level: 'warning', message: tr('realtimeMonitor.alarmsLimited') })
  if (screenError.value) issues.push({ id: 'screen', test: 'realtime-screen-error', level: 'warning', message: screenError.value })
  if (acquisitionError.value) issues.push({ id: 'acquisition', test: 'realtime-acquisition-error', level: 'warning', message: acquisitionError.value, action: tr('realtimeMonitor.retry'), actionTest: 'realtime-acquisition-retry' })
  if ((staleCount.value || snapshotError.value) && !frozen.value) {
    issues.push({
      id: 'stale', test: 'realtime-stale', level: 'warning',
      message: snapshotError.value ? tr('realtimeMonitor.snapshotValuesStale') : tr('realtimeMonitor.staleCount', [staleCount.value]),
      action: tr('realtimeMonitor.retry'), actionTest: 'realtime-stale-retry'
    })
  }
  return issues
})
function onStatusAction(id?: string): void {
  if (id === 'acquisition') { void loadAcquisition(); return }
  void manualRefresh()
}
const scopedAlarmCount = computed(() => tags.value.reduce((total, tag) => total + alarmsFor(tag.id).length, 0))
const emptyText = computed(() => loadError.value || configError.value || attentionError.value || (!configReady.value || deviceState.value === 'offline' && !attentionReady.value ? tr('realtimeMonitor.loading') : hasFilters.value ? tr('realtimeMonitor.noMatch') : tr('realtimeView.noTags')))
// 把三种"无行可显示"的原因分开：加载中显示骨架、失败显示错误+重试、其余才是真正的空结果。
const tableState = computed<'loading' | 'error' | 'empty' | 'ready'>(() => {
  if (loadError.value || configError.value || attentionError.value) return 'error'
  if (!configReady.value || (deviceState.value === 'offline' && !attentionReady.value)) return 'loading'
  return tags.value.length ? 'ready' : 'empty'
})

function valueOf(tagId: number): TagValue | undefined {
  return values[tagId]
}

function displayTag(tag: Tag): string {
  const value = values[tag.id]
  if (!value) return '--'
  if (tag.dataType === 'String') return value.text ?? '--'
  if (tag.dataType === 'Bool') return tr(value.value !== 0 ? 'realtimeMonitor.bitOne' : 'realtimeMonitor.bitZero')
  if (['Int16', 'UInt16', 'Int32', 'UInt32'].includes(tag.dataType)) return value.value.toLocaleString('en-US', { useGrouping: false, maximumFractionDigits: 0 })
  return formatValue(value.value, 2)
}
function sampleStale(tag: Tag): boolean {
  const value = values[tag.id]
  if (!value) return false
  const threshold = freshnessAfterMs.value[tag.id]
  // 时效接口成功但没有返回该点时，用最小阈值兜底；接口整体失败仍由“未核实”状态表达，不谎称过期。
  const effective = threshold ?? (!freshnessError.value && freshnessReady.value ? 15_000 : undefined)
  // now.value 提供响应式节拍；Date.now() 兜底定时器被浏览器/测试时钟暂停的情况。
  const current = Math.max(now.value, Date.now())
  return isSampleStale(value.ts, current, effective)
}
function valueStateOf(tag: Tag): TagValueState {
  const value = values[tag.id]
  return deriveTagValueState({
    hasValue: !!value,
    quality: value?.quality,
    stale: sampleStale(tag),
    simulated: value?.simulated,
    receivedSinceReconnect: !value || reconnectAt.value === 0 || value.ts >= reconnectAt.value
  })
}
function valueStateLabel(tag: Tag): string {
  const state = valueStateOf(tag)
  return state === 'live' ? '' : tr(tagValueStateLabelKeys[state])
}
function qualityText(tag: Tag): string {
  if (qualityOf(tag.id) !== 'Good' && tagPathSwitching(tag)) return tr('realtimeMonitor.pathSwitching')
  const quality = qualityOf(tag.id)
  const label = quality === 'Good' ? tr('realtimeMonitor.good') : qualityLabels[quality]
  const text = withSimulationLabel(label, values[tag.id]?.simulated)
  if (acquisitionError.value) return tr('realtimeMonitor.qualityPathUnknown', [text])
  return text
}
function alarmsFor(tagId: number): AlarmEvent[] { return alarmIndex.value.get(tagId) ?? [] }
function alarmText(tag: Tag): string {
  if (!canViewAlarms.value) return tr('realtimeMonitor.alarmUnavailable')
  if (alarmError.value || !alarmsLoaded.value) return tr('realtimeMonitor.alarmUnknown')
  const events = alarmsFor(tag.id)
  if (!events.length) return alarmsCapped.value ? tr('realtimeMonitor.alarmUnlisted') : tr('realtimeMonitor.noAlarmObserved')
  return tr('realtimeMonitor.alarmCount', [events.length]) + (events.some(alarm => alarm.suppressed || alarm.shelved) ? ` · ${tr('realtimeMonitor.protectedAlarm')}` : '')
}
function openAlarms(tag: Tag): void {
  if (!canViewAlarms.value) return
  const events = alarmsFor(tag.id)
  const state = events.some(alarm => !alarm.suppressed && !alarm.shelved) ? 'active' : events.some(alarm => alarm.suppressed) ? 'suppressed' : 'shelved'
  void router.push({ path: '/alarms', query: { tagId: String(tag.id), state } })
}
const screenPicker = ref(false)
const screenMatches = ref<{ id: number; name: string }[]>([])
const screenError = ref('')
let screenIndex: Map<number, { id: number; name: string }[]> | null = null
function goScreen(id: number): void {
  screenPicker.value = false
  void router.push(`/screens/${id}`)
}
async function openScreen(tag: Tag): Promise<void> {
  screenError.value = ''
  if (!canViewScreens.value) return
  try {
    if (!screenIndex) screenIndex = await loadPublishedScreenIndex()
  } catch (error) {
    screenIndex = null
    screenError.value = errorMessage(error, tr('alarmUx.screenLookupFailed'))
    return
  }
  const matches = screenIndex.get(tag.id) ?? []
  if (!matches.length) { screenError.value = tr('alarmUx.noScreen'); return }
  if (matches.length === 1) { await router.push(`/screens/${matches[0].id}`); return }
  screenMatches.value = matches
  screenPicker.value = true
}
async function loadAlarms(): Promise<void> {
  if (!canViewAlarms.value) return
  try {
    const result = await alarmApi.query({ activeOnly: true, priorityFirst: true, limit: 2000 })
    if (disposed || frozen.value) return
    alarms.value = result
    alarmsLoaded.value = true
    alarmsCapped.value = result.length >= 2000
    alarmError.value = ''
  } catch (error) {
    if (!disposed) alarmError.value = errorMessage(error, tr('realtimeMonitor.alarmsFailed'))
  }
}

function qualityOf(tagId: number): TagQuality {
  return values[tagId]?.quality ?? 'Bad'
}

function unread(tagId: number): boolean {
  return values[tagId] == null
}

function valueClass(tagId: number): string {
  if (unread(tagId)) return ''
  const quality = qualityOf(tagId)
  if (quality === 'Good') return ''
  if (quality === 'CommFailure') return 'tag-fail'
  return 'tag-bad'
}

// 异常质量整行着色，避免只靠数值颜色在长表里漏看
function rowClass({ row }: { row: Tag }): string {
  const classes: string[] = []
  if (isDenied(row.id)) classes.push('row-denied')
  if (!unread(row.id)) {
    const quality = qualityOf(row.id)
    if (quality !== 'Good') classes.push(quality === 'Uncertain' ? 'row-quality-warn' : 'row-quality-bad')
  }
  const lockout = lockoutClass(row)
  if (lockout) classes.push(lockout)
  return classes.join(' ')
}

function deviceName(id: number | null): string {
  if (id === null) return tr('realtimeView.calculatedTags')
  return deviceIndex.value.get(id)?.name ?? `#${id}`
}

async function loadSnapshot(force = false): Promise<void> {
  if (frozen.value || disposed || !configReady.value) return
  // 同一时刻只保留一个快照请求：轮询与目录/手动刷新重叠时复用进行中的请求，
  // 手动刷新等到当前请求结束后再发起一次，避免重复请求把页面与 mock 压出并发问题。
  if (snapshotTask) {
    await snapshotTask
    if (!force || frozen.value || disposed || !configReady.value) return
  }
  const task = loadSnapshotCore()
  snapshotTask = task
  try { await task } finally { if (snapshotTask === task) snapshotTask = null }
}

async function loadSnapshotCore(): Promise<void> {
  const seq = ++snapshotSeq
  snapshotLoading.value = true
  try {
    const ids = tags.value.map(tag => tag.id)
    const snapshot = ids.length ? await realtimeApi.get(ids) : []
    if (seq !== snapshotSeq || disposed || frozen.value) return
    for (const item of snapshot) {
      // 订阅已被服务端拒绝的测点不接收任何来源的缓存回填。
      if (isDenied(item.tagId)) continue
      if (!values[item.tagId] || item.ts >= values[item.tagId].ts) values[item.tagId] = item
    }

    snapshotError.value = ''
    lastSnapshotAt.value = Date.now()

  } catch (error) {
    if (seq !== snapshotSeq || disposed || frozen.value) return
    snapshotError.value = errorMessage(error, tr('realtimeView.failedReadLiveValues'))
  } finally {
    if (seq === snapshotSeq) snapshotLoading.value = false
  }
}

function toggleFreeze(): void {
  frozen.value = !frozen.value
  if (frozen.value) {
    frozenAt.value = Date.now()
    snapshotSeq++
    snapshotLoading.value = false
  } else frozenAt.value = null
  // 恢复时补一次快照，冻结期间的变化不会丢
  if (!frozen.value) void refresh()
}

function applyValue(value: TagValue): void {
  // 暂停期间丢弃推送，恢复时统一拉快照，避免读数时表格跳动
  if (frozen.value || disposed || isDenied(value.tagId)) return
  if (values[value.tagId] && value.ts < values[value.tagId].ts) return
  pendingValues.set(value.tagId, value)
  scheduleValueFlush()
}

const deniedTags = ref<Set<number>>(new Set())
function isDenied(tagId: number): boolean {
  return deniedTags.value.has(tagId)
}
function setDeniedTag(tagId: number, denied: boolean): void {
  if (deniedTags.value.has(tagId) === denied) return
  const next = new Set(deniedTags.value)
  if (denied) next.add(tagId)
  else next.delete(tagId)
  deniedTags.value = next
}
function refreshDeniedTags(): void {
  const next = new Set<number>()
  for (const tag of tags.value) {
    if (tagSubscriptionState(tag.id) !== 'denied') continue
    next.add(tag.id)
    purgeTagValue(tag.id)
  }
  deniedTags.value = next
}
function purgeTagValue(tagId: number): void {
  pendingValues.delete(tagId)
  delete values[tagId]
}

// 共享连接按 tagId 只回传本页订阅的测点，无需再自行过滤；
// 订阅走引用计数，离开页面时释放，不影响其他页面订阅的同一测点。
function currentTagKey(): string {
  return tags.value.map(tag => tag.id).sort((left, right) => left - right).join(',')
}

async function startSubscription(): Promise<void> {
  const key = currentTagKey()
  if (subscription && key === subscriptionKey) return
  const next = await subscribeTags(tags.value.map((x) => x.id), applyValue)
  if (disposed) { next.dispose(); return }
  // 先订阅新的再释放旧的：重叠测点不会出现取消/重订抖动
  subscription?.dispose()
  subscription = next
  subscriptionKey = key
  refreshDeniedTags()
}

const confirmDialog = ref<InstanceType<typeof ControlConfirmDialog> | null>(null)
const writeVisible = ref(false)
const writing = ref(false)
const writeError = ref('')
const writeTag = ref<Tag | null>(null)
const writeLockoutItems = computed(() => writeTag.value ? lockoutsOf(writeTag.value) : [])
const writeBlockedByLockout = computed(() => writeLockoutItems.value.some(item => lockoutBlocks(item, auth.user?.id)))
const writeLockoutMessage = computed(() => {
  if (!writeBlockedByLockout.value) return tr('controlLockout.maintenancePlacerAllowed')
  const kinds = writeLockoutItems.value.filter(item => lockoutBlocks(item, auth.user?.id)).map(item => lockoutKindLabel(item.kind))
  return tr('controlLockout.writeBlocked', [Array.from(new Set(kinds)).join('、')])
})
const writeValue = ref<number | undefined>(undefined)
const writeText = ref('')
const writeRequestId = ref<string | null>(null), receiptId = ref<string | null>(null)
const writeStatus = ref<WriteFeedbackState | null>(null)
const unresolvedWrites = reactive<Record<number, { requestId: string; message: string }>>({})
const writeStatusKeys: Record<WriteFeedbackState, string> = {
  'not-sent': 'realtimeView.writeStatusNotSent',
  'pending-review': 'realtimeView.writeStatusPendingReview',
  'readback-confirmed': 'realtimeView.writeStatusReadback',
  unknown: 'realtimeView.writeStatusUnknown'
}

const writeReferenceUsable = computed(() => {
  const tag = writeTag.value
  if (!tag) return false
  const value = values[tag.id]
  return !!value && qualityOf(tag.id) === 'Good' && !sampleStale(tag) && !tagPathSwitching(tag) && !acquisitionError.value
})
const writeReferenceMessage = computed(() => {
  const tag = writeTag.value
  if (!tag) return ''
  if (!values[tag.id]) return tr('realtimeView.writeReferenceMissing')
  if (qualityOf(tag.id) !== 'Good') return tr('realtimeMonitor.writeReferenceWarning')
  if (sampleStale(tag)) return tr('realtimeView.writeReferenceStale')
  if (tagPathSwitching(tag)) return tr('realtimeMonitor.pathSwitching')
  if (acquisitionError.value) return tr('realtimeMonitor.acquisitionUnknown')
  return ''
})
const writeTargetReady = computed(() => {
  const tag = writeTag.value
  if (!tag) return false
  if (tag.dataType === 'String') {
    return writeText.value.trim().length > 0 && new TextEncoder().encode(writeText.value).length <= tag.textLength
  }
  const target = writeValue.value
  if (typeof target !== 'number' || !Number.isFinite(target)) return false
  if (['Int16', 'UInt16', 'Int32', 'UInt32'].includes(tag.dataType) && !Number.isInteger(target)) return false
  if (tag.dataType === 'Bool' && target !== 0 && target !== 1) return false
  if (tag.minValue != null && target < tag.minValue) return false
  if (tag.maxValue != null && target > tag.maxValue) return false
  return true
})

// 写值前给出当前值参考：无可用读数时不预填目标值，避免把下限或 0 当成操作员意图。
const writeCurrentValue = computed(() => {
  const tag = writeTag.value
  if (!tag) return '--'
  const value = values[tag.id]
  if (!value) return '--'
  return tag.dataType === 'String' ? (value.text ?? '--')
    : tag.dataType === 'Bool' ? (value.value !== 0 ? '1' : '0')
    : formatValue(value.value, 2)
})

function openWrite(tag: Tag): void {
  if (frozen.value || controlOperateBlocked.value) return
  const unresolved = unresolvedWrites[tag.id]
  writeTag.value = tag
  writeStatus.value = unresolved ? 'unknown' : null
  writeRequestId.value = unresolved?.requestId ?? null
  receiptId.value = unresolved?.requestId ?? null
  writeError.value = unresolved ? tr('realtimeView.writePreviousUnknown') : ''
  const value = values[tag.id]
  const usable = !!value && qualityOf(tag.id) === 'Good' && !sampleStale(tag) && !tagPathSwitching(tag) && !acquisitionError.value
  writeValue.value = usable
    ? tag.dataType === 'Bool' ? (value!.value !== 0 ? 1 : 0) : value!.value
    : undefined
  writeText.value = usable ? (value!.text ?? '') : ''
  writeVisible.value = true
}

function restartWrite(): void {
  const tag = writeTag.value
  if (!tag) return
  delete unresolvedWrites[tag.id]
  writeRequestId.value = null
  receiptId.value = null
  writeStatus.value = null
  writeError.value = ''
  writeValue.value = undefined
  writeText.value = ''
}

function markUnresolvedWrite(tag: Tag, requestId: string | null): void {
  if (!requestId) return
  receiptId.value = requestId
  unresolvedWrites[tag.id] = { requestId, message: tr('realtimeView.writePreviousUnknown') }
}

function clearUnresolvedWrite(tag: Tag): void {
  delete unresolvedWrites[tag.id]
}

function applyWriteResult(tag: Tag, result: Awaited<ReturnType<typeof commandApi.write>>): void {
  writeStatus.value = writeFeedbackForResult(result)
  if (result.pending) {
    ElMessage.warning(tr('realtimeView.submittedDualApprovalWaitingAnother'))
    writeVisible.value = false
    return
  }
  if (result.success) {
    clearUnresolvedWrite(tag)
    ElMessage.success(tr('realtimeView.writtenReadBack', [formatValue(result.readBack)]))
    writeVisible.value = false
    void loadSnapshot(true)
    return
  }
  writeError.value = result.message || tr('realtimeView.writeFailed')
  if (writeStatus.value === 'unknown') markUnresolvedWrite(tag, result.commandId ?? writeRequestId.value)
}

async function submitWrite(): Promise<void> {
  const tag = writeTag.value, target = writeValue.value
  if (!tag || frozen.value || writing.value || disposed) return
  if (controlOperateBlocked.value) {
    writeError.value = controlOperateMessage.value
    return
  }
  if (writeBlockedByLockout.value) {
    writeError.value = writeLockoutMessage.value
    return
  }
  if (!writeTargetReady.value) {
    writeError.value = target === undefined
      ? tr('realtimeView.writeTargetRequiredCheck')
      : tr('realtimeMonitor.invalidWrite')
    return
  }
  if (tag.dataType === 'String') {
    const text = writeText.value
    const bytes = new TextEncoder().encode(text).length
    if (bytes > tag.textLength) {
      writeError.value = tr('realtimeView.writeTextTooLong', [tag.textLength])
      return
    }
    writing.value = true
    writeError.value = ''
    writeStatus.value = null
    try {
      let check: ControlCheck
      try {
        check = await controlApi.checkText(tag.id, text)
      } catch (error) {
        if (!disposed) writeError.value = tr('commandUx.checkFailed', [errorMessage(error, tr('controlConfirmDialog.controlCheckFailed'))])
        return
      }
      if (check.refusals.length) { writeError.value = check.refusals.join('；'); return }
      if (check.requireConfirm) {
        const confirmed = await confirmDialog.value?.open(tag.id, text, tr('realtimeView.write', [tag.name]), check, tag.unit) ?? false
        if (!confirmed) return
        if (disposed || frozen.value) return
      }
      writeRequestId.value ??= createCommandId()
      const result = await commandApi.write(tag.id, 0, writeRequestId.value, true, text)
      receiptId.value = result.commandId ?? writeRequestId.value
      applyWriteResult(tag, result)
    } catch (error) {
      if (disposed) return
      writeStatus.value = writeFeedbackForError(error)
      if (writeStatus.value === 'unknown') markUnresolvedWrite(tag, writeRequestId.value)
      writeError.value = commandErrorMessage(error, tr('realtimeView.writeFailed'))
    } finally {
      writing.value = false
    }
    return
  }
  if (typeof target !== 'number' || !Number.isFinite(target)
    || (['Int16', 'UInt16', 'Int32', 'UInt32'].includes(tag.dataType) && !Number.isInteger(target))
    || (tag.dataType === 'Bool' && target !== 0 && target !== 1)
    || (tag.minValue != null && target < tag.minValue) || (tag.maxValue != null && target > tag.maxValue)) {
    writeError.value = tr('realtimeMonitor.invalidWrite')
    return
  }
  writing.value = true
  writeError.value = ''
  writeStatus.value = null
  try {
    // 默认静默预检查后直接下发，结果用非阻塞通知呈现；仅控制点显式要求“操作确认”时才弹确认框。
    let check: ControlCheck
    try {
      check = await controlApi.check(tag.id, target)
    } catch (error) {
      // 预检查失败说明命令还没下发，明确说出来，操作员才敢直接重试
      if (!disposed) writeError.value = tr('commandUx.checkFailed', [errorMessage(error, tr('controlConfirmDialog.controlCheckFailed'))])
      return
    }
    if (check.refusals.length) { writeError.value = check.refusals.join('；'); return }
    const needsConfirm = !!check.requireConfirm
    if (needsConfirm && !writeRequestId.value && !await confirmDialog.value?.open(tag.id, target, tr('realtimeView.write', [tag.name]), check, tag.unit)) return
    if (disposed || frozen.value) return
    writeRequestId.value ??= createCommandId()
    const result = await commandApi.write(tag.id, target, writeRequestId.value, needsConfirm)
    receiptId.value = result.commandId ?? writeRequestId.value
    applyWriteResult(tag, result)
  } catch (error) {
    if (disposed) return
    writeStatus.value = writeFeedbackForError(error)
    if (writeStatus.value === 'unknown') markUnresolvedWrite(tag, writeRequestId.value)
    // 超时/断网时命令可能已经下发，不能只说「写入失败，请重试」
    writeError.value = commandErrorMessage(error, tr('realtimeView.writeFailed'))
  } finally {
    writing.value = false
  }
}

async function loadAttention(): Promise<void> {
  try {
    const health = await healthApi.get()
    if (disposed) return
    attentionDeviceIds.value = new Set(health.devices.filter(device => !device.online || !!device.error).map(device => device.deviceId))
    offlineDeviceCount.value = attentionDeviceIds.value.size
    attentionError.value = ''
  } catch (error) {
    if (disposed) return
    attentionDeviceIds.value = new Set()
    offlineDeviceCount.value = null
    if (deviceState.value === 'offline') attentionError.value = errorMessage(error, tr('realtimeMonitor.offlineDevicesFailed'))
  } finally {
    if (!disposed) attentionReady.value = true
  }
}

function handleConfigFailure(error: unknown, first: boolean, fallback: string): void {
  if (disposed) return
  anomalyCountsKnown.value = false
  const detail = errorMessage(error, fallback)
  if (first) {
    loadError.value = detail
    configError.value = ''
    return
  }
  configError.value = tr('realtimeMonitor.configRefreshFailed', [
    detail,
    lastConfigAt.value ? formatTime(lastConfigAt.value) : '--'
  ])
  loadError.value = ''
}

const sensitiveCatalog = computed(() => qualityFilter.value !== 'all' || !!stateFilter.value || sortOrder.value === 'abnormal' || deviceState.value === 'offline')

async function loadFreshness(tags: Tag[]): Promise<void> {

  if (!tags.length) {
    freshnessAfterMs.value = {}
    freshnessError.value = ''
    freshnessReady.value = true
    return
  }
  try {
    const rows = await realtimeApi.freshness(tags.map(tag => tag.id))
    if (disposed) return
    freshnessAfterMs.value = Object.fromEntries(rows.map(row => [row.tagId, row.staleAfterMs]))
    freshnessError.value = ''
  } catch (error) {
    if (disposed) return
    freshnessAfterMs.value = {}
    freshnessError.value = errorMessage(error, tr('realtimeMonitor.freshnessFailed'))
  } finally {
    if (!disposed) freshnessReady.value = true
  }
}

async function refreshCatalog(): Promise<{ ok: boolean; changed: boolean }> {
  if (disposed || frozen.value) return { ok: false, changed: false }
  const first = !configReady.value
  if (first) configLoading.value = true
  try {
    if (!devices.value.length) devices.value = await deviceApi.list()
    await loadAcquisition()
    await loadAttention()
    if (disposed || frozen.value) return { ok: false, changed: false }
    if (deviceState.value === 'offline' && !attentionReady.value) return { ok: false, changed: false }
    const offlineIds = deviceState.value === 'offline' ? [...attentionDeviceIds.value] : undefined
    const previousKey = currentTagKey()
    const queryKey = [filterDevice.value ?? '', search.value.trim(), qualityFilter.value, stateFilter.value, sortOrder.value, deviceState.value, page.value].join('|')
    const querySeq = ++tagQuerySeq
    const result = await tagApi.page({
      deviceId: filterDevice.value,
      search: search.value.trim() || undefined,
      quality: qualityFilter.value === 'all' ? undefined : qualityFilter.value,
      state: stateFilter.value || undefined,
      sort: sortOrder.value === 'abnormal' ? 'abnormal' : undefined,
      deviceIds: offlineIds ? (offlineIds.length ? offlineIds : [0]) : undefined,
      skip: (page.value - 1) * 100,
      take: 100
    })
    if (disposed || frozen.value || querySeq !== tagQuerySeq) return { ok: false, changed: false }
    const previousOrder = tags.value.length
      ? new Map(tags.value.map((tag, index) => [tag.id, index]))
      : null
    const nextItems = sortOrder.value === 'abnormal' && queryKey === lastCatalogKey && previousOrder
      ? [...result.items].sort((left, right) =>
          (previousOrder.get(left.id) ?? Number.MAX_SAFE_INTEGER) - (previousOrder.get(right.id) ?? Number.MAX_SAFE_INTEGER))
      : result.items
    lastCatalogKey = queryKey
    tags.value = nextItems
    totalCount.value = result.total
    abnormalTotal.value = result.abnormal
    badQualityTotal.value = result.badQuality
    staleTotal.value = result.stale
    missingTotal.value = result.missing
    anomalyCountsKnown.value = true
    await loadFreshness(result.items)
    if (disposed || frozen.value) return { ok: false, changed: false }
    configReady.value = true
    lastConfigAt.value = Date.now()
    configError.value = ''
    loadError.value = ''
    const changed = first || previousKey !== currentTagKey()
    await startSubscription()
    return { ok: true, changed }
  } catch (error) {
    handleConfigFailure(error, first, tr('realtimeView.failedLoadConfiguration'))
    return { ok: false, changed: false }
  } finally { if (first) configLoading.value = false }
}

async function refreshCatalogCycle(): Promise<void> {
  const result = await refreshCatalog()
  if (!result.ok) return
  if (result.changed) {
    // 目录/权限配置发生变化后，重新申请此前被拒绝的测点（不会在拒绝时自行循环重试）。
    await retryDeniedSubscriptions()
  }
  refreshDeniedTags()
  if (result.changed) await loadSnapshot()
}

async function refreshValues(): Promise<void> {
  if (frozen.value || disposed || !configReady.value) return
  await loadSnapshot()
}

async function refreshAlarms(): Promise<void> {
  if (frozen.value || disposed || !configReady.value || !canViewAlarms.value) return
  await loadAlarms()
}

async function refresh(): Promise<void> {
  if (disposed || frozen.value) return
  lastCatalogKey = ''
  const result = await refreshCatalog()
  if (!result.ok) return
  if (disposed || frozen.value) return
  refreshDeniedTags()
  await Promise.all([loadSnapshot(true), loadAlarms()])
}

// 用户显式刷新/重试：权限或配置可能已变化，重新申请此前被拒绝的测点后再补拉快照。
async function manualRefresh(): Promise<void> {
  await retryDeniedSubscriptions()
  await refresh()
}

usePolling(refreshCatalogCycle, 30_000, { enabled: () => !frozen.value && !sensitiveCatalog.value })
usePolling(refreshCatalogCycle, 10_000, { enabled: () => !frozen.value && sensitiveCatalog.value })
usePolling(refreshValues, 10_000, { enabled: () => !frozen.value && configReady.value })
usePolling(refreshAlarms, 20_000, { enabled: () => !frozen.value && configReady.value && canViewAlarms.value })
let searchTimer: number | undefined
watch([filterDevice, qualityFilter, sortOrder, deviceState, page], () => {
  if (!frozen.value && configReady.value) void refresh()
})
// 逐字输入不要每个字符都打一次 /tags/page；在途请求由 usePolling 排队补跑，最终条件一定生效。
watch(search, () => {
  if (searchTimer) window.clearTimeout(searchTimer)
  searchTimer = window.setTimeout(() => {
    searchTimer = undefined
    if (!frozen.value && configReady.value) void refresh()
  }, 250)
})

onMounted(() => {
  narrowQuery.addEventListener('change', onNarrowChange)
  savedViews.value = loadTagViews(auth.user?.userName)
  disposeSubscriptionState = onTagSubscriptionStateChange(({ tagId, state }) => {
    if (state === 'denied') {
      // 权限撤销/拒绝后清理页面缓存，避免继续显示旧数值。
      purgeTagValue(tagId)
      setDeniedTag(tagId, true)
    } else {
      setDeniedTag(tagId, false)
    }
  })
  // 首屏一次取目录、快照和报警；之后各周期分别按职责刷新
  void refresh()
  // 重连后补拉快照，补齐断线期间缺失的值（重新订阅由共享连接模块负责）
  disposeReconnected = onHubReconnected(() => {
    reconnectAt.value = Date.now()
    void refresh()
  })
})

onBeforeUnmount(() => {
  disposed = true
  snapshotSeq++
  tagQuerySeq++
  if (valueFrame) window.cancelAnimationFrame(valueFrame)
  narrowQuery.removeEventListener('change', onNarrowChange)
  if (searchTimer) window.clearTimeout(searchTimer)
  subscription?.dispose()
  disposeReconnected?.()
  disposeSubscriptionState?.()
})
</script>

<style scoped>
.screen-picker { display: flex; flex-direction: column; align-items: stretch; gap: 8px; }
.refresh-status { margin-top: 8px; overflow-wrap: anywhere; }
.monitor-controls { border-bottom: 1px solid var(--scada-border); padding-bottom: 14px; margin-bottom: 14px; }
.monitor-results { min-width: 0; flex: 1; min-height: 0; display: flex; flex-direction: column; }
.monitor-results > .el-table { flex: 1; min-height: 0; }
.device-filter { width: 180px; }
.tag-search { width: 200px; }
.quality-filter, .sort-filter { width: 130px; }
.row-actions { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 12px; }
.row-actions .el-button { margin-left: 0; }
.monitor-mobile-list { display: block; }
.monitor-point { padding: 14px 0; border-bottom: 1px solid var(--scada-border); }
.point-heading, .point-status, .point-footer, .point-alarm { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; min-width: 0; }
.point-heading { justify-content: space-between; }
.point-heading strong { font-size: 13px; overflow-wrap: anywhere; }
.point-value { font-family: var(--scada-font-mono); font-size: 18px; font-variant-numeric: tabular-nums; overflow-wrap: anywhere; }
.point-value small { font-size: 12px; color: var(--scada-text-muted); }
.point-status, .point-footer, .point-alarm { margin-top: 8px; font-size: 12px; }
.point-status > span:first-child, .point-footer > span:first-child { flex: 1; min-width: 0; overflow-wrap: anywhere; }
.monitor-point p { margin: 8px 0; overflow-wrap: anywhere; }
.monitor-point .el-button { white-space: normal; height: auto; }
@media (max-width: 767px) {
  .monitor-filters { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; }
  .device-filter, .tag-search, .quality-filter, .sort-filter { width: 100%; min-width: 0; }
  .monitor-filters .spacer { display: none; }
  .monitor-filters .el-button { margin-left: 0; height: auto; min-height: 32px; white-space: normal; }
  .monitor-filters [data-test='realtime-connection'] { justify-self: start; max-width: 100%; }
  .point-footer .el-button { margin-left: 0; }
}

/* 异常质量的整行着色：长表里比只看数值颜色更容易发现 */
:deep(.row-quality-bad) {
  background: rgba(245, 108, 108, 0.10);
}
:deep(.row-quality-warn) {
  background: rgba(230, 162, 60, 0.10);
}
:deep(.row-lockout) {
  background: rgba(245, 108, 108, 0.14);
}
:deep(.row-denied) {
  background: rgba(144, 147, 153, 0.10);
}
:deep(.row-lockout-maintenance) {
  background: rgba(230, 162, 60, 0.14);
}
.write-lockout-list { margin: 4px 0 0; padding-left: 1.2em; }
</style>
