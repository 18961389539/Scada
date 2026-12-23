<template>
  <div class="license-page">
    <el-card v-loading="loading">
      <template #header>
        <div class="card-head">
          <span>{{ $t('license.title') }}</span>
          <el-tag v-if="snapshot" :class="{ 'tag-quiet': snapshot.status === 'Active' }" :type="statusType">{{ statusLabel }}</el-tag>
        </div>
      </template>

      <p v-if="snapshot?.status === 'Active' && !snapshot.blocked" class="license-message">{{ snapshot.message }}</p>
      <el-alert
        v-else-if="snapshot"
        :type="licenseAlert"
        :closable="false"
        :title="snapshot.message"
        show-icon
      />

      <el-descriptions v-if="snapshot" :column="2" border class="details">
        <el-descriptions-item :label="$t('license.machineId')" :span="2">
          <code class="machine">{{ snapshot.machineId }}</code>
          <el-button text type="primary" size="small" @click="copyMachine">{{ $t('license.copy') }}</el-button>
        </el-descriptions-item>
        <el-descriptions-item :label="$t('license.licenseId')">{{ snapshot.licenseId || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('license.customer')">{{ snapshot.customer || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('license.expiresAt')">
          {{ snapshot.expiresAt ? formatTime(Date.parse(snapshot.expiresAt)) : '-' }}
        </el-descriptions-item>
        <el-descriptions-item :label="$t('license.daysRemaining')">{{ snapshot.daysRemaining }}</el-descriptions-item>
        <el-descriptions-item :label="$t('license.deviceLimit')">{{ limitText(snapshot.maxDevices) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('license.tagLimit')">{{ limitText(snapshot.maxTags) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('license.features')" :span="2">
          {{ snapshot.features.length ? snapshot.features.join(' / ') : $t('license.baseFeatures') }}
        </el-descriptions-item>
        <el-descriptions-item v-if="snapshot.status === 'Trial'" :label="$t('license.trialEndsAt')" :span="2">
          {{ formatTime(Date.parse(snapshot.trialEndsAt!)) }}
        </el-descriptions-item>
        <el-descriptions-item :label="$t('license.nextReminderAt')">
          {{ snapshot.nextReminderAt ? formatTime(Date.parse(snapshot.nextReminderAt)) : '-' }}
        </el-descriptions-item>
        <el-descriptions-item :label="$t('license.renewalContact')">
          {{ snapshot.renewalContact || $t('license.renewalContactEmpty') }}
        </el-descriptions-item>
      </el-descriptions>

      <div v-if="snapshot?.reminders?.length" class="section" data-test="license-reminders">
        <h3>{{ $t('license.reminderSchedule') }}</h3>
        <div class="reminder-stages">
          <el-tag
            v-for="stage in snapshot.reminders"
            :key="stage.daysBefore"
            :type="stage.reached ? 'warning' : 'info'"
            :effect="stage.reached ? 'light' : 'plain'"
            size="small"
          >
            {{ $t('license.reminderStage', [stage.daysBefore, formatTime(Date.parse(stage.dueAt))]) }} · {{ stage.reached ? $t('license.reminderStageReached') : $t('license.reminderStagePending') }}
          </el-tag>
        </div>
        <p class="section-hint">{{ $t('license.reminderScheduleHint') }}</p>
      </div>

      <div v-if="snapshot?.impact?.length" class="section" data-test="license-impact">
        <h3>{{ $t('license.impactTitle') }}</h3>
        <el-table :data="snapshot.impact" size="small" border>
          <el-table-column :label="$t('license.impactColumnCapability')" min-width="190">
            <template #default="{ row }">
              <strong>{{ $t(`license.capability.${row.capability}`) }}</strong>
              <span class="cap-desc">{{ $t(`license.capabilityDesc.${row.capability}`) }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('license.impactColumnCurrent')" width="130">
            <template #default="{ row }">
              <el-tag :type="dispositionType(row.current)" size="small">{{ dispositionLabel(row.current) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('license.impactColumnAfterExpiry')" width="130">
            <template #default="{ row }">
              <el-tag :type="dispositionType(row.afterExpiry)" size="small">{{ dispositionLabel(row.afterExpiry) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('license.impactColumnBackground')" min-width="190">
            <template #default="{ row }">
              {{ row.backgroundContinues ? $t(`license.background.${row.capability}`) : $t('license.backgroundStopped') }}
            </template>
          </el-table-column>
        </el-table>
        <p class="section-hint">{{ $t('license.impactHint') }}</p>
      </div>

      <div v-if="canActivate" class="activate">
        <h3>{{ $t('license.activateTitle') }}</h3>
        <el-input
          v-model="code"
          type="textarea"
          :rows="4"
          :placeholder="$t('license.activatePlaceholder')"
          data-test="license-code"
        />
        <div class="actions">
          <el-button type="primary" :loading="activating" :disabled="!code.trim()" data-test="license-activate" @click="activate">
            {{ $t('license.activate') }}
          </el-button>
        </div>
      </div>
      <el-alert v-else type="info" :closable="false" :title="$t('license.needAdmin')" />

      <div v-if="canActivate" class="section" data-test="license-renewal-request">
        <h3>{{ $t('license.offlineRenewalTitle') }}</h3>
        <p class="section-hint">{{ $t('license.offlineRenewalHint') }}</p>
        <div class="renewal-form">
          <el-select v-model="renewalPurpose" data-test="license-renewal-purpose" class="purpose">
            <el-option value="Renewal" :label="$t('license.purpose.Renewal')" />
            <el-option value="MachineReplacement" :label="$t('license.purpose.MachineReplacement')" />
            <el-option value="RecoveryDrill" :label="$t('license.purpose.RecoveryDrill')" />
          </el-select>
          <el-input
            v-if="renewalPurpose === 'MachineReplacement'"
            v-model="previousMachineId"
            class="previous-machine"
            :placeholder="$t('license.previousMachineIdPlaceholder')"
            data-test="license-previous-machine"
          />
          <el-input
            v-model="renewalNote"
            class="renewal-note"
            :placeholder="$t('license.renewalNotePlaceholder')"
            maxlength="300"
            data-test="license-renewal-note"
          />
          <el-button type="primary" :loading="generatingRequest" data-test="license-renewal-generate" @click="generateRenewalRequest">
            {{ $t('license.generateRenewalRequest') }}
          </el-button>
        </div>
        <template v-if="renewalRequest">
          <el-input
            :model-value="renewalRequest.text"
            type="textarea"
            :rows="10"
            readonly
            class="renewal-text"
            data-test="license-renewal-text"
          />
          <div class="actions">
            <el-button data-test="license-renewal-copy" @click="copyRenewalText">{{ $t('license.copyRequest') }}</el-button>
            <el-button data-test="license-renewal-download" @click="downloadRenewalJson">{{ $t('license.downloadJson') }}</el-button>
            <span class="request-meta">{{ renewalRequest.requestId }} · {{ $t('license.checksum') }} {{ renewalRequest.checksum }}</span>
          </div>
        </template>
      </div>

      <div v-if="canActivate" class="section" data-test="license-recovery">
        <h3>{{ $t('license.recoveryTitle') }}</h3>
        <p class="section-hint">{{ $t('license.recoveryHint') }}</p>
        <div class="actions">
          <el-button :loading="verifying" data-test="license-recovery-verify" @click="verifyRecovery">{{ $t('license.verifyRecovery') }}</el-button>
          <span v-if="recovery" class="request-meta">
            {{ $t('license.recoveryVerifiedAt') }} {{ formatTime(Date.parse(recovery.verifiedAt)) }} · {{ triggerLabel(recovery.trigger) }}
          </span>
        </div>
        <el-descriptions v-if="recovery" :column="3" border size="small" class="recovery-grid">
          <el-descriptions-item :label="$t('license.recoverySessions')">{{ recovery.realtimeSessionsActive }}</el-descriptions-item>
          <el-descriptions-item :label="$t('license.recoverySessionsAborted')">{{ recovery.realtimeSessionsAborted }}</el-descriptions-item>
          <el-descriptions-item :label="$t('license.recoveryPendingControl')">{{ recovery.pendingControlRequests }}</el-descriptions-item>
          <el-descriptions-item :label="$t('license.recoveryExpiredControl')">{{ recovery.expiredControlRequests }}</el-descriptions-item>
          <el-descriptions-item :label="$t('license.recoveryPendingRecipes')">{{ recovery.pendingRecipeDownloads }}</el-descriptions-item>
          <el-descriptions-item :label="$t('license.recoveryActiveLeases')">{{ recovery.activeMomentaryLeases }}</el-descriptions-item>
        </el-descriptions>
        <p v-if="recovery" class="recovery-summary" data-test="license-recovery-summary">{{ recovery.summary }}</p>
        <p v-else class="section-hint">{{ $t('license.recoveryNever') }}</p>
      </div>

      <div v-if="canActivate" class="section" data-test="license-machine-replacements">
        <h3>{{ $t('license.machineReplacementsTitle') }}</h3>
        <p class="section-hint">{{ $t('license.machineReplacementsHint') }}</p>
        <el-table v-if="machineReplacements.length" :data="machineReplacements" size="small" border data-test="license-machine-replacement-table">
          <el-table-column prop="id" :label="$t('license.machineReplacementId')" width="120" />
          <el-table-column prop="previousMachineId" :label="$t('license.previousMachine')" min-width="150" show-overflow-tooltip />
          <el-table-column prop="newMachineId" :label="$t('license.newMachine')" min-width="150" show-overflow-tooltip />
          <el-table-column prop="licenseId" :label="$t('license.licenseId')" width="130" show-overflow-tooltip />
          <el-table-column :label="$t('license.writeOffStatus')" width="130">
            <template #default="{ row }">
              <el-tag size="small" :type="row.status === 'closed' ? 'success' : 'warning'">{{ row.status === 'closed' ? $t('license.writeOffClosed') : $t('license.writeOffPending') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('license.machineReplacementProof')" min-width="200" show-overflow-tooltip>
            <template #default="{ row }">{{ row.oldSiteDeactivationProof || '-' }}<span v-if="row.closedBy" class="tiny muted"> · {{ row.closedBy }}</span></template>
          </el-table-column>
          <el-table-column :label="$t('license.recordedAt')" width="170">
            <template #default="{ row }">{{ formatTime(row.recordedTs * 1000) }}</template>
          </el-table-column>
        </el-table>
        <p v-else class="section-hint">{{ $t('license.noMachineReplacements') }}</p>
        <div v-if="pendingReplacements.length" class="writeoff-form">
          <el-select v-model="writeOffTarget" :placeholder="$t('license.writeOffSelect')" style="width: 240px" data-test="license-writeoff-target">
            <el-option v-for="r in pendingReplacements" :key="r.id" :value="r.id" :label="`${r.id} · ${r.licenseId} · ${r.previousMachineId}`" />
          </el-select>
          <el-input v-model="writeOffProof" :placeholder="$t('license.proofPlaceholder')" maxlength="200" style="width: 240px" data-test="license-writeoff-proof" />
          <el-input v-model="writeOffNote" :placeholder="$t('license.writeOffNotePlaceholder')" maxlength="300" style="width: 220px" data-test="license-writeoff-note" />
          <el-button type="primary" :loading="registeringWriteOff" :disabled="!writeOffTarget || !writeOffProof.trim()" data-test="license-writeoff-submit" @click="registerWriteOff">{{ $t('license.writeOffButton') }}</el-button>
        </div>
      </div>
      <div v-if="canActivate" class="section" data-test="license-history">
        <h3>{{ $t('license.historyTitle') }}</h3>
        <el-table v-if="history.length" :data="historyRows" size="small" border>
          <el-table-column :label="$t('license.historyTime')" width="180">
            <template #default="{ row }">{{ formatTime(row.ts) }}</template>
          </el-table-column>
          <el-table-column :label="$t('license.historyEvent')" width="140">
            <template #default="{ row }">{{ eventLabel(row.event) }}</template>
          </el-table-column>
          <el-table-column :label="$t('license.historyDetail')" prop="detail" />
        </el-table>
        <p v-else class="section-hint">{{ $t('license.historyEmpty') }}</p>
      </div>
    </el-card>

    <el-dialog v-model="previewVisible" :title="$t('designReview2.licensePreviewTitle')" width="640px" :close-on-click-modal="false" data-test="license-preview">
      <el-alert v-if="previewChangeNotice" :title="previewChangeNotice" type="info" :closable="false" show-icon class="preview-warning" data-test="license-change-kind" />
      <el-alert v-for="warning in previewWarnings" :key="warning" :title="warning" type="warning" :closable="false" show-icon class="preview-warning" data-test="license-preview-warning" />
      <el-table v-if="preview" :data="previewRows" size="small" border>
        <el-table-column prop="label" :label="$t('designReview2.licenseItem')" width="140" />
        <el-table-column prop="current" :label="$t('designReview2.licenseCurrent')" min-width="180" />
        <el-table-column prop="next" :label="$t('designReview2.licenseNext')" min-width="180" />
      </el-table>
      <template #footer>
        <el-button :disabled="activating" @click="previewVisible = false">{{ $t('designReview2.licenseCancel') }}</el-button>
        <el-button type="primary" :loading="activating" data-test="license-confirm" @click="confirmActivate">{{ $t('designReview2.licenseConfirm') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import {
  licenseApi,
  type LicenseDisposition,
  type LicenseHistoryEntry,
  type LicenseMachineReplacementRecord,
  type LicensePreview,
  type LicenseRecoveryReport,
  type LicenseRenewalPurpose,
  type LicenseRenewalRequest,
  type LicenseSnapshot
} from '../api/license'
import { errorMessage } from '../api/http'
import { useAuthStore } from '../stores/auth'
import { canGlobal } from '../access/policies'
import { formatTime } from '../utils'
import { tr } from '../i18n'

const auth = useAuthStore()
const snapshot = ref<LicenseSnapshot | null>(null)
const loading = ref(false)
const activating = ref(false)
const code = ref('')
const canActivate = computed(() => canGlobal(auth.user, 'ManageUsers'))

const statusType = computed((): 'warning' | 'info' | 'danger' | undefined => {
  const status = snapshot.value?.status
  if (status === 'Active') return undefined
  if (status === 'ExpiringSoon') return 'warning'
  if (status === 'Trial') return 'info'
  return 'danger'
})
const licenseAlert = computed((): 'error' | 'warning' | 'info' => {
  if (snapshot.value?.blocked) return 'error'
  if (snapshot.value?.status === 'ExpiringSoon') return 'warning'
  if (snapshot.value?.status === 'Trial') return 'info'
  return 'error'
})
const statusLabel = computed(() => {
  const status = snapshot.value?.status
  return status ? tr(`license.status.${status}`) : ''
})

function limitText(value?: number): string {
  return !value ? tr('license.unlimited') : String(value)
}

function dispositionLabel(value: LicenseDisposition): string {
  return tr(`license.disposition.${value}`)
}

function dispositionType(value: LicenseDisposition): 'success' | 'warning' | 'danger' {
  if (value === 'Denied') return 'danger'
  if (value === 'Warned') return 'warning'
  return 'success'
}

function eventLabel(event: string): string {
  return tr(`license.historyEventName.${event}`)
}

function triggerLabel(trigger: string): string {
  return tr(`license.trigger.${trigger}`)
}

const recovery = ref<LicenseRecoveryReport | null>(null)
const history = ref<LicenseHistoryEntry[]>([])
const historyRows = computed(() => [...history.value].reverse().slice(0, 12))
const verifying = ref(false)
const machineReplacements = ref<LicenseMachineReplacementRecord[]>([])
const pendingReplacements = computed(() => machineReplacements.value.filter(item => item.status !== 'closed'))
const writeOffTarget = ref(''), writeOffProof = ref(''), writeOffNote = ref(''), registeringWriteOff = ref(false)

async function loadExtras(): Promise<void> {
  if (!canActivate.value) return
  const [recoveryResult, historyResult, replacementResult] = await Promise.allSettled([
    licenseApi.recovery(), licenseApi.history(), licenseApi.machineReplacements()
  ])
  if (recoveryResult.status === 'fulfilled') recovery.value = recoveryResult.value
  if (historyResult.status === 'fulfilled') history.value = historyResult.value
  if (replacementResult.status === 'fulfilled') machineReplacements.value = replacementResult.value
}

async function registerWriteOff(): Promise<void> {
  if (!writeOffTarget.value || !writeOffProof.value.trim() || registeringWriteOff.value) return
  registeringWriteOff.value = true
  try {
    await licenseApi.recordMachineWriteOff(writeOffTarget.value, writeOffProof.value.trim(), writeOffNote.value.trim() || undefined)
    ElMessage.success(tr('license.writeOffSuccess'))
    writeOffTarget.value = ''; writeOffProof.value = ''; writeOffNote.value = ''
    await load()
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('license.writeOffFailed')))
  } finally {
    registeringWriteOff.value = false
  }
}

async function load(): Promise<void> {
  loading.value = true
  try {
    snapshot.value = await licenseApi.get()
    await loadExtras()
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('license.loadFailed')))
  } finally {
    loading.value = false
  }
}

// 离线续期/换机/恢复演练申请：断网站点生成后交给厂商离线签发。
const renewalPurpose = ref<LicenseRenewalPurpose>('Renewal')
const previousMachineId = ref('')
const renewalNote = ref('')
const renewalRequest = ref<LicenseRenewalRequest | null>(null)
const generatingRequest = ref(false)

async function generateRenewalRequest(): Promise<void> {
  if (generatingRequest.value) return
  generatingRequest.value = true
  try {
    renewalRequest.value = await licenseApi.renewalRequest({
      purpose: renewalPurpose.value,
      previousMachineId: renewalPurpose.value === 'MachineReplacement' ? previousMachineId.value.trim() : '',
      note: renewalNote.value.trim()
    })
    ElMessage.success(tr('license.renewalRequestGenerated'))
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('license.renewalRequestFailed')))
  } finally {
    generatingRequest.value = false
  }
}

async function copyRenewalText(): Promise<void> {
  if (!renewalRequest.value) return
  try {
    await navigator.clipboard.writeText(renewalRequest.value.text)
    ElMessage.success(tr('license.requestCopied'))
  } catch {
    ElMessage.error(tr('license.copyFailed'))
  }
}

function downloadRenewalJson(): void {
  const request = renewalRequest.value
  if (!request) return
  const blob = new Blob([JSON.stringify(request, null, 2)], { type: 'application/json' })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = `scada-license-renewal-${request.requestId}.json`
  link.click()
  URL.revokeObjectURL(url)
}

async function verifyRecovery(): Promise<void> {
  if (verifying.value) return
  verifying.value = true
  try {
    recovery.value = await licenseApi.verifyRecovery()
    ElMessage.success(tr('license.recoveryVerified'))
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('license.recoveryFailed')))
  } finally {
    verifying.value = false
  }
}

// 激活会整体替换现有授权：先校验并列出新旧差异，确认后才真正激活
const preview = ref<LicensePreview | null>(null), previewVisible = ref(false)
let previewedCode = ''
const features = (list: string[]) => list.length ? list.join(' / ') : tr('license.baseFeatures')
const expiryText = (iso: string | null | undefined) => iso ? formatTime(Date.parse(iso)) : '-'
const previewChangeNotice = computed(() => {
  const kind = preview.value?.changeKind
  if (!kind) return ''
  return tr('license.changeKindNotice', [tr(`license.changeKind.${kind}`)])
})
const previewRows = computed(() => {
  const now = snapshot.value, next = preview.value
  if (!next) return []
  return [
    { label: tr('license.licenseId'), current: now?.licenseId || '-', next: next.licenseId || '-' },
    { label: tr('license.customer'), current: now?.customer || '-', next: next.customer || '-' },
    { label: tr('license.expiresAt'), current: now?.status === 'Trial' ? `${tr('license.status.Trial')} · ${expiryText(now.trialEndsAt)}` : expiryText(now?.expiresAt), next: expiryText(next.expiresAt) },
    { label: tr('license.deviceLimit'), current: limitText(now?.maxDevices), next: `${limitText(next.maxDevices)}${tr('designReview2.licenseInUse', [next.devices])}` },
    { label: tr('license.tagLimit'), current: limitText(now?.maxTags), next: `${limitText(next.maxTags)}${tr('designReview2.licenseInUse', [next.tags])}` },
    { label: tr('license.features'), current: now ? features(now.features) : '-', next: features(next.features) }
  ]
})
const previewWarnings = computed(() => {
  const now = snapshot.value, next = preview.value
  if (!next) return []
  const warnings: string[] = []
  if (next.maxDevices && next.devices > next.maxDevices) warnings.push(tr('designReview2.licenseOverDevices', [next.devices, next.maxDevices]))
  if (next.maxTags && next.tags > next.maxTags) warnings.push(tr('designReview2.licenseOverTags', [next.tags, next.maxTags]))
  const active = now && (now.status === 'Active' || now.status === 'ExpiringSoon') && now.expiresAt
  if (active && Date.parse(next.expiresAt) < Date.parse(now.expiresAt!)) warnings.push(tr('designReview2.licenseEarlier', [expiryText(now.expiresAt)]))
  const lost = active ? now.features.filter(f => !next.features.includes(f)) : []
  if (lost.length) warnings.push(tr('designReview2.licenseLostFeatures', [lost.join(' / ')]))
  if (active && now.customer && next.customer && now.customer !== next.customer) warnings.push(tr('designReview2.licenseOtherCustomer', [next.customer]))
  return warnings
})
async function activate(): Promise<void> {
  if (activating.value) return
  const value = code.value.trim()
  activating.value = true
  try {
    preview.value = await licenseApi.preview(value)
    previewedCode = value
    previewVisible.value = true
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('license.activateFailed')))
  } finally {
    activating.value = false
  }
}
async function confirmActivate(): Promise<void> {
  if (activating.value || !previewedCode) return
  activating.value = true
  try {
    snapshot.value = await licenseApi.activate(previewedCode)
    if (code.value.trim() === previewedCode) code.value = ''
    previewVisible.value = false; previewedCode = ''
    localStorage.removeItem('scada_license_warned_on')
    ElMessage.success(tr('license.activateSuccess'))
    // 恢复/续期后重新拉取恢复校验报告与事件历史。
    await loadExtras()
  } catch (error) {
    // 超时/断网时服务端可能已经激活：作废预览，避免用户拿同一个码再点一次「确认激活」。
    previewVisible.value = false; previewedCode = ''
    ElMessage.error(errorMessage(error, tr('license.activateFailed')))
  } finally {
    activating.value = false
  }
}

async function copyMachine(): Promise<void> {
  if (!snapshot.value) return
  try {
    await navigator.clipboard.writeText(snapshot.value.machineId)
    ElMessage.success(tr('license.copied'))
  } catch {
    ElMessage.error(tr('license.copyFailed'))
  }
}

onMounted(load)
</script>

<style scoped>
.license-page {
  padding: 16px;
}
.card-head {
  display: flex;
  align-items: center;
  gap: 12px;
  font-weight: 600;
}
.details {
  margin-top: 16px;
}
.license-message {
  margin: 0;
  color: var(--scada-text-secondary);
  line-height: 1.5;
}
.machine {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  letter-spacing: 0.5px;
  margin-right: 8px;
}
.activate {
  margin-top: 24px;
}
.activate h3,
.section h3 {
  margin: 0 0 12px;
  font-size: 15px;
}
.section {
  margin-top: 24px;
}
.section-hint {
  margin: 8px 0 0;
  color: var(--scada-text-secondary);
  font-size: 13px;
  line-height: 1.5;
}
.reminder-stages {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.cap-desc {
  display: block;
  color: var(--scada-text-secondary);
  font-size: 12px;
}
.actions {
  margin-top: 12px;
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}
.renewal-form {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-bottom: 12px;
}
.purpose {
  width: 210px;
}
.previous-machine {
  width: 240px;
}
.renewal-note {
  flex: 1;
  min-width: 220px;
}
.renewal-text :deep(textarea) {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 12px;
}
.request-meta {
  color: var(--scada-text-secondary);
  font-size: 12px;
}
.recovery-grid {
  margin-top: 12px;
}
.recovery-summary {
  margin: 8px 0 0;
  color: var(--scada-text-secondary);
  font-size: 13px;
}
.preview-warning {
  margin-bottom: 8px;
}
.writeoff-form { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 8px; align-items: center; }
</style>