<template>
  <div class="page"><div class="panel">
    <div class="toolbar"><span class="spacer" /><el-button :loading="loading" @click="refresh()">{{ $t('recipesView.refresh') }}</el-button></div>
    <p class="page-desc">{{ $t('recipesView.recipeDownloadUsesSameControl') }}</p>
    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="recipes-load-error" />
    <el-alert v-if="areasError" :title="areasError" type="error" :closable="false" show-icon data-test="recipes-areas-error" />
    <el-alert v-if="downloadsError" :title="downloadsError" type="error" :closable="false" show-icon data-test="recipe-downloads-error" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="recipes-action-error" />
    <el-alert v-if="mobileBlocked" type="warning" :closable="false" show-icon :title="$t('screenRuntime.mobileControlBlocked')" data-test="mobile-control-blocked" />
    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('recipesView.recipes')" name="recipes">
        <div class="toolbar">
          <el-input v-model="recipeSearch" clearable :aria-label="$t('recipesView.searchRecipes')" :placeholder="$t('recipesView.searchRecipes')" class="catalog-search" />
          <el-select v-model="templateFilter" clearable filterable :aria-label="$t('recipesView.template')" :placeholder="$t('recipesView.allTemplates')" style="width: 220px" data-test="recipe-template-filter"><el-option v-for="t in templates" :key="t.id" :value="t.id" :label="t.name" /></el-select>
          <el-button v-if="recipeSearch || templateFilter" data-test="recipe-clear-filters" @click="recipeSearch = ''; templateFilter = null">{{ $t('listFilters.clear') }}</el-button>
          <el-button type="primary" :disabled="!configurableTemplates.length" data-test="recipe-new" @click="editRecipe()">{{ $t('recipesView.newRecipe') }}</el-button>
          <el-button :disabled="!canConfigureTemplate(templateFilter)" data-test="recipe-upload" @click="upload(null)">{{ $t('recipesView.uploadFromFieldAsNew') }}</el-button>
        </div>
        <p class="catalog-result muted" role="status" data-test="recipe-result-count">{{ $t('listFilters.resultCount', [filteredRecipes.length, recipes.length]) }}</p>
        <el-table :data="filteredRecipes" v-loading="loading" size="small" data-test="recipes" :empty-text="loadError || (recipes.length ? $t('listFilters.noMatches') : $t('recipesView.noRecipesYet'))">
          <el-table-column :label="$t('recipesView.recipes')" min-width="180">
            <template #default="{ row }">
              <strong>{{ row.name }}</strong>
              <div class="recipe-meta muted">{{ row.templateName }} · {{ row.publishedVersion ? $t('recipesView.publishedVersionShort', [row.publishedVersion]) : $t('recipesView.unpublished') }}<template v-if="row.hasDraft"> · {{ $t('recipesView.draftVersionShort', [row.version]) }}</template></div>
              <div v-if="row.description" class="recipe-meta muted">{{ row.description }}</div>
              <el-button link :data-test="`recipe-records-${row.id}`" @click="showDownloads(row.id)">{{ $t('recipesView.viewDownloads') }}</el-button>
            </template>
          </el-table-column>
          <el-table-column :label="$t('recipesView.parameters')" min-width="240" show-overflow-tooltip><template #default="{ row }">
            <div class="recipe-parameter-head">
              <el-tag size="small" :type="row.versionStatus === 'Draft' ? 'warning' : 'success'" :class="{ 'tag-quiet': row.versionStatus !== 'Draft' }" :data-test="`recipe-parameter-version-${row.id}`">{{ parameterVersionLabel(row) }}</el-tag>
              <el-button v-if="row.hasDraft && row.publishedVersion" link size="small" :data-test="`recipe-version-diff-${row.id}`" @click="compare(row, row.version, String(row.id), row.publishedVersion)">{{ $t('recipesView.viewVersionDiff') }}</el-button>
            </div>
            <dl class="recipe-parameters" data-test="recipe-parameters">
              <div v-for="parameter in recipeParameters(row).slice(0, 3)" :key="parameter.key" :data-test="`recipe-parameter-${parameter.key}`">
                <dt>{{ parameter.name }}</dt>
                <dd>
                  <strong>{{ parameter.value }}</strong>
                  <span v-if="parameter.unit" class="recipe-parameter-unit">{{ parameter.unit }}</span>
                </dd>
              </div>
            </dl>
            <span v-if="!row.values.length" class="muted">—</span>
            <details v-if="row.values.length > 3" class="recipe-parameter-details">
              <summary>{{ $t('recipeListReview.moreParameters', [row.values.length - 3]) }}</summary>
              <dl class="recipe-parameters">
                <div v-for="parameter in recipeParameters(row).slice(3)" :key="parameter.key" :data-test="`recipe-parameter-${parameter.key}`">
                  <dt>{{ parameter.name }}</dt>
                  <dd>
                    <strong>{{ parameter.value }}</strong>
                    <span v-if="parameter.unit" class="recipe-parameter-unit">{{ parameter.unit }}</span>
                  </dd>
                </div>
              </dl>
            </details>
          </template></el-table-column>
          <el-table-column :label="$t('recipesView.lastModified')" min-width="150" show-overflow-tooltip>
            <template #default="{ row }">
              <div class="recipe-meta">{{ row.updatedBy }}</div>
              <div class="recipe-meta muted">{{ formatTime(row.updatedTs) }}</div>
              <div v-if="row.note" class="recipe-meta muted">{{ row.note }}</div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('recipesView.actions')" width="220"><template #default="{ row }"><div class="recipe-actions">
            <el-button
              v-if="canControlArea(row.areaId)"
              size="small"
              type="primary"
              :loading="checking && downloadRecipe?.id === row.id"
              :disabled="mobileBlocked || submitting || !row.publishedVersion"
              :title="row.publishedVersion ? undefined : $t('recipesView.noPublished')"
              :data-test="`recipe-download-${row.id}`"
              @click="prepareDownload(row)"
            >{{ downloadVersionLabel(row) }}</el-button>
            <el-button v-if="canConfigureArea(row.areaId)" size="small" @click="editRecipe(row)">{{ $t('recipesView.edit') }}</el-button>
            <el-dropdown trigger="click" :disabled="submitting">
              <el-button size="small" :disabled="submitting" :data-test="`recipe-more-${row.id}`">{{ $t('ux.tables.more') }}</el-button>
              <template #dropdown><el-dropdown-menu>
                <el-dropdown-item v-if="canConfigureTemplate(row.templateId)" :data-test="`recipe-copy-${row.id}`" @click="copyRecipe(row)">{{ $t('recipesView.copyRecipe') }}</el-dropdown-item>
                <el-dropdown-item v-if="canConfigureArea(row.areaId) && row.hasDraft" :data-test="`recipe-publish-${row.id}`" @click="publishRecipe(row)">{{ $t('recipesView.publishCurrentDraft', [row.version]) }}</el-dropdown-item>
                <el-dropdown-item v-if="canConfigureArea(row.areaId) && row.publishedVersion" :data-test="`recipe-retire-${row.id}`" @click="retireRecipe(row)">{{ $t('recipesView.retireCurrent', [row.publishedVersion]) }}</el-dropdown-item>
                <el-dropdown-item :data-test="`recipe-versions-${row.id}`" @click="showVersions(row)">{{ $t('recipesView.version') }}</el-dropdown-item>
                <el-dropdown-item :data-test="`recipe-compare-live-${row.id}`" @click="compare(row, null, 'live', null)">{{ $t('recipesView.compareWithField') }}</el-dropdown-item>
                <el-dropdown-item v-if="canControlArea(row.areaId)" :data-test="`recipe-start-batch-${row.id}`" @click="startAsBatch(row)">{{ $t('productionBatches.startAsBatch') }}</el-dropdown-item>
                <el-dropdown-item v-if="canConfigureArea(row.areaId)" :data-test="`recipe-upload-${row.id}`" @click="upload(row)">{{ $t('recipesView.upload') }}</el-dropdown-item>
                <el-dropdown-item v-if="canConfigureArea(row.areaId)" divided class="danger" :data-test="`recipe-delete-${row.id}`" @click="removeRecipe(row)">{{ $t('recipesView.delete') }}</el-dropdown-item>
              </el-dropdown-menu></template>
            </el-dropdown>
          </div></template></el-table-column>
        </el-table>
        <div id="downloads" ref="downloadSection" class="download-section">
        <h4>{{ $t('recipesView.downloadLog') }}</h4>
        <p v-if="latestDownload?.status === 'Completed'" class="recipe-latest muted" data-test="recipe-latest-download">{{ $t('recipesView.latestDownload', [latestDownload.id, latestDownload.recipeName, latestDownload.version, latestDownload.statusLabel]) }}</p>
        <el-alert
          v-else-if="latestDownload"
          :type="['Pending', 'Running'].includes(latestDownload.status) ? 'warning' : ['Failed', 'PartiallyApplied', 'Rejected'].includes(latestDownload.status) ? 'error' : 'info'"
          :title="$t('recipesView.latestDownload', [latestDownload.id, latestDownload.recipeName, latestDownload.version, latestDownload.statusLabel])"
          :closable="false" show-icon data-test="recipe-latest-download" />
        <p class="tiny muted">{{ $t('recipesView.downloadsHint') }}</p>
        <div class="catalog-filters">
          <el-input v-model="downloadSearch" clearable :aria-label="$t('recipesView.searchDownloads')" :placeholder="$t('recipesView.searchDownloads')" class="catalog-search" />
          <el-select
            v-model="downloadRecipeId" clearable filterable :placeholder="$t('recipesView.allRecipes')"
            :aria-label="$t('recipesView.filterRecipe')" class="catalog-select" data-test="download-recipe-filter">
            <el-option v-for="r in downloadRecipeOptions" :key="r.id" :value="r.id" :label="`#${r.id} · ${r.name}`" />
          </el-select>
          <el-select v-model="downloadState" :aria-label="$t('recipesView.status')" class="catalog-select" data-test="download-state-filter">
            <el-option value="all" :label="$t('recipesView.allStates')" />
            <el-option value="active" :label="$t('recipesView.activeStates')" />
            <el-option value="attention" :label="$t('recipesView.attentionStates')" />
            <el-option value="completed" :label="$t('recipesView.completedState')" />
          </el-select>
          <el-button v-if="hasDownloadFilters" data-test="download-clear-filters" @click="clearDownloadFilters">{{ $t('listFilters.clear') }}</el-button>
          <span class="catalog-count muted" role="status" data-test="download-result-count">{{ $t('recipesView.downloadCount', [filteredDownloads.length, downloads.length, activeDownloads]) }}</span>
        </div>
        <el-table :data="filteredDownloads" size="small" data-test="recipe-downloads" :empty-text="downloadsError || loadError || (downloads.length ? $t('listFilters.noMatches') : $t('recipesView.noDownloadRecordsYet'))">
          <el-table-column :label="$t('recipesView.download')" min-width="150" show-overflow-tooltip><template #default="{ row }">#{{ row.id }} {{ row.recipeName }} v{{ row.version }}</template></el-table-column>
          <el-table-column :label="$t('recipesView.status')" width="100" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag
                size="small" :class="{ 'tag-quiet': listedType(downloadType, row.status) == null }"
                :type="listedType(downloadType, row.status)" :data-test="`download-status-${row.id}`">{{ row.statusLabel }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('recipesView.parameters')" min-width="300" show-overflow-tooltip><template #default="{ row }">
            <div class="tiny">{{ $t('recipesView.downloadSummary', [row.doneCount, row.unknownCount, row.skippedCount]) }}</div>
            <div v-if="needsVerification(row)" class="tiny danger">{{ $t('recipesView.notVerified') }}</div>
            <div v-else-if="row.verifiedTs" class="tiny">{{ $t('recipesView.verifiedByAt', [row.verifiedBy, formatTime(row.verifiedTs)]) }} · {{ verifyResultLabels[row.verifyResult] ?? row.verifyResult }}</div>
            <div class="tiny muted">{{ $t('recipesView.downloadLastChecked', [formatTime(row.verifiedTs ?? row.endedTs)]) }}</div>
          </template></el-table-column>
          <el-table-column :label="$t('recipesView.execute')" min-width="220" show-overflow-tooltip>
            <template #default="{ row }">
              <span class="tiny">{{ row.requestedBy }}{{ row.approvedBy ? $t('recipesView.approval', [row.approvedBy]) : '' }} · {{ formatTime(row.createdTs) }}</span>
              <div class="tiny" :class="row.status === 'PartiallyApplied' ? 'danger' : 'muted'">{{ row.message }}</div>
            </template>
          </el-table-column>
          <el-table-column label="" width="250">
            <template #default="{ row }">
              <el-button size="small" link :data-test="`download-detail-${row.id}`" @click="openDownloadDetail(row)">{{ $t('recipesView.viewDetail') }}</el-button>
              <el-button size="small" link :data-test="`download-check-${row.id}`" @click="router.push(`/recipes/downloads/${row.id}`)">{{ $t('recipesView.viewPartialCheck') }}</el-button>
              <el-button
                v-if="row.status === 'Running' && canControlArea(row.areaId)" size="small" type="danger" link :disabled="mobileBlocked"
                :data-test="`recipe-abort-${row.id}`" @click="abort(row)">{{ $t('recipesView.abort') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
        <el-button v-if="downloadsMore" :loading="downloadsLoadingOlder" data-test="downloads-older" @click="loadOlderDownloads">{{ $t('designReview2.loadOlder') }}</el-button>
        </div>
      </el-tab-pane>

      <el-tab-pane :label="$t('recipesView.template')" name="templates">
        <div class="toolbar">
          <el-input
            v-model="templateSearch" clearable :aria-label="$t('recipesView.searchTemplates')"
            :placeholder="$t('recipesView.searchTemplates')" class="catalog-search" />
          <el-button v-if="configurableAreas.length" type="primary" data-test="template-new" @click="editTemplate()">{{ $t('recipesView.newTemplate') }}</el-button>
          <span class="catalog-count muted" role="status" data-test="recipe-template-count">{{ $t('listFilters.resultCount', [filteredTemplates.length, templates.length]) }}</span>
        </div>
        <el-table :data="filteredTemplates" v-loading="loading" size="small" data-test="recipe-templates" :empty-text="loadError || (templates.length ? $t('listFilters.noMatches') : $t('recipesView.noRecipeTemplatesYet'))">
          <el-table-column prop="name" :label="$t('recipesView.template')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('recipesView.area')" width="120" show-overflow-tooltip><template #default="{ row }">{{ areaName(row.areaId) }}</template></el-table-column>
          <el-table-column :label="$t('recipesView.parameters')" min-width="320" show-overflow-tooltip>
            <template #default="{ row }">
              <span class="tiny">{{ row.parameters.map((p: RecipeParameter) => `${p.name}(${tagName(p.tagId)}${p.unit ? ' ' + p.unit : ''} [${p.min ?? '-'}, ${p.max ?? '-'}])`).join('；') }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('recipesView.approve')" width="80" show-overflow-tooltip><template #default="{ row }">{{ row.dualApproval ? $t('recipesView.dual') : '-' }}</template></el-table-column>
          <el-table-column :label="$t('recipesView.actions')" width="150">
            <template #default="{ row }">
              <el-button v-if="canConfigureArea(row.areaId)" size="small" @click="editTemplate(row)">{{ $t('recipesView.edit') }}</el-button>
              <el-button v-if="canConfigureArea(row.areaId)" size="small" type="danger" @click="removeTemplate(row)">{{ $t('recipesView.delete') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>
  </div>

  <el-dialog
    v-model="templateDialog" :title="templateForm.id ? $t('recipesView.editRecipeTemplate') : $t('recipesView.newRecipeTemplate')" width="980px"
    :close-on-click-modal="!savingTemplate" :close-on-press-escape="!savingTemplate" :show-close="!savingTemplate"
    :before-close="templateEditor.beforeClose" data-test="recipe-template-dialog" @keydown="templateEditor.onKey">
    <el-alert v-if="templateError" :title="templateError" type="error" :closable="false" show-icon style="margin-bottom: 8px" data-test="recipe-template-error" />
    <el-form label-width="90px" :disabled="savingTemplate">
      <el-form-item :label="$t('recipesView.name')"><el-input v-model="templateForm.name" maxlength="100" data-test="template-name" /></el-form-item>
      <el-form-item :label="$t('recipesView.area')"><el-select v-model="templateForm.areaId" data-test="recipe-template-area" @change="templateForm.unitId = null"><el-option v-for="a in configurableAreas" :key="a.id" :value="a.id" :label="a.name" /></el-select></el-form-item>
      <el-form-item :label="$t('productionBatches.unit')">
        <el-select v-model="templateForm.unitId" clearable filterable :placeholder="$t('productionBatches.pickUnit')" data-test="recipe-template-unit">
          <el-option v-for="unit in units.filter(item => item.areaId === templateForm.areaId)" :key="unit.id" :label="unit.name" :value="unit.id" />
        </el-select>
      </el-form-item>
      <el-form-item :label="$t('recipesView.description')"><el-input v-model="templateForm.description" maxlength="500" /></el-form-item>
      <el-form-item :label="$t('recipesView.downloadReview')"><el-checkbox v-model="templateForm.dualApproval">{{ $t('recipesView.dualApprovalWholeBatch') }}</el-checkbox></el-form-item>
      <el-form-item :label="$t('recipesView.stagingApplyTag')">
        <el-select v-model="templateForm.stagingApplyTagId" clearable filterable :placeholder="$t('recipesView.stagingTagNone')" data-test="template-staging-apply-tag">
          <el-option v-for="t in configurableTags" :key="t.id" :value="t.id" :label="tagName(t.id)" />
        </el-select>
        <div class="tiny muted" style="width: 100%">{{ $t('recipesView.stagingApplyTagHint') }}</div>
      </el-form-item>
    </el-form>
    <el-table :data="templateForm.parameters" :inert="savingTemplate" size="small" data-test="template-params">
      <el-table-column :label="$t('recipesView.key')" width="120"><template #default="{ row }"><el-input v-model="row.key" size="small" placeholder="temp" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.name')" width="130"><template #default="{ row }"><el-input v-model="row.name" size="small" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.tags')" min-width="190">
        <template #default="{ row }">
          <el-select v-model="row.tagId" filterable size="small" :placeholder="$t('recipesView.pickTag')"
            :aria-label="$t('recipesView.tags')">
            <el-option v-for="t in configurableTags" :key="t.id" :value="t.id" :label="tagName(t.id)" />
          </el-select>
        </template>
      </el-table-column>
      <el-table-column :label="$t('recipesView.stagingTag')" min-width="170">
        <template #default="{ row }">
          <el-select v-model="row.stagingTagId" clearable filterable size="small" :placeholder="$t('recipesView.stagingTagNone')" :aria-label="$t('recipesView.stagingTag')">
            <el-option v-for="t in configurableTags" :key="t.id" :value="t.id" :label="tagName(t.id)" />
          </el-select>
        </template>
      </el-table-column>
      <el-table-column :label="$t('recipesView.unit')" width="80"><template #default="{ row }"><el-input v-model="row.unit" size="small" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.lowLimit')" width="100"><template #default="{ row }"><el-input-number v-model="row.min" size="small" :controls="false" style="width: 80px" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.highLimit')" width="100"><template #default="{ row }"><el-input-number v-model="row.max" size="small" :controls="false" style="width: 80px" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.defaultValue')" width="100"><template #default="{ row }"><el-input-number v-model="row.defaultValue" size="small" :controls="false" style="width: 80px" /></template></el-table-column>
      <el-table-column label="" width="60"><template #default="{ $index }"><el-button size="small" link type="danger" @click="templateForm.parameters.splice($index, 1)">{{ $t('recipesView.del') }}</el-button></template></el-table-column>
    </el-table>
    <el-button
      size="small" :disabled="savingTemplate" style="margin-top: 8px" data-test="template-add-param"
      @click="templateForm.parameters.push({ key: `p${templateForm.parameters.length + 1}`, name: '', tagId: 0, unit: null, min: null, max: null, defaultValue: null, stagingTagId: null })">{{ $t('recipesView.addParameter') }}</el-button>
    <template #footer><el-button :disabled="savingTemplate" @click="templateEditor.close()">{{ $t('recipesView.cancel') }}</el-button><el-button type="primary" :loading="savingTemplate" data-test="template-save" @click="saveTemplate()">{{ $t('recipesView.save') }}</el-button></template>
  </el-dialog>

  <el-dialog
    v-model="recipeDialog"
    :title="recipeForm.id ? $t('recipesView.editRecipeCreatesVSave', [recipeForm.version + 1]) : $t('recipesView.newRecipe')" width="680px"
    :close-on-click-modal="!savingRecipe" :close-on-press-escape="!savingRecipe" :show-close="!savingRecipe"
    :before-close="recipeEditor.beforeClose" data-test="recipe-edit-dialog" @keydown="recipeEditor.onKey">
    <el-alert v-if="recipeError" :title="recipeError" type="error" :closable="false" show-icon style="margin-bottom: 8px" data-test="recipe-save-error" />
    <el-form label-width="90px" :disabled="savingRecipe">
      <el-form-item :label="$t('recipesView.template')">
        <el-select v-model="recipeForm.templateId" :disabled="!!recipeForm.id" data-test="recipe-template" @change="fillDefaults()">
          <el-option v-for="t in (recipeForm.id ? templates : configurableTemplates)" :key="t.id" :value="t.id" :label="t.name" />
        </el-select>
      </el-form-item>
      <el-form-item :label="$t('recipesView.name')"><el-input v-model="recipeForm.name" maxlength="100" data-test="recipe-name" /></el-form-item>
      <el-form-item :label="$t('recipesView.description')"><el-input v-model="recipeForm.description" maxlength="500" /></el-form-item>
      <el-form-item v-for="p in formTemplate?.parameters ?? []" :key="p.key" :label="p.name">
        <el-input-number v-model="recipeForm.values[p.key]" :min="p.min ?? undefined" :max="p.max ?? undefined" :data-test="`recipe-value-${p.key}`" @change="markManual(p.key)" />
        <el-tag v-if="recipeForm.values[p.key] != null" size="small" class="tag-quiet" style="margin-left: 8px">{{ valueSourceLabels[recipeForm.valueSources[p.key] ?? 'manual'] }}</el-tag>
        <el-tag v-else size="small" type="warning" style="margin-left: 8px">{{ $t('recipesView.valueRequired') }}</el-tag>
        <span class="tiny muted" style="margin-left: 8px">{{ p.unit }} [{{ p.min ?? '-' }}, {{ p.max ?? '-' }}] · {{ tagName(p.tagId) }}</span>
      </el-form-item>
      <el-form-item :label="$t('recipesView.versionNote')"><el-input v-model="recipeForm.note" maxlength="200" data-test="recipe-note" /></el-form-item>
    </el-form>
    <template #footer>
      <el-button v-if="formTemplate?.parameters.length" :loading="loadingLiveValues" :disabled="savingRecipe" data-test="recipe-fill-live" @click="fillLiveValues()">{{ $t('recipesView.loadLiveValues') }}</el-button>
      <el-button :disabled="savingRecipe" @click="recipeEditor.close()">{{ $t('recipesView.cancel') }}</el-button>
      <el-button type="primary" :loading="savingRecipe" data-test="recipe-save" @click="saveRecipe()">{{ $t('recipesView.save') }}</el-button>
    </template>
  </el-dialog>

  <el-drawer v-model="downloadDetailOpen" :title="$t('recipesView.downloadDetail')" size="760px" data-test="download-detail">
    <template v-if="downloadDetail">
      <p><strong>#{{ downloadDetail.id }}</strong> {{ downloadDetail.recipeName }} v{{ downloadDetail.version }}
        <el-tag size="small" :type="listedType(downloadType, downloadDetail.status)" :class="{ 'tag-quiet': listedType(downloadType, downloadDetail.status) == null }">{{ downloadDetail.statusLabel }}</el-tag>
        <el-button link size="small" :data-test="`download-check-open-${downloadDetail.id}`" @click="router.push(`/recipes/downloads/${downloadDetail.id}`)">{{ $t('recipesView.viewPartialCheck') }}</el-button>
      </p>
      <p class="tiny">{{ $t('recipesView.downloadSummary', [downloadDetail.doneCount, downloadDetail.unknownCount, downloadDetail.skippedCount]) }}</p>
      <p v-if="downloadDetail.message" class="tiny" :class="downloadDetail.status === 'PartiallyApplied' ? 'danger' : 'muted'">{{ downloadDetail.message }}</p>
      <p class="tiny muted">{{ downloadDetail.requestedBy }}{{ downloadDetail.approvedBy ? $t('recipesView.approval', [downloadDetail.approvedBy]) : '' }} · {{ formatTime(downloadDetail.createdTs) }}</p>
      <RecipeDownloadResult :download="downloadDetail" />
      <div v-if="needsVerification(downloadDetail) && canControlArea(downloadDetail.areaId)" class="verify-box" data-test="download-verify">
        <h4>{{ $t('recipesView.verify') }}</h4>
        <p class="tiny muted">{{ $t('recipesView.verifyEvidenceHint') }}</p>
        <el-table v-if="verifyEvidence.length" :data="verifyEvidence" size="small" data-test="recipe-verify-evidence">
          <el-table-column prop="name" :label="$t('recipesView.parameters')" min-width="110" show-overflow-tooltip />
          <el-table-column :label="$t('recipesView.targetValue')" width="100"><template #default="{ row }">{{ formatRecipeNumber(row.target) }}</template></el-table-column>
          <el-table-column :label="$t('recipesView.verifyLastReadBack')" width="120"><template #default="{ row }">{{ formatRecipeNumber(row.readBack) }}</template></el-table-column>
          <el-table-column :label="$t('recipesView.verifyReadBackTime')" width="160"><template #default="{ row }">{{ row.checkedTs ? formatTime(row.checkedTs) : '—' }}</template></el-table-column>
        </el-table>
        <el-radio-group v-model="verifyForm.result">
          <el-radio-button value="Matched">{{ $t('recipesView.verifyMatched') }}</el-radio-button>
          <el-radio-button value="Adjusted">{{ $t('recipesView.verifyAdjusted') }}</el-radio-button>
          <el-radio-button value="Pending">{{ $t('recipesView.verifyPending') }}</el-radio-button>
          <el-radio-button value="Unresolved">{{ $t('recipesView.verifyUnresolved') }}</el-radio-button>
        </el-radio-group>
        <el-input v-model="verifyForm.note" type="textarea" :rows="2" maxlength="500" :placeholder="$t('recipesView.verifyNote')" style="margin-top: 8px" data-test="download-verify-note" />
        <el-button type="primary" :loading="verifying" :disabled="!verifyForm.result" style="margin-top: 8px" data-test="download-verify-submit" @click="submitVerify()">{{ $t('recipesView.submitVerify') }}</el-button>
      </div>
      <div v-else-if="downloadDetail.needsFieldCheck && downloadDetail.verifiedTs" class="verify-summary" data-test="download-verified">
        <p class="tiny">{{ downloadDetail.verifyResolvedTs ? $t('recipesView.verifyResolved') : $t('recipesView.verifyOpen') }}</p>
        <p class="tiny">{{ $t('recipesView.verifiedByAt', [downloadDetail.verifiedBy, formatTime(downloadDetail.verifiedTs)]) }} · {{ verifyResultLabels[downloadDetail.verifyResult] ?? downloadDetail.verifyResult }}</p>
        <p v-if="downloadDetail.verifyNote" class="tiny muted">{{ downloadDetail.verifyNote }}</p>
      </div>
      <div v-if="downloadDetail.verifications?.length" class="verify-history" data-test="recipe-verify-history">
        <h4>{{ $t('recipesView.verifyHistory') }}</h4>
        <ul>
          <li v-for="record in downloadDetail.verifications" :key="record.id">
            {{ formatTime(record.ts) }} · {{ record.userName }} · {{ verifyResultLabels[record.result] ?? record.result }}
            <span v-if="record.note"> · {{ record.note }}</span>
          </li>
        </ul>
      </div>
    </template>
  </el-drawer>

  <el-dialog v-model="downloadDialog" :title="$t('recipesView.confirmRecipeDownload')" width="980px" :close-on-click-modal="!submitting" :close-on-press-escape="!submitting" :show-close="!submitting" :before-close="closeDownload" data-test="recipe-download-dialog">
    <el-alert v-if="downloadError" :title="downloadError" type="error" :closable="false" show-icon style="margin-bottom: 8px" data-test="recipe-download-error" />
    <p v-if="downloadRecipe">{{ $t('recipesView.recipes') }} <strong>{{ downloadRecipe.name }}</strong> v{{ downloadRecipe.version }}</p>
    <p v-if="checking" role="status" data-test="recipe-checking">{{ $t('recipesView.checking') }}</p>
    <el-button v-else-if="downloadError" data-test="recipe-check-retry" :disabled="submitting" @click="prepareDownload(downloadRecipe!)">{{ $t('recipesView.retryCheck') }}</el-button>
    <RecipeCheckSummary v-if="checkResult" :check="checkResult" :differences="differences" :confirmation-message="confirmationMessage" />
    <template #footer>
      <el-button :disabled="submitting" @click="downloadDialog = false">{{ $t('recipesView.cancel') }}</el-button>
      <el-button type="primary" :loading="submitting" :disabled="mobileBlocked || !canConfirmDownload" data-test="recipe-download-confirm" @click="confirmDownload()">
        {{ needsReconfirm ? $t('recipeConfirmation.reconfirm') : checkResult?.dualApproval ? $t('recipesView.submitApproval') : $t('recipesView.confirmDownload') }}
      </el-button>
    </template>
  </el-dialog>

  <el-dialog v-model="versionsDialog" :title="$t('recipesView.versionHistory', [versionsRecipe?.name ?? ''])" width="760px">
    <el-alert v-if="versionsError" :title="versionsError" type="error" :closable="false" show-icon style="margin-bottom: 8px" data-test="recipe-versions-error" />
    <el-table :data="versions" size="small" data-test="recipe-versions">
      <el-table-column :label="$t('recipesView.version')" width="70" show-overflow-tooltip><template #default="{ row }">v{{ row.version }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.versionState')" width="90" show-overflow-tooltip><template #default="{ row }"><el-tag size="small" :type="versionStatusType[row.status]">{{ versionStatusLabels[row.status] ?? row.status }}</el-tag></template></el-table-column>
      <el-table-column :label="$t('recipesView.source')" width="80" show-overflow-tooltip><template #default="{ row }">{{ sourceLabels[row.source] ?? row.source }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.value')" min-width="230" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.values.map((v: RecipeValue) => `${parameterName(row, v.key)}=${v.value}`).join('，') }}</span></template></el-table-column>
      <el-table-column :label="$t('recipesView.edit2')" min-width="180" show-overflow-tooltip><template #default="{ row }">
        <span class="tiny">{{ row.createdBy }} · {{ formatTime(row.createdTs) }}</span><div class="tiny muted">{{ row.note }}</div>
        <div v-if="row.publishedTs" class="tiny muted">{{ $t('recipesView.publishedAt', [row.publishedBy, formatTime(row.publishedTs)]) }}</div>
        <div v-if="row.retiredTs" class="tiny muted">{{ $t('recipesView.retiredAt', [row.retiredBy, formatTime(row.retiredTs)]) }}</div>
      </template></el-table-column>
      <el-table-column label="" width="340"><template #default="{ row }">
        <el-button v-if="row.status === 'Draft' && canConfigureArea(versionsRecipe?.areaId)" size="small" type="primary" :data-test="`recipe-version-publish-${row.version}`" @click="publishVersion(row)">{{ $t('recipesView.publish') }}</el-button>
        <el-button v-if="row.status !== 'Draft' && canConfigureArea(versionsRecipe?.areaId)" size="small" :data-test="`recipe-version-restore-${row.version}`" @click="restoreVersion(row)">{{ $t('recipesView.restore') }}</el-button>
        <el-button size="small" link :data-test="`recipe-version-batches-${row.version}`" @click="openRecipeBatches(versionsRecipe!, row)">{{ $t('recipesView.batchUsage', [row.batchCount]) }}</el-button>
        <el-button size="small" @click="compare(versionsRecipe!, row.version, String(versionsRecipe!.id), versionsRecipe!.version)">{{ $t('recipesView.compareWithCurrent') }}</el-button>
      </template></el-table-column>
    </el-table>
  </el-dialog>

  <el-drawer v-model="batchUsageOpen" :title="$t('recipesView.batchUsageTitle', [batchUsageTarget?.recipe.name ?? '', batchUsageTarget?.version.version ?? 0])" size="640px" data-test="recipe-batch-usage">
    <el-alert v-if="batchUsageError" :title="batchUsageError" type="error" :closable="false" show-icon />
    <el-table :data="batchUsage" v-loading="batchUsageLoading" size="small" data-test="recipe-batch-usage-table">
      <el-table-column prop="batchNumber" :label="$t('productionBatches.batchNumber')" min-width="140" show-overflow-tooltip />
      <el-table-column prop="unitName" :label="$t('productionBatches.unit')" min-width="120" show-overflow-tooltip />
      <el-table-column :label="$t('productionBatches.status')" width="100"><template #default="{ row }"><el-tag size="small" :type="batchStatusType[row.status]">{{ row.statusLabel }}</el-tag></template></el-table-column>
      <el-table-column :label="$t('productionBatches.startedBy')" min-width="140"><template #default="{ row }"><div>{{ row.startedBy }}</div><div class="tiny muted">{{ formatTime(row.startedTs) }}</div></template></el-table-column>
      <el-table-column prop="message" :label="$t('productionBatches.message')" min-width="180" show-overflow-tooltip />
    </el-table>
    <p v-if="!batchUsageLoading && !batchUsage.length" class="tiny muted">{{ $t('recipesView.noBatchesForVersion') }}</p>
  </el-drawer>

  <el-dialog v-model="compareDialog" :title="$t('recipesView.recipeComparison')" width="640px">
    <template v-if="compareResult">
      <p class="tiny">{{ $t('recipesView.differences', [compareResult.leftLabel, compareResult.rightLabel, compareResult.differences]) }}</p>
      <el-table :data="compareResult.rows" size="small" data-test="recipe-compare" :row-class-name="diffClass">
        <el-table-column prop="name" :label="$t('recipesView.parameters')" width="160" show-overflow-tooltip>
          <template #default="{ row }">
            <div>{{ row.name }}</div>
            <div v-if="row.leftTagId !== row.rightTagId" class="tiny muted">{{ compareTagText(row) }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('recipesView.left')" width="140" show-overflow-tooltip><template #default="{ row }">{{ fmt(row.left) }} {{ row.leftUnit ?? row.unit }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.right')" width="140" show-overflow-tooltip><template #default="{ row }">{{ fmt(row.right) }} {{ row.rightUnit ?? row.unit }}</template></el-table-column>
        <el-table-column label="" width="80" show-overflow-tooltip><template #default="{ row }"><el-tag v-if="row.different" size="small" type="warning">{{ $t('recipesView.different') }}</el-tag></template></el-table-column>
      </el-table>
    </template>
  </el-dialog>

  <el-dialog v-model="publishDialog" :title="$t('recipesView.publishReviewTitle')" width="680px" :close-on-click-modal="!publishing" :close-on-press-escape="!publishing" :show-close="!publishing" data-test="recipe-publish-dialog">
    <template v-if="publishTarget">
      <p><strong>{{ publishTarget.recipe.name }}</strong> v{{ publishTarget.version }}</p>
      <el-alert v-if="publishError" :title="publishError" type="error" :closable="false" show-icon data-test="recipe-publish-error" />
      <el-alert v-if="publishCompareError" :title="publishCompareError" type="error" :closable="false" show-icon data-test="recipe-publish-compare-error" />
      <p v-if="publishLoading" class="tiny muted" role="status" data-test="recipe-publish-loading">{{ $t('recipesView.publishDiffLoading') }}</p>
      <p v-else-if="publishFirstRelease" class="tiny muted" data-test="recipe-publish-first">{{ $t('recipesView.noPreviousPublished') }}</p>
      <template v-else-if="publishCompare">
        <p class="tiny" data-test="recipe-publish-summary">{{ $t('recipesView.publishChanges', [publishCompare.differences]) }}</p>
        <p class="tiny muted">{{ $t('recipesView.publishChangesHint') }}</p>
        <ul v-if="publishChangedRows.length" class="publish-changes" data-test="recipe-publish-changes">
          <li v-for="row in publishChangedRows" :key="row.key">
            <strong>{{ row.name }}</strong>：{{ publishChangeText(row) }}
          </li>
        </ul>
        <p v-else class="tiny muted" data-test="recipe-publish-nochanges">{{ $t('recipesView.publishNoChanges') }}</p>
      </template>
    </template>
    <template #footer>
      <el-button :disabled="publishing" @click="publishDialog = false">{{ $t('recipesView.cancel') }}</el-button>
      <el-button type="primary" :loading="publishing" :disabled="publishLoading || !!publishCompareError" data-test="recipe-publish-confirm" @click="confirmPublish()">{{ $t('recipesView.publish') }}</el-button>
    </template>
  </el-dialog>
</div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { notifySubmittedForApproval } from '../composables/pendingApprovalToast'
import { areaApi, deviceApi, realtimeApi, tagApi } from '../api'
import { recipeApi, type Recipe, type RecipeCompare, type RecipeCompareRow, type RecipeDownload, type RecipeParameter, type RecipeTemplate, type RecipeValue, type RecipeVersion } from '../api/recipes'
import { useRecipeDownloadConfirmation } from '../composables/useRecipeDownloadConfirmation'
import RecipeCheckSummary from '../components/RecipeCheckSummary.vue'
import RecipeDownloadResult from '../components/RecipeDownloadResult.vue'
import { formatRecipeNumber } from '../utils/recipeFormat'
import { productionBatchApi, type ProductionBatch } from '../api/productionBatches'
import { processUnitApi, type ProcessUnit } from '../api/processUnits'
import { continueFrom, errorMessage } from '../api/http'
import { useActionError } from '../composables/useActionError'
import { formatTime } from '../utils'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { usePolling } from '../composables/usePolling'
import { useEditDialog } from '../composables/useEditDialog'
import { readLastNumber, rememberNumber } from '../composables/lastChoice'
import { tr } from '../i18n'
import { controlBlockedOnMobile, loadClientPolicy } from '../mobile'

interface NamedTag { id: number; name: string; deviceId: number | null; writable: boolean }
const router = useRouter()
const tab = ref('recipes')
const loading = ref(false), downloadSection = ref<HTMLElement>(), lastSubmitted = ref<RecipeDownload | null>(null)
let disposed = false, refreshSeq = 0, downloadsSeq = 0
const templates = ref<RecipeTemplate[]>([]), recipes = ref<Recipe[]>([]), downloads = ref<RecipeDownload[]>([]), loadError = ref(''), areasError = ref(''), downloadsError = ref('')
const downloadsMore = ref(false), downloadsNext = ref<number | null>(null), downloadsLoadingOlder = ref(false)
let downloadsPaged = false
const { actionError, guard } = useActionError()
const templateError = ref(''), recipeError = ref(''), downloadError = ref(''), versionsError = ref('')
const auth = useAuthStore()
const canConfigureArea = (areaId?: number | null) => can(auth.user, 'Configure', areaId)
const canControlArea = (areaId?: number | null) => can(auth.user, 'Control', areaId)
const mobileBlocked = computed(() => controlBlockedOnMobile())
const units = ref<ProcessUnit[]>([])
const tags = ref<NamedTag[]>([]), devices = ref<{ id: number; name: string; areaId?: number | null }[]>([]), areas = ref<{ id: number; name: string }[]>([])
const configurableAreas = computed(() => areas.value.filter(a => canConfigureArea(a.id)))
const configurableTemplates = computed(() => templates.value.filter(t => canConfigureArea(t.areaId)))
function canConfigureTemplate(id: number | null): boolean {
  if (id == null) return false
  const template = templates.value.find(x => x.id === id)
  return !!template && canConfigureArea(template.areaId)
}
const templateFilter = ref<number | null>(null)
const recipeSearch = ref(''), templateSearch = ref(''), downloadSearch = ref(''), downloadState = ref('all'), downloadRecipeId = ref<number | null>(null)
function matches(query: string, ...values: unknown[]): boolean {
  const text = values.filter(v => v != null).join(' ').toLocaleLowerCase()
  return query.trim().toLocaleLowerCase().split(/\s+/).every(term => text.includes(term))
}
const filteredRecipes = computed(() => recipes.value.filter(r => (!templateFilter.value || r.templateId === templateFilter.value) && matches(recipeSearch.value, r.name, r.templateName, r.description, r.note, r.updatedBy, `#${r.id}`, valuesText(r))))
const filteredTemplates = computed(() => templates.value.filter(t => matches(templateSearch.value, t.name, t.description, areaName(t.areaId), `#${t.id}`, ...t.parameters.map(p => `${p.key} ${p.name} ${tagName(p.tagId)}`))))
const activeDownloads = computed(() => downloads.value.filter(d => ['Pending', 'Running'].includes(d.status)).length)
const hasDownloadFilters = computed(() => !!downloadSearch.value || !!downloadRecipeId.value || downloadState.value !== 'all')
const filteredDownloads = computed(() => downloads.value.filter(d => {
  if (downloadRecipeId.value && d.recipeId !== downloadRecipeId.value) return false
  if (downloadState.value === 'active' && !['Pending', 'Running'].includes(d.status)) return false
  if (downloadState.value === 'attention' && !['Failed', 'PartiallyApplied', 'Aborted', 'Rejected'].includes(d.status)) return false
  if (downloadState.value === 'completed' && d.status !== 'Completed') return false
  return matches(downloadSearch.value, `#${d.id}`, d.recipeName, d.requestedBy, d.approvedBy, d.message, ...d.results.map(r => `${r.name} ${r.key} ${r.message ?? ''}`))
}))
const downloadRecipeOptions = computed(() => {
  const options = new Map(recipes.value.map(r => [r.id, { id: r.id, name: r.name }]))
  for (const d of downloads.value) if (!options.has(d.recipeId)) options.set(d.recipeId, { id: d.recipeId, name: d.recipeName })
  return [...options.values()].sort((a, b) => a.name.localeCompare(b.name, undefined, { numeric: true }))
})
const latestDownload = computed(() => lastSubmitted.value ? downloads.value.find(d => d.id === lastSubmitted.value!.id) ?? lastSubmitted.value : null)
const downloadDetail = ref<RecipeDownload | null>(null), downloadDetailOpen = ref(false), verifying = ref(false)
type VerifyChoice = 'Matched' | 'Adjusted' | 'Unresolved' | 'Pending' | ''
const verifyForm = reactive<{ result: VerifyChoice; note: string }>({ result: '', note: '' })
const verifyResultCode: Record<Exclude<VerifyChoice, ''>, 1 | 2 | 3 | 4> = { Matched: 1, Adjusted: 2, Unresolved: 3, Pending: 4 }
const verifyResultLabels: Record<string, string> = {
  Matched: tr('recipesView.verifyMatched'),
  Adjusted: tr('recipesView.verifyAdjusted'),
  Unresolved: tr('recipesView.verifyUnresolved'),
  Pending: tr('recipesView.verifyPending'),
  None: tr('recipesView.notVerified')
}
function needsVerification(download: RecipeDownload): boolean {
  return download.needsVerification ?? (download.needsFieldCheck && !download.verifiedTs)
}
const verifyEvidence = computed(() => (downloadDetail.value?.results ?? []).filter(result =>
  result.status === 'unknown' || result.readBack == null && (result.status === 'done' || result.status === 'failed')))
async function openDownloadDetail(row: RecipeDownload): Promise<void> {
  try {
    downloadDetail.value = await recipeApi.downloadStatus(row.id)
    verifyForm.result = ''
    verifyForm.note = ''
    downloadDetailOpen.value = true
  } catch (e) {
    actionError.value = errorMessage(e, tr('recipesView.downloadDetailFailed'))
  }
}
async function submitVerify(): Promise<void> {
  const detail = downloadDetail.value
  if (!detail || verifying.value) return
  const result = verifyForm.result
  if (!result) { ElMessage.warning(tr('recipesView.verifySelectRequired')); return }
  const note = verifyForm.note.trim()
  const needsNote = result !== 'Matched' || verifyEvidence.value.length > 0
  if (needsNote && !note) { ElMessage.warning(tr('recipesView.verifyNoteRequired')); return }
  verifying.value = true
  try {
    const updated = await recipeApi.verify(detail.id, verifyResultCode[result], note || null)
    downloadDetail.value = updated
    const index = downloads.value.findIndex(row => row.id === updated.id)
    if (index >= 0) downloads.value[index] = updated
    ElMessage.success(tr('recipesView.verified'))
  } catch (e) {
    actionError.value = errorMessage(e, tr('recipesView.verifyFailed'))
  } finally { verifying.value = false }
}
function clearDownloadFilters(): void { downloadSearch.value = ''; downloadRecipeId.value = null; downloadState.value = 'all' }
async function showDownloads(recipeId: number): Promise<void> {
  clearDownloadFilters(); downloadRecipeId.value = recipeId; tab.value = 'recipes'
  await nextTick(); if (!disposed) downloadSection.value?.scrollIntoView({ block: 'start' })
}
const writableTags = computed(() => tags.value.filter(x => x.writable && x.deviceId != null))
const configurableTags = computed(() => writableTags.value.filter(t => canConfigureArea(devices.value.find(d => d.id === t.deviceId)?.areaId)))
const downloadType: Record<string, 'warning' | 'danger' | 'info' | undefined> = { Pending: 'warning', Running: 'warning', Completed: undefined, Failed: 'danger', PartiallyApplied: 'danger', Aborted: 'info', Rejected: 'info' }
const sourceLabels: Record<string, string> = { manual: tr('recipesView.edit'), upload: tr('recipesView.upload'), project: tr('recipesView.project'), restore: tr('recipesView.restore') }
function listedType(map: Record<string, 'warning' | 'danger' | 'info' | undefined>, key: string): 'warning' | 'danger' | 'info' | undefined {
  return Object.hasOwn(map, key) ? map[key] : 'info'
}

const fmt = (v: number | null | undefined) => formatRecipeNumber(v)
function parameterVersionLabel(row: Recipe): string {
  if (row.versionStatus === 'Draft') return tr('recipesView.draftVersionShort', [row.version])
  return row.publishedVersion ? tr('recipesView.publishedVersionShort', [row.publishedVersion]) : tr('recipesView.unpublished')
}
function downloadVersionLabel(row: Recipe): string {
  return row.publishedVersion ? tr('recipesView.downloadVersion', [row.publishedVersion]) : tr('recipesView.download')
}
function compareTagText(row: RecipeCompareRow): string {
  const left = row.leftTagId != null ? tagName(row.leftTagId) : '—'
  const right = row.rightTagId != null ? tagName(row.rightTagId) : '—'
  return tr('recipesView.publishTagChange', [left, right])
}
const areaName = (id: number) => areas.value.find(x => x.id === id)?.name ?? `#${id}`
function tagName(id: number): string {
  const t = tags.value.find(x => x.id === id); if (!t) return `#${id}`
  const d = devices.value.find(x => x.id === t.deviceId); return d ? `${d.name}/${t.name}` : t.name
}
function valuesText(r: Recipe): string {
  return recipeParameters(r).map(parameter => `${parameter.name}=${parameter.value}${parameter.unit}`).join('，')
}
function recipeParameters(r: Recipe) {
  return r.values.map(value => {
    const parameter = (r.parameters ?? []).find(x => x.key === value.key)
    return { key: value.key, name: parameter?.name ?? value.key, value: value.value, unit: parameter?.unit ?? '' }
  })
}

async function refresh(): Promise<void> {
  if (disposed) return
  const seq = ++refreshSeq; loading.value = true
  await Promise.all([loadDownloads(), (async () => {
    try {
      const [d, t, a, allTemplates, allRecipes, allUnits] = await Promise.all([
        deviceApi.list(), tagApi.list(),
        areaApi.list().then(list => ({ list, error: '' }), error => ({ list: areas.value, error: errorMessage(error, tr('recipesView.areasLoadFailed')) })),
        recipeApi.templates(), recipeApi.list(),
        processUnitApi.list().catch(() => units.value)
      ])
      if (disposed || seq !== refreshSeq) return
      devices.value = d; tags.value = t; areas.value = a.list; areasError.value = a.error
      templates.value = allTemplates; recipes.value = allRecipes; units.value = allUnits; loadError.value = ''
    } catch (e) {
      if (!disposed && seq === refreshSeq) loadError.value = errorMessage(e, tr('recipesView.failedLoad'))
    }
  })()])
  if (!disposed && seq === refreshSeq) loading.value = false
}
async function loadDownloads(): Promise<void> {
  const seq = ++downloadsSeq
  try {
    const page = await recipeApi.downloads()
    if (disposed || seq !== downloadsSeq) return
    if (downloadsPaged) {
      const ids = new Set(page.items.map(row => row.id))
      const floor = page.items.length ? page.items[page.items.length - 1].id : Number.MAX_SAFE_INTEGER
      const older = downloads.value.filter(row => !ids.has(row.id) && row.id < floor)
      downloads.value = [...page.items, ...older]
    } else {
      downloads.value = page.items
      const older = continueFrom(page, 200)
      downloadsMore.value = older.more; downloadsNext.value = older.next
    }
    downloadsError.value = ''
  } catch (e) {
    if (!disposed && seq === downloadsSeq) downloadsError.value = errorMessage(e, tr('recipesView.downloadsLoadFailed'))
  }
}
async function loadOlderDownloads(): Promise<void> {
  if (downloadsLoadingOlder.value || downloadsNext.value == null) return
  downloadsLoadingOlder.value = true
  const seq = ++downloadsSeq
  try {
    const page = await recipeApi.downloads(undefined, downloadsNext.value)
    if (disposed || seq !== downloadsSeq) return
    const ids = new Set(downloads.value.map(row => row.id))
    downloads.value = [...downloads.value, ...page.items.filter(row => !ids.has(row.id))]
    downloadsPaged = true
    const older = continueFrom(page, 200)
    downloadsMore.value = older.more; downloadsNext.value = older.next; downloadsError.value = ''
  } catch (e) {
    if (!disposed && seq === downloadsSeq) downloadsError.value = errorMessage(e, tr('designReview2.loadOlderFailed'))
  } finally { downloadsLoadingOlder.value = false }
}

const templateDialog = ref(false), savingTemplate = ref(false)
const templateForm = reactive<{ id?: number; name: string; areaId: number; unitId: number | null; stagingApplyTagId: number | null; description: string | null; dualApproval: boolean; revision: number; parameters: RecipeParameter[] }>({ name: '', areaId: 1, unitId: null, stagingApplyTagId: null, description: null, dualApproval: false, revision: 0, parameters: [] })
const optionalText = (value: string | null | undefined): string | null => value === '' || value == null ? null : value
const templateEditor = useEditDialog({ visible: templateDialog, saving: savingTemplate, snapshot: () => JSON.stringify({
  ...templateForm,
  description: optionalText(templateForm.description),
  parameters: templateForm.parameters.map(parameter => ({ ...parameter, unit: optionalText(parameter.unit) }))
}), save: saveTemplate })
function editTemplate(t?: RecipeTemplate): void {
  if (savingTemplate.value) return
  const areaId = configurableAreas.value[0]?.id
  if (!t && areaId == null) return
  templateError.value = ''
  Object.assign(templateForm, t ? { ...t, unitId: t.unitId ?? null, stagingApplyTagId: t.stagingApplyTagId ?? null, parameters: t.parameters.map(p => ({ ...p, stagingTagId: p.stagingTagId ?? null })) } : { id: undefined, name: '', areaId, unitId: null, stagingApplyTagId: null, description: null, dualApproval: false, revision: 0, parameters: [] })
  templateDialog.value = true
}
function validateTemplateParameters(): string | null {
  for (const [index, parameter] of templateForm.parameters.entries()) {
    if (!parameter.tagId) return tr('recipesView.pickTagForParameter', [index + 1])
    if (!parameter.name.trim()) return tr('recipesView.nameParameter', [index + 1])
  }
  return null
}
async function saveTemplate(): Promise<void> {
  if (savingTemplate.value || disposed) return
  const parameterError = validateTemplateParameters()
  if (parameterError) { templateError.value = parameterError; return }
  savingTemplate.value = true
  const payload = JSON.parse(JSON.stringify(templateForm))
  try {
    if (await guard(() => recipeApi.saveTemplate(payload), tr('recipesView.saveFailed'), templateError) && !disposed) { templateDialog.value = false; ElMessage.success(tr('recipesView.saved')); await refresh() }
  } finally { savingTemplate.value = false }
}
async function removeTemplate(t: RecipeTemplate): Promise<void> {
  try { await ElMessageBox.confirm(tr('recipesView.deleteTemplateAllItsRecipes', [t.name]), tr('recipesView.delete'), { type: 'warning', cancelButtonText: tr('recipesView.cancel') }) } catch { return }
  if (await guard(() => recipeApi.removeTemplate(t.id), tr('recipesView.deleteFailed'), actionError)) await refresh()
}

type RecipeValueSource = 'existing' | 'default' | 'live' | 'manual'
const valueSourceLabels: Record<RecipeValueSource, string> = {
  existing: tr('recipesView.valueSourceExisting'),
  default: tr('recipesView.valueSourceDefault'),
  live: tr('recipesView.valueSourceLive'),
  manual: tr('recipesView.valueSourceManual')
}
const recipeDialog = ref(false), savingRecipe = ref(false)
const recipeForm = reactive<{ id?: number; templateId: number; name: string; description: string | null; note: string | null; version: number; values: Record<string, number | undefined>; valueSources: Record<string, RecipeValueSource> }>({ templateId: 0, name: '', description: null, note: null, version: 0, values: {}, valueSources: {} })
const recipeEditor = useEditDialog({ visible: recipeDialog, saving: savingRecipe, snapshot: () => JSON.stringify({
  ...recipeForm,
  valueSources: undefined,
  description: optionalText(recipeForm.description), note: optionalText(recipeForm.note)
}), save: saveRecipe })
const formTemplate = computed(() => templates.value.find(x => x.id === recipeForm.templateId))
function fillDefaults(): void {
  const values: Record<string, number | undefined> = {}
  const sources: Record<string, RecipeValueSource> = {}
  for (const parameter of formTemplate.value?.parameters ?? []) {
    const current = recipeForm.values[parameter.key]
    if (current != null) { values[parameter.key] = current; sources[parameter.key] = 'existing' }
    else if (parameter.defaultValue != null) { values[parameter.key] = parameter.defaultValue; sources[parameter.key] = 'default' }
    else values[parameter.key] = undefined
  }
  recipeForm.values = values
  recipeForm.valueSources = sources
}
function markManual(key: string): void {
  if (recipeForm.values[key] != null) recipeForm.valueSources[key] = 'manual'
}
function missingParameter(): string | null {
  for (const parameter of formTemplate.value?.parameters ?? []) {
    if (recipeForm.values[parameter.key] == null) return tr('recipesView.valueRequiredFor', [parameter.name])
  }
  return null
}
function editRecipe(r?: Recipe): void {
  if (savingRecipe.value) return
  const rememberedTemplate = readLastNumber('recipe-template')
  const templateId = templateFilter.value && canConfigureTemplate(templateFilter.value)
    ? templateFilter.value
    : rememberedTemplate != null && configurableTemplates.value.some(template => template.id === rememberedTemplate) ? rememberedTemplate : configurableTemplates.value[0]?.id ?? 0
  recipeError.value = ''
  Object.assign(recipeForm, r ? { id: r.id, templateId: r.templateId, name: r.name, description: r.description, note: null, version: r.version, values: Object.fromEntries(r.values.map(v => [v.key, v.value])), valueSources: {} }
    : { id: undefined, templateId, name: '', description: null, note: null, version: 0, values: {}, valueSources: {} })
  fillDefaults(); recipeDialog.value = true
}
const loadingLiveValues = ref(false)

function copyRecipe(r: Recipe): void {
  if (savingRecipe.value) return
  recipeError.value = ''
  Object.assign(recipeForm, {
    id: undefined,
    templateId: r.templateId,
    name: tr('recipesView.copy', [r.name]).slice(0, 100),
    description: r.description,
    note: null,
    version: 0,
    values: Object.fromEntries(r.values.map(v => [v.key, v.value])),
    valueSources: {}
  })
  fillDefaults()
  recipeDialog.value = true
}

let liveValuesSeq = 0
watch(recipeDialog, visible => { if (!visible) { liveValuesSeq++; loadingLiveValues.value = false } }, { flush: 'sync' })
async function fillLiveValues(): Promise<void> {
  const parameters = formTemplate.value?.parameters ?? []
  if (!parameters.length || loadingLiveValues.value) return
  const seq = ++liveValuesSeq
  const templateId = recipeForm.templateId
  loadingLiveValues.value = true
  recipeError.value = ''
  try {
    const values = await realtimeApi.get(parameters.map(parameter => parameter.tagId))
    if (seq !== liveValuesSeq || !recipeDialog.value || recipeForm.templateId !== templateId) return
    const byTag = new Map(values.map(value => [value.tagId, value]))
    let missing = 0
    for (const parameter of parameters) {
      const value = byTag.get(parameter.tagId)
      if (value && value.quality === 'Good' && Number.isFinite(value.value)) {
        recipeForm.values[parameter.key] = value.value
        recipeForm.valueSources[parameter.key] = 'live'
      }
      else missing++
    }
    if (missing) ElMessage.warning(tr('recipesView.noLiveValueParametersKept', [missing]))
    else ElMessage.success(tr('recipesView.filledLiveValuesAllParameters'))
  } catch (error) {
    if (seq !== liveValuesSeq || !recipeDialog.value || recipeForm.templateId !== templateId) return
    recipeError.value = errorMessage(error, tr('recipesView.failedLoadLiveValuesPlease'))
  } finally {
    if (seq === liveValuesSeq) loadingLiveValues.value = false
  }
}

async function saveRecipe(): Promise<void> {
  if (savingRecipe.value || disposed) return
  const missing = missingParameter()
  if (missing) { recipeError.value = missing; return }
  const values = Object.entries(recipeForm.values)
    .filter(([, value]) => value != null)
    .map(([key, value]) => ({ key, value: Number(value) }))
  const payload = {
    id: recipeForm.id, templateId: recipeForm.templateId, name: recipeForm.name, description: recipeForm.description,
    note: recipeForm.note, version: recipeForm.version, values
  }
  savingRecipe.value = true
  try {
    if (await guard(async () => { const r = await recipeApi.save(payload); if (!disposed && r.warnings.length) ElMessage.warning(r.warnings.join('；')) }, tr('recipesView.saveFailed'), recipeError) && !disposed) {
      rememberNumber('recipe-template', recipeForm.templateId)
      recipeDialog.value = false; ElMessage.success(tr('recipesView.savedAsNewVersion')); await refresh()
    }
  } finally { savingRecipe.value = false }
}
async function removeRecipe(r: Recipe): Promise<void> {
  try { await ElMessageBox.confirm(tr('recipesView.deleteRecipeAllItsVersions', [r.name]), tr('recipesView.delete'), { type: 'warning', cancelButtonText: tr('recipesView.cancel') }) } catch { return }
  if (await guard(() => recipeApi.remove(r.id), tr('recipesView.deleteFailed'), actionError)) await refresh()
}
const versionStatusLabels: Record<string, string> = {
  Draft: tr('recipesView.versionDraft'),
  Published: tr('recipesView.versionPublished'),
  Retired: tr('recipesView.versionRetired')
}
const versionStatusType: Record<string, 'warning' | 'success' | 'info'> = { Draft: 'warning', Published: 'success', Retired: 'info' }
function parameterName(row: RecipeVersion, key: string): string {
  return row.parameters.find(parameter => parameter.key === key)?.name ?? key
}
const publishDialog = ref(false), publishing = ref(false), publishLoading = ref(false), publishFirstRelease = ref(false)
const publishTarget = ref<{ recipe: Recipe; version: number } | null>(null)
const publishCompare = ref<RecipeCompare | null>(null), publishError = ref(''), publishCompareError = ref('')
let publishSeq = 0
const publishChangedRows = computed(() => (publishCompare.value?.rows ?? []).filter(row => row.different))
function publishChangeText(row: RecipeCompareRow): string {
  const parts: string[] = []
  if (row.left !== row.right && (row.left != null || row.right != null))
    parts.push(tr('recipesView.publishValueChange', [fmt(row.left), fmt(row.right)]))
  if ((row.leftUnit ?? '') !== (row.rightUnit ?? ''))
    parts.push(tr('recipesView.publishUnitChange', [row.leftUnit ?? '—', row.rightUnit ?? '—']))
  if (row.leftTagId !== row.rightTagId)
    parts.push(tr('recipesView.publishTagChange', [row.leftTagId != null ? tagName(row.leftTagId) : '—', row.rightTagId != null ? tagName(row.rightTagId) : '—']))
  return parts.join('；')
}
async function openPublishReview(recipe: Recipe, version: number): Promise<void> {
  if (publishing.value) return
  publishTarget.value = { recipe, version }
  publishDialog.value = true
  publishError.value = ''; publishCompareError.value = ''; publishCompare.value = null
  publishFirstRelease.value = recipe.publishedVersion == null
  publishLoading.value = !publishFirstRelease.value
  const seq = ++publishSeq
  if (publishFirstRelease.value) return
  try {
    const result = await recipeApi.compare(recipe.id, version, String(recipe.id), recipe.publishedVersion!)
    if (seq === publishSeq) publishCompare.value = result
  } catch (e) {
    if (seq === publishSeq) publishCompareError.value = errorMessage(e, tr('recipesView.publishDiffFailed'))
  } finally {
    if (seq === publishSeq) publishLoading.value = false
  }
}
async function confirmPublish(): Promise<void> {
  const target = publishTarget.value
  if (!target || publishing.value) return
  publishing.value = true
  publishError.value = ''
  try {
    await recipeApi.publish(target.recipe.id, target.version)
    ElMessage.success(tr('recipesView.published'))
    publishDialog.value = false
    await refresh()
    if (versionsDialog.value) await loadVersions(target.recipe)
  } catch (e) {
    publishError.value = errorMessage(e, tr('recipesView.publishFailed'))
  } finally { publishing.value = false }
}
function publishRecipe(row: Recipe): void { void openPublishReview(row, row.version) }
async function retireRecipe(row: Recipe): Promise<void> {
  if (!row.publishedVersion) return
  try { await ElMessageBox.confirm(tr('recipesView.retireConfirm', [row.name, row.publishedVersion]), tr('recipesView.retire'), { type: 'warning', cancelButtonText: tr('recipesView.cancel') }) } catch { return }
  if (await guard(() => recipeApi.retire(row.id), tr('recipesView.retireFailed'), actionError)) {
    ElMessage.success(tr('recipesView.retired')); await refresh(); await loadVersions(row)
  }
}
function publishVersion(version: RecipeVersion): void {
  const recipe = versionsRecipe.value
  if (recipe) void openPublishReview(recipe, version.version)
}
async function restoreVersion(version: RecipeVersion): Promise<void> {
  const recipe = versionsRecipe.value
  if (!recipe) return
  try { await ElMessageBox.confirm(tr('recipesView.restoreConfirm', [version.version]), tr('recipesView.restore'), { type: 'warning', cancelButtonText: tr('recipesView.cancel') }) } catch { return }
  if (await guard(() => recipeApi.restore(recipe.id, version.version), tr('recipesView.restoreFailed'), versionsError)) {
    ElMessage.success(tr('recipesView.restored')); await refresh(); await loadVersions(recipe)
  }
}
function simulatedUploadNames(error: unknown): string | null {
  const data = (error as { response?: { data?: { code?: string; parameters?: string[]; message?: string } } }).response?.data
  if (data?.code !== 'recipe.simulated') return null
  return (data.parameters ?? []).join('、') || data.message || ''
}
async function upload(r: Recipe | null): Promise<void> {
  const templateId = r?.templateId ?? templateFilter.value; if (!templateId) return
  let input = ''
  try { input = (await ElMessageBox.prompt(r ? tr('recipesView.saveCurrentValuesParameterTags', [r.name]) : tr('recipesView.newRecipeName'), tr('recipesView.uploadFromField'), { inputValue: r ? tr('recipesView.uploadFromField') : '', inputPattern: r ? undefined : /\S/, inputErrorMessage: tr('recipesView.enterName') })).value ?? '' } catch { return }
  const run = (confirmSimulated: boolean) => recipeApi.upload(templateId, r?.id ?? null, r ? null : input.trim(), r ? input : null, confirmSimulated)
    .then(res => { if (res.warnings.length) ElMessage.warning(res.warnings.join('；')) })
  try {
    await run(false)
  } catch (error) {
    const names = simulatedUploadNames(error)
    if (names == null) {
      actionError.value = errorMessage(error, tr('recipesView.uploadFailed'))
      return
    }
    try { await ElMessageBox.confirm(tr('recipesView.confirmUploadSimulated', [names]), tr('recipesView.confirmUploadSimulatedTitle'), { type: 'warning', cancelButtonText: tr('recipesView.cancel') }) } catch { return }
    if (!await guard(() => run(true), tr('recipesView.uploadFailed'), actionError)) return
  }
  ElMessage.success(tr('recipesView.uploaded')); await refresh()
}

const downloadDialog = ref(false), downloadRecipe = ref<Recipe | null>(null)
const {
  check: checkResult, checking, submitting, differences, needsReconfirm, message: confirmationMessage,
  canConfirm: canConfirmDownload, begin: beginDownload, confirm: submitDownload, invalidate: invalidateDownload
} = useRecipeDownloadConfirmation()
watch(downloadDialog, visible => { if (!visible) invalidateDownload() }, { flush: 'sync' })
function closeDownload(done: () => void): void { if (!submitting.value) done() }

async function prepareDownload(r: Recipe): Promise<void> {
  if (controlBlockedOnMobile()) { actionError.value = tr('screenRuntime.mobileControlBlocked'); return }
  if (disposed || submitting.value || (checking.value && downloadRecipe.value?.id === r.id && downloadRecipe.value.version === r.version)) return
  const target: Recipe = { ...JSON.parse(JSON.stringify(r)), version: r.publishedVersion ?? r.version }
  downloadRecipe.value = target; downloadError.value = ''; downloadDialog.value = true
  try {
    const result = await beginDownload(target)
    if (disposed || !downloadDialog.value || !result) return
    if (result.recipeId !== target.id || result.version !== target.version) downloadError.value = tr('recipesView.checkMismatch')
  } catch (e) {
    if (!disposed && downloadDialog.value) downloadError.value = errorMessage(e, tr('recipesView.preCheckFailed'))
  }
}
async function confirmDownload(): Promise<void> {
  if (controlBlockedOnMobile()) { downloadError.value = tr('screenRuntime.mobileControlBlocked'); return }
  if (disposed || !downloadRecipe.value) return
  const { id } = downloadRecipe.value
  downloadError.value = ''
  try {
    const d = await submitDownload()
    if (disposed) return
    if (!d) {
      if (!differences.value.length && confirmationMessage.value) downloadError.value = confirmationMessage.value
      return
    }
    lastSubmitted.value = d; downloads.value = [d, ...downloads.value.filter(row => row.id !== d.id)]
    if (d.status === 'Rejected') { downloadError.value = d.message || tr('recipesView.notSent'); invalidateDownload(); return }
    if (d.status === 'Pending') notifySubmittedForApproval(tr('recipesView.submittedAnotherAuthorizedUserMust'))
    else if (['Running', 'Completed'].includes(d.status)) ElMessage.success(tr('recipesView.startDownload', [d.id]))
    downloadDialog.value = false
    await refresh(); if (!disposed) await showDownloads(id)
  } catch (e) {
    if (disposed) return
    invalidateDownload()
    if ((e as { response?: unknown }).response) downloadError.value = errorMessage(e, tr('recipesView.downloadFailed'))
    else { downloadError.value = tr('commandUx.recipeOutcomeUnknown'); void loadDownloads() }
  }
}
function startAsBatch(row: Recipe): void {
  if (!row.publishedVersion) { actionError.value = tr('recipesView.noPublished'); return }
  void router.push({ path: '/production/batches', query: { recipeId: String(row.id), version: String(row.publishedVersion) } })
}
async function abort(d: RecipeDownload): Promise<void> {
  if (controlBlockedOnMobile()) { actionError.value = tr('screenRuntime.mobileControlBlocked'); return }
  try { await ElMessageBox.confirm(tr('recipesView.abortConfirm', [d.recipeName, d.id]), tr('recipesView.abort'), { type: 'warning', cancelButtonText: tr('recipesView.cancel'), confirmButtonText: tr('recipesView.abort') }) } catch { return }
  if (await guard(() => recipeApi.abort(d.id), tr('recipesView.abortFailed'), actionError)) await refresh()
}

const versionsDialog = ref(false), versionsRecipe = ref<Recipe | null>(null), versions = ref<RecipeVersion[]>([])
const batchUsageOpen = ref(false), batchUsageLoading = ref(false), batchUsageError = ref('')
const batchUsage = ref<ProductionBatch[]>([]), batchUsageTarget = ref<{ recipe: Recipe; version: RecipeVersion } | null>(null)
const batchStatusType: Record<string, 'warning' | 'danger' | 'success' | 'info'> = {
  Starting: 'warning', Running: 'warning', Completed: 'success', Failed: 'danger', Aborted: 'info', NeedsConfirmation: 'warning'
}
async function openRecipeBatches(recipe: Recipe, version: RecipeVersion): Promise<void> {
  batchUsageTarget.value = { recipe, version }
  batchUsageOpen.value = true
  batchUsageLoading.value = true
  batchUsageError.value = ''
  try {
    batchUsage.value = (await productionBatchApi.list(undefined, undefined, recipe.id, version.version)).items
  } catch (e) {
    batchUsageError.value = errorMessage(e, tr('recipesView.batchesLoadFailed'))
  } finally { batchUsageLoading.value = false }
}
async function loadVersions(r: Recipe): Promise<void> {
  const fresh = recipes.value.find(item => item.id === r.id) ?? r
  versionsRecipe.value = fresh
  versionsError.value = ''
  await guard(async () => { versions.value = await recipeApi.versions(r.id) }, tr('recipesView.failedLoad'), versionsError)
}
async function showVersions(r: Recipe): Promise<void> {
  versionsError.value = ''
  if (await guard(async () => { versions.value = await recipeApi.versions(r.id) }, tr('recipesView.failedLoad'), actionError)) {
    versionsRecipe.value = r
    versionsDialog.value = true
  }
}
const diffClass = ({ row }: { row: { different: boolean } }) => row.different ? 'diff-row' : ''
const compareDialog = ref(false), compareResult = ref<RecipeCompare | null>(null)
async function compare(r: Recipe, leftVersion: number | null, right: string, rightVersion: number | null): Promise<void> {
  const target = versionsDialog.value ? versionsError : actionError
  if (await guard(async () => { compareResult.value = await recipeApi.compare(r.id, leftVersion, right, rightVersion) }, tr('recipesView.compareFailed'), target)) compareDialog.value = true
}

// Pending approvals and running downloads both need progress updates, even when filters hide them.
usePolling(loadDownloads, 1000, { enabled: () => !loading.value && activeDownloads.value > 0 })
const route = useRoute()
function scrollToDownloads(): void {
  if (route.hash !== '#downloads') return
  void nextTick(() => downloadSection.value?.scrollIntoView({ block: 'start' }))
}
watch(() => route.hash, scrollToDownloads)
onMounted(async () => {
  void loadClientPolicy()
  await refresh()
  scrollToDownloads()
  const downloadId = Number(route.query.downloadId)
  if (Number.isFinite(downloadId) && downloadId > 0) {
    const row = downloads.value.find(download => download.id === downloadId)
    if (row) await openDownloadDetail(row)
    else {
      try { downloadDetail.value = await recipeApi.downloadStatus(downloadId); downloadDetailOpen.value = true }
      catch { /* deep link to an inaccessible or removed record */ }
    }
  }
})
onBeforeUnmount(() => { disposed = true; refreshSeq++; downloadsSeq++; invalidateDownload() })
</script>

<style scoped>
.danger { color: var(--el-color-danger); }
.recipe-meta { font-size: var(--scada-fs-caption); overflow-wrap: anywhere; }
.recipe-parameters { margin: 0; font-size: var(--scada-fs-body); }
.recipe-parameters > div { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); align-items: baseline; gap: 4px 12px; padding: 3px 0; }
.recipe-parameters dt, .recipe-parameters dd { margin: 0; overflow-wrap: anywhere; }
.recipe-parameters dd { font-variant-numeric: tabular-nums; }
.recipe-parameter-unit { margin-left: 4px; color: var(--scada-text-secondary); }
.recipe-parameter-details { margin-top: 6px; }
.recipe-parameter-details summary { cursor: pointer; color: var(--scada-primary); padding: 6px 0; }
.recipe-actions { display: flex; align-items: center; flex-wrap: wrap; gap: 6px; }
.recipe-actions .el-button + .el-button { margin-left: 0; }
.download-section { scroll-margin-top: 70px; }.download-section .catalog-filters { margin-top: 12px; }
.recipe-latest { margin: 0 0 8px; }
.check-refusal-groups { margin: 6px 0; }
:deep(.diff-row) { background: var(--el-color-warning-light-9); }
:deep(.stale-row), :deep(.over-tolerance-row) { background: var(--el-color-warning-light-9); }
</style>
