<template>
  <div class="page overview-page">
    <div class="overview-refresh" data-test="overview-freshness" :class="{ 'tag-bad': dataStale }">
      <el-tooltip placement="bottom-start">
        <template #content>
          <div v-for="source in freshnessSources" :key="source.label" data-test="overview-freshness-source">{{ source.label }} {{ source.stamp }}</div>
        </template>
        <span tabindex="0">{{ freshnessText }}</span>
      </el-tooltip>
      <el-tag v-if="dataStale" type="warning" size="small" data-test="overview-stale">{{ $t('overviewStatus.stale') }}</el-tag>
      <span class="spacer" />
      <el-tooltip :content="$t('overviewView.refresh')">
        <el-button :icon="Refresh" :loading="loading" :aria-label="$t('overviewView.refresh')" circle size="small" data-test="overview-refresh" @click="refresh" />
      </el-tooltip>
    </div>
    <PageStatusBar :issues="pageIssues" @action="onStatusAction" />
    <AlarmFloodBanner :summary="alarmSummary" compact :review="canGo('/alarms')" data-test="overview-flood" @review="go('/alarms')" />
    <div class="card-grid operational-grid overview-status-strip">
      <KpiCard
        :class="{ clickable: canGo('/realtime') }"
        v-bind="clickableAttrs('/realtime')"
        data-test="stat-devices"
        :label="$t('overviewView.devicesOnline')"
        :value="`${health?.onlineDevices ?? '--'} / ${health?.totalDevices ?? '--'}`"
        :sub="deviceCardSub"
        :tone="devAlarm ? 'alarm' : devWarn ? 'warn' : undefined"
        :series="series.online"
        :target="health?.totalDevices"
        @click="openDeviceCard"
        @keydown.enter="openDeviceCard"
      />
      <KpiCard
        :class="{ clickable: canGo('/alarms') }"
        v-bind="clickableAttrs('/alarms')"
        data-test="stat-alarms"
        :label="$t('overviewStatus.activeUnack')"
        :value="`${unackCount ?? '--'}`"
        :sub="alarmCardSub"
        :tone="(unackCount ?? 0) > 0 ? 'alarm' : undefined"
        :series="series.unack"
        @click="openUnackAlarms"
        @keydown.enter="openUnackAlarms"
      />
      <KpiCard
        :class="{ clickable: canGo('/alarms') }"
        v-bind="clickableAttrs('/alarms')"
        data-test="stat-returned"
        :label="$t('overviewStatus.returned')"
        :value="`${alarmSummary?.rtnUnack ?? '--'}`"
        :sub="returnedCardSub"
        :tone="(alarmSummary?.rtnUnack ?? 0) > 0 ? 'warn' : undefined"
        :series="series.returned"
        @click="openReturned"
        @keydown.enter="openReturned"
      >
      </KpiCard>
      <KpiCard
        :class="{ clickable: canGo('/alarms') }"
        v-bind="clickableAttrs('/alarms')"
        data-test="stat-protection"
        :label="$t('overviewStatus.protection')"
        :value="protectionValue"
        :sub="protectionCardSub"
        :tone="floodActive || (alarmSummary?.suppressed ?? 0) > 0 || (alarmSummary?.shelved ?? 0) > 0 || (alarmSummary?.outOfServiceRules ?? 0) > 0 ? 'warn' : undefined"
        :series="series.protection"
        @click="openSuppressed"
        @keydown.enter="openSuppressed"
      >
        <div v-if="canGo('/alarms')" class="card-links" @click.stop @keydown.stop>
          <el-button link :type="floodActive ? undefined : 'primary'" data-test="overview-review-suppressed" @click="openSuppressed">{{ $t('overviewUx.reviewSuppressed') }}</el-button>
          <el-button link data-test="overview-review-shelved" @click="openShelved">{{ $t('overviewUx.reviewShelved') }}</el-button>
          <el-button link data-test="overview-review-oos" @click="openOutOfService">{{ $t('overviewUx.reviewOutOfService') }}</el-button>
          <el-button v-if="floodActive" link type="primary" data-test="overview-flood-review" @click="go('/alarms')">{{ $t('overviewStatus.flood') }}</el-button>
        </div>
      </KpiCard>
    </div>
    <p v-if="outOfServiceRules.length" class="tiny muted overview-oos" data-test="overview-oos-reasons">
      {{ $t('overviewUx.outOfServiceReasons') }}
      <router-link v-for="rule in outOfServiceRules" :key="rule.id" class="overview-oos-item" :to="{ path: '/config/rules', query: { state: 'outOfService' } }">{{ rule.message || ('#' + rule.id) }}<template v-if="rule.outOfServiceReason"> — {{ rule.outOfServiceReason }}</template></router-link>
      <router-link v-if="(alarmSummary?.outOfServiceRules ?? 0) > outOfServiceRules.length" :to="{ path: '/config/rules', query: { state: 'outOfService' } }">{{ $t('overviewUx.outOfServiceMore', [(alarmSummary?.outOfServiceRules ?? 0) - outOfServiceRules.length]) }}</router-link>
    </p>
    <section class="overview-section" data-test="overview-alarm-section">
      <div class="toolbar">
        <strong>{{ $t('overviewUx.attentionList') }}</strong>
        <el-tooltip :content="$t('overviewStatus.alarmScope')" placement="top">
          <el-icon class="scope-info" tabindex="0" :aria-label="$t('overviewStatus.alarmScope')" data-test="overview-alarm-scope"><InfoFilled /></el-icon>
        </el-tooltip>
        <span class="muted tiny">{{ $t('overviewStatus.listed', [attentionAlarms.length, attentionTotal ?? '--']) }}</span>
        <span class="muted tiny" data-test="overview-alarms-freshness">{{ sourceStamp(alarmsUpdatedAt, !!(alarmListError || returnedError)) }}</span>
        <span class="spacer" />
        <el-button v-if="canGo('/console')" size="small" data-test="overview-open-console" @click="openConsole">{{ $t('overviewUx.openConsole') }}</el-button>
        <el-button v-if="canGo('/alarms')" size="small" :icon="ArrowRight" @click="go('/alarms')">{{ $t('overviewView.viewAll') }}</el-button>
      </div>
      <p v-if="ackNotice" class="tiny" :class="ackNotice.type === 'fail' ? 'tag-fail' : 'muted'" role="status" data-test="overview-ack-notice">{{ ackNotice.text }}</p>
      <el-table class="desktop-table" :data="attentionAlarms" size="small" :empty-text="alarmEmptyText" data-test="overview-alarms">
        <el-table-column :label="$t('overviewView.level')" width="90" show-overflow-tooltip>
          <template #default="{ row }"><el-tag class="alarm-level-tag" :data-level="row.level" :type="levelType(row.level)" size="small">{{ levelLabel(row.level) }}</el-tag></template>
        </el-table-column>
        <el-table-column :label="$t('overviewView.alarmText')" min-width="200" show-overflow-tooltip>
          <template #default="{ row }"><div>{{ alarmMessage(row) }}</div><span class="muted tiny">{{ alarmSource(row) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('overviewStatus.triggerValue')" width="130" show-overflow-tooltip>
          <template #default="{ row }">{{ alarmValue(row) }}</template>
        </el-table-column>
        <el-table-column :label="$t('overviewView.startTime')" width="165" show-overflow-tooltip>
          <template #default="{ row }">{{ formatTime(row.startTs) }}</template>
        </el-table-column>
        <el-table-column :label="$t('overviewStatus.state')" width="120" show-overflow-tooltip>
          <template #default="{ row }"><el-tag :type="alarmStateType(row)" size="small">{{ $t(alarmStateKey(row)) }}</el-tag></template>
        </el-table-column>
        <el-table-column :label="$t('overviewStatus.locate')" min-width="160">
          <template #default="{ row }">
            <div class="alarm-actions">
              <el-button
                v-if="!row.ackTs && canAckRow(row)" link type="primary"
                data-test="overview-ack" @click.stop="openAckDialog(row)">{{ $t('overviewUx.ackAlarm') }}</el-button>
              <el-button v-if="row.tagId && canGo('/screens')" link type="primary" data-test="overview-open-screen" @click="openScreen(row)">{{ $t('alarmUx.openScreen') }}</el-button>
              <el-button v-else-if="canGo('/alarms')" link type="primary" data-test="overview-open-alarm" @click="openAlarm(row)">{{ $t('overviewUx.openAlarm') }}</el-button>
              <el-dropdown v-if="!isMobile && overviewOverflow(row)" trigger="click">
                <el-button link data-test="overview-row-more" :aria-label="$t('overviewUx.moreActions')" @click.stop>{{ $t('alarmUx.rowMore') }}</el-button>
                <template #dropdown>
                  <el-dropdown-menu>
                    <el-dropdown-item v-if="row.tagId && canGo('/screens') && canGo('/alarms')" data-test="overview-open-alarm" @click="openAlarm(row)">{{ $t('overviewUx.openAlarm') }}</el-dropdown-item>
                    <el-dropdown-item v-if="row.tagId && canGo('/trends')" data-test="overview-open-trend" @click="openTrend(row)">{{ $t('overviewStatus.trend') }}</el-dropdown-item>
                  </el-dropdown-menu>
                </template>
              </el-dropdown>
            </div>
          </template>
        </el-table-column>
      </el-table>
      <div class="mobile-list" data-test="overview-alarm-cards">
        <div v-for="alarm in attentionAlarms" :key="alarm.id" class="mobile-row">
          <div class="row-heading"><el-tag class="alarm-level-tag" :data-level="alarm.level" :type="levelType(alarm.level)" size="small">{{ levelLabel(alarm.level) }}</el-tag><strong>{{ alarmMessage(alarm) }}</strong></div>
          <div class="row-detail"><span>{{ alarmSource(alarm) }}</span><span>{{ alarmValue(alarm) }}</span></div>
          <div class="row-detail">
            <span>{{ formatTime(alarm.startTs) }}</span>
            <el-tag :type="alarmStateType(alarm)" size="small">{{ $t(alarmStateKey(alarm)) }}</el-tag>
            <el-button
              v-if="!alarm.ackTs && canAckRow(alarm)" link type="primary"
              data-test="overview-ack" @click="openAckDialog(alarm)">{{ $t('overviewUx.ackAlarm') }}</el-button>
            <el-button v-if="alarm.tagId && canGo('/screens')" link type="primary" data-test="overview-open-screen" @click="openScreen(alarm)">{{ $t('alarmUx.openScreen') }}</el-button>
            <el-button v-else-if="canGo('/alarms')" link type="primary" data-test="overview-open-alarm" @click="openAlarm(alarm)">{{ $t('overviewUx.openAlarm') }}</el-button>
            <el-dropdown v-if="isMobile && overviewOverflow(alarm)" trigger="click">
              <el-button link data-test="overview-row-more" :aria-label="$t('overviewUx.moreActions')" @click.stop>{{ $t('alarmUx.rowMore') }}</el-button>
              <template #dropdown>
                <el-dropdown-menu>
                  <el-dropdown-item v-if="alarm.tagId && canGo('/screens') && canGo('/alarms')" data-test="overview-open-alarm" @click="openAlarm(alarm)">{{ $t('overviewUx.openAlarm') }}</el-dropdown-item>
                  <el-dropdown-item v-if="alarm.tagId && canGo('/trends')" data-test="overview-open-trend" @click="openTrend(alarm)">{{ $t('overviewStatus.trend') }}</el-dropdown-item>
                </el-dropdown-menu>
              </template>
            </el-dropdown>
          </div>
        </div>
        <p v-if="!attentionAlarms.length" class="muted tiny">{{ alarmEmptyText }}</p>
      </div>
    </section>

    <section class="overview-section" data-test="overview-device-section">
      <div class="toolbar">
        <strong>{{ $t('overviewView.deviceCommunicationStatus') }}</strong>
        <span class="muted tiny" data-test="overview-devices-freshness">{{ sourceStamp(healthUpdatedAt, !!loadError) }}</span>
        <span class="spacer" />
        <el-switch v-model="abnormalOnly" :active-text="$t('overviewStatus.abnormalOnly')" data-test="overview-device-filter" />
      </div>
      <el-table class="desktop-table" :data="visibleDevices" size="small" max-height="300" :empty-text="deviceEmptyText" data-test="overview-devices">
        <el-table-column :label="$t('overviewView.device')" min-width="150" show-overflow-tooltip>
          <template #default="{ row }"><el-button v-if="canGo('/realtime')" link type="primary" @click="openDevice(row.deviceId)">{{ row.name }}</el-button><span v-else>{{ row.name }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.area')" width="100" show-overflow-tooltip>
          <template #default="{ row }"><span data-test="overview-device-area">{{ deviceAreaName(row.deviceId) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.collectionSite')" width="120" show-overflow-tooltip>
          <template #default="{ row }"><span data-test="overview-device-gateway">{{ deviceGatewayText(row.deviceId) }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('overviewView.status')" width="150" show-overflow-tooltip>
          <template #default="{ row }">
            <div class="status-cell">
              <el-tag :class="{ 'tag-quiet': !loadError && deviceStateType(row) === undefined }" :type="loadError ? 'info' : deviceStateType(row)" effect="plain" size="small">{{ loadError ? $t('overviewStatus.stale') : deviceStateText(row) }}</el-tag>
              <el-tag v-if="!loadError && criticalOfflineOf(row.deviceId)" type="danger" effect="dark" size="small" data-test="overview-device-critical">{{ $t('overviewUx.criticalDevice') }}</el-tag>
              <el-tag v-if="!loadError && gatewayOfflineOf(row.deviceId) >= 2 && (!row.online || row.error)" type="warning" size="small" data-test="overview-device-gateway-offline">{{ $t('overviewUx.gatewayOffline', [gatewayOfflineOf(row.deviceId)]) }}</el-tag>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('overviewView.lastCollected')" min-width="165">
          <template #default="{ row }">
            <el-tooltip v-if="row.lastPollTs" :content="formatTime(row.lastPollTs)" placement="top">
              <span data-test="device-poll-age">{{ devicePollText(row) }}</span>
            </el-tooltip>
            <span v-else>--</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('overviewView.period')" width="100" show-overflow-tooltip><template #default="{ row }">{{ row.lastCycleMs != null ? row.lastCycleMs.toFixed(2) + ' ms' : '--' }}</template></el-table-column>
        <el-table-column prop="commFailures" :label="$t('overviewView.communicationFailed')" width="100" show-overflow-tooltip />
        <el-table-column :label="$t('overviewView.errorMessage')" min-width="180" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.error ?? '--' }}</span></template></el-table-column>
      </el-table>
      <div class="mobile-list" data-test="overview-device-cards">
        <div v-for="device in visibleDevices" :key="device.deviceId" class="mobile-row">
          <div class="row-heading">
            <el-button v-if="canGo('/realtime')" link type="primary" @click="openDevice(device.deviceId)">{{ device.name }}</el-button>
            <strong v-else>{{ device.name }}</strong>
            <el-tag :class="{ 'tag-quiet': !loadError && deviceStateType(device) === undefined }" :type="loadError ? 'info' : deviceStateType(device)" effect="plain" size="small">{{ loadError ? $t('overviewStatus.stale') : deviceStateText(device) }}</el-tag>
            <el-tag v-if="!loadError && criticalOfflineOf(device.deviceId)" type="danger" effect="dark" size="small" data-test="overview-device-critical">{{ $t('overviewUx.criticalDevice') }}</el-tag>
            <el-tag v-if="!loadError && gatewayOfflineOf(device.deviceId) >= 2 && (!device.online || device.error)" type="warning" size="small" data-test="overview-device-gateway-offline">{{ $t('overviewUx.gatewayOffline', [gatewayOfflineOf(device.deviceId)]) }}</el-tag>
          </div>
          <p v-if="device.error" class="tiny tag-fail">{{ device.error }}</p>
          <div class="muted tiny" data-test="overview-device-area">{{ deviceAreaName(device.deviceId) }} · {{ deviceGatewayText(device.deviceId) }}</div>
          <div class="muted tiny">{{ $t('overviewView.lastCollected') }} {{ devicePollText(device) }}</div>
        </div>
        <p v-if="!visibleDevices.length" class="muted tiny">{{ deviceEmptyText }}</p>
      </div>
    </section>

    <OverviewRoleDigest
      :health="health" :summary="alarmSummary" :alarms="alarms"
      :health-failed="!!loadError" :summary-failed="!!summaryError"
    />
    <RoleTaskCards :default-collapsed="(attentionTotal ?? 0) > 0 || offlineCount > 0 || !!summaryError || !!loadError" />
    <SetupGuide v-if="can(auth.user, 'Configure') && (!setupComplete || route.query.setup === '1')" @status="onSetupStatus" />
    <details class="overview-section" data-test="overview-maintenance">
      <summary>{{ $t('overviewStatus.maintenance') }}</summary>
      <SetupGuide v-if="can(auth.user, 'Configure') && setupComplete && route.query.setup !== '1'" @status="onSetupStatus" />
      <div class="card-grid maintenance-grid">
      <KpiCard
        :class="{ clickable: canGo('/realtime') }"
        v-bind="clickableAttrs('/realtime')"
        data-test="stat-tags"
        :label="$t('overviewView.configureTags')"
        :value="`${health?.configuredTags ?? '--'}`"
        :sub="$t('overviewView.channelBacklog', [health?.busBacklog ?? '--'])"
        :tone="backlogWarn ? 'warn' : undefined"
        @click="go('/realtime')"
        @keydown.enter="go('/realtime')"
      />
      <KpiCard
        :class="{ clickable: canGo('/system') }"
        v-bind="clickableAttrs('/system')"
        data-test="stat-storage"
        :label="$t('overviewView.historyStorage')"
        :value="health?.storage ? formatBytes(health.storage.historyBytes) : '--'"
        :sub="$t('overviewView.gbDiskFree', [health?.disk?.freeGb ?? '-'])"
        :tone="diskWarn ? 'alarm' : undefined"
        @click="go('/system')"
        @keydown.enter="go('/system')"
      />
      <KpiCard
        data-test="stat-uptime"
        :label="$t('overviewView.runningTime')"
        :value="uptime"
        :sub="health?.environment ?? '-'"
      />
      </div>
    </details>

    <details class="overview-section quick-panel" data-test="overview-quick">
      <summary>{{ $t('nav.quickEntries') }}</summary>
      <div class="toolbar">
        <span class="spacer" />
        <el-button size="small" data-test="overview-open-palette" @click="openPalette">
          <el-icon><Search /></el-icon>
          {{ $t('nav.search') }}
          <kbd class="mini-kbd">Ctrl+K</kbd>
        </el-button>
      </div>
      <div class="quick-grid">
        <div
          v-for="item in quickItems"
          :key="item.path"
          class="quick-card"
        >
          <button type="button" class="quick-link" :data-test="'overview-quick-' + item.id" @click="router.push(item.path)">
            <el-icon :size="20"><component :is="item.icon" /></el-icon>
            <span>{{ $t(item.titleKey) }}</span>
          </button>
          <el-button
            text
            size="small"
            class="pin"
            :class="{ on: favSet.has(item.path) }"
            :aria-label="$t(favSet.has(item.path) ? 'nav.removeFavorite' : 'nav.addFavorite', [$t(item.titleKey)])"
            :title="$t(favSet.has(item.path) ? 'nav.removeFavorite' : 'nav.addFavorite', [$t(item.titleKey)])"
            :data-test="'overview-pin-' + item.id"
            @click.stop="togglePin(item.path)"
          >
            <el-icon><StarFilled v-if="favSet.has(item.path)" /><Star v-else /></el-icon>
          </el-button>
        </div>
      </div>
      <div v-if="favoriteItems.length" class="sub-section">
        <div class="sub-title">{{ $t('nav.favorites') }}</div>
        <div class="chip-row">
          <el-button
            v-for="item in favoriteItems"
            :key="'fav-' + item.path"
            size="small"
            round
            :data-test="'overview-fav-' + item.id"
            @click="router.push(item.path)"
          >{{ $t(item.titleKey) }}</el-button>
        </div>
      </div>
    </details>
    <AlarmAckDialog
      v-model:visible="ackDialog.visible" v-model:note="ackDialog.note"
      :alarm="ackDialog.alarm" :source="ackDialog.alarm ? alarmSource(ackDialog.alarm) : undefined"
      :value-text="ackDialog.alarm ? alarmValue(ackDialog.alarm) : undefined"
      :saving="ackDialog.saving" :error="ackDialog.error" error-test-id="overview-ack-error"
      @submit="submitAck"
    />
    <el-dialog v-model="screenPicker" :title="$t('alarmUx.pickScreen')" width="420px" data-test="overview-screen-picker">
      <div class="screen-picker">
        <el-button v-for="screen in screenMatches" :key="screen.id" data-test="overview-screen-choice" @click="goScreen(screen.id)">{{ screen.name }}</el-button>
      </div>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ArrowRight, InfoFilled, Refresh, Search, Star, StarFilled } from '@element-plus/icons-vue'
