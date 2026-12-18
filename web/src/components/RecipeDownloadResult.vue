<template>
  <div class="recipe-download-result" data-test="recipe-download-result">
    <el-alert v-if="download.unknownCount" type="error" :title="$t('recipesView.unknownCheckField')" :closable="false" show-icon data-test="recipe-result-unknown" />
    <el-table :data="rows" size="small" :row-class-name="rowClass" data-test="recipe-download-results">
      <el-table-column prop="name" :label="$t('recipesView.parameters')" min-width="110" show-overflow-tooltip />
      <el-table-column :label="$t('recipesView.targetValue')" width="90"><template #default="{ row }">{{ fmt(row.target) }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.readBackValue')" width="90"><template #default="{ row }">{{ fmt(row.readBack) }}</template></el-table-column>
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
const order: Record<string, number> = { unknown: 0, failed: 1, done: 2, pending: 3, skipped: 4 }
const rows = computed(() => [...props.download.results].sort((left, right) => (order[left.status] ?? 5) - (order[right.status] ?? 5)))
const labels: Record<string, string> = { pending: tr('recipesView.wait'), done: tr('recipesView.done'), failed: tr('recipesView.failed'), unknown: tr('recipesView.unknown'), skipped: tr('recipesView.notWritten') }
function fmt(value: number | null): string { return formatRecipeNumber(value) }
function statusType(status: string): 'danger' | 'success' | 'info' | undefined {
  return status === 'unknown' || status === 'failed' ? 'danger' : status === 'done' ? 'success' : 'info'
}
function rowClass({ row }: { row: { status: string } }): string {
  return row.status === 'unknown' ? 'unknown-row' : row.status === 'failed' ? 'failed-row' : ''
}
</script>

<style scoped>
.unknown-row,
.failed-row { --el-table-tr-bg-color: var(--el-color-danger-light-9); }
</style>