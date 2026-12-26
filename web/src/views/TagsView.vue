<template>
  <div class="page page--fill" :data-presence="pagePresence">
    <div class="panel">
      <div class="toolbar">
        <el-select v-model="filterDevice" clearable filterable :placeholder="$t('tagsView.allDevices')" :aria-label="$t('tagsView.allDevices')" style="width: 180px" data-test="tag-filter-device">
          <el-option v-for="device in devices" :key="device.id" :label="device.name" :value="device.id" />
        </el-select>
        <el-input v-model="search" clearable :placeholder="$t('tagsView.searchTagNameDescription')" :aria-label="$t('tagsView.searchTagNameDescription')" style="width: 220px" @keydown.enter="onSearchKey" />
        <el-button type="primary" :icon="Search" :loading="loading" data-test="tag-query" @click="applyQuery">{{ $t('configurationUx.query') }}</el-button>
        <el-button v-if="filterDevice !== undefined || search || appliedDeviceId || catalog.applied.value.search" link type="primary" data-test="tag-reset-filters" @click="resetFilters">{{ $t('listFilters.clear') }}</el-button>
        <el-button :icon="Refresh" :loading="loading" data-test="tag-refresh" @click="load(true)">{{ $t('listFilters.refresh') }}</el-button>
        <el-button v-if="controllableDevices.length" :icon="View" data-test="tag-preview" @click="openPreview">{{ $t('tagsView.byteOrderPreview') }}</el-button>
        <!-- 低频操作收进「更多」：查询、预览、批量建点和新建留在工具栏首层 -->
        <el-dropdown trigger="click" @command="onMoreCommand">
          <el-button data-test="tag-more-actions">{{ $t('uxImprove.more') }}<el-icon class="more-caret"><ArrowDown /></el-icon></el-button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item command="calculations" data-test="tag-calculations">{{ $t('tagsView.calculatedTags') }}</el-dropdown-item>
              <el-dropdown-item command="export" data-test="tag-export">{{ $t('tagsView.exportExcel') }}</el-dropdown-item>
              <el-dropdown-item v-if="canImport" command="import" :disabled="importing" data-test="tag-import">{{ $t('tagsView.importExcel') }}</el-dropdown-item>
              <el-dropdown-item v-if="sclDevices.length" command="scl-import" data-test="tag-scl-import">{{ $t('tagsView.sclImport') }}</el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
        <input ref="importInput" type="file" accept=".xlsx" class="hidden-file" @change="onImportFile" />
        <span class="spacer" />
        <template v-if="selected.length">
          <el-text data-test="tag-batch-count">{{ $t('tagsUxExtra.pageSelected', [selected.length, tagTotal]) }}</el-text>
          <el-button v-if="tagTotal > selected.length" data-test="tag-select-all-matching" @click="selectAllMatching">{{ $t('tagsUxExtra.selectAllMatching') }}</el-button>
          <el-dropdown trigger="click" @command="batchArchive">
            <el-button data-test="tag-batch-archive">{{ $t('tagsView.batchArchive') }}</el-button>
            <template #dropdown>
              <el-dropdown-menu>
                <el-dropdown-item v-for="(label, value) in archiveModeLabels" :key="value" :command="value">{{ label }}</el-dropdown-item>
              </el-dropdown-menu>
            </template>
          </el-dropdown>
          <el-button type="danger" plain data-test="tag-batch-delete" :loading="batching || prechecking" @click="batchDelete">{{ $t('tagsView.batchDelete') }}</el-button>
          <el-button v-if="batching" type="warning" plain :disabled="batchCancel" data-test="tag-batch-stop" @click="batchCancel = true">{{ $t('batchUx.stopBatch') }}</el-button>
        </template>
        <el-button v-if="batchableDevices.length" data-test="tag-batch-create" @click="openBatch">{{ $t('tagsView.batchCreateTags') }}</el-button>
        <el-button type="primary" :icon="Plus" data-test="tag-create" @click="openCreate">{{ $t('tagsView.addTag') }}</el-button>
      </div>
      <div class="engineering-summary">
        <p v-if="!loading || tags.length" class="catalog-result muted" role="status" data-test="tag-result-count">{{ $t('listFilters.loadedCount', [tagTotal]) }}</p>
        <el-switch v-model="showEngineering" :active-text="$t('ux.tables.engineering')" data-test="tag-engineering-columns" />
      </div>
      <el-alert v-if="pendingQuery" :title="$t('configurationUx.pendingQuery')" type="info" :closable="false" show-icon data-test="tag-query-pending" />
      <p v-if="displayedQuery" class="tiny muted" role="status" data-test="tag-query-context">{{ $t('configurationUx.resultScope', [queryScope, page, tagTotal]) }}</p>
      <el-alert v-if="batchProgress" :title="batchCancel ? $t('batchUx.stopping') : batchProgress" type="info" :closable="false" show-icon style="margin-bottom: 8px" data-test="tag-batch-progress" />
      <PageStatusBar :issues="pageIssues" @action="onStatusAction" />

      <!-- 大页（200/500 行）切换到可视区渲染：只挂载视口附近的行，DOM 行数不随页大小增长 -->
      <div
        v-if="virtualMode"
        ref="virtualScrollRef"
        v-loading="loading"
        class="tags-virtual"
        data-test="tags-table"
        role="grid"
        :aria-rowcount="tags.length"
        @scroll.passive="onVirtualScroll"
      >
        <div class="tags-virtual-inner" role="presentation" :style="{ minWidth: `${virtualMinWidth}px` }">
          <div class="tags-virtual-header" role="row" :style="{ gridTemplateColumns: virtualGridColumns }">
            <div class="tv-cell tv-center" role="columnheader">
              <el-checkbox
                :model-value="allPageSelected"
                :indeterminate="somePageSelected"
                :disabled="!selectableTags.length"
                @change="toggleAllPageEvent($event)"
              />
            </div>
            <div v-if="showEngineering" class="tv-cell tv-num" role="columnheader">
              <button type="button" class="tv-sort" data-test="tag-sort-id" @click="toggleVirtualSort('id')">
                ID<span class="tv-sort-mark" aria-hidden="true">{{ virtualSortOrder('id') === 'ascending' ? '▲' : virtualSortOrder('id') === 'descending' ? '▼' : '' }}</span>
              </button>
            </div>
            <div class="tv-cell" role="columnheader">{{ $t('tagsView.device') }}</div>
            <div class="tv-cell" role="columnheader">
              <button type="button" class="tv-sort" data-test="tag-sort-name" @click="toggleVirtualSort('name')">
                {{ $t('tagsView.tagName') }}<span class="tv-sort-mark" aria-hidden="true">{{ virtualSortOrder('name') === 'ascending' ? '▲' : virtualSortOrder('name') === 'descending' ? '▼' : '' }}</span>
              </button>
            </div>
            <div v-if="showEngineering" class="tv-cell" role="columnheader">{{ $t('tagsView.description') }}</div>
            <div v-if="showEngineering" class="tv-cell" role="columnheader">{{ $t('tagsView.area') }}</div>
            <div class="tv-cell" role="columnheader">{{ $t('tagsView.address') }}</div>
            <div class="tv-cell" role="columnheader">{{ $t('tagsView.type') }}</div>
            <div v-if="showEngineering" class="tv-cell tv-num" role="columnheader">{{ $t('tagsView.scaleOffset') }}</div>
            <div class="tv-cell" role="columnheader">{{ $t('tagsView.unit') }}</div>
            <div class="tv-cell" role="columnheader">{{ $t('tagsView.writable') }}</div>
            <div class="tv-cell" role="columnheader">{{ $t('tagsView.storage') }}</div>
            <div v-if="showEngineering" class="tv-cell tv-num" role="columnheader">{{ $t('tagsView.deadband') }}</div>
            <div v-if="showEngineering" class="tv-cell tv-num" role="columnheader">{{ $t('tagsView.scanRate') }}</div>
            <div class="tv-cell" role="columnheader">{{ $t('tagsView.actions') }}</div>
          </div>
          <div class="tags-virtual-canvas" role="rowgroup" :style="{ height: `${virtualWindow.totalHeight}px` }">
            <div
              v-for="(row, index) in visibleTags"
              :key="row.id"
              class="tags-virtual-row"
              role="row"
              :data-tag-id="row.id"
              @contextmenu.prevent="openTagContextMenu(row, $event)"
              :style="{
                gridTemplateColumns: virtualGridColumns,
                transform: `translateY(${virtualWindow.offset + index * VIRTUAL_ROW_HEIGHT}px)`,
                height: `${VIRTUAL_ROW_HEIGHT}px`
              }"
            >
              <div class="tv-cell tv-center" role="gridcell">
                <el-checkbox :model-value="selectedIds.has(row.id)" :disabled="!canSelect(row)" @change="toggleRowSelectEvent(row, $event)" />
              </div>
              <div v-if="showEngineering" class="tv-cell tv-num" role="gridcell">{{ row.id }}</div>
              <div class="tv-cell tv-ellipsis" role="gridcell" :title="deviceName(row.deviceId)">{{ deviceName(row.deviceId) }}</div>
              <div class="tv-cell" role="gridcell">
                <div class="tv-ellipsis" :title="row.name">{{ row.name }}</div>
                <router-link v-if="canConfigureTag(row)" :to="{ path: '/config/rules', query: { tagId: String(row.id) } }" class="tiny" data-test="tag-rules">{{ $t('tagsView.viewRules') }}</router-link>
                <router-link :to="{ path: '/tags/diagnostics', query: { tagId: String(row.id) } }" class="tiny td-entry" data-test="tag-diagnostics">{{ $t('tagDiagnostics.open') }}</router-link>
              </div>
              <div v-if="showEngineering" class="tv-cell tv-ellipsis" role="gridcell" :title="row.description ?? ''">{{ row.description }}</div>
              <div v-if="showEngineering" class="tv-cell tv-ellipsis" role="gridcell" :title="tagAreaLabel(row)">{{ tagAreaLabel(row) }}</div>
              <div class="tv-cell" role="gridcell" :title="addressLabel(row)">
                <div class="tv-ellipsis">{{ addressLabel(row) }}</div>
                <div class="tiny muted tv-ellipsis">{{ tagAreaLabel(row) }}</div>
              </div>
              <div class="tv-cell tv-ellipsis" role="gridcell">{{ dataTypeLabels[row.dataType] }}</div>
              <div v-if="showEngineering" class="tv-cell tv-num" role="gridcell">{{ formatValue(row.scale) }} / {{ formatValue(row.offset) }}</div>
              <div class="tv-cell tv-ellipsis" role="gridcell">{{ row.unit }}</div>
              <div class="tv-cell" role="gridcell">{{ row.writable ? $t('tagsView.yes') : $t('tagsView.no') }}</div>
              <div class="tv-cell tv-ellipsis" role="gridcell">{{ archiveModeLabels[row.archiveMode] }}</div>
              <div v-if="showEngineering" class="tv-cell tv-num" role="gridcell">{{ formatValue(row.deadband) }}</div>
              <div v-if="showEngineering" class="tv-cell tv-num" role="gridcell">{{ row.kind === 'Physical' && row.scanRateMs ? `${row.scanRateMs} ms` : '—' }}</div>
              <div class="tv-cell tv-actions" role="gridcell">
                <div class="engineering-actions">
                  <el-button link type="primary" v-if="canConfigureTag(row)" @click="openEdit(row)">{{ row.kind === 'Calculated' ? $t('tagsView.calculationDefinition') : row.kind === 'Derived' ? $t('tagsView.job') : $t('tagsView.edit') }}</el-button>
                  <template v-if="row.kind === 'Physical' && canConfigureTag(row)">
                    <el-dropdown v-if="rowMenuId === row.id" :ref="setRowMenuRef" trigger="click" @command="onRowMenuCommand" @visible-change="onRowMenuVisible">
                      <el-button link data-test="tag-more">{{ $t('ux.tables.more') }}</el-button>
                      <template #dropdown><el-dropdown-menu>
                        <el-dropdown-item command="rules" data-test="tag-add-rule">{{ $t('tagsView.configureAlarms') }}</el-dropdown-item>
                        <el-dropdown-item command="copy" data-test="tag-copy">{{ $t('tagsView.copy') }}</el-dropdown-item>
                        <el-dropdown-item command="usage" data-test="tag-usage">{{ $t('tagUsage.title') }}</el-dropdown-item>
                        <el-dropdown-item command="delete" divided data-test="tag-delete">{{ $t('tagsView.delete') }}</el-dropdown-item>
                      </el-dropdown-menu></template>
                    </el-dropdown>
                    <el-button v-else link data-test="tag-more" @click="openRowMenu(row)">{{ $t('ux.tables.more') }}</el-button>
                  </template>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>
      <el-table
        v-else
        ref="tableRef"
        v-loading="loading"
        :data="tags"
        :default-sort="{ prop: sortKey, order: sortOrder }"
        size="small"
        height="100%"
        row-key="id"
        class="engineering-table"
        data-test="tags-table"
        @selection-change="onSelect"
        @sort-change="onSortChange"
        @row-contextmenu="onTagRowContextMenu"
      >
        <template #empty>
          <PageState v-if="pagePresence === 'forbidden'" state="forbidden" compact />
          <PageState v-else-if="loadError" state="error" :description="loadError" :retry-text="$t('common.retry')" compact @retry="load(true)" />
          <PageState v-else-if="filterDevice !== undefined || search.trim()" state="empty" :description="$t('listFilters.noMatches')" compact>
            <el-button link type="primary" @click="resetFilters">{{ $t('listFilters.clear') }}</el-button>
          </PageState>
          <PageState v-else state="empty" :description="$t('tagsView.noTags')" compact />
        </template>
        <el-table-column type="selection" width="48" :selectable="canSelect" />
        <el-table-column v-if="showEngineering" prop="id" label="ID" width="70" align="right" sortable="custom" show-overflow-tooltip />
        <el-table-column :label="$t('tagsView.device')" width="130" show-overflow-tooltip>
          <template #default="{ row }">{{ deviceName(row.deviceId) }}</template>
        </el-table-column>
        <el-table-column prop="name" :label="$t('tagsView.tagName')" min-width="180" sortable="custom" show-overflow-tooltip>
          <template #default="{ row }">
            <div>{{ row.name }}</div>
            <router-link v-if="canConfigureTag(row)" :to="{ path: '/config/rules', query: { tagId: String(row.id) } }" class="tiny" data-test="tag-rules">{{ $t('tagsView.viewRules') }}</router-link>
            <router-link :to="{ path: '/tags/diagnostics', query: { tagId: String(row.id) } }" class="tiny td-entry" data-test="tag-diagnostics">{{ $t('tagDiagnostics.open') }}</router-link>
          </template>
        </el-table-column>
        <el-table-column v-if="showEngineering" prop="description" :label="$t('tagsView.description')" min-width="140" show-overflow-tooltip />
        <el-table-column v-if="showEngineering" :label="$t('tagsView.area')" width="90" show-overflow-tooltip>
          <template #default="{ row }">{{ row.kind === 'Calculated' ? $t('tagsView.expression') : row.kind === 'Derived' ? $t('tagsView.calculationJobs') : areaLabels[row.area] }}</template>
        </el-table-column>
        <el-table-column :label="$t('tagsView.address')" min-width="150" show-overflow-tooltip>
          <template #default="{ row }">{{ addressLabel(row) }}<div class="tiny muted">{{ row.kind === 'Calculated' ? $t('tagsView.expression') : row.kind === 'Derived' ? $t('tagsView.calculationJobs') : areaLabels[row.area] }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('tagsView.type')" width="80" show-overflow-tooltip>
          <template #default="{ row }">{{ dataTypeLabels[row.dataType] }}</template>
        </el-table-column>
        <el-table-column v-if="showEngineering" :label="$t('tagsView.scaleOffset')" width="100" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ formatValue(row.scale) }} / {{ formatValue(row.offset) }}</template>
        </el-table-column>
        <el-table-column prop="unit" :label="$t('tagsView.unit')" width="70" show-overflow-tooltip />
        <el-table-column :label="$t('tagsView.writable')" width="56" show-overflow-tooltip>
          <template #default="{ row }">{{ row.writable ? $t('tagsView.yes') : $t('tagsView.no') }}</template>
        </el-table-column>
        <el-table-column :label="$t('tagsView.storage')" width="90" show-overflow-tooltip>
          <template #default="{ row }">{{ archiveModeLabels[row.archiveMode] }}</template>
        </el-table-column>
        <el-table-column v-if="showEngineering" :label="$t('tagsView.deadband')" width="60" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ formatValue(row.deadband) }}</template>
        </el-table-column>
        <el-table-column v-if="showEngineering" :label="$t('tagsView.scanRate')" width="90" align="right" show-overflow-tooltip>
          <template #default="{ row }">{{ row.kind === 'Physical' && row.scanRateMs ? `${row.scanRateMs} ms` : '—' }}</template>
        </el-table-column>
        <el-table-column :label="$t('tagsView.actions')" width="160" fixed="right">
          <template #default="{ row }"><div class="engineering-actions">
            <el-button link type="primary" v-if="canConfigureTag(row)" @click="openEdit(row)">{{ row.kind === 'Calculated' ? $t('tagsView.calculationDefinition') : row.kind === 'Derived' ? $t('tagsView.job') : $t('tagsView.edit') }}</el-button>
            <template v-if="row.kind === 'Physical' && canConfigureTag(row)">
              <el-dropdown v-if="rowMenuId === row.id" ref="rowMenuRef" trigger="click" @command="onRowMenuCommand" @visible-change="onRowMenuVisible">
                <el-button link data-test="tag-more">{{ $t('ux.tables.more') }}</el-button>
                <template #dropdown><el-dropdown-menu>
                  <el-dropdown-item command="rules" data-test="tag-add-rule">{{ $t('tagsView.configureAlarms') }}</el-dropdown-item>
                  <el-dropdown-item command="copy" data-test="tag-copy">{{ $t('tagsView.copy') }}</el-dropdown-item>
                  <el-dropdown-item command="usage" data-test="tag-usage">{{ $t('tagUsage.title') }}</el-dropdown-item>
                  <el-dropdown-item command="delete" divided data-test="tag-delete">{{ $t('tagsView.delete') }}</el-dropdown-item>
                </el-dropdown-menu></template>
              </el-dropdown>
              <el-button v-else link data-test="tag-more" @click="openRowMenu(row)">{{ $t('ux.tables.more') }}</el-button>
            </template>
          </div></template>
        </el-table-column>
      </el-table>
      <el-pagination v-model:current-page="page" v-model:page-size="pageSize" :page-sizes="PAGE_SIZE_OPTIONS" :total="tagTotal" :pager-count="5" layout="total, sizes, prev, pager, next" hide-on-single-page data-test="tag-pagination" @current-change="clearSelection" @size-change="onPageSizeChange" />
    </div>

    <el-dialog
      v-model="dialogVisible"
      :title="editingId ? $t('tagsView.editTag') : (copying ? $t('tagsView.copyTag') : $t('tagsView.addTag'))" width="720px"
      data-test="tag-dialog" :before-close="editDialog.beforeClose" :close-on-click-modal="!saving"
      :close-on-press-escape="!saving" :show-close="!saving" @keydown="editDialog.onKey" @opened="onDialogOpened">
      <el-alert
        v-if="!editingId"
        type="info"
        :closable="false"
        show-icon
        data-test="tag-defaults-tip"
        :title="$t('tagsView.defaultsFloatChangeArchive600s')"
        style="margin-bottom: 12px"
      />
      <el-alert v-if="fieldErrors._form" :title="fieldErrors._form" type="error" :closable="false" show-icon tabindex="-1" style="margin-bottom: 12px" data-test="tag-form-error" />
      <el-form ref="formRef" :model="form" :rules="rules" :disabled="saving" label-width="110px" :label-position="isMobile ? 'top' : 'right'" class="tag-form" status-icon @submit.prevent="save">
        <el-row :gutter="12">
          <el-col :xs="24" :sm="12">
            <el-form-item :label="$t('tagsView.device2')" prop="deviceId" :error="fieldErrors.deviceId">
              <el-select v-model="form.deviceId" style="width: 100%" data-test="tag-device" @change="selectFormDevice">
                <el-option v-for="device in configurableDevices" :key="device.id" :label="device.name" :value="device.id" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :xs="24" :sm="12">
            <el-form-item :label="$t('tagsView.tagName')" prop="name" :error="fieldErrors.name">
              <el-input v-model="form.name" data-test="tag-name" maxlength="100" show-word-limit />
            </el-form-item>
          </el-col>
          <el-col :span="24">
            <el-form-item :label="$t('tagsView.description')" prop="description">
              <el-input v-model="form.description" maxlength="500" />
            </el-form-item>
          </el-col>
          <el-col :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.area')" prop="area">
              <el-select v-model="form.area" style="width: 100%" data-test="tag-area" @change="syncWritableByArea">
                <el-option v-for="(label, value) in formAreas" :key="value" :label="label" :value="value" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col v-if="formIsS7 && form.area === 'DataBlock'" :xs="24" :sm="12" :md="8"><el-form-item :label="$t('tagsView.dbNumber')"><el-input-number v-model="form.dbNumber" :min="1" :max="65535" style="width: 100%" /></el-form-item></el-col>
          <el-col v-if="formIsS7 && form.dataType === 'Bool'" :xs="24" :sm="12" :md="8"><el-form-item :label="$t('tagsView.bitOffset')"><el-input-number v-model="form.bitOffset" :min="0" :max="7" style="width: 100%" /></el-form-item></el-col>
          <el-col v-if="formIsS7" :span="24"><el-text type="info">{{ $t('tagsView.s7AddressesByteOffsetsFrom') }}</el-text></el-col>
          <el-col v-if="!formIsOpc && !formText" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.address')" prop="address" :error="fieldErrors.address">
              <el-input-number v-model="form.address" :min="0" :max="65535" style="width: 100%" data-test="tag-address" />
            </el-form-item>
          </el-col>
          <el-col v-if="formIsOpc" :span="24"><el-form-item :label="$t('tagsView.nodeId')" prop="nodeId" :error="fieldErrors.nodeId" required><el-input v-model="form.nodeId" data-test="tag-node-id" placeholder="nsu=urn:plant;s=Boiler.Temperature" /></el-form-item></el-col>
          <el-col v-if="formText" :span="24">
            <el-form-item :label="$t('tagsView.address')" prop="nodeId" :error="fieldErrors.nodeId" required>
              <el-input v-model="form.nodeId" data-test="tag-text-address" :placeholder="formText.addressPlaceholder" />
              <el-text type="info" size="small">{{ formText.addressHelp }}</el-text>
            </el-form-item>
          </el-col>
          <el-col :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.dataType')" prop="dataType">
              <el-select v-model="form.dataType" style="width: 100%" data-test="tag-data-type">
                <el-option v-for="(label, value) in dataTypeLabels" :key="value" :label="label" :value="value" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col v-if="formIsNumeric" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.scaleFactor')">
              <el-input-number v-model="form.scale" :step="0.1" style="width: 100%" />
            </el-form-item>
          </el-col>
          <el-col v-if="formIsNumeric" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.offset')">
              <el-input-number v-model="form.offset" :step="0.1" style="width: 100%" />
            </el-form-item>
          </el-col>
          <el-col v-if="formIsNumeric" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.unit')" prop="unit" :error="fieldErrors.unit">
              <el-input v-model="form.unit" placeholder="℃ / MPa" maxlength="32" />
            </el-form-item>
          </el-col>
          <el-col v-if="form.dataType === 'String'" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.ktextlen')">
              <el-input-number v-model="form.textLength" :min="1" :max="254" style="width: 100%" data-test="tag-text-length" />
            </el-form-item>
          </el-col>
          <el-col :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.storageMode')" prop="archiveMode">
              <el-select v-model="form.archiveMode" style="width: 100%" data-test="tag-archive-mode">
                <el-option v-for="(label, value) in archiveModeLabels" :key="value" :label="label" :value="value" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col v-if="formIsNumeric && form.archiveMode !== 'None'" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.deadband')">
              <el-input-number v-model="form.deadband" :min="0" :step="0.1" style="width: 100%" />
            </el-form-item>
          </el-col>
          <el-col v-if="formIsNumeric && form.archiveMode === 'Periodic'" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.periodS')" prop="archivePeriodSec" :error="fieldErrors.archivePeriodSec">
              <el-input-number v-model="form.archivePeriodSec" :min="1" style="width: 100%" data-test="tag-archive-period" />
            </el-form-item>
          </el-col>
          <el-col :xs="24" :sm="12" :md="8">
            <el-form-item>
              <template #label>
                <span class="label-with-hint">{{ $t('tagsView.scanRate') }}
                  <el-tooltip :content="$t('tagsView.leaveEmptyFollowDevicePoll')" placement="top">
                    <el-icon class="label-hint" tabindex="0" role="img" :aria-label="$t('tagsView.leaveEmptyFollowDevicePoll')" data-test="tag-scan-rate-hint"><InfoFilled /></el-icon>
                  </el-tooltip>
                </span>
              </template>
              <el-input-number v-model="form.scanRateMs" :min="10" :max="3600000" :step="100" :controls="false" style="width: 100%" :placeholder="$t('tagsView.followDevice')" data-test="tag-scan-rate" />
            </el-form-item>
          </el-col>
          <el-col v-if="formIsNumeric" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.minimum')" :error="fieldErrors.minValue">
              <el-input-number v-model="form.minValue" :controls="false" style="width: 100%" :placeholder="$t('tagsView.unlimited')" />
            </el-form-item>
          </el-col>
          <el-col v-if="formIsNumeric" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.maximum')">
              <el-input-number v-model="form.maxValue" :controls="false" style="width: 100%" :placeholder="$t('tagsView.unlimited')" />
            </el-form-item>
          </el-col>
          <el-col v-if="!formReadOnlyArea" :xs="24" :sm="12" :md="8">
            <el-form-item :label="$t('tagsView.allowWrite')">
              <el-switch v-model="form.writable" :disabled="wordBitAddress" data-test="tag-writable" />
              <p v-if="wordBitAddress" class="tiny" data-test="tag-word-bit">{{ $t('tagsView.wordBitReadonly') }}</p>
            </el-form-item>
          </el-col>
        </el-row>
      </el-form>
      <template #footer>
        <span class="edit-dialog-shortcut">{{ $t('editDialog.shortcut', [editDialog.modKey]) }}</span>
        <el-button :disabled="saving" @click="editDialog.close">{{ $t('tagsView.cancel') }}</el-button>
        <el-button type="primary" data-test="tag-save" :loading="saving" :disabled="!canSave" @click="save">{{ $t('tagsView.save') }}</el-button>
      </template>
    </el-dialog>

    <SclImportDialog v-model="sclOpen" :devices="sclDevices" :default-device-id="filterDevice" @created="load(true)" />
    <TagBatchDialog ref="batchDialog" :devices="batchableDevices" :initial-device-id="appliedDeviceId" @saved="onBatchSaved" />

    <TagPreviewDialog ref="previewDialog" :devices="controllableDevices" :initial-device-id="appliedDeviceId" />
    <TagUsageDialog ref="usageDialog" :can-configure-tag="canConfigureTag" :fallback-candidates="tags" @changed="load(true)" />
    <TagContextMenu
      :visible="contextMenu.visible"
      :x="contextMenu.x"
      :y="contextMenu.y"
      :tag="contextMenu.tag"
      @diagnose="openTagDiagnostics"
      @track="(tag) => openTagDiagnostics(tag, true)"
      @close="closeTagContextMenu"
    />
  </div>
