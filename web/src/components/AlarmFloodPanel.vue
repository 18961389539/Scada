<template>
  <div class="flood-panel" data-test="af-panel">
    <div class="toolbar wrap">
      <el-date-picker
        v-model="range" type="datetimerange" :start-placeholder="$t('alarmFlood.from')" :end-placeholder="$t('alarmFlood.to')"
        :aria-label="$t('common.timeRange')" style="width: 340px" data-test="af-range" />
      <el-select v-model="deviceId" clearable filterable :value-on-clear="null" :aria-label="$t('alarmFlood.device')" :placeholder="$t('alarmFlood.allDevices')" style="width: 180px" data-test="af-device">
        <el-option v-for="d in devices" :key="d.id" :value="d.id" :label="d.name" />
      </el-select>
      <el-input v-model="groupId" clearable :aria-label="$t('alarmFlood.groupId')" :placeholder="$t('alarmFlood.groupId')" style="width: 140px" data-test="af-group" />
      <span class="tiny muted">{{ $t('alarmFlood.window') }}</span>
      <el-input-number v-model="windowMinutes" :min="1" :max="120" :step="1" controls-position="right" style="width: 110px" data-test="af-window" />
      <el-checkbox v-model="includeSimulated" data-test="af-simulated">{{ $t('alarmFlood.includeSimulated') }}</el-checkbox>
      <el-button type="primary" :icon="Search" :loading="loading" data-test="af-query" @click="load">{{ $t('alarmFlood.query') }}</el-button>
      <span class="spacer" />
      <el-button v-if="canConfigure" :loading="depsLoading" data-test="af-open-deps" @click="openDeps">{{ $t('alarmFlood.dependencies') }}</el-button>
      <el-button v-if="canConfigure" :loading="knowledgeLoading" data-test="af-open-knowledge" @click="openKnowledge">{{ $t('alarmFlood.knowledge') }}</el-button>
    </div>

    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="note" data-test="af-error" />
    <el-alert v-if="report?.truncated" type="warning" :closable="false" show-icon class="note" data-test="af-truncated" :title="$t('alarmFlood.truncated', [report.loadedEvents])" />
    <p v-if="report" class="tiny muted" data-test="af-context">{{ $t('alarmFlood.context', [formatTime(report.from), formatTime(report.to), report.windowMinutes, report.floodThreshold, report.chatterWindowSec]) }}</p>

    <template v-if="report">
      <div class="cards" data-test="af-summary">
        <div class="card" data-test="af-kpi-total"><div class="value">{{ report.summary.totalEvents }}</div><div class="label">{{ $t('alarmFlood.kpiTotal', [report.summary.groupCount]) }}</div></div>
        <div class="card" :class="{ warn: report.summary.floodGroupCount > 0 }" data-test="af-kpi-flood"><div class="value">{{ report.summary.floodGroupCount }}</div><div class="label">{{ $t('alarmFlood.kpiFloodGroups') }}</div></div>
        <div class="card" data-test="af-kpi-root"><div class="value">{{ report.summary.rootCauseCandidateCount }} / {{ report.summary.derivedCount }}</div><div class="label">{{ $t('alarmFlood.kpiRootDerived') }}</div></div>
        <div class="card" :class="{ bad: report.summary.criticalEvents > 0 }" data-test="af-kpi-critical"><div class="value">{{ report.summary.criticalEvents }}</div><div class="label">{{ $t('alarmFlood.kpiCritical', [report.summary.suppressedEvents]) }}</div></div>
        <div class="card" data-test="af-kpi-chatter"><div class="value">{{ report.summary.chatteringSources }}</div><div class="label">{{ $t('alarmFlood.kpiChatter', [report.summary.chatteringEvents]) }}</div></div>
        <div class="card" data-test="af-kpi-downtime"><div class="value">{{ fmtDuration(report.summary.groupDowntimeMs) }}</div><div class="label">{{ $t('alarmFlood.kpiDowntime', [report.summary.openEvents]) }}</div></div>
      </div>

      <el-tabs v-model="subTab" class="tabs">
        <el-tab-pane :label="$t('alarmFlood.tabRootCause', [report.groups.length])" name="root">
          <div class="tiny muted">{{ $t('alarmFlood.rootHint') }}</div>
          <el-table :data="report.groups" size="small" :empty-text="$t('alarmFlood.none')" highlight-current-row :row-class-name="groupRowClass" data-test="af-groups" @row-click="selectGroup">
            <el-table-column :label="$t('alarmFlood.start')" width="165" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
            <el-table-column :label="$t('alarmFlood.primaryRootCause')" min-width="220" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag v-if="row.isFlood" type="danger" size="small" style="margin-right: 4px">{{ $t('alarmFlood.floodTag') }}</el-tag>
                <el-tag v-if="row.criticalCount > 0" type="danger" effect="plain" size="small" style="margin-right: 4px">{{ $t('alarmFlood.criticalTag') }}</el-tag>
                <span>{{ row.primaryRootCauseMessage }}</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('alarmFlood.device')" width="160" show-overflow-tooltip><template #default="{ row }">{{ row.primaryRootCauseDeviceName || (row.primaryRootCauseDeviceId ? '#' + row.primaryRootCauseDeviceId : '—') }}</template></el-table-column>
            <el-table-column :label="$t('alarmFlood.priority')" width="90" show-overflow-tooltip><template #default="{ row }"><el-tag :type="levelType(row.primaryRootCauseLevel)" size="small">{{ levelLabel(row.primaryRootCauseLevel) }}</el-tag></template></el-table-column>
            <el-table-column :label="$t('alarmFlood.basisLabel')" width="130" show-overflow-tooltip><template #default="{ row }">{{ basisLabel(row.rootCauseBasis) }}</template></el-table-column>
            <el-table-column prop="eventCount" :label="$t('alarmFlood.count')" width="70" align="right" show-overflow-tooltip />
            <el-table-column prop="rootCauseCandidateCount" :label="$t('alarmFlood.rootCount')" width="80" align="right" show-overflow-tooltip />
            <el-table-column prop="derivedCount" :label="$t('alarmFlood.derivedCount')" width="80" align="right" show-overflow-tooltip />
            <el-table-column prop="suppressedCount" :label="$t('alarmFlood.suppressedCount')" width="90" align="right" show-overflow-tooltip />
            <el-table-column :label="$t('alarmFlood.downtime')" width="110" align="right" show-overflow-tooltip><template #default="{ row }">{{ fmtDuration(row.downtimeMs) }}</template></el-table-column>
            <el-table-column width="90" fixed="right">
              <template #default="{ row }">
                <el-button link type="primary" size="small" data-test="af-select-group" @click.stop="selectGroup(row)">{{ $t('alarmFlood.view') }}</el-button>
              </template>
            </el-table-column>
          </el-table>

          <div v-if="selectedGroup" class="root-card" data-test="af-root-cause">
            <h4>{{ $t('alarmFlood.possibleRootCause') }}</h4>
            <el-alert type="warning" :closable="false" show-icon data-test="af-root-alert">
              <template #title>
                <b>{{ selectedGroup.primaryRootCauseMessage }}</b>
                <span class="tiny muted" style="margin-left: 8px">{{ selectedGroup.groupId }}</span>
              </template>
            </el-alert>
            <div class="detail-grid">
              <div><span class="tiny muted">{{ $t('alarmFlood.rootDevice') }}</span> {{ selectedGroup.primaryRootCauseDeviceName || (selectedGroup.primaryRootCauseDeviceId ? '#' + selectedGroup.primaryRootCauseDeviceId : '—') }}</div>
              <div><span class="tiny muted">{{ $t('alarmFlood.priority') }}</span> <el-tag :type="levelType(selectedGroup.primaryRootCauseLevel)" size="small">{{ levelLabel(selectedGroup.primaryRootCauseLevel) }}</el-tag></div>
              <div><span class="tiny muted">{{ $t('alarmFlood.basisLabel') }}</span> {{ basisLabel(selectedGroup.rootCauseBasis) }}</div>
              <div><span class="tiny muted">{{ $t('alarmFlood.start') }}</span> {{ formatTime(selectedGroup.startTs) }}</div>
              <div><span class="tiny muted">{{ $t('alarmFlood.downtime') }}</span> {{ fmtDuration(selectedGroup.downtimeMs) }}<span v-if="selectedGroup.ongoing" class="tiny muted"> · {{ $t('alarmFlood.ongoing') }}</span></div>
              <div><span class="tiny muted">{{ $t('alarmFlood.count') }}</span> {{ selectedGroup.eventCount }} ({{ selectedGroup.rootCauseCandidateCount }} / {{ selectedGroup.derivedCount }})</div>
            </div>

            <h5>{{ $t('alarmFlood.causalChain') }}</h5>
            <div class="chain" data-test="af-chain">
              <template v-for="(ev, idx) in chainEvents" :key="ev.id">
                <el-tag :type="ev.primaryRootCause ? 'danger' : 'info'" size="small" effect="plain">
                  {{ ev.message }}<span v-if="ev.deviceName"> · {{ ev.deviceName }}</span>
                </el-tag>
                <span v-if="idx < chainEvents.length - 1" class="arrow">→</span>
              </template>
            </div>

            <h5>{{ $t('alarmFlood.adviceTitle') }}</h5>
            <div v-if="primaryRootEvent?.advice.length" class="advice-list">
              <div v-for="(a, idx) in primaryRootEvent.advice" :key="idx" class="advice-item" data-test="af-advice">
                <el-tag size="small" :type="a.source === 'knowledge' ? 'success' : a.source === 'workOrder' ? 'warning' : 'info'">{{ adviceSourceLabel(a.source) }}</el-tag>
                <b>{{ a.title }}</b>
                <span v-if="a.cause"><span class="tiny muted">{{ $t('alarmFlood.cause') }}</span> {{ a.cause }}</span>
                <span v-if="a.action"><span class="tiny muted">{{ $t('alarmFlood.action') }}</span> {{ a.action }}</span>
                <span v-if="a.reference" class="tiny muted">{{ a.reference }}</span>
              </div>
            </div>
            <div v-else class="tiny muted" data-test="af-no-advice">{{ $t('alarmFlood.noAdvice') }}</div>
            <div v-if="selectedGroup.links.length" class="tiny muted" data-test="af-links">
              {{ $t('alarmFlood.links') }}:
              <span v-for="(link, idx) in selectedGroup.links" :key="idx" style="margin-right: 8px">#{{ link.fromEventId }} → #{{ link.toEventId }}<span v-if="link.relation"> ({{ link.relation }})</span></span>
            </div>

            <h5>{{ $t('alarmFlood.groupRawEvents', [selectedGroup.events.length]) }}</h5>
            <el-table :data="selectedGroup.events" size="small" :empty-text="$t('alarmFlood.none')" data-test="af-group-events">
              <el-table-column :label="$t('alarmFlood.start')" width="165" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
              <el-table-column :label="$t('alarmFlood.priority')" width="90" show-overflow-tooltip><template #default="{ row }"><el-tag :type="levelType(row.level)" size="small">{{ levelLabel(row.level) }}</el-tag></template></el-table-column>
              <el-table-column :label="$t('alarmFlood.device')" width="150" show-overflow-tooltip><template #default="{ row }">{{ row.deviceName || (row.deviceId ? '#' + row.deviceId : '—') }}</template></el-table-column>
              <el-table-column prop="message" :label="$t('alarmFlood.alarm')" min-width="190" show-overflow-tooltip />
              <el-table-column :label="$t('alarmFlood.role')" width="150" show-overflow-tooltip>
                <template #default="{ row }">
                  <el-tag v-if="row.primaryRootCause" type="danger" size="small" data-test="af-role-primary">{{ $t('alarmFlood.rolePrimaryRoot') }}</el-tag>
                  <el-tag v-else-if="row.role === 'rootCandidate'" type="warning" size="small" data-test="af-role-candidate">{{ $t('alarmFlood.roleRootCandidate') }}</el-tag>
                  <el-tag v-else type="info" size="small" data-test="af-role-derived">{{ $t('alarmFlood.roleDerived') }}</el-tag>
                  <span v-if="row.derivedFromEventId" class="tiny muted"> ← #{{ row.derivedFromEventId }}</span>
                </template>
              </el-table-column>
              <el-table-column :label="$t('alarmFlood.state')" width="110" show-overflow-tooltip>
                <template #default="{ row }">
                  <el-tag :type="row.acknowledged ? 'success' : 'warning'" size="small" effect="plain">{{ row.acknowledged ? $t('alarmFlood.ackYes') : $t('alarmFlood.ackNo') }}</el-tag>
                  <div class="tiny muted">{{ stateLabel(row.state) }}</div>
                </template>
              </el-table-column>
              <el-table-column :label="$t('alarmFlood.rawFlags')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ eventFlags(row) }}</template></el-table-column>
              <el-table-column :label="$t('alarmFlood.duration')" width="100" align="right" show-overflow-tooltip><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
              <el-table-column :label="$t('alarmFlood.downtime')" width="130" align="right" show-overflow-tooltip>
                <template #default="{ row }">{{ fmtDuration(row.downtimeMs) }}<div v-if="row.oeeDowntimeMs != null" class="tiny muted">{{ $t('alarmFlood.oeeLinked') }}</div></template>
              </el-table-column>
            </el-table>
          </div>
          <el-empty v-else :image-size="64" :description="$t('alarmFlood.none')" data-test="af-no-groups" />
        </el-tab-pane>

        <el-tab-pane :label="$t('alarmFlood.tabRaw', [allEvents.length])" name="raw">
          <div class="tiny muted">{{ $t('alarmFlood.rawHint') }}</div>
          <el-table :data="allEvents" size="small" :empty-text="$t('alarmFlood.none')" max-height="560" data-test="af-all-events">
            <el-table-column :label="$t('alarmFlood.start')" width="165" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
            <el-table-column prop="groupId" :label="$t('alarmFlood.groupId')" width="100" show-overflow-tooltip />
            <el-table-column :label="$t('alarmFlood.priority')" width="90" show-overflow-tooltip><template #default="{ row }"><el-tag :type="levelType(row.level)" size="small">{{ levelLabel(row.level) }}</el-tag></template></el-table-column>
            <el-table-column :label="$t('alarmFlood.device')" width="150" show-overflow-tooltip><template #default="{ row }">{{ row.deviceName || (row.deviceId ? '#' + row.deviceId : '—') }}</template></el-table-column>
            <el-table-column prop="message" :label="$t('alarmFlood.alarm')" min-width="200" show-overflow-tooltip />
            <el-table-column :label="$t('alarmFlood.role')" width="130" show-overflow-tooltip>
              <template #default="{ row }">
                <el-tag v-if="row.primaryRootCause" type="danger" size="small">{{ $t('alarmFlood.rolePrimaryRoot') }}</el-tag>
                <el-tag v-else-if="row.role === 'rootCandidate'" type="warning" size="small">{{ $t('alarmFlood.roleRootCandidate') }}</el-tag>
                <el-tag v-else type="info" size="small">{{ $t('alarmFlood.roleDerived') }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column :label="$t('alarmFlood.rawFlags')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ eventFlags(row) }}</template></el-table-column>
            <el-table-column :label="$t('alarmFlood.duration')" width="100" align="right" show-overflow-tooltip><template #default="{ row }">{{ fmtDuration(row.durationMs) }}</template></el-table-column>
            <el-table-column :label="$t('alarmFlood.downtime')" width="110" align="right" show-overflow-tooltip><template #default="{ row }">{{ fmtDuration(row.downtimeMs) }}</template></el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="$t('alarmFlood.tabChatter', [frequentChatterCount])" name="chatter">
          <div class="tiny muted">{{ $t('alarmFlood.chatterHint', [report.chatterCount, report.chatterWindowSec]) }}</div>
          <el-table :data="report.chatter" size="small" :empty-text="$t('alarmFlood.none')" data-test="af-chatter">
            <el-table-column prop="message" :label="$t('alarmFlood.alarm')" min-width="190" show-overflow-tooltip />
            <el-table-column :label="$t('alarmFlood.device')" width="150" show-overflow-tooltip><template #default="{ row }">{{ row.deviceName || (row.deviceId ? '#' + row.deviceId : '—') }}</template></el-table-column>
            <el-table-column :label="$t('alarmFlood.priority')" width="90" show-overflow-tooltip><template #default="{ row }"><el-tag :type="levelType(row.level)" size="small">{{ levelLabel(row.level) }}</el-tag></template></el-table-column>
            <el-table-column prop="activations" :label="$t('alarmFlood.activations')" width="90" align="right" show-overflow-tooltip />
            <el-table-column prop="episodes" :label="$t('alarmFlood.episodes')" width="90" align="right" show-overflow-tooltip />
            <el-table-column prop="maxInWindow" :label="$t('alarmFlood.maxInWindow', [report.chatterWindowSec])" width="130" align="right" show-overflow-tooltip />
            <el-table-column prop="chatteringEvents" :label="$t('alarmFlood.chatteringEvents')" width="100" align="right" show-overflow-tooltip />
            <el-table-column :label="$t('alarmFlood.frequent')" width="90" show-overflow-tooltip><template #default="{ row }"><el-tag :type="row.frequent ? 'danger' : 'info'" size="small">{{ row.frequent ? $t('alarmFlood.yes') : $t('alarmFlood.no') }}</el-tag></template></el-table-column>
          </el-table>
        </el-tab-pane>
      </el-tabs>
    </template>
    <el-empty v-else-if="!loading && !error" :image-size="72" :description="$t('alarmFlood.emptyHint')" data-test="af-empty" />

    <el-dialog v-model="depsOpen" :title="$t('alarmFlood.dependenciesTitle')" width="min(920px, calc(100% - 24px))" data-test="af-deps-dialog">
      <el-alert v-if="depError" :title="depError" type="error" :closable="false" show-icon class="note" data-test="af-dep-error" />
      <el-form label-width="120px" size="small" class="manage-form">
        <el-form-item :label="$t('alarmFlood.upstream')">
          <el-select v-model="depForm.upstreamDeviceId" filterable :value-on-clear="null" :aria-label="$t('alarmFlood.upstream')" data-test="af-dep-up">
            <el-option v-for="d in devices" :key="d.id" :value="d.id" :label="d.name" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('alarmFlood.downstream')">
          <el-select v-model="depForm.downstreamDeviceId" filterable :value-on-clear="null" :aria-label="$t('alarmFlood.downstream')" data-test="af-dep-down">
            <el-option v-for="d in devices" :key="d.id" :value="d.id" :label="d.name" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('alarmFlood.relation')"><el-input v-model="depForm.relation" maxlength="64" data-test="af-dep-relation" /></el-form-item>
        <el-form-item :label="$t('alarmFlood.note')"><el-input v-model="depForm.note" maxlength="500" data-test="af-dep-note" /></el-form-item>
        <el-form-item :label="$t('alarmFlood.enabled')"><el-switch v-model="depForm.enabled" data-test="af-dep-enabled" /></el-form-item>
      </el-form>
      <div class="dialog-actions">
        <el-button type="primary" :loading="depSaving" data-test="af-dep-save" @click="saveDep">{{ depEditId ? $t('alarmFlood.update') : $t('alarmFlood.add') }}</el-button>
        <el-button v-if="depEditId" :disabled="depSaving" @click="resetDepForm">{{ $t('alarmFlood.cancel') }}</el-button>
      </div>
      <el-table v-loading="depsLoading" :data="deps" size="small" :empty-text="$t('alarmFlood.none')" data-test="af-deps-table">
        <el-table-column :label="$t('alarmFlood.upstream')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ row.upstreamDeviceName }}</template></el-table-column>
        <el-table-column :label="$t('alarmFlood.downstream')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ row.downstreamDeviceName }}</template></el-table-column>
        <el-table-column prop="relation" :label="$t('alarmFlood.relation')" width="120" show-overflow-tooltip />
        <el-table-column prop="note" :label="$t('alarmFlood.note')" min-width="140" show-overflow-tooltip />
        <el-table-column :label="$t('alarmFlood.enabled')" width="80"><template #default="{ row }">{{ row.enabled ? $t('alarmFlood.yes') : $t('alarmFlood.no') }}</template></el-table-column>
        <el-table-column prop="updatedBy" :label="$t('alarmFlood.updatedBy')" width="100" show-overflow-tooltip />
        <el-table-column width="130" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" size="small" @click="editDep(row)">{{ $t('alarmFlood.edit') }}</el-button>
            <el-button link type="danger" size="small" @click="deleteDep(row)">{{ $t('alarmFlood.delete') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-dialog>

    <el-dialog v-model="knowledgeOpen" :title="$t('alarmFlood.knowledgeTitle')" width="min(920px, calc(100% - 24px))" data-test="af-knowledge-dialog">
      <el-alert v-if="knowledgeError" :title="knowledgeError" type="error" :closable="false" show-icon class="note" data-test="af-knowledge-error" />
      <el-form label-width="120px" size="small" class="manage-form">
        <el-form-item :label="$t('alarmFlood.title')"><el-input v-model="knowledgeForm.title" maxlength="200" data-test="af-kn-title" /></el-form-item>
        <el-form-item :label="$t('alarmFlood.device')">
          <el-select v-model="knowledgeForm.deviceId" clearable filterable :value-on-clear="null" :placeholder="$t('alarmFlood.optional')" :aria-label="$t('alarmFlood.device')" data-test="af-kn-device">
            <el-option v-for="d in devices" :key="d.id" :value="d.id" :label="d.name" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('alarmFlood.rule')">
          <el-select v-model="knowledgeForm.ruleId" clearable filterable :value-on-clear="null" :placeholder="$t('alarmFlood.optional')" :aria-label="$t('alarmFlood.rule')" data-test="af-kn-rule">
            <el-option v-for="r in rules" :key="r.id" :value="r.id" :label="ruleLabel(r)" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('alarmFlood.keywords')"><el-input v-model="knowledgeForm.keywords" maxlength="500" :placeholder="$t('alarmFlood.keywordsHint')" data-test="af-kn-keywords" /></el-form-item>
        <el-form-item :label="$t('alarmFlood.cause')"><el-input v-model="knowledgeForm.cause" type="textarea" :rows="2" maxlength="1000" data-test="af-kn-cause" /></el-form-item>
        <el-form-item :label="$t('alarmFlood.action')"><el-input v-model="knowledgeForm.action" type="textarea" :rows="3" maxlength="2000" data-test="af-kn-action" /></el-form-item>
        <el-form-item :label="$t('alarmFlood.reference')"><el-input v-model="knowledgeForm.reference" maxlength="500" data-test="af-kn-reference" /></el-form-item>
        <el-form-item :label="$t('alarmFlood.enabled')"><el-switch v-model="knowledgeForm.enabled" data-test="af-kn-enabled" /></el-form-item>
      </el-form>
      <div class="dialog-actions">
        <el-button type="primary" :loading="knowledgeSaving" data-test="af-kn-save" @click="saveKnowledge">{{ knowledgeEditId ? $t('alarmFlood.update') : $t('alarmFlood.add') }}</el-button>
        <el-button v-if="knowledgeEditId" :disabled="knowledgeSaving" @click="resetKnowledgeForm">{{ $t('alarmFlood.cancel') }}</el-button>
      </div>
      <el-table v-loading="knowledgeLoading" :data="knowledgeItems" size="small" :empty-text="$t('alarmFlood.none')" data-test="af-knowledge-table">
        <el-table-column prop="title" :label="$t('alarmFlood.title')" min-width="150" show-overflow-tooltip />
        <el-table-column :label="$t('alarmFlood.device')" width="130" show-overflow-tooltip><template #default="{ row }">{{ row.deviceName || '—' }}</template></el-table-column>
        <el-table-column :label="$t('alarmFlood.rule')" width="130" show-overflow-tooltip><template #default="{ row }">{{ row.ruleMessage || (row.ruleId ? '#' + row.ruleId : '—') }}</template></el-table-column>
        <el-table-column prop="keywords" :label="$t('alarmFlood.keywords')" min-width="120" show-overflow-tooltip />
        <el-table-column prop="action" :label="$t('alarmFlood.action')" min-width="160" show-overflow-tooltip />
        <el-table-column :label="$t('alarmFlood.enabled')" width="80"><template #default="{ row }">{{ row.enabled ? $t('alarmFlood.yes') : $t('alarmFlood.no') }}</template></el-table-column>
        <el-table-column width="130" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" size="small" @click="editKnowledge(row)">{{ $t('alarmFlood.edit') }}</el-button>
            <el-button link type="danger" size="small" @click="deleteKnowledge(row)">{{ $t('alarmFlood.delete') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Search } from '@element-plus/icons-vue'
import { deviceApi, ruleApi } from '../api'
import { alarmFloodApi, type FloodAnalysisResult, type FloodDependency, type FloodDependencyInput, type FloodEvent, type FloodGroup, type FloodKnowledge, type FloodKnowledgeInput } from '../api/alarmFlood'
import { errorMessage } from '../api/http'
import type { AlarmRule, Device } from '../types'
import { formatTime, levelLabel, levelType } from '../utils'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { tr } from '../i18n'

const auth = useAuthStore()
const canConfigure = computed(() => can(auth.user, 'Configure'))

const range = ref<[Date, Date] | null>([new Date(Date.now() - 24 * 3600_000), new Date()])
const deviceId = ref<number | null>(null)
const groupId = ref('')
const windowMinutes = ref(10)
const includeSimulated = ref(false)
const loading = ref(false)
const error = ref('')
const report = ref<FloodAnalysisResult | null>(null)
const subTab = ref('root')
const selectedGroupId = ref('')

const devices = ref<Device[]>([])
const rules = ref<AlarmRule[]>([])
let catalogLoaded = false

const selectedGroup = computed<FloodGroup | null>(() => {
  const r = report.value
  if (!r || !r.groups.length) return null
  return r.groups.find(g => g.groupId === selectedGroupId.value) ?? r.groups[0]
})
const primaryRootEvent = computed<FloodEvent | null>(() => {
  const g = selectedGroup.value
  if (!g) return null
  return g.events.find(e => e.id === g.primaryRootCauseEventId) ?? null
})
const chainEvents = computed<FloodEvent[]>(() => {
  const g = selectedGroup.value
  if (!g) return []
  const byId = new Map(g.events.map(e => [e.id, e]))
  return g.chainEventIds.map(id => byId.get(id)).filter((e): e is FloodEvent => !!e)
})
const frequentChatterCount = computed(() => report.value?.chatter.filter(c => c.frequent).length ?? 0)
const allEvents = computed(() => report.value?.groups.flatMap(g => g.events.map(e => ({ ...e, groupId: g.groupId }))) ?? [])

function fmtDuration(ms: number | null | undefined): string {
  if (ms == null || ms < 0) return '—'
  const totalSec = Math.round(ms / 1000)
  if (totalSec < 60) return `${totalSec}s`
  const min = Math.floor(totalSec / 60)
  if (min < 60) return `${min}m ${totalSec % 60}s`
  const h = Math.floor(min / 60)
  if (h < 24) return `${h}h ${min % 60}m`
  return `${Math.floor(h / 24)}d ${h % 24}h`
}

function stateLabel(state: string): string {
  const map: Record<string, string> = {
    Unack: tr('alarmFlood.stateUnack'), Acked: tr('alarmFlood.stateAcked'),
    RtnUnack: tr('alarmFlood.stateRtnUnack'), Normal: tr('alarmFlood.stateNormal')
  }
  return map[state] ?? state
}
function basisLabel(basis: string): string {
  const map: Record<string, string> = {
    single: tr('alarmFlood.basisSingle'),
    same_device_earliest: tr('alarmFlood.basisSameDevice'),
    upstream_earliest: tr('alarmFlood.basisUpstream'),
    earliest: tr('alarmFlood.basisEarliest')
  }
  return map[basis] ?? basis
}
function adviceSourceLabel(source: string): string {
  const map: Record<string, string> = {
    rule: tr('alarmFlood.sourceRule'), knowledge: tr('alarmFlood.sourceKnowledge'), workOrder: tr('alarmFlood.sourceWorkOrder')
  }
  return map[source] ?? source
}
function eventFlags(e: FloodEvent): string {
  const list: string[] = []
  if (e.firstOut) list.push(tr('alarmFlood.flagFirstOut'))
  if (e.firstUp) list.push(tr('alarmFlood.flagFirstUp'))
  if (e.suppressed) list.push(tr('alarmFlood.flagSuppressed'))
  if (e.shelved) list.push(tr('alarmFlood.flagShelved'))
  if (e.chattering) list.push(tr('alarmFlood.flagChattering'))
  if (e.simulated) list.push(tr('alarmFlood.flagSimulated'))
  return list.join(' ') || '—'
}
function groupRowClass({ row }: { row: FloodGroup }): string {
  return row.groupId === selectedGroupId.value ? 'selected-group-row' : ''
}
function selectGroup(row: FloodGroup): void { selectedGroupId.value = row.groupId }
function ruleLabel(r: AlarmRule): string {
  const msg = r.message || `#${r.id}`
  return `#${r.id} ${msg}`
}

async function ensureCatalogs(): Promise<void> {
  if (catalogLoaded) return
  const [deviceResult, ruleResult] = await Promise.allSettled([deviceApi.list(), ruleApi.list()])
  if (deviceResult.status === 'fulfilled') devices.value = deviceResult.value
  if (ruleResult.status === 'fulfilled') rules.value = ruleResult.value
  catalogLoaded = true
}

async function load(): Promise<void> {
  if (loading.value) return
  const picked = range.value
  if (!picked || !picked[0] || !picked[1] || picked[0].getTime() >= picked[1].getTime()) {
    error.value = tr('alarmFlood.invalidRange')
    return
  }
  loading.value = true
  error.value = ''
  try {
    const result = await alarmFloodApi.analyze({
      from: picked[0].getTime(), to: picked[1].getTime(),
      deviceId: deviceId.value, groupId: groupId.value.trim() || null,
      windowMinutes: windowMinutes.value, includeSimulated: includeSimulated.value
    })
    report.value = result
    if (!result.groups.some(g => g.groupId === selectedGroupId.value)) {
      selectedGroupId.value = result.groups[0]?.groupId ?? ''
    }
  } catch (e) {
    error.value = errorMessage(e, tr('alarmFlood.loadFailed'))
  } finally {
    loading.value = false
  }
}

const depsOpen = ref(false), depsLoading = ref(false), deps = ref<FloodDependency[]>([]), depError = ref('')
const depEditId = ref<number | null>(null), depSaving = ref(false)
const depForm = ref<{ upstreamDeviceId: number | null; downstreamDeviceId: number | null; relation: string; note: string; enabled: boolean }>({
  upstreamDeviceId: null, downstreamDeviceId: null, relation: '', note: '', enabled: true
})
function resetDepForm(): void {
  depEditId.value = null
  depForm.value = { upstreamDeviceId: null, downstreamDeviceId: null, relation: '', note: '', enabled: true }
}
async function reloadDeps(): Promise<void> {
  depsLoading.value = true
  try {
    await ensureCatalogs()
    deps.value = await alarmFloodApi.dependencies()
  } catch (e) {
    depError.value = errorMessage(e, tr('alarmFlood.loadFailed'))
  } finally {
    depsLoading.value = false
  }
}
async function openDeps(): Promise<void> {
  depError.value = ''
  resetDepForm()
  depsOpen.value = true
  await reloadDeps()
}
function editDep(row: FloodDependency): void {
  depError.value = ''
  depEditId.value = row.id
  depForm.value = {
    upstreamDeviceId: row.upstreamDeviceId, downstreamDeviceId: row.downstreamDeviceId,
    relation: row.relation, note: row.note, enabled: row.enabled
  }
}
async function saveDep(): Promise<void> {
  if (depSaving.value) return
  const f = depForm.value
  if (f.upstreamDeviceId == null || f.downstreamDeviceId == null) {
    depError.value = tr('alarmFlood.selectDevices')
    return
  }
  const input: FloodDependencyInput = {
    upstreamDeviceId: f.upstreamDeviceId, downstreamDeviceId: f.downstreamDeviceId,
    relation: f.relation.trim(), note: f.note.trim(), enabled: f.enabled
  }
  depSaving.value = true
  depError.value = ''
  try {
    if (depEditId.value != null) await alarmFloodApi.updateDependency(depEditId.value, input)
    else await alarmFloodApi.createDependency(input)
    ElMessage.success(tr('alarmFlood.saved'))
    resetDepForm()
    await reloadDeps()
  } catch (e) {
    depError.value = errorMessage(e, tr('alarmFlood.saveFailed'))
  } finally {
    depSaving.value = false
  }
}
async function deleteDep(row: FloodDependency): Promise<void> {
  depError.value = ''
  try {
    await alarmFloodApi.deleteDependency(row.id)
    ElMessage.success(tr('alarmFlood.deleted'))
    if (depEditId.value === row.id) resetDepForm()
    await reloadDeps()
  } catch (e) {
    depError.value = errorMessage(e, tr('alarmFlood.saveFailed'))
  }
}

const knowledgeOpen = ref(false), knowledgeLoading = ref(false), knowledgeItems = ref<FloodKnowledge[]>([]), knowledgeError = ref('')
const knowledgeEditId = ref<number | null>(null), knowledgeSaving = ref(false)
const knowledgeForm = ref<FloodKnowledgeInput>({
  title: '', deviceId: null, ruleId: null, keywords: '', cause: '', action: '', reference: '', enabled: true
})
function resetKnowledgeForm(): void {
  knowledgeEditId.value = null
  knowledgeForm.value = { title: '', deviceId: null, ruleId: null, keywords: '', cause: '', action: '', reference: '', enabled: true }
}
async function reloadKnowledge(): Promise<void> {
  knowledgeLoading.value = true
  try {
    await ensureCatalogs()
    knowledgeItems.value = await alarmFloodApi.knowledge()
  } catch (e) {
    knowledgeError.value = errorMessage(e, tr('alarmFlood.loadFailed'))
  } finally {
    knowledgeLoading.value = false
  }
}
async function openKnowledge(): Promise<void> {
  knowledgeError.value = ''
  resetKnowledgeForm()
  knowledgeOpen.value = true
  await reloadKnowledge()
}
function editKnowledge(row: FloodKnowledge): void {
  knowledgeError.value = ''
  knowledgeEditId.value = row.id
  knowledgeForm.value = {
    title: row.title, deviceId: row.deviceId, ruleId: row.ruleId, keywords: row.keywords,
    cause: row.cause, action: row.action, reference: row.reference, enabled: row.enabled
  }
}
async function saveKnowledge(): Promise<void> {
  if (knowledgeSaving.value) return
  const f = knowledgeForm.value
  const input: FloodKnowledgeInput = {
    title: f.title.trim(), deviceId: f.deviceId ?? null, ruleId: f.ruleId ?? null,
    keywords: f.keywords.trim(), cause: f.cause.trim(), action: f.action.trim(),
    reference: f.reference.trim(), enabled: f.enabled
  }
  if (!input.title) { knowledgeError.value = tr('alarmFlood.titleRequired'); return }
  if (!input.cause && !input.action) { knowledgeError.value = tr('alarmFlood.causeOrActionRequired'); return }
  knowledgeSaving.value = true
  knowledgeError.value = ''
  try {
    if (knowledgeEditId.value != null) await alarmFloodApi.updateKnowledge(knowledgeEditId.value, input)
    else await alarmFloodApi.createKnowledge(input)
    ElMessage.success(tr('alarmFlood.saved'))
    resetKnowledgeForm()
    await reloadKnowledge()
  } catch (e) {
    knowledgeError.value = errorMessage(e, tr('alarmFlood.saveFailed'))
  } finally {
    knowledgeSaving.value = false
  }
}
async function deleteKnowledge(row: FloodKnowledge): Promise<void> {
  knowledgeError.value = ''
  try {
    await alarmFloodApi.deleteKnowledge(row.id)
    ElMessage.success(tr('alarmFlood.deleted'))
    if (knowledgeEditId.value === row.id) resetKnowledgeForm()
    await reloadKnowledge()
  } catch (e) {
    knowledgeError.value = errorMessage(e, tr('alarmFlood.saveFailed'))
  }
}

onMounted(async () => {
  await ensureCatalogs()
  await load()
})
</script>

<style scoped>
.flood-panel { display: flex; flex-direction: column; gap: 12px; }
.flood-panel .toolbar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.flood-panel .spacer { flex: 1; }
.flood-panel .root-card { border: 1px solid var(--el-border-color); border-radius: 6px; padding: 12px; margin-top: 12px; }
.flood-panel .root-card h4 { margin: 0 0 8px; }
.flood-panel .root-card h5 { margin: 14px 0 6px; }
.flood-panel .detail-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 6px 16px; margin-top: 8px; }
.flood-panel .chain { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.flood-panel .chain .arrow { color: var(--el-text-color-secondary); }
.flood-panel .advice-list { display: flex; flex-direction: column; gap: 6px; }
.flood-panel .advice-item { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 6px 8px; border-radius: 4px; background: var(--el-fill-color-light); }
.flood-panel .manage-form { display: grid; grid-template-columns: repeat(auto-fit, minmax(320px, 1fr)); column-gap: 12px; }
.flood-panel .dialog-actions { display: flex; gap: 8px; margin-bottom: 10px; }
.flood-panel :deep(.selected-group-row) { background: var(--el-color-primary-light-9); }
</style>