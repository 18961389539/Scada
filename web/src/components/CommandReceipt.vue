<template>
  <el-alert class="command-receipt" :type="status?.result?.outcome === 'Unknown' ? 'warning' : status?.result?.outcome === 'Confirmed' ? 'success' : 'info'" :closable="false" :title="$t('commandReceipt.remoteCommandReceipt')" show-icon>
    <p>{{ $t('commandReceipt.commandId') }}<code>{{ id }}</code></p>
    <p v-if="status"><el-tag size="small" data-test="command-outcome">{{ $t(`commandUx.${outcomeKey}`) }}</el-tag> {{ labels[status.result?.outcome ?? status.state] ?? status.state }} · {{ status.result?.message ?? $t('commandReceipt.waitingGatewayReceipt') }}</p>
    <p v-if="status?.result?.readBack != null">{{ $t('commandReceipt.readBack', [status.result.readBack]) }}</p>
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
import type { GatewayCommandStatus } from '../api/commandTypes'
import { tr } from '../i18n'
const props = defineProps<{ id: string }>()
const status = ref<GatewayCommandStatus | null>(null), error = ref(''), loading = ref(false)
const labels: Record<string, string> = { Confirmed: tr('commandReceipt.writeReadBackConfirmed'), Failed: tr('commandReceipt.executionFailed'), NotSent: tr('commandReceipt.notSent'), Unknown: tr('commandReceipt.executionResultUnknown'), Queued: tr('commandReceipt.awaitingPickup'), Reserved: tr('commandReceipt.awaitingExecutionAuthorization'), Authorized: tr('commandReceipt.authorizedAwaitingReceipt') }
const outcomeKey = computed(() => {
  const raw = status.value?.result?.outcome ?? status.value?.state
  if (raw === 'Confirmed') return 'stateConfirmed'
  if (raw === 'Unknown') return 'stateUnknown'
  if (raw === 'NotSent') return 'stateNotSent'
  if (raw === 'Failed') return 'stateRejected'
  if (raw === 'Queued' || raw === 'Reserved' || raw === 'Authorized') return 'stateAccepted'
  return 'stateNotSent'
})
const pathChanged = computed(() => (status.value?.result?.message ?? '').includes('采集路径已变更') || /acquisition path (changed|change)/i.test(status.value?.result?.message ?? '')) // i18n-ignore: server settle message
let controller: AbortController | undefined
async function load(): Promise<void> {
  controller?.abort(); const current = controller = new AbortController(); loading.value = true; error.value = ''
  try { const result = await commandApi.status(props.id, current.signal); if (!current.signal.aborted) status.value = result }
  catch (e) { if (!current.signal.aborted) error.value = (e as { response?: { status?: number } }).response?.status === 404 ? tr('commandReceipt.centerHasNotFoundCommand') : errorMessage(e, tr('commandReceipt.receiptQueryFailed')) }
  finally { if (controller === current) loading.value = false }
}
const open = new Set(['Queued', 'Reserved', 'Authorized'])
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
</style>
