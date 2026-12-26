<template>
  <div class="page"><div class="panel">
    <div class="toolbar"><span class="spacer" />
      <el-button data-test="library-import-svg" :disabled="!!loadError" @click="svgInput?.click()">{{ $t('hmiLibraryView.importSvgSymbol') }}</el-button>
      <el-button data-test="library-import" :disabled="!!loadError" @click="jsonInput?.click()">{{ $t('hmiLibraryView.importLibrary') }}</el-button>
      <el-button data-test="library-export" :disabled="!library.items.length" @click="exportLibrary()">{{ $t('hmiLibraryView.exportLibrary') }}</el-button>
      <input ref="svgInput" type="file" accept=".svg,image/svg+xml" multiple hidden data-test="library-svg-file" @change="importSvg" />
      <input ref="jsonInput" type="file" accept=".json,application/json" hidden data-test="library-json-file" @change="importJson" />
    </div>
    <el-dialog v-model="compareVisible" :title="$t('designReview2.libraryCompareTitle')" width="min(860px, calc(100vw - 24px))" data-test="library-import-compare" @close="cancelCompare">
      <p>{{ $t('hmiLibraryView.existingItemsWillOverwrittenTemplates', [compareRows.map(row => row.key).join('、')]) }}</p>
      <div v-for="row in compareRows" :key="row.key" class="compare-row" :class="{ skipped: row.skip }" data-test="library-import-compare-row">
        <div class="compare-head">
          <strong>{{ row.name }}</strong>
          <span class="tiny muted">{{ row.key }} · {{ row.kind === 'template' ? $t('hmiLibraryView.template') : $t('hmiLibraryView.symbol') }}</span>
          <span class="spacer" />
          <el-checkbox v-model="row.skip" size="small" :data-test="`library-import-skip-${row.key}`">{{ $t('hmiLibraryView.skipOverwrite') }}</el-checkbox>
        </div>
        <div v-if="row.kind === 'template' && row.diff" class="diff-summary" data-test="library-import-diff">
          <p v-if="!row.diff.hasChanges" class="tiny muted">{{ $t('hmiLibraryView.templateNoContentChanges') }}</p>
          <template v-else>
            <p v-if="row.diff.placeholdersRemoved.length" class="diff-line">
              <span class="diff-label">{{ $t('hmiLibraryView.removedPlaceholders') }}</span>{{ row.diff.placeholdersRemoved.join('、') }}
            </p>
            <p v-if="row.diff.placeholdersRenamed.length" class="diff-line">
              <span class="diff-label">{{ $t('hmiLibraryView.renamedPlaceholders') }}</span>{{ row.diff.placeholdersRenamed.map(item => `${item.from} → ${item.to}`).join('、') }}
            </p>
            <template v-if="row.diff.bindingsChanged.length">
              <p class="diff-line"><span class="diff-label">{{ $t('hmiLibraryView.bindingChanges') }}</span></p>
              <ul class="diff-bindings">
                <li v-for="change in row.diff.bindingsChanged" :key="`${change.nodeId}-${change.slot}`" class="tiny">{{ bindingChangeText(change) }}</li>
              </ul>
            </template>
            <p v-if="row.diff.nodesRemoved.length" class="diff-line">
              <span class="diff-label">{{ $t('hmiLibraryView.removedNodes') }}</span>{{ row.diff.nodesRemoved.join('、') }}
            </p>
            <p v-if="row.diff.nodesAdded.length" class="diff-line">
              <span class="diff-label">{{ $t('hmiLibraryView.addedNodes') }}</span>{{ row.diff.nodesAdded.join('、') }}
            </p>
            <p v-if="row.diff.placeholdersAdded.length" class="diff-line">
              <span class="diff-label">{{ $t('hmiLibraryView.addedPlaceholders') }}</span>{{ row.diff.placeholdersAdded.join('、') }}
            </p>
          </template>
        </div>
        <div class="compare-grid">
          <div>
            <div class="tiny">{{ $t('designReview2.libraryCompareCurrent', [row.revision]) }}</div>
            <div v-if="row.oldSvg" class="preview" data-test="library-import-current" v-html="safeSvg(row.oldSvg)" />
            <ScreenThumbnail v-else-if="row.oldDocument" :document="thumbnail(row.oldDocument)" data-test="library-import-current" />
            <p v-else class="tiny">{{ $t('designReview2.libraryCompareTemplate') }}</p>
          </div>
          <div>
            <div class="tiny">{{ $t('designReview2.libraryCompareIncoming') }}</div>
            <div v-if="row.newSvg" class="preview" data-test="library-import-incoming" v-html="safeSvg(row.newSvg)" />
            <ScreenThumbnail v-else-if="row.newDocument" :document="thumbnail(row.newDocument)" data-test="library-import-incoming" />
            <p v-else class="tiny">{{ $t('designReview2.libraryCompareTemplate') }}</p>
            <p v-if="row.fileRevision != null && row.fileRevision !== row.revision" class="tiny muted">{{ $t('designReview2.libraryCompareRevision', [row.fileRevision, row.revision]) }}</p>
          </div>
        </div>
      </div>
      <template #footer>
        <span class="tiny muted compare-count">{{ $t('hmiLibraryView.compareSelectedCount', [includedCompareCount, compareRows.length]) }}<template v-if="compareNewCount"> · {{ $t('hmiLibraryView.compareNewCount', [compareNewCount]) }}</template></span>
        <el-button @click="cancelCompare()">{{ $t('designReview2.licenseCancel') }}</el-button>
        <el-button type="primary" :disabled="!includedCompareCount && !compareNewCount" data-test="library-import-confirm" @click="acceptCompare()">{{ $t('designReview2.libraryCompareConfirm') }}</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="versionsVisible" :title="$t('hmiLibraryView.versionHistory', [versionItem?.name ?? ''])" width="min(760px, calc(100vw - 24px))" data-test="library-versions">
      <div class="toolbar">
        <el-input v-model="publishNote" maxlength="500" :placeholder="$t('hmiLibraryView.changeNote')" style="width: 280px" data-test="library-publish-note" />
        <el-button type="primary" :loading="versionSaving" data-test="library-publish" @click="publishVersion()">{{ $t('hmiLibraryView.publishVersion') }}</el-button>
      </div>
      <el-alert v-if="versionsError" :title="versionsError" type="error" :closable="false" show-icon data-test="library-versions-error">
        <el-button link type="primary" :disabled="versionSaving" @click="retryVersions()">{{ $t('common.retry') }}</el-button>
      </el-alert>
      <el-table v-loading="versionsLoading" :data="versionRows" size="small" data-test="library-version-rows" :empty-text="versionsEmptyText">
        <el-table-column prop="version" :label="$t('hmiLibraryView.version')" width="80" />
        <el-table-column prop="changeNote" :label="$t('hmiLibraryView.changeNote')" min-width="180" show-overflow-tooltip />
        <el-table-column :label="$t('hmiLibraryView.publishedBy')" min-width="160"><template #default="{ row }">{{ row.publishedBy }} · {{ new Date(row.publishedTs).toLocaleString() }}</template></el-table-column>
        <el-table-column :label="$t('hmiLibraryView.actions')" width="110"><template #default="{ row }">
          <el-button size="small" :disabled="!versionReady || versionSaving" data-test="library-restore" @click="restoreVersion(row)">{{ $t('hmiLibraryView.restore') }}</el-button>
        </template></el-table-column>
      </el-table>
    </el-dialog>
    <el-dialog v-model="usageVisible" :title="$t('hmiLibraryView.usageTitle', [usageItem?.name ?? ''])" width="min(620px, calc(100vw - 24px))" data-test="library-usage-dialog">
      <p class="tiny muted">{{ $t('hmiLibraryView.usageHint') }}</p>
      <section v-for="group in usageGroups" :key="group.key" class="usage-group" :data-test="`library-usage-group-${group.key}`">
        <strong>{{ group.label }} ({{ group.items.length }})</strong>
        <p v-if="group.items.length" class="tiny">{{ group.items.join('、') }}</p>
        <p v-else class="tiny muted">{{ $t('hmiLibraryView.none') }}</p>
      </section>
    </el-dialog>
    <el-dialog v-model="impactVisible" :title="$t('hmiVersioning.impactTitle', [impactItem?.name ?? ''])" width="min(900px, calc(100vw - 24px))" data-test="library-impact-dialog">
      <div v-loading="impactLoading">
        <el-alert v-if="impactError" :title="impactError" type="error" :closable="false" show-icon data-test="library-impact-error" />
        <template v-else-if="impact">
          <p class="tiny muted" data-test="library-impact-summary">{{ impactSummaryText }}</p>
          <p v-if="impact.item.hasUnpublishedChanges" class="tiny" data-test="library-impact-draft-note">{{ $t('hmiVersioning.impactDraftNote') }}</p>
          <el-alert v-for="(issue, index) in impact.issues" :key="index" :title="issue" type="warning" :closable="false" show-icon />
          <el-table :data="impact.screens" size="small" data-test="library-impact-screens" :empty-text="$t('hmiVersioning.impactEmpty')">
            <el-table-column prop="name" :label="$t('hmiVersioning.screen')" min-width="140" show-overflow-tooltip />
            <el-table-column :label="$t('hmiVersioning.versionChange')" min-width="110">
              <template #default="{ row }">{{ row.currentVersion != null ? `V${row.currentVersion}` : '—' }} → {{ row.targetVersion != null ? `V${row.targetVersion}` : '—' }}</template>
            </el-table-column>
            <el-table-column :label="$t('hmiVersioning.change')" min-width="150">
              <template #default="{ row }">
                <el-tag size="small" :type="impactStatusType(row.status)" :data-test="`library-impact-status-${row.id}`">{{ $t(`hmiVersioning.impactStatus_${row.status}`) }}</el-tag>
                <span v-if="row.indirect" class="tiny"> · {{ $t('hmiVersioning.indirectVia', [row.viaTemplates.join(', ')]) }}</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('hmiVersioning.affectedLayouts')" min-width="150" show-overflow-tooltip><template #default="{ row }">{{ row.layouts.join(', ') || '—' }}<template v-if="row.workstations.length"> · {{ row.workstations.join(', ') }}</template></template></el-table-column>
            <el-table-column :label="$t('hmiVersioning.preview')" width="100">
              <template #default="{ row }">
                <el-button size="small" :loading="previewLoadingId === row.id" :data-test="`library-impact-preview-${row.id}`" @click="openUpgradePreview(row)">{{ $t('hmiVersioning.preview') }}</el-button>
              </template>
            </el-table-column>
          </el-table>
          <section v-if="impact.templates.length" class="impact-templates">
            <strong>{{ $t('hmiVersioning.affectedTemplates') }}</strong>
            <p v-for="template in impact.templates" :key="template.key" class="tiny">{{ template.name }} ({{ template.key }}) · {{ template.screens.join(', ') || '—' }}</p>
          </section>
        </template>
      </div>
    </el-dialog>
    <el-dialog v-model="previewVisible" :title="$t('hmiVersioning.previewTitle', [preview?.name ?? ''])" width="min(1100px, calc(100vw - 24px))" top="3vh" destroy-on-close data-test="library-upgrade-preview">
      <div v-loading="previewLoading" class="upgrade-preview-body">
        <el-alert v-if="previewError" :title="previewError" type="error" :closable="false" show-icon />
        <template v-else-if="preview">
          <p class="tiny muted">{{ upgradePreviewContext }}</p>
          <ul v-if="preview.issues.length" class="upgrade-preview-issues"><li v-for="(issue, index) in preview.issues" :key="index" class="tiny">{{ issue.message }}</li></ul>
          <div v-if="preview.document" class="upgrade-preview-stage">
            <ScreenRuntime :preview-document="preview.document" :preview-name="preview.name" published-preview fill initial-zoom="fit" />
          </div>
        </template>
      </div>
    </el-dialog>
    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="library-load-error" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="library-action-error" />
    <p class="page-desc">{{ $t('hmiTemplateEditing.description') }}</p>
    <div v-if="loadError" class="toolbar"><el-button data-test="library-retry" @click="reload()">{{ $t('common.retry') }}</el-button></div>
    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('hmiLibraryView.builtSymbols')" name="builtin">
        <div class="gallery" data-test="builtin-gallery">
          <figure v-for="s in builtinSymbols" :key="s.key" :data-symbol="s.key"><div class="preview" :style="{ color: previewColor }" v-html="safeSvg(s.svg)" /><figcaption>{{ locale === 'en-US' ? s.nameEn : s.name }}<small>{{ s.key }}</small></figcaption></figure>
        </div>
        <div class="toolbar">
          <span class="tiny">{{ $t('hmiLibraryView.previewStatus') }}</span>
          <el-radio-group v-model="previewState" size="small" :aria-label="$t('hmiLibraryView.previewStatus')">
            <el-radio-button value="stopped">{{ $t('hmiLibraryView.stop') }}</el-radio-button>
            <el-radio-button value="running">{{ $t('hmiLibraryView.run') }}</el-radio-button>
            <el-radio-button value="alarm">{{ $t('hmiLibraryView.alarms') }}</el-radio-button>
            <el-radio-button value="unknown">{{ $t('hmiLibraryView.unknown') }}</el-radio-button>
          </el-radio-group>
        </div>
      </el-tab-pane>
      <el-tab-pane :label="$t('hmiLibraryView.userLibrary', [library.items.length])" name="user">
        <div class="toolbar library-filters">
          <el-input v-model="libraryFilter" clearable size="small" style="width: 220px" :placeholder="$t('hmiLibraryView.filterPlaceholder')" :aria-label="$t('hmiLibraryView.filterLabel')" data-test="library-filter" />
          <el-select v-model="libraryKind" size="small" style="width: 130px" :aria-label="$t('hmiLibraryView.typeFilter')" data-test="library-type-filter">
            <el-option :label="$t('hmiLibraryView.allTypes')" value="all" />
            <el-option :label="$t('hmiLibraryView.symbol')" value="symbol" />
            <el-option :label="$t('hmiLibraryView.template')" value="template" />
          </el-select>
          <span class="tiny muted">{{ $t('hmiLibraryView.filteredCount', [filteredItems.length, library.items.length]) }}</span>
        </div>
        <el-table v-loading="loading" :data="filteredItems" size="small" row-key="id" highlight-current-row data-test="library-items" :empty-text="libraryEmptyText" @row-click="selectRow">
          <el-table-column :label="$t('hmiLibraryView.preview')" width="90">
            <template #default="{ row }">
              <div v-if="row.kind === 'symbol'" class="preview small" v-html="safeSvg(row.svg)" />
              <div v-else-if="row.document" class="preview small template-thumb" data-test="library-template-thumb"><ScreenThumbnail :document="thumbnail(row.document)" /></div>
              <el-tag v-else class="tag-quiet" :type="undefined" size="small">{{ $t('hmiLibraryView.template') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="key" :label="$t('hmiLibraryView.key')" min-width="140" show-overflow-tooltip />
          <el-table-column prop="name" :label="$t('hmiLibraryView.name')" min-width="140" show-overflow-tooltip />
          <el-table-column prop="category" :label="$t('hmiLibraryView.category')" width="110" show-overflow-tooltip />
          <el-table-column :label="$t('hmiLibraryView.placeholders')" min-width="160" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.placeholders.join('、') }}</span></template></el-table-column>
          <el-table-column :label="$t('hmiLibraryView.edit2')" min-width="210" show-overflow-tooltip>
            <template #default="{ row }">
              <span class="tiny" :data-published-version="row.publishedVersion ?? 0" :data-unpublished-changes="row.hasUnpublishedChanges ? 'true' : 'false'">{{ revisionLabel(row) }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('hmiLibraryView.usedBy')" min-width="140">
            <template #default="{ row }">
              <el-button v-if="usageCount(row) > 0" link type="primary" size="small" :data-used-by="usageCount(row)" :data-test="`library-usage-${row.key}`" :title="row.usedBy?.join('、')" @click.stop="openUsage(row)">{{ $t('hmiLibraryView.referenceCount', [usageCount(row)]) }}</el-button>
              <span v-else class="tiny muted" data-used-by="0">{{ $t('hmiLibraryView.unused') }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('hmiLibraryView.actions')" width="230"><template #default="{ row }">
            <el-button size="small" :data-test="`library-impact-${row.key}`" @click.stop="openImpact(row)">{{ $t('hmiVersioning.impactAction') }}</el-button>
            <el-button size="small" :data-test="`library-versions-${row.key}`" @click.stop="openVersions(row)">{{ $t('hmiLibraryView.versions') }}</el-button>
            <el-button v-if="row.kind === 'template'" size="small" :data-test="`library-edit-${row.key}`" @click.stop="editTemplate(row)">{{ $t('hmiLibraryView.edit') }}</el-button>
            <el-button size="small" type="danger" :data-test="`library-delete-${row.key}`" @click.stop="remove(row)">{{ $t('hmiLibraryView.delete') }}</el-button>
          </template></el-table-column>
        </el-table>
        <div v-if="selectedItem" class="library-detail" data-test="library-detail">
          <div class="detail-head">
            <strong>{{ selectedItem.name }}</strong>
            <span class="tiny muted">{{ selectedItem.key }} · {{ selectedItem.kind === 'template' ? $t('hmiLibraryView.template') : $t('hmiLibraryView.symbol') }} · {{ selectedItem.category || $t('hmiLibraryView.uncategorized') }}</span>
            <span class="spacer" />
            <span class="tiny">{{ $t('hmiLibraryView.size') }}：{{ selectedItem.width }} × {{ selectedItem.height }}</span>
            <el-button link size="small" @click="selectedKey = ''">{{ $t('hmiLibraryView.clearSelection') }}</el-button>
          </div>
          <div class="detail-row">
            <span class="tiny muted">{{ $t('hmiLibraryView.placeholdersAndUsage') }}</span>
            <template v-if="selectedItem.kind === 'template' && selectedPlaceholderUsage.length">
              <el-tag v-for="use in selectedPlaceholderUsage" :key="use.placeholder" size="small" :class="{ 'tag-quiet': !use.nodes.length }" class="placeholder-use">
                {{ use.placeholder }}<template v-if="use.nodes.length">：{{ use.nodes.map(node => node.label).join('、') }}</template><template v-else>：{{ $t('hmiLibraryView.placeholderUnused') }}</template>
              </el-tag>
            </template>
            <span v-else class="tiny muted">{{ selectedItem.placeholders.length ? selectedItem.placeholders.join('、') : $t('hmiLibraryView.none') }}</span>
          </div>
          <div class="detail-row">
            <span class="tiny muted">{{ $t('hmiLibraryView.usageSummary') }}</span>
            <span class="tiny">{{ usageSummary(selectedItem) }}</span>
          </div>
        </div>
      </el-tab-pane>
      <el-tab-pane :label="$t('hmiComponent.managerTab')" name="components" lazy>
        <HmiComponentManagerPanel />
      </el-tab-pane>
    </el-tabs>
  </div>
  <el-dialog v-model="editVisible" :title="$t('hmiLibraryView.editTemplate', [editing?.name ?? ''])" width="96%" top="2vh" destroy-on-close
    :show-close="!editSaving" :close-on-click-modal="!editSaving" :close-on-press-escape="!editSaving" :before-close="handleEditClose" data-test="library-template-dialog">
    <el-alert v-if="editError" :title="editError" type="error" :closable="false" show-icon data-test="library-template-error" />
    <div class="toolbar" :inert="editSaving">
      <span class="tiny">{{ $t('hmiLibraryView.placeholders') }}</span>
      <el-tag v-for="p in placeholders" :key="p.tagId" closable size="small" :data-test="`placeholder-${p.key}`" @close="removePlaceholder(p)">{{ p.key }}</el-tag>
      <el-input v-model="newPlaceholder" size="small" style="width: 140px" :placeholder="$t('hmiLibraryView.newPlaceholder')" data-test="placeholder-new" @keyup.enter="addPlaceholder()" />
      <el-button size="small" @click="addPlaceholder()">{{ $t('hmiLibraryView.add') }}</el-button>
      <el-checkbox v-model="syncAfterSave" size="small" :disabled="editSaving" data-test="library-template-sync">{{ $t('designerEfficiency.syncInstancesOnSave') }}</el-checkbox>
      <span class="tiny muted">{{ $t('hmiTemplateEditing.bindingHint') }}</span>
    </div>
    <ScreenDesignerView v-if="editVisible && editDoc" :key="editKey" embedded :model-value="editDoc" :binding-tags="placeholderTags" :disabled="editSaving" @update:model-value="d => (editDoc = d)" @save="saveTemplate()" />
    <template #footer><el-button :disabled="editSaving" @click="requestCloseEdit()">{{ $t('hmiLibraryView.cancel') }}</el-button><el-button type="primary" :loading="editSaving" data-test="library-template-save" @click="saveTemplate()">{{ $t('hmiLibraryView.saveTemplate') }}</el-button></template>
  </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, defineAsyncComponent, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import ScreenDesignerView from './ScreenDesignerView.vue'
import ScreenThumbnail from '../components/ScreenThumbnail.vue'
import ScreenRuntime from '../components/ScreenRuntime.vue'
import type { ScreenThumbnail as ScreenThumbnailData } from '../api/screens'
import { hmiLibraryApi, type LibraryInput, type LibraryUpgradeImpact, type LibraryUpgradePreview, type LibraryUpgradeScreen, type LibraryVersion } from '../api/hmiLibrary'
import { errorMessage } from '../api/http'
import { useLibraryStore } from '../stores/library'
import { builtinSymbols, isaColors, sanitizeSvg, sanitizeSvgForRender } from '../screens/symbols'
import { cleanNode, type LibraryItem, type ScreenDocument } from '../screens/model'
import { diffTemplate, templatePlaceholderUsage, type TemplateBindingChange, type TemplateDiff } from '../screens/libraryDiff'
import { TemplateBindingError, templateFromEditor, templatePlaceholderInUse, templateToEditor, type TemplatePlaceholder } from '../screens/templateBindings'
import type { Tag } from '../types'
import { tr } from '../i18n'

// 扩展组件管理只在对应页签打开时需要，按需加载避免把上传/回滚界面塞进图库首屏。
const HmiComponentManagerPanel = defineAsyncComponent(() => import('../components/HmiComponentManagerPanel.vue'))
const { locale } = useI18n()
const library = useLibraryStore()
const tab = ref('builtin'), previewState = ref<keyof typeof isaColors>('running'), loadError = ref(''), actionError = ref(''), loading = ref(true)
const previewColor = computed(() => isaColors[previewState.value])
const svgInput = ref<HTMLInputElement>(), jsonInput = ref<HTMLInputElement>()
// 列表与对比预览的 SVG 来自服务端（含历史版本），渲染前再过一次白名单，不假定它们都经过导入清洗。
function safeSvg(svg: string | null | undefined): string { return sanitizeSvgForRender(svg) ?? '' }
function thumbnail(document: ScreenDocument): ScreenThumbnailData {
  return { width: document.width, height: document.height, background: document.background || '#101b2d', truncated: false, nodes: document.nodes }
}

async function guard(fn: () => Promise<unknown>, fallback: string, target: { value: string } = actionError): Promise<boolean> {
  target.value = ''
  try { await fn(); target.value = ''; return true } catch (e) { target.value = errorMessage(e, fallback); return false }
}
function toInput(x: LibraryItem): LibraryInput { return { key: x.key, name: x.name, category: x.category, kind: x.kind, svg: x.svg, document: x.document, placeholders: x.placeholders, width: x.width, height: x.height } }

async function importSvg(ev: Event): Promise<void> {
  const files = [...((ev.target as HTMLInputElement).files ?? [])]; (ev.target as HTMLInputElement).value = ''; actionError.value = ''
  if (loadError.value) { actionError.value = tr('designReview2.libraryMustReload'); return }
  const items: LibraryInput[] = []
  for (const f of files) {
    try {
      const svg = sanitizeSvg(await f.text())
      const vb = /viewBox="([\d.\s-]+)"/.exec(svg)?.[1]?.split(/\s+/).map(Number)
      const base = (f.name.replace(/\.svg$/i, '').toLowerCase().replace(/[^a-z0-9_-]/g, '-').replace(/^[^a-z]+/, '') || 'symbol').slice(0, 60)
      // 文件名归一化后可能撞键（Pump 1.svg 与 pump-1.svg）：同一批内加序号，不让后一个顶掉前一个
      let key = base
      for (let n = 2; items.some(x => x.key === key); n++) key = `${base}-${n}`
      items.push({ key, name: f.name.replace(/\.svg$/i, '').slice(0, 100), category: tr('hmiLibraryView.custom'), kind: 'symbol', svg,
        width: Math.min(400, Math.max(16, vb?.[2] ?? 100)), height: Math.min(400, Math.max(16, vb?.[3] ?? 100)) })
    } catch (e) { actionError.value = `${f.name}：${(e as Error).message}`; return }
  }
  const accepted = await confirmOverwrite(items)
  if (accepted?.length && await guard(async () => { const r = await hmiLibraryApi.import(accepted); ElMessage.success(tr('hmiLibraryView.importedAddedOverwritten', [r.added, r.updated])) }, tr('hmiLibraryView.importFailed'))) await showImported()
}
async function importJson(ev: Event): Promise<void> {
  const file = (ev.target as HTMLInputElement).files?.[0]; (ev.target as HTMLInputElement).value = ''; if (!file) return
  actionError.value = ''
  if (loadError.value) { actionError.value = tr('designReview2.libraryMustReload'); return }
  let items: LibraryInput[]
  try { const parsed = JSON.parse(await file.text()); items = (Array.isArray(parsed) ? parsed : parsed.items) as LibraryInput[]; if (!Array.isArray(items)) throw new Error(tr('hmiLibraryView.invalidFormat')) }
  catch (e) { actionError.value = tr('hmiLibraryView.invalidFile', [(e as Error).message]); return }
  for (const x of items) if (x.kind === 'symbol' && x.svg) { try { x.svg = sanitizeSvg(x.svg) } catch { actionError.value = tr('hmiLibraryView.invalidSvg', [x.key]); return } }
  const accepted = await confirmOverwrite(items)
  if (accepted?.length && await guard(async () => { const r = await hmiLibraryApi.import(accepted); ElMessage.success(tr('hmiLibraryView.importedAddedOverwritten', [r.added, r.updated])) }, tr('hmiLibraryView.importFailed'))) await showImported()
}
async function showImported(): Promise<void> {
  try { await library.reload(); tab.value = 'user' } catch (e) { actionError.value = errorMessage(e, tr('hmiLibraryView.listFailed')) }
}

interface CompareRow {
  key: string; name: string; kind: 'symbol' | 'template'; revision: number; fileRevision?: number
  oldSvg: string | null; newSvg: string | null
  oldDocument: ScreenDocument | null; newDocument: ScreenDocument | null
  diff: TemplateDiff | null
  skip: boolean
}
const compareVisible = ref(false)
const compareRows = ref<CompareRow[]>([])
const compareNewCount = ref(0)
let compareResolve: ((result: LibraryInput[] | null) => void) | null = null
let compareItems: LibraryInput[] = []
const includedCompareCount = computed(() => compareRows.value.filter(row => !row.skip).length)
function stampRevision(item: LibraryInput): LibraryInput {
  const current = library.items.find(row => row.key === item.key)
  return { ...item, revision: current?.revision ?? 0 }
}
function confirmOverwrite(items: LibraryInput[]): Promise<LibraryInput[] | null> {
  const rows: CompareRow[] = items.flatMap(item => {
    const current = library.items.find(row => row.key === item.key)
    if (!current) return []
    const oldDocument = current.kind === 'template' ? current.document ?? null : null
    const newDocument = item.kind === 'template' ? item.document ?? null : null
    return [{
      key: item.key, name: current.name, kind: current.kind, revision: current.revision, fileRevision: item.revision,
      oldSvg: current.kind === 'symbol' ? current.svg : null,
      newSvg: item.kind === 'symbol' ? item.svg ?? null : null,
      oldDocument, newDocument,
      diff: current.kind === 'template' && item.kind === 'template'
        ? diffTemplate(oldDocument, current.placeholders ?? [], newDocument, item.placeholders ?? [])
        : null,
      skip: false
    }]
  })
  if (!rows.length) return Promise.resolve(items.map(stampRevision))
  compareRows.value = rows
  compareNewCount.value = items.filter(item => !rows.some(row => row.key === item.key)).length
  compareItems = items
  compareVisible.value = true
  return new Promise(resolve => { compareResolve = resolve })
}
function acceptCompare(): void {
  const resolve = compareResolve
  compareResolve = null
  const skipped = new Set(compareRows.value.filter(row => row.skip).map(row => row.key))
  const accepted = compareItems.filter(item => !skipped.has(item.key)).map(stampRevision)
  compareVisible.value = false
  resolve?.(accepted)
}
function cancelCompare(): void {
  const resolve = compareResolve
  compareResolve = null
  compareVisible.value = false
  resolve?.(null)
}
function slotLabel(slot: string): string {
  const [kind, detail] = slot.split(':')
  const labels: Record<string, string> = {
    input: tr('hmiLibraryView.bindingSlotInput'),
    alarm: tr('hmiLibraryView.bindingSlotAlarm'),
    action: tr('hmiLibraryView.bindingSlotAction'),
    animation: tr('hmiLibraryView.bindingSlotAnimation'),
    command: tr('hmiLibraryView.bindingSlotCommands'),
    tags: tr('hmiLibraryView.bindingSlotTags')
  }
  const base = labels[kind] ?? kind
  return detail ? `${base} ${detail}` : base
}
function bindingChangeText(change: TemplateBindingChange): string {
  return tr('hmiLibraryView.bindingChangeLine', [change.nodeId, slotLabel(change.slot), change.from ?? tr('hmiLibraryView.bindingNone'), change.to ?? tr('hmiLibraryView.bindingNone')])
}
function exportLibrary(): void {
  const blob = new Blob([JSON.stringify({ format: 1, items: library.items.map(item => ({ ...toInput(item), revision: item.revision })) }, null, 2)], { type: 'application/json' })
  const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = 'scada-hmi-library.json'; a.click(); URL.revokeObjectURL(a.href)
}

const versionsVisible = ref(false), versions = ref<LibraryVersion[]>([]), versionItem = ref<LibraryItem | null>(null)
const impactVisible = ref(false), impactLoading = ref(false), impactError = ref(''), impact = ref<LibraryUpgradeImpact | null>(null), impactItem = ref<LibraryItem | null>(null)
let impactToken = 0
async function openImpact(row: LibraryItem): Promise<void> {
  const token = ++impactToken
  impactItem.value = row; impact.value = null; impactError.value = ''; impactVisible.value = true; impactLoading.value = true
  try {
    const result = await hmiLibraryApi.upgradeImpact(row.id)
    if (token === impactToken && impactVisible.value) impact.value = result
  } catch (e) {
    if (token === impactToken) impactError.value = errorMessage(e, tr('hmiVersioning.impactFailed'))
  } finally {
    if (token === impactToken) impactLoading.value = false
  }
}
function impactStatusType(status: string): 'success' | 'warning' | 'danger' | 'info' {
  return status === 'upToDate' ? 'success' : status === 'upgradeAvailable' ? 'warning' : status === 'requiresRepublish' ? 'danger' : 'info'
}
const impactSummaryText = computed(() => {
  const data = impact.value
  if (!data) return ''
  const targetVersion = data.item.targetVersion != null ? `V${data.item.targetVersion}` : '—'
  return tr('hmiVersioning.impactSummary', [targetVersion, data.summary.affectedScreens, data.summary.upgradeAvailable, data.summary.upToDate, data.summary.requiresRepublish, data.summary.layouts, data.summary.workstations])
})
const upgradePreviewContext = computed(() => {
  const data = preview.value
  if (!data) return ''
  const published = data.publishedRevision != null ? `V${data.publishedRevision}` : '—'
  const target = data.targetVersion != null ? `V${data.targetVersion}` : '—'
  const origin = data.fromDraft ? tr('hmiVersioning.previewFromDraft') : tr('hmiVersioning.previewFromPublished', [published])
  return `${origin} · ${tr('hmiVersioning.previewTarget', [target])}`
})
const previewVisible = ref(false), previewLoading = ref(false), previewError = ref(''), preview = ref<LibraryUpgradePreview | null>(null), previewLoadingId = ref<number | null>(null)
async function openUpgradePreview(row: LibraryUpgradeScreen): Promise<void> {
  const item = impactItem.value
  if (!item) return
  previewLoadingId.value = row.id; previewError.value = ''; preview.value = null; previewVisible.value = true; previewLoading.value = true
  try { preview.value = await hmiLibraryApi.upgradePreview(item.id, row.id) }
  catch (e) { previewError.value = errorMessage(e, tr('hmiVersioning.previewFailed')) }
  finally { previewLoading.value = false; previewLoadingId.value = null }
}
const versionsItemId = ref<number | null>(null), versionsLoading = ref(false), versionsError = ref('')
const publishNote = ref(''), versionSaving = ref(false)
let versionsToken = 0
const versionRows = computed(() => versionItem.value && versionsItemId.value === versionItem.value.id ? versions.value : [])
const versionReady = computed(() => !!versionItem.value && versionsItemId.value === versionItem.value.id && !versionsLoading.value && !versionsError.value)
const versionsEmptyText = computed(() => versionsLoading.value ? '' : versionsError.value ? versionsError.value : tr('hmiLibraryView.noVersionsYet'))
function resetVersions(): void {
  versionsToken++
  versions.value = []; versionsItemId.value = null; versionsError.value = ''; versionsLoading.value = false
}
async function openVersions(row: LibraryItem): Promise<void> {
  resetVersions()
  versionItem.value = row; publishNote.value = ''; versionsVisible.value = true
  await loadVersions(row)
}
async function loadVersions(item: LibraryItem | null): Promise<void> {
  if (!item) return
  const token = ++versionsToken
  versionsLoading.value = true; versionsError.value = ''; versions.value = []; versionsItemId.value = null
  try {
    const rows = await hmiLibraryApi.versions(item.id)
    if (token !== versionsToken || versionItem.value?.id !== item.id) return
    versions.value = rows; versionsItemId.value = item.id
  } catch (e) {
    if (token !== versionsToken || versionItem.value?.id !== item.id) return
    versionsError.value = errorMessage(e, tr('hmiLibraryView.versionLoadFailed'))
  } finally {
    if (token === versionsToken) versionsLoading.value = false
  }
}
function retryVersions(): void { if (versionItem.value) void loadVersions(versionItem.value) }
async function syncVersionItem(): Promise<void> {
  await library.reload()
  if (!versionItem.value) return
  const fresh = library.items.find(item => item.id === versionItem.value?.id)
  if (fresh) versionItem.value = fresh
}
async function publishVersion(): Promise<void> {
  const item = versionItem.value
  if (!item || versionSaving.value) return
  versionSaving.value = true
  try {
    const result = await hmiLibraryApi.publish(item.id, item.revision, publishNote.value)
    if (versionItem.value?.id !== item.id) {
      try { await library.reload() } catch { /* 保留已打开条目的状态 */ }
      return
    }
    versionItem.value = result.item
    ElMessage.success(result.unchanged ? tr('hmiLibraryView.versionUnchanged') : tr('hmiLibraryView.versionPublished', [result.version.version]))
    publishNote.value = ''
    await syncVersionItem()
    await loadVersions(versionItem.value)
  } catch (e) { actionError.value = errorMessage(e, tr('hmiLibraryView.saveFailed')) }
  finally { versionSaving.value = false }
}
async function restoreVersion(row: LibraryVersion): Promise<void> {
  const item = versionItem.value
  if (!item || versionSaving.value || !versionReady.value || versionsItemId.value !== item.id) return
  try {
    await ElMessageBox.confirm(tr('hmiLibraryView.restoreConfirm', [item.name, row.version, item.revision]), tr('hmiLibraryView.restore'), {
      type: 'warning', confirmButtonText: tr('hmiLibraryView.restoreConfirmButton'), cancelButtonText: tr('hmiLibraryView.cancel')
    })
  } catch { return }
  versionSaving.value = true
  try {
    const result = await hmiLibraryApi.restore(item.id, row.version, item.revision)
    if (versionItem.value?.id !== item.id) {
      try { await library.reload() } catch { /* 保留已打开条目的状态 */ }
      return
    }
    versionItem.value = result.item
    ElMessage.success(tr('hmiLibraryView.restoredVersion', [row.version]))
    await syncVersionItem()
    await loadVersions(versionItem.value)
  } catch (e) {
    actionError.value = errorMessage(e, tr('hmiLibraryView.saveFailed'))
    try {
      await syncVersionItem()
      if (versionItem.value?.id === item.id) await loadVersions(versionItem.value)
    } catch { /* 保留原始错误，避免刷新失败覆盖提示 */ }
  } finally { versionSaving.value = false }
}

const libraryFilter = ref(''), libraryKind = ref<'all' | 'symbol' | 'template'>('all'), selectedKey = ref('')
const filteredItems = computed(() => {
  const query = libraryFilter.value.trim().toLowerCase()
  return library.items.filter(item => {
    if (libraryKind.value !== 'all' && item.kind !== libraryKind.value) return false
    if (!query) return true
    return [item.name, item.key, item.category].some(value => (value ?? '').toLowerCase().includes(query))
  })
})
const libraryEmptyText = computed(() => {
  if (loadError.value && !library.items.length) return loadError.value
  if (library.items.length && !filteredItems.value.length) return tr('hmiLibraryView.noFilteredItems')
  return tr('hmiLibraryView.noUserSymbolsTemplatesYet')
})
function selectRow(row: LibraryItem): void { selectedKey.value = row.key }
const selectedItem = computed(() => selectedKey.value ? library.items.find(item => item.key === selectedKey.value) ?? null : null)
const selectedPlaceholderUsage = computed(() => selectedItem.value?.kind === 'template'
  ? templatePlaceholderUsage(selectedItem.value.document, selectedItem.value.placeholders ?? []) : [])
function usageCount(row: LibraryItem): number { return row.usedBy?.length ?? 0 }
function revisionLabel(row: LibraryItem): string {
  const base = `r${row.revision} · ${row.updatedBy}`
  if (!row.publishedVersion) return `${base} · ${tr('hmiLibraryView.unpublished')}`
  const published = tr('hmiLibraryView.publishedVersion', [row.publishedVersion])
  return row.hasUnpublishedChanges ? `${base} · ${published} · ${tr('hmiLibraryView.hasUnpublishedChanges')}` : `${base} · ${published}`
}
const usageVisible = ref(false), usageItem = ref<LibraryItem | null>(null)
const usageGroups = computed(() => {
  const item = usageItem.value
  if (!item) return []
  const usage = item.usage
  if (!usage) return [{ key: 'usedBy', label: tr('hmiLibraryView.usageGroupUsedBy'), items: item.usedBy ?? [] }]
  const groups: { key: string; label: string; items: string[] }[] = []
  if (item.kind === 'template') {
    groups.push({ key: 'draftScreens', label: tr('hmiLibraryView.usageGroupDraftScreens'), items: usage.draftScreens ?? [] })
    groups.push({ key: 'pinnedReferences', label: tr('hmiLibraryView.usageGroupPinned'), items: (usage.pinnedReferences ?? []).map(ref => ref.scope === 'published'
      ? tr('hmiLibraryView.usagePinnedPublished', [ref.screen, ref.version])
      : tr('hmiLibraryView.usagePinnedDraft', [ref.screen, ref.version])) })
    groups.push({ key: 'republishScreens', label: tr('hmiLibraryView.usageGroupRepublish'), items: usage.republishScreens ?? [] })
  } else {
    groups.push({ key: 'draftScreens', label: tr('hmiLibraryView.usageGroupDraftScreens'), items: usage.draftScreens ?? [] })
    groups.push({ key: 'templateUsers', label: tr('hmiLibraryView.usageGroupTemplates'), items: usage.templateUsers ?? [] })
    groups.push({ key: 'republishScreens', label: tr('hmiLibraryView.usageGroupRepublish'), items: usage.republishScreens ?? [] })
  }
  return groups
})
function openUsage(row: LibraryItem): void { usageItem.value = row; usageVisible.value = true }
function usageSummary(item: LibraryItem): string {
  const usage = item.usage
  if (!item.usedBy?.length) return tr('hmiLibraryView.usageSummaryNone')
  if (!usage) return tr('hmiLibraryView.usageSummaryUsedBy', [item.usedBy.length])
  const parts: string[] = []
  if (usage.draftScreens?.length) parts.push(tr('hmiLibraryView.usageSummaryDraft', [usage.draftScreens.length]))
  if (usage.pinnedReferences?.length) parts.push(tr('hmiLibraryView.usageSummaryPinned', [usage.pinnedReferences.length]))
  if (item.kind === 'symbol' && usage.templateUsers?.length) parts.push(tr('hmiLibraryView.usageSummaryTemplates', [usage.templateUsers.length]))
  if (usage.republishScreens?.length) parts.push(tr('hmiLibraryView.usageSummaryRepublish', [usage.republishScreens.length]))
  return parts.length ? parts.join(' · ') : tr('hmiLibraryView.usageSummaryNone')
}
async function remove(row: LibraryItem): Promise<void> {
  try { await ElMessageBox.confirm(tr('hmiLibraryView.deleteRefusedIfReferencedBy', [row.name]), tr('hmiLibraryView.delete'), { type: 'warning' }) } catch { return }
  if (await guard(() => hmiLibraryApi.remove(row.id), tr('hmiLibraryView.deleteFailed'))) {
    if (selectedKey.value === row.key) selectedKey.value = ''
    try { await library.reload() } catch (e) { actionError.value = errorMessage(e, tr('hmiLibraryView.listFailed')) }
  }
}

// IDs are allocated once, never reused: removing a placeholder must not retarget bindings or undo history.
const editVisible = ref(false), editSaving = ref(false), editError = ref(''), editing = ref<LibraryItem | null>(null), editDoc = ref<ScreenDocument | null>(null), editKey = ref(0)
const placeholders = ref<TemplatePlaceholder[]>([]), newPlaceholder = ref(''), editBaseline = ref(''), syncAfterSave = ref(true)
let nextPlaceholderId = -1
const allocatePlaceholder = (key: string): TemplatePlaceholder => ({ key, tagId: nextPlaceholderId-- })
const placeholderTags = computed<Tag[]>(() => placeholders.value.map(p => ({
  id: p.tagId, name: p.key, writable: true, unit: '', deviceId: null, kind: 'Physical', expression: '', calculationEnabled: false,
  calculationIntervalMs: 1000, inputMaxAgeMs: 1000, calculationRevision: 0, area: 'HoldingRegister', address: 0, dbNumber: 0,
  bitOffset: 0, nodeId: '', dataType: 'Double', textLength: 0, scale: 1, offset: 0, archiveMode: 'None', deadband: 0, archivePeriodSec: 60
})))
function editSnapshot(): string { return JSON.stringify({ doc: editDoc.value, placeholders: placeholders.value.map(p => p.key) }) }
const editDirty = computed(() => editVisible.value && editBaseline.value !== '' && editSnapshot() !== editBaseline.value)
async function confirmDiscardEdit(): Promise<boolean> {
  if (!editDirty.value) return true
  try {
    await ElMessageBox.confirm(tr('hmiLibraryView.discardChangesConfirm'), tr('hmiLibraryView.unsavedChanges'), {
      type: 'warning', confirmButtonText: tr('hmiLibraryView.discardChanges'), cancelButtonText: tr('hmiLibraryView.continueEditing')
    })
    return true
  } catch { return false }
}
async function handleEditClose(done: () => void): Promise<void> {
  if (editSaving.value) return
  if (await confirmDiscardEdit()) done()
}
async function requestCloseEdit(): Promise<void> {
  if (editSaving.value) return
  if (await confirmDiscardEdit()) editVisible.value = false
}
function templateError(error: unknown): string {
  return error instanceof TemplateBindingError ? tr('hmiTemplateEditing.invalidBinding', [error.nodeId, error.binding]) : errorMessage(error, tr('hmiLibraryView.saveFailed'))
}
function editTemplate(row: LibraryItem): void {
  if (editSaving.value) return
  if (!row.document) { actionError.value = tr('hmiTemplateEditing.missingDocument'); return }
  const bindings = row.placeholders.map(allocatePlaceholder)
  try {
    const doc = templateToEditor(JSON.parse(JSON.stringify(row.document)) as ScreenDocument, bindings)
    editing.value = row; placeholders.value = bindings; newPlaceholder.value = ''; actionError.value = ''; syncAfterSave.value = true
    editError.value = ''; editDoc.value = doc; editKey.value++
    editBaseline.value = editSnapshot()
    editVisible.value = true
  } catch (error) { actionError.value = templateError(error) }
}
function addPlaceholder(): void {
  if (editSaving.value) return
  const p = newPlaceholder.value.trim()
  if (!/^[a-zA-Z][a-zA-Z0-9_-]{0,63}$/.test(p) || placeholders.value.some(placeholder => placeholder.key === p)) { editError.value = tr('hmiLibraryView.placeholdersMustUniqueKeysStarting'); return }
  placeholders.value.push(allocatePlaceholder(p)); newPlaceholder.value = ''; editError.value = ''
}
function removePlaceholder(placeholder: TemplatePlaceholder): void {
  if (editSaving.value) return
  if (editDoc.value && templatePlaceholderInUse(editDoc.value, placeholder)) { editError.value = tr('hmiTemplateEditing.placeholderInUse', [placeholder.key]); return }
  placeholders.value = placeholders.value.filter(p => p.tagId !== placeholder.tagId); editError.value = ''
}
async function saveTemplate(): Promise<void> {
  const row = editing.value, doc = editDoc.value; if (editSaving.value || !row || !doc) return
  editSaving.value = true; editError.value = ''
  try {
    const converted = templateFromEditor(doc, placeholders.value), nodes = converted.nodes.map(cleanNode)
    const width = Math.max(16, ...nodes.map(n => n.x + n.width)), height = Math.max(16, ...nodes.map(n => n.y + n.height))
    const r = await hmiLibraryApi.update(row.id, { ...toInput(row), placeholders: placeholders.value.map(p => p.key), width, height, revision: row.revision, document: { ...converted, nodes } })
    ElMessage.success(r.usedBy.length ? tr('hmiTemplateEditing.savedAffected', [r.usedBy.join('、')]) : tr('hmiLibraryView.saved'))
    if (syncAfterSave.value) {
      try {
        const synced = await hmiLibraryApi.syncInstances(row.id)
        if (synced.instanceCount > 0) ElMessage.success(tr('designerEfficiency.syncedInstances', [synced.screens.length, synced.instanceCount]))
      } catch (error) { actionError.value = errorMessage(error, tr('designerEfficiency.syncInstancesFailed')) }
    }
    editBaseline.value = ''
    editVisible.value = false
    try { await library.reload() } catch (error) { actionError.value = errorMessage(error, tr('hmiLibraryView.listFailed')) }
  } catch (error) { editError.value = templateError(error) }
  finally { editSaving.value = false }
}
function reload(): void {
  loading.value = true
  library.reload().then(() => { loadError.value = '' }).catch(e => { loadError.value = errorMessage(e, tr('hmiLibraryView.listFailed')) }).finally(() => { loading.value = false })
}
onMounted(reload)
</script>

<style scoped>
.gallery { display: grid; grid-template-columns: repeat(auto-fill, minmax(120px, 1fr)); gap: 10px; background: #2b3138; padding: 12px; border-radius: 6px; }
figure { margin: 0; text-align: center; color: #dee2e6; font-size: 12px; }
figcaption small { display: block; color: #adb5bd; font-size: 10px; }
.preview { height: 70px; } .preview :deep(svg) { height: 100%; width: 100%; }
.compare-row { margin-top: 12px; padding: 10px; border: 1px solid var(--scada-border); border-radius: 6px; }
.compare-row.skipped { opacity: .6; }
.compare-head { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-bottom: 8px; }
.compare-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
.compare-grid .preview { background: #2b3138; border-radius: 4px; }
.compare-grid :deep(.screen-thumbnail) { width: 100%; height: 120px; border: 0; background: #2b3138; }
.diff-summary { margin-top: 8px; border-top: 1px solid var(--scada-border); padding-top: 6px; }
.diff-line { margin: 2px 0; font-size: 12px; }
.diff-label { color: var(--scada-text-muted); margin-right: 4px; }
.diff-bindings { margin: 2px 0 0; padding-left: 18px; }
.compare-count { margin-right: 8px; }
.usage-group { margin-top: 10px; } .usage-group p { margin: 4px 0 0; }
.library-filters { margin-bottom: 8px; flex-wrap: wrap; }
.preview.small { height: 36px; background: #2b3138; color: #adb5bd; border-radius: 4px; }
.template-thumb { display: flex; align-items: center; justify-content: center; overflow: hidden; }
.template-thumb :deep(.screen-thumbnail) { width: 100%; height: 100%; border: 0; border-radius: 4px; }
.library-detail { margin-top: 10px; padding: 10px; border: 1px solid var(--scada-border); border-radius: 6px; display: grid; gap: 6px; }
.detail-head { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.detail-row { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.placeholder-use { max-width: 100%; }
.impact-templates { margin-top: 10px; display: grid; gap: 4px; }
.upgrade-preview-body { display: grid; gap: 8px; min-height: 200px; }
.upgrade-preview-issues { margin: 0; padding-left: 18px; color: var(--scada-warning); }
.upgrade-preview-stage { height: min(70vh, 720px); min-height: 320px; display: flex; flex-direction: column; border: 1px solid var(--scada-border); border-radius: 6px; overflow: hidden; }
</style>
