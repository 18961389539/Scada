<template>
  <el-alert class="command-receipt" :type="alertType" :closable="false" :title="$t('commandReceipt.remoteCommandReceipt')" show-icon>
    <p>{{ $t('commandReceipt.commandId') }}<code>{{ id }}</code></p>
    <p v-if="status">
      <el-tag size="small" data-test="command-outcome">{{ $t(outcomeKey) }}</el-tag>
      <span class="tiny muted" data-test="command-source">{{ sourceLabel }}</span>
      {{ labels[status.result?.outcome ?? status.state] ?? status.state }}<template v-if="statusText"> · {{ statusText }}</template>
    </p>
    <p v-if="status?.payloadType === 'Text' && status.text" data-test="command-text-payload">{{ $t('commandReceipt.textPayload', [status.text]) }}</p>
    <p v-if="status?.approval" data-test="command-approval">
      {{ $t('commandReceipt.approvalLine', [labels[status.approval.status] ?? status.approval.status, status.approval.requestedBy, status.approval.decidedBy || '—']) }}<template v-if="status.approval.message"> · {{ status.approval.message }}</template>
    </p>
    <p v-if="status?.result?.readBack != null">{{ $t('commandReceipt.readBack', [status.result.readBack]) }}</p>
    <p v-if="status?.result?.readBackText" data-test="command-readback-text">{{ $t('commandReceipt.readBackText', [status.result.readBackText]) }}</p>
    <p v-if="status?.feedback?.length" class="tiny muted" data-test="command-feedback">{{ $t('commandReceipt.latestFeedback', [status.feedback[0]!.action, status.feedback[0]!.result]) }}</p>
    <p v-if="status?.manualCheckRequired" class="manual-check" data-test="command-manual-check">{{ $t('commandReceipt.manualCheckRequired') }} {{ status.manualCheckMessage }}</p>
    <p v-if="error">{{ error }}</p>
    <p v-if="pathChanged">{{ $t('commandReceipt.pathChanged') }}</p>
    <p v-else-if="status?.result?.outcome === 'Unknown'">{{ $t('commandReceipt.checkDeviceFeedbackQueryLater') }}</p>
    <el-button size="small" :loading="loading" @click="load">{{ $t('commandReceipt.queryReceipt') }}</el-button>
  </el-alert>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { commandApi } from '../api'
import { errorMessage } from '../api/http'
import type { CommandTrackingStatus } from '../api/commandTypes'
import { classifyCommandStatus, commandFeedbackKey } from './commandFeedback'
import { tr } from '../i18n'
const props = defineProps<{ id: string }>()
const status = ref<CommandTrackingStatus | null>(null), error = ref(''), loading = ref(false)
const labels: Record<string, string> = {
  Confirmed: tr('commandReceipt.writeReadBackConfirmed'), Failed: tr('commandReceipt.executionFailed'),
  NotSent: tr('commandReceipt.notSent'), Unknown: tr('commandReceipt.executionResultUnknown'),
  Queued: tr('commandReceipt.awaitingPickup'), Reserved: tr('commandReceipt.awaitingExecutionAuthorization'),
  Authorized: tr('commandReceipt.authorizedAwaitingReceipt'), Running: tr('commandReceipt.running'),
  Pending: tr('commandReceipt.pendingApproval'), Executing: tr('commandReceipt.executing'),
  Executed: tr('commandReceipt.executed'), Rejected: tr('commandReceipt.rejected'),
  Expired: tr('commandReceipt.expired'), Cancelled: tr('commandReceipt.cancelled')
}
const feedbackState = computed(() => classifyCommandStatus(status.value))
const outcomeKey = computed(() => feedbackState.value ? commandFeedbackKey(feedbackState.value) : 'commandUx.stateNotSent')
const alertType = computed(() => feedbackState.value === 'confirmed' ? 'success' : feedbackState.value === 'rejected' ? 'error' : feedbackState.value === 'unknown' ? 'warning' : 'info')
const sourceLabel = computed(() => status.value?.source === 'Local' ? tr('commandReceipt.sourceLocal') : status.value?.source === 'Gateway' ? tr('commandReceipt.sourceGateway') : status.value?.source === 'Approval' ? tr('commandReceipt.sourceApproval') : '')
const statusText = computed(() => status.value?.result?.message ?? status.value?.approval?.message ?? '')
const pathChanged = computed(() => (status.value?.result?.message ?? '').includes('采集路径已变更') || /acquisition path (changed|change)/i.test(status.value?.result?.message ?? '')) // i18n-ignore: server settle message
let controller: AbortController | undefined
async function load(): Promise<void> {
  controller?.abort(); const current = controller = new AbortController(); loading.value = true; error.value = ''
  try { const result = await commandApi.status(props.id, current.signal); if (!current.signal.aborted) status.value = result }
  catch (e) { if (!current.signal.aborted) error.value = (e as { response?: { status?: number } }).response?.status === 404 ? tr('commandReceipt.centerHasNotFoundCommand') : errorMessage(e, tr('commandReceipt.receiptQueryFailed')) }
  finally { if (controller === current) loading.value = false }
}
const open = new Set(['Queued', 'Reserved', 'Authorized', 'Running', 'Pending', 'Executing'])
let timer: number | undefined
function schedule(): void {
  window.clearTimeout(timer)
  const state = status.value?.result?.outcome ?? status.value?.state
  if (state && open.has(state)) timer = window.setTimeout(() => { void load().then(schedule) }, 1000)
}
watch(() => props.id, () => { status.value = null; window.clearTimeout(timer); void load().then(schedule) }, { immediate: true })
onBeforeUnmount(() => { controller?.abort(); window.clearTimeout(timer) })
</script>
<style scoped>
.command-receipt { margin: 12px 0; }
.command-receipt :deep(.el-alert__description) { color: var(--scada-text-secondary); font-size: 14px; line-height: 1.6; }
.command-receipt :deep(.el-alert__title) { color: var(--scada-text); font-weight: 600; }
.command-receipt p { margin: 4px 0; }
.command-receipt code { overflow-wrap: anywhere; font-size: 12px; }
.command-receipt .manual-check { color: var(--scada-warning, var(--scada-text)); font-weight: 600; }
</style>
