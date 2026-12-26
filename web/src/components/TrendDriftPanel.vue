<template>
  <el-drawer v-model="visible" :title="$t('trendDrift.title')" size="min(960px, 100%)" data-test="trend-drift">
    <p class="tiny muted">{{ $t('trendDrift.hint') }}</p>
    <div class="toolbar wrap drift-toolbar">
      <el-button :loading="loading" data-test="trend-drift-refresh" @click="load">{{ $t('trendDrift.refresh') }}</el-button>
      <el-button :loading="validating" data-test="trend-drift-validate" @click="validate">{{ $t('trendDrift.validate') }}</el-button>
      <span class="tiny muted">{{ $t('trendDrift.range', [formatTime(props.from), formatTime(props.to)]) }}</span>
    </div>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="trend-drift-error" />
    <template v-if="report">
      <el-alert :title="$t('trendDrift.observationOnly')" type="info" :closable="false" show-icon data-test="trend-drift-observation-note" />
      <el-empty v-if="!report.advisories.length" :description="$t('trendDrift.none')" data-test="trend-drift-empty" />
      <el-table v-else :data="report.advisories" size="small" data-test="trend-drift-advisories">
        <el-table-column :label="$t('trendDrift.tag')" min-width="150" show-overflow-tooltip><template #default="{ row }">{{ tagName(row.tagId) }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.kind')" width="150" show-overflow-tooltip><template #default="{ row }"><el-tag size="small" type="info">{{ $t('trendDrift.levelObservation') }}</el-tag> {{ $t('trendDrift.baselineDeviation') }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.evidence')" min-width="320" show-overflow-tooltip><template #default="{ row }">{{ evidenceText(row) }}</template></el-table-column>
      </el-table>
      <div class="panel-subtitle">{{ $t('trendDrift.detail') }}</div>
      <el-table :data="report.tags" size="small" data-test="trend-drift-tags">
        <el-table-column :label="$t('trendDrift.tag')" min-width="150" show-overflow-tooltip><template #default="{ row }">{{ tagName(row.tagId) }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.baseline')" min-width="160" show-overflow-tooltip><template #default="{ row }">{{ formatNumber(row.baselineMean) }} / {{ formatNumber(row.baselineStdDev) }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.recent')" width="110" show-overflow-tooltip><template #default="{ row }">{{ formatNumber(row.recentMean) }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.zScore')" width="100" show-overflow-tooltip><template #default="{ row }">{{ formatNumber(row.zScore) }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.sustained')" width="110" show-overflow-tooltip><template #default="{ row }">{{ $t('trendDrift.minutes', [Math.round(row.sustainedOutMs / 60_000)]) }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.slope')" width="120" show-overflow-tooltip><template #default="{ row }">{{ formatNumber(row.recentSlopePerHour) }}</template></el-table-column>
        <el-table-column :label="$t('trendDrift.batches')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.baselineBatches }}</template></el-table-column>
      </el-table>
    </template>
    <el-alert v-if="validation" :title="validationTitle" type="warning" :closable="false" show-icon data-test="trend-drift-validation">
      <p class="tiny">{{ $t('trendDrift.validationDetail', [validation.windows, validation.advisories, validation.confirmedByAlarm, validation.unconfirmed]) }}</p>
      <p class="tiny muted">{{ validation.note }}</p>
    </el-alert>
  </el-drawer>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { historyApi } from '../api'
import { errorMessage } from '../api/http'
import { formatTime } from '../utils'
import { tr } from '../i18n'
import type { TrendAdvisory, TrendDriftReport, TrendDriftValidationReport } from '../types'

const props = defineProps<{ modelValue: boolean; tags: { id: number; name: string }[]; from: number; to: number }>()
const emit = defineEmits<{ 'update:modelValue': [boolean] }>()
const visible = computed({ get: () => props.modelValue, set: value => emit('update:modelValue', value) })
const report = ref<TrendDriftReport | null>(null)
const validation = ref<TrendDriftValidationReport | null>(null)
const loading = ref(false), validating = ref(false), error = ref('')
let activeRequest: AbortController | null = null
function abortActive(): void { activeRequest?.abort(); activeRequest = null }
function isCancelled(cause: unknown): boolean {
  const err = cause as { code?: string; name?: string } | null
  return err?.code === 'ERR_CANCELED' || err?.name === 'CanceledError' || err?.name === 'AbortError'
}
onBeforeUnmount(abortActive)
const tagNames = computed(() => new Map(props.tags.map(tag => [tag.id, tag.name])))
const validationTitle = computed(() => tr('trendDrift.validationTitle', [
  validation.value?.potentialFalsePositiveRate == null ? '—' : `${Math.round(validation.value.potentialFalsePositiveRate * 100)}%`
]))
function tagName(tagId: number): string { return tagNames.value.get(tagId) ?? `#${tagId}` }
function formatNumber(value: number | null | undefined): string { return value == null ? '—' : Number(value.toFixed(3)).toString() }
function evidenceText(row: TrendAdvisory): string {
  const evidence = row.evidence
  return `${tr('trendDrift.baseline')} ${formatNumber(evidence.baselineMean)} / ${formatNumber(evidence.baselineStdDev)} · ${tr('trendDrift.recent')} ${formatNumber(evidence.recentMean)} · ${tr('trendDrift.zScore')} ${formatNumber(evidence.zScore)} · ${tr('trendDrift.sustained')} ${tr('trendDrift.minutes', [evidence.sustainedMinutes])}`
}
async function load(): Promise<void> {
  if (!props.tags.length || loading.value) return
  abortActive()
  const controller = new AbortController()
  activeRequest = controller
  loading.value = true; error.value = ''
  try { report.value = await historyApi.drift(props.tags.map(tag => tag.id), props.from, props.to, 72, 24, 20, controller.signal) }
  catch (cause) { if (!controller.signal.aborted && !isCancelled(cause)) error.value = errorMessage(cause, tr('trendsView.analysisFailed')) }
  finally { if (activeRequest === controller) activeRequest = null; if (!controller.signal.aborted) loading.value = false }
}
async function validate(): Promise<void> {
  if (!props.tags.length || validating.value) return
  abortActive()
  const controller = new AbortController()
  activeRequest = controller
  validating.value = true; error.value = ''
  try { validation.value = await historyApi.driftValidation(props.tags.map(tag => tag.id), props.from, props.to, 72, 24, 20, controller.signal) }
  catch (cause) { if (!controller.signal.aborted && !isCancelled(cause)) error.value = errorMessage(cause, tr('trendsView.analysisFailed')) }
  finally { if (activeRequest === controller) activeRequest = null; if (!controller.signal.aborted) validating.value = false }
}
watch(() => props.modelValue, open => { if (open) void load(); else abortActive() }, { immediate: true })
</script>

<style scoped>
.drift-toolbar { margin-bottom: 10px; }
.panel-subtitle { margin: 12px 0 6px; font-weight: 600; }
</style>