</template>

<script setup lang="ts">
import { useRoute, useRouter } from 'vue-router'
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { ElMessage, ElMessageBox, type DropdownInstance, type FormInstance, type FormRules, type TableInstance } from 'element-plus'
import { ArrowDown, InfoFilled, Plus, Refresh, Search, View } from '@element-plus/icons-vue'
import { deviceApi, tagApi, type TagDeleteCheck } from '../api'
import { errorMessage, errorText } from '../api/http'
import type { Device, Tag, TagInput } from '../types'
import { protocolDef } from '../protocols'
import { areaLabels, archiveModeLabels, dataTypeLabels, downloadBlob, formatValue, protocolAreas } from '../utils'
import { can, canGlobal } from '../access/policies'
import { tr } from '../i18n'
import { isMobile } from '../mobile'
import { useAuthStore } from '../stores/auth'
import { runBatch, summarizeBatch } from '../composables/batchRunner'
import { tagQueryHasFilters } from '../composables/tagSelectionScope'
import { readLastNumber, readLastText, rememberNumber, rememberText } from '../composables/lastChoice'
import { applyFieldErrors, clearFieldErrors, serverFormErrors, type FieldErrorMap } from '../composables/formErrors'
import { positiveQueryId } from '../nav/query'
import { focusFormError, useEditDialog } from '../composables/useEditDialog'
import { useCatalogQuery } from '../composables/useCatalogQuery'
import { useVirtualRows } from '../composables/useVirtualRows'
import { derivePagePresence, isForbiddenError, useBrowserOnline } from '../composables/pagePresence'
import PageStatusBar, { type PageIssue } from '../components/PageStatusBar.vue'
import PageState from '../components/PageState.vue'
import TagBatchDialog from '../components/tags/TagBatchDialog.vue'
import SclImportDialog from '../components/tags/SclImportDialog.vue'
import TagPreviewDialog from '../components/tags/TagPreviewDialog.vue'
import TagUsageDialog from '../components/tags/TagUsageDialog.vue'
import TagContextMenu, { type TagMenuTarget } from '../components/tags/TagContextMenu.vue'
import { emptyTagInput, tagToInput } from '../components/tags/tagInput'
import { clearedByStringSwitch, tagMeaningChanges, tagValueEstimate, type TagFieldChange } from '../components/tags/tagChangeImpact'
import { confirmExcelImportPreview } from '../composables/importPreview'

