<template>
  <div class="page industry-templates" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <div>
          <h2 class="page-title">{{ $t('industryTemplates.title') }}</h2>
          <span class="hint">{{ $t('industryTemplates.intro') }}</span>
        </div>
        <span class="spacer" />
        <el-button @click="load">{{ $t('industryTemplates.refresh') }}</el-button>
        <el-button type="primary" data-test="industry-pack-import" @click="fileInput?.click()">{{ $t('industryTemplates.importPack') }}</el-button>
        <input ref="fileInput" type="file" class="hidden-file" accept=".scadapack,.json,application/json" @change="openFile" />
      </div>

      <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="industry-pack-error" />

      <el-tabs v-model="tab">
        <el-tab-pane :label="$t('industryTemplates.tabTemplates')" name="templates">
          <div class="template-cards" data-test="industry-template-cards">
            <article v-for="t in templates" :key="t.packId" class="template-card" :data-test="`industry-template-${t.packId}`">
              <div class="card-top">
                <span class="template-icon">🏭</span>
                <el-tag :type="t.installed ? 'success' : 'info'" size="small">
                  {{ t.installed ? $t('industryTemplates.installedBadge', [t.installedVersion || t.version]) : $t('industryTemplates.notInstalled') }}
                </el-tag>
              </div>
              <h3>{{ t.name }}</h3>
              <p class="muted">{{ t.industry }} · v{{ t.version }}</p>
              <p class="desc">{{ t.description }}</p>
              <p class="muted tiny">{{ sectionSummary(t.sections) }}</p>
              <div class="toolbar card-actions">
                <el-button type="primary" data-test="industry-template-use" @click="openTemplate(t)">{{ $t('industryTemplates.useTemplate') }}</el-button>
              </div>
            </article>
          </div>
          <el-empty v-if="!templates.length && !loading" :description="$t('industryTemplates.noTemplates')" :image-size="80" />
        </el-tab-pane>

        <el-tab-pane :label="$t('industryTemplates.tabInstalled')" name="installed">
          <p class="hint">{{ $t('industryTemplates.installedHint') }}</p>
          <el-table :data="installed" row-key="packId" data-test="industry-installed-table">
            <el-table-column prop="name" :label="$t('industryTemplates.colName')" min-width="160" show-overflow-tooltip />
            <el-table-column prop="packId" :label="$t('industryTemplates.colPackId')" min-width="150" show-overflow-tooltip />
            <el-table-column prop="version" :label="$t('industryTemplates.colVersion')" width="90" />
            <el-table-column prop="source" :label="$t('industryTemplates.colSource')" min-width="200" show-overflow-tooltip />
            <el-table-column :label="$t('industryTemplates.colInstalledAt')" width="170">
              <template #default="{ row }">{{ formatTime(row.installedTs) }}</template>
            </el-table-column>
            <el-table-column :label="$t('industryTemplates.colActions')" width="110">
              <template #default="{ row }">
                <el-button link type="primary" data-test="industry-pack-export" @click="exportPack(row)">{{ $t('industryTemplates.export') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
          <el-empty v-if="!installed.length && !loading" :description="$t('industryTemplates.installedEmpty')" :image-size="80" />
        </el-tab-pane>
      </el-tabs>
    </div>

    <el-dialog v-model="dialogVisible" :title="dialogTitle" width="860px" :close-on-click-modal="false" @closed="resetDialog">
      <div v-if="dialogMode === 'file' && manifest" class="dialog-section">
        <el-descriptions :column="2" border size="small">
          <el-descriptions-item :label="$t('industryTemplates.colName')">{{ manifest.name }}</el-descriptions-item>
          <el-descriptions-item :label="$t('industryTemplates.colPackId')">{{ manifest.packId }}</el-descriptions-item>
          <el-descriptions-item :label="$t('industryTemplates.colVersion')">{{ manifest.version }}</el-descriptions-item>
          <el-descriptions-item :label="$t('industryTemplates.colSource')">{{ manifest.source || '-' }}</el-descriptions-item>
        </el-descriptions>
      </div>
      <p v-if="dialogDescription" class="muted">{{ dialogDescription }}</p>
      <div v-if="preparing" class="validation-box" data-test="industry-pack-validating">
        <span class="muted">{{ $t('industryTemplates.validating') }}</span>
      </div>
      <div v-else-if="validationResult" class="validation-box" data-test="industry-pack-validation">
        <div class="validation-head">
          <el-tag :type="validationResult.valid ? 'success' : 'danger'" size="small">
            {{ validationResult.valid ? $t('industryTemplates.validationPassed') : $t('industryTemplates.validationFailed', [validationResult.errors.length]) }}
          </el-tag>
          <span class="muted tiny">{{ $t('industryTemplates.checksSummary', [passedCheckCount, validationResult.checks.length]) }}</span>
        </div>
        <ul v-if="validationResult.errors.length" class="error-list validation-errors" data-test="industry-pack-validation-errors">
          <li v-for="(item, i) in validationResult.errors" :key="i">{{ item }}</li>
        </ul>
        <ul v-if="validationResult.warnings.length" class="warning-list" data-test="industry-pack-validation-warnings">
          <li v-for="(item, i) in validationResult.warnings" :key="i">{{ item }}</li>
        </ul>
        <div class="check-grid" data-test="industry-pack-checks">
          <span v-for="check in validationResult.checks" :key="check.id" class="check-chip" :class="`check-${check.status}`" :title="checkSummary(check)">
            {{ checkTitle(check) }}
          </span>
        </div>
      </div>

      <div v-if="showCompatibility && compatibilityReport" class="compat-box" data-test="industry-pack-compatibility">
        <div class="validation-head">
          <el-tag :type="compatibilityReport.canInstall ? 'success' : 'danger'" size="small">
            {{ compatibilityReport.canInstall ? $t('industryTemplates.compatOk') : $t('industryTemplates.compatBlocked') }}
          </el-tag>
          <strong class="compat-title">{{ compatTitle(compatibilityReport) }}</strong>
        </div>
        <ul v-if="compatibilityReport.blockers.length" class="error-list" data-test="industry-pack-blockers">
          <li v-for="(item, i) in compatibilityReport.blockers" :key="i">{{ item }}</li>
        </ul>
        <ul v-if="compatibilityReport.warnings.length" class="warning-list">
          <li v-for="(item, i) in compatibilityReport.warnings" :key="i">{{ item }}</li>
        </ul>
        <div v-if="compatibilityReport.parameterChanges.length" class="diff-group" data-test="industry-pack-param-diff">
          <div class="diff-title">{{ $t('industryTemplates.paramChanges', [compatibilityReport.parameterChanges.length]) }}</div>
          <ul class="diff-list">
            <li v-for="change in compatibilityReport.parameterChanges" :key="change.key">
              <el-tag size="small" :type="changeTagType(change.change)">{{ changeLabel(change.change) }}</el-tag>
              <strong>{{ change.label }}</strong>
              <span class="mono">{{ change.key }}</span>
              <el-tag v-if="change.breaking" size="small" type="danger">{{ $t('industryTemplates.breakingChange') }}</el-tag>
              <div class="muted tiny">{{ change.before || '-' }} → {{ change.after || '-' }}</div>
            </li>
          </ul>
        </div>
        <div v-if="objectChangeTotal > 0" class="diff-group" data-test="industry-pack-object-diff">
          <div class="diff-title">{{ $t('industryTemplates.objectChanges', [objectChangeTotal]) }}</div>
          <ul class="diff-list">
            <li v-for="item in compatibilityReport.added" :key="`add-${item.section}-${item.key}`">
              <el-tag size="small" type="success">{{ $t('industryTemplates.diffAdded') }}</el-tag>
              {{ sectionLabel(item.section) }} · {{ item.key }}
              <span v-if="item.fields.length" class="muted tiny">{{ addedFieldsText(item) }}</span>
            </li>
            <li v-for="item in compatibilityReport.removed" :key="`remove-${item.section}-${item.key}`">
              <el-tag size="small" type="danger">{{ $t('industryTemplates.diffRemoved') }}</el-tag>
              {{ sectionLabel(item.section) }} · {{ item.key }}
            </li>
            <li v-for="item in compatibilityReport.changed" :key="`change-${item.section}-${item.key}`">
              <el-tag size="small" type="warning">{{ $t('industryTemplates.diffChanged') }}</el-tag>
              {{ sectionLabel(item.section) }} · {{ item.key }}
              <div class="muted tiny">{{ changedFieldsText(item) }}</div>
            </li>
          </ul>
        </div>
        <div v-if="compatibilityReport.dependencyChanges.length" class="diff-group" data-test="industry-pack-dependency-diff">
          <div class="diff-title">{{ $t('industryTemplates.dependencyChanges', [compatibilityReport.dependencyChanges.length]) }}</div>
          <ul class="diff-list">
            <li v-for="dep in compatibilityReport.dependencyChanges" :key="dep.packId">
              <el-tag size="small" :type="changeTagType(dep.change)">{{ changeLabel(dep.change) }}</el-tag>
              <strong>{{ dep.packId }}</strong>
              <span class="mono">{{ dep.before || '-' }} → {{ dep.after || '-' }}</span>
              <el-tag v-if="!dep.satisfied" size="small" type="danger">{{ $t('industryTemplates.depUnsatisfied', [dep.installedVersion || '-']) }}</el-tag>
            </li>
          </ul>
        </div>
      </div>
      <p class="hint">{{ $t('industryTemplates.paramHint') }}</p>

      <el-form label-width="140px" size="default" data-test="industry-pack-params">
        <el-form-item v-for="p in dialogParameters" :key="p.key" :label="paramLabel(p)">
          <el-input
            v-model="formValues[p.key]"
            :type="p.type === 'number' ? 'number' : 'text'"
            :maxlength="p.maxLength || undefined"
            :placeholder="p.default ?? ''"
          />
          <span v-if="p.description" class="muted tiny param-desc">{{ paramDescription(p) }}</span>
        </el-form-item>
      </el-form>

      <div v-if="previewResult" class="preview-results" data-test="industry-pack-preview-result">
        <el-alert v-if="previewResult.errors.length" type="error" :closable="false" :title="$t('industryTemplates.errorsFound', [previewResult.errors.length])" />
        <el-alert v-else-if="previewResult.saved" type="success" :closable="false" data-test="industry-pack-installed" :title="$t('industryTemplates.installSuccess')" />
        <el-alert v-else type="info" :closable="false" :title="$t('industryTemplates.noErrors')" />
        <el-alert v-if="previewResult.skipped > 0" type="warning" :closable="false" :title="$t('industryTemplates.skipped', [previewResult.skipped])" />
        <div class="summary-row">
          <el-tag v-for="(count, action) in previewResult.counts" :key="action" :type="actionTagType(String(action))" class="summary-tag">
            {{ actionLabel(String(action)) }} · {{ count }}
          </el-tag>
        </div>
        <ul v-if="previewResult.warnings.length" class="warning-list">
          <li v-for="(w, i) in previewResult.warnings" :key="i">{{ w }}</li>
        </ul>
        <ul v-if="previewResult.errors.length" class="error-list">
          <li v-for="(e, i) in previewResult.errors" :key="i">{{ e }}</li>
        </ul>
        <ul v-if="previewResult.forbidden.length" class="error-list">
          <li v-for="(e, i) in previewResult.forbidden" :key="i">{{ e }}</li>
        </ul>
      </div>

      <template #footer>
        <el-button :disabled="busy" @click="dialogVisible = false">{{ $t('industryTemplates.close') }}</el-button>
        <el-button :loading="busy" :disabled="preparing" data-test="industry-pack-preview" @click="preview">{{ $t('industryTemplates.preview') }}</el-button>
        <el-button type="primary" :loading="busy" :disabled="!canInstall" data-test="industry-pack-install" @click="install">{{ $t('industryTemplates.install') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { errorText } from '../api/http'
import { formatTime } from '../utils'
import { tr } from '../i18n'
import {
  industryPackApi,
  type IndustryPackCompatibilityReport,
  type IndustryPackManifest,
  type IndustryPackParameter,
  type IndustryPackResult,
  type IndustryPackSectionChange,
  type IndustryPackTemplateSummary,
  type IndustryPackValidationCheck,
  type IndustryPackValidationResult,
  type InstalledIndustryPack
} from '../api/industryPacks'

const loading = ref(false)
const busy = ref(false)
const actionError = ref('')
const tab = ref<'templates' | 'installed'>('templates')
const templates = ref<IndustryPackTemplateSummary[]>([])
const installed = ref<InstalledIndustryPack[]>([])
const dialogVisible = ref(false)
const dialogMode = ref<'template' | 'file'>('template')
const selectedTemplate = ref<IndustryPackTemplateSummary | null>(null)
const manifest = ref<IndustryPackManifest | null>(null)
const formValues = ref<Record<string, string>>({})
const previewResult = ref<IndustryPackResult | null>(null)
const validationResult = ref<IndustryPackValidationResult | null>(null)
const compatibilityReport = ref<IndustryPackCompatibilityReport | null>(null)
const preparing = ref(false)
const fileInput = ref<HTMLInputElement | null>(null)
let prepareSeq = 0

const dialogParameters = computed<IndustryPackParameter[]>(() =>
  dialogMode.value === 'template' ? selectedTemplate.value?.parameters ?? [] : manifest.value?.parameters ?? [])

const dialogTitle = computed(() => dialogMode.value === 'template'
  ? tr('industryTemplates.dialogTemplateTitle', [selectedTemplate.value?.name ?? ''])
  : tr('industryTemplates.dialogFileTitle', [manifest.value?.name ?? '']))

const dialogDescription = computed(() =>
  dialogMode.value === 'template' ? selectedTemplate.value?.description ?? '' : manifest.value?.description ?? '')

const canInstall = computed(() => !!previewResult.value && !previewResult.value.saved && previewResult.value.errors.length === 0
  && !busy.value && !preparing.value && !!previewResult.value.previewToken && !!previewResult.value.baseSha
  && !(validationResult.value && !validationResult.value.valid)
  && !(compatibilityReport.value && !compatibilityReport.value.canInstall))

const passedCheckCount = computed(() => validationResult.value?.checks.filter(c => c.status === 'pass' || c.status === 'warn').length ?? 0)
const objectChangeTotal = computed(() => {
  const report = compatibilityReport.value
  return report ? report.added.length + report.removed.length + report.changed.length : 0
})
const showCompatibility = computed(() => {
  const report = compatibilityReport.value
  if (!report) return false
  return report.installed || report.blockers.length > 0 || report.warnings.length > 0
    || report.parameterChanges.length > 0 || report.dependencyChanges.length > 0
    || report.added.length > 0 || report.removed.length > 0 || report.changed.length > 0
})

const paramKeys: Record<string, string> = {
  stationName: 'industryTemplates.paramStationName',
  productModel: 'industryTemplates.paramProductModel',
  tagPrefix: 'industryTemplates.paramTagPrefix',
  deviceIp: 'industryTemplates.paramDeviceIp',
  plcAddress: 'industryTemplates.paramPlcAddress',
  plcBaseAddress: 'industryTemplates.paramPlcBaseAddress'
}

const sectionKeys: Record<string, string> = {
  devices: 'industryTemplates.secDevices',
  tags: 'industryTemplates.secTags',
  alarmRules: 'industryTemplates.secAlarmRules',
  screens: 'industryTemplates.secScreens',
  reportTemplates: 'industryTemplates.secReportTemplates',
  recipeTemplates: 'industryTemplates.secRecipeTemplates',
  hmiLibrary: 'industryTemplates.secHmiLibrary',
  objectTemplates: 'industryTemplates.secObjectTemplates'
}

const checkKeys: Record<string, string> = {
  version: 'industryTemplates.checkVersion',
  structure: 'industryTemplates.checkStructure',
  parameters: 'industryTemplates.checkParameters',
  placeholders: 'industryTemplates.checkPlaceholders',
  dependencies: 'industryTemplates.checkDependencies',
  attachments: 'industryTemplates.checkAttachments',
  checksum: 'industryTemplates.checkChecksum',
  'tag-ids': 'industryTemplates.checkTagIds',
  'alarm-bindings': 'industryTemplates.checkAlarmBindings',
  'screen-bindings': 'industryTemplates.checkScreenBindings',
  'report-references': 'industryTemplates.checkReportReferences',
  'recipe-fields': 'industryTemplates.checkRecipeFields',
  'simulation-coverage': 'industryTemplates.checkSimulationCoverage',
  'uninstall-restore': 'industryTemplates.checkUninstallRestore'
}

function checkTitle(check: IndustryPackValidationCheck): string {
  const key = checkKeys[check.id]
  return key ? tr(key) : check.title
}

function checkSummary(check: IndustryPackValidationCheck): string {
  const lines = [...(check.errors ?? []), ...(check.warnings ?? [])]
  return lines.length ? lines.join('\n') : check.status
}

function sectionLabel(section: string): string {
  return sectionKeys[section] ? tr(sectionKeys[section]) : section
}

function changeLabel(change: string): string {
  if (change === 'added') return tr('industryTemplates.diffAdded')
  if (change === 'removed') return tr('industryTemplates.diffRemoved')
  if (change === 'changed') return tr('industryTemplates.diffChanged')
  return change
}

function changeTagType(change: string): 'success' | 'warning' | 'info' | 'danger' {
  if (change === 'added') return 'success'
  if (change === 'removed') return 'danger'
  if (change === 'changed') return 'warning'
  return 'info'
}

function compatTitle(report: IndustryPackCompatibilityReport): string {
  if (report.installKind === 'upgrade') return tr('industryTemplates.compatUpgrade', [report.installedVersion ?? '-', report.targetVersion])
  if (report.installKind === 'reinstall') return tr('industryTemplates.compatReinstall', [report.targetVersion])
  if (report.installKind === 'downgrade') return tr('industryTemplates.compatDowngrade', [report.installedVersion ?? '-', report.targetVersion])
  return tr('industryTemplates.compatNew', [report.targetVersion])
}

function addedFieldsText(item: IndustryPackSectionChange): string {
  return item.fields.map(f => `${f.field}=${f.after ?? '-'}`).join(' · ')
}

function changedFieldsText(item: IndustryPackSectionChange): string {
  return item.fields.map(f => `${f.field}: ${f.before ?? '-'} → ${f.after ?? '-'}`).join(' · ')
}

function validationFromError(error: unknown): IndustryPackValidationResult | null {
  const data = (error as { response?: { data?: unknown } }).response?.data
  if (!data || typeof data !== 'object') return null
  const body = data as { valid?: unknown; errors?: unknown; warnings?: unknown; checks?: unknown }
  if (!Array.isArray(body.errors)) return null
  const strings = (value: unknown): string[] =>
    Array.isArray(value) ? value.filter((item): item is string => typeof item === 'string') : []
  const errors = strings(body.errors)
  return {
    valid: typeof body.valid === 'boolean' ? body.valid : errors.length === 0,
    errors,
    warnings: strings(body.warnings),
    checks: Array.isArray(body.checks) ? body.checks as IndustryPackValidationCheck[] : []
  }
}

async function loadChecks(template: IndustryPackTemplateSummary | null, pack: IndustryPackManifest | null): Promise<void> {
  const seq = ++prepareSeq
  preparing.value = true
  actionError.value = ''
  validationResult.value = null
  compatibilityReport.value = null
  try {
    const [validation, compatibility] = await Promise.allSettled([
      template ? industryPackApi.validateTemplate(template.packId) : industryPackApi.validateManifest(pack!),
      template ? industryPackApi.upgradeDiff(template.packId) : industryPackApi.compatibility(pack!)
    ])
    if (seq !== prepareSeq) return
    if (validation.status === 'fulfilled') {
      validationResult.value = validation.value
    } else {
      actionError.value = await errorText(validation.reason, tr('industryTemplates.validateFailed'))
    }
    if (compatibility.status === 'fulfilled') {
      compatibilityReport.value = compatibility.value
    } else if (!actionError.value) {
      actionError.value = await errorText(compatibility.reason, tr('industryTemplates.compatibilityFailed'))
    }
  } finally {
    if (seq === prepareSeq) preparing.value = false
  }
}

function paramLabel(p: IndustryPackParameter): string {
  return paramKeys[p.key] ? tr(paramKeys[p.key]) : p.label
}

function paramDescription(p: IndustryPackParameter): string {
  return paramKeys[p.key] ? tr(`${paramKeys[p.key]}Desc`) : p.description ?? ''
}

function sectionSummary(sections: Record<string, number>): string {
  return Object.entries(sections).filter(([, count]) => count > 0)
    .map(([key, count]) => `${sectionKeys[key] ? tr(sectionKeys[key]) : key} ${count}`).join(' · ')
}

function actionLabel(action: string): string {
  const known = ['add', 'update', 'skip', 'unchanged', 'rename', 'delete']
  return known.includes(action) ? tr(`industryTemplates.act-${action}`) : action
}

function actionTagType(action: string): 'success' | 'warning' | 'info' | 'danger' | 'primary' {
  if (action === 'add') return 'success'
  if (action === 'skip') return 'warning'
  if (action === 'update' || action === 'rename') return 'primary'
  if (action === 'delete') return 'danger'
  return 'info'
}

function initForm(parameters?: IndustryPackParameter[]): void {
  const values: Record<string, string> = {}
  for (const p of parameters ?? []) values[p.key] = p.default != null ? String(p.default) : ''
  formValues.value = values
}

async function load(): Promise<void> {
  loading.value = true
  actionError.value = ''
  try {
    const [tpl, inst] = await Promise.all([industryPackApi.listTemplates(), industryPackApi.listInstalled()])
    templates.value = tpl
    installed.value = inst
  } catch (e) {
    actionError.value = await errorText(e, tr('industryTemplates.loadFailed'))
  } finally {
    loading.value = false
  }
}

function openTemplate(t: IndustryPackTemplateSummary): void {
  dialogMode.value = 'template'
  selectedTemplate.value = t
  manifest.value = null
  previewResult.value = null
  initForm(t.parameters)
  dialogVisible.value = true
  void loadChecks(t, null)
}

async function openFile(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  actionError.value = ''
  try {
    const parsed = JSON.parse(await file.text()) as IndustryPackManifest
    if (!parsed || typeof parsed.packId !== 'string' || typeof parsed.version !== 'string' || !parsed.payload) {
      actionError.value = tr('industryTemplates.importInvalid')
      return
    }
    dialogMode.value = 'file'
    manifest.value = parsed
    selectedTemplate.value = null
    previewResult.value = null
    initForm(parsed.parameters)
    dialogVisible.value = true
    void loadChecks(null, parsed)
  } catch {
    actionError.value = tr('industryTemplates.importInvalid')
  }
}

function parameterPayload(): Record<string, string> {
  const values: Record<string, string> = {}
  for (const p of dialogParameters.value) values[p.key] = String(formValues.value[p.key] ?? '').trim()
  return values
}

async function preview(): Promise<void> {
  busy.value = true
  actionError.value = ''
  try {
    const params = parameterPayload()
    previewResult.value = dialogMode.value === 'template' && selectedTemplate.value
      ? await industryPackApi.previewTemplate(selectedTemplate.value.packId, params)
      : await industryPackApi.preview(manifest.value!, params)
    // A successful server preview means all validation gates passed; clear a previous
    // preview error (e.g. an invalid parameter that the user has now corrected).
    validationResult.value = {
      valid: true,
      errors: [],
      warnings: [...(previewResult.value.warnings ?? [])],
      checks: validationResult.value?.checks ?? []
    }
  } catch (e) {
    const failed = validationFromError(e)
    if (failed) {
      validationResult.value = failed
      actionError.value = ''
    } else {
      actionError.value = await errorText(e, tr('industryTemplates.actionFailed'))
    }
  } finally {
    busy.value = false
  }
}

async function install(): Promise<void> {
  const previewed = previewResult.value
  if (!previewed?.baseSha || !previewed.previewToken) return
  busy.value = true
  actionError.value = ''
  try {
    const params = parameterPayload()
    const result = dialogMode.value === 'template' && selectedTemplate.value
      ? await industryPackApi.installTemplate(selectedTemplate.value.packId, params, previewed.baseSha, previewed.previewToken)
      : await industryPackApi.install(manifest.value!, params, previewed.baseSha, previewed.previewToken)
    previewResult.value = result
    if (result.errors.length === 0 && result.saved) ElMessage.success(tr('industryTemplates.installSuccess'))
    await load()
    tab.value = 'installed'
  } catch (e) {
    const failed = validationFromError(e)
    if (failed) {
      validationResult.value = failed
      actionError.value = ''
    } else {
      actionError.value = await errorText(e, tr('industryTemplates.actionFailed'))
    }
  } finally {
    busy.value = false
  }
}

function saveBlob(blob: Blob, name: string): void {
  const a = document.createElement('a')
  a.href = URL.createObjectURL(blob)
  a.download = name
  a.click()
  URL.revokeObjectURL(a.href)
}

async function exportPack(row: InstalledIndustryPack): Promise<void> {
  actionError.value = ''
  try {
    saveBlob(await industryPackApi.exportPack(row.packId, row.version), `${row.packId}-${row.version}.scadapack`)
    ElMessage.success(tr('industryTemplates.exportSuccess'))
  } catch (e) {
    actionError.value = await errorText(e, tr('industryTemplates.exportFailed'))
  }
}

function resetDialog(): void {
  prepareSeq++
  preparing.value = false
  previewResult.value = null
  validationResult.value = null
  compatibilityReport.value = null
  actionError.value = ''
  selectedTemplate.value = null
  manifest.value = null
}

onMounted(load)
</script>

<style scoped>
.page-title { margin: 0 0 4px; font-size: 18px; }
.hidden-file { display: none; }
.template-cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(320px, 1fr)); gap: 16px; margin-top: 12px; }
.template-card { display: flex; flex-direction: column; gap: 6px; border: 1px solid var(--el-border-color); border-radius: 10px; padding: 16px; background: var(--el-bg-color); }
.card-top { display: flex; align-items: center; justify-content: space-between; }
.template-icon { font-size: 22px; }
.template-card h3 { margin: 4px 0 0; font-size: 16px; }
.desc { margin: 0; font-size: 13px; line-height: 1.5; }
.tiny { font-size: 12px; }
.card-actions { margin-top: auto; padding-top: 8px; }
.param-desc { display: block; margin-top: 4px; }
.dialog-section { margin-bottom: 10px; }
.preview-results { display: flex; flex-direction: column; gap: 8px; margin-top: 12px; }
.summary-row { display: flex; flex-wrap: wrap; gap: 6px; }
.warning-list, .error-list { margin: 0; padding-left: 20px; font-size: 13px; max-height: 160px; overflow: auto; }
.error-list { color: var(--el-color-danger); }
.validation-box, .compat-box { display: flex; flex-direction: column; gap: 6px; border: 1px solid var(--el-border-color); border-radius: 8px; padding: 10px 12px; margin: 8px 0; background: var(--el-fill-color-light); }
.validation-head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.validation-errors { max-height: 220px; }
.check-grid { display: flex; flex-wrap: wrap; gap: 4px; }
.check-chip { font-size: 12px; padding: 1px 7px; border-radius: 10px; border: 1px solid var(--el-border-color); color: var(--el-text-color-secondary); }
.check-chip.check-pass { color: var(--el-color-success); border-color: var(--el-color-success-light-5); }
.check-chip.check-warn { color: var(--el-color-warning); border-color: var(--el-color-warning-light-5); }
.check-chip.check-fail { color: var(--el-color-danger); border-color: var(--el-color-danger-light-5); }
.check-chip.check-skip { opacity: 0.6; }
.compat-title { font-size: 14px; }
.diff-group { border-top: 1px dashed var(--el-border-color); padding-top: 6px; margin-top: 4px; }
.diff-title { font-size: 13px; font-weight: 600; margin-bottom: 4px; }
.diff-list { margin: 0; padding-left: 18px; font-size: 13px; max-height: 180px; overflow: auto; }
.diff-list li { margin: 3px 0; }
.mono { font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; font-size: 12px; }
</style>