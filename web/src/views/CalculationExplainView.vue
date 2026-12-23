<template>
  <div class="page">
    <div class="panel">
      <div class="toolbar wrap">
        <el-input v-model="search" clearable :placeholder="$t('calculationExplain.searchPlaceholder')" :aria-label="$t('calculationExplain.searchPlaceholder')" style="width: 260px" data-test="explain-search" />
        <el-switch v-model="automatic" :active-text="$t('calculationExplain.autoRefresh')" />
        <el-button :loading="loading" data-test="explain-refresh" @click="refresh()">{{ $t('calculationExplain.refresh') }}</el-button>
        <span class="spacer" />
        <span v-if="lastRead" class="tiny muted" data-test="explain-last-read">{{ $t('calculationExplain.lastRead', [formatTime(lastRead)]) }}</span>
      </div>
      <el-alert v-if="readError" :title="readError" type="error" :closable="false" show-icon data-test="explain-error" />
      <el-alert v-if="detailError" :title="detailError" type="error" :closable="false" show-icon data-test="explain-detail-error" />
      <p class="page-desc">{{ $t('calculationExplain.description') }}</p>

      <div class="explain-layout">
        <el-table :data="filtered" v-loading="loading" row-key="tagId" highlight-current-row :current-row-key="selectedId"
          :empty-text="$t('calculationExplain.empty')" data-test="explain-table" @current-change="onSelect">
          <el-table-column :label="$t('calculationExplain.output')" min-width="170" show-overflow-tooltip>
            <template #default="{ row }">
              <strong>#{{ row.tagId }} · {{ row.name }}</strong>
              <div class="tiny muted">{{ kindLabel(row.kind) }} · {{ row.output }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('calculationExplain.value')" min-width="140" show-overflow-tooltip>
            <template #default="{ row }">
              <strong>{{ formatValue(row.value) }}</strong> <span class="tiny muted">{{ row.unit || '' }}</span>
              <div>
                <el-tag size="small" :type="row.quality === 'Good' ? undefined : 'warning'" :class="{ 'tag-quiet': row.quality === 'Good' }" data-test="explain-row-quality">{{ qualityLabel(row.quality) }}</el-tag>
                <el-tag v-if="row.simulated" size="small" type="info" data-test="explain-row-simulated">{{ $t('calculationExplain.simulated') }}</el-tag>
              </div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('calculationExplain.formulaVersion')" width="130">
            <template #default="{ row }">
              <span>v{{ row.formulaVersion }}</span>
              <div v-if="abnormalCount(row) > 0" class="tiny danger" data-test="explain-row-abnormal">{{ $t('calculationExplain.abnormalInputs', [abnormalCount(row)]) }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('calculationExplain.evaluatedAt')" width="170">
            <template #default="{ row }">{{ formatTime(row.evaluatedAtTs) }}</template>
          </el-table-column>
        </el-table>

        <div v-if="detail" class="explain-detail" v-loading="detailLoading" data-test="explain-detail">
          <div class="explain-head">
            <div>
              <h3>#{{ detail.explanation.tagId }} · {{ detail.explanation.name }}</h3>
              <span class="tiny muted">{{ kindLabel(detail.explanation.kind) }}<template v-if="detail.explanation.output && detail.explanation.output !== detail.explanation.name"> · {{ detail.explanation.output }}</template></span>
            </div>
            <div class="explain-tags">
              <el-tag :type="detail.explanation.quality === 'Good' ? undefined : 'warning'" data-test="explain-quality">{{ qualityLabel(detail.explanation.quality) }}</el-tag>
              <el-tag v-if="detail.explanation.simulated" type="info" data-test="explain-simulated">{{ $t('calculationExplain.simulated') }}</el-tag>
              <el-tag type="info" data-test="explain-formula-version">{{ $t('calculationExplain.formulaVersionTag', [detail.explanation.formulaVersion]) }}</el-tag>
              <el-tag v-if="versionChanged" type="warning" data-test="explain-version-changed">{{ $t('calculationExplain.versionChanged', [detail.currentFormulaVersion]) }}</el-tag>
            </div>
          </div>
          <el-alert v-if="detail.explanation.error" :title="detail.explanation.error" type="warning" :closable="false" show-icon data-test="explain-result-error" />
          <el-descriptions :column="2" border size="small" class="explain-meta">
            <el-descriptions-item :label="$t('calculationExplain.value')">{{ formatValue(detail.explanation.value) }} <span class="muted">{{ detail.explanation.unit || '' }}</span></el-descriptions-item>
            <el-descriptions-item :label="$t('calculationExplain.evaluatedAt')">{{ formatTime(detail.explanation.evaluatedAtTs) }}</el-descriptions-item>
            <el-descriptions-item v-if="detail.explanation.periodKey" :label="$t('calculationExplain.periodKey')">{{ detail.explanation.periodKey }}</el-descriptions-item>
            <el-descriptions-item v-if="detail.explanation.timeZoneId" :label="$t('calculationExplain.calendar')">{{ detail.explanation.timeZoneId }} · {{ $t('calculationExplain.calendarVersion', [detail.explanation.calendarVersion ?? 0]) }}</el-descriptions-item>
            <el-descriptions-item v-if="detail.explanation.treatment" :label="$t('calculationExplain.treatment')">{{ detail.explanation.treatment }}</el-descriptions-item>
            <el-descriptions-item v-if="detail.explanation.source" :label="$t('calculationExplain.source')">{{ detail.explanation.source }}</el-descriptions-item>
          </el-descriptions>
          <div class="explain-section-title">{{ $t('calculationExplain.formula') }}</div>
          <pre class="formula-box" data-test="explain-formula">{{ detail.explanation.formula }}</pre>

          <div class="explain-section-title">{{ $t('calculationExplain.inputsTitle') }}</div>
          <el-table :data="detail.explanation.inputs" size="small" :empty-text="$t('calculationExplain.noInputs')" data-test="explain-inputs">
            <el-table-column :label="$t('calculationExplain.inputTag')" min-width="150" show-overflow-tooltip>
              <template #default="{ row }"><strong>#{{ row.tagId }}</strong> {{ row.name }}</template>
            </el-table-column>
            <el-table-column :label="$t('calculationExplain.value')" width="110"><template #default="{ row }">{{ formatValue(row.value) }}</template></el-table-column>
            <el-table-column :label="$t('calculationExplain.inputTime')" width="165">
              <template #default="{ row }">{{ row.ts != null ? formatTime(row.ts) : '--' }}<div v-if="row.ageMs != null" class="tiny muted">{{ $t('calculationExplain.age', [row.ageMs, row.maxAgeMs ?? 0]) }}</div></template>
            </el-table-column>
            <el-table-column :label="$t('calculationExplain.unit')" width="90"><template #default="{ row }">{{ row.unit || '--' }}</template></el-table-column>
            <el-table-column :label="$t('calculationExplain.quality')" width="120"><template #default="{ row }"><el-tag size="small" :type="row.quality === 'Good' ? undefined : 'warning'">{{ qualityLabel(row.quality) }}</el-tag></template></el-table-column>
            <el-table-column :label="$t('calculationExplain.simulation')" width="90"><template #default="{ row }"><el-tag v-if="row.simulated" size="small" type="info">{{ $t('calculationExplain.simulated') }}</el-tag><span v-else class="tiny muted">--</span></template></el-table-column>
            <el-table-column :label="$t('calculationExplain.freshness')" min-width="170" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag v-if="row.abnormal" size="small" type="danger" data-test="explain-input-abnormal">{{ $t('calculationExplain.abnormal') }}</el-tag>
                <el-tag v-else-if="row.fresh" size="small" type="success" data-test="explain-input-fresh">{{ $t('calculationExplain.fresh') }}</el-tag>
                <el-tag v-else size="small" type="warning">{{ $t('calculationExplain.stale') }}</el-tag>
                <span v-if="row.issue" class="tiny danger">{{ row.issue }}</span>
                <span v-if="row.treatment" class="tiny muted"> · {{ row.treatment }}</span>
              </template>
            </el-table-column>
          </el-table>

          <template v-if="detail.explanation.chain && detail.explanation.chain.length > 1">
            <div class="explain-section-title">{{ $t('calculationExplain.chainTitle') }}</div>
            <el-table :data="detail.explanation.chain" size="small" data-test="explain-chain">
              <el-table-column :label="$t('calculationExplain.inputTag')" min-width="150" show-overflow-tooltip><template #default="{ row }"><strong>#{{ row.tagId }}</strong> {{ row.name }}</template></el-table-column>
              <el-table-column :label="$t('calculationExplain.formula')" min-width="150" show-overflow-tooltip><template #default="{ row }"><code>{{ row.formula }}</code></template></el-table-column>
              <el-table-column :label="$t('calculationExplain.formulaVersion')" width="90"><template #default="{ row }">v{{ row.formulaVersion }}</template></el-table-column>
              <el-table-column :label="$t('calculationExplain.value')" width="110"><template #default="{ row }">{{ formatValue(row.value) }}</template></el-table-column>
              <el-table-column :label="$t('calculationExplain.quality')" width="120"><template #default="{ row }"><el-tag size="small" :type="row.quality === 'Good' ? undefined : 'warning'">{{ qualityLabel(row.quality) }}</el-tag></template></el-table-column>
              <el-table-column :label="$t('calculationExplain.evaluatedAt')" width="165"><template #default="{ row }">{{ formatTime(row.evaluatedAtTs) }}</template></el-table-column>
            </el-table>
          </template>

          <template v-if="detail.versions.length > 1">
            <div class="explain-section-title">{{ $t('calculationExplain.versionsTitle') }}</div>
            <el-table :data="detail.versions" size="small" data-test="explain-versions">
              <el-table-column :label="$t('calculationExplain.formulaVersion')" width="90"><template #default="{ row }">v{{ row.formulaVersion }}</template></el-table-column>
              <el-table-column :label="$t('calculationExplain.formula')" min-width="160" show-overflow-tooltip><template #default="{ row }"><code>{{ row.formula }}</code></template></el-table-column>
              <el-table-column :label="$t('calculationExplain.value')" width="105"><template #default="{ row }">{{ formatValue(row.value) }}</template></el-table-column>
              <el-table-column :label="$t('calculationExplain.quality')" width="120"><template #default="{ row }"><el-tag size="small" :type="row.quality === 'Good' ? undefined : 'warning'">{{ qualityLabel(row.quality) }}</el-tag></template></el-table-column>
              <el-table-column :label="$t('calculationExplain.evaluatedAt')" width="165"><template #default="{ row }">{{ formatTime(row.evaluatedAtTs) }}</template></el-table-column>
            </el-table>
          </template>
        </div>
        <div v-else class="explain-empty tiny muted">{{ $t('calculationExplain.selectHint') }}</div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { calculationInsightApi, type CalculationExplanation, type CalculationExplanationDetail, type CalculationQuality } from '../api/calculationInsight'
import { errorMessage } from '../api/http'
import { formatTime, formatValue, qualityLabels } from '../utils'
import { tr } from '../i18n'
import { usePolling } from '../composables/usePolling'

const route = useRoute()
const rows = ref<CalculationExplanation[]>([])
const detail = ref<CalculationExplanationDetail | null>(null)
const selectedId = ref<number | null>(null)
const search = ref('')
const loading = ref(false), detailLoading = ref(false)
const readError = ref(''), detailError = ref('')
const automatic = ref(true)
const lastRead = ref(0)
let alive = true, generation = 0, detailGeneration = 0

const filtered = computed(() => {
  const text = search.value.trim().toLowerCase()
  if (!text) return rows.value
  return rows.value.filter(x => `${x.tagId} ${x.name} ${x.output} ${x.formula}`.toLowerCase().includes(text))
})
const versionChanged = computed(() => detail.value?.currentFormulaVersion != null && detail.value.currentFormulaVersion !== detail.value.explanation.formulaVersion)
const abnormalCount = (item: CalculationExplanation): number => item.inputs.filter(input => input.abnormal).length

function kindLabel(kind: string): string {
  return kind === 'calc-job' ? tr('calculationExplain.kindJob') : kind === 'calculated' ? tr('calculationExplain.kindCalculated') : kind
}
function qualityLabel(quality: CalculationQuality | null | undefined): string {
  return quality ? ((qualityLabels as Record<string, string>)[quality] ?? quality) : '--'
}

async function loadDetail(tagId: number): Promise<void> {
  const current = ++detailGeneration
  detailLoading.value = true; detailError.value = ''
  try {
    const result = await calculationInsightApi.explanation(tagId)
    if (alive && current === detailGeneration) detail.value = result
  } catch (e) {
    if (alive && current === detailGeneration) { detailError.value = errorMessage(e, tr('calculationExplain.detailFailed')) }
  } finally { if (alive && current === detailGeneration) detailLoading.value = false }
}
function select(tagId: number | null): void {
  if (tagId == null) return
  selectedId.value = tagId
  void loadDetail(tagId)
}
function onSelect(row: CalculationExplanation | null): void {
  if (row) select(row.tagId)
}
async function refresh(): Promise<void> {
  if (!alive) return
  const current = ++generation
  loading.value = true
  try {
    const list = await calculationInsightApi.listExplanations()
    if (!alive || current !== generation) return
    rows.value = list
    readError.value = ''
    lastRead.value = Date.now()
    const queryId = Number(route.query.tagId)
    const target = queryId > 0 ? queryId : selectedId.value ?? list[0]?.tagId ?? null
    if (target != null) {
      selectedId.value = target
      if (!detail.value || detail.value.explanation.tagId !== target) await loadDetail(target)
    } else {
      detail.value = null
    }
  } catch (e) {
    if (alive && current === generation) readError.value = errorMessage(e, tr('calculationExplain.loadFailed'))
  } finally { if (alive && current === generation) loading.value = false }
}
watch(() => route.query.tagId, () => {
  const id = Number(route.query.tagId)
  if (id > 0) select(id)
})
usePolling(() => refresh(), 3000, { enabled: () => automatic.value && alive && !loading.value })
onMounted(() => { void refresh() })
onBeforeUnmount(() => { alive = false; generation++; detailGeneration++ })
</script>

<style scoped>
.explain-layout { display: grid; grid-template-columns: minmax(360px, 480px) minmax(0, 1fr); gap: 12px; align-items: start; }
@media (max-width: 1100px) { .explain-layout { grid-template-columns: 1fr; } }
.explain-detail { border: 1px solid var(--el-border-color-lighter); border-radius: 6px; padding: 12px; min-width: 0; }
.explain-head { display: flex; justify-content: space-between; gap: 12px; align-items: flex-start; margin-bottom: 8px; }
.explain-head h3 { margin: 0 0 4px; font-size: 16px; }
.explain-tags { display: flex; flex-wrap: wrap; gap: 6px; justify-content: flex-end; }
.explain-meta { margin: 8px 0; }
.explain-section-title { margin: 14px 0 6px; font-weight: 600; font-size: 13px; }
.formula-box { margin: 0; padding: 8px 10px; border-radius: 4px; background: var(--el-fill-color-light); white-space: pre-wrap; overflow-wrap: anywhere; font-size: 12px; max-height: 180px; overflow: auto; }
.explain-empty { padding: 24px; text-align: center; border: 1px dashed var(--el-border-color-lighter); border-radius: 6px; }
</style>
