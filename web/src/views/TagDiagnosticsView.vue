<template>
  <div class="page" data-test="tag-diagnostics-page">
    <div class="panel">
      <div class="toolbar wrap">
        <el-select
          v-model="selectedId"
          filterable
          remote
          clearable
          reserve-keyword
          :remote-method="searchTags"
          :loading="tagLoading"
          :placeholder="$t('tagDiagnostics.selectTag')"
          :aria-label="$t('tagDiagnostics.selectTag')"
          style="width: 300px"
          data-test="td-tag-select"
          @change="onSelectChange"
        >
          <el-option v-for="tag in tagOptions" :key="tag.id" :label="`#${tag.id} ${tag.name}`" :value="tag.id" />
        </el-select>
        <el-button :icon="Refresh" :loading="loading" data-test="td-refresh" @click="refreshNow">{{ $t('tagDiagnostics.refresh') }}</el-button>
        <el-switch v-model="autoRefresh" :active-text="$t('tagDiagnostics.autoRefresh')" data-test="td-auto-refresh" />
        <span class="spacer" />
        <span v-if="lastRead" class="tiny muted" data-test="td-last-read">{{ $t('tagDiagnostics.lastRead', [formatTimeMs(lastRead)]) }}</span>
        <el-button v-if="selectedId" :icon="Download" :loading="exporting" data-test="td-export" @click="exportRecord">{{ $t('tagDiagnostics.exportSanitized') }}</el-button>
        <el-button v-if="selectedId && !closedByUser && sessionId" type="danger" plain data-test="td-close" @click="closeDiagnostics">{{ $t('tagDiagnostics.closeDiagnostics') }}</el-button>
        <el-button v-if="selectedId && (closedByUser || sessionExpired)" type="primary" data-test="td-reopen" @click="reopen">{{ $t('tagDiagnostics.reopen') }}</el-button>
      </div>

      <p class="page-desc">{{ $t('tagDiagnostics.subtitle') }}</p>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="td-error" />
      <el-alert v-if="sessionExpired && !closedByUser" :title="$t('tagDiagnostics.sessionExpired')" type="warning" :closable="false" show-icon data-test="td-expired" />
      <el-alert v-if="closedByUser" :title="$t('tagDiagnostics.closed')" type="info" :closable="false" show-icon data-test="td-closed" />

      <PageState v-if="!selectedId" state="empty" :description="$t('tagDiagnostics.selectHint')" compact data-test="td-select-hint" />

      <template v-else-if="snapshot">
        <div class="td-head">
          <div class="td-title">
            <h3>#{{ snapshot.tagId }} · {{ snapshot.tagName }}</h3>
            <div class="tiny muted">
              {{ kindLabel(snapshot.tagKind) }}
              <template v-if="snapshot.description"> · {{ snapshot.description }}</template>
            </div>
          </div>
          <div class="td-head-tags">
            <el-tag :type="snapshot.quality === 'Good' && !snapshot.stale ? 'success' : snapshot.quality === 'Bad' || snapshot.quality === 'CommFailure' ? 'danger' : 'warning'" size="small" data-test="td-quality">
              {{ snapshot.quality ? qualityLabel(snapshot.quality) : $t('tagDiagnostics.noSampleYet') }}
            </el-tag>
            <el-tag v-if="snapshot.stale" type="warning" size="small" data-test="td-stale">{{ $t('tagDiagnostics.staleTag', [snapshot.ageMs ?? 0]) }}</el-tag>
            <el-tag v-if="snapshot.session.recording" type="success" size="small" effect="plain" data-test="td-recording">{{ $t('tagDiagnostics.sessionActive') }}</el-tag>
            <el-tag v-else type="info" size="small" data-test="td-inactive">{{ $t('tagDiagnostics.sessionInactive') }}</el-tag>
            <el-tag v-if="snapshot.session.tracking" type="warning" size="small" effect="plain" data-test="td-tracking">{{ trackLeftLabel }}</el-tag>
          </div>
        </div>

        <div class="td-session">
          <div class="td-session-info tiny">
            <span>{{ $t('tagDiagnostics.sampleProgress', [snapshot.session.sampleCount, snapshot.session.sampleCapacity]) }}</span>
            <span v-if="snapshot.session.watching"> · {{ $t('tagDiagnostics.watching') }}</span>
            <span v-if="snapshot.session.tracking"> · {{ $t('tagDiagnostics.tracking') }}</span>
          </div>
          <div class="td-session-actions">
            <el-select v-model="trackDurationSec" size="small" style="width: 110px" :aria-label="$t('tagDiagnostics.trackDuration')" data-test="td-track-duration">
              <el-option v-for="sec in trackDurations" :key="sec" :label="$t('tagDiagnostics.secondsOption', [sec])" :value="sec" />
            </el-select>
            <el-button
              v-if="!snapshot.session.tracking"
              size="small"
              type="warning"
              plain
              :loading="trackBusy"
              data-test="td-track-start"
              @click="startTrack(trackDurationSec)"
            >{{ $t('tagDiagnostics.startTrack') }}</el-button>
            <el-button
              v-else
              size="small"
              :loading="trackBusy"
              data-test="td-track-stop"
              @click="stopTrack"
            >{{ $t('tagDiagnostics.stopTrack') }}</el-button>
          </div>
        </div>
        <p class="tiny muted td-track-hint">{{ $t('tagDiagnostics.trackHint') }}</p>

        <div class="td-section-title">{{ $t('tagDiagnostics.chainTitle') }}</div>
        <div class="td-chain" data-test="td-chain">
          <div
            v-for="(stage, index) in snapshot.stages"
            :key="stage.key"
            class="td-stage"
            :class="`stage-${stage.status}`"
            :data-stage-key="stage.key"
            :data-stage-status="stage.status"
            data-test="td-stage"
          >
            <div class="td-stage-top">
              <span class="td-stage-index">{{ index + 1 }}</span>
              <strong class="td-stage-name">{{ stageLabel(stage.key) }}</strong>
              <el-tag size="small" :type="stageTagType(stage.status)" :class="{ 'tag-quiet': stage.status === 'ok' || stage.status === 'skipped' }" data-test="td-stage-status">
                {{ statusLabel(stage.status) }}
              </el-tag>
            </div>
            <div class="td-stage-summary">{{ stage.summary }}</div>
            <div v-if="stage.detail" class="tiny muted td-stage-detail">{{ stage.detail }}</div>
            <div v-if="stage.ts" class="tiny muted td-stage-time" :title="formatTime(stage.ts)">{{ formatTimeMs(stage.ts) }}</div>
          </div>
        </div>

        <div class="td-section-title">{{ $t('tagDiagnostics.faultTitle') }}</div>
        <div class="td-faults" data-test="td-faults">
          <div class="td-fault-counts">
            <el-tag
              v-for="item in faultChips"
              :key="item.kind"
              size="small"
              :type="item.count > 0 ? item.type : 'info'"
              :class="{ 'tag-quiet': item.count === 0 }"
              :data-test="`td-fault-count-${item.kind}`"
            >
              {{ item.label }} {{ item.count }}
            </el-tag>
          </div>
          <el-alert v-if="snapshot.faults.active.length === 0" :title="$t('tagDiagnostics.faultNone')" type="success" :closable="false" show-icon data-test="td-fault-none" />
          <div v-else class="td-fault-active" data-test="td-fault-active">
            <div v-for="(fault, index) in snapshot.faults.active" :key="`${fault.kind}-${fault.stage}-${index}`" class="td-fault-item" :data-fault-kind="fault.kind">
              <el-tag size="small" type="danger">{{ faultKindLabel(fault.kind) }}</el-tag>
              <span class="td-fault-stage">{{ stageLabel(fault.stage) }}</span>
              <span class="td-fault-message">{{ fault.message }}</span>
              <span v-if="fault.ts" class="tiny muted">{{ formatTimeMs(fault.ts) }}</span>
            </div>
          </div>
        </div>

        <div class="td-section-title">{{ $t('tagDiagnostics.infoTitle') }}</div>
        <el-descriptions :column="3" border size="small" class="td-info" data-test="td-info">
          <el-descriptions-item :label="$t('tagDiagnostics.tagName')" data-test="td-info-name">{{ snapshot.tagName }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.device')" data-test="td-info-device">{{ deviceLabel }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.address')" data-test="td-info-address">{{ addressLabel }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.rawValue')" data-test="td-info-raw">{{ rawLabel }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.dataType')" data-test="td-info-datatype">{{ snapshot.dataType }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.scale')" data-test="td-info-scale">{{ formatNumber(snapshot.scale) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.offset')" data-test="td-info-offset">{{ formatNumber(snapshot.offset) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.value')" data-test="td-info-value">{{ valueLabel }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.unit')" data-test="td-info-unit">{{ snapshot.unit || '—' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.scanPeriod')" data-test="td-info-scan">{{ snapshot.scanPeriodMs != null ? $t('tagDiagnostics.ms', [snapshot.scanPeriodMs]) : '—' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.readDuration')" data-test="td-info-duration">{{ snapshot.lastReadDurationMs != null ? $t('tagDiagnostics.ms', [formatNumber(snapshot.lastReadDurationMs, 2)]) : '—' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.quality')" data-test="td-info-quality">{{ snapshot.quality ? qualityLabel(snapshot.quality) : '—' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.lastUpdate')" data-test="td-info-updated">
            <span :title="formatTime(snapshot.lastUpdateTs)">{{ formatTimeMs(snapshot.lastUpdateTs) }}</span>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.lastArchive')" data-test="td-info-archived">
            <span :title="formatTime(snapshot.lastArchiveTs)">{{ snapshot.lastArchiveTs ? formatTimeMs(snapshot.lastArchiveTs) : $t('tagDiagnostics.notArchivedYet') }}</span>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.webSubscription')" data-test="td-info-websub">
            {{ snapshot.webPush.subscribed ? $t('tagDiagnostics.subscribed', [snapshot.webPush.subscribers]) : $t('tagDiagnostics.notSubscribed') }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.archiveMode')">{{ snapshot.archiveMode }}</el-descriptions-item>
          <el-descriptions-item :label="$t('tagDiagnostics.alarmRules')">{{ snapshot.alarm.enabledRules }} / {{ snapshot.alarm.activeAlarms }}</el-descriptions-item>
          <el-descriptions-item v-if="snapshot.expression" :label="$t('tagDiagnostics.expression')" :span="3">{{ snapshot.expression }}</el-descriptions-item>
        </el-descriptions>

        <div class="td-section-title">{{ $t('tagDiagnostics.samplesTitle') }}</div>
        <p class="tiny muted td-samples-desc">{{ $t('tagDiagnostics.samplesDesc') }}</p>
        <el-table :data="snapshot.samples" size="small" max-height="460" row-key="seq" :empty-text="$t('tagDiagnostics.samplesEmpty')" data-test="td-samples">
          <el-table-column :label="$t('tagDiagnostics.col.seq')" width="70" align="right">
            <template #default="{ row }">{{ row.seq }}</template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.time')" width="130">
            <template #default="{ row }"><span :title="formatTime(row.ts)">{{ formatTimeMs(row.ts) }}</span></template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.raw')" width="110" align="right" show-overflow-tooltip>
            <template #default="{ row }">{{ sampleRaw(row) }}</template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.value')" width="130" align="right" show-overflow-tooltip>
            <template #default="{ row }">{{ sampleValue(row) }}</template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.quality')" width="100">
            <template #default="{ row }"><el-tag size="small" :type="qualityTagType(row.quality)" :class="{ 'tag-quiet': row.quality === 'Good' }">{{ qualityLabel(row.quality) }}</el-tag></template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.duration')" width="90" align="right">
            <template #default="{ row }">{{ row.readDurationMs != null ? $t('tagDiagnostics.ms', [formatNumber(row.readDurationMs, 2)]) : '—' }}</template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.fault')" width="120">
            <template #default="{ row }">
              <el-tag v-if="row.fault !== 'None'" size="small" type="danger" :data-test="`td-sample-fault-${row.fault}`">{{ faultKindLabel(row.fault) }}</el-tag>
              <span v-else class="muted tiny">—</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.archive')" width="140" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag size="small" :type="archiveTagType(row.archiveStatus)" :class="{ 'tag-quiet': row.archiveStatus === 'stored' || row.archiveStatus === 'skipped' }" :data-test="`td-sample-archive-${row.archiveStatus}`">
                {{ archiveLabel(row.archiveStatus) }}
              </el-tag>
              <div v-if="row.archiveTs" class="tiny muted">{{ formatTimeMs(row.archiveTs) }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.push')" width="130" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag size="small" :type="pushTagType(row.pushStatus)" :class="{ 'tag-quiet': row.pushStatus === 'pushed' || row.pushStatus === 'noSubscriber' }" :data-test="`td-sample-push-${row.pushStatus}`">
                {{ pushLabel(row.pushStatus) }}
              </el-tag>
              <div v-if="row.pushSubscribers > 0" class="tiny muted">{{ $t('tagDiagnostics.subscribers', [row.pushSubscribers]) }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('tagDiagnostics.col.error')" min-width="220" show-overflow-tooltip>
            <template #default="{ row }">
              <span v-if="sampleError(row)" class="tiny td-sample-error">{{ sampleError(row) }}</span>
              <span v-else class="muted tiny">—</span>
            </template>
          </el-table-column>
        </el-table>
      </template>

      <div v-else-if="loading" class="td-loading" v-loading="true" data-test="td-loading" />
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Download, Refresh } from '@element-plus/icons-vue'
import PageState from '../components/PageState.vue'
import { tagApi } from '../api'
import { errorMessage } from '../api/http'
import {
  tagDiagnosticsApi,
  type TagDiagnosticsFaultKind,
  type TagDiagnosticsSample,
  type TagDiagnosticsSnapshot
} from '../api/tagDiagnostics'
import type { Tag } from '../types'
import { downloadBlob, formatTime, qualityLabels, qualityType } from '../utils'
import { tr } from '../i18n'
import { usePolling } from '../composables/usePolling'

const route = useRoute()
const router = useRouter()

const tagOptions = ref<Tag[]>([])
const tagLoading = ref(false)
const selectedId = ref<number | null>(null)
const snapshot = ref<TagDiagnosticsSnapshot | null>(null)
const sessionId = ref<string | null>(null)
const loading = ref(false)
const exporting = ref(false)
const trackBusy = ref(false)
const autoRefresh = ref(true)
const closedByUser = ref(false)
const sessionExpired = ref(false)
const error = ref('')
const lastRead = ref(0)
const trackDurationSec = ref(60)
const trackDurations = [30, 60, 300]
let alive = true
let openGeneration = 0
let pollGeneration = 0

const deviceLabel = computed(() => {
  const s = snapshot.value
  if (!s) return '—'
  if (!s.deviceId) return '—'
  return s.protocol ? `${s.deviceName ?? `#${s.deviceId}`} (${s.protocol})` : (s.deviceName ?? `#${s.deviceId}`)
})
const addressLabel = computed(() => {
  const s = snapshot.value
  if (!s) return '—'
  if (s.tagKind !== 'Physical') return s.expression || '—'
  return s.address ?? '—'
})
const rawLabel = computed(() => {
  const s = snapshot.value
  if (!s) return '—'
  if (s.rawValue == null && s.rawText == null) return s.quality ? '—' : tr('tagDiagnostics.noRawYet')
  return s.rawText != null ? s.rawText : formatNumber(s.rawValue)
})
const valueLabel = computed(() => {
  const s = snapshot.value
  if (!s) return '—'
  if (s.value == null && s.text == null) return s.quality ? '—' : tr('tagDiagnostics.noRawYet')
  const raw = s.text != null ? s.text : formatNumber(s.value)
  return s.unit ? `${raw} ${s.unit}` : raw
})
const trackLeftLabel = computed(() => {
  const until = snapshot.value?.session.trackUntilTs
  if (!until) return tr('tagDiagnostics.tracking')
  const left = Math.max(0, Math.ceil((until - Date.now()) / 1000))
  return tr('tagDiagnostics.trackLeft', [left])
})
const faultChips = computed(() => {
  const f = snapshot.value?.faults
  if (!f) return []
  return [
    { kind: 'CommunicationFailure' as const, label: tr('tagDiagnostics.faultKind.CommunicationFailure'), count: f.communicationFailures, type: 'danger' as const },
    { kind: 'ConversionFailure' as const, label: tr('tagDiagnostics.faultKind.ConversionFailure'), count: f.conversionFailures, type: 'danger' as const },
    { kind: 'QualityAnomaly' as const, label: tr('tagDiagnostics.faultKind.QualityAnomaly'), count: f.qualityAnomalies, type: 'warning' as const },
    { kind: 'ArchiveFailure' as const, label: tr('tagDiagnostics.faultKind.ArchiveFailure'), count: f.archiveFailures, type: 'danger' as const },
    { kind: 'PushFailure' as const, label: tr('tagDiagnostics.faultKind.PushFailure'), count: f.pushFailures, type: 'danger' as const }
  ]
})

function kindLabel(kind: string): string {
  if (kind === 'Calculated') return tr('tagDiagnostics.kindCalculated')
  if (kind === 'Derived') return tr('tagDiagnostics.kindDerived')
  return tr('tagDiagnostics.kindPhysical')
}
function qualityLabel(quality: string | null | undefined): string {
  return quality ? ((qualityLabels as Record<string, string>)[quality] ?? quality) : '—'
}
function qualityTagType(quality: string | null | undefined): 'success' | 'warning' | 'danger' | 'info' {
  if (!quality) return 'info'
  return qualityType(quality as keyof typeof qualityLabels) ?? 'success'
}
function stageLabel(key: string): string {
  return tr(`tagDiagnostics.stage.${key}`)
}
function statusLabel(status: string): string {
  return tr(`tagDiagnostics.status.${status}`)
}
function faultKindLabel(kind: TagDiagnosticsFaultKind): string {
  return tr(`tagDiagnostics.faultKind.${kind}`)
}
function archiveLabel(status: string): string {
  return tr(`tagDiagnostics.archiveStatus.${status}`)
}
function pushLabel(status: string): string {
  return tr(`tagDiagnostics.pushStatus.${status}`)
}
function stageTagType(status: string): 'success' | 'warning' | 'danger' | 'info' | undefined {
  if (status === 'ok') return 'success'
  if (status === 'warning') return 'warning'
  if (status === 'error') return 'danger'
  return 'info'
}
function archiveTagType(status: string): 'success' | 'warning' | 'danger' | 'info' | undefined {
  if (status === 'stored') return 'success'
  if (status === 'failed') return 'danger'
  if (status === 'spooled') return 'warning'
  return 'info'
}
function pushTagType(status: string): 'success' | 'warning' | 'danger' | 'info' | undefined {
  if (status === 'pushed') return 'success'
  if (status === 'failed') return 'danger'
  return 'info'
}
function formatNumber(value?: number | null, digits = 6): string {
  if (value == null || !Number.isFinite(value)) return '—'
  if (Number.isInteger(value)) return String(value)
  return String(Number(value.toFixed(digits)))
}
function formatTimeMs(ms?: number | null): string {
  if (!ms) return '—'
  const d = new Date(ms)
  const pad = (n: number, width = 2) => String(n).padStart(width, '0')
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.${pad(d.getMilliseconds(), 3)}`
}
function sampleRaw(row: TagDiagnosticsSample): string {
  if (row.rawText != null) return row.rawText
  return row.rawValue != null ? formatNumber(row.rawValue) : '—'
}
function sampleValue(row: TagDiagnosticsSample): string {
  const s = snapshot.value
  if (row.text != null) return row.text
  const base = formatNumber(row.value)
  return s?.unit ? `${base} ${s.unit}` : base
}
function sampleError(row: TagDiagnosticsSample): string {
  const parts = [row.error, row.archiveError, row.pushError, row.archiveDetail].filter((x): x is string => !!x)
  return Array.from(new Set(parts)).join(' · ')
}

async function loadTags(query = ''): Promise<void> {
  tagLoading.value = true
  try {
    const result = await tagApi.page({ search: query.trim() || undefined, take: 50, skip: 0 })
    tagOptions.value = result.items
  } catch {
    // 下拉加载失败不阻塞诊断主流程
  } finally {
    tagLoading.value = false
  }
}
async function ensureTagOption(tagId: number): Promise<void> {
  if (tagOptions.value.some(x => x.id === tagId)) return
  try {
    const rows = await tagApi.list({ ids: [tagId] })
    if (rows.length && !tagOptions.value.some(x => x.id === tagId)) tagOptions.value = [rows[0], ...tagOptions.value]
  } catch {
    // 忽略：选择框仍会显示编号
  }
}
function searchTags(query: string): void {
  void loadTags(query)
}

async function closeWatchOnly(): Promise<void> {
  const tagId = selectedId.value
  const sid = sessionId.value
  if (!tagId || !sid) return
  try {
    await tagDiagnosticsApi.close(tagId, sid)
  } catch {
    // 关闭失败时服务端会在 TTL 到期后自动释放
  }
}

async function openForTag(tagId: number, autoTrackSeconds?: number): Promise<void> {
  const current = ++openGeneration
  await closeWatchOnly()
  if (selectedId.value !== tagId) selectedId.value = tagId
  sessionId.value = null
  snapshot.value = null
  closedByUser.value = false
  sessionExpired.value = false
  error.value = ''
  loading.value = true
  try {
    const result = await tagDiagnosticsApi.open(tagId)
    if (!alive || current !== openGeneration || selectedId.value !== tagId) {
      if (result.session.watchSessionId) void tagDiagnosticsApi.close(tagId, result.session.watchSessionId).catch(() => {})
      return
    }
    snapshot.value = result
    sessionId.value = result.session.watchSessionId
    lastRead.value = Date.now()
    if (autoTrackSeconds != null && autoTrackSeconds >= 5) await startTrack(autoTrackSeconds, current)
  } catch (e) {
    if (alive && current === openGeneration) error.value = tr('tagDiagnostics.openFailed', [errorMessage(e, tr('tagDiagnostics.openFailedGeneric'))])
  } finally {
    if (alive && current === openGeneration) loading.value = false
  }
}

async function poll(): Promise<void> {
  const tagId = selectedId.value
  const sid = sessionId.value
  if (!alive || !tagId || !sid || closedByUser.value) return
  const current = ++pollGeneration
  try {
    const result = await tagDiagnosticsApi.snapshot(tagId, sid)
    if (!alive || current !== pollGeneration || tagId !== selectedId.value) return
    snapshot.value = result
    lastRead.value = Date.now()
    error.value = ''
    if (!result.session.watching) {
      sessionExpired.value = true
      sessionId.value = null
    }
  } catch (e) {
    if (alive && current === pollGeneration) error.value = tr('tagDiagnostics.snapshotFailed', [errorMessage(e, tr('tagDiagnostics.snapshotFailedGeneric'))])
  }
}

async function refreshNow(): Promise<void> {
  if (!selectedId.value) return
  if (!sessionId.value && !closedByUser.value) {
    await openForTag(selectedId.value)
    return
  }
  if (closedByUser.value || sessionExpired.value) return
  await poll()
}

async function startTrack(durationSec: number, expectedGeneration?: number): Promise<void> {
  const tagId = selectedId.value
  if (!tagId || trackBusy.value) return
  trackBusy.value = true
  try {
    const result = await tagDiagnosticsApi.track(tagId, durationSec)
    if (!alive || (expectedGeneration != null && expectedGeneration !== openGeneration) || tagId !== selectedId.value) return
    snapshot.value = result
    if (result.session.watching && !sessionId.value) {
      // 跟踪响应不带查看租约 id；重开查看会话以继续滑动刷新。
      const opened = await tagDiagnosticsApi.open(tagId)
      if (alive && tagId === selectedId.value) {
        snapshot.value = opened
        sessionId.value = opened.session.watchSessionId
      }
    }
    ElMessage.success(tr('tagDiagnostics.trackStarted', [durationSec]))
  } catch (e) {
    if (alive) ElMessage.error(tr('tagDiagnostics.trackFailed', [errorMessage(e, tr('tagDiagnostics.trackFailedGeneric'))]))
  } finally {
    trackBusy.value = false
  }
}

async function stopTrack(): Promise<void> {
  const tagId = selectedId.value
  if (!tagId || trackBusy.value) return
  trackBusy.value = true
  try {
    const result = await tagDiagnosticsApi.untrack(tagId)
    if (alive && tagId === selectedId.value) {
      snapshot.value = result
      ElMessage.success(tr('tagDiagnostics.trackStopped'))
    }
  } catch (e) {
    if (alive) ElMessage.error(tr('tagDiagnostics.trackFailed', [errorMessage(e, tr('tagDiagnostics.trackFailedGeneric'))]))
  } finally {
    trackBusy.value = false
  }
}

async function closeDiagnostics(): Promise<void> {
  const tagId = selectedId.value
  if (!tagId) return
  const sid = sessionId.value
  const wasTracking = !!snapshot.value?.session.tracking
  sessionId.value = null
  try {
    await tagDiagnosticsApi.close(tagId, sid)
    if (wasTracking) await tagDiagnosticsApi.untrack(tagId)
    closedByUser.value = true
    sessionExpired.value = false
    if (alive && tagId === selectedId.value) {
      try {
        snapshot.value = await tagDiagnosticsApi.snapshot(tagId)
        lastRead.value = Date.now()
      } catch {
        if (snapshot.value) snapshot.value = { ...snapshot.value, session: { ...snapshot.value.session, active: false, recording: false, watching: false, tracking: false, watchSessionId: null, watcherCount: 0 } }
      }
    }
  } catch (e) {
    if (alive) ElMessage.error(tr('tagDiagnostics.closeFailed', [errorMessage(e, tr('tagDiagnostics.closeFailedGeneric'))]))
  }
}

async function reopen(): Promise<void> {
  if (!selectedId.value) return
  await openForTag(selectedId.value)
}

async function exportRecord(): Promise<void> {
  const tagId = selectedId.value
  if (!tagId || exporting.value) return
  exporting.value = true
  try {
    const blob = await tagDiagnosticsApi.export(tagId)
    downloadBlob(blob, `tag-diagnostics-${tagId}-${Date.now()}.json`)
    ElMessage.success(tr('tagDiagnostics.exportDone'))
  } catch (e) {
    ElMessage.error(tr('tagDiagnostics.exportFailed', [errorMessage(e, tr('tagDiagnostics.exportFailedGeneric'))]))
  } finally {
    exporting.value = false
  }
}

function onSelectChange(value: number | string | null | undefined): void {
  const id = typeof value === 'number' ? value : Number(value)
  if (!Number.isFinite(id) || id <= 0) {
    void closeWatchOnly()
    selectedId.value = null
    sessionId.value = null
    snapshot.value = null
    void router.replace({ path: route.path, query: {} })
    return
  }
  const query: Record<string, string> = { tagId: String(id) }
  void router.replace({ path: route.path, query })
  void openForTag(id)
}

function applyRoute(): void {
  const raw = Number(route.query.tagId)
  const id = Number.isFinite(raw) && raw > 0 ? raw : null
  const autoTrackRaw = Number(route.query.track)
  const autoTrack = Number.isFinite(autoTrackRaw) && autoTrackRaw >= 5 ? autoTrackRaw : undefined
  if (id == null) {
    selectedId.value = null
    snapshot.value = null
    sessionId.value = null
    return
  }
  void ensureTagOption(id)
  void openForTag(id, autoTrack)
}

usePolling(() => poll(), 1000, {
  enabled: () => alive && autoRefresh.value && !!selectedId.value && !!sessionId.value && !closedByUser.value && !sessionExpired.value
})

watch(() => route.query.tagId, (next, prev) => {
  if (String(next ?? '') === String(prev ?? '')) return
  applyRoute()
})

onMounted(() => {
  void loadTags()
  applyRoute()
})
onBeforeUnmount(() => {
  alive = false
  openGeneration++
  pollGeneration++
  const tagId = selectedId.value
  const sid = sessionId.value
  if (tagId && sid) {
    // 离开页面只释放查看租约；用户显式开启的临时跟踪保留到到期或被停止。
    void tagDiagnosticsApi.close(tagId, sid).catch(() => {})
  }
})
</script>

<style scoped>
.td-head { display: flex; justify-content: space-between; align-items: flex-start; gap: 12px; margin: 10px 0 6px; flex-wrap: wrap; }
.td-title h3 { margin: 0 0 4px; font-size: 16px; }
.td-head-tags { display: flex; flex-wrap: wrap; gap: 6px; justify-content: flex-end; align-items: center; }
.td-session { display: flex; justify-content: space-between; align-items: center; gap: 10px; flex-wrap: wrap; padding: 8px 10px; border: 1px solid var(--el-border-color-lighter); border-radius: 6px; background: var(--el-fill-color-lighter); }
.td-session-info { display: flex; flex-wrap: wrap; gap: 2px; color: var(--el-text-color-regular); }
.td-session-actions { display: flex; gap: 8px; align-items: center; }
.td-track-hint { margin: 4px 0 0; }
.td-section-title { margin: 16px 0 6px; font-weight: 600; font-size: 13px; }
.td-chain { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 8px; }
.td-stage { border: 1px solid var(--el-border-color-light); border-left: 3px solid var(--el-color-info); border-radius: 6px; padding: 8px 10px; min-height: 108px; background: var(--el-bg-color); display: flex; flex-direction: column; gap: 4px; }
.td-stage.stage-ok { border-left-color: var(--el-color-success); }
.td-stage.stage-warning { border-left-color: var(--el-color-warning); }
.td-stage.stage-error { border-left-color: var(--el-color-danger); background: var(--el-color-danger-light-9); }
.td-stage.stage-skipped { border-left-color: var(--el-border-color-dark); opacity: 0.82; }
.td-stage.stage-waiting { border-left-color: var(--el-color-primary-light-5); }
.td-stage-top { display: flex; align-items: center; gap: 5px; }
.td-stage-index { flex: none; width: 18px; height: 18px; border-radius: 50%; background: var(--el-fill-color-dark); color: var(--el-text-color-regular); font-size: 11px; display: inline-flex; align-items: center; justify-content: center; }
.td-stage-name { font-size: 12px; flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.td-stage-summary { font-size: 13px; font-weight: 500; }
.td-stage-detail { overflow-wrap: anywhere; line-height: 1.45; }
.td-stage-time { margin-top: auto; }
.td-faults { display: flex; flex-direction: column; gap: 8px; }
.td-fault-counts { display: flex; flex-wrap: wrap; gap: 6px; }
.td-fault-item { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; padding: 5px 8px; border: 1px solid var(--el-color-danger-light-5); background: var(--el-color-danger-light-9); border-radius: 4px; margin-bottom: 4px; }
.td-fault-stage { font-weight: 600; font-size: 12px; }
.td-fault-message { font-size: 12px; overflow-wrap: anywhere; }
.td-info { margin-bottom: 4px; }
.td-samples-desc { margin: 0 0 6px; }
.td-sample-error { color: var(--el-color-danger); }
.td-loading { min-height: 160px; }
</style>