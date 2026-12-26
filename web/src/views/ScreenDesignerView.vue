<template>
  <div class="designer" v-loading="loading" :class="{ busy, embedded }">
    <div class="designer-toolbar" :inert="busy">
      <div class="mobile-panel-tools">
        <el-tooltip :content="$t('screenDesignerView.componentPanel')">
          <el-button
            :icon="MenuIcon" :aria-label="$t('screenDesignerView.componentPanel')" aria-controls="designer-component-panel"
            :aria-pressed="mobilePanel === 'palette'" data-test="toggle-component-panel"
            @click="mobilePanel = mobilePanel === 'palette' ? null : 'palette'" />
        </el-tooltip>
        <el-tooltip :content="$t('screenDesignerView.propertyPanel')">
          <el-button
            :icon="Setting" :aria-label="$t('screenDesignerView.propertyPanel')" aria-controls="designer-property-panel"
            :aria-pressed="mobilePanel === 'properties'" data-test="toggle-property-panel"
            @click="mobilePanel = mobilePanel === 'properties' ? null : 'properties'" />
        </el-tooltip>
      </div>
      <template v-if="!embedded"><el-button @click="router.push('/screens')">{{ $t('screenDesignerView.screens') }}</el-button>
        <el-button :disabled="!publishedRevision || !!loadError" data-test="designer-open-runtime" @click="router.push(runtimePath)">{{ $t(returnToRuntime ? 'screenDesignerView.returnToRuntime' : 'screenDesignerView.openRuntime') }}</el-button>
        <el-input v-model="name" :disabled="busy" :aria-label="$t('screenDesignerView.screenName')" maxlength="100" style="width: 180px" @change="commit" />
        <el-select v-model="areaId" :clearable="canClearArea" :disabled="busy" :placeholder="$t('screensView.crossArea')" :aria-label="$t('screensView.area')" style="width: 140px" data-test="designer-screen-area" @change="commit">
          <el-option v-for="area in screenAreas" :key="area.id" :label="area.name" :value="area.id" />
        </el-select>
        <el-tag :class="{ 'tag-quiet': !dirty }" :type="dirty ? 'warning' : undefined" size="small">{{ dirty ? $t('screenDesignerView.unsaved') : $t('screenDesignerView.saved') }}</el-tag>
        <span class="revision">{{ $t('screenDesignerView.draftRPublished', [revision, publishedRevision ? `r${publishedRevision}` : $t('screenDesignerView.none')]) }}</span></template>
      <strong v-else>{{ $t('screenDesignerView.deviceFaceplateTemplate') }} <small class="muted">{{ $t('screenDesignerView.templateBindingHint') }}</small></strong>
      <span class="spacer" />
      <el-button :disabled="!history.canUndo" @click="undo">{{ $t('screenDesignerView.undo') }}</el-button><el-button :disabled="!history.canRedo" @click="redo">{{ $t('screenDesignerView.redo') }}</el-button>
      <template v-if="!embedded"><el-button @click="validate">{{ $t('screenDesignerView.validate') }}</el-button><el-button @click="previewVisible = true">{{ $t('screenDesignerView.preview') }}</el-button>
        <el-button :disabled="busy || loading" data-test="designer-tag-replace" @click="tagReplaceVisible = true">{{ $t('designerEfficiency.tagReplace') }}</el-button>
        <el-button :disabled="busy || loading" data-test="designer-device-template" @click="deviceTemplateVisible = true">{{ $t('designerEfficiency.deviceTemplate') }}</el-button>
        <el-button :disabled="busy || loading" data-test="designer-resolution" @click="resolutionVisible = true">{{ $t('designerEfficiency.resolution') }}</el-button>
        <el-button :disabled="busy || loading" data-test="designer-performance" @click="performanceVisible = true">{{ $t('designerEfficiency.performance') }}</el-button>
        <el-button v-if="!loading && !loadError" :disabled="busy" data-test="designer-version-history" @click="versionsVisible = true">{{ $t('screenVersions.title') }}</el-button>
        <el-button :loading="busy" @click="save">{{ $t('screenDesignerView.saveDraft') }}</el-button>
        <el-tooltip :content="$t('screenDesignerView.unsavedChangesAreSavedBeforePublishing')" placement="bottom" :show-after="200">
          <el-button type="primary" :loading="busy" data-test="designer-publish" @click="publish">{{ $t('screenDesignerView.publish') }}</el-button>
        </el-tooltip></template>
    </div>
    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="designer-action-error" />
    <el-alert v-if="rollbackSucceeded" :title="$t('screenVersions.rollbackSuccess')" type="success" :closable="false" show-icon data-test="designer-rollback-success" />
    <el-alert v-if="rollbackWarning" :title="rollbackWarning" type="warning" :closable="false" show-icon data-test="designer-rollback-warning" />
    <el-alert v-if="recoverableDraft" :title="$t('screenDesignerView.localDraftFound', [formatTime(recoverableDraft.draft.savedAt)])" type="warning" :closable="false" show-icon data-test="designer-local-recovery">
      <p v-if="draftBaseChanged" class="draft-conflict">{{ $t('screenDesignerView.localDraftChanged') }}</p>
      <el-button size="small" :disabled="busy" data-test="restore-local-draft" @click="restoreLocalDraft">{{ $t('screenDesignerView.restoreLocalDraft') }}</el-button>
      <el-button size="small" :disabled="busy" data-test="discard-local-draft" @click="discardLocalDraft">{{ $t('screenDesignerView.discardLocalDraft') }}</el-button>
    </el-alert>
    <el-alert v-if="draftError" :title="draftError" type="warning" :closable="false" show-icon data-test="designer-backup-error" />
    <el-alert v-if="guardError" :title="guardError" type="warning" :closable="false" show-icon data-test="designer-guard-error" />
    <el-alert v-else-if="library.error" :title="library.error" type="error" :closable="false" show-icon data-test="designer-library-error">
      <el-button link type="primary" data-test="designer-library-retry" @click="library.ensure()">{{ $t('screenDesignerView.retryLibrary') }}</el-button>
    </el-alert>
    <div v-if="!loadError" class="designer-body" :inert="busy">
      <button v-if="mobilePanel" class="panel-scrim" :aria-label="$t('screenDesignerView.closePanel')" data-test="close-designer-panel" @click="mobilePanel = null" />
      <aside id="designer-component-panel" ref="palettePanel" class="palette" :class="{ 'mobile-open': mobilePanel === 'palette' }" tabindex="-1" :aria-label="$t('screenDesignerView.componentPanel')" @keydown="trapPanelFocus" @keydown.esc="onPanelEscape">
        <div class="mobile-panel-head">
          <strong>{{ $t('screenDesignerView.componentPanel') }}</strong>
          <el-button class="mobile-panel-close" :icon="Close" circle size="small" :aria-label="$t('screenDesignerView.closePanel')" data-test="close-component-panel" @click="mobilePanel = null" />
        </div>
        <div class="palette-tabs" role="tablist">
          <button type="button" role="tab" data-test="designer-tab-components" :aria-selected="paletteTab === 'components'" @click="paletteTab = paletteTab === 'components' ? 'both' : 'components'">{{ $t('screenUx.components') }}</button>
          <button type="button" role="tab" data-test="designer-tab-layers" :aria-selected="paletteTab === 'layers'" @click="paletteTab = paletteTab === 'layers' ? 'both' : 'layers'">{{ $t('screenUx.layers') }}</button>
        </div>
        <div v-show="paletteTab !== 'layers'" class="palette-pane">
        <el-input v-model="componentQuery" type="search" clearable :aria-label="$t('screenDesignerView.searchComponents')" :placeholder="$t('screenDesignerView.searchComponents')" />
        <p v-if="componentQuery.trim()" class="search-summary" role="status">{{ $t('screenDesignerView.searchCount', [componentCount, componentTotal]) }}</p>
        <p v-if="!componentCount" class="search-summary">{{ $t('screenDesignerView.noComponents') }}</p>
        <div v-if="filteredPalette.length" class="section-title">{{ $t('screenDesignerView.industrialElements') }} <small>{{ $t('screenDesignerView.dragOntoCanvasOrClickToAdd') }}</small></div>
        <div v-if="filteredPalette.length" class="palette-grid"><button v-for="item in filteredPalette" :key="item.type" draggable="true" :data-palette="item.type"
          @dragstart="startPaletteDrag(item.type, $event)" @click="add(item.type)"><PalettePreview :type="item.type" :background="document.background" />{{ item.label }}</button></div>
        <template v-if="!componentQuery.trim() || filteredCustomComponents.length">
          <div class="section-title">{{ $t('hmiComponent.customPalette') }} <small>{{ $t('hmiComponent.customPaletteHint') }}</small></div>
          <div v-if="filteredCustomComponents.length" class="hmi-component-grid" data-test="hmi-component-palette">
            <button v-for="pkg in filteredCustomComponents" :key="pkg.id" draggable="true" :data-hmi-component="pkg.id"
              :data-hmi-component-version="pkg.version" :title="hmiComponentDescription(pkg.manifest, locale)"
              :data-test="`hmi-component-palette-${pkg.id}`"
              @dragstart="startHmiComponentDrag(pkg, $event)" @click="addHmiComponent(pkg)">
              <span class="hmi-component-card">
                <span class="hmi-component-card-head"><strong>{{ hmiComponentName(pkg.manifest, locale) }}</strong><em>v{{ pkg.version }}</em></span>
                <small>{{ hmiComponentDescription(pkg.manifest, locale) }}</small>
                <span class="hmi-component-card-meta">
                  <el-tag size="small" :type="pkg.signatureVerified ? 'success' : 'warning'">{{ pkg.signatureVerified ? $t('hmiComponent.signatureVerified') : $t('hmiComponent.signatureUnverified') }}</el-tag>
                  <span>{{ pkg.manifest.category }}</span>
                </span>
              </span>
            </button>
          </div>
          <p v-else class="muted tiny" data-test="hmi-component-palette-empty">{{ $t('hmiComponent.paletteEmpty') }}</p>
        </template>
        <div v-if="filteredSymbols.length" class="section-title">{{ $t('screenDesignerView.iSA101SymbolLibrary') }} <small>{{ $t('screenDesignerView.grayscaleStatusColorHint') }}</small></div>
        <el-collapse v-if="filteredSymbols.length" v-model="expandedGroups" class="symbol-groups" data-test="symbol-library">
          <el-collapse-item v-for="(group, cat) in symbolGroups" :key="cat" :title="symbolCategoryLabel(cat)" :name="cat">
            <div class="symbol-grid"><button v-for="sym in group" :key="sym.key" draggable="true" :data-symbol="sym.key" :title="symbolName(sym)"
              @dragstart="startSymbolDrag(sym.key, $event)" @click="addSymbol(sym.key)"><span class="sym-preview" v-html="safeSvg(sym.svg)" />{{ symbolName(sym) }}</button></div>
          </el-collapse-item>
        </el-collapse>
        <template v-if="filteredUserSymbols.length">
          <div class="section-title">{{ $t('screenDesignerView.userSymbols') }}</div>
          <div class="symbol-grid"><button v-for="sym in filteredUserSymbols" :key="sym.key" draggable="true" :data-symbol="`user:${sym.key}`" :title="sym.name"
            @dragstart="startSymbolDrag(`user:${sym.key}`, $event)" @click="addSymbol(`user:${sym.key}`)"><span class="sym-preview" v-html="safeSvg(sym.svg)" />{{ sym.name }}</button></div>
        </template>
        <template v-if="!embedded && (!componentQuery.trim() || filteredTemplates.length)">
          <div class="section-title">{{ $t('screenDesignerView.templateFaceplate') }} <small>{{ $t('screenDesignerView.templateSyncHint') }}</small></div>
          <div class="layers" data-test="template-palette"><button v-for="item in filteredTemplates" :key="item.key" :data-template="item.key" @click="addTemplate(item)">{{ item.name }}<small>{{ $t('screenDesignerView.placeholderCount', [item.placeholders.length]) }}</small></button>
            <p v-if="!templates.length" class="muted tiny">{{ library.error || $t('screenDesignerView.saveAsTemplateHint') }}</p></div>
        </template>
        </div>
        <div v-show="paletteTab !== 'components'" class="palette-pane">
        <div class="section-title">{{ $t('screenDesignerView.layers') }} <small role="status">{{ $t('screenDesignerView.searchCount', [filteredLayers.length, document.nodes.length]) }}</small></div>
        <el-input v-model="layerQuery" type="search" clearable :aria-label="$t('screenDesignerView.searchLayers')" :placeholder="$t('screenDesignerView.searchLayers')" />
        <div class="layers" data-test="designer-layers">
          <template v-for="entry in layerEntries" :key="entry.key">
            <div
              v-if="entry.kind === 'group'" class="layer-group" role="button" tabindex="0" :data-group-id="entry.id"
              :aria-expanded="collapsedGroups[entry.id] ? 'false' : 'true'" @click="toggleGroup(entry.id)"
              @keydown.enter.prevent="toggleGroup(entry.id)">{{ $t('screenUx.groupCount', [entry.nodes.length]) }}</div>
            <div v-for="node in entry.nodes" v-show="entry.kind === 'node' || !collapsedGroups[entry.id]" :key="node.id" class="layer-row" :class="{ active: selectedIds.includes(node.id), 'layer-hidden': node.hidden }">
              <button class="layer-select" :aria-pressed="selectedIds.includes(node.id)" :data-layer-id="node.id" :title="`${layerTitle(node)} (#${node.id})`" draggable="true"
                @dragstart="startLayerDrag(node.id, $event)" @dragover.prevent @drop="dropLayer(node.id, $event)" @click="selectLayer(node.id, $event.shiftKey)">
                <input v-if="renamingId === node.id" v-model="renameDraft" class="layer-rename" data-test="layer-rename" :aria-label="$t('screenUx.renameLayer')" @click.stop @keydown.enter.stop.prevent="commitRename(node)" @keydown.esc.stop.prevent="renamingId = null" @blur="commitRename(node)" />
                <span v-else @dblclick.stop="startRename(node)">{{ layerTitle(node) }}</span><small>#{{ node.id.slice(0, 6) }}</small></button>
              <span class="layer-flags">
                <span
                  class="layer-flag" role="button" tabindex="0"
                  :aria-label="node.hidden ? $t('screenDesignerView.showLayer') : $t('screenDesignerView.hideLayer')"
                  :title="node.hidden ? $t('screenDesignerView.showLayer') : $t('screenDesignerView.hideLayer')"
                  @click.stop="toggleNodeFlag(node, 'hidden')" @keydown.enter.stop="toggleNodeFlag(node, 'hidden')">
                  <el-icon>
                    <View v-if="node.hidden" />
                    <Hide v-else />
                  </el-icon>
                </span>
                <span
                  class="layer-flag" role="button" tabindex="0"
                  :aria-label="node.locked ? $t('screenDesignerView.unlockLayer') : $t('screenDesignerView.lockLayer')"
                  :title="node.locked ? $t('screenDesignerView.unlockLayer') : $t('screenDesignerView.lockLayer')"
                  @click.stop="toggleNodeFlag(node, 'locked')" @keydown.enter.stop="toggleNodeFlag(node, 'locked')">
                  <el-icon>
                    <Unlock v-if="node.locked" />
                    <Lock v-else />
                  </el-icon>
                </span>
              </span>
            </div>
          </template>
          <button v-if="filteredLayers.length > visibleLayers.length" type="button" class="layer-more" data-test="layers-load-more" @click="layerLimit += 100">{{ $t('screenDesignerView.loadMoreLayers', [filteredLayers.length - visibleLayers.length]) }}</button>
          <p v-if="!filteredLayers.length" class="search-summary">{{ $t(document.nodes.length ? 'screenDesignerView.noLayers' : 'screenDesignerView.emptyLayers') }}</p></div>
        </div>
        <el-button class="palette-shortcuts" link type="primary" data-test="designer-shortcuts" @click="openShortcutHelp">{{ $t('screenUx.openShortcuts') }}</el-button>
        <el-button class="mobile-panel-done" type="primary" size="small" data-test="close-component-panel-done" @click="mobilePanel = null">{{ $t('screenDesignerView.done') }}</el-button>
      </aside>
      <!-- 设计器挂在 AppLayout 的 main 里，不能再嵌套 main 地标；画布在 .stage 上另有 role="region"。 -->
      <div class="workspace">
        <div class="canvas-toolbar"><el-select :model-value="zoom" :aria-label="$t('screenDesignerView.editorZoom')" style="width: 100px" @update:model-value="changeZoom"><el-option v-for="z in zoomOptions" :key="z" :label="`${Math.round(z * 100)}%`" :value="z" /></el-select>
          <el-button size="small" @click="fitCanvas">{{ $t('screenDesignerView.fitCanvas') }}</el-button>
          <el-button size="small" :disabled="!selectedIds.length" @click="revealSelection">{{ $t('screenDesignerView.revealSelection') }}</el-button>
          <el-checkbox v-model="snap">{{ $t('screenDesignerView.snapToGrid') }}</el-checkbox><span class="spacer" />
          <el-button v-if="!embedded" size="small" :disabled="!selectedIds.length" data-test="save-as-template" @click="openTemplateDialog">{{ $t('screenDesignerView.saveAsTemplate') }}</el-button>
          <el-dropdown trigger="click" @command="arrange">
            <el-button size="small" :icon="Operation" :disabled="selectedIds.length < 2" data-test="designer-arrange">{{ $t('screenDesignerView.arrange') }}<el-icon class="el-icon--right"><ArrowDown /></el-icon></el-button>
            <template #dropdown><el-dropdown-menu>
              <el-dropdown-item
                v-for="(operation, index) in arrangeOperations" :key="operation" :command="operation"
                :disabled="operation.startsWith('space-') && selectedIds.length < 3" :divided="index === 6 || index === 8"
                :data-test="`arrange-${operation}`">{{ $t(`screenDesignerView.arrange_${operation}`) }}</el-dropdown-item>
            </el-dropdown-menu></template>
          </el-dropdown>
          <el-tooltip :content="$t('screenDesignerView.layerForward')"><el-button size="small" :icon="ArrowUp" :aria-label="$t('screenDesignerView.layerForward')" :disabled="!selectedIds.length" data-test="layer-forward" @click="moveLayer(true)" /></el-tooltip>
          <el-tooltip :content="$t('screenDesignerView.layerBackward')"><el-button size="small" :icon="ArrowDown" :aria-label="$t('screenDesignerView.layerBackward')" :disabled="!selectedIds.length" data-test="layer-backward" @click="moveLayer(false)" /></el-tooltip>
          <el-button size="small" :disabled="selectedIds.length < 2" data-test="designer-group" @click="groupSelection">{{ $t('screenDesignerView.group') }}</el-button>
          <el-button size="small" :disabled="!groupedSelection" data-test="designer-ungroup" @click="ungroupSelection">{{ $t('screenDesignerView.ungroup') }}</el-button>
          <el-tooltip :content="$t('screenDesignerView.lockSelection')"><el-button size="small" :icon="Lock" :aria-label="$t('screenDesignerView.lockSelection')" :disabled="!selectedIds.length" data-test="designer-lock" @click="toggleSelectionFlag('locked')" /></el-tooltip>
          <el-tooltip :content="$t('screenDesignerView.hideSelection')"><el-button size="small" :icon="Hide" :aria-label="$t('screenDesignerView.hideSelection')" :disabled="!selectedIds.length" data-test="designer-hide" @click="toggleSelectionFlag('hidden')" /></el-tooltip>
          <el-button size="small" :disabled="!selectedIds.length" @click="duplicate">{{ $t('screenDesignerView.copy') }}</el-button><el-button size="small" :disabled="!selectedIds.length" @click="reorder(false)">{{ $t('screenDesignerView.moveDown') }}</el-button>
          <el-button size="small" :disabled="!selectedIds.length" @click="reorder(true)">{{ $t('screenDesignerView.moveUp') }}</el-button><el-button size="small" type="danger" :disabled="!selectedIds.length" @click="remove">{{ $t('screenDesignerView.delete') }}</el-button>
        </div>
        <div ref="stage" class="stage" tabindex="0" role="region" :aria-label="$t('screenDesignerView.canvas')" data-testid="designer-stage">
          <ScreenCanvas :document="document" editing :zoom="zoom" :viewport="canvasViewport"
            :library="library.items" :library-failed="!!library.error" :recipe-templates="recipeTemplates"
            :selected-ids="selectedIds" :selection-box="selectionBox" :guides="guides"
            @background="beginSelection" @drop="drop" @node-pointer-down="beginDrag" @waypoint="beginWaypoint" />
        </div>
        <div class="status-line">
          <button type="button" class="status-link" data-test="canvas-size" @click="openCanvasSettings">{{ document.width }} × {{ document.height }}</button>
          <span>{{ $t('screenDesignerView.elementsSelected', [selectedIds.length]) }}</span>
          <span v-if="document.nodes.length >= 900" data-test="designer-node-limit">{{ $t('screenUx.nearNodeLimit', [document.nodes.length]) }}</span>
          <span v-if="savedAt" data-test="designer-saved-at">{{ $t('screenDesignerView.savedAt', [savedAt]) }}</span>
          <span v-if="localSavedAt" data-test="designer-local-saved">{{ $t('screenDesignerView.localDraftSaved', [formatTime(localSavedAt)]) }}</span>
        </div>
      </div>
      <aside id="designer-property-panel" class="properties" ref="propertiesPanel" :class="{ 'mobile-open': mobilePanel === 'properties' }" tabindex="-1" :aria-label="$t('screenDesignerView.propertyPanel')" @change="commit" @keydown="trapPanelFocus" @keydown.esc="onPanelEscape">
        <ScreenPropertiesPanel :api="panelApi" />
      </aside>
    </div>
    <el-dialog v-model="templateVisible" :title="$t('screenDesignerView.saveAsTemplate')" width="560px" data-test="template-dialog">
      <el-alert v-if="templateError" :title="templateError" type="error" :closable="false" show-icon data-test="template-create-error" />
      <el-form label-width="90px" size="small">
        <el-form-item :label="$t('screenDesignerView.key')"><el-input v-model="templateForm.key" :placeholder="$t('screenDesignerView.eGPumpFaceplate')" data-test="template-key" /></el-form-item>
        <el-form-item :label="$t('screenDesignerView.name')"><el-input v-model="templateForm.name" data-test="template-name" /></el-form-item>
        <el-form-item :label="$t('screenDesignerView.category')"><el-input v-model="templateForm.category" /></el-form-item>
        <el-form-item v-for="p in templateForm.placeholders" :key="p.tagId" :label="`#${p.tagId}`"><el-input v-model="p.key" :data-test="`template-ph-${p.tagId}`"><template #prepend>{{ $t('screenDesignerView.placeholders') }}</template></el-input>
          <span class="tiny muted">{{ tagLabel(tags.find(t => t.id === p.tagId) ?? ({ id: p.tagId, name: '?' } as Tag)) }}</span></el-form-item>
        <el-form-item><el-checkbox v-model="templateForm.replace">{{ $t('screenDesignerView.replaceSelectionWithTemplate') }}</el-checkbox></el-form-item>
      </el-form>
      <template #footer><el-button @click="templateVisible = false">{{ $t('screenDesignerView.cancel') }}</el-button><el-button type="primary" data-test="template-create" @click="createTemplate">{{ $t('screenDesignerView.createTemplate') }}</el-button></template>
    </el-dialog>
    <ScreenVersionsDialog v-if="!embedded && !loading && !loadError" v-model="versionsVisible" :screen-id="id" :revision="revision" :published-revision="publishedRevision" :dirty="dirty" :busy="busy" :current-document="document" @busy="setVersionsBusy" @rolled-back="applyRollback" />
    <ScreenPreviewDialog v-model="previewVisible" :document="document" :name="name" :tags="tags" :library="library.items" @render-cost="onPreviewRenderCost" />
    <TagReplaceDialog v-model="tagReplaceVisible" :document="document" :tags="tags" :devices="devices" @apply="onTagReplaceApply" />
    <DeviceTemplateDialog v-model="deviceTemplateVisible" :templates="templates" :devices="devices" :tags="tags" :document="document" :selected-template-key="selectedTemplateKey" :tag-label="tagLabel" @generate="onGenerateInstances" />
    <ResolutionDialog v-model="resolutionVisible" :document="document" @apply="onResolutionApply" />
    <ScreenPerfDialog v-model="performanceVisible" :document="document" :library="library.items" :measured-refresh-ms="previewPerfMs" @locate="onLocatePerfNode" />
    <el-dialog v-model="issuesVisible" :title="$t('screenDesignerView.screenCheckResults')" width="600px" data-test="designer-issues">
      <ScreenValidationPanel :results="validationResults" :error="issuesError" :checking="validating" :duration-ms="validationDurationMs" :issue-label="issueLabel" @locate="focusIssue" />
      <template #footer>
        <el-button data-test="designer-recheck" :loading="validating" @click="validate">{{ $t('publishValidation.recheck') }}</el-button>
        <el-button type="primary" @click="issuesVisible = false">{{ $t('publishValidation.close') }}</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="publishDiffVisible" :title="$t('screenUx.publishDiffTitle')" width="560px" data-test="designer-publish-diff" @closed="settlePublishDiff(false)">
      <p>{{ $t('screenUx.publishDiffBody', [publishDiff.added.length, publishDiff.removed.length, publishDiff.changed.length]) }}</p>
      <section v-if="publishDiff.actionChanged.length" class="publish-diff-actions" data-test="publish-diff-actions">
        <h4>{{ $t('screenUx.publishDiffActions', [publishDiff.actionChanged.length]) }}</h4>
        <ul class="issue-list">
          <li v-for="(label, i) in publishDiff.actionChanged.slice(0, 8)" :key="'act-' + i"><el-tag type="danger" size="small">{{ $t('screenUx.controlActionChanged') }}</el-tag> {{ label }}</li>
        </ul>
        <p v-if="publishDiff.actionChanged.length > 8" class="muted tiny">{{ $t('screenUx.publishDiffMore', [publishDiff.actionChanged.length - 8]) }}</p>
      </section>
      <ul class="issue-list">
        <li v-for="label in publishDiff.added.slice(0, 8)" :key="'a-' + label">+ {{ label }}</li>
        <li v-for="label in publishDiff.removed.slice(0, 8)" :key="'r-' + label">- {{ label }}</li>
        <li v-for="label in publishDiff.changed.slice(0, 8)" :key="'c-' + label">~ {{ label }}</li>
      </ul>
      <p v-if="publishDiffExtra" class="muted tiny">{{ $t('screenUx.publishDiffMore', [publishDiffExtra]) }}</p>
      <template #footer>
        <el-button @click="publishDiffVisible = false">{{ $t('screenDesignerView.cancel') }}</el-button>
        <el-button type="primary" data-test="publish-diff-confirm" @click="settlePublishDiff(true)">{{ $t('screenDesignerView.publishImpactConfirm') }}</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="warningConfirmVisible" :title="$t('publishValidation.title')" width="560px" data-test="designer-publish-warnings" @closed="settlePublishWarnings(false)">
      <p>{{ $t('publishValidation.body', [pendingWarnings.length]) }}</p>
      <div v-for="group in pendingWarningGroups" :key="group.category" class="issue-category" :data-category="group.category">
        <h5>{{ $t(categoryLabelKeys[group.category]) }}（{{ group.issues.length }}）</h5>
        <ul class="issue-list">
          <li v-for="(warning, i) in group.issues" :key="i" :data-category="group.category">
            <el-tag type="warning" size="small">{{ $t(categoryLabelKeys[group.category]) }}</el-tag>
            <button type="button" data-test="publish-warning-locate" @click="locatePublishWarning(warning)">{{ issueLabel(warning.nodeId) }}</button>：{{ warning.message }}
          </li>
        </ul>
      </div>
      <template #footer>
        <el-button @click="settlePublishWarnings(false)">{{ $t('publishValidation.cancel') }}</el-button>
        <el-button type="primary" data-test="publish-warnings-confirm" @click="settlePublishWarnings(true)">{{ $t('publishValidation.confirm') }}</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="conflictVisible" :title="$t('screenDesignerView.conflictTitle')" width="620px" data-test="designer-conflict">
      <el-alert :title="$t('screenDesignerView.conflictHint', [conflict?.server.revision ?? 0, revision])" type="warning" :closable="false" show-icon />
      <p class="muted tiny">{{ $t('screenDesignerView.conflictSummary', [conflictRows.length]) }}</p>
      <p v-if="conflictNeedsChoice" class="muted tiny" data-test="conflict-need-choice">{{ $t('screenUx.conflictNeedChoice') }}</p>
      <ul v-if="conflictRows.length" class="issue-list conflict-list">
        <li v-for="row in conflictRows" :key="row.key">
          <el-tag size="small" :type="row.kind === 'local' ? 'info' : row.kind === 'server' ? 'danger' : 'warning'">{{ $t(`screenDesignerView.conflict_${row.kind}`) }}</el-tag>
          {{ row.label }}
          <el-checkbox v-if="row.kind !== 'modified'" v-model="row.keep">{{ $t('screenUx.conflictKeep') }}</el-checkbox>
          <el-radio-group v-else v-model="row.choice" size="small">
            <el-radio value="local">{{ $t('screenUx.conflictUseLocal') }}</el-radio>
            <el-radio value="server">{{ $t('screenUx.conflictUseServer') }}</el-radio>
          </el-radio-group>
        </li>
      </ul>
      <template #footer>
        <el-button @click="conflictVisible = false">{{ $t('screenDesignerView.cancel') }}</el-button>
        <el-button data-test="conflict-reload" @click="reloadServerDraft">{{ $t('screenDesignerView.conflictReload') }}</el-button>
        <el-button type="danger" plain data-test="conflict-overwrite" @click="overwriteServerDraft">{{ $t('screenDesignerView.conflictOverwrite') }}</el-button>
        <el-button type="primary" data-test="conflict-merge" :disabled="conflictNeedsChoice" @click="mergeConflict">{{ $t('screenUx.conflictMerge') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import ScreenCanvas from '../components/ScreenCanvas.vue'
import PalettePreview from '../components/PalettePreview.vue'
import ScreenPropertiesPanel from '../components/ScreenPropertiesPanel.vue'
import ScreenPreviewDialog from '../components/ScreenPreviewDialog.vue'
import TagReplaceDialog from '../components/TagReplaceDialog.vue'
import DeviceTemplateDialog from '../components/DeviceTemplateDialog.vue'
import ResolutionDialog from '../components/ResolutionDialog.vue'
import ScreenPerfDialog from '../components/ScreenPerfDialog.vue'
import ScreenValidationPanel from '../components/ScreenValidationPanel.vue'
import ScreenVersionsDialog from '../components/ScreenVersionsDialog.vue'
import { ElMessage } from 'element-plus'
import { tr } from '../i18n'
import { averageRefreshMs } from '../screens/perfAnalysis'
import { ArrowDown, ArrowUp, Close, Hide, Lock, Menu as MenuIcon, Operation, Setting, Unlock, View } from '@element-plus/icons-vue'
import { useScreenDesigner } from '../composables/useScreenDesigner'
import { computed, nextTick, watch } from 'vue'
import type { ScreenDocument, ScreenIssue, ScreenNode } from '../screens/model'
import { groupPublishIssues, type PublishIssueCategory } from '../screens/publishCheck'
import { sanitizeSvgForRender } from '../screens/symbols'
import type { Tag } from '../types'
import { hmiComponentDescription, hmiComponentName } from '../screens/hmiComponents'
const props = withDefaults(defineProps<{ embedded?: boolean; modelValue?: ScreenDocument; bindingTags?: Tag[]; disabled?: boolean }>(), { embedded: false, disabled: false })
const emit = defineEmits<{ 'update:modelValue': [document: ScreenDocument]; save: [] }>()
// 用户符号来自服务端，调色板预览不能直接交给 v-html；内置符号同样是常量也一并过白名单，避免新增来源时漏网。
function safeSvg(svg: string | null | undefined): string { return sanitizeSvgForRender(svg) ?? '' }
const { router, id, returnToRuntime, runtimePath, document, name, areaId, screenAreas, canClearArea, revision, publishedRevision, loading, loadError, actionError, guardError, busy, zoom, snap, canvasViewport, selectedIds, tags, stage, propertiesPanel, recipeTemplates, previewVisible, issuesVisible, issuesError, validationResults, validationDurationMs, validating, savedAt, publishDiffVisible, publishDiff, publishDiffExtra, conflictVisible, conflict, conflictRows, conflictNeedsChoice, versionsVisible, rollbackSucceeded, rollbackWarning, setVersionsBusy, applyRollback, history, beginWaypoint, mobilePanel, guides, selectionBox, dirty, recoverableDraft, draftError, localSavedAt, draftBaseChanged, restoreLocalDraft, discardLocalDraft, commit, undo, redo, tagLabel, add, library, locale, templates, symbolName, symbolCategoryLabel, componentQuery, layerQuery, expandedGroups, paletteTab, collapsedGroups, renamingId, renameDraft, layerTitle, toggleGroup, startRename, commitRename, openCanvasSettings, filteredPalette, filteredSymbols, filteredUserSymbols, filteredTemplates, filteredCustomComponents, componentTotal, componentCount, symbolGroups, filteredLayers, layerLimit, visibleLayers, layerEntries, zoomOptions, fitCanvas, changeZoom, revealSelection, selectLayer, addSymbol, addTemplate, addHmiComponent, startSymbolDrag, templateVisible, templateError, templateForm, openTemplateDialog, createTemplate, startPaletteDrag, startHmiComponentDrag, drop, beginDrag, beginSelection, remove, duplicate, reorder, moveLayer, groupedSelection, groupSelection, ungroupSelection, toggleNodeFlag, toggleSelectionFlag, startLayerDrag, dropLayer, arrangeOperations, arrange, panelApi, issueLabel, reloadServerDraft, overwriteServerDraft, mergeConflict, settlePublishDiff, settlePublishWarnings, warningConfirmVisible, pendingWarnings, save, validate, publish, focusIssue, ref, formatTime, openShortcutHelp, devices, selected, addNodes, replaceTags, applyDocumentPatch } = useScreenDesigner(props, emit)

// 工程设计效率工具：测点批量替换、参数化设备模板、分辨率适配与画面性能分析。
const tagReplaceVisible = ref(false), deviceTemplateVisible = ref(false), resolutionVisible = ref(false), performanceVisible = ref(false)
const previewPerfMs = ref<number | null>(null)
const selectedTemplateKey = computed(() => selected.value?.type === 'template' ? selected.value.templateKey ?? null : null)
function onPreviewRenderCost(ms: number): void {
  previewPerfMs.value = previewPerfMs.value === null ? ms : averageRefreshMs([previewPerfMs.value], ms)
}
function onTagReplaceApply(mapping: Record<number, number>): void {
  if (replaceTags(mapping)) ElMessage.success(tr('designerEfficiency.replacedMessage'))
}
function onGenerateInstances(nodes: ScreenNode[]): void {
  if (addNodes(nodes)) ElMessage.success(tr('designerEfficiency.generatedMessage', [nodes.length]))
}
function onResolutionApply(next: ScreenDocument): void {
  if (applyDocumentPatch(next)) ElMessage.success(tr('designerEfficiency.resolutionApplied'))
}
async function onLocatePerfNode(nodeId: string): Promise<void> {
  selectedIds.value = [nodeId]
  await revealSelection()
}

// 发布提醒确认框按固定分类集中列出；检查结果弹窗由 ScreenValidationPanel 按规则编号分组并支持双击定位。
const pendingWarningGroups = computed(() => groupPublishIssues(pendingWarnings.value))
const categoryLabelKeys: Record<PublishIssueCategory, string> = {
  'missing-binding': 'publishValidation.categoryMissingBinding',
  'non-writable': 'publishValidation.categoryNonWritable',
  'unit-mismatch': 'publishValidation.categoryUnitMismatch',
  'hidden-action': 'publishValidation.categoryHiddenAction',
  'restricted-navigation': 'publishValidation.categoryRestrictedNavigation',
  'other': 'publishValidation.categoryOther'
}
// 发布提醒确认框里的条目同样可以点回图元：先关闭确认框（按取消处理），再定位选中图元。
function locatePublishWarning(issue: ScreenIssue): void {
  warningConfirmVisible.value = false
  void nextTick(() => { void focusIssue(issue) })
}

// 移动端两个侧栏是覆盖式浮层：打开后焦点必须进去，Tab 不能跑到画布或工具栏后面，
// 关闭（按钮、遮罩、Esc、选中图元自动收起）后焦点要回到打开它的控件，而不是掉到 body。
const palettePanel = ref<HTMLElement>()
const NARROW_DESIGNER = '(max-width: 900px)'
function narrowDesigner(): boolean { return window.matchMedia(NARROW_DESIGNER).matches }
function panelElement(which: 'palette' | 'properties'): HTMLElement | undefined {
  return which === 'palette' ? palettePanel.value : propertiesPanel.value
}
const FOCUSABLE = 'a[href], button, input, select, textarea, [tabindex]:not([tabindex="-1"])'
function focusableIn(panel: HTMLElement): HTMLElement[] {
  return [...panel.querySelectorAll<HTMLElement>(FOCUSABLE)]
    .filter(item => !item.hasAttribute('disabled') && item.tabIndex !== -1 && item.getClientRects().length > 0)
}
let panelReturnFocus: HTMLElement | null = null
watch(mobilePanel, (value) => {
  if (!narrowDesigner()) return
  if (value) {
    const active = window.document.activeElement
    // 部分浏览器（Safari/Firefox）点击按钮不会让按钮获得焦点，此时回退到对应的切换按钮
    panelReturnFocus = active instanceof HTMLElement && active !== window.document.body
      ? active
      : window.document.querySelector<HTMLElement>(`[data-test="${value === 'palette' ? 'toggle-component-panel' : 'toggle-property-panel'}"]`)
    void nextTick(() => {
      const panel = panelElement(value)
      // focusField / openCanvasSettings 会先一步把焦点放到具体字段，这里不要抢回来
      if (!panel || panel.contains(window.document.activeElement)) return
      panel.focus()
    })
    return
  }
  const target = panelReturnFocus
  panelReturnFocus = null
  void nextTick(() => { if (target?.isConnected) target.focus() })
})
function trapPanelFocus(event: KeyboardEvent): void {
  if (event.key !== 'Tab' || !narrowDesigner()) return
  const panel = event.currentTarget as HTMLElement | null
  if (!panel) return
  const items = focusableIn(panel)
  if (!items.length) { event.preventDefault(); panel.focus(); return }
  const first = items[0]!, last = items[items.length - 1]!
  const active = window.document.activeElement
  if (event.shiftKey && (active === first || active === panel || !panel.contains(active))) {
    event.preventDefault(); last.focus()
  } else if (!event.shiftKey && active === last) {
    event.preventDefault(); first.focus()
  }
}
function onPanelEscape(event: KeyboardEvent): void {
  // 宽屏下面板常驻，Esc 仍归全局快捷键（清空选择）；只有移动端浮层才拦截
  if (!narrowDesigner() || !mobilePanel.value) return
  event.preventDefault(); event.stopPropagation()
  mobilePanel.value = null
}
</script>

<style scoped>
.designer { margin: 0; height: calc(100vh - var(--scada-header-height)); min-height: 600px; display: flex; flex-direction: column; background: var(--scada-bg); }
.designer.embedded { height: 720px; border: 1px solid var(--scada-border); }
.spacer { flex: 1; }
.designer-toolbar { display: flex; gap: 8px; align-items: center; padding: 12px; background: var(--scada-panel); border-bottom: 1px solid var(--scada-border); flex-wrap: wrap; }
.revision { color: var(--scada-text-muted); font-size: 12px; } .designer-body { display: grid; grid-template-columns: 180px minmax(300px, 1fr) 240px; flex: 1; min-height: 0; }
.palette, .properties { overflow: auto; background: var(--scada-panel); padding: 14px; } .palette { display: flex; flex-direction: column; height: 100%; min-height: 0; overflow: hidden; border-right: 1px solid var(--scada-border); } .properties { border-left: 1px solid var(--scada-border); }
.palette-tabs { display: flex; gap: 6px; margin-bottom: 8px; } .palette-tabs button { flex: 1; border: 1px solid var(--scada-border); border-radius: 6px; background: transparent; color: var(--scada-text-secondary); font: inherit; font-size: 12px; padding: 4px 0; cursor: pointer; }
.palette-tabs button[aria-selected="true"] { border-color: var(--scada-primary); color: var(--scada-primary); background: var(--scada-primary-soft); }
.palette-pane { flex: 1; min-height: 0; overflow: auto; } .palette-pane .layers { max-height: none; }
.palette-shortcuts { align-self: flex-start; margin-top: 8px; }
.layer-group { padding: 6px 8px; font-size: 12px; color: var(--scada-text); cursor: pointer; } .layer-rename { width: 100%; min-width: 0; font: inherit; }
.status-link { border: 0; padding: 0; background: transparent; color: inherit; font: inherit; cursor: pointer; } .status-link:hover { color: var(--scada-primary); }
.conflict-list { max-height: 360px; overflow: auto; } .conflict-list li { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.section-title { font-weight: 600; margin-bottom: 14px; color: var(--scada-text); } .section-title small { display: block; color: var(--scada-text-muted); font-weight: 400; font-size: 11px; margin-top: 4px; }
.palette-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; margin-bottom: 24px; } .palette-grid button { border: 1px solid var(--scada-border); border-radius: 6px; padding: 8px 2px; background: var(--scada-panel-muted); color: var(--scada-text-secondary); cursor: grab; font: inherit; font-size: 12px; }
.palette-grid button:hover { border-color: var(--scada-primary); background: var(--scada-primary-soft); }
.hmi-component-grid { display: grid; gap: 8px; margin-bottom: 20px; }
.hmi-component-grid > button { display: block; width: 100%; border: 1px solid var(--scada-border); border-radius: 6px; padding: 0; background: var(--scada-panel-muted); color: var(--scada-text-secondary); cursor: grab; font: inherit; text-align: left; }
.hmi-component-grid > button:hover { border-color: var(--scada-primary); background: var(--scada-primary-soft); }
.hmi-component-card { display: grid; gap: 4px; padding: 8px; }
.hmi-component-card-head { display: flex; align-items: baseline; justify-content: space-between; gap: 8px; }
.hmi-component-card-head strong { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 12px; color: var(--scada-text); }
.hmi-component-card-head em { font-style: normal; font-size: 10px; color: var(--scada-text-muted); }
.hmi-component-card small { display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; font-size: 11px; line-height: 1.45; color: var(--scada-text-muted); }
.hmi-component-card-meta { display: flex; align-items: center; gap: 6px; font-size: 10px; color: var(--scada-text-muted); }
.symbol-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; margin-bottom: 12px; }
.symbol-grid button { border: 1px solid var(--scada-border); border-radius: 6px; padding: 4px 2px; background: #4a5560; color: #f1f3f5; cursor: grab; font: inherit; font-size: 11px; }
.symbol-grid button:hover { border-color: var(--scada-primary); }
.sym-preview { display: block; height: 34px; color: var(--scada-text-muted); } .sym-preview :deep(svg) { height: 34px; width: 100%; }
.symbol-groups { margin-bottom: 16px; } .symbol-groups :deep(.el-collapse-item__header) { height: 30px; font-size: 12px; }
.search-summary { font-size: 11px; color: var(--scada-text-muted); line-height: 1.6; }.palette > .el-input { margin-bottom: 12px; }
.layers { max-height: 270px; overflow: auto; }
.layer-row { display: flex; align-items: center; gap: 4px; }
.layer-select { flex: 1; min-width: 0; display: flex; align-items: center; justify-content: space-between; gap: 6px; width: 100%; padding: 8px; border: 0; text-align: left; background: transparent; color: var(--scada-text-secondary); cursor: pointer; }
.layer-select span { min-width: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
.layer-select small { flex-shrink: 0; font-size: 9px; color: var(--scada-text-muted); }
.layer-row.active .layer-select { background: var(--scada-primary-soft); color: var(--scada-primary); }
.layer-row.layer-hidden .layer-select > span { opacity: .5; text-decoration: line-through; }
.palette button:focus-visible, .stage:focus-visible { outline: 2px solid var(--scada-primary); outline-offset: -2px; }
.layers .layer-flags { display: flex; flex-shrink: 0; gap: 2px; overflow: visible; }
.layers .layer-flag { display: inline-flex; align-items: center; justify-content: center; width: 20px; height: 20px; overflow: visible; border-radius: 3px; color: var(--scada-text-muted); }
.layers .layer-flag:hover { background: var(--scada-panel-muted); color: var(--scada-primary); }
.layer-more { display: flex; align-items: center; justify-content: center; width: 100%; padding: 8px; border: 0; background: transparent; color: var(--scada-primary); font-size: 12px; cursor: pointer; }
.conflict-list { max-height: 300px; overflow: auto; }

.layers small { font-size: 9px; color: var(--scada-text-muted); } .keyboard-help { font-size: 11px; line-height: 1.8; color: var(--scada-text-muted); padding-top: 20px; }.workspace { display: flex; flex-direction: column; min-width: 0; min-height: 0; }.canvas-toolbar { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 10px; background: var(--scada-panel-muted); }.canvas-toolbar :deep(.el-button + .el-button) { margin-left: 0; }.canvas-toolbar :deep(.el-select) { flex-shrink: 0; }
.stage { position: relative; isolation: isolate; flex: 1; overflow: auto; padding: 20px; background: var(--scada-bg-subtle); min-height: 0; }.stage :deep(svg.screen-canvas) { box-shadow: 0 4px 20px #1f334c26; }
.stage :deep(.moveable-area), .stage :deep(.moveable-line) { pointer-events: none; }
.stage :deep(.designer-selecto) { display: none !important; }
.stage :deep(svg.editing) { touch-action: none; user-select: none; }
.status-line { padding: 7px 14px; display: flex; flex-wrap: wrap; gap: 8px 24px; font-size: 11px; color: var(--scada-text-muted); background: var(--scada-panel); }
.draft-conflict { margin: 4px 0 8px; }
.mobile-panel-tools, .panel-scrim, .mobile-panel-close, .mobile-panel-done, .mobile-panel-head { display: none; }
.properties :deep(.el-select) { width: 100%; }
.busy .designer-body { pointer-events: none; opacity: .75; }.busy .designer-toolbar { pointer-events: none; }.issue-list { line-height: 2; padding-left: 18px; }.issue-list button { border: 0; background: transparent; color: var(--scada-primary); cursor: pointer; }
.issue-section + .issue-section { margin-top: 10px; }.issue-section h4 { margin: 0 0 4px; font-size: 13px; }
.issue-category + .issue-category { margin-top: 6px; }.issue-category h5 { margin: 0 0 2px; font-size: 12px; color: var(--scada-text-muted); font-weight: 600; }
.issue-list li .el-tag { margin-right: 4px; }.publish-diff-actions { margin: 8px 0 10px; padding: 8px 10px; border: 1px solid var(--el-color-danger-light-5); border-radius: 6px; background: var(--el-color-danger-light-9); }
.publish-diff-actions h4 { margin: 0 0 4px; font-size: 13px; color: var(--el-color-danger); }
@media (max-width: 1250px) { .designer-body { grid-template-columns: 140px minmax(260px, 1fr) 210px; }.palette, .properties { padding: 10px; }.revision { display: none; } }
@media (max-width: 900px) {
  .designer { height: calc(100dvh - 56px); min-height: 500px; min-width: 0; }
  .designer-body { position: relative; grid-template-columns: minmax(0, 1fr); }
  .mobile-panel-tools { display: flex; gap: 6px; }
  .designer-toolbar { padding: 8px; gap: 6px; }
  .designer-toolbar :deep(.el-button + .el-button) { margin-left: 0; }
  .canvas-toolbar { padding: 8px; gap: 6px; }
  .palette, .properties { display: none; }
  .palette.mobile-open, .properties.mobile-open { display: block; position: absolute; top: 0; bottom: 0; width: min(290px, calc(100% - 40px)); z-index: 4; }
  .palette.mobile-open { left: 0; }.properties.mobile-open { right: 0; }
  .panel-scrim { display: block; position: absolute; inset: 0; z-index: 3; border: 0; background: #0005; cursor: pointer; }
  .mobile-panel-close { display: inline-flex; flex-shrink: 0; }
  .mobile-panel-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-bottom: 8px; }
  .mobile-panel-done { display: flex; width: 100%; margin-top: 14px; position: sticky; bottom: 0; }
}
</style>
