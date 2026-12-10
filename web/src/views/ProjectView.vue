<template>
  <div class="page" v-loading="loading"><div class="panel">
    <div class="toolbar"><span class="spacer" />
      <el-button data-test="project-export" @click="exportProject()">{{ $t('projectView.exportProject') }}</el-button>
    </div>
    <p class="page-desc">{{ $t('projectView.projectPackagesReferenceByName') }}</p>
    <section class="plant-shift-zone" data-test="project-shift-timezone">
      <h3>{{ $t('shiftZone.plantEntryTitle') }}</h3>
      <p class="tiny muted">{{ $t('shiftZone.plantEntryHint') }}</p>
      <ShiftTimeZoneBar />
    </section>
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="project-action-error" />
    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('projectView.versionSnapshots')" name="versions">
        <div class="toolbar">
          <el-input v-model="note" :placeholder="$t('projectView.snapshotNoteEGPre')" :aria-label="$t('projectView.snapshotNoteEGPre')" style="width: 280px" maxlength="200" data-test="project-note" />
          <el-button type="primary" :loading="busy" data-test="project-snapshot" @click="snapshot()">{{ $t('projectView.takeSnapshot') }}</el-button>
          <span class="spacer" />
          <span class="tiny">{{ $t('projectView.compare') }}</span>
          <el-select v-model="compareFrom" style="width: 160px" :aria-label="$t('common.compareFrom')" data-test="project-from"><el-option v-for="v in versions" :key="v.id" :value="String(v.id)" :label="`#${v.id} ${v.note}`" /></el-select>
          <span class="tiny">→</span>
          <el-select v-model="compareTo" style="width: 160px" :aria-label="$t('common.compareTo')" data-test="project-to">
            <el-option value="current" :label="$t('projectView.currentConfiguration')" />
            <el-option v-for="v in versions" :key="v.id" :value="String(v.id)" :label="`#${v.id} ${v.note}`" />
          </el-select>
          <el-button :disabled="!compareFrom" data-test="project-compare" @click="compare()">{{ $t('projectView.compare') }}</el-button>
        </div>
        <el-alert v-if="readError" :title="readError" type="error" :closable="false" show-icon data-test="project-read-error" />
        <el-button v-if="readError" data-test="project-retry" @click="refresh()">{{ $t('common.retry') }}</el-button>
        <el-alert v-if="compareError" :title="compareError" type="error" :closable="false" show-icon data-test="project-compare-error" />
        <el-table :data="versions" row-key="id" size="small" :empty-text="readError && !versions.length ? readError : $t('projectView.noSnapshotsYet')" data-test="project-versions" max-height="360">
          <el-table-column :label="$t('projectView.version')" width="80" show-overflow-tooltip><template #default="{ row }">#{{ row.id }}</template></el-table-column>
          <el-table-column :label="$t('projectView.type')" width="110" show-overflow-tooltip><template #default="{ row }"><el-tag size="small" :type="row.kind === 'manual' ? 'primary' : 'info'">{{ kindLabels[row.kind] ?? row.kind }}</el-tag></template></el-table-column>
          <el-table-column prop="note" :label="$t('projectView.description')" min-width="200" show-overflow-tooltip />
          <el-table-column :label="$t('projectView.create')" min-width="170" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ formatTime(row.createdTs) }} · {{ row.createdBy }}</span></template></el-table-column>
          <el-table-column :label="$t('projectView.content')" min-width="200" show-overflow-tooltip><template #default="{ row }"><span class="tiny muted">{{ summaryText(row.summary) }}</span></template></el-table-column>
          <el-table-column :label="$t('projectView.actions')" width="160"><template #default="{ row }">
            <el-button link type="warning" :data-test="`project-rollback-${row.id}`" @click="previewRollback(row as ConfigVersion)">{{ $t('projectView.rollBackHere') }}</el-button>
            <el-button v-if="globalConfigure" link @click="downloadVersion(row as ConfigVersion)">{{ $t('projectView.download') }}</el-button></template></el-table-column>
        </el-table>
        <template v-if="diff">
          <h4>{{ $t('projectView.differences', [diffTitle]) }}</h4>
          <plan-table :plan="diff" />
        </template>
      </el-tab-pane>
      <el-tab-pane :label="$t('projectView.importPublish')" name="import">
        <div class="toolbar">
          <input ref="fileInput" type="file" accept=".json,application/json" data-test="project-file" @change="loadFile" />
          <span class="tiny">{{ $t('projectView.defaultConflictHandling') }}</span>
          <el-select v-model="resolution" style="width: 120px" :disabled="busy" data-test="project-resolution" @change="previewImport()">
            <el-option value="Skip" :label="$t('projectView.skip')" /><el-option value="Overwrite" :label="$t('projectView.overwrite')" /><el-option value="Rename" :label="$t('projectView.importWithRename')" /></el-select>
          <el-button :disabled="!pkg" :loading="busy" data-test="project-preview" @click="previewImport()">{{ $t('projectView.previewDifferences') }}</el-button>
          <el-button type="primary" :disabled="!canApply" :loading="busy" data-test="project-apply" @click="applyImport()">{{ $t('projectView.importPublish2') }}</el-button>
        </div>
        <el-alert v-if="importError" :title="importError" type="error" :closable="false" show-icon data-test="project-import-error" />
        <p v-if="pkg" class="tiny muted">{{ $t('projectView.projectPackageExported', [fileName, formatTime(pkg.exportedTs), pkg.exportedBy, pkg.partial ? $t('projectView.partialExportByPermission') : '']) }}</p>
        <plan-table v-if="importPlan" :plan="importPlan" :resolutions="resolutions" @resolve="resolveOne" />
      </el-tab-pane>
    </el-tabs>
  </div>

  <el-dialog v-model="rollbackDialog" :title="$t('projectView.rollBackConfigVersion', [rollbackTarget?.id])" width="1000px">
    <p class="tiny">{{ $t('projectView.impactRollbackCurrentConfigAdd') }}</p>
    <el-alert v-if="rollbackError" :title="rollbackError" type="error" :closable="false" show-icon data-test="project-rollback-error" />
    <plan-table v-if="rollbackPlan" :plan="rollbackPlan" />
    <template #footer><el-button @click="rollbackDialog = false">{{ $t('projectView.cancel') }}</el-button>
      <el-button type="danger" :disabled="!rollbackPlan || rollbackPlan.errors.length > 0 || rollbackPlan.forbidden.length > 0 || rollbackPlan.entries.length === 0" :loading="busy" data-test="project-rollback-confirm" @click="rollback()">{{ $t('projectView.confirmRollback') }}</el-button></template>
  </el-dialog>
  </div>
