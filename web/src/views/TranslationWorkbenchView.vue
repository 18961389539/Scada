<template>
  <div class="page" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('localizationWorkbench.title') }}</h3>
        <span class="tiny muted">{{ $t('localizationWorkbench.subtitle') }}</span>
        <span class="spacer" />
        <el-select v-model="locale" filterable allow-create default-first-option style="width: 140px" data-test="wb-locale">
          <el-option value="en-US" label="en-US" />
          <el-option value="fr-FR" label="fr-FR" />
          <el-option value="ja-JP" label="ja-JP" />
        </el-select>
        <el-button :loading="busy" data-test="wb-load-catalog" @click="loadCatalog">{{ $t('localizationWorkbench.loadCatalog') }}</el-button>
        <el-button :loading="busy" data-test="wb-export" @click="exportExcel">{{ $t('localizationWorkbench.exportExcel') }}</el-button>
        <input type="file" accept=".xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" data-test="wb-import-file" @change="onImportFile" />
      </div>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="block-gap" data-test="wb-error" />

      <template v-if="catalog">
        <div class="wb-summary" data-test="wb-catalog-summary">
          <el-tag size="small" type="info">{{ $t('localizationWorkbench.catalogTotal', [catalog.summary.total]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('localizationWorkbench.catalogSections', [catalog.summary.sections]) }}</el-tag>
          <el-tag size="small" type="warning">{{ $t('localizationWorkbench.catalogCritical', [catalog.summary.critical]) }}</el-tag>
          <span class="tiny muted mono">{{ $t('localizationWorkbench.catalogDigest', [catalog.catalogSha256.slice(0, 12)]) }}</span>
        </div>
        <div class="toolbar">
          <el-input v-model="filter" :placeholder="$t('localizationWorkbench.filterPlaceholder')" :aria-label="$t('localizationWorkbench.filterPlaceholder')" style="width: 260px" clearable data-test="wb-filter" />
          <span class="tiny muted">{{ $t('localizationWorkbench.showing', [filteredEntries.length, catalog.entries.length]) }}</span>
        </div>
        <el-table :data="filteredEntries" size="small" max-height="320" :empty-text="$t('localizationWorkbench.emptyCatalog')" data-test="wb-catalog-table">
          <el-table-column prop="sectionLabel" :label="$t('localizationWorkbench.section')" width="100" />
          <el-table-column prop="objectKey" :label="$t('localizationWorkbench.object')" min-width="150" show-overflow-tooltip />
          <el-table-column prop="fieldPath" :label="$t('localizationWorkbench.field')" min-width="160" show-overflow-tooltip />
          <el-table-column prop="sourceText" :label="$t('localizationWorkbench.sourceText')" min-width="220" show-overflow-tooltip />
          <el-table-column :label="$t('localizationWorkbench.critical')" width="90"><template #default="{ row }"><el-tag v-if="row.critical" size="small" type="warning">{{ $t('localizationWorkbench.criticalYes') }}</el-tag><span v-else class="tiny muted">—</span></template></el-table-column>
          <el-table-column prop="textId" :label="$t('localizationWorkbench.textId')" width="180"><template #default="{ row }"><span class="mono tiny">{{ row.textId }}</span></template></el-table-column>
        </el-table>
      </template>
      <p v-else class="tiny muted">{{ $t('localizationWorkbench.loadCatalogHint') }}</p>

      <template v-if="preview">
        <h4>{{ $t('localizationWorkbench.previewTitle') }}</h4>
        <el-alert :title="preview.ready ? $t('localizationWorkbench.previewReady') : $t('localizationWorkbench.previewBlocked')" :type="preview.ready ? 'success' : 'error'" :closable="false" show-icon data-test="wb-preview-ready" />
        <div class="wb-summary" data-test="wb-preview-summary">
          <el-tag size="small" type="info">{{ $t('localizationWorkbench.previewRows', [preview.totalRows, preview.catalogTotal, preview.missingFromImport]) }}</el-tag>
          <el-tag size="small" type="success">{{ $t('localizationWorkbench.previewValid', [preview.validRows]) }}</el-tag>
          <el-tag size="small" :type="preview.flaggedRows ? 'danger' : 'info'">{{ $t('localizationWorkbench.previewFlagged', [preview.flaggedRows]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('localizationWorkbench.previewUntranslated', [preview.untranslated]) }}</el-tag>
          <el-tag size="small" type="warning">{{ $t('localizationWorkbench.previewCritical', [preview.critical, preview.criticalUnreviewed]) }}</el-tag>
          <el-tag v-if="preview.draftVersionId" size="small" type="success">{{ $t('localizationWorkbench.draftCreated', [preview.draftVersionId]) }}</el-tag>
        </div>
        <el-alert v-for="e in preview.errors" :key="`we-${e}`" :title="e" type="error" :closable="false" show-icon class="block-gap" />
        <el-table :data="preview.rows" size="small" max-height="380" data-test="wb-preview-table">
          <el-table-column :label="$t('localizationWorkbench.reviewed')" width="90">
            <template #default="{ row }">
              <el-checkbox v-if="row.critical && row.translated && !row.flagged" :model-value="reviewedIds.includes(row.textId)" :data-test="`wb-review-${row.textId}`" @change="(checked: boolean) => toggleReviewed(row.textId, checked)" />
              <span v-else class="tiny muted">—</span>
            </template>
          </el-table-column>
          <el-table-column prop="rowNumber" :label="$t('localizationWorkbench.row')" width="60" />
          <el-table-column prop="sourceText" :label="$t('localizationWorkbench.sourceText')" min-width="190" show-overflow-tooltip />
          <el-table-column prop="translation" :label="$t('localizationWorkbench.translation')" min-width="190" show-overflow-tooltip />
          <el-table-column :label="$t('localizationWorkbench.status')" width="110"><template #default="{ row }"><el-tag size="small" :type="rowTone(row.status)">{{ rowStatusText(row.status) }}</el-tag></template></el-table-column>
          <el-table-column :label="$t('localizationWorkbench.issues')" min-width="180" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.issues.map(issueText).join('; ') }}</span></template></el-table-column>
        </el-table>
        <div class="toolbar wb-publish-bar">
          <el-input v-model="publishNote" :placeholder="$t('localizationWorkbench.publishNote')" :aria-label="$t('localizationWorkbench.publishNote')" style="width: 260px" maxlength="500" data-test="wb-publish-note" />
          <el-button type="primary" :loading="busy" :disabled="!canPublish" data-test="wb-publish" @click="publishDraft">{{ $t('localizationWorkbench.publish') }}</el-button>
          <span class="tiny muted">{{ $t('localizationWorkbench.reviewRemaining', [unreviewedCritical.length]) }}</span>
        </div>
      </template>

      <h4>{{ $t('localizationWorkbench.versionsTitle') }}</h4>
      <p class="tiny muted">{{ $t('localizationWorkbench.versionsHint') }}</p>
      <el-table :data="versions" size="small" max-height="260" :empty-text="$t('localizationWorkbench.emptyVersions')" data-test="wb-versions-table">
        <el-table-column prop="id" :label="$t('localizationWorkbench.versionId')" width="70" />
        <el-table-column :label="$t('localizationWorkbench.version')" width="80"><template #default="{ row }">v{{ row.version }}</template></el-table-column>
        <el-table-column prop="locale" :label="$t('localizationWorkbench.locale')" width="90" />
        <el-table-column :label="$t('localizationWorkbench.status')" width="150">
          <template #default="{ row }">
            <el-tag size="small" :type="versionTone(row.status)">{{ versionStatusText(row.status) }}</el-tag>
            <el-tag v-if="runtime?.activeVersionId === row.id" size="small" type="success" class="active-tag">{{ $t('localizationWorkbench.active') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column prop="source" :label="$t('localizationWorkbench.source')" width="90" />
        <el-table-column :label="$t('localizationWorkbench.translatedCount')" min-width="170">
          <template #default="{ row }"><span class="tiny">{{ $t('localizationWorkbench.versionSummary', [row.summary.total, row.summary.translated, row.summary.untranslated, row.summary.criticalUnreviewed]) }}</span></template>
        </el-table-column>
        <el-table-column prop="note" :label="$t('localizationWorkbench.note')" min-width="150" show-overflow-tooltip />
        <el-table-column :label="$t('localizationWorkbench.createdAt')" min-width="160"><template #default="{ row }"><span class="tiny">{{ formatTime(row.createdTs) }} · {{ row.createdBy }}</span></template></el-table-column>
        <el-table-column :label="$t('localizationWorkbench.actions')" width="120">
          <template #default="{ row }">
            <el-button link type="primary" size="small" :disabled="row.status === 'draft' || runtime?.activeVersionId === row.id" :loading="busy" :data-test="`wb-activate-${row.id}`" @click="activateVersion(row)">{{ $t('localizationWorkbench.activate') }}</el-button>
          </template>
        </el-table-column>
      </el-table>

      <template v-if="runtime">
        <h4>{{ $t('localizationWorkbench.runtimeTitle') }}</h4>
        <div class="wb-summary" data-test="wb-runtime-summary">
          <el-tag size="small" :type="runtime.activeVersionId ? 'success' : 'info'">{{ runtime.activeVersionId ? $t('localizationWorkbench.runtimeActive', [runtime.locale, runtime.version ?? '—', runtime.activeVersionId]) : $t('localizationWorkbench.runtimeNone', [runtime.locale]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('localizationWorkbench.runtimeStats', [runtime.total, runtime.translated, runtime.fallbackToSource]) }}</el-tag>
          <span class="tiny muted">{{ $t('localizationWorkbench.runtimeHint') }}</span>
        </div>
        <el-table :data="runtimeEntries" size="small" max-height="260" data-test="wb-runtime-table">
          <el-table-column prop="objectKey" :label="$t('localizationWorkbench.object')" min-width="140" show-overflow-tooltip />
          <el-table-column prop="fieldPath" :label="$t('localizationWorkbench.field')" min-width="140" show-overflow-tooltip />
          <el-table-column prop="sourceText" :label="$t('localizationWorkbench.sourceText')" min-width="180" show-overflow-tooltip />
          <el-table-column prop="effectiveText" :label="$t('localizationWorkbench.effectiveText')" min-width="190" show-overflow-tooltip />
          <el-table-column :label="$t('localizationWorkbench.fallback')" width="130">
            <template #default="{ row }"><el-tag size="small" :type="row.fallbackToSource ? 'warning' : 'success'">{{ row.fallbackToSource ? $t('localizationWorkbench.fallbackSource') : $t('localizationWorkbench.translated') }}</el-tag></template>
          </el-table-column>
        </el-table>
      </template>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { errorMessage } from '../api/http'
import { projectLocalizationApi, type ProjectLocalizationCatalog, type ProjectLocalizationImportPreview, type ProjectLocalizationRuntime, type ProjectLocalizationVersion } from '../api/projectLocalization'
import { downloadBlob, formatTime } from '../utils'
import { tr } from '../i18n'

const loading = ref(true)
const busy = ref(false)
const error = ref('')
const locale = ref('en-US')
const filter = ref('')
const catalog = ref<ProjectLocalizationCatalog | null>(null)
const preview = ref<ProjectLocalizationImportPreview | null>(null)
const reviewedIds = ref<string[]>([])
const publishNote = ref('')
const versions = ref<ProjectLocalizationVersion[]>([])
const runtime = ref<ProjectLocalizationRuntime | null>(null)

const issueKeys: Record<string, string> = {
  'missing-key': 'localizationWorkbench.issueMissingKey',
  'duplicate-key': 'localizationWorkbench.issueDuplicateKey',
  'stale-key': 'localizationWorkbench.issueStaleKey',
  'source-changed': 'localizationWorkbench.issueSourceChanged',
  formula: 'localizationWorkbench.issueFormula',
  'placeholder-mismatch': 'localizationWorkbench.issuePlaceholder'
}
const rowStatusKeys: Record<string, string> = {
  ready: 'localizationWorkbench.rowReady',
  'needs-review': 'localizationWorkbench.rowNeedsReview',
  untranslated: 'localizationWorkbench.rowUntranslated',
  invalid: 'localizationWorkbench.rowInvalid'
}
const versionStatusKeys: Record<string, string> = {
  draft: 'localizationWorkbench.versionDraft',
  published: 'localizationWorkbench.versionPublished',
  retired: 'localizationWorkbench.versionRetired'
}

const filteredEntries = computed(() => {
  const keyword = filter.value.trim().toLowerCase()
  const entries = catalog.value?.entries ?? []
  const matched = keyword
    ? entries.filter(item => [item.textId, item.section, item.objectKey, item.fieldPath, item.sourceText].some(value => value.toLowerCase().includes(keyword)))
    : entries
  return matched.slice(0, 300)
})
const unreviewedCritical = computed(() => (preview.value?.rows ?? []).filter(row => row.critical && row.translated && !row.flagged && !reviewedIds.value.includes(row.textId)))
const canPublish = computed(() => !!preview.value?.ready && !!preview.value?.draftVersionId && unreviewedCritical.value.length === 0 && !busy.value)
const runtimeEntries = computed(() => (runtime.value?.entries ?? []).slice(0, 100))

const issueText = (issue: string): string => (issueKeys[issue] ? tr(issueKeys[issue]) : issue)
const rowStatusText = (status: string): string => (rowStatusKeys[status] ? tr(rowStatusKeys[status]) : status)
const versionStatusText = (status: string): string => (versionStatusKeys[status] ? tr(versionStatusKeys[status]) : status)
const rowTone = (status: string): string => (status === 'ready' ? 'success' : status === 'invalid' ? 'danger' : status === 'needs-review' ? 'warning' : 'info')
const versionTone = (status: string): string => (status === 'published' ? 'success' : status === 'draft' ? 'info' : 'warning')

function message(err: unknown, fallbackKey: string): string {
  return errorMessage(err, tr(fallbackKey))
}

async function loadCatalog(): Promise<void> {
  busy.value = true
  error.value = ''
  try {
    catalog.value = await projectLocalizationApi.catalog()
  } catch (err) {
    error.value = message(err, 'localizationWorkbench.catalogFailed')
  } finally {
    busy.value = false
  }
}

async function exportExcel(): Promise<void> {
  busy.value = true
  error.value = ''
  try {
    const blob = await projectLocalizationApi.exportXlsx(locale.value)
    downloadBlob(blob, `project-texts-${locale.value}.xlsx`)
  } catch (err) {
    ElMessage.error(message(err, 'localizationWorkbench.exportFailed'))
  } finally {
    busy.value = false
  }
}

function fileToBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => {
      const text = String(reader.result ?? '')
      const comma = text.indexOf(',')
      resolve(comma >= 0 ? text.slice(comma + 1) : text)
    }
    reader.onerror = () => reject(reader.error)
    reader.readAsDataURL(file)
  })
}

