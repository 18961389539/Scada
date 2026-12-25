<template>
  <el-drawer
    :model-value="modelValue"
    :title="$t('traceability.historyTitle', [sn])"
    size="min(720px, 100%)"
    data-test="trace-history-drawer"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <div v-if="loading" v-loading="true" class="trace-history-loading" />
    <template v-else>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="trace-history-error" />
      <template v-else-if="history">
        <div class="trace-history-actions">
          <el-button link type="primary" :icon="Search" data-test="trace-history-open-overview" @click="emit('open-lifecycle', sn)">
            {{ $t('traceability.viewLifecycle') }}
          </el-button>
        </div>
        <p class="tiny muted">{{ $t('traceability.historyHint') }}</p>
        <p v-if="historyRange" class="tiny muted" data-test="trace-history-range">
          {{ $t('traceability.historyRange', [formatTime(historyRange.start), formatTime(historyRange.end), history.events.length]) }}
        </p>
        <el-alert
          v-if="history.batch.state !== 'Bound'"
          :title="$t('traceability.batchUnlinked', [history.batch.reason])"
          type="warning"
          :closable="false"
          show-icon
        />
        <el-descriptions v-else :column="2" border class="trace-history-batch">
          <el-descriptions-item :label="$t('traceability.batch')">{{ history.batch.batchNumber }}</el-descriptions-item>
          <el-descriptions-item :label="$t('traceability.batchStatus')">{{ history.batch.status }}</el-descriptions-item>
          <el-descriptions-item :label="$t('traceability.recipe')">{{ history.batch.recipeName || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('traceability.recipeVersion')">{{ history.batch.recipeVersion ?? '-' }}</el-descriptions-item>
        </el-descriptions>
        <el-timeline class="trace-history-timeline">
          <el-timeline-item v-for="event in history.events" :key="event.eventKey" :timestamp="formatTime(event.ts)" placement="top">
            <div class="trace-history-event">
              <strong>{{ event.title }}</strong>
              <el-tag size="small" :type="historyEventType(event)">{{ $t(`traceability.eventTypes.${event.type}`) }}</el-tag>
              <el-tag
                v-if="event.type === 'capture' && event.status"
                size="small"
                :type="event.status === 'Acknowledged' ? 'success' : 'warning'"
                data-test="trace-history-capture-status"
              >
                {{ $t(`traceability.captureStates.${event.status}`) }}
              </el-tag>
              <el-tag
                v-if="event.outcome != null"
                size="small"
                :type="outcomeType(event.outcome)"
                data-test="trace-history-outcome"
              >
                {{ historyOutcomeLabel(event.outcome) }}
              </el-tag>
            </div>
            <div class="tiny muted">{{ event.detail }}</div>
          </el-timeline-item>
        </el-timeline>
        <el-empty v-if="!history.events.length" :description="$t('traceability.historyEmpty')" />
        <p v-if="olderError" class="tiny danger" data-test="trace-history-older-error">{{ olderError }}</p>
        <div v-if="history.page.hasMore" class="trace-history-older">
          <el-button :loading="loadingOlder" data-test="trace-history-load-older" @click="loadOlder">
            {{ $t('traceability.loadOlder') }}
          </el-button>
        </div>
        <p v-else class="tiny muted" data-test="trace-history-complete">{{ $t('traceability.historyComplete') }}</p>
      </template>
    </template>
  </el-drawer>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { Search } from '@element-plus/icons-vue'
import { errorMessage } from '../../api/http'
import type { TraceabilityHistoryResponse } from '../../api/traceability'
import { tr } from '../../i18n'
import { formatTime } from '../../utils'
import { traceabilityGateway, type TraceabilityGateway } from './traceability.gateway'
import {
  historyEventType,
  historyOutcomeLabel,
  historyRangeOf,
  mergeHistoryPage,
  outcomeType
} from './traceability.mapper'

const props = withDefaults(defineProps<{
  modelValue: boolean
  sn: string
  refreshKey?: number
  gateway?: TraceabilityGateway
}>(), {
  refreshKey: 0,
  gateway: undefined
})

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  'open-lifecycle': [sn: string]
}>()

const gateway = props.gateway ?? traceabilityGateway
const history = ref<TraceabilityHistoryResponse>()
const loading = ref(false)
const error = ref('')
const olderError = ref('')
const loadingOlder = ref(false)
let version = 0
let disposed = false

const historyRange = computed(() => historyRangeOf(history.value))

async function openHistory(sn: string): Promise<void> {
  const currentVersion = ++version
  loading.value = true
  error.value = ''
  olderError.value = ''
  history.value = undefined
  try {
    const result = await gateway.history(sn, { limit: 100 })
    if (disposed || currentVersion !== version) return
    history.value = result
  } catch (requestError) {
    if (disposed || currentVersion !== version) return
    const detail = errorMessage(requestError, '')
    const title = tr('traceability.historyFailedFor', [sn])
    error.value = detail ? `${title}：${detail}` : title
  } finally {
    if (!disposed && currentVersion === version) loading.value = false
  }
}

async function loadOlder(): Promise<void> {
  const current = history.value
  if (!props.sn || !current?.page.hasMore || loadingOlder.value) return
  const currentVersion = version
  loadingOlder.value = true
  olderError.value = ''
  try {
    const result = await gateway.history(props.sn, {
      beforeTs: current.page.nextBeforeTs ?? undefined,
      beforeType: current.page.nextBeforeType ?? undefined,
      beforeEventKey: current.page.nextBeforeEventKey ?? undefined,
      limit: current.page.limit
    })
    if (disposed || currentVersion !== version) return
    history.value = mergeHistoryPage(current, result)
  } catch (requestError) {
    if (disposed || currentVersion !== version) return
    olderError.value = errorMessage(requestError, tr('traceability.historyOlderFailed'))
  } finally {
    if (!disposed && currentVersion === version) loadingOlder.value = false
  }
}

watch(
  () => [props.modelValue, props.sn, props.refreshKey] as const,
  ([visible, sn]) => {
    if (!visible || !sn) {
      version++
      loading.value = false
      loadingOlder.value = false
      return
    }
    void openHistory(sn)
  },
  { immediate: true }
)

onBeforeUnmount(() => {
  disposed = true
  version++
})
</script>
