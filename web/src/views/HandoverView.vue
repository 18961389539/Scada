<template>
  <div class="page handover-page">
    <div class="panel handover-toolbar no-print">
      <div class="handover-heading">
        <h1 class="handover-title">{{ $t('dutyHandover.title') }}</h1>
        <p class="hint">{{ $t('dutyHandover.hint') }}</p>
      </div>
      <div class="handover-fields">
        <el-input v-model="shiftName" :placeholder="$t('dutyHandover.shiftPlaceholder')" class="handover-meta-input" data-test="handover-shift" />
        <el-select v-model="areaName" filterable allow-create default-first-option clearable :placeholder="$t('dutyHandover.areaPlaceholder')" class="handover-meta-input" data-test="handover-area">
          <el-option v-for="area in areas" :key="area.id" :label="area.name" :value="area.name" />
        </el-select>
        <el-input v-model="handoverBy" :placeholder="$t('dutyHandover.handoverBy')" class="handover-meta-input" data-test="handover-by" />
      </div>
      <span class="spacer" />
      <div class="handover-actions">
        <el-button data-test="handover-refresh" :loading="loading" @click="load">{{ $t('dutyHandover.refresh') }}</el-button>
        <el-button data-test="handover-print" :disabled="loading" @click="print">{{ $t('dutyHandover.print') }}</el-button>
        <el-button data-test="handover-save-draft" :loading="savingDraft" :disabled="!canOperate || loading" @click="saveDraft">{{ $t('dutyHandover.saveDraft') }}</el-button>
        <el-button type="primary" data-test="handover-submit" :loading="submitting" :disabled="!canSubmit" @click="submitHandover">{{ $t('dutyHandover.submit') }}</el-button>
      </div>
    </div>
    <RoleTaskCards class="no-print" />
    <p class="tiny muted no-print" data-test="handover-permission-note">{{ $t('handoverUx.linkNoPermission') }}</p>
    <p class="tiny muted no-print" data-test="handover-meta-line">{{ $t('dutyHandover.generatedAt', [generatedAt]) }} · {{ $t('dutyHandover.operator', [operator]) }}</p>
    <p v-if="!canOperate" class="tiny muted no-print" data-test="handover-readonly-note">{{ $t('dutyHandover.readonlyNote') }}</p>
    <el-alert v-if="actionError" class="no-print" :title="actionError" type="error" :closable="false" show-icon data-test="handover-action-error" />
    <el-alert v-if="error" class="no-print" :title="error" type="error" :closable="false" show-icon data-test="handover-error" />
    <el-alert v-if="areasError" class="no-print" type="warning" :closable="false" show-icon data-test="handover-areas-error"
      :title="areas.length ? $t('dutyHandover.areasStale') : $t('dutyHandover.areasLoadFailed')">
      <span class="tiny">{{ areasError }}</span>
      <el-button link type="primary" size="small" data-test="handover-areas-retry" @click="loadAreas">{{ $t('common.retry') }}</el-button>
    </el-alert>
    <el-alert v-if="sectionErrorList.length" class="no-print" :title="$t('dutyHandover.sectionsFailed')" type="error" :closable="false" show-icon data-test="handover-section-errors">
      <ul class="section-errors">
        <li v-for="item in sectionErrorList" :key="item.key" :data-test="'handover-' + item.key + '-error'">{{ item.label }}：{{ item.message }}</li>
      </ul>
    </el-alert>
    <el-alert v-if="!loading" class="no-print" :type="integrityComplete ? 'success' : 'warning'" :closable="false" show-icon data-test="handover-integrity">
      <template #title>
        <span v-if="integrityComplete" data-test="handover-integrity-complete">{{ $t('dutyHandover.integrityComplete', [lastCompleteRefreshText]) }}</span>
        <span v-else data-test="handover-integrity-incomplete">{{ $t('dutyHandover.integrityIncomplete') }}</span>
      </template>
      <template v-if="!integrityComplete">
        <p data-test="handover-missing-sections">{{ $t('dutyHandover.missingSections') }}：{{ missingText }}</p>
        <p class="tiny" data-test="handover-last-success">{{ $t('dutyHandover.lastCompleteRefresh', [lastCompleteRefreshText]) }}</p>
      </template>
      <p v-if="actionMessage" class="tiny" data-test="handover-action-message">{{ actionMessage }}</p>
    </el-alert>

    <div class="panel handover-record no-print" data-test="handover-record-panel">
      <h2>{{ $t('dutyHandover.recordTitle') }}</h2>
      <p v-if="handoverStateError" class="danger" data-test="handover-record-error">{{ handoverStateError }}</p>
      <template v-else>
        <p v-if="draftRecord" class="tiny" data-test="handover-draft-info">{{ $t('dutyHandover.draftInfo', [draftRecord.version, formatTime(draftRecord.updatedTs)]) }}</p>
        <template v-if="latestRecord">
          <p data-test="handover-record-meta">
            <el-tag :type="latestRecord.status === 'Accepted' ? 'success' : 'warning'" size="small" data-test="handover-record-status">{{ recordStatusLabel(latestRecord.status) }}</el-tag>
            · {{ $t('dutyHandover.recordVersion', [latestRecord.version]) }}
            · {{ latestRecord.shiftName || '--' }} / {{ latestRecord.areaName || '--' }} / {{ latestRecord.handoverBy || '--' }}
            · {{ $t('dutyHandover.cutoffAt', [latestRecord.cutoffTs ? formatTime(latestRecord.cutoffTs) : '--']) }}
          </p>
          <p v-if="latestRecord.submittedTs" class="tiny muted">{{ $t('dutyHandover.submittedAt', [formatTime(latestRecord.submittedTs)]) }}</p>
          <p v-if="latestRecord.status === 'Accepted'" class="tiny" data-test="handover-record-accepted">
            {{ $t('dutyHandover.acceptedInfo', [latestRecord.acceptedBy || '--', formatTime(latestRecord.acceptedTs ?? 0), latestRecord.acceptedVersion ?? latestRecord.version]) }}
          </p>
          <div v-if="latestRecord.status === 'Submitted'" class="record-actions">
            <el-button v-if="canOperate" type="primary" size="small" data-test="handover-accept" :loading="accepting" @click="acceptHandover">{{ $t('dutyHandover.accept') }}</el-button>
            <span class="tiny muted">{{ $t('dutyHandover.acceptHint', [latestRecord.version]) }}</span>
          </div>
          <details v-if="latestSnapshot" class="record-items">
            <summary data-test="handover-record-items-summary">{{ $t('dutyHandover.recordItems', [latestSnapshot.items.length]) }}</summary>
            <ul>
              <li v-for="item in latestSnapshot.items" :key="item.key">
                <router-link :to="linkTarget(item.link)">{{ item.label }}</router-link>
              </li>
            </ul>
          </details>
          <details v-if="latestAcceptedSnapshot" class="record-items" data-test="handover-record-accepted-snapshot">
            <summary>{{ $t('dutyHandover.recordAcceptedSnapshot', [latestAcceptedSnapshot.followUps.length, latestAcceptedSnapshot.checklist?.items.length ?? 0]) }}</summary>
            <ul>
              <li v-for="item in latestAcceptedSnapshot.followUps" :key="item.id">{{ item.title }} · {{ $t('dutyHandover.followUpOwner', [item.owner]) }}</li>
            </ul>
          </details>
          <p v-if="latestChecklist && latestRecord.status !== 'Accepted'" class="tiny muted" data-test="handover-record-checklist-meta">{{ $t('dutyHandover.recordChecklistCount', [latestChecklist.items.length]) }}</p>
        </template>
        <p v-else class="tiny muted" data-test="handover-record-empty">{{ $t('dutyHandover.noSubmittedRecord') }}</p>
      </template>
    </div>

    <div class="panel handover-checklist no-print" data-test="handover-checklist">
      <div class="followups-head">
        <h2>{{ $t('dutyHandover.checklistTitle') }}</h2>
        <el-button v-if="canOperate" size="small" :loading="checklistLoading" data-test="handover-checklist-refresh" @click="loadChecklist">{{ $t('dutyHandover.refresh') }}</el-button>
      </div>
      <p class="tiny muted">{{ $t('dutyHandover.checklistHint') }}</p>
      <p v-if="checklistError" class="danger" data-test="handover-checklist-error">{{ checklistError }}</p>
      <template v-else-if="checklist">
        <p class="tiny muted" data-test="handover-checklist-meta">{{ $t('dutyHandover.checklistMeta', [checklist.items.length, formatTime(checklist.fromTs), formatTime(checklist.cutoffTs)]) }}</p>
        <p v-if="!checklist.items.length" class="tiny muted" data-test="handover-checklist-empty">{{ $t('dutyHandover.checklistEmpty') }}</p>
        <ul v-else class="followup-list" data-test="handover-checklist-items">
          <li v-for="item in checklist.items" :key="item.key" class="followup-row" data-test="handover-checklist-item">
            <div>
              <el-tag size="small" effect="plain">{{ checklistCategoryLabel(item.category) }}</el-tag>
              <router-link :to="linkTarget(item.linkPath)" data-test="handover-checklist-link">{{ item.title }}</router-link>
              <span class="tiny muted"> · {{ item.originalEvent }}</span>
              <span> · {{ $t('dutyHandover.followUpOwner', [item.owner]) }}</span>
              <span> · {{ $t('dutyHandover.checklistDue', [formatTime(item.dueTs)]) }}</span>
            </div>
          </li>
        </ul>
        <p v-for="source in checklist.sources.filter(item => item.error)" :key="source.key" class="tiny danger" data-test="handover-checklist-source-error">
          {{ checklistCategoryLabel(source.key) }}：{{ source.error }}
        </p>
      </template>
    </div>

    <div class="panel handover-history no-print" data-test="handover-records-panel">
      <h2>{{ $t('dutyHandover.recordsTitle') }}</h2>
      <p class="tiny muted">{{ $t('dutyHandover.recordsHint') }}</p>
      <p v-if="recordsError" class="danger" data-test="handover-records-error">{{ recordsError }}</p>
      <p v-else-if="!records.length" class="tiny muted" data-test="handover-records-empty">{{ $t('dutyHandover.noSubmittedRecord') }}</p>
      <ul v-else class="followup-list" data-test="handover-records">
        <li v-for="rec in records" :key="rec.id" class="followup-row" data-test="handover-record-row">
          <details style="width: 100%">
            <summary>
              #{{ rec.id }} · {{ recordStatusLabel(rec.status) }} · {{ rec.shiftName || '--' }} / {{ rec.areaName || '--' }}
              · {{ formatTime(rec.submittedTs ?? rec.createdTs) }} · {{ recordCounts(rec) }}
            </summary>
            <ul class="record-history-items">
              <li v-for="item in acceptedFollowUps(rec)" :key="item.id">
                {{ sourceTypeLabel(item.sourceType) }} · {{ item.title }} · {{ $t('dutyHandover.followUpOwner', [item.owner]) }}
              </li>
            </ul>
          </details>
        </li>
      </ul>
    </div>

    <div v-if="latestSnapshot" class="panel handover-changes no-print" data-test="handover-post-changes">
      <h2>{{ $t('dutyHandover.postChanges') }}</h2>
      <p v-if="postDiff && (postDiff.added.length || postDiff.removed.length || postDiff.metricDeltas.length || postDiff.unverifiedSections.length)" class="tiny muted">
        {{ $t('dutyHandover.postChangesHint') }}
      </p>
      <p v-if="postDiff && postDiff.unverifiedSections.length" class="tiny danger" data-test="handover-post-changes-unverified">
        {{ $t('dutyHandover.postChangesUnverified', [postDiff.unverifiedSections.join('、')]) }}
      </p>
      <template v-if="postDiff && (postDiff.added.length || postDiff.removed.length || postDiff.metricDeltas.length)">
        <div v-if="postDiff.added.length" data-test="handover-post-added">
          <h3>{{ $t('dutyHandover.postAdded', [postDiff.added.length]) }}</h3>
          <ul>
            <li v-for="item in postDiff.added" :key="item.key"><router-link :to="linkTarget(item.link)">{{ item.label }}</router-link></li>
          </ul>
        </div>
        <div v-if="postDiff.removed.length" data-test="handover-post-removed">
          <h3>{{ $t('dutyHandover.postRemoved', [postDiff.removed.length]) }}</h3>
          <ul>
            <li v-for="item in postDiff.removed" :key="item.key"><router-link :to="linkTarget(item.link)">{{ item.label }}</router-link></li>
          </ul>
        </div>
        <div v-if="postDiff.metricDeltas.length" data-test="handover-post-metrics">
          <h3>{{ $t('dutyHandover.postMetrics') }}</h3>
          <ul>
            <li v-for="delta in postDiff.metricDeltas" :key="delta.key">{{ delta.label }}：{{ delta.from }} → {{ delta.to }}（{{ delta.delta > 0 ? '+' : '' }}{{ delta.delta }}）</li>
          </ul>
        </div>
      </template>
      <p v-else-if="postDiff && !postDiff.unverifiedSections.length" class="tiny muted" data-test="handover-post-changes-empty">{{ $t('dutyHandover.postChangesNone') }}</p>
    </div>

    <div class="panel handover-followups no-print" data-test="handover-follow-ups-panel">
      <div class="followups-head">
        <h2>{{ $t('dutyHandover.followUpsTitle') }}</h2>
        <el-button v-if="canOperate" size="small" data-test="handover-follow-up-new" @click="openFollowUp()">{{ $t('dutyHandover.addFollowUp') }}</el-button>
      </div>
      <p class="tiny muted">{{ $t('dutyHandover.followUpsHint') }}</p>
      <p v-if="followUpsError" class="danger" data-test="handover-follow-ups-error">{{ followUpsError }}</p>
      <p v-else-if="!followUps.length" class="tiny muted" data-test="handover-follow-ups-empty">{{ $t('dutyHandover.noFollowUps') }}</p>
      <ul v-else class="followup-list" data-test="handover-follow-ups">
        <li v-for="item in followUps" :key="item.id" class="followup-row" data-test="handover-follow-up">
          <div>
            <el-tag size="small" effect="plain">{{ sourceTypeLabel(item.sourceType) }}</el-tag>
            <router-link :to="linkTarget(item.linkPath)" data-test="handover-follow-up-link">{{ item.title }}</router-link>
            · {{ $t('dutyHandover.followUpOwner', [item.owner]) }}
            · {{ $t('dutyHandover.followUpNextCheck', [item.nextCheck]) }}
            <span v-if="item.reviewDueTs"> · {{ $t('dutyHandover.followUpReviewDue', [formatTime(item.reviewDueTs)]) }}</span>
            <span v-if="item.reviewDueTs && item.reviewDueTs < nowTs" class="danger" data-test="handover-follow-up-overdue"> · {{ $t('dutyHandover.followUpOverdue') }}</span>
          </div>
          <div v-if="canOperate" class="followup-actions">
            <el-button link type="primary" size="small" data-test="handover-follow-up-edit" @click="openFollowUp(item)">{{ $t('dutyHandover.edit') }}</el-button>
            <el-button link type="danger" size="small" data-test="handover-follow-up-close" @click="closeFollowUp(item)">{{ $t('dutyHandover.closeFollowUp') }}</el-button>
          </div>
        </li>
      </ul>
    </div>

    <div class="panel handover-sheet" data-test="handover-sheet">
      <div class="print-only print-integrity" data-test="handover-print-integrity">
        <template v-if="!printComplete">
          <strong>{{ $t('dutyHandover.printIncompleteTitle') }}</strong>
          <span>{{ $t('dutyHandover.printIncompleteDetail', [missingText]) }}</span>
          <span>{{ $t('dutyHandover.lastCompleteRefresh', [lastCompleteRefreshText]) }}</span>
        </template>
        <template v-else>
          <span>{{ $t('dutyHandover.printComplete', [generatedAt]) }}</span>
        </template>
      </div>
      <p class="meta">
        {{ $t('dutyHandover.generatedAt', [generatedAt]) }} · {{ $t('dutyHandover.operator', [operator]) }}
        <template v-if="shiftName.trim()"> · {{ $t('dutyHandover.shiftLabel', [shiftName.trim()]) }}</template>
        <template v-if="areaName.trim()"> · {{ $t('dutyHandover.areaLabel', [areaName.trim()]) }}</template>
        <template v-if="handoverBy.trim()"> · {{ $t('dutyHandover.handoverByLabel', [handoverBy.trim()]) }}</template>
        <template v-if="latestRecord"> · {{ $t('dutyHandover.recordVersion', [latestRecord.version]) }} {{ recordStatusLabel(latestRecord.status) }}</template>
      </p>
      <p v-if="!printComplete" class="print-only print-alert">{{ $t('dutyHandover.printNotFormal') }}</p>

      <section>
        <h2>{{ $t('dutyHandover.unacked') }}</h2>
        <p>
          <router-link v-if="unackedTotal !== null" data-test="handover-unacked-link" :to="{ path: '/alarms', query: { state: 'unack', simulated: 'false' } }">{{ $t('dutyHandover.unacked') }}：{{ unackedTotal }}</router-link>
          <span v-else class="danger" data-test="handover-unacked-failed">{{ $t('dutyHandover.unacked') }}：{{ $t('dutyHandover.fetchFailed') }}</span>
        </p>
        <ul class="level-list" data-test="handover-unacked">
          <li v-for="row in unackedByLevel" :key="row.level">
            <router-link v-if="row.total !== null" :to="{ path: '/alarms', query: { state: 'unack', level: row.level, simulated: 'false' } }">{{ row.label }}：{{ row.total }}</router-link>
            <span v-else class="danger" :data-test="'handover-level-' + row.level + '-failed'">{{ row.label }}：{{ $t('dutyHandover.fetchFailed') }}</span>
          </li>
        </ul>
        <p v-if="simulatedUnackedValue !== null" data-test="handover-simulated-unacked">
          <router-link :to="{ path: '/alarms', query: { state: 'unack', simulated: 'true' } }">{{ $t('dutyHandover.simulatedUnacked') }}：{{ simulatedUnackedValue }}</router-link>
        </p>
        <p v-else class="danger" data-test="handover-simulated-unacked-failed">{{ $t('dutyHandover.simulatedUnacked') }}：{{ $t('dutyHandover.fetchFailed') }}</p>
        <p v-if="rtnUnackValue !== null">
          <router-link data-test="handover-rtn-link" :to="{ path: '/alarms', query: { state: 'rtnUnack', simulated: 'false' } }">{{ $t('dutyHandover.rtnUnack') }}：{{ rtnUnackValue }}</router-link>
        </p>
        <p v-else class="danger" data-test="handover-rtn-failed">{{ $t('dutyHandover.rtnUnack') }}：{{ $t('dutyHandover.fetchFailed') }}</p>
        <p v-if="summaryFailed" class="danger" data-test="handover-summary-section-error">{{ sectionError('summary') }}</p>
      </section>

      <section v-if="longRunningAlarms.length || isFailed('longRunning') || isPartial('longRunning')" data-test="handover-long-running-section">
        <h2>{{ $t('dutyHandover.longRunningAlarms') }}
          <el-tag v-if="isPartial('longRunning')" type="warning" size="small" data-test="handover-long-running-partial">{{ $t('dutyHandover.statePartial') }}</el-tag>
          <el-tag v-else-if="isFailed('longRunning')" type="danger" size="small">{{ $t('dutyHandover.stateFailed') }}</el-tag>
        </h2>
        <p v-if="isFailed('longRunning')" class="danger" data-test="handover-long-running-error">{{ sectionError('longRunning') }}</p>
        <template v-else>
          <p v-if="isPartial('longRunning')" class="tiny danger" data-test="handover-long-running-partial-note">{{ sectionError('longRunning') }}</p>
          <ul data-test="handover-long-running-alarms">
            <li v-for="alarm in longRunningShown" :key="alarm.id">
              <router-link :to="{ path: '/alarms', query: { state: 'active', simulated: 'false', focus: String(alarm.id) } }">{{ alarmMessage(alarm) }} · {{ formatTime(alarm.startTs) }}</router-link>
            </li>
          </ul>
          <p v-if="longRunningNote" class="tiny muted" data-test="handover-long-running-limit">{{ longRunningNote }}</p>
        </template>
      </section>

      <section data-test="handover-acked-critical-section">
        <h2>{{ $t('dutyHandover.ackedCritical') }}
          <el-tag v-if="isPartial('ackedCritical')" type="warning" size="small">{{ $t('dutyHandover.statePartial') }}</el-tag>
          <el-tag v-else-if="isFailed('ackedCritical')" type="danger" size="small">{{ $t('dutyHandover.stateFailed') }}</el-tag>
        </h2>
        <p class="tiny muted">{{ $t('dutyHandover.ackedCriticalHint') }}</p>
        <p v-if="isFailed('ackedCritical')" class="danger" data-test="handover-acked-critical-error">{{ sectionError('ackedCritical') }}</p>
        <template v-else>
          <p v-if="!ackedCritical.length" class="tiny muted" data-test="handover-acked-critical-empty">{{ $t('dutyHandover.noAckedCritical') }}</p>
          <ul v-else data-test="handover-acked-critical">
            <li v-for="alarm in ackedCritical" :key="alarm.id">
              <router-link data-test="handover-acked-critical-link" :to="{ path: '/alarms', query: { state: 'acked', level: 'Critical', simulated: 'false', focus: String(alarm.id) } }">
                {{ alarmMessage(alarm) }} · {{ formatTime(alarm.startTs) }}<template v-if="alarm.ackUser"> · {{ $t('dutyHandover.ackedBy', [alarm.ackUser]) }}</template>
              </router-link>
            </li>
          </ul>
          <p v-if="ackedCriticalNote" class="tiny muted" data-test="handover-acked-critical-limit">{{ ackedCriticalNote }}</p>
        </template>
      </section>

      <section data-test="handover-capture-exceptions-section">
        <h2>{{ $t('dutyHandover.captureExceptions') }}
          <el-tag v-if="isPartial('captureExceptions')" type="warning" size="small">{{ $t('dutyHandover.statePartial') }}</el-tag>
        </h2>
        <p v-if="isFailed('captureExceptions')" class="danger" data-test="handover-capture-exceptions-error">{{ sectionError('captureExceptions') }}</p>
        <p v-else-if="!captureExceptions.length" data-test="handover-capture-exceptions-empty">{{ $t('dutyHandover.noCaptureExceptions') }}</p>
        <ul v-else data-test="handover-capture-exceptions">
          <li v-for="attempt in captureExceptions" :key="attempt.id">
            <router-link data-test="handover-capture-exception-link" :to="{ path: '/traceability', query: { tab: 'attempts', attemptId: attempt.id, attemptSn: attempt.sn ?? '' } }">
              {{ attempt.jobName }} · {{ attempt.sn || $t('traceability.unlinkedSn') }} · {{ attempt.error || attempt.failureKind }} · {{ formatTime(Date.parse(attempt.startedAt)) }}
            </router-link>
          </li>
        </ul>
        <p v-if="captureNote" class="tiny muted" data-test="handover-capture-limit">{{ captureNote }}</p>
      </section>

      <section data-test="handover-quality-section">
        <h2>{{ $t('dutyHandover.pendingQuality') }}
          <el-tag v-if="isPartial('quality')" type="warning" size="small">{{ $t('dutyHandover.statePartial') }}</el-tag>
        </h2>
        <p v-if="isFailed('quality')" class="danger" data-test="handover-quality-section-error">{{ sectionError('quality') }}</p>
        <p v-else-if="!pendingQuality.length" data-test="handover-quality-empty">{{ $t('dutyHandover.noPendingQuality') }}</p>
        <ul v-else data-test="handover-quality">
          <li v-for="item in pendingQuality" :key="item.id">
            <router-link data-test="handover-quality-link" :to="{ path: '/quality', query: { tab: 'records', sn: item.sn } }">
              {{ item.sn }} · {{ item.product || item.batchNo }} · {{ item.owner }}<span v-if="item.dueTs && item.dueTs < nowTs"> · {{ $t('dutyHandover.overdue') }}</span>
            </router-link>
            <el-button v-if="canOperate" link type="primary" size="small" class="no-print" data-test="handover-follow-up-add" @click="openFollowUp(followUpFromQuality(item))">{{ $t('dutyHandover.addFollowUp') }}</el-button>
          </li>
        </ul>
        <p v-if="qualityNote" class="tiny muted" data-test="handover-quality-limit">{{ qualityNote }}</p>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.shelved') }} / {{ $t('dutyHandover.suppressed') }} / {{ $t('dutyHandover.outOfService') }}</h2>
        <p>
          <router-link v-if="shelvedValue !== null" data-test="handover-shelved-link" :to="{ path: '/alarms', query: { state: 'shelved', simulated: 'false' } }">{{ $t('dutyHandover.shelved') }}：{{ shelvedValue }}</router-link>
          <span v-else class="danger" data-test="handover-shelved-failed">{{ $t('dutyHandover.shelved') }}：{{ $t('dutyHandover.fetchFailed') }}</span>
          ·
          <router-link v-if="suppressedValue !== null" data-test="handover-suppressed-link" :to="{ path: '/alarms', query: { state: 'suppressed', simulated: 'false' } }">{{ $t('dutyHandover.suppressed') }}：{{ suppressedValue }}</router-link>
          <span v-else class="danger" data-test="handover-suppressed-failed">{{ $t('dutyHandover.suppressed') }}：{{ $t('dutyHandover.fetchFailed') }}</span>
          ·
          <router-link v-if="outOfServiceTotal !== null" data-test="handover-oos-link" to="/config/rules?state=outOfService">{{ $t('dutyHandover.outOfService') }}：{{ outOfServiceTotal }}</router-link>
          <span v-else class="danger" data-test="handover-oos-failed">{{ $t('dutyHandover.outOfService') }}：{{ $t('dutyHandover.fetchFailed') }}</span>
        </p>
        <p v-if="isFailed('outOfService')" data-test="handover-oos-error" class="tiny danger">{{ sectionError('outOfService') }}</p>
        <p v-else-if="outOfServiceTotal === 0" data-test="handover-oos-empty" class="tiny muted">{{ $t('dutyHandover.noOutOfService') }}</p>
        <ul v-if="outOfServiceRules.length" data-test="handover-oos-reasons">
          <li v-for="rule in outOfServiceRules" :key="rule.id">
            <router-link :to="{ path: '/config/rules', query: { state: 'outOfService' } }">{{ rule.message || ('#' + rule.id) }}<template v-if="rule.outOfServiceReason"> — {{ rule.outOfServiceReason }}</template></router-link>
          </li>
        </ul>
        <p v-if="oosNote" class="tiny muted" data-test="handover-oos-limit">{{ oosNote }}</p>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.pendingReview') }}</h2>
        <p v-if="isFailed('pending')" data-test="handover-pending-section-error" class="danger">{{ sectionError('pending') }}</p>
        <p v-else-if="!pending.length" data-test="handover-pending-empty">{{ $t('dutyHandover.noPending') }}</p>
        <ul v-else data-test="handover-pending">
          <li v-for="row in pending" :key="row.request.id">
            <router-link data-test="handover-pending-link" :to="{ path: '/control', query: { tab: 'requests' } }">
              {{ kindLabel(row.request.kind) }} · {{ row.request.requestedBy }} · {{ row.sequenceName || row.recipe?.recipeName || row.request.id }}
            </router-link>
            <el-button v-if="canOperate" link type="primary" size="small" class="no-print" data-test="handover-follow-up-add" @click="openFollowUp(followUpFromPending(row))">{{ $t('dutyHandover.addFollowUp') }}</el-button>
          </li>
        </ul>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.runningSequences') }}
          <el-tag v-if="isFailed('runs')" type="danger" size="small">{{ $t('dutyHandover.stateFailed') }}</el-tag>
        </h2>
        <p v-if="isFailed('runs')" class="danger" data-test="handover-runs-section-error">{{ sectionError('runs') }}</p>
        <p v-else-if="!runningSequences.length">{{ $t('dutyHandover.noneRunning') }}</p>
        <ul v-else data-test="handover-sequences">
          <li v-for="run in runningSequences" :key="run.id">
            <router-link data-test="handover-sequence-link" :to="{ path: '/control', query: { tab: 'sequences' } }">
              {{ run.sequenceName }} · {{ run.startedBy }} · {{ runStatusLabel(run.status) }}
            </router-link>
          </li>
        </ul>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.runningRecipes') }}
          <el-tag v-if="isFailed('downloads')" type="danger" size="small">{{ $t('dutyHandover.stateFailed') }}</el-tag>
        </h2>
        <p v-if="isFailed('downloads')" class="danger" data-test="handover-downloads-section-error">{{ sectionError('downloads') }}</p>
        <p v-else-if="!runningRecipes.length">{{ $t('dutyHandover.noneRunning') }}</p>
        <ul v-else data-test="handover-recipes">
          <li v-for="download in runningRecipes" :key="download.id">
            <router-link data-test="handover-recipe-link" :to="{ path: '/recipes', query: { downloadId: String(download.id) }, hash: '#downloads' }">
              {{ download.recipeName || download.id }} · {{ download.statusLabel || runStatusLabel(download.status) }}
            </router-link>
          </li>
        </ul>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.attention') }}
          <el-tag v-if="attentionFailed" type="danger" size="small">{{ $t('dutyHandover.stateFailed') }}</el-tag>
          <el-tag v-else-if="attentionUnverified" type="warning" size="small">{{ $t('dutyHandover.statePartial') }}</el-tag>
        </h2>
        <RuntimeBanners :health="health" />
        <p v-if="attentionFailed" data-test="handover-attention-error" class="danger">{{ attentionFailed }}</p>
        <p v-if="!attentionItems.length && !attentionFailed" data-test="handover-attention-empty">{{ $t('dutyHandover.noAttention') }}</p>
        <ul v-if="attentionItems.length" data-test="handover-attention">
          <li v-for="item in attentionItems" :key="item.key">
            <router-link :data-test="item.test" :to="item.to">{{ item.label }}</router-link>
            <el-button v-if="canOperate" link type="primary" size="small" class="no-print" data-test="handover-follow-up-add" @click="openFollowUp(item.follow)">{{ $t('dutyHandover.addFollowUp') }}</el-button>
          </li>
        </ul>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.workOrders') }}
          <el-tag v-if="isPartial('workOrders')" type="warning" size="small">{{ $t('dutyHandover.statePartial') }}</el-tag>
        </h2>
        <p v-if="isFailed('workOrders')" data-test="handover-work-orders-section-error" class="danger">{{ sectionError('workOrders') }}</p>
        <p v-else-if="!openWorkOrders.length" data-test="handover-work-orders-empty">{{ $t('dutyHandover.noOpenWorkOrders') }}</p>
        <ul v-else data-test="handover-work-orders">
          <li v-for="order in openWorkOrders" :key="order.id">
            <router-link data-test="handover-work-order-link" :to="{ path: '/assets', query: { tab: 'workOrders' } }">
              {{ order.number }} · {{ order.title }}
              <span v-if="isOverdueOrder(order)"> · {{ $t('dutyHandover.overdue') }} · {{ $t('dutyHandover.plannedEnd') }} {{ order.plannedEndTs ? formatTime(order.plannedEndTs) : '-' }}</span>
            </router-link>
            <el-button v-if="canOperate && isOverdueOrder(order)" link type="primary" size="small" class="no-print" data-test="handover-follow-up-add" @click="openFollowUp(followUpFromOrder(order))">{{ $t('dutyHandover.addFollowUp') }}</el-button>
          </li>
        </ul>
        <p v-if="workOrderNote" class="tiny muted" data-test="handover-work-orders-limit">{{ workOrderNote }}</p>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.unreleasedMomentary') }}
          <el-tag v-if="isFailed('leases')" type="danger" size="small">{{ $t('dutyHandover.stateFailed') }}</el-tag>
        </h2>
        <p v-if="isFailed('leases')" data-test="handover-momentary-section-error" class="danger">{{ sectionError('leases') }}</p>
        <p v-else-if="!momentaryLeases.length" data-test="handover-momentary-empty">{{ $t('dutyHandover.noUnreleasedMomentary') }}</p>
        <ul v-else data-test="handover-momentary">
          <li v-for="lease in momentaryLeases" :key="lease.id">
            <router-link data-test="handover-momentary-link" :to="{ path: '/config/tags', query: { q: lease.tagName || String(lease.tagId) } }">
              {{ lease.tagName }} · {{ $t('dutyHandover.tag') }} #{{ lease.tagId }}
              · {{ $t('dutyHandover.momentaryReleaseValue') }} {{ lease.releaseValue }}
              <span v-if="lease.source"> · {{ lease.source }}</span>
              <span v-if="lease.releaseRetrying"> · {{ $t('dutyHandover.momentaryRetrying') }}</span>
              <span v-if="lease.persistenceState && lease.persistenceState !== 'Persisted'" data-test="handover-momentary-persistence"> · {{ momentaryPersistenceLabel(lease.persistenceState) }}</span>
            </router-link>
            <el-button v-if="canOperate" link type="primary" size="small" class="no-print" data-test="handover-follow-up-add" @click="openFollowUp(followUpFromLease(lease))">{{ $t('dutyHandover.addFollowUp') }}</el-button>
          </li>
        </ul>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.offlineDesktops') }}
          <el-tag v-if="isFailed('desktops')" type="danger" size="small">{{ $t('dutyHandover.stateFailed') }}</el-tag>
        </h2>
        <p v-if="isFailed('desktops')" data-test="handover-offline-desktops-section-error" class="danger">{{ sectionError('desktops') }}</p>
        <p v-else-if="!offlineDesktops.length" data-test="handover-offline-desktops-empty">{{ $t('dutyHandover.noOfflineDesktops') }}</p>
        <ul v-else data-test="handover-offline-desktops">
          <li v-for="client in offlineDesktops" :key="client.clientId">
            <router-link data-test="handover-offline-desktop-link" to="/ops">
              {{ client.machineName }}
              <span v-if="client.targetName || client.targetKind"> · {{ $t('dutyHandover.offlineDesktopTarget') }} {{ client.targetName || client.targetKind }}</span>
              · {{ $t('dutyHandover.offlineSince') }} {{ formatTime(client.lastSeenTs) }}
            </router-link>
          </li>
        </ul>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.externalWrites') }}
          <el-tag v-if="isPartial('externalWrites')" type="warning" size="small">{{ $t('dutyHandover.statePartial') }}</el-tag>
        </h2>
        <p v-if="isFailed('externalWrites')" data-test="handover-external-writes-section-error" class="danger">{{ sectionError('externalWrites') }}</p>
        <p v-else-if="!externalWrites.length" data-test="handover-external-writes-empty">{{ $t('dutyHandover.noExternalWrites') }}</p>
        <ul v-else data-test="handover-external-writes">
          <li v-for="item in externalWrites" :key="item.id">
            {{ formatTime(item.ts) }} · {{ item.tagName }} · {{ item.source || item.origin }} · {{ item.result }}
            <span v-if="item.userName"> · {{ $t('dutyHandover.byUser', [item.userName]) }}</span>
          </li>
        </ul>
        <p v-if="externalWritesNote" class="tiny muted" data-test="handover-external-writes-limit">{{ externalWritesNote }}</p>
        <p><router-link data-test="handover-audit-link" to="/system?tab=logs">{{ $t('dutyHandover.viewAudit') }}</router-link></p>
      </section>

      <section data-test="handover-followups-print-section">
        <h2>{{ $t('dutyHandover.followUpsTitle') }}</h2>
        <p v-if="!followUps.length" class="tiny muted">{{ $t('dutyHandover.noFollowUps') }}</p>
        <ul v-else data-test="handover-followups-print">
          <li v-for="item in followUps" :key="'print-' + item.id">
            {{ sourceTypeLabel(item.sourceType) }} · {{ item.title }} · {{ $t('dutyHandover.followUpOwner', [item.owner]) }} · {{ $t('dutyHandover.followUpNextCheck', [item.nextCheck]) }}
            <template v-if="item.reviewDueTs"> · {{ $t('dutyHandover.followUpReviewDue', [formatTime(item.reviewDueTs)]) }}</template>
          </li>
        </ul>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.sound') }}</h2>
        <p data-test="handover-sound">{{ soundEnabled ? $t('dutyHandover.unmuted') : $t('dutyHandover.muted') }}</p>
      </section>

      <section>
        <h2>{{ $t('dutyHandover.dataFreshness') }}</h2>
        <p data-test="handover-freshness">{{ freshnessText }}</p>
        <p v-if="isStandby">{{ $t('dutyHandover.standby', [primaryUrl || '--']) }}</p>
      </section>
    </div>

    <el-dialog v-model="followUpDialog.visible" :title="followUpDialog.id ? $t('dutyHandover.editFollowUp') : $t('dutyHandover.addFollowUp')" width="560px" class="no-print" append-to-body>
      <el-form label-position="top" @submit.prevent>
        <el-form-item :label="$t('dutyHandover.followUpSource')">
          <el-input v-model="followUpDialog.title" data-test="handover-follow-up-title" />
        </el-form-item>
        <el-form-item :label="$t('dutyHandover.followUpOwnerLabel')">
          <el-input v-model="followUpDialog.owner" data-test="handover-follow-up-owner" />
        </el-form-item>
        <el-form-item :label="$t('dutyHandover.followUpNextCheckLabel')">
          <el-input v-model="followUpDialog.nextCheck" type="textarea" :rows="2" data-test="handover-follow-up-next-check" />
        </el-form-item>
        <el-form-item :label="$t('dutyHandover.followUpReviewDueLabel')">
          <el-date-picker v-model="followUpDialog.reviewDue" type="datetime" :placeholder="$t('dutyHandover.followUpReviewDuePlaceholder')" data-test="handover-follow-up-due" />
        </el-form-item>
        <p v-if="followUpDialog.error" class="danger" data-test="handover-follow-up-error">{{ followUpDialog.error }}</p>
      </el-form>
      <template #footer>
        <el-button @click="followUpDialog.visible = false">{{ $t('common.cancel') }}</el-button>
        <el-button type="primary" :loading="followUpDialog.saving" data-test="handover-follow-up-save" @click="saveFollowUp">{{ $t('common.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import type { RouteLocationRaw } from 'vue-router'
import RuntimeBanners from '../components/RuntimeBanners.vue'
import RoleTaskCards from '../components/RoleTaskCards.vue'
import { alarmApi, areaApi, qualityApi, ruleApi, workOrderApi } from '../api'
import { opsApi, type DesktopClient } from '../api/ops'
import { controlApi, type ControlLockout, type ControlRun, type DeviceControlState, type ExternalWrite, type MomentaryLease } from '../api/control'
import { recipeApi, type RecipeDownload } from '../api/recipes'
import { pendingControlRequests, type ControlRequestRow } from '../composables/pendingApprovals'
import { useAlarmSound } from '../composables/useAlarmSound'
import { useServiceStatus } from '../composables/useServiceStatus'
import { useAuthStore } from '../stores/auth'
import { can } from '../access/policies'
import { errorMessage } from '../api/http'
import { alarmMessage, formatTime, levelLabel } from '../utils'
import { tr } from '../i18n'
import { traceabilityApi, type TraceabilityAttempt } from '../api/traceability'
import { handoverApi, type HandoverAcceptedSnapshot, type HandoverChecklist, type HandoverFollowUp, type HandoverRecord, type HandoverState } from '../api/handover'
import {
  buildSnapshot, diffSnapshot, isComplete, missingSections, parseSnapshot,
  type HandoverSnapshot, type LiveMetric, type SectionStatus, type SnapshotItem, type SnapshotMetric
} from '../composables/handoverModel'
import type { AlarmEvent, AlarmLevel, AlarmRule, AlarmShelve, AlarmSummary, Area, MaintenanceWorkOrder, QualityDispositionSummary } from '../types'

const auth = useAuthStore()
const { soundEnabled } = useAlarmSound()
const { health, healthError, isStandby, primaryUrl, refreshHealth } = useServiceStatus()
const loading = ref(false)
const error = ref('')
const actionError = ref('')
const actionMessage = ref('')
const savingDraft = ref(false)
const submitting = ref(false)
const accepting = ref(false)
const generatedAt = ref('--')
const lastCompleteRefreshTs = ref<number | null>(null)
const nowTs = ref(Date.now())
const operator = computed(() => auth.user?.displayName || auth.user?.userName || '--')
const canOperate = computed(() => can(auth.user, 'AckAlarm'))

const SHIFT_KEY = 'handover-shift-name'
const AREA_KEY = 'handover-area-name'
const shiftName = ref(readStored(SHIFT_KEY))
const areaName = ref(readStored(AREA_KEY))
const handoverBy = ref(operator.value)
const areas = ref<Area[]>([])
const areasError = ref('')

function readStored(key: string): string {
  try { return localStorage.getItem(key) ?? '' } catch { return '' }
}
function writeStored(key: string, value: string): void {
  try { if (value) localStorage.setItem(key, value); else localStorage.removeItem(key) } catch { /* ignore */ }
}

type LoadKey =
  | 'alarmLevels' | 'summary' | 'longRunning' | 'ackedCritical' | 'shelves' | 'outOfService'
  | 'pending' | 'runs' | 'downloads' | 'downloadsAttention' | 'lockouts' | 'modes'
  | 'captureExceptions' | 'quality' | 'workOrders' | 'externalWrites' | 'desktops' | 'leases'

const LOAD_KEYS: LoadKey[] = [
  'alarmLevels', 'summary', 'longRunning', 'ackedCritical', 'shelves', 'outOfService',
  'pending', 'runs', 'downloads', 'downloadsAttention', 'lockouts', 'modes',
  'captureExceptions', 'quality', 'workOrders', 'externalWrites', 'desktops', 'leases'
]

function initialStatuses(): Record<LoadKey, SectionStatus> {
  return Object.fromEntries(LOAD_KEYS.map(key => [key, { state: 'loading' }])) as Record<LoadKey, SectionStatus>
}
const loadStatuses = reactive<Record<LoadKey, SectionStatus>>(initialStatuses())
const loadLabels: Record<LoadKey, string> = {
  alarmLevels: tr('dutyHandover.unackedByLevel'),
  summary: tr('dutyHandover.alarmSummary'),
  longRunning: tr('dutyHandover.longRunningAlarms'),
  ackedCritical: tr('dutyHandover.ackedCritical'),
  shelves: tr('dutyHandover.shelved'),
  outOfService: tr('dutyHandover.outOfService'),
  pending: tr('dutyHandover.pendingReview'),
  runs: tr('dutyHandover.runningSequences'),
  downloads: tr('dutyHandover.runningRecipes'),
  downloadsAttention: tr('dutyHandover.partialRecipe'),
  lockouts: tr('dutyHandover.activeLockout'),
  modes: tr('dutyHandover.localDevice'),
  captureExceptions: tr('dutyHandover.captureExceptions'),
  quality: tr('dutyHandover.pendingQuality'),
  workOrders: tr('dutyHandover.workOrders'),
  externalWrites: tr('dutyHandover.externalWrites'),
  desktops: tr('dutyHandover.offlineDesktops'),
  leases: tr('dutyHandover.unreleasedMomentary')
}

function isFailed(key: LoadKey): boolean {
  return loadStatuses[key].state === 'failed'
}
function isPartial(key: LoadKey): boolean {
  return loadStatuses[key].state === 'partial'
}
function sectionError(key: LoadKey): string {
  return loadStatuses[key].error || tr('dutyHandover.sectionFailed')
}
const sectionErrorList = computed(() =>
  (Object.entries(loadStatuses) as [LoadKey, SectionStatus][])
    .filter(([, value]) => value.state === 'failed' && !!value.error)
    .map(([key, value]) => ({ key, message: value.error ?? '', label: loadLabels[key] }))
)
const summaryFailed = computed(() => isFailed('summary'))

const missing = computed(() => missingSections(loadStatuses, loadLabels))
const integrityComplete = computed(() => isComplete(loadStatuses))
const missingText = computed(() => missing.value
  .map(item => `${item.label}（${item.state === 'partial' ? tr('dutyHandover.statePartial') : tr('dutyHandover.stateFailed')}）`)
  .join('、'))
const lastCompleteRefreshText = computed(() => lastCompleteRefreshTs.value
  ? formatTime(lastCompleteRefreshTs.value)
  : tr('dutyHandover.neverComplete'))

// ---- 数据区 ----
const unackedByLevel = ref<{ level: NonNullable<AlarmLevel>; label: string; total: number | null }[]>([
  { level: 'Critical', label: levelLabel('Critical'), total: null },
  { level: 'Warning', label: levelLabel('Warning'), total: null },
  { level: 'Info', label: levelLabel('Info'), total: null }
])
const summary = ref<AlarmSummary | null>(null)
const derivedSimulatedUnack = ref<number | null>(null)
const liveEventsCapped = ref(false)
const longRunningAlarms = ref<AlarmEvent[]>([])
const ackedCritical = ref<AlarmEvent[]>([])
const ackedCriticalTotal = ref(0)
const shelvesList = ref<AlarmShelve[]>([])
const oosPage = ref<{ items: AlarmRule[]; total: number }>({ items: [], total: 0 })
const pending = ref<ControlRequestRow[]>([])
const allRuns = ref<ControlRun[]>([])
const allDownloads = ref<RecipeDownload[]>([])
const attentionDownloads = ref<RecipeDownload[]>([])
const lockouts = ref<ControlLockout[]>([])
const localDevices = ref<DeviceControlState[]>([])
const captureExceptions = ref<TraceabilityAttempt[]>([])
const captureTotal = ref(0)
const pendingQuality = ref<QualityDispositionSummary[]>([])
const qualityTotal = ref(0)
const workOrders = ref<MaintenanceWorkOrder[]>([])
const externalWrites = ref<ExternalWrite[]>([])
const desktopClients = ref<DesktopClient[]>([])
const momentaryLeases = ref<MomentaryLease[]>([])

const LIVE_EVENT_LIMIT = 1000
const ACKED_CRITICAL_LIMIT = 100
const WORK_ORDER_TAKE = 1000
const EXTERNAL_WRITE_TAKE = 50

const unackedTotal = computed<number | null>(() =>
  unackedByLevel.value.every(row => row.total !== null)
    ? unackedByLevel.value.reduce((sum, row) => sum + (row.total ?? 0), 0)
    : null
)
const simulatedUnackedValue = computed<number | null>(() => {
  if (loadStatuses.summary.state === 'ok' && summary.value && typeof summary.value.simulatedUnack === 'number') return summary.value.simulatedUnack
  return derivedSimulatedUnack.value
})
const rtnUnackValue = computed<number | null>(() =>
  loadStatuses.summary.state === 'ok' && summary.value ? summary.value.rtnUnack : null
)
const shelvedValue = computed<number | null>(() => {
  if (loadStatuses.summary.state === 'ok' && summary.value) return summary.value.shelved
  if (loadStatuses.shelves.state === 'ok') return shelvesList.value.length
  return null
})
const suppressedValue = computed<number | null>(() =>
  loadStatuses.summary.state === 'ok' && summary.value ? summary.value.suppressed : null
)
const outOfServiceTotal = computed<number | null>(() => {
  if (loadStatuses.summary.state === 'ok' && summary.value) return summary.value.outOfServiceRules
  if (loadStatuses.outOfService.state === 'ok') return oosPage.value.total
  return null
})
const outOfServiceRules = computed(() => oosPage.value.items)
const oosNote = computed(() => showingNote(oosPage.value.items.length, outOfServiceTotal.value))

const longRunningShown = computed(() => longRunningAlarms.value.slice(0, 20))
const longRunningNote = computed(() => {
  if (longRunningAlarms.value.length > longRunningShown.value.length) {
    return tr('dutyHandover.showingOfTotal', [longRunningShown.value.length, longRunningAlarms.value.length])
  }
  return ''
})
const ackedCriticalNote = computed(() => showingNote(ackedCritical.value.length, ackedCriticalTotal.value))
const captureNote = computed(() => showingNote(captureExceptions.value.length, captureTotal.value))
const qualityNote = computed(() => showingNote(pendingQuality.value.length, qualityTotal.value))
const workOrderNote = computed(() => isPartial('workOrders') ? sectionError('workOrders') : '')
const externalWritesNote = computed(() => isPartial('externalWrites') ? sectionError('externalWrites') : '')

function showingNote(shown: number, total: number | null): string {
  return total != null && total > shown ? tr('dutyHandover.showingOfTotal', [shown, total]) : ''
}

const runningSequences = computed(() => allRuns.value.filter(run => run.status === 'Running'))
const runningRecipes = computed(() => allDownloads.value.filter(download => download.status === 'Pending' || download.status === 'Running'))
const partialRecipes = computed(() => attentionDownloads.value.filter(isAttentionRecipe))
const interruptedSequences = computed(() => allRuns.value.filter(isInterruptedSequence))
const openWorkOrders = computed(() =>
  workOrders.value.filter(order => order.status !== 'Completed' && order.status !== 'Cancelled')
    .sort((a, b) => Number(isOverdueOrder(b)) - Number(isOverdueOrder(a)) || (a.plannedEndTs ?? 0) - (b.plannedEndTs ?? 0))
)
const offlineDesktops = computed(() =>
  desktopClients.value.filter(client => !client.online).sort((a, b) => a.lastSeenTs - b.lastSeenTs)
)

function kindLabel(kind: string): string {
  if (kind === 'command') return tr('dutyHandover.kindCommand')
  if (kind === 'recipe') return tr('dutyHandover.kindRecipe')
  if (kind === 'batch') return tr('dutyHandover.kindBatch')
  if (kind === 'sequence') return tr('dutyHandover.kindSequence')
  return kind
}

function momentaryPersistenceLabel(state: string): string {
  const labels: Record<string, string> = {
    PendingSync: tr('dutyHandover.momentaryPersistencePending'),
    SyncFailed: tr('dutyHandover.momentaryPersistenceSyncFailed'),
    ReleasePending: tr('dutyHandover.momentaryPersistenceReleasePending'),
    ReleasedRowCleanupPending: tr('dutyHandover.momentaryPersistenceCleanupPending')
  }
  return labels[state] ?? state
}

function runStatusLabel(status: string): string {
  const labels: Record<string, string> = {
    Running: tr('controlView.running2'),
    Completed: tr('controlView.done'),
    Failed: tr('controlView.failed'),
    Aborted: tr('controlView.aborted'),
    Pending: tr('controlView.pendingApproval'),
    PartiallyApplied: tr('dutyHandover.partiallyApplied'),
    Unknown: tr('dutyHandover.unknownResult')
  }
  return labels[status] ?? status
}

function isOverdueOrder(order: MaintenanceWorkOrder): boolean {
  if (!order.plannedEndTs) return false
  if (order.status === 'Completed' || order.status === 'Cancelled') return false
  return order.plannedEndTs < nowTs.value
}
function isInterruptedSequence(run: ControlRun): boolean {
  if (run.status !== 'Failed' && run.status !== 'Aborted') return false
  const message = (run as ControlRun & { message?: string }).message || ''
  return message.includes('结果未知') || message.includes('顺控中断') // i18n-ignore: server run message
}
function isAttentionRecipe(download: RecipeDownload): boolean {
  return download.needsVerification ?? (download.needsFieldCheck || download.written > 0)
}

// 列表项同时携带来源信息，便于一键建立“只引用原记录”的跨班跟进事项。
interface AttentionItem {
  key: string
  to: RouteLocationRaw
  label: string
  test: string
  follow: FollowUpDraft
}
interface FollowUpDraft {
  sourceType: string
  sourceId: string
  title: string
  linkPath: string
}
const attentionItems = computed<AttentionItem[]>(() => {
  const items: AttentionItem[] = []
  for (const lock of lockouts.value) {
    const target = lock.deviceId != null ? `${tr('dutyHandover.device')} #${lock.deviceId}` : `${tr('dutyHandover.tag')} #${lock.tagId}`
    const kind = lock.kind === 'NoOperate' ? tr('dutyHandover.lockoutNoOperate') : tr('dutyHandover.lockoutMaintenance')
    items.push({
      key: `lock-${lock.id}`, to: { path: '/control', query: { tab: 'lockouts' } },
      label: `${tr('dutyHandover.activeLockout')}：${kind} · ${target} · ${lock.placedBy}`, test: 'handover-lockout-link',
      follow: { sourceType: 'lockout', sourceId: String(lock.id), title: `${tr('dutyHandover.activeLockout')} ${kind} ${target}`, linkPath: '/control?tab=lockouts' }
    })
  }
  for (const state of localDevices.value) {
    items.push({
      key: `local-${state.deviceId}`, to: { path: '/control', query: { tab: 'modes' } },
      label: `${tr('dutyHandover.localDevice')}：#${state.deviceId}${state.reason ? ' · ' + state.reason : ''}`, test: 'handover-local-link',
      follow: { sourceType: 'localDevice', sourceId: String(state.deviceId), title: `${tr('dutyHandover.localDevice')} #${state.deviceId}`, linkPath: '/control?tab=modes' }
    })
  }
  for (const run of interruptedSequences.value) {
    items.push({
      key: `seq-${run.id}`, to: { path: '/control', query: { tab: 'sequences' } },
      label: `${tr('dutyHandover.interruptedSequence')}：${run.sequenceName} · ${runStatusLabel(run.status)}`, test: 'handover-interrupted-sequence-link',
      follow: { sourceType: 'sequence', sourceId: String(run.id), title: `${tr('dutyHandover.interruptedSequence')} ${run.sequenceName}`, linkPath: '/control?tab=sequences' }
    })
  }
  for (const download of partialRecipes.value) {
    items.push({
      key: `recipe-${download.id}`, to: { path: '/recipes', query: { downloadId: String(download.id) }, hash: '#downloads' },
      label: `${tr('dutyHandover.partialRecipe')}：${download.recipeName || download.id} · ${download.statusLabel || runStatusLabel(download.status)}`, test: 'handover-partial-recipe-link',
      follow: { sourceType: 'recipe', sourceId: String(download.id), title: `${tr('dutyHandover.partialRecipe')} ${download.recipeName || download.id}`, linkPath: `/recipes?downloadId=${download.id}` }
    })
  }
  return items
})

const attentionFailed = computed(() => {
  const keys: LoadKey[] = ['lockouts', 'modes', 'runs', 'downloads', 'downloadsAttention']
  return keys.filter(key => isFailed(key)).map(key => `${loadLabels[key]}：${sectionError(key)}`).join('；')
})
const attentionUnverified = computed(() =>
  (['lockouts', 'modes', 'runs', 'downloads', 'downloadsAttention'] as LoadKey[]).some(key => loadStatuses[key].state !== 'ok')
)

const freshnessText = computed(() => {
  if (healthError.value) return healthError.value
  if (!health.value) return tr('dutyHandover.unknown')
  return health.value.status === 'ok' ? tr('dutyHandover.fresh') : tr('dutyHandover.stale')
})
const printComplete = computed(() => integrityComplete.value)

// ---- 各分区加载：失败保留“获取失败”，不回退为 0/无事项 ----
function markOk(key: LoadKey): void {
  loadStatuses[key] = { state: 'ok', updatedTs: Date.now() }
}
function markPartial(key: LoadKey, message: string): void {
  loadStatuses[key] = { state: 'partial', error: message, updatedTs: Date.now() }
}
function markFailed(key: LoadKey, err: unknown): void {
  loadStatuses[key] = { state: 'failed', error: errorMessage(err, tr('dutyHandover.sectionFailed')), updatedTs: Date.now() }
}

async function loadAlarmLevels(): Promise<void> {
  const levels: NonNullable<AlarmLevel>[] = ['Critical', 'Warning', 'Info']
  const results = await Promise.all(levels.map(async level => {
    try {
      const page = await alarmApi.queryPage({ live: true, state: 'unack', level, simulated: false, limit: 1, offset: 0 })
      return { level, total: typeof page.total === 'number' ? page.total : null, error: '' }
    } catch (err) {
      return { level, total: null, error: errorMessage(err, tr('dutyHandover.sectionFailed')) }
    }
  }))
  unackedByLevel.value = results.map(row => ({ level: row.level, label: levelLabel(row.level), total: row.total }))
  const failed = results.filter(row => row.total === null)
  if (!failed.length) markOk('alarmLevels')
  else loadStatuses.alarmLevels = {
    state: 'failed',
    error: failed.map(row => `${levelLabel(row.level)}：${row.error}`).join('；'),
    updatedTs: Date.now()
  }
}

async function loadSummary(): Promise<void> {
  try {
    summary.value = await alarmApi.summary()
    markOk('summary')
  } catch (err) {
    summary.value = null
    markFailed('summary', err)
  }
}

async function loadLongRunning(): Promise<void> {
  try {
    const events = await alarmApi.query({ live: true, activeOnly: true, includeShelved: false, priorityFirst: true, limit: LIVE_EVENT_LIMIT })
    const list = Array.isArray(events) ? events : []
    const now = Date.now()
    liveEventsCapped.value = list.length >= LIVE_EVENT_LIMIT
    derivedSimulatedUnack.value = liveEventsCapped.value ? null : list.filter(alarm =>
      !alarm.endTs && !alarm.shelved && !alarm.suppressed && alarm.simulated && !alarm.ackTs).length
    longRunningAlarms.value = list
      .filter(alarm => !alarm.endTs && !alarm.shelved && !alarm.suppressed && !alarm.simulated && now - alarm.startTs >= 30 * 60_000)
      .sort((a, b) => a.startTs - b.startTs)
    if (liveEventsCapped.value) markPartial('longRunning', tr('dutyHandover.listTruncatedPossible', [LIVE_EVENT_LIMIT]))
    else markOk('longRunning')
  } catch (err) {
    longRunningAlarms.value = []
    derivedSimulatedUnack.value = null
    liveEventsCapped.value = false
    markFailed('longRunning', err)
  }
}

async function loadAckedCritical(): Promise<void> {
  try {
    const page = await alarmApi.queryPage({ live: true, state: 'acked', level: 'Critical', simulated: false, limit: ACKED_CRITICAL_LIMIT, offset: 0 })
    ackedCritical.value = page.items
    ackedCriticalTotal.value = page.total
    if (page.total > page.items.length) markPartial('ackedCritical', tr('dutyHandover.listTruncatedTotal', [page.items.length, page.total]))
    else markOk('ackedCritical')
  } catch (err) {
    ackedCritical.value = []
    ackedCriticalTotal.value = 0
    markFailed('ackedCritical', err)
  }
}

async function loadShelves(): Promise<void> {
  try {
    const rows = await ruleApi.shelves()
    shelvesList.value = Array.isArray(rows) ? rows : []
    markOk('shelves')
  } catch (err) {
    shelvesList.value = []
    markFailed('shelves', err)
  }
}

async function loadOutOfService(): Promise<void> {
  try {
    const page = await ruleApi.page({ state: 'outOfService', take: 200 })
    const items = Array.isArray(page) ? page : page?.items ?? []
    const total = Array.isArray(page) ? items.length : page?.total ?? items.length
    oosPage.value = { items, total }
    if (total > items.length) markPartial('outOfService', tr('dutyHandover.listTruncatedTotal', [items.length, total]))
    else markOk('outOfService')
  } catch (err) {
    oosPage.value = { items: [], total: 0 }
    markFailed('outOfService', err)
  }
}

async function loadPending(): Promise<void> {
  try {
    const rows = await controlApi.requests()
    pending.value = pendingControlRequests(rows ?? [])
    markOk('pending')
  } catch (err) {
    pending.value = []
    markFailed('pending', err)
  }
}

function normalizeRunList(value: unknown): ControlRun[] {
  if (Array.isArray(value)) return value as ControlRun[]
  const items = (value as { items?: ControlRun[] } | null | undefined)?.items
  return Array.isArray(items) ? items : []
}
function normalizeDownloadList(value: unknown): RecipeDownload[] {
  if (Array.isArray(value)) return value as RecipeDownload[]
  const items = (value as { items?: RecipeDownload[] } | null | undefined)?.items
  return Array.isArray(items) ? items : []
}

async function loadRuns(): Promise<void> {
  try {
    allRuns.value = normalizeRunList(await controlApi.runs())
    markOk('runs')
  } catch (err) {
    allRuns.value = []
    markFailed('runs', err)
  }
}
async function loadDownloads(): Promise<void> {
  try {
    allDownloads.value = normalizeDownloadList(await recipeApi.downloads())
    markOk('downloads')
  } catch (err) {
    allDownloads.value = []
    markFailed('downloads', err)
  }
}
async function loadDownloadsAttention(): Promise<void> {
  try {
    attentionDownloads.value = normalizeDownloadList(await recipeApi.downloads(undefined, undefined, true))
    markOk('downloadsAttention')
  } catch (err) {
    attentionDownloads.value = []
    markFailed('downloadsAttention', err)
  }
}
async function loadLockouts(): Promise<void> {
  try {
    const value = await controlApi.lockouts()
    const rows = Array.isArray(value) ? value : (value as { items?: ControlLockout[] } | null)?.items ?? []
    lockouts.value = rows.filter(row => !row.removedTs)
    markOk('lockouts')
  } catch (err) {
    lockouts.value = []
    markFailed('lockouts', err)
  }
}
async function loadModes(): Promise<void> {
  try {
    const rows = await controlApi.modes()
    localDevices.value = (rows ?? []).filter(row => row.mode === 'Local')
    markOk('modes')
  } catch (err) {
    localDevices.value = []
    markFailed('modes', err)
  }
}
async function loadCaptureExceptions(): Promise<void> {
  try {
    const page = await traceabilityApi.attempts({ pendingOnly: true, page: 1, pageSize: 200 })
    captureExceptions.value = page?.items ?? []
    captureTotal.value = typeof page?.total === 'number' ? page.total : captureExceptions.value.length
    if (captureTotal.value > captureExceptions.value.length) markPartial('captureExceptions', tr('dutyHandover.listTruncatedTotal', [captureExceptions.value.length, captureTotal.value]))
    else markOk('captureExceptions')
  } catch (err) {
    captureExceptions.value = []
    captureTotal.value = 0
    markFailed('captureExceptions', err)
  }
}
async function loadQuality(): Promise<void> {
  try {
    const page = await qualityApi.dispositions({ status: 'Pending', page: 1, pageSize: 200 })
    pendingQuality.value = page?.items ?? []
    qualityTotal.value = typeof page?.total === 'number' ? page.total : pendingQuality.value.length
    if (qualityTotal.value > pendingQuality.value.length) markPartial('quality', tr('dutyHandover.listTruncatedTotal', [pendingQuality.value.length, qualityTotal.value]))
    else markOk('quality')
  } catch (err) {
    pendingQuality.value = []
    qualityTotal.value = 0
    markFailed('quality', err)
  }
}
async function loadWorkOrders(): Promise<void> {
  try {
    const rows = await workOrderApi.list({ take: WORK_ORDER_TAKE })
    workOrders.value = Array.isArray(rows) ? rows : []
    if (workOrders.value.length >= WORK_ORDER_TAKE) markPartial('workOrders', tr('dutyHandover.listTruncatedPossible', [WORK_ORDER_TAKE]))
    else markOk('workOrders')
  } catch (err) {
    workOrders.value = []
    markFailed('workOrders', err)
  }
}
async function loadLeases(): Promise<void> {
  try {
    const rows = await controlApi.momentaryLeases()
    momentaryLeases.value = Array.isArray(rows) ? rows : []
    markOk('leases')
  } catch (err) {
    momentaryLeases.value = []
    markFailed('leases', err)
  }
}
async function loadDesktops(): Promise<void> {
  try {
    const result = await opsApi.desktopClients()
    desktopClients.value = result?.clients ?? []
    markOk('desktops')
  } catch (err) {
    desktopClients.value = []
    markFailed('desktops', err)
  }
}
async function loadExternalWrites(): Promise<void> {
  try {
    const rows = await controlApi.externalWrites(EXTERNAL_WRITE_TAKE)
    externalWrites.value = Array.isArray(rows) ? rows : []
    if (externalWrites.value.length >= EXTERNAL_WRITE_TAKE) markPartial('externalWrites', tr('dutyHandover.listTruncatedPossible', [EXTERNAL_WRITE_TAKE]))
    else markOk('externalWrites')
  } catch (err) {
    externalWrites.value = []
    markFailed('externalWrites', err)
  }
}

async function loadAreas(): Promise<void> {
  try {
    areas.value = await areaApi.list()
    areasError.value = ''
  } catch (err) {
    // 加载失败时保留上次的区域选项：清空会被误读成「没有配置区域」，实际只是暂时读不到。
    areasError.value = errorMessage(err, tr('dutyHandover.areasLoadFailed'))
  }
}

// ---- 交班记录 / 跟进事项 ----
const handoverState = ref<HandoverState | null>(null)
const handoverStateError = ref('')
const followUps = ref<HandoverFollowUp[]>([])
const followUpsError = ref('')
const draftRecord = computed(() => handoverState.value?.draft ?? null)
const latestRecord = computed(() => handoverState.value?.latest ?? null)
const latestSnapshot = computed<HandoverSnapshot | null>(() => parseSnapshot(latestRecord.value?.snapshotJson))
const draftId = ref<number | null>(null)
const draftVersion = ref<number | null>(null)

function parseChecklist(json: string | null | undefined): HandoverChecklist | null {
  if (!json) return null
  try {
    const raw = JSON.parse(json) as Partial<HandoverChecklist> | null
    if (!raw || typeof raw !== 'object' || !Array.isArray(raw.items)) return null
    return raw as HandoverChecklist
  } catch {
    return null
  }
}

function parseAcceptedSnapshot(json: string | null | undefined): HandoverAcceptedSnapshot | null {
  if (!json) return null
  try {
    const raw = JSON.parse(json) as Partial<HandoverAcceptedSnapshot> | null
    if (!raw || typeof raw !== 'object' || !Array.isArray(raw.followUps)) return null
    return raw as HandoverAcceptedSnapshot
  } catch {
    return null
  }
}

const latestChecklist = computed<HandoverChecklist | null>(() => parseChecklist(latestRecord.value?.checklistJson))
const latestAcceptedSnapshot = computed<HandoverAcceptedSnapshot | null>(() => parseAcceptedSnapshot(latestRecord.value?.acceptedSnapshotJson))
const checklist = ref<HandoverChecklist | null>(null)
const checklistLoading = ref(false)
const checklistError = ref('')
const records = ref<HandoverRecord[]>([])
const recordsError = ref('')

function checklistCategoryLabel(key: string): string {
  return tr(`dutyHandover.checklistCategories.${key}`)
}

function acceptedFollowUps(rec: HandoverRecord): HandoverFollowUp[] {
  return parseAcceptedSnapshot(rec.acceptedSnapshotJson)?.followUps ?? []
}

function recordCounts(rec: HandoverRecord): string {
  const accepted = parseAcceptedSnapshot(rec.acceptedSnapshotJson)
  const frozen = accepted?.checklist ?? parseChecklist(rec.checklistJson)
  return tr('dutyHandover.recordCounts', [frozen?.items.length ?? 0, accepted?.followUps.length ?? 0])
}

async function loadChecklist(): Promise<void> {
  checklistLoading.value = true
  checklistError.value = ''
  try {
    checklist.value = await handoverApi.checklist({
      areaId: areaIdByName(),
      handoverBy: handoverBy.value.trim() || operator.value
    })
  } catch (err) {
    checklistError.value = errorMessage(err, tr('dutyHandover.checklistFailed'))
  } finally {
    checklistLoading.value = false
  }
}

async function loadRecords(): Promise<void> {
  try {
    records.value = await handoverApi.records(20)
    recordsError.value = ''
  } catch (err) {
    recordsError.value = errorMessage(err, tr('dutyHandover.recordsLoadFailed'))
  }
}

async function loadHandoverState(): Promise<void> {
  try {
    const state = await handoverApi.state()
    handoverState.value = state
    followUps.value = state.followUps ?? []
    handoverStateError.value = ''
    followUpsError.value = ''
    if (state.draft) {
      draftId.value = state.draft.id
      draftVersion.value = state.draft.version
      if (!shiftName.value.trim() && state.draft.shiftName) shiftName.value = state.draft.shiftName
      if (!areaName.value.trim() && state.draft.areaName) areaName.value = state.draft.areaName
      if (state.draft.handoverBy) handoverBy.value = state.draft.handoverBy
    } else {
      draftId.value = null
      draftVersion.value = null
    }
  } catch (err) {
    handoverStateError.value = errorMessage(err, tr('dutyHandover.recordLoadFailed'))
    followUpsError.value = handoverStateError.value
  }
}

function recordStatusLabel(status: string): string {
  if (status === 'Draft') return tr('dutyHandover.statusDraft')
  if (status === 'Submitted') return tr('dutyHandover.statusSubmitted')
  if (status === 'Accepted') return tr('dutyHandover.statusAccepted')
  return status
}

function sourceTypeLabel(type: string): string {
  const labels: Record<string, string> = {
    workOrder: tr('dutyHandover.sourceWorkOrder'),
    quality: tr('dutyHandover.sourceQuality'),
    recipe: tr('dutyHandover.sourceRecipe'),
    lease: tr('dutyHandover.sourceLease'),
    lockout: tr('dutyHandover.sourceLockout'),
    localDevice: tr('dutyHandover.sourceLocalDevice'),
    sequence: tr('dutyHandover.sourceSequence'),
    control: tr('dutyHandover.sourceControl'),
    alarm: tr('dutyHandover.sourceAlarm'),
    repeatAlarm: tr('dutyHandover.sourceRepeatAlarm'),
    alarmShelf: tr('dutyHandover.sourceAlarmShelf'),
    device: tr('dutyHandover.sourceDevice'),
    command: tr('dutyHandover.sourceCommand'),
    manual: tr('dutyHandover.sourceManual')
  }
  return labels[type] ?? type
}

function linkTarget(link: string): RouteLocationRaw {
  try {
    const url = new URL(link, 'http://local')
    const query: Record<string, string> = {}
    url.searchParams.forEach((value, key) => { query[key] = value })
    return { path: url.pathname, query, hash: url.hash || undefined }
  } catch {
    return { path: '/' }
  }
}

function followUpFromQuality(item: QualityDispositionSummary): FollowUpDraft {
  return { sourceType: 'quality', sourceId: String(item.id), title: `${item.sn} · ${item.product || item.batchNo}`, linkPath: `/quality?tab=records&sn=${encodeURIComponent(item.sn)}` }
}
function followUpFromPending(row: ControlRequestRow): FollowUpDraft {
  return { sourceType: 'control', sourceId: String(row.request.id), title: `${kindLabel(row.request.kind)} · ${row.sequenceName || row.recipe?.recipeName || row.request.id}`, linkPath: '/control?tab=requests' }
}
function followUpFromOrder(order: MaintenanceWorkOrder): FollowUpDraft {
  return { sourceType: 'workOrder', sourceId: String(order.id), title: `${order.number} · ${order.title}`, linkPath: '/assets?tab=workOrders' }
}
function followUpFromLease(lease: MomentaryLease): FollowUpDraft {
  return { sourceType: 'lease', sourceId: String(lease.id), title: `${tr('dutyHandover.unreleasedMomentary')} ${lease.tagName || '#' + lease.tagId}`, linkPath: `/config/tags?q=${encodeURIComponent(lease.tagName || String(lease.tagId))}` }
}

const followUpDialog = reactive({
  visible: false, saving: false, id: null as number | null,
  sourceType: '', sourceId: '', title: '', linkPath: '',
  owner: '', nextCheck: '', reviewDue: null as Date | null, error: ''
})

function openFollowUp(prefill?: FollowUpDraft, item?: HandoverFollowUp): void {
  actionError.value = ''
  if (item) {
    Object.assign(followUpDialog, {
      visible: true, saving: false, id: item.id,
      sourceType: item.sourceType, sourceId: item.sourceId, title: item.title, linkPath: item.linkPath,
      owner: item.owner, nextCheck: item.nextCheck,
      reviewDue: item.reviewDueTs ? new Date(item.reviewDueTs) : null, error: ''
    })
    return
  }
  Object.assign(followUpDialog, {
    visible: true, saving: false, id: null,
    sourceType: prefill?.sourceType ?? 'manual', sourceId: prefill?.sourceId ?? 'manual',
    title: prefill?.title ?? '', linkPath: prefill?.linkPath ?? '/handover',
    owner: auth.user?.displayName || auth.user?.userName || '', nextCheck: '', reviewDue: null, error: ''
  })
}

async function saveFollowUp(): Promise<void> {
  if (followUpDialog.saving) return
  const owner = followUpDialog.owner.trim()
  const nextCheck = followUpDialog.nextCheck.trim()
  const title = followUpDialog.title.trim()
  if (!title) { followUpDialog.error = tr('dutyHandover.followUpTitleRequired'); return }
  if (!owner) { followUpDialog.error = tr('dutyHandover.followUpOwnerRequired'); return }
  if (!nextCheck) { followUpDialog.error = tr('dutyHandover.followUpNextRequired'); return }
  followUpDialog.saving = true
  followUpDialog.error = ''
  try {
    const saved = await handoverApi.saveFollowUp({
      id: followUpDialog.id ?? undefined,
      sourceType: followUpDialog.sourceType || 'manual',
      sourceId: followUpDialog.sourceId || 'manual',
      title, linkPath: followUpDialog.linkPath || '/handover',
      owner, nextCheck,
      reviewDueTs: followUpDialog.reviewDue ? followUpDialog.reviewDue.getTime() : null,
      originHandoverId: latestRecord.value?.id ?? null
    })
    const index = followUps.value.findIndex(item => item.id === saved.id)
    if (index >= 0) followUps.value.splice(index, 1, saved)
    else followUps.value.unshift(saved)
    followUpDialog.visible = false
    ElMessage.success(tr('dutyHandover.followUpSaved'))
  } catch (err) {
    followUpDialog.error = errorMessage(err, tr('dutyHandover.followUpSaveFailed'))
  } finally {
    followUpDialog.saving = false
  }
}

async function closeFollowUp(item: HandoverFollowUp): Promise<void> {
  let note = ''
  try {
    const result = await ElMessageBox.prompt(tr('dutyHandover.closeFollowUpConfirm'), tr('dutyHandover.closeFollowUp'), {
      confirmButtonText: tr('dutyHandover.closeFollowUp'),
      cancelButtonText: tr('common.cancel'),
      inputPlaceholder: tr('dutyHandover.closeFollowUpNotePlaceholder')
    })
    note = (result.value ?? '').trim()
  } catch { return }
  try {
    await handoverApi.closeFollowUp(item.id, note)
    followUps.value = followUps.value.filter(row => row.id !== item.id)
    ElMessage.success(tr('dutyHandover.followUpClosed'))
  } catch (err) {
    actionError.value = errorMessage(err, tr('dutyHandover.followUpCloseFailed'))
  }
}

// ---- 快照与提交后变化 ----
const snapshotItems = computed<SnapshotItem[]>(() => {
  const items: SnapshotItem[] = []
  for (const alarm of longRunningAlarms.value) {
    items.push({
      key: `alarm-long-${alarm.id}`, section: 'longRunning',
      label: `${tr('dutyHandover.longRunningAlarms')}：${alarmMessage(alarm)} · ${formatTime(alarm.startTs)}`,
      link: `/alarms?state=active&simulated=false&focus=${alarm.id}`
    })
  }
  for (const alarm of ackedCritical.value) {
    items.push({
      key: `alarm-acked-critical-${alarm.id}`, section: 'ackedCritical',
      label: `${tr('dutyHandover.ackedCritical')}：${alarmMessage(alarm)} · ${formatTime(alarm.startTs)}`,
      link: `/alarms?state=acked&level=Critical&simulated=false&focus=${alarm.id}`
    })
  }
  for (const attempt of captureExceptions.value) {
    items.push({
      key: `capture-${attempt.id}`, section: 'captureExceptions',
      label: `${tr('dutyHandover.captureExceptions')}：${attempt.jobName} · ${attempt.sn || tr('traceability.unlinkedSn')}`,
      link: `/traceability?tab=attempts&attemptId=${encodeURIComponent(attempt.id)}&attemptSn=${encodeURIComponent(attempt.sn ?? '')}`
    })
  }
  for (const item of pendingQuality.value) {
    items.push({
      key: `quality-${item.id}`, section: 'quality',
      label: `${tr('dutyHandover.pendingQuality')}：${item.sn} · ${item.product || item.batchNo} · ${item.owner}`,
      link: `/quality?tab=records&sn=${encodeURIComponent(item.sn)}`
    })
  }
  for (const rule of outOfServiceRules.value) {
    items.push({
      key: `oos-${rule.id}`, section: 'outOfService',
      label: `${tr('dutyHandover.outOfService')}：${rule.message || '#' + rule.id}${rule.outOfServiceReason ? ' — ' + rule.outOfServiceReason : ''}`,
      link: '/config/rules?state=outOfService'
    })
  }
  for (const row of pending.value) {
    items.push({
      key: `pending-${row.request.id}`, section: 'pending',
      label: `${tr('dutyHandover.pendingReview')}：${kindLabel(row.request.kind)} · ${row.request.requestedBy} · ${row.sequenceName || row.recipe?.recipeName || row.request.id}`,
      link: '/control?tab=requests'
    })
  }
  for (const run of runningSequences.value) {
    items.push({
      key: `run-${run.id}`, section: 'runs',
      label: `${tr('dutyHandover.runningSequences')}：${run.sequenceName} · ${run.startedBy}`,
      link: '/control?tab=sequences'
    })
  }
  for (const download of runningRecipes.value) {
    items.push({
      key: `recipe-run-${download.id}`, section: 'downloads',
      label: `${tr('dutyHandover.runningRecipes')}：${download.recipeName || download.id}`,
      link: `/recipes?downloadId=${download.id}`
    })
  }
  for (const item of attentionItems.value) {
    const section = item.key.startsWith('lock-') ? 'lockouts'
      : item.key.startsWith('local-') ? 'modes'
        : item.key.startsWith('seq-') ? 'runs'
          : 'downloadsAttention'
    items.push({ key: item.key, section, label: item.label, link: linkString(item.follow.linkPath) })
  }
  for (const order of openWorkOrders.value) {
    items.push({
      key: `workorder-${order.id}`, section: 'workOrders',
      label: `${tr('dutyHandover.workOrders')}：${order.number} · ${order.title}`,
      link: '/assets?tab=workOrders'
    })
  }
  for (const lease of momentaryLeases.value) {
    items.push({
      key: `lease-${lease.id}`, section: 'leases',
      label: `${tr('dutyHandover.unreleasedMomentary')}：${lease.tagName} · #${lease.tagId}`,
      link: `/config/tags?q=${encodeURIComponent(lease.tagName || String(lease.tagId))}`
    })
  }
  for (const client of offlineDesktops.value) {
    items.push({
      key: `desktop-${client.clientId}`, section: 'desktops',
      label: `${tr('dutyHandover.offlineDesktops')}：${client.machineName}`,
      link: '/ops'
    })
  }
  return items
})

function linkString(path: string): string {
  return path
}

const liveMetricList = computed<LiveMetric[]>(() => {
  const metrics: LiveMetric[] = []
  for (const row of unackedByLevel.value) {
    metrics.push({ key: `alarm.${row.level}`, label: row.label, value: row.total })
  }
  metrics.push(
    { key: 'alarm.rtnUnack', label: tr('dutyHandover.rtnUnack'), value: rtnUnackValue.value },
    { key: 'alarm.shelved', label: tr('dutyHandover.shelved'), value: shelvedValue.value },
    { key: 'alarm.suppressed', label: tr('dutyHandover.suppressed'), value: suppressedValue.value },
    { key: 'alarm.outOfService', label: tr('dutyHandover.outOfService'), value: outOfServiceTotal.value },
    { key: 'alarm.longRunning', label: tr('dutyHandover.longRunningAlarms'), value: loadStatuses.longRunning.state === 'ok' ? longRunningAlarms.value.length : null },
    { key: 'alarm.ackedCritical', label: tr('dutyHandover.ackedCritical'), value: isFailed('ackedCritical') ? null : ackedCriticalTotal.value },
    { key: 'attention.count', label: tr('dutyHandover.attention'), value: attentionUnverified.value ? null : attentionItems.value.length },
    { key: 'pending.count', label: tr('dutyHandover.pendingReview'), value: isFailed('pending') ? null : pending.value.length },
    { key: 'runs.count', label: tr('dutyHandover.runningSequences'), value: isFailed('runs') ? null : runningSequences.value.length },
    { key: 'downloads.count', label: tr('dutyHandover.runningRecipes'), value: isFailed('downloads') ? null : runningRecipes.value.length },
    { key: 'workOrders.count', label: tr('dutyHandover.workOrders'), value: loadStatuses.workOrders.state === 'ok' ? openWorkOrders.value.length : null },
    { key: 'leases.count', label: tr('dutyHandover.unreleasedMomentary'), value: isFailed('leases') ? null : momentaryLeases.value.length },
    { key: 'desktops.count', label: tr('dutyHandover.offlineDesktops'), value: isFailed('desktops') ? null : offlineDesktops.value.length },
    { key: 'quality.count', label: tr('dutyHandover.pendingQuality'), value: isFailed('quality') ? null : qualityTotal.value },
    { key: 'capture.count', label: tr('dutyHandover.captureExceptions'), value: isFailed('captureExceptions') ? null : captureTotal.value }
  )
  return metrics
})

function buildCurrentSnapshot(cutoffTs: number): HandoverSnapshot {
  const metrics: SnapshotMetric[] = liveMetricList.value
    .filter((metric): metric is SnapshotMetric => metric.value !== null)
    .map(metric => ({ key: metric.key, label: metric.label, value: metric.value }))
  return buildSnapshot({
    generatedTs: Date.now(),
    cutoffTs,
    shiftName: shiftName.value.trim(),
    areaName: areaName.value.trim(),
    handoverBy: handoverBy.value.trim() || operator.value,
    statuses: { ...loadStatuses },
    labels: loadLabels,
    metrics,
    items: snapshotItems.value,
    followUps: followUps.value.map(item => ({
      id: item.id, sourceType: item.sourceType, sourceId: item.sourceId, title: item.title,
      linkPath: item.linkPath, owner: item.owner, nextCheck: item.nextCheck, reviewDueTs: item.reviewDueTs
    }))
  })
}

const postDiff = computed(() => {
  const snapshot = latestSnapshot.value
  if (!snapshot) return null
  return diffSnapshot(snapshot, {
    items: snapshotItems.value,
    metrics: liveMetricList.value,
    statuses: { ...loadStatuses },
    labels: loadLabels
  })
})

// ---- 草稿 / 提交 / 签收 ----
function areaIdByName(): number | null {
  const match = areas.value.find(area => area.name === areaName.value.trim())
  return match ? match.id : null
}

const canSubmit = computed(() =>
  canOperate.value && !loading.value && !savingDraft.value && !submitting.value &&
  integrityComplete.value && shiftName.value.trim().length > 0 && areaName.value.trim().length > 0
)

async function saveDraft(): Promise<void> {
  if (!canOperate.value || savingDraft.value) return
  savingDraft.value = true
  actionError.value = ''
  actionMessage.value = ''
  try {
    const now = Date.now()
    const snapshot = buildCurrentSnapshot(now)
    const record = await handoverApi.saveDraft({
      id: draftId.value ?? undefined,
      version: draftVersion.value ?? undefined,
      shiftName: shiftName.value.trim(),
      areaId: areaIdByName(),
      areaName: areaName.value.trim(),
      handoverBy: handoverBy.value.trim() || operator.value,
      draftJson: JSON.stringify(snapshot)
    })
    draftId.value = record.id
    draftVersion.value = record.version
    if (handoverState.value) handoverState.value = { ...handoverState.value, draft: record }
    else handoverState.value = { draft: record, latest: null, followUps: followUps.value, serverTs: now }
    writeStored(SHIFT_KEY, shiftName.value.trim())
    writeStored(AREA_KEY, areaName.value.trim())
    actionMessage.value = snapshot.complete
      ? tr('dutyHandover.draftSaved', [record.version])
      : tr('dutyHandover.draftSavedIncomplete', [record.version, snapshot.missing.join('、')])
  } catch (err) {
    actionError.value = errorMessage(err, tr('dutyHandover.draftSaveFailed'))
  } finally {
    savingDraft.value = false
  }
}

async function submitHandover(): Promise<void> {
  if (!canSubmit.value) {
    if (!integrityComplete.value) actionError.value = tr('dutyHandover.cannotSubmitIncomplete')
    else if (!canOperate.value) actionError.value = tr('dutyHandover.readonlyNote')
    else if (!shiftName.value.trim() || !areaName.value.trim()) actionError.value = tr('dutyHandover.shiftAreaRequired')
    return
  }
  const now = Date.now()
  const snapshot = buildCurrentSnapshot(now)
  if (!snapshot.complete) { actionError.value = tr('dutyHandover.cannotSubmitIncomplete'); return }
  try {
    await ElMessageBox.confirm(
      tr('dutyHandover.submitConfirm', [shiftName.value.trim(), areaName.value.trim(), snapshot.items.length]),
      tr('dutyHandover.submit'),
      { type: 'warning', confirmButtonText: tr('dutyHandover.submit'), cancelButtonText: tr('common.cancel') }
    )
  } catch { return }
  submitting.value = true
  actionError.value = ''
  actionMessage.value = ''
  try {
    const draft = await handoverApi.saveDraft({
      id: draftId.value ?? undefined,
      version: draftVersion.value ?? undefined,
      shiftName: shiftName.value.trim(),
      areaId: areaIdByName(),
      areaName: areaName.value.trim(),
      handoverBy: handoverBy.value.trim() || operator.value,
      draftJson: JSON.stringify(snapshot)
    })
    draftId.value = draft.id
    draftVersion.value = draft.version
    if (handoverState.value) handoverState.value = { ...handoverState.value, draft }
    const submitted = await handoverApi.submit(draft.id, {
      version: draft.version,
      shiftName: shiftName.value.trim(),
      areaId: areaIdByName(),
      areaName: areaName.value.trim(),
      handoverBy: handoverBy.value.trim() || operator.value,
      cutoffTs: now,
      snapshotJson: JSON.stringify(snapshot)
    })
    draftId.value = null
    draftVersion.value = null
    if (handoverState.value) handoverState.value = { ...handoverState.value, draft: null, latest: submitted }
    else handoverState.value = { draft: null, latest: submitted, followUps: followUps.value, serverTs: now }
    writeStored(SHIFT_KEY, shiftName.value.trim())
    writeStored(AREA_KEY, areaName.value.trim())
    actionMessage.value = tr('dutyHandover.submittedMessage', [submitted.version])
    ElMessage.success(tr('dutyHandover.submittedMessage', [submitted.version]))
    await Promise.all([loadHandoverState(), loadChecklist(), loadRecords()])
  } catch (err) {
    actionError.value = errorMessage(err, tr('dutyHandover.submitFailed'))
  } finally {
    submitting.value = false
  }
}

async function acceptHandover(): Promise<void> {
  const record = latestRecord.value
  if (!record || record.status !== 'Submitted' || accepting.value) return
  try {
    await ElMessageBox.confirm(
      tr('dutyHandover.acceptConfirm', [record.version, record.shiftName || '--', record.areaName || '--', record.handoverBy || '--']),
      tr('dutyHandover.accept'),
      { type: 'warning', confirmButtonText: tr('dutyHandover.accept'), cancelButtonText: tr('common.cancel') }
    )
  } catch { return }
  accepting.value = true
  actionError.value = ''
  try {
    const accepted = await handoverApi.accept(record.id, record.version)
    if (handoverState.value) handoverState.value = { ...handoverState.value, latest: accepted }
    actionMessage.value = tr('dutyHandover.acceptedMessage', [accepted.version])
    ElMessage.success(tr('dutyHandover.acceptedMessage', [accepted.version]))
    await Promise.all([loadHandoverState(), loadRecords()])
  } catch (err) {
    actionError.value = errorMessage(err, tr('dutyHandover.acceptFailed'))
  } finally {
    accepting.value = false
  }
}

function print(): void {
  if (loading.value) return
  window.print()
}

async function load(): Promise<void> {
  loading.value = true
  error.value = ''
  actionError.value = ''
  nowTs.value = Date.now()
  for (const key of LOAD_KEYS) loadStatuses[key] = { ...loadStatuses[key], state: 'loading', error: undefined }
  try {
    await Promise.all([
      loadAlarmLevels(), loadSummary(), loadLongRunning(), loadAckedCritical(),
      loadShelves(), loadOutOfService(), loadPending(), loadRuns(), loadDownloads(), loadDownloadsAttention(),
      loadLockouts(), loadModes(), loadCaptureExceptions(), loadQuality(), loadWorkOrders(), loadLeases(),
      loadDesktops(), loadExternalWrites(), refreshHealth().catch(() => undefined), loadHandoverState(), loadAreas()
    ])
    await Promise.all([loadChecklist(), loadRecords()])
    generatedAt.value = formatTime(Date.now())
    if (isComplete(loadStatuses)) lastCompleteRefreshTs.value = Date.now()
  } catch (err) {
    error.value = errorMessage(err, tr('dutyHandover.loadFailed'))
  } finally {
    loading.value = false
  }
}

onMounted(() => { void load() })
</script>

<style scoped>
.handover-toolbar { display: flex; flex-wrap: wrap; align-items: flex-start; gap: 8px 12px; margin-bottom: 12px; }
.handover-heading { min-width: 240px; flex: 1 1 260px; }
.handover-title { margin: 0 0 4px; font-size: 20px; }
.hint { margin: 0; color: var(--el-text-color-secondary); max-width: 720px; }
.handover-fields { display: flex; flex-wrap: wrap; gap: 8px; flex: 1 1 360px; }
.handover-meta-input { width: 150px; }
.spacer { flex: 1; }
.handover-actions { display: flex; flex-wrap: wrap; gap: 8px; }
.handover-sheet section { margin: 0 0 20px; }
.handover-sheet h2, .handover-record h2, .handover-changes h2, .handover-followups h2 { margin: 0 0 8px; font-size: 16px; }
.meta, .handover-sheet p, .handover-sheet li { line-height: 1.6; }
.level-list, .handover-sheet ul, .followup-list { margin: 0; padding-left: 1.2em; }
.handover-record, .handover-changes, .handover-followups { margin-bottom: 12px; }
.followups-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.followup-list { list-style: none; padding-left: 0; }
.followup-row { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; padding: 6px 0; border-bottom: 1px solid var(--el-border-color-lighter); }
.followup-actions { display: flex; gap: 4px; flex: none; }
.record-actions { display: flex; align-items: center; gap: 8px; margin: 6px 0; }
.record-items { margin-top: 6px; }
.print-only { display: none; }
.danger { color: var(--el-color-danger); }
.section-errors { margin: 8px 0 0; padding-left: 1.2em; }
@media print {
  :global(.no-print), :global(.el-menu), :global(header), :global(.app-header), :global(.nav) { display: none !important; }
  .handover-page { background: white; color: black; }
  .handover-sheet { box-shadow: none; border: none; padding-top: 48px; }
  .handover-sheet a { color: inherit; text-decoration: none; }
  .print-only { display: block; }
  .print-integrity {
    display: block;
    position: fixed;
    top: 0;
    left: 0;
    right: 0;
    padding: 6px 10px;
    border: 1px solid black;
    font-size: 12px;
    background: white;
  }
  .print-integrity span, .print-integrity strong { display: block; }
  .print-alert { font-weight: bold; }
}
</style>
