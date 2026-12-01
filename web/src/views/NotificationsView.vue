<template>
  <div class="page" v-loading="loading">
    <div class="panel">
      <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="notifications-load-error" />
      <el-button v-if="loadError" data-test="notifications-retry" @click="load()">{{ $t('common.retry') }}</el-button>
      <el-alert v-if="areasError" :title="areasError" type="error" :closable="false" show-icon data-test="notifications-areas-error" />
      <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="notifications-action-error" />
      <el-tabs v-model="tab">
        <el-tab-pane :label="$t('notificationsView.k77d257')" name="routes">
          <div class="toolbar">
            <span class="tiny muted">{{ $t('notificationsView.kc73ef7') }}</span>
            <span class="spacer" />
            <span v-if="!loadError && !channels.length" class="tiny muted">{{ $t('notificationsView.routeNeedsChannel') }}</span>
            <el-button type="primary" :icon="Plus" :disabled="!channels.length || (!globalConfigure && !configurableAreas.length)" data-test="route-add" @click="openRoute()">{{ $t('notificationsView.kdc3efe') }}</el-button>
          </div>
          <el-table :data="routes" size="small" :empty-text="loadError && !routes.length ? loadError : $t('notificationsView.kf4733f')">
            <el-table-column prop="name" :label="$t('notificationsView.k1be7ae')" min-width="120" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.k17fc93')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.areaId ? areaName(row.areaId) : $t('notificationsView.k486677') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.k224396')" width="90" show-overflow-tooltip><template #default="{ row }">{{ levelLabel(row.minLevel) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.k851d63')" width="100" show-overflow-tooltip><template #default="{ row }">{{ row.shiftId ? shiftName(row.shiftId) : $t('notificationsView.k09c4fc') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.kf3c5b9')" width="130" show-overflow-tooltip><template #default="{ row }">{{ channelName(row.channelId) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.k27eccf')" width="160" show-overflow-tooltip>
              <template #default="{ row }">
                <span v-if="row.escalateAfterMinutes">{{ $t('notificationsView.k7d9878', [row.escalateAfterMinutes]) }}</span>
                <span v-else>{{ [row.onRaise ? $t('notificationsView.k9f45b3') : '', row.onRecover ? $t('notificationsView.k79748c') : ''].filter(Boolean).join(' / ') }}</span>
              </template>
            </el-table-column>
            <el-table-column prop="recipients" :label="$t('notificationsView.k529414')" min-width="160" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.kd4e9ca')" width="88" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'" size="small">{{ row.enabled ? $t('notificationsView.k30160a') : $t('notificationsView.k8bf5c1') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('notificationsView.kf3ea6d')" width="120" fixed="right">
              <template #default="{ row }">
                <el-button v-if="canRoute(row.areaId)" link type="primary" @click="openRoute(row)">{{ $t('notificationsView.ka7f814') }}</el-button>
                <el-popconfirm v-if="canRoute(row.areaId)" :title="$t('notificationsView.kcfe004')" @confirm="removeRoute(row.id)">
                  <template #reference><el-button link type="danger">{{ $t('notificationsView.k3755f5') }}</el-button></template>
                </el-popconfirm>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="$t('notificationsView.k010a5f')" name="channels">
          <div class="toolbar">
            <span class="tiny muted">{{ $t('notificationsView.k0dd0a5') }}</span>
            <span class="spacer" />
            <el-button v-if="globalConfigure" type="primary" :icon="Plus" data-test="channel-add" @click="openChannel()">{{ $t('notificationsView.k427a9b') }}</el-button>
          </div>
          <el-table :data="channels" size="small" :empty-text="loadError && !channels.length ? loadError : $t('notificationsView.k40caa6')">
            <el-table-column prop="name" :label="$t('notificationsView.k1be7ae')" min-width="120" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.ke4e46c')" width="140" show-overflow-tooltip><template #default="{ row }">{{ channelTypeLabels[row.type] }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.k67d2d7')" min-width="200" show-overflow-tooltip>
              <template #default="{ row }">{{ row.type === 'Email' ? `${row.settings.host}:${row.settings.port}` : row.settings.url }}</template>
            </el-table-column>
            <el-table-column :label="$t('notificationsView.k131caf')" width="80" show-overflow-tooltip><template #default="{ row }">{{ row.hasSecret ? '***' : $t('notificationsView.k720777') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.kd4e9ca')" width="88" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'" size="small">{{ row.enabled ? $t('notificationsView.k30160a') : $t('notificationsView.k8bf5c1') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column v-if="globalConfigure" :label="$t('notificationsView.kf3ea6d')" width="170" fixed="right">
              <template #default="{ row }">
                <el-button link type="primary" @click="openChannel(row)">{{ $t('notificationsView.ka7f814') }}</el-button>
                <el-button link :loading="testingId === row.id" @click="testChannel(row)">{{ $t('notificationsView.k0b5d7e') }}</el-button>
                <el-popconfirm :title="$t('notificationsView.k276aa6')" @confirm="removeChannel(row.id)">
                  <template #reference><el-button link type="danger">{{ $t('notificationsView.k3755f5') }}</el-button></template>
                </el-popconfirm>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="$t('notificationsView.k851d63')" name="shifts">
          <div class="toolbar">
            <span class="spacer" />
            <el-button v-if="globalConfigure" type="primary" :icon="Plus" @click="openShift()">{{ $t('notificationsView.k724c0a') }}</el-button>
          </div>
          <el-table :data="shifts" size="small" :empty-text="loadError && !shifts.length ? loadError : $t('notificationsView.k6f52d8')">
            <el-table-column prop="name" :label="$t('notificationsView.k1be7ae')" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.k89b4aa')" width="160" show-overflow-tooltip><template #default="{ row }">{{ minuteToTime(row.startMinute) }} - {{ minuteToTime(row.endMinute) }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.ke35269')" min-width="200" show-overflow-tooltip><template #default="{ row }">{{ dayNames.filter((_, i) => row.days & (1 << i)).join(' ') }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.kd4e9ca')" width="88" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'" size="small">{{ row.enabled ? $t('notificationsView.k30160a') : $t('notificationsView.k8bf5c1') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column v-if="globalConfigure" :label="$t('notificationsView.kf3ea6d')" width="120">
              <template #default="{ row }">
                <el-button link type="primary" @click="openShift(row)">{{ $t('notificationsView.ka7f814') }}</el-button>
                <el-popconfirm :title="$t('notificationsView.k6e0bb2')" @confirm="removeShift(row.id)">
                  <template #reference><el-button link type="danger">{{ $t('notificationsView.k3755f5') }}</el-button></template>
                </el-popconfirm>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane :label="$t('notificationsView.kae95e7', [failedRows.length ? ` (${failedRows.length})` : ''])" name="failed">
          <div class="toolbar"><span class="tiny muted">{{ $t('notificationsView.k5882d5') }} {{ $t('designReview.retryOutboxHint') }}</span>
            <span v-if="failedMore" class="tiny" data-test="outbox-failed-limit">{{ $t('designReview.failedLimit', [FAILED_LIMIT]) }}</span>
            <el-button v-if="failedMore" :loading="failedLoadingOlder" data-test="outbox-failed-older" @click="loadOlderFailed">{{ $t('designReview2.loadOlder') }}</el-button><span class="spacer" />
            <el-button @click="loadFailed">{{ $t('notificationsView.k38108e') }}</el-button>
            <el-button type="warning" :disabled="!failedRows.length" data-test="outbox-ack-all" @click="acknowledge(null)">{{ $t('notificationsView.k9b1c0d') }}</el-button>
            <el-button type="primary" :disabled="!failedRows.length" :loading="retrying" data-test="outbox-retry-all" @click="retry(null)">{{ $t('designReview.retryOutboxAll') }}</el-button></div>
          <el-alert v-if="failedError" :title="failedError" type="error" :closable="false" show-icon data-test="notifications-failed-error" />
          <el-alert v-if="ackError" :title="ackError" type="error" :closable="false" show-icon data-test="notifications-ack-error" />
          <el-alert v-if="retryError" :title="retryError" type="error" :closable="false" show-icon data-test="notifications-retry-error" />
          <el-table :data="failedRows" :empty-text="failedError && !failedRows.length ? failedError : $t('notificationsView.kca08f2')" data-test="outbox-failed-table">
            <el-table-column :label="$t('notificationsView.k9f45b3')" min-width="200" show-overflow-tooltip><template #default="{ row }">#{{ row.alarmEventId }} {{ row.alarmMessage }}</template></el-table-column>
            <el-table-column prop="action" :label="$t('notificationsView.kd9d982')" width="90" show-overflow-tooltip />
            <el-table-column prop="attempts" :label="$t('notificationsView.kd4a97e')" width="70" show-overflow-tooltip />
            <el-table-column prop="lastError" :label="$t('notificationsView.k03af10')" min-width="220" show-overflow-tooltip />
            <el-table-column :label="$t('notificationsView.k09e8b7')" width="170" show-overflow-tooltip><template #default="{ row }">{{ row.finishedTs ? formatTime(row.finishedTs) : '--' }}</template></el-table-column>
            <el-table-column :label="$t('notificationsView.kf3ea6d')" width="160">
              <template #default="{ row }">
                <el-button link type="warning" @click="acknowledge([row.id])">{{ $t('notificationsView.kfa4d47') }}</el-button>
                <el-button link type="primary" data-test="outbox-retry-one" @click="retry([row.id])">{{ $t('designReview.retryOutbox') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>
      </el-tabs>
    </div>

    <el-dialog v-model="routeDialog.visible" :title="routeDialog.id ? $t('notificationsView.kf6f2dc') : $t('notificationsView.kb17731')" width="560px" :before-close="routeGuard.beforeClose" @keydown="routeGuard.onKey">
      <el-alert v-if="routeError" :title="routeError" type="error" :closable="false" show-icon data-test="route-save-error" />
      <el-form label-width="100px">
        <el-form-item :label="$t('notificationsView.k1be7ae')" required><el-input v-model="routeForm.name" data-test="route-name" /></el-form-item>
        <el-form-item :label="$t('notificationsView.kf3c5b9')" required>
          <el-select v-model="routeForm.channelId" style="width: 100%">
            <el-option v-for="c in channels" :key="c.id" :label="`${c.name}（${channelTypeLabels[c.type]}）`" :value="c.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.k17fc93')">
          <el-select v-model="routeForm.areaId" :clearable="globalConfigure" :placeholder="$t('notificationsView.kb3e2f6')" style="width: 100%" data-test="route-area">
            <el-option v-for="a in configurableAreas" :key="a.id" :label="a.name" :value="a.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.k224396')">
          <el-radio-group v-model="routeForm.minLevel">
            <el-radio-button value="Info">{{ $t('notificationsView.kab3656') }}</el-radio-button>
            <el-radio-button value="Warning">{{ $t('notificationsView.k5521e3') }}</el-radio-button>
            <el-radio-button value="Critical">{{ $t('notificationsView.k81ffc6') }}</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.k851d63')">
          <el-select v-model="routeForm.shiftId" clearable :placeholder="$t('notificationsView.k09c4fc')" style="width: 100%">
            <el-option v-for="s in shifts" :key="s.id" :label="`${s.name} ${minuteToTime(s.startMinute)}-${minuteToTime(s.endMinute)}`" :value="s.id" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="routeForm.channelId && routeChannelType !== 'Webhook'" :label="$t('notificationsView.k529414')">
          <el-input v-model="routeForm.recipients" type="textarea" :rows="2" :placeholder="$t('notificationsView.k48135d')" />
        </el-form-item>
        <el-form-item :label="$t('notificationsView.k2e8e70')">
          <el-switch v-model="routeEscalate" :active-text="$t('notificationsView.ka5c346')" />
          <el-input-number v-if="routeEscalate" v-model="routeEscalateMinutes" :min="1" :max="10080" style="margin-left: 12px" />
          <span v-if="routeEscalate" class="tiny muted" style="margin-left: 6px">{{ $t('notificationsView.k28bf22') }}</span>
        </el-form-item>
        <el-form-item v-if="!routeEscalate" :label="$t('notificationsView.k043f90')">
          <el-checkbox v-model="routeForm.onRaise">{{ $t('notificationsView.k9f45b3') }}</el-checkbox>
          <el-checkbox v-model="routeForm.onRecover">{{ $t('notificationsView.k79748c') }}</el-checkbox>
          <el-checkbox v-model="routeForm.includeSimulated">{{ $t('notificationsView.includeSimulated') }}</el-checkbox>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.kd4e9ca')"><el-switch v-model="routeForm.enabled" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="routeGuard.close()">{{ $t('notificationsView.k4d0b46') }}</el-button>
        <el-button type="primary" data-test="route-save" @click="saveRoute">{{ $t('notificationsView.kfadf24') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="channelDialog.visible" :title="channelDialog.id ? $t('notificationsView.k30f46b') : $t('notificationsView.k427a9b')" width="560px" :before-close="channelGuard.beforeClose" @keydown="channelGuard.onKey">
      <el-alert v-if="channelError" :title="channelError" type="error" :closable="false" show-icon data-test="channel-save-error" />
      <el-form label-width="110px">
        <el-form-item :label="$t('notificationsView.k1be7ae')" required><el-input v-model="channelForm.name" data-test="channel-name" /></el-form-item>
        <el-form-item :label="$t('notificationsView.ke4e46c')">
          <el-select v-model="channelForm.type" style="width: 100%" data-test="channel-type">
            <el-option v-for="(label, value) in channelTypeLabels" :key="value" :label="label" :value="value" />
          </el-select>
        </el-form-item>
        <el-alert type="info" :closable="false" show-icon data-test="channel-outbound-hint" :title="$t('notificationsUx.outboundHint')" />
        <template v-if="channelForm.type === 'Email'">
          <el-form-item :label="$t('notificationsView.k941346')" required><el-input v-model="channelForm.settings.host" /></el-form-item>
          <el-form-item :label="$t('notificationsView.k6cbb73')"><el-input-number v-model="channelForm.settings.port" :min="1" :max="65535" /> <el-checkbox v-model="channelForm.settings.useSsl" style="margin-left: 12px">SSL/STARTTLS</el-checkbox></el-form-item>
          <el-form-item :label="$t('notificationsView.k388b42')" required><el-input v-model="channelForm.settings.from" placeholder="scada@plant.local" /></el-form-item>
          <el-form-item :label="$t('notificationsView.k450070')"><el-input v-model="channelForm.settings.userName" /></el-form-item>
          <el-form-item :label="$t('notificationsView.k3e3f89')"><el-input v-model="channelForm.secret" type="password" show-password :placeholder="channelDialog.hasSecret ? $t('notificationsView.kc79793') : ''" autocomplete="new-password" /></el-form-item>
        </template>
        <template v-else>
          <el-alert v-if="channelForm.type === 'SmsHttp'" type="info" :closable="false" show-icon data-test="sms-payload" :title="$t('notificationsView.smsPayload')" />
          <el-form-item label="URL" required><el-input v-model="channelForm.settings.url" placeholder="https://..." data-test="channel-url" /></el-form-item>
          <el-form-item :label="$t('notificationsView.k8d89f3')"><el-input v-model="channelForm.settings.headerName" :placeholder="$t('notificationsView.k69fda5')" data-test="channel-header" /></el-form-item>
          <el-form-item :label="$t('notificationsView.kc4ad57')"><el-input v-model="channelForm.secret" type="password" show-password :placeholder="channelDialog.hasSecret ? $t('notificationsView.kc79793') : ''" autocomplete="new-password" data-test="channel-secret" /></el-form-item>
        </template>
        <el-form-item :label="$t('notificationsView.k9f6d02')"><el-input-number v-model="channelForm.settings.timeoutMs" :min="500" :max="channelForm.type === 'Email' ? 120000 : 30000" :step="500" /></el-form-item>
        <el-form-item :label="$t('notificationsView.kd4e9ca')"><el-switch v-model="channelForm.enabled" /></el-form-item>
        <el-form-item v-if="channelDialog.hasSecret" label="">
          <el-checkbox v-model="channelDialog.clearSecret">{{ $t('notificationsView.kbb965c') }}</el-checkbox>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="channelGuard.close()">{{ $t('notificationsView.k4d0b46') }}</el-button>
        <el-button type="primary" data-test="channel-save" @click="saveChannel">{{ $t('notificationsView.kfadf24') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="shiftDialog.visible" :title="shiftDialog.id ? $t('notificationsView.kf339ae') : $t('notificationsView.k724c0a')" width="480px" :before-close="shiftGuard.beforeClose" @keydown="shiftGuard.onKey">
      <el-alert v-if="shiftError" :title="shiftError" type="error" :closable="false" show-icon data-test="shift-save-error" />
      <el-form label-width="80px">
        <el-form-item :label="$t('notificationsView.k1be7ae')" required><el-input v-model="shiftForm.name" /></el-form-item>
        <el-form-item :label="$t('notificationsView.k89b4aa')">
          <el-time-select v-model="shiftStart" start="00:00" end="23:30" step="00:30" style="width: 120px" />
          <span style="margin: 0 8px">{{ $t('notificationsView.k43401e') }}</span>
          <el-time-select v-model="shiftEnd" start="00:00" end="23:30" step="00:30" style="width: 120px" />
        </el-form-item>
        <el-form-item :label="$t('notificationsView.ke35269')">
          <el-checkbox-group v-model="shiftDays">
            <el-checkbox v-for="(d, i) in dayNames" :key="i" :value="i">{{ d }}</el-checkbox>
          </el-checkbox-group>
        </el-form-item>
        <el-form-item :label="$t('notificationsView.kd4e9ca')"><el-switch v-model="shiftForm.enabled" /></el-form-item>
        <div class="tiny muted">{{ $t('notificationsView.k63b715') }}</div>
      </el-form>
      <template #footer>
        <el-button @click="shiftGuard.close()">{{ $t('notificationsView.k4d0b46') }}</el-button>
        <el-button type="primary" @click="saveShift">{{ $t('notificationsView.kfadf24') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref, toRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus } from '@element-plus/icons-vue'
import { areaApi, notificationApi, type OutboxFailure } from '../api'
import { continueFrom, errorMessage } from '../api/http'
import { useEditDialog } from '../composables/useEditDialog'
import { useAuthStore } from '../stores/auth'
import type { Area, DutyShift, NotificationChannel, NotificationChannelInput, NotificationRoute } from '../types'
import { channelTypeLabels, formatTime, levelLabel, minuteToTime, timeToMinute } from '../utils'
import { can, canGlobal } from '../access/policies'
import { tr } from '../i18n'

const auth = useAuthStore()
const globalConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const canRoute = (areaId: number | null) => areaId == null ? globalConfigure.value : can(auth.user, 'Configure', areaId)
const pageRoute = useRoute()
const pageRouter = useRouter()
const notificationTabs = ['routes', 'channels', 'shifts', 'failed'] as const
const tab = ref<(typeof notificationTabs)[number]>(notificationTabs.includes(pageRoute.query.tab as (typeof notificationTabs)[number]) ? pageRoute.query.tab as (typeof notificationTabs)[number] : 'routes')
watch(tab, value => {
  if (pageRoute.query.tab !== value) void pageRouter.replace({ query: { ...pageRoute.query, tab: value } })
})
watch(() => pageRoute.query.tab, value => {
  if (typeof value === 'string' && (notificationTabs as readonly string[]).includes(value) && tab.value !== value) {
    tab.value = value as (typeof notificationTabs)[number]
  }
})
const dayNames = [tr('notificationsView.kc34057'), tr('notificationsView.k792c34'), tr('notificationsView.k8f0344'), tr('notificationsView.k254556'), tr('notificationsView.k18f1fd'), tr('notificationsView.k4344fc'), tr('notificationsView.kf0c619')]
const loading = ref(true)
const loadError = ref(''), actionError = ref(''), routeError = ref(''), channelError = ref(''), shiftError = ref('')
const routes = ref<NotificationRoute[]>([])
const channels = ref<NotificationChannel[]>([])
const shifts = ref<DutyShift[]>([])
const areas = ref<Area[]>([])
const areasError = ref('')
const configurableAreas = computed(() => areas.value.filter(a => can(auth.user, 'Configure', a.id)))

const routeDialog = reactive({ visible: false, id: 0 })
const emptyRoute = (): Omit<NotificationRoute, 'id'> => ({ name: '', enabled: true, channelId: 0, areaId: null, minLevel: 'Warning', shiftId: null, recipients: '', onRaise: true, onRecover: false, escalateAfterMinutes: null, includeSimulated: false, revision: undefined })
const routeForm = reactive(emptyRoute())
const routeEscalate = ref(false)
const routeEscalateMinutes = ref(15)
// Webhook 的请求体不使用收件人；仅邮件和短信网关需要填写。
const routeChannelType = computed(() => channels.value.find(c => c.id === routeForm.channelId)?.type ?? '')

const channelDialog = reactive({ visible: false, id: 0, hasSecret: false, clearSecret: false })
function outboundMessage(message: string): string {
  const advice = tr('notificationsUx.outboundAdvice')
  if (message.includes(advice) || !message.includes('NotificationTargetAllowlist')) return message
  return `${message} ${advice}`
}

function outboundError(error: unknown, fallback: string): string {
  return outboundMessage(errorMessage(error, fallback))
}

const emptyChannel = (): NotificationChannelInput => ({ name: '', type: 'Webhook', enabled: true, settings: { port: 25, useSsl: false, timeoutMs: 5000, url: '', host: '', from: '', userName: '', headerName: '' }, secret: '', revision: undefined })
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
    loadError.value = errorMessage(error, tr('notificationsView.k24bf56'))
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
    ElMessage.success(tr('notificationsView.kcdfab9'))
    routeDialog.visible = false
    await load()
  } catch (error) {
    routeError.value = errorMessage(error, tr('notificationsView.k40525a'))
  } finally { saving.value = false }
}

async function removeRoute(id: number): Promise<void> {
  actionError.value = ''
  try {
    await notificationApi.removeRoute(id)
    actionError.value = ''
    await load()
  } catch (error) {
    actionError.value = errorMessage(error, tr('notificationsView.k72250c'))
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
  const input: NotificationChannelInput = { ...channelForm, settings: { ...channelForm.settings }, secret }
  channelError.value = ''
  try {
    if (channelDialog.id) await notificationApi.updateChannel(channelDialog.id, input)
    else await notificationApi.createChannel(input)
    channelError.value = ''
    ElMessage.success(tr('notificationsView.kcdfab9'))
    channelDialog.visible = false
    await load()
  } catch (error) {
    channelError.value = outboundError(error, tr('notificationsView.k40525a'))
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
        recipients = (await ElMessageBox.prompt(tr('notificationsView.kbf93ab'), tr('notificationsView.ka79500', [channel.name]))).value
      } catch { return }
    }
    try {
      actionError.value = ''
      const result = await notificationApi.testChannel(channel.id, recipients)
      if (result.success) { actionError.value = ''; ElMessage.success(tr('notificationsView.k09b30e')) }
      else actionError.value = outboundMessage(result.message || tr('notificationsView.k4184cd'))
    } catch (error) {
      actionError.value = outboundError(error, tr('notificationsView.k4184cd'))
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
    actionError.value = errorMessage(error, tr('notificationsView.k72250c'))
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
    ElMessage.success(tr('notificationsView.kcdfab9'))
    shiftDialog.visible = false
    await load()
  } catch (error) {
    shiftError.value = errorMessage(error, tr('notificationsView.k40525a'))
  } finally { saving.value = false }
}

async function removeShift(id: number): Promise<void> {
  actionError.value = ''
  try {
    await notificationApi.removeShift(id)
    actionError.value = ''
    await load()
  } catch (error) {
    actionError.value = errorMessage(error, tr('notificationsView.k72250c'))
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
  catch (e) { failedError.value = errorMessage(e, tr('notificationsView.kdbc902')) }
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
    try { await ElMessageBox.confirm(message, tr('notificationsView.k9b1c0d'), { type: 'warning' }) } catch { return }
  }
  ackError.value = ''
  try {
    let acknowledged = 0
    for (let index = 0; index < targets.length; index += FAILED_LIMIT) {
      const result = await notificationApi.acknowledge(targets.slice(index, index + FAILED_LIMIT))
      acknowledged += result.acknowledged
    }
    ackError.value = ''
    ElMessage.success(tr('notificationsView.k76339f', [acknowledged])); await loadFailed()
  } catch (e) { ackError.value = errorMessage(e, tr('notificationsView.k09e424')) }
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
  try {
    let retried = 0, skipped = 0
    for (let index = 0; index < targets.length; index += FAILED_LIMIT) {
      const result = await notificationApi.retry(targets.slice(index, index + FAILED_LIMIT))
      retried += result.retried
      skipped += result.skipped
    }
    ElMessage.success(tr('designReview.retryOutboxSuccess', [retried, skipped])); await loadFailed()
  } catch (e) { retryError.value = errorMessage(e, tr('designReview.retryOutboxAll')) }
  finally { retrying.value = false }
}
onMounted(() => { void load(); void loadFailed() })
</script>
