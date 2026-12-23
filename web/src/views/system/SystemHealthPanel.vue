<template>
  <div data-test="system-health-panel">
    <div class="toolbar">
      <el-button :icon="Refresh" :loading="healthLoading" @click="loadHealth()">{{ $t('systemView.refresh') }}</el-button>
      <span class="muted">{{ $t('systemView.autoRefreshEvery10S') }}</span>
    </div>
    <!-- 失败就地提示并保留上次数据。手动刷新额外弹一次；后台轮询不再连弹 toast。 -->
    <el-alert v-if="healthError" :title="healthError" type="warning" :closable="false" show-icon style="margin-bottom: 12px" data-test="health-error" />
    <template v-if="health">
      <div class="card-grid">
        <div class="stat-card">
          <div class="label">{{ $t('systemView.runState') }}</div>
          <div class="value" :class="{ bad: health.status !== 'ok' }">
            {{ health.status === 'ok' ? $t('systemView.normal') : $t('systemView.someDevicesOffline') }}
          </div>
          <div class="sub">{{ health.environment }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('systemView.runningTime') }}</div>
          <div class="value">{{ uptimeText }}</div>
          <div class="sub">{{ $t('systemView.started', [formatTime(serverStartTs)]) }} · {{ $t('systemView.hostUptime', [hostUptimeText]) }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('systemView.onlineDevices') }}</div>
          <div class="value">{{ health.onlineDevices }} / {{ health.totalDevices }}</div>
          <div class="sub">{{ $t('systemView.collectedTags', [health.configuredTags]) }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('systemView.dataBusBacklog') }}</div>
          <div class="value">{{ health.busBacklog }}</div>
          <div class="sub" data-test="health-bus-sub">
            {{ $t('designReview.busBacklogSub') }}<span v-if="health.busDropped" class="bus-dropped">{{ $t('designReview.busDropped', [health.busDropped]) }}</span>
            <span v-if="health.busHistoryRejected" class="bus-dropped">{{ $t('designReview.busHistoryRejected', [health.busHistoryRejected]) }}</span>
            <span v-if="health.busHistoryGapRejected" class="bus-dropped">{{ $t('designReview.busHistoryGapRejected', [health.busHistoryGapRejected]) }}</span>
          </div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('systemView.diskSpace') }}</div>
          <!-- 服务端读不到盘时容量与剩余都给 0：总容量为 0 只能是没读到，不能显示成「剩余 0 GB」 -->
          <div class="value" data-test="health-disk-free">{{ health.disk?.totalGb ? health.disk.freeGb.toFixed(1) + ' GB' : $t('designReview.diskUnknown') }}</div>
          <div class="sub">{{ health.disk?.totalGb ? $t('systemView.totalGb', [health.disk.totalGb.toFixed(1), health.disk.root]) : health.disk?.root ?? '--' }}</div>
        </div>
        <div class="stat-card">
          <div class="label">{{ $t('systemView.historicalData') }}</div>
          <div class="value">{{ health.storage ? formatBytes(health.storage.historyBytes) : '--' }}</div>
          <div class="sub">{{ health.storage ? $t('systemView.configStore', [formatBytes(health.storage.configDbBytes)]) : '--' }}</div>
        </div>
        <div class="stat-card" data-test="health-notifications">
          <div class="label">{{ $t('systemView.notifications') }}</div>
          <div class="value" :class="{ bad: notificationAlert }">{{ health.alarmNotifications?.sent ?? health.alarmWebhook?.sent ?? 0 }}</div>
          <div class="sub">
            {{ $t('systemView.notificationCounts', [health.alarmNotifications?.failed ?? 0, health.alarmNotifications?.pending ?? 0, health.alarmNotifications?.finalFailed ?? 0, health.alarmNotifications?.dropped ?? 0]) }}
            <router-link class="notif-link" to="/config/notifications?tab=failed">{{ $t('systemView.notificationFailedLink') }}</router-link>
          </div>
          <div v-if="health.alarmWebhook" class="sub">
            {{ $t('systemView.webhookCounts', [health.alarmWebhook.enabled ? $t('systemView.webhookOn') : $t('systemView.webhookOff'), health.alarmWebhook.sent, health.alarmWebhook.failed, health.alarmWebhook.suppressed, health.alarmWebhook.dropped]) }}
          </div>
          <div v-if="health.alarmNotifications?.lastError || health.alarmWebhook?.lastError" class="sub bad">{{ health.alarmNotifications?.lastError || health.alarmWebhook?.lastError }}</div>
        </div>
      </div>

      <section v-if="health.historyCapacity" class="history-capacity" data-test="history-capacity">
        <div class="toolbar">
          <h3>{{ $t('systemView.historyCapacity') }}</h3>
          <el-tag :class="{ 'tag-quiet': health.historyCapacity.scanComplete }" :type="health.historyCapacity.scanComplete ? undefined : 'warning'" size="small">{{ $t(health.historyCapacity.scanComplete ? 'systemView.capacityComplete' : 'systemView.capacityPartial') }}</el-tag>
          <span class="muted tiny">{{ formatTime(Date.parse(health.historyCapacity.checkedAt)) }}</span>
        </div>
        <dl class="capacity-grid">
          <div><dt>{{ $t('systemView.capacityTotal') }}</dt><dd>{{ formatBytes(health.historyCapacity.totalBytes) }}</dd></div>
          <div><dt>{{ $t('systemView.historyDiskFree') }}</dt><dd>{{ health.historyCapacity.disk.freeBytes === null ? $t('systemView.capacityUnknown') : formatBytes(health.historyCapacity.disk.freeBytes) }} <small>{{ health.historyCapacity.disk.root }}</small></dd></div>
          <div><dt>{{ $t('systemView.capacityRaw') }}</dt><dd>{{ formatBytes(health.historyCapacity.rawBytes) }} <small>{{ $t('systemView.capacityFiles', [health.historyCapacity.rawFiles]) }}</small></dd></div>
          <div><dt>{{ $t('systemView.capacityAggregates') }}</dt><dd>{{ formatBytes(health.historyCapacity.aggregateBytes) }} <small>{{ $t('systemView.capacityFiles', [health.historyCapacity.aggregateFiles]) }}</small></dd></div>
          <div><dt>{{ $t('systemView.capacityJournals') }}</dt><dd>{{ formatBytes(health.historyCapacity.journalBytes) }}</dd></div>
          <div><dt>{{ $t('systemView.capacitySpool') }}</dt><dd>{{ formatBytes(health.historyCapacity.spoolBytes) }}</dd></div>
          <div><dt>{{ $t('systemView.capacityOther') }}</dt><dd>{{ formatBytes(health.historyCapacity.otherBytes) }}</dd></div>
          <div><dt>{{ $t('systemView.capacityGrowth') }}</dt><dd>{{ health.historyCapacity.growthBytesPerDay === null ? $t('systemView.capacityUnknown') : $t('systemView.capacityPerDay', [formatBytes(health.historyCapacity.growthBytesPerDay)]) }}</dd></div>
          <div><dt>{{ $t('systemView.capacityForecast') }}</dt><dd>{{ health.historyCapacity.daysUntilDiskWarn === null ? $t('systemView.capacityUnknown') : $t('systemView.capacityDays', [health.historyCapacity.daysUntilDiskWarn.toFixed(1)]) }}</dd></div>
          <div><dt>{{ $t('systemView.retentionRaw') }}</dt><dd>{{ $t('systemView.capacityMonths', [health.historyCapacity.rawRetentionMonths]) }}</dd></div>
          <div><dt>{{ $t('systemView.retentionFiveMinute') }}</dt><dd>{{ $t('systemView.capacityDays', [health.historyCapacity.fiveMinuteRetentionDays]) }}</dd></div>
          <div><dt>{{ $t('systemView.retentionHour') }}</dt><dd>{{ health.historyCapacity.hourRetentionDays ? $t('systemView.capacityDays', [health.historyCapacity.hourRetentionDays]) : $t('systemView.capacityForever') }}</dd></div>
          <template v-if="health.historyQueries">
            <div><dt>{{ $t('systemView.historyQueryActive') }}</dt><dd>{{ health.historyQueries.active }} / {{ health.historyQueries.maxConcurrent }}</dd></div>
            <div><dt>{{ $t('systemView.historyQueryTimeout') }}</dt><dd>{{ $t('systemView.capacitySeconds', [health.historyQueries.timeoutSeconds]) }}</dd></div>
            <div><dt>{{ $t('systemView.historyReadLimit') }}</dt><dd>{{ health.historyQueries.maxReadPoints.toLocaleString() }}</dd></div>
            <div><dt>{{ $t('systemView.historyAnalysisLimit') }}</dt><dd>{{ health.historyQueries.analysisMaxPoints.toLocaleString() }}</dd></div>
            <div><dt>{{ $t('systemView.historyQueryRejected') }}</dt><dd>{{ health.historyQueries.rejected }} / {{ health.historyQueries.timedOut }} / {{ health.historyQueries.readLimited }}</dd></div>
          </template>
        </dl>

        <div v-if="health.spaceReclaim" class="subpanel" data-test="space-reclaim">
          <h4>{{ $t('systemView.spaceReclaim') }}</h4>
          <p class="muted">{{ $t('systemView.spaceReclaimHint') }}</p>
          <el-table :data="health.spaceReclaim.targets" size="small">
            <el-table-column prop="id" :label="$t('systemView.spaceReclaimTarget')" min-width="120" />
            <el-table-column prop="autoVacuumMode" :label="$t('systemView.spaceReclaimMode')" width="140" />
            <el-table-column prop="freelistPages" :label="$t('systemView.spaceReclaimFreelist')" width="120" />
            <el-table-column :label="$t('systemView.spaceReclaimFile')" min-width="140">
              <template #default="{ row }">{{ (row.fileBytes / 1048576).toFixed(1) }} MB</template>
            </el-table-column>
          </el-table>
          <p v-if="health.spaceReclaim.lastRuns.length" class="muted">
            {{ $t('systemView.spaceReclaimLast', [health.spaceReclaim.lastRuns[0].action, health.spaceReclaim.lastRuns[0].ok ? $t('systemView.spaceReclaimOk') : (health.spaceReclaim.lastRuns[0].reason || $t('systemView.spaceReclaimFail')), health.spaceReclaim.lastRuns[0].ts]) }}
          </p>
        </div>

        <div v-if="canSystem" class="subpanel" data-test="aggregate-rebuild">
          <h4>{{ $t('historyAggregates.title') }}</h4>
          <p class="muted">{{ $t('historyAggregates.hint') }}</p>
          <div class="toolbar">
            <el-date-picker v-model="rebuildRange" type="datetimerange" :start-placeholder="$t('historyAggregates.from')" :end-placeholder="$t('historyAggregates.to')" :aria-label="$t('common.timeRange')" />
            <el-button type="primary" :loading="rebuilding" data-test="aggregate-rebuild-run" @click="rebuildAggregates">{{ $t('historyAggregates.run') }}</el-button>
          </div>
          <p v-if="rebuildResult" class="muted" data-test="aggregate-rebuild-result">{{ rebuildResult }}</p>
          <el-alert v-if="rebuildError" :title="rebuildError" type="error" :closable="false" show-icon />
        </div>

        <div v-if="health.historyLoss" class="subpanel" data-test="history-loss">
          <h4>{{ $t('systemView.historyLoss') }}</h4>
          <p class="muted">{{ $t('systemView.historyLossHint') }}</p>
          <p class="muted">{{ health.historyLoss.persistent ? $t('systemView.historyLossPersistent') : $t('systemView.historyLossMemory') }} · {{ $t('systemView.historyLossWindows') }} {{ health.historyLoss.windows }}</p>
          <p class="muted" data-test="history-loss-totals">{{ $t('systemView.historyLossActual', [health.historyLoss.actualLostSamples ?? 0, health.historyLoss.diagnosticEvents ?? 0]) }}</p>
          <p class="muted" data-test="history-loss-details">{{ $t('systemView.historyLossDetails', [health.historyLoss.estimatedRangeWindows ?? 0, health.historyLoss.recoveryPendingWindows ?? 0, health.historyLoss.recoveryCompletedWindows ?? 0]) }}</p>
          <p class="muted">{{ health.historyLoss.note }}</p>
        </div>

        <div v-if="takeoverReview" class="subpanel" data-test="takeover-review">
          <h4>{{ $t('systemView.takeoverReview') }}</h4>
          <p class="muted">{{ $t('systemView.takeoverReviewHint') }}</p>
          <p class="muted">{{ $t('systemView.takeoverReviewCounts', [takeoverReview.unknownCommands, takeoverReview.interruptedSequences, takeoverReview.interruptedRecipes]) }}</p>
          <p v-if="(takeoverReview.verifiedCommands ?? 0) > 0" class="muted" data-test="takeover-review-verified">{{ $t('systemView.takeoverReviewVerified', [takeoverReview.verifiedCommands ?? 0]) }}</p>
          <p v-if="(takeoverReview.lossWindows ?? 0) > 0 || takeoverReview.unreplayedSpool" class="muted" data-test="takeover-review-history">{{ $t('systemView.takeoverReviewHistory', [takeoverReview.unreplayedSpool?.approxCount ?? 0, takeoverReview.lossWindows ?? 0]) }}</p>
          <el-table :data="takeoverReview.items" size="small">
            <el-table-column :label="$t('systemView.takeoverReviewKind')" width="110">
              <template #default="{ row }">{{ takeoverKindLabel(row.kind) }}</template>
            </el-table-column>
            <el-table-column prop="name" :label="$t('systemView.takeoverReviewName')" min-width="160" show-overflow-tooltip />
            <el-table-column prop="message" :label="$t('systemView.takeoverReviewMessage')" min-width="240" show-overflow-tooltip />
            <el-table-column :label="$t('systemView.takeoverReviewAction')" width="110">
              <template #default="{ row }">
                <el-button v-if="row.kind === 'command'" size="small" :loading="verifyingCommand === row.id" :disabled="!!verifyingCommand && verifyingCommand !== row.id" data-test="takeover-verify-command" @click="verifyUnknownCommand(row)">{{ $t('systemView.takeoverReviewVerify') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
        </div>
      </section>
      <el-alert
        v-for="warning in health.warnings ?? []"
        :key="warning.code"
        :title="healthWarningSummary(warning)"
        :description="healthWarningSummary(warning) === warning.message ? undefined : warning.message"
        type="warning"
        :closable="false"
        show-icon
        class="capacity-warning"
        data-test="system-health-warning"
      />

      <el-table :data="health.devices" border stripe style="margin-top: 16px">
        <el-table-column prop="name" :label="$t('systemView.device')" min-width="160" show-overflow-tooltip />
        <el-table-column :label="$t('systemView.status')" width="110" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag :class="{ 'tag-quiet': row.online }" :type="row.online ? undefined : 'danger'" effect="plain">{{ row.online ? $t('systemView.online') : $t('systemView.offline') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('systemView.lastPoll')" width="180" show-overflow-tooltip>
          <template #default="{ row }">{{ formatTime(row.lastPollTs) }}</template>
        </el-table-column>
        <el-table-column :label="$t('systemView.collectionPeriod')" width="120" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ row.lastCycleMs ? `${row.lastCycleMs} ms` : '-' }}</template>
        </el-table-column>
        <el-table-column prop="tagCount" :label="$t('systemView.tags')" width="100" align="right" show-overflow-tooltip />
        <el-table-column prop="reconnectAttempts" :label="$t('systemView.reconnects')" width="110" align="right" show-overflow-tooltip />
        <el-table-column prop="commFailures" :label="$t('systemView.communicationFailed')" width="110" align="right" show-overflow-tooltip />
        <el-table-column prop="error" :label="$t('systemView.lastError')" min-width="220" show-overflow-tooltip>
          <template #default="{ row }">{{ row.error ?? '-' }}</template>
        </el-table-column>
      </el-table>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import { healthApi } from '../../api'
import { opsApi } from '../../api/ops'
import { errorMessage } from '../../api/http'
import { useAuthStore } from '../../stores/auth'
import type { Health } from '../../types'
import { formatBytes, formatTime, healthWarningSummary } from '../../utils'
import { canGlobal } from '../../access/policies'
import { usePolling } from '../../composables/usePolling'
import { tr } from '../../i18n'

const auth = useAuthStore()
const canSystem = computed(() => canGlobal(auth.user, 'System'))

const health = ref<Health | null>(null)
const healthLoading = ref(false)
const healthError = ref('')
const notificationAlert = computed(() => ((health.value?.alarmNotifications?.failed ?? 0) + (health.value?.alarmNotifications?.finalFailed ?? 0) + (health.value?.alarmWebhook?.failed ?? 0)) > 0)
let healthRefreshing = false

const takeoverReview = computed(() => {
  const review = health.value?.takeoverReview
  if (!review) return null
  const spool = review.unreplayedSpool
  const spoolPending = !!spool && ((spool.approxCount ?? 0) > 0 || (spool.bytes ?? 0) > 0)
  const visible = review.unknownCommands + review.interruptedSequences + review.interruptedRecipes > 0
    || spoolPending
    || (review.lossWindows ?? 0) > 0
  return visible ? review : null
})

function takeoverKindLabel(kind: string): string {
  if (kind === 'command') return tr('systemView.takeoverReviewKind_command')
  if (kind === 'sequence') return tr('systemView.takeoverReviewKind_sequence')
  if (kind === 'recipe') return tr('systemView.takeoverReviewKind_recipe')
  if (kind === 'batch') return tr('systemView.takeoverReviewKind_batch')
  if (kind === 'history-spool') return tr('systemView.takeoverReviewKind_historySpool')
  if (kind === 'history-loss') return tr('systemView.takeoverReviewKind_historyLoss')
  return kind
}

const verifyingCommand = ref('')
async function verifyUnknownCommand(row: { id: string; name: string; kind: string }): Promise<void> {
  if (verifyingCommand.value) return
  let result = 'executed'
  try {
    await ElMessageBox.confirm(tr('systemView.takeoverVerifyOutcomePrompt', [row.name]), tr('systemView.takeoverReviewVerify'), {
      type: 'warning',
      confirmButtonText: tr('systemView.takeoverVerifyExecuted'),
      cancelButtonText: tr('systemView.takeoverVerifyNotExecuted'),
      distinguishCancelAndClose: true
    })
  } catch (action) {
    if (action === 'cancel') result = 'not_executed'
    else return
  }
  let note: string
  try {
    const { value } = await ElMessageBox.prompt(tr('systemView.takeoverVerifyNotePrompt'), tr('systemView.takeoverReviewVerify'), {
      inputValidator: (v: string) => (!!v && v.trim().length > 0 && v.trim().length <= 500) || tr('systemView.takeoverVerifyNoteRequired'),
      confirmButtonText: tr('systemView.ok'),
      cancelButtonText: tr('systemView.cancel')
    })
    note = value.trim()
  } catch { return }
  verifyingCommand.value = row.id
  try {
    await opsApi.verifyUnknownCommand(row.id, result, note)
    ElMessage.success(tr('systemView.takeoverVerifySaved'))
    await loadHealth()
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('systemView.takeoverVerifyFailed')))
  } finally { verifyingCommand.value = '' }
}

