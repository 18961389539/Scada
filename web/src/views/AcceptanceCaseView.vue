<template>
  <div class="page" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('acceptanceCases.title') }}</h3>
        <span class="tiny muted">{{ $t('acceptanceCases.subtitle') }}</span>
        <span class="spacer" />
        <el-select v-model="phase" :aria-label="$t('acceptanceCases.phase')" style="width: 190px" data-test="case-phase">
          <el-option value="fat" :label="$t('acceptanceCases.phaseFat')" />
          <el-option value="sat" :label="$t('acceptanceCases.phaseSat')" />
        </el-select>
        <el-input v-model="title" :placeholder="$t('acceptanceCases.titlePlaceholder')" style="width: 220px" maxlength="200" data-test="case-title" />
        <el-button type="primary" :loading="busy" data-test="case-create" @click="createRun">{{ $t('acceptanceCases.createRun') }}</el-button>
        <el-button :loading="loading" data-test="case-refresh" @click="refresh">{{ $t('acceptanceCases.refresh') }}</el-button>
      </div>
      <p class="tiny muted">{{ $t('acceptanceCases.envHint', [environmentLabel(environmentForPhase)]) }}</p>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="block-gap" data-test="case-error" />

      <div class="toolbar">
        <el-select v-model="selectedRunId" :placeholder="$t('acceptanceCases.selectRun')" style="width: 420px" data-test="case-run-select" @change="onRunSelect">
          <el-option v-for="item in runs" :key="item.id" :value="item.id" :label="`${item.id} · ${item.title} · ${statusLabel(item.status)}`" />
        </el-select>
      </div>

      <template v-if="run">
        <el-alert
          :title="run.readiness.ready ? $t('acceptanceCases.ready') : $t('acceptanceCases.blocked')"
          :type="run.readiness.ready ? 'success' : 'warning'"
          :closable="false"
          show-icon
          class="block-gap"
          data-test="case-readiness"
        >
          <template #default>
            <ul v-if="run.readiness.blockers.length" class="blocker-list">
              <li v-for="blocker in run.readiness.blockers" :key="blocker">{{ blocker }}</li>
            </ul>
          </template>
        </el-alert>

        <div class="meta-row">
          <el-tag size="small" type="info">{{ run.id }}</el-tag>
          <el-tag size="small">{{ phaseLabel(run.phase) }}</el-tag>
          <el-tag size="small">{{ environmentLabel(run.environment) }}</el-tag>
          <el-tag size="small" :type="run.locked ? 'success' : 'warning'">{{ statusLabel(run.status) }}</el-tag>
          <el-tag v-if="run.locked" size="small" type="danger">{{ $t('acceptanceCases.lockedTag') }}</el-tag>
          <span class="tiny muted">{{ $t('acceptanceCases.versions', [run.productVersion, run.configVersion]) }}</span>
          <span class="mono tiny">{{ shortHash(run.planSha256) }}</span>
          <span v-if="run.signatureHash" class="mono tiny">{{ $t('acceptanceCases.signature', [shortHash(run.signatureHash)]) }}</span>
        </div>
        <div class="meta-row">
          <el-tag size="small" type="info">{{ $t('acceptanceCases.countCases', [run.counts.totalCases]) }}</el-tag>
          <el-tag size="small" type="success">{{ $t('acceptanceCases.countPassed', [run.counts.passed]) }}</el-tag>
          <el-tag size="small" type="danger">{{ $t('acceptanceCases.countFailed', [run.counts.failed]) }}</el-tag>
          <el-tag size="small" type="warning">{{ $t('acceptanceCases.countPending', [run.counts.notExecuted + run.counts.pendingVerification]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('acceptanceCases.countEvidence', [run.counts.evidence]) }}</el-tag>
          <el-tag size="small" :type="run.counts.openFindings ? 'danger' : 'success'">{{ $t('acceptanceCases.countFindings', [run.counts.openFindings]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('acceptanceCases.countSignoffs', [run.counts.signoffs]) }}</el-tag>
        </div>

        <div class="toolbar action-row">
          <el-button :disabled="run.locked" data-test="case-add-finding" @click="openFinding">{{ $t('acceptanceCases.addFinding') }}</el-button>
          <el-button :disabled="run.locked" data-test="case-add-signoff" @click="openSignoff">{{ $t('acceptanceCases.addSignoff') }}</el-button>
          <el-button :disabled="run.locked" data-test="case-upload-scan" @click="chooseScan">{{ $t('acceptanceCases.uploadScan') }}</el-button>
          <input ref="scanInput" type="file" accept=".pdf,.png,.jpg,.jpeg,application/pdf,image/png,image/jpeg" class="hidden-input" data-test="case-scan-input" @change="onScanChange" />
          <el-button type="warning" :loading="busy" :disabled="run.locked || !run.readiness.ready" data-test="case-lock" @click="lockRun">{{ $t('acceptanceCases.lockRun') }}</el-button>
          <el-button type="primary" :loading="busy" :disabled="!run.locked" data-test="case-archive" @click="downloadArchive">{{ $t('acceptanceCases.downloadArchive') }}</el-button>
          <span v-if="run.hasScan" class="tiny muted" data-test="case-scan-info">{{ $t('acceptanceCases.scanInfo', [run.scanFileName || '-', shortHash(run.scanSha256 || '')]) }}</span>
        </div>

        <h4>{{ $t('acceptanceCases.casesTitle') }}</h4>
        <el-table :data="run.cases" size="small" max-height="420" border data-test="case-table">
          <el-table-column min-width="200" :label="$t('acceptanceCases.case')">
            <template #default="{ row }">
              <strong>{{ row.caseKey }}</strong> · {{ row.title }}
              <div class="tiny muted">{{ row.category }} · {{ kindLabel(row.kind) }}</div>
            </template>
          </el-table-column>
          <el-table-column prop="expected" :label="$t('acceptanceCases.expected')" min-width="180" show-overflow-tooltip />
          <el-table-column width="120" :label="$t('acceptanceCases.result')">
            <template #default="{ row }">
              <el-tag size="small" :type="caseStatusType(row.status)">{{ caseStatusLabel(row.status) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column min-width="170" :label="$t('acceptanceCases.actual')">
            <template #default="{ row }">
              <div>{{ row.actual || '-' }}</div>
              <div v-if="row.executor" class="tiny muted">{{ row.executor }} · {{ row.executedTs ? formatTime(row.executedTs) : '-' }}</div>
              <div v-if="row.writeTestId" class="mono tiny">{{ row.writeTestId }}</div>
            </template>
          </el-table-column>
          <el-table-column width="110" :label="$t('acceptanceCases.evidence')">
            <template #default="{ row }">
              <el-tag size="small" :type="row.evidence.length ? 'success' : 'danger'">{{ row.evidence.length }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column width="190" :label="$t('acceptanceCases.actions')">
            <template #default="{ row }">
              <el-button link type="primary" size="small" :disabled="run.locked" data-test="case-record-open" @click="openRecord(row)">{{ $t('acceptanceCases.record') }}</el-button>
              <el-button link type="primary" size="small" :disabled="run.locked" data-test="case-evidence-open" @click="openEvidence(row)">{{ $t('acceptanceCases.addEvidence') }}</el-button>
            </template>
          </el-table-column>
        </el-table>

        <h4>{{ $t('acceptanceCases.findingsTitle') }}</h4>
        <el-table :data="run.findings" size="small" :empty-text="$t('acceptanceCases.noFindings')" border data-test="case-findings">
          <el-table-column prop="id" :label="$t('acceptanceCases.findingId')" width="70" />
          <el-table-column width="80" :label="$t('acceptanceCases.severity')">
            <template #default="{ row }">
              <el-tag size="small" :type="row.severity === 'P0' ? 'danger' : row.severity === 'P1' ? 'warning' : 'info'">{{ row.severity }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="title" :label="$t('acceptanceCases.findingTitle')" min-width="180" show-overflow-tooltip />
          <el-table-column width="110" :label="$t('acceptanceCases.findingStatus')">
            <template #default="{ row }">
              <el-tag size="small" :type="row.status === 'verified' ? 'success' : 'danger'">{{ findingStatusLabel(row.status) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column min-width="200" :label="$t('acceptanceCases.retests')">
            <template #default="{ row }">
              <div v-for="retest in row.retests" :key="retest.id" class="tiny">
                #{{ retest.attemptNo }} {{ retest.result }} · {{ retest.note }} · {{ retest.retestedBy }}
              </div>
              <span v-if="!row.retests.length" class="muted">—</span>
            </template>
          </el-table-column>
          <el-table-column width="110" :label="$t('acceptanceCases.actions')">
            <template #default="{ row }">
              <el-button link type="primary" size="small" :disabled="run.locked || row.status === 'verified'" data-test="case-retest-open" @click="openRetest(row)">{{ $t('acceptanceCases.retest') }}</el-button>
            </template>
          </el-table-column>
        </el-table>

        <h4>{{ $t('acceptanceCases.signoffsTitle') }}</h4>
        <el-table :data="run.signoffs" size="small" :empty-text="$t('acceptanceCases.noSignoffs')" border data-test="case-signoffs">
          <el-table-column :label="$t('acceptanceCases.signerRole')" width="120">
            <template #default="{ row }">{{ row.signerRole === 'delivery' ? $t('acceptanceCases.roleDelivery') : $t('acceptanceCases.roleCustomer') }}</template>
          </el-table-column>
          <el-table-column prop="signerName" :label="$t('acceptanceCases.signerName')" width="140" />
          <el-table-column prop="signerIdentity" :label="$t('acceptanceCases.signerIdentity')" min-width="140" show-overflow-tooltip />
          <el-table-column prop="signatureNote" :label="$t('acceptanceCases.signatureNote')" min-width="180" show-overflow-tooltip />
          <el-table-column min-width="150" :label="$t('acceptanceCases.signedAt')">
            <template #default="{ row }"><span class="tiny">{{ formatTime(row.signedTs) }} · {{ shortHash(row.signatureSha256) }}</span></template>
          </el-table-column>
        </el-table>
      </template>
      <el-empty v-else :description="$t('acceptanceCases.empty')" />
    </div>

    <el-dialog v-model="recordDialog" :title="$t('acceptanceCases.record')" width="520px">
      <p v-if="recordTarget" class="tiny muted">{{ recordTarget.caseKey }} · {{ recordTarget.title }} · {{ recordTarget.expected }}</p>
      <el-form label-width="120px">
        <el-form-item :label="$t('acceptanceCases.result')">
          <el-select v-model="recordForm.status" style="width: 100%">
            <el-option value="pass" :label="$t('acceptanceCases.statusPass')" />
            <el-option value="fail" :label="$t('acceptanceCases.statusFail')" />
            <el-option value="not-applicable" :label="$t('acceptanceCases.statusNotApplicable')" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="recordTarget?.kind === 'real-action'" :label="$t('acceptanceCases.writeTestId')">
          <el-input v-model="recordForm.writeTestId" :placeholder="$t('acceptanceCases.writeTestIdPlaceholder')" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.actual')">
          <el-input v-model="recordForm.actual" type="textarea" :rows="2" maxlength="1000" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.note')">
          <el-input v-model="recordForm.note" type="textarea" :rows="2" maxlength="1000" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="recordDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="case-record-submit" @click="submitRecord">{{ $t('acceptanceCases.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="evidenceDialog" :title="$t('acceptanceCases.addEvidence')" width="560px">
      <p v-if="evidenceTarget" class="tiny muted">{{ evidenceTarget.caseKey }} · {{ evidenceTarget.title }}</p>
      <el-form label-width="130px">
        <el-form-item :label="$t('acceptanceCases.evidenceKind')">
          <el-select v-model="evidenceForm.kind" style="width: 100%">
            <el-option v-for="kind in evidenceKinds" :key="kind" :value="kind" :label="kind" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.sourceRecordId')">
          <el-input v-model="evidenceForm.sourceRecordId" :placeholder="$t('acceptanceCases.sourceRecordPlaceholder')" maxlength="100" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.summary')">
          <el-input v-model="evidenceForm.summary" maxlength="1000" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.contentText')">
          <el-input v-model="evidenceForm.contentText" type="textarea" :rows="3" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.fileName')">
          <el-input v-model="evidenceForm.fileName" maxlength="200" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.simulated')">
          <el-checkbox v-model="evidenceForm.simulated">{{ $t('acceptanceCases.simulatedMark') }}</el-checkbox>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="evidenceDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="case-evidence-submit" @click="submitEvidence">{{ $t('acceptanceCases.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="findingDialog" :title="$t('acceptanceCases.addFinding')" width="540px">
      <el-form label-width="120px">
        <el-form-item :label="$t('acceptanceCases.severity')">
          <el-select v-model="findingForm.severity" style="width: 100%">
            <el-option value="P0" label="P0" />
            <el-option value="P1" label="P1" />
            <el-option value="P2" label="P2" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.relatedCase')">
          <el-select v-model="findingForm.caseId" clearable style="width: 100%">
            <el-option v-for="item in run?.cases || []" :key="item.id" :value="item.id" :label="`${item.caseKey} · ${item.title}`" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.findingTitle')">
          <el-input v-model="findingForm.title" maxlength="200" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.description')">
          <el-input v-model="findingForm.description" type="textarea" :rows="2" maxlength="2000" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.owner')">
          <el-input v-model="findingForm.owner" maxlength="100" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="findingDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="case-finding-submit" @click="submitFinding">{{ $t('acceptanceCases.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="retestDialog" :title="$t('acceptanceCases.retest')" width="480px">
      <p v-if="retestTarget" class="tiny muted">#{{ retestTarget.id }} · {{ retestTarget.severity }} · {{ retestTarget.title }}</p>
      <el-form label-width="110px">
        <el-form-item :label="$t('acceptanceCases.retestResult')">
          <el-select v-model="retestForm.result" style="width: 100%">
            <el-option value="pass" :label="$t('acceptanceCases.statusPass')" />
            <el-option value="fail" :label="$t('acceptanceCases.statusFail')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.note')">
          <el-input v-model="retestForm.note" type="textarea" :rows="2" maxlength="1000" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="retestDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="case-retest-submit" @click="submitRetest">{{ $t('acceptanceCases.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="signoffDialog" :title="$t('acceptanceCases.addSignoff')" width="520px">
      <el-form label-width="120px">
        <el-form-item :label="$t('acceptanceCases.signerRole')">
          <el-select v-model="signoffForm.signerRole" style="width: 100%">
            <el-option value="delivery" :label="$t('acceptanceCases.roleDelivery')" />
            <el-option value="customer" :label="$t('acceptanceCases.roleCustomer')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.signerName')">
          <el-input v-model="signoffForm.signerName" maxlength="100" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.signerIdentity')">
          <el-input v-model="signoffForm.signerIdentity" maxlength="200" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.signatureNote')">
          <el-input v-model="signoffForm.signatureNote" type="textarea" :rows="2" maxlength="1000" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="signoffDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="case-signoff-submit" @click="submitSignoff">{{ $t('acceptanceCases.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import {
  acceptanceCasesApi,
  type CaseFindingItem,
  type CaseItem,
  type CaseRunDetail,
  type CaseRunSummary
} from '../api/acceptanceCases'
import { errorMessage } from '../api/http'
import { downloadBlob, formatTime } from '../utils'
import { tr } from '../i18n'

const phase = ref<'fat' | 'sat'>('fat')
const title = ref('')
const runs = ref<CaseRunSummary[]>([])
const run = ref<CaseRunDetail | null>(null)
const selectedRunId = ref('')
const loading = ref(false)
const busy = ref(false)
const error = ref('')
const scanInput = ref<HTMLInputElement | null>(null)

const recordDialog = ref(false)
const recordTarget = ref<CaseItem | null>(null)
const recordForm = reactive({ status: 'pass', actual: '', note: '', writeTestId: '' })

const evidenceDialog = ref(false)
const evidenceTarget = ref<CaseItem | null>(null)
const evidenceForm = reactive({
  kind: 'note', sourceRecordId: '', summary: '', contentText: '', fileName: '', simulated: false
})
const evidenceKinds = ['note', 'screenshot', 'log', 'measurement', 'attachment', 'acceptance-report', 'write-test']

const findingDialog = ref(false)
const findingForm = reactive<{ severity: string; caseId?: number; title: string; description: string; owner: string }>({
  severity: 'P1', caseId: undefined, title: '', description: '', owner: ''
})

const retestDialog = ref(false)
const retestTarget = ref<CaseFindingItem | null>(null)
const retestForm = reactive({ result: 'pass', note: '' })

const signoffDialog = ref(false)
const signoffForm = reactive({ signerRole: 'delivery', signerName: '', signerIdentity: '', signatureNote: '' })

const environmentForPhase = computed(() => (phase.value === 'fat' ? 'simulation' : 'site'))

function phaseLabel(value: string): string {
  return value === 'fat' ? tr('acceptanceCases.phaseFat') : tr('acceptanceCases.phaseSat')
}

function environmentLabel(value: string): string {
  return value === 'simulation' ? tr('acceptanceCases.envSimulation') : tr('acceptanceCases.envSite')
}

function statusLabel(value: string): string {
  return value === 'signed' ? tr('acceptanceCases.statusSigned') : tr('acceptanceCases.statusActive')
}

function kindLabel(value: string): string {
  return value === 'real-action' ? tr('acceptanceCases.kindRealAction') : tr('acceptanceCases.kindReadonly')
}

function caseStatusLabel(value: string): string {
  const key = value === 'pass' || value === 'fail' || value === 'not-applicable' || value === 'pending-verification'
    ? value
    : 'not-executed'
  return tr(`acceptanceCases.caseStatus.${key.replace(/-/g, '')}`)
}

function caseStatusType(value: string): 'success' | 'danger' | 'info' | 'warning' {
  if (value === 'pass') return 'success'
  if (value === 'fail') return 'danger'
  if (value === 'pending-verification') return 'warning'
  if (value === 'not-applicable') return 'info'
  return 'warning'
}

function findingStatusLabel(value: string): string {
  return value === 'verified' ? tr('acceptanceCases.findingVerified') : tr('acceptanceCases.findingOpen')
}

function shortHash(value: string): string {
  return value ? value.slice(0, 12) + '…' : '-'
}

function toBase64(text: string): string {
  const bytes = new TextEncoder().encode(text)
  let binary = ''
  for (const byte of bytes) binary += String.fromCharCode(byte)
  return btoa(binary)
}

function apply(next: CaseRunDetail): void {
  run.value = next
  selectedRunId.value = next.id
  const summary = runs.value.find(item => item.id === next.id)
  if (!summary) return
  summary.status = next.status
  summary.locked = next.locked
  summary.passed = next.counts.passed
  summary.failed = next.counts.failed
  summary.notExecuted = next.counts.notExecuted
  summary.openFindings = next.counts.openFindings
  summary.signedTs = next.signedTs
}

async function loadRun(id: string): Promise<void> {
  if (!id) return
  try {
    run.value = await acceptanceCasesApi.get(id)
    selectedRunId.value = id
  } catch (err) {
    error.value = errorMessage(err, tr('acceptanceCases.loadFailed'))
  }
}

async function refresh(): Promise<void> {
  loading.value = true
  error.value = ''
  try {
    runs.value = await acceptanceCasesApi.list(phase.value)
    const preferred = run.value && runs.value.some(item => item.id === run.value?.id) ? run.value.id : runs.value[0]?.id
    if (preferred) await loadRun(preferred)
    else {
      run.value = null
      selectedRunId.value = ''
    }
  } catch (err) {
    error.value = errorMessage(err, tr('acceptanceCases.loadFailed'))
  } finally {
    loading.value = false
  }
}

function onRunSelect(value: string): void {
  void loadRun(value)
}

async function createRun(): Promise<void> {
  if (busy.value) return
  busy.value = true
  try {
    const created = await acceptanceCasesApi.create({
      phase: phase.value, environment: environmentForPhase.value, title: title.value.trim() || undefined
    })
    title.value = ''
    run.value = created
    selectedRunId.value = created.id
    ElMessage.success(tr('acceptanceCases.created', [created.id]))
    await refresh()
  } catch (err) {
    error.value = errorMessage(err, tr('acceptanceCases.createFailed'))
  } finally {
    busy.value = false
  }
}

function openRecord(item: CaseItem): void {
  recordTarget.value = item
  recordForm.status = 'pass'
  recordForm.actual = item.actual || ''
  recordForm.note = item.note || ''
  recordForm.writeTestId = item.writeTestId || ''
  recordDialog.value = true
}

async function submitRecord(): Promise<void> {
  if (!run.value || !recordTarget.value || busy.value) return
  busy.value = true
  try {
    const updated = await acceptanceCasesApi.recordCase(run.value.id, recordTarget.value.caseKey, {
      status: recordForm.status,
      actual: recordForm.actual,
      note: recordForm.note,
      writeTestId: recordTarget.value.kind === 'real-action' ? recordForm.writeTestId.trim() || undefined : undefined
    })
    apply(updated)
    recordDialog.value = false
    ElMessage.success(tr('acceptanceCases.recorded'))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.recordFailed')))
  } finally {
    busy.value = false
  }
}

function openEvidence(item: CaseItem): void {
  evidenceTarget.value = item
  evidenceForm.kind = 'note'
  evidenceForm.sourceRecordId = ''
  evidenceForm.summary = ''
  evidenceForm.contentText = ''
  evidenceForm.fileName = ''
  evidenceForm.simulated = run.value?.environment === 'simulation'
  evidenceDialog.value = true
}

async function submitEvidence(): Promise<void> {
  if (!run.value || !evidenceTarget.value || busy.value) return
  busy.value = true
  try {
    const updated = await acceptanceCasesApi.addEvidence(run.value.id, evidenceTarget.value.caseKey, {
      kind: evidenceForm.kind,
      sourceRecordId: evidenceForm.sourceRecordId.trim() || undefined,
      summary: evidenceForm.summary.trim() || undefined,
      fileName: evidenceForm.fileName.trim() || undefined,
      contentBase64: evidenceForm.contentText ? toBase64(evidenceForm.contentText) : undefined,
      simulated: evidenceForm.simulated
    })
    apply(updated)
    evidenceDialog.value = false
    ElMessage.success(tr('acceptanceCases.evidenceAdded'))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.evidenceFailed')))
  } finally {
    busy.value = false
  }
}

function openFinding(): void {
  findingForm.severity = 'P1'
  findingForm.caseId = undefined
  findingForm.title = ''
  findingForm.description = ''
  findingForm.owner = ''
  findingDialog.value = true
}

async function submitFinding(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try {
    const updated = await acceptanceCasesApi.createFinding(run.value.id, {
      caseId: findingForm.caseId, severity: findingForm.severity, title: findingForm.title,
      description: findingForm.description, owner: findingForm.owner
    })
    apply(updated)
    findingDialog.value = false
    ElMessage.success(tr('acceptanceCases.findingAdded'))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.findingFailed')))
  } finally {
    busy.value = false
  }
}

function openRetest(row: CaseFindingItem): void {
  retestTarget.value = row
  retestForm.result = 'pass'
  retestForm.note = ''
  retestDialog.value = true
}

async function submitRetest(): Promise<void> {
  if (!run.value || !retestTarget.value || busy.value) return
  busy.value = true
  try {
    const updated = await acceptanceCasesApi.retestFinding(run.value.id, retestTarget.value.id, {
      result: retestForm.result, note: retestForm.note
    })
    apply(updated)
    retestDialog.value = false
    ElMessage.success(tr('acceptanceCases.retested'))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.retestFailed')))
  } finally {
    busy.value = false
  }
}

function openSignoff(): void {
  signoffForm.signerRole = 'delivery'
  signoffForm.signerName = ''
  signoffForm.signerIdentity = ''
  signoffForm.signatureNote = ''
  signoffDialog.value = true
}

async function submitSignoff(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try {
    const updated = await acceptanceCasesApi.addSignoff(run.value.id, { ...signoffForm })
    apply(updated)
    signoffDialog.value = false
    ElMessage.success(tr('acceptanceCases.signedOff'))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.signoffFailed')))
  } finally {
    busy.value = false
  }
}

function chooseScan(): void {
  scanInput.value?.click()
}

async function onScanChange(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file || !run.value) return
  if (file.size > 10 * 1024 * 1024) {
    ElMessage.error(tr('acceptanceCases.scanTooLarge'))
    input.value = ''
    return
  }
  try {
    const bytes = new Uint8Array(await file.arrayBuffer())
    let binary = ''
    for (const byte of bytes) binary += String.fromCharCode(byte)
    const updated = await acceptanceCasesApi.uploadScan(run.value.id, {
      fileName: file.name, contentType: file.type || 'application/pdf', contentBase64: btoa(binary)
    })
    apply(updated)
    ElMessage.success(tr('acceptanceCases.scanUploaded'))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.scanFailed')))
  } finally {
    input.value = ''
  }
}

async function lockRun(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try {
    const updated = await acceptanceCasesApi.lock(run.value.id)
    apply(updated)
    ElMessage.success(tr('acceptanceCases.locked'))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.lockFailed')))
  } finally {
    busy.value = false
  }
}

async function downloadArchive(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try {
    const result = await acceptanceCasesApi.archive(run.value.id)
    downloadBlob(result.blob, `acceptance-${run.value.id}.zip`)
    ElMessage.success(tr('acceptanceCases.archiveReady', [shortHash(result.manifestSha)]))
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('acceptanceCases.archiveFailed')))
  } finally {
    busy.value = false
  }
}

onMounted(refresh)
</script>

<style scoped>
.blocker-list { margin: 4px 0 0; padding-left: 18px; }
.meta-row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin: 8px 0; }
.action-row { margin-top: 8px; }
.hidden-input { display: none; }
</style>