</template>
<script setup lang="ts">
import { computed, defineComponent, h, onMounted, ref, type PropType } from 'vue'
import { ElAlert, ElMessage, ElMessageBox, ElOption, ElSelect, ElTable, ElTableColumn, ElTag } from 'element-plus'
import { projectApi, type ConfigVersion, type ConflictResolution, type PlanEntry, type PlanView, type ProjectPackage } from '../api/project'
import { errorMessage, errorText } from '../api/http'
import { formatTime } from '../utils'
import { canGlobal } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { tr } from '../i18n'
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'

const actionLabels: Record<string, string> = { add: tr('projectView.add'), update: tr('projectView.overwrite'), rename: tr('projectView.addWithRename'), skip: tr('projectView.skip'), delete: tr('projectView.delete') }
const actionTypes: Record<string, string> = { add: 'success', update: 'warning', rename: 'primary', skip: 'info', delete: 'danger' }
const sectionLabels: Record<string, string> = {
  areas: tr('projectView.area'), roles: tr('projectView.roles'), devices: tr('projectView.device'), tags: tr('projectView.tags'),
  calcJobs: tr('projectView.calculationJobs'), alarmRules: tr('projectView.alarmRules'), reportTemplates: tr('projectView.reportTemplates'), objectTemplates: tr('projectView.objectTemplates'),
  hmiLibrary: tr('projectView.section.hmiLibrary'), hmiLayouts: tr('projectView.section.hmiLayouts'), kioskPlaylists: tr('projectView.section.kioskPlaylists'), screens: tr('projectView.screen'),
  controlPoints: tr('projectView.controlPolicies'), controlSequences: tr('projectView.sequences'), recipeTemplates: tr('projectView.recipes'),
  productionLines: tr('projectView.section.productionLines'), productionProducts: tr('projectView.section.productionProducts'),
  productionShifts: tr('projectView.section.productionShifts'), downtimeReasons: tr('projectView.section.downtimeReasons'),
  annunciatorPanels: tr('projectView.section.annunciatorPanels')
}

