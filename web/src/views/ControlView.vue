<template>
  <div class="page"><div class="panel">
    <div class="toolbar">
      <h3>{{ $t('controlView.rules') }}</h3>
      <el-tooltip :content="$t('controlView.everyWriteFromRealtimeScreens')" placement="bottom-start" :show-after="200">
        <el-icon class="info-icon"><InfoFilled /></el-icon>
      </el-tooltip>
      <span class="spacer" />
      <el-button @click="refresh()">{{ $t('controlView.refresh') }}</el-button>
    </div>
    <el-alert class="control-write-hint" type="info" :closable="false" show-icon data-test="control-write-hint" :title="$t('controlUx.writeHint')">
      <div class="control-write-links">
        <router-link to="/realtime" data-test="control-open-realtime">{{ $t('controlUx.openRealtime') }}</router-link>
        <router-link to="/screens" data-test="control-open-screens">{{ $t('controlUx.openScreens') }}</router-link>
        <router-link to="/console" data-test="control-open-console">{{ $t('controlUx.openConsole') }}</router-link>
      </div>
    </el-alert>
    <PageStatusBar :issues="pageIssues" @action="onStatusAction" />
    <el-alert v-if="controlLinkBlocked" type="warning" :closable="false" show-icon :title="controlLinkMessage" data-test="control-link-blocked" style="margin-bottom: 8px" />
    <el-alert v-if="mobileBlocked" type="warning" :closable="false" show-icon :title="$t('screenRuntime.mobileControlBlocked')" data-test="mobile-control-blocked" style="margin-bottom: 8px" />
    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('controlView.pendingApproval2', [pending.length])" name="requests">
        <div class="toolbar request-filters" data-test="request-filters">
          <el-input v-model="requestFilters.search" clearable :placeholder="$t('controlFilters.searchPlaceholder')" style="width: 210px" data-test="request-filter-search" />
          <el-select v-model="requestFilters.areaId" clearable :placeholder="$t('controlFilters.allAreas')" style="width: 130px" data-test="request-filter-area">
            <el-option v-for="a in areas" :key="a.id" :label="a.name" :value="a.id" />
          </el-select>
          <el-select v-model="requestFilters.kind" clearable :placeholder="$t('controlFilters.allKinds')" style="width: 130px" data-test="request-filter-kind">
            <el-option value="command" :label="$t('controlFilters.kindCommand')" />
            <el-option value="recipe" :label="$t('controlFilters.kindRecipe')" />
            <el-option value="sequence" :label="$t('controlFilters.kindSequence')" />
          </el-select>
          <el-select v-model="requestFilters.requester" clearable filterable :placeholder="$t('controlFilters.allRequesters')" style="width: 150px" data-test="request-filter-requester">
            <el-option v-for="name in requesters" :key="name" :label="name" :value="name" />
          </el-select>
          <el-button v-if="hasRequestFilters" data-test="request-filter-clear" @click="clearRequestFilters">{{ $t('controlFilters.clearFilters') }}</el-button>
          <span class="spacer" />
          <span class="tiny muted" data-test="request-filter-count">{{ $t('controlFilters.filteredCount', [filteredRequests.length, requests.length]) }}</span>
        </div>
        <p v-if="orderedRequests.length" class="tiny muted control-kbd-hint" data-test="control-kbd-hint">{{ $t('controlUx.kbdRequests') }}</p>
        <el-table :data="filteredRequests" size="small" row-key="request.id" data-test="control-requests" :row-class-name="requestRowClass" :empty-text="requestEmptyText">
          <el-table-column :label="$t('controlView.content')" min-width="220" show-overflow-tooltip><template #default="{ row }">
            <span v-if="row.request.kind === 'command'">{{ tagName(row.request.tagId) }} ← <strong>{{ row.request.text ?? row.request.value }}</strong></span>
            <span v-else-if="row.request.kind === 'recipe'">{{ $t('controlView.recipeV', [row.recipe?.recipeName, row.recipe?.version]) }}
              <div v-for="r in row.recipe?.results ?? []" :key="r.key" class="tiny">{{ r.name }} ← <strong>{{ r.target }}</strong></div></span>
            <span v-else>{{ $t('controlView.sequence', [row.sequenceName]) }}</span>
            <div class="tiny muted">{{ row.request.source }}</div>
          </template></el-table-column>
          <el-table-column :label="$t('controlView.request')" min-width="150" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.request.requestedBy }} · {{ formatTime(row.request.requestedTs) }}</span></template></el-table-column>
          <el-table-column :label="$t('controlView.remaining')" width="160" data-test="request-expiry" show-overflow-tooltip><template #default="{ row }">
            <span v-if="row.request.status === 'Pending'" class="tiny" :class="expiringSoon(row.request.expiresTs) ? 'tag-fail' : 'muted'">
              {{ remaining(row.request.expiresTs) }}
            </span>
            <el-tag v-if="requestStatus(row.request) === 'Pending' && expiringSoon(row.request.expiresTs)" size="small" type="danger" data-test="request-expiring">{{ $t('controlFilters.expiringSoon') }}</el-tag>
            <span v-if="row.request.status !== 'Pending'" class="muted tiny">-</span>
          </template></el-table-column>
          <el-table-column :label="$t('controlView.status')" width="100" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag
                size="small" :class="{ 'tag-quiet': listedType(statusType, requestStatus(row.request)) == null }"
                :type="listedType(statusType, requestStatus(row.request))">{{ statusLabels[requestStatus(row.request)] ?? row.request.status }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('controlView.result')" min-width="200" show-overflow-tooltip>
            <template #default="{ row }">
              <span class="tiny">{{ row.request.decidedBy ? `${row.request.decidedBy}：` : '' }}{{ row.request.resultMessage ?? row.request.comment ?? '' }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('controlView.actions')" width="190"><template #default="{ row }">
            <template v-if="requestStatus(row.request) === 'Pending'">
              <el-button v-if="!row.mine" size="small" type="primary" :disabled="mobileBlocked || controlLinkBlocked" :loading="deciding.has(row.request.id)" :data-test="`approve-${row.request.id}`" @click="decide(row, true)">{{ $t('controlView.approveExecution') }}</el-button>
              <el-button size="small" :disabled="mobileBlocked || deciding.has(row.request.id)" :data-test="`reject-${row.request.id}`" @click="decide(row, false)">{{ row.mine ? $t('controlView.withdraw') : $t('controlView.reject') }}</el-button>
            </template>
          </template></el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane :label="$t('controlView.tagOut')" name="lockouts">
        <div class="toolbar">
          <el-select v-model="lockForm.target" filterable :placeholder="$t('controlView.deviceTag')" style="width: 260px" data-test="lock-target">
            <el-option-group :label="$t('controlView.device')"><el-option v-for="d in controllableDevices" :key="`d${d.id}`" :value="`d${d.id}`" :label="d.name" /></el-option-group>
            <el-option-group :label="$t('controlView.tags')"><el-option v-for="t in controllableTags" :key="`t${t.id}`" :value="`t${t.id}`" :label="tagName(t.id)" /></el-option-group>
          </el-select>
          <el-select v-model="lockForm.kind" style="width: 120px"><el-option value="NoOperate" :label="$t('controlView.doNotOperate')" /><el-option value="Maintenance" :label="$t('controlView.underMaintenance')" /></el-select>
          <el-input v-model="lockForm.reason" :placeholder="$t('controlView.tagOutReason')" style="width: 240px" maxlength="200" data-test="lock-reason" />
          <el-button type="danger" :disabled="mobileBlocked || controlLinkBlocked || !lockForm.target || !lockForm.reason.trim() || actionBusy.has('lock:place')" :loading="actionBusy.has('lock:place')" data-test="lock-place" @click="placeLock()">{{ $t('controlView.tagOut') }}</el-button>
          <span class="spacer" /><el-checkbox v-model="showRemoved" @change="loadLockouts()">{{ $t('controlView.showRemovedTagOuts') }}</el-checkbox>
        </div>
        <p v-if="lockouts.length" class="tiny muted control-kbd-hint">{{ $t('controlUx.kbdLockouts') }}</p>
        <el-table :data="lockouts" size="small" row-key="id" data-test="lockouts" :row-class-name="lockoutRowClass" :empty-text="loadError && !lockouts.length ? loadError : $t('controlView.noActiveTagOuts')">
          <el-table-column :label="$t('controlView.object')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ row.deviceId ? $t('controlView.device2', [deviceName(row.deviceId)]) : $t('controlView.tag2', [tagName(row.tagId)]) }}</template></el-table-column>
          <el-table-column :label="$t('controlView.tag')" width="100" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag size="small" :type="row.kind === 'NoOperate' ? 'danger' : 'warning'">{{ row.kind === 'NoOperate' ? $t('controlView.doNotOperate') : $t('controlView.underMaintenance') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="reason" :label="$t('controlView.reason')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('controlView.tagOut')" min-width="160" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.placedBy }} · {{ formatTime(row.placedTs) }}</span></template></el-table-column>
          <el-table-column :label="$t('controlView.removeTagOut')" min-width="160"><template #default="{ row }">
            <span v-if="row.removedTs" class="tiny">{{ row.removedBy }} · {{ formatTime(row.removedTs) }} · {{ row.removeReason }}</span>
            <el-button v-else-if="canRemoveLock(row)" size="small" :disabled="mobileBlocked || controlLinkBlocked" :loading="actionBusy.has('lock:' + row.id)" :data-test="`unlock-${row.id}`" @click="removeLock(row)">{{ $t('controlView.removeTagOut') }}</el-button>
          </template></el-table-column>
        </el-table>
        <el-button v-if="lockoutsMore" :loading="lockoutsLoadingOlder" data-test="lockouts-older" @click="loadOlderLockouts">{{ $t('designReview2.loadOlder') }}</el-button>
        <p class="tiny muted">{{ $t('controlView.doNotOperateTagBlocks') }}</p>
      </el-tab-pane>

      <el-tab-pane :label="$t('controlView.controlOwnership')" name="modes">
        <el-table :data="devices" size="small" data-test="modes">
          <el-table-column prop="name" :label="$t('controlView.device')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('controlView.controlOwnership')" width="120" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag
                size="small" :class="{ 'tag-quiet': modesReady && modeOf(row.id)?.mode !== 'Local' }"
                :type="!modesReady ? 'info' : modeOf(row.id)?.mode === 'Local' ? 'warning' : undefined"
                :data-test="`mode-state-${row.id}`">{{ !modesReady ? $t('operationsReview.modeUnknown') : modeOf(row.id)?.mode === 'Local' ? $t('controlView.local') : $t('controlView.remote') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('controlView.lastSwitchover')" min-width="220" show-overflow-tooltip>
            <template #default="{ row }">
              <span v-if="modeOf(row.id)" class="tiny">{{ modeOf(row.id)!.changedBy }} · {{ formatTime(modeOf(row.id)!.changedTs) }} · {{ modeOf(row.id)!.reason }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('controlView.actions')" width="140"><template #default="{ row }">
            <el-button
              v-if="canControlDevice(row.id)" size="small" :disabled="mobileBlocked || controlLinkBlocked || !modesReady"
              :loading="changingModes.has(row.id)" :data-test="`mode-${row.id}`" @click="toggleMode(row.id)">{{ !modesReady ? $t('operationsReview.modeUnknown') : $t('controlView.switch', [modeOf(row.id)?.mode === 'Local' ? $t('controlView.remote') : $t('controlView.local')]) }}</el-button>
          </template></el-table-column>
        </el-table>
        <p class="tiny muted">{{ $t('controlView.localFieldHasTakenOver') }}</p>
      </el-tab-pane>

      <el-tab-pane :label="$t('controlView.sequences')" name="sequences">
        <div class="toolbar"><el-button v-if="configurableAreas.length" type="primary" data-test="sequence-new" @click="editSequence()">{{ $t('controlView.newSequence') }}</el-button></div>
        <el-table :data="sequences" size="small" data-test="sequences" :empty-text="loadError && !sequences.length ? loadError : $t('controlView.noSequencesYet')">
          <el-table-column prop="name" :label="$t('controlView.name')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('controlView.steps')" min-width="260" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ stepsSummary(row.steps) }}</span></template></el-table-column>
          <el-table-column :label="$t('controlView.approve2')" width="80" show-overflow-tooltip><template #default="{ row }">{{ row.dualApproval ? $t('controlView.dual') : '-' }}</template></el-table-column>
          <el-table-column :label="$t('controlView.actions')" width="300"><template #default="{ row }">
            <el-button v-if="canControlArea(row.areaId)" size="small" type="primary" :disabled="mobileBlocked || controlLinkBlocked" :loading="actionBusy.has('start:' + row.id)" :data-test="`sequence-start-${row.id}`" @click="startSequence(row)">{{ $t('controlView.execute') }}</el-button>
            <el-button v-if="canControlArea(row.areaId)" size="small" :disabled="mobileBlocked || controlLinkBlocked" :data-test="`sequence-start-batch-${row.id}`" @click="startAsBatch(row)">{{ $t('productionBatches.startAsBatch') }}</el-button>
            <el-button v-if="canConfigureArea(row.areaId)" size="small" @click="editSequence(row)">{{ $t('controlView.edit') }}</el-button>
            <el-button v-if="canConfigureArea(row.areaId)" size="small" type="danger" @click="removeSequence(row)">{{ $t('controlView.delete') }}</el-button>
          </template></el-table-column>
        </el-table>
        <h4>{{ $t('controlView.runRecords') }}</h4>
        <p v-if="runs.length" class="tiny muted control-kbd-hint">{{ $t('controlUx.kbdRuns') }}</p>
        <el-table :data="runs" size="small" row-key="id" data-test="runs" :row-class-name="runRowClass" :empty-text="loadError && !runs.length ? loadError : $t('controlView.noRunRecordsYet')">
          <el-table-column :label="$t('controlView.run')" min-width="160" show-overflow-tooltip><template #default="{ row }">#{{ row.id }} {{ row.sequenceName }}</template></el-table-column>
          <el-table-column :label="$t('controlView.status')" width="90" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag
                size="small" :class="{ 'tag-quiet': listedType(runType, row.status) == null }" :type="listedType(runType, row.status)"
                :data-test="`run-status-${row.id}`">{{ runLabels[row.status] ?? row.status }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('controlView.steps')" min-width="320" show-overflow-tooltip><template #default="{ row }">
            <div v-for="s in row.steps" :key="s.index" class="tiny">
              <el-tag
                  size="small" :class="{ 'tag-quiet': listedType(stepType, s.status) == null }"
                  :type="listedType(stepType, s.status)"
                >{{ stepLabels[s.status] ?? s.status }}</el-tag>
                {{ s.stepId ?? s.index }}. {{ s.name }}
                <span v-if="(s.executions ?? 0) > 1" class="muted">{{ $t('controlView.times2', [s.executions]) }}</span>
                <span class="muted">{{ s.message }}</span>
            </div>
          </template></el-table-column>
          <el-table-column :label="$t('controlView.execute')" min-width="170" show-overflow-tooltip>
            <template #default="{ row }">
              <span class="tiny">{{ row.startedBy }}{{ row.approvedBy ? $t('controlView.approval', [row.approvedBy]) : '' }} · {{ formatTime(row.startedTs) }}</span>
              <div class="tiny muted">{{ row.message }}</div>
            </template>
          </el-table-column>
          <el-table-column label="" width="190">
            <template #default="{ row }">
              <el-button size="small" link :data-test="`run-flow-${row.id}`" @click="openRunFlow(row)">{{ $t('controlView.flow') }}</el-button>
              <el-button
                v-if="(row.status === 'Failed' || row.status === 'Aborted') && sequences.some(s => s.id === row.sequenceId) && canControlArea(row.areaId)"
                size="small" link type="primary" :disabled="mobileBlocked || controlLinkBlocked" :data-test="`run-rerun-${row.id}`" @click="rerunRun(row)">{{ $t('controlUx.rerun') }}</el-button>
              <el-button v-if="row.status === 'Running' && canControlArea(row.areaId)" size="small" type="danger" :disabled="mobileBlocked" @click="abort(row)">{{ $t('controlView.abort') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
        <el-button v-if="runsMore" :loading="runsLoadingOlder" data-test="runs-older" @click="loadOlderRuns">{{ $t('designReview2.loadOlder') }}</el-button>
      </el-tab-pane>

      <el-tab-pane :label="$t('controlView.controlPolicies')" name="points">
        <div class="toolbar">
          <el-select v-model="pointTag" filterable :placeholder="$t('controlView.selectWritableTag')" style="width: 280px" data-test="point-tag"><el-option v-for="t in configurableTags" :key="t.id" :value="t.id" :label="tagName(t.id)" /></el-select>
          <el-button :disabled="!pointTag || !canConfigureTag(pointTag)" data-test="point-edit" @click="editPoint(pointTag!)">{{ $t('controlView.configuration') }}</el-button>
        </div>
        <el-table :data="points" size="small" data-test="points" :empty-text="loadError && !points.length ? loadError : $t('controlView.noControlPoliciesYetUnconfigured')">
          <el-table-column :label="$t('controlView.tags')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ tagName(row.tagId) }}</template></el-table-column>
          <el-table-column :label="$t('controlView.policy')" min-width="360" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ pointSummary(row) }}</span></template></el-table-column>
          <el-table-column :label="$t('controlView.actions')" width="150"><template #default="{ row }">
            <el-button v-if="canConfigureTag(row.tagId)" size="small" @click="editPoint(row.tagId)">{{ $t('controlView.edit') }}</el-button><el-button v-if="canConfigureTag(row.tagId)" size="small" type="danger" @click="removePoint(row.tagId)">{{ $t('controlView.delete') }}</el-button>
          </template></el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane :label="$t('controlAudit.tab')" name="audit">
        <div class="toolbar audit-filters">
          <el-select v-model="auditFilter.areaId" clearable :placeholder="$t('controlFilters.allAreas')" style="width: 130px" data-test="audit-area">
            <el-option v-for="a in areas" :key="a.id" :label="a.name" :value="a.id" />
          </el-select>
          <el-select v-model="auditFilter.category" clearable :placeholder="$t('controlAudit.allCategories')" style="width: 130px" data-test="audit-category">
            <el-option value="lockout" :label="$t('controlAudit.categoryLockout')" />
            <el-option value="mode" :label="$t('controlAudit.categoryMode')" />
            <el-option value="request" :label="$t('controlAudit.categoryRequest')" />
            <el-option value="sequence" :label="$t('controlAudit.categorySequence')" />
            <el-option value="control" :label="$t('controlAudit.categoryControl')" />
          </el-select>
          <el-date-picker v-model="auditRange" type="datetimerange" :start-placeholder="$t('controlAudit.fromTime')" :end-placeholder="$t('controlAudit.toTime')" style="width: 340px" data-test="audit-range" />
          <el-input v-model="auditFilter.keyword" clearable :placeholder="$t('controlAudit.keywordPlaceholder')" style="width: 180px" data-test="audit-keyword" @keyup.enter="loadAudit(1)" />
          <el-button :loading="auditLoading" data-test="audit-refresh" @click="loadAudit(auditPage)">{{ $t('controlView.refresh') }}</el-button>
          <el-button type="primary" :loading="auditExporting" :disabled="!auditRows.length" data-test="audit-export" @click="exportAudit">{{ $t('controlAudit.exportCsv') }}</el-button>
        </div>
        <el-alert v-if="auditError" :title="auditError" type="error" :closable="false" show-icon data-test="audit-error" style="margin-bottom: 8px" />
        <el-table :data="auditRows" size="small" row-key="id" data-test="audit-table" :empty-text="auditLoading ? $t('controlAudit.loading') : $t('controlAudit.empty')">
          <el-table-column :label="$t('controlAudit.time')" width="160" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
          <el-table-column :label="$t('controlAudit.area')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.areaName || '—' }}</template></el-table-column>
          <el-table-column :label="$t('controlAudit.category')" width="100" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag
                size="small" :class="{ 'tag-quiet': !auditCategoryType[row.category] }"
                :type="auditCategoryType[row.category]"
              >{{ auditCategoryLabel(row.category) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="userName" :label="$t('controlAudit.operator')" width="110" show-overflow-tooltip />
          <el-table-column prop="action" :label="$t('controlAudit.action')" min-width="200" show-overflow-tooltip />
          <el-table-column :label="$t('controlAudit.result')" min-width="180" show-overflow-tooltip><template #default="{ row }">
            <div>{{ row.result || '—' }}</div>
            <div v-if="row.newValue" class="tiny muted">{{ row.newValue }}</div>
          </template></el-table-column>
        </el-table>
        <el-pagination :current-page="auditPage" :page-size="auditPageSize" :total="auditTotal" layout="total, prev, pager, next" hide-on-single-page data-test="audit-pagination" @update:current-page="loadAudit" />
      </el-tab-pane>
    </el-tabs>
  </div>

  <ControlApprovalDialog
    v-model:visible="approvalVisible" :row="approvalRow" :mode="approvalMode" :sequence="approvalSequence"
    :tag-label="approvalMeta.tagLabel" :device-label="approvalMeta.deviceLabel" :area-label="approvalMeta.areaLabel"
    :tag-name="tagName" :describe-step="describeStep" :saving="approvalSaving" :error="approvalError" @submit="submitDecision"
  />
  <ControlPointDialog ref="pointDialog" :points="points" :tag-name="tagName" @saved="reloadPoints" />

  <SequenceEditorDialog ref="sequenceDialog" :areas="configurableAreas" :tags="configurableTags" :tag-name="tagName" :describe-step="describeStep" @saved="reloadSequences" />

  <el-dialog v-model="runFlowVisible" :title="runFlow ? $t('controlView.run2', [runFlow.id, runFlow.sequenceName, runLabels[runFlow.status] ?? runFlow.status]) : ''" width="1180px" data-test="run-flow-dialog" @opened="fitRunFlow">
    <div v-if="runFlow && runFlowChartPending" v-loading="true" style="min-height: 80px" data-test="run-flow-pending" />
    <template v-else-if="runFlow && runFlowSteps">
      <div v-if="runFlowFailure" class="run-failure" :class="runFlow.status === 'Failed' ? 'is-failed' : 'is-aborted'" data-test="run-failure">
        <div class="run-failure-head">
          <el-tag size="small" :class="{ 'tag-quiet': listedType(runType, runFlow.status) == null }" :type="listedType(runType, runFlow.status)">{{ runLabels[runFlow.status] ?? runFlow.status }}</el-tag>
          <strong data-test="run-failure-headline">{{ runFlowFailure.failedSteps.length ? $t('controlUx.runFailedAt', [runFlowFailure.failedSteps[0].id, runFlowFailure.failedSteps[0].name]) : $t('controlUx.runAbortedHeadline') }}</strong>
          <span v-if="runFlowFailure.executedIds.length" class="tiny" data-test="run-failure-executed">{{ $t('controlUx.runExecutedCount', [runFlowFailure.executedIds.length, runFlowFailure.executedIds.join('、')]) }}</span>
          <span v-if="runFlowFailure.notExecutedIds.length" class="tiny muted">{{ $t('controlUx.runNotExecutedCount', [runFlowFailure.notExecutedIds.length, runFlowFailure.notExecutedIds.join('、')]) }}</span>
        </div>
        <p class="run-failure-reason" data-test="run-failure-reason">{{ runFlowFailure.reason ? $t('controlUx.runReason', [runFlowFailure.reason]) : $t('controlUx.runReasonUnknown') }}</p>
        <p class="run-failure-advice" data-test="run-failure-advice">{{ $t(runFlow.status === 'Aborted' ? 'controlUx.runAdviceAborted' : 'controlUx.runAdviceFailed') }}</p>
      </div>
      <!-- 现场核对：停在哪一步 / 哪些动作已确认 / 谁有权继续 -->
      <div v-if="runHandoff?.needsFieldCheck" class="run-handoff" data-test="run-handoff">
        <strong data-test="run-handoff-title">{{ $t('controlUx.fieldCheckRequired') }}</strong>
        <p class="tiny" data-test="run-handoff-steps">
          {{ $t('controlUx.fieldCheckStoppedAt', [runHandoff.stoppedAt.map(s => `${s.stepId ?? '#' + s.index} ${s.name}`).join('、')]) }}
        </p>
        <p class="tiny" data-test="run-handoff-confirmed">
          {{ $t('controlUx.fieldCheckConfirmed', [runHandoff.confirmedActions.map(a => a.stepId ?? '#' + a.index).join('、') || $t('controlUx.fieldCheckNone')]) }}
        </p>
        <p class="tiny" data-test="run-handoff-authority">{{ $t('controlUx.fieldCheckAuthority', [runHandoff.stoppedAt[0]?.continueAuthority ?? '-']) }}</p>
        <p class="tiny muted" data-test="run-handoff-boundary">{{ runHandoff.responsibilityBoundary }}</p>
      </div>
      <div v-else-if="runHandoff?.confirmedActions.length" class="run-handoff is-quiet" data-test="run-handoff-boundary">
        <p class="tiny muted">{{ runHandoff.responsibilityBoundary }}</p>
      </div>
      <!-- 有摘要块时把画布收窄，总高度与原来持平，避免流程图被挤出可视区 -->
      <div class="run-flow-body">
        <div class="run-flow-chart">
          <SequenceFlow v-model="runFlowStepId" ref="runFlowRef" :steps="runFlowSteps" :results="runFlow.steps" :describe="describeStep" :height="runFlowFailure ? 440 : 520" @show-history="revealRunHistory" />
        </div>
        <aside class="run-step" data-test="run-step">
          <template v-if="runFlowStep">
            <div class="run-step-head">
              <strong data-test="run-step-title">{{ runFlowStep.id }} · {{ runFlowStep.name }}</strong>
              <el-tag size="small" data-test="run-step-status">{{ stepLabels[runFlowStep.status] ?? runFlowStep.status }}</el-tag>
            </div>
            <p class="run-step-message" data-test="run-step-message">{{ runFlowStep.message || $t('controlUx.stepNoMessage') }}</p>
            <dl>
              <div><dt>{{ $t('controlUx.stepStarted') }}</dt><dd data-test="run-step-started">{{ formatTime(runFlowStep.startedTs) }}</dd></div>
              <div><dt>{{ $t('controlUx.stepEnded') }}</dt><dd data-test="run-step-ended">{{ runFlowStep.status === 'running' ? $t('controlUx.stepRunning') : formatTime(runFlowStep.endedTs) }}</dd></div>
              <div v-if="runFlowStep.duration"><dt>{{ $t('controlUx.stepDuration') }}</dt><dd data-test="run-step-duration">{{ runFlowStep.duration }}</dd></div>
              <div v-if="runFlowStep.tagId != null"><dt>{{ $t('controlUx.stepValue') }}</dt><dd data-test="run-step-value">{{ tagName(runFlowStep.tagId) }} ← {{ runFlowStep.value }}</dd></div>
              <div><dt>{{ $t('controlUx.stepExecutions') }}</dt><dd data-test="run-step-executions">{{ runFlowStep.executions }}</dd></div>
              <div v-if="runFlowStep.needsFieldCheck"><dt>{{ $t('controlUx.fieldCheckRequired') }}</dt><dd data-test="run-step-needs-check">{{ runFlowStep.continueAuthority }}</dd></div>
              <div v-if="runFlowStep.fieldCheckBy">
                <dt>{{ $t('controlUx.fieldCheckBy') }}</dt>
                <dd data-test="run-step-field-check">{{ runFlowStep.fieldCheckBy }} · {{ fieldCheckLabels[runFlowStep.fieldCheckResolution ?? ''] ?? runFlowStep.fieldCheckResolution }} · {{ runFlowStep.fieldCheckNote }}</dd>
              </div>
            </dl>
            <div v-if="runFlowStep.events.length" class="run-step-timeline" data-test="run-step-timeline">
              <p class="tiny muted" data-test="run-step-timeline-title">{{ $t('controlUx.stepTimeline') }}</p>
              <ol>
                <li v-for="(event, index) in runFlowStep.events" :key="index" :class="{ 'is-review': event.needsReview }" :data-test="`run-step-event-${index}`">
                  <span class="tiny">{{ formatTime(event.ts) }}</span>
                  <strong class="tiny">{{ eventLabels[event.kind] ?? event.kind }}</strong>
                  <span class="tiny">{{ event.message }}</span>
                  <span v-if="event.readBack != null" class="tiny muted">{{ $t('controlUx.stepReadBack') }} {{ event.readBack }}</span>
                  <span v-if="event.commandId" class="tiny muted">#{{ event.commandId.slice(0, 8) }}</span>
                </li>
              </ol>
            </div>
            <el-button v-if="runFlowStep.needsFieldCheck && canControlArea(runFlow!.areaId)" size="small" type="warning" :disabled="mobileBlocked"
              data-test="run-step-field-check" @click="openFieldCheck(runFlowStep as unknown as ControlStepResult)">{{ $t('controlUx.fieldCheckAction') }}</el-button>
            <div v-if="runFlowStep.executions > 1 && !runFlowStep.recentPending" data-test="run-step-history">
              <p class="tiny muted">{{ runFlowStep.recent.length === 0 ? $t('controlUx.stepRecentMissing') : (runFlowStep.recent.length < runFlowStep.executions ? $t('controlUx.stepRecentOf', [runFlowStep.recent.length, runFlowStep.executions]) : $t('controlUx.stepRecent')) }}</p>
              <ol v-if="runFlowStep.recent.length" class="run-step-history">
                <li v-for="pass in runFlowStep.recent" :key="pass.execution" :data-test="`run-step-pass-${pass.execution}`">
                  <div class="run-step-pass"><strong>#{{ pass.execution }}</strong><span>{{ stepLabels[pass.status] ?? pass.status }}</span><span v-if="pass.duration">{{ pass.duration }}</span></div>
                  <div class="tiny" data-test="run-step-pass-exit">{{ pass.exit }}</div>
                  <div v-if="pass.message" class="tiny muted">{{ pass.message }}</div>
                </li>
              </ol>
            </div>
          </template>
          <p v-else class="tiny muted" data-test="run-step-empty">{{ $t('controlUx.stepPick') }}</p>
        </aside>
      </div>
      <p v-if="runFlowRevisionChanged" class="tiny muted" data-test="run-flow-stale">{{ $t('controlView.sequenceDefinitionChangedAfterRun') }}</p>
    </template>
    <p v-else class="muted">{{ $t('controlView.sequenceDefinitionWasDeletedFlow') }}</p>
    <template #footer>
      <el-button @click="runFlowVisible = false">{{ $t('controlUx.close') }}</el-button>
      <el-button v-if="runFlowFailure && runFlowSequence && canControlArea(runFlow!.areaId)" type="primary" :disabled="mobileBlocked" data-test="run-rerun" @click="rerunRun(runFlow!)">{{ $t('controlUx.rerun') }}</el-button>
    </template>
  </el-dialog>
  <el-dialog v-model="fieldCheckVisible" :title="$t('controlUx.fieldCheckAction')" width="460px" data-test="field-check-dialog">
    <p class="tiny muted">{{ $t('controlUx.fieldCheckHint') }}</p>
    <el-form label-width="92px">
      <el-form-item :label="$t('controlUx.fieldCheckResult')">
        <el-radio-group v-model="fieldCheckResolution" data-test="field-check-resolution">
          <el-radio value="confirmed">{{ $t('controlUx.fieldCheckConfirmedResult') }}</el-radio>
          <el-radio value="not_performed">{{ $t('controlUx.fieldCheckNotPerformed') }}</el-radio>
          <el-radio value="unresolved">{{ $t('controlUx.fieldCheckUnresolved') }}</el-radio>
        </el-radio-group>
      </el-form-item>
      <el-form-item :label="$t('controlUx.fieldCheckNote')">
        <el-input v-model="fieldCheckNote" type="textarea" :rows="3" maxlength="500" data-test="field-check-note" />
      </el-form-item>
    </el-form>
    <template #footer>
      <el-button @click="fieldCheckVisible = false">{{ $t('controlUx.close') }}</el-button>
      <el-button type="primary" :loading="fieldCheckBusy" :disabled="!fieldCheckNote.trim() || controlLinkBlocked" data-test="field-check-submit" @click="submitFieldCheck">{{ $t('controlUx.fieldCheckAction') }}</el-button>
    </template>
  </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, defineAsyncComponent, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { InfoFilled } from '@element-plus/icons-vue'
import { areaApi, deviceApi, tagApi } from '../api'
import { controlApi, type ControlAuditRow, type ControlLockout, type ControlPoint, type ControlRequest, type ControlRun, type ControlSequence, type ControlStep, type ControlStepResult, type DeviceControlState } from '../api/control'
import { isPendingControlRequest, usePendingApprovals } from '../composables/pendingApprovals'
import { commandErrorMessage, continueFrom, errorMessage } from '../api/http'
import type { RecipeDownload } from '../api/recipes'
import { formatTime } from '../utils'
import { controlBlockedOnMobile, loadClientPolicy } from '../mobile'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import ControlPointDialog from '../components/control/ControlPointDialog.vue'
import ControlApprovalDialog from '../components/control/ControlApprovalDialog.vue'
import { whenMounted } from '../composables/whenMounted'
import PageStatusBar, { type PageIssue } from '../components/PageStatusBar.vue'
import { usePolling } from '../composables/usePolling'
import { tr } from '../i18n'
import { registerShortcuts } from '../shortcuts/registry'
import { modalOpen } from '../ui/overlay'
import { useControlLink } from '../realtime/controlLink'

// 流程图依赖 @vue-flow（压缩前约 320 KB），只在顺控编辑和运行详情对话框里出现，不随控制页首屏下载。
const SequenceFlow = defineAsyncComponent(() => import('../components/sequence/SequenceFlow.vue'))
const SequenceEditorDialog = defineAsyncComponent(() => import('../components/control/SequenceEditorDialog.vue'))

interface NamedDevice { id: number; name: string; areaId?: number | null }
interface NamedTag { id: number; name: string; deviceId: number | null; writable: boolean; kind?: string }
const auth = useAuthStore()
const { blocked: controlLinkBlocked, message: controlLinkMessage } = useControlLink()
const canConfigureArea = (areaId?: number | null) => can(auth.user, 'Configure', areaId)
const canControlArea = (areaId?: number | null) => can(auth.user, 'Control', areaId)
const mobileBlocked = computed(() => controlBlockedOnMobile())
function deviceArea(deviceId?: number | null): number | null | undefined {
  return devices.value.find(x => x.id === deviceId)?.areaId
}
function tagArea(tagId?: number | null): number | null | undefined {
  const tag = tags.value.find(x => x.id === tagId)
  return tag ? deviceArea(tag.deviceId) : undefined
}
const canControlDevice = (id: number) => canControlArea(deviceArea(id))
const canConfigureTag = (id?: number | null) => canConfigureArea(tagArea(id))
const canControlTag = (id?: number | null) => canControlArea(tagArea(id))
function canRemoveLock(row: ControlLockout): boolean {
  const area = row.deviceId != null ? deviceArea(row.deviceId) : tagArea(row.tagId)
  if (canConfigureArea(area)) return true
  return canControlArea(area) && row.placedByUserId != null && row.placedByUserId === auth.user?.id
}
const controlTabs = ['requests', 'lockouts', 'modes', 'sequences', 'points', 'audit'] as const
type ControlTab = typeof controlTabs[number]
const route = useRoute()
const router = useRouter()
function tabFromQuery(value: unknown): ControlTab {
  return typeof value === 'string' && (controlTabs as readonly string[]).includes(value) ? value as ControlTab : 'requests'
}
const tab = ref<ControlTab>(tabFromQuery(route.query.tab))
const focusedKey = ref<string | null>(null)
watch(() => route.query.tab, value => {
  const next = tabFromQuery(value)
  if (tab.value !== next) tab.value = next
})
watch(tab, value => {
  focusedKey.value = null
  const query = { ...route.query }
  if (value === 'requests') delete query.tab
  else query.tab = value
  if (value === 'audit' && !auditLoaded.value) void loadAudit(1)
  if ((route.query.tab ?? undefined) === (query.tab ?? undefined)) return
  void router.replace({ query })
})
const devices = ref<NamedDevice[]>([]), tags = ref<NamedTag[]>([]), areas = ref<{ id: number; name: string }[]>([])
const configurableAreas = computed(() => areas.value.filter(a => canConfigureArea(a.id)))
type ControlRequestRow = { request: ControlRequest; sequenceName: string | null; recipe?: RecipeDownload | null; mine: boolean }
const pendingApprovals = usePendingApprovals()
const requests = pendingApprovals.rows as typeof pendingApprovals.rows
const loadError = ref(''), areasError = ref(''), requestsError = pendingApprovals.error, runsError = ref(''), actionError = ref('')
// 六类错误合并为一条状态条：失败多的场景下不再把页签内容顶到首屏之外。
const pageIssues = computed<PageIssue[]>(() => {
  const issues: PageIssue[] = []
  if (loadError.value) issues.push({ id: 'load', test: 'control-load-error', level: 'error', message: loadError.value, action: tr('common.retry'), actionTest: 'control-load-retry' })
  if (requestsError.value) issues.push({ id: 'requests', test: 'control-requests-error', level: 'warning', message: requestsError.value, action: tr('common.retry'), actionTest: 'control-requests-retry' })
  if (runsError.value) issues.push({ id: 'runs', test: 'control-runs-error', level: 'warning', message: runsError.value, action: tr('common.retry'), actionTest: 'control-runs-retry' })
  if (areasError.value) issues.push({ id: 'areas', test: 'control-areas-error', level: 'warning', message: areasError.value, action: tr('common.retry'), actionTest: 'control-areas-retry' })
  if (modesError.value) issues.push({ id: 'modes', test: 'control-modes-error', level: 'warning', message: modesError.value, action: tr('common.retry'), actionTest: 'control-modes-retry' })
  if (actionError.value) issues.push({ id: 'action', test: 'control-action-error', level: 'error', message: actionError.value })
  return issues
})
function onStatusAction(): void { void refresh() }
const lockouts = ref<ControlLockout[]>([]), lockoutsMore = ref(false), lockoutsNext = ref<number | null>(null), lockoutsLoadingOlder = ref(false)
const modes = ref<DeviceControlState[]>([]), points = ref<ControlPoint[]>([])
const modesReady = ref(false), modesError = ref(''), changingModes = reactive(new Set<number>())
let disposed = false, modesSeq = 0
const sequences = ref<ControlSequence[]>([])
const latestRuns = ref<ControlRun[]>([]), olderRuns = ref<ControlRun[]>([]), runsMore = ref(false), runsNext = ref<number | null>(null), runsLoadingOlder = ref(false)
const runs = computed(() => {
  const seen = new Set<number>()
  return [...latestRuns.value, ...olderRuns.value].filter(row => seen.has(row.id) ? false : (seen.add(row.id), true))
})
const showRemoved = ref(false)
const pending = computed(() => requests.value.filter(x => requestStatus(x.request) === 'Pending'))
const orderedRequests = computed(() => {
  const waiting = requests.value.filter(row => requestStatus(row.request) === 'Pending')
    .slice()
    .sort((a, b) => a.request.expiresTs - b.request.expiresTs || b.request.requestedTs - a.request.requestedTs)
  const rest = requests.value.filter(row => requestStatus(row.request) !== 'Pending')
  return [...waiting, ...rest]
})
const deciding = reactive(new Set<string>())
const approvalVisible = ref(false), approvalRow = ref<ControlRequestRow | null>(null), approvalMode = ref<'approve' | 'reject'>('approve')
const approvalSaving = ref(false), approvalError = ref('')
const approvalSequence = computed(() => {
  const id = approvalRow.value?.request.sequenceId
  return id != null ? sequences.value.find(seq => seq.id === id) ?? null : null
})
const approvalMeta = computed(() => {
  const row = approvalRow.value
  if (!row) return { tagLabel: '', deviceLabel: '', areaLabel: '' }
  const r = row.request
  const tagId = r.tagId ?? row.recipe?.results?.[0]?.tagId ?? null
  const tag = tagId != null ? tags.value.find(item => item.id === tagId) : undefined
  const device = tag?.deviceId != null ? devices.value.find(item => item.id === tag.deviceId) : undefined
  const areaId = requestAreaId(row)
  return {
    tagLabel: tagId != null ? tagName(tagId) : '',
    deviceLabel: device?.name ?? (tag?.deviceId != null ? `#${tag.deviceId}` : ''),
    areaLabel: areaId != null ? areas.value.find(item => item.id === areaId)?.name ?? `#${areaId}` : ''
  }
})
const requestFilters = reactive<{ search: string; areaId: number | null; kind: string; requester: string }>({ search: '', areaId: null, kind: '', requester: '' })
const requesters = computed(() => [...new Set(requests.value.map(row => row.request.requestedBy).filter(Boolean))].sort((a, b) => a.localeCompare(b)))
function requestAreaId(row: ControlRequestRow): number | null {
  const r = row.request
  if (r.kind === 'command' && r.tagId != null) return tagArea(r.tagId) ?? null
  if (r.kind === 'recipe') return row.recipe?.areaId ?? (row.recipe?.results?.[0]?.tagId != null ? tagArea(row.recipe.results[0].tagId) ?? null : null)
  if (r.kind === 'sequence' && r.sequenceId != null) return sequences.value.find(seq => seq.id === r.sequenceId)?.areaId ?? null
  return null
}
const hasRequestFilters = computed(() => !!(requestFilters.search.trim() || requestFilters.areaId != null || requestFilters.kind || requestFilters.requester))
const filteredRequests = computed(() => {
  const keyword = requestFilters.search.trim().toLowerCase()
  return orderedRequests.value.filter(row => {
    if (requestFilters.areaId != null && requestAreaId(row) !== requestFilters.areaId) return false
    if (requestFilters.kind && row.request.kind !== requestFilters.kind) return false
    if (requestFilters.requester && row.request.requestedBy !== requestFilters.requester) return false
    if (!keyword) return true
    const haystack = [
      row.request.id, row.request.source, row.request.requestedBy, row.sequenceName ?? '',
      row.recipe?.recipeName ?? '', row.request.tagId != null ? tagName(row.request.tagId) : '', describeRequest(row)
    ].join(' ').toLowerCase()
    return haystack.includes(keyword)
  })
})
const requestEmptyText = computed(() => loadError.value && !requests.value.length
  ? loadError.value
  : hasRequestFilters.value ? tr('controlFilters.noMatches') : tr('controlView.noApprovalRequests'))
function clearRequestFilters(): void {
  requestFilters.search = ''; requestFilters.areaId = null; requestFilters.kind = ''; requestFilters.requester = ''
}
// 现场值临近过期的待复核请求只提醒一次，避免每秒重复打断。
const remindedRequests = new Set<string>()
function checkExpiryReminders(): void {
  for (const row of requests.value) {
    const r = row.request
    if (requestStatus(r) !== 'Pending') continue
    const ms = r.expiresTs - now.value
    if (ms <= 0 || ms > 60_000 || remindedRequests.has(r.id)) continue
    remindedRequests.add(r.id)
    ElMessage.warning({ message: tr('controlFilters.expiryReminder', [describeRequest(row), remaining(r.expiresTs)]), duration: 8000, showClose: true })
  }
}

// 双人复核有有效期（expiresTs），此前前端完全没展示：审批人不知道还剩多久
const now = ref(Date.now())
function requestStatus(request: ControlRequest): string { return request.status === 'Pending' && !isPendingControlRequest(request, now.value) ? 'Expired' : request.status }
function requestIsCurrent(id: string): boolean {
  const request = requests.value.find(row => row.request.id === id)?.request
  return !!request && request.status === 'Pending' && request.expiresTs > Date.now()
}
function remaining(expiresTs: number): string {
  const ms = expiresTs - now.value
  if (ms <= 0) return tr('controlView.expired')
  const seconds = Math.floor(ms / 1000)
  if (seconds < 60) return tr('controlView.remainingSec', [seconds])
  return tr('controlView.remainingMin', [Math.floor(seconds / 60), seconds % 60])
}
function expiringSoon(expiresTs: number): boolean {
  return expiresTs - now.value <= 60_000
}

// 审批弹窗里要能看见「在批什么」，否则模态框遮住表格后只能盲批
function describeRequest(row: ControlRequestRow): string {
  const r = row.request
  if (r.kind === 'command') return `${tagName(r.tagId)} ← ${r.text ?? r.value ?? ''}`
  if (r.kind === 'recipe') return `${row.recipe?.recipeName ?? ''} v${row.recipe?.version ?? ''}`
  return row.sequenceName ?? ''
}
const writableTags = computed(() => tags.value.filter(x => x.writable && x.deviceId != null))
const configurableTags = computed(() => writableTags.value.filter(t => canConfigureTag(t.id)))
const controllableTags = computed(() => writableTags.value.filter(t => canControlTag(t.id)))
const controllableDevices = computed(() => devices.value.filter(d => canControlDevice(d.id)))
const statusLabels: Record<string, string> = { Pending: tr('controlView.pendingApproval'), Executing: tr('controlView.running'), Executed: tr('controlView.executed'), Failed: tr('controlView.failed'), Rejected: tr('controlView.rejected'), Expired: tr('controlView.timedOut'), Cancelled: tr('controlView.withdrawn') }
const statusType: Record<string, 'warning' | 'danger' | 'info' | undefined> = { Pending: 'warning', Executing: 'warning', Executed: undefined, Failed: 'danger', Rejected: 'info', Expired: 'info', Cancelled: 'info' }
const runLabels: Record<string, string> = { Running: tr('controlView.running2'), Completed: tr('controlView.done'), Failed: tr('controlView.failed'), Aborted: tr('controlView.aborted') }
const eventLabels: Record<string, string> = {
  precondition: tr('controlUx.eventPrecondition'), command: tr('controlUx.eventCommand'), readback: tr('controlUx.eventReadback'),
  feedback: tr('controlUx.eventFeedback'), timeout: tr('controlUx.eventTimeout'), exit: tr('controlUx.eventExit'),
  interruption: tr('controlUx.eventInterruption'), takeover: tr('controlUx.eventTakeover'), restart: tr('controlUx.eventRestart'),
  'feedback-late': tr('controlUx.eventFeedbackLate'), lockout: tr('controlUx.eventLockout'), 'field-check': tr('controlUx.fieldCheckAction')
}
const fieldCheckLabels: Record<string, string> = {
  confirmed: tr('controlUx.fieldCheckConfirmedResult'), not_performed: tr('controlUx.fieldCheckNotPerformed'), unresolved: tr('controlUx.fieldCheckUnresolved')
}
const runType: Record<string, 'warning' | 'danger' | 'info' | undefined> = { Running: 'warning', Completed: undefined, Failed: 'danger', Aborted: 'info' }
const stepLabels: Record<string, string> = { pending: tr('controlView.wait2'), running: tr('controlView.running'), done: tr('controlView.done'), failed: tr('controlView.failed'), skipped: tr('controlView.skip') }
const stepType: Record<string, 'warning' | 'danger' | 'info' | undefined> = { running: 'warning', done: undefined, failed: 'danger' }
function listedType(map: Record<string, 'warning' | 'danger' | 'info' | undefined>, key: string): 'warning' | 'danger' | 'info' | undefined {
  return Object.hasOwn(map, key) ? map[key] : 'info'
}
const deviceName = (id: number | null) => devices.value.find(x => x.id === id)?.name ?? `#${id}`
const areaName = (id: number | null | undefined) => id == null ? '' : areas.value.find(x => x.id === id)?.name ?? `#${id}`
function tagName(id: number | null): string {
  const t = tags.value.find(x => x.id === id); if (!t) return `#${id}`
  return t.deviceId ? `${deviceName(t.deviceId)}/${t.name}` : t.name
}
const modeOf = (deviceId: number) => modes.value.find(x => x.deviceId === deviceId)
function pointSummary(p: ControlPoint): string {
  const parts: string[] = []
  if (p.requireConfirm) parts.push(tr('controlView.confirmationRequired')); if (p.dualApproval) parts.push(tr('controlView.dualApprovalS', [p.approvalTimeoutSec]))
  if (p.limitMin != null || p.limitMax != null) parts.push(tr('controlView.limits', [p.limitMin ?? '-', p.limitMax ?? '-']))
  if (p.maxStep != null) parts.push(tr('controlView.perStep', [p.maxStep])); if (p.permitExpression) parts.push(tr('controlView.permissive', [p.permitExpression]))
  if (p.feedbackExpression) parts.push(tr('controlView.feedbackMs', [p.feedbackExpression, p.feedbackTimeoutMs]))
  return parts.join('；') || tr('controlView.basicChecksOnly')
}

async function guard(action: () => Promise<unknown>, fallback: string, target: { value: string }): Promise<boolean> {
  target.value = ''
  try { await action(); return true } catch (e) { target.value = errorMessage(e, fallback); return false }
}
// 现场动作（启停顺控、挂牌/摘牌、就地远程切换、中止）的失败不能用「请稍后重试」：
// 超时和断网时无法判断动作是否已经生效，照着重试可能让顺控启动两次、或让人以为
// 挂牌已经挂上。commandErrorMessage 会明确说「结果未知，先核对」。
async function guardCommand(action: () => Promise<unknown>, fallback: string, target: { value: string }, allowWhenBlocked = false): Promise<boolean> {
  target.value = ''
  if (!allowWhenBlocked && controlLinkBlocked.value) { target.value = controlLinkMessage.value; return false }
  try { await action(); return true } catch (e) { target.value = commandErrorMessage(e, fallback); return false }
}
async function loadLockouts(): Promise<void> {
  const page = await controlApi.lockouts(showRemoved.value)
  lockouts.value = page.items
  const older = continueFrom(page, 500)
  lockoutsMore.value = older.more; lockoutsNext.value = older.next
}
async function loadOlderLockouts(): Promise<void> {
  if (lockoutsLoadingOlder.value || lockoutsNext.value == null) return
  lockoutsLoadingOlder.value = true
  try {
    const page = await controlApi.lockouts(showRemoved.value, lockoutsNext.value)
    const ids = new Set(lockouts.value.map(row => row.id))
    lockouts.value = [...lockouts.value, ...page.items.filter(row => !ids.has(row.id))]
    const older = continueFrom(page, 500)
    lockoutsMore.value = older.more; lockoutsNext.value = older.next
  } catch (e) { loadError.value = errorMessage(e, tr('designReview2.loadOlderFailed')) }
  finally { lockoutsLoadingOlder.value = false }
}
async function loadModes(): Promise<void> {
  const seq = ++modesSeq
  modesReady.value = false
  try {
    const result = await controlApi.modes()
    if (disposed || seq !== modesSeq) return
    modes.value = result; modesReady.value = true; modesError.value = ''
  } catch (e) {
    if (!disposed && seq === modesSeq) modesError.value = errorMessage(e, tr('operationsReview.modesFailed'))
  }
}
async function refresh(): Promise<void> {
  try {
    const [d, t, a] = await Promise.all([
      deviceApi.list(), tagApi.list(),
      areaApi.list().then(list => { areasError.value = ''; return list }).catch((error) => { areasError.value = errorMessage(error, tr('controlView.areasLoadFailed')); return areas.value })
    ])
    devices.value = d as unknown as NamedDevice[]; tags.value = t as unknown as NamedTag[]; areas.value = a as { id: number; name: string }[]
    const [requestRows, pointRows, sequenceRows, runPage] = await Promise.all([controlApi.requests(), controlApi.points(), controlApi.sequences(), controlApi.runs(), loadModes()])
    requests.value = requestRows; points.value = pointRows; sequences.value = sequenceRows
    latestRuns.value = runPage.items; olderRuns.value = []
    const older = continueFrom(runPage, 200); runsMore.value = older.more; runsNext.value = older.next
    await loadLockouts()
    loadError.value = ''; requestsError.value = ''; runsError.value = ''
  } catch (e) {
    loadError.value = errorMessage(e, tr('controlView.failedLoad'))
  }
}

function rejectMobileControl(): boolean {
  if (!controlBlockedOnMobile()) return false
  actionError.value = tr('screenRuntime.mobileControlBlocked')
  return true
}

function decide(row: ControlRequestRow, approve: boolean): void {
  if (rejectMobileControl()) return
  const r = row.request
  if (disposed || deciding.has(r.id) || !requestIsCurrent(r.id) || (approve && row.mine)) return
  approvalRow.value = row
  approvalMode.value = approve ? 'approve' : 'reject'
  approvalError.value = ''
  approvalVisible.value = true
}

async function submitDecision(comment: string): Promise<void> {
  const row = approvalRow.value
  if (!row || approvalSaving.value) return
  if (rejectMobileControl()) return
  const r = row.request
  const approve = approvalMode.value === 'approve'
  if (disposed || deciding.has(r.id) || !requestIsCurrent(r.id) || (approve && row.mine)) {
    approvalVisible.value = false
    actionError.value = tr('operationsReview.requestChanged')
    return
  }
  if (!approve && !comment.trim()) {
    approvalError.value = row.mine ? tr('controlApproval.withdrawReasonRequired') : tr('controlApproval.rejectReasonRequired')
    return
  }
  deciding.add(r.id)
  approvalSaving.value = true
  approvalError.value = ''
  approvalVisible.value = false
  try {
    // 弹窗打开期间列表可能已变化：提交前再按当前待复核顺序计算下一条。
    const queue = orderedRequests.value.filter(item => requestStatus(item.request) === 'Pending').map(item => item.request.id)
    const decided = await guardCommand(async () => {
      if (approve) {
        const result = await controlApi.approve(r.id, comment.trim())
        if (result.runId) ElMessage.success(tr('controlView.sequenceStartedRun', [result.runId]))
        else if (r.kind === 'recipe') ElMessage.success(result.request.resultMessage ?? tr('controlView.approvedDownloadingRecipe'))
        else if (result.result?.success) ElMessage.success(tr('controlView.executedReadBack', [result.result.readBack]))
        else actionError.value = result.result?.message ?? result.request.resultMessage ?? tr('controlView.executionFailed')
      } else await controlApi.reject(r.id, comment.trim())
    }, tr('controlView.operationFailed'), actionError)
    approvalVisible.value = false
    await refresh()
    if (decided && !disposed) focusAfterDecision(r.id, queue)
  } catch (e) {
    approvalError.value = errorMessage(e, tr('controlView.operationFailed'))
  } finally {
    deciding.delete(r.id)
    approvalSaving.value = false
  }
}

function focusAfterDecision(currentId: string, queue: string[]): void {
  const still = new Set(orderedRequests.value.filter(item => requestStatus(item.request) === 'Pending').map(item => item.request.id))
  const index = queue.indexOf(currentId)
  const order = index < 0 ? queue : [...queue.slice(index + 1), ...queue.slice(0, index)]
  const next = order.find(id => id !== currentId && still.has(id))
  focusedKey.value = next ?? currentId
  void nextTick(() => document.querySelector('.control-row-focused')?.scrollIntoView({ block: 'nearest' }))
}

const lockForm = reactive({ target: '', kind: 'NoOperate', reason: '' })
// 现场动作在确认框与请求在途期间都要锁住入口，否则同一挂牌/摘牌/顺控会被重复下发。
const actionBusy = reactive(new Set<string>())
async function placeLock(): Promise<void> {
  if (rejectMobileControl()) return
  const key = 'lock:place'
  if (actionBusy.has(key)) return
  actionBusy.add(key)
  try {
    const id = Number(lockForm.target.slice(1))
    if (await guardCommand(() => controlApi.placeLockout({ deviceId: lockForm.target.startsWith('d') ? id : null, tagId: lockForm.target.startsWith('t') ? id : null, kind: lockForm.kind, reason: lockForm.reason.trim() }), tr('controlView.tagOutFailed'), actionError)) {
      ElMessage.success(tr('controlView.taggedOut')); lockForm.reason = ''; await loadLockouts()
    }
  } finally { actionBusy.delete(key) }
}
async function removeLock(row: ControlLockout): Promise<void> {
  if (rejectMobileControl()) return
  const key = `lock:${row.id}`
  if (actionBusy.has(key)) return
  actionBusy.add(key)
  try {
    let reason = ''
    try { reason = (await ElMessageBox.prompt(tr('controlView.removalNoteEGMaintenance'), tr('controlView.removeTagOut'), { inputPattern: /\S/, inputErrorMessage: tr('controlView.enterDescription') })).value }
    catch { return }
    if (await guardCommand(() => controlApi.removeLockout(row.id, reason), tr('controlView.failedRemoveTagOut'), actionError)) { ElMessage.success(tr('controlView.tagOutRemoved')); await loadLockouts() }
  } finally { actionBusy.delete(key) }
}
async function toggleMode(deviceId: number): Promise<void> {
  if (rejectMobileControl()) return
  if (!modesReady.value || changingModes.has(deviceId) || disposed) return
  changingModes.add(deviceId)
  const next = modeOf(deviceId)?.mode === 'Local' ? 'Remote' : 'Local'
  try {
    let reason = ''
    try { reason = (await ElMessageBox.prompt(tr('controlView.switchReason', [deviceName(deviceId), next === 'Local' ? tr('controlView.localCenterCannotWrite') : tr('controlView.remote')]), tr('controlView.transferControl'), { inputPattern: /\S/, inputErrorMessage: tr('controlView.enterReason') })).value }
    catch { return }
    if (disposed || !modesReady.value) return
    if (await guardCommand(() => controlApi.setMode(deviceId, next, reason), tr('controlView.switchFailed'), actionError) && !disposed) { ElMessage.success(tr('controlView.switched')); await loadModes() }
  } finally { changingModes.delete(deviceId) }
}

const pointTag = ref<number | null>(null)
const pointDialog = ref<InstanceType<typeof ControlPointDialog>>()
function editPoint(tagId: number): void { pointDialog.value?.open(tagId) }
async function reloadPoints(): Promise<void> {
  await guard(async () => { points.value = await controlApi.points() }, tr('controlView.failedLoad'), loadError)
}
async function removePoint(tagId: number): Promise<void> {
  try { await ElMessageBox.confirm(tr('controlView.deleteControlPolicyOnlyBasic', [tagName(tagId)]), tr('controlView.delete'), { type: 'warning' }) } catch { return }
  if (await guard(() => controlApi.removePoint(tagId), tr('controlView.deleteFailed'), actionError)) points.value = await controlApi.points()
}

const stepTypeLabels: Record<string, string> = { write: tr('controlView.writeTag'), wait: tr('controlView.wait2'), condition: tr('controlView.conditionBranch'), parallel: tr('controlView.parallel'), join: tr('controlView.join2'), jump: tr('controlView.jumpLoop'), end: tr('controlView.end') }
const sequenceDialog = ref<InstanceType<typeof SequenceEditorDialog>>()
async function editSequence(row?: ControlSequence): Promise<void> { (await whenMounted(sequenceDialog))?.open(row) }
async function reloadSequences(): Promise<void> {
  await guard(async () => { sequences.value = await controlApi.sequences() }, tr('controlView.failedLoad'), loadError)
}
const runFlowVisible = ref(false), runFlowId = ref<number | null>(null), runFlowStepId = ref<string | null>(null)
// 列表接口每秒轮询且不返回每步的历史明细，弹窗打开后按需取单条详情；详情失败时回退列表数据。
const runFlowDetail = ref<ControlRun | null>(null)
const runFlow = computed(() => {
  const detail = runFlowDetail.value
  return detail && detail.id === runFlowId.value ? detail : runs.value.find(r => r.id === runFlowId.value) ?? null
})
const runFlowSequence = computed(() => sequences.value.find(s => s.id === runFlow.value?.sequenceId) ?? null)
// undefined：单条运行还没返回；null：没有快照（旧运行）；数组：启动时冻结的步骤图。
const runFlowDefinition = ref<ControlStep[] | null | undefined>(undefined)
const runFlowChartPending = computed(() => runFlowDefinition.value === undefined)
const runFlowSteps = computed(() => {
  const frozen = runFlowDefinition.value
  if (Array.isArray(frozen) && frozen.length > 0) return frozen
  if (frozen === undefined) return null
  return runFlowSequence.value?.steps ?? null
})
const runFlowRevisionChanged = computed(() => runFlowDefinition.value === null && !!runFlow.value && !!runFlowSequence.value && runFlowSequence.value.updatedTs > runFlow.value.startedTs)
// 旧运行的结果没有 stepId，按 index 回退到定义步骤；否则节点状态与选中联动会全部落空。
function stepResultKey(step: ControlStepResult, steps?: ControlStep[] | null): string {
  return step.stepId ?? steps?.[step.index]?.id ?? `#${step.index}`
}
const runFlowStep = computed(() => {
  const id = runFlowStepId.value
  const run = runFlow.value
  if (!id || !run) return null
  const result = run.steps.find(step => stepResultKey(step, runFlowSteps.value) === id)
  const defined = runFlowSteps.value?.find(step => step.id === id)
  if (!result && !defined) return null
  const started = result?.startedTs ?? null
  const ended = result?.endedTs ?? null
  const end = ended ?? (result?.status === 'running' ? now.value : null)
  return {
    id,
    name: result?.name || defined?.name || id,
    status: result?.status ?? 'pending',
    message: result?.message ?? null,
    startedTs: started,
    endedTs: ended,
    duration: started != null && end != null ? formatStepDuration(Math.max(0, end - started)) : null,
    tagId: result?.tagId ?? null,
    value: result?.value ?? defined?.value ?? 0,
    executions: result?.executions ?? 0,
    // 详情还没到（列表不带历史明细）时不显示“没有留下记录”，避免把加载中误报成旧运行。
    recentPending: runFlowDetail.value?.id !== run.id,
    recent: (result?.recent ?? []).map(pass => ({
      ...pass,
      duration: pass.startedTs != null && pass.endedTs != null ? formatStepDuration(Math.max(0, pass.endedTs - pass.startedTs)) : null,
      exit: pass.exitKind && pass.exitTo ? tr('controlUx.stepPassExit', [tr(`flow.port.${pass.exitKind}`), pass.exitTo]) : tr('controlUx.stepNoExit')
    })).sort((a, b) => a.execution - b.execution),
    events: result?.events ?? [],
    needsFieldCheck: result?.needsFieldCheck ?? false,
    continueAuthority: result?.continueAuthority ?? null,
    fieldCheckBy: result?.fieldCheckBy ?? null,
    fieldCheckResolution: result?.fieldCheckResolution ?? null,
    fieldCheckNote: result?.fieldCheckNote ?? null
  }
})
// 待现场核对的步骤：页面必须指出停在哪一步、哪些动作已确认、谁有权继续。
const runHandoff = computed(() => runFlow.value?.handoff ?? null)
const fieldCheckVisible = ref(false), fieldCheckStep = ref<ControlStepResult | null>(null)
const fieldCheckResolution = ref('confirmed'), fieldCheckNote = ref(''), fieldCheckBusy = ref(false)
function openFieldCheck(step: ControlStepResult): void {
  fieldCheckStep.value = step; fieldCheckResolution.value = 'confirmed'; fieldCheckNote.value = ''
  fieldCheckVisible.value = true
}
async function submitFieldCheck(): Promise<void> {
  const run = runFlow.value, step = fieldCheckStep.value
  if (!run || !step || fieldCheckBusy.value) return
  if (controlLinkBlocked.value) { actionError.value = controlLinkMessage.value; return }
  fieldCheckBusy.value = true
  try {
    const result = await controlApi.fieldCheck(run.id, step.index, fieldCheckResolution.value, fieldCheckNote.value)
    ElMessage.success(result.recorded ? tr('controlUx.fieldCheckSaved') : (result.message ?? tr('controlUx.fieldCheckSaved')))
    fieldCheckVisible.value = false
    await loadRunDetail(run.id)
  } catch (error) { actionError.value = commandErrorMessage(error, tr('controlUx.fieldCheckFailed')) }
  finally { fieldCheckBusy.value = false }
}
function formatStepDuration(ms: number): string {
  if (ms < 1000) return tr('controlUx.stepDurationMs', [ms])
  if (ms < 60_000) return tr('controlUx.stepDurationSec', [ms < 10_000 ? (ms / 1000).toFixed(1) : Math.round(ms / 1000)])
  return tr('controlUx.stepDurationMin', [Math.floor(ms / 60_000), Math.round((ms % 60_000) / 1000)])
}
// 失败/中止的运行，光看节点图看不出「哪一步失败、为什么、现场动到哪一步了」。
// 这里把操作员真正要判断的三件事算出来：失败原因、已执行（现场已被改变）、未执行。
const runFlowFailure = computed(() => {
  const run = runFlow.value
  if (!run || (run.status !== 'Failed' && run.status !== 'Aborted')) return null
  const stepIds = (list: typeof run.steps) => list.map(s => stepResultKey(s, runFlowSteps.value))
  const failed = run.steps.filter(s => s.status === 'failed')
  const executed = run.steps.filter(s => s.status === 'done')
  const notExecuted = run.steps.filter(s => s.status === 'pending' || s.status === 'skipped')
  const unknown = run.steps.some(s => s.status === 'running')
  const reason = run.message ?? failed.find(s => s.message)?.message ?? ''
  return {
    failedSteps: failed.map(s => ({ id: stepResultKey(s, runFlowSteps.value), name: s.name, message: s.message })),
    executedIds: stepIds(executed),
    notExecutedIds: stepIds(notExecuted),
    reason,
    unknown
  }
})
let runFlowToken = 0
function revealRunHistory(): void {
  void nextTick(() => document.querySelector('[data-test="run-step-history"]')?.scrollIntoView({ block: 'nearest' }))
}
function openRunFlow(row: ControlRun): void {
  const failed = row.steps.find(step => step.status === 'failed')
  runFlowId.value = row.id
  runFlowDetail.value = null
  runFlowStepId.value = failed ? stepResultKey(failed, runFlowSequence.value?.steps) : null
  runFlowDefinition.value = undefined
  runFlowVisible.value = true
  void loadRunDetail(row.id)
}
// 关闭弹窗后丢掉单条详情；下次打开重新取，避免用旧快照覆盖列表里的新状态。
watch(runFlowVisible, visible => {
  if (visible) return
  runFlowToken++
  runFlowId.value = null
  runFlowStepId.value = null
  runFlowDetail.value = null
  runFlowDefinition.value = undefined
})
async function loadRunDetail(id: number): Promise<void> {
  const token = ++runFlowToken
  try {
    const detail = await controlApi.run(id)
    if (token !== runFlowToken || runFlowId.value !== id) return
    const run = detail && typeof detail === 'object' && !Array.isArray(detail) ? detail : null
    if (run) runFlowDetail.value = run
    const definition = run?.definition
    if (Array.isArray(definition) && definition.length > 0) runFlowDefinition.value = definition
    else if (runFlowDefinition.value === undefined) runFlowDefinition.value = null
  } catch {
    if (token !== runFlowToken || runFlowId.value !== id) return
    if (runFlowDefinition.value === undefined) runFlowDefinition.value = null
  }
}
function runIdFromQuery(value: unknown): number | null {
  const id = Number(value)
  return Number.isSafeInteger(id) && id > 0 ? id : null
}
watch([() => route.query.run, runs, tab], async () => {
  const id = runIdFromQuery(route.query.run)
  if (id == null) return
  if (tab.value !== 'sequences') {
    tab.value = 'sequences'
    return
  }
  const row = runs.value.find(item => item.id === id)
  if (!row) return
  focusedKey.value = `run:${row.id}`
  if (runFlowId.value !== row.id || !runFlowVisible.value) openRunFlow(row)
})
// 弹窗里的画布首次渲染时容器还没有尺寸，组件内那次 fit 会落空，等打开动画结束再处理一次。
// 失败/中止的运行直接定位到出错那一步（保持 100%），其余情况整览。
const runFlowRef = ref<{ fit: (options?: { padding?: number; minZoom?: number }) => void; focusNode: (id: string) => void } | null>(null)
async function fitRunFlow(): Promise<void> {
  const flow = await whenMounted(runFlowRef)
  const failedId = runFlowFailure.value?.failedSteps[0]?.id
  if (failedId) flow?.focusNode(failedId)
  else flow?.fit({ padding: 0.1, minZoom: 0.8 })
}
// 失败后重跑：直接复用「执行」的确认流程，确认框里列出的是当前定义，不是当时那一版
function rerunRun(row: ControlRun): void {
  if (rejectMobileControl()) return
  const sequence = sequences.value.find(s => s.id === row.sequenceId)
  if (sequence) void startSequence(sequence)
}
async function removeSequence(row: ControlSequence): Promise<void> {
  try { await ElMessageBox.confirm(tr('controlView.deleteSequenceRunRecordsKept', [row.name]), tr('controlView.delete'), { type: 'warning' }) } catch { return }
  if (await guard(() => controlApi.removeSequence(row.id), tr('controlView.deleteFailed'), actionError)) sequences.value = await controlApi.sequences()
}
function describeStep(s: ControlStep): string {
  switch (s.type ?? 'write') {
    case 'write': return tr('controlView.text', [tagName(s.tagId), s.value, s.confirmExpression ? tr('controlView.waiting', [s.confirmExpression]) : ''])
    case 'wait': return tr('controlView.wait', [s.expression])
    case 'condition': return tr('controlView.ifThenElse', [s.expression, s.then, s.else ?? tr('controlView.nextStep')])
    case 'parallel': return tr('controlView.parallelJoin', [(s.branches ?? []).join('、'), s.join])
    case 'join': return tr('controlView.join', [s.joinMode === 'any' ? tr('controlView.any') : tr('controlView.all')])
    case 'jump': return tr('controlView.goMostTimes', [s.target, s.maxIterations])
    default: return tr('controlView.end')
  }
}
function stepsSummary(steps: ControlStep[]): string { return steps.map(s => `${s.id}.${s.name}${s.type && s.type !== 'write' ? `[${stepTypeLabels[s.type] ?? s.type}]` : ''}`).join(' → ') }
function startAsBatch(row: ControlSequence): void {
  void router.push({ path: '/production/batches', query: { sequenceId: String(row.id) } })
}
function overlappingAreaRuns(areaId: number, sequenceId: number, checkStart?: { runningInArea?: { id: number; sequenceId: number; sequenceName: string; startedBy: string }[] } | null): { id: number; sequenceName: string; startedBy: string }[] {
  const found = new Map<number, { id: number; sequenceName: string; startedBy: string }>()
  for (const run of checkStart?.runningInArea ?? []) {
    if (run.sequenceId !== sequenceId) found.set(run.id, { id: run.id, sequenceName: run.sequenceName, startedBy: run.startedBy })
  }
  for (const run of runs.value) {
    if (run.status === 'Running' && run.areaId === areaId && run.sequenceId !== sequenceId) {
      found.set(run.id, { id: run.id, sequenceName: run.sequenceName, startedBy: run.startedBy })
    }
  }
  return [...found.values()]
}
async function startSequence(row: ControlSequence): Promise<void> {
  if (rejectMobileControl()) return
  const key = `start:${row.id}`
  if (actionBusy.has(key)) return
  actionBusy.add(key)
  try {
    let preflight: Awaited<ReturnType<typeof controlApi.checkStart>>
    try {
      preflight = await controlApi.checkStart(row.id)
      if (preflight.ok === false || (preflight.refusals?.length ?? 0) > 0) {
        actionError.value = preflight.refusals?.join('；') || tr('controlView.startPreflightFailed')
        return
      }
    } catch (e) {
      actionError.value = errorMessage(e, tr('controlView.startPreflightFailed'))
      return
    }
    // 同一区域已有运行中的顺控时，要求操作员确认后才能继续，避免两条序列同时操作同一设备。
    const overlapping = overlappingAreaRuns(row.areaId, row.id, preflight)
    if (overlapping.length) {
      const runningText = overlapping.map(run => `#${run.id} ${run.sequenceName}（${run.startedBy}）`).join('、')
      try {
        await ElMessageBox.confirm(tr('controlFilters.areaRunningMessage', [areaName(row.areaId), runningText]), tr('controlFilters.areaRunningTitle'), {
          type: 'warning', confirmButtonText: tr('controlFilters.continueRun'), cancelButtonText: tr('controlView.cancel')
        })
      } catch { return }
    }
    const text = row.steps.map(s => `${s.id}. ${s.name}：${describeStep(s)}`).join('；')
    try { await ElMessageBox.confirm(text, tr('controlView.runSequence', [row.name, row.dualApproval ? tr('controlView.dualApprovalRequired') : '']), { type: 'warning', confirmButtonText: row.dualApproval ? tr('controlView.submitApproval') : tr('controlView.confirmExecution') }) } catch { return }
    await guardCommand(async () => {
      const result = await controlApi.start(row.id)
      if (result.pending) ElMessage.warning(tr('controlView.submittedDualApproval')); else ElMessage.success(tr('controlView.runStarted', [result.runId]))
    }, tr('controlView.startFailed'), actionError)
    await refresh()
  } finally { actionBusy.delete(key) }
}
async function loadOlderRuns(): Promise<void> {
  if (runsLoadingOlder.value || runsNext.value == null) return
  runsLoadingOlder.value = true
  try {
    const page = await controlApi.runs(undefined, runsNext.value)
    const ids = new Set(runs.value.map(row => row.id))
    olderRuns.value = [...olderRuns.value, ...page.items.filter(row => !ids.has(row.id))]
    const older = continueFrom(page, 200)
    runsMore.value = older.more; runsNext.value = older.next; runsError.value = ''
  } catch (e) { runsError.value = errorMessage(e, tr('designReview2.loadOlderFailed')) }
  finally { runsLoadingOlder.value = false }
}
async function abort(row: ControlRun): Promise<void> {
  if (rejectMobileControl()) return
  try { await ElMessageBox.confirm(tr('controlView.stopsAfterCurrentWriteCompletes'), tr('controlView.abortRun', [row.id]), { type: 'warning' }) } catch { return }
  await guardCommand(() => controlApi.abort(row.id), tr('controlView.abortFailed'), actionError, true); await refresh()
}

// 操作许可审计：集中查看挂牌/摘牌、控制权切换、复核结果、顺控与写入留痕，可按区域和时间导出。
const auditFilter = reactive<{ areaId: number | null; category: string; keyword: string }>({ areaId: null, category: '', keyword: '' })
const auditRange = ref<[Date, Date] | null>([new Date(Date.now() - 7 * 24 * 3600 * 1000), new Date()])
const auditRows = ref<ControlAuditRow[]>([]), auditTotal = ref(0), auditPage = ref(1), auditPageSize = 50
const auditLoading = ref(false), auditExporting = ref(false), auditError = ref(''), auditLoaded = ref(false)
let auditSeq = 0, auditKeywordTimer: ReturnType<typeof setTimeout> | undefined
const auditCategoryType: Record<string, 'danger' | 'warning' | 'info' | 'success' | undefined> = {
  lockout: 'danger', mode: 'warning', request: 'info', sequence: undefined, control: undefined
}
function auditCategoryLabel(category: string): string {
  const keys: Record<string, string> = {
    lockout: 'controlAudit.categoryLockout', mode: 'controlAudit.categoryMode',
    request: 'controlAudit.categoryRequest', sequence: 'controlAudit.categorySequence', control: 'controlAudit.categoryControl'
  }
  return tr(keys[category] ?? 'controlAudit.categoryOther')
}
function auditParams() {
  const from = auditRange.value?.[0]?.getTime(), to = auditRange.value?.[1]?.getTime()
  return {
    from: from != null && Number.isFinite(from) ? from : undefined,
    to: to != null && Number.isFinite(to) ? to : undefined,
    areaId: auditFilter.areaId ?? undefined,
    category: auditFilter.category || undefined,
    keyword: auditFilter.keyword.trim() || undefined
  }
}
async function loadAudit(page = 1): Promise<void> {
  const seq = ++auditSeq
  auditPage.value = page
  auditLoading.value = true
  auditError.value = ''
  try {
    const result = await controlApi.audit({ ...auditParams(), page, pageSize: auditPageSize })
    if (disposed || seq !== auditSeq) return
    auditRows.value = Array.isArray(result.items) ? result.items : []
    auditTotal.value = result.total ?? auditRows.value.length
    auditLoaded.value = true
  } catch (e) {
    if (!disposed && seq === auditSeq) auditError.value = errorMessage(e, tr('controlAudit.loadFailed'))
  } finally {
    if (seq === auditSeq) auditLoading.value = false
  }
}
function csvCell(value: unknown): string {
  const text = value == null ? '' : String(value)
  return /[",\r\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text
}
async function exportAudit(): Promise<void> {
  if (auditExporting.value) return
  auditExporting.value = true
  auditError.value = ''
  try {
    const all: ControlAuditRow[] = []
    let page = 1, total = 0
    do {
      const result = await controlApi.audit({ ...auditParams(), page, pageSize: 1000 })
      total = result.total ?? 0
      all.push(...(result.items ?? []))
      if (!result.items?.length) break
      page++
    } while (all.length < total && page <= 20)
    const header = [
      tr('controlAudit.time'), tr('controlAudit.area'), tr('controlAudit.category'), tr('controlAudit.operator'),
      tr('controlAudit.action'), tr('controlAudit.result'), tr('controlAudit.oldValue'), tr('controlAudit.newValue'), tr('controlAudit.details')
    ]
    const lines = [header, ...all.map(row => [
      formatTime(row.ts), row.areaName ?? '', auditCategoryLabel(row.category), row.userName, row.action, row.result ?? '',
      row.oldValue ?? '', row.newValue ?? '', row.details ?? ''
    ])].map(cells => cells.map(csvCell).join(','))
    const blob = new Blob([`\uFEFF${lines.join('\r\n')}`], { type: 'text/csv;charset=utf-8' })
    const url = URL.createObjectURL(blob)
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = `control-audit-${new Date().toISOString().slice(0, 19).replace(/[:T]/g, '-')}.csv`
    document.body.appendChild(anchor)
    anchor.click()
    anchor.remove()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
    ElMessage.success(tr('controlAudit.exported', [all.length]))
  } catch (e) {
    auditError.value = errorMessage(e, tr('controlAudit.loadFailed'))
  } finally {
    auditExporting.value = false
  }
}
watch(() => [auditFilter.areaId, auditFilter.category, auditRange.value?.[0]?.getTime(), auditRange.value?.[1]?.getTime()], () => {
  if (tab.value === 'audit') void loadAudit(1)
})
watch(() => auditFilter.keyword, () => {
  if (tab.value !== 'audit') return
  if (auditKeywordTimer) clearTimeout(auditKeywordTimer)
  auditKeywordTimer = setTimeout(() => { auditKeywordTimer = undefined; void loadAudit(1) }, 400)
})

// 运行中的流程要秒级进度；没有运行项时只走本地时钟，不发请求。
// 例外：停在「顺控」页时每 5 秒查一次——运行可能是别人启动的，或在本页打开之后才开始的。
// 只在「本地已经有 Running」时才轮询，会让这些运行在本页彻底不可见，失败也不会冒出来。
let lastRunSync = 0
usePolling(async () => {
  now.value = Date.now()
  checkExpiryReminders()
  const running = runs.value.some(x => x.status === 'Running')
  // 弹窗打开期间，列表只给摘要；运行中的详情单独刷新，才能看到最近几次执行。
  if (runFlowVisible.value && runFlowId.value != null && (running || runFlow.value?.status === 'Running')) void loadRunDetail(runFlowId.value)
  if (!running && (tab.value !== 'sequences' || now.value - lastRunSync < 5000)) return
  lastRunSync = now.value
  try {
    const page = await controlApi.runs()
    latestRuns.value = page.items
    if (!olderRuns.value.length) { const older = continueFrom(page, 200); runsMore.value = older.more; runsNext.value = older.next }
    runsError.value = ''
  }
  catch (e) { runsError.value = errorMessage(e, tr('controlView.runsLoadFailed')) }
}, 1000)
// 待审批请求自动刷新：审批人盯着页面时不必反复手动点「刷新」
// 待复核列表与侧栏/控制室角标共用同一轮询，避免两套刷新逻辑漂移。
function requestRowClass({ row }: { row: ControlRequestRow }): string {
  return tab.value === 'requests' && focusedKey.value === row.request.id ? 'control-row-focused' : ''
}
function lockoutRowClass({ row }: { row: ControlLockout }): string {
  return tab.value === 'lockouts' && focusedKey.value === String(row.id) ? 'control-row-focused' : ''
}
function runRowClass({ row }: { row: ControlRun }): string {
  return tab.value === 'sequences' && focusedKey.value === `run:${row.id}` ? 'control-row-focused' : ''
}
function focusRows(): { key: string }[] {
  if (tab.value === 'requests') return filteredRequests.value.map(row => ({ key: row.request.id }))
  if (tab.value === 'lockouts') return lockouts.value.map(row => ({ key: String(row.id) }))
  if (tab.value === 'sequences') return runs.value.map(row => ({ key: `run:${row.id}` }))
  return []
}
function focusControlRow(index: number): void {
  const rows = focusRows()
  if (index < 0 || index >= rows.length) return
  focusedKey.value = rows[index].key
  void nextTick(() => document.querySelector('.control-row-focused')?.scrollIntoView({ block: 'nearest' }))
}
function moveControlFocus(delta: number): void {
  const rows = focusRows()
  if (!rows.length) return
  const index = rows.findIndex(row => row.key === focusedKey.value)
  if (index < 0) { focusControlRow(delta > 0 ? 0 : rows.length - 1); return }
  focusControlRow(Math.min(rows.length - 1, Math.max(0, index + delta)))
}
function isTypingTarget(target: EventTarget | null): boolean {
  const element = target as HTMLElement | null
  return !!element && (element.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(element.tagName))
}
function onInteractiveElement(): boolean {
  const element = document.activeElement as HTMLElement | null
  return !!element && /^(BUTTON|A)$/.test(element.tagName)
}
function activateFocusedRow(): void {
  if (tab.value === 'requests') {
    const row = filteredRequests.value.find(item => item.request.id === focusedKey.value)
    if (row && requestStatus(row.request) === 'Pending') decide(row, !row.mine)
    return
  }
  if (tab.value === 'lockouts') {
    const row = lockouts.value.find(item => String(item.id) === focusedKey.value)
    if (row && !row.removedTs && canRemoveLock(row)) void removeLock(row)
    return
  }
  if (tab.value === 'sequences') {
    const row = runs.value.find(item => `run:${item.id}` === focusedKey.value)
    if (row) openRunFlow(row)
  }
}
function onControlKeyboard(event: KeyboardEvent): void {
  if (disposed || event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey) return
  if (tab.value !== 'requests' && tab.value !== 'lockouts' && tab.value !== 'sequences') return
  if (isTypingTarget(event.target) || modalOpen()) return
  if (event.key === 'ArrowDown' || event.key === 'j' || event.key === 'J') { event.preventDefault(); moveControlFocus(1); return }
  if (event.key === 'ArrowUp' || event.key === 'k' || event.key === 'K') { event.preventDefault(); moveControlFocus(-1); return }
  if (event.key === 'Home') { event.preventDefault(); focusControlRow(0); return }
  if (event.key === 'End') { event.preventDefault(); focusControlRow(focusRows().length - 1); return }
  if (event.key === 'Escape') {
    if (focusedKey.value !== null) { event.preventDefault(); focusedKey.value = null }
    return
  }
  if (!focusedKey.value) return
  if (event.key === 'Enter') {
    if (onInteractiveElement()) return
    event.preventDefault()
    activateFocusedRow()
    return
  }
  if ((event.key === 'r' || event.key === 'R') && tab.value === 'requests' && !onInteractiveElement()) {
    const row = filteredRequests.value.find(item => item.request.id === focusedKey.value)
    if (row && !row.mine && requestStatus(row.request) === 'Pending') { event.preventDefault(); decide(row, false) }
  }
}
let disposeShortcuts: (() => void) | undefined
onMounted(async () => {
  void loadClientPolicy()

  disposeShortcuts = registerShortcuts({
    id: 'control',
    titleKey: 'shortcuts.control',
    items: [
      { keys: ['↓', 'J'], descKey: 'shortcuts.controlDown' },
      { keys: ['↑', 'K'], descKey: 'shortcuts.controlUp' },
      { keys: ['Enter'], descKey: 'shortcuts.controlPrimary' },
      { keys: ['R'], descKey: 'shortcuts.controlReject' },
      { keys: ['Esc'], descKey: 'shortcuts.closeLayer' }
    ]
  })
  window.addEventListener('keydown', onControlKeyboard)
  await refresh()
  if (tab.value === 'audit' && !auditLoaded.value) void loadAudit(1)
})
onBeforeUnmount(() => {
  disposed = true
  modesSeq++
  auditSeq++
  if (auditKeywordTimer) clearTimeout(auditKeywordTimer)
  disposeShortcuts?.()
  window.removeEventListener('keydown', onControlKeyboard)
})
</script>

<style scoped>
.info-icon { color: var(--scada-text-muted); cursor: help; margin-top: -2px; }
.control-write-hint { margin-bottom: 10px; }
.control-write-links { display: flex; flex-wrap: wrap; gap: 12px; }
.request-filters, .audit-filters { flex-wrap: wrap; gap: 8px; margin-bottom: 10px; }
.request-filters .spacer { flex: 1 1 auto; }
.audit-filters :deep(.el-date-editor) { max-width: 100%; }
.control-kbd-hint { margin: 0 0 6px; }
:deep(.control-row-focused) { --el-table-tr-bg-color: var(--scada-primary-soft); }
:deep(.control-row-focused td:first-child) { box-shadow: inset 3px 0 0 var(--scada-primary); }
h4 { margin: 16px 0 6px; }
/* 失败摘要块：红节点表达不出原因与「现场动到哪一步」 */
.run-failure { margin-bottom: 10px; padding: 8px 12px; border: 1px solid var(--scada-border); border-left: 3px solid var(--scada-danger); border-radius: var(--scada-radius-sm); background: var(--scada-panel-muted); }
.run-failure.is-aborted { border-left-color: var(--scada-info); }
.run-failure-head { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
.run-failure-reason { margin: 6px 0 0; word-break: break-word; }
.run-failure-advice { margin: 4px 0 0; color: var(--scada-text-muted); }
.run-flow-body { display: flex; gap: 10px; align-items: stretch; min-width: 0; }
.run-flow-chart { flex: 1 1 0; min-width: 0; }
.run-flow-chart :deep(.flow) { width: 100%; }
.run-step { width: 250px; flex: 0 0 250px; box-sizing: border-box; max-height: 560px; overflow: auto; padding: 10px 12px; border: 1px solid var(--scada-border); border-radius: var(--scada-radius-sm); background: var(--scada-panel-muted); }
.run-step-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.run-step-message { margin: 8px 0; word-break: break-word; }
.run-step dl { margin: 0; display: grid; gap: 6px; }
.run-step dl div { display: grid; grid-template-columns: 4.5em 1fr; gap: 8px; }
.run-step dt { color: var(--scada-text-muted); }
.run-step dd { margin: 0; word-break: break-word; }
.run-step-history { margin: 4px 0 0; padding: 0; list-style: none; }
.run-step-history li { padding: 6px 0; border-top: 1px solid var(--scada-border); }
.run-step-pass { display: flex; gap: 8px; align-items: baseline; }
@media (max-width: 900px) {
  .run-flow-body { flex-direction: column; }
  .run-step { width: 100%; flex-basis: auto; max-height: none; }
}
</style>