import { alarmApi, areaApi, deviceApi, healthApi, ruleApi, tagApi } from '../api'
import { hmiLayoutApi } from '../api/hmiLayouts'
import { errorMessage } from '../api/http'
import type { AlarmEvent, AlarmListState, AlarmRule, AlarmSummary, DeviceStatus, Health, Tag } from '../types'
import { loadPublishedScreenIndex } from '../screens/screenTagIndex'
import {
  alarmAckFeedback, alarmMessage, alarmTrendQuery, canAckAlarmEvent, formatBytes, formatTime, formatValue,
  healthWarningSummary, levelLabel, levelType
} from '../utils'
import { tr } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { findNavByPath, visibleNavItems, type NavItemDef } from '../nav/catalog'
import { loadFavorites, toggleFavorite } from '../nav/favorites'
import { usePolling } from '../composables/usePolling'
import { deviceStateI18nKey, deviceStateTagType, normalizeDeviceState } from '../composables/deviceRuntimeStatus'
import { useNowTicker } from '../composables/useNowTicker'
import { onHubEvent, onHubReconnected } from '../realtime/hub'
import { CONSOLE_ALARM_RECONCILE_MS, CONSOLE_ALARM_STALE_MS } from '../components/console/alarmPush'
import { applyOverviewAlarmPush, OVERVIEW_STATUS_POLL_MS } from './overviewAlarmPush'
import { can } from '../access/policies'
import { isMobile } from '../mobile'
import AlarmAckDialog from '../components/AlarmAckDialog.vue'
import AlarmFloodBanner from '../components/AlarmFloodBanner.vue'
import KpiCard from '../components/KpiCard.vue'
import OverviewRoleDigest from '../components/OverviewRoleDigest.vue'
import PageStatusBar, { type PageIssue } from '../components/PageStatusBar.vue'
import RoleTaskCards from '../components/RoleTaskCards.vue'
import SetupGuide from '../components/SetupGuide.vue'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const health = ref<Health | null>(null)
// 火花线用健康/汇总轮询在内存里累积，不额外增加接口；最多保留 40 个采样点。
const series = reactive({
  online: [] as number[],
  unack: [] as number[],
  returned: [] as number[],
  protection: [] as number[]
})
function pushSample(key: keyof typeof series, value: number | null | undefined): void {
  if (typeof value !== 'number' || !Number.isFinite(value)) return
  const list = series[key]
  list.push(value)
  if (list.length > 40) list.shift()
}
const alarms = ref<AlarmEvent[]>([])
const loadError = ref('')
const devicesError = ref('')
const alarmListError = ref('')
const loading = ref(true)
const healthUpdatedAt = ref(0), alarmsUpdatedAt = ref(0), summaryUpdatedAt = ref(0)
const { now } = useNowTicker()
const abnormalOnly = computed({
  get: () => route.query.devices !== 'all',
  set: (value: boolean) => {
    const query = { ...route.query }
    if (value) delete query.devices
    else query.devices = 'all'
    void router.replace({ query })
  }
})
const setupComplete = ref(false)
const returnedError = ref('')
const screenError = ref('')
const screenPicker = ref(false)
const screenMatches = ref<{ id: number; name: string }[]>([])
let screenIndex: Map<number, { id: number; name: string }[]> | null = null
const tags = ref<Tag[]>([])
const tagError = ref(''), tagsReady = ref(false), tagsLoading = ref(false)
const tagIndex = computed(() => new Map(tags.value.map(tag => [tag.id, tag])))
const favPaths = ref<string[]>([])