const auth = useAuthStore()
const route = useRoute()
const PAGE_SIZE = 100
const PAGE_SIZE_OPTIONS = [100, 200, 500]
// 超过该行数切换为可视区渲染（只挂载视口附近的行）；默认 100 行/页仍走 el-table，保持原有交互与用例选择器。
const VIRTUAL_ROW_THRESHOLD = 120
const VIRTUAL_ROW_HEIGHT = 48
const rememberedPageSize = readLastNumber('tag-page-size')
const pageSize = ref(rememberedPageSize != null && PAGE_SIZE_OPTIONS.includes(rememberedPageSize) ? rememberedPageSize : PAGE_SIZE)
const devices = ref<Device[]>([])
const tags = ref<Tag[]>([])
const tagTotal = ref(0)
const deviceIndex = computed(() => new Map(devices.value.map(device => [device.id, device])))
const catalog = useCatalogQuery({ deviceId: '', search: '' })
const page = computed({
  get: () => catalog.page.value,
  set: value => { catalog.page.value = value }
})
const sortKey = computed(() => route.query.sort === 'name' || route.query.sort === 'id' ? route.query.sort : '')
const sortOrder = computed(() => route.query.order === 'ascending' || route.query.order === 'descending' ? route.query.order : null)
const sortParam = computed(() => sortKey.value && sortOrder.value ? sortKey.value : undefined)
const orderParam = computed(() => sortOrder.value === 'ascending' ? 'asc' : sortOrder.value === 'descending' ? 'desc' : undefined)
const tableRef = ref<TableInstance>()
// 行内“更多”菜单只挂载当前打开的那一个下拉：100 行各挂一个 popper 会把首次渲染拖慢约 0.4 秒。
const rowMenuId = ref<number | null>(null)
const rowMenuRef = ref<DropdownInstance>()
const rowMenuTag = computed(() => tags.value.find(tag => tag.id === rowMenuId.value) ?? null)
async function openRowMenu(tag: Tag): Promise<void> {
  rowMenuId.value = tag.id
  await nextTick()
  rowMenuRef.value?.handleOpen()
}
function onRowMenuVisible(visible: boolean): void {
  if (!visible) rowMenuId.value = null
}
function onRowMenuCommand(command: string): void {
  const tag = rowMenuTag.value
  if (!tag) return
  if (command === 'rules') openRules(tag)
  else if (command === 'copy') openCopy(tag)
  else if (command === 'usage') openUsage(tag)
  else if (command === 'delete') void remove(tag)
}
function clearSelection(): void { selected.value = []; tableRef.value?.clearSelection() }
function onSortChange({ prop, order }: { prop: string; order: 'ascending' | 'descending' | null }): void {
  void router.replace({ query: { ...route.query, sort: order ? prop : undefined, order: order ?? undefined, page: undefined } })
  clearSelection()
}
// Excel 导入可能覆盖任意设备的测点，服务端要求全局 Configure；按钮必须按同一口径显示
const canImport = computed(() => canGlobal(auth.user, 'Configure'))
const configurableDevices = computed(() => devices.value.filter(d => can(auth.user, 'Configure', d.areaId)))
const controllableDevices = computed(() => devices.value.filter(d => can(auth.user, 'Control', d.areaId)))
function canConfigureTag(tag: Tag): boolean {
  if (tag.kind === 'Calculated') {
    if (tag.areaId != null) return can(auth.user, 'Configure', tag.areaId)
    return canGlobal(auth.user, 'Configure') || can(auth.user, 'Configure', 1)
  }
  if (tag.kind !== 'Physical') return can(auth.user, 'Configure')
  return can(auth.user, 'Configure', deviceIndex.value.get(tag.deviceId ?? 0)?.areaId)
}
const filterDevice = computed({
  get: () => positiveQueryId(catalog.draft.deviceId),
  set: (value: number | undefined) => {
    catalog.draft.deviceId = value ? String(value) : ''
  }
})
const appliedDeviceId = computed(() => positiveQueryId(catalog.applied.value.deviceId))
const search = computed({ get: () => catalog.draft.search, set: value => { catalog.draft.search = value } })
const displayedQuery = ref<{ deviceId?: number; search?: string } | null>(null)
const requestedQuery = computed(() => ({ deviceId: appliedDeviceId.value, search: catalog.applied.value.search.trim() || undefined }))
const pendingQuery = computed(() => catalog.pending.value || !!displayedQuery.value && JSON.stringify(displayedQuery.value) !== JSON.stringify(requestedQuery.value))
const queryScope = computed(() => [displayedQuery.value?.deviceId ? deviceName(displayedQuery.value.deviceId) : '', displayedQuery.value?.search].filter(Boolean).join(' · ') || tr('configurationUx.all'))
// 一次加载的唯一签名：筛选、页码、每页条数、排序任一变化才发请求，watch 与手动刷新共用同一份去重依据。
const requestKey = computed(() => JSON.stringify({ query: requestedQuery.value, page: page.value, pageSize: pageSize.value, sort: sortParam.value, order: orderParam.value }))
// 大页（200/500 行）时按可视区渲染：只渲染滚动容器视口内的行，DOM 规模不随页大小增长。
const virtualMode = computed(() => tags.value.length > VIRTUAL_ROW_THRESHOLD)
const { containerRef: virtualScrollRef, window: virtualWindow, onScroll: onVirtualScroll, reset: resetVirtualScroll } =
  useVirtualRows(() => tags.value.length, { rowHeight: VIRTUAL_ROW_HEIGHT, overscan: 6, fallbackViewportHeight: 560 })
