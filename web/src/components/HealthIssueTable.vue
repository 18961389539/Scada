<script setup lang="ts">
import type { SystemHealthIssue } from '../api/systemHealth'
import { formatTime } from '../utils'
import { healthModuleLabel } from './healthFormat'

defineProps<{ issues: SystemHealthIssue[] }>()
defineEmits<{ (e: 'navigate', path: string): void }>()
</script>

<template>
  <div class="issue-table" data-test="health-issue-table">
    <div v-if="!issues.length" class="issue-empty" data-test="health-no-issues">
      <el-tag type="success" effect="plain" size="small">{{ $t('healthCenter.noIssues') }}</el-tag>
      <span class="tiny muted">{{ $t('healthCenter.noIssuesHint') }}</span>
    </div>
    <el-table v-else :data="issues" size="small" row-key="code" border>
      <el-table-column :label="$t('healthCenter.columns.severity')" width="92">
        <template #default="{ row }">
          <el-tag
            :type="row.severity === 'error' ? 'danger' : 'warning'"
            size="small"
            effect="dark"
          >{{ $t(`healthCenter.severity.${row.severity}`) }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('healthCenter.columns.module')" width="110">
        <template #default="{ row }">{{ healthModuleLabel(row.module) }}</template>
      </el-table-column>
      <el-table-column :label="$t('healthCenter.columns.issue')" min-width="200">
        <template #default="{ row }">
          <div class="issue-title">{{ row.title }}</div>
          <div v-if="row.diagnosticDetail" class="tiny muted issue-diagnostic" data-test="health-issue-diagnostic">
            {{ $t('healthCenter.diagnosticDetail') }}: {{ row.diagnosticDetail }}
          </div>
        </template>
      </el-table-column>
      <el-table-column :label="$t('healthCenter.columns.cause')" min-width="190">
        <template #default="{ row }"><span class="issue-text">{{ row.cause }}</span></template>
      </el-table-column>
      <el-table-column :label="$t('healthCenter.columns.impact')" min-width="190">
        <template #default="{ row }"><span class="issue-text">{{ row.impact }}</span></template>
      </el-table-column>
      <el-table-column :label="$t('healthCenter.columns.suggestion')" min-width="210">
        <template #default="{ row }"><span class="issue-text">{{ row.suggestion }}</span></template>
      </el-table-column>
      <el-table-column :label="$t('healthCenter.columns.detectedAt')" width="150">
        <template #default="{ row }"><span class="tiny">{{ formatTime(row.detectedAt) }}</span></template>
      </el-table-column>
      <el-table-column :label="$t('healthCenter.columns.action')" width="96" fixed="right">
        <template #default="{ row }">
          <el-button link type="primary" size="small" data-test="health-issue-detail" @click="$emit('navigate', row.detailPath)">
            {{ $t('healthCenter.viewDetail') }}
          </el-button>
        </template>
      </el-table-column>
    </el-table>
  </div>
</template>

<style scoped>
.issue-empty {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 10px 0;
}
.issue-title { font-weight: 600; }
.issue-text { white-space: normal; line-height: 1.45; }
.issue-diagnostic { margin-top: 4px; overflow-wrap: anywhere; white-space: pre-wrap; }
</style>