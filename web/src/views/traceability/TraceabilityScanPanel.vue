<template>
  <div class="traceability-scan">
    <div class="trace-scan">
      <el-select v-model="jobId" filterable :placeholder="$t('traceability.job')" :aria-label="$t('traceability.job')" data-test="trace-scan-job">
        <el-option v-for="job in scanJobs" :key="job.id" :value="job.id" :label="job.name" />
      </el-select>
      <form v-if="selectedJob?.snSource === 'WebScan'" class="trace-scan-input" @submit.prevent="emit('bind')">
        <el-input
          ref="scanInput"
          v-model="sn"
          :disabled="!selectedJob || !!pendingSn || scanning"
          maxlength="200"
          :placeholder="$t('traceability.scanSn')"
          :aria-label="$t('traceability.scanSn')"
          data-test="trace-scan-input"
        />
        <el-button
          native-type="submit"
          :icon="Link"
          type="primary"
          :loading="scanning"
          :disabled="!selectedJob || !!pendingSn || !sn.trim()"
          data-test="trace-bind"
        >
          {{ $t('traceability.bind') }}
        </el-button>
      </form>
      <el-select v-if="selectedJob" v-model="runKind" data-test="trace-scan-run-kind" :aria-label="$t('traceability.runKind')">
        <el-option value="Normal" :label="$t('traceability.runKinds.Normal')" />
        <el-option value="Rework" :label="$t('traceability.runKinds.Rework')" />
        <el-option value="Retest" :label="$t('traceability.runKinds.Retest')" />
      </el-select>
      <el-select
        v-if="selectedJob && runKind !== 'Normal'"
        v-model="originalRecordId"
        filterable
        clearable
        data-test="trace-scan-original-record"
        :placeholder="$t('traceability.originalRecord')"
      >
        <el-option
          v-for="record in originalChoices"
          :key="record.id"
          :value="record.id"
          :label="`#${record.id} ${formatTime(Date.parse(record.capturedAt))}`"
        />
      </el-select>
      <el-input
        v-if="selectedJob?.snSource === 'WebScan'"
        v-model="cycleNo"
        clearable
        maxlength="100"
        :placeholder="$t('traceability.cycleNoOptional')"
        data-test="trace-scan-cycle"
      />
      <div v-if="selectedJob" class="trace-status-card" :class="'is-' + state.tone">
        <div class="trace-status-head">
          <div>
            <div class="trace-status-title">{{ state.title }}</div>
            <div class="tiny muted">{{ state.hint }}</div>
          </div>
          <el-tag :type="state.tagType">{{ state.badge }}</el-tag>
        </div>
        <div class="trace-status-grid">
          <div><span class="tiny muted">{{ $t('traceability.pendingSn') }}</span><strong data-test="trace-pending-sn">{{ pendingSn || '-' }}</strong></div>
          <div v-if="selectedJob.status.cycleNo">
            <span class="tiny muted">{{ $t('traceability.cycleNo') }}</span><strong data-test="trace-pending-cycle">{{ selectedJob.status.cycleNo }}</strong>
          </div>
          <div><span class="tiny muted">{{ $t('traceability.remaining') }}</span><strong data-test="trace-remaining">{{ remainingText }}</strong></div>
          <div><span class="tiny muted">{{ $t('traceability.snSource') }}</span><strong>{{ sourceLabel(selectedJob.snSource) }}</strong></div>
          <div><span class="tiny muted">{{ $t('traceability.state') }}</span><strong>{{ stateLabel(selectedJob.status.state) }}</strong></div>
          <div v-if="isScanner(selectedJob.snSource)">
            <span class="tiny muted">{{ $t('traceability.connection') }}</span><strong data-test="trace-scanner-state">{{ scannerStateLabel(selectedJob.scannerStatus?.state) }}</strong>
          </div>
          <div v-if="selectedJob.status.reply != null">
            <span class="tiny muted">{{ $t('traceability.reply') }}</span><strong>{{ selectedJob.status.reply }}</strong>
          </div>
        </div>
        <el-button v-if="pendingSn" :icon="Delete" :disabled="scanning" type="danger" plain data-test="trace-clear-scan" @click="emit('clear')">
          {{ $t('traceability.clearScan') }}
        </el-button>
      </div>
      <div v-if="pendingScans.length" class="trace-pending-scans" data-test="trace-pending-scans">
        <h4>{{ $t('traceability.pendingScans') }}</h4>
        <el-table :data="pendingScans" size="small">
          <el-table-column prop="jobName" :label="$t('traceability.job')" min-width="140" show-overflow-tooltip />
          <el-table-column prop="sn" label="SN" min-width="150" show-overflow-tooltip />
          <el-table-column :label="$t('traceability.cycleNo')" width="120" show-overflow-tooltip>
            <template #default="{ row }">{{ row.cycleNo || '-' }}</template>
          </el-table-column>
          <el-table-column prop="triggerTagName" :label="$t('traceability.trigger')" min-width="140" show-overflow-tooltip />
          <el-table-column :label="$t('traceability.expiresAt')" min-width="150">
            <template #default="{ row }">{{ formatTime(Date.parse(row.expiresAt)) }}</template>
          </el-table-column>
        </el-table>
      </div>
      <el-alert v-if="selectedJob?.status.error" :title="selectedJob.status.error" type="warning" :closable="false" show-icon />
      <el-alert
        v-if="isScanner(selectedJob?.snSource) && selectedJob?.scannerStatus?.error"
        :title="selectedJob.scannerStatus.error"
        type="warning"
        :closable="false"
        show-icon
        data-test="trace-scanner-error"
      />
      <el-alert v-if="selectedJob?.warning" :title="selectedJob.warning" type="warning" :closable="false" show-icon data-test="trace-job-warning" />
      <el-empty v-if="!scanJobs.length && !metaError" :description="$t('traceability.noScanJobs')" />
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref } from 'vue'
import { Delete, Link } from '@element-plus/icons-vue'
import type {
  TraceabilityJob,
  TraceabilityPendingScan,
  TraceabilityRecord,
  TraceabilityRunKind
} from '../../api/traceability'
import { formatTime } from '../../utils'
import {
  isScanner,
  scannerStateLabel,
  sourceLabel,
  stateLabel
} from './traceability.mapper'
import type { ScanStateView } from './traceability.types'

withDefaults(defineProps<{
  scanJobs: TraceabilityJob[]
  selectedJob?: TraceabilityJob
  pendingScans: TraceabilityPendingScan[]
  pendingSn: string | null
  state: ScanStateView
  remainingText: string
  scanning?: boolean
  originalChoices?: TraceabilityRecord[]
  metaError?: string
}>(), {
  selectedJob: undefined,
  scanning: false,
  originalChoices: () => [],
  metaError: ''
})

const emit = defineEmits<{
  bind: []
  clear: []
}>()

const jobId = defineModel<number | undefined>('jobId')
const sn = defineModel<string>('sn', { required: true })
const cycleNo = defineModel<string>('cycleNo', { required: true })
const runKind = defineModel<TraceabilityRunKind>('runKind', { required: true })
const originalRecordId = defineModel<number | undefined>('originalRecordId')
const scanInput = ref<{ focus: () => void }>()

defineExpose({
  focus: () => scanInput.value?.focus()
})
</script>
