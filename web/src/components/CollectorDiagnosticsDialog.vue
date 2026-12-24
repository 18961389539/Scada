<template>
  <el-dialog v-model="visible" :title="$t('collectorDiagnosticsDialog.collectionDiagnostics', [device.name])" width="1280px" top="3vh">
    <div class="diagnostics" v-loading="busy && !result">
      <div class="toolbar">
        <el-tag v-if="snapshot" :class="{ 'tag-quiet': unifiedState === 'Connected' }" :type="unifiedState ? deviceStateTagType(unifiedState) : stateType(snapshot.state)" :title="snapshot.stateReason ?? undefined" data-test="diagnostics-device-state">{{ unifiedStateLabel }}</el-tag>
        <el-tag v-if="snapshot?.gatewayId" class="tag-quiet" :type="undefined">{{ $t('collectorDiagnosticsDialog.collectionSiteGateway', [snapshot.gatewayId]) }}</el-tag>
        <span v-if="snapshot" class="muted">{{ snapshot.protocol }} · {{ snapshot.connection }}</span>
        <span class="spacer" />
        <el-switch v-model="autoRefresh" :active-text="$t('collectorDiagnosticsDialog.refreshEvery3S')" />
        <el-button :loading="busy" @click="load()">{{ $t('collectorDiagnosticsDialog.refresh') }}</el-button>
        <el-button :loading="exporting" @click="download">{{ $t('collectorDiagnosticsDialog.exportDiagnostics') }}</el-button>
        <el-button :loading="reconnecting" :disabled="!snapshot?.enabled || !snapshot.pointCount" @click="reconnect">{{ $t('collectorDiagnosticsDialog.requestReconnect') }}</el-button>
      </div>
      <el-alert v-if="error" :title="error" type="error" :closable="false" />
      <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" data-test="diagnostics-action-error" />
      <CommissioningCheck :device="device" :snapshot="snapshot ?? null" :diagnostics-error="error" />
      <template v-if="snapshot">
        <el-alert v-if="snapshot.configurationPending" :title="$t('collectorDiagnosticsDialog.configChangedWaitingCollectionTask')" type="info" :closable="false" />
        <el-alert v-if="snapshot.currentError" :title="errorCausePrefix + snapshot.currentError" :type="deviceDown ? 'error' : 'warning'" :closable="false" data-test="collector-error-cause" />
        <ConnectionGuidance
          v-if="snapshot.currentError || snapshot.configurationPending || snapshot.quality.good === 0"
          :message="snapshot.currentError ?? undefined"
          :protocol="device.protocol"
          :connected="!deviceDown"
          :configuration-pending="snapshot.configurationPending"
          :stale="snapshot.quality.stale > 0"
          :sample-count="snapshot.quality.good"
        />
        <div class="metrics">
          <div><small>{{ $t('collectorDiagnosticsDialog.successfulReadsAttempts') }}</small><strong>{{ snapshot.metrics.pollSuccesses }} / {{ snapshot.metrics.pollAttempts }}</strong><small>{{ $t('collectorDiagnosticsDialog.badQualityBatches', [snapshot.metrics.degradedPolls]) }}</small></div>
          <div>
            <small>{{ $t('collectorDiagnosticsDialog.connectionFailuresAttempts') }}</small>
            <strong>{{ snapshot.metrics.connectFailures }} / {{ snapshot.metrics.connectAttempts }}</strong>
            <small>{{ $t('collectorDiagnosticsDialog.consecutiveCommunicationFailures', [snapshot.metrics.consecutiveFailures]) }}</small>
          </div>
          <div>
            <small>{{ $t('collectorDiagnosticsDialog.windowAverageP95TimeMs') }}</small>
            <strong>{{ ms(snapshot.metrics.windowAvgMs) }} / {{ ms(snapshot.metrics.windowP95Ms) }}</strong>
            <small>{{ $t('collectorDiagnosticsDialog.lastBatchesMax', [snapshot.metrics.windowSamples, ms(snapshot.metrics.windowMaxMs)]) }}</small>
          </div>
          <div>
            <small>{{ $t('collectorDiagnosticsDialog.normalAbnormalNotSampled') }}</small>
            <strong>{{ snapshot.quality.good }} / {{ snapshot.quality.bad + snapshot.quality.uncertain + snapshot.quality.commFailure }} / {{ snapshot.quality.unknown }}</strong>
            <small>{{ $t('collectorDiagnosticsDialog.staleThresholdMs', [snapshot.quality.stale, snapshot.staleAfterMs]) }}</small>
          </div>
          <div><small>{{ $t('collectorDiagnosticsDialog.commandQueue') }}</small><strong>{{ snapshot.pendingCommands }} / 128</strong><small>{{ operations[snapshot.operation] ?? snapshot.operation }}{{ snapshot.operationTagId ? ` #${snapshot.operationTagId}` : '' }}</small></div>
          <div>
            <small>{{ $t('collectorDiagnosticsDialog.writtenFailedNotSent') }}</small>
            <strong>{{ snapshot.metrics.commandsSucceeded }} / {{ snapshot.metrics.commandsFailed }} / {{ snapshot.metrics.commandsExpired + snapshot.metrics.commandsRejected }}</strong>
            <small>{{ $t('collectorDiagnosticsDialog.notSentIncludesQueueExpiry') }}</small>
          </div>
        </div>
        <el-descriptions :column="3" size="small" border>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.lastReadAttempt')">{{ formatTime(snapshot.metrics.lastAttemptTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.lastSuccessfulRead')">{{ formatTime(snapshot.metrics.lastSuccessTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.nextRetry')">{{ formatTime(snapshot.metrics.nextRetryTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.jobStarted')">{{ formatTime(snapshot.startedTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.periodTimeout')">{{ snapshot.pollIntervalMs }} / {{ snapshot.timeoutMs }} ms</el-descriptions-item>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.jobConfigRevision')"><span :title="snapshot.configurationRevision ?? ''">{{ snapshot.configurationRevision?.slice(0, 12) ?? snapshot.configVersion }}</span></el-descriptions-item>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.lastCommunicationFailure')" :span="3">{{ formatTime(snapshot.metrics.lastFailureTs) }} · {{ snapshot.metrics.lastFailure ?? $t('collectorDiagnosticsDialog.none') }}</el-descriptions-item>
          <el-descriptions-item v-if="snapshot.deviceState" :label="$t('deviceState.unifiedState')" :span="3" data-test="diagnostics-state-detail">
            {{ snapshot.stateReason || '-' }}
            <template v-if="snapshot.stateChangedTs"> · {{ $t('deviceState.changedAt') }} {{ formatTime(snapshot.stateChangedTs) }}</template>
            <template v-if="snapshot.recoveryAction"> · {{ $t('deviceState.recoveryAction') }}: {{ snapshot.recoveryAction }}</template>
            <template v-if="snapshot.operator"> · {{ $t('deviceState.operator') }}: {{ snapshot.operator }}</template>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('collectorDiagnosticsDialog.errorsByKind')" :span="3">{{ errorSummary || $t('collectorDiagnosticsDialog.none') }}</el-descriptions-item>
        </el-descriptions>
        <el-tabs v-model="tab">
          <el-tab-pane :label="$t('collectorDiagnosticsDialog.tagQuality')" name="points">
            <div class="toolbar">
              <el-input v-model="search" clearable :placeholder="$t('collectorDiagnosticsDialog.searchTagNameAddressId')" :aria-label="$t('collectorDiagnosticsDialog.diagnosticSearch')" style="width: 280px" @change="filter" />
              <el-select
                v-model="quality" clearable :placeholder="$t('collectorDiagnosticsDialog.allQualities')"
                :aria-label="$t('collectorDiagnosticsDialog.diagnosticQuality')" style="width: 160px" @change="filter">
                <el-option v-for="(label, key) in qualityLabels" :key="key" :label="label" :value="key" />
              </el-select>
              <el-checkbox v-model="staleOnly" @change="filter">{{ $t('collectorDiagnosticsDialog.expiredOnly') }}</el-checkbox>
              <span class="muted">{{ $t('collectorDiagnosticsDialog.pointsErrorsLastEngineeringValue', [snapshot.pointCount]) }}</span>
            </div>
            <el-table :data="snapshot.points" max-height="320" size="small" row-key="tagId" :empty-text="$t('collectorDiagnosticsDialog.noMatchingTags')">
              <el-table-column type="expand"><template #default="{ row }"><div class="point-detail">{{ $t('collectorDiagnosticsDialog.sourceTimeLastGoodFull', [formatTime(row.sourceTs), formatTime(row.lastGoodTs), row.address]) }}</div></template></el-table-column>
              <el-table-column prop="tagId" label="ID" width="60" show-overflow-tooltip />
              <el-table-column prop="name" :label="$t('collectorDiagnosticsDialog.tags')" min-width="120" show-overflow-tooltip />
              <el-table-column prop="address" :label="$t('collectorDiagnosticsDialog.address')" min-width="190" show-overflow-tooltip />
              <el-table-column prop="dataType" :label="$t('collectorDiagnosticsDialog.type')" width="80" show-overflow-tooltip />
              <el-table-column :label="$t('collectorDiagnosticsDialog.rawValue')" width="90" show-overflow-tooltip><template #default="{ row }">{{ formatValue(row.rawValue) }}</template></el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.engineeringValue')" width="90" show-overflow-tooltip><template #default="{ row }">{{ formatValue(row.value) }}</template></el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.quality')" width="120" show-overflow-tooltip>
                <template #default="{ row }">
                  <el-tag
                    size="small" :class="{ 'tag-quiet': !row.stale && row.quality === 'Good' }"
                    :type="row.stale ? 'danger' : row.quality ? qualityType(row.quality) : 'info'">{{ row.quality ? qualityLabels[row.quality as TagQuality] : $t('collectorDiagnosticsDialog.awaitingSample') }}{{ row.stale ? $t('collectorDiagnosticsDialog.expired') : '' }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.dataAge')" width="100" show-overflow-tooltip><template #default="{ row }">{{ row.ageMs === null ? '-' : `${(row.ageMs / 1000).toFixed(1)} s` }}</template></el-table-column>
              <el-table-column prop="error" :label="$t('collectorDiagnosticsDialog.error')" min-width="180" show-overflow-tooltip />
            </el-table>
            <el-pagination v-model:current-page="page" v-model:page-size="pageSize" :page-sizes="[25, 50, 100, 200]" :total="result?.total ?? 0" layout="total, sizes, prev, pager, next" @current-change="load" @size-change="filter" />
          </el-tab-pane>
          <el-tab-pane :label="$t('collectorDiagnosticsDialog.readGroups')" name="groups">
            <el-table :data="snapshot.readGroups" max-height="350" size="small">
              <el-table-column prop="index" :label="$t('collectorDiagnosticsDialog.group')" width="65" show-overflow-tooltip />
              <el-table-column :label="$t('collectorDiagnosticsDialog.area')" width="180" show-overflow-tooltip>
                <template #default="{ row }">{{ areaLabels[row.area] ?? row.area }}{{ row.dbNumber !== null ? ` ${row.dbNumber}` : '' }}</template>
              </el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.startAddress')" width="130" show-overflow-tooltip><template #default="{ row }">{{ row.startAddress ?? $t('collectorDiagnosticsDialog.readByNode') }}</template></el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.length')" width="130" show-overflow-tooltip><template #default="{ row }">{{ row.length }} {{ row.unit }}</template></el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.includeTagId')" min-width="400" show-overflow-tooltip><template #default="{ row }">{{ row.tagIds.join(', ') }}</template></el-table-column>
            </el-table>
          </el-tab-pane>
          <el-tab-pane :label="$t('collectorDiagnosticsDialog.lastSample')" name="samples">
            <el-table :data="snapshot.samples" max-height="350" size="small">
              <el-table-column :label="$t('collectorDiagnosticsDialog.time')" width="180" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.readTime')" width="140" show-overflow-tooltip><template #default="{ row }">{{ ms(row.durationMs) }} ms</template></el-table-column>
              <el-table-column :label="$t('collectorDiagnosticsDialog.result')" width="130" show-overflow-tooltip>
                <template #default="{ row }">{{ row.success ? row.bad ? $t('collectorDiagnosticsDialog.badQuality') : $t('collectorDiagnosticsDialog.success') : (errorKindLabels[row.errorKind] ?? $t('collectorDiagnosticsDialog.communicationFailed')) }}</template>
              </el-table-column>
              <el-table-column prop="good" :label="$t('collectorDiagnosticsDialog.normalPoints')" width="90" show-overflow-tooltip />
              <el-table-column prop="bad" :label="$t('collectorDiagnosticsDialog.abnormalPoints')" width="90" show-overflow-tooltip />
              <el-table-column :label="$t('collectorDiagnosticsDialog.type')" width="110" show-overflow-tooltip>
                <template #default="{ row }">{{ !row.errorKind || row.errorKind === 'None' ? '-' : errorKindLabels[row.errorKind] ?? row.errorKind }}</template>
              </el-table-column>
              <el-table-column prop="error" :label="$t('collectorDiagnosticsDialog.error')" show-overflow-tooltip />
            </el-table>
          </el-tab-pane>
          <el-tab-pane :label="$t('collectorDiagnosticsDialog.recentEvents')" name="events">
            <el-table :data="snapshot.events" max-height="350" size="small">
              <el-table-column :label="$t('collectorDiagnosticsDialog.time')" width="180" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
              <el-table-column prop="level" :label="$t('collectorDiagnosticsDialog.level')" width="100" show-overflow-tooltip />
              <el-table-column prop="tagId" :label="$t('collectorDiagnosticsDialog.tagId')" width="90" show-overflow-tooltip />
              <el-table-column prop="message" :label="$t('collectorDiagnosticsDialog.events')" show-overflow-tooltip />
            </el-table>
          </el-tab-pane>
        </el-tabs>
        <p class="muted">{{ $t('collectorDiagnosticsDialog.statisticsLast200Events120', [formatTime(snapshot.capturedTs)]) }}</p>
      </template>
    </div>
    <template #footer><el-button @click="visible = false">{{ $t('collectorDiagnosticsDialog.close') }}</el-button></template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import type { Device, TagQuality } from '../types'
import { diagnosticsApi, type DiagnosticsPage } from '../api/diagnostics'
import { errorMessage } from '../api/http'
import { areaLabels, formatTime, formatValue, qualityLabels, qualityType } from '../utils'
import { usePolling } from '../composables/usePolling'
import { tr } from '../i18n'
import { errorCauseLabel } from '../errorCause'
import { deviceStateI18nKey, deviceStateTagType, normalizeDeviceState } from '../composables/deviceRuntimeStatus'
import ConnectionGuidance from './ConnectionGuidance.vue'
import CommissioningCheck from './CommissioningCheck.vue'

const props = defineProps<{ device: Device }>(), visible = defineModel<boolean>({ required: true })
const result = ref<DiagnosticsPage | null>(null), snapshot = computed(() => result.value?.diagnostics)
const busy = ref(false), exporting = ref(false), reconnecting = ref(false), autoRefresh = ref(true), error = ref(''), actionError = ref(''), tab = ref('points')
const page = ref(1), pageSize = ref(100), search = ref(''), quality = ref<TagQuality | ''>(''), staleOnly = ref(false)
const states: Record<string, string> = { Disabled: tr('collectorDiagnosticsDialog.disable'), NoTags: tr('collectorDiagnosticsDialog.unconfiguredTags'), Waiting: tr('collectorDiagnosticsDialog.awaitingCollection'), Online: tr('collectorDiagnosticsDialog.normal'), Degraded: tr('collectorDiagnosticsDialog.someTagsAbnormal'), Offline: tr('collectorDiagnosticsDialog.offline'), Faulted: tr('collectorDiagnosticsDialog.jobStoppedAbnormally'), Stopped: tr('collectorDiagnosticsDialog.jobStopped') }
// 统一设备状态优先；只有旧服务端响应不带 deviceState 时才回退到旧 state 文案。
const unifiedState = computed(() => normalizeDeviceState(snapshot.value?.deviceState))
const unifiedStateLabel = computed(() => {
  const state = unifiedState.value
  if (state) return tr(deviceStateI18nKey(state))
  const legacy = snapshot.value?.state ?? ''
  return states[legacy] ?? legacy
})
const deviceDown = computed(() => {
  const state = unifiedState.value
  if (state) return state === 'Disconnected' || state === 'Faulted'
  return snapshot.value?.state === 'Offline' || snapshot.value?.state === 'Faulted'
})
const operations: Record<string, string> = { Idle: tr('collectorDiagnosticsDialog.idle'), Connecting: tr('collectorDiagnosticsDialog.connecting'), Reading: tr('collectorDiagnosticsDialog.reading'), Writing: tr('collectorDiagnosticsDialog.writingReadingBack') }
const errorKindLabels: Record<string, string> = {
  Timeout: tr('collectorDiagnosticsDialog.timeout'), Connection: tr('collectorDiagnosticsDialog.connection'),
  Protocol: tr('collectorDiagnosticsDialog.protocol'), Authorization: tr('collectorDiagnosticsDialog.authorization'),
  Configuration: tr('collectorDiagnosticsDialog.configuration'), Io: tr('collectorDiagnosticsDialog.iO'),
  Unknown: tr('collectorDiagnosticsDialog.unknown')
}
// 只列非零分类，避免六个 0 把真正的问题淹没。
const errorCausePrefix = computed(() => {
  const label = errorCauseLabel(snapshot.value?.currentErrorCause)
  return label ? `${label} · ` : ''
})
const errorSummary = computed(() => {
  const e = snapshot.value?.metrics.errors
  if (!e) return ''
  const pairs: [string, number][] = [
    [errorKindLabels.Timeout, e.timeout], [errorKindLabels.Connection, e.connection], [errorKindLabels.Protocol, e.protocol],
    [errorKindLabels.Authorization, e.authorization], [errorKindLabels.Configuration, e.configuration],
    [errorKindLabels.Io, e.io], [errorKindLabels.Unknown, e.unknown]
  ]
  return pairs.filter(([, count]) => count > 0).map(([label, count]) => `${label} ${count}`).join(' · ')
})
const stateType = (state: string): 'warning' | 'danger' | 'info' | undefined => state === 'Online' ? undefined : state === 'Degraded' ? 'warning' : state === 'Offline' || state === 'Faulted' ? 'danger' : 'info'
const ms = (value: number) => value.toFixed(1)
let controller: AbortController | undefined, generation = 0, requestVersion = 0
function stop(): void { generation++; requestVersion++; controller?.abort(); busy.value = false }
watch(() => [visible.value, props.device.id] as const, ([open]) => {
  stop(); if (!open) return
  result.value = null; error.value = ''; actionError.value = ''; page.value = 1; search.value = ''; quality.value = ''; staleOnly.value = false; tab.value = 'points'; exporting.value = false; reconnecting.value = false
  void load()
}, { immediate: true })
// 诊断弹窗打开时 3s 自动刷新；关闭、暂停开关或前台请求进行中都会跳过本轮。
usePolling(() => load(true), 3000, { enabled: () => visible.value && autoRefresh.value && !busy.value })
onBeforeUnmount(stop)
async function load(background = false): Promise<void> {
  if (!visible.value || (busy.value && !background)) return
  const current = generation, request = ++requestVersion; controller = new AbortController(); if (!background) busy.value = true; let firstPage = false
  try {
    const data = await diagnosticsApi.get(props.device.id, { page: page.value, pageSize: pageSize.value, search: search.value.trim() || undefined, quality: quality.value || undefined, staleOnly: staleOnly.value }, controller.signal)
    if (current !== generation || request !== requestVersion) return
    result.value = data; error.value = ''
    if (data.total > 0 && (page.value - 1) * pageSize.value >= data.total) { page.value = 1; firstPage = true }
  } catch (e) { if (current === generation && request === requestVersion) error.value = errorMessage(e, tr('collectorDiagnosticsDialog.failedLoadCollectionDiagnostics')) }
  finally { if (current === generation && request === requestVersion) { if (!background) busy.value = false; if (firstPage) void load() } }
}
function filter(): void { page.value = 1; controller?.abort(); requestVersion++; busy.value = false; void load() }
async function actionMessage(error: unknown): Promise<string> {
  const data = (error as { response?: { data?: unknown } }).response?.data
  if (data instanceof Blob) {
    try {
      const body = JSON.parse(await data.text()) as { message?: string; title?: string }
      if (body.message || body.title) return body.message || body.title || ''
    } catch { /* Export failures arrive as a blob, and a non-JSON body keeps the fallback. */ }
  }
  return errorMessage(error, tr('collectorDiagnosticsDialog.actionFailed'))
}
async function reconnect(): Promise<void> {
  const current = generation; reconnecting.value = true; actionError.value = ''
  try { const response = await diagnosticsApi.reconnect(props.device.id); if (current === generation && visible.value) { ElMessage.success(response.message); void load() } }
  catch (e) { if (current === generation && visible.value) actionError.value = await actionMessage(e) }
  finally { if (current === generation) reconnecting.value = false }
}
async function download(): Promise<void> {
  const current = generation; exporting.value = true; actionError.value = ''
  try {
    const blob = await diagnosticsApi.export(props.device.id); if (current !== generation || !visible.value) return
    const url = URL.createObjectURL(blob), link = document.createElement('a'); link.href = url; link.download = `collector-${props.device.id}.json`; link.click(); setTimeout(() => URL.revokeObjectURL(url), 1000)
  } catch (e) { if (current === generation && visible.value) actionError.value = await actionMessage(e) }
  finally { if (current === generation) exporting.value = false }
}
</script>

<style scoped>
.diagnostics { max-height: 78vh; overflow: auto; }
.metrics { display: grid; grid-template-columns: repeat(6, 1fr); gap: 10px; margin: 14px 0; }
.metrics > div { background: #f5f7fa; padding: 12px; border-radius: 6px; display: flex; flex-direction: column; gap: 6px; }
.metrics small { color: #6b7280; font-size: 12px; }
.metrics strong { font-size: 20px; color: #253343; }
.point-detail { padding: 12px 30px; overflow-wrap: anywhere; }
.el-pagination { margin-top: 12px; }
.el-alert { margin: 8px 0; }
</style>
