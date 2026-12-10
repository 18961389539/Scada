<template>
  <div class="page">
    <div class="panel">
      <el-tabs v-model="activeTab" class="system-tabs">
        <el-tab-pane v-if="canUsers" :label="$t('systemView.userManagement')" name="users">
          <div class="toolbar">
            <el-button type="primary" :icon="Plus" @click="openCreate">{{ $t('systemView.newUser') }}</el-button>
            <span class="spacer" />
            <el-button :icon="Refresh" @click="loadUsers">{{ $t('systemView.refresh') }}</el-button>
          </div>
          <el-alert v-if="usersError" :title="usersError" type="error" :closable="false" show-icon data-test="users-error" style="margin-bottom: 12px" />
          <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="users-action-error" style="margin-bottom: 12px" />
          <el-table :data="users" v-loading="usersLoading" border stripe :empty-text="usersError || undefined">
            <el-table-column prop="id" label="ID" width="70" show-overflow-tooltip />
            <el-table-column prop="userName" :label="$t('systemView.userName')" min-width="140" show-overflow-tooltip />
            <el-table-column prop="displayName" :label="$t('systemView.displayName')" min-width="140" show-overflow-tooltip />
            <el-table-column :label="$t('systemView.roles')" width="110" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag class="tag-quiet" :type="undefined">
                  {{ roleLabels[row.role as Role] ?? row.role }}
                </el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('systemView.status')" width="100" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'">{{ row.enabled ? $t('systemView.enable') : $t('systemView.disable') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('systemView.actions')" width="340" fixed="right">
              <template #default="{ row }">
                <el-button link type="primary" @click="openEdit(row)">{{ $t('systemView.edit') }}</el-button>
                <el-button link data-test="user-assign" @click="openAssign(row)">{{ $t('systemView.areaGrants') }}</el-button>
                <el-button link @click="openPassword(row)">{{ $t('systemView.resetPassword') }}</el-button>
                <el-button link type="danger" :disabled="row.id === auth.user?.id" @click="removeUser(row)">
                  {{ $t('systemView.delete') }}
                </el-button>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane v-if="canSystem" :label="$t('systemView.operationLog')" name="logs">
          <div class="toolbar">
            <el-date-picker
              v-model="logRange"
              type="datetimerange"
              :start-placeholder="$t('systemView.startTime')"
              :end-placeholder="$t('systemView.endTime')"
              :aria-label="$t('common.timeRange')"
              style="width: 360px"
            />
            <span v-if="!logRange" class="tiny muted" data-test="log-default-range">{{ $t('designReview.logDefaultRange') }}</span>
            <el-input
              v-model="logKeyword"
              :placeholder="$t('systemView.userActionResult')"
              clearable
              style="width: 220px"
              @keyup.enter="searchLogs"
            />
            <el-button type="primary" :icon="Search" @click="searchLogs">{{ $t('systemView.query') }}</el-button>
            <span class="spacer" />
            <el-button :icon="Refresh" @click="loadLogs">{{ $t('systemView.refresh') }}</el-button>
          </div>
          <el-alert v-if="logsError" :title="logsError" type="error" :closable="false" show-icon data-test="logs-error" style="margin-bottom: 12px" />
          <el-table :data="logs" v-loading="logsLoading" border stripe :empty-text="logsError || undefined">
            <el-table-column :label="$t('systemView.time')" width="180" show-overflow-tooltip>
              <template #default="{ row }">{{ formatTime(row.ts) }}</template>
            </el-table-column>
            <el-table-column prop="userName" :label="$t('systemView.operator')" width="130" show-overflow-tooltip />
            <el-table-column prop="action" :label="$t('systemView.action')" min-width="160" show-overflow-tooltip />
            <el-table-column prop="tagId" :label="$t('systemView.tags2')" width="90" show-overflow-tooltip>
              <template #default="{ row }">{{ row.tagId ?? '-' }}</template>
            </el-table-column>
            <el-table-column prop="oldValue" :label="$t('systemView.previousValue')" width="120" show-overflow-tooltip>
              <template #default="{ row }">{{ row.oldValue ?? '-' }}</template>
            </el-table-column>
            <el-table-column prop="newValue" :label="$t('systemView.newValue')" width="120" show-overflow-tooltip>
              <template #default="{ row }">{{ row.newValue ?? '-' }}</template>
            </el-table-column>
            <el-table-column :label="$t('systemView.changeDetails')" min-width="200" show-overflow-tooltip>
              <template #default="{ row }">
                <el-popover v-if="row.details" placement="left" :width="460" trigger="click">
                  <template #reference><el-button link type="primary" size="small">{{ row.targetType ?? $t('systemView.delta') }} #{{ row.targetId ?? '' }}</el-button></template>
                  <pre class="diff">{{ prettyDetails(row.details) }}</pre>
                </el-popover>
                <span v-else>-</span>
              </template>
            </el-table-column>
            <el-table-column prop="result" :label="$t('systemView.result')" min-width="180" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag v-if="row.result" :class="{ 'tag-quiet': !resultType(row.result) }" :type="resultType(row.result)" size="small" data-test="log-result">{{ resultLabel(row.result) }}</el-tag>
                <span v-else>-</span>
              </template>
            </el-table-column>
          </el-table>
          <div class="pager">
            <el-pagination
              v-model:current-page="logPage"
              v-model:page-size="logPageSize"
              :total="logTotal"
              :page-sizes="[20, 50, 100, 200]"
              layout="total, sizes, prev, pager, next, jumper"
              @current-change="loadLogs"
              @size-change="searchLogs"
            />
          </div>
        </el-tab-pane>

        <el-tab-pane v-if="canAccess" :label="$t('systemView.areasRoles')" name="access">
          <AccessManagement />
        </el-tab-pane>

        <el-tab-pane v-if="canSystem" :label="$t('systemView.systemStatus')" name="health">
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
                <div v-if="health.alarmWebhook" class="sub">{{ $t('systemView.webhookCounts', [health.alarmWebhook.enabled ? $t('systemView.webhookOn') : $t('systemView.webhookOff'), health.alarmWebhook.sent, health.alarmWebhook.failed, health.alarmWebhook.suppressed, health.alarmWebhook.dropped]) }}</div>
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
                  <p v-if="health.spaceReclaim.lastRuns.length" class="muted">{{ $t('systemView.spaceReclaimLast', [health.spaceReclaim.lastRuns[0].action, health.spaceReclaim.lastRuns[0].ok ? $t('systemView.spaceReclaimOk') : (health.spaceReclaim.lastRuns[0].reason || $t('systemView.spaceReclaimFail')), health.spaceReclaim.lastRuns[0].ts]) }}</p>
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
                  <p class="muted">{{ health.historyLoss.note }}</p>
                </div>

                <div v-if="takeoverReview" class="subpanel" data-test="takeover-review">
                  <h4>{{ $t('systemView.takeoverReview') }}</h4>
                  <p class="muted">{{ $t('systemView.takeoverReviewHint') }}</p>
                  <p class="muted">{{ $t('systemView.takeoverReviewCounts', [takeoverReview.unknownCommands, takeoverReview.interruptedSequences, takeoverReview.interruptedRecipes]) }}</p>
                  <p v-if="(takeoverReview.lossWindows ?? 0) > 0 || takeoverReview.unreplayedSpool" class="muted" data-test="takeover-review-history">{{ $t('systemView.takeoverReviewHistory', [takeoverReview.unreplayedSpool?.approxCount ?? 0, takeoverReview.lossWindows ?? 0]) }}</p>
                  <el-table :data="takeoverReview.items" size="small">
                    <el-table-column :label="$t('systemView.takeoverReviewKind')" width="110">
                      <template #default="{ row }">{{ takeoverKindLabel(row.kind) }}</template>
                    </el-table-column>
                    <el-table-column prop="name" :label="$t('systemView.takeoverReviewName')" min-width="160" show-overflow-tooltip />
                    <el-table-column prop="message" :label="$t('systemView.takeoverReviewMessage')" min-width="240" show-overflow-tooltip />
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
        </el-tab-pane>
      </el-tabs>
      <p class="app-meta tiny muted" data-test="app-meta">{{ $t('uxImprove.appMeta') }}</p>
    </div>

    <el-dialog v-model="userDialog" :title="editingUser ? $t('systemView.editUser') : $t('systemView.newUser')" width="460px">
      <el-alert v-if="userError" :title="userError" type="error" :closable="false" show-icon data-test="user-save-error" />
      <el-form :model="userForm" label-width="90px">
        <el-form-item :label="$t('systemView.userName')">
          <el-input v-model="userForm.userName" :disabled="!!editingUser" maxlength="32" data-test="user-name" />
        </el-form-item>
        <el-form-item v-if="!editingUser" :label="$t('systemView.initialPassword')">
          <el-input v-model="userForm.password" type="password" show-password maxlength="64" data-test="user-password" />
        </el-form-item>
        <el-form-item :label="$t('systemView.displayName')">
          <el-input v-model="userForm.displayName" maxlength="32" data-test="user-display" />
        </el-form-item>
        <el-form-item :label="$t('systemView.roles')">
          <el-select v-model="userForm.role" style="width: 100%">
            <el-option :label="$t('systemView.administrator')" value="Admin" />
            <el-option :label="$t('systemView.operator2')" value="Operator" />
            <el-option :label="$t('systemView.viewer')" value="Viewer" />
            <el-option :label="$t('systemView.noGlobalRoleAreaGrants')" value="None" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('systemView.enable')">
          <el-switch v-model="userForm.enabled" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="userDialog = false">{{ $t('systemView.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" @click="saveUser">{{ $t('systemView.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="passwordDialog" :title="$t('systemView.resetPassword')" width="400px">
      <el-alert v-if="passwordError" :title="passwordError" type="error" :closable="false" show-icon data-test="password-error" />
      <el-form label-width="90px" @submit.prevent="resetPassword">
        <el-form-item :label="$t('systemView.user')">
          <span>{{ passwordTarget?.userName }}</span>
        </el-form-item>
        <el-form-item :label="$t('systemView.newPassword')">
          <el-input v-model="newPassword" type="password" show-password maxlength="64" />
        </el-form-item>
      </el-form>
      <p class="tiny muted" data-test="password-revoke-hint">{{ $t('designReview.passwordRevokes') }}</p>
      <template #footer>
        <el-button @click="passwordDialog = false">{{ $t('systemView.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" @click="resetPassword">{{ $t('systemView.ok') }}</el-button>
      </template>
    </el-dialog>
    <UserAssignmentsDialog v-model="assignDialog" :user="assignTarget" @saved="loadUsers" />
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus, Refresh, Search } from '@element-plus/icons-vue'
import { healthApi, logApi, userApi } from '../api'
import { opsApi } from '../api/ops'
import AccessManagement from '../components/AccessManagement.vue'
import UserAssignmentsDialog from '../components/UserAssignmentsDialog.vue'
import { errorMessage } from '../api/http'
import { useAuthStore } from '../stores/auth'
import type { Health, OperationLog, Role, UserItem } from '../types'
import { formatBytes, formatTime, healthWarningSummary, roleLabels } from '../utils'
import { canGlobal } from '../access/policies'
import { usePolling } from '../composables/usePolling'
import { tr } from '../i18n'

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

const auth = useAuthStore()
const canUsers = computed(() => canGlobal(auth.user, 'ManageUsers'))
const canSystem = computed(() => canGlobal(auth.user, 'System'))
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
const canAccess = computed(() => canGlobal(auth.user, 'ManageUsers') || canGlobal(auth.user, 'Configure'))
const requestedTab = useRoute().query.tab
const activeTab = ref(requestedTab === 'health' && canSystem.value ? 'health' : canUsers.value ? 'users' : canAccess.value ? 'access' : 'logs')
const assignDialog = ref(false)
const assignTarget = ref<UserItem | null>(null)

function openAssign(user: UserItem): void {
  assignTarget.value = user
  assignDialog.value = true
}

function prettyDetails(details: string): string {
  try { return JSON.stringify(JSON.parse(details), null, 2) } catch { return details }
}

const users = ref<UserItem[]>([])
const usersLoading = ref(false)
const usersError = ref('')
const actionError = ref('')
const userError = ref('')
const passwordError = ref('')
const userDialog = ref(false)
const editingUser = ref<UserItem | null>(null)
const saving = ref(false)
const userForm = ref({
  userName: '',
  password: '',
  displayName: '',
  role: 'Viewer' as Role,
  enabled: true
})

const passwordDialog = ref(false)
const passwordTarget = ref<UserItem | null>(null)
const newPassword = ref('')

const logs = ref<OperationLog[]>([])
const logsLoading = ref(false)
const logsError = ref('')
const logKeyword = ref('')
const logRange = ref<[Date, Date] | null>(null)
const logPage = ref(1)
const logPageSize = ref(50)
const logTotal = ref(0)

const health = ref<Health | null>(null)
const healthLoading = ref(false)
const healthError = ref('')
const notificationAlert = computed(() => ((health.value?.alarmNotifications?.failed ?? 0) + (health.value?.alarmNotifications?.finalFailed ?? 0) + (health.value?.alarmWebhook?.failed ?? 0)) > 0)
let healthRefreshing = false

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

function resultType(result: string): 'warning' | 'danger' | 'info' | undefined {
  if (result.startsWith('成功，但')) return 'warning' // i18n-ignore server result text
  if (result.includes('成功') || result.startsWith('消音 ') || result === '已触发全部输出' || result === '管理员请求' || result === '网关已接受重连请求') return undefined // i18n-ignore server result text
  if (result.includes('取消') || result.includes('无变化') || result.startsWith('待网关回执')) return 'info' // i18n-ignore server result text
  if (result.includes('失败') || result.includes('超时') || result.startsWith('拒绝')) return 'danger' // i18n-ignore server result text
  return 'warning'
}

const exactResults: Record<string, string> = {
  '成功': 'systemView.success', // i18n-ignore server result text
  '成功（未启用签名）': 'systemView.resultOkUnsigned', // i18n-ignore server result text
  '成功，已签名': 'systemView.resultOkSigned', // i18n-ignore server result text
  '管理员请求': 'systemView.resultAdminRequest', // i18n-ignore server result text
  '已触发全部输出': 'systemView.resultOutputsTriggered', // i18n-ignore server result text
  '待网关回执；修改结果未确认时须查询实际状态': 'systemView.resultGatewayPending', // i18n-ignore server result text
  '连接取消或超时，结果未确认，请查询实际状态': 'systemView.resultGatewayUnconfirmed', // i18n-ignore server result text
  '网关已接受重连请求': 'systemView.resultGatewayReconnect', // i18n-ignore server result text
  '失败，结果未确认': 'systemView.resultFailedUnconfirmed', // i18n-ignore server result text
  '取消': 'systemView.cancel', // i18n-ignore server result text
  '无变化': 'systemView.noChange', // i18n-ignore server result text
  '超时': 'systemView.resultTimeout' // i18n-ignore server result text
}

function resultLabel(result: string): string {
  const exact = exactResults[result]
  if (exact) return tr(exact)
  if (result.startsWith('成功，但')) return tr('systemView.resultOkBut', [result.slice(4)]) // i18n-ignore server result text
  if (result.startsWith('失败：')) return tr('systemView.resultFailedDetail', [result.slice(3)]) // i18n-ignore server result text
  if (result.startsWith('拒绝：')) return tr('systemView.resultDenied', [result.slice(3)]) // i18n-ignore server result text
  const silenced = /^消音 (\d+) 分钟$/.exec(result) // i18n-ignore server result text
  if (silenced) return tr('systemView.resultSilenced', [silenced[1]])
  return result
}

async function loadUsers(): Promise<void> {
  usersLoading.value = true
  try {
    users.value = await userApi.list()
    usersError.value = ''
  } catch (error) {
    usersError.value = errorMessage(error, tr('systemView.failedLoadUsers'))
  } finally {
    usersLoading.value = false
  }
}

function openCreate(): void {
  editingUser.value = null
  userForm.value = { userName: '', password: '', displayName: '', role: 'Viewer', enabled: true }
  userError.value = ''
  userDialog.value = true
}

function openEdit(user: UserItem): void {
  editingUser.value = user
  userForm.value = {
    userName: user.userName,
    password: '',
    displayName: user.displayName,
    role: user.role,
    enabled: user.enabled
  }
  userError.value = ''
  userDialog.value = true
}

async function saveUser(): Promise<void> {
  userError.value = ''
  if (!editingUser.value) {
    if (userForm.value.userName.trim().length < 3) {
      userError.value = tr('systemView.userNameMustLeast3')
      return
    }
    if (userForm.value.password.length < 6) {
      userError.value = tr('systemView.passwordMustLeast6Characters')
      return
    }
  }

  // 服务端在角色变化或停用时立即吊销该用户的全部会话
  const before = editingUser.value
  if (before && (before.role !== userForm.value.role || (before.enabled && !userForm.value.enabled))) {
    const self = before.userName === auth.user?.userName
    try {
      await ElMessageBox.confirm(tr(self ? 'designReview.userRevokeSelf' : 'designReview.userRevoke', [before.userName]), tr('systemView.editUser'), {
        type: 'warning', confirmButtonText: tr(self ? 'designReview.saveAndSignOut' : 'systemView.save')
      })
    } catch { return }
  }

  saving.value = true
  try {
    if (editingUser.value) {
      await userApi.update(editingUser.value.id, {
        displayName: userForm.value.displayName,
        role: userForm.value.role,
        enabled: userForm.value.enabled
      })
    } else {
      await userApi.create({
        userName: userForm.value.userName.trim(),
        password: userForm.value.password,
        displayName: userForm.value.displayName.trim(),
        role: userForm.value.role,
        enabled: userForm.value.enabled
      })
    }
    userError.value = ''
    ElMessage.success(tr('systemView.saved'))
    userDialog.value = false
    await loadUsers()
  } catch (error) {
    userError.value = errorMessage(error, tr('systemView.saveFailed'))
  } finally {
    saving.value = false
  }
}

function openPassword(user: UserItem): void {
  passwordTarget.value = user
  newPassword.value = ''
  passwordError.value = ''
  passwordDialog.value = true
}

async function resetPassword(): Promise<void> {
  if (!passwordTarget.value || saving.value) return
  passwordError.value = ''
  if (newPassword.value.length < 6) {
    passwordError.value = tr('systemView.passwordMustLeast6Characters')
    return
  }

  saving.value = true
  try {
    await userApi.resetPassword(passwordTarget.value.id, newPassword.value)
    passwordError.value = ''
    ElMessage.success(tr('systemView.passwordReset'))
    passwordDialog.value = false
  } catch (error) {
    passwordError.value = errorMessage(error, tr('systemView.resetFailed'))
  } finally {
    saving.value = false
  }
}

async function removeUser(user: UserItem): Promise<void> {
  try {
    await ElMessageBox.confirm(tr('systemView.deleteUser2', [user.userName]), tr('systemView.deleteUser'), { type: 'warning' })
  } catch {
    return
  }

  actionError.value = ''
  try {
    await userApi.remove(user.id)
    actionError.value = ''
    ElMessage.success(tr('systemView.deleted'))
    await loadUsers()
  } catch (error) {
    actionError.value = errorMessage(error, tr('systemView.deleteFailed'))
  }
}

let logsSeq = 0
function searchLogs(): void {
  logPage.value = 1
  void loadLogs()
}

async function loadLogs(): Promise<void> {
  const seq = ++logsSeq
  logsLoading.value = true
  try {
    const result = await logApi.query({
      from: logRange.value?.[0].getTime(),
      to: logRange.value?.[1].getTime(),
      keyword: logKeyword.value.trim() || undefined,
      page: logPage.value,
      pageSize: logPageSize.value
    })
    if (seq !== logsSeq) return
    logs.value = result.items
    logTotal.value = result.total
    logsError.value = ''
  } catch (error) {
    if (seq !== logsSeq) return
    logsError.value = errorMessage(error, tr('systemView.failedLoadOperationLog'))
  } finally {
    if (seq === logsSeq) logsLoading.value = false
  }
}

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

// 系统健康 10s 兜底轮询；无 System 权限时不发请求
usePolling(() => loadHealth(true), 10_000, { enabled: () => canSystem.value })

onMounted(async () => {
  await Promise.all([canUsers.value ? loadUsers() : Promise.resolve(), canSystem.value ? loadLogs() : Promise.resolve(), canSystem.value ? loadHealth() : Promise.resolve()])
  if (activeTab.value !== 'health' || !health.value?.warnings?.length) return
  await nextTick()
  document.querySelector('[data-test="system-health-warning"]')?.scrollIntoView({ block: 'center' })
})
</script>

<style scoped>
.system-tabs :deep(.el-tabs__content) {
  padding-top: 8px;
}
.diff { max-height: 360px; overflow: auto; font-size: 12px; margin: 0; white-space: pre-wrap; }
.history-capacity { margin-top: 24px; }
.history-capacity h3 { margin: 0; font-size: 16px; }
.capacity-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 0 24px; margin: 0; }
.capacity-grid > div { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 8px 16px; padding: 10px 0; border-bottom: 1px solid var(--el-border-color-lighter); }
.capacity-grid dt { color: var(--el-text-color-secondary); }
.capacity-grid dd { margin: 0; overflow-wrap: anywhere; }
.capacity-grid small { color: var(--el-text-color-secondary); margin-left: 8px; }
.capacity-warning { margin-top: 12px; }
.bus-dropped { color: var(--el-color-danger); margin-left: 6px; }
.app-meta { margin: 18px 0 0; text-align: right; letter-spacing: 0.02em; }
@media (max-width: 680px) { .capacity-grid { grid-template-columns: minmax(0, 1fr); } }
.notif-link { margin-left: 8px; }
</style>
