<template>
  <div class="recipe-check-summary">
    <el-alert v-if="differences.length" type="warning" :title="confirmationMessage" :closable="false" show-icon data-test="recipe-confirmation-changed" />
    <ul v-if="differences.length" class="confirmation-differences" data-test="recipe-confirmation-differences">
      <li v-for="difference in differences" :key="`${difference.key}-${difference.field}`" class="tiny danger">{{ difference.message }}</li>
    </ul>
    <template v-if="check">
      <el-tag v-if="check.dualApproval" size="small" type="warning" data-test="recipe-dialog-dual">{{ $t('recipesView.dualApprovalRequired') }}</el-tag>
      <p v-if="check.lastDownload" class="tiny muted" data-test="recipe-last-download">{{ $t('recipesView.lastDownloadMeta', [check.lastDownload.id, check.lastDownload.version, formatTime(check.lastDownload.ts)]) }}</p>
      <p v-else class="tiny muted" data-test="recipe-last-download">{{ $t('recipesView.lastDownloadNone') }}</p>
      <div v-if="refusalGroups.length" class="refusal-groups" data-test="recipe-check-refusals">
        <div v-for="group in refusalGroups" :key="group.code" class="tiny">
          <span class="muted">{{ group.label }}</span> <span class="danger">{{ group.messages.join('；') }}</span>
        </div>
      </div>
      <el-table :data="check.parameters" size="small" data-test="recipe-check" :row-class-name="checkRowClass">
        <el-table-column prop="name" :label="$t('recipesView.parameters')" width="110" show-overflow-tooltip />
        <el-table-column prop="tagName" :label="$t('recipesView.tags')" min-width="140" show-overflow-tooltip />
        <el-table-column :label="$t('recipesView.currentTarget')" width="150" show-overflow-tooltip>
          <template #default="{ row }">{{ fmt(row.current) }} → <strong>{{ fmt(row.target) }}</strong> {{ row.unit }}</template>
        </el-table-column>
        <el-table-column :label="$t('recipesView.tolerance')" width="150" show-overflow-tooltip>
          <template #default="{ row }"><span :class="exceedsTolerance(row) ? 'danger' : 'muted'">{{ deviationText(row) }}</span> <el-tag v-if="exceedsTolerance(row)" size="small" type="warning">{{ $t('recipesView.overTolerance') }}</el-tag></template>
        </el-table-column>
        <el-table-column :label="$t('recipesView.lastActual')" width="100" show-overflow-tooltip><template #default="{ row }">{{ fmt(row.lastValue) }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.check')" min-width="200" show-overflow-tooltip>
          <template #default="{ row }">
            <span v-if="row.refusals.length" class="tiny danger">{{ row.refusals.join('；') }}</span>
            <el-tag v-else class="tag-quiet" :type="undefined" size="small">{{ $t('recipesView.passed') }}</el-tag>
          </template>
        </el-table-column>
      </el-table>
      <p v-if="!check.ok" class="danger tiny">{{ $t('recipesView.someParametersFailedChecksBatch') }}</p>
      <p v-for="reason in check.refusals" :key="reason" class="danger tiny">{{ reason }}</p>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { RecipeCheck, RecipeParamCheck } from '../api/recipes'
import type { RecipeCheckDifference } from '../composables/useRecipeDownloadConfirmation'
import { formatTime } from '../utils'
import { formatRecipeNumber } from '../utils/recipeFormat'
import { tr } from '../i18n'

const props = defineProps<{
  check: RecipeCheck | null
  differences: RecipeCheckDifference[]
  confirmationMessage: string
}>()

const refusalGroupLabels: Record<string, string> = {
  device: 'recipesView.refusalGroupDevice',
  lockout: 'recipesView.refusalGroupLockout',
  quality: 'recipesView.refusalGroupQuality',
  limit: 'recipesView.refusalGroupLimit',
  permit: 'recipesView.refusalGroupPermit'
}

const refusalGroups = computed(() => {
  const groups = new Map<string, string[]>()
  for (const parameter of props.check?.parameters ?? []) {
    for (const item of parameter.refusalItems ?? []) {
      const code = item.code.split('.')[0] || 'other'
      const messages = groups.get(code) ?? []
      if (!messages.includes(item.message)) messages.push(item.message)
      groups.set(code, messages)
    }
  }
  return [...groups.entries()].map(([code, messages]) => ({ code, label: tr(refusalGroupLabels[code] ?? 'recipesView.refusalGroupOther'), messages }))
})
const fmt = (value: number | null | undefined): string => formatRecipeNumber(value)
function exceedsTolerance(row: RecipeParamCheck): boolean {
  return row.current != null && Math.abs(row.target - row.current) > Math.max(row.currentTolerance ?? 0, 1e-9)
}
function deviationText(row: RecipeParamCheck): string {
  return row.current == null ? '—' : `${fmt(Math.abs(row.target - row.current))} / ±${formatRecipeNumber(row.currentTolerance, row.currentTolerance)}`
}
function checkRowClass({ row }: { row: RecipeParamCheck }): string {
  const classes: string[] = []
  if (props.differences.some(difference => difference.key === row.key)) classes.push('stale-row')
  if (exceedsTolerance(row)) classes.push('over-tolerance-row')
  return classes.join(' ')
}
</script>

<style scoped>
.confirmation-differences { margin: 0 0 8px; padding-left: 1.2em; }
.refusal-groups { margin: 6px 0; }
:deep(.stale-row), :deep(.over-tolerance-row) { background: var(--el-color-warning-light-9); }
</style>