const rebuildRange = ref<[Date, Date]>([new Date(Date.now() - 30 * 24 * 3600_000), new Date()])
const rebuilding = ref(false)
const rebuildResult = ref('')
const rebuildError = ref('')
async function rebuildAggregates(): Promise<void> {
  const from = rebuildRange.value?.[0]?.getTime()
  const to = rebuildRange.value?.[1]?.getTime()
  if (!from || !to) {
    rebuildError.value = tr('historyAggregates.range')
    return
  }
  try {
    await ElMessageBox.confirm(tr('historyAggregates.confirm'), tr('historyAggregates.title'), { type: 'warning' })
  } catch {
    return
  }
  rebuilding.value = true
  rebuildError.value = ''
  rebuildResult.value = ''
  try {
    const result = await opsApi.rebuildAggregates(from, to)
    rebuildResult.value = tr('historyAggregates.done', [result.fiveMinuteWindows, result.hourWindows])
    ElMessage.success(rebuildResult.value)
  } catch (e) {
    const data = (e as { response?: { status?: number; data?: { code?: string } } }).response
    rebuildError.value = data?.status === 409 && data.data?.code === 'aggregation.rebuild.standby'
      ? tr('historyAggregates.standby')
      : errorMessage(e, tr('historyAggregates.failed'))
  } finally {
    rebuilding.value = false
  }
}

