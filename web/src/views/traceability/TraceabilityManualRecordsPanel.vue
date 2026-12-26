<template>
  <div class="traceability-manual-records">
    <p class="tiny muted trace-page-hint" data-test="trace-manual-records-hint">{{ $t('traceability.manualRecordsHint') }}</p>
    <form class="toolbar trace-filters" @submit.prevent="emit('search', 1)">
      <el-input
        v-model="filters.sn"
        clearable
        maxlength="200"
        :prefix-icon="Search"
        :placeholder="$t('traceability.snQuery')"
        data-test="trace-manual-query-sn"
      />
      <el-input
        v-model="filters.cycleNo"
        clearable
        maxlength="100"
        :placeholder="$t('traceability.cycleNo')"
        data-test="trace-manual-query-cycle"
      />
      <el-select v-model="filters.jobId" clearable filterable :placeholder="$t('traceability.allJobs')" data-test="trace-manual-query-job">
        <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
      </el-select>
      <el-select v-model="filters.status" clearable :placeholder="$t('businessSemantics.approvalStatus')" :aria-label="$t('businessSemantics.approvalStatus')" data-test="trace-manual-query-status">
        <el-option value="Pending" :label="$t('businessSemantics.statuses.Pending')" />
        <el-option value="Approved" :label="$t('businessSemantics.statuses.Approved')" />
        <el-option value="Rejected" :label="$t('businessSemantics.statuses.Rejected')" />
      </el-select>
      <el-date-picker
        v-model="filters.range"
        type="datetimerange"
        :start-placeholder="$t('traceability.from')"
        :end-placeholder="$t('traceability.to')"
        :aria-label="$t('common.timeRange')"
      />
      <el-button native-type="submit" type="primary" :icon="Search" :loading="loading" data-test="trace-manual-query">
        {{ $t('traceability.query') }}
      </el-button>
    </form>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon />
    <el-table :data="records" v-loading="loading" row-key="id" data-test="trace-manual-records" :empty-text="$t('traceability.empty')">
      <el-table-column type="expand">
        <template #default="{ row }">
          <el-table :data="row.values" class="trace-values" size="small">
            <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
            <el-table-column prop="value" :label="$t('traceability.value')" min-width="120" show-overflow-tooltip />
            <el-table-column prop="unit" :label="$t('traceability.unit')" min-width="80" show-overflow-tooltip />
          </el-table>
        </template>
      </el-table-column>
      <el-table-column label="SN" min-width="190" show-overflow-tooltip>
        <template #default="{ row }">
          <div>{{ row.normalizedSn || row.sn }}</div>
          <div v-if="row.rawSn && row.rawSn !== (row.normalizedSn || row.sn)" class="tiny muted">
            {{ $t('traceability.rawSn') }}: {{ row.rawSn }}
          </div>
        </template>
      </el-table-column>
      <el-table-column prop="jobName" :label="$t('traceability.job')" min-width="150" show-overflow-tooltip />
      <el-table-column :label="$t('traceability.cycleNo')" width="130" show-overflow-tooltip>
        <template #default="{ row }">{{ row.cycleNo || '-' }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.time')" min-width="165" show-overflow-tooltip>
        <template #default="{ row }">{{ formatTime(Date.parse(row.capturedAt)) }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.manualSource')" width="120" show-overflow-tooltip>
        <template #default="{ row }">{{ manualSourceLabel(row.source) }}</template>
      </el-table-column>
      <el-table-column prop="reason" :label="$t('traceability.reason')" min-width="180" show-overflow-tooltip />
      <el-table-column prop="operator" :label="$t('traceability.operator')" width="120" show-overflow-tooltip />
      <el-table-column :label="$t('ux.trace.result')" width="100" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag :type="outcomeType(row.outcome)">{{ outcomeLabel(row.outcome) }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('businessSemantics.approvalStatus')" width="110" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag :type="statusType(row.status)" size="small">{{ $t(`businessSemantics.statuses.${row.status || 'Approved'}`) }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('businessSemantics.approvedBy')" min-width="150" show-overflow-tooltip>
        <template #default="{ row }">
          <span>{{ row.approvedBy || '-' }}</span>
          <span v-if="row.approvalNote" class="tiny muted"> · {{ row.approvalNote }}</span>
        </template>
      </el-table-column>
      <el-table-column v-if="canApprove" :label="$t('common.actions')" width="130" fixed="right">
        <template #default="{ row }">
          <template v-if="row.status === 'Pending'">
            <el-button link type="primary" size="small" data-test="trace-manual-approve" @click="emit('approve', row)">{{ $t('businessSemantics.approve') }}</el-button>
            <el-button link type="danger" size="small" data-test="trace-manual-reject" @click="emit('reject', row)">{{ $t('businessSemantics.reject') }}</el-button>
          </template>
          <span v-else class="muted">-</span>
        </template>
      </el-table-column>
    </el-table>
    <el-pagination
      :current-page="page"
      :page-size="50"
      :total="total"
      :disabled="loading"
      layout="prev, pager, next, total"
      data-test="trace-manual-pagination"
      @current-change="emit('search', $event)"
    />
  </div>
</template>

<script setup lang="ts">
import { Search } from '@element-plus/icons-vue'
import type { TraceabilityJob, TraceabilityManualRecord } from '../../api/traceability'
import { formatTime } from '../../utils'
import { manualSourceLabel, outcomeLabel, outcomeType } from './traceability.mapper'
import type { ManualRecordFilterModel } from './traceability.types'

withDefaults(defineProps<{
  jobs: TraceabilityJob[]
  records: TraceabilityManualRecord[]
  total: number
  page: number
  loading?: boolean
  error?: string
  canApprove?: boolean
}>(), {
  loading: false,
  error: '',
  canApprove: false
})

const filters = defineModel<ManualRecordFilterModel>('filters', { required: true })
const emit = defineEmits<{ search: [page: number]; approve: [row: TraceabilityManualRecord]; reject: [row: TraceabilityManualRecord] }>()
function statusType(status?: string): 'warning' | 'success' | 'danger' {
  return status === 'Approved' ? 'success' : status === 'Rejected' ? 'danger' : 'warning'
}
</script>