const visibleTags = computed(() => tags.value.slice(virtualWindow.value.start, virtualWindow.value.end))
const selectedIds = computed(() => new Set(selected.value.map(tag => tag.id)))
const selectableTags = computed(() => tags.value.filter(canSelect))
const allPageSelected = computed(() => selectableTags.value.length > 0 && selectableTags.value.every(tag => selectedIds.value.has(tag.id)))
const somePageSelected = computed(() => !allPageSelected.value && selectableTags.value.some(tag => selectedIds.value.has(tag.id)))
function toggleRowSelect(tag: Tag, checked: boolean): void {
  if (checked) {
    if (!selectedIds.value.has(tag.id)) selected.value = [...selected.value, tag]
  } else {
    selected.value = selected.value.filter(item => item.id !== tag.id)
  }
}
function toggleRowSelectEvent(tag: Tag, value: unknown): void { toggleRowSelect(tag, Boolean(value)) }
function toggleAllPageEvent(value: unknown): void { toggleAllPage(Boolean(value)) }
function toggleAllPage(checked: boolean): void {
  if (checked) {
    const existing = new Set(selected.value.map(tag => tag.id))
    selected.value = [...selected.value, ...selectableTags.value.filter(tag => !existing.has(tag.id))]
  } else {
    const selectable = new Set(selectableTags.value.map(tag => tag.id))
    selected.value = selected.value.filter(tag => !selectable.has(tag.id))
  }
}
function onPageSizeChange(size: number): void {
  pageSize.value = PAGE_SIZE_OPTIONS.includes(size) ? size : PAGE_SIZE
  rememberNumber('tag-page-size', pageSize.value)
  resetVirtualScroll()
  if (page.value !== 1) page.value = 1
}
// 虚拟表头仅对 ID / 测点名两列提供排序，与 el-table 的 sortable="custom" 列保持一致。
function virtualSortOrder(column: 'id' | 'name'): 'ascending' | 'descending' | null {
  return sortKey.value === column ? sortOrder.value : null
}
function toggleVirtualSort(column: 'id' | 'name'): void {
  const current = virtualSortOrder(column)
  const next = current === 'ascending' ? 'descending' : current === 'descending' ? null : 'ascending'
  onSortChange({ prop: column, order: next })
}
function tagAreaLabel(row: Tag): string {
  return row.kind === 'Calculated' ? tr('tagsView.expression') : row.kind === 'Derived' ? tr('tagsView.calculationJobs') : areaLabels[row.area]
}
function setRowMenuRef(el: unknown): void {
  if (el) rowMenuRef.value = el as DropdownInstance
}
const virtualGridColumns = computed(() => [
  '44px',
  ...(showEngineering.value ? ['64px'] : []),
  '130px minmax(180px, 1.4fr)',
  ...(showEngineering.value ? ['minmax(140px, 1fr)', '90px'] : []),
  'minmax(150px, 1fr) 76px',
  ...(showEngineering.value ? ['100px'] : []),
  '70px 56px 90px',
  ...(showEngineering.value ? ['60px', '90px'] : []),
  '150px'
].join(' '))
const virtualMinWidth = computed(() => 44 + 130 + 180 + 150 + 76 + 70 + 56 + 90 + 150 + (showEngineering.value ? 64 + 140 + 90 + 100 + 60 + 90 : 0))
const showEngineering = ref(false)
const loading = ref(false)
const loadError = ref('')
const loadErrorForbidden = ref(false)
// 浏览器恢复联网后补拉一次失败过的测点表；已应用的筛选/页码在 URL 里，草稿在 sessionStorage 里。
const online = useBrowserOnline(() => { if (!disposed && loadError.value) void load(true) })
const devicesError = ref('')
const actionError = ref('')
const usageCheckTag = ref<Tag | null>(null)
// 加载、设备目录和操作错误统一交给状态条：单条原位展开，多条折叠，避免首屏被多条 alert 占满。
const pageIssues = computed<PageIssue[]>(() => {
  const issues: PageIssue[] = []
  if (!online.value && tags.value.length) issues.push({ id: 'offline', test: 'tags-offline', level: 'warning', message: tr('pageState.offline') })
  if (loadError.value) issues.push({ id: 'load', test: 'tags-load-error', level: 'error', message: loadError.value, detail: tags.value.length ? tr('pageState.staleRefresh') : tr('configurationUx.loadHelp'), action: tr('common.retry'), actionTest: 'tags-load-retry' })
  if (devicesError.value) issues.push({ id: 'devices', test: 'tags-devices-error', level: 'error', message: devicesError.value, detail: tr('configurationUx.loadHelp'), action: tr('common.retry'), actionTest: 'tags-devices-retry' })
  if (actionError.value) issues.push({ id: 'action', test: 'tags-action-error', level: 'error', message: actionError.value, action: usageCheckTag.value ? tr('common.retry') : undefined, actionTest: usageCheckTag.value ? 'tags-usage-retry' : undefined })
  return issues
})
// 统一存在态：空数据 / 失联 / 未授权 / 过期 / 加载（见 pagePresence.ts）。
const pagePresence = computed(() => derivePagePresence({
  loading: loading.value,
  hasData: tags.value.length > 0,
  error: loadError.value || undefined,
  forbidden: loadErrorForbidden.value,
  stale: !!loadError.value && tags.value.length > 0,
  disconnected: !online.value
}))
function onStatusAction(id: string): void {
  if (id === 'load') void load(true)
  else if (id === 'devices') void loadDevices()
  else if (id === 'action' && usageCheckTag.value) void remove(usageCheckTag.value)
}
const saving = ref(false)
const batching = ref(false)
const prechecking = ref(false)
const batchCancel = ref(false)
const batchProgress = ref('')
const dialogVisible = ref(false)
const editingId = ref<number | null>(null)
const editingTag = ref<Tag | null>(null)
const copying = ref(false)
const selected = ref<Tag[]>([])
const formRef = ref<FormInstance>()
const fieldErrors = reactive<FieldErrorMap>({})