const allowed = computed(() => visibleNavItems(auth.user))

// 卡片跳转只允许进入当前用户可见的页面，无权限时保持纯展示（不加光标、不响应键盘）
function canGo(path: string): boolean {
  return allowed.value.some((item) => item.path === path)
}
function go(path: string): void {
  if (canGo(path)) void router.push(path)
}

// 后端各接口的失败合并成一条状态条：逐条铺开会把整页内容推下去，
// 但每条错误仍保留原来的 data-test，自动化与读屏都能取到。
const pageIssues = computed<PageIssue[]>(() => {
  const issues: PageIssue[] = []
  if (loadError.value) issues.push({ id: 'health', test: 'overview-load-error', level: 'error', message: loadError.value })
  if (devicesError.value) issues.push({ id: 'devices', test: 'overview-devices-error', level: 'warning', message: devicesError.value, action: tr('common.retry'), actionTest: 'overview-devices-retry' })
  if (tagError.value) issues.push({ id: 'tags', test: 'overview-tags-error', level: 'warning', message: tagError.value, detail: tr('overviewUx.tagsRecovery') })
  if (alarmListError.value) issues.push({ id: 'alarms', test: 'overview-list-error', level: 'error', message: alarmListError.value })
  if (summaryError.value) issues.push({ id: 'summary', test: 'overview-summary-error', level: 'warning', message: summaryError.value, detail: tr('overviewView.summaryFallback') })
  if (health.value?.warnings?.length) {
    const detail = canGo('/system') ? { action: tr('healthWarning.viewDetails'), actionTest: 'overview-health-warning-details' } : {}
    issues.push({ id: 'health-warnings', test: 'overview-health-warning', level: 'warning', message: health.value.warnings.map(healthWarningSummary).join(' · '), ...detail })
  }
  if (returnedError.value) issues.push({ id: 'returned', test: 'overview-returned-error', level: 'warning', message: returnedError.value })
  if (screenError.value) issues.push({ id: 'screens', test: 'overview-screen-error', level: 'warning', message: screenError.value })
  return issues
})
function openUnackAlarms(): void {
  if (canGo('/alarms')) void router.push({ path: '/alarms', query: { state: 'unack' } })
}
function openReturned(): void {
  if (canGo('/alarms')) void router.push({ path: '/alarms', query: { state: 'rtnUnack' } })
}
function openSuppressed(): void {
  if (canGo('/alarms')) void router.push({ path: '/alarms', query: { state: 'suppressed' } })
}
function openShelved(): void {
  if (canGo('/alarms')) void router.push({ path: '/alarms', query: { state: 'shelved' } })
}
function openOutOfService(): void {
  if (canGo('/config/rules')) void router.push({ path: '/config/rules', query: { state: 'outOfService' } })
}
const outOfServiceRules = ref<AlarmRule[]>([])
const protectionValue = computed(() => {
  const summary = alarmSummary.value
  if (!summary) return '--'
  const base = `${summary.suppressed ?? 0} / ${summary.shelved ?? 0}`
  const outOfService = summary.outOfServiceRules ?? 0
  return outOfService > 0 ? `${base} / ${outOfService}` : base
})
async function loadOutOfServiceRules(): Promise<void> {
  try {
    const page = await ruleApi.page({ state: 'outOfService', take: 8 })
    outOfServiceRules.value = page.items
  } catch {
    outOfServiceRules.value = []
  }
}
function onSetupStatus(complete: boolean): void {
  if (complete) setupComplete.value = true
}
async function openConsole(): Promise<void> {
  if (!canGo('/console')) return
  try {
    const resolved = await hmiLayoutApi.resolveLocal()
    const layoutId = resolved?.workstation.layoutId
    if (layoutId) { await router.push(`/console/${layoutId}`); return }
  } catch {
    // 工位解析失败时仍进入运行工作台，由那边说明未绑定的原因。
  }
  await router.push('/console')
}
function clickableAttrs(path: string): Record<string, string | number> {
  return canGo(path) ? { role: 'button', tabindex: 0 } : {}
}
const favSet = computed(() => new Set(favPaths.value))
const quickItems = computed(() => allowed.value.filter((item) => item.quick && item.path !== '/overview'))
const favoriteItems = computed(() =>
  favPaths.value.map((p) => findNavByPath(p)).filter((x): x is NavItemDef => !!x && x.path !== '/overview' && allowed.value.some((a) => a.path === x.path))
)

