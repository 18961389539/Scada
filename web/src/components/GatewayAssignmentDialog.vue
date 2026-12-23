<template>
  <el-dialog v-model="visible" :title="phase === 'verify' ? $t('gatewayAssignmentDialog.migrationProgress') : $t('gatewayAssignmentDialog.changeCollectionSite')" width="620px" :close-on-click-modal="false">
    <div v-if="phase === 'form'" v-loading="loading">
      <el-alert v-if="error" :title="error" type="error" :closable="false" />
      <template v-if="source">
        <el-descriptions :column="1" border>
          <el-descriptions-item :label="$t('gatewayAssignmentDialog.device')">#{{ source.deviceId }} · {{ source.deviceName }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewayAssignmentDialog.configuredPath')">{{ formatGateway(source.gatewayId, source.gatewayName) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewayAssignmentDialog.activePath')">
            {{ formatGateway(source.activeGatewayId === undefined ? source.gatewayId : source.activeGatewayId, source.activeGatewayName ?? (source.activeGatewayId === source.gatewayId ? source.gatewayName : null)) }}
          </el-descriptions-item>
        </el-descriptions>
        <el-alert :type="source.canMove ? 'info' : 'warning'" :closable="false" :title="source.blockReason ?? $t('gatewayAssignmentDialog.migrationPrerequisitesMetTheyChecked')" />
        <el-form label-width="95px" style="margin-top: 20px" @submit.prevent><el-form-item :label="$t('gatewayAssignmentDialog.targetSite')">
          <el-select v-model="target" :aria-label="$t('gatewayAssignmentDialog.targetCollectionSite')" style="width: 100%" :disabled="saving || !source.canMove">
            <el-option :value="0" :label="$t('gatewayAssignmentDialog.centerLocal')" />
            <el-option v-for="gateway in gateways" :key="gateway.id" :value="gateway.id" :disabled="!gateway.enabled" :label="$t('gatewayAssignmentDialog.gateway', [gateway.id, gateway.name, gateway.enabled ? '' : $t('gatewayAssignmentDialog.disabled')])" />
          </el-select>
        </el-form-item></el-form>
      </template>
    </div>
    <div v-else data-test="gateway-migration-progress">
      <el-alert :type="verify.firstDataTs ? 'success' : 'warning'" :closable="false" show-icon :title="migrationNotice" />
      <el-descriptions :column="1" border style="margin-top: 12px">
        <el-descriptions-item :label="$t('gatewayAssignmentDialog.device')">#{{ props.deviceId }} · {{ verify.assignment?.deviceName ?? source?.deviceName ?? '' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewayAssignmentDialog.newCollectionSite')">{{ verifyTargetLabel }}</el-descriptions-item>
      </el-descriptions>
      <el-alert v-if="verify.error" :title="verify.error" type="error" :closable="false" show-icon data-test="gateway-migration-progress-error" />
      <el-steps direction="vertical" :active="verifyActive" style="margin-top: 14px">
        <el-step :title="$t('gatewayAssignmentDialog.stepOwnershipUpdated')" status="finish" :description="$t('gatewayAssignmentDialog.stepOwnershipUpdatedHint')" />
        <el-step :title="$t('gatewayAssignmentDialog.stepGatewayConfirmed')" :status="verify.gatewayConfirmed ? 'finish' : verify.loading ? 'process' : 'wait'" :description="gatewayConfirmHint" />
        <el-step :title="verify.assignment?.enabled ? $t('gatewayAssignmentDialog.stepEnabled') : $t('gatewayAssignmentDialog.stepWaitEnable')" :status="verify.assignment?.enabled ? 'finish' : 'wait'" :description="$t('gatewayAssignmentDialog.stepWaitEnableHint')" />
        <el-step :title="$t('gatewayAssignmentDialog.stepFirstData')" :status="verify.firstDataTs ? 'finish' : 'wait'" :description="verify.firstDataTs ? $t('gatewayAssignmentDialog.stepFirstDataAt', [time(verify.firstDataTs)]) : $t('gatewayAssignmentDialog.stepFirstDataHint')" />
      </el-steps>
      <div class="toolbar" style="margin-top: 12px">
        <span class="spacer" />
        <el-button :loading="verify.loading" data-test="gateway-migration-refresh" @click="loadVerify()">{{ $t('gatewayAssignmentDialog.refreshMigrationProgress') }}</el-button>
      </div>
    </div>
    <template #footer>
      <template v-if="phase === 'form'">
        <el-button :disabled="saving" @click="load(false)">{{ $t('gatewayAssignmentDialog.refreshMigrationConditions') }}</el-button>
        <el-button :disabled="saving" @click="visible = false">{{ $t('gatewayAssignmentDialog.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" :disabled="loading || !fresh || !targetAllowed || !source?.canMove || target === (source.gatewayId ?? 0)" @click="save">{{ $t('gatewayAssignmentDialog.saveCollectionSite') }}</el-button>
      </template>
      <el-button v-else type="primary" @click="visible = false">{{ $t('gatewayAssignmentDialog.close') }}</el-button>
    </template>
  </el-dialog>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { gatewayApi, type GatewayAssignment, type GatewayInfo } from '../api/gateways'
import { healthApi } from '../api'
import { errorMessage } from '../api/http'
import { formatTime } from '../utils'
import { tr } from '../i18n'
const visible = defineModel<boolean>({ required: true })
const props = defineProps<{ deviceId: number; suggestedGatewayId?: number }>()
const emit = defineEmits<{ changed: [] }>()
const source = ref<GatewayAssignment | null>(null), gateways = ref<GatewayInfo[]>([]), target = ref(0)
const loading = ref(false), saving = ref(false), error = ref('')
const fresh = ref(false), targetAllowed = computed(() => target.value === 0 || gateways.value.some(x => x.id === target.value && x.enabled))
let generation = 0, controller: AbortController | undefined, alive = true
const phase = ref<'form' | 'verify'>('form'), verifyTarget = ref(0)
const verify = ref({ assignment: null as GatewayAssignment | null, gatewayConfirmed: false, firstDataTs: 0, error: '', loading: false })
const verifyActive = computed(() => 1 + (verify.value.gatewayConfirmed ? 1 : 0) + (verify.value.assignment?.enabled ? 1 : 0) + (verify.value.firstDataTs ? 1 : 0))
const verifyTargetLabel = computed(() => verifyTarget.value === 0
  ? tr('gatewayAssignmentDialog.centerLocal')
  : tr('gatewayAssignmentDialog.gateway2', [verifyTarget.value, gateways.value.find(x => x.id === verifyTarget.value)?.name ?? '']))
const gatewayConfirmHint = computed(() => verifyTarget.value === 0
  ? tr('gatewayAssignmentDialog.stepGatewayLocalHint')
  : verify.value.gatewayConfirmed ? tr('gatewayAssignmentDialog.stepGatewayConfirmedHint') : tr('gatewayAssignmentDialog.stepGatewayPendingHint'))
const migrationNotice = computed(() => verify.value.firstDataTs
  ? tr('gatewayAssignmentDialog.migrationAccepted')
  : verify.value.assignment?.enabled ? tr('gatewayAssignmentDialog.migrationEnabledWaitingData') : tr('gatewayAssignmentDialog.migrationNotComplete'))
let verifySeq = 0, verifyTimer: number | undefined
function formatGateway(id: number | null | undefined, name: string | null | undefined): string {
  return id == null ? tr('gatewayAssignmentDialog.centerLocal') : tr('gatewayAssignmentDialog.gateway2', [id, name ?? ''])
}
function time(ts: number): string { return ts > 0 ? formatTime(ts) : tr('gatewayAssignmentDialog.notYet') }
watch([visible, () => props.deviceId], ([shown]) => {
  generation++; controller?.abort(); stopVerify(); source.value = null; error.value = ''; phase.value = 'form'
  verify.value = { assignment: null, gatewayConfirmed: false, firstDataTs: 0, error: '', loading: false }
  if (shown) void load(true)
}, { immediate: true })
onBeforeUnmount(() => { alive = false; generation++; controller?.abort(); stopVerify() })
async function load(reset: boolean): Promise<void> {
  const current = ++generation; controller?.abort(); const request = controller = new AbortController(); loading.value = true; fresh.value = false
  try {
    const [device, list] = await Promise.all([gatewayApi.assignment(props.deviceId, request.signal), gatewayApi.list(request.signal)])
    if (!alive || !visible.value || generation !== current) return
    source.value = device; gateways.value = list; fresh.value = true; if (reset) target.value = props.suggestedGatewayId ?? device.gatewayId ?? 0
  } catch (e) { if (alive && current === generation && !request.signal.aborted) error.value = errorMessage(e, tr('gatewayAssignmentDialog.failedReadMigrationConditions')) }
  finally { if (alive && current === generation) loading.value = false }
}
async function save(): Promise<void> {
  if (!source.value?.canMove || !fresh.value || !targetAllowed.value || saving.value || loading.value) return
  const original = source.value, destination = target.value, current = generation
  const label = destination === 0 ? tr('gatewayAssignmentDialog.centerLocal') : tr('gatewayAssignmentDialog.gateway2', [destination, gateways.value.find(x => x.id === destination)?.name ?? ''])
  saving.value = true; let submitted = false
  try {
    await ElMessageBox.confirm(tr('gatewayAssignmentDialog.moveDeviceDeviceStaysDisabled', [original.deviceId, original.deviceName, label]), tr('gatewayAssignmentDialog.verifyCollectionSite'), { type: 'warning', confirmButtonText: tr('gatewayAssignmentDialog.confirmMigration') })
    if (!alive || !visible.value || current !== generation) return
    submitted = true; await gatewayApi.assign(original, destination || null)
    if (alive && visible.value && current === generation) {
      ElMessage.success(tr('gatewayAssignmentDialog.collectionSiteUpdatedDeviceStays'))
      emit('changed')
      verifyTarget.value = destination
      phase.value = 'verify'
      startVerify()
    }
  } catch (e) {
    if (e !== 'cancel' && e !== 'close' && alive && visible.value && current === generation) {
      error.value = tr('gatewayAssignmentDialog.text', [errorMessage(e), submitted ? tr('gatewayAssignmentDialog.refreshActualCollectionSiteMigration') : ''])
      if (submitted) await load(false)
    }
  } finally { if (alive) saving.value = false }
}
function startVerify(): void {
  stopVerify()
  void loadVerify()
  verifyTimer = window.setInterval(() => { if (visible.value && phase.value === 'verify') void loadVerify(true) }, 5000)
}
function stopVerify(): void {
  if (verifyTimer !== undefined) { window.clearInterval(verifyTimer); verifyTimer = undefined }
}
async function loadVerify(silent = false): Promise<void> {
  const seq = ++verifySeq
  if (!silent) verify.value = { ...verify.value, loading: true, error: '' }
  try {
    const [assignment, list, health] = await Promise.all([
      gatewayApi.assignment(props.deviceId),
      verifyTarget.value === 0 ? Promise.resolve([] as GatewayInfo[]) : gatewayApi.list(),
      healthApi.get()
    ])
    if (!alive || !visible.value || seq !== verifySeq) return
    const gateway = verifyTarget.value === 0 ? null : list.find(x => x.id === verifyTarget.value)
    verify.value = {
      assignment,
      gatewayConfirmed: verifyTarget.value === 0 || !!gateway?.configurationConfirmed,
      firstDataTs: health.devices.find(x => x.deviceId === props.deviceId)?.lastPollTs ?? 0,
      error: '',
      loading: false
    }
  } catch (e) {
    if (alive && visible.value && seq === verifySeq) verify.value = { ...verify.value, error: errorMessage(e, tr('gatewayAssignmentDialog.failedReadMigrationProgress')), loading: false }
  }
}
</script>