const emptyForm = emptyTagInput
const form = reactive<TagInput>(emptyForm())
const router = useRouter()

const contextMenu = reactive<{ visible: boolean; x: number; y: number; tag: TagMenuTarget | null }>({ visible: false, x: 0, y: 0, tag: null })
function openTagContextMenu(tag: TagMenuTarget, event: MouseEvent): void {
  event.preventDefault()
  contextMenu.tag = { id: tag.id, name: tag.name }
  contextMenu.x = Math.max(8, Math.min(event.clientX, window.innerWidth - 200))
  contextMenu.y = Math.max(8, Math.min(event.clientY, window.innerHeight - 120))
  contextMenu.visible = true
}
function onTagRowContextMenu(row: Tag, _column: unknown, event: MouseEvent): void {
  openTagContextMenu(row, event)
}
function closeTagContextMenu(): void {
  contextMenu.visible = false
}
function openTagDiagnostics(tag: TagMenuTarget, track = false): void {
  contextMenu.visible = false
  void router.push({
    path: '/tags/diagnostics',
    query: track ? { tagId: String(tag.id), track: '60' } : { tagId: String(tag.id) }
  })
}
const editDialog = useEditDialog({ visible: dialogVisible, saving, form: formRef, snapshot: () => JSON.stringify(form), initialField: 'name', save })

const rules = computed<FormRules>(() => ({
  deviceId: [{ required: true, type: 'number', min: 1, message: tr('tagsView.selectDevice'), trigger: 'change' }],
  name: [
    { required: true, message: tr('tagsView.enterTagName'), trigger: 'blur' },
    { min: 1, max: 100, message: tr('tagsView.tagNameMust1100'), trigger: 'blur' }
  ],
  nodeId: [{
    validator: (_r, _v, cb) => {
      if ((formIsOpc.value || formText.value) && !String(form.nodeId || '').trim()) cb(new Error(formIsOpc.value ? tr('tagsView.enterNodeid') : tr('tagsView.enterAddress')))
      else cb()
    },
    trigger: 'blur'
  }],
  archivePeriodSec: [{
    validator: (_r, v, cb) => {
      if (form.archiveMode === 'Periodic' && (!v || v < 1)) cb(new Error(tr('tagsView.periodicArchivePeriodMustGreater')))
      else cb()
    },
    trigger: 'change'
  }]
}))

const canSave = computed(() => {
  if (!form.deviceId || !String(form.name || '').trim()) return false
  if ((formIsOpc.value || formText.value) && !String(form.nodeId || '').trim()) return false
  if (form.archiveMode === 'Periodic' && form.archivePeriodSec < 1) return false
  return true
})

