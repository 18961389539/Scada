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
              <div class="recipe-meta muted">{{ row.templateName }} · v{{ row.version }}</div>
              <div v-if="row.description" class="recipe-meta muted">{{ row.description }}</div>
              <el-button link :data-test="`recipe-records-${row.id}`" @click="showDownloads(row.id)">{{ $t('recipesView.viewDownloads') }}</el-button>
            </template>
          </el-table-column>
          <el-table-column :label="$t('recipesView.parameters')" min-width="240" show-overflow-tooltip><template #default="{ row }">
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
            <el-button v-if="canControlArea(row.areaId)" size="small" type="primary" :loading="checking && downloadRecipe?.id === row.id" :disabled="mobileBlocked || submitting" :data-test="`recipe-download-${row.id}`" @click="prepareDownload(row)">{{ $t('recipesView.download') }}</el-button>
            <el-button v-if="canConfigureArea(row.areaId)" size="small" @click="editRecipe(row)">{{ $t('recipesView.edit') }}</el-button>
            <el-dropdown trigger="click" :disabled="submitting">
              <el-button size="small" :disabled="submitting" :data-test="`recipe-more-${row.id}`">{{ $t('ux.tables.more') }}</el-button>
              <template #dropdown><el-dropdown-menu>
                <el-dropdown-item v-if="canConfigureTemplate(row.templateId)" :data-test="`recipe-copy-${row.id}`" @click="copyRecipe(row)">{{ $t('recipesView.copyRecipe') }}</el-dropdown-item>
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
          <el-table-column :label="$t('recipesView.parameters')" min-width="320" show-overflow-tooltip><template #default="{ row }">
            <div v-for="r in row.results" :key="r.key" class="tiny">
              <el-tag size="small" :class="{ 'tag-quiet': listedType(paramType, r.status) == null }" :type="listedType(paramType, r.status)">{{ paramLabels[r.status] ?? r.status }}</el-tag> {{ r.name }}：{{ fmt(r.before) }} → <strong>{{ r.target }}</strong>
              <span v-if="r.readBack != null">{{ $t('recipesView.readBack', [r.readBack]) }}</span> <span class="muted">{{ r.status === 'done' ? '' : r.message }}</span>
            </div>
          </template></el-table-column>
          <el-table-column :label="$t('recipesView.execute')" min-width="220" show-overflow-tooltip>
            <template #default="{ row }">
              <span class="tiny">{{ row.requestedBy }}{{ row.approvedBy ? $t('recipesView.approval', [row.approvedBy]) : '' }} · {{ formatTime(row.createdTs) }}</span>
              <div class="tiny" :class="row.status === 'PartiallyApplied' ? 'danger' : 'muted'">{{ row.message }}</div>
            </template>
          </el-table-column>
          <el-table-column label="" width="80">
            <template #default="{ row }">
              <el-button
                v-if="row.status === 'Running' && canControlArea(row.areaId)" size="small" type="danger" :disabled="mobileBlocked"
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
    v-model="templateDialog" :title="templateForm.id ? $t('recipesView.editRecipeTemplate') : $t('recipesView.newRecipeTemplate')" width="900px"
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
    </el-form>
    <el-table :data="templateForm.parameters" :inert="savingTemplate" size="small" data-test="template-params">
      <el-table-column :label="$t('recipesView.key')" width="120"><template #default="{ row }"><el-input v-model="row.key" size="small" placeholder="temp" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.name')" width="130"><template #default="{ row }"><el-input v-model="row.name" size="small" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.tags')" min-width="200"><template #default="{ row }"><el-select v-model="row.tagId" filterable size="small"><el-option v-for="t in configurableTags" :key="t.id" :value="t.id" :label="tagName(t.id)" /></el-select></template></el-table-column>
      <el-table-column :label="$t('recipesView.unit')" width="80"><template #default="{ row }"><el-input v-model="row.unit" size="small" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.lowLimit')" width="100"><template #default="{ row }"><el-input-number v-model="row.min" size="small" :controls="false" style="width: 80px" /></template></el-table-column>
      <el-table-column :label="$t('recipesView.highLimit')" width="100"><template #default="{ row }"><el-input-number v-model="row.max" size="small" :controls="false" style="width: 80px" /></template></el-table-column>
      <el-table-column label="" width="60"><template #default="{ $index }"><el-button size="small" link type="danger" @click="templateForm.parameters.splice($index, 1)">{{ $t('recipesView.del') }}</el-button></template></el-table-column>
    </el-table>
    <el-button
      size="small" :disabled="savingTemplate" style="margin-top: 8px" data-test="template-add-param"
      @click="templateForm.parameters.push({ key: `p${templateForm.parameters.length + 1}`, name: '', tagId: configurableTags[0]?.id ?? 0, unit: null, min: null, max: null, defaultValue: null })">{{ $t('recipesView.addParameter') }}</el-button>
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
        <el-input-number v-model="recipeForm.values[p.key]" :min="p.min ?? undefined" :max="p.max ?? undefined" :data-test="`recipe-value-${p.key}`" />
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

  <el-dialog v-model="downloadDialog" :title="$t('recipesView.confirmRecipeDownload')" width="760px" :close-on-click-modal="!submitting" :close-on-press-escape="!submitting" :show-close="!submitting" :before-close="closeDownload" data-test="recipe-download-dialog">
    <el-alert v-if="downloadError" :title="downloadError" type="error" :closable="false" show-icon style="margin-bottom: 8px" data-test="recipe-download-error" />
    <p v-if="downloadRecipe">{{ $t('recipesView.recipes') }} <strong>{{ downloadRecipe.name }}</strong> v{{ downloadRecipe.version }}</p>
    <p v-if="checking" role="status" data-test="recipe-checking">{{ $t('recipesView.checking') }}</p>
    <el-button v-else-if="downloadError" data-test="recipe-check-retry" :disabled="submitting" @click="prepareDownload(downloadRecipe!)">{{ $t('recipesView.retryCheck') }}</el-button>
    <template v-if="checkResult">
      <el-tag v-if="checkResult.dualApproval" size="small" type="warning">{{ $t('recipesView.dualApprovalRequired') }}</el-tag>
      <el-table :data="checkResult.parameters" size="small" data-test="recipe-check">
        <el-table-column prop="name" :label="$t('recipesView.parameters')" width="120" show-overflow-tooltip />
        <el-table-column prop="tagName" :label="$t('recipesView.tags')" min-width="160" show-overflow-tooltip />
        <el-table-column :label="$t('recipesView.currentTarget')" width="170" show-overflow-tooltip><template #default="{ row }">{{ fmt(row.current) }} → <strong>{{ row.target }}</strong> {{ row.unit }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.check')" min-width="220" show-overflow-tooltip>
          <template #default="{ row }">
            <span v-if="row.refusals.length" class="tiny danger">{{ row.refusals.join('；') }}</span>
            <el-tag v-else class="tag-quiet" :type="undefined" size="small">{{ $t('recipesView.passed') }}</el-tag>
          </template>
        </el-table-column>
      </el-table>
      <p v-if="!checkResult.ok" class="danger tiny">{{ $t('recipesView.someParametersFailedChecksBatch') }}</p>
      <p v-for="reason in checkResult.refusals" :key="reason" class="danger tiny">{{ reason }}</p>
    </template>
    <template #footer>
      <el-button :disabled="submitting" @click="downloadDialog = false">{{ $t('recipesView.cancel') }}</el-button>
      <el-button type="primary" :loading="submitting" :disabled="mobileBlocked || !canConfirmDownload" data-test="recipe-download-confirm" @click="confirmDownload()">{{ checkResult?.dualApproval ? $t('recipesView.submitApproval') : $t('recipesView.confirmDownload') }}</el-button>
    </template>
  </el-dialog>

  <el-dialog v-model="versionsDialog" :title="$t('recipesView.versionHistory', [versionsRecipe?.name ?? ''])" width="760px">
    <el-alert v-if="versionsError" :title="versionsError" type="error" :closable="false" show-icon style="margin-bottom: 8px" data-test="recipe-versions-error" />
    <el-table :data="versions" size="small" data-test="recipe-versions">
      <el-table-column :label="$t('recipesView.version')" width="70" show-overflow-tooltip><template #default="{ row }">v{{ row.version }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.source')" width="80" show-overflow-tooltip><template #default="{ row }">{{ sourceLabels[row.source] ?? row.source }}</template></el-table-column>
      <el-table-column :label="$t('recipesView.value')" min-width="260" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.values.map((v: RecipeValue) => `${v.key}=${v.value}`).join('，') }}</span></template></el-table-column>
      <el-table-column :label="$t('recipesView.edit2')" min-width="160" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.createdBy }} · {{ formatTime(row.createdTs) }}</span><div class="tiny muted">{{ row.note }}</div></template></el-table-column>
      <el-table-column label="" width="150"><template #default="{ row }">
        <el-button size="small" @click="compare(versionsRecipe!, row.version, String(versionsRecipe!.id), versionsRecipe!.version)">{{ $t('recipesView.compareWithCurrent') }}</el-button>
      </template></el-table-column>
    </el-table>
  </el-dialog>

  <el-dialog v-model="compareDialog" :title="$t('recipesView.recipeComparison')" width="640px">
    <template v-if="compareResult">
      <p class="tiny">{{ $t('recipesView.differences', [compareResult.leftLabel, compareResult.rightLabel, compareResult.differences]) }}</p>
      <el-table :data="compareResult.rows" size="small" data-test="recipe-compare" :row-class-name="diffClass">
        <el-table-column prop="name" :label="$t('recipesView.parameters')" width="140" show-overflow-tooltip />
        <el-table-column :label="$t('recipesView.left')" width="140" show-overflow-tooltip><template #default="{ row }">{{ fmt(row.left) }} {{ row.unit }}</template></el-table-column>
        <el-table-column :label="$t('recipesView.right')" width="140" show-overflow-tooltip><template #default="{ row }">{{ fmt(row.right) }} {{ row.unit }}</template></el-table-column>
        <el-table-column label="" width="80" show-overflow-tooltip><template #default="{ row }"><el-tag v-if="row.different" size="small" type="warning">{{ $t('recipesView.different') }}</el-tag></template></el-table-column>
      </el-table>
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
import { recipeApi, type Recipe, type RecipeCheck, type RecipeCompare, type RecipeDownload, type RecipeParameter, type RecipeTemplate, type RecipeValue, type RecipeVersion } from '../api/recipes'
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
let disposed = false, refreshSeq = 0, downloadsSeq = 0, checkSeq = 0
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
function clearDownloadFilters(): void { downloadSearch.value = ''; downloadRecipeId.value = null; downloadState.value = 'all' }
async function showDownloads(recipeId: number): Promise<void> {
  clearDownloadFilters(); downloadRecipeId.value = recipeId; tab.value = 'recipes'
  await nextTick(); if (!disposed) downloadSection.value?.scrollIntoView({ block: 'start' })
}
const writableTags = computed(() => tags.value.filter(x => x.writable && x.deviceId != null))
const configurableTags = computed(() => writableTags.value.filter(t => canConfigureArea(devices.value.find(d => d.id === t.deviceId)?.areaId)))
const downloadType: Record<string, 'warning' | 'danger' | 'info' | undefined> = { Pending: 'warning', Running: 'warning', Completed: undefined, Failed: 'danger', PartiallyApplied: 'danger', Aborted: 'info', Rejected: 'info' }
const paramLabels: Record<string, string> = { pending: tr('recipesView.wait'), done: tr('recipesView.done'), failed: tr('recipesView.failed'), unknown: tr('recipesView.unknown'), skipped: tr('recipesView.notWritten') }
const paramType: Record<string, 'warning' | 'danger' | 'info' | undefined> = { done: undefined, failed: 'danger', unknown: 'danger' }
function listedType(map: Record<string, 'warning' | 'danger' | 'info' | undefined>, key: string): 'warning' | 'danger' | 'info' | undefined {
  return Object.hasOwn(map, key) ? map[key] : 'info'
}
const sourceLabels: Record<string, string> = { manual: tr('recipesView.edit'), upload: tr('recipesView.upload'), project: tr('recipesView.project') }
const fmt = (v: number | null | undefined) => v == null ? '-' : Number(v.toFixed(3))
const areaName = (id: number) => areas.value.find(x => x.id === id)?.name ?? `#${id}`
function tagName(id: number): string {
  const t = tags.value.find(x => x.id === id); if (!t) return `#${id}`
  const d = devices.value.find(x => x.id === t.deviceId); return d ? `${d.name}/${t.name}` : t.name
}
function valuesText(r: Recipe): string {
  return recipeParameters(r).map(parameter => `${parameter.name}=${parameter.value}${parameter.unit}`).join('，')
}
function recipeParameters(r: Recipe) {
  const template = templates.value.find(x => x.id === r.templateId)
  return r.values.map(value => {
    const parameter = template?.parameters.find(x => x.key === value.key)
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
const templateForm = reactive<{ id?: number; name: string; areaId: number; unitId: number | null; description: string | null; dualApproval: boolean; revision: number; parameters: RecipeParameter[] }>({ name: '', areaId: 1, unitId: null, description: null, dualApproval: false, revision: 0, parameters: [] })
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
  Object.assign(templateForm, t ? { ...t, unitId: t.unitId ?? null, parameters: t.parameters.map(p => ({ ...p })) } : { id: undefined, name: '', areaId, unitId: null, description: null, dualApproval: false, revision: 0, parameters: [] })
  templateDialog.value = true
}
async function saveTemplate(): Promise<void> {
  if (savingTemplate.value || disposed) return
  savingTemplate.value = true
  const payload = JSON.parse(JSON.stringify(templateForm))
  try {
    if (await guard(() => recipeApi.saveTemplate(payload), tr('recipesView.saveFailed'), templateError) && !disposed) { templateDialog.value = false; ElMessage.success(tr('recipesView.saved')); await refresh() }
  } finally { savingTemplate.value = false }
}
async function removeTemplate(t: RecipeTemplate): Promise<void> {
  try { await ElMessageBox.confirm(tr('recipesView.deleteTemplateAllItsRecipes', [t.name]), tr('recipesView.delete'), { type: 'warning' }) } catch { return }
  if (await guard(() => recipeApi.removeTemplate(t.id), tr('recipesView.deleteFailed'), actionError)) await refresh()
}

const recipeDialog = ref(false), savingRecipe = ref(false)
const recipeForm = reactive<{ id?: number; templateId: number; name: string; description: string | null; note: string | null; version: number; values: Record<string, number> }>({ templateId: 0, name: '', description: null, note: null, version: 0, values: {} })
const recipeEditor = useEditDialog({ visible: recipeDialog, saving: savingRecipe, snapshot: () => JSON.stringify({
  ...recipeForm,
  description: optionalText(recipeForm.description), note: optionalText(recipeForm.note)
}), save: saveRecipe })
const formTemplate = computed(() => templates.value.find(x => x.id === recipeForm.templateId))
function fillDefaults(): void {
  const values: Record<string, number> = {}
  for (const p of formTemplate.value?.parameters ?? []) values[p.key] = recipeForm.values[p.key] ?? p.defaultValue ?? p.min ?? 0
  recipeForm.values = values
}
function editRecipe(r?: Recipe): void {
  if (savingRecipe.value) return
  const rememberedTemplate = readLastNumber('recipe-template')
  const templateId = templateFilter.value && canConfigureTemplate(templateFilter.value)
    ? templateFilter.value
    : rememberedTemplate != null && configurableTemplates.value.some(template => template.id === rememberedTemplate) ? rememberedTemplate : configurableTemplates.value[0]?.id ?? 0
  recipeError.value = ''
  Object.assign(recipeForm, r ? { id: r.id, templateId: r.templateId, name: r.name, description: r.description, note: null, version: r.version, values: Object.fromEntries(r.values.map(v => [v.key, v.value])) }
    : { id: undefined, templateId, name: '', description: null, note: null, version: 0, values: {} })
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
    values: Object.fromEntries(r.values.map(v => [v.key, v.value]))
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
      if (value && value.quality === 'Good' && Number.isFinite(value.value)) recipeForm.values[parameter.key] = value.value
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
  const values = Object.entries(recipeForm.values).map(([key, value]) => ({ key, value: Number(value) }))
  const payload = { ...recipeForm, values }
  savingRecipe.value = true
  try {
    if (await guard(async () => { const r = await recipeApi.save(payload); if (!disposed && r.warnings.length) ElMessage.warning(r.warnings.join('；')) }, tr('recipesView.saveFailed'), recipeError) && !disposed) {
      rememberNumber('recipe-template', recipeForm.templateId)
      recipeDialog.value = false; ElMessage.success(tr('recipesView.savedAsNewVersion')); await refresh()
    }
  } finally { savingRecipe.value = false }
}
async function removeRecipe(r: Recipe): Promise<void> {
  try { await ElMessageBox.confirm(tr('recipesView.deleteRecipeAllItsVersions', [r.name]), tr('recipesView.delete'), { type: 'warning' }) } catch { return }
  if (await guard(() => recipeApi.remove(r.id), tr('recipesView.deleteFailed'), actionError)) await refresh()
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
    try { await ElMessageBox.confirm(tr('recipesView.confirmUploadSimulated', [names]), tr('recipesView.confirmUploadSimulatedTitle'), { type: 'warning' }) } catch { return }
    if (!await guard(() => run(true), tr('recipesView.uploadFailed'), actionError)) return
  }
  ElMessage.success(tr('recipesView.uploaded')); await refresh()
}

const downloadDialog = ref(false), downloadRecipe = ref<Recipe | null>(null), checkResult = ref<RecipeCheck | null>(null), checking = ref(false), submitting = ref(false)
const canConfirmDownload = computed(() => downloadDialog.value && !checking.value && !submitting.value && !!checkResult.value?.ok && checkResult.value.recipeId === downloadRecipe.value?.id && checkResult.value.version === downloadRecipe.value?.version)
watch(downloadDialog, visible => { if (!visible) { checkSeq++; checking.value = false; checkResult.value = null } }, { flush: 'sync' })
function closeDownload(done: () => void): void { if (!submitting.value) done() }
async function prepareDownload(r: Recipe): Promise<void> {
  if (controlBlockedOnMobile()) { actionError.value = tr('screenRuntime.mobileControlBlocked'); return }
  if (disposed || submitting.value || (checking.value && downloadRecipe.value?.id === r.id && downloadRecipe.value.version === r.version)) return
  const target: Recipe = JSON.parse(JSON.stringify(r)), seq = ++checkSeq
  downloadRecipe.value = target; checkResult.value = null; downloadError.value = ''; checking.value = true; downloadDialog.value = true
  try {
    const result = await recipeApi.check(target.id, target.version)
    if (disposed || seq !== checkSeq || !downloadDialog.value) return
    if (result.recipeId !== target.id || result.version !== target.version) { downloadError.value = tr('recipesView.checkMismatch'); return }
    checkResult.value = result
  } catch (e) {
    if (!disposed && seq === checkSeq && downloadDialog.value) downloadError.value = errorMessage(e, tr('recipesView.preCheckFailed'))
  } finally {
    if (!disposed && seq === checkSeq) checking.value = false
  }
}
async function confirmDownload(): Promise<void> {
  if (controlBlockedOnMobile()) { downloadError.value = tr('screenRuntime.mobileControlBlocked'); return }
  if (disposed || !canConfirmDownload.value || !downloadRecipe.value || !checkResult.value) return
  const { id } = downloadRecipe.value, version = checkResult.value.version
  submitting.value = true; downloadError.value = ''
  try {
    const fresh = await recipeApi.check(id, version)
    if (!fresh.ok || !fresh.confirmationChallenge) {
      checkResult.value = fresh
      downloadError.value = fresh.refusals.join('；') || tr('recipesView.notSent')
      return
    }
    const d = await recipeApi.download(id, version, fresh.confirmationChallenge)
    if (disposed) return
    lastSubmitted.value = d; downloads.value = [d, ...downloads.value.filter(row => row.id !== d.id)]
    if (d.status === 'Rejected') { downloadError.value = d.message || tr('recipesView.notSent'); checkResult.value = null; return }
    if (d.status === 'Pending') notifySubmittedForApproval(tr('recipesView.submittedAnotherAuthorizedUserMust'))
    else if (['Running', 'Completed'].includes(d.status)) ElMessage.success(tr('recipesView.startDownload', [d.id]))
    downloadDialog.value = false
    await refresh(); if (!disposed) await showDownloads(id)
  } catch (e) {
    if (disposed) return
    checkResult.value = null
    if ((e as { response?: unknown }).response) downloadError.value = errorMessage(e, tr('recipesView.downloadFailed'))
    else { downloadError.value = tr('commandUx.recipeOutcomeUnknown'); void loadDownloads() }
  } finally { if (!disposed) submitting.value = false }
}
function startAsBatch(row: Recipe): void {
  void router.push({ path: '/production/batches', query: { recipeId: String(row.id), version: String(row.version) } })
}
async function abort(d: RecipeDownload): Promise<void> {
  if (controlBlockedOnMobile()) { actionError.value = tr('screenRuntime.mobileControlBlocked'); return }
  try { await ElMessageBox.confirm(tr('recipesView.abortConfirm', [d.recipeName, d.id]), tr('recipesView.abort'), { type: 'warning', confirmButtonText: tr('recipesView.abort') }) } catch { return }
  if (await guard(() => recipeApi.abort(d.id), tr('recipesView.abortFailed'), actionError)) await refresh()
}

const versionsDialog = ref(false), versionsRecipe = ref<Recipe | null>(null), versions = ref<RecipeVersion[]>([])
async function showVersions(r: Recipe): Promise<void> {
  versionsRecipe.value = r
  versionsError.value = ''
  if (await guard(async () => { versions.value = await recipeApi.versions(r.id) }, tr('recipesView.failedLoad'), actionError)) versionsDialog.value = true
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
})
onBeforeUnmount(() => { disposed = true; refreshSeq++; downloadsSeq++; checkSeq++ })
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
:deep(.diff-row) { background: var(--el-color-warning-light-9); }
</style>
