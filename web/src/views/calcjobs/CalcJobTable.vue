<template>
  <el-table
    :data="rows"
    v-loading="loading"
    row-key="job.id"
    :empty-text="readError && !rows.length ? readError : $t('calcJobsView.noCalculationJobsYet')"
    data-test="calc-job-table"
  >
    <el-table-column :label="$t('calcJobsView.job')" min-width="170" show-overflow-tooltip>
      <template #default="{ row }">
        <strong>#{{ row.job.id }} · {{ row.job.name }}</strong>
        <div class="tiny" :class="row.subtitle.warn ? 'warn' : 'muted'" data-test="calc-job-version">{{ row.subtitle.text }}</div>
      </template>
    </el-table-column>
    <el-table-column :label="$t('calcJobsView.inputPeriod')" min-width="160" show-overflow-tooltip>
      <template #default="{ row }">
        <span v-if="!isScript(row.job.kind)">#{{ row.job.inputTagId }} {{ tagName(row.job.inputTagId) }}</span>
        <span v-else>
          {{ $t('calcJobsView.readWrite', [describeTags(row.job.readTags) || $t('calcJobsView.none'), describeTags(row.job.writeTags) || $t('calcJobsView.none')]) }}
        </span>
        <div class="tiny muted">
          {{ $t('calcJobsView.msReset', [row.job.enabled ? $t('calcJobsView.enable') : $t('calcJobsView.disable'), row.job.intervalMs, resetLabels[row.job.resetPeriod as CalcResetPeriod]]) }}
        </div>
      </template>
    </el-table-column>
    <el-table-column :label="$t('calcJobsView.currentResult')" min-width="260" show-overflow-tooltip>
      <template #default="{ row }">
        <div v-for="output in row.outputs" :key="output.tagId" class="tiny">
          <code>{{ output.name }}</code> = <strong>{{ value(row, output.name) }}</strong> <span class="muted">#{{ output.tagId }}</span>
        </div>
        <template v-if="row.quality">
          <el-tag :type="row.quality.type" size="small" effect="plain" data-test="calc-job-quality">{{ row.quality.text }}</el-tag>
          <div v-if="row.quality.lastTs" class="tiny muted" data-test="calc-job-last-input">
            {{ $t('calcJobsView.lastGoodInput', [formatTime(row.quality.lastTs)]) }}
          </div>
        </template>
        <el-tag v-if="row.status?.values?.maintenanceDue === 1" type="danger" size="small">
          {{ $t('calcJobsView.maintenanceDue') }}
        </el-tag>
      </template>
    </el-table-column>
    <el-table-column :label="$t('calcJobsView.periodHint')" min-width="200" show-overflow-tooltip>
      <template #default="{ row }">
        <div class="tiny">{{ row.status?.periodKey || '--' }}</div>
        <el-tag v-if="row.status?.isRunning" type="warning" size="small">{{ $t('calcJobsView.scriptRunning') }}</el-tag>
        <div class="tiny" :class="row.status?.lastError ? 'danger' : 'muted'">{{ row.status?.lastError || row.status?.lastEvent || '' }}</div>
        <div v-if="row.status?.lastScriptMs != null" class="tiny muted">
          {{ row.job.kind === 'CSharp' ? `${row.status.lastScriptMs.toFixed(2)} ms` : $t('calcJobsView.scriptStepsMs', [row.status.lastScriptSteps, row.status.lastScriptMs.toFixed(2)]) }}
        </div>
      </template>
    </el-table-column>
    <el-table-column :label="$t('calcJobsView.actions')" width="400">
      <template #default="{ row }">
        <el-button
          v-if="row.outputs.length"
          link
          type="primary"
          data-test="calc-job-explain"
          @click="emit('explain', row)"
        >
          {{ $t('calculationExplain.open') }}
        </el-button>
        <el-button v-if="row.job.kind === 'CSharp'" link data-test="calc-job-executions" @click="emit('executions', row)">
          {{ $t('designReview2.scriptExecutions') }}
        </el-button>
        <el-button link data-test="calc-job-settlement" @click="emit('settlements', row)">
          {{ $t('shiftSettlement.open') }}
        </el-button>
        <el-button v-if="canEditArea(row.job.areaId)" link type="primary" @click="emit('edit', row.job)">
          {{ $t('calcJobsView.edit') }}
        </el-button>
        <el-button link @click="emit('snapshots', row.job)">{{ $t('calcJobsView.snapshot') }}</el-button>
        <el-button v-if="canControlArea(row.job.areaId) && !isScript(row.job.kind)" link @click="emit('reset', row)">
          {{ $t('calcJobsView.reset') }}
        </el-button>
        <el-button
          v-if="canControlArea(row.job.areaId) && Object.keys(row.status?.pendingWrites ?? {}).length"
          link
          type="warning"
          :disabled="row.status?.isRunning"
          data-test="calc-job-acknowledge"
          @click="emit('acknowledge', row.job)"
        >
          {{ $t('calcJobsView.acknowledgeWrites') }}
        </el-button>
        <el-button v-if="canControlArea(row.job.areaId) && row.job.kind === 'RunHours'" link @click="emit('maintenance', row.job)">
          {{ $t('calcJobsView.maintenanceDone') }}
        </el-button>
        <el-button v-if="canEditArea(row.job.areaId)" link type="danger" @click="emit('remove', row.job)">
          {{ $t('calcJobsView.delete') }}
        </el-button>
      </template>
    </el-table-column>
  </el-table>
</template>

<script setup lang="ts">
import type { CalcJob, CalcJobInfo, CalcResetPeriod } from '../../api/calcJobs'
import { formatTime } from '../../utils'
import { isScript, resetLabels } from './calcJobs.mapper'

type TableRow = CalcJobInfo & {
  subtitle: { text: string; warn: boolean }
  quality: { text: string; type: 'success' | 'warning' | 'danger'; lastTs: number | null } | null
}

withDefaults(defineProps<{
  rows: TableRow[]
  loading?: boolean
  readError?: string
  tagName: (id: number | null) => string
  describeTags: (ids: string) => string
  canEditArea: (areaId: number) => boolean
  canControlArea: (areaId: number) => boolean
  value: (row: CalcJobInfo, name: string) => string
}>(), {
  loading: false,
  readError: ''
})

const emit = defineEmits<{
  explain: [row: TableRow]
  executions: [row: TableRow]
  settlements: [row: TableRow]
  edit: [job: CalcJob]
  snapshots: [job: CalcJob]
  reset: [row: TableRow]
  acknowledge: [job: CalcJob]
  maintenance: [job: CalcJob]
  remove: [job: CalcJob]
}>()

</script>