// 差异/计划表：按条目展示动作与字段级变化；导入时冲突条目可单独选择处理方式。
const PlanTable = defineComponent({
  props: { plan: { type: Object as PropType<PlanView>, required: true }, resolutions: { type: Object as PropType<Record<string, ConflictResolution>>, default: null } },
  emits: ['resolve'],
  setup(props, { emit }) {
    return () => {
      const p = props.plan
      const counts = Object.entries(p.counts).map(([k, v]) => tr('projectView.text3', [actionLabels[k] ?? tr('projectView.unchanged'), v])).join(' · ')
      const alerts = [
        ...p.forbidden.map(x => h(ElAlert, { type: 'error', title: tr('projectView.insufficientPermission') + x, closable: false, 'data-test': 'plan-forbidden' })),
        ...p.errors.map(x => h(ElAlert, { type: 'error', title: x, closable: false, 'data-test': 'plan-error' })),
        ...p.warnings.map(x => h(ElAlert, { type: 'warning', title: x, closable: false }))
      ]
      const conflict = (row: PlanEntry) => props.resolutions && (row.action === 'update' || row.action === 'skip' || (row.action === 'rename' && row.key !== row.finalKey && row.section !== 'tags'))
      return h('div', { class: 'plan', 'data-test': 'plan-table' }, [
        h('p', { class: 'tiny' }, tr('projectView.text2', [counts || tr('projectView.noDifferences'), p.hidden ? tr('projectView.moreOutsideYourPermissions', [p.hidden]) : ''])),
        ...alerts,
        h(ElTable, { data: p.entries, size: 'small', maxHeight: 420, rowKey: ((r: PlanEntry) => `${r.section}:${r.key}:${r.action}`) as never, emptyText: tr('projectView.noDifferences') }, () => [
          h(ElTableColumn, { type: 'expand' }, { default: ({ row }: { row: PlanEntry }) => h('table', { class: 'changes' }, row.changes.map(c => h('tr', [h('td', { class: 'mono' }, c.field), h('td', { class: 'old' }, c.old ?? '—'), h('td', { class: 'new' }, c.new ?? '—')]))) }),
          h(ElTableColumn, { label: tr('projectView.category'), width: 100 }, { default: ({ row }: { row: PlanEntry }) => sectionLabels[row.section] ?? row.section }),
          h(ElTableColumn, { label: tr('projectView.object'), minWidth: 220 }, { default: ({ row }: { row: PlanEntry }) => row.finalKey !== row.key ? `${row.key} → ${row.finalKey}` : row.key }),
          h(ElTableColumn, { label: tr('projectView.action'), width: 100 }, { default: ({ row }: { row: PlanEntry }) => h(ElTag, { size: 'small', type: actionTypes[row.action] as never }, () => actionLabels[row.action] ?? row.action) }),
          h(ElTableColumn, { label: tr('projectView.area'), width: 120 }, { default: ({ row }: { row: PlanEntry }) => row.areas.join('、') || tr('projectView.global') }),
          h(ElTableColumn, { label: tr('projectView.changedFields'), minWidth: 200 }, { default: ({ row }: { row: PlanEntry }) => h('span', { class: 'tiny muted' }, row.changes.map(c => c.field).slice(0, 6).join('、')) }),
          props.resolutions ? h(ElTableColumn, { label: tr('projectView.conflictHandling'), width: 130 }, { default: ({ row }: { row: PlanEntry }) => conflict(row)
            ? h(ElSelect, { size: 'small', modelValue: props.resolutions[`${row.section}:${row.key}`] ?? '', placeholder: tr('projectView.default'), clearable: true, 'onUpdate:modelValue': (v: string) => emit('resolve', `${row.section}:${row.key}`, v) },
              () => [h(ElOption, { value: 'Overwrite', label: tr('projectView.overwrite') }), h(ElOption, { value: 'Skip', label: tr('projectView.skip') }), h(ElOption, { value: 'Rename', label: tr('projectView.importWithRename') })])
            : '' }) : null
        ])
      ])
    }
  }
})