async function onImportFile(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) return
  busy.value = true
  error.value = ''
  try {
    const base64 = await fileToBase64(file)
    preview.value = await projectLocalizationApi.importPreview({ locale: locale.value, fileName: file.name, fileBase64: base64 })
    reviewedIds.value = []
  } catch (err) {
    preview.value = null
    ElMessage.error(message(err, 'localizationWorkbench.importFailed'))
  } finally {
    busy.value = false
    input.value = ''
  }
}

function toggleReviewed(textId: string, checked: boolean): void {
  if (checked) { if (!reviewedIds.value.includes(textId)) reviewedIds.value = [...reviewedIds.value, textId] }
  else reviewedIds.value = reviewedIds.value.filter(id => id !== textId)
}

async function publishDraft(): Promise<void> {
  if (!preview.value?.draftVersionId || busy.value) return
  busy.value = true
  error.value = ''
  try {
    const published = await projectLocalizationApi.publish(preview.value.draftVersionId, reviewedIds.value, publishNote.value.trim() || undefined)
    ElMessage.success(tr('localizationWorkbench.published', [published.locale, published.version]))
    preview.value = null
    reviewedIds.value = []
    publishNote.value = ''
    await loadVersions()
  } catch (err) {
    ElMessage.error(message(err, 'localizationWorkbench.publishFailed'))
  } finally {
    busy.value = false
  }
}