// 批量建点只对支持连续地址的协议开放；弹窗内部维护表单与校验。
const batchableDevices = computed(() => configurableDevices.value.filter(d => d.protocol !== 'OpcUa' && !protocolDef(d.protocol)))
const sclDevices = computed(() => configurableDevices.value.filter(d => d.protocol === 'Iec61850'))
const sclOpen = ref(false)
const batchDialog = ref<InstanceType<typeof TagBatchDialog>>()
const previewDialog = ref<InstanceType<typeof TagPreviewDialog>>()
const usageDialog = ref<InstanceType<typeof TagUsageDialog>>()

async function onBatchSaved(deviceId: number, created: number): Promise<void> {
  const deviceLabel = deviceName(deviceId)
  catalog.draft.deviceId = String(deviceId)
  catalog.draft.search = ''
  const filtered = await catalog.apply()
  ElMessage.success(filtered ? tr('tagsUx.batchCreatedFiltered', [created, deviceLabel]) : tr('tagsView.createdTags', [created]))
  if (!filtered) await load(true)
}

const formIsS7 = computed(() => devices.value.find(x => x.id === form.deviceId)?.protocol === 'SiemensS7')
const formIsNumeric = computed(() => form.dataType !== 'Bool' && form.dataType !== 'String')
const formIsOpc = computed(() => devices.value.find(x => x.id === form.deviceId)?.protocol === 'OpcUa')
const formAreas = computed(() => protocolAreas(devices.value.find(x => x.id === form.deviceId)?.protocol))
const formText = computed(() => protocolDef(devices.value.find(x => x.id === form.deviceId)?.protocol))
// 只读区域（离散输入、输入寄存器、S7 输入）不允许设置可写，隐藏开关并在保存时强制为否。
const readOnlyAreas = ['DiscreteInput', 'InputRegister', 'Input']
const formReadOnlyArea = computed(() => readOnlyAreas.includes(form.area))
const wordBitAddress = computed(() => {
  const protocol = devices.value.find(device => device.id === form.deviceId)?.protocol
  const node = form.nodeId.trim()
  if (protocol === 'MitsubishiMc') return /^[A-Za-z]+[0-9A-Fa-f]+\.[0-9A-Fa-f]+$/.test(node)
  if (protocol === 'Inovance') return /^(?!QX)[A-Za-z]+\d+\.\d+$/i.test(node)
  if (protocol === 'Xinje') return /^[A-Za-z]+\d+\.\d+$/.test(node)
  if (protocol === 'Delta') return /^(X\d+(\.\d+)?|(D|SR|E)\d+\.\d+)$/i.test(node)
  return false
})
watch(wordBitAddress, locked => { if (locked) form.writable = false })
function syncWritableByArea(): void { if (formReadOnlyArea.value) form.writable = false }
function selectFormDevice(): void { form.area = formText.value ? 'Address' : formIsOpc.value ? 'OpcNode' : formIsS7.value ? 'DataBlock' : 'HoldingRegister'; form.bitOffset = 0; syncWritableByArea(); clearFieldErrors(fieldErrors) }

function canSelect(row: Tag): boolean { return row.kind === 'Physical' && canConfigureTag(row) }
function onSelect(rows: Tag[]): void { selected.value = rows.filter(canSelect) }

function deviceName(id: number | null): string {
  if (id === null) return tr('tagsView.calculatedDerived')
  return deviceIndex.value.get(id)?.name ?? `#${id}`
}
function addressLabel(tag: Tag): string {
  if (tag.kind === 'Calculated') return tag.expression
  if (tag.kind === 'Derived') return tr('tagsView.jobOutput', [tag.jobOutput ?? ''])
  if (tag.area === 'OpcNode' || tag.area === 'Address') return tag.nodeId
  if (['DataBlock', 'Memory', 'Input', 'Output'].includes(tag.area)) {
    const prefix = tag.area === 'DataBlock' ? `DB${tag.dbNumber}` : ({ Memory: 'M', Input: 'I', Output: 'Q' } as Record<string, string>)[tag.area]
    return `${prefix} · ${tag.address}${tag.dataType === 'Bool' ? `.${tag.bitOffset}` : ''}`
  }
  return String(tag.address)
}

const toInput = tagToInput

let loadVersion = 0, disposed = false
let activeLoad: AbortController | null = null
function isCancelError(error: unknown): boolean {
  const err = error as { code?: string; name?: string } | null
  return err?.code === 'ERR_CANCELED' || err?.name === 'CanceledError' || err?.name === 'AbortError'
}
let loadedKey = ''
async function load(force = false): Promise<void> {
  if (disposed) return
  const key = requestKey.value
  // 强制加载用于刷新按钮与写操作之后：数据可能变了，但筛选/页码/排序签名没变。
  if (!force && key === loadedKey) return
  const version = ++loadVersion
  activeLoad?.abort()
  const controller = new AbortController()
  activeLoad = controller
  loading.value = true
  clearSelection()
  const query = { ...requestedQuery.value }
  const requestedPage = page.value
  try {
    const result = await tagApi.page({
      ...query,
      skip: (requestedPage - 1) * pageSize.value,
      take: pageSize.value,
      sort: sortParam.value,
      order: orderParam.value,
      signal: controller.signal
    })
    if (version !== loadVersion) return
    tagTotal.value = result.total
    const lastPage = Math.max(1, Math.ceil(result.total / pageSize.value))
    if (!result.items.length && requestedPage > lastPage) {
      // 删掉当前页最后一条后会停在空页：回到最后一页，页码变化会重新触发一次加载。
      loadedKey = ''
      page.value = lastPage
      displayedQuery.value = query
      loadError.value = ''
      loadErrorForbidden.value = false
      return
    }
    tags.value = result.items
    resetVirtualScroll()
    displayedQuery.value = query
    loadedKey = key
    loadError.value = ''
    loadErrorForbidden.value = false
  } catch (error) {
    if (version !== loadVersion || controller.signal.aborted || isCancelError(error)) return
    loadError.value = errorMessage(error, tr('tagsView.failedLoadTags'))
    loadErrorForbidden.value = isForbiddenError(error)
  } finally {
    if (activeLoad === controller) activeLoad = null
    if (version === loadVersion) loading.value = false
  }
}
watch(requestKey, () => { void load() })
onBeforeUnmount(() => { disposed = true; loadVersion++; activeLoad?.abort(); activeLoad = null })
function onSearchKey(event: KeyboardEvent): void { event.preventDefault(); if (!event.isComposing && event.keyCode !== 229) void applyQuery() }
async function applyQuery(): Promise<void> { if (!await catalog.apply()) await load(true) }
async function resetFilters(): Promise<void> { if (!await catalog.apply(true)) await load(true) }

function fillForm(tag: Tag, nameOverride?: string): void {
  Object.assign(form, toInput(tag, nameOverride ? { name: nameOverride } : {}))
}

function openCreate(): void {
  editingId.value = null
  editingTag.value = null
  copying.value = false
  clearFieldErrors(fieldErrors)
  Object.assign(form, emptyForm())
  const rememberedDevice = readLastNumber('tag-device')
  form.deviceId = (appliedDeviceId.value && configurableDevices.value.some(d => d.id === appliedDeviceId.value)
    ? appliedDeviceId.value
    : rememberedDevice != null && configurableDevices.value.some(d => d.id === rememberedDevice) ? rememberedDevice : configurableDevices.value[0]?.id) ?? 0
  const rememberedArchive = readLastText('tag-archive-mode')
  if (['None', 'OnChange', 'Periodic'].includes(rememberedArchive)) form.archiveMode = rememberedArchive as TagInput['archiveMode']
  const rememberedPeriod = readLastNumber('tag-archive-period')
  if (rememberedPeriod != null && rememberedPeriod >= 1) form.archivePeriodSec = rememberedPeriod
  selectFormDevice()
  dialogVisible.value = true
}

function openEdit(tag: Tag): void {
  if (tag.kind === 'Calculated') { void router.push({ path: '/config/calculations', query: { tagId: String(tag.id) } }); return }
  if (tag.kind === 'Derived') { void router.push('/calc-jobs'); return }
  editingId.value = tag.id
  editingTag.value = tag
  copying.value = false
  clearFieldErrors(fieldErrors)
  fillForm(tag)
  dialogVisible.value = true
}

function openCopy(tag: Tag): void {
  if (tag.kind !== 'Physical') return
  editingId.value = null
  editingTag.value = null
  copying.value = true
  clearFieldErrors(fieldErrors)
  fillForm(tag, tr('tagsView.copy2', [tag.name]))
  dialogVisible.value = true
}

function openRules(tag: Tag): void {
  void router.push({ path: '/config/rules', query: { tagId: String(tag.id), create: '1' } })
}

async function onDialogOpened(): Promise<void> {
  await nextTick()
  formRef.value?.clearValidate()
  await editDialog.focusInitial()
}

function changeFieldLabel(field: TagFieldChange['field']): string {
  return tr(`tagsView.changeField.${field}`)
}

