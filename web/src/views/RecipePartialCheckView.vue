<template>
  <div class="partial-check" data-test="recipe-partial-check">
    <div class="toolbar">
      <el-button link @click="back">{{ $t('recipesView.partialCheckBack') }}</el-button>
      <span class="spacer" />
      <el-button :loading="loading" @click="load()">{{ $t('recipesView.refresh') }}</el-button>
    </div>
    <h3>{{ $t('recipesView.partialCheckTitle') }}</h3>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="partial-check-error" />
    <template v-if="download">
      <p class="partial-head" data-test="partial-check-head">
        <strong>#{{ download.id }} {{ download.recipeName }} v{{ download.version }}</strong>
        <el-tag size="small" :type="statusType(download.status)">{{ download.statusLabel }}</el-tag>
        <el-tag size="small" :type="download.effective ? 'success' : 'warning'" data-test="partial-check-effective">
          {{ download.effective ? $t('recipesView.partialCheckEffective') : $t('recipesView.partialCheckNotEffective') }}
        </el-tag>
      </p>
      <p v-if="download.message" class="tiny" :class="download.effective ? 'muted' : 'danger'" data-test="partial-check-message">{{ download.message }}</p>
      <p class="tiny muted">{{ $t('recipesView.partialCheckGroupsHint') }}</p>

      <div v-if="download.staging" class="staging-box" data-test="partial-check-staging">
        <h4>{{ $t('recipesView.stagingInfo') }}</h4>
        <p class="tiny">{{ $t('recipesView.stagingApplyTag') }} #{{ download.staging.applyTagId }} · {{ $t('recipesView.stagingApplyCommand') }} {{ download.staging.commandId || '—' }} · {{ $t('recipesView.stagingApplyReadBack') }} {{ fmt(download.staging.readBack) }}</p>
        <p class="tiny" :class="download.staging.status === 'done' ? 'muted' : 'danger'">
          {{ $t('recipesView.stagingApplyStatus') }} {{ stagingStatusLabel(download.staging.status) }}<template v-if="download.staging.message"> · {{ download.staging.message }}</template>
        </p>
      </div>

      <div class="group-bar" data-test="partial-check-groups">
        <el-radio-group v-model="group" size="small">
          <el-radio-button value="all">{{ $t('recipesView.partialCheckAll') }} ({{ download.results.length }})</el-radio-button>
          <el-radio-button value="succeeded">{{ $t('recipesView.partialCheckSucceeded') }} ({{ count('done') }})</el-radio-button>
          <el-radio-button value="staged">{{ $t('recipesView.partialCheckStaged') }} ({{ count('staged') }})</el-radio-button>
          <el-radio-button value="unknown">{{ $t('recipesView.partialCheckUnknown') }} ({{ count('unknown') }})</el-radio-button>
          <el-radio-button value="failed">{{ $t('recipesView.partialCheckFailed') }} ({{ count('failed') }})</el-radio-button>
          <el-radio-button value="notExecuted">{{ $t('recipesView.partialCheckNotExecuted') }} ({{ count('skipped') }})</el-radio-button>
        </el-radio-group>
      </div>

      <el-table :data="rows" size="small" :row-class-name="rowClass" data-test="partial-check-table">
        <el-table-column prop="name" :label="$t('recipesView.parameters')" min-width="110" show-overflow-tooltip />
        <el-table-column :label="$t('recipesView.status')" width="90">
          <template #default="{ row }"><el-tag size="small" :type="paramStatusType(row.status)">{{ paramStatusLabel(row.status) }}</el-tag></template>
        </el-table-column>
        <el-table-column :label="$t('recipesView.oldValue')" width="90"><template #default="{ row }">{{ fmt(row.before) }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.targetValue')" width="90"><template #default="{ row }">{{ fmt(row.target) }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.actualValue')" width="90"><template #default="{ row }">{{ fmt(row.readBack) }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.toleranceLabel')" width="90"><template #default="{ row }">{{ fmt(row.tolerance) }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.commandId')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ row.commandId || '—' }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.confirmedBy')" width="100" show-overflow-tooltip><template #default="{ row }">{{ row.confirmedBy || '—' }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.approvedBy')" width="100" show-overflow-tooltip><template #default="{ row }">{{ row.approvedBy || '—' }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.latestReadBack')" width="130">
          <template #default="{ row }">
            <span>{{ fmt(row.latestReadBack) }}</span>
            <el-tag v-if="row.latestMatches === true" size="small" type="success">{{ $t('recipesView.passed') }}</el-tag>
            <el-tag v-else-if="row.latestMatches === false" size="small" type="danger">{{ $t('recipesView.overTolerance') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('recipesView.latestCheckedBy')" width="150" show-overflow-tooltip>
          <template #default="{ row }">
            <span v-if="row.latestCheckedTs">{{ row.latestCheckedBy || '—' }} · {{ formatTime(row.latestCheckedTs) }}</span>
            <span v-else>—</span>
          </template>
        </el-table-column>
        <el-table-column prop="message" :label="$t('recipesView.message')" min-width="180" show-overflow-tooltip />
      </el-table>

      <div v-if="canControl" class="recheck-box">
        <el-button type="primary" :loading="rechecking" data-test="partial-check-recheck" @click="recheck()">{{ $t('recipesView.partialCheckRecheck') }}</el-button>
      </div>

      <div v-if="needsVerification && canControl" class="verify-box" data-test="download-verify">
        <h4>{{ $t('recipesView.verify') }}</h4>
        <p class="tiny muted">{{ $t('recipesView.verifyEvidenceHint') }}</p>
        <el-radio-group v-model="verifyForm.result">
          <el-radio-button value="Matched">{{ $t('recipesView.verifyMatched') }}</el-radio-button>
          <el-radio-button value="Adjusted">{{ $t('recipesView.verifyAdjusted') }}</el-radio-button>
          <el-radio-button value="Pending">{{ $t('recipesView.verifyPending') }}</el-radio-button>
          <el-radio-button value="Unresolved">{{ $t('recipesView.verifyUnresolved') }}</el-radio-button>
        </el-radio-group>
        <el-input v-model="verifyForm.note" type="textarea" :rows="2" maxlength="500" :placeholder="$t('recipesView.verifyNote')" style="margin-top: 8px" data-test="download-verify-note" />
        <el-button type="primary" :loading="verifying" :disabled="!verifyForm.result" style="margin-top: 8px" data-test="download-verify-submit" @click="submitVerify()">{{ $t('recipesView.submitVerify') }}</el-button>
      </div>
      <div v-else-if="download.needsFieldCheck && download.verifiedTs" class="verify-summary" data-test="download-verified">
        <p class="tiny">{{ download.verifyResolvedTs ? $t('recipesView.verifyResolved') : $t('recipesView.verifyOpen') }}</p>
        <p class="tiny">{{ $t('recipesView.verifiedByAt', [download.verifiedBy, formatTime(download.verifiedTs)]) }} · {{ verifyResultLabel(download.verifyResult) }}</p>
        <p v-if="download.verifyNote" class="tiny muted">{{ download.verifyNote }}</p>
      </div>

      <div v-if="download.verifications?.length" class="verify-history" data-test="recipe-verify-history">
        <h4>{{ $t('recipesView.verifyHistory') }}</h4>
        <ul>
          <li v-for="record in download.verifications" :key="record.id">
            {{ formatTime(record.ts) }} · {{ record.userName }} · {{ verifyResultLabel(record.result) }}<template v-if="record.note"> · {{ record.note }}</template>
          </li>
        </ul>
      </div>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { recipeApi, type RecipeDownload, type RecipeParamResult } from '../api/recipes'
import { errorMessage } from '../api/http'
import { formatTime } from '../utils'
import { formatRecipeNumber } from '../utils/recipeFormat'
import { useAuthStore } from '../stores/auth'
import { can } from '../access/policies'
import { tr } from '../i18n'

type Group = 'all' | 'succeeded' | 'staged' | 'unknown' | 'failed' | 'notExecuted'
type VerifyChoice = 'Matched' | 'Adjusted' | 'Unresolved' | 'Pending' | ''
const route = useRoute(), router = useRouter(), auth = useAuthStore()
const id = Number(route.params.id)
const download = ref<RecipeDownload | null>(null)
const loading = ref(false), error = ref(''), rechecking = ref(false), verifying = ref(false)
const group = ref<Group>('all')
const verifyForm = reactive<{ result: VerifyChoice; note: string }>({ result: '', note: '' })
const verifyResultCode: Record<Exclude<VerifyChoice, ''>, 1 | 2 | 3 | 4> = { Matched: 1, Adjusted: 2, Unresolved: 3, Pending: 4 }
const canControl = computed(() => can(auth.user, 'Control', download.value?.areaId))
const needsVerification = computed(() => {
  const d = download.value
  return !!d && (d.needsVerification ?? (d.needsFieldCheck && !d.verifiedTs))
})
const rows = computed(() => {
  const results = download.value?.results ?? []
  if (group.value === 'all') return results
  if (group.value === 'succeeded') return results.filter(x => x.status === 'done')
  if (group.value === 'staged') return results.filter(x => x.status === 'staged')
  if (group.value === 'unknown') return results.filter(x => x.status === 'unknown')
  if (group.value === 'failed') return results.filter(x => x.status === 'failed')
  return results.filter(x => x.status === 'skipped' || x.status === 'pending')
})
function count(status: string): number {
  return (download.value?.results ?? []).filter(x => status === 'skipped' ? x.status === 'skipped' || x.status === 'pending' : x.status === status).length
}
const fmt = (value: number | null | undefined): string => formatRecipeNumber(value)
function statusType(status: string): 'danger' | 'success' | 'warning' | 'info' | undefined {
  return status === 'Completed' ? 'success' : ['Pending', 'Running'].includes(status) ? 'warning' : ['Failed', 'PartiallyApplied', 'Rejected', 'Aborted'].includes(status) ? 'danger' : 'info'
}
function paramStatusType(status: string): 'danger' | 'success' | 'warning' | 'info' | undefined {
  return status === 'done' ? 'success' : status === 'staged' ? 'warning' : status === 'unknown' || status === 'failed' ? 'danger' : 'info'
}
function paramStatusLabel(status: string): string {
  if (status === 'done') return tr('recipesView.partialCheckSucceeded')
  if (status === 'staged') return tr('recipesView.partialCheckStaged')
  if (status === 'unknown') return tr('recipesView.partialCheckUnknown')
  if (status === 'failed') return tr('recipesView.partialCheckFailed')
  return tr('recipesView.partialCheckNotExecuted')
}
function stagingStatusLabel(status: string | null): string {
  if (status === 'done') return tr('recipesView.stagingApplyDone')
  if (status === 'failed') return tr('recipesView.stagingApplyFailed')
  if (status === 'unknown') return tr('recipesView.stagingApplyUnknown')
  return tr('recipesView.stagingApplyPending')
}
function verifyResultLabel(result: string): string {
  if (result === 'Matched') return tr('recipesView.verifyMatched')
  if (result === 'Adjusted') return tr('recipesView.verifyAdjusted')
  if (result === 'Unresolved') return tr('recipesView.verifyUnresolved')
  if (result === 'Pending') return tr('recipesView.verifyPending')
  return tr('recipesView.notVerified')
}
function rowClass({ row }: { row: RecipeParamResult }): string {
  return row.status === 'unknown' || row.status === 'failed' ? 'failed-row' : row.status === 'staged' ? 'staged-row' : ''
}
async function load(): Promise<void> {
  if (!Number.isFinite(id) || id <= 0) { error.value = tr('recipesView.downloadDetailFailed'); return }
  loading.value = true
  try {
    download.value = await recipeApi.downloadStatus(id)
    error.value = ''
  } catch (e) {
    error.value = errorMessage(e, tr('recipesView.partialCheckLoadFailed'))
  } finally { loading.value = false }
}
async function recheck(): Promise<void> {
  if (rechecking.value || !download.value) return
  rechecking.value = true
  try {
    download.value = await recipeApi.recheck(download.value.id)
    ElMessage.success(tr('recipesView.partialCheckRechecked'))
  } catch (e) {
    error.value = errorMessage(e, tr('recipesView.partialCheckRecheckFailed'))
  } finally { rechecking.value = false }
}
async function submitVerify(): Promise<void> {
  const detail = download.value
  if (!detail || verifying.value) return
  const result = verifyForm.result
  if (!result) { ElMessage.warning(tr('recipesView.verifySelectRequired')); return }
  const note = verifyForm.note.trim()
  const unreliable = detail.results.some(x => x.readBack == null && ['unknown', 'failed', 'done', 'staged'].includes(x.status))
  if ((result !== 'Matched' || unreliable) && !note) { ElMessage.warning(tr('recipesView.verifyNoteRequired')); return }
  verifying.value = true
  try {
    download.value = await recipeApi.verify(detail.id, verifyResultCode[result], note || null)
    ElMessage.success(tr('recipesView.verified'))
  } catch (e) {
    error.value = errorMessage(e, tr('recipesView.verifyFailed'))
  } finally { verifying.value = false }
}
function back(): void { void router.push({ path: '/recipes' }) }
onMounted(() => { void load() })
</script>

<style scoped>
.partial-head { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.group-bar { margin: 10px 0; }
.recheck-box { margin-top: 10px; }
.verify-box, .staging-box { margin-top: 12px; }
.verify-history ul { margin: 4px 0 0; padding-left: 1.2em; }
.danger { color: var(--el-color-danger); }
:deep(.failed-row) { --el-table-tr-bg-color: var(--el-color-danger-light-9); }
:deep(.staged-row) { --el-table-tr-bg-color: var(--el-color-warning-light-9); }
</style>
