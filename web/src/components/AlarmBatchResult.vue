<template>
  <el-alert
    :type="alertType" :closable="true" show-icon
    :title="$t('alarmsView.batchAckSummary', [outcome.ok, outcome.active, outcome.recovered])"
    data-test="alarm-batch-result" @close="$emit('close')"
  >
    <div class="batch-outcome">
      <p class="tiny batch-line" data-test="alarm-batch-operation">{{ $t('alarmsView.batchResult', [outcome.ok, outcome.failed.length, outcome.skipped]) }}</p>
      <p class="tiny batch-line" data-test="alarm-batch-fault-status">{{ $t('alarmsView.batchFaultStatus', [outcome.active, outcome.recovered]) }}</p>
      <p v-if="outcome.canceled" class="tiny batch-line" data-test="alarm-batch-stopped">{{ $t('alarmsUx.batchStopped', [outcome.remaining]) }}</p>
      <div v-if="outcome.failed.length" class="batch-failures" data-test="alarm-batch-rejected">
        <strong class="tiny">{{ $t('alarmsView.batchRejectedTitle', [outcome.failed.length]) }}</strong>
        <div v-for="(failure, i) in outcome.failed" :key="`rejected-${i}`" class="tiny">{{ failure.label }}：{{ failure.error }}</div>
      </div>
      <div v-if="outcome.timeouts.length" class="batch-failures" data-test="alarm-batch-timeouts">
        <strong class="tiny">{{ $t('alarmsView.batchTimeoutTitle', [outcome.timeouts.length]) }}</strong>
        <div v-for="timeout in outcome.timeouts" :key="`timeout-${timeout.id}`" class="tiny">
          {{ timeout.label }}：{{ $t(timeout.verification === 'unacked' ? 'alarmsView.batchTimeoutUnacked' : 'alarmsView.batchTimeoutUnknown') }}
        </div>
      </div>
      <slot name="actions" />
      <el-button
        v-if="showRetry && outcome.failed.length" link type="primary"
        :disabled="retryDisabled" data-test="alarm-retry-failed" @click="$emit('retry')"
      >{{ $t('alarmsView.retryFailed', [retryCount]) }}</el-button>
    </div>
  </el-alert>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { AlarmBatchOutcome } from '../composables/alarmAckBatch'

const props = withDefaults(defineProps<{
  outcome: AlarmBatchOutcome
  retryCount?: number
  retryDisabled?: boolean
  showRetry?: boolean
}>(), { retryCount: 0, retryDisabled: true, showRetry: true })
defineEmits<{ close: []; retry: [] }>()

const alertType = computed(() => {
  if (props.outcome.failed.length || props.outcome.timeouts.length) return 'warning'
  return props.outcome.canceled ? 'info' : 'success'
})
</script>

<style scoped>
.batch-outcome { display: flex; flex-direction: column; align-items: flex-start; gap: 4px; }
.batch-line { margin: 0; }
.batch-failures { display: flex; flex-direction: column; gap: 2px; max-height: 140px; overflow: auto; margin: 4px 0; overflow-wrap: anywhere; }
</style>