function changeFieldValue(change: TagFieldChange): string {
  const format = (value: string | number | null): string => {
    if (value == null || value === '') return tr('tagsView.changeValueEmpty')
    if (change.field === 'deviceId') return deviceName(Number(value))
    if (change.field === 'area') return areaLabels[String(value)] ?? String(value)
    if (change.field === 'dataType') return dataTypeLabels[String(value)] ?? String(value)
    if (change.field === 'textLength') return tr('tagsView.changeTextLengthValue', [value])
    if (typeof value === 'number') return formatValue(value)
    return String(value)
  }
  return `${format(change.before)} → ${format(change.after)}`
}

function usageCategoryLabel(category: string): string {
  const key = `tagUsage.category.${category}`
  const label = tr(key)
  return label === key ? category : label
}

/** 编辑会改变读数含义或写入目标时，先列出变化与受影响的配置，再让用户决定是否保存。 */
async function confirmTagChange(before: Tag, after: TagInput, changes: TagFieldChange[]): Promise<boolean> {
  let usage: Awaited<ReturnType<typeof tagApi.usage>> | null = null
  let usageError = ''
  try { usage = await tagApi.usage(before.id) }
  catch (error) { usageError = errorMessage(error, tr('tagsView.usageCheckFailed')) }
  const lines = [tr('tagsView.changeImpactHeader')]
  for (const change of changes) lines.push(`· ${changeFieldLabel(change.field)}：${changeFieldValue(change)}`)
  const cleared = clearedByStringSwitch(before, after)
  if (cleared.length) {
    lines.push('', tr('tagsView.changeImpactCleared', [cleared.map(field => tr(`tagsView.changeField.${field}`)).join('、')]))
  }
  const estimate = tagValueEstimate(before, after)
  const conversionChanged = changes.some(change => change.field === 'scale' || change.field === 'offset' || change.field === 'unit')
  if (estimate && conversionChanged) {
    const withUnit = (value: number, unit: string | null): string => `${formatValue(value)}${unit ? ` ${unit}` : ''}`
    lines.push(tr('tagsView.changeImpactEstimate', [withUnit(estimate.before, estimate.beforeUnit), withUnit(estimate.after, estimate.afterUnit)]))
  }
  if (usageError) lines.push(tr('tagsView.changeImpactUnknown', [usageError]))
  else if (usage) {
    const counts = new Map<string, number>()
    for (const reference of usage.references) counts.set(reference.category, (counts.get(reference.category) ?? 0) + 1)
    if (counts.size) {
      lines.push(tr('tagsView.changeImpactRefs', [[...counts].map(([category, count]) => `${usageCategoryLabel(category)} ${count}`).join('、')]))
    } else if (!usage.unreadable) {
      lines.push(tr('tagsView.changeImpactNoRefs'))
    }
    if (usage.unreadable) lines.push(tr('tagsView.changeImpactUnreadable'))
  }
  lines.push('', tr('tagsView.changeImpactContinue'))
  try {
    await ElMessageBox.confirm(lines.join('\n'), tr('tagsView.confirmChangeTitle'), {
      type: 'warning', confirmButtonText: tr('tagsView.save'), cancelButtonText: tr('tagsView.cancel')
    })
    return true
  } catch { return false }
}

async function save(): Promise<void> {
  if (!dialogVisible.value || saving.value) return
  saving.value = true
  let focusError = false
  clearFieldErrors(fieldErrors)
  try {
    const valid = await formRef.value?.validate().catch(() => false)
    if (!valid) {
      fieldErrors._form = tr('tagsView.pleaseFixHighlightedRequiredFields'); focusError = true; return
    }
    if (!canSave.value) {
      fieldErrors._form = tr('tagsView.selectDeviceEnterTagName'); focusError = true; return
    }
    const isString = form.dataType === 'String'
    const input = {
      ...form,
      writable: formReadOnlyArea.value || wordBitAddress.value ? false : form.writable,
      bitOffset: formIsS7.value && form.dataType === 'Bool' ? form.bitOffset : 0,
      textLength: isString ? form.textLength : 0,
      scale: isString ? 1 : form.scale,
      offset: isString ? 0 : form.offset,
      deadband: isString ? 0 : form.deadband,
      minValue: isString ? null : form.minValue,
      maxValue: isString ? null : form.maxValue,
      unit: isString ? null : form.unit
    }
    if (editingId.value && editingTag.value) {
      const changes = tagMeaningChanges(editingTag.value, input)
      if (changes.length && !await confirmTagChange(editingTag.value, input, changes)) return
    }
    if (editingId.value) await tagApi.update(editingId.value, input)
    else {
      await tagApi.create(input)
      rememberNumber('tag-device', form.deviceId)
      rememberText('tag-archive-mode', form.archiveMode)
      rememberNumber('tag-archive-period', form.archivePeriodSec)
    }
    ElMessage.success(tr('tagsView.saved'))
    dialogVisible.value = false
    await load(true)
  } catch (error) {
    const mapped = serverFormErrors(error, tr('tagsView.saveFailed'), ['name', 'deviceId', 'nodeId', 'address'])
    applyFieldErrors(fieldErrors, mapped.fields)
    fieldErrors._form = mapped.message
    focusError = true
  } finally {
    saving.value = false
    if (focusError) await focusFormError(formRef.value)
  }
}

function openUsage(tag: Tag): void {
  usageDialog.value?.open(tag)
}
function openBatch(): void {
  batchDialog.value?.open()
}
async function remove(tag: Tag): Promise<void> {
  actionError.value = ''
  usageCheckTag.value = null
  try {
    const references = await tagApi.usage(tag.id)
    if (references.references.length || references.unreadable) { openUsage(tag); return }
  } catch (error) {
    usageCheckTag.value = tag
    actionError.value = errorMessage(error, tr('tagsView.usageCheckFailed'))
    return
  }
  try {
    await ElMessageBox.confirm(`${tr('tagsView.deleteTag')}\n\n${tr('actionUx.deleteTagCascade')}`, tr('ux.tables.confirmDelete', [tag.name]), { type: 'warning', confirmButtonText: tr('tagsView.delete'), cancelButtonText: tr('tagsView.cancel') })
    await tagApi.remove(tag.id)
    ElMessage.success(tr('tagsView.deleted'))
    await load(true)
  } catch (error) {
    if (error === 'cancel' || error === 'close') return
    actionError.value = errorMessage(error, tr('tagsView.deleteFailed'))
  }
}

async function reportBatch(report: Awaited<ReturnType<typeof runBatch>>, okText: string): Promise<void> {
  batchProgress.value = ''
  batchCancel.value = false
  const pending = report.total - report.ok - report.failed.length
  if (report.failed.length === 0) {
    if (report.canceled) ElMessage.info(tr('batchUx.stoppedOnly', [report.ok, report.total, pending]))
    else ElMessage.success(okText)
  } else {
    const summary = summarizeBatch(report, tr('tagsView.itemS'))
    const body = report.canceled ? `${summary}\n\n${tr('batchUx.stoppedSuffix', [pending])}` : summary
    await ElMessageBox.alert(body, tr('tagsView.batchResult'), { type: report.ok ? 'warning' : 'error', confirmButtonText: tr('tagsView.ok') })
  }
  await load(true)
}

function previewDeleteCheckNames(items: string[]): string {
  const shown = items.slice(0, 10).join('、')
  return items.length > 10 ? `${shown}${tr('tagsView.deleteCheckMore', [items.length - 10])}` : shown
}

function deleteCheckSummary(check: TagDeleteCheck): string {
  const lines = [tr('tagsView.deleteCheckSummary', [check.deletable.length, check.referenced.length, check.unverifiable.length])]
  if (check.referenced.length) {
    lines.push(tr('tagsView.deleteCheckReferenced', [previewDeleteCheckNames(check.referenced.map(item => {
      const refs = item.references?.map(reference => `${usageCategoryLabel(reference.category)} ${reference.count}`).join('、')
      return refs ? `${item.name}（${refs}）` : item.name
    }))]))
  }
  if (check.unverifiable.length) {
    lines.push(tr('tagsView.deleteCheckUnverifiable', [previewDeleteCheckNames(check.unverifiable.map(item => item.name))]))
  }
  return lines.join('\n')
}

async function checkDeletes(ids: number[]): Promise<TagDeleteCheck> {
  const merged: TagDeleteCheck = { deletable: [], referenced: [], unverifiable: [] }
  for (let index = 0; index < ids.length; index += 500) {
    const part = await tagApi.deleteCheck(ids.slice(index, index + 500))
    merged.deletable.push(...part.deletable)
    merged.referenced.push(...part.referenced)
    merged.unverifiable.push(...part.unverifiable)
  }
  return merged
}

