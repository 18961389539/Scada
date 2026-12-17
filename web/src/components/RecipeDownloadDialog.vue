<template>
  <el-dialog v-model="visible" :title="$t('hmi.recipeDownloadTitle')" width="920px" append-to-body :close-on-click-modal="!submitting" :close-on-press-escape="!submitting" :show-close="!submitting" data-test="recipe-download-dialog" @closed="reset">
    <p v-if="recipe"><strong>{{ recipe.name }}</strong> <span class="muted">v{{ recipe.publishedVersion ?? recipe.version }} · {{ recipe.templateName }}</span></p>
    <el-alert v-if="error" type="error" :title="error" :closable="false" show-icon data-test="recipe-dialog-error" />
    <el-alert v-if="differences.length" type="warning" :title="confirmationMessage" :closable="false" show-icon data-test="recipe-confirmation-changed" />
    <ul v-if="differences.length" class="confirmation-differences" data-test="recipe-confirmation-differences">
      <li v-for="difference in differences" :key="`${difference.key}-${difference.field}`" class="tiny danger">{{ difference.message }}</li>
    </ul>
    <el-alert v-if="check?.dualApproval" type="warning" :title="$t('hmi.recipeDualHint')" :closable="false" show-icon data-test="recipe-dialog-dual" />
    <div v-if="checking" v-loading="checking" class="recipe-checking" data-test="recipe-checking" />
    <el-button v-else-if="error && !check && !result" class="recipe-recheck" :disabled="submitting" data-test="recipe-dialog-recheck" @click="runCheck()">{{ $t('recipesView.retryCheck') }}</el-button>
    <template v-else-if="check">
      <p v-if="check.lastDownload" class="tiny muted" data-test="recipe-last-download">{{ $t('recipesView.lastDownloadMeta', [check.lastDownload.id, check.lastDownload.version, formatTime(check.lastDownload.ts)]) }}</p>
      <p v-else class="tiny muted" data-test="recipe-last-download">{{ $t('recipesView.lastDownloadNone') }}</p>
      <div v-if="refusalGroups.length" class="recipe-refusal-groups" data-test="recipe-check-refusals">
        <div v-for="group in refusalGroups" :key="group.code" class="tiny">
          <span class="muted">{{ group.label }}</span> <span class="danger">{{ group.messages.join('；') }}</span>
        </div>
      </div>
      <el-table :data="check.parameters" size="small" data-test="recipe-check" :row-class-name="checkRowClass">
        <el-table-column prop="name" :label="$t('hmi.recipeParam')" width="100" show-overflow-tooltip />
        <el-table-column prop="tagName" :label="$t('hmi.recipeTag')" min-width="130" show-overflow-tooltip />
        <el-table-column :label="$t('hmi.recipeChange')" width="150" show-overflow-tooltip><template #default="{ row }">{{ fmt(row.current) }} → <strong>{{ row.target }}</strong> <span class="muted">{{ row.unit }}</span></template></el-table-column>
        <el-table-column :label="$t('hmi.recipeTolerance')" width="140" show-overflow-tooltip>
          <template #default="{ row }"><span :class="exceedsTolerance(row) ? 'danger' : 'muted'">{{ deviationText(row) }}</span> <el-tag v-if="exceedsTolerance(row)" size="small" type="warning">{{ $t('recipesView.overTolerance') }}</el-tag></template>
        </el-table-column>
        <el-table-column :label="$t('hmi.recipeLastActual')" width="95" show-overflow-tooltip><template #default="{ row }">{{ row.lastValue == null ? '—' : fmt(row.lastValue) }}</template></el-table-column>
        <el-table-column :label="$t('hmi.recipeCheck')" min-width="160" show-overflow-tooltip>
          <template #default="{ row }">
            <span v-if="row.refusals.length" class="tiny danger">{{ row.refusals.join('；') }}</span>
            <el-tag v-else class="tag-quiet" size="small">{{ $t('hmi.recipeReady') }}</el-tag>
          </template>
        </el-table-column>
      </el-table>
    </template>
    <div v-if="check && !check.ok" class="recipe-refusals" data-test="recipe-refusals">
      <p v-for="reason in check.refusals" :key="reason" class="danger tiny">{{ reason }}</p>
    </div>
    <el-alert v-if="result" :type="resultType" :title="resultMessage" :closable="false" show-icon data-test="recipe-result" />
    <RecipeDownloadResult v-if="result && result.results.length" :download="result" />
    <template #footer>
      <el-button :disabled="submitting" @click="visible = false">{{ $t('hmi.cancel') }}</el-button>
      <el-button v-if="!result" type="primary" :loading="submitting" :disabled="!canConfirm" data-test="recipe-confirm" @click="confirm()">{{ needsReconfirm ? $t('recipeConfirmation.reconfirm') : $t('hmi.recipeDownload') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { type Recipe, type RecipeDownload, type RecipeParamCheck } from '../api/recipes'
import { useRecipeDownloadConfirmation } from '../composables/useRecipeDownloadConfirmation'
import RecipeDownloadResult from './RecipeDownloadResult.vue'
import { commandErrorMessage, errorMessage } from '../api/http'
import { tr } from '../i18n'
import { formatTime } from '../utils'

const props = defineProps<{ modelValue: boolean; recipe: Recipe | null }>()
const emit = defineEmits<{ 'update:modelValue': [boolean]; completed: [RecipeDownload] }>()
const visible = computed({ get: () => props.modelValue, set: value => emit('update:modelValue', value) })
const result = ref<RecipeDownload | null>(null), error = ref('')
const {
  check, checking, submitting, differences, needsReconfirm, message: confirmationMessage,
  canConfirm, begin, confirm: submitDownload, invalidate
} = useRecipeDownloadConfirmation()
const resultType = computed<'success' | 'warning' | 'error' | 'info'>(() => !result.value ? 'info'
  : result.value.status === 'Completed' ? 'success'
    : ['Pending', 'Running'].includes(result.value.status) ? 'warning'
      : ['Failed', 'PartiallyApplied', 'Rejected', 'Aborted'].includes(result.value.status) ? 'error' : 'info')
const resultMessage = computed(() => result.value ? result.value.message || result.value.statusLabel : '')
function fmt(value: number | null): string { return value == null ? '--' : value.toFixed(2) }
const refusalGroupLabels: Record<string, string> = {
  device: 'recipesView.refusalGroupDevice',
  lockout: 'recipesView.refusalGroupLockout',
  quality: 'recipesView.refusalGroupQuality',
  limit: 'recipesView.refusalGroupLimit',
  permit: 'recipesView.refusalGroupPermit'
}
const refusalGroups = computed(() => {
  const groups = new Map<string, string[]>()
  for (const parameter of check.value?.parameters ?? []) {
    for (const item of parameter.refusalItems ?? []) {
      const code = item.code.split('.')[0] || 'other'
      const messages = groups.get(code) ?? []
      if (!messages.includes(item.message)) messages.push(item.message)
      groups.set(code, messages)
    }
  }
  return [...groups.entries()].map(([code, messages]) => ({ code, label: tr(refusalGroupLabels[code] ?? 'recipesView.refusalGroupOther'), messages }))
})
function exceedsTolerance(row: RecipeParamCheck): boolean {
  return row.current != null && Math.abs(row.target - row.current) > Math.max(row.currentTolerance ?? 0, 1e-9)
}
function deviationText(row: RecipeParamCheck): string {
  return row.current == null ? '—' : `${fmt(Math.abs(row.target - row.current))} / ±${fmt(row.currentTolerance)}`
}
function checkRowClass({ row }: { row: RecipeParamCheck }): string {
  const classes: string[] = []
  if (differences.value.some(difference => difference.key === row.key)) classes.push('stale-row')
  if (exceedsTolerance(row)) classes.push('over-tolerance-row')
  return classes.join(' ')
}
async function runCheck(): Promise<void> {
  const recipe = props.recipe
  if (!recipe) return
  error.value = ''; result.value = null
  try { await begin(recipe) }
  catch (e) { error.value = errorMessage(e, tr('hmi.recipeCheckFailed')) }
}
async function confirm(): Promise<void> {
  const recipe = props.recipe
  if (!recipe || !canConfirm.value) return
  error.value = ''
  try {
    const download = await submitDownload()
    if (!download) {
      if (!differences.value.length && confirmationMessage.value) error.value = confirmationMessage.value
      return
    }
    result.value = download
    emit('completed', download)
    if (download.status === 'Pending') ElMessage.warning(tr('hmi.recipePending'))
    else if (download.status === 'Completed') ElMessage.success(tr('hmi.recipeCompleted'))
    else if (['Failed', 'PartiallyApplied', 'Rejected'].includes(download.status)) ElMessage.error(download.message || tr('hmi.recipeFailed'))
  } catch (e) {
    error.value = commandErrorMessage(e, tr('hmi.recipeFailed'))
    if (!(e as { response?: unknown }).response) invalidate()
  }
}
function reset(): void { result.value = null; error.value = ''; invalidate() }
watch(() => [props.modelValue, props.recipe?.id, props.recipe?.version] as const, () => { if (props.modelValue) void runCheck() })
</script>

<style scoped>
.recipe-checking { min-height: 120px; }
.recipe-refusals { margin-top: 8px; }
.recipe-recheck { margin-top: 8px; }
.recipe-refusal-groups { margin: 6px 0; }
.confirmation-differences { margin: 0 0 8px; padding-left: 1.2em; }
:deep(.stale-row), :deep(.over-tolerance-row) { background: var(--el-color-warning-light-9); }
</style>