function refreshNavLists(): void {
  const name = auth.user?.userName
  favPaths.value = loadFavorites(name)
}
function togglePin(path: string): void {
  favPaths.value = toggleFavorite(auth.user?.userName, path)
}
function openPalette(): void {
  window.dispatchEvent(new Event('scada-open-palette'))
}

const levelRank: Record<string, number> = { Critical: 0, Warning: 1, Info: 2 }
function needsAttention(alarm: AlarmEvent): boolean {
  return !alarm.shelved && !alarm.suppressed && (!alarm.endTs || !alarm.ackTs)
}
const attentionAlarms = computed(() =>
  [...alarms.value.filter(needsAttention)]
    .sort((a, b) => Number(!!a.ackTs) - Number(!!b.ackTs) || (levelRank[a.level ?? ''] ?? 9) - (levelRank[b.level ?? ''] ?? 9) || b.startTs - a.startTs)
    .slice(0, 10)
)
// 数字取服务端全量统计；summary 拉取失败时退回「已加载这部分」的估算，至少不会显示 0
const alarmSummary = ref<AlarmSummary | null>(null)
const summaryError = ref('')
// The table only shows the first 10. A failed summary must not count that slice as the plant total.
const loadedActive = computed(() => alarms.value.filter((alarm) => !alarm.endTs && !alarm.shelved && !alarm.suppressed))
const unackCount = computed(() => {
  const summary = alarmSummary.value
  if (!summaryError.value && summary) return summary.unack
  return alarmsUpdatedAt.value ? loadedActive.value.filter((alarm) => !alarm.ackTs).length : null
})
const activeAlarmTotal = computed(() => {
  const summary = alarmSummary.value
  if (!summaryError.value && summary) return summary.unack + summary.acked
  return alarmsUpdatedAt.value ? loadedActive.value.length : null
})
const attentionTotal = computed(() => {
  const summary = alarmSummary.value
  if (!summaryError.value && summary) return summary.unack + summary.acked + summary.rtnUnack
  return alarmsUpdatedAt.value ? alarms.value.filter(needsAttention).length : null
})
const floodActive = computed(() => !!(alarmSummary.value?.floodGuard?.anyInFlood || alarmSummary.value?.flood?.inFlood))
function sourceStamp(at: number, failed: boolean): string {
  if (!at) return failed ? tr('overviewUx.sourceFailed') : tr('overviewStatus.unknown')
  return failed ? `${formatTime(at)} · ${tr('overviewUx.sourceFailed')}` : formatTime(at)
}
const freshnessText = computed(() => {
  const healthAt = healthUpdatedAt.value, alarmAt = alarmsUpdatedAt.value, summaryAt = summaryUpdatedAt.value
  const failed = !!(loadError.value || alarmListError.value || returnedError.value || summaryError.value)
  if (healthAt && alarmAt && summaryAt && !failed) return tr('overviewStatus.updated', [formatTime(Math.min(healthAt, alarmAt, summaryAt))])
  if (healthAt || alarmAt || summaryAt || failed) {
    return tr('overviewUx.freshnessPartial', [
      sourceStamp(healthAt, !!loadError.value),
      sourceStamp(alarmAt, !!(alarmListError.value || returnedError.value)),
      sourceStamp(summaryAt, !!summaryError.value)
    ])
  }
  return tr('overviewStatus.updated', [tr('overviewStatus.unknown')])
})
const freshnessSources = computed(() => [
  { label: tr('overviewUx.sourceHealth'), stamp: sourceStamp(healthUpdatedAt.value, !!loadError.value) },
  { label: tr('overviewUx.sourceAlarms'), stamp: sourceStamp(alarmsUpdatedAt.value, !!(alarmListError.value || returnedError.value)) },
  { label: tr('overviewUx.sourceSummary'), stamp: sourceStamp(summaryUpdatedAt.value, !!summaryError.value) }
])
const lastSuccess = computed(() => {
  const times = [healthUpdatedAt.value, alarmsUpdatedAt.value, summaryUpdatedAt.value].filter(at => at > 0)
  return times.length ? Math.min(...times) : 0
})
const dataStale = computed(() => {
  const stamp = now.value
  return document.hidden ||
    !!(loadError.value || tagError.value || alarmListError.value || returnedError.value || summaryError.value) ||
    (!!lastSuccess.value && stamp - lastSuccess.value > CONSOLE_ALARM_STALE_MS)
})
const alarmEmptyText = computed(() => alarmListError.value || loadError.value || (!alarmsUpdatedAt.value ? tr('overviewStatus.unknown') : tr('overviewUx.listEmpty')))
const deviceEmptyText = computed(() => loadError.value || (!health.value ? tr('overviewStatus.unknown') : tr(abnormalOnly.value ? 'overviewStatus.noDeviceIssues' : 'overviewView.noDevices')))
function deviceStateText(device: DeviceStatus): string {
  const state = normalizeDeviceState(device.state)
  if (state) return tr(deviceStateI18nKey(state))
  return tr(device.online ? 'overviewView.online' : 'overviewView.offline')
}
function deviceStateType(device: DeviceStatus): 'success' | 'danger' | 'info' | 'warning' | undefined {
  const state = normalizeDeviceState(device.state)
  if (state) return deviceStateTagType(state)
  return device.online ? undefined : 'danger'
}
function deviceSortRank(device: { deviceId: number; online: boolean; error: string | null }): number {
  const h = health.value
  if (h && h.totalDevices > 0 && h.onlineDevices === 0) return 0
  if (criticalOfflineOf(device.deviceId)) return 1
  if (gatewayOfflineOf(device.deviceId) >= 2 && (!device.online || device.error)) return 2
  return device.online ? 4 : 3
}
const visibleDevices = computed(() => [...(health.value?.devices ?? [])]
  .filter(device => !abnormalOnly.value || !device.online || !!device.error)
  .sort((left, right) => deviceSortRank(left) - deviceSortRank(right) ||
    Number(left.online) - Number(right.online) || Number(!!right.error) - Number(!!left.error) ||
    left.name.localeCompare(right.name)))
