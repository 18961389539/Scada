<template>
  <div class="traceability-attempts">
    <p class="tiny muted trace-page-hint" data-test="trace-attempts-hint">{{ $t('traceability.attemptsHint') }}</p>
    <el-alert v-if="attemptId" :title="$t('traceability.attemptFocus', [shortId(attemptId)])" type="info" :closable="false" show-icon data-test="trace-attempt-focus">
      <p v-if="focusedAttempt" class="tiny">
        {{ focusedAttempt.jobName }} · {{ focusedAttempt.sn || $t('traceability.unlinkedSn') }} · {{ formatTime(Date.parse(focusedAttempt.startedAt)) }}
      </p>
      <el-button link type="primary" data-test="trace-attempt-show-all" @click="emit('clear-focus')">
        {{ $t('traceability.showAllAttempts') }}
      </el-button>
    </el-alert>
    <form class="toolbar trace-filters" @submit.prevent="emit('search', 1)">
      <el-input
        v-model="filters.sn"
        clearable
        maxlength="200"
        :prefix-icon="Search"
        :placeholder="$t('traceability.snQuery')"
        data-test="trace-attempt-sn"
      />
      <el-input
        v-model="filters.cycleNo"
        clearable
        maxlength="100"
        :placeholder="$t('traceability.cycleNo')"
        data-test="trace-attempt-cycle"
      />
      <el-select v-model="filters.jobId" clearable filterable :placeholder="$t('traceability.allJobs')" data-test="trace-attempt-job">
        <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
      </el-select>
      <el-select v-model="filters.kind" clearable :placeholder="$t('traceability.failureKind')" data-test="trace-attempt-kind">
        <el-option v-for="kind in failureKinds" :key="kind" :value="kind" :label="failureKindLabel(kind)" />
      </el-select>
      <el-date-picker
        v-model="filters.range"
        type="datetimerange"
        :start-placeholder="$t('traceability.from')"
        :end-placeholder="$t('traceability.to')"
        :aria-label="$t('common.timeRange')"
        data-test="trace-attempt-range"
      />
      <el-button native-type="submit" type="primary" :icon="Search" :loading="loading" data-test="trace-attempt-query">
        {{ $t('traceability.query') }}
      </el-button>
    </form>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon />
    <el-table :data="attempts" v-loading="loading" row-key="id" data-test="trace-attempts" :empty-text="$t('traceability.empty')">
      <el-table-column :label="$t('traceability.attemptId')" width="120">
        <template #default="{ row }"><span class="mono">{{ shortId(row.id) }}</span></template>
      </el-table-column>
      <el-table-column :label="$t('traceability.time')" min-width="170">
        <template #default="{ row }">{{ formatTime(Date.parse(row.startedAt)) }}</template>
      </el-table-column>
      <el-table-column prop="jobName" :label="$t('traceability.station')" min-width="150" show-overflow-tooltip />
      <el-table-column :label="$t('traceability.cycleNo')" width="130" show-overflow-tooltip>
        <template #default="{ row }">{{ row.cycleNo || '-' }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.attemptKind')" width="125" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag size="small" :type="row.kind && row.kind !== 'Capture' ? 'warning' : 'info'">{{ attemptKindLabel(row.kind) }}</el-tag>
          <span v-if="row.retryCount" class="tiny muted"> ×{{ row.retryCount }}</span>
        </template>
      </el-table-column>
      <el-table-column label="SN" min-width="160" show-overflow-tooltip>
        <template #default="{ row }">
          <span v-if="row.sn">{{ row.sn }}</span><span v-else class="muted">{{ $t('traceability.unlinkedSn') }}</span>
          <div v-if="row.rawSn && row.rawSn !== row.sn" class="tiny muted">{{ $t('traceability.rawSn') }}: {{ row.rawSn }}</div>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.failureKind')" width="130">
        <template #default="{ row }">
          <el-tag v-if="row.awaitingPlc || row.failureKind !== 'None'" :type="failureTagType(row)">
            {{ failureKindLabel(row.awaitingPlc ? 'AwaitingPlc' : row.failureKind) }}
          </el-tag>
          <span v-else>-</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.plcReply')" width="130">
        <template #default="{ row }">
          <span>{{ row.awaitingPlc ? $t('traceability.awaitingPlc') : $t('traceability.replyValue', [row.reply]) }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.detail')" min-width="240" show-overflow-tooltip>
        <template #default="{ row }">
          <span>{{ row.error || row.reason || '-' }}</span>
          <span v-if="row.retryOfRecordId" class="tiny muted"> · {{ $t('traceability.retryOfRecord') }} #{{ row.retryOfRecordId }}</span>
        </template>
      </el-table-column>
    </el-table>
    <el-pagination
      :current-page="page"
      :page-size="50"
      :total="total"
      :disabled="loading"
      layout="prev, pager, next, total"
      @current-change="emit('search', $event)"
    />
  </div>
</template>

<script setup lang="ts">
import { Search } from '@element-plus/icons-vue'
import type { TraceabilityAttempt, TraceabilityJob } from '../../api/traceability'
import { formatTime } from '../../utils'
import {
  attemptKindLabel,
  failureKindLabel,
  failureTagType,
  shortId
} from './traceability.mapper'
import { FAILURE_KINDS, type AttemptFilterModel } from './traceability.types'

withDefaults(defineProps<{
  jobs: TraceabilityJob[]
  attempts: TraceabilityAttempt[]
  total: number
  page: number
  loading?: boolean
  error?: string
  attemptId?: string
  focusedAttempt?: TraceabilityAttempt
}>(), {
  loading: false,
  error: '',
  attemptId: undefined,
  focusedAttempt: undefined
})

const filters = defineModel<AttemptFilterModel>('filters', { required: true })
const emit = defineEmits<{
  search: [page: number]
  'clear-focus': []
}>()

const failureKinds = FAILURE_KINDS
</script>