const auth = useAuthStore()
const globalConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const kindLabels: Record<string, string> = { manual: tr('projectView.manual'), import: tr('projectView.importPublish'), 'pre-import': tr('projectView.beforeImport'), rollback: tr('projectView.afterRollback'), 'pre-rollback': tr('projectView.beforeRollback'), 'screen-publish': tr('projectView.screenPublishing') }
const tab = ref('versions'), versions = ref<ConfigVersion[]>([]), note = ref(''), busy = ref(false), loading = ref(true), readError = ref('')
const compareFrom = ref(''), compareTo = ref('current'), diff = ref<PlanView | null>(null), diffTitle = ref(''), compareError = ref('')
const rollbackDialog = ref(false), rollbackTarget = ref<ConfigVersion | null>(null), rollbackPlan = ref<PlanView | null>(null), rollbackError = ref('')
const fileInput = ref<HTMLInputElement | null>(null), fileName = ref(''), pkg = ref<ProjectPackage | null>(null)
const resolution = ref<ConflictResolution>('Skip'), resolutions = ref<Record<string, ConflictResolution>>({}), importPlan = ref<PlanView | null>(null), importError = ref(''), actionError = ref('')
const canApply = computed(() => !!importPlan.value?.baseSha && importPlan.value.errors.length === 0 && importPlan.value.forbidden.length === 0 && importPlan.value.entries.some(x => x.action !== 'skip'))
const summaryText = (s: Record<string, number>) => Object.entries(s).filter(([, v]) => v > 0).map(([k, v]) => `${sectionLabels[k] ?? k} ${v}`).join(' · ')

async function refresh(): Promise<void> {
  loading.value = true
  try { versions.value = await projectApi.versions(); readError.value = ''; if (!compareFrom.value && versions.value[0]) compareFrom.value = String(versions.value[0].id) }
  catch (e) { readError.value = errorMessage(e, tr('projectView.failedReadVersion')) }
  finally { loading.value = false }
}
function save(blob: Blob, name: string): void { const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = name; a.click(); URL.revokeObjectURL(a.href) }
async function exportProject(): Promise<void> {
  actionError.value = ''
  try { save(await projectApi.exportPackage(), `scada-project-${new Date().toISOString().slice(0, 19).replace(/[:T]/g, '')}.json`) } catch (e) { actionError.value = await errorText(e, tr('projectView.exportFailed')) }
}
async function downloadVersion(v: ConfigVersion): Promise<void> {
  actionError.value = ''
  try { save(await projectApi.downloadVersion(v.id), `scada-version-${v.id}.json`) } catch (e) { actionError.value = await errorText(e, tr('projectView.downloadFailed')) }
}
async function snapshot(): Promise<void> {
  if (!note.value.trim()) { actionError.value = tr('projectView.enterSnapshotNote'); return }
  busy.value = true
  actionError.value = ''
  try { const v = await projectApi.snapshot(note.value.trim()); note.value = ''; ElMessage.success(tr('projectView.snapshotCreated', [v.id])); await refresh() }
  catch (e) { actionError.value = errorMessage(e, tr('projectView.snapshotCreationFailed')) } finally { busy.value = false }
}
let compareSeq = 0
async function compare(): Promise<void> {
  const seq = ++compareSeq
  compareError.value = ''
  try {
    const plan = await projectApi.diff(compareFrom.value, compareTo.value)
    if (seq !== compareSeq) return
    diff.value = plan
    diffTitle.value = tr('projectView.text', [compareFrom.value, compareTo.value === 'current' ? tr('projectView.currentConfiguration') : '#' + compareTo.value])
    compareError.value = ''
  } catch (e) { if (seq !== compareSeq) return; compareError.value = errorMessage(e, tr('projectView.compareFailed')); diff.value = null }
}
let rollbackSeq = 0
async function previewRollback(v: ConfigVersion): Promise<void> {
  const seq = ++rollbackSeq
  rollbackTarget.value = v; rollbackPlan.value = null; rollbackError.value = ''; rollbackDialog.value = true
  try {
    const plan = await projectApi.rollbackPreview(v.id)
    if (seq !== rollbackSeq) return
    rollbackPlan.value = plan; rollbackError.value = ''
  } catch (e) { if (seq !== rollbackSeq) return; rollbackError.value = errorMessage(e, tr('projectView.impactPreviewFailed')) }
}
async function rollback(): Promise<void> {
  if (!rollbackTarget.value || !rollbackPlan.value?.baseSha) return
  const n = rollbackPlan.value.entries.length
  try { await ElMessageBox.confirm(tr('projectView.rollBackConfigItemsVersion', [n, rollbackTarget.value.id]), tr('projectView.confirmRollback'), { type: 'warning', confirmButtonText: tr('projectView.rollback') }) } catch { return }
  busy.value = true; rollbackError.value = ''
  try {
    const result = await projectApi.rollback(rollbackTarget.value.id, rollbackPlan.value.baseSha)
    ElMessage.success(tr('projectView.rolledBackVersionCreated', [result.versionId])); rollbackDialog.value = false; await refresh()
  } catch (e) {
    const message = errorMessage(e, tr('projectView.rollbackFailed'))
    await previewRollback(rollbackTarget.value)
    if (!rollbackError.value) rollbackError.value = message
  } finally { busy.value = false }
}
async function loadFile(event: Event): Promise<void> {
  const file = (event.target as HTMLInputElement).files?.[0]; if (!file) return
  try { pkg.value = JSON.parse(await file.text()); fileName.value = file.name; resolutions.value = {}; importError.value = ''; await previewImport() }
  catch { importError.value = tr('projectView.fileNotValidProjectPackage'); pkg.value = null; importPlan.value = null }
}
function resolveOne(key: string, value: string): void {
  if (value) resolutions.value[key] = value as ConflictResolution; else delete resolutions.value[key]
  void previewImport()
}
const resolutionLabel = (value: ConflictResolution): string =>
  ({ Skip: tr('projectView.skip'), Overwrite: tr('projectView.overwrite'), Rename: tr('projectView.importWithRename') })[value]