function alarmSource(alarm: AlarmEvent): string {
  const tag = alarm.tagId ? tagIndex.value.get(alarm.tagId) : undefined
  const deviceId = alarm.deviceId ?? tag?.deviceId
  const device = health.value?.devices?.find(item => item.deviceId === deviceId)
  return [device?.name ?? (deviceId ? `#${deviceId}` : ''), tag?.name ?? (alarm.tagId ? `#${alarm.tagId}` : '')].filter(Boolean).join(' / ') || tr('overviewStatus.systemEvent')
}
function alarmValue(alarm: AlarmEvent): string {
  return [formatValue(alarm.value), alarm.tagId ? tagIndex.value.get(alarm.tagId)?.unit : ''].filter(Boolean).join(' ')
}
function alarmStateKey(alarm: AlarmEvent): string {
  if (alarm.endTs && !alarm.ackTs) return 'overviewStatus.returned'
  return alarm.ackTs ? 'overviewStatus.acked' : 'overviewView.unacknowledged'
}
function alarmStateType(alarm: AlarmEvent): 'warning' | 'info' | 'danger' {
  if (alarm.endTs && !alarm.ackTs) return 'warning'
  return alarm.ackTs ? 'info' : 'danger'
}
function alarmListState(alarm: AlarmEvent): AlarmListState {
  if (alarm.endTs && !alarm.ackTs) return 'rtnUnack'
  return alarm.ackTs ? 'acked' : 'unack'
}
function overviewOverflow(alarm: AlarmEvent): boolean {
  const screen = !!alarm.tagId && canGo('/screens')
  const trend = !!alarm.tagId && canGo('/trends')
  if (screen) return canGo('/alarms') || trend
  return trend
}
interface OverviewDeviceMeta { areaId: number; areaName: string; gatewayId: number | null; critical: boolean }
const deviceMeta = ref<Map<number, OverviewDeviceMeta>>(new Map())
const deviceAreas = computed(() => new Map([...deviceMeta.value].map(([id, meta]) => [id, meta.areaId])))
const ackDialog = reactive<{ visible: boolean; alarm: AlarmEvent | null; note: string; saving: boolean; error: string }>({
  visible: false, alarm: null, note: '', saving: false, error: ''
})
const ackNotice = ref<{ type: 'ok' | 'fail'; text: string } | null>(null)
function canAckRow(alarm: AlarmEvent): boolean {
  return canAckAlarmEvent(auth.user, alarm, deviceAreas.value)
}
function deviceAreaName(deviceId: number): string {
  return deviceMeta.value.get(deviceId)?.areaName ?? '-'
}
function deviceGatewayText(deviceId: number): string {
  const gatewayId = deviceMeta.value.get(deviceId)?.gatewayId
  return gatewayId == null ? tr('devicesView.centerLocal') : tr('devicesView.gateway', [gatewayId])
}
// 设备所属区域用于按区域判断确认权限；目录读取失败时保留上次结果并提示，最终以服务端校验为准。
async function loadDeviceAreas(force = false): Promise<void> {
  if (!force && deviceMeta.value.size && !devicesError.value) return
  try {
    const [devices, areas] = await Promise.all([deviceApi.list(), areaApi.list().catch(() => [])])
    const areaNames = new Map(areas.map(area => [area.id, area.name]))
    deviceMeta.value = new Map(devices.map(device => [device.id, {
      areaId: device.areaId ?? 0,
      areaName: areaNames.get(device.areaId ?? 0) ?? (device.areaId ? `#${device.areaId}` : '-'),
      gatewayId: device.activeGatewayId ?? device.gatewayId ?? null,
      critical: !!device.critical || !!device.configuredStandby || (device.acquisitionPaths?.length ?? 0) > 1
    }]))
    devicesError.value = ''
  } catch (error) {
    devicesError.value = errorMessage(error, tr('overviewView.devicesFailed'))
  }
}
function onStatusAction(id: string): void {
  if (id === 'devices') void loadDeviceAreas(true)
  else if (id === 'health-warnings' && canGo('/system')) void router.push({ path: '/system', query: { tab: 'health' } })
}
function openAckDialog(alarm: AlarmEvent): void {
  if (!canAckRow(alarm)) return
  ackDialog.alarm = alarm
  ackDialog.note = ''
  ackDialog.error = ''
  ackDialog.visible = true
}
async function submitAck(): Promise<void> {
  const alarm = ackDialog.alarm
  if (!alarm || ackDialog.saving) return
  const note = ackDialog.note.trim()
  ackDialog.error = ''
  if (alarm.level === 'Critical' && !note) {
    ackDialog.error = tr('alarmsView.criticalAlarmsRequireHandlingNote')
    return
  }
  ackDialog.saving = true
  try {
    const result = await alarmApi.ack(alarm.id, note)
    ackDialog.visible = false
    ackNotice.value = { type: 'ok', text: `${alarmMessage(alarm)} · ${alarmAckFeedback(result?.alarm)}` }
    await refresh()
  } catch (error) {
    ackDialog.error = errorMessage(error, tr('overviewUx.ackFailed'))
  } finally {
    ackDialog.saving = false
  }
}
function relativeDuration(at: number): string {
  const seconds = Math.max(0, Math.floor((now.value - at) / 1000))
  if (seconds < 5) return ''
  if (seconds < 60) return tr('overviewUx.durationSeconds', [seconds])
  const minutes = Math.floor(seconds / 60)
  if (minutes < 60) return tr('overviewUx.durationMinutes', [minutes])
  const hours = Math.floor(minutes / 60)
  if (hours < 24) return tr('overviewUx.durationHours', [hours])
  return tr('overviewUx.durationDays', [Math.floor(hours / 24)])
}
function devicePollText(device: { online: boolean; lastPollTs: number }): string {
  if (!device.lastPollTs) return '--'
  const duration = relativeDuration(device.lastPollTs)
  if (!duration) return tr('overviewUx.justNow')
  return device.online ? tr('overviewUx.ago', [duration]) : tr('overviewUx.offlineFor', [duration])
}
function openAlarm(alarm: AlarmEvent): void {
  if (canGo('/alarms')) void router.push({ path: '/alarms', query: { state: alarmListState(alarm), focus: String(alarm.id) } })
}
function openDevice(deviceId: number): void {
  if (canGo('/realtime')) void router.push({ path: '/realtime', query: { deviceId: String(deviceId) } })
}
function openDeviceCard(): void {
  if (!canGo('/realtime')) return
  if (offlineCount.value > 0) void router.push({ path: '/realtime', query: { deviceState: 'offline' } })
  else void router.push('/realtime')
}
function goScreen(id: number): void {
  screenPicker.value = false
  void router.push(`/screens/${id}`)
}
async function openScreen(alarm: AlarmEvent): Promise<void> {
  screenError.value = ''
  if (!alarm.tagId || !canGo('/screens')) return
  try {
    if (!screenIndex) screenIndex = await loadPublishedScreenIndex()
  } catch (error) {
    screenIndex = null
    screenError.value = errorMessage(error, tr('alarmUx.screenLookupFailed'))
    return
  }
  const matches = screenIndex.get(alarm.tagId) ?? []
  if (!matches.length) { screenError.value = tr('alarmUx.noScreen'); return }
  if (matches.length === 1) { await router.push(`/screens/${matches[0].id}`); return }
  screenMatches.value = matches
  screenPicker.value = true
}
function openTrend(alarm: AlarmEvent): void {
  // 带上报警前后那一段：默认的最近 1 小时对几小时前的报警是空图（与报警页同源）
  if (alarm.tagId && canGo('/trends')) void router.push(alarmTrendQuery(alarm))
}
const offlineCount = computed(() => {
  const h = health.value
  if (!h) return 0
  return Math.max(0, h.totalDevices - h.onlineDevices)
})
const gatewayOffline = computed(() => {
  const result = new Map<number, number>()
  for (const device of health.value?.devices ?? []) {
    const gatewayId = deviceMeta.value.get(device.deviceId)?.gatewayId
    if (gatewayId == null || (device.online && !device.error)) continue
    result.set(gatewayId, (result.get(gatewayId) ?? 0) + 1)
  }
  return result
})
function gatewayOfflineOf(deviceId: number): number {
  const gatewayId = deviceMeta.value.get(deviceId)?.gatewayId
  return gatewayId == null ? 0 : gatewayOffline.value.get(gatewayId) ?? 0
}
function isCriticalDevice(deviceId: number): boolean {
  return !!deviceMeta.value.get(deviceId)?.critical
}
function criticalOfflineOf(deviceId: number): boolean {
  const device = health.value?.devices.find(item => item.deviceId === deviceId)
  return !!device && (!device.online || !!device.error) && isCriticalDevice(deviceId)
}
const criticalOfflineCount = computed(() =>
  (health.value?.devices ?? []).filter(device => criticalOfflineOf(device.deviceId)).length)
