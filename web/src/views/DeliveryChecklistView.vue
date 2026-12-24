<template>
  <div class="page" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('deliveryChecklist.title') }}</h3>
        <span class="tiny muted">{{ $t('deliveryChecklist.subtitle') }}</span>
        <span class="spacer" />
        <el-select v-model="phase" :aria-label="$t('acceptanceCases.phase')" style="width: 190px" @change="refresh">
          <el-option value="fat" :label="$t('acceptanceCases.phaseFat')" />
          <el-option value="sat" :label="$t('acceptanceCases.phaseSat')" />
        </el-select>
        <el-input v-model="title" :placeholder="$t('deliveryChecklist.titlePlaceholder')" style="width: 210px" maxlength="200" />
        <el-input v-model="reportId" :placeholder="$t('deliveryChecklist.reportIdPlaceholder')" style="width: 230px" maxlength="80" clearable />
        <el-button type="primary" :loading="busy" data-test="checklist-create" @click="createRun">{{ $t('deliveryChecklist.create') }}</el-button>
        <el-button :loading="loading" @click="refresh">{{ $t('acceptanceCases.refresh') }}</el-button>
      </div>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="block-gap" />

      <div class="toolbar">
        <el-select v-model="selectedRunId" :placeholder="$t('acceptanceCases.selectRun')" style="width: 480px" @change="loadRun">
          <el-option v-for="item in runs" :key="item.id" :value="item.id" :label="`${item.id} · ${item.title} · ${item.passed}/${item.total}`" />
        </el-select>
      </div>

      <template v-if="run">
        <el-alert
          :title="run.readiness.ready ? $t('acceptanceCases.ready') : $t('deliveryChecklist.blocked')"
          :type="run.readiness.ready ? 'success' : 'warning'" :closable="false" show-icon class="block-gap"
        >
          <ul v-if="run.readiness.blockers.length" class="blocker-list">
            <li v-for="blocker in run.readiness.blockers" :key="blocker">{{ blocker }}</li>
          </ul>
        </el-alert>
        <div class="meta-row">
          <el-tag size="small" type="info">{{ run.id }}</el-tag>
          <el-tag size="small">{{ phase === 'fat' ? $t('acceptanceCases.phaseFat') : $t('acceptanceCases.phaseSat') }}</el-tag>
          <el-tag size="small" :type="run.locked ? 'success' : 'warning'">{{ run.locked ? $t('acceptanceCases.lockedTag') : $t('acceptanceCases.statusActive') }}</el-tag>
          <span class="tiny muted">{{ $t('acceptanceCases.versions', [run.productVersion, run.configVersion]) }}</span>
          <span class="tiny muted">{{ $t('deliveryChecklist.template', [run.templateVersion]) }}</span>
          <span v-if="run.acceptanceReportId" class="tiny muted">{{ $t('deliveryChecklist.linkedReport', [run.acceptanceReportId]) }}</span>
          <span v-if="run.signatureHash" class="mono tiny">{{ shortHash(run.signatureHash) }}</span>
        </div>
        <div class="meta-row">
          <el-tag size="small" type="info">{{ $t('deliveryChecklist.countTotal', [run.counts.total]) }}</el-tag>
          <el-tag size="small" type="success">{{ $t('acceptanceCases.countPassed', [run.counts.passed]) }}</el-tag>
          <el-tag size="small" type="danger">{{ $t('acceptanceCases.countFailed', [run.counts.failed]) }}</el-tag>
          <el-tag size="small" type="warning">{{ $t('deliveryChecklist.countPending', [run.counts.notExecuted + run.counts.notApplicable]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('acceptanceCases.countEvidence', [run.counts.evidence]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('acceptanceCases.countSignoffs', [run.counts.signoffs]) }}</el-tag>
        </div>
        <div class="toolbar action-row">
          <el-button :disabled="run.locked" :loading="busy" data-test="checklist-auto-refresh" @click="refreshAutomatic">{{ $t('deliveryChecklist.refreshAuto') }}</el-button>
          <el-button :disabled="run.locked" data-test="checklist-signoff" @click="openSignoff">{{ $t('acceptanceCases.addSignoff') }}</el-button>
          <el-button :disabled="run.locked" @click="chooseScan">{{ $t('acceptanceCases.uploadScan') }}</el-button>
          <input ref="scanInput" type="file" accept=".pdf,.png,.jpg,.jpeg,application/pdf,image/png,image/jpeg" class="hidden-input" @change="onScanChange" />
          <el-button type="warning" :loading="busy" :disabled="run.locked || !run.readiness.ready" data-test="checklist-lock" @click="lockRun">{{ $t('acceptanceCases.lockRun') }}</el-button>
          <el-button type="primary" :loading="busy" :disabled="!run.locked" data-test="checklist-archive" @click="downloadArchive">{{ $t('acceptanceCases.downloadArchive') }}</el-button>
          <el-button @click="copyText(run.plainText)">{{ $t('deliveryChecklist.copyAll') }}</el-button>
          <span v-if="run.hasScan" class="tiny muted">{{ $t('deliveryChecklist.scan', [run.scanFileName || '-']) }}</span>
        </div>

        <div class="checklist-grid">
          <article v-for="item in run.items" :key="item.key" class="check-card" :data-test="`checklist-item-${item.key}`">
            <div class="check-head">
              <div>
                <el-tag size="small" :type="statusType(item.status)">{{ statusLabel(item.status) }}</el-tag>
                <el-tag size="small" type="info" class="gap-left">{{ natureLabel(item.nature) }}</el-tag>
                <strong class="check-title">{{ item.key }} · {{ item.title }}</strong>
              </div>
              <div class="check-actions">
                <el-button link type="primary" size="small" @click="copyText(itemText(item))">{{ $t('deliveryChecklist.copyItem') }}</el-button>
                <el-button v-if="item.commandHint" link type="primary" size="small" @click="copyText(item.commandHint!)">{{ $t('deliveryChecklist.copyCommand') }}</el-button>
                <el-button v-if="item.nature !== 'automatic' && !run.locked" link type="primary" size="small" :data-test="`checklist-record-${item.key}`" @click="openRecord(item)">{{ $t('acceptanceCases.record') }}</el-button>
                <el-button v-if="!run.locked" link type="primary" size="small" :data-test="`checklist-evidence-${item.key}`" @click="openEvidence(item)">{{ $t('acceptanceCases.addEvidence') }}</el-button>
              </div>
            </div>
            <pre class="plain-block" :data-test="`checklist-plain-${item.key}`">{{ itemText(item) }}</pre>
            <div v-if="item.evidence.length" class="evidence-line tiny muted">
              <span>{{ $t('deliveryChecklist.evidenceFiles') }}</span>
              <span v-for="ev in item.evidence" :key="ev.id" class="evidence-chip" :title="ev.sha256">
                {{ ev.fileName }} · {{ ev.kind }} · {{ shortHash(ev.sha256) }}<template v-if="ev.simulated"> · {{ $t('acceptanceCases.simulated') }}</template>
              </span>
            </div>
          </article>
        </div>
      </template>
      <el-empty v-else :description="$t('deliveryChecklist.empty')" />
    </div>

    <el-dialog v-model="recordDialog" :title="recordTarget ? `${recordTarget.key} · ${recordTarget.title}` : ''" width="560px">
      <el-form label-width="110px">
        <el-form-item :label="$t('acceptanceCases.result')">
          <el-select v-model="recordForm.status" style="width: 100%">
            <el-option value="pass" :label="$t('acceptanceCases.caseStatus.pass')" />
            <el-option value="fail" :label="$t('acceptanceCases.caseStatus.fail')" />
            <el-option value="not-applicable" :label="$t('acceptanceCases.caseStatus.notapplicable')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('deliveryChecklist.actualResult')">
          <el-input v-model="recordForm.actual" type="textarea" :rows="3" maxlength="1000" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.note')">
          <el-input v-model="recordForm.note" type="textarea" :rows="2" maxlength="1000" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="recordDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="checklist-record-submit" @click="submitRecord">{{ $t('acceptanceCases.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="evidenceDialog" :title="evidenceTarget ? `${evidenceTarget.key} · ${evidenceTarget.title}` : ''" width="580px">
      <p v-if="evidenceTarget" class="tiny muted">{{ evidenceTarget.evidenceHint }}</p>
      <el-form label-width="130px">
        <el-form-item :label="$t('acceptanceCases.evidenceKind')">
          <el-select v-model="evidenceForm.kind" style="width: 100%">
            <el-option v-for="kind in evidenceKinds" :key="kind" :value="kind" :label="kind" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="evidenceForm.kind === 'acceptance-report' || evidenceForm.kind === 'write-test'" :label="$t('acceptanceCases.sourceRecordId')">
          <el-input v-model="evidenceForm.sourceRecordId" :placeholder="$t('acceptanceCases.sourceRecordPlaceholder')" maxlength="100" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.summary')">
          <el-input v-model="evidenceForm.summary" maxlength="1000" />
        </el-form-item>
        <el-form-item :label="$t('deliveryChecklist.evidenceFile')">
          <input ref="evidenceFileInput" type="file" @change="onEvidenceFileChange" />
          <div v-if="evidenceForm.fileName" class="tiny muted">{{ evidenceForm.fileName }}</div>
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.contentText')">
          <el-input v-model="evidenceForm.contentText" type="textarea" :rows="3" />
        </el-form-item>
        <el-form-item :label="$t('acceptanceCases.simulated')">
          <el-checkbox v-model="evidenceForm.simulated">{{ $t('acceptanceCases.simulatedMark') }}</el-checkbox>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="evidenceDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="checklist-evidence-submit" @click="submitEvidence">{{ $t('acceptanceCases.save') }}</el-button>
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
        <el-form-item :label="$t('acceptanceCases.signerName')"><el-input v-model="signoffForm.signerName" maxlength="100" /></el-form-item>
        <el-form-item :label="$t('acceptanceCases.signerIdentity')"><el-input v-model="signoffForm.signerIdentity" maxlength="200" /></el-form-item>
        <el-form-item :label="$t('acceptanceCases.signatureNote')"><el-input v-model="signoffForm.signatureNote" type="textarea" :rows="2" maxlength="1000" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="signoffDialog = false">{{ $t('acceptanceCases.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" @click="submitSignoff">{{ $t('acceptanceCases.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'
import { deliveryChecklistApi, type ChecklistItem, type ChecklistRun, type ChecklistRunSummary } from '../api/deliveryChecklist'

const loading = ref(false)
const busy = ref(false)
const error = ref('')
const phase = ref('fat')
const title = ref('')
const reportId = ref('')
const runs = ref<ChecklistRunSummary[]>([])
const selectedRunId = ref('')
const run = ref<ChecklistRun | null>(null)
const scanInput = ref<HTMLInputElement | null>(null)
const evidenceFileInput = ref<HTMLInputElement | null>(null)

const recordDialog = ref(false)
const recordTarget = ref<ChecklistItem | null>(null)
const recordForm = reactive({ status: 'pass', actual: '', note: '' })

const evidenceDialog = ref(false)
const evidenceTarget = ref<ChecklistItem | null>(null)
const evidenceKinds = ['note', 'screenshot', 'log', 'measurement', 'attachment', 'acceptance-report', 'write-test']
const evidenceForm = reactive({
  kind: 'note', sourceRecordId: '', summary: '', contentText: '', fileName: '', contentType: '', fileBase64: '', simulated: false
})

const signoffDialog = ref(false)
const signoffForm = reactive({ signerRole: 'delivery', signerName: '', signerIdentity: '', signatureNote: '' })

function statusLabel(status: string): string {
  const key = status === 'pass' ? 'pass' : status === 'fail' ? 'fail' : status === 'not-applicable' ? 'notapplicable' : 'notexecuted'
  return tr(`acceptanceCases.caseStatus.${key}`)
}
function statusType(status: string): 'success' | 'danger' | 'info' | 'warning' {
  if (status === 'pass') return 'success'
  if (status === 'fail') return 'danger'
  if (status === 'not-applicable') return 'info'
  return 'warning'
}
function natureLabel(nature: string): string {
  return nature === 'automatic' ? tr('deliveryChecklist.natureAutomatic')
    : nature === 'archive' ? tr('deliveryChecklist.natureArchive') : tr('deliveryChecklist.natureFieldTest')
}
function shortHash(value: string): string { return value ? value.slice(0, 12) + '…' : '—' }
function formatTime(ts?: number | null): string {
  return ts ? new Date(ts).toISOString().replace('T', ' ').replace(/\.\d{3}Z$/, 'Z') : '—'
}
function itemText(item: ChecklistItem): string {
  const result = item.status === 'pass' ? tr('acceptanceCases.caseStatus.pass')
    : item.status === 'fail' ? tr('acceptanceCases.caseStatus.fail')
      : item.status === 'not-applicable' ? tr('acceptanceCases.caseStatus.notapplicable') : tr('acceptanceCases.caseStatus.notexecuted')
  const evidence = item.evidence.length
    ? item.evidence.map(e => `${e.fileName}（SHA-256 ${e.sha256}）`).join('；') : '—'
  return [
    `[${item.key}] ${item.title}`,
    `${tr('deliveryChecklist.checkItem')}：${item.title}`,
    `${tr('deliveryChecklist.checkMethod')}：${item.method}`,
    `${tr('deliveryChecklist.expectedResult')}：${item.expected}`,
    `${tr('deliveryChecklist.actualResult')}：${item.actual || '—'}`,
    `${tr('deliveryChecklist.evidenceFiles')}：${evidence}`,
    `${tr('deliveryChecklist.operator')}：${item.operator || '—'}`,
    `${tr('deliveryChecklist.time')}：${formatTime(item.executedTs)}`,
    `${tr('deliveryChecklist.passed')}：${result}`,
    ...(item.note ? [`${tr('acceptanceCases.note')}：${item.note}`] : [])
  ].join('\n')
}

async function copyText(text: string): Promise<void> {
  try {
    if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(text)
    else {
      const area = document.createElement('textarea')
      area.value = text
      area.style.position = 'fixed'; area.style.opacity = '0'
      document.body.appendChild(area); area.select(); document.execCommand('copy'); area.remove()
    }
    ElMessage.success(tr('deliveryChecklist.copied'))
  } catch {
    ElMessage.error(tr('deliveryChecklist.copyFailed'))
  }
}

function apply(next: ChecklistRun): void {
  run.value = next
  selectedRunId.value = next.id
  const summary = runs.value.find(x => x.id === next.id)
  if (summary) {
    summary.status = next.status; summary.locked = next.locked
    summary.passed = next.counts.passed; summary.failed = next.counts.failed
    summary.notExecuted = next.counts.notExecuted; summary.signedTs = next.signedTs
  }
}

async function loadRun(id: string): Promise<void> {
  if (!id) return
  try { run.value = await deliveryChecklistApi.get(id); selectedRunId.value = id }
  catch (err) { error.value = errorMessage(err, tr('deliveryChecklist.loadFailed')) }
}

async function refresh(): Promise<void> {
  loading.value = true; error.value = ''
  try {
    runs.value = await deliveryChecklistApi.list(phase.value)
    const preferred = run.value && runs.value.some(x => x.id === run.value?.id) ? run.value.id : runs.value[0]?.id
    if (preferred) await loadRun(preferred)
    else { run.value = null; selectedRunId.value = '' }
  } catch (err) { error.value = errorMessage(err, tr('deliveryChecklist.loadFailed')) }
  finally { loading.value = false }
}

async function createRun(): Promise<void> {
  if (busy.value) return
  busy.value = true
  try {
    const created = await deliveryChecklistApi.create({
      phase: phase.value, title: title.value.trim() || undefined,
      acceptanceReportId: reportId.value.trim() || undefined
    })
    title.value = ''; reportId.value = ''
    ElMessage.success(tr('deliveryChecklist.created', [created.id]))
    run.value = created; selectedRunId.value = created.id
    await refresh()
  } catch (err) { error.value = errorMessage(err, tr('deliveryChecklist.createFailed')) }
  finally { busy.value = false }
}

async function refreshAutomatic(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try { apply(await deliveryChecklistApi.refreshAutomatic(run.value.id)); ElMessage.success(tr('deliveryChecklist.autoRefreshed')) }
  catch (err) { ElMessage.error(errorMessage(err, tr('deliveryChecklist.refreshFailed'))) }
  finally { busy.value = false }
}

function openRecord(item: ChecklistItem): void {
  recordTarget.value = item; recordForm.status = item.status === 'fail' || item.status === 'not-applicable' ? item.status : 'pass'
  recordForm.actual = item.actual || ''; recordForm.note = item.note || ''; recordDialog.value = true
}
async function submitRecord(): Promise<void> {
  if (!run.value || !recordTarget.value || busy.value) return
  busy.value = true
  try {
    apply(await deliveryChecklistApi.recordItem(run.value.id, recordTarget.value.key, { ...recordForm }))
    recordDialog.value = false; ElMessage.success(tr('deliveryChecklist.recorded'))
  } catch (err) { ElMessage.error(errorMessage(err, tr('deliveryChecklist.recordFailed'))) }
  finally { busy.value = false }
}

function openEvidence(item: ChecklistItem): void {
  evidenceTarget.value = item
  Object.assign(evidenceForm, {
    kind: 'note', sourceRecordId: '', summary: '', contentText: '', fileName: '', contentType: '', fileBase64: '',
    simulated: run.value?.environment === 'simulation'
  })
  if (evidenceFileInput.value) evidenceFileInput.value.value = ''
  evidenceDialog.value = true
}
function readFile(file: File): Promise<{ base64: string; dataUrl: string }> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader()
    reader.onerror = () => reject(reader.error ?? new Error('read failed'))
    reader.onload = () => {
      const dataUrl = String(reader.result ?? '')
      resolve({ base64: dataUrl.includes(',') ? dataUrl.slice(dataUrl.indexOf(',') + 1) : dataUrl, dataUrl })
    }
    reader.readAsDataURL(file)
  })
}
async function onEvidenceFileChange(event: Event): Promise<void> {
  const file = (event.target as HTMLInputElement).files?.[0]
  if (!file) return
  if (file.size > 5 * 1024 * 1024) { ElMessage.error(tr('deliveryChecklist.fileTooLarge')); return }
  try {
    const loaded = await readFile(file)
    evidenceForm.fileBase64 = loaded.base64; evidenceForm.fileName = file.name; evidenceForm.contentType = file.type || 'application/octet-stream'
  } catch { ElMessage.error(tr('deliveryChecklist.fileReadFailed')) }
}
async function submitEvidence(): Promise<void> {
  if (!run.value || !evidenceTarget.value || busy.value) return
  busy.value = true
  try {
    const reference = evidenceForm.kind === 'acceptance-report' || evidenceForm.kind === 'write-test'
    let contentBase64 = evidenceForm.fileBase64 || undefined
    if (!reference && !contentBase64 && evidenceForm.contentText) {
      const bytes = new TextEncoder().encode(evidenceForm.contentText); let binary = ''
      for (const byte of bytes) binary += String.fromCharCode(byte)
      contentBase64 = btoa(binary)
    }
    apply(await deliveryChecklistApi.addEvidence(run.value.id, evidenceTarget.value.key, {
      kind: evidenceForm.kind, sourceRecordId: evidenceForm.sourceRecordId.trim() || undefined,
      summary: evidenceForm.summary.trim() || undefined, contentBase64,
      fileName: evidenceForm.fileName || undefined, contentType: evidenceForm.contentType || undefined,
      simulated: evidenceForm.simulated
    }))
    evidenceDialog.value = false; ElMessage.success(tr('acceptanceCases.evidenceAdded'))
  } catch (err) { ElMessage.error(errorMessage(err, tr('acceptanceCases.evidenceFailed'))) }
  finally { busy.value = false }
}

function openSignoff(): void {
  Object.assign(signoffForm, { signerRole: 'delivery', signerName: '', signerIdentity: '', signatureNote: '' })
  signoffDialog.value = true
}
async function submitSignoff(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try {
    apply(await deliveryChecklistApi.addSignoff(run.value.id, { ...signoffForm }))
    signoffDialog.value = false; ElMessage.success(tr('acceptanceCases.signedOff'))
  } catch (err) { ElMessage.error(errorMessage(err, tr('acceptanceCases.signoffFailed'))) }
  finally { busy.value = false }
}

function chooseScan(): void { scanInput.value?.click() }
async function onScanChange(event: Event): Promise<void> {
  const file = (event.target as HTMLInputElement).files?.[0]
  if (!file || !run.value) return
  if (file.size > 10 * 1024 * 1024) { ElMessage.error(tr('deliveryChecklist.fileTooLarge')); return }
  loading.value = true
  try {
    const loaded = await readFile(file)
    apply(await deliveryChecklistApi.uploadScan(run.value.id, { fileName: file.name, contentType: file.type, contentBase64: loaded.base64 }))
    ElMessage.success(tr('acceptanceCases.scanUploaded'))
  } catch (err) { ElMessage.error(errorMessage(err, tr('acceptanceCases.scanFailed'))) }
  finally { loading.value = false; if (scanInput.value) scanInput.value.value = '' }
}

async function lockRun(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try { apply(await deliveryChecklistApi.lock(run.value.id)); ElMessage.success(tr('acceptanceCases.locked')) }
  catch (err) { ElMessage.error(errorMessage(err, tr('acceptanceCases.lockFailed'))) }
  finally { busy.value = false }
}
async function downloadArchive(): Promise<void> {
  if (!run.value || busy.value) return
  busy.value = true
  try {
    const { blob, archiveSha } = await deliveryChecklistApi.archive(run.value.id)
    const url = URL.createObjectURL(blob); const link = document.createElement('a')
    link.href = url; link.download = `delivery-checklist-${run.value.id}.zip`; link.click()
    URL.revokeObjectURL(url); ElMessage.success(tr('deliveryChecklist.downloaded', [archiveSha.slice(0, 16) + '…']))
  } catch (err) { ElMessage.error(errorMessage(err, tr('acceptanceCases.archiveFailed'))) }
  finally { busy.value = false }
}

onMounted(refresh)
</script>

<style scoped>
.block-gap { margin: 10px 0; }
.meta-row { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; margin: 8px 0; }
.action-row { margin: 12px 0; }
.blocker-list { margin: 4px 0 0; padding-left: 20px; }
.checklist-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(420px, 1fr)); gap: 12px; margin-top: 12px; }
.check-card { border: 1px solid var(--el-border-color); border-radius: 8px; padding: 12px; background: var(--el-bg-color); min-width: 0; }
.check-head { display: flex; justify-content: space-between; gap: 8px; align-items: flex-start; flex-wrap: wrap; }
.check-title { margin-left: 8px; }
.check-actions { display: flex; flex-wrap: wrap; gap: 2px; }
.gap-left { margin-left: 6px; }
.plain-block { white-space: pre-wrap; overflow-wrap: anywhere; word-break: break-word; margin: 10px 0 6px; padding: 10px; border-radius: 6px; background: var(--el-fill-color-light); font: 12px/1.65 ui-monospace, SFMono-Regular, Consolas, "Microsoft YaHei", monospace; color: var(--el-text-color-primary); }
.evidence-line { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 6px; }
.evidence-chip { border: 1px solid var(--el-border-color); border-radius: 4px; padding: 1px 5px; }
.hidden-input { display: none; }
.toolbar { flex-wrap: wrap; gap: 8px; }
@media (max-width: 720px) { .checklist-grid { grid-template-columns: 1fr; } }
</style>