async function loadVersions(): Promise<void> {
  const [versionResult, runtimeResult] = await Promise.allSettled([
    projectLocalizationApi.versions(locale.value),
    projectLocalizationApi.runtime(locale.value)
  ])
  if (versionResult.status === 'fulfilled') versions.value = versionResult.value
  if (runtimeResult.status === 'fulfilled') runtime.value = runtimeResult.value
}

async function activateVersion(row: ProjectLocalizationVersion): Promise<void> {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    const activated = await projectLocalizationApi.activate(row.id)
    ElMessage.success(tr('localizationWorkbench.activated', [activated.locale, activated.version]))
    await loadVersions()
  } catch (err) {
    ElMessage.error(message(err, 'localizationWorkbench.activateFailed'))
  } finally {
    busy.value = false
  }
}

watch(locale, () => {
  preview.value = null
  reviewedIds.value = []
  void loadVersions()
})

onMounted(async () => {
  loading.value = true
  try {
    await loadVersions()
    if (!error.value) await loadCatalog()
  } finally {
    loading.value = false
  }
})
</script>

<style scoped>
h4 { margin: 18px 0 6px; }
.block-gap { margin-bottom: 8px; }
.wb-summary { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin: 8px 0; }
.wb-publish-bar { margin-top: 8px; }
.active-tag { margin-left: 4px; }
.mono { font-family: ui-monospace, SFMono-Regular, Consolas, monospace; }
</style>