const gatewayAlarm = computed(() => [...gatewayOffline.value.values()].some(count => count >= 2))
// 单台离线在现场很常见；全站离线、关键设备离线或同一网关多台离线才升级为严重。
const devWarn = computed(() => offlineCount.value > 0)
const devAlarm = computed(() => {
  const h = health.value
  return !!h && ((h.totalDevices > 0 && h.onlineDevices === 0) || criticalOfflineCount.value > 0 || gatewayAlarm.value)
})
function fetchFailedText(at: number): string {
  return at ? `${tr('overviewUx.fetchFailed')} · ${tr('overviewUx.lastSuccess', [formatTime(at)])}` : tr('overviewUx.fetchFailed')
}
const deviceCardSub = computed(() => {
  if (!health.value) return tr('overviewStatus.unknown')
  if (loadError.value) {
    return healthUpdatedAt.value
      ? `${tr('overviewStatus.stale')} · ${tr('overviewUx.lastSuccess', [formatTime(healthUpdatedAt.value)])}`
      : tr('overviewStatus.stale')
  }
  if (!offlineCount.value) return tr('overviewView.collectionTaskStatus')
  const parts = [tr('overviewView.offlineCount', [offlineCount.value])]
  if (criticalOfflineCount.value > 0) parts.push(tr('overviewUx.criticalDeviceOffline'))
  if (gatewayAlarm.value) parts.push(tr('overviewUx.gatewayMultiOffline'))
  return parts.join(' · ')
})
const alarmCardSub = computed(() => {
  const base = tr('overviewView.activeAlarms', [activeAlarmTotal.value ?? '--'])
  return summaryError.value ? `${base} · ${tr('overviewStatus.loadedOnly')} · ${fetchFailedText(summaryUpdatedAt.value)}` : base
})
const returnedCardSub = computed(() =>
  summaryError.value ? fetchFailedText(summaryUpdatedAt.value) : tr('overviewUx.returnedHint'))
const protectionCardSub = computed(() => summaryError.value ? fetchFailedText(summaryUpdatedAt.value) : '')
const backlogWarn = computed(() => (health.value?.busBacklog ?? 0) > 0)
const diskWarn = computed(() => {
  const free = health.value?.disk?.freeGb
  return free != null && free < 5
})
const uptime = computed(() => {
  if (!health.value) return '--'
  const seconds = health.value.uptimeSeconds
  const days = Math.floor(seconds / 86400)
  const hours = Math.floor((seconds % 86400) / 3600)
  const minutes = Math.floor((seconds % 3600) / 60)
  if (days > 0) return tr('overviewView.dH', [days, hours])
  if (hours > 0) return tr('overviewView.hM', [hours, minutes])
  return tr('overviewView.uptimeMinutes', [minutes])
})

async function loadTags(): Promise<void> {
  // 目录只在尚未成功加载时获取；失败后随页面刷新/轮询重试，不让名称和单位永久缺失。
  if (tagsReady.value || tagsLoading.value) return
  tagsLoading.value = true
  try {
    tags.value = await tagApi.list()
    tagsReady.value = true
    tagError.value = ''
  } catch (error) {
    tags.value = []
    tagError.value = errorMessage(error, tr('overviewUx.tagsFailed'))
  } finally {
    tagsLoading.value = false
  }
}

async function loadStatus(): Promise<void> {
  await Promise.all([
    loadTags(),
    loadDeviceAreas(),
    healthApi.get().then(value => {
      health.value = value
      healthUpdatedAt.value = Date.now()
      loadError.value = ''
      pushSample('online', value.onlineDevices)
    }, error => { loadError.value = errorMessage(error, tr('overviewView.communicationFailed')) }),
    alarmApi.summary().then(
      value => {
        alarmSummary.value = value
        summaryUpdatedAt.value = Date.now()
        summaryError.value = ''
        pushSample('unack', value.unack)
        pushSample('returned', value.rtnUnack)
        pushSample('protection', (value.suppressed ?? 0) + (value.shelved ?? 0) + (value.outOfServiceRules ?? 0))
        void loadOutOfServiceRules()
      },
      error => {
        alarmSummary.value = null
        outOfServiceRules.value = []
        summaryError.value = errorMessage(error, tr('overviewView.summaryFailed'))
      }
    )
  ])
}

