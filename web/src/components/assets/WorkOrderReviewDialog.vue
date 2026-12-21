<template>
  <el-dialog v-model="visible" :title="$t('assets.workOrder.reviewTitle', [target?.number ?? ''])"
    width="760px" destroy-on-close>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="wo-review-error" />
    <div v-loading="loading">
      <template v-if="review">
        <el-descriptions :column="2" border size="small">
          <el-descriptions-item :label="$t('assets.workOrder.title')">{{ review.title }}</el-descriptions-item>
          <el-descriptions-item :label="$t('assets.workOrder.reviewFaultCode')">{{ review.faultCode || '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('assets.workOrder.reviewDowntime')">
            {{ $t('assets.workOrder.reviewMinutes', [review.downtimeMinutes]) }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('assets.workOrder.reviewElapsed')">
            {{ review.elapsedMinutes == null ? '-' : $t('assets.workOrder.reviewMinutes', [review.elapsedMinutes]) }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('assets.workOrder.reviewReason')" :span="2">
            {{ review.reason || review.resolution || '-' }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('assets.workOrder.reviewRecurrence')" :span="2">
            <el-tag :type="review.isRecurrence ? 'danger' : 'success'" size="small" data-test="wo-review-recurrence">
              {{ review.isRecurrence
                ? $t('assets.workOrder.reviewRecurrenceYes', [review.recurrenceCount])
                : $t('assets.workOrder.reviewRecurrenceNo') }}
            </el-tag>
          </el-descriptions-item>
        </el-descriptions>

        <div class="review-section-title">{{ $t('assets.workOrder.reviewConsumables') }}</div>
        <el-table :data="review.consumables" size="small" :empty-text="$t('assets.workOrder.reviewNoConsumables')"
          data-test="wo-review-consumables">
          <el-table-column :label="$t('assets.workOrder.part')" min-width="150" show-overflow-tooltip>
            <template #default="{ row }">{{ row.partCode }} {{ row.partName }}</template>
          </el-table-column>
          <el-table-column :label="$t('assets.workOrder.quantity')" width="100">
            <template #default="{ row }">{{ formatQty(row.quantity) }} {{ row.unit }}</template>
          </el-table-column>
          <el-table-column prop="requestNo" :label="$t('assets.workOrder.requestNo')" width="150" show-overflow-tooltip />
          <el-table-column :label="$t('assets.part.time')" width="150">
            <template #default="{ row }">{{ formatTime(row.ts) }}</template>
          </el-table-column>
          <el-table-column prop="note" :label="$t('assets.part.note')" min-width="120" show-overflow-tooltip />
        </el-table>

        <div class="review-section-title">{{ $t('assets.workOrder.reviewPrevious') }}</div>
        <el-table :data="review.previousOrders" size="small" :empty-text="$t('assets.workOrder.reviewPreviousEmpty')"
          data-test="wo-review-previous">
          <el-table-column prop="number" :label="$t('assets.workOrder.number')" width="130" show-overflow-tooltip />
          <el-table-column prop="title" :label="$t('assets.workOrder.title')" min-width="150" show-overflow-tooltip />
          <el-table-column prop="faultCode" :label="$t('assets.workOrder.reviewFaultCode')" width="110" show-overflow-tooltip />
          <el-table-column :label="$t('assets.workOrder.reviewDowntime')" width="100">
            <template #default="{ row }">{{ $t('assets.workOrder.reviewMinutes', [row.downtimeMinutes]) }}</template>
          </el-table-column>
          <el-table-column prop="resolution" :label="$t('assets.workOrder.reviewReason')" min-width="160" show-overflow-tooltip />
        </el-table>
      </template>
    </div>
  </el-dialog>
</template>

<script setup lang="ts">
import { ref } from 'vue'
import { workOrderApi } from '../../api'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import { formatTime } from '../../utils'
import type { MaintenanceWorkOrder, WorkOrderCompletionReviewView } from '../../types'

defineProps<{ formatQty: (value: number) => string }>()

const visible = ref(false)
const loading = ref(false)
const error = ref('')
const target = ref<MaintenanceWorkOrder | null>(null)
const review = ref<WorkOrderCompletionReviewView | null>(null)
let detailSeq = 0

async function open(row: MaintenanceWorkOrder): Promise<void> {
  const seq = ++detailSeq
  target.value = row
  review.value = null
  error.value = ''
  visible.value = true
  loading.value = true
  try {
    const data = await workOrderApi.review(row.id)
    if (seq !== detailSeq || target.value?.id !== row.id) return
    review.value = data
  } catch (reason) {
    if (seq !== detailSeq || target.value?.id !== row.id) return
    error.value = errorMessage(reason, tr('assets.loadFailed'))
  } finally {
    if (seq === detailSeq) loading.value = false
  }
}

defineExpose({ open })
</script>

<style scoped>
.review-section-title { margin: 14px 0 6px; font-weight: 600; font-size: 13px; }
</style>
