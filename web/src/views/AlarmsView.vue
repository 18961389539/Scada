<template>
  <div class="page page--fill alarm-page">
    <AlarmFloodBanner :summary="summary" locate data-test="flood-banner" @locate="locateFirstOut" />
    <el-alert v-if="workspaceFallback" :title="$t('workspaceAlarms.fallbackBanner')" type="warning" closable show-icon class="alarm-pending" data-test="alarm-workspace-fallback" @close="clearWorkspaceFallback" />
    <el-alert v-if="pendingNotice" :title="pendingNotice === 'critical' ? $t('alarmUx.pendingCritical') : $t('alarmUx.pendingUpdate')" type="warning" :closable="false" show-icon class="alarm-pending" data-test="alarm-pending-push">
      <el-button link type="primary" data-test="alarm-pending-apply" @click="applyPendingPush">{{ $t('alarmUx.pendingApply') }}</el-button>
    </el-alert>
    <el-alert v-if="ackPaused" :title="$t('alarmsView.ackPausedTitle', [ackPaused.receipt])" type="warning" :closable="false" show-icon class="alarm-pending" data-test="ack-paused">
      <p class="tiny ack-paused-body">{{ $t('alarmsView.ackPausedBody') }}</p>
      <div class="ack-paused-actions">
        <el-button size="small" type="warning" :loading="ackResuming" data-test="ack-pause-resume" @click="resumePausedAck">{{ $t('alarmsView.ackPauseResume') }}</el-button>
        <el-button size="small" link data-test="ack-pause-dismiss" @click="dismissAckPaused">{{ $t('alarmsView.ackPauseDismiss') }}</el-button>
      </div>
    </el-alert>
    <div class="panel alarm-panel" :aria-label="$t('alarmWorkbench.title')">
      <el-tabs v-model="tab" @tab-change="onTabChange">
        <el-tab-pane :label="$t('alarmsView.liveAlarms')" name="live" />
        <el-tab-pane :label="$t('alarmsView.shelved', [summary?.shelvedRules ?? shelves.length])" name="shelved" />
        <el-tab-pane :label="$t('alarmsView.alarmHistory')" name="history" />
      </el-tabs>
      <div v-if="tab === 'live'" class="alarm-state-filters" role="group" :aria-label="$t('alarmWorkbench.states')">
        <el-button size="small" class="alarm-state-filter" :class="{ 'is-current': stateFilter === 'active' }" :aria-pressed="stateFilter === 'active'" data-test="filter-active" @click="stateFilter = 'active'">{{ $t('alarmsView.filterActive') }}</el-button>
        <el-button
          size="small" class="alarm-state-filter alarm-state-optional"
          :class="{ 'is-current': stateFilter === 'live', 'is-open': statesExpanded }" :aria-pressed="stateFilter === 'live'"
          data-test="filter-live" @click="stateFilter = 'live'; statesExpanded = false">{{ $t('alarmWorkbench.liveScope') }}</el-button>
        <el-button size="small" class="alarm-state-filter" :class="{ 'is-current': stateFilter === 'unack' }" :aria-pressed="stateFilter === 'unack'" data-test="filter-unack" @click="stateFilter = 'unack'">
          {{ $t('overviewStatus.activeUnack') }} <span class="alarm-filter-count" :class="{ 'has-unack': summary?.unack }">{{ summary?.unack ?? '--' }}</span>
        </el-button>
        <el-button size="small" class="alarm-state-filter" :class="{ 'is-current': stateFilter === 'rtnUnack' }" :aria-pressed="stateFilter === 'rtnUnack'" data-test="filter-rtn" @click="stateFilter = 'rtnUnack'">
          {{ $t('overviewStatus.returned') }} <span class="alarm-filter-count" :class="{ 'has-returned': summary?.rtnUnack }">{{ summary?.rtnUnack ?? '--' }}</span>
        </el-button>
        <el-button size="small" class="alarm-state-filter alarm-state-optional" :class="{ 'is-current': stateFilter === 'acked', 'is-open': statesExpanded }" :aria-pressed="stateFilter === 'acked'" data-test="filter-acked" @click="stateFilter = 'acked'; statesExpanded = false">
          {{ $t('overviewStatus.acked') }} <span class="alarm-filter-count">{{ summary?.acked ?? '--' }}</span>
        </el-button>
        <el-button size="small" class="alarm-state-filter alarm-state-optional" :class="{ 'is-current': stateFilter === 'shelved', 'is-open': statesExpanded }" :aria-pressed="stateFilter === 'shelved'" data-test="filter-shelved" @click="stateFilter = 'shelved'; statesExpanded = false">
          {{ $t('alarmsView.shelve') }} <span class="alarm-filter-count">{{ summary?.shelved ?? '--' }}</span>
        </el-button>
        <el-button size="small" class="alarm-state-filter alarm-state-optional" :class="{ 'is-current': stateFilter === 'suppressed', 'is-open': statesExpanded }" :aria-pressed="stateFilter === 'suppressed'" data-test="filter-suppressed" @click="stateFilter = 'suppressed'; statesExpanded = false">
          {{ $t('alarmsView.suppress') }} <span class="alarm-filter-count">{{ summary?.suppressed ?? '--' }}</span>
        </el-button>
        <!-- 窄屏只常驻活动/未确认/已恢复待确认三个高频状态，其余按需展开，避免筛选条换行占掉首屏 -->
        <el-button size="small" class="alarm-state-filter alarm-state-more" :class="{ 'is-current': ['live', 'acked', 'shelved', 'suppressed'].includes(stateFilter) }" :aria-expanded="statesExpanded" data-test="alarm-more-states" @click="statesExpanded = !statesExpanded">
          {{ $t('uxImprove.moreStates') }}
        </el-button>
        <span class="alarm-rule-count tiny muted">{{ $t('alarmsView.disableRule', [summary?.outOfServiceRules ?? '--']) }}</span>
      </div>
      <p v-if="tab === 'live' && (stateFilter === 'unack' || stateFilter === 'rtnUnack')" class="alarm-state-hint tiny" data-test="alarm-state-hint">{{ $t(stateFilter === 'unack' ? 'alarmsView.stateHintUnack' : 'alarmsView.stateHintRtnUnack') }}</p>
      <div class="toolbar alarm-toolbar">
        <div v-if="tab !== 'shelved'" class="alarm-query" role="group" :aria-label="$t('alarmWorkbench.filters')">
          <template v-if="tab === 'history'">
            <el-select v-model="rangePreset" clearable :aria-label="$t('common.timeRange')" :placeholder="$t('alarmsView.range24h')" class="alarm-range-preset" data-test="range-preset" @change="applyRangePreset">
              <el-option :label="$t('alarmsView.range1h')" :value="1" />
              <el-option :label="$t('alarmsView.range8h')" :value="8" />
              <el-option :label="$t('alarmsView.range24h')" :value="24" />
              <el-option :label="$t('alarmsView.range7d')" :value="168" />
            </el-select>
            <label class="alarm-sr-only" for="alarm-history-start">{{ $t('alarmsView.startTime') }}</label>
            <label class="alarm-sr-only" for="alarm-history-end">{{ $t('alarmsView.endTime') }}</label>
            <!-- 两个端点分别由上面的 label 命名；不要再给整个控件加 aria-label，否则会覆盖成同一个“时间范围” -->
            <el-date-picker
              v-model="historyRange" :id="['alarm-history-start', 'alarm-history-end']" type="datetimerange"
              :start-placeholder="$t('alarmsView.startTime')" :end-placeholder="$t('alarmsView.endTime')" class="alarm-history-range"
              popper-class="alarm-date-popper" @change="rangePreset = ''" />
            <el-button :icon="Search" :loading="loading" @click="searchHistory">{{ $t('alarmsView.query') }}</el-button>
          </template>
          <el-select v-if="tab === 'live'" v-model="levelFilter" clearable :aria-label="$t('alarmsView.allLevels')" :placeholder="$t('alarmsView.allLevels')" class="alarm-level-filter" data-test="level-filter">
            <el-option v-for="l in levelOptions" :key="l" :label="levelLabel(l)" :value="l" />
          </el-select>
          <el-select v-if="tab === 'live'" v-model="simulatedFilter" :aria-label="$t('alarmsView.simulatedScope')" class="alarm-simulated-filter" data-test="alarm-simulated-filter">
            <el-option value="" :label="$t('alarmsView.simulatedAll')" />
            <el-option value="exclude" :label="$t('alarmsView.simulatedExclude')" />
            <el-option value="only" :label="$t('alarmsView.simulatedOnly')" />
          </el-select>
          <el-select v-if="tab === 'live'" v-model="liveSort" :aria-label="$t('alarmListReview.sort')" class="alarm-sort" data-test="alarm-sort">
            <el-option value="priority" :label="$t('alarmListReview.priorityFirst')" />
            <el-option value="time" :label="$t('alarmListReview.newestFirst')" />
          </el-select>
          <el-button size="small" data-test="alarm-filters" :aria-expanded="filtersOpen" @click="filtersOpen = !filtersOpen">{{ $t('alarmUx.filters') }}</el-button>
          <div v-show="filtersOpen" class="alarm-filter-panel">
            <el-select v-if="tab === 'history'" v-model="levelFilter" clearable :aria-label="$t('alarmsView.allLevels')" :placeholder="$t('alarmsView.allLevels')" class="alarm-level-filter" data-test="level-filter">
              <el-option v-for="l in levelOptions" :key="l" :label="levelLabel(l)" :value="l" />
            </el-select>
            <el-select v-model="categoryFilter" clearable :aria-label="$t('alarmsView.allCategories')" :placeholder="$t('alarmsView.allCategories')" class="alarm-category-filter" data-test="category-filter">
              <el-option v-for="(label, value) in alarmCategoryLabels" :key="value" :label="label" :value="value" />
            </el-select>
          </div>
          <el-input ref="keywordInputRef" v-model="keyword" :prefix-icon="Search" clearable :aria-label="$t('alarmsView.filterByContent')" :placeholder="$t('alarmsView.filterByContent')" class="alarm-keyword" data-test="alarm-keyword" />
        </div>
        <div class="alarm-actions" role="group" :aria-label="$t('alarmWorkbench.actions')">
          <el-button v-if="tab === 'live' && canAck" type="primary" data-test="batch-ack" :disabled="!selectedAckable.length || loading" :loading="batchRunning" @click="batchAck">
            {{ $t('alarmsView.batchAck') }}<template v-if="selectedAckable.length"> ({{ selectedAckable.length }})</template>
          </el-button>
          <el-button v-if="tab === 'live' && batchRunning" type="warning" plain :disabled="batchCancel" data-test="batch-stop" @click="batchCancel = true">{{ $t('alarmsUx.stopBatch') }}</el-button>
          <el-button v-if="tab === 'live' && canAck" data-test="ack-visible" :disabled="!visibleAckable.length || loading || batchRunning" @click="ackVisible">{{ $t('alarmsView.ackVisible') }} ({{ visibleAckable.length }})</el-button>
          <p v-if="silenceUntil" class="alarm-silence-until tiny" data-test="alarm-silence-until">{{ $t('alarmUx.silenceUntil', [formatTime(silenceUntil)]) }}</p>
          <el-dropdown trigger="click">
            <el-button data-test="alarm-more">{{ $t('alarmUx.more') }}</el-button>
            <template #dropdown>
              <el-dropdown-menu>
                <el-dropdown-item v-if="tab === 'live' && canAck" data-test="silence-ann" @click="silenceAnnunciators">{{ $t('alarmsView.silenceAnn') }}</el-dropdown-item>
                <el-dropdown-item data-test="alarm-kbd-help" @click="openShortcutHelp">{{ $t('alarmUx.shortcuts') }}</el-dropdown-item>
              </el-dropdown-menu>
            </template>
          </el-dropdown>
          <el-button v-if="tab === 'live'" data-test="alarm-incidents-open" @click="incidentOpen = true">{{ $t('alarmsView.incidentView') }}</el-button>
          <el-button :icon="Refresh" :loading="loading" data-test="alarms-refresh" @click="reload">{{ $t('alarmsView.refresh') }}</el-button>
        </div>
      </div>
      <p v-if="batchProgress" class="tiny muted alarm-progress" role="status" data-test="batch-progress">{{ batchCancel ? $t('alarmsUx.stopping') : batchProgress }}</p>
      <div v-if="tab !== 'shelved'" class="alarm-list-summary">
        <el-tag v-if="route.query.tagIds || route.query.tagId" closable type="info" data-test="alarm-tag-filter" @close="clearTagFilter">{{ $t('realtimeMonitor.tagFilter', [route.query.tagIds || route.query.tagId]) }}</el-tag>
        <span class="tiny muted" role="status" data-test="alarm-result-count">
          <template v-if="loading">{{ $t('alarmsView.loadingResults') }}</template>
          <template v-else>
            {{ $t('alarmsView.pageCount', [tab === 'live' ? stateLabel : $t('alarmsView.alarmHistory'), alarms.length, (tab === 'live' ? liveTotal : historyTotal) ?? '--']) }}
            <template v-if="tab === 'live'"> · {{ $t('alarmsView.selectionCount', [selectableAlarms.length, selectedAckable.length]) }}</template>
          </template>
        </span>
        <el-button v-if="hasFilters" link type="primary" data-test="alarm-reset-filters" @click="resetFilters">{{ $t('listFilters.clear') }}</el-button>
        <el-button v-if="selectedAckable.length && tab === 'live'" link data-test="alarm-clear-selection" @click="clearSelection">{{ $t('alarmsView.clearSelection') }}</el-button>
        <span class="alarm-kbd-tip tiny muted">{{ $t(tab === 'live' ? 'shortcuts.alarmsTip' : 'shortcuts.historyTip') }}</span>
      </div>
      <div v-if="tab === 'history' && loadedHistoryRange" class="alarm-history-context tiny muted" role="status">
        <span data-test="alarm-history-range">{{ $t('alarmsView.loadedRange', [formatTime(loadedHistoryRange[0]), formatTime(loadedHistoryRange[1])]) }}</span>
        <span v-if="historyRangeDirty && !loading" class="alarm-range-changed" data-test="alarm-range-changed">{{ $t('alarmWorkbench.rangeChanged') }}</span>
      </div>
      <AlarmBatchResult
        v-if="batchOutcome && tab === 'live'"
        :outcome="batchOutcome" :retry-count="retryRows.length"
        :retry-disabled="!retryRows.length || batchRunning || loading"
        @retry="confirmAndAck(retryRows, 'selected')" @close="batchOutcome = null"
      />

      <PageStatusBar :issues="pageIssues" @action="onStatusAction" />

      <div v-if="tab === 'shelved'" class="alarm-table-wrap" role="region" :aria-label="$t('alarmWorkbench.table')" :aria-busy="loading" :data-presence="pagePresence" data-test="alarm-table-region">
      <el-table v-loading="loading" :data="shelves" size="small" height="100%" scrollbar-always-on :scrollbar-tabindex="0">
        <template #empty>
          <PageState v-if="pagePresence === 'loading'" state="loading" compact />
          <PageState v-else-if="pagePresence === 'forbidden'" state="forbidden" compact />
          <PageState v-else-if="pagePresence === 'error'" state="error" :description="loadError" :retry-text="$t('common.retry')" compact @retry="reload()" />
          <PageState v-else state="empty" :description="$t('alarmsView.noShelvedAlarms')" compact />
        </template>
        <el-table-column :label="$t('alarmListReview.source')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ shelfSource(row) }}</template></el-table-column>
        <el-table-column prop="reason" :label="$t('alarmsView.reason')" min-width="200" show-overflow-tooltip />
        <el-table-column prop="user" :label="$t('alarmsView.operator')" width="100" show-overflow-tooltip />
        <el-table-column :label="$t('alarmsView.start')" width="170" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
        <el-table-column :label="$t('alarmUx.shelfLeft')" width="170" show-overflow-tooltip>
          <template #default="{ row }">
            <div data-test="shelf-remaining">{{ shelfRemaining(row) }}</div>
            <div class="tiny muted">{{ formatTime(row.untilTs) }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('alarmsView.actions')" width="100">
          <template #default="{ row }">
            <el-button v-if="canAckAlarm(row)" link type="primary" :disabled="batchRunning" @click="unshelve(row.ruleId)">{{ $t('alarmsView.unshelve') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
      </div>

      <div v-else class="alarm-table-wrap alarm-desktop-table" role="region" :aria-label="$t('alarmWorkbench.table')" :aria-busy="loading" :data-presence="pagePresence" data-test="alarm-table-region">
      <el-table
        v-if="!virtualAlarmMode"
        ref="tableRef"
        v-loading="loading"
        :data="alarms"
        row-key="id"
        size="small"
        height="100%"
        scrollbar-always-on
        :scrollbar-tabindex="0"
        :row-class-name="rowClass"
        @selection-change="onSelectionChange"
      >
        <template #empty>
          <PageState v-if="pagePresence === 'loading'" state="loading" compact />
          <PageState v-else-if="pagePresence === 'forbidden'" state="forbidden" compact />
          <PageState v-else-if="pagePresence === 'error'" state="error" :description="loadError" :retry-text="$t('common.retry')" compact @retry="reload()" />
          <PageState v-else-if="pagePresence === 'disconnected'" state="disconnected" :retry-text="$t('common.retry')" compact @retry="reload()" />
          <PageState v-else-if="pagePresence === 'stale'" state="stale" compact />
          <PageState v-else state="empty" :description="emptyText" compact>
            <el-button v-if="hasFilters" link type="primary" @click="resetFilters">{{ $t('listFilters.clear') }}</el-button>
          </PageState>
        </template>
        <el-table-column v-if="tab === 'live' && canAck" type="selection" width="42" :reserve-selection="true" :selectable="canSelectAlarm" />
        <el-table-column :label="`${$t('alarmsView.status')} / ${$t('alarmsView.level')}`" width="150">
          <template #default="{ row }">
            <div class="state-cell">
              <el-tag :class="{ 'tag-quiet': !alarmStateType(row.state) }" :type="alarmStateType(row.state)" size="small" data-test="alarm-state">{{ alarmStateLabels[row.state ?? 'Normal'] }}</el-tag>
              <el-tag class="alarm-level-tag" :data-level="row.level" :type="levelType(row.level)" size="small" effect="plain">{{ levelLabel(row.level) }}</el-tag>
            </div>
            <div class="flags">
              <el-tooltip v-if="row.firstUp" :content="$t('alarmsView.firstUpHint')" placement="top">
                <el-tag size="small" effect="dark" type="warning" data-test="first-up">{{ $t('alarmsView.firstUp') }}</el-tag>
              </el-tooltip>
              <el-tooltip v-if="row.firstOut" :content="$t('alarmsView.firstOutHint')" placement="top">
                <el-tag size="small" effect="dark" type="danger" data-test="first-out">{{ $t('alarmsView.firstOut') }}</el-tag>
              </el-tooltip>
              <el-tooltip v-if="row.simulated" :content="$t('alarmsView.simulatedHint')" placement="top">
                <el-tag size="small" effect="plain" type="warning" data-test="alarm-simulated">{{ $t('alarmsView.simulated') }}</el-tag>
              </el-tooltip>
              <!-- 暂挂/抑制/抖动合并为一枚标志：三种状态同时出现时不再把行高撑成三行 -->
              <el-tooltip
                v-if="row.shelved || row.suppressed || row.chattering"
                :content="[row.shelved ? $t('alarmsView.shelve') : '', row.suppressed ? (row.suppressReason || $t('alarmsView.conditionalSuppression')) : '', row.chattering ? $t('alarmsView.chattering') : ''].filter(Boolean).join(' · ')"
                placement="top"
              >
                <el-tag class="flag-muted" size="small" effect="plain" type="info">{{ $t('uxImprove.flags') }}</el-tag>
              </el-tooltip>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('alarmsView.alarmText')" min-width="260">
          <template #default="{ row }">
            <el-tag v-if="row.gatewayId" class="tag-quiet gateway-tag" :type="undefined" size="small" effect="plain">{{ $t('alarmsView.gateway', [row.gatewayId]) }}</el-tag>
            <div class="alarm-message" :data-alarm-id="row.id">{{ alarmMessage(row) }}</div>
            <div class="alarm-source" data-test="alarm-source">
              <span v-if="row.category" class="alarm-category" data-test="alarm-category">{{ alarmCategoryLabels[row.category] ?? row.category }}</span>
              <span>{{ $t('alarmListReview.source') }}：{{ alarmSource(row) }}</span>
              <router-link v-if="row.tagId && can(auth.user, 'View')" :to="trendQuery(row)" class="alarm-trend-link" data-test="alarm-trend">{{ $t('overviewStatus.trend') }}</router-link>
              <router-link v-if="can(auth.user, 'View')" :to="{ path: '/handover', query: { alarmId: String(row.id) } }" class="alarm-trend-link" data-test="alarm-handover">{{ $t('alarmsView.handover') }}</router-link>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('alarmsView.value')" width="112" align="right" show-overflow-tooltip><template #default="{ row }">{{ alarmValueText(row) }}</template></el-table-column>
        <el-table-column :label="`${$t('alarmsView.start')} / ${$t('alarmsView.duration')}`" width="165" show-overflow-tooltip>
          <template #default="{ row }">
            <span>{{ formatTime(row.startTs) }}</span>
            <div class="tiny muted">{{ duration(row) }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('alarmsView.endTimeReason')" width="175" class-name="alarm-col-secondary" label-class-name="alarm-col-secondary" show-overflow-tooltip>
          <template #default="{ row }">
            {{ row.endTs ? formatTime(row.endTs) : $t('alarmsView.ongoing') }}
            <div v-if="row.endReason" class="tiny muted" style="white-space: normal">{{ row.endReason }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('alarmsView.confirm')" width="150" class-name="alarm-col-secondary" label-class-name="alarm-col-secondary" show-overflow-tooltip>
          <template #default="{ row }">
            <span v-if="row.ackTs" class="tiny">{{ row.ackUser }}<br />{{ formatTime(row.ackTs) }}</span>
            <span v-else class="muted tiny">{{ $t('alarmsView.unacknowledged') }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('alarmsView.actions')" width="230" fixed="right">
          <template #default="{ row }">
            <div class="alarm-row-actions">
            <el-button v-if="!row.ackTs && canAckAlarm(row)" link type="primary" :disabled="batchRunning" data-test="ack" @click="openAck(row)">{{ $t('alarmsView.confirm') }}</el-button>
            <el-button link type="primary" data-test="alarm-fault-analysis" @click="openFaultAnalysis(row)">{{ $t('alarmsView.faultAnalysis') }}</el-button>
            <el-button v-if="row.tagId && can(auth.user, 'View')" link data-test="alarm-open-screen" @click="openAlarmScreen(row)">{{ $t('alarmUx.openScreen') }}</el-button>
            <el-button link data-test="alarm-row-more" :aria-expanded="rowMenuId === row.id" @click.stop="rowMenuId = rowMenuId === row.id ? null : row.id">{{ $t('alarmUx.rowMore') }}</el-button>
            <div v-if="rowMenuId === row.id" class="alarm-row-menu">
              <el-button v-if="canAckAlarm(row)" link :disabled="batchRunning" data-test="alarm-note" @click="chooseRowAction(() => openNote(row))">{{ $t('alarmsView.notes') }}</el-button>
              <el-button v-if="canAckAlarm(row) && row.ruleId && !row.endTs && !row.shelved" link type="warning" :disabled="batchRunning" data-test="alarm-shelve" @click="chooseRowAction(() => openShelve(row))">{{ $t('alarmsView.shelve') }}</el-button>
              <el-button v-if="canAckAlarm(row) && row.ruleId && row.shelved" link type="warning" :disabled="batchRunning" data-test="alarm-unshelve" @click="chooseRowAction(() => unshelve(row.ruleId))">{{ $t('alarmsView.unshelve') }}</el-button>
              <el-button link data-test="timeline" @click="chooseRowAction(() => openTimeline(row))">{{ $t('alarmsView.records') }}</el-button>
            </div>
            </div>
          </template>
        </el-table-column>
      </el-table>
      <div
        v-else
        ref="alarmVirtualRef"
        class="alarm-virtual"
        role="grid"
        :aria-rowcount="alarms.length"
        data-test="alarm-virtual-table"
        @scroll.passive="onAlarmVirtualScroll"
      >
        <div class="alarm-virtual-header" role="row">
          <span class="av-check" role="columnheader" />
          <span role="columnheader">{{ $t('alarmsView.status') }} / {{ $t('alarmsView.level') }}</span>
          <span role="columnheader">{{ $t('alarmsView.alarmText') }}</span>
          <span role="columnheader">{{ $t('alarmsView.value') }}</span>
          <span role="columnheader">{{ $t('alarmsView.start') }} / {{ $t('alarmsView.duration') }}</span>
          <span role="columnheader">{{ $t('alarmsView.actions') }}</span>
        </div>
        <div class="alarm-virtual-canvas" role="rowgroup" :style="{ height: `${alarmWindow.totalHeight}px` }">
          <div
            v-for="(row, index) in visibleAlarms"
            :key="row.id"
            class="alarm-virtual-row"
            :class="rowClass({ row, rowIndex: alarmWindow.start + index })"
            role="row"
            data-test="alarm-virtual-row"
            :style="{ transform: `translateY(${alarmWindow.offset + index * ALARM_ROW_HEIGHT}px)`, height: `${ALARM_ROW_HEIGHT}px` }"
          >
            <span class="av-check" role="gridcell">
              <el-checkbox v-if="tab === 'live' && canAck" :model-value="selectedAckable.some(item => item.id === row.id)" :disabled="!canSelectAlarm(row)" @change="toggleVirtualAlarmSelect(row, $event)" />
            </span>
            <span class="av-tags" role="gridcell">
              <el-tag :class="{ 'tag-quiet': !alarmStateType(row.state) }" :type="alarmStateType(row.state)" size="small" data-test="alarm-state">{{ alarmStateLabels[row.state ?? 'Normal'] }}</el-tag>
              <el-tag class="alarm-level-tag" :data-level="row.level" :type="levelType(row.level)" size="small" effect="plain">{{ levelLabel(row.level) }}</el-tag>
              <el-tag v-if="row.simulated" size="small" effect="plain" type="warning" data-test="alarm-simulated">{{ $t('alarmsView.simulated') }}</el-tag>
              <el-tag v-if="row.firstOut" size="small" effect="dark" type="danger" data-test="first-out">{{ $t('alarmsView.firstOut') }}</el-tag>
              <el-tag v-if="row.firstUp" size="small" effect="dark" type="warning" data-test="first-up">{{ $t('alarmsView.firstUp') }}</el-tag>
              <el-tag v-if="row.shelved || row.suppressed || row.chattering" class="flag-muted" size="small" effect="plain" type="info">{{ $t('uxImprove.flags') }}</el-tag>
            </span>
            <span class="av-main" role="gridcell">
              <span class="alarm-message" :data-alarm-id="row.id">{{ alarmMessage(row) }}</span>
              <span class="tiny muted av-ellipsis">{{ alarmSource(row) }}</span>
            </span>
            <span class="mono" role="gridcell">{{ alarmValueText(row) }}</span>
            <span role="gridcell">
              <span>{{ formatTime(row.startTs) }}</span>
              <span class="tiny muted"> · {{ duration(row) }}</span>
            </span>
            <span class="alarm-row-actions" role="gridcell">
              <el-button v-if="!row.ackTs && canAckAlarm(row)" link type="primary" :disabled="batchRunning" data-test="ack" @click="openAck(row)">{{ $t('alarmsView.confirm') }}</el-button>
              <el-button link type="primary" data-test="alarm-fault-analysis" @click="openFaultAnalysis(row)">{{ $t('alarmsView.faultAnalysis') }}</el-button>
              <el-button link data-test="timeline" @click="chooseRowAction(() => openTimeline(row))">{{ $t('alarmsView.records') }}</el-button>
            </span>
          </div>
        </div>
      </div>
      </div>
      <!-- 手机/平板用卡片替代 7 列表格：横滑表格在现场基本不可读 -->
      <div v-if="tab !== 'shelved'" class="alarm-mobile-list" data-test="alarm-mobile-cards">
        <article
          v-for="row in alarms"
          :key="row.id"
          class="alarm-card"
          :class="{ 'is-critical': row.level === 'Critical' && !row.endTs && !row.shelved }"
          :data-test="'alarm-card-' + row.id"
        >
          <div class="alarm-card-head">
            <el-tag class="alarm-level-tag" :data-level="row.level" :type="levelType(row.level)" size="small">{{ levelLabel(row.level) }}</el-tag>
            <el-tag :class="{ 'tag-quiet': !alarmStateType(row.state) }" :type="alarmStateType(row.state)" size="small" effect="plain">{{ alarmStateLabels[row.state ?? 'Normal'] }}</el-tag>
            <el-tag v-if="row.shelved" size="small" effect="plain" type="info">{{ $t('alarmsView.shelve') }}</el-tag>
            <el-tag v-if="row.suppressed" size="small" effect="plain" type="info">{{ $t('alarmsView.suppress') }}</el-tag>
            <el-tag v-if="row.simulated" size="small" effect="plain" type="warning">{{ $t('alarmsView.simulated') }}</el-tag>
            <span class="alarm-card-duration tiny muted">{{ duration(row) }}</span>
          </div>
          <p class="alarm-card-message">{{ alarmMessage(row) }}</p>
          <div class="alarm-card-meta tiny">
            <span>{{ $t('alarmListReview.source') }}：{{ alarmSource(row) }}</span>
            <span>{{ $t('alarmsView.value') }}：{{ alarmValueText(row) }}</span>
            <span>{{ formatTime(row.startTs) }}</span>
          </div>
          <div class="alarm-card-meta tiny">
            <span v-if="row.ackTs">{{ row.ackUser }} · {{ formatTime(row.ackTs) }}</span>
            <span v-else class="alarm-card-unack">{{ $t('alarmsView.unacknowledged') }}</span>
            <router-link v-if="row.tagId && can(auth.user, 'View')" :to="trendQuery(row)" class="alarm-trend-link">{{ $t('overviewStatus.trend') }}</router-link>
            <router-link v-if="can(auth.user, 'View')" :to="{ path: '/handover', query: { alarmId: String(row.id) } }" class="alarm-trend-link" data-test="alarm-handover">{{ $t('alarmsView.handover') }}</router-link>
          </div>
          <div class="alarm-card-actions">
            <el-button v-if="!row.ackTs && canAckAlarm(row)" size="small" type="primary" :disabled="batchRunning" :data-test="`alarm-card-ack-${row.id}`" @click="openAck(row)">{{ $t('alarmsView.confirm') }}</el-button>
            <el-button size="small" type="primary" plain data-test="alarm-card-fault-analysis" @click="openFaultAnalysis(row)">{{ $t('alarmsView.faultAnalysis') }}</el-button>
            <el-button v-if="row.tagId && can(auth.user, 'View')" size="small" data-test="alarm-open-screen" @click="openAlarmScreen(row)">{{ $t('alarmUx.openScreen') }}</el-button>
            <el-dropdown trigger="click">
              <el-button size="small" data-test="alarm-card-more">{{ $t('alarmUx.rowMore') }}</el-button>
              <template #dropdown>
                <el-dropdown-menu>
                  <el-dropdown-item data-test="alarm-card-menu-fault-analysis" @click="openFaultAnalysis(row)">{{ $t('alarmsView.faultAnalysis') }}</el-dropdown-item>
                  <el-dropdown-item v-if="canAckAlarm(row)" :disabled="batchRunning" @click="openNote(row)">{{ $t('alarmsView.notes') }}</el-dropdown-item>
                  <el-dropdown-item v-if="canAckAlarm(row) && row.ruleId && !row.endTs && !row.shelved" :disabled="batchRunning" @click="openShelve(row)">{{ $t('alarmsView.shelve') }}</el-dropdown-item>
                  <el-dropdown-item @click="openTimeline(row)">{{ $t('alarmsView.records') }}</el-dropdown-item>
                </el-dropdown-menu>
              </template>
            </el-dropdown>
          </div>
        </article>
        <p v-if="!alarms.length" class="muted tiny">{{ emptyText }}</p>
      </div>
      <div class="alarm-footer">
        <span v-if="tab === 'shelved' ? shelves.length : alarms.length" class="alarm-scroll-hint tiny muted">{{ $t('alarmWorkbench.scrollHint') }}</span>
        <div v-if="tab === 'live'" class="alarm-pager">
          <el-pagination
            :current-page="livePage"
            :page-size="livePageSize"
            :total="liveTotal ?? 0"
            :disabled="loading || batchRunning"
            :pager-count="5"
            layout="total, slot, prev, pager, next"
            hide-on-single-page
            data-test="alarm-live-pagination"
            @current-change="onLivePageChange"
          >
            <el-select :model-value="livePageSize" :disabled="loading || batchRunning" :aria-label="$t('alarmWorkbench.pageSize')" class="alarm-page-size" data-test="alarm-live-page-size" @change="onLiveSizeChange">
              <el-option v-for="size in [50, 100, 200, 500]" :key="size" :value="size" :label="$t('alarmWorkbench.pageSizeOption', [size])" />
            </el-select>
          </el-pagination>
        </div>
        <div v-if="tab === 'history'" class="alarm-pager">
        <el-pagination
          :current-page="historyPage"
          :page-size="historyPageSize"
          :total="historyTotal"
          :disabled="loading"
          :pager-count="5"
          layout="total, slot, prev, pager, next, jumper"
          data-test="alarm-history-pagination"
          @current-change="onHistoryPageChange"
        >
          <el-select :model-value="historyPageSize" :disabled="loading" :aria-label="$t('alarmWorkbench.pageSize')" class="alarm-page-size" data-test="alarm-page-size" @change="onHistorySizeChange">
            <el-option v-for="size in [50, 100, 200, 500]" :key="size" :value="size" :label="$t('alarmWorkbench.pageSizeOption', [size])" />
          </el-select>
        </el-pagination>
        </div>
      </div>
    </div>

    <AlarmAckDialog
      v-model:visible="ackDialog.visible" v-model:note="ackDialog.note" :mode="ackDialog.mode" :alarm="ackDialog.alarm"
      :source="ackDialog.alarm ? alarmSource(ackDialog.alarm) : undefined"
      :value-text="ackDialog.alarm ? alarmValueText(ackDialog.alarm) : undefined"
      :saving="ackDialog.saving" :error="ackError" :notice="pendingNotice" allow-next @submit="submitAck"
    />

    <el-dialog v-model="shelveDialog.visible" :title="$t('alarmsView.shelveAlarm')" width="460px" :close-on-click-modal="!shelveDialog.saving" :close-on-press-escape="!shelveDialog.saving" :show-close="!shelveDialog.saving">
      <el-form :disabled="shelveDialog.saving" label-width="80px" @submit.prevent>
        <el-form-item :label="$t('alarmsView.alarms')">{{ shelveDialog.alarm ? alarmMessage(shelveDialog.alarm) : '' }}</el-form-item>
        <el-form-item :label="$t('alarmsView.duration2')" for="alarm-shelve-duration">
          <el-select id="alarm-shelve-duration" v-model="shelveDialog.minutes" style="width: 160px">
            <el-option v-for="m in [15, 30, 60, 120, 240, 480]" :key="m" :label="m >= 60 ? $t('alarmsView.h', [m / 60]) : $t('alarmsView.min', [m])" :value="m" />
          </el-select>
          <span class="tiny muted" style="margin-left: 8px">{{ $t('alarmsView.shelveHint') }}</span>
        </el-form-item>
        <el-form-item :label="$t('alarmsView.reason')" required :error="shelveError">
          <el-input v-model="shelveDialog.reason" type="textarea" :rows="2" maxlength="500" :aria-label="$t('alarmsView.requiredEGInstrumentCalibration')" :placeholder="$t('alarmsView.requiredEGInstrumentCalibration')" data-test="shelve-reason" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button :disabled="shelveDialog.saving" @click="shelveDialog.visible = false">{{ $t('alarmsView.cancel') }}</el-button>
        <el-button type="warning" :disabled="!shelveDialog.reason.trim()" :loading="shelveDialog.saving" data-test="shelve-submit" @click="submitShelve">{{ $t('alarmsView.shelve') }}</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="timelineVisible" :title="$t('alarmsView.alarmHandlingRecords')" size="min(440px, 100%)" data-test="alarm-timeline">
      <div v-if="timelineAlarm" class="alarm-dialog-context">
        <el-tag class="alarm-level-tag" :data-level="timelineAlarm.level" :type="levelType(timelineAlarm.level)" size="small">{{ levelLabel(timelineAlarm.level) }}</el-tag>
        <strong>{{ timelineAlarm ? alarmMessage(timelineAlarm) : '' }}</strong>
        <span class="tiny muted">{{ $t('alarmListReview.source') }}：{{ alarmSource(timelineAlarm) }}</span>
      </div>
      <div v-if="timeline?.guidance?.cause || timeline?.guidance?.action || timeline?.guidance?.causeEn || timeline?.guidance?.actionEn" class="alarm-dialog-context" data-test="alarm-guidance">
        <div v-if="timeline?.guidance?.cause || timeline?.guidance?.causeEn"><span class="muted">{{ $t('alarmsView.cause') }}：</span>{{ localizedText(timeline?.guidance?.cause, timeline?.guidance?.causeEn) }}</div>
        <div v-if="timeline?.guidance?.action || timeline?.guidance?.actionEn"><span class="muted">{{ $t('alarmsView.action') }}：</span>{{ localizedText(timeline?.guidance?.action, timeline?.guidance?.actionEn) }}</div>
      </div>
      <div v-if="timelineLoading" v-loading="true" style="min-height: 100px" data-test="alarm-timeline-loading" />
      <el-alert v-if="timelineError" :title="timelineError" type="error" :closable="false" show-icon data-test="alarm-timeline-error">
        <el-button link type="primary" :loading="timelineLoading" data-test="alarm-timeline-retry" @click="retryTimeline">{{ $t('common.retry') }}</el-button>
      </el-alert>
      <template v-if="timeline">
        <div class="tiny" style="margin-bottom: 12px">
          <el-tag :class="{ 'tag-quiet': !alarmStateType(timeline.alarm.state) }" :type="alarmStateType(timeline.alarm.state)" size="small">{{ alarmStateLabels[timeline.alarm.state ?? 'Normal'] }}</el-tag>
        </div>
        <el-timeline>
          <el-timeline-item :timestamp="formatTime(timeline.alarm.startTs)" type="danger">{{ $t('alarmsView.alarmRaisedValue', [alarmValueText(timeline.alarm)]) }}</el-timeline-item>
          <el-timeline-item v-for="item in timeline.activities" :key="item.id" :timestamp="formatTime(item.ts)" data-test="timeline-item">
            <b>{{ alarmActionLabels[item.action] ?? item.action }}</b>
            <span v-if="item.user" class="muted"> · {{ item.user }}</span>
            <div v-if="item.note" class="tiny">{{ item.note }}</div>
          </el-timeline-item>
        </el-timeline>
        <div v-if="timeline.notifications.length" class="tiny muted">{{ $t('alarmsView.sentTimesFailed', [timeline.notifications.length, timeline.notifications.filter((x) => !x.success).length]) }}</div>
      </template>
    </el-drawer>
    <el-dialog v-model="screenPicker" :title="$t('alarmUx.pickScreen')" width="420px" data-test="alarm-screen-picker">
      <el-radio-group v-model="pickedScreenId" class="alarm-screen-picker">
        <el-radio v-for="screen in screenMatches" :key="screen.id" :value="screen.id" :data-test="`alarm-screen-${screen.id}`">{{ screen.name }}</el-radio>
      </el-radio-group>
      <template #footer>
        <el-button @click="screenPicker = false">{{ $t('alarmsView.cancel') }}</el-button>
        <el-button type="primary" data-test="alarm-screen-open" :disabled="pickedScreenId == null" @click="pickedScreenId != null && goScreen(pickedScreenId)">{{ $t('alarmUx.openScreen') }}</el-button>
      </template>
    </el-dialog>
    <AlarmIncidentDrawer v-model="incidentOpen" />
  </div>
</template>

<script setup lang="ts">
import { computed, watch } from 'vue'
import { useRouter } from 'vue-router'
import { Refresh, Search } from '@element-plus/icons-vue'
import AlarmFloodBanner from '../components/AlarmFloodBanner.vue'
import PageState from '../components/PageState.vue'
import PageStatusBar from '../components/PageStatusBar.vue'
import AlarmAckDialog from '../components/AlarmAckDialog.vue'
import AlarmBatchResult from '../components/AlarmBatchResult.vue'
import AlarmIncidentDrawer from '../components/AlarmIncidentDrawer.vue'
import { useAlarmsView } from '../composables/useAlarmsView'
import { useVirtualRows } from '../composables/useVirtualRows'
import type { AlarmEvent } from '../types'
const { auth, canAck, alarmSource, trendQuery, alarmValueText, canAckAlarm, tab, alarms, selected, livePageSize, livePage, liveTotal, historyPage, historyPageSize, historyTotal, shelves, summary, loading, loadError, ackError, keyword, stateFilter, simulatedFilter, liveSort, route, clearTagFilter, pageIssues, pagePresence, onStatusAction, historyRange, ackDialog, shelveDialog, timeline, timelineAlarm, timelineVisible, timelineLoading, timelineError, shelveError, batchRunning, batchProgress, tableRef, keywordInputRef, levelOptions, levelFilter, categoryFilter, rangePreset, loadedHistoryRange, historyRangeDirty, batchOutcome, batchCancel, stateLabel, hasFilters, emptyText, canSelectAlarm, selectableAlarms, visibleAckable, filtersOpen, rowMenuId, pendingNotice, silenceUntil, screenPicker, screenMatches, pickedScreenId, selectedAckable, retryRows, clearSelection, resetFilters, onSelectionChange, batchAck, confirmAndAck, applyRangePreset, rowClass, chooseRowAction, shelfSource, shelfRemaining, openAlarmScreen, goScreen, locateFirstOut, duration, applyPendingPush, searchHistory, onLivePageChange, onLiveSizeChange, onHistoryPageChange, onHistorySizeChange, onTabChange, ackVisible, silenceAnnunciators, reload, ackPaused, ackResuming, resumePausedAck, dismissAckPaused, openAck, openNote, submitAck, openShelve, submitShelve, unshelve, openTimeline, retryTimeline, ref, alarmActionLabels, alarmCategoryLabels, alarmMessage, alarmStateLabels, alarmStateType, formatTime, levelLabel, levelType, localizedText, can, openShortcutHelp } = useAlarmsView()
// 窄屏筛选展开状态只影响显示，不进入地址栏；选完状态后自动收起
const statesExpanded = ref(false)
const incidentOpen = ref(false)
// 多标签监视的画面测点未就绪时只能退回“全部未确认报警”；在报警页保留明确说明，关闭后清掉查询标记。
const router = useRouter()
const workspaceFallback = computed(() => route.query.workspaceFallback === '1')
function clearWorkspaceFallback(): void {
  const query = { ...route.query }
  delete query.workspaceFallback
  void router.replace({ query })
}
// 从报警直达统一故障分析工作台：带 alarmId（必要时带 deviceId），工作台自动选中并展开分析。
function openFaultAnalysis(row: { id: number; deviceId?: number | null }): void {
  const query: Record<string, string> = { alarmId: String(row.id) }
  if (row.deviceId != null) query.deviceId = String(row.deviceId)
  void router.push({ path: '/fault-analysis', query })
}

// 大页报警表（每页 500 行）改用视口渲染：DOM 行数固定在几十行，页面切换/滚动不随页大小线性变重。
const ALARM_VIRTUAL_THRESHOLD = 200
const ALARM_ROW_HEIGHT = 72
const virtualAlarmMode = computed(() => tab.value !== 'shelved' && alarms.value.length > ALARM_VIRTUAL_THRESHOLD)
const { containerRef: alarmVirtualRef, window: alarmWindow, onScroll: trackAlarmVirtualScroll, reset: resetAlarmVirtual } =
  useVirtualRows(() => alarms.value.length, { rowHeight: ALARM_ROW_HEIGHT, overscan: 6, fallbackViewportHeight: 640 })
const visibleAlarms = computed(() => alarms.value.slice(alarmWindow.value.start, alarmWindow.value.end))
function onAlarmVirtualScroll(): void { trackAlarmVirtualScroll() }
watch([() => alarms.value, tab, livePage, historyPage], () => resetAlarmVirtual())
function toggleVirtualAlarmSelect(row: AlarmEvent, value: unknown): void {
  const next = new Set(selected.value.map(item => item.id))
  if (Boolean(value)) next.add(row.id)
  else next.delete(row.id)
  onSelectionChange(alarms.value.filter(item => next.has(item.id)))
}
</script>

<style scoped>
.alarm-panel {
  min-width: 0;
}

.alarm-panel :deep(.el-tabs__header) {
  flex: none;
  margin-bottom: var(--scada-space-3);
}

.alarm-state-filters {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  flex: none;
  gap: 6px;
  margin-bottom: var(--scada-space-3);
}
.alarm-state-filters .el-button { margin-left: 0; }
.alarm-state-filter {
  min-height: 30px;
  padding: 5px 10px;
  border-color: var(--scada-border);
  color: var(--scada-text-secondary);
  background: var(--scada-panel-muted);
}
.alarm-state-filter.is-current {
  color: var(--scada-primary);
  background: var(--scada-primary-soft);
  border-color: var(--scada-primary);
  box-shadow: inset 0 -2px 0 var(--scada-primary);
  font-weight: 600;
}
.alarm-state-filter:focus-visible { outline: 2px solid var(--scada-primary); outline-offset: 2px; }
.alarm-state-more { display: none; }
@media (max-width: 1100px) {
  .alarm-state-optional { display: none; }
  .alarm-state-optional.is-open { display: inline-flex; }
  .alarm-state-more { display: inline-flex; }
}
.alarm-filter-count {
  display: inline-block;
  min-width: 20px;
  margin-left: 6px;
  padding: 0 6px;
  border-radius: 999px;
  background: var(--scada-panel-muted);
  font-variant-numeric: tabular-nums;
  font-weight: 600;
  line-height: 18px;
  text-align: center;
  color: var(--scada-text-secondary);
}
.alarm-filter-count.has-unack { color: var(--scada-danger); }
.alarm-filter-count.has-returned { color: var(--scada-warning); }
.alarm-rule-count { margin-left: auto; white-space: nowrap; }
.alarm-toolbar {
  flex: none;
  align-items: flex-start;
  gap: 12px;
  margin-bottom: var(--scada-space-2);
}
.alarm-query, .alarm-actions {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}
.alarm-query { flex: 1; min-width: 0; }
.alarm-query .el-button, .alarm-actions .el-button { margin-left: 0; }
.alarm-actions { margin-left: auto; }
.alarm-level-filter { width: 112px; }
.alarm-simulated-filter { width: 132px; }
.alarm-category-filter { width: 120px; }
.alarm-keyword { width: 200px; }
.alarm-sort { width: 150px; }
.alarm-range-preset { width: 130px; }
.alarm-query :deep(.alarm-history-range) { flex: 0 1 390px; width: 390px; min-width: 240px; max-width: 100%; }

.alarm-table-wrap {
  flex: 1;
  min-height: 160px;
  min-width: 0;
}
.alarm-virtual {
  height: 100%;
  overflow: auto;
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius-sm);
  background: var(--scada-panel);
  font-size: 12px;
}
.alarm-virtual-header,
.alarm-virtual-row {
  display: grid;
  grid-template-columns: 42px 160px minmax(240px, 1.6fr) 110px 170px 220px;
  align-items: center;
  column-gap: 8px;
  padding: 0 8px;
}
.alarm-virtual-header {
  position: sticky;
  top: 0;
  z-index: 1;
  height: 32px;
  background: var(--scada-panel-muted);
  color: var(--scada-text-secondary);
  font-weight: 600;
  border-bottom: 1px solid var(--scada-border);
}
.alarm-virtual-canvas { position: relative; }
.alarm-virtual-row {
  position: absolute;
  left: 0;
  right: 0;
  top: 0;
  border-bottom: 1px solid var(--scada-border);
  background: var(--scada-panel);
}
.alarm-virtual-row:hover { background: var(--scada-panel-hover); }
.alarm-virtual-row > span { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.alarm-virtual-row .av-tags { display: flex; align-items: center; gap: 4px; flex-wrap: wrap; overflow: hidden; }
.alarm-virtual-row .av-main { display: flex; flex-direction: column; gap: 2px; overflow: hidden; }
.alarm-virtual-row .av-check { display: flex; justify-content: center; }
.alarm-virtual-row .alarm-row-actions { display: flex; align-items: center; gap: 2px; overflow: visible; }
.alarm-list-summary { display: flex; align-items: center; flex-wrap: wrap; flex: none; gap: 8px 12px; margin: 0 0 10px; }
/* 快捷键提示靠右：只在桌面显示，移动端没有键盘流程 */
.alarm-kbd-tip { margin-left: auto; white-space: nowrap; }
.alarm-kbd-help { padding: 5px 9px; }
.alarm-kbd-help kbd { font-family: var(--scada-font-mono, ui-monospace, monospace); font-size: 13px; }
@media (max-width: 768px) { .alarm-kbd-tip, .alarm-kbd-help { display: none; } }
.alarm-footer { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; flex: none; gap: 8px 16px; margin-top: 8px; }
.alarm-pager { display: flex; justify-content: flex-end; max-width: 100%; margin-left: auto; }
.alarm-pager :deep(.el-pagination) { flex-wrap: wrap; justify-content: flex-end; row-gap: 8px; }
.alarm-page-size { width: 128px; margin-left: 8px; margin-right: 16px; }
.alarm-history-context { display: flex; flex-direction: column; flex: none; gap: 4px; margin: 0 0 10px; }
.alarm-range-changed { color: var(--scada-warning); }
.alarm-progress { flex: none; margin: 0 0 8px; overflow-wrap: anywhere; }
.ack-paused-body { margin: 0 0 6px; }
.ack-paused-actions { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.alarm-state-hint { margin: -4px 0 10px; color: var(--scada-text-secondary); }
.alarm-dialog-context { display: flex; align-items: flex-start; flex-wrap: wrap; gap: 8px; margin-bottom: 16px; overflow-wrap: anywhere; }
.alarm-dialog-context > strong { flex: 1; min-width: 0; color: var(--scada-text); }
.alarm-dialog-context > .muted { flex-basis: 100%; }
.alarm-filter-panel { display: flex; flex-wrap: wrap; gap: 8px; }
.alarm-pending { flex: none; margin-bottom: var(--scada-space-3); }
.alarm-silence-until { margin: 0; align-self: center; }
.alarm-screen-picker { display: flex; flex-direction: column; align-items: flex-start; gap: 8px; }
.alarm-row-actions { display: flex; align-items: center; flex-wrap: wrap; gap: 2px 10px; }
.alarm-row-menu { display: flex; flex-direction: column; align-items: flex-start; }
.alarm-row-actions .el-button { min-height: 28px; padding: 2px 0; margin-left: 0; }
.alarm-panel :deep(.alarm-row-critical .alarm-message) { font-weight: 600; }
/* 等级只留左侧 3px 色条：整行铺色会把整张表染成红黄蓝，反而看不出哪条最急。 */
.alarm-panel :deep(.alarm-row-critical td:first-child) { box-shadow: inset 3px 0 0 var(--scada-alarm-critical); }
.alarm-panel :deep(.alarm-row-warning td:first-child) { box-shadow: inset 3px 0 0 var(--scada-alarm-warning); }
.alarm-panel :deep(.alarm-row-info td:first-child) { box-shadow: inset 3px 0 0 var(--scada-alarm-info); }
.alarm-panel :deep(.el-table .el-table__cell) { padding: 5px 0; }
/* 键盘聚焦：左侧色条 + 底色。表格行会裁掉 outline，所以不用 outline 表达聚焦 */
.alarm-panel :deep(.alarm-row-focused) { --el-table-tr-bg-color: var(--scada-primary-soft); }
.alarm-panel :deep(.alarm-row-focused td:first-child) { box-shadow: inset 3px 0 0 var(--scada-primary); }
.alarm-panel :deep(.el-table:not(.is-scrolling-none) .el-table__cell.el-table-fixed-column--right.is-first-column::before) {
  width: 12px;
  background: linear-gradient(90deg, transparent, color-mix(in srgb, var(--scada-text) 14%, transparent));
}
.alarm-sr-only { position: absolute; width: 1px; height: 1px; padding: 0; overflow: hidden; clip-path: inset(50%); white-space: nowrap; border: 0; }

.state-cell {
  display: flex;
  align-items: center;
  gap: 4px;
  flex-wrap: wrap;
}

.gateway-tag {
  margin-right: 6px;
}
.alarm-message { overflow-wrap: anywhere; }
.alarm-source { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 12px; margin-top: 4px; font-size: var(--scada-fs-caption); color: var(--scada-text-secondary); }
.alarm-source > span { overflow-wrap: anywhere; }
.alarm-category { padding: 0 6px; border-radius: 4px; background: var(--scada-panel-muted); color: var(--scada-text-secondary); font-size: 11px; line-height: 18px; }
.alarm-trend-link { color: var(--scada-primary); white-space: nowrap; }
.alarm-trend-link:focus-visible { outline: 2px solid var(--scada-primary); outline-offset: 2px; }
/* 触控设备：文字链接只有一行高（26×23），手指点不中；撑开点击区，视觉尺寸不变 */
@media (any-pointer: coarse) {
  .alarm-trend-link { display: inline-flex; align-items: center; min-height: 32px; padding: 0 8px; margin: 0 -8px; }
}

.flags {
  display: flex;
  gap: 2px;
  margin-top: 2px;
}
.flags :deep(.el-tag) { height: 17px; padding: 0 5px; font-size: 11px; line-height: 15px; }
.flags :deep(.el-tag.flag-muted) {
  --el-tag-bg-color: transparent;
  --el-tag-border-color: transparent;
  --el-tag-text-color: var(--scada-text-muted);
  padding: 0 2px;
}

.alarm-mobile-list { display: none; }
.alarm-card {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 12px 0;
  border-bottom: 1px solid var(--scada-border);
}
.alarm-card:last-child { border-bottom: 0; }
.alarm-card.is-critical { padding-left: 10px; border-left: 3px solid var(--scada-danger); }
.alarm-card-head { display: flex; align-items: center; flex-wrap: wrap; gap: 6px; }
.alarm-card-duration { margin-left: auto; font-variant-numeric: tabular-nums; }
.alarm-card-message { margin: 0; font-size: 14px; font-weight: 600; line-height: 1.45; color: var(--scada-text); overflow-wrap: anywhere; }
.alarm-card-meta { display: flex; flex-wrap: wrap; gap: 4px 12px; color: var(--scada-text-secondary); overflow-wrap: anywhere; }
.alarm-card-unack { color: var(--scada-danger); font-weight: 600; }
.alarm-card-actions { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 4px; }
.alarm-card-actions .el-button { margin-left: 0; }

/* 769–1200px 的窄桌面/平板横屏：表格列太多会被压到不可读，先隐藏结束时间与确认人；再窄于 960px 切换为卡片列表。 */
@media (max-width: 1200px) {
  .alarm-panel :deep(.alarm-col-secondary) { display: none; }
}
@media (max-width: 960px), (max-height: 700px) {
  .alarm-page { height: auto; min-height: 100%; }
  .alarm-panel { flex: none; }
  .alarm-table-wrap { flex: none; height: clamp(280px, 50vh, 520px); }
}
@media (max-width: 960px) {
  .alarm-desktop-table { display: none; }
  .alarm-mobile-list { display: flex; flex-direction: column; flex: none; }
  .alarm-scroll-hint { display: none; }
  .alarm-query { flex-basis: 100%; }
  .alarm-keyword { flex: 1; min-width: 140px; }
  .alarm-actions { justify-content: flex-end; width: 100%; }
  .alarm-rule-count { margin-left: 0; }
  .alarm-scroll-hint { width: 100%; }
  :global(.alarm-date-popper .el-date-range-picker) { width: calc(100vw - 24px); max-height: calc(100vh - 24px); overflow: auto; }
  :global(.alarm-date-popper .el-picker-panel__body) { min-width: 0; }
  :global(.alarm-date-popper .el-date-range-picker__content) { width: 100%; padding: 12px; }
  :global(.alarm-date-popper .el-date-range-picker__content.is-left) { border-right: 0; border-bottom: 1px solid var(--scada-border); }
  :global(.alarm-date-popper .el-date-range-picker__time-header) { display: flex; flex-direction: column; gap: 8px; }
  :global(.alarm-date-popper .el-date-range-picker__editors-wrap) { width: 100%; }
  :global(.alarm-date-popper .el-date-range-picker__time-header > .el-icon) { display: none; }
  :global(.alarm-date-popper .el-picker-panel__footer) { position: sticky; bottom: 0; background: var(--scada-panel); }
}
</style>