let alarmListReady = false
let alarmsRefreshing = false
const queuedAlarmPushes: AlarmEvent[] = []
function commitAlarmPushes(items: AlarmEvent[]): void {
  if (!items.length) return
  let rows = alarms.value
  for (const alarm of items) rows = applyOverviewAlarmPush(rows, alarm)
  alarms.value = rows
  alarmsUpdatedAt.value = Date.now()
}
function acceptAlarmPush(alarm: AlarmEvent): void {
  if (!alarmListReady || alarmsRefreshing) queuedAlarmPushes.push(alarm)
  else commitAlarmPushes([alarm])
}
function flushQueuedAlarmPushes(): void {
  if (!queuedAlarmPushes.length) return
  commitAlarmPushes(queuedAlarmPushes.splice(0))
}
async function loadAlarms(): Promise<void> {
  if (alarmsRefreshing) return
  alarmsRefreshing = true
  try {
    const [liveResult, returnedResult] = await Promise.allSettled([
      alarmApi.query({ live: true, priorityFirst: true, includeShelved: false, limit: 200 }),
      alarmApi.queryPage({ live: true, state: 'rtnUnack', priorityFirst: true, limit: 50 })
    ])
    if (liveResult.status === 'fulfilled') {
      const merged = new Map<number, AlarmEvent>()
      if (returnedResult.status === 'fulfilled') {
        const returnedItems = Array.isArray(returnedResult.value?.items) ? returnedResult.value.items : []
        for (const alarm of returnedItems) merged.set(alarm.id, alarm)
        returnedError.value = ''
      } else {
        returnedError.value = errorMessage(returnedResult.reason, tr('overviewUx.returnedFailed'))
      }
      const liveItems = Array.isArray(liveResult.value) ? liveResult.value : []
      for (const alarm of liveItems) merged.set(alarm.id, alarm)
      alarms.value = [...merged.values()]
      alarmsUpdatedAt.value = Date.now()
      alarmListError.value = ''
      alarmListReady = true
    } else {
      alarmListError.value = errorMessage(liveResult.reason, tr('overviewView.alarmListFailed'))
      returnedError.value = ''
    }
  } finally {
    alarmsRefreshing = false
    if (alarmListReady) flushQueuedAlarmPushes()
  }
}

async function refresh(): Promise<void> {
  loading.value = true
  try {
    await Promise.all([loadStatus(), loadAlarms()])
  } finally {
    loading.value = false
  }
}

// 健康和汇总按较慢的节拍采样。报警列表由推送改单条，这里只做全量对账。页面切到后台时暂停。
usePolling(loadStatus, OVERVIEW_STATUS_POLL_MS)
usePolling(loadAlarms, CONSOLE_ALARM_RECONCILE_MS)
const disposeAlarmPush = onHubEvent<{ action?: string; alarm?: AlarmEvent }>('alarm', (payload) => {
  if (payload?.alarm) acceptAlarmPush(payload.alarm)
})
const disposeAlarmReconnect = onHubReconnected(() => { void loadStatus(); void loadAlarms() })

onMounted(() => {
  refreshNavLists()
  window.addEventListener('scada-nav-lists-changed', refreshNavLists)
  void refresh()
})

onBeforeUnmount(() => {
  disposeAlarmPush()
  disposeAlarmReconnect()

  window.removeEventListener('scada-nav-lists-changed', refreshNavLists)
})
</script>

<style scoped>
.overview-refresh { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; margin-bottom: 8px; font-size: 12px; }
.scope-info { color: var(--scada-text-muted); cursor: help; }
.operational-grid { grid-template-columns: repeat(4, minmax(0, 1fr)); }
.card-links { display: flex; flex-wrap: wrap; gap: 0 8px; }
.card-links :deep(.el-button) { margin: 0; height: 22px; }
.alarm-actions { display: flex; flex-wrap: wrap; gap: 2px 8px; }
.screen-picker { display: flex; flex-direction: column; align-items: stretch; gap: 8px; }
.overview-section { min-width: 0; border-top: 1px solid var(--scada-border); padding: 14px 0; }
.overview-section summary { cursor: pointer; font-size: 13px; font-weight: 600; padding: 4px 0; }
.maintenance-grid { margin-top: 12px; }
.mobile-list { display: none; }
.stat-card { min-width: 0; }
.stat-card .label, .stat-card .value, .stat-card .sub { letter-spacing: 0; overflow-wrap: anywhere; }
.stat-card .value { font-size: 22px; }
.stat-card > .el-button { margin-top: 5px; }
.toolbar { flex-wrap: wrap; }
.row-heading { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.status-cell { display: flex; align-items: center; flex-wrap: wrap; gap: 4px; }
.row-heading strong { flex: 1; min-width: 0; overflow-wrap: anywhere; font-size: 13px; }
.row-detail { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; margin-top: 8px; font-size: 12px; }
.row-detail > span:first-child { flex: 1; min-width: 0; overflow-wrap: anywhere; }
.mobile-row { padding: 12px 0; border-bottom: 1px solid var(--scada-border); }
.mobile-row:last-child { border-bottom: 0; }
.mobile-row .el-button { white-space: normal; height: auto; text-align: left; overflow-wrap: anywhere; }
.mobile-row p { overflow-wrap: anywhere; }
.quick-panel { margin-top: 0; }
.quick-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(140px, 1fr));
  gap: 10px;
  padding: 4px 0 8px;
}
.quick-card {
  position: relative;
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 8px;
  padding: 14px 14px 12px;
  border-radius: 6px;
  border: 1px solid var(--scada-border);
  background: var(--scada-panel-muted);
  color: var(--scada-text);
  cursor: pointer;
  text-align: left;
  font-size: 13px;
  font-weight: 500;
  transition: border-color 0.15s, box-shadow 0.15s;
}
.quick-card:hover {
  border-color: var(--scada-accent-ink);
  box-shadow: var(--scada-shadow-sm);
}
.quick-card .el-icon { color: var(--scada-accent-ink); }
.quick-link { display: flex; align-items: center; gap: 8px; width: 100%; padding: 0 18px 0 0; background: none; border: 0; color: inherit; font: inherit; cursor: pointer; text-align: left; }
.quick-card .pin {
  position: absolute;
  top: 4px;
  right: 4px;
  color: var(--scada-text-muted);
}
.quick-card .pin.on { color: #f5a623; }
.sub-section { margin-top: 10px; }
.sub-title {
  font-size: 12px;
  color: var(--scada-text-muted);
  margin-bottom: 6px;
  font-weight: 600;
}
.chip-row { display: flex; flex-wrap: wrap; gap: 8px; }
.mini-kbd {
  margin-left: 6px;
  font: 10px/1.2 ui-monospace, SFMono-Regular, Menlo, monospace;
  padding: 1px 4px;
  border-radius: 3px;
  border: 1px solid var(--scada-border);
  color: var(--scada-text-muted);
}
/* 可点击卡片：给出可操作提示，避免用户以为只是展示 */
.stat-card.clickable {
  cursor: pointer;
  transition: border-color 0.15s, box-shadow 0.15s;
}
.stat-card.clickable:hover,
.stat-card.clickable:focus-visible {
  border-color: var(--scada-accent-ink);
  box-shadow: var(--scada-shadow-sm);
  outline: none;
}
/* 异常阈值：左侧色条 + 数字着色，一眼看出哪块有问题 */
.stat-card.is-warn {
  border-left: 3px solid var(--scada-alarm-warning);
}
.stat-card.is-alarm {
  border-left: 3px solid var(--scada-alarm-critical);
}
@media (max-width: 767px) {
  .operational-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; }
  .stat-card { padding: 12px; }
  .stat-card .value { font-size: 22px; }
  .desktop-table { display: none; }
  .mobile-list { display: block; }
  .overview-refresh > span:first-child { flex-basis: calc(100% - 44px); }
  .overview-refresh .spacer { display: none; }
  .quick-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .quick-card { padding: 12px 8px; }
  .quick-link { flex-direction: column; align-items: flex-start; }
}

