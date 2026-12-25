<template>
  <div class="traceability-job-config">
    <el-button v-if="canConfigure" :icon="Plus" type="primary" data-test="trace-add" @click="emit('add')">
      {{ $t('traceability.add') }}
    </el-button>
    <el-table :data="jobs" data-test="trace-jobs" :empty-text="metaError || $t('traceability.empty')">
      <el-table-column prop="name" :label="$t('traceability.job')" min-width="160" show-overflow-tooltip />
      <el-table-column :label="$t('traceability.trigger')" min-width="180" show-overflow-tooltip>
        <template #default="{ row }">{{ tagName(row.triggerTagId) }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.snSource')" min-width="140" show-overflow-tooltip>
        <template #default="{ row }">{{ sourceLabel(row.snSource) }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.enabled')" width="100" show-overflow-tooltip>
        <template #default="{ row }">{{ $t(row.enabled ? 'traceability.yes' : 'traceability.no') }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.state')" min-width="160" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tooltip :content="row.status.error || stateLabel(row.status.state)">
            <span>{{ stateLabel(row.status.state) }}</span>
          </el-tooltip>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.connection')" min-width="140" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tooltip v-if="isScanner(row.snSource)" :content="row.scannerStatus?.error || scannerStateLabel(row.scannerStatus?.state)">
            <span>{{ scannerStateLabel(row.scannerStatus?.state) }}</span>
          </el-tooltip>
          <span v-else>-</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.warning')" min-width="200" show-overflow-tooltip>
        <template #default="{ row }">
          <span v-if="row.warning" data-test="trace-job-warning">{{ row.warning }}</span><span v-else>-</span>
        </template>
      </el-table-column>
      <el-table-column width="70">
        <template #default="{ row }">
          <el-tooltip :content="$t('traceability.edit')">
            <el-button
              v-if="row.canConfigure"
              :icon="Edit"
              :aria-label="$t('traceability.edit')"
              data-test="trace-edit"
              @click="emit('edit', row)"
            />
          </el-tooltip>
        </template>
      </el-table-column>
    </el-table>
  </div>
</template>

<script setup lang="ts">
import { Edit, Plus } from '@element-plus/icons-vue'
import type { TraceabilityJob } from '../../api/traceability'
import {
  isScanner,
  scannerStateLabel,
  sourceLabel,
  stateLabel
} from './traceability.mapper'

withDefaults(defineProps<{
  jobs: TraceabilityJob[]
  tagName: (id: number) => string
  metaError?: string
  canConfigure?: boolean
}>(), {
  metaError: '',
  canConfigure: false
})

const emit = defineEmits<{
  add: []
  edit: [job: TraceabilityJob]
}>()
</script>