const durationText = (total: number): string => {
  const days = Math.floor(total / 86400)
  const hours = Math.floor((total % 86400) / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const seconds = total % 60
  if (days > 0) return tr('systemView.dH', [days, hours])
  if (hours > 0) return tr('systemView.hMin', [hours, minutes])
  return tr('systemView.minS', [minutes, seconds])
}
// uptimeSeconds 是进程运行时长（服务重启归零），hostUptimeSeconds 是主机开机时长（机器重启归零）。
// 两者并列才能区分「服务刚重启」和「整机刚重启」。
const uptimeText = computed(() => durationText(Math.floor(health.value?.uptimeSeconds ?? 0)))
const hostUptimeText = computed(() => durationText(Math.floor(health.value?.hostUptimeSeconds ?? 0)))

const serverStartTs = computed(() => {
  if (!health.value) return null
  return Date.now() - health.value.uptimeSeconds * 1000
})

async function loadHealth(background = false): Promise<void> {
  if (background && healthRefreshing) return
  healthRefreshing = true
  if (!background) healthLoading.value = true
  try {
    health.value = await healthApi.get()
    healthError.value = ''
  } catch (error) {
    const message = errorMessage(error, tr('systemView.failedGetSystemStatus'))
    healthError.value = message
    if (!background) ElMessage.error(message)
  } finally {
    healthRefreshing = false
    if (!background) healthLoading.value = false
  }
}

// 系统健康 10s 兜底轮询：面板独立加载后只在此面板挂载期间轮询，离开系统页即停止。
usePolling(() => loadHealth(true), 10_000, { enabled: () => canSystem.value })

onMounted(async () => {
  await loadHealth()
  if (!health.value?.warnings?.length) return
  await nextTick()
  document.querySelector('[data-test="system-health-warning"]')?.scrollIntoView({ block: 'center' })
})
</script>

<style scoped>
.history-capacity { margin-top: 24px; }
.history-capacity h3 { margin: 0; font-size: 16px; }
.capacity-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 0 24px; margin: 0; }
.capacity-grid > div { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 8px 16px; padding: 10px 0; border-bottom: 1px solid var(--el-border-color-lighter); }
.capacity-grid dt { color: var(--el-text-color-secondary); }
.capacity-grid dd { margin: 0; overflow-wrap: anywhere; }
.capacity-grid small { color: var(--el-text-color-secondary); margin-left: 8px; }
.capacity-warning { margin-top: 12px; }
.bus-dropped { color: var(--el-color-danger); margin-left: 6px; }
.notif-link { margin-left: 8px; }
@media (max-width: 680px) { .capacity-grid { grid-template-columns: minmax(0, 1fr); } }
</style>