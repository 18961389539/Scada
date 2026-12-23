<template>
  <div class="page page--fill" v-loading="loading">
    <div class="panel generation-panel">
      <div class="toolbar">
        <div class="toolbar-copy">
          <h3>{{ $t('projectGeneration.title') }}</h3>
          <p class="page-desc">{{ $t('projectGeneration.subtitle') }}</p>
        </div>
        <div class="toolbar-actions">
          <el-button :icon="Refresh" :disabled="previewing || applying" @click="loadAll">{{ $t('projectGeneration.refresh') }}</el-button>
          <el-button :icon="Files" @click="showTemplates = !showTemplates">
            {{ showTemplates ? $t('projectGeneration.templatesHide') : $t('projectGeneration.templatesShow') }}
          </el-button>
        </div>
      </div>

      <el-alert v-if="error" :title="error" type="error" show-icon :closable="false" class="block-gap" />

      <el-card v-if="showTemplates" shadow="never" class="block-card">
        <template #header>
          <strong>{{ $t('projectGeneration.templatesTitle') }}</strong>
        </template>
        <el-table :data="templates" size="small" data-test="generation-templates">
          <el-table-column prop="label" :label="$t('projectGeneration.templateKind')" width="140" />
          <el-table-column prop="fileName" :label="$t('projectGeneration.templateFile')" width="160" />
          <el-table-column :label="$t('projectGeneration.templateHeaders')" min-width="320">
            <template #default="{ row }">{{ row.headers.join(' / ') }}</template>
          </el-table-column>
          <el-table-column :label="$t('projectGeneration.templateSample')" min-width="240">
            <template #default="{ row }">{{ row.sampleRow.join(' / ') }}</template>
          </el-table-column>
          <el-table-column prop="hint" :label="$t('projectGeneration.templateHint')" min-width="260" show-overflow-tooltip />
        </el-table>
      </el-card>

      <el-card shadow="never" class="block-card">
        <div class="section-head">
          <strong>{{ $t('projectGeneration.uploadTitle') }}</strong>
          <span class="muted">{{ $t('projectGeneration.uploadHint') }}</span>
        </div>
        <el-upload
          drag
          multiple
          :auto-upload="false"
          :show-file-list="false"
          :on-change="onFileChange"
          accept=".xlsx,.xlsm,.csv,.tsv,.txt,.json,.xml"
          data-test="generation-upload"
        >
          <el-icon class="upload-icon"><UploadFilled /></el-icon>
          <div class="el-upload__text">{{ $t('projectGeneration.uploadDrop') }}</div>
          <template #tip>
            <div class="el-upload__tip">{{ $t('projectGeneration.uploadTip') }}</div>
          </template>
        </el-upload>

        <div v-if="fileItems.length" class="file-list" data-test="generation-files">
          <div v-for="item in fileItems" :key="item.uid" class="file-row">
            <span class="file-name" :title="item.name">{{ item.name }}</span>
            <el-select v-model="item.kind" size="small" class="file-kind">
              <el-option value="auto" :label="$t('projectGeneration.kindAuto')" />
              <el-option v-for="template in templates" :key="template.kind" :value="template.kind" :label="template.label" />
            </el-select>
            <el-button link type="danger" size="small" :disabled="previewing || applying" @click="removeFile(item.uid)">
              {{ $t('projectGeneration.remove') }}
            </el-button>
          </div>
        </div>
        <p v-else class="muted empty-files">{{ $t('projectGeneration.emptyFiles') }}</p>

        <div class="option-row">
          <span class="option-label">{{ $t('projectGeneration.strategy') }}</span>
          <el-radio-group v-model="strategy" size="small" data-test="generation-strategy">
            <el-radio-button value="skip">{{ $t('projectGeneration.strategySkip') }}</el-radio-button>
            <el-radio-button value="overwrite">{{ $t('projectGeneration.strategyOverwrite') }}</el-radio-button>
            <el-radio-button value="rename">{{ $t('projectGeneration.strategyRename') }}</el-radio-button>
          </el-radio-group>
          <el-input v-model="note" maxlength="200" class="note-input" :placeholder="$t('projectGeneration.notePlaceholder')" />
          <el-button
            type="primary"
            :icon="View"
            :loading="previewing"
            :disabled="!fileItems.length || applying"
            data-test="generation-preview"
            @click="runPreview"
          >
            {{ previewing ? $t('projectGeneration.previewing') : $t('projectGeneration.preview') }}
          </el-button>
        </div>
      </el-card>

      <el-card v-if="preview" shadow="never" class="block-card" data-test="generation-preview-result">
        <template #header>
          <div class="section-head header-actions">
            <strong>{{ $t('projectGeneration.previewTitle') }}</strong>
            <el-tag :type="preview.canApply ? 'success' : 'danger'" size="small" effect="light">
              {{ preview.canApply ? $t('projectGeneration.canApply') : $t('projectGeneration.cannotApply') }}
            </el-tag>
            <span class="muted">{{ $t('projectGeneration.actionsSummary', [preview.actions.add, preview.actions.update, preview.actions.rename, preview.actions.skip]) }}</span>
            <span class="spacer" />
            <el-button
              type="primary"
              :loading="applying"
              :disabled="!preview.canApply || applying || !preview.actions || preview.actions.add + preview.actions.update + preview.actions.rename === 0"
              data-test="generation-apply"
              @click="applyPreview"
            >
              {{ applying ? $t('projectGeneration.applying') : $t('projectGeneration.apply') }}
            </el-button>
          </div>
        </template>

        <div class="planned-grid">
          <div v-for="metric in plannedMetrics" :key="metric.key" class="planned-item">
            <span class="planned-value">{{ metric.value }}</span>
            <span class="planned-label">{{ metric.label }}</span>
          </div>
        </div>

        <el-alert
          v-if="errorConflicts.length"
          :title="$t('projectGeneration.errorConflicts', [errorConflicts.length])"
          type="error"
          show-icon
          :closable="false"
          class="block-gap"
        />
        <div v-if="errorConflicts.length" class="conflict-list" data-test="generation-errors">
          <div v-for="(item, index) in errorConflicts" :key="`e-${index}`" class="conflict-row">
            <el-tag type="danger" size="small" effect="plain">{{ item.code }}</el-tag>
            <strong>{{ item.target }}</strong>
            <span>{{ item.message }}</span>
            <span v-if="item.fileName" class="muted">{{ item.fileName }}{{ item.row ? ` #${item.row}` : '' }}</span>
          </div>
        </div>
        <el-alert
          v-if="warningConflicts.length"
          :title="$t('projectGeneration.warningConflicts', [warningConflicts.length])"
          type="warning"
          show-icon
          :closable="false"
          class="block-gap"
        />
        <div v-if="warningConflicts.length" class="conflict-list" data-test="generation-warnings">
          <div v-for="(item, index) in warningConflicts" :key="`w-${index}`" class="conflict-row">
            <el-tag type="warning" size="small" effect="plain">{{ item.code }}</el-tag>
            <strong>{{ item.target }}</strong>
            <span>{{ item.message }}</span>
            <span v-if="item.fileName" class="muted">{{ item.fileName }}{{ item.row ? ` #${item.row}` : '' }}</span>
          </div>
        </div>

        <div class="section-head">
          <strong>{{ $t('projectGeneration.sourcesTitle') }}</strong>
        </div>
        <el-table :data="preview.sources" size="small" data-test="generation-sources">
          <el-table-column prop="fileName" :label="$t('projectGeneration.sourceFile')" min-width="180" show-overflow-tooltip />
          <el-table-column prop="label" :label="$t('projectGeneration.sourceKind')" width="140" />
          <el-table-column prop="rows" :label="$t('projectGeneration.sourceRows')" width="90" />
          <el-table-column prop="accepted" :label="$t('projectGeneration.sourceAccepted')" width="100" />
          <el-table-column prop="warnings" :label="$t('projectGeneration.sourceWarnings')" width="90" />
          <el-table-column prop="errors" :label="$t('projectGeneration.sourceErrors')" width="90" />
        </el-table>

        <div class="section-head">
          <strong>{{ $t('projectGeneration.sectionsTitle') }}</strong>
          <span v-if="preview.truncated" class="muted">{{ $t('projectGeneration.truncated') }}</span>
        </div>
        <el-tabs v-if="visibleSections.length" v-model="activeSection" data-test="generation-sections">
          <el-tab-pane v-for="section in visibleSections" :key="section.section" :name="section.section">
            <template #label>
              <span>{{ section.label }}</span>
              <el-tag v-if="sectionEntries(section).length" size="small" type="info" effect="plain" class="tab-count">
                {{ sectionEntries(section).length }}
              </el-tag>
            </template>
            <p class="section-counts muted">
              {{ $t('projectGeneration.sectionCounts', [section.add, section.update, section.rename, section.skip, section.unchanged]) }}
            </p>
            <el-table v-if="section.entries.length" :data="section.entries" size="small" max-height="420">
              <el-table-column prop="key" :label="$t('projectGeneration.columnKey')" min-width="220" show-overflow-tooltip />
              <el-table-column :label="$t('projectGeneration.columnAction')" width="100">
                <template #default="{ row }">
                  <el-tag :type="actionTagType(row.action)" size="small" effect="light">{{ actionLabel(row.action) }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('projectGeneration.columnChanges')" min-width="360">
                <template #default="{ row }">
                  <div v-for="(change, index) in row.changes" :key="index" class="change-line">
                    <span class="change-field">{{ change.field }}</span>
                    <span v-if="change.old" class="change-old">{{ change.old }}</span>
                    <span v-if="change.old && change.new" class="change-arrow">→</span>
                    <span class="change-new">{{ change.new }}</span>
                  </div>
                  <span v-if="!row.changes.length" class="muted">—</span>
                </template>
              </el-table-column>
              <el-table-column prop="note" :label="$t('projectGeneration.columnNote')" min-width="200" show-overflow-tooltip />
            </el-table>
            <p v-if="!section.entries.length" class="muted">{{ $t('projectGeneration.noEntries') }}</p>
            <el-alert v-if="section.truncated" :title="$t('projectGeneration.truncated')" type="info" :closable="false" show-icon />
          </el-tab-pane>
        </el-tabs>
        <p v-else class="muted">{{ $t('projectGeneration.noChanges') }}</p>
      </el-card>

      <el-alert
        v-if="lastApplied"
        type="success"
        show-icon
        :closable="false"
        class="block-gap"
        :title="$t('projectGeneration.applySuccess', [lastApplied.id, lastApplied.versionBeforeId ?? '-', lastApplied.versionAfterId ?? '-'])"
      />

      <el-card shadow="never" class="block-card">
        <template #header>
          <div class="section-head">
            <strong>{{ $t('projectGeneration.batchesTitle') }}</strong>
            <span class="muted">{{ $t('projectGeneration.batchesHint') }}</span>
          </div>
        </template>
        <el-table :data="batches" size="small" :empty-text="$t('projectGeneration.noBatches')" data-test="generation-batches">
          <el-table-column prop="id" :label="$t('projectGeneration.batchId')" min-width="210" show-overflow-tooltip />
          <el-table-column :label="$t('projectGeneration.columnTime')" width="160">
            <template #default="{ row }">{{ formatTime(row.createdTs) }}</template>
          </el-table-column>
          <el-table-column prop="createdBy" :label="$t('projectGeneration.createdBy')" width="100" />
          <el-table-column prop="note" :label="$t('projectGeneration.note')" min-width="170" show-overflow-tooltip />
          <el-table-column :label="$t('projectGeneration.columnPlanned')" min-width="180">
            <template #default="{ row }">{{ plannedSummary(row.planned) }}</template>
          </el-table-column>
          <el-table-column :label="$t('projectGeneration.columnVersions')" width="130">
            <template #default="{ row }">{{ versionSummary(row) }}</template>
          </el-table-column>
          <el-table-column :label="$t('projectGeneration.columnRuntime')" width="110">
            <template #default="{ row }">
              <el-tag :type="row.runtimeReloaded ? 'success' : 'warning'" size="small" effect="light">
                {{ row.runtimeReloaded ? $t('projectGeneration.runtimeOk') : $t('projectGeneration.runtimeFailed') }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('projectGeneration.columnRollback')" min-width="180">
            <template #default="{ row }">
              <el-tag v-if="row.rolledBackTs" type="info" size="small" effect="plain">
                {{ $t('projectGeneration.rolledBack', [formatTime(row.rolledBackTs), row.rolledBackBy || '-']) }}
              </el-tag>
              <span v-else class="muted">{{ $t('projectGeneration.notRolledBack') }}</span>
            </template>
          </el-table-column>
          <el-table-column width="110">
            <template #default="{ row }">
              <el-button
                link
                type="danger"
                size="small"
                :loading="rollingBackId === row.id"
                :disabled="!!row.rolledBackTs || !!rollingBackId || applying"
                @click="rollbackBatch(row)"
              >
                {{ $t('projectGeneration.rollback') }}
              </el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-card>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage, ElMessageBox, type UploadFile } from 'element-plus'
import { Files, Refresh, UploadFilled, View } from '@element-plus/icons-vue'
import {
  projectGenerationApi,
  type GenBatch,
  type GenCounts,
  type GenPreview,
  type GenSectionDiff,
  type GenTemplate
} from '../api/projectGeneration'
import { errorMessage } from '../api/http'
import { formatTime } from '../utils'
import { tr } from '../i18n'

interface UploadItem {
  uid: number
  name: string
  kind: string
  file: File
}

const templates = ref<GenTemplate[]>([])
const fileItems = ref<UploadItem[]>([])
const strategy = ref('skip')
const note = ref('')
const preview = ref<GenPreview | null>(null)
const batches = ref<GenBatch[]>([])
const loading = ref(false)
const previewing = ref(false)
const applying = ref(false)
const rollingBackId = ref('')
const error = ref('')
const showTemplates = ref(false)
const activeSection = ref('')
const lastApplied = ref<GenBatch | null>(null)
let nextUid = 1

const plannedMetrics = computed(() => {
  const current = preview.value
  if (!current) return []
  return [
    { key: 'devices', label: tr('projectGeneration.plannedDevices'), value: current.planned.devices },
    { key: 'assets', label: tr('projectGeneration.plannedAssets'), value: current.planned.assets },
    { key: 'tags', label: tr('projectGeneration.plannedTags'), value: current.planned.tags },
    { key: 'alarmRules', label: tr('projectGeneration.plannedAlarms'), value: current.planned.alarmRules },
    { key: 'screens', label: tr('projectGeneration.plannedScreens'), value: current.planned.screens },
    { key: 'maintenancePlans', label: tr('projectGeneration.plannedPlans'), value: current.planned.maintenancePlans },
    { key: 'testCases', label: tr('projectGeneration.plannedTests'), value: current.planned.testCases }
  ]
})

const errorConflicts = computed(() => (preview.value?.conflicts ?? []).filter(item => item.severity === 'error'))
const warningConflicts = computed(() => (preview.value?.conflicts ?? []).filter(item => item.severity !== 'error'))
const visibleSections = computed(() => (preview.value?.sections ?? []).filter(section => section.total > 0))

function actionLabel(action: string): string {
  const map: Record<string, string> = {
    add: 'projectGeneration.actionAdd',
    update: 'projectGeneration.actionUpdate',
    rename: 'projectGeneration.actionRename',
    skip: 'projectGeneration.actionSkip',
    unchanged: 'projectGeneration.actionUnchanged'
  }
  return tr(map[action] ?? action)
}

function actionTagType(action: string): 'success' | 'warning' | 'primary' | 'info' | 'danger' {
  if (action === 'add') return 'success'
  if (action === 'update') return 'warning'
  if (action === 'rename') return 'primary'
  if (action === 'skip') return 'info'
  return 'info'
}

function sectionEntries(section: GenSectionDiff) {
  return section.entries ?? []
}

function plannedSummary(planned: GenCounts): string {
  return tr('projectGeneration.plannedSummary', [
    planned.devices,
    planned.tags,
    planned.alarmRules,
    planned.screens,
    planned.maintenancePlans,
    planned.testCases
  ])
}

function versionSummary(row: GenBatch): string {
  if (!row.versionBeforeId && !row.versionAfterId) return '-'
  return `#${row.versionBeforeId ?? '-'} → #${row.versionAfterId ?? '-'}`
}

function onFileChange(uploadFile: UploadFile): void {
  const raw = uploadFile.raw
  if (!raw) return
  if (fileItems.value.length >= 20) {
    error.value = tr('projectGeneration.tooManyFiles')
    return
  }
  if (fileItems.value.some(item => item.name === raw.name && item.file.size === raw.size)) return
  fileItems.value.push({ uid: nextUid++, name: raw.name, kind: 'auto', file: raw })
  error.value = ''
}

function removeFile(uid: number): void {
  fileItems.value = fileItems.value.filter(item => item.uid !== uid)
}

async function loadTemplates(): Promise<void> {
  try {
    templates.value = await projectGenerationApi.templates()
  } catch (e) {
    error.value = errorMessage(e, tr('projectGeneration.loadFailed'))
  }
}

async function loadBatches(): Promise<void> {
  try {
    batches.value = await projectGenerationApi.batches(30)
  } catch (e) {
    error.value = errorMessage(e, tr('projectGeneration.loadFailed'))
  }
}

async function loadAll(): Promise<void> {
  loading.value = true
  error.value = ''
  try {
    await Promise.all([loadTemplates(), loadBatches()])
  } finally {
    loading.value = false
  }
}

async function runPreview(): Promise<void> {
  if (!fileItems.value.length) {
    error.value = tr('projectGeneration.emptyFiles')
    return
  }
  previewing.value = true
  error.value = ''
  lastApplied.value = null
  try {
    const result = await projectGenerationApi.preview(
      fileItems.value.map(item => item.file),
      fileItems.value.map(item => item.kind),
      strategy.value,
      note.value
    )
    preview.value = result
    const firstWithEntries = result.sections.find(section => section.entries.length > 0)
    activeSection.value = firstWithEntries?.section ?? result.sections[0]?.section ?? ''
  } catch (e) {
    error.value = errorMessage(e, tr('projectGeneration.previewFailed'))
  } finally {
    previewing.value = false
  }
}

async function applyPreview(): Promise<void> {
  const current = preview.value
  if (!current) return
  try {
    await ElMessageBox.confirm(
      tr('projectGeneration.applyConfirm', [current.actions.add + current.actions.update + current.actions.rename]),
      tr('projectGeneration.applyConfirmTitle'),
      {
        type: 'warning',
        confirmButtonText: tr('projectGeneration.apply'),
        cancelButtonText: tr('projectGeneration.cancel')
      }
    )
  } catch {
    return
  }
  applying.value = true
  error.value = ''
  try {
    const result = await projectGenerationApi.apply(current.token, note.value)
    lastApplied.value = result.batch
    preview.value = null
    ElMessage.success(tr('projectGeneration.applySuccessShort'))
    await loadBatches()
  } catch (e) {
    error.value = errorMessage(e, tr('projectGeneration.applyFailed'))
  } finally {
    applying.value = false
  }
}

async function rollbackBatch(row: GenBatch): Promise<void> {
  try {
    await ElMessageBox.confirm(
      tr('projectGeneration.rollbackConfirm', [row.id]),
      tr('projectGeneration.rollbackConfirmTitle'),
      {
        type: 'warning',
        confirmButtonText: tr('projectGeneration.rollback'),
        cancelButtonText: tr('projectGeneration.cancel')
      }
    )
  } catch {
    return
  }
  rollingBackId.value = row.id
  error.value = ''
  try {
    await projectGenerationApi.rollback(row.id, note.value)
    ElMessage.success(tr('projectGeneration.rollbackSuccess'))
    await loadBatches()
  } catch (e) {
    error.value = errorMessage(e, tr('projectGeneration.rollbackFailed'))
  } finally {
    rollingBackId.value = ''
  }
}

onMounted(async () => {
  await loadAll()
})
</script>

<style scoped>
.generation-panel {
  display: flex;
  flex-direction: column;
}

.toolbar {
  align-items: flex-start;
}

.toolbar-copy h3 {
  margin: 0 0 var(--scada-space-1);
}

.toolbar-actions {
  display: flex;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
}

.block-gap {
  margin-bottom: var(--scada-space-3);
}

.block-card {
  margin-top: var(--scada-space-3);
}

.section-head {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
}

.section-head .muted {
  font-size: 12px;
}

.header-actions {
  width: 100%;
}

.spacer {
  flex: 1;
}

.upload-icon {
  font-size: 36px;
}

.upload-tip {
  margin-top: var(--scada-space-1);
}

.empty-files {
  margin: var(--scada-space-2) 0 0;
}

.file-list {
  margin-top: var(--scada-space-2);
  display: flex;
  flex-direction: column;
  gap: var(--scada-space-1);
}

.file-row {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  padding: var(--scada-space-1) var(--scada-space-2);
  border: 1px solid var(--el-border-color-lighter);
  border-radius: var(--el-border-radius-base);
}

.file-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.file-kind {
  width: 170px;
}

.option-row {
  margin-top: var(--scada-space-3);
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
}

.option-label {
  font-size: 13px;
  color: var(--el-text-color-secondary);
}

.note-input {
  flex: 1;
  min-width: 200px;
  max-width: 360px;
}

.planned-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(120px, 1fr));
  gap: var(--scada-space-2);
  margin-bottom: var(--scada-space-3);
}

.planned-item {
  display: flex;
  flex-direction: column;
  align-items: center;
  padding: var(--scada-space-2);
  border: 1px solid var(--el-border-color-lighter);
  border-radius: var(--el-border-radius-base);
}

.planned-value {
  font-size: 20px;
  font-weight: 600;
  color: var(--el-color-primary);
}

.planned-label {
  font-size: 12px;
  color: var(--el-text-color-secondary);
}

.conflict-list {
  margin-bottom: var(--scada-space-3);
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.conflict-row {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
  font-size: 13px;
}

.tab-count {
  margin-left: 4px;
}

.section-counts {
  margin: 0 0 var(--scada-space-2);
  font-size: 12px;
}

.change-line {
  display: flex;
  gap: 6px;
  font-size: 12px;
  line-height: 1.6;
  flex-wrap: wrap;
}

.change-field {
  color: var(--el-text-color-secondary);
}

.change-old {
  color: var(--el-color-danger);
  text-decoration: line-through;
}

.change-new {
  color: var(--el-color-success);
}

.change-arrow {
  color: var(--el-text-color-placeholder);
}
</style>