.overview-page {
  --ov-card-bg: linear-gradient(145deg, #0e1a2b 0%, #14243a 58%, #172b45 100%);
  --ov-card-border: color-mix(in srgb, var(--scada-accent) 26%, transparent);
  --ov-card-ink: #f2f8ff;
  --ov-card-muted: #9cb0ca;
  background-image:
    linear-gradient(to right, color-mix(in srgb, var(--scada-border) 15%, transparent) 1px, transparent 1px),
    linear-gradient(to bottom, color-mix(in srgb, var(--scada-border) 15%, transparent) 1px, transparent 1px),
    radial-gradient(ellipse at 100% 0%, color-mix(in srgb, var(--scada-primary) 8%, transparent), transparent 48%);
  background-size: 44px 44px, 44px 44px, auto;
  background-attachment: local, local, local;
}

.overview-refresh {
  min-height: 34px;
  padding: 6px 10px 6px 13px;
  border: 1px solid var(--scada-border);
  border-radius: 999px;
  background: color-mix(in srgb, var(--scada-panel) 86%, transparent);
  box-shadow: var(--scada-shadow-sm);
  font-variant-numeric: tabular-nums;
  letter-spacing: 0.02em;
}

.overview-refresh::before {
  content: '';
  width: 7px;
  height: 7px;
  flex: none;
  border-radius: 50%;
  background: var(--scada-success);
  box-shadow: 0 0 0 4px color-mix(in srgb, var(--scada-success) 14%, transparent);
}

.overview-refresh.tag-bad::before {
  background: var(--scada-warning);
  box-shadow: 0 0 0 4px color-mix(in srgb, var(--scada-warning) 14%, transparent);
}

.overview-status-strip {
  margin-bottom: var(--scada-space-4);
}

.operational-grid {
  gap: var(--scada-space-2);
}

.operational-grid :deep(.stat-card) {
  position: relative;
  overflow: hidden;
  min-height: 84px;
  padding: 10px 14px 9px;
  border: 1px solid var(--ov-card-border);
  border-radius: var(--scada-radius-lg);
  background: var(--ov-card-bg);
  box-shadow: 0 16px 34px -24px rgba(4, 15, 30, 0.82), inset 0 1px 0 rgba(255, 255, 255, 0.06);
  color: var(--ov-card-ink);
}

.operational-grid :deep(.stat-card)::before {
  content: '';
  position: absolute;
  inset: 0 auto 0 0;
  width: 3px;
  background: linear-gradient(180deg, var(--scada-accent), color-mix(in srgb, var(--scada-primary) 25%, transparent));
}

.operational-grid :deep(.stat-card)::after {
  content: '';
  position: absolute;
  right: -34px;
  top: -48px;
  width: 132px;
  height: 132px;
  border-radius: 50%;
  background: radial-gradient(circle, color-mix(in srgb, var(--scada-accent) 15%, transparent), transparent 68%);
  pointer-events: none;
}

.operational-grid :deep(.stat-card .label) {
  color: var(--ov-card-muted);
  font-size: 10px;
  font-weight: 600;
  letter-spacing: 0.08em;
  text-transform: uppercase;
}

.operational-grid :deep(.stat-card .value) {
  color: var(--ov-card-ink);
  font-size: 24px;
  font-weight: 650;
  letter-spacing: -0.035em;
  text-shadow: 0 0 22px color-mix(in srgb, var(--scada-accent) 16%, transparent);
}

.operational-grid :deep(.stat-card .sub) {
  color: var(--ov-card-muted);
}

.operational-grid :deep(.stat-card .kpi-spark) {
  display: none;
}

.operational-grid :deep(.stat-card .kpi-spark polyline) {
  stroke: var(--scada-accent);
}

.operational-grid :deep(.stat-card .kpi-spark circle) {
  fill: var(--scada-accent);
}

.operational-grid :deep(.stat-card .kpi-target) {
  stroke: rgba(255, 255, 255, 0.24);
}

.operational-grid :deep(.stat-card.is-warn)::before {
  background: linear-gradient(180deg, #ffd166, transparent);
}

.operational-grid :deep(.stat-card.is-alarm)::before {
  background: linear-gradient(180deg, #ff8d7a, transparent);
}

.operational-grid :deep(.stat-card.is-warn .value) {
  color: #ffe0a1;
  text-shadow: none;
}

.operational-grid :deep(.stat-card.is-alarm .value) {
  color: #ffd0c8;
  text-shadow: none;
}

.operational-grid :deep(.stat-card .card-links .el-button) {
  color: #b9d8ff;
}

.operational-grid :deep(.stat-card.clickable:hover),
.operational-grid :deep(.stat-card.clickable:focus-visible) {
  border-color: var(--scada-accent);
  box-shadow: 0 18px 38px -22px rgba(4, 15, 30, 0.9), 0 0 0 1px color-mix(in srgb, var(--scada-accent) 28%, transparent);
}

.overview-section {
  margin: 0 0 var(--scada-space-4);
  padding: 15px 18px;
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius-lg);
  background: color-mix(in srgb, var(--scada-panel) 94%, transparent);
  box-shadow: var(--scada-shadow-sm);
}

.overview-section[open],
.overview-section:hover {
  border-color: color-mix(in srgb, var(--scada-border-strong) 78%, var(--scada-accent-ink));
}

.overview-section > summary {
  list-style: none;
}

.overview-section > summary::-webkit-details-marker {
  display: none;
}

.overview-section > summary::after {
  content: '+';
  float: right;
  font: 16px/1 var(--scada-font-mono);
  color: var(--scada-text-muted);
}

.overview-section[open] > summary::after {
  content: '−';
}

.overview-section .toolbar {
  margin-bottom: 12px;
}

.overview-section .toolbar > strong {
  position: relative;
  padding-left: 11px;
  font-size: 14px;
  letter-spacing: 0.02em;
}

.overview-section .toolbar > strong::before {
  content: '';
  position: absolute;
  left: 0;
  top: 2px;
  bottom: 2px;
  width: 3px;
  border-radius: 2px;
  background: var(--scada-accent-ink);
}

.overview-section :deep(.el-table) {
  --el-table-header-bg-color: var(--scada-panel-muted);
  --el-table-row-hover-bg-color: var(--scada-panel-hover);
  border-radius: var(--scada-radius-sm);
}

.overview-section :deep(.el-table th.el-table__cell) {
  color: var(--scada-text-muted);
  font-size: 11px;
  font-weight: 600;
  letter-spacing: 0.08em;
}

.overview-section :deep(.el-table td.el-table__cell) {
  border-bottom-color: color-mix(in srgb, var(--scada-border) 72%, transparent);
}

.quick-panel {
  background:
    radial-gradient(ellipse at 0% 0%, color-mix(in srgb, var(--scada-primary) 7%, transparent), transparent 44%),
    color-mix(in srgb, var(--scada-panel) 94%, transparent);
}

.quick-card {
  background: linear-gradient(160deg, var(--scada-panel), var(--scada-panel-muted));
  transition: transform 0.16s ease, border-color 0.16s ease, box-shadow 0.16s ease;
}

.quick-card:hover {
  transform: translateY(-2px);
  box-shadow: 0 10px 22px -16px color-mix(in srgb, var(--scada-primary) 42%, transparent);
}

@media (max-width: 767px) {
  .overview-section {
    padding: 13px 12px;
  }

  .overview-refresh {
    gap: 8px;
    padding: 8px 10px;
    border-radius: var(--scada-radius);
  }

  .overview-refresh > span:first-child {
    flex: 1 1 auto;
    min-width: 0;
  }

  .overview-refresh::before {
    box-shadow: none;
  }
}

html.dark .overview-page {
  --ov-card-bg: linear-gradient(145deg, #101a29 0%, #17263a 58%, #1a304d 100%);
  --ov-card-border: color-mix(in srgb, var(--scada-accent) 32%, transparent);
  background-image:
    linear-gradient(to right, color-mix(in srgb, var(--scada-border) 34%, transparent) 1px, transparent 1px),
    linear-gradient(to bottom, color-mix(in srgb, var(--scada-border) 34%, transparent) 1px, transparent 1px),
    radial-gradient(ellipse at 100% 0%, color-mix(in srgb, var(--scada-primary) 12%, transparent), transparent 48%);
}
</style>
