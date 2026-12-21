<template>
  <div class="page">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('channelsView.title') }}</h3>
        <span class="spacer" />
        <el-button :icon="Refresh" :loading="loading" data-test="channel-refresh" @click="load">{{ $t('channelsView.refresh') }}</el-button>
        <el-button v-if="canConfigure" type="primary" :icon="Plus" :disabled="loading" data-test="channel-add" @click="openCreate">{{ $t('channelsView.add') }}</el-button>
      </div>
      <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="channel-load-error" />
      <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="channel-action-error" />
      <p class="tiny muted">{{ $t('channelsView.hint') }}</p>
      <el-table :data="channels" v-loading="loading" row-key="id" size="small" :empty-text="$t('channelsView.empty')" data-test="channel-table">
        <el-table-column :label="$t('channelsView.name')" min-width="180" show-overflow-tooltip>
          <template #default="{ row }">
            <strong>#{{ row.id }} · {{ row.name }}</strong>
            <div v-if="row.description" class="tiny muted">{{ row.description }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('channelsView.protocol')" width="180" show-overflow-tooltip><template #default="{ row }">{{ protocolLabel(row.protocol) }}</template></el-table-column>
        <el-table-column :label="$t('channelsView.endpoint')" min-width="220" show-overflow-tooltip>
          <template #default="{ row }"><code class="digest">{{ endpointOf(row) }}</code></template>
        </el-table-column>
        <el-table-column :label="$t('channelsView.devices')" width="110" show-overflow-tooltip>
          <template #default="{ row }">
            <el-popover v-if="row.deviceCount > 0" trigger="click" placement="left" :width="380">
              <template #reference>
                <el-button link type="primary" data-test="channel-device-count">{{ row.deviceCount }}</el-button>
              </template>
              <div class="device-list">
                <strong>{{ $t('channelsView.deviceListTitle') }}</strong>
                <div v-for="device in row.devices" :key="device.deviceId" class="device-row">
                  <span>
                    {{ device.name }}
                    <span class="tiny muted">#{{ device.deviceId }} · {{ $t('channelsView.stationValue', [device.station]) }}</span>
                  </span>
                  <span class="device-roles">
                    <el-tag v-if="device.primary" size="small">{{ $t('channelsView.deviceRolePrimary') }}</el-tag>
                    <el-tag v-if="device.standby" size="small" type="warning">{{ $t('channelsView.deviceRoleStandby') }}</el-tag>
                  </span>
                </div>
                <p class="tiny muted">{{ $t('channelsView.deviceListHint') }}</p>
              </div>
            </el-popover>
            <span v-else class="muted">0</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('channelsView.enabled')" width="90" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'info'" size="small">
              {{ row.enabled ? $t('channelsView.on') : $t('channelsView.off') }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column v-if="canConfigure" :label="$t('channelsView.actions')" width="210" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" data-test="channel-diagnostics" @click="openStats(row)">{{ $t('channelsView.diag') }}</el-button>
            <el-button link type="primary" :disabled="busy" data-test="channel-edit" @click="openEdit(row)">{{ $t('channelsView.edit') }}</el-button>
            <el-button link type="danger" :disabled="busy" data-test="channel-delete" @click="remove(row)">{{ $t('channelsView.delete') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
    </div>

    <el-dialog v-model="statsVisible" :title="$t('channelsView.diagTitle')" width="1040px" @closed="onStatsClosed">
      <div v-loading="statsLoading" data-test="channel-diagnostics">
        <el-alert v-if="statsError" :title="statsErrorTitle" type="error" :closable="false" show-icon />
        <template v-if="stats">
          <p class="tiny muted">{{ stats.name }} · <code class="digest">{{ stats.endpoint }}</code></p>
          <p class="tiny muted" data-test="channel-diag-captured">
            {{ $t('channelsView.diagObserver', [stats.observer || '--']) }} · {{ $t('channelsView.diagCapturedAt', [formatTime(stats.capturedTs)]) }}
          </p>
          <el-descriptions :column="3" border size="small">
            <el-descriptions-item :label="$t('channelsView.diagConnection')">
              <template v-if="statsObserved">
                <el-tag :type="stats.connected ? 'success' : 'info'" size="small">
                  {{ stats.connected ? $t('channelsView.diagConnected') : $t('channelsView.diagDisconnected') }}
                </el-tag>
                <span class="tiny muted"> · {{ stats.leaseCount }} / {{ stats.connections }}</span>
              </template>
              <el-tag v-else type="info" size="small" data-test="channel-diag-unobserved">{{ $t('channelsView.diagNoObservation') }}</el-tag>
            </el-descriptions-item>
            <el-descriptions-item :label="$t('channelsView.diagTransactions')">{{ statsObserved ? stats.transactions : '--' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('channelsView.diagBusy')">{{ statsObserved ? `${stats.busyPercent}%` : '--' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('channelsView.diagWaitAvg')">{{ statsObserved ? `${stats.waitAvgMs} ms` : '--' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('channelsView.diagWaitMax')">{{ statsObserved ? `${stats.waitMaxMs} ms` : '--' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('channelsView.diagContended')">{{ statsObserved ? stats.slowQueues : '--' }}</el-descriptions-item>
            <el-descriptions-item :label="$t('channelsView.diagTopTimeout')" :span="3">
              <template v-if="statsObserved && stats.topTimeoutContributor">
                <strong data-test="channel-diag-top-timeout">{{ stats.topTimeoutContributor.deviceName }}</strong>
                <span class="tiny muted"> #{{ stats.topTimeoutContributor.deviceId }} · </span>
                {{ $t('channelsView.diagTopTimeoutDetail', [stats.topTimeoutContributor.timeouts, stats.topTimeoutContributor.timeoutMs, stats.topTimeoutContributor.timeoutSharePercent]) }}
              </template>
              <template v-else>{{ statsObserved ? $t('channelsView.diagNoTimeout') : '--' }}</template>
            </el-descriptions-item>
            <el-descriptions-item :label="$t('channelsView.diagLastError')" :span="3">
              {{ statsObserved ? (stats.lastError ?? $t('channelsView.diagNoError')) : '--' }}
            </el-descriptions-item>
          </el-descriptions>
          <p v-if="!statsObserved" class="tiny muted" data-test="channel-diag-unobserved-hint">{{ $t('channelsView.diagNoObservationHint') }}</p>
          <el-table v-if="statsObserved" :data="stats.members" size="small" class="member-table" :empty-text="$t('channelsView.diagEmpty')">
            <el-table-column :label="$t('channelsView.diagMember')" min-width="170" show-overflow-tooltip>
              <template #default="{ row }">
                {{ row.deviceName }} <span class="tiny muted">#{{ row.deviceId }} · {{ row.station }}</span>
              </template>
            </el-table-column>
            <el-table-column prop="transactions" :label="$t('channelsView.diagTransactions')" width="80" />
            <el-table-column :label="$t('channelsView.diagBusyAvg')" width="100">
              <template #default="{ row }">{{ row.busyAvgMs }} ms</template>
            </el-table-column>
            <el-table-column prop="waitAvgMs" :label="$t('channelsView.diagWaitAvg')" width="100" />
            <el-table-column prop="waitMaxMs" :label="$t('channelsView.diagWaitMax')" width="100" />
            <el-table-column :label="$t('channelsView.diagShare')" width="85">
              <template #default="{ row }">{{ row.busySharePercent }}%</template>
            </el-table-column>
            <el-table-column prop="slowQueues" :label="$t('channelsView.diagContended')" width="90" />
            <el-table-column prop="timeouts" :label="$t('channelsView.diagTimeouts')" width="80" />
            <el-table-column :label="$t('channelsView.diagTimeoutMs')" width="100">
              <template #default="{ row }">{{ row.timeoutMs }} ms</template>
            </el-table-column>
            <el-table-column prop="failures" :label="$t('channelsView.diagFailures')" width="80" />
          </el-table>
          <template v-if="statsObserved && stats.scanCycles && stats.scanCycles.length">
            <h4 class="diag-section-title">{{ $t('channelsView.diagScanCycles') }}</h4>
            <el-table :data="stats.scanCycles" size="small" class="member-table" data-test="channel-diag-scan-cycles">
              <el-table-column :label="$t('channelsView.diagScanCycle')" width="100">
                <template #default="{ row }">{{ row.intervalMs }} ms</template>
              </el-table-column>
              <el-table-column prop="deviceCount" :label="$t('channelsView.diagDevices')" width="75" />
              <el-table-column prop="samples" :label="$t('channelsView.diagSamples')" width="80" />
              <el-table-column :label="$t('channelsView.diagActualAvg')" width="100">
                <template #default="{ row }">{{ row.avgMs }} ms</template>
              </el-table-column>
              <el-table-column :label="$t('channelsView.diagActualP95')" width="100">
                <template #default="{ row }">{{ row.p95Ms }} ms</template>
              </el-table-column>
              <el-table-column :label="$t('channelsView.diagActualMax')" width="100">
                <template #default="{ row }">{{ row.maxMs }} ms</template>
              </el-table-column>
              <el-table-column prop="failures" :label="$t('channelsView.diagFailures')" width="80" />
              <el-table-column :label="$t('channelsView.diagSlowestDevices')" min-width="220" show-overflow-tooltip>
                <template #default="{ row }">{{ scanSlowestDevices(row) }}</template>
              </el-table-column>
            </el-table>
            <p class="tiny muted">{{ $t('channelsView.diagScanCyclesHint') }}</p>
          </template>
          <p class="tiny muted">{{ $t('channelsView.diagHint') }}</p>
        </template>
      </div>
      <template #footer>
        <el-button :loading="statsLoading" data-test="channel-diagnostics-refresh" @click="refreshStats">{{ $t('channelsView.refresh') }}</el-button>
        <el-button @click="statsVisible = false">{{ $t('channelsView.close') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="dialogVisible" :title="editingId ? $t('channelsView.editTitle') : $t('channelsView.addTitle')" width="560px" :close-on-click-modal="false" :close-on-press-escape="!busy" :show-close="!busy">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon data-test="channel-save-error" />
      <el-form label-width="120px" :disabled="busy" @submit.prevent="save">
        <el-form-item :label="$t('channelsView.name')" required>
          <el-input v-model="form.name" maxlength="100" show-word-limit data-test="channel-name" :placeholder="$t('channelsView.namePlaceholder')" />
        </el-form-item>
        <el-form-item :label="$t('channelsView.description')">
          <el-input v-model="form.description" maxlength="500" show-word-limit data-test="channel-description" />
        </el-form-item>
        <el-form-item :label="$t('channelsView.protocol')" required>
          <el-select v-model="form.protocol" style="width: 100%" data-test="channel-protocol">
            <el-option v-for="protocol in protocols" :key="protocol" :label="protocolLabel(protocol)" :value="protocol" />
          </el-select>
        </el-form-item>
        <template v-if="usesSerial">
          <el-form-item :label="$t('channelsView.serialPort')" required><el-input v-model="form.serialPort" data-test="channel-serial" placeholder="COM3" /></el-form-item>
          <div class="serial-row">
            <el-form-item :label="$t('channelsView.baudRate')" class="serial-row-item">
              <el-input-number v-model="form.baudRate" :min="300" :max="921600" style="width: 100%" />
            </el-form-item>
            <el-form-item :label="$t('channelsView.dataBits')" class="serial-row-item">
              <el-select v-model="form.dataBits" style="width: 100%" data-test="channel-data-bits">
                <el-option v-for="bits in dataBitOptions" :key="bits" :label="String(bits)" :value="bits" />
              </el-select>
            </el-form-item>
          </div>
          <el-form-item :label="$t('channelsView.parity')">
            <el-select v-model="form.parity">
              <el-option :label="$t('channelsView.parityNone')" value="None" />
              <el-option :label="$t('channelsView.parityOdd')" value="Odd" />
              <el-option :label="$t('channelsView.parityEven')" value="Even" />
            </el-select>
          </el-form-item>
          <el-form-item :label="$t('channelsView.stopBits')">
            <el-select v-model="form.stopBits"><el-option label="1" value="One" /><el-option label="2" value="Two" /></el-select>
          </el-form-item>
          <p class="tiny muted serial-digest" data-test="channel-serial-digest">{{ $t('channelsView.serialCombination', [serialDigest]) }}</p>
        </template>
        <template v-else>
          <el-form-item :label="$t('channelsView.host')" required><el-input v-model="form.host" data-test="channel-host" placeholder="192.168.1.10" /></el-form-item>
          <el-form-item :label="$t('channelsView.port')" required><el-input-number v-model="form.port" :min="1" :max="65535" /></el-form-item>
        </template>
        <el-form-item :label="$t('channelsView.timeout')"><el-input-number v-model="form.timeoutMs" :min="100" :max="60000" :step="500" /></el-form-item>
        <el-form-item :label="$t('channelsView.enabled')"><el-switch v-model="form.enabled" data-test="channel-enabled" /></el-form-item>
      </el-form>
      <p class="tiny muted">{{ $t('channelsView.authority') }}</p>
      <template #footer>
        <el-button :disabled="busy" @click="dialogVisible = false">{{ $t('channelsView.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="channel-save" @click="save">{{ $t('channelsView.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, h, onMounted, reactive, ref } from 'vue'
import { ElMessageBox } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  channelApi, channelProtocols, channelUsesSerial,
  type ChannelInfo, type ChannelInput, type ChannelScanCycleLatency, type ChannelStatistics
} from '../api/channels'
import {
  channelCommunicationChanges, standbyOnlyCount,
  type ChannelCommunicationChange, type ChannelCommunicationField
} from '../composables/channelImpact'
import { protocolLabel } from '../protocols'
import { useAuthStore } from '../stores/auth'
import { errorMessage } from '../api/http'
import { canGlobal } from '../access/policies'
import { formatTime } from '../utils'
import { tr } from '../i18n'

const auth = useAuthStore()
const canConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const protocols = channelProtocols
const dataBitOptions = [5, 6, 7, 8]

const channels = ref<ChannelInfo[]>([])
const loading = ref(false)
const busy = ref(false)
const loadError = ref('')
const actionError = ref('')
const formError = ref('')
const dialogVisible = ref(false)
const editingId = ref<number | null>(null)
const editBaseline = ref<ChannelInput | null>(null)

// 总线诊断：共享链路的瓶颈是"链路占用时间"，所以看的是排队与占用，不是连接数。
const statsVisible = ref(false)
const statsLoading = ref(false)
const statsError = ref('')
const stats = ref<ChannelStatistics | null>(null)
const statsChannelId = ref<number | null>(null)
let statsRequestSeq = 0

const emptyForm = (): ChannelInput => ({
  name: '', protocol: 'ModbusTcp', description: '',
  host: '127.0.0.1', port: 502, serialPort: 'COM1',
  baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One',
  timeoutMs: 3000, enabled: true
})
const form = reactive<ChannelInput>(emptyForm())
const usesSerial = computed(() => channelUsesSerial(form.protocol))
const serialDigest = computed(() =>
  `${form.serialPort || '--'} · ${form.baudRate} / ${form.dataBits} / ${form.parity} / ${form.stopBits === 'One' ? '1' : '2'}`
)
// 旧后端没有 observed 字段时按有观测处理，避免把真实数据误标成“暂无观测”。
const statsObserved = computed(() => stats.value?.observed !== false)
function scanSlowestDevices(row: ChannelScanCycleLatency): string {
  return row.members.map(member => `${member.deviceName} ${member.p95Ms} ms`).join(' · ')
}
const statsErrorTitle = computed(() => {
  if (!statsError.value) return ''
  if (!stats.value) return statsError.value
  return `${statsError.value} · ${tr('channelsView.diagStale', [formatTime(stats.value.capturedTs)])}`
})

const communicationFieldLabels: Record<ChannelCommunicationField, string> = {
  protocol: 'channelsView.protocol',
  host: 'channelsView.host',
  port: 'channelsView.port',
  serialPort: 'channelsView.serialPort',
  baudRate: 'channelsView.baudRate',
  dataBits: 'channelsView.dataBits',
  parity: 'channelsView.parity',
  stopBits: 'channelsView.stopBits',
  timeoutMs: 'channelsView.timeout',
  enabled: 'channelsView.enabled'
}

function endpointOf(row: ChannelInfo): string {
  return channelUsesSerial(row.protocol)
    ? `${row.serialPort} · ${row.baudRate}/${row.dataBits}/${row.parity}/${row.stopBits}`
    : `${row.host}:${row.port}`
}

function fieldLabel(field: ChannelCommunicationField): string {
  return tr(communicationFieldLabels[field])
}

function changeValue(field: ChannelCommunicationField, value: string | number | boolean): string {
  switch (field) {
    case 'protocol': return protocolLabel(String(value))
    case 'parity': return value === 'None' ? tr('channelsView.parityNone')
      : value === 'Odd' ? tr('channelsView.parityOdd') : tr('channelsView.parityEven')
    case 'stopBits': return value === 'One' ? '1' : '2'
    case 'enabled': return value ? tr('channelsView.on') : tr('channelsView.off')
    default: return String(value)
  }
}

async function confirmSharedChange(channel: ChannelInfo, changes: ChannelCommunicationChange[]): Promise<boolean> {
  const lines = changes.map(change => tr('channelsView.applyChange', [
    fieldLabel(change.field), changeValue(change.field, change.before), changeValue(change.field, change.after)
  ]))
  lines.push(tr('channelsView.applyDevices', [String(channel.deviceCount), String(standbyOnlyCount(channel.devices ?? []))]))
  try {
    await ElMessageBox.confirm(
      h('div', { class: 'channel-impact' }, [
        h('p', tr('channelsView.applyIntro')),
        h('ul', lines.map(line => h('li', line)))
      ]),
      tr('channelsView.applyTitle'),
      { type: 'warning', confirmButtonText: tr('channelsView.applyConfirm'), cancelButtonText: tr('channelsView.cancel') }
    )
    return true
  } catch {
    return false
  }
}

async function load(): Promise<void> {
  loading.value = true
  try {
    channels.value = await channelApi.list()
    loadError.value = ''
  } catch (error) {
    loadError.value = errorMessage(error, tr('channelsView.loadFail'))
  } finally {
    loading.value = false
  }
}

function openCreate(): void {
  editingId.value = null
  editBaseline.value = null
  Object.assign(form, emptyForm())
  formError.value = ''
  dialogVisible.value = true
}

function openEdit(row: ChannelInfo): void {
  editingId.value = row.id
  Object.assign(form, {
    name: row.name, protocol: row.protocol, description: row.description,
    host: row.host, port: row.port, serialPort: row.serialPort,
    baudRate: row.baudRate, dataBits: row.dataBits, parity: row.parity, stopBits: row.stopBits,
    timeoutMs: row.timeoutMs, enabled: row.enabled, revision: row.revision
  })
  editBaseline.value = { ...form }
  formError.value = ''
  dialogVisible.value = true
}

async function save(): Promise<void> {
  if (busy.value) return
  if (!form.name.trim()) { formError.value = tr('channelsView.nameRequired'); return }
  const editing = editingId.value ? channels.value.find(x => x.id === editingId.value) : undefined
  const changes = editBaseline.value ? channelCommunicationChanges(editBaseline.value, { ...form }) : []
  // 通信参数会回写到成员设备和备用路径；只有确实影响设备时才打断保存，改名称/备注不弹。
  if (editing && editing.deviceCount > 0 && changes.length > 0 && !await confirmSharedChange(editing, changes)) return
  busy.value = true
  formError.value = ''
  try {
    if (editingId.value) await channelApi.update(editingId.value, { ...form })
    else await channelApi.create({ ...form })
    dialogVisible.value = false
    await load()
  } catch (error) {
    formError.value = errorMessage(error, tr('channelsView.saveFail'))
  } finally {
    busy.value = false
  }
}

async function remove(row: ChannelInfo): Promise<void> {
  if (busy.value) return
  // 删除会让通道上的设备失去连接来源，必须先告知影响面再确认。
  if (row.deviceCount > 0) {
    const names = (row.devices ?? []).slice(0, 3).map(device => device.name).join('、')
    actionError.value = names ? tr('channelsView.deleteBlockedNames', [names]) : tr('channelsView.deleteBlocked')
    return
  }
  try {
    await ElMessageBox.confirm(tr('channelsView.deleteConfirm', [row.name]), tr('channelsView.delete'), { type: 'warning' })
  } catch { return }
  busy.value = true
  actionError.value = ''
  try {
    await channelApi.remove(row.id)
    await load()
  } catch (error) {
    actionError.value = errorMessage(error, tr('channelsView.deleteFail'))
  } finally {
    busy.value = false
  }
}

async function openStats(row: ChannelInfo): Promise<void> {
  statsChannelId.value = row.id
  stats.value = null
  statsError.value = ''
  statsVisible.value = true
  await refreshStats()
}

function onStatsClosed(): void {
  // 关闭后让在途响应失效，避免迟到数据写回下一次打开的弹窗。
  statsRequestSeq++
  statsChannelId.value = null
  stats.value = null
  statsError.value = ''
  statsLoading.value = false
}

async function refreshStats(): Promise<void> {
  const id = statsChannelId.value
  if (id == null) return
  const request = ++statsRequestSeq
  statsLoading.value = true
  try {
    const result = await channelApi.diagnostics(id)
    // 只接收当前通道的最新请求：快速切换 A→B 时，A 的迟到响应不能覆盖 B。
    if (request !== statsRequestSeq || statsChannelId.value !== id) return
    stats.value = result
    statsError.value = ''
  } catch (error) {
    if (request !== statsRequestSeq || statsChannelId.value !== id) return
    statsError.value = errorMessage(error, tr('channelsView.diagLoadFail'))
  } finally {
    if (request === statsRequestSeq) statsLoading.value = false
  }
}

onMounted(load)
</script>

<style scoped>
.member-table { margin-top: 12px; }
.diag-section-title { margin: 16px 0 4px; font-size: 13px; }
.device-list { display: flex; flex-direction: column; gap: 8px; }
.device-row { display: flex; justify-content: space-between; gap: 8px; align-items: baseline; }
.device-roles { display: inline-flex; gap: 4px; flex-shrink: 0; }
.serial-row { display: flex; gap: 12px; }
.serial-row-item { flex: 1; }
.serial-digest { margin: -6px 0 14px 120px; }
.channel-impact ul { margin: 8px 0; padding-left: 20px; }
.channel-impact p { margin: 0; }
</style>
