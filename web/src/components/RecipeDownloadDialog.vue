<template>
  <el-dialog v-model="visible" :title="$t('hmi.recipeDownloadTitle')" width="920px" append-to-body :close-on-click-modal="!submitting" :close-on-press-escape="!submitting" :show-close="!submitting" data-test="recipe-download-dialog" @closed="reset">
    <p v-if="recipe"><strong>{{ recipe.name }}</strong> <span class="muted">v{{ recipe.publishedVersion ?? recipe.version }} · {{ recipe.templateName }}</span></p>
    <el-alert v-if="error" type="error" :title="error" :closable="false" show-icon data-test="recipe-dialog-error" />
    <div v-if="checking" v-loading="checking" class="recipe-checking" data-test="recipe-checking" />
    <el-button v-else-if="error && !check && !result" class="recipe-recheck" :disabled="submitting" data-test="recipe-dialog-recheck" @click="runCheck()">{{ $t('recipesView.retryCheck') }}</el-button>
    <RecipeCheckSummary v-else-if="check" :check="check" :differences="differences" :confirmation-message="confirmationMessage" />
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
import { type Recipe, type RecipeDownload } from '../api/recipes'
import { useRecipeDownloadConfirmation } from '../composables/useRecipeDownloadConfirmation'
import RecipeCheckSummary from './RecipeCheckSummary.vue'
import RecipeDownloadResult from './RecipeDownloadResult.vue'
import { commandErrorMessage, errorMessage } from '../api/http'
import { tr } from '../i18n'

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
.recipe-recheck { margin-top: 8px; }
</style>