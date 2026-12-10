<template>
  <el-dialog v-model="visible" :title="$t('opcCertificatesDialog.opcUaCertificates')" width="1050px" top="5vh">
    <div class="toolbar"><strong>{{ $t('opcCertificatesDialog.certificateScope') }}</strong><el-select v-model="selected" :aria-label="$t('opcCertificatesDialog.certificateScope')" :disabled="changing" style="width: 420px">
      <el-option v-if="includeCenter" :value="0" :label="$t('opcCertificatesDialog.centerLocal')" /><el-option v-for="device in remoteDevices" :key="device.id" :value="device.id" :label="$t('opcCertificatesDialog.gateway2', [device.gatewayId, device.name])" />
    </el-select></div>
    <el-alert :title="scope ? $t('opcCertificatesDialog.operatingCertificateStoreGatewayAffects', [scope.gatewayId]) : selected ? $t('opcCertificatesDialog.selectedGatewayDeviceChangedSelect2') : $t('opcCertificatesDialog.operatingCenterSLocalCertificate')" type="warning" :closable="false" />
    <el-alert :title="$t('opcCertificatesDialog.whenConnectionFailsVerifyServer')" type="info" :closable="false" />
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="opc-cert-error" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="opc-cert-action-error" />
    <el-tabs v-model="tab"><el-tab-pane :label="$t('opcCertificatesDialog.awaitingTrust')" name="rejected" /><el-tab-pane :label="$t('opcCertificatesDialog.trusted')" name="trusted" /><el-tab-pane :label="$t('opcCertificatesDialog.clientPublicKey')" name="own" /></el-tabs>
    <el-table :data="rows.filter(x => x.store === tab)" v-loading="loading" max-height="500" :empty-text="error || $t('opcCertificatesDialog.noCertificatesStore')">
      <el-table-column prop="subject" :label="$t('opcCertificatesDialog.topic')" min-width="180" show-overflow-tooltip />
      <el-table-column prop="sha256" :label="$t('opcCertificatesDialog.sha256Fingerprint')" min-width="300" show-overflow-tooltip><template #default="{ row }"><span style="word-break: break-all; user-select: all">{{ row.sha256 }}</span></template></el-table-column>
      <el-table-column :label="$t('opcCertificatesDialog.validUntil')" width="220" show-overflow-tooltip>
        <template #default="{ row }">
          <span>{{ formatTime(Date.parse(row.notAfter)) }}</span>
          <el-tag v-if="certificateExpiry(row.notAfter) === 'expired'" type="danger" size="small" class="cert-flag" data-test="cert-expired">{{ $t('opcCertificatesDialog.expired') }}</el-tag>
          <el-tag v-else-if="certificateExpiry(row.notAfter) === 'expiring'" type="warning" size="small" class="cert-flag" data-test="cert-expiring">{{ $t('opcCertificatesDialog.expiring') }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('opcCertificatesDialog.actions')" width="130"><template #default="{ row }">
        <el-button v-if="tab === 'rejected'" link type="primary" :disabled="loading" @click="change(row, true)">{{ $t('opcCertificatesDialog.trustCertificate') }}</el-button>
        <el-button v-else-if="tab === 'trusted'" link type="danger" :disabled="loading" @click="change(row, false)">{{ $t('opcCertificatesDialog.revokeTrust') }}</el-button>
        <el-button v-else link type="primary" @click="download(row)">{{ $t('opcCertificatesDialog.downloadPublicKey') }}</el-button>
      </template></el-table-column>
    </el-table>
    <template #footer><el-button @click="load">{{ $t('opcCertificatesDialog.refreshCertificates') }}</el-button><el-button @click="visible = false">{{ $t('opcCertificatesDialog.close') }}</el-button></template>
  </el-dialog>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { opcApi, type OpcCertificate, type OpcCertificateScope } from '../api/opc'
import type { Device } from '../types'
import { errorMessage, errorText } from '../api/http'
import { downloadBlob, formatTime } from '../utils'
import { certificateExpiry } from '../composables/opcCertificateExpiry'
import { tr } from '../i18n'
const visible = defineModel<boolean>({ required: true })
const props = withDefaults(defineProps<{ devices?: Device[]; includeCenter?: boolean }>(), { devices: () => [], includeCenter: true })
const selected = ref(0), changing = ref(false)
const remoteDevices = computed(() => props.devices.filter(x => x.protocol === 'OpcUa' && x.gatewayId != null))
watch(remoteDevices, (list) => { if (!props.includeCenter && (selected.value === 0 || !list.some(d => d.id === selected.value))) selected.value = list[0]?.id ?? 0 }, { immediate: true })
const scope = computed<OpcCertificateScope | undefined>(() => { const device = remoteDevices.value.find(x => x.id === selected.value); return device ? { deviceId: device.id, gatewayId: device.gatewayId! } : undefined })
const scopeKey = computed(() => `${selected.value}:${scope.value?.gatewayId ?? 'centre'}`)
const tab = ref('rejected'), rows = ref<OpcCertificate[]>([]), loading = ref(false), error = ref(''), actionError = ref('')
let generation = 0, controller: AbortController | undefined
watch([visible, scopeKey], ([shown]) => { generation++; controller?.abort(); rows.value = []; error.value = ''; actionError.value = ''; if (shown) void load() })
onBeforeUnmount(() => { generation++; controller?.abort() })
async function load(): Promise<void> {
  const current = ++generation, target = scope.value; controller?.abort(); const request = controller = new AbortController(); loading.value = true
  if ((selected.value && !target) || (!props.includeCenter && !target)) { loading.value = false; return }
  try { const result = await opcApi.certificates(target, request.signal); if (current === generation && visible.value) { rows.value = result; error.value = '' } }
  catch (e) { if (current === generation && !request.signal.aborted) error.value = errorMessage(e, tr('opcCertificatesDialog.listFailed')) } finally { if (current === generation) loading.value = false }
}
async function change(cert: OpcCertificate, trust: boolean): Promise<void> {
  const target = scope.value, key = scopeKey.value; changing.value = true
  try {
    if (selected.value && !target) throw new Error(tr('opcCertificatesDialog.selectedGatewayDeviceChangedSelect'))
    await ElMessageBox.confirm(tr('opcCertificatesDialog.certificateSha256OpcUa', [target ? tr('opcCertificatesDialog.gateway', [target.gatewayId]) : tr('opcCertificatesDialog.centerLocal'), trust ? tr('opcCertificatesDialog.confirmTrust') : tr('opcCertificatesDialog.confirmRevokingTrust'), cert.subject, cert.sha256]), trust ? tr('opcCertificatesDialog.verifyServerCertificate') : tr('opcCertificatesDialog.revokeServerTrust'), { type: 'warning', confirmButtonText: trust ? tr('opcCertificatesDialog.fingerprintVerifiedTrust') : tr('opcCertificatesDialog.revokeTrust') })
    if (key !== scopeKey.value || !visible.value) throw new Error(tr('opcCertificatesDialog.collectionSiteChangedSelectAgain2'))
    actionError.value = ''
    loading.value = true; if (trust) await opcApi.trust(cert.sha256, target); else await opcApi.untrust(cert.sha256, target)
    actionError.value = ''
    ElMessage.success(tr('opcCertificatesDialog.certificateTrustUpdated')); if (visible.value && key === scopeKey.value) await load()
  } catch (e) { if (e !== 'cancel' && e !== 'close') actionError.value = errorMessage(e, tr('opcCertificatesDialog.actionFailed')) } finally { loading.value = false; changing.value = false }
}
async function download(cert: OpcCertificate): Promise<void> {
  const target = scope.value
  actionError.value = ''
  try {
    if (selected.value && !target) throw new Error(tr('opcCertificatesDialog.collectionSiteChangedSelectAgain'))
    downloadBlob(await opcApi.publicCertificate(cert.sha256, target), `scada-client-${cert.sha256.slice(0, 12)}.der`)
    actionError.value = ''
  } catch (e) { actionError.value = await errorText(e, tr('opcCertificatesDialog.actionFailed')) }
}
</script>

<style scoped>
.cert-flag { margin-left: 6px; }
</style>
