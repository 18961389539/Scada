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
        <el-button :loading="busy" data-test="industry-pack-preview" @click="preview">{{ $t('industryTemplates.preview') }}</el-button>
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
  type IndustryPackManifest,
  type IndustryPackParameter,
  type IndustryPackResult,
  type IndustryPackTemplateSummary,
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
const fileInput = ref<HTMLInputElement | null>(null)

const dialogParameters = computed<IndustryPackParameter[]>(() =>
  dialogMode.value === 'template' ? selectedTemplate.value?.parameters ?? [] : manifest.value?.parameters ?? [])

const dialogTitle = computed(() => dialogMode.value === 'template'
  ? tr('industryTemplates.dialogTemplateTitle', [selectedTemplate.value?.name ?? ''])
  : tr('industryTemplates.dialogFileTitle', [manifest.value?.name ?? '']))

const dialogDescription = computed(() =>
  dialogMode.value === 'template' ? selectedTemplate.value?.description ?? '' : manifest.value?.description ?? '')

const canInstall = computed(() => !!previewResult.value && !previewResult.value.saved && previewResult.value.errors.length === 0
  && !busy.value && !!previewResult.value.previewToken && !!previewResult.value.baseSha)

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
  } catch (e) {
    actionError.value = await errorText(e, tr('industryTemplates.actionFailed'))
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
    actionError.value = await errorText(e, tr('industryTemplates.actionFailed'))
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
  previewResult.value = null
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
</style>