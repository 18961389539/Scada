<template>
  <div class="page commissioning" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <div>
          <h2 class="page-title">{{ $t('commissioning.title') }}</h2>
          <span class="hint">{{ $t('commissioning.intro') }}</span>
        </div>
        <span class="spacer" />
        <el-tag type="success" effect="plain" data-test="commissioning-readonly">{{ $t('commissioning.readOnlyBadge') }}</el-tag>
        <el-select
          v-model="sessionId"
          :placeholder="$t('commissioning.sessionPlaceholder')"
          filterable
          class="session-select"
          data-test="commissioning-session-select"
          @change="onSessionChange"
        >
          <el-option v-for="s in sessions" :key="s.id" :label="s.name" :value="s.id ?? ''">
            <span>{{ s.name }}</span>
            <span class="option-meta">{{ sessionStatusText(s.status) }} · {{ ts(s.updatedTs) }}</span>
          </el-option>
        </el-select>
        <el-button :icon="Refresh" :disabled="!sessionId" data-test="commissioning-refresh" @click="refreshAll">{{ $t('commissioning.refresh') }}</el-button>
        <el-button v-if="canConfigure" type="primary" :icon="Plus" data-test="commissioning-new-session" @click="openCreate">{{ $t('commissioning.newSession') }}</el-button>
      </div>

      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="mt8" />
      <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon class="mt8" data-test="commissioning-error" />

      <el-empty v-if="!sessionId && !loading" :description="$t('commissioning.noSessions')">
        <p class="muted">{{ $t('commissioning.noSessionsHint') }}</p>
        <el-button v-if="canConfigure" type="primary" @click="openCreate">{{ $t('commissioning.newSession') }}</el-button>
      </el-empty>

      <template v-else-if="detail && summary">
        <div class="session-bar">
          <div class="session-head">
            <el-tag :type="sessionStatusTag(summary.status)" effect="dark" data-test="commissioning-session-status">{{ sessionStatusText(summary.status) }}</el-tag>
            <strong class="session-name">{{ summary.name }}</strong>
            <span class="muted tiny">{{ sessionMeta }}</span>
            <span v-if="summary.status === 'monitoring'" class="live-hint">{{ $t('commissioning.liveHint') }}</span>
          </div>
          <div v-if="canConfigure" class="session-actions">
            <el-button v-if="summary.status !== 'monitoring'" type="success" :icon="VideoPlay" :loading="busy" data-test="commissioning-start" @click="startMonitor">{{ $t('commissioning.actions.startMonitor') }}</el-button>
            <el-button v-else type="warning" :icon="VideoPause" :loading="busy" data-test="commissioning-stop" @click="stopMonitor">{{ $t('commissioning.actions.stopMonitor') }}</el-button>
            <el-button :icon="Refresh" :loading="busy" data-test="commissioning-evaluate" @click="evaluateNow">{{ $t('commissioning.actions.evaluateNow') }}</el-button>
            <el-button type="primary" :icon="Document" :loading="busy" data-test="commissioning-generate-report" @click="generateReport">{{ $t('commissioning.actions.generateReport') }}</el-button>
          </div>
        </div>

        <el-tabs v-model="tab" @tab-change="onTabChange">
          <el-tab-pane :label="$t('commissioning.tabs.overview')" name="overview">
            <div class="stat-grid">
              <div class="stat-card" data-test="commissioning-stat-tasks">
                <div class="stat-title">{{ $t('commissioning.overview.tasks') }}</div>
                <div class="stat-value">{{ n(summary.tasksTotal) }}</div>
                <div class="stat-sub">{{ $t('commissioning.overview.tasksBreakdown', [n(summary.tasksPassed), n(summary.tasksFailed), n(summary.tasksWarning), n(summary.tasksUnverified)]) }}</div>
              </div>
              <div class="stat-card" data-test="commissioning-stat-points">
                <div class="stat-title">{{ $t('commissioning.overview.points') }}</div>
                <div class="stat-value">{{ n(summary.pointsTotal) }}</div>
                <div class="stat-sub">{{ $t('commissioning.overview.pointsBreakdown', [n(summary.pointsVerified), n(summary.pointsUnverified), n(summary.pointsManuallyConfirmed), n(summary.pointsUnmapped)]) }}</div>
              </div>
              <div class="stat-card" data-test="commissioning-stat-issues">
                <div class="stat-title">{{ $t('commissioning.overview.issues') }}</div>
                <div class="stat-value">{{ n(summary.issuesTotal) }}</div>
                <div class="stat-sub">{{ $t('commissioning.overview.issuesBreakdown', [n(summary.issuesOpen), n(summary.issuesRectified), n(summary.issuesVerified), n(summary.issuesReopened), n(summary.issuesClosed)]) }}</div>
              </div>
              <div class="stat-card" data-test="commissioning-stat-bottleneck">
                <div class="stat-title">{{ $t('commissioning.overview.bottleneck') }}</div>
                <div class="stat-value small">{{ bottleneck?.station || '-' }}</div>
                <div class="stat-sub">{{ $t('commissioning.overview.bottleneckSub', [fmtMs(bottleneck?.cycleMs), fmtMs(bottleneck?.taktTargetMs), fmtPct(bottleneck?.loadRatio)]) }}</div>
              </div>
            </div>

            <h3 class="section-title">{{ $t('commissioning.overview.categoryTitle') }}</h3>
            <el-table :data="categoryRows" size="small" class="clickable-table" data-test="commissioning-category-table" @row-click="openCategory">
              <el-table-column :label="$t('commissioning.overview.colCategory')" min-width="130">
                <template #default="{ row }"><strong>{{ catLabel(row.key) }}</strong></template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.overview.colDesc')" min-width="280" show-overflow-tooltip>
                <template #default="{ row }">{{ catDesc(row.key) }}</template>
              </el-table-column>
              <el-table-column prop="total" :label="$t('commissioning.overview.colTotal')" width="80" align="center" />
              <el-table-column prop="passed" :label="$t('commissioning.taskStatus.passed')" width="80" align="center" />
              <el-table-column prop="failed" :label="$t('commissioning.taskStatus.failed')" width="80" align="center" />
              <el-table-column prop="warning" :label="$t('commissioning.taskStatus.warning')" width="80" align="center" />
              <el-table-column prop="unverified" :label="$t('commissioning.taskStatus.unverified')" width="80" align="center" />
              <el-table-column prop="pending" :label="$t('commissioning.taskStatus.pending')" width="80" align="center" />
              <el-table-column prop="blocked" :label="$t('commissioning.taskStatus.blocked')" width="80" align="center" />
              <el-table-column prop="waived" :label="$t('commissioning.taskStatus.waived')" width="80" align="center" />
            </el-table>

            <template v-if="bottleneck && (bottleneck.station || bottleneck.stations?.length)">
              <h3 class="section-title">{{ $t('commissioning.overview.bottleneckTitle') }}</h3>
              <div class="stat-grid" data-test="commissioning-bottleneck">
                <div class="stat-card">
                  <div class="stat-title">{{ $t('commissioning.overview.bottleneckStation') }}</div>
                  <div class="stat-value small">{{ bottleneck.station || '-' }}</div>
                </div>
                <div class="stat-card">
                  <div class="stat-title">{{ $t('commissioning.overview.cycleMs') }}</div>
                  <div class="stat-value small">{{ fmtMs(bottleneck.cycleMs) }}</div>
                </div>
                <div class="stat-card">
                  <div class="stat-title">{{ $t('commissioning.overview.taktTargetMs') }}</div>
                  <div class="stat-value small">{{ fmtMs(bottleneck.taktTargetMs) }}</div>
                </div>
                <div class="stat-card">
                  <div class="stat-title">{{ $t('commissioning.overview.loadRatio') }}</div>
                  <div class="stat-value small">{{ fmtPct(bottleneck.loadRatio) }}</div>
                </div>
              </div>
              <el-table v-if="bottleneck.stations?.length" :data="bottleneck.stations" size="small" border>
                <el-table-column prop="station" :label="$t('commissioning.overview.bottleneckStation')" min-width="120" />
                <el-table-column :label="$t('commissioning.overview.taktTargetMs')" width="110">
                  <template #default="{ row }">{{ fmtMs(row.taktTargetMs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('commissioning.overview.colCompletedCycles')" width="90" align="center">
                  <template #default="{ row }">{{ n(row.completedCycles) }}</template>
                </el-table-column>
                <el-table-column :label="$t('commissioning.overview.colLastCycle')" width="100">
                  <template #default="{ row }">{{ fmtMs(row.lastCycleMs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('commissioning.overview.colMaxCycle')" width="100">
                  <template #default="{ row }">{{ fmtMs(row.maxCycleMs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('commissioning.overview.colAvgCycle')" width="100">
                  <template #default="{ row }">{{ fmtMs(row.avgCycleMs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('commissioning.overview.colMaxWait')" width="100">
                  <template #default="{ row }">{{ fmtMs(row.maxWaitMs) }}</template>
                </el-table-column>
                <el-table-column :label="$t('commissioning.overview.loadRatio')" width="90">
                  <template #default="{ row }">{{ fmtPct(row.loadRatio) }}</template>
                </el-table-column>
                <el-table-column :label="$t('commissioning.overview.colBottleneckFlag')" width="110">
                  <template #default="{ row }">
                    <el-tag v-if="row.bottleneck" size="small" type="danger">{{ $t('commissioning.overview.bottleneckFlag') }}</el-tag>
                    <span v-else class="muted">-</span>
                  </template>
                </el-table-column>
              </el-table>
            </template>
          </el-tab-pane>

          <el-tab-pane name="tasks">
            <template #label>{{ $t('commissioning.tabs.tasks') }} ({{ n(summary.tasksTotal) }})</template>
            <div class="filter-bar">
              <el-select v-model="taskCategory" class="filter-select" data-test="commissioning-task-category">
                <el-option value="all" :label="$t('commissioning.tasks.allCategories')" />
                <el-option v-for="k in categories" :key="k" :value="k" :label="catLabel(k)" />
              </el-select>
              <el-select v-model="taskStatus" class="filter-select" data-test="commissioning-task-status">
                <el-option value="all" :label="$t('commissioning.tasks.allStatuses')" />
                <el-option v-for="s in taskStatuses" :key="s" :value="s" :label="taskStatusText(s)" />
              </el-select>
              <span class="muted tiny">{{ tr('commissioning.tasks.filteredCount', [filteredTasks.length]) }}</span>
              <span class="spacer" />
              <span class="muted tiny">{{ $t('commissioning.tasks.manualHint') }}</span>
            </div>
            <el-table :data="pagedTasks" row-key="key" size="small" max-height="640" data-test="commissioning-task-table">
              <el-table-column type="expand">
                <template #default="{ row }">
                  <div class="expand-body">
                    <div class="expand-block">
                      <div class="expand-title">{{ $t('commissioning.tasks.findings') }}</div>
                      <ul v-if="row.findings?.length" class="finding-list">
                        <li v-for="(f, i) in row.findings" :key="i">
                          <el-tag size="small" :type="severityTag(f.severity)">{{ severityText(f.severity) }}</el-tag>
                          <code>{{ f.code }}</code>
                          <span>{{ f.message }}</span>
                        </li>
                      </ul>
                      <span v-else class="muted">{{ $t('commissioning.tasks.findingsEmpty') }}</span>
                    </div>
                    <div v-if="entriesOf(row.metrics).length" class="expand-block">
                      <div class="expand-title">{{ $t('commissioning.tasks.metrics') }}</div>
                      <div class="kv-grid">
                        <span v-for="entry in entriesOf(row.metrics)" :key="entry[0]">{{ entry[0] }} = {{ entry[1] }}</span>
                      </div>
                    </div>
                    <div v-if="entriesOf(row.details).length" class="expand-block">
                      <div class="expand-title">{{ $t('commissioning.tasks.details') }}</div>
                      <div class="kv-grid">
                        <span v-for="entry in entriesOf(row.details)" :key="entry[0]">{{ entry[1] }}</span>
                      </div>
                    </div>
                    <div v-if="row.manual" class="expand-block">
                      <div class="expand-title">{{ $t('commissioning.tasks.manualTitle') }}</div>
                      <span>{{ manualResultText(row.manual.result) }} · {{ row.manual.by }} · {{ ts(row.manual.ts) }}</span>
                      <div v-if="row.manual.note" class="muted">{{ row.manual.note }}</div>
                    </div>
                  </div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colCategory')" width="110">
                <template #default="{ row }"><el-tag size="small" effect="plain">{{ catLabel(row.category) }}</el-tag></template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colTask')" min-width="200">
                <template #default="{ row }">
                  <div class="cell-main">{{ row.title }}</div>
                  <div class="muted tiny">{{ row.key }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colTarget')" min-width="120" show-overflow-tooltip>
                <template #default="{ row }">{{ row.targetName || row.targetId || '-' }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colRequirement')" min-width="140" show-overflow-tooltip>
                <template #default="{ row }">{{ row.requirement || '-' }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colStatus')" width="120">
                <template #default="{ row }">
                  <el-tag size="small" :type="taskStatusTag(row.status)">{{ taskStatusText(row.status) }}</el-tag>
                  <div v-if="row.manual" class="muted tiny">{{ $t('commissioning.tasks.confirmedMark', [manualResultText(row.manual.result)]) }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colAutoSummary')" min-width="220" show-overflow-tooltip>
                <template #default="{ row }">{{ row.autoSummary || '-' }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colFindings')" width="80" align="center">
                <template #default="{ row }">{{ row.findings?.length ?? 0 }}</template>
              </el-table-column>
              <el-table-column v-if="canConfigure" :label="$t('commissioning.tasks.colActions')" width="220" fixed="right">
                <template #default="{ row }">
                  <el-button link type="success" size="small" :disabled="busy" data-test="commissioning-task-pass" @click="openConfirm(row, 'pass')">{{ $t('commissioning.tasks.confirmPass') }}</el-button>
                  <el-button link type="danger" size="small" :disabled="busy" @click="openConfirm(row, 'fail')">{{ $t('commissioning.tasks.confirmFail') }}</el-button>
                  <el-button link type="warning" size="small" :disabled="busy" @click="openConfirm(row, 'waive')">{{ $t('commissioning.tasks.confirmWaive') }}</el-button>
                  <el-button v-if="row.manual" link type="info" size="small" :disabled="busy" @click="openConfirm(row, 'clear')">{{ $t('commissioning.tasks.confirmClear') }}</el-button>
                </template>
              </el-table-column>
            </el-table>
            <el-empty v-if="!filteredTasks.length" :description="$t('commissioning.tasks.empty')" :image-size="70" />
            <div v-if="filteredTasks.length > pageSize" class="pager">
              <el-pagination
                v-model:current-page="taskPage"
                :page-size="pageSize"
                :total="filteredTasks.length"
                layout="prev, pager, next, total"
                size="small"
                background
              />
            </div>
          </el-tab-pane>

          <el-tab-pane name="points">
            <template #label>{{ $t('commissioning.tabs.points') }} ({{ n(summary.pointsTotal) }})</template>
            <div class="filter-bar">
              <el-select v-model="pointFilter" class="filter-select" data-test="commissioning-point-filter">
                <el-option value="all" :label="$t('commissioning.points.allVerifications')" />
                <el-option v-for="v in verificationStates" :key="v" :value="v" :label="verificationText(v)" />
              </el-select>
              <el-input v-model="pointKeyword" :placeholder="$t('commissioning.points.keywordPlaceholder')" clearable class="filter-input" data-test="commissioning-point-search" />
              <el-button size="small" :type="pointFilter === 'unverified' ? 'warning' : 'default'" data-test="commissioning-point-only-unverified" @click="pointFilter = 'unverified'">
                {{ $t('commissioning.points.onlyUnverified') }} ({{ n(summary.pointsUnverified) }})
              </el-button>
              <el-button size="small" :type="pointFilter === 'unmapped' ? 'danger' : 'default'" data-test="commissioning-point-only-unmapped" @click="pointFilter = 'unmapped'">
                {{ $t('commissioning.points.onlyUnmapped') }} ({{ n(summary.pointsUnmapped) }})
              </el-button>
              <span class="spacer" />
              <span class="muted tiny">{{ $t('commissioning.points.countInfo', [filteredPoints.length, n(summary.pointsTotal)]) }}</span>
            </div>
            <el-table :data="pagedPoints" row-key="key" size="small" max-height="640" data-test="commissioning-point-table">
              <el-table-column :label="$t('commissioning.points.colCode')" min-width="170">
                <template #default="{ row }">
                  <div class="cell-main">{{ row.code }}</div>
                  <div class="muted tiny">{{ row.name }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colDeviceStation')" min-width="120">
                <template #default="{ row }">
                  <div>{{ row.device || '-' }}</div>
                  <div class="muted tiny">{{ row.station || '-' }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colSignal')" width="90">
                <template #default="{ row }">
                  <el-tag size="small" effect="plain">{{ row.direction || row.signalType || '-' }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colAddress')" width="110" show-overflow-tooltip>
                <template #default="{ row }">{{ row.address || '-' }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colMapping')" min-width="150">
                <template #default="{ row }">
                  <template v-if="row.mappingStatus === 'unmapped'">
                    <el-tag size="small" type="danger" effect="plain">{{ $t('commissioning.points.mappingUnmapped') }}</el-tag>
                    <div v-if="row.mappingMessage" class="muted tiny">{{ row.mappingMessage }}</div>
                  </template>
                  <template v-else>
                    <div>{{ row.tagName || ('#' + (row.tagId ?? '-')) }}</div>
                    <div class="muted tiny">#{{ row.tagId }}</div>
                  </template>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colValidChanges')" width="110" align="center">
                <template #default="{ row }">
                  <strong :class="n(row.validChangeCount) > 0 ? 'ok-text' : 'muted'">{{ n(row.validChangeCount) }}</strong>
                  <div class="muted tiny">↑{{ n(row.risingCount) }} ↓{{ n(row.fallingCount) }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colSamples')" min-width="190">
                <template #default="{ row }">
                  <div>{{ $t('commissioning.points.samplesTotal', [n(row.totalSamples)]) }}</div>
                  <div class="muted tiny">{{ $t('commissioning.points.samplesDetail', [n(row.badQualitySamples), n(row.simulatedSamples), n(row.abnormalSamples), n(row.outOfOrderSamples)]) }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colLast')" min-width="120">
                <template #default="{ row }">
                  <div>{{ row.lastText || valText(row.lastValue) }}</div>
                  <div class="muted tiny">{{ row.lastQuality || '-' }} · {{ ts(row.lastValueTs) }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colLastChange')" width="150">
                <template #default="{ row }">{{ ts(row.lastChangeTs) }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.points.colVerification')" width="110">
                <template #default="{ row }">
                  <el-tag size="small" :type="verificationTag(row.verification)">{{ verificationText(row.verification) }}</el-tag>
                </template>
              </el-table-column>
              <el-table-column v-if="canConfigure" :label="$t('commissioning.tasks.colActions')" width="130" fixed="right">
                <template #default="{ row }">
                  <el-button link type="primary" size="small" :disabled="busy" data-test="commissioning-point-remap" @click="openRemap(row)">
                    {{ row.mappingStatus === 'unmapped' ? $t('commissioning.points.bind') : $t('commissioning.points.remap') }}
                  </el-button>
                </template>
              </el-table-column>
            </el-table>
            <el-empty v-if="!filteredPoints.length" :description="$t('commissioning.points.empty')" :image-size="70" />
            <div v-if="filteredPoints.length > pageSize" class="pager">
              <el-pagination
                v-model:current-page="pointPage"
                :page-size="pageSize"
                :total="filteredPoints.length"
                layout="prev, pager, next, total"
                size="small"
                background
              />
            </div>
          </el-tab-pane>

          <el-tab-pane name="issues">
            <template #label>{{ $t('commissioning.tabs.issues') }} ({{ n(summary.issuesTotal) }})</template>
            <div class="filter-bar">
              <el-select v-model="issueStatusFilter" class="filter-select" data-test="commissioning-issue-status-filter">
                <el-option value="all" :label="$t('commissioning.issues.allStatuses')" />
                <el-option v-for="s in issueStatuses" :key="s" :value="s" :label="issueStatusText(s)" />
              </el-select>
              <el-select v-model="issueCategoryFilter" class="filter-select" data-test="commissioning-issue-category-filter">
                <el-option value="all" :label="$t('commissioning.tasks.allCategories')" />
                <el-option v-for="k in categories" :key="k" :value="k" :label="catLabel(k)" />
              </el-select>
              <el-select v-model="issueSeverityFilter" class="filter-select" data-test="commissioning-issue-severity-filter">
                <el-option value="all" :label="$t('commissioning.issues.allSeverities')" />
                <el-option value="error" :label="severityText('error')" />
                <el-option value="warning" :label="severityText('warning')" />
              </el-select>
              <span class="muted tiny">{{ $t('commissioning.issues.countInfo', [filteredIssues.length]) }}</span>
            </div>
            <el-table :data="pagedIssues" row-key="id" size="small" max-height="640" data-test="commissioning-issue-table">
              <el-table-column type="expand">
                <template #default="{ row }">
                  <div class="expand-body">
                    <div class="expand-title">{{ $t('commissioning.issues.history') }}</div>
                    <el-table v-if="row.verifications?.length" :data="row.verifications" size="small" border>
                      <el-table-column :label="$t('commissioning.issues.colAttempt')" width="70">
                        <template #default="{ row: v }">#{{ n(v.attemptNo) }}</template>
                      </el-table-column>
                      <el-table-column :label="$t('commissioning.issues.colTime')" width="150">
                        <template #default="{ row: v }">{{ ts(v.ts) }}</template>
                      </el-table-column>
                      <el-table-column prop="by" :label="$t('commissioning.issues.colBy')" width="100" />
                      <el-table-column :label="$t('commissioning.issues.colResult')" width="90">
                        <template #default="{ row: v }">
                          <el-tag size="small" :type="verifyResultTag(v.result)">{{ verifyResultText(v.result) }}</el-tag>
                        </template>
                      </el-table-column>
                      <el-table-column :label="$t('commissioning.issues.colTaskStatus')" width="100">
                        <template #default="{ row: v }">{{ v.taskStatus ? taskStatusText(v.taskStatus) : '-' }}</template>
                      </el-table-column>
                      <el-table-column :label="$t('commissioning.issues.colReset')" width="90">
                        <template #default="{ row: v }">{{ v.resetObservation ? $t('commissioning.issues.yes') : $t('commissioning.issues.no') }}</template>
                      </el-table-column>
                      <el-table-column :label="$t('commissioning.issues.colRemaining')" width="90" align="center">
                        <template #default="{ row: v }">{{ n(v.remainingFindings) }}</template>
                      </el-table-column>
                      <el-table-column prop="note" :label="$t('commissioning.issues.colNote')" min-width="150" show-overflow-tooltip />
                    </el-table>
                    <span v-else class="muted">{{ $t('commissioning.issues.noHistory') }}</span>
                  </div>
                </template>
              </el-table-column>
              <el-table-column prop="id" :label="$t('commissioning.issues.colId')" width="86" />
              <el-table-column :label="$t('commissioning.issues.colSeverity')" width="78">
                <template #default="{ row }"><el-tag size="small" :type="severityTag(row.severity)">{{ severityText(row.severity) }}</el-tag></template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.issues.colCategory')" width="96">
                <template #default="{ row }"><el-tag size="small" effect="plain">{{ catLabel(row.category) }}</el-tag></template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.issues.colTitle')" min-width="260">
                <template #default="{ row }">
                  <div class="cell-main">{{ row.title }}</div>
                  <div class="muted tiny">{{ row.code }}<span v-if="row.description"> · {{ row.description }}</span></div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.issues.colTarget')" min-width="110" show-overflow-tooltip>
                <template #default="{ row }">{{ row.targetName || row.targetId || '-' }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.issues.colStatus')" width="120">
                <template #default="{ row }">
                  <el-tag size="small" :type="issueStatusTag(row.status)">{{ issueStatusText(row.status) }}</el-tag>
                  <div v-if="n(row.recheckAttempts) > 0" class="muted tiny">{{ $t('commissioning.issues.recheckAttempts', [n(row.recheckAttempts)]) }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.issues.colFound')" width="150">
                <template #default="{ row }">{{ ts(row.foundTs) }}</template>
              </el-table-column>
              <el-table-column v-if="canConfigure" :label="$t('commissioning.tasks.colActions')" width="110" fixed="right">
                <template #default="{ row }">
                  <el-button v-if="row.status === 'open' || row.status === 'reopened'" link type="primary" size="small" :disabled="busy" data-test="commissioning-issue-rectify" @click="openIssue(row, 'rectify')">{{ $t('commissioning.issues.rectify') }}</el-button>
                  <el-button v-else-if="row.status === 'rectified'" link type="warning" size="small" :disabled="busy" data-test="commissioning-issue-verify" @click="openIssue(row, 'verify')">{{ $t('commissioning.issues.verify') }}</el-button>
                  <el-button v-else-if="row.status === 'verified'" link type="success" size="small" :disabled="busy" data-test="commissioning-issue-close" @click="openIssue(row, 'close')">{{ $t('commissioning.issues.close') }}</el-button>
                  <span v-else class="muted">-</span>
                </template>
              </el-table-column>
            </el-table>
            <el-empty v-if="!filteredIssues.length" :description="$t('commissioning.issues.empty')" :image-size="70" />
            <div v-if="filteredIssues.length > pageSize" class="pager">
              <el-pagination
                v-model:current-page="issuePage"
                :page-size="pageSize"
                :total="filteredIssues.length"
                layout="prev, pager, next, total"
                size="small"
                background
              />
            </div>
          </el-tab-pane>

          <el-tab-pane :label="$t('commissioning.tabs.imports')" name="imports">
            <div class="filter-bar">
              <el-select v-model="importKind" class="filter-select" data-test="commissioning-import-kind" @change="onImportKindChange">
                <el-option v-for="k in importKinds" :key="k" :value="k" :label="importKindLabel(k)" />
              </el-select>
              <input ref="fileInput" type="file" class="hidden-file" accept=".csv,.tsv,.txt,.xlsx" @change="onFileChange" />
              <el-button data-test="commissioning-import-pick" @click="fileInput?.click()">{{ $t('commissioning.imports.selectFile') }}</el-button>
              <span class="file-name" data-test="commissioning-import-filename">{{ selectedFile ? selectedFile.name : $t('commissioning.imports.noFileSelected') }}</span>
              <span class="spacer" />
              <el-button :disabled="!selectedFile || busy" :loading="busy" data-test="commissioning-import-preview" @click="doPreview">{{ $t('commissioning.imports.preview') }}</el-button>
              <el-button v-if="canConfigure" type="primary" :disabled="!selectedFile || busy" :loading="busy" data-test="commissioning-import-submit" @click="doImport">{{ $t('commissioning.imports.doImport') }}</el-button>
            </div>
            <p class="muted tiny">{{ $t('commissioning.imports.fileTip') }}</p>

            <div v-if="selectedTemplate" class="template-box">
              <div class="template-desc"><strong>{{ selectedTemplate.name }}</strong> — {{ selectedTemplate.description }}</div>
              <div class="template-sample">
                <div><span class="muted">{{ $t('commissioning.imports.header') }}:</span> <code>{{ selectedTemplate.header }}</code></div>
                <div><span class="muted">{{ $t('commissioning.imports.sample') }}:</span> <code>{{ selectedTemplate.sampleRow }}</code></div>
              </div>
              <el-table :data="selectedTemplate.fields ?? []" size="small" border>
                <el-table-column prop="name" :label="$t('commissioning.imports.colField')" min-width="130" />
                <el-table-column prop="label" :label="$t('commissioning.imports.colMeaning')" min-width="230" />
                <el-table-column :label="$t('commissioning.imports.colRequired')" width="70" align="center">
                  <template #default="{ row }">{{ row.required ? $t('commissioning.issues.yes') : $t('commissioning.issues.no') }}</template>
                </el-table-column>
                <el-table-column prop="example" :label="$t('commissioning.imports.colExample')" min-width="130" />
              </el-table>
            </div>

            <div v-if="importResult" class="result-box" data-test="commissioning-import-result">
              <el-alert type="success" :closable="false" show-icon :title="importResultText" />
            </div>

            <div v-if="preview" class="result-box" data-test="commissioning-import-preview-result">
              <h3 class="section-title">{{ $t('commissioning.imports.previewTitle') }}</h3>
              <el-alert
                :type="n(preview.rejectedCount) > 0 ? 'warning' : 'success'"
                :closable="false"
                :title="$t('commissioning.imports.previewCounts', [n(preview.rowCount), n(preview.acceptedCount), n(preview.rejectedCount)])"
              />
              <el-table v-if="preview.errors?.length" :data="preview.errors" size="small" border class="mt8">
                <el-table-column prop="row" :label="$t('commissioning.imports.colRow')" width="70" />
                <el-table-column prop="field" :label="$t('commissioning.imports.colField')" width="140" />
                <el-table-column prop="message" :label="$t('commissioning.imports.colMessage')" min-width="220" />
              </el-table>
              <template v-if="preview.points?.length">
                <div class="expand-title">{{ $t('commissioning.imports.previewPoints', [preview.points.length]) }}</div>
                <el-table :data="preview.points.slice(0, 20)" size="small" border>
                  <el-table-column prop="code" :label="$t('commissioning.points.colCode')" width="100" />
                  <el-table-column prop="name" :label="$t('commissioning.imports.colName')" min-width="130" />
                  <el-table-column prop="direction" :label="$t('commissioning.points.colSignal')" width="70" />
                  <el-table-column prop="address" :label="$t('commissioning.points.colAddress')" width="90" />
                  <el-table-column prop="device" :label="$t('commissioning.imports.colDevice')" width="90" />
                  <el-table-column prop="station" :label="$t('commissioning.imports.colStation')" width="90" />
                  <el-table-column :label="$t('commissioning.points.colMapping')" min-width="130">
                    <template #default="{ row }">
                      <span v-if="row.mappingStatus === 'unmapped'" class="muted">{{ row.mappingMessage || $t('commissioning.points.mappingUnmapped') }}</span>
                      <span v-else>{{ row.tagName || ('#' + (row.tagId ?? '-')) }}</span>
                    </template>
                  </el-table-column>
                </el-table>
              </template>
              <template v-if="preview.actions?.length">
                <div class="expand-title">{{ $t('commissioning.imports.previewActions', [preview.actions.length]) }}</div>
                <el-table :data="preview.actions.slice(0, 20)" size="small" border>
                  <el-table-column prop="code" :label="$t('commissioning.imports.colActionCode')" width="90" />
                  <el-table-column prop="name" :label="$t('commissioning.imports.colName')" min-width="120" />
                  <el-table-column prop="kind" :label="$t('commissioning.imports.colActionKind')" width="90" />
                  <el-table-column prop="station" :label="$t('commissioning.imports.colStation')" width="90" />
                  <el-table-column :label="$t('commissioning.imports.colUnresolved')" min-width="160">
                    <template #default="{ row }">{{ (row.unresolvedSignals ?? []).join(', ') || '-' }}</template>
                  </el-table-column>
                  <el-table-column :label="$t('commissioning.imports.colMissingParams')" min-width="140">
                    <template #default="{ row }">{{ (row.missingParams ?? []).join(', ') || '-' }}</template>
                  </el-table-column>
                </el-table>
              </template>
              <template v-if="preview.stations?.length">
                <div class="expand-title">{{ $t('commissioning.imports.previewStations', [preview.stations.length]) }}</div>
                <el-table :data="preview.stations" size="small" border>
                  <el-table-column prop="name" :label="$t('commissioning.imports.colStation')" min-width="120" />
                  <el-table-column :label="$t('commissioning.overview.taktTargetMs')" width="130">
                    <template #default="{ row }">{{ fmtMs(row.taktTargetMs) }}</template>
                  </el-table-column>
                  <el-table-column :label="$t('commissioning.imports.colMaxWait')" width="130">
                    <template #default="{ row }">{{ row.maxWaitMs == null ? '-' : fmtMs(row.maxWaitMs) }}</template>
                  </el-table-column>
                </el-table>
              </template>
            </div>

            <h3 class="section-title">{{ $t('commissioning.imports.history') }}</h3>
            <el-table :data="detail?.imports ?? []" size="small" border data-test="commissioning-import-history">
              <el-table-column type="expand">
                <template #default="{ row }">
                  <div class="expand-body">
                    <el-table v-if="row.errors?.length" :data="row.errors" size="small" border>
                      <el-table-column prop="row" :label="$t('commissioning.imports.colRow')" width="70" />
                      <el-table-column prop="field" :label="$t('commissioning.imports.colField')" width="140" />
                      <el-table-column prop="message" :label="$t('commissioning.imports.colMessage')" min-width="220" />
                    </el-table>
                    <span v-else class="muted">{{ $t('commissioning.imports.errorsNone') }}</span>
                  </div>
                </template>
              </el-table-column>
              <el-table-column prop="id" :label="$t('commissioning.imports.colBatch')" width="130" />
              <el-table-column :label="$t('commissioning.imports.colKind')" width="110">
                <template #default="{ row }">{{ importKindLabel(row.kind) }}</template>
              </el-table-column>
              <el-table-column prop="fileName" :label="$t('commissioning.imports.colFile')" min-width="180" show-overflow-tooltip />
              <el-table-column prop="importedBy" :label="$t('commissioning.imports.colBy')" width="110" />
              <el-table-column :label="$t('commissioning.imports.colTime')" width="150">
                <template #default="{ row }">{{ ts(row.importedTs) }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.imports.colRows')" width="140">
                <template #default="{ row }">{{ n(row.rowCount) }} / {{ n(row.acceptedCount) }} / {{ n(row.rejectedCount) }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.imports.colSha')" width="130">
                <template #default="{ row }"><code>{{ (row.sha256 ?? '').slice(0, 12) }}</code></template>
              </el-table-column>
            </el-table>
            <el-empty v-if="!(detail?.imports?.length)" :description="$t('commissioning.imports.noHistory')" :image-size="70" />
          </el-tab-pane>

          <el-tab-pane :label="$t('commissioning.tabs.reports')" name="reports">
            <div class="filter-bar">
              <span class="muted tiny">{{ $t('commissioning.reports.generateHint') }}</span>
              <span class="spacer" />
              <el-button :disabled="!sessionId" @click="loadReports">{{ $t('commissioning.refresh') }}</el-button>
              <el-button v-if="canConfigure" type="primary" :icon="Document" :loading="busy" data-test="commissioning-report-generate" @click="generateReport">{{ $t('commissioning.actions.generateReport') }}</el-button>
            </div>
            <el-table :data="reports" size="small" border data-test="commissioning-report-table">
              <el-table-column prop="id" :label="$t('commissioning.reports.colId')" width="130" />
              <el-table-column :label="$t('commissioning.reports.colTime')" width="150">
                <template #default="{ row }">{{ ts(row.generatedTs) }}</template>
              </el-table-column>
              <el-table-column prop="generatedBy" :label="$t('commissioning.reports.colBy')" width="100" />
              <el-table-column :label="$t('commissioning.reports.colResult')" width="130">
                <template #default="{ row }">
                  <el-tag size="small" :type="reportResultTag(row.result)">{{ reportResultText(row.result) }}</el-tag>
                  <div class="muted tiny">{{ row.resultText }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.reports.colTasks')" width="180">
                <template #default="{ row }">{{ n(row.totalTasks) }} / {{ n(row.passed) }} / {{ n(row.failed) }} / {{ n(row.warning) }} / {{ n(row.unverified) }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.reports.colPoints')" width="120">
                <template #default="{ row }">{{ n(row.pointsTotal) }} / {{ n(row.pointsVerified) }} / {{ n(row.pointsUnverified) }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.reports.colIssues')" width="90">
                <template #default="{ row }">{{ n(row.issuesActive) }} / {{ n(row.issuesVerified) }}</template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.reports.colAcceptance')" width="100">
                <template #default="{ row }">
                  <el-tag v-if="row.acceptance" size="small" :type="phaseTag(row.acceptance.phase)">{{ phaseLabel(row.acceptance.phase) }}</el-tag>
                  <span v-else class="muted">-</span>
                </template>
              </el-table-column>
              <el-table-column :label="$t('commissioning.tasks.colActions')" width="240" fixed="right">
                <template #default="{ row }">
                  <el-button link type="primary" size="small" :disabled="busy" data-test="commissioning-report-view" @click="openReport(row)">{{ $t('commissioning.reports.viewReport') }}</el-button>
                  <el-button link type="primary" size="small" :disabled="busy" data-test="commissioning-report-xlsx" @click="downloadReport(row, 'xlsx')">{{ $t('commissioning.reports.exportXlsx') }}</el-button>
                  <el-button link type="primary" size="small" :disabled="busy" data-test="commissioning-report-pdf" @click="downloadReport(row, 'pdf')">{{ $t('commissioning.reports.exportPdf') }}</el-button>
                </template>
              </el-table-column>
            </el-table>
            <el-empty v-if="!reports.length" :description="$t('commissioning.reports.noReports')" :image-size="70" />
          </el-tab-pane>

          <el-tab-pane :label="$t('commissioning.tabs.acceptance')" name="acceptance">
            <div v-if="acceptanceView" class="acceptance-body" data-test="commissioning-acceptance">
              <el-alert
                :type="acceptanceView.ready ? 'success' : 'warning'"
                :closable="false"
                show-icon
                :title="acceptanceView.ready ? $t('commissioning.acceptance.ready') : $t('commissioning.acceptance.notReady')"
                :description="acceptanceView.readinessText"
              />
              <div class="stat-grid">
                <div class="stat-card">
                  <div class="stat-title">{{ $t('commissioning.acceptance.activeIssues') }}</div>
                  <div class="stat-value">{{ n(acceptanceView.activeIssues) }}</div>
                </div>
                <div class="stat-card">
                  <div class="stat-title">{{ $t('commissioning.acceptance.errorFindings') }}</div>
                  <div class="stat-value">{{ n(acceptanceView.errorFindings) }}</div>
                </div>
                <div class="stat-card">
                  <div class="stat-title">{{ $t('commissioning.acceptance.unverifiedTasks') }}</div>
                  <div class="stat-value">{{ n(acceptanceView.unverifiedTasks) }}</div>
                </div>
              </div>

              <h3 class="section-title">{{ $t('commissioning.acceptance.linkTitle') }}</h3>
              <el-descriptions v-if="acceptanceView.link" :column="3" border size="small" data-test="commissioning-acceptance-link-info">
                <el-descriptions-item :label="$t('commissioning.acceptance.phase')">
                  <el-tag size="small" :type="phaseTag(acceptanceView.link.phase)">{{ phaseLabel(acceptanceView.link.phase) }}</el-tag>
                </el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.acceptanceReportId')">{{ acceptanceView.link.acceptanceReportId }}</el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.acceptanceStatus')">{{ acceptanceView.link.acceptanceStatus || '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.acceptanceResultText')">{{ acceptanceView.link.acceptanceResultText || '-' }}</el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.linkedBy')">{{ acceptanceView.link.linkedBy }}</el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.linkedTs')">{{ ts(acceptanceView.link.linkedTs) }}</el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.acceptanceCheckedTs')">{{ ts(acceptanceView.link.acceptanceCheckedTs) }}</el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.openIssuesAtLink')">{{ n(acceptanceView.link.openIssuesAtLink) }}</el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.snapshotHash')"><code>{{ acceptanceView.link.acceptanceSnapshotHash }}</code></el-descriptions-item>
                <el-descriptions-item :label="$t('commissioning.acceptance.note')" :span="3">{{ acceptanceView.link.note || '-' }}</el-descriptions-item>
              </el-descriptions>
              <p v-else class="muted">{{ $t('commissioning.acceptance.noLink') }}</p>

              <div v-if="canConfigure" class="link-form">
                <el-form label-width="130px" size="small">
                  <el-form-item :label="$t('commissioning.acceptance.phase')">
                    <el-select v-model="acceptanceForm.phase" class="phase-select" data-test="commissioning-acceptance-phase">
                      <el-option value="fat" :label="$t('commissioning.acceptance.phaseFat')" />
                      <el-option value="sat" :label="$t('commissioning.acceptance.phaseSat')" />
                    </el-select>
                  </el-form-item>
                  <el-form-item :label="$t('commissioning.acceptance.acceptanceReportId')">
                    <el-input v-model="acceptanceForm.reportId" :placeholder="$t('commissioning.acceptance.reportIdPlaceholder')" clearable data-test="commissioning-acceptance-report" />
                  </el-form-item>
                  <el-form-item :label="$t('commissioning.acceptance.note')">
                    <el-input v-model="acceptanceForm.note" :placeholder="$t('commissioning.acceptance.linkNotePlaceholder')" clearable data-test="commissioning-acceptance-note" />
                  </el-form-item>
                  <el-form-item>
                    <el-button type="primary" :loading="busy" data-test="commissioning-acceptance-link" @click="submitAcceptance">{{ $t('commissioning.acceptance.runLink') }}</el-button>
                  </el-form-item>
                </el-form>
              </div>

              <div class="acceptance-footer">
                <el-button @click="goAcceptance">{{ $t('commissioning.acceptance.openAcceptance') }}</el-button>
              </div>
            </div>
          </el-tab-pane>
        </el-tabs>
      </template>
    </div>

    <el-dialog v-model="createVisible" :title="$t('commissioning.session.createTitle')" width="480px" :close-on-click-modal="false">
      <el-form label-width="96px" @submit.prevent>
        <el-form-item :label="$t('commissioning.session.name')" required>
          <el-input v-model="createForm.name" :maxlength="80" :placeholder="$t('commissioning.session.namePlaceholder')" data-test="commissioning-create-name" @keyup.enter="submitCreate" />
        </el-form-item>
        <el-form-item :label="$t('commissioning.session.note')">
          <el-input v-model="createForm.note" type="textarea" :rows="2" :maxlength="300" :placeholder="$t('commissioning.session.notePlaceholder')" />
        </el-form-item>
      </el-form>
      <el-alert v-if="createError" :title="createError" type="error" :closable="false" show-icon />
      <template #footer>
        <el-button @click="createVisible = false">{{ $t('commissioning.actions.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="commissioning-create-submit" @click="submitCreate">{{ $t('commissioning.actions.submit') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="confirmVisible" :title="$t('commissioning.tasks.confirmTitle')" width="540px" :close-on-click-modal="false">
      <el-descriptions v-if="confirmTarget" :column="1" border size="small">
        <el-descriptions-item :label="$t('commissioning.tasks.colTask')">{{ confirmTarget.title }}</el-descriptions-item>
        <el-descriptions-item :label="$t('commissioning.tasks.colTarget')">{{ confirmTarget.targetName || confirmTarget.targetId || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('commissioning.tasks.colAutoSummary')">{{ confirmTarget.autoSummary || '-' }}</el-descriptions-item>
      </el-descriptions>
      <el-form label-width="96px" class="mt8">
        <el-form-item :label="$t('commissioning.tasks.confirmResult')">
          <el-select v-model="confirmForm.result" data-test="commissioning-confirm-result">
            <el-option value="pass" :label="manualResultText('pass')" />
            <el-option value="fail" :label="manualResultText('fail')" />
            <el-option value="waive" :label="manualResultText('waive')" />
            <el-option v-if="confirmTarget?.manual" value="clear" :label="manualResultText('clear')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('commissioning.tasks.note')">
          <el-input v-model="confirmForm.note" type="textarea" :rows="2" :placeholder="$t('commissioning.tasks.confirmNotePlaceholder')" data-test="commissioning-confirm-note" />
        </el-form-item>
      </el-form>
      <el-alert v-if="confirmError" :title="confirmError" type="error" :closable="false" show-icon />
      <template #footer>
        <el-button @click="confirmVisible = false">{{ $t('commissioning.actions.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="commissioning-confirm-submit" @click="submitConfirm">{{ $t('commissioning.actions.submit') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="remapVisible" :title="$t('commissioning.points.remapTitle')" width="500px" :close-on-click-modal="false">
      <el-descriptions v-if="remapTarget" :column="1" border size="small">
        <el-descriptions-item :label="$t('commissioning.points.colCode')">{{ remapTarget.code }} · {{ remapTarget.name }}</el-descriptions-item>
        <el-descriptions-item :label="$t('commissioning.points.colAddress')">{{ remapTarget.address || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('commissioning.points.colMapping')">
          {{ remapTarget.mappingStatus === 'unmapped' ? $t('commissioning.points.mappingUnmapped') : (remapTarget.tagName || ('#' + (remapTarget.tagId ?? '-'))) }} ({{ mappingText(remapTarget.mappingStatus) }})
        </el-descriptions-item>
        <el-descriptions-item v-if="remapTarget.mappingMessage" :label="$t('commissioning.points.mappingMessage')">{{ remapTarget.mappingMessage }}</el-descriptions-item>
      </el-descriptions>
      <el-form label-width="96px" class="mt8">
        <el-form-item :label="$t('commissioning.points.tagId')" required>
          <el-input-number v-model="remapTagId" :min="1" :step="1" :precision="0" :controls="false" class="tag-id-input" data-test="commissioning-remap-tagid" />
          <div class="muted tiny">{{ $t('commissioning.points.tagIdHint') }}</div>
        </el-form-item>
      </el-form>
      <el-alert v-if="remapError" :title="remapError" type="error" :closable="false" show-icon />
      <template #footer>
        <el-button @click="remapVisible = false">{{ $t('commissioning.actions.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="commissioning-remap-submit" @click="submitRemap">{{ $t('commissioning.actions.submit') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="issueVisible" :title="issueDialogTitle" width="560px" :close-on-click-modal="false">
      <el-descriptions v-if="issueTarget" :column="1" border size="small">
        <el-descriptions-item :label="$t('commissioning.issues.colId')">{{ issueTarget.id }}</el-descriptions-item>
        <el-descriptions-item :label="$t('commissioning.issues.colTitle')">{{ issueTarget.title }}</el-descriptions-item>
        <el-descriptions-item :label="$t('commissioning.issues.colStatus')">{{ issueStatusText(issueTarget.status) }}</el-descriptions-item>
      </el-descriptions>
      <el-form label-width="120px" class="mt8">
        <el-form-item :label="issueNoteLabel" :required="issueMode !== 'verify'">
          <el-input v-model="issueNote" type="textarea" :rows="3" :placeholder="issueNotePlaceholder" data-test="commissioning-issue-note" />
        </el-form-item>
        <el-form-item v-if="issueMode === 'verify'" :label="$t('commissioning.issues.resetObservation')">
          <el-checkbox v-model="resetObservation" data-test="commissioning-issue-reset">{{ $t('commissioning.issues.resetObservationLabel') }}</el-checkbox>
          <div class="muted tiny">{{ $t('commissioning.issues.resetObservationHint') }}</div>
        </el-form-item>
      </el-form>
      <el-alert v-if="issueError" :title="issueError" type="error" :closable="false" show-icon />
      <template #footer>
        <el-button @click="issueVisible = false">{{ $t('commissioning.actions.cancel') }}</el-button>
        <el-button type="primary" :loading="busy" data-test="commissioning-issue-submit" @click="submitIssue">{{ $t('commissioning.actions.submit') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="reportVisible" :title="$t('commissioning.reports.detailTitle')" width="920px" top="6vh">
      <template v-if="reportDetail">
        <el-descriptions :column="3" border size="small">
          <el-descriptions-item :label="$t('commissioning.reports.colId')">{{ reportDetail.id }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.colResult')">
            <el-tag size="small" :type="reportResultTag(reportDetail.result)">{{ reportResultText(reportDetail.result) }}</el-tag>
            {{ reportDetail.resultText }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.colTime')">{{ ts(reportDetail.generatedTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.colBy')">{{ reportDetail.generatedBy }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.productVersion')">{{ reportDetail.productVersion }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.configVersion')">{{ reportDetail.configVersion }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.sessionStatus')">{{ sessionStatusText(reportDetail.sessionStatus) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.monitoringWindow')">{{ ts(reportDetail.monitoringStartedTs) }} ~ {{ ts(reportDetail.monitoringStoppedTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.readOnlyBadge')">{{ reportDetail.readOnlyCollection ? $t('commissioning.issues.yes') : $t('commissioning.issues.no') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('commissioning.reports.hash')" :span="3"><code>{{ reportDetail.contentHash }}</code></el-descriptions-item>
        </el-descriptions>

        <h3 class="section-title">{{ $t('commissioning.reports.categories') }}</h3>
        <el-table :data="reportDetail.categories ?? []" size="small" border>
          <el-table-column :label="$t('commissioning.overview.colCategory')" min-width="120">
            <template #default="{ row }">{{ catLabel(row.key) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.overview.colTotal')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.total) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.taskStatus.passed')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.passed) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.taskStatus.failed')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.failed) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.taskStatus.warning')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.warning) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.taskStatus.unverified')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.unverified) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.taskStatus.pending')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.pending) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.taskStatus.blocked')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.blocked) }}</template>
          </el-table-column>
          <el-table-column :label="$t('commissioning.taskStatus.waived')" width="70" align="center">
            <template #default="{ row }">{{ n(row.counts?.waived) }}</template>
          </el-table-column>
        </el-table>

        <h3 class="section-title">{{ $t('commissioning.reports.points') }}</h3>
        <div class="stat-grid">
          <div class="stat-card">
            <div class="stat-title">{{ $t('commissioning.overview.points') }}</div>
            <div class="stat-value small">{{ n(reportDetail.points?.total) }}</div>
            <div class="stat-sub">{{ $t('commissioning.reports.pointsStateSub', [n(reportDetail.points?.verified), n(reportDetail.points?.unverified), n(reportDetail.points?.unmapped)]) }}</div>
          </div>
          <div class="stat-card">
            <div class="stat-title">{{ $t('commissioning.reports.manuallyConfirmed') }}</div>
            <div class="stat-value small">{{ n(reportDetail.points?.manuallyConfirmed) }}</div>
          </div>
          <div class="stat-card">
            <div class="stat-title">{{ $t('commissioning.reports.validChanges') }}</div>
            <div class="stat-value small">{{ n(reportDetail.points?.validChanges) }}</div>
            <div class="stat-sub">{{ $t('commissioning.reports.samplesSub', [n(reportDetail.points?.totalSamples)]) }}</div>
          </div>
          <div class="stat-card">
            <div class="stat-title">{{ $t('commissioning.overview.issues') }}</div>
            <div class="stat-value small">{{ n(reportDetail.issueSummary?.total) }}</div>
            <div class="stat-sub">{{ $t('commissioning.reports.issuesSub', [n(reportDetail.issueSummary?.active), n(reportDetail.issueSummary?.verified), n(reportDetail.issueSummary?.closed)]) }}</div>
          </div>
        </div>

        <template v-if="reportDetail.bottleneck?.station">
          <h3 class="section-title">{{ $t('commissioning.overview.bottleneckTitle') }}</h3>
          <p class="muted">
            {{ $t('commissioning.overview.bottleneckSub', [fmtMs(reportDetail.bottleneck.cycleMs), fmtMs(reportDetail.bottleneck.taktTargetMs), fmtPct(reportDetail.bottleneck.loadRatio)]) }}
          </p>
        </template>
        <p v-if="reportDetail.acceptance" class="muted">
          {{ $t('commissioning.reports.acceptanceLine', [phaseLabel(reportDetail.acceptance.phase), reportDetail.acceptance.acceptanceReportId ?? '-', reportDetail.acceptance.acceptanceResultText ?? '-']) }}
        </p>
        <p class="muted tiny">{{ $t('commissioning.reports.checklistHint') }}</p>
      </template>
      <template #footer>
        <el-button type="primary" @click="reportVisible = false">{{ $t('commissioning.actions.close') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Document, Plus, Refresh, VideoPause, VideoPlay } from '@element-plus/icons-vue'
import { errorMessage } from '../api/http'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { downloadBlob, formatTime } from '../utils'
import { tr } from '../i18n'
import {
  COMMISSIONING_CATEGORIES,
  COMMISSIONING_IMPORT_KINDS,
  commissioningApi,
  type CommissioningAcceptancePhase,
  type CommissioningBottleneckView,
  type CommissioningCategoryKey,
  type CommissioningExportFormat,
  type CommissioningImportKind,
  type CommissioningImportRequest,
  type CommissioningImportResult,
  type CommissioningIssueRecord,
  type CommissioningParsedImport,
  type CommissioningPointRecord,
  type CommissioningReport,
  type CommissioningReportSummary,
  type CommissioningSessionDetail,
  type CommissioningSessionSummary,
  type CommissioningTaskConfirmResult,
  type CommissioningTaskRecord,
  type CommissioningTemplateColumn
} from '../api/commissioning'

type TagType = 'success' | 'warning' | 'danger' | 'info' | 'primary'
type IssueMode = 'rectify' | 'verify' | 'close'

interface CategoryRow {
  key: CommissioningCategoryKey
  total: number
  passed: number
  failed: number
  warning: number
  unverified: number
  pending: number
  blocked: number
  waived: number
}

const router = useRouter()
const auth = useAuthStore()
const canConfigure = computed(() => can(auth.user, 'Configure'))

const loading = ref(false)
const busy = ref(false)
const error = ref('')
const actionError = ref('')

const catalog = ref<CommissioningTemplateColumn[]>([])
const sessions = ref<CommissioningSessionSummary[]>([])
const sessionId = ref('')
const detail = ref<CommissioningSessionDetail | null>(null)
const tab = ref('overview')

const categories = COMMISSIONING_CATEGORIES
const importKinds = COMMISSIONING_IMPORT_KINDS
const taskStatuses = ['pending', 'unverified', 'passed', 'warning', 'failed', 'blocked', 'waived']
const verificationStates = ['verified', 'unverified', 'manually-confirmed', 'unmapped']
const issueStatuses = ['open', 'rectified', 'verified', 'reopened', 'closed']
const pageSize = 50

const summary = computed<CommissioningSessionSummary | null>(() => detail.value?.summary ?? null)
const tasks = computed<CommissioningTaskRecord[]>(() => detail.value?.tasks ?? [])
const points = computed<CommissioningPointRecord[]>(() => detail.value?.points ?? [])
const issues = computed<CommissioningIssueRecord[]>(() => detail.value?.issues ?? [])
const bottleneck = computed<CommissioningBottleneckView | null>(() => detail.value?.bottleneck ?? null)
const acceptanceView = computed(() => detail.value?.acceptance ?? null)

const sessionMeta = computed(() => {
  const s = summary.value
  if (!s) return ''
  return tr('commissioning.sessionMeta', [s.createdBy ?? '-', ts(s.createdTs), ts(s.lastEvaluatedTs), s.configVersion ?? '-'])
})

// ----- overview -----
const categoryRows = computed<CategoryRow[]>(() => categories.map(key => {
  const row: CategoryRow = { key, total: 0, passed: 0, failed: 0, warning: 0, unverified: 0, pending: 0, blocked: 0, waived: 0 }
  for (const item of tasks.value) {
    if (item.category !== key) continue
    row.total++
    switch (item.status) {
      case 'passed': row.passed++; break
      case 'failed': row.failed++; break
      case 'warning': row.warning++; break
      case 'unverified': row.unverified++; break
      case 'pending': row.pending++; break
      case 'blocked': row.blocked++; break
      case 'waived': row.waived++; break
      default: break
    }
  }
  return row
}))

// ----- tasks -----
const taskCategory = ref('all')
const taskStatus = ref('all')
const filteredTasks = computed(() => tasks.value.filter(t =>
  (taskCategory.value === 'all' || t.category === taskCategory.value) &&
  (taskStatus.value === 'all' || t.status === taskStatus.value)))
const taskPage = ref(1)
const pagedTasks = computed(() => filteredTasks.value.slice((taskPage.value - 1) * pageSize, taskPage.value * pageSize))
watch([taskCategory, taskStatus], () => { taskPage.value = 1 })

const confirmVisible = ref(false)
const confirmTarget = ref<CommissioningTaskRecord | null>(null)
const confirmError = ref('')
const confirmForm = reactive<{ result: CommissioningTaskConfirmResult; note: string }>({ result: 'pass', note: '' })

// ----- points -----
const pointFilter = ref('all')
const pointKeyword = ref('')
const pointPage = ref(1)
const fileInput = ref<HTMLInputElement | null>(null)

const filteredPoints = computed(() => {
  const kw = pointKeyword.value.trim().toLowerCase()
  return points.value.filter(p => {
    if (pointFilter.value !== 'all' && p.verification !== pointFilter.value) return false
    if (!kw) return true
    return [p.code, p.name, p.key, p.device, p.station, p.address, p.tagName]
      .some(v => (v ?? '').toLowerCase().includes(kw))
  })
})
const pagedPoints = computed(() => filteredPoints.value.slice((pointPage.value - 1) * pageSize, pointPage.value * pageSize))
watch([pointFilter, pointKeyword], () => { pointPage.value = 1 })

const remapVisible = ref(false)
const remapTarget = ref<CommissioningPointRecord | null>(null)
const remapTagId = ref<number | undefined>(undefined)
const remapError = ref('')

// ----- issues -----
const issueStatusFilter = ref('all')
const issueCategoryFilter = ref('all')
const issueSeverityFilter = ref('all')
const filteredIssues = computed(() => issues.value.filter(i =>
  (issueStatusFilter.value === 'all' || i.status === issueStatusFilter.value) &&
  (issueCategoryFilter.value === 'all' || i.category === issueCategoryFilter.value) &&
  (issueSeverityFilter.value === 'all' || i.severity === issueSeverityFilter.value)))
const issuePage = ref(1)
const pagedIssues = computed(() => filteredIssues.value.slice((issuePage.value - 1) * pageSize, issuePage.value * pageSize))
watch([issueStatusFilter, issueCategoryFilter, issueSeverityFilter], () => { issuePage.value = 1 })

const issueVisible = ref(false)
const issueTarget = ref<CommissioningIssueRecord | null>(null)
const issueMode = ref<IssueMode>('rectify')
const issueNote = ref('')
const resetObservation = ref(true)
const issueError = ref('')
const issueDialogTitle = computed(() => tr(`commissioning.issues.title.${issueMode.value}`))
const issueNoteLabel = computed(() => tr(`commissioning.issues.noteLabel.${issueMode.value}`))
const issueNotePlaceholder = computed(() => tr(`commissioning.issues.notePlaceholder.${issueMode.value}`))

// ----- imports -----
const importKind = ref<CommissioningImportKind>('io')
const selectedFile = ref<File | null>(null)
const preview = ref<CommissioningParsedImport | null>(null)
const importResult = ref<CommissioningImportResult | null>(null)
const selectedTemplate = computed(() => catalog.value.find(t => t.kind === importKind.value) ?? null)
const importResultText = computed(() => {
  const r = importResult.value
  if (!r) return ''
  return tr('commissioning.imports.resultSummary', [
    r.batch?.id ?? '-', n(r.batch?.acceptedCount), n(r.batch?.rejectedCount), n(r.tasksGenerated), n(r.pointsTotal),
    n(r.pointsMapped), n(r.pointsUnmapped), n(r.actionsTotal), n(r.actionsBlocked), n(r.issuesOpen)
  ])
})

// ----- reports -----
const reports = ref<CommissioningReportSummary[]>([])
const reportVisible = ref(false)
const reportDetail = ref<CommissioningReport | null>(null)

// ----- acceptance -----
const acceptanceForm = reactive<{ phase: CommissioningAcceptancePhase; reportId: string; note: string }>({
  phase: 'fat',
  reportId: '',
  note: ''
})

// ----- session dialog -----
const createVisible = ref(false)
const createError = ref('')
const createForm = reactive({ name: '', note: '' })

// ----- polling -----
let pollTimer: number | undefined

function syncPolling(): void {
  const active = detail.value?.summary?.status === 'monitoring'
  if (active && pollTimer === undefined) {
    pollTimer = window.setInterval(() => { if (!busy.value && !loading.value) void loadDetail(true) }, 3000)
  } else if (!active && pollTimer !== undefined) {
    window.clearInterval(pollTimer)
    pollTimer = undefined
  }
}
watch(() => detail.value?.summary?.status, () => { syncPolling() })
onBeforeUnmount(() => { if (pollTimer !== undefined) window.clearInterval(pollTimer) })

// ----- formatting & labels -----
function optNum(v: number | string | null | undefined): number | null {
  if (v == null || v === '') return null
  const x = Number(v)
  return Number.isNaN(x) ? null : x
}
function n(v: number | string | null | undefined): number {
  return optNum(v) ?? 0
}
function ts(v: number | string | null | undefined): string {
  const x = optNum(v)
  return x == null ? '-' : formatTime(x)
}
function valText(v: number | string | null | undefined): string {
  if (v == null || v === '') return '-'
  const x = Number(v)
  if (Number.isNaN(x)) return String(v)
  return Number.isInteger(x) ? String(x) : String(Number(x.toFixed(4)))
}
function fmtMs(v: number | string | null | undefined): string {
  const x = optNum(v)
  return x == null ? '-' : `${Math.round(x).toLocaleString()} ms`
}
function fmtPct(v: number | string | null | undefined): string {
  const x = optNum(v)
  return x == null ? '-' : `${(x * 100).toFixed(1)}%`
}
function entriesOf(obj: Record<string, number | string> | null | undefined): [string, string][] {
  if (!obj) return []
  return Object.entries(obj).map(([k, val]) => [k, typeof val === 'number' ? String(Number(val.toFixed(3))) : String(val)])
}
function camel(s: string): string {
  return s.replace(/-(\w)/g, (_, c: string) => c.toUpperCase())
}

function catLabel(key?: string): string {
  return key ? tr(`commissioning.cat.${key}`) : '-'
}
function catDesc(key?: string): string {
  return key ? tr(`commissioning.catDesc.${key}`) : ''
}
function sessionStatusText(status?: string): string {
  return status ? tr(`commissioning.sessionStatus.${camel(status)}`) : '-'
}
function taskStatusText(status?: string): string {
  return status ? tr(`commissioning.taskStatus.${camel(status)}`) : '-'
}
function verificationText(status?: string): string {
  return status ? tr(`commissioning.pointVerification.${camel(status)}`) : '-'
}
function mappingText(status?: string): string {
  if (status === 'unmapped') return tr('commissioning.points.mappingUnmapped')
  if (status === 'mapped') return tr('commissioning.points.mappingMapped')
  return '-'
}
function issueStatusText(status?: string): string {
  return status ? tr(`commissioning.issueStatus.${camel(status)}`) : '-'
}
function reportResultText(result?: string): string {
  return result ? tr(`commissioning.reportResult.${camel(result)}`) : '-'
}
function severityText(severity?: string): string {
  if (severity === 'error') return tr('commissioning.severity.error')
  if (severity === 'warning') return tr('commissioning.severity.warning')
  return tr('commissioning.severity.info')
}
function manualResultText(result?: string): string {
  return result ? tr(`commissioning.manualResult.${camel(result)}`) : '-'
}
function verifyResultText(result?: string): string {
  return result ? tr(`commissioning.verifyResult.${camel(result)}`) : '-'
}
function importKindLabel(kind?: string): string {
  return kind ? tr(`commissioning.importKind.${kind}`) : '-'
}
function phaseLabel(phase?: string | null): string {
  if (phase === 'fat') return tr('commissioning.acceptance.phaseFat')
  if (phase === 'sat') return tr('commissioning.acceptance.phaseSat')
  return '-'
}

function sessionStatusTag(status?: string): TagType {
  if (status === 'monitoring') return 'success'
  if (status === 'stopped') return 'warning'
  return 'info'
}
function taskStatusTag(status?: string): TagType {
  switch (status) {
    case 'passed': return 'success'
    case 'failed':
    case 'blocked': return 'danger'
    case 'warning': return 'warning'
    default: return 'info'
  }
}
function verificationTag(status?: string): TagType {
  switch (status) {
    case 'verified': return 'success'
    case 'manually-confirmed': return 'primary'
    case 'unverified': return 'warning'
    case 'unmapped': return 'danger'
    default: return 'info'
  }
}
function issueStatusTag(status?: string): TagType {
  switch (status) {
    case 'open':
    case 'reopened': return 'danger'
    case 'rectified': return 'warning'
    case 'verified': return 'success'
    default: return 'info'
  }
}
function reportResultTag(result?: string): TagType {
  switch (result) {
    case 'pass': return 'success'
    case 'warning': return 'warning'
    case 'fail': return 'danger'
    default: return 'info'
  }
}
function severityTag(severity?: string): TagType {
  if (severity === 'error') return 'danger'
  if (severity === 'warning') return 'warning'
  return 'info'
}
function verifyResultTag(result?: string): TagType {
  if (result === 'passed') return 'success'
  if (result === 'failed') return 'danger'
  return 'info'
}
function phaseTag(phase?: string | null): TagType {
  return phase === 'sat' ? 'success' : 'warning'
}

// ----- loading -----
async function loadDetail(quiet = false): Promise<void> {
  const id = sessionId.value
  if (!id) {
    detail.value = null
    return
  }
  if (!quiet) loading.value = true
  try {
    const data = await commissioningApi.session(id)
    if (sessionId.value !== id) return
    detail.value = data
    if (!quiet) error.value = ''
  } catch (e) {
    if (!quiet && sessionId.value === id) error.value = errorMessage(e)
  } finally {
    if (!quiet) loading.value = false
  }
}

async function loadReports(): Promise<void> {
  const id = sessionId.value
  if (!id) {
    reports.value = []
    return
  }
  try {
    const list = await commissioningApi.reports(id)
    if (sessionId.value === id) reports.value = list
  } catch (e) {
    actionError.value = errorMessage(e)
  }
}

async function loadSessions(preferId?: string): Promise<void> {
  loading.value = true
  try {
    const list = await commissioningApi.sessions()
    sessions.value = list
    if (preferId && list.some(s => s.id === preferId)) sessionId.value = preferId
    else if (!sessionId.value || !list.some(s => s.id === sessionId.value)) sessionId.value = list[0]?.id ?? ''
    error.value = ''
    await loadDetail(true)
    if (tab.value === 'reports') await loadReports()
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}

async function refreshAll(): Promise<void> {
  actionError.value = ''
  await loadSessions(sessionId.value || undefined)
}

async function onSessionChange(): Promise<void> {
  actionError.value = ''
  taskCategory.value = 'all'
  taskStatus.value = 'all'
  pointFilter.value = 'all'
  pointKeyword.value = ''
  pointPage.value = 1
  issueStatusFilter.value = 'all'
  issueCategoryFilter.value = 'all'
  issueSeverityFilter.value = 'all'
  preview.value = null
  importResult.value = null
  selectedFile.value = null
  reports.value = []
  await loadDetail()
  if (tab.value === 'reports') await loadReports()
}

function onTabChange(name: string | number): void {
  if (name === 'reports') void loadReports()
}

// ----- session create -----
function openCreate(): void {
  createForm.name = ''
  createForm.note = ''
  createError.value = ''
  createVisible.value = true
}

async function submitCreate(): Promise<void> {
  const name = createForm.name.trim()
  if (!name) {
    createError.value = tr('commissioning.session.nameRequired')
    return
  }
  busy.value = true
  createError.value = ''
  try {
    const created = await commissioningApi.createSession({ name, note: createForm.note.trim() || null })
    createVisible.value = false
    ElMessage.success(tr('commissioning.session.created'))
    await loadSessions(created.id)
  } catch (e) {
    createError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

// ----- monitoring -----
async function startMonitor(): Promise<void> {
  const id = sessionId.value
  if (!id) return
  busy.value = true
  actionError.value = ''
  try {
    await commissioningApi.startMonitor(id)
    ElMessage.success(tr('commissioning.actions.startDone'))
    await loadDetail(true)
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

async function stopMonitor(): Promise<void> {
  const id = sessionId.value
  if (!id) return
  busy.value = true
  actionError.value = ''
  try {
    await commissioningApi.stopMonitor(id)
    ElMessage.success(tr('commissioning.actions.stopDone'))
    await loadDetail(true)
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

async function evaluateNow(): Promise<void> {
  const id = sessionId.value
  if (!id) return
  busy.value = true
  actionError.value = ''
  try {
    await commissioningApi.evaluate(id)
    ElMessage.success(tr('commissioning.actions.evaluateDone'))
    await loadDetail(true)
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

// ----- tasks -----
function openCategory(key: string): void {
  taskCategory.value = key
  taskStatus.value = 'all'
  tab.value = 'tasks'
}

function openConfirm(row: CommissioningTaskRecord, result: CommissioningTaskConfirmResult): void {
  confirmTarget.value = row
  confirmForm.result = result
  confirmForm.note = ''
  confirmError.value = ''
  confirmVisible.value = true
}

async function submitConfirm(): Promise<void> {
  const target = confirmTarget.value
  const id = sessionId.value
  if (!target?.key || !id) return
  busy.value = true
  confirmError.value = ''
  try {
    await commissioningApi.confirmTask(id, { taskKey: target.key, result: confirmForm.result, note: confirmForm.note.trim() || null })
    confirmVisible.value = false
    ElMessage.success(tr('commissioning.tasks.confirmSaved'))
    await loadDetail(true)
  } catch (e) {
    confirmError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

// ----- points -----
function openRemap(row: CommissioningPointRecord): void {
  remapTarget.value = row
  const current = optNum(row.tagId)
  remapTagId.value = current == null ? undefined : current
  remapError.value = ''
  remapVisible.value = true
}

async function submitRemap(): Promise<void> {
  const target = remapTarget.value
  const id = sessionId.value
  if (!target?.key || !id) return
  const tagId = remapTagId.value
  if (tagId == null || !Number.isInteger(tagId) || tagId < 1) {
    remapError.value = tr('commissioning.points.tagIdInvalid')
    return
  }
  busy.value = true
  remapError.value = ''
  try {
    await commissioningApi.remapPoint(id, { pointKey: target.key, tagId })
    remapVisible.value = false
    ElMessage.success(tr('commissioning.points.mappingSaved'))
    await loadDetail(true)
  } catch (e) {
    remapError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

// ----- issues -----
function openIssue(row: CommissioningIssueRecord, mode: IssueMode): void {
  issueTarget.value = row
  issueMode.value = mode
  issueNote.value = ''
  resetObservation.value = true
  issueError.value = ''
  issueVisible.value = true
}

async function submitIssue(): Promise<void> {
  const target = issueTarget.value
  const id = sessionId.value
  if (!target?.id || !id) return
  const note = issueNote.value.trim()
  if (issueMode.value !== 'verify' && !note) {
    issueError.value = tr('commissioning.issues.noteRequired')
    return
  }
  busy.value = true
  issueError.value = ''
  try {
    if (issueMode.value === 'rectify') {
      const updated = await commissioningApi.rectifyIssue(id, target.id, note)
      ElMessage.success(tr('commissioning.issues.rectifyDone', [issueStatusText(updated.status)]))
    } else if (issueMode.value === 'verify') {
      const updated = await commissioningApi.verifyIssue(id, target.id, { note: note || null, resetObservation: resetObservation.value })
      const history = updated.verifications ?? []
      const result = history.length ? history[history.length - 1].result : ''
      const text = tr('commissioning.issues.verifyDone', [verifyResultText(result), issueStatusText(updated.status)])
      if (result === 'failed') ElMessage.warning(text)
      else ElMessage.success(text)
    } else {
      const updated = await commissioningApi.closeIssue(id, target.id, note)
      ElMessage.success(tr('commissioning.issues.closeDone', [issueStatusText(updated.status)]))
    }
    issueVisible.value = false
    await loadDetail(true)
  } catch (e) {
    issueError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

// ----- imports -----
function onImportKindChange(): void {
  preview.value = null
  importResult.value = null
}

function onFileChange(event: Event): void {
  const input = event.target as HTMLInputElement
  selectedFile.value = input.files && input.files.length ? input.files[0] : null
  preview.value = null
  importResult.value = null
  input.value = ''
}

function bytesToBase64(bytes: Uint8Array): string {
  let binary = ''
  const chunk = 0x8000
  for (let i = 0; i < bytes.length; i += chunk) {
    const end = Math.min(i + chunk, bytes.length)
    for (let j = i; j < end; j++) binary += String.fromCharCode(bytes[j])
  }
  return btoa(binary)
}

async function buildImportRequest(): Promise<CommissioningImportRequest | null> {
  const file = selectedFile.value
  if (!file) return null
  const lower = file.name.toLowerCase()
  if (lower.endsWith('.xlsx') || lower.endsWith('.xlsm')) {
    const buffer = await file.arrayBuffer()
    return { kind: importKind.value, fileName: file.name, contentBase64: bytesToBase64(new Uint8Array(buffer)) }
  }
  return { kind: importKind.value, fileName: file.name, text: await file.text() }
}

async function doPreview(): Promise<void> {
  const id = sessionId.value
  if (!id) return
  actionError.value = ''
  if (!selectedFile.value) {
    actionError.value = tr('commissioning.imports.noFile')
    return
  }
  busy.value = true
  importResult.value = null
  try {
    const payload = await buildImportRequest()
    if (!payload) return
    preview.value = await commissioningApi.previewImport(id, payload)
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

async function doImport(): Promise<void> {
  const id = sessionId.value
  if (!id) return
  actionError.value = ''
  if (!selectedFile.value) {
    actionError.value = tr('commissioning.imports.noFile')
    return
  }
  busy.value = true
  try {
    const payload = await buildImportRequest()
    if (!payload) return
    importResult.value = await commissioningApi.importFile(id, payload)
    preview.value = null
    selectedFile.value = null
    ElMessage.success(tr('commissioning.imports.imported'))
    await loadDetail(true)
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

// ----- reports -----
async function generateReport(): Promise<void> {
  const id = sessionId.value
  if (!id) return
  busy.value = true
  actionError.value = ''
  try {
    const report = await commissioningApi.generateReport(id)
    ElMessage.success(tr('commissioning.reports.reportGenerated', [report.id ?? '-', reportResultText(report.result)]))
    await loadDetail(true)
    tab.value = 'reports'
    await loadReports()
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

async function openReport(row: CommissioningReportSummary): Promise<void> {
  if (!row.id) return
  busy.value = true
  actionError.value = ''
  try {
    reportDetail.value = await commissioningApi.report(row.id)
    reportVisible.value = true
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

async function downloadReport(row: CommissioningReportSummary, format: CommissioningExportFormat): Promise<void> {
  if (!row.id) return
  busy.value = true
  actionError.value = ''
  try {
    const blob = await commissioningApi.exportReport(row.id, format)
    downloadBlob(blob, `commissioning-report-${row.id}.${format}`)
    ElMessage.success(tr('commissioning.reports.downloaded'))
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

// ----- acceptance -----
async function submitAcceptance(): Promise<void> {
  const id = sessionId.value
  if (!id) return
  busy.value = true
  actionError.value = ''
  try {
    const link = await commissioningApi.linkAcceptance(id, {
      phase: acceptanceForm.phase,
      acceptanceReportId: acceptanceForm.reportId.trim() || null,
      note: acceptanceForm.note.trim() || null
    })
    await loadDetail(true)
    ElMessage.success(tr('commissioning.acceptance.linked', [phaseLabel(link.phase), link.acceptanceResultText ?? link.acceptanceStatus ?? '-']))
  } catch (e) {
    actionError.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

function goAcceptance(): void {
  void router.push('/acceptance')
}

onMounted(async () => {
  await loadSessions()
  try {
    catalog.value = (await commissioningApi.catalog()).templates ?? []
  } catch {
    catalog.value = []
  }
})
</script>

<style scoped>
.page-title { margin: 0 0 4px; font-size: 18px; }
.mt8 { margin-top: 8px; }
.session-select { width: 280px; }
.option-meta { float: right; margin-left: 16px; color: var(--el-text-color-secondary); font-size: 12px; }
.hidden-file { display: none; }
.session-bar { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px; margin: 12px 0 4px; padding: 10px 12px; border: 1px solid var(--el-border-color-lighter); border-radius: 8px; background: var(--el-fill-color-lighter); }
.session-head { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.session-name { font-size: 15px; }
.session-actions { display: flex; flex-wrap: wrap; gap: 8px; }
.live-hint { color: var(--el-color-success); font-size: 12px; }
.stat-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: 12px; margin: 10px 0 4px; }
.stat-card { border: 1px solid var(--el-border-color-lighter); border-radius: 8px; padding: 10px 12px; background: var(--el-bg-color); }
.stat-title { color: var(--el-text-color-secondary); font-size: 12px; }
.stat-value { font-size: 24px; font-weight: 600; line-height: 1.4; }
.stat-value.small { font-size: 16px; }
.stat-sub { color: var(--el-text-color-secondary); font-size: 12px; line-height: 1.5; }
.section-title { margin: 16px 0 8px; font-size: 14px; font-weight: 600; }
.clickable-table :deep(.el-table__row) { cursor: pointer; }
.filter-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-bottom: 8px; }
.filter-select { width: 170px; }
.filter-input { width: 250px; }
.file-name { font-size: 13px; color: var(--el-text-color-regular); max-width: 260px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.expand-body { display: flex; flex-direction: column; gap: 8px; padding: 4px 12px 8px; }
.expand-block { display: flex; flex-direction: column; gap: 4px; }
.expand-title { font-weight: 600; font-size: 12px; color: var(--el-text-color-secondary); margin-top: 6px; }
.finding-list { margin: 0; padding-left: 0; list-style: none; display: flex; flex-direction: column; gap: 4px; font-size: 12px; }
.finding-list li { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.kv-grid { display: flex; flex-wrap: wrap; gap: 4px 16px; font-size: 12px; color: var(--el-text-color-regular); }
.cell-main { font-weight: 500; }
.ok-text { color: var(--el-color-success); }
.pager { display: flex; justify-content: flex-end; margin-top: 10px; }
.template-box { border: 1px solid var(--el-border-color-lighter); border-radius: 8px; padding: 10px 12px; margin-bottom: 10px; }
.template-desc { font-size: 13px; margin-bottom: 6px; }
.template-sample { display: flex; flex-direction: column; gap: 4px; font-size: 12px; margin-bottom: 8px; word-break: break-all; }
.result-box { margin: 10px 0; }
.acceptance-body { display: flex; flex-direction: column; gap: 4px; }
.link-form { margin-top: 12px; max-width: 720px; }
.phase-select { width: 220px; }
.acceptance-footer { margin-top: 8px; }
.tag-id-input { width: 180px; margin-right: 8px; }
</style>