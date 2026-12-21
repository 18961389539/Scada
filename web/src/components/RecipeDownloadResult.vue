<template>
  <div class="recipe-download-result" data-test="recipe-download-result">
    <el-alert v-if="download.unknownCount" type="error" :title="$t('recipesView.unknownCheckField')" :closable="false" show-icon data-test="recipe-result-unknown" />
    <el-table :data="rows" size="small" :row-class-name="rowClass" data-test="recipe-download-results">
      <el-table-column prop="name" :label="$t('recipesView.parameters')" min-width="110" show-overflow-tooltip />
      <el-table-column :label="$t('recipesView.oldValue')" width="85"><template #default="{ row }">{{ fmt(row.before) }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.targetValue')" width="85"><template #default="{ row }">{{ fmt(row.target) }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.readBackValue')" width="85"><template #default="{ row }">{{ fmt(row.readBack) }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.toleranceLabel')" width="80"><template #default="{ row }">{{ fmt(row.tolerance) }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.commandId')" min-width="130" show-overflow-tooltip><template #default="{ row }">{{ row.commandId || '—' }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.confirmedBy')" width="95" show-overflow-tooltip><template #default="{ row }">{{ row.confirmedBy || '—' }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.status')" width="90">
        <template #default="{ row }"><el-tag size="small" :type="statusType(row.status)">{{ labels[row.status] ?? row.status }}</el-tag></template>
      </el-table-column>
      <el-table-column :label="$t('recipesView.checkedAt')" width="150"><template #default="{ row }">{{ row.checkedTs ? formatTime(row.checkedTs) : '—' }}</template></el-table-column>
      <el-table-column prop="message" :label="$t('recipesView.message')" min-width="180" show-overflow-tooltip />
    </el-table>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { RecipeDownload } from '../api/recipes'
import { formatTime } from '../utils'
import { formatRecipeNumber } from '../utils/recipeFormat'
import { tr } from '../i18n'

const props = defineProps<{ download: RecipeDownload }>()
const order: Record<string, number> = { unknown: 0, failed: 1, staged: 2, done: 3, pending: 4, skipped: 5 }
const rows = computed(() => [...props.download.results].sort((left, right) => (order[left.status] ?? 6) - (order[right.status] ?? 6)))
const labels: Record<string, string> = { pending: tr('recipesView.wait'), staged: tr('recipesView.partialCheckStaged'), done: tr('recipesView.done'), failed: tr('recipesView.failed'), unknown: tr('recipesView.unknown'), skipped: tr('recipesView.notWritten') }
function fmt(value: number | null | undefined): string { return formatRecipeNumber(value) }
function statusType(status: string): 'danger' | 'success' | 'warning' | 'info' | undefined {
  return status === 'unknown' || status === 'failed' ? 'danger' : status === 'done' ? 'success' : status === 'staged' ? 'warning' : 'info'
}
function rowClass({ row }: { row: { status: string } }): string {
  return row.status === 'unknown' ? 'unknown-row' : row.status === 'failed' ? 'failed-row' : row.status === 'staged' ? 'staged-row' : ''
}
</script>

<style scoped>
.unknown-row,
.failed-row { --el-table-tr-bg-color: var(--el-color-danger-light-9); }
.staged-row { --el-table-tr-bg-color: var(--el-color-warning-light-9); }
</style>