async function batchDelete(): Promise<void> {
  const rows = selected.value.slice()
  if (!rows.length) return
  prechecking.value = true
  actionError.value = ''
  let check: TagDeleteCheck
  try {
    check = await checkDeletes(rows.map(row => row.id))
  } catch (error) {
    actionError.value = tr('tagsView.deleteCheckFailed', [errorMessage(error, tr('tagsView.deleteFailed'))])
    return
  } finally { prechecking.value = false }
  const deletable = new Set(check.deletable.map(item => item.id))
  const deletableRows = rows.filter(row => deletable.has(row.id))
  if (!deletableRows.length) {
    await ElMessageBox.alert(deleteCheckSummary(check), tr('tagsView.deleteCheckTitle'), { type: 'warning', confirmButtonText: tr('tagsView.ok') })
    return
  }
  try {
    await ElMessageBox.confirm(
      `${deleteCheckSummary(check)}\n\n${tr('tagsView.deleteCheckConfirm', [deletableRows.length])}\n\n${tr('actionUx.deleteTagCascade')}`,
      tr('tagsView.deleteCheckTitle'),
      { type: 'warning', confirmButtonText: tr('tagsView.delete'), cancelButtonText: tr('tagsView.cancel') }
    )
  } catch { return }
  batching.value = true
  batchCancel.value = false
  const report = await runBatch(deletableRows, (t) => `#${t.id} ${t.name}`, async (t) => { await tagApi.remove(t.id) }, (p) => {
    batchProgress.value = tr('tagsView.deleting', [p.done + (p.current ? 1 : 0), p.total, p.current ? ` · ${p.current}` : ''])
  }, () => batchCancel.value)
  batching.value = false
  await reportBatch(report, tr('tagsView.deletedTagS', [report.ok]))
}

async function batchArchive(mode: string): Promise<void> {
  const rows = selected.value.slice()
  if (!rows.length) return
  const targetMode = mode as TagInput['archiveMode']
  const changed = rows.filter(tag => tag.archiveMode !== targetMode)
  if (!changed.length) {
    ElMessage.info(tr('tagsView.batchArchiveNoChange', [archiveModeLabels[targetMode]]))
    return
  }
  const byMode = new Map<string, number>()
  for (const tag of changed) byMode.set(tag.archiveMode, (byMode.get(tag.archiveMode) ?? 0) + 1)
  const original = [...byMode].map(([archiveMode, count]) => `${archiveModeLabels[archiveMode]} ${count}`).join('、')
  const lines = [
    tr('tagsView.batchArchiveSummary', [changed.length, archiveModeLabels[targetMode], rows.length - changed.length]),
    tr('tagsView.batchArchiveModes', [original])
  ]
  if (targetMode === 'None') lines.push(tr('tagsView.batchArchiveNoneImpact'))
  try {
    await ElMessageBox.confirm(lines.join('\n'), tr('tagsView.batchArchive'), {
      type: 'warning', confirmButtonText: tr('tagsView.confirm'), cancelButtonText: tr('tagsView.cancel')
    })
  } catch { return }
  batching.value = true
  batchCancel.value = false
  const report = await runBatch(changed, (t) => `#${t.id} ${t.name}`, async (t) => { await tagApi.update(t.id, toInput(t, { archiveMode: targetMode })) }, (p) => {
    batchProgress.value = tr('tagsView.updatingArchive', [p.done + (p.current ? 1 : 0), p.total, p.current ? ` · ${p.current}` : ''])
  }, () => batchCancel.value)
  batching.value = false
  await reportBatch(report, tr('tagsView.updatedArchiveModeTagS', [report.ok]))
}


async function selectAllMatching(): Promise<void> {
  try {
    const collected: Tag[] = []
    let skip = 0
    const take = 500
    while (skip < tagTotal.value) {
      const result = await tagApi.page({ ...requestedQuery.value, skip, take, sort: sortParam.value, order: orderParam.value })
      collected.push(...result.items)
      if (!result.items.length) break
      skip += result.items.length
    }
    selected.value = collected.filter(canSelect)
    await nextTick()
    for (const row of selected.value) tableRef.value?.toggleRowSelection(row, true)
  } catch (error) {
    ElMessage.error(errorMessage(error, tr('tagsUxExtra.selectAllFailed')))
  }
}
async function exportTags(): Promise<void> {
  const filtered = tagQueryHasFilters(requestedQuery.value)
  try {
    await ElMessageBox.confirm(
      tr(filtered ? 'tagsUxExtra.exportAllFilteredConfirm' : 'tagsUxExtra.exportAllConfirm'),
      tr('tagsView.exportExcel'),
      { type: 'warning' }
    )
  } catch { return }
  actionError.value = ''
  try {
    const blob = await tagApi.export(requestedQuery.value)
    downloadBlob(blob, `tags_${new Date().toISOString().slice(0, 10)}.xlsx`)
  } catch (error) {
    actionError.value = await errorText(error, tr('tagsView.exportFailed'))
  }
}

const importing = ref(false)
const importInput = ref<HTMLInputElement>()
function chooseImport(): void {
  if (!importing.value) importInput.value?.click()
}
function onImportFile(event: Event): void {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  // 清空 value，连续选择同一个文件也能触发 change
  input.value = ''
  if (file) void importTags(file)
}
function onMoreCommand(command: string): void {
  if (command === 'calculations') void router.push('/config/calculations')
  else if (command === 'export') void exportTags()
  else if (command === 'import') chooseImport()
  else if (command === 'scl-import') sclOpen.value = true
}
async function importTags(file: File): Promise<void> {
  if (importing.value) return
  importing.value = true
  actionError.value = ''
  try {
    const preview = await tagApi.importPreview(file)
    if (!await confirmExcelImportPreview(preview, tr('importPreview.titleTags'))) return
    const result = await tagApi.importApply(preview.id)
    await ElMessageBox.alert(
      tr('importPreview.done', [result.created, result.updated, result.skipped, result.conflicts ?? 0])
        + (result.errors.length ? `\n${result.errors.join('\n')}` : ''),
      tr('importPreview.titleTags'),
      { type: result.errors.length ? 'warning' : 'success' }
    )
    await load(true)
  } catch (error) {
    actionError.value = errorMessage(error, tr('importPreview.applyFailed'))
  } finally { importing.value = false }
}

function openPreview(): void {
  previewDialog.value?.open()
}

async function loadDevices(): Promise<void> {
  try {
    devices.value = await deviceApi.list()
    devicesError.value = ''
  } catch (error) {
    devicesError.value = errorMessage(error, tr('tagsView.failedLoadDevices'))
  }
}
onMounted(async () => { await Promise.all([loadDevices(), load()]) })
</script>

<style scoped>
.tag-form :deep(.el-col),
.tag-form :deep(.el-form-item__content) {
  min-width: 0;
}
.hidden-file { display: none; }
.label-with-hint { display: inline-flex; align-items: center; gap: 4px; }
.label-hint { color: var(--scada-text-muted); cursor: help; }
.label-hint:focus-visible { outline: 2px solid var(--scada-primary); outline-offset: 1px; border-radius: 50%; }
.more-caret { margin-left: 4px; }

/* 大页测点表的可视区渲染：固定表头 + 绝对定位行，DOM 只保留视口附近的行。 */
.tags-virtual {
  flex: 1;
  min-height: 0;
  overflow: auto;
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius-sm);
  background: var(--scada-panel);
  font-size: 13px;
}
.tags-virtual-inner { position: relative; }
.tags-virtual-header {
  position: sticky;
  top: 0;
  z-index: 2;
  display: grid;
  align-items: center;
  min-height: 36px;
  background: var(--scada-panel-muted);
  border-bottom: 1px solid var(--scada-border);
  font-weight: 600;
}
.tags-virtual-header .tv-cell {
  padding: 6px 8px;
  color: var(--scada-text-secondary);
}
.tags-virtual-canvas { position: relative; }
.tags-virtual-row {
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  display: grid;
  align-items: center;
  border-bottom: 1px solid var(--scada-border);
  will-change: transform;
}
.tags-virtual-row:hover { background: var(--scada-panel-hover); }
.tv-cell { min-width: 0; padding: 2px 8px; }
.tv-center { display: flex; justify-content: center; }
.tv-num { text-align: right; font-variant-numeric: tabular-nums; }
.tv-ellipsis { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.tv-actions { overflow: visible; }
.tv-actions .engineering-actions { display: flex; flex-wrap: nowrap; align-items: center; gap: 2px; }
.tv-sort {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 0;
  border: 0;
  background: transparent;
  color: inherit;
  font: inherit;
  cursor: pointer;
}
.tv-sort:focus-visible { outline: 2px solid var(--scada-primary); outline-offset: 2px; }
.tv-sort-mark { font-size: 10px; color: var(--scada-primary); }
.tags-virtual-row :deep(.el-checkbox) { height: auto; min-height: 0; margin: 0; }
.tags-virtual-row :deep(.el-button.is-link) { min-height: 30px; padding: 2px 4px; }

@media (max-width: 768px) {
  .tag-form :deep(.el-form-item__label) {
    height: auto;
    line-height: 1.5;
  }
}
</style>