// 发布必须提交与屏幕上这份计划相同的冲突策略：只采纳最后一次预览，并记下它用的策略
let previewSeq = 0
let plannedWith: { resolution: ConflictResolution; resolutions: Record<string, ConflictResolution> } | null = null
async function previewImport(): Promise<void> {
  if (!pkg.value) return
  const seq = ++previewSeq
  const request = { resolution: resolution.value, resolutions: { ...resolutions.value } }
  busy.value = true; importError.value = ''
  try {
    const plan = await projectApi.importPreview(pkg.value, request.resolution, request.resolutions)
    if (seq !== previewSeq) return
    importPlan.value = plan; plannedWith = request; importError.value = ''
  } catch (e) {
    if (seq !== previewSeq) return
    importError.value = errorMessage(e, tr('projectView.previewFailed')); importPlan.value = null; plannedWith = null
  } finally { if (seq === previewSeq) busy.value = false }
}
async function applyImport(): Promise<void> {
  if (!pkg.value || !importPlan.value?.baseSha || !plannedWith) return
  const planned = plannedWith
  const counts = { add: 0, update: 0, rename: 0, delete: 0 }
  for (const entry of importPlan.value.entries) if (entry.action in counts) counts[entry.action as keyof typeof counts]++
  const n = counts.add + counts.update + counts.rename + counts.delete
  const detail = tr('designReview.importPlanDetail', [resolutionLabel(planned.resolution), counts.add, counts.update, counts.rename, counts.delete])
  try { await ElMessageBox.confirm(`${tr('projectView.publishImportedChangesIfAny', [n])}${detail}`, tr('projectView.confirmPublish'), { type: 'warning', confirmButtonText: tr('projectView.publish') }) } catch { return }
  busy.value = true; importError.value = ''
  try {
    const result = await projectApi.importApply(pkg.value, planned.resolution, planned.resolutions, importPlan.value.baseSha)
    ElMessage.success(tr('projectView.publishedVersionCreated', [result.versionId])); importPlan.value = null; pkg.value = null; if (fileInput.value) fileInput.value.value = ''; await refresh()
  } catch (e) {
    const message = errorMessage(e, tr('projectView.importFailedEverythingWasRolled'))
    await previewImport()
    if (!importError.value) importError.value = message
  } finally { busy.value = false }
}
onMounted(refresh)
</script>
<style scoped>
:deep(.changes) { font-size: 12px; border-collapse: collapse; margin: 4px 24px; }
:deep(.changes td) { padding: 2px 8px; border-bottom: 1px solid var(--el-border-color-lighter); vertical-align: top; word-break: break-all; }
:deep(.changes .old) { color: var(--el-color-danger); }
:deep(.changes .new) { color: var(--el-color-success); }
:deep(.mono) { font-family: ui-monospace, Consolas, monospace; }
h4 { margin: 16px 0 6px; }
</style>
