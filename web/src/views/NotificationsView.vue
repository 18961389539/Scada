<template>
  <div class="page" v-loading="loading">
    <div class="panel">
      <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="notifications-load-error" />
      <el-button v-if="loadError" data-test="notifications-retry" @click="load()">{{ $t('common.retry') }}</el-button>
      <el-alert v-if="areasError" :title="areasError" type="error" :closable="false" show-icon data-test="notifications-areas-error" />
      <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="notifications-action-error" />
      <el-tabs v-model="tab">
        <el-tab-pane :label="$t('notificationsView.notificationRoutes')" name="routes">
          <div class="toolbar">
            <span class="tiny muted">{{ $t('notificationsView.routeAlarmsChannelsByLevel') }}</span>
            <span class="spacer" />
            <span v-if="!loadError && !channels.length" class="tiny muted">{{ $t('notificationsView.routeNeedsChannel') }}</span>
            <el-button type="primary" :icon="Plus" :disabled="!channels.length || (!globalConfigure && !configurableAreas.length)" data-test="route-add" @click="openRoute()">{{ $t('notificationsView.addRoute') }}</el-button>
          </div>
          <el-table :data="routes" size="small" :empty-text="loadError && !routes.length ? loadError : $t('notificationsView.noRoutes')">
            <el-table-column prop="name" :label="$t('notificationsView.name')" min-width="120" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.area')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.areaId ? areaName(row.areaId) : $t('notificationsView.allAreas') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.minimumLevel')" width="90" show-overflow-tooltip><template #default="{ row }">{{ levelLabel(row.minLevel) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.shifts')" width="100" show-overflow-tooltip><template #default="{ row }">{{ row.shiftId ? shiftName(row.shiftId) : $t('notificationsView.unlimited') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.channel')" width="130" show-overflow-tooltip><template #default="{ row }">{{ channelName(row.channelId) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.retryRule')" width="150" show-overflow-tooltip><template #default="{ row }">{{ retryRuleLabel(row) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.trigger')" width="160" show-overflow-tooltip>
              <template #default="{ row }">
                <span v-if="row.escalateAfterMinutes">{{ $t('notificationsView.escalateAfterMinUnacknowledged', [row.escalateAfterMinutes]) }}</span>
                <span v-else>{{ [row.onRaise ? $t('notificationsView.alarms') : '', row.onRecover ? $t('notificationsView.restore') : ''].filter(Boolean).join(' / ') }}</span>
              </template>
            </el-table-column>
            <el-table-column prop="recipients" :label="$t('notificationsView.recipients')" min-width="160" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.enable')" width="88" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'" size="small">{{ row.enabled ? $t('notificationsView.yes') : $t('notificationsView.no') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('notificationsView.actions')" width="120" fixed="right">
              <template #default="{ row }">
                <el-button v-if="canRoute(row.areaId)" link type="primary" @click="openRoute(row)">{{ $t('notificationsView.edit') }}</el-button>
                <el-popconfirm v-if="canRoute(row.areaId)" :title="$t('notificationsView.deleteRoute')" @confirm="removeRoute(row.id)">
                  <template #reference><el-button link type="danger">{{ $t('notificationsView.delete') }}</el-button></template>
                </el-popconfirm>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="$t('notificationsView.notificationChannels')" name="channels">
          <div class="toolbar">
            <span class="tiny muted">{{ $t('notificationsView.credentialsSuchAsPasswordsAuth') }}</span>
            <span class="spacer" />
            <el-button v-if="globalConfigure" type="primary" :icon="Plus" data-test="channel-add" @click="openChannel()">{{ $t('notificationsView.addChannel') }}</el-button>
          </div>
          <el-table :data="channels" size="small" :empty-text="loadError && !channels.length ? loadError : $t('notificationsView.noChannels')">
            <el-table-column prop="name" :label="$t('notificationsView.name')" min-width="120" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.type')" width="140" show-overflow-tooltip><template #default="{ row }">{{ channelTypeLabels[row.type] }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.address')" min-width="200" show-overflow-tooltip>
              <template #default="{ row }">{{ row.type === 'Email' ? `${row.settings.host}:${row.settings.port}` : row.settings.url }}</template>
            </el-table-column>
            <el-table-column :label="$t('notificationsView.credentials')" width="80" show-overflow-tooltip><template #default="{ row }">{{ row.hasSecret ? '***' : $t('notificationsView.none') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.enable')" width="88" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'" size="small">{{ row.enabled ? $t('notificationsView.yes') : $t('notificationsView.no') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column v-if="globalConfigure" :label="$t('notificationsView.actions')" width="170" fixed="right">
              <template #default="{ row }">
                <el-button link type="primary" @click="openChannel(row)">{{ $t('notificationsView.edit') }}</el-button>
                <el-button link :loading="testingId === row.id" @click="testChannel(row)">{{ $t('notificationsView.test') }}</el-button>
                <el-popconfirm :title="$t('notificationsView.deleteChannel')" @confirm="removeChannel(row.id)">
                  <template #reference><el-button link type="danger">{{ $t('notificationsView.delete') }}</el-button></template>
                </el-popconfirm>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="$t('notificationsView.shifts')" name="shifts">
          <div class="toolbar">
            <span class="spacer" />
            <el-button v-if="globalConfigure" type="primary" :icon="Plus" @click="openShift()">{{ $t('notificationsView.addShift') }}</el-button>
          </div>
          <el-table :data="shifts" size="small" :empty-text="loadError && !shifts.length ? loadError : $t('notificationsView.noShifts')">
            <el-table-column prop="name" :label="$t('notificationsView.name')" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.time')" width="160" show-overflow-tooltip><template #default="{ row }">{{ minuteToTime(row.startMinute) }} - {{ minuteToTime(row.endMinute) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.weekday')" min-width="200" show-overflow-tooltip><template #default="{ row }">{{ dayNames.filter((_, i) => row.days & (1 << i)).join(' ') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.enable')" width="88" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'" size="small">{{ row.enabled ? $t('notificationsView.yes') : $t('notificationsView.no') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column v-if="globalConfigure" :label="$t('notificationsView.actions')" width="120">
              <template #default="{ row }">
                <el-button link type="primary" @click="openShift(row)">{{ $t('notificationsView.edit') }}</el-button>
                <el-popconfirm :title="$t('notificationsView.deleteShift')" @confirm="removeShift(row.id)">
                  <template #reference><el-button link type="danger">{{ $t('notificationsView.delete') }}</el-button></template>
                </el-popconfirm>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane :label="$t('notificationsView.deliveryFailed', [failedRows.length ? ` (${failedRows.length})` : ''])" name="failed">
          <div class="toolbar"><span class="tiny muted">{{ $t('notificationsView.notificationsExhaustedRetriesUnacknowledgedFailures') }} {{ $t('designReview.retryOutboxHint') }}</span>
            <span v-if="failedMore" class="tiny" data-test="outbox-failed-limit">{{ $t('designReview.failedLimit', [FAILED_LIMIT]) }}</span>
            <el-button v-if="failedMore" :loading="failedLoadingOlder" data-test="outbox-failed-older" @click="loadOlderFailed">{{ $t('designReview2.loadOlder') }}</el-button><span class="spacer" />
            <el-button @click="loadFailed">{{ $t('notificationsView.refresh') }}</el-button>
            <el-button type="warning" :disabled="!failedRows.length" data-test="outbox-ack-all" @click="acknowledge(null)">{{ $t('notificationsView.acknowledgeAll') }}</el-button>
            <el-button type="primary" :disabled="!failedRows.length" :loading="retrying" data-test="outbox-retry-all" @click="retry(null)">{{ $t('designReview.retryOutboxAll') }}</el-button></div>
          <el-alert v-if="failedError" :title="failedError" type="error" :closable="false" show-icon data-test="notifications-failed-error" />
          <el-alert v-if="ackError" :title="ackError" type="error" :closable="false" show-icon data-test="notifications-ack-error" />
          <el-alert v-if="retryError" :title="retryError" type="error" :closable="false" show-icon data-test="notifications-retry-error" />
          <el-table :data="failedRows" :empty-text="failedError && !failedRows.length ? failedError : $t('notificationsView.noUnacknowledgedDeliveryFailures')" data-test="outbox-failed-table">
            <el-table-column :label="$t('notificationsView.alarms')" min-width="200" show-overflow-tooltip><template #default="{ row }">#{{ row.alarmEventId }} {{ row.alarmMessage }}</template></el-table-column>
            <el-table-column prop="action" :label="$t('notificationsView.action')" width="90" show-overflow-tooltip />
            <el-table-column prop="attempts" :label="$t('notificationsView.count')" width="70" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.duplicateRisk')" width="110" show-overflow-tooltip>
              <template #default="{ row }"><el-tag v-if="row.mayDuplicate" type="danger" size="small" data-test="outbox-may-duplicate">{{ $t('notificationsView.mayDuplicate') }}</el-tag></template>
            </el-table-column>
            <el-table-column prop="lastError" :label="$t('notificationsView.lastError')" min-width="220" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.failed')" width="170" show-overflow-tooltip><template #default="{ row }">{{ row.finishedTs ? formatTime(row.finishedTs) : '--' }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.actions')" width="160">
              <template #default="{ row }">
                <el-button link type="warning" @click="acknowledge([row.id])">{{ $t('notificationsView.acknowledged2') }}</el-button>
                <el-button link type="primary" data-test="outbox-retry-one" @click="retry([row.id])">{{ $t('designReview.retryOutbox') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane :label="$t('notificationsView.deliveries')" name="deliveries">
          <div class="toolbar">
            <span class="tiny muted">{{ $t('notificationsView.deliveriesHint') }}</span>
            <span class="spacer" />
            <el-button data-test="deliveries-refresh" @click="loadDeliveries">{{ $t('notificationsView.refresh') }}</el-button>
          </div>
          <el-alert v-if="deliveriesError" :title="deliveriesError" type="error" :closable="false" show-icon data-test="deliveries-error" />
          <el-table :data="deliveries" size="small" :empty-text="$t('notificationsView.noDeliveries')" data-test="outbox-deliveries-table">
            <el-table-column prop="id" label="ID" width="70" />
            <el-table-column :label="$t('notificationsView.alarms')" min-width="180" show-overflow-tooltip><template #default="{ row }">#{{ row.alarmEventId ?? '-' }} {{ row.alarmMessage }}</template></el-table-column>
            <el-table-column prop="action" :label="$t('notificationsView.action')" width="80" />
            <el-table-column :label="$t('notificationsView.stage')" width="150">
              <template #default="{ row }">
                <el-tag size="small" :type="row.stage === 'Confirmed' ? 'success' : row.stage === 'Failed' || row.stage === 'Reassigned' ? 'warning' : row.stage === 'Accepted' ? undefined : 'info'" :title="row.deliveryKey">{{ $t(`notificationsView.stage${row.stage}`) }}</el-tag>
                <el-tag v-if="row.mayDuplicate" type="danger" size="small" style="margin-left: 4px" data-test="delivery-may-duplicate">{{ $t('notificationsView.mayDuplicate') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('notificationsView.requested')" width="150" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.requestedTs) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.accepted')" width="150" show-overflow-tooltip><template #default="{ row }">{{ row.acceptedTs ? formatTime(row.acceptedTs) : '--' }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.confirmed')" width="170" show-overflow-tooltip><template #default="{ row }">{{ row.confirmedTs ? `${formatTime(row.confirmedTs)} ${row.confirmedBy ?? ''}` : '--' }}</template></el-table-column>
            <el-table-column prop="attempts" :label="$t('notificationsView.count')" width="60" />
            <el-table-column :label="$t('notificationsView.actions')" width="110">
              <template #default="{ row }">
                <el-button v-if="canAck && !row.confirmedTs && row.stage !== 'Failed' && row.stage !== 'Reassigned'" link type="primary" data-test="delivery-confirm" @click="confirmDelivery(row)">{{ $t('notificationsView.confirmReceipt') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>
      </el-tabs>
    </div>

    <el-dialog v-model="routeDialog.visible" :title="routeDialog.id ? $t('notificationsView.editNotificationRoute') : $t('notificationsView.addNotificationRoute')" width="560px" :before-close="routeGuard.beforeClose" @keydown="routeGuard.onKey">
      <el-alert v-if="routeError" :title="routeError" type="error" :closable="false" show-icon data-test="route-save-error" />
      <el-form label-width="100px">
        <el-form-item :label="$t('notificationsView.name')" required><el-input v-model="routeForm.name" data-test="route-name" /></el-form-item>
        <el-form-item :label="$t('notificationsView.channel')" required>
          <el-select v-model="routeForm.channelId" style="width: 100%">
            <el-option v-for="c in channels" :key="c.id" :label="`${c.name}（${channelTypeLabels[c.type]}）`" :value="c.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.area')">
          <el-select v-model="routeForm.areaId" :clearable="globalConfigure" :placeholder="$t('notificationsView.allAreasRequiresGlobalConfigure')" style="width: 100%" data-test="route-area">
            <el-option v-for="a in configurableAreas" :key="a.id" :label="a.name" :value="a.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.minimumLevel')">
          <el-radio-group v-model="routeForm.minLevel">
            <el-radio-button value="Info">{{ $t('notificationsView.hint') }}</el-radio-button>
            <el-radio-button value="Warning">{{ $t('notificationsView.warning') }}</el-radio-button>
            <el-radio-button value="Critical">{{ $t('notificationsView.critical') }}</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.shifts')">
          <el-select v-model="routeForm.shiftId" clearable :placeholder="$t('notificationsView.unlimited')" style="width: 100%">
            <el-option v-for="s in shifts" :key="s.id" :label="`${s.name} ${minuteToTime(s.startMinute)}-${minuteToTime(s.endMinute)}`" :value="s.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.shiftSwitch')">
          <el-select v-model="routeForm.shiftSwitch" style="width: 100%" data-test="route-shift-switch">
            <el-option value="Keep" :label="$t('notificationsView.shiftSwitchKeep')" />
            <el-option value="FollowOnDuty" :label="$t('notificationsView.shiftSwitchFollowOnDuty')" />
            <el-option value="FallbackChannel" :label="$t('notificationsView.shiftSwitchFallbackChannel')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.fallbackChannel')">
          <el-select v-model="routeForm.fallbackChannelId" clearable :placeholder="$t('notificationsView.noFallbackChannel')" style="width: 100%" data-test="route-fallback">
            <el-option v-for="c in fallbackChannels" :key="c.id" :label="`${c.name}（${channelTypeLabels[c.type]}）`" :value="c.id" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="routeForm.channelId && routeChannelType !== 'Webhook'" :label="$t('notificationsView.recipients')">
          <el-input v-model="routeForm.recipients" type="textarea" :rows="2" :placeholder="$t('notificationsView.emailsPhoneNumbersSeparatedBy')" />
        </el-form-item>
        <el-form-item :label="$t('notificationsView.upgrade')">
          <el-switch v-model="routeEscalate" :active-text="$t('notificationsView.escalateWhenUnacknowledged')" />
          <el-input-number v-if="routeEscalate" v-model="routeEscalateMinutes" :min="1" :max="10080" style="margin-left: 12px" />
          <span v-if="routeEscalate" class="tiny muted" style="margin-left: 6px">{{ $t('notificationsView.minutes') }}</span>
        </el-form-item>
        <el-form-item v-if="!routeEscalate" :label="$t('notificationsView.whenSend')">
          <el-checkbox v-model="routeForm.onRaise">{{ $t('notificationsView.alarms') }}</el-checkbox>
          <el-checkbox v-model="routeForm.onRecover">{{ $t('notificationsView.restore') }}</el-checkbox>
          <el-checkbox v-model="routeForm.includeSimulated">{{ $t('notificationsView.includeSimulated') }}</el-checkbox>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.enable')"><el-switch v-model="routeForm.enabled" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="routeGuard.close()">{{ $t('notificationsView.cancel') }}</el-button>
        <el-button type="primary" data-test="route-save" @click="saveRoute">{{ $t('notificationsView.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="channelDialog.visible" :title="channelDialog.id ? $t('notificationsView.editChannel') : $t('notificationsView.addChannel')" width="560px" :before-close="channelGuard.beforeClose" @keydown="channelGuard.onKey">
      <el-alert v-if="channelError" :title="channelError" type="error" :closable="false" show-icon data-test="channel-save-error" />
      <el-form label-width="110px">
        <el-form-item :label="$t('notificationsView.name')" required><el-input v-model="channelForm.name" data-test="channel-name" /></el-form-item>
        <el-form-item :label="$t('notificationsView.type')">
          <el-select v-model="channelForm.type" style="width: 100%" data-test="channel-type">
            <el-option v-for="(label, value) in channelTypeLabels" :key="value" :label="label" :value="value" />
          </el-select>
        </el-form-item>
        <el-alert type="info" :closable="false" show-icon data-test="channel-outbound-hint" :title="$t('notificationsUx.outboundHint')" />
        <template v-if="channelForm.type === 'Email'">
          <el-form-item :label="$t('notificationsView.smtpServer')" required><el-input v-model="channelForm.settings.host" /></el-form-item>
          <el-form-item :label="$t('notificationsView.port')"><el-input-number v-model="channelForm.settings.port" :min="1" :max="65535" /> <el-checkbox v-model="channelForm.settings.useSsl" style="margin-left: 12px">SSL/STARTTLS</el-checkbox></el-form-item>
          <el-form-item :label="$t('notificationsView.sender')" required><el-input v-model="channelForm.settings.from" placeholder="scada@plant.local" /></el-form-item>
          <el-form-item :label="$t('notificationsView.account')"><el-input v-model="channelForm.settings.userName" /></el-form-item>
          <el-form-item :label="$t('notificationsView.password')"><el-input v-model="channelForm.secret" type="password" show-password :placeholder="channelDialog.hasSecret ? $t('notificationsView.setLeaveEmptyKeepUnchanged') : ''" autocomplete="new-password" /></el-form-item>
        </template>
        <template v-else>
          <el-alert v-if="channelForm.type === 'SmsHttp'" type="info" :closable="false" show-icon data-test="sms-payload" :title="$t('notificationsView.smsPayload')" />
          <el-form-item label="URL" required><el-input v-model="channelForm.settings.url" placeholder="https://..." data-test="channel-url" /></el-form-item>
          <el-form-item :label="$t('notificationsView.authHeaderName')"><el-input v-model="channelForm.settings.headerName" :placeholder="$t('notificationsView.eGAuthorizationXApi')" data-test="channel-header" /></el-form-item>
          <el-form-item :label="$t('notificationsView.authHeaderValue')">
            <el-input
              v-model="channelForm.secret" type="password" show-password :placeholder="channelDialog.hasSecret ? $t('notificationsView.setLeaveEmptyKeepUnchanged') : ''"
              autocomplete="new-password" data-test="channel-secret"
            />
          </el-form-item>
        </template>
        <el-form-item :label="$t('notificationsView.timeoutMs')"><el-input-number v-model="channelForm.settings.timeoutMs" :min="500" :max="channelForm.type === 'Email' ? 120000 : 30000" :step="500" /></el-form-item>
        <el-form-item v-if="channelForm.type !== 'Email'" :label="$t('notificationsView.idempotency')">
          <el-switch v-model="channelForm.settings.supportsIdempotency" data-test="channel-idempotency" />
          <span class="tiny muted" style="margin-left: 8px">{{ $t('notificationsView.idempotencyHint') }}</span>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.enable')"><el-switch v-model="channelForm.enabled" /></el-form-item>
        <el-form-item v-if="channelDialog.hasSecret" label="">
          <el-checkbox v-model="channelDialog.clearSecret">{{ $t('notificationsView.clearSavedCredentials') }}</el-checkbox>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="channelGuard.close()">{{ $t('notificationsView.cancel') }}</el-button>
        <el-button type="primary" data-test="channel-save" @click="saveChannel">{{ $t('notificationsView.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="shiftDialog.visible" :title="shiftDialog.id ? $t('notificationsView.editShift') : $t('notificationsView.addShift')" width="480px" :before-close="shiftGuard.beforeClose" @keydown="shiftGuard.onKey">
      <el-alert v-if="shiftError" :title="shiftError" type="error" :closable="false" show-icon data-test="shift-save-error" />
      <el-form label-width="80px">
        <el-form-item :label="$t('notificationsView.name')" required><el-input v-model="shiftForm.name" /></el-form-item>
        <el-form-item :label="$t('notificationsView.time')">
          <el-time-select v-model="shiftStart" start="00:00" end="23:30" step="00:30" style="width: 120px" />
          <span style="margin: 0 8px">{{ $t('notificationsView.to') }}</span>
          <el-time-select v-model="shiftEnd" start="00:00" end="23:30" step="00:30" style="width: 120px" />
        </el-form-item>
        <el-form-item :label="$t('notificationsView.weekday')">
          <el-checkbox-group v-model="shiftDays">
            <el-checkbox v-for="(d, i) in dayNames" :key="i" :value="i">{{ d }}</el-checkbox>
          </el-checkbox-group>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.enable')"><el-switch v-model="shiftForm.enabled" /></el-form-item>
        <div class="tiny muted">{{ $t('notificationsView.endEarlierThanStartSpans') }}</div>
      </el-form>
      <template #footer>
        <el-button @click="shiftGuard.close()">{{ $t('notificationsView.cancel') }}</el-button>
        <el-button type="primary" @click="saveShift">{{ $t('notificationsView.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref, toRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus } from '@element-plus/icons-vue'
import { areaApi, notificationApi, type OutboxDelivery, type OutboxFailure } from '../api'
import { continueFrom, errorMessage } from '../api/http'
import { useEditDialog } from '../composables/useEditDialog'
import { useAuthStore } from '../stores/auth'
import type { Area, DutyShift, NotificationChannel, NotificationChannelInput, NotificationRoute } from '../types'
import { channelTypeLabels, formatTime, levelLabel, minuteToTime, timeToMinute } from '../utils'
import { can, canGlobal } from '../access/policies'
import { tr } from '../i18n'

const auth = useAuthStore()
const globalConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const canAck = computed(() => can(auth.user, 'AckAlarm'))
const canRoute = (areaId: number | null) => areaId == null ? globalConfigure.value : can(auth.user, 'Configure', areaId)
const pageRoute = useRoute()
const pageRouter = useRouter()
const notificationTabs = ['routes', 'channels', 'shifts', 'failed', 'deliveries'] as const
const tab = ref<(typeof notificationTabs)[number]>(notificationTabs.includes(pageRoute.query.tab as (typeof notificationTabs)[number]) ? pageRoute.query.tab as (typeof notificationTabs)[number] : 'routes')
watch(tab, value => {
  if (pageRoute.query.tab !== value) void pageRouter.replace({ query: { ...pageRoute.query, tab: value } })
  if (value === 'deliveries') void loadDeliveries()
})
watch(() => pageRoute.query.tab, value => {
  if (typeof value === 'string' && (notificationTabs as readonly string[]).includes(value) && tab.value !== value) {
    tab.value = value as (typeof notificationTabs)[number]
  }
})
const dayNames = [tr('notificationsView.sun'), tr('notificationsView.mon'), tr('notificationsView.tue'), tr('notificationsView.wed'), tr('notificationsView.thu'), tr('notificationsView.fri'), tr('notificationsView.sat')]
const loading = ref(true)
const loadError = ref(''), actionError = ref(''), routeError = ref(''), channelError = ref(''), shiftError = ref('')
const routes = ref<NotificationRoute[]>([])
const channels = ref<NotificationChannel[]>([])
const shifts = ref<DutyShift[]>([])
const areas = ref<Area[]>([])
const areasError = ref('')
const configurableAreas = computed(() => areas.value.filter(a => can(auth.user, 'Configure', a.id)))

const routeDialog = reactive({ visible: false, id: 0 })
const emptyRoute = (): Omit<NotificationRoute, 'id'> => ({ name: '', enabled: true, channelId: 0, areaId: null, minLevel: 'Warning', shiftId: null, recipients: '', onRaise: true, onRecover: false, escalateAfterMinutes: null, includeSimulated: false, shiftSwitch: 'Keep', fallbackChannelId: null, revision: undefined })
const routeForm = reactive(emptyRoute())
const routeEscalate = ref(false)
const routeEscalateMinutes = ref(15)
// Webhook 的请求体不使用收件人；仅邮件和短信网关需要填写。
const routeChannelType = computed(() => channels.value.find(c => c.id === routeForm.channelId)?.type ?? '')
const fallbackChannels = computed(() => channels.value.filter(c => c.id !== routeForm.channelId))
function retryRuleLabel(row: NotificationRoute): string {
  if (row.shiftSwitch === 'FollowOnDuty') return tr('notificationsView.shiftSwitchFollowOnDuty')
  if (row.shiftSwitch === 'FallbackChannel' || row.fallbackChannelId) return row.fallbackChannelId ? `${tr('notificationsView.shiftSwitchFallbackChannel')} · ${channelName(row.fallbackChannelId)}` : tr('notificationsView.shiftSwitchFallbackChannel')
  return tr('notificationsView.shiftSwitchKeep')
}

const channelDialog = reactive({ visible: false, id: 0, hasSecret: false, clearSecret: false })
function outboundMessage(message: string): string {
  const advice = tr('notificationsUx.outboundAdvice')
  if (message.includes(advice) || !message.includes('NotificationTargetAllowlist')) return message
  return `${message} ${advice}`
}

function outboundError(error: unknown, fallback: string): string {
  return outboundMessage(errorMessage(error, fallback))
}

const emptyChannel = (): NotificationChannelInput => ({ name: '', type: 'Webhook', enabled: true, settings: { port: 25, useSsl: false, timeoutMs: 5000, url: '', host: '', from: '', userName: '', headerName: '', supportsIdempotency: false }, secret: '', revision: undefined })
const channelForm = reactive<NotificationChannelInput>(emptyChannel())

const shiftDialog = reactive({ visible: false, id: 0 })
const shiftForm = reactive({ name: '', enabled: true })
const shiftStart = ref('08:00')
const shiftEnd = ref('20:00')
const shiftDays = ref<number[]>([0, 1, 2, 3, 4, 5, 6])

const areaName = (id: number) => areas.value.find((x) => x.id === id)?.name ?? `#${id}`

// 三个编辑弹窗都接入统一的未保存保护与 Ctrl+Enter 保存。
// saving 同时传给守卫（保存中不允许离开）与按钮，避免双击 / Ctrl+Enter 连发重复创建。
const saving = ref(false)
const testingId = ref<number | null>(null)
const routeGuard = useEditDialog({
  visible: toRef(routeDialog, 'visible'),
  saving,
  snapshot: () => JSON.stringify({ form: routeForm, escalate: routeEscalate.value, minutes: routeEscalateMinutes.value }),
  save: saveRoute
})
const channelGuard = useEditDialog({
  visible: toRef(channelDialog, 'visible'),
  saving,
  snapshot: () => JSON.stringify({ form: channelForm, clearSecret: channelDialog.clearSecret }),
  save: saveChannel
})
const shiftGuard = useEditDialog({
  visible: toRef(shiftDialog, 'visible'),
  saving,
  snapshot: () => JSON.stringify({ form: shiftForm, start: shiftStart.value, end: shiftEnd.value, days: shiftDays.value }),
  save: saveShift
})
const shiftName = (id: number) => shifts.value.find((x) => x.id === id)?.name ?? `#${id}`
const channelName = (id: number) => channels.value.find((x) => x.id === id)?.name ?? `#${id}`

async function load(): Promise<void> {
  loading.value = true
  try {
    const [r, c, s, a] = await Promise.all([
      notificationApi.routes(), notificationApi.channels(), notificationApi.shifts(),
      areaApi.list().then(list => { areasError.value = ''; return list }).catch((error) => { areasError.value = errorMessage(error, tr('notificationsView.areasLoadFailed')); return areas.value })
    ])
    routes.value = r
    channels.value = c
    shifts.value = s
    areas.value = a
    loadError.value = ''
  } catch (error) {
    loadError.value = errorMessage(error, tr('notificationsView.failedLoadNotificationSettings'))
  } finally {
    loading.value = false
  }
}

function openRoute(route?: NotificationRoute): void {
  routeDialog.id = route?.id ?? 0
  const areaId = globalConfigure.value ? null : (configurableAreas.value[0]?.id ?? null)
  Object.assign(routeForm, route ? { ...route } : { ...emptyRoute(), channelId: channels.value[0]?.id ?? 0, areaId })
  routeEscalate.value = !!route?.escalateAfterMinutes
  routeEscalateMinutes.value = route?.escalateAfterMinutes ?? 15
  routeError.value = ''
  routeDialog.visible = true
}

async function saveRoute(): Promise<void> {
  if (saving.value) return
  saving.value = true
  const input = { ...routeForm, escalateAfterMinutes: routeEscalate.value ? routeEscalateMinutes.value : null }
  delete (input as Partial<NotificationRoute>).id
  routeError.value = ''
  try {
    if (routeDialog.id) await notificationApi.updateRoute(routeDialog.id, input)
    else await notificationApi.createRoute(input)
    routeError.value = ''
    ElMessage.success(tr('notificationsView.saved'))
    routeDialog.visible = false
    await load()
  } catch (error) {
    routeError.value = errorMessage(error, tr('notificationsView.saveFailed'))
  } finally { saving.value = false }
}

async function removeRoute(id: number): Promise<void> {
  actionError.value = ''
  try {
    await notificationApi.removeRoute(id)
    actionError.value = ''
    await load()
  } catch (error) {
    actionError.value = errorMessage(error, tr('notificationsView.deleteFailed'))
  }
}

function openChannel(channel?: NotificationChannel): void {
  channelDialog.id = channel?.id ?? 0
  channelDialog.hasSecret = !!channel?.hasSecret
  channelDialog.clearSecret = false
  const base = emptyChannel()
  Object.assign(channelForm, channel ? { name: channel.name, type: channel.type, enabled: channel.enabled, settings: { ...base.settings, ...channel.settings }, secret: '', revision: channel.revision } : base)
  channelError.value = ''
  channelDialog.visible = true
}

async function saveChannel(): Promise<void> {
  if (saving.value) return
  saving.value = true
  // 留空 = 保持原凭据（发 ***），勾选清除 = 发空串。
  const secret = channelDialog.clearSecret ? '' : channelForm.secret ? channelForm.secret : channelDialog.id ? '***' : null
  const settings = { ...channelForm.settings, supportsIdempotency: channelForm.type !== 'Email' && !!channelForm.settings.supportsIdempotency }
  const input: NotificationChannelInput = { ...channelForm, settings, secret }
  channelError.value = ''
  try {
    if (channelDialog.id) await notificationApi.updateChannel(channelDialog.id, input)
    else await notificationApi.createChannel(input)
    channelError.value = ''
    ElMessage.success(tr('notificationsView.saved'))
    channelDialog.visible = false
    await load()
  } catch (error) {
    channelError.value = outboundError(error, tr('notificationsView.saveFailed'))
  } finally { saving.value = false }
}

async function testChannel(channel: NotificationChannel): Promise<void> {
  // 测试通道会真实发邮件/短信/Webhook：确认框与请求在途期间都要挡住重复发送。
  if (testingId.value !== null) return
  testingId.value = channel.id
  try {
    let recipients = ''
    if (channel.type !== 'Webhook') {
      try {
        recipients = (await ElMessageBox.prompt(tr('notificationsView.testRecipientEmailPhone'), tr('notificationsView.testChannel', [channel.name]))).value
      } catch { return }
    }
    try {
      actionError.value = ''
      const result = await notificationApi.testChannel(channel.id, recipients)
      if (result.success) { actionError.value = ''; ElMessage.success(tr('notificationsView.testMessageSent')) }
      else actionError.value = outboundMessage(result.message || tr('notificationsView.testFailed'))
    } catch (error) {
      actionError.value = outboundError(error, tr('notificationsView.testFailed'))
    }
  } finally { testingId.value = null }
}

async function removeChannel(id: number): Promise<void> {
  actionError.value = ''
  try {
    await notificationApi.removeChannel(id)
    actionError.value = ''
    await load()
  } catch (error) {
    actionError.value = errorMessage(error, tr('notificationsView.deleteFailed'))
  }
}

function openShift(shift?: DutyShift): void {
  shiftDialog.id = shift?.id ?? 0
  shiftForm.name = shift?.name ?? ''
  shiftForm.enabled = shift?.enabled ?? true
  shiftStart.value = minuteToTime(shift?.startMinute ?? 480)
  shiftEnd.value = minuteToTime(shift?.endMinute ?? 1200)
  shiftDays.value = [0, 1, 2, 3, 4, 5, 6].filter((i) => (shift?.days ?? 127) & (1 << i))
  shiftError.value = ''
  shiftDialog.visible = true
}

async function saveShift(): Promise<void> {
  if (saving.value) return
  saving.value = true
  const input = { name: shiftForm.name, enabled: shiftForm.enabled, startMinute: timeToMinute(shiftStart.value), endMinute: timeToMinute(shiftEnd.value), days: shiftDays.value.reduce((acc, i) => acc | (1 << i), 0) }
  shiftError.value = ''
  try {
    if (shiftDialog.id) await notificationApi.updateShift(shiftDialog.id, input)
    else await notificationApi.createShift(input)
    shiftError.value = ''
    ElMessage.success(tr('notificationsView.saved'))
    shiftDialog.visible = false
    await load()
  } catch (error) {
    shiftError.value = errorMessage(error, tr('notificationsView.saveFailed'))
  } finally { saving.value = false }
}

async function removeShift(id: number): Promise<void> {
  actionError.value = ''
  try {
    await notificationApi.removeShift(id)
    actionError.value = ''
    await load()
  } catch (error) {
    actionError.value = errorMessage(error, tr('notificationsView.deleteFailed'))
  }
}

const failedRows = ref<OutboxFailure[]>([])
const failedError = ref(''), ackError = ref(''), retryError = ref('')
const retrying = ref(false)
const failedMore = ref(false), failedNext = ref<number | null>(null), failedLoadingOlder = ref(false)
async function applyFailed(page: Awaited<ReturnType<typeof notificationApi.failed>>, append: boolean): Promise<void> {
  const ids = new Set(failedRows.value.map(row => row.id))
  failedRows.value = append ? [...failedRows.value, ...page.items.filter(row => !ids.has(row.id))] : page.items
  const older = continueFrom(page, FAILED_LIMIT)
  failedMore.value = older.more; failedNext.value = older.next; failedError.value = ''
}
async function loadFailed(): Promise<void> {
  try { await applyFailed(await notificationApi.failed(), false) }
  catch (e) { failedError.value = errorMessage(e, tr('notificationsView.failedReadDeliveryFailureRecords')) }
}
async function loadOlderFailed(): Promise<void> {
  if (failedLoadingOlder.value || failedNext.value == null) return
  failedLoadingOlder.value = true
  try { await applyFailed(await notificationApi.failed(failedNext.value), true) }
  catch (e) { failedError.value = errorMessage(e, tr('designReview2.loadOlderFailed')) }
  finally { failedLoadingOlder.value = false }
}
// 服务端一页返回当前用户能处理的 500 条。更早的用 before 接着取；全部知悉只处理已经列出来的。
const FAILED_LIMIT = 500
async function acknowledge(ids: number[] | null): Promise<void> {
  const targets = ids ?? failedRows.value.map(x => x.id)
  if (!ids) {
    const message = tr('designReview.ackAllConfirm', [targets.length]) + (failedMore.value ? tr('designReview.ackAllMore') : '')
    try { await ElMessageBox.confirm(message, tr('notificationsView.acknowledgeAll'), { type: 'warning' }) } catch { return }
  }
  ackError.value = ''
  try {
    let acknowledged = 0
    for (let index = 0; index < targets.length; index += FAILED_LIMIT) {
      const result = await notificationApi.acknowledge(targets.slice(index, index + FAILED_LIMIT))
      acknowledged += result.acknowledged
    }
    ackError.value = ''
    ElMessage.success(tr('notificationsView.acknowledged', [acknowledged])); await loadFailed()
  } catch (e) { ackError.value = errorMessage(e, tr('notificationsView.operationFailed')) }
}
async function retry(ids: number[] | null): Promise<void> {
  const targets = ids ?? failedRows.value.map(x => x.id)
  if (!targets.length) return
  if (ids === null) {
    const message = tr('designReview.retryOutboxConfirm', [targets.length]) + (failedMore.value ? tr('designReview.ackAllMore') : '')
    try { await ElMessageBox.confirm(message, { type: 'warning' }) } catch { return }
  }
  retryError.value = ''
  retrying.value = true
  let retried = 0, skipped = 0, unattempted = targets.length, failure = ''
  try {
    for (let index = 0; index < targets.length; index += FAILED_LIMIT) {
      const batch = targets.slice(index, index + FAILED_LIMIT)
      const result = await notificationApi.retry(batch)
      retried += result.retried
      skipped += result.skipped
      unattempted -= batch.length
    }
  } catch (e) {
    // 批次中途失败：已完成批次计入统计，出错批次及其后条目结果未核实，需刷新后再决定是否重试。
    failure = errorMessage(e, tr('designReview.retryOutboxAll'))
  } finally {
    retrying.value = false
    // 无论成败都刷新列表：已提交只代表重新入队，不等于已送达。
    await loadFailed()
  }
  if (!failure) ElMessage.success(tr('designReview.retryOutboxSuccess', [retried, skipped]))
  else retryError.value = tr('designReview.retryOutboxPartial', [retried, skipped, unattempted]) + ' ' + failure
}
// 投递记录：区分发送请求/服务商受理/人员确认，展示重复风险并可做人员确认（独立于报警确认）。
const deliveries = ref<OutboxDelivery[]>([])
const deliveriesError = ref('')
async function loadDeliveries(): Promise<void> {
  if (!canAck.value) { deliveries.value = []; return }
  try { deliveries.value = await notificationApi.recent(100); deliveriesError.value = '' }
  catch (e) { deliveriesError.value = errorMessage(e, tr('notificationsView.deliveriesLoadFailed')) }
}
async function confirmDelivery(row: OutboxDelivery): Promise<void> {
  try { await ElMessageBox.confirm(tr('notificationsView.confirmReceiptConfirm', [row.id, row.deliveryKey]), tr('notificationsView.confirmReceipt'), { type: 'info' }) } catch { return }
  try {
    await notificationApi.confirm(row.id)
    ElMessage.success(tr('notificationsView.confirmReceiptDone'))
    await loadDeliveries()
  } catch (e) { deliveriesError.value = errorMessage(e, tr('notificationsView.operationFailed')) }
}
onMounted(() => { void load(); void loadFailed(); if (tab.value === 'deliveries') void loadDeliveries() })
</script>
