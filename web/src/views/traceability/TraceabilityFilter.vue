<template>
  <form class="toolbar trace-filters" @submit.prevent="emit('submit')">
    <el-input
      :model-value="modelValue.sn"
      clearable
      maxlength="200"
      :prefix-icon="Search"
      :placeholder="$t('traceability.snQuery')"
      :aria-label="$t('traceability.snQuery')"
      data-test="trace-sn-query"
      @update:model-value="patch('sn', $event)"
    />
    <el-input
      :model-value="modelValue.cycleNo"
      clearable
      maxlength="100"
      :placeholder="$t('traceability.cycleNo')"
      :aria-label="$t('traceability.cycleNo')"
      data-test="trace-cycle-query"
      @update:model-value="patch('cycleNo', $event)"
    />
    <el-select
      :model-value="modelValue.jobId"
      clearable
      filterable
      :placeholder="$t('traceability.allJobs')"
      :aria-label="$t('traceability.allJobs')"
      data-test="trace-job-filter"
      @update:model-value="patch('jobId', $event)"
    >
      <el-option v-for="job in jobs" :key="job.id" :value="job.id" :label="job.name" />
    </el-select>
    <el-select
      :model-value="modelValue.outcome"
      :aria-label="$t('ux.trace.result')"
      data-test="trace-outcome-filter"
      @update:model-value="patch('outcome', $event)"
    >
      <el-option value="" :label="$t('ux.trace.allOutcomes')" />
      <el-option v-for="outcome in outcomes" :key="outcome" :value="outcome" :label="outcomeLabel(outcome)" />
    </el-select>
    <el-date-picker
      :model-value="modelValue.range"
      type="datetimerange"
      :start-placeholder="$t('traceability.from')"
      :end-placeholder="$t('traceability.to')"
      :aria-label="$t('common.timeRange')"
      data-test="trace-range"
      @update:model-value="patch('range', $event)"
    />
    <el-checkbox
      :model-value="modelValue.repeatedOnly"
      data-test="trace-repeated-filter"
      @update:model-value="patch('repeatedOnly', Boolean($event))"
    >
      {{ $t('traceability.repeatedOnly') }}
    </el-checkbox>
    <el-button native-type="submit" type="primary" :icon="Search" :loading="loading" data-test="trace-query">
      {{ $t('traceability.query') }}
    </el-button>
  </form>
</template>

<script setup lang="ts">
import { Search } from '@element-plus/icons-vue'
import type { TraceabilityJob, TraceabilityOutcome } from '../../api/traceability'
import { outcomeLabel } from './traceability.mapper'
import type { RecordFilterModel } from './traceability.types'

const props = withDefaults(defineProps<{
  modelValue: RecordFilterModel
  jobs: TraceabilityJob[]
  outcomes?: TraceabilityOutcome[]
  loading?: boolean
}>(), {
  outcomes: () => ['Passed', 'Failed', 'Unknown', 'NotEvaluated'],
  loading: false
})

const emit = defineEmits<{
  'update:modelValue': [value: RecordFilterModel]
  submit: []
}>()

function patch<K extends keyof RecordFilterModel>(key: K, value: RecordFilterModel[K] | undefined): void {
  emit('update:modelValue', { ...props.modelValue, [key]: value as RecordFilterModel[K] })
}
</script>
