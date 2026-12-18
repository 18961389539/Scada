<template>
  <el-dialog
    v-model="visible" :title="dialogTitle" width="min(860px, calc(100vw - 24px))"
    :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving"
    append-to-body data-test="control-approval-dialog"
  >
    <div v-if="row" class="approval-body" data-test="approval-detail">
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="approval-error" />
      <el-descriptions :column="2" border size="small">
        <el-descriptions-item :label="$t('controlApproval.requestType')">{{ kindLabel }}</el-descriptions-item>
        <el-descriptions-item :label="$t('controlApproval.remaining')">
          <span :class="{ 'approval-expiring': expiring }" data-test="approval-remaining">{{ remainingText }}</span>
        </el-descriptions-item>
        <el-descriptions-item :label="$t('controlApproval.source')">{{ row.request.source || '—' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('controlApproval.requester')">{{ row.request.requestedBy }} · {{ formatTime(row.request.requestedTs) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('controlApproval.area')">{{ areaLabel || '—' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('controlApproval.device')">{{ deviceLabel || '—' }}</el-descriptions-item>
        <el-descriptions-item v-if="row.request.kind === 'command'" :label="$t('controlApproval.targetTag')">{{ tagLabel || '—' }}</el-descriptions-item>
        <el-descriptions-item v-if="row.request.kind === 'command'" :label="$t('controlApproval.expectedValue')"><strong>{{ expectedValue }}</strong></el-descriptions-item>
        <el-descriptions-item v-if="row.request.kind === 'recipe'" :label="$t('controlApproval.recipe')">{{ row.recipe?.recipeName }} v{{ row.recipe?.version }}</el-descriptions-item>
        <el-descriptions-item v-if="row.request.kind === 'sequence'" :label="$t('controlApproval.sequence')">{{ row.sequenceName || '—' }}</el-descriptions-item>
      </el-descriptions>

      <template v-if="row.request.kind === 'recipe'">
        <h4>{{ $t('controlApproval.recipeParams') }}</h4>
        <el-table :data="recipeParams" size="small" data-test="approval-recipe-params">
          <el-table-column prop="name" :label="$t('controlApproval.paramName')" min-width="140" show-overflow-tooltip />
          <el-table-column :label="$t('controlApproval.targetTag')" min-width="180" show-overflow-tooltip><template #default="{ row: item }">{{ tagName(item.tagId) }}</template></el-table-column>
          <el-table-column :label="$t('controlApproval.expectedValue')" width="140" show-overflow-tooltip><template #default="{ row: item }"><strong>{{ fmt(item.target) }}</strong></template></el-table-column>
        </el-table>
      </template>

      <template v-if="row.request.kind === 'sequence'">
        <h4>{{ $t('controlApproval.sequenceSteps') }}</h4>
        <el-table v-if="sequenceSteps.length" :data="sequenceSteps" size="small" data-test="approval-sequence-steps">
          <el-table-column :label="$t('controlApproval.stepId')" width="80" show-overflow-tooltip><template #default="{ row: step, $index }">{{ step.id ?? `#${$index + 1}` }}</template></el-table-column>
          <el-table-column prop="name" :label="$t('controlApproval.stepName')" min-width="140" show-overflow-tooltip />
          <el-table-column :label="$t('controlApproval.stepDescription')" min-width="260" show-overflow-tooltip>
            <template #default="{ row: step }">{{ describeStep(step) }}</template>
          </el-table-column>
          <el-table-column :label="$t('controlApproval.stepTarget')" min-width="160" show-overflow-tooltip>
            <template #default="{ row: step }"><span v-if="(step.type ?? 'write') === 'write' && step.tagId != null">{{ tagName(step.tagId) }} ← <strong>{{ fmt(step.value) }}</strong></span><span v-else class="muted">{{ step.type ?? 'write' }}</span></template>
          </el-table-column>
        </el-table>
        <p v-else class="tiny muted" data-test="approval-sequence-missing">{{ $t('controlApproval.sequenceStepsUnavailable') }}</p>
      </template>

      <template v-if="mode === 'approve'">
        <div class="approval-section-head">
          <h4>{{ $t('controlApproval.snapshotTitle') }}</h4>
          <el-button size="small" :loading="snapshotLoading" :disabled="saving" data-test="approval-snapshot-refresh" @click="loadSnapshot(false)">{{ $t('controlApproval.refreshSnapshot') }}</el-button>
        </div>
        <p v-if="snapshotLoading" class="tiny muted" data-test="approval-snapshot-loading">{{ $t('controlApproval.snapshotLoading') }}</p>
        <el-alert v-else-if="snapshotError" :title="snapshotError" type="warning" :closable="false" show-icon data-test="approval-snapshot-error" />
        <el-table v-if="snapshot && snapshot.items.length" :data="snapshot.items" size="small" :row-class-name="snapshotRowClass" data-test="approval-snapshot">
          <el-table-column prop="label" :label="$t('controlApproval.target')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('controlApproval.currentValue')" min-width="140" show-overflow-tooltip>
            <template #default="{ row: item }"><strong>{{ item.currentText }}</strong> <span v-if="item.quality && item.quality !== 'Good'" class="tiny danger">{{ item.quality }}</span></template>
          </el-table-column>
          <el-table-column :label="$t('controlApproval.expectedValue')" min-width="140" show-overflow-tooltip><template #default="{ row: item }">{{ item.targetText }}</template></el-table-column>
          <el-table-column :label="$t('controlApproval.comparison')" width="130" show-overflow-tooltip>
            <template #default="{ row: item }"><el-tag size="small" :type="item.matches ? undefined : 'warning'">{{ item.matches ? $t('controlApproval.matched') : $t('controlApproval.mismatched') }}</el-tag></template>
          </el-table-column>
        </el-table>
        <el-alert v-if="snapshot?.lockouts?.length" type="warning" :closable="false" show-icon :title="snapshot.lockouts.join('；')" data-test="approval-snapshot-lockouts" />
        <el-alert v-for="reason in snapshot?.refusals ?? []" :key="reason" :title="reason" type="error" :closable="false" show-icon data-test="approval-snapshot-refusal" />
        <el-alert v-if="differences.length" type="warning" :closable="false" show-icon :title="$t('controlApproval.differencesTitle')" data-test="approval-differences" style="margin-top: 8px">
          <ul class="approval-differences">
            <li v-for="difference in differences" :key="difference" class="tiny">{{ difference }}</li>
          </ul>
        </el-alert>
        <p v-if="needsReconfirm" class="tiny muted" data-test="approval-reconfirm-hint">{{ $t('controlApproval.reconfirmHint') }}</p>
      </template>

      <div class="approval-comment">
        <label for="control-approval-comment">{{ commentLabel }}</label>
        <el-input
          id="control-approval-comment" v-model="comment" type="textarea" :rows="3" maxlength="200" show-word-limit
          :disabled="saving" :aria-required="commentRequired" :placeholder="commentPlaceholder" data-test="approval-comment"
        />
      </div>
    </div>
    <template #footer>
      <el-button :disabled="saving" @click="visible = false">{{ $t('controlApproval.cancel') }}</el-button>
      <el-button type="primary" :loading="saving" :disabled="submitDisabled" data-test="approval-submit" @click="submit">{{ submitLabel }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { controlApi, type ControlSequence } from '../../api/control'
import type { ControlRequestRow } from '../../composables/pendingApprovals'
import { realtimeApi } from '../../api'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import { formatTime } from '../../utils'

interface SnapshotItem {
  key: string
  label: string
  targetText: string
  currentText: string
  targetRaw: string | number | null
  currentRaw: string | number | null
  isText: boolean
  quality: string | null
  matches: boolean
}
interface Snapshot { items: SnapshotItem[]; refusals: string[]; lockouts: string[] }

const props = defineProps<{
  row: ControlRequestRow | null
  mode: 'approve' | 'reject'
  sequence: ControlSequence | null
  tagLabel: string
  deviceLabel: string
  areaLabel: string
  tagName: (id: number | null) => string
  describeStep: (step: ControlSequence['steps'][number]) => string
  saving: boolean
  error: string
}>()
const visible = defineModel<boolean>('visible', { required: true })
const emit = defineEmits<{ submit: [comment: string] }>()

const comment = ref('')
const snapshot = ref<Snapshot | null>(null)
const baseline = ref<Snapshot | null>(null)
const snapshotLoading = ref(false)
const snapshotError = ref('')
const differences = ref<string[]>([])
const needsReconfirm = ref(false)
const nowTick = ref(Date.now())
let ticker: ReturnType<typeof setInterval> | undefined
let generation = 0

const request = computed(() => props.row?.request ?? null)
const isWithdraw = computed(() => !!props.row?.mine)
const commentRequired = computed(() => props.mode === 'reject')
const kindLabel = computed(() => {
  if (props.row?.request.kind === 'recipe') return tr('controlApproval.typeRecipe')
  if (props.row?.request.kind === 'sequence') return tr('controlApproval.typeSequence')
  return tr('controlApproval.typeCommand')
})
const expectedValue = computed(() => {
  const r = request.value
  if (!r) return '—'
  return r.text != null ? r.text : fmt(r.value)
})
const recipeParams = computed(() => props.row?.recipe?.results ?? [])
const sequenceSteps = computed(() => props.sequence?.steps ?? [])
const remainingText = computed(() => {
  const r = request.value
  if (!r) return '—'
  const ms = r.expiresTs - nowTick.value
  if (ms <= 0) return tr('controlView.expired')
  const seconds = Math.floor(ms / 1000)
  if (seconds < 60) return tr('controlView.remainingSec', [seconds])
  return tr('controlView.remainingMin', [Math.floor(seconds / 60), seconds % 60])
})
const expiring = computed(() => !!request.value && request.value.expiresTs - nowTick.value <= 60_000)
const dialogTitle = computed(() => props.mode === 'approve' ? tr('controlApproval.titleApprove') : isWithdraw.value ? tr('controlApproval.titleWithdraw') : tr('controlApproval.titleReject'))
const commentLabel = computed(() => props.mode === 'approve'
  ? tr('controlApproval.commentLabel')
  : isWithdraw.value ? tr('controlApproval.withdrawReasonLabel') : tr('controlApproval.rejectReasonLabel'))
const commentPlaceholder = computed(() => props.mode === 'approve'
  ? tr('controlApproval.commentPlaceholder')
  : isWithdraw.value ? tr('controlApproval.withdrawReasonPlaceholder') : tr('controlApproval.rejectReasonPlaceholder'))
const submitLabel = computed(() => {
  if (props.mode === 'reject') return isWithdraw.value ? tr('controlApproval.withdrawButton') : tr('controlApproval.rejectButton')
  return needsReconfirm.value ? tr('controlApproval.reconfirmButton') : tr('controlApproval.approveButton')
})
const submitDisabled = computed(() => props.saving || !props.row || (commentRequired.value && !comment.value.trim()))

function fmt(value: unknown): string {
  if (value == null) return '--'
  if (typeof value === 'number') return String(Number(value.toFixed(3)))
  return String(value)
}

function sameValue(left: string | number | null, right: string | number | null, isText: boolean): boolean {
  if (left == null || right == null) return left === right
  if (isText) return String(left) === String(right)
  const a = Number(left), b = Number(right)
  if (!Number.isFinite(a) || !Number.isFinite(b)) return String(left) === String(right)
  return Math.abs(a - b) <= Math.max(1e-9 * Math.max(Math.abs(a), Math.abs(b)), 1e-9)
}

function makeItem(key: string, label: string, targetRaw: string | number | null, currentRaw: string | number | null, isText: boolean, quality: string | null = null): SnapshotItem {
  const targetText = fmt(targetRaw)
  const currentText = currentRaw == null ? tr('controlConfirmDialog.noValidValue') : fmt(currentRaw)
  const matches = targetRaw != null && currentRaw != null && sameValue(targetRaw, currentRaw, isText)
  return { key, label, targetText, currentText, targetRaw, currentRaw, isText, quality, matches }
}

async function valuesByIds(tagIds: number[]): Promise<Map<number, { value: number; text: string | null; quality: string }>> {
  const result = new Map<number, { value: number; text: string | null; quality: string }>()
  if (!tagIds.length) return result
  try {
    const rows = await realtimeApi.get(tagIds)
    if (Array.isArray(rows)) for (const row of rows) result.set(row.tagId, { value: row.value, text: row.text ?? null, quality: row.quality })
  } catch { /* 读取失败由快照缺失呈现，不阻塞对话框展示请求详情 */ }
  return result
}

async function captureSnapshot(row: ControlRequestRow): Promise<Snapshot> {
  const r = row.request
  const items: SnapshotItem[] = []
  const refusals: string[] = []
  const lockouts: string[] = []
  if (r.kind === 'command' && r.tagId != null) {
    const isText = r.text != null
    const targetRaw = isText ? r.text! : r.value
    const [values, check] = await Promise.all([
      valuesByIds([r.tagId]),
      (isText ? controlApi.checkText(r.tagId, r.text!) : controlApi.check(r.tagId, Number(r.value ?? 0))).catch(() => null)
    ])
    const live = values.get(r.tagId)
    const currentRaw = isText ? live?.text ?? null : check?.current ?? live?.value ?? null
    const quality = check?.currentQuality ?? live?.quality ?? null
    if (check?.refusals?.length) refusals.push(...check.refusals)
    if (check?.lockouts?.length) lockouts.push(...check.lockouts)
    if (check?.qualityReason) refusals.push(check.qualityReason)
    items.push(makeItem(`tag:${r.tagId}`, props.tagLabel || props.tagName(r.tagId), targetRaw, currentRaw, isText, quality))
  } else if (r.kind === 'recipe') {
    const params = row.recipe?.results ?? []
    const tagIds = [...new Set(params.map(p => p.tagId).filter(id => Number.isInteger(id) && id > 0))]
    const values = await valuesByIds(tagIds)
    for (const param of params) {
      const live = values.get(param.tagId)
      items.push(makeItem(`param:${param.key}`, `${param.name}（${props.tagName(param.tagId)}）`, param.target, live?.value ?? null, false, live?.quality ?? null))
    }
  } else if (r.kind === 'sequence') {
    const steps = (props.sequence?.steps ?? []).filter(s => (s.type ?? 'write') === 'write' && s.tagId != null)
    const tagIds = [...new Set(steps.map(s => s.tagId!).filter(id => Number.isInteger(id) && id > 0))]
    const values = await valuesByIds(tagIds)
    steps.forEach((step, index) => {
      const live = values.get(step.tagId!)
      items.push(makeItem(`step:${step.id ?? index}`, `${step.id ?? `#${index + 1}`} ${step.name} · ${props.tagName(step.tagId)}`, step.value, live?.value ?? null, false, live?.quality ?? null))
    })
  }
  return { items, refusals, lockouts }
}

function diffSnapshot(before: Snapshot | null, after: Snapshot): string[] {
  const diffs: string[] = []
  const previous = new Map((before?.items ?? []).map(item => [item.key, item]))
  for (const item of after.items) {
    const old = previous.get(item.key)
    if (old && !sameValue(old.currentRaw, item.currentRaw, item.isText)) {
      diffs.push(tr('controlApproval.currentChangedSinceOpen', [item.label, old.currentText, item.currentText]))
    }
    if (item.targetRaw != null) {
      if (item.currentRaw == null) {
        if (old && old.currentRaw != null) diffs.push(tr('controlApproval.currentUnavailable', [item.label]))
      } else if (!sameValue(item.currentRaw, item.targetRaw, item.isText)) {
        diffs.push(tr('controlApproval.currentMismatch', [item.label, item.currentText, item.targetText]))
      }
    }
  }
  const oldRefusals = new Set(before?.refusals ?? [])
  for (const reason of after.refusals) if (!oldRefusals.has(reason)) diffs.push(tr('controlApproval.refusalAppeared', [reason]))
  const oldLockouts = new Set(before?.lockouts ?? [])
  for (const lockout of after.lockouts) if (!oldLockouts.has(lockout)) diffs.push(tr('controlApproval.lockoutAppeared', [lockout]))
  return diffs
}

function snapshotRowClass({ row }: { row: SnapshotItem }): string {
  return row.matches ? '' : 'approval-row-mismatch'
}

async function loadSnapshot(resetBaseline: boolean): Promise<void> {
  const row = props.row
  if (!row || props.mode !== 'approve') return
  const token = ++generation
  snapshotLoading.value = true
  snapshotError.value = ''
  try {
    const captured = await captureSnapshot(row)
    if (token !== generation) return
    snapshot.value = captured
    if (resetBaseline || !baseline.value) baseline.value = captured
  } catch (e) {
    if (token !== generation) return
    snapshotError.value = errorMessage(e, tr('controlApproval.snapshotFailed'))
  } finally {
    if (token === generation) snapshotLoading.value = false
  }
}

async function submit(): Promise<void> {
  const row = props.row
  if (!row || submitDisabled.value) return
  if (props.mode === 'reject') { emit('submit', comment.value.trim()); return }
  const token = ++generation
  snapshotLoading.value = true
  snapshotError.value = ''
  try {
    const fresh = await captureSnapshot(row)
    if (token !== generation) return
    snapshot.value = fresh
    const next = diffSnapshot(baseline.value, fresh)
    const changed = next.join('\n') !== differences.value.join('\n')
    if (next.length && (!needsReconfirm.value || changed)) {
      differences.value = next
      needsReconfirm.value = true
      return
    }
    differences.value = next
    needsReconfirm.value = false
    emit('submit', comment.value.trim())
  } catch (e) {
    if (token === generation) snapshotError.value = errorMessage(e, tr('controlApproval.snapshotFailed'))
  } finally {
    if (token === generation) snapshotLoading.value = false
  }
}

function resetState(): void {
  generation++
  comment.value = ''
  snapshot.value = null
  baseline.value = null
  snapshotLoading.value = false
  snapshotError.value = ''
  differences.value = []
  needsReconfirm.value = false
  nowTick.value = Date.now()
}

watch(visible, open => {
  if (ticker) { clearInterval(ticker); ticker = undefined }
  if (!open) return
  resetState()
  ticker = setInterval(() => { nowTick.value = Date.now() }, 1000)
  if (props.mode === 'approve') void loadSnapshot(true)
})
watch(() => [props.row?.request.id, props.mode] as const, () => {
  if (!visible.value) return
  resetState()
  if (props.mode === 'approve') void loadSnapshot(true)
})
onBeforeUnmount(() => { generation++; if (ticker) clearInterval(ticker) })
</script>

<style scoped>
.approval-body { display: grid; gap: 10px; max-height: min(70vh, 640px); overflow: auto; }
.approval-body h4 { margin: 8px 0 0; }
.approval-section-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.approval-section-head h4 { margin: 0; }
.approval-expiring { color: var(--el-color-danger); font-weight: 600; }
.approval-comment { display: grid; gap: 6px; }
.approval-comment label { font-size: 12px; color: var(--scada-text-secondary); }
.approval-differences { margin: 4px 0 0; padding-left: 1.2em; }
:deep(.approval-row-mismatch) { background: var(--el-color-warning-light-9); }
</style>
