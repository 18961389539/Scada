<template>
  <div class="page" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('projectSync.title') }}</h3>
        <span class="tiny muted">{{ $t('projectSync.subtitle') }}</span>
        <span class="spacer" />
        <el-button :loading="loading" data-test="sync-refresh" @click="refreshAll">{{ $t('projectSync.refresh') }}</el-button>
      </div>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="block-gap" data-test="sync-error" />

      <h4>{{ $t('projectSync.baselinesTitle') }}</h4>
      <p class="tiny muted">{{ $t('projectSync.baselinesHint') }}</p>
      <div class="toolbar">
        <el-input v-model="baselineKey" :placeholder="$t('projectSync.baselineKey')" :aria-label="$t('projectSync.baselineKey')" style="width: 180px" maxlength="100" data-test="sync-baseline-key" />
        <el-input v-model="baselineName" :placeholder="$t('projectSync.baselineName')" :aria-label="$t('projectSync.baselineName')" style="width: 200px" maxlength="200" data-test="sync-baseline-name" />
        <el-input v-model="baselineNote" :placeholder="$t('projectSync.baselineNote')" :aria-label="$t('projectSync.baselineNote')" style="width: 220px" maxlength="500" data-test="sync-baseline-note" />
        <el-button type="primary" :loading="busy" :disabled="!baselineKey.trim() || !baselineName.trim()" data-test="sync-baseline-create" @click="createBaseline">{{ $t('projectSync.createBaseline') }}</el-button>
      </div>
      <el-table :data="baselines" size="small" max-height="260" :empty-text="$t('projectSync.emptyBaselines')" data-test="sync-baselines">
        <el-table-column prop="baselineKey" :label="$t('projectSync.baselineKey')" min-width="150" show-overflow-tooltip />
        <el-table-column :label="$t('projectSync.version')" width="80"><template #default="{ row }">v{{ row.version }}</template></el-table-column>
        <el-table-column prop="name" :label="$t('projectSync.baselineName')" min-width="180" show-overflow-tooltip />
        <el-table-column prop="source" :label="$t('projectSync.source')" width="100" />
        <el-table-column :label="$t('projectSync.digest')" min-width="180" show-overflow-tooltip><template #default="{ row }"><span class="mono tiny">{{ shortSha(row.contentSha256) }}</span></template></el-table-column>
        <el-table-column :label="$t('projectSync.createdAt')" min-width="170"><template #default="{ row }"><span class="tiny">{{ formatTime(row.createdTs) }} · {{ row.createdBy }}</span></template></el-table-column>
        <el-table-column prop="note" :label="$t('projectSync.note')" min-width="160" show-overflow-tooltip />
      </el-table>

      <h4>{{ $t('projectSync.sitesTitle') }}</h4>
      <p class="tiny muted">{{ $t('projectSync.sitesHint') }}</p>
      <div class="toolbar">
        <el-input v-model="regSiteId" :placeholder="$t('projectSync.siteId')" :aria-label="$t('projectSync.siteId')" style="width: 150px" maxlength="100" data-test="sync-site-id" />
        <el-input v-model="regName" :placeholder="$t('projectSync.siteName')" :aria-label="$t('projectSync.siteName')" style="width: 170px" maxlength="200" data-test="sync-site-name" />
        <el-select v-model="regBaselineKey" filterable allow-create default-first-option :placeholder="$t('projectSync.baselineKey')" style="width: 180px" data-test="sync-site-baseline-key">
          <el-option v-for="k in baselineKeys" :key="k" :value="k" :label="k" />
        </el-select>
        <input type="file" accept=".json,application/json" data-test="sync-site-package" @change="onRegisterFile" />
        <el-button type="primary" :loading="busy" :disabled="!regSiteId.trim() || !regName.trim() || !regBaselineKey.trim() || !regPackage" data-test="sync-site-register" @click="registerSite">{{ $t('projectSync.registerSite') }}</el-button>
      </div>
      <el-table :data="sites" size="small" max-height="300" :empty-text="$t('projectSync.emptySites')" data-test="sync-sites">
        <el-table-column prop="siteId" :label="$t('projectSync.siteId')" min-width="130" show-overflow-tooltip />
        <el-table-column prop="name" :label="$t('projectSync.siteName')" min-width="160" show-overflow-tooltip />
        <el-table-column prop="baselineKey" :label="$t('projectSync.baselineKey')" min-width="130" show-overflow-tooltip />
        <el-table-column :label="$t('projectSync.enabled')" width="90"><template #default="{ row }"><el-tag size="small" :type="row.enabled ? 'success' : 'info'">{{ row.enabled ? $t('projectSync.enabledYes') : $t('projectSync.enabledNo') }}</el-tag></template></el-table-column>
        <el-table-column :label="$t('projectSync.appliedBaseline')" width="120"><template #default="{ row }">{{ row.appliedBaselineVersion ? `v${row.appliedBaselineVersion}` : '—' }}</template></el-table-column>
        <el-table-column :label="$t('projectSync.publishState')" width="160"><template #default="{ row }"><el-tag size="small" :type="sitePublishTone(row.publishState)" data-test="sync-site-publish-state">{{ sitePublishText(row) }}</el-tag></template></el-table-column>
        <el-table-column :label="$t('projectSync.liveDigest')" min-width="160" show-overflow-tooltip><template #default="{ row }"><span class="mono tiny">{{ shortSha(row.liveSha256) }}</span></template></el-table-column>
        <el-table-column :label="$t('projectSync.lockedFields')" min-width="160" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.lockedFields.join(', ') || '—' }}</span></template></el-table-column>
        <el-table-column :label="$t('projectSync.actions')" width="210">
          <template #default="{ row }">
            <el-button link type="primary" size="small" data-test="sync-site-edit" @click="openSiteDialog(row)">{{ $t('projectSync.siteSettings') }}</el-button>
            <el-button link type="primary" size="small" data-test="sync-site-select" @click="selectSite(row.siteId)">{{ $t('projectSync.select') }}</el-button>
          </template>
        </el-table-column>
      </el-table>

      <h4>{{ $t('projectSync.plansTitle') }}</h4>
      <div class="toolbar">
        <el-select v-model="selectedSiteId" :placeholder="$t('projectSync.selectSite')" style="width: 220px" data-test="sync-plan-site">
          <el-option v-for="s in sites" :key="s.siteId" :value="s.siteId" :label="`${s.siteId} · ${s.name}`" />
        </el-select>
        <el-button type="primary" :loading="busy" :disabled="!selectedSiteId" data-test="sync-plan-preview" @click="previewPlan">{{ $t('projectSync.preview') }}</el-button>
        <el-button :loading="busy" :disabled="!canPublish" data-test="sync-plan-publish" @click="publishPlan">{{ $t('projectSync.publish') }}</el-button>
      </div>
      <el-alert v-if="publishResult" :title="publishResultTitle()" :type="publishResultTone()" :closable="false" show-icon class="block-gap" data-test="sync-publish-result">
        <template #default><span v-if="publishResult.receipt.error" class="tiny">{{ publishResult.receipt.error }}</span></template>
      </el-alert>
      <template v-if="plan">
        <el-alert :title="plan.ready ? $t('projectSync.planReady') : $t('projectSync.planNotReady')" :type="plan.ready ? 'success' : 'error'" :closable="false" show-icon data-test="sync-plan-ready" />
        <div class="plan-meta">
          <el-tag size="small" type="info">{{ $t('projectSync.planBaseline', [plan.baselineVersion, shortSha(plan.baselineSha256)]) }}</el-tag>
          <el-tag size="small" :type="planTone(plan.status)">{{ plan.status }}</el-tag>
          <el-tag v-if="plan.lockedFields.length" size="small" type="info">{{ $t('projectSync.planLocks', [plan.lockedFields.join(', ')]) }}</el-tag>
          <el-tag v-if="plan.rollbackBaselineVersion" size="small" type="warning">{{ $t('projectSync.rollbackVersion', [plan.rollbackBaselineVersion]) }}</el-tag>
          <span v-else class="tiny muted">{{ $t('projectSync.rollbackSnapshot', [shortSha(plan.rollbackSnapshotSha256)]) }}</span>
          <span class="tiny muted" data-test="sync-plan-summary">{{ $t('projectSync.planSummary', [plan.summary.totalRows, plan.summary.masterUpdated, plan.summary.added, plan.summary.locked, plan.summary.conflicts, plan.summary.siteKept]) }}</span>
        </div>
        <el-alert v-for="e in plan.errors" :key="`pe-${e}`" :title="e" type="error" :closable="false" show-icon class="block-gap" />
        <el-alert v-for="w in plan.warnings" :key="`pw-${w}`" :title="w" type="warning" :closable="false" show-icon class="block-gap" />
        <div v-if="plan.risks.length" class="block-gap" data-test="sync-plan-risks">
          <h5 class="section-title">{{ $t('projectSync.risksTitle') }}</h5>
          <div v-for="r in plan.risks" :key="r.code" class="risk-row">
            <el-tag size="small" :type="riskTone(r.level)">{{ r.level }}</el-tag>
            <span class="tiny">{{ r.message }}</span>
          </div>
        </div>
        <div v-if="plan.dependencies.length" class="block-gap" data-test="sync-plan-dependencies">
          <h5 class="section-title">{{ $t('projectSync.dependenciesTitle') }}</h5>
          <el-table :data="plan.dependencies" size="small" max-height="180">
            <el-table-column prop="kind" :label="$t('projectSync.depKind')" width="130" />
            <el-table-column prop="target" :label="$t('projectSync.depTarget')" min-width="180" show-overflow-tooltip />
            <el-table-column prop="requiredBy" :label="$t('projectSync.depRequiredBy')" min-width="180" show-overflow-tooltip />
            <el-table-column :label="$t('projectSync.depSatisfied')" width="100"><template #default="{ row }"><el-tag size="small" :type="row.satisfied ? 'success' : 'danger'">{{ row.satisfied ? $t('projectSync.yes') : $t('projectSync.no') }}</el-tag></template></el-table-column>
            <el-table-column prop="detail" min-width="180" show-overflow-tooltip />
          </el-table>
        </div>
        <h5 class="section-title">{{ $t('projectSync.changesTitle') }}</h5>
        <el-table :data="plan.changes" size="small" max-height="420" :empty-text="$t('projectSync.noChanges')" data-test="sync-plan-changes">
          <el-table-column prop="sectionLabel" :label="$t('projectSync.section')" width="110" />
          <el-table-column prop="objectKey" :label="$t('projectSync.object')" min-width="160" show-overflow-tooltip />
          <el-table-column prop="field" :label="$t('projectSync.field')" min-width="150" show-overflow-tooltip />
          <el-table-column prop="baseValue" :label="$t('projectSync.baseValue')" min-width="120" show-overflow-tooltip />
          <el-table-column prop="masterValue" :label="$t('projectSync.masterValue')" min-width="120" show-overflow-tooltip />
          <el-table-column prop="liveValue" :label="$t('projectSync.liveValue')" min-width="120" show-overflow-tooltip />
          <el-table-column prop="resultValue" :label="$t('projectSync.resultValue')" min-width="120" show-overflow-tooltip />
          <el-table-column :label="$t('projectSync.outcome')" width="150">
            <template #default="{ row }">
              <el-tag size="small" :type="outcomeTone(row.outcome)">{{ outcomeText(row) }}</el-tag>
            </template>
          </el-table-column>
        </el-table>
      </template>

      <h4>{{ $t('projectSync.receiptsTitle') }}</h4>
      <el-table :data="receipts" size="small" max-height="260" :empty-text="$t('projectSync.emptyReceipts')" data-test="sync-receipts">
        <el-table-column prop="receiptId" :label="$t('projectSync.receiptId')" width="110" />
        <el-table-column :label="$t('projectSync.baseline')" width="80"><template #default="{ row }">v{{ row.baselineVersion }}</template></el-table-column>
        <el-table-column :label="$t('projectSync.status')" width="120"><template #default="{ row }"><el-tag size="small" :type="receiptTone(row.status)">{{ row.status }}</el-tag></template></el-table-column>
        <el-table-column :label="$t('projectSync.baselineAdvanced')" width="110"><template #default="{ row }">{{ row.baselineAdvanced ? $t('projectSync.yes') : $t('projectSync.no') }}</template></el-table-column>
        <el-table-column :label="$t('projectSync.targetDigest')" min-width="150" show-overflow-tooltip><template #default="{ row }"><span class="mono tiny">{{ shortSha(row.targetSha256) }}</span></template></el-table-column>
        <el-table-column prop="error" :label="$t('projectSync.error')" min-width="180" show-overflow-tooltip />
        <el-table-column :label="$t('projectSync.publishedAt')" min-width="160"><template #default="{ row }"><span class="tiny">{{ formatTime(row.publishedTs) }} · {{ row.publishedBy }}</span></template></el-table-column>
        <el-table-column :label="$t('projectSync.appliedAt')" min-width="160"><template #default="{ row }"><span class="tiny" data-test="sync-receipt-applied">{{ row.appliedTs ? `${formatTime(row.appliedTs)} · ${row.appliedBy ?? '—'}` : '—' }}</span></template></el-table-column>
        <el-table-column :label="$t('projectSync.actions')" width="200"><template #default="{ row }">
          <el-button link type="primary" size="small" data-test="sync-receipt-download" @click="downloadReceipt(row)">{{ $t('projectSync.downloadPackage') }}</el-button>
          <el-button v-if="canConfirmReceipt(row)" link type="success" size="small" data-test="sync-receipt-apply" @click="openApplyDialog(row)">{{ $t('projectSync.confirmApply') }}</el-button>
        </template></el-table-column>
      </el-table>
    </div>

    <el-dialog v-model="siteDialog" :title="$t('projectSync.siteSettingsTitle', [editSite?.siteId ?? ''])" width="620px">
      <el-form label-width="130px">
        <el-form-item :label="$t('projectSync.enabled')"><el-switch v-model="editEnabled" data-test="sync-edit-enabled" /></el-form-item>
        <el-form-item :label="$t('projectSync.lockedFields')">
          <el-input v-model="editLocks" type="textarea" :rows="2" :placeholder="$t('projectSync.lockedFieldsPlaceholder')" data-test="sync-edit-locks" />
        </el-form-item>
        <el-form-item :label="$t('projectSync.updateSnapshot')">
          <input type="file" accept=".json,application/json" data-test="sync-edit-snapshot" @change="onEditSnapshotFile" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="siteDialog = false">{{ $t('projectSync.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="sync-edit-save" @click="saveSiteSettings">{{ $t('projectSync.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="applyDialog" :title="$t('projectSync.applyDialogTitle', [applyReceipt?.receiptId ?? ''])" width="560px">
      <el-form label-width="130px">
        <el-form-item :label="$t('projectSync.receiptId')"><span class="mono">{{ applyReceipt?.receiptId }}</span></el-form-item>
        <el-form-item :label="$t('projectSync.baseline')"><span>v{{ applyReceipt?.baselineVersion }}</span></el-form-item>
        <el-form-item :label="$t('projectSync.targetDigest')"><span class="mono tiny">{{ applyReceipt?.targetSha256 }}</span></el-form-item>
        <el-form-item :label="$t('projectSync.applySuccess')"><el-switch v-model="applySuccess" data-test="sync-apply-success" /></el-form-item>
        <el-form-item v-if="!applySuccess" :label="$t('projectSync.error')"><el-input v-model="applyError" type="textarea" :rows="2" maxlength="500" data-test="sync-apply-error" /></el-form-item>
        <el-form-item :label="$t('projectSync.appliedBy')"><el-input v-model="applyBy" maxlength="100" data-test="sync-apply-by" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="applyDialog = false">{{ $t('projectSync.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="sync-apply-submit" @click="submitApplyReceipt">{{ $t('projectSync.submitApply') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { errorMessage } from '../api/http'
import { projectSyncApi, type ProjectSyncBaseline, type ProjectSyncChangeRow, type ProjectSyncPlan, type ProjectSyncPublishResult, type ProjectSyncReceipt, type ProjectSyncSite } from '../api/projectSync'
import { downloadBlob, formatTime } from '../utils'
import { tr } from '../i18n'

const loading = ref(true)
const busy = ref(false)
const error = ref('')
const baselines = ref<ProjectSyncBaseline[]>([])
const sites = ref<ProjectSyncSite[]>([])
const receipts = ref<ProjectSyncReceipt[]>([])
const baselineKey = ref('')
const baselineName = ref('')
const baselineNote = ref('')
const regSiteId = ref('')
const regName = ref('')
const regBaselineKey = ref('')
const regPackage = ref<unknown>(null)
const selectedSiteId = ref('')
const plan = ref<ProjectSyncPlan | null>(null)
const publishResult = ref<ProjectSyncPublishResult | null>(null)
const siteDialog = ref(false)
const editSite = ref<ProjectSyncSite | null>(null)
const editEnabled = ref(true)
const editLocks = ref('')
const editSnapshot = ref<unknown>(null)
const applyDialog = ref(false)
const applyReceipt = ref<ProjectSyncReceipt | null>(null)
const applySuccess = ref(true)
const applyError = ref('')
const applyBy = ref('')

const baselineKeys = computed(() => [...new Set(baselines.value.map(x => x.baselineKey))])
const canPublish = computed(() => !!plan.value && !['awaiting-apply', 'applied', 'superseded'].includes(plan.value.status))
const shortSha = (sha: string): string => (sha ? `${sha.slice(0, 12)}…` : '—')
const outcomeKeys: Record<string, string> = {
  'master-updated': 'projectSync.outcomeMasterUpdated',
  added: 'projectSync.outcomeAdded',
  removed: 'projectSync.outcomeRemoved',
  'site-kept': 'projectSync.outcomeSiteKept',
  'site-only': 'projectSync.outcomeSiteOnly',
  locked: 'projectSync.outcomeLocked',
  conflict: 'projectSync.outcomeConflict',
  same: 'projectSync.outcomeSame'
}
const outcomeTones: Record<string, string> = {
  'master-updated': 'success', added: 'success', removed: 'danger', 'site-kept': 'info',
  'site-only': 'info', locked: 'warning', conflict: 'danger', same: 'info'
}
const outcomeText = (row: ProjectSyncChangeRow): string => {
  const key = outcomeKeys[row.outcome]
  return key ? tr(key) : row.outcome
}
const outcomeTone = (outcome: string): string => outcomeTones[outcome] ?? 'info'
const riskTone = (level: string): string => (level === 'high' ? 'danger' : level === 'medium' ? 'warning' : level === 'low' ? 'info' : 'success')
const planTone = (status: string): string => status === 'applied' ? 'success' : ['failed', 'invalidated', 'apply-failed'].includes(status) ? 'danger' : ['awaiting-apply', 'previewed'].includes(status) ? 'warning' : 'info'
const receiptTone = (status: string): string => status === 'applied' ? 'success' : status === 'awaiting-apply' ? 'warning' : ['failed', 'apply-failed'].includes(status) ? 'danger' : 'info'
const sitePublishTone = (state: string): string => state === 'awaiting-apply' ? 'warning' : state === 'apply-failed' ? 'danger' : 'info'
const sitePublishText = (row: ProjectSyncSite): string => {
  if (row.publishState === 'awaiting-apply') return tr('projectSync.publishAwaiting', [row.pendingBaselineVersion ?? ''])
  if (row.publishState === 'apply-failed') return tr('projectSync.publishApplyFailed')
  return tr('projectSync.publishIdle')
}
const canConfirmReceipt = (row: ProjectSyncReceipt): boolean => row.status === 'awaiting-apply' || row.status === 'apply-failed'
const publishResultTone = (): string => ['awaiting-apply', 'applied'].includes(publishResult.value?.receipt.status ?? '') ? 'success' : 'error'
const publishResultTitle = (): string => {
  const receipt = publishResult.value?.receipt
  if (!receipt) return ''
  if (receipt.status === 'awaiting-apply') return tr('projectSync.packageReady', [receipt.receiptId, receipt.baselineVersion])
  if (receipt.status === 'failed') return tr('projectSync.publishFailed', [receipt.receiptId])
  return receipt.status
}

function message(err: unknown, fallbackKey: string): string {
  return errorMessage(err, tr(fallbackKey))
}

async function refreshAll(): Promise<void> {
  loading.value = true
  error.value = ''
  try {
    const [b, s] = await Promise.all([projectSyncApi.baselines(), projectSyncApi.sites()])
    baselines.value = b
    sites.value = s
    if (!selectedSiteId.value && s.length) selectedSiteId.value = s[0].siteId
    await loadReceipts()
  } catch (err) {
    error.value = message(err, 'projectSync.loadFailed')
  } finally {
    loading.value = false
  }
}

async function loadReceipts(): Promise<void> {
  if (!selectedSiteId.value) { receipts.value = []; return }
  try {
    receipts.value = await projectSyncApi.receipts(selectedSiteId.value)
  } catch (err) {
    error.value = message(err, 'projectSync.loadFailed')
  }
}

async function createBaseline(): Promise<void> {
  if (!baselineKey.value.trim() || !baselineName.value.trim() || busy.value) return
  busy.value = true
  try {
    const created = await projectSyncApi.createBaseline({ baselineKey: baselineKey.value.trim(), name: baselineName.value.trim(), note: baselineNote.value.trim() || undefined })
    ElMessage.success(tr('projectSync.baselineCreated', [created.baselineKey, created.version]))
    baselineNote.value = ''
    await refreshAll()
  } catch (err) {
    ElMessage.error(message(err, 'projectSync.baselineCreateFailed'))
  } finally {
    busy.value = false
  }
}

async function onRegisterFile(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) { regPackage.value = null; return }
  try {
    regPackage.value = JSON.parse(await file.text())
  } catch {
    regPackage.value = null
    ElMessage.error(tr('projectSync.invalidJsonFile'))
  }
}

async function registerSite(): Promise<void> {
  if (!regPackage.value || busy.value) return
  busy.value = true
  try {
    const site = await projectSyncApi.registerSite({ siteId: regSiteId.value.trim(), name: regName.value.trim(), baselineKey: regBaselineKey.value.trim(), livePackage: regPackage.value })
    ElMessage.success(tr('projectSync.siteRegistered', [site.siteId]))
    regSiteId.value = ''
    regName.value = ''
    regPackage.value = null
    await refreshAll()
    selectSite(site.siteId)
  } catch (err) {
    ElMessage.error(message(err, 'projectSync.siteRegisterFailed'))
  } finally {
    busy.value = false
  }
}

async function selectSite(siteId: string): Promise<void> {
  selectedSiteId.value = siteId
  plan.value = null
  publishResult.value = null
  await loadReceipts()
}

function openSiteDialog(site: ProjectSyncSite): void {
  editSite.value = site
  editEnabled.value = site.enabled
  editLocks.value = site.lockedFields.join(', ')
  editSnapshot.value = null
  siteDialog.value = true
}

async function onEditSnapshotFile(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) { editSnapshot.value = null; return }
  try {
    editSnapshot.value = JSON.parse(await file.text())
  } catch {
    editSnapshot.value = null
    ElMessage.error(tr('projectSync.invalidJsonFile'))
  }
}

async function saveSiteSettings(): Promise<void> {
  if (!editSite.value || busy.value) return
  busy.value = true
  const target = editSite.value
  try {
    if (editEnabled.value !== target.enabled) await projectSyncApi.setEnabled(target.siteId, editEnabled.value)
    const fields = editLocks.value.split(',').map(x => x.trim()).filter(Boolean)
    if (fields.join('|') !== target.lockedFields.join('|')) await projectSyncApi.updateLocks(target.siteId, fields)
    if (editSnapshot.value) await projectSyncApi.updateSnapshot(target.siteId, editSnapshot.value)
    ElMessage.success(tr('projectSync.siteSaved'))
    siteDialog.value = false
    await refreshAll()
    if (plan.value) {
      try { plan.value = await projectSyncApi.getPlan(plan.value.planId) } catch { plan.value = null }
    }
  } catch (err) {
    ElMessage.error(message(err, 'projectSync.siteSaveFailed'))
  } finally {
    busy.value = false
  }
}

async function previewPlan(): Promise<void> {
  if (!selectedSiteId.value || busy.value) return
  busy.value = true
  error.value = ''
  try {
    publishResult.value = null
    plan.value = await projectSyncApi.preview(selectedSiteId.value)
  } catch (err) {
    plan.value = null
    error.value = message(err, 'projectSync.previewFailed')
  } finally {
    busy.value = false
  }
}

async function publishPlan(): Promise<void> {
  if (!plan.value || busy.value) return
  busy.value = true
  error.value = ''
  try {
    publishResult.value = await projectSyncApi.publish(plan.value.planId)
    const updated = await projectSyncApi.getPlan(plan.value.planId)
    plan.value = updated
    await refreshAll()
    if (publishResult.value.receipt.status === 'awaiting-apply') ElMessage.success(tr('projectSync.packageReadyToast', [publishResult.value.receipt.receiptId]))
    else ElMessage.warning(tr('projectSync.publishRejected'))
  } catch (err) {
    ElMessage.error(message(err, 'projectSync.publishFailedMessage'))
  } finally {
    busy.value = false
  }
}

function openApplyDialog(row: ProjectSyncReceipt): void {
  applyReceipt.value = row
  applySuccess.value = true
  applyError.value = ''
  applyBy.value = ''
  applyDialog.value = true
}

async function submitApplyReceipt(): Promise<void> {
  const row = applyReceipt.value
  if (!row || busy.value) return
  busy.value = true
  try {
    const result = await projectSyncApi.applyReceipt(row.receiptId, {
      receiptId: row.receiptId,
      siteId: row.siteId,
      baselineVersion: row.baselineVersion,
      targetSha256: applySuccess.value ? row.targetSha256 : undefined,
      success: applySuccess.value,
      error: applySuccess.value ? undefined : (applyError.value.trim() || undefined),
      appliedBy: applyBy.value.trim() || undefined
    })
    applyDialog.value = false
    if (result.duplicate) ElMessage.info(tr('projectSync.applyDuplicate'))
    else if (result.receipt.status === 'applied') ElMessage.success(tr('projectSync.applyConfirmed', [row.baselineVersion]))
    else ElMessage.warning(tr('projectSync.applyFailedToast'))
    if (plan.value && plan.value.planId === row.planId) {
      try { plan.value = await projectSyncApi.getPlan(plan.value.planId) } catch { plan.value = null }
    }
    await refreshAll()
  } catch (err) {
    ElMessage.error(message(err, 'projectSync.applySubmitFailed'))
  } finally {
    busy.value = false
  }
}

async function downloadReceipt(row: ProjectSyncReceipt): Promise<void> {
  try {
    const blob = await projectSyncApi.downloadReceiptPackage(row.receiptId)
    downloadBlob(blob, `sync-receipt-${row.receiptId}.json`)
  } catch (err) {
    ElMessage.error(message(err, 'projectSync.downloadFailed'))
  }
}

watch(selectedSiteId, () => { void loadReceipts() })
onMounted(refreshAll)
</script>

<style scoped>
h4 { margin: 18px 0 6px; }
h5.section-title { margin: 14px 0 6px; }
.block-gap { margin-bottom: 8px; }
.plan-meta { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin: 8px 0; }
.risk-row { display: flex; align-items: center; gap: 8px; margin: 4px 0; }
.mono { font-family: ui-monospace, SFMono-Regular, Consolas, monospace; }
</style>
