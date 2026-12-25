<template>
  <div class="page">
    <el-alert v-if="readError" :title="readError" type="error" :closable="false" show-icon data-test="ops-load-error" />
    <el-alert v-if="statusError && statusError !== readError" :title="statusError" type="error" :closable="false" show-icon data-test="ops-status-error" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="ops-action-error" />
    <div v-if="impactItems.length" class="panel" data-test="ops-impact-summary">
      <div class="toolbar"><h3>{{ $t('opsView.impactSummary') }}</h3></div>
      <div class="toolbar">
        <el-tag v-for="item in impactItems" :key="item.key" :type="item.type" size="small" data-test="ops-impact-item">{{ $t(item.key, [item.count]) }}</el-tag>
      </div>
    </div>
    <div class="panel" data-test="ha-panel">
      <div class="toolbar">
        <h3>{{ $t('opsView.redundancyStatus') }}</h3>
        <el-tag v-if="ha" :class="{ 'tag-quiet': ha.role !== 'Standby' }" :type="roleType" size="small" data-test="ha-role">{{ roleLabel }}</el-tag>
        <span v-if="ha?.enabled" class="tiny muted">{{ $t('opsView.nodeTerm', [ha.nodeId, ha.term]) }}</span>
        <span class="spacer" />
        <el-button @click="refresh()">{{ $t('opsView.refresh') }}</el-button>
        <el-button data-test="ha-integrity-entry" @click="router.push('/ops/takeover-integrity')">{{ $t('haIntegrity.entryAction') }}</el-button>
        <el-button v-if="ha?.enabled && ha.role === 'Primary'" type="warning" :loading="haBusy" data-test="ha-switchover" @click="act('switchover')">{{ $t('opsView.switchStandby') }}</el-button>
        <el-button v-if="ha?.enabled && ha.role === 'Standby'" type="danger" :loading="haBusy" data-test="ha-promote" @click="act('promote')">{{ $t('opsView.takeOverHere') }}</el-button>
      </div>
      <el-alert v-if="ha && !ha.enabled" type="info" :closable="false" show-icon data-test="ha-standalone"
        :title="$t('opsView.standaloneDeploymentRedundancyNotEnabled')" />
      <template v-if="ha?.enabled">
        <el-descriptions :column="3" size="small" border>
          <el-descriptions-item :label="$t('opsView.peer')">{{ ha.peer ? $t('opsView.term2', [ha.peer.nodeId, roleText(ha.peer.role), ha.peer.term]) : $t('opsView.unreachable') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.peerAddress')">{{ ha.peerUrl }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.lastHeartbeat')">{{ ha.peerSeenTs ? formatTime(ha.peerSeenTs) : '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.arbitration')">{{ ha.witness ?? $t('opsView.noneManualSwitchoverOnly') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.lease')">{{ ha.lease ? $t('opsView.termUntil', [ha.lease.holder, ha.lease.term, formatTime(ha.lease.expiresTs), ha.lease.handoverTo ? $t('opsView.handedOver', [ha.lease.handoverTo]) : '']) : '-' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.automaticFailover')">{{ ha.autoFailover ? $t('opsView.on') : $t('opsView.close') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.configReplication')">{{ $t('opsView.appliedTimes', [ha.configSyncTs ? formatTime(ha.configSyncTs) : '-', ha.configApplied]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.historyReplication')">{{ $t('opsView.rowsBehind', [ha.historySyncTs ? formatTime(ha.historySyncTs) : '-', ha.historyRowsBehind]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('haOps.runtimeBehind')">{{ $t('haOps.runtimeBehindValue', [ha.runtimeRowsBehind ?? 0]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('haOps.spoolBehind')">{{ $t('haOps.spoolBehindValue', [ha.peerSpoolApproxCount ?? 0, ha.peerSpoolBytes ?? 0]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('haOps.sessionTrust')">{{ ha.runtimeSessionsTrusted === false ? $t('haOps.sessionPaused') : $t('haOps.sessionTrusted') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.switchCount')">{{ ha.switchovers }}</el-descriptions-item>
        </el-descriptions>
        <div v-if="ha.qualification || ha.control || ha.replication || ha.pending || ha.historyBacklog" class="ha-facets" data-test="ha-facets">
          <div class="ha-facet" data-test="ha-facet-qualification">
            <h4>{{ $t('haOps.facetQualification') }}</h4>
            <el-tag size="small" :type="ha.qualification?.qualified ? 'success' : 'warning'" data-test="ha-qualification-state">{{ ha.qualification?.qualified ? $t('haOps.qualified') : $t('haOps.unqualified') }}</el-tag>
            <p class="tiny muted">{{ ha.qualification?.reason }}</p>
            <p v-if="ha.qualification?.leaseExpiresTs" class="tiny muted">{{ $t('haOps.leaseUntil', [formatTime(ha.qualification.leaseExpiresTs)]) }}</p>
          </div>
          <div class="ha-facet" data-test="ha-facet-control">
            <h4>{{ $t('haOps.facetControl') }}</h4>
            <el-tag size="small" :type="ha.control?.allowed ? 'success' : 'danger'" data-test="ha-control-state">{{ ha.control?.allowed ? $t('haOps.controlAllowed') : $t('haOps.controlBlocked') }}</el-tag>
            <p class="tiny muted">{{ ha.control?.reason }}</p>
          </div>
          <div class="ha-facet" data-test="ha-facet-replication">
            <h4>{{ $t('haOps.facetReplication') }}</h4>
            <p class="tiny">{{ $t('haOps.replicationConfig', [ha.replication?.configSyncTs ? formatTime(ha.replication.configSyncTs) : '-']) }}</p>
            <p class="tiny">{{ $t('haOps.replicationHistory', [ha.replication?.historyRowsBehind ?? 0, ha.replication?.historySyncTs ? formatTime(ha.replication.historySyncTs) : '-']) }}</p>
            <p class="tiny">{{ $t('haOps.replicationRuntime', [ha.replication?.runtimeRowsBehind ?? 0, ha.replication?.runtimeSyncTs ? formatTime(ha.replication.runtimeSyncTs) : '-']) }}</p>
            <p class="tiny muted">{{ $t('haOps.replicationSpool', [ha.replication?.peerSpoolApproxCount ?? 0, ha.replication?.peerSpoolBytes ?? 0]) }}</p>
          </div>
          <div class="ha-facet" data-test="ha-facet-pending">
            <h4>{{ $t('haOps.facetPending') }}</h4>
            <p class="tiny">{{ $t('haOps.pendingSummary', [ha.pending?.unknownCommands ?? 0, ha.pending?.verifiedCommands ?? 0]) }}</p>
            <p class="tiny muted">{{ $t('haOps.pendingOther', [ha.pending?.interruptedSequences ?? 0, ha.pending?.interruptedRecipes ?? 0, ha.pending?.interruptedBatches ?? 0, ha.pending?.unreleasedMomentary ?? 0]) }}</p>
          </div>
          <div class="ha-facet" data-test="ha-facet-history">
            <h4>{{ $t('haOps.facetHistory') }}</h4>
            <p class="tiny">{{ $t('haOps.historySpoolSummary', [ha.historyBacklog?.spoolApproxCount ?? 0, ha.historyBacklog?.spoolBytes ?? 0, ha.historyBacklog?.spoolSegments ?? 0]) }}</p>
            <p class="tiny muted">{{ $t('haOps.historyLossSummary', [ha.historyBacklog?.lossWindows ?? 0]) }}</p>
          </div>
        </div>
        <el-alert type="info" :closable="false" show-icon data-test="ha-peer-transport"
          :title="$t('opsView.peerTransportHint')" style="margin-top: 8px" />
        <el-alert v-if="ha.witnessError" type="error" :closable="false" :title="$t('opsView.arbitrationUnavailable', [ha.witnessError])" style="margin-top: 8px" />
        <el-alert v-if="ha.replicationError" type="warning" :closable="false" :title="$t('opsView.copyFailed', [ha.replicationError])" style="margin-top: 8px" />
        <el-alert v-if="ha.runtimeSessionsTrusted === false" type="error" :closable="false" show-icon data-test="ha-sessions-untrusted" :title="$t('haOps.sessionPausedHint')" style="margin-top: 8px">
          <el-button type="danger" size="small" :loading="haBusy" data-test="ha-trust-sessions" @click="trustSessions">{{ $t('haOps.sessionTrustAction') }}</el-button>
        </el-alert>
        <div v-if="ha.takeovers?.length" style="margin-top: 8px" data-test="ha-takeovers">
          <div class="toolbar"><strong class="tiny">{{ $t('haOps.takeoverRecords') }}</strong></div>
          <el-table :data="ha.takeovers.slice().reverse()" size="small" max-height="200">
            <el-table-column :label="$t('opsView.time')" width="165" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
            <el-table-column :label="$t('haOps.takeoverReason')" min-width="200" show-overflow-tooltip><template #default="{ row }">{{ takeoverKindLabel(row.reasonKind) }} · {{ row.reason }}</template></el-table-column>
            <el-table-column :label="$t('haOps.lastSyncPosition')" min-width="220" show-overflow-tooltip><template #default="{ row }">{{ lastSyncText(row) }}</template></el-table-column>
            <el-table-column :label="$t('haOps.firstWrite')" min-width="150" show-overflow-tooltip><template #default="{ row }">{{ row.firstWriteTs ? formatTime(row.firstWriteTs) : $t('haOps.awaitingFirstWrite') }}</template></el-table-column>
            <el-table-column :label="$t('haOps.missingWindow')" min-width="210" show-overflow-tooltip><template #default="{ row }">{{ gapWindowText(row) }}</template></el-table-column>
            <el-table-column :label="$t('haOps.recoveryTime')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.recoveryMs != null ? $t('haOps.ms', [row.recoveryMs]) : '—' }}</template></el-table-column>
          </el-table>
        </div>
        <el-alert v-if="preflightError" :title="preflightError" type="error" :closable="false" show-icon style="margin-top: 8px" data-test="ha-preflight-error" />
        <div v-if="preflight && preflight.enabled" style="margin-top: 8px" data-test="ha-preflight">
          <div class="toolbar">
            <strong class="tiny">{{ $t('haOps.preflightTitle') }}</strong>
            <el-tag size="small" :type="preflight.ready ? 'success' : 'danger'" data-test="ha-preflight-ready">{{ preflight.ready ? $t('haOps.preflightReady') : $t('haOps.preflightBlocked') }}</el-tag>
            <span class="tiny muted">{{ $t('haOps.preflightChecked', [formatTime(preflight.checkedTs)]) }}</span>
          </div>
          <div v-for="check in preflight.checks" :key="check.code" class="tiny" style="margin-top: 4px" data-test="ha-preflight-check">
            <el-tag size="small" :type="check.ok ? 'success' : check.blocking ? 'danger' : 'warning'">{{ check.ok ? $t('haOps.preflightPass') : check.blocking ? $t('haOps.preflightFail') : $t('haOps.preflightWarn') }}</el-tag>
            <span style="margin-left: 6px">{{ check.message }}</span>
          </div>
        </div>
        <el-table :data="ha.events" size="small" style="margin-top: 8px" max-height="240" :empty-text="readError || $t('opsView.noEvents')" data-test="ha-events">
          <el-table-column :label="$t('opsView.time')" width="170" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
          <el-table-column :label="$t('opsView.type')" width="100" show-overflow-tooltip><template #default="{ row }">{{ eventKind(row.kind) }}</template></el-table-column>
          <el-table-column prop="message" :label="$t('opsView.content')" min-width="300" show-overflow-tooltip />
          <el-table-column prop="term" :label="$t('opsView.term')" width="70" show-overflow-tooltip />
          <el-table-column :label="$t('opsView.operator')" width="120" show-overflow-tooltip><template #default="{ row }">{{ row.actor ?? $t('opsView.actorSystem') }}</template></el-table-column>
        </el-table>
      </template>
    </div>

    <div class="panel" data-test="ops-health-panel">
      <div class="toolbar"><h3>{{ $t('opsView.healthWarnings') }}</h3></div>
      <el-alert v-if="healthError" type="error" :closable="false" show-icon :title="healthError" data-test="ops-health-error" />
      <p v-else-if="!healthWarnings.length" class="tiny muted" data-test="ops-health-empty">{{ $t('opsView.noHealthWarnings') }}</p>
      <el-alert v-for="warning in shownHealthWarnings" :key="warning.code" type="warning" :closable="false" show-icon
        :title="warning.message" data-test="ops-health-warning" style="margin-top: 8px">
        <span class="tiny muted">{{ warning.code }}</span>
      </el-alert>
      <p v-if="hiddenHealthWarningCount" class="tiny muted" data-test="ops-health-more">{{ $t('opsView.moreHealthWarnings', [hiddenHealthWarningCount]) }}</p>
    </div>

    <div id="maintenance-center" class="panel" data-test="maintenance-center-panel">
      <div class="toolbar">
        <h3>{{ $t('opsView.maintenanceCenter.title') }}</h3>
        <el-tag v-if="maintenance" size="small" :type="maintenanceTagType" data-test="mc-status">{{ maintenanceStatusText }}</el-tag>
        <span v-if="maintenance" class="tiny muted">{{ $t('opsView.maintenanceCenter.lastSampled', [formatTime(Date.parse(maintenance.forecast.checkedAt))]) }}</span>
        <span class="spacer" />
        <el-button :loading="mcBusy" data-test="mc-refresh" @click="refreshMaintenance()">{{ $t('opsView.refresh') }}</el-button>
        <el-button :loading="mcIntegrityBusy" :disabled="mcBusy || mcIntegrityBusy" data-test="mc-integrity" @click="runIntegrityCheck()">{{ $t('opsView.maintenanceCenter.integrityCheck') }}</el-button>
        <el-button :loading="mcPreviewBusy" :disabled="mcBusy || mcPreviewBusy" data-test="mc-preview-retention" @click="previewRetention()">{{ $t('opsView.maintenanceCenter.previewRetention') }}</el-button>
        <el-button type="primary" :loading="mcRunBusy" :disabled="mcBusy || mcRunBusy" data-test="mc-run" @click="runFullMaintenance()">{{ $t('opsView.maintenanceCenter.runMaintenance') }}</el-button>
      </div>
      <el-alert v-if="mcError" type="error" :closable="false" show-icon :title="mcError" data-test="mc-error" style="margin-bottom: 8px" />
      <div v-if="historyBackend" class="history-backend-status" data-test="history-backend-status" style="margin-bottom: 12px">
        <div class="toolbar" style="align-items: center; gap: 8px; margin-bottom: 6px">
          <strong class="tiny">{{ $t('opsView.historyBackend.title') }}</strong>
          <el-tag size="small" :type="historyBackend.experimental ? 'warning' : 'success'" data-test="history-backend-level">{{ historyBackend.displayName }}</el-tag>
          <el-tag v-if="historyBackend.experimental" size="small" type="warning" effect="dark" data-test="history-backend-experimental">{{ $t('opsView.historyBackend.experimentalTag') }}</el-tag>
          <span class="tiny muted" data-test="history-backend-summary">{{ $t('opsView.historyBackend.summary', [historyBackend.partitionCount, historyBackend.archiveCount]) }}</span>
          <span class="spacer" />
          <template v-if="historyBackend.providerId === 'postgresql'">
            <el-button size="small" :loading="pgBackupBusy" :disabled="pgBackupBusy || pgDrillBusy" data-test="pg-history-backup" @click="createPgHistoryBackup()">{{ $t('opsView.historyBackend.createBackup') }}</el-button>
            <el-button v-if="historyBackend.backup?.lastBackupFileName" size="small" :loading="pgDrillBusy" :disabled="pgBackupBusy || pgDrillBusy" data-test="pg-history-drill" @click="drillPgHistoryBackup()">{{ $t('opsView.historyBackend.restoreDrill') }}</el-button>
          </template>
        </div>
        <el-alert v-if="historyBackend.experimental" type="warning" :closable="false" show-icon :title="historyBackend.notice" data-test="history-backend-notice" style="margin-bottom: 8px" />
        <div style="display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 8px">
          <el-tag v-for="item in historyBackend.capabilityItems" :key="item.key" size="small"
                  :type="item.supported ? (item.experimental ? 'warning' : 'success') : 'info'"
                  :title="item.detail" :data-test="`history-cap-${item.key}`">
            {{ item.name }} · {{ item.supported ? (item.experimental ? $t('opsView.historyBackend.experimentalTag') : $t('opsView.historyBackend.supported')) : $t('opsView.historyBackend.unsupported') }}
          </el-tag>
        </div>
        <el-descriptions v-if="historyBackend.backup" :column="2" size="small" border data-test="history-backend-backup">
          <el-descriptions-item :label="$t('opsView.historyBackend.lastBackup')">{{ historyBackend.backup.lastSuccessfulBackupAt ? formatTime(Date.parse(historyBackend.backup.lastSuccessfulBackupAt)) : $t('opsView.historyBackend.neverBackedUp') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.historyBackend.backupAge')">{{ historyBackend.backup.lastBackupAgeHours != null ? $t('opsView.historyBackend.hours', [historyBackend.backup.lastBackupAgeHours]) : '—' }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.historyBackend.replication')">{{ historyBackend.replication.role }} · {{ historyBackend.replication.connectedStandbys }}</el-descriptions-item>
          <el-descriptions-item :label="$t('opsView.historyBackend.drill')">{{ historyBackend.backup.lastRestoreDrillAt ? formatTime(Date.parse(historyBackend.backup.lastRestoreDrillAt)) + ' ' + (historyBackend.backup.lastRestoreDrillOk ? '✓' : '✗') : '—' }}</el-descriptions-item>
        </el-descriptions>
        <el-alert v-for="w in historyBackend.warnings" :key="w" type="warning" :closable="false" show-icon :title="w" data-test="history-backend-warning" style="margin-top: 6px" />
      </div>
      <el-alert v-if="historyBackendError" type="warning" :closable="false" show-icon :title="historyBackendError" data-test="history-backend-error" style="margin-bottom: 8px" />
      <template v-if="maintenance">
        <el-alert v-for="alert in maintenance.alerts" :key="alert.code" :type="alert.severity === 'critical' ? 'error' : 'warning'" :closable="false" show-icon :title="alert.message" data-test="mc-alert" style="margin-bottom: 8px" />
        <el-table :data="maintenanceMetricRows" size="small" border data-test="mc-metrics">
          <el-table-column prop="label" :label="$t('opsView.maintenanceCenter.metric')" width="180" />
          <el-table-column :label="$t('opsView.maintenanceCenter.value')" min-width="320">
            <template #default="{ row }">
              <span>{{ row.value }}</span>
              <el-tag v-if="row.tag" size="small" :type="row.tagType" style="margin-left: 8px">{{ row.tag }}</el-tag>
            </template>
          </el-table-column>
        </el-table>
        <div class="mc-precheck" data-test="mc-precheck">
          <strong class="tiny">{{ $t('opsView.maintenanceCenter.precheckTitle') }}</strong>
          <el-tag v-for="item in maintenance.precheck.items" :key="item.code" size="small" :type="severityTagType(item.severity)" :title="item.code">{{ item.message }}</el-tag>
        </div>
        <div class="toolbar" style="margin-top: 12px"><strong class="tiny">{{ $t('opsView.maintenanceCenter.recentOperations') }}</strong></div>
        <el-table :data="maintenance.recentOperations" size="small" :empty-text="$t('opsView.maintenanceCenter.noOperations')" data-test="mc-operations">
          <el-table-column :label="$t('opsView.time')" width="170"><template #default="{ row }">{{ formatTime(Date.parse(row.finishedAt)) }}</template></el-table-column>
          <el-table-column :label="$t('opsView.type')" width="120"><template #default="{ row }">{{ operationKindText(row.kind) }}</template></el-table-column>
          <el-table-column :label="$t('opsView.maintenanceCenter.result')" min-width="260">
            <template #default="{ row }">
              <el-tag size="small" :type="row.ok ? 'success' : 'danger'">{{ row.ok ? $t('opsView.maintenanceCenter.operationDone') : $t('opsView.maintenanceCenter.operationFailed') }}</el-tag>
              <span class="tiny" style="margin-left: 6px">{{ row.summary }}</span>
            </template>
          </el-table-column>
          <el-table-column :label="$t('opsView.maintenanceCenter.recoveryPath')" min-width="280">
            <template #default="{ row }">
              <ol v-if="!row.ok && row.recoveryPath.length" class="mc-recovery"><li v-for="(step, i) in row.recoveryPath" :key="i">{{ step }}</li></ol>
              <span v-else class="muted">—</span>
            </template>
          </el-table-column>
        </el-table>
        <div class="toolbar" style="margin-top: 12px"><strong class="tiny">{{ $t('opsView.maintenanceCenter.openExceptions') }}</strong></div>
        <p v-if="!maintenance.openExceptions.length" class="tiny muted" data-test="mc-no-exceptions">{{ $t('opsView.maintenanceCenter.noExceptions') }}</p>
        <el-table v-else :data="maintenance.openExceptions" size="small" data-test="mc-exceptions">
          <el-table-column :label="$t('opsView.time')" width="170"><template #default="{ row }">{{ formatTime(Date.parse(row.ts)) }}</template></el-table-column>
          <el-table-column :label="$t('opsView.maintenanceCenter.exceptionStage')" width="190"><template #default="{ row }">{{ row.operation }} / {{ row.stage }}</template></el-table-column>
          <el-table-column :label="$t('opsView.maintenanceCenter.error')" min-width="200"><template #default="{ row }"><span class="tiny">{{ row.message }}</span></template></el-table-column>
          <el-table-column :label="$t('opsView.maintenanceCenter.recoveryPath')" min-width="300">
            <template #default="{ row }"><ol class="mc-recovery"><li v-for="(step, i) in row.recoveryPath" :key="i">{{ step }}</li></ol></template>
          </el-table-column>
          <el-table-column :label="$t('opsView.actions')" width="100">
            <template #default="{ row }">
              <el-button size="small" :loading="mcAcking === row.id" data-test="mc-ack" @click="ackException(row.id)">{{ $t('opsView.maintenanceCenter.ack') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </template>
    </div>

    <el-dialog v-model="mcPreviewVisible" :title="$t('opsView.maintenanceCenter.previewTitle')" width="680px" data-test="mc-preview-dialog">
      <template v-if="mcPreview">
        <p class="tiny muted">{{ $t('opsView.maintenanceCenter.previewHint') }}</p>
        <el-table :data="previewRows" size="small" border>
          <el-table-column prop="label" :label="$t('opsView.maintenanceCenter.metric')" width="220" />
          <el-table-column prop="value" :label="$t('opsView.maintenanceCenter.value')" />
        </el-table>
        <el-alert v-if="!mcPreview.scanComplete" type="warning" :closable="false" show-icon :title="$t('opsView.maintenanceCenter.scanIncomplete')" style="margin-top: 8px" />
        <p v-if="mcPreview.rawFiles.length" class="tiny muted" style="margin-top: 8px">{{ $t('opsView.maintenanceCenter.rawFilesToDelete') }}：{{ mcPreview.rawFiles.join('、') }}</p>
        <p v-if="mcPreview.rawFilesToArchive?.length" class="tiny muted">{{ $t('opsView.maintenanceCenter.rawFilesToArchive') }}：{{ mcPreview.rawFilesToArchive.join('、') }}</p>
        <p v-if="mcPreview.rawDeferredFiles.length" class="tiny muted">{{ $t('opsView.maintenanceCenter.rawDeferredFiles') }}：{{ mcPreview.rawDeferredFiles.join('、') }}</p>
      </template>
      <template #footer>
        <el-button @click="mcPreviewVisible = false">{{ $t('opsView.close') }}</el-button>
        <el-button type="danger" :loading="mcCleanupBusy" :disabled="!mcPreview" data-test="mc-cleanup-confirm" @click="confirmCleanup()">{{ $t('opsView.maintenanceCenter.cleanupAction') }}</el-button>
      </template>
    </el-dialog>

    <div class="panel" data-test="desktop-clients-panel">
      <div class="toolbar">
        <h3>{{ $t('opsView.desktopClients.title') }}</h3>
        <el-tag v-if="desktop" size="small" :type="desktop.haRole === 'Standby' ? 'warning' : undefined">{{ desktop.node }} · {{ desktop.haRole }}</el-tag>
        <span v-if="desktop" class="tiny muted">{{ $t('opsView.desktopClients.onlineSummary', [desktop.online, desktop.total]) }}</span>
        <span v-if="desktop" class="tiny muted" data-test="desktop-clients-policy">{{ policyText }}</span>
        <el-tag v-if="desktop && desktop.blocked > 0" size="small" type="danger" data-test="desktop-clients-blocked">{{ $t('opsView.desktopClients.blockedSummary', [desktop.blocked]) }}</el-tag>
        <el-tag v-if="desktop && desktop.outdated > 0" size="small" type="warning" data-test="desktop-clients-outdated">{{ $t('opsView.desktopClients.outdatedSummary', [desktop.outdated]) }}</el-tag>
        <span class="spacer" />
        <el-button :loading="desktopBusy" data-test="desktop-clients-refresh" @click="refreshDesktop()">{{ $t('opsView.desktopClients.refresh') }}</el-button>
      </div>
      <el-alert v-if="desktopError" :title="desktopError" type="error" :closable="false" show-icon data-test="desktop-clients-error" />
      <el-alert v-else-if="desktop?.haRole === 'Standby'" :title="$t('opsView.desktopClients.standbyNote')" type="info" :closable="false" show-icon data-test="desktop-clients-standby" />
      <el-alert v-else-if="desktop && desktop.total > 0 && desktop.online === 0" :title="$t('opsView.desktopClients.allOffline')" type="warning" :closable="false" show-icon data-test="desktop-clients-all-offline" />
      <el-table :data="desktopRows" size="small" :empty-text="desktopError ? $t('opsView.desktopClients.loadFailed') : $t('opsView.desktopClients.empty')" data-test="desktop-clients-table">
        <el-table-column prop="machineName" :label="$t('opsView.desktopClients.machine')" min-width="130" show-overflow-tooltip />
        <el-table-column prop="windowsUser" :label="$t('opsView.desktopClients.windowsUser')" width="120" show-overflow-tooltip />
        <el-table-column :label="$t('opsView.desktopClients.account')" width="120" show-overflow-tooltip><template #default="{ row }">{{ row.userName ?? '—' }}</template></el-table-column>
        <el-table-column :label="$t('opsView.desktopClients.target')" min-width="170" show-overflow-tooltip><template #default="{ row }">{{ targetText(row) }}</template></el-table-column>
        <el-table-column prop="appVersion" :label="$t('opsView.desktopClients.version')" width="100" show-overflow-tooltip />
        <el-table-column prop="webView2Version" :label="$t('opsView.desktopClients.webview')" width="130" show-overflow-tooltip />
        <el-table-column :label="$t('opsView.desktopClients.source')" width="100"><template #default="{ row }">{{ sourceText(row.configScope) }}</template></el-table-column>
        <el-table-column :label="$t('opsView.desktopClients.status')" width="150">
          <template #default="{ row }">
            <el-tag size="small" :type="row.online ? 'success' : 'info'">{{ row.online ? $t('opsView.desktopClients.online') : $t('opsView.desktopClients.offline') }}</el-tag>
            <el-tag v-if="row.conflict" size="small" type="warning" style="margin-left: 4px">{{ $t('opsView.desktopClients.conflict') }}</el-tag>
            <el-tag v-if="row.blockedReason" size="small" type="danger" style="margin-left: 4px">{{ $t('opsView.desktopClients.blocked') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('opsView.desktopClients.lastSeen')" width="170" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.lastSeenTs) }}</template></el-table-column>
      </el-table>
      <!-- 服务端最多返回 500 条；一次渲染全部行会让 15 秒轮询明显卡顿，分页后每页只挂 20 行。 -->
      <el-pagination
        v-if="desktopPageCount > 1"
        :current-page="Math.min(desktopPage, desktopPageCount)"
        :page-size="DESKTOP_PAGE_SIZE"
        :total="desktop?.clients.length ?? 0"
        :pager-count="5"
        layout="total, prev, pager, next"
        data-test="desktop-clients-pagination"
        @update:current-page="desktopPage = $event"
      />
      <p v-if="desktop?.truncated" class="tiny muted" data-test="desktop-clients-truncated">
        {{ $t('opsView.desktopClients.truncatedHint', [desktop.clients.length, desktop.total]) }}
      </p>
    </div>

    <div id="backup" class="panel" data-test="backup-panel">
      <el-alert type="info" show-icon :closable="false" :title="$t('opsView.fullBackupHint')" data-test="backup-kind-hint" style="margin-bottom: 8px" />
      <el-alert v-if="backupSecurityError" type="error" show-icon :closable="false" :title="backupSecurityError" data-test="backup-security-error" style="margin-bottom: 8px" />
      <el-alert v-else-if="backupSecurity?.plaintextRisk" type="warning" show-icon :closable="false" :title="$t('opsView.plaintextRisk')" data-test="backup-plaintext-risk" style="margin-bottom: 8px" />
      <div class="toolbar">
        <h3>{{ $t('opsView.backupRestoreDrill') }}</h3>
        <span class="hint">{{ $t('opsView.offSiteTarget', [targets.length ? targets.map(t => $t('opsView.retain', [t.name, targetKind(t.kind), t.keepLatest])).join('、') : $t('opsView.notConfigured')]) }}</span>
        <span class="spacer" />
        <el-button :loading="diagnosticsBusy" data-test="diagnostics-download" @click="downloadDiagnostics()">{{ $t('opsView.downloadDiagnostics') }}</el-button>
        <el-button type="primary" :loading="running" data-test="backup-run" @click="runBackup()">{{ $t('opsView.backUpDrillNow') }}</el-button>
      </div>
      <el-table :data="runs" size="small" :empty-text="readError && !runs.length ? readError : $t('opsView.noBackupRecords')" data-test="backup-runs">
        <el-table-column :label="$t('opsView.time')" width="170" show-overflow-tooltip><template #default="{ row }">{{ formatTime(Date.parse(row.finishedAt)) }}</template></el-table-column>
        <el-table-column prop="trigger" :label="$t('opsView.trigger')" width="70" show-overflow-tooltip />
        <el-table-column :label="$t('opsView.backupPackage')" min-width="240" show-overflow-tooltip><template #default="{ row }">{{ row.fileName ?? '—' }} <span class="tiny muted">{{ row.bytes ? formatBytes(row.bytes) : '' }}</span></template></el-table-column>
        <el-table-column :label="$t('opsView.restoreDrill')" width="130" show-overflow-tooltip><template #default="{ row }">
          <el-tag v-if="row.drill" size="small" :type="row.drill.ok ? 'success' : 'danger'">{{ row.drill.ok ? $t('opsView.passedMs', [row.drill.durationMs]) : $t('opsView.failed') }}</el-tag><span v-else>{{ $t('opsView.notDrilled') }}</span>
        </template></el-table-column>
        <el-table-column :label="$t('opsView.offSite')" min-width="200" show-overflow-tooltip><template #default="{ row }">
          <span v-if="!row.targets.length" class="muted">—</span>
          <el-tag v-for="t in row.targets" :key="t.target" size="small" :type="t.ok ? 'success' : 'danger'" style="margin-right: 4px" :title="t.error ?? ''">{{ t.target }}</el-tag>
        </template></el-table-column>
        <el-table-column :label="$t('opsView.description')" min-width="220" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ problems(row) }}</span></template></el-table-column>
      </el-table>
      <div class="toolbar" style="margin-top: 8px"><strong class="tiny">{{ $t('opsView.localBackupPackages') }}</strong></div>
      <el-table :data="backups" size="small" max-height="320" :empty-text="readError && !backups.length ? readError : $t('opsView.noBackupPackages')" data-test="backup-list">
        <el-table-column prop="fileName" :label="$t('opsView.file')" min-width="240" show-overflow-tooltip />
        <el-table-column :label="$t('opsView.createdAt')" width="170" show-overflow-tooltip>
          <template #default="{ row }">{{ row.createdAt ? formatTime(Date.parse(row.createdAt)) : '—' }}</template>
        </el-table-column>
        <el-table-column :label="$t('opsView.size')" width="110" show-overflow-tooltip><template #default="{ row }">{{ formatBytes(row.bytes) }}</template></el-table-column>
        <el-table-column :label="$t('opsView.encryption')" width="90">
          <template #default="{ row }">
            <el-tag size="small" :type="row.encrypted ? 'success' : 'warning'" :data-test="row.encrypted ? 'backup-encrypted' : 'backup-plaintext'">
              {{ row.encrypted ? $t('opsView.encrypted') : $t('opsView.plaintext') }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('opsView.actions')" width="260" show-overflow-tooltip>
          <template #default="{ row }">
            <el-button size="small" :loading="drilling === row.fileName" :disabled="!!drilling && drilling !== row.fileName" data-test="backup-drill" @click="drill(row.fileName)">{{ $t('opsView.restoreDrill') }}</el-button>
            <el-button size="small" :loading="verifying === row.fileName" :disabled="!!verifying && verifying !== row.fileName" data-test="backup-verify" @click="verify(row.fileName)">{{ $t('opsView.verify') }}</el-button>
            <el-button size="small" :loading="downloading === row.fileName" :disabled="!!downloading && downloading !== row.fileName" data-test="backup-download" @click="downloadBackup(row.fileName)">{{ $t('opsView.download') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
      <p class="tiny muted">{{ $t('opsView.monitoringPrometheusScrape') }} <code>/metrics</code>{{ $t('opsView.config') }} <code>Scada:MetricsToken</code> {{ $t('opsView.withBearerTokenMetricsDescribed') }}</p>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { opsApi } from '../api/ops'
import { healthApi } from '../api'
import type { Health } from '../types'
import type { BackupRun, BackupSecurity, BackupSummary, DesktopClient, DesktopClientList, HaPreflightReport, HaStatus, HaTakeoverRecord, HistoryBackendStatusView, HistoryRetentionPreview, MaintenanceCenterOverview } from '../api/ops'
import { errorMessage } from '../api/http'
import { downloadBlob, formatBytes, formatTime } from '../utils'
import { usePolling } from '../composables/usePolling'
import { useAuthStore } from '../stores/auth'
import { tr } from '../i18n'

const auth = useAuthStore()
const router = useRouter()

const ha = ref<HaStatus | null>(null)
const preflight = ref<HaPreflightReport | null>(null)
const preflightError = ref('')
const desktop = ref<DesktopClientList | null>(null)
const desktopBusy = ref(false)
const desktopError = ref('')
const DESKTOP_PAGE_SIZE = 20
const desktopPage = ref(1)
const desktopPageCount = computed(() => Math.max(1, Math.ceil((desktop.value?.clients.length ?? 0) / DESKTOP_PAGE_SIZE)))
const desktopRows = computed(() => {
  const rows = desktop.value?.clients ?? []
  const page = Math.min(desktopPage.value, desktopPageCount.value)
  const start = (page - 1) * DESKTOP_PAGE_SIZE
  return rows.slice(start, start + DESKTOP_PAGE_SIZE)
})
const policyText = computed(() => {
  const policy = desktop.value?.policy
  if (!policy || (!policy.minimumVersion && !policy.latestVersion)) return tr('opsView.desktopClients.policyNone')
  return tr('opsView.desktopClients.policySummary', [policy.minimumVersion ?? '—', policy.latestVersion ?? '—'])
})
const runs = ref<BackupRun[]>([])
const backups = ref<BackupSummary[]>([])
const targets = ref<{ name: string; kind: string; keepLatest: number }[]>([])
const backupSecurity = ref<BackupSecurity | null>(null)
const backupSecurityError = ref('')
const healthError = ref('')
const healthWarnings = ref<NonNullable<Health['warnings']>>([])
// 画面运行错误可能一次报十几二十条：运维页只铺前 8 条，其余给数量，避免整页被告警淹没。
const shownHealthWarnings = computed(() => healthWarnings.value.slice(0, 8))
const hiddenHealthWarningCount = computed(() => Math.max(0, healthWarnings.value.length - shownHealthWarnings.value.length))

// 数据库容量预测与维护中心
const maintenance = ref<MaintenanceCenterOverview | null>(null)
const mcError = ref('')
const mcBusy = ref(false)
const historyBackend = ref<HistoryBackendStatusView | null>(null)
const historyBackendError = ref('')
const pgBackupBusy = ref(false)
const pgDrillBusy = ref(false)
const mcIntegrityBusy = ref(false)
const mcPreviewBusy = ref(false)
const mcCleanupBusy = ref(false)
const mcRunBusy = ref(false)
const mcAcking = ref('')
const mcPreviewVisible = ref(false)
const mcPreview = ref<HistoryRetentionPreview | null>(null)
type McTagType = 'success' | 'warning' | 'danger' | 'info'
interface McMetricRow { key: string; label: string; value: string; tag?: string; tagType?: McTagType }
function severityTagType(severity: string): McTagType {
  if (severity === 'critical') return 'danger'
  if (severity === 'warning') return 'warning'
  if (severity === 'ok') return 'success'
  return 'info'
}
const maintenanceTagType = computed<McTagType>(() => {
  const current = maintenance.value
  if (!current) return 'info'
  if (current.forecast.severity === 'critical' || current.alerts.some(a => a.severity === 'critical')) return 'danger'
  if (current.forecast.severity === 'warning' || current.alerts.length > 0) return 'warning'
  if (current.forecast.severity === 'ok') return 'success'
  return 'info'
})
const maintenanceStatusText = computed(() => {
  const severity = maintenance.value?.forecast.severity
  if (severity === 'critical') return tr('opsView.maintenanceCenter.statusCritical')
  if (severity === 'warning') return tr('opsView.maintenanceCenter.statusWarning')
  if (severity === 'ok') return tr('opsView.maintenanceCenter.statusOk')
  return tr('opsView.maintenanceCenter.statusUnknown')
})
function ageText(seconds: number | null): string {
  if (seconds === null) return tr('opsView.maintenanceCenter.never')
  if (seconds < 60) return tr('opsView.maintenanceCenter.ageJustNow')
  if (seconds < 3600) return tr('opsView.maintenanceCenter.ageMinutes', [Math.floor(seconds / 60)])
  if (seconds < 86400) return tr('opsView.maintenanceCenter.ageHours', [Math.floor(seconds / 3600)])
  return tr('opsView.maintenanceCenter.ageDays', [Math.floor(seconds / 86400)])
}
function forecastMethodText(method: string): string {
  if (method === '7d-regression') return tr('opsView.maintenanceCenter.methodSevenDay')
  if (method === '24h-delta') return tr('opsView.maintenanceCenter.methodDayDelta')
  if (method === 'warmup') return tr('opsView.maintenanceCenter.methodWarmup')
  return tr('opsView.maintenanceCenter.methodInsufficient')
}
function operationKindText(kind: string): string {
  if (kind === 'integrity-check') return tr('opsView.maintenanceCenter.opKindIntegrity')
  if (kind === 'retention-cleanup') return tr('opsView.maintenanceCenter.opKindRetention')
  if (kind === 'full-maintenance') return tr('opsView.maintenanceCenter.opKindFull')
  return kind
}
const maintenanceMetricRows = computed<McMetricRow[]>(() => {
  const m = maintenance.value
  if (!m) return []
  const c = m.capacity
  const f = m.forecast
  const b = m.lastBackup
  const integrity = m.lastIntegrityCheck
  const rows: McMetricRow[] = []
  rows.push({ key: 'historyDb', label: tr('opsView.maintenanceCenter.historyDatabase'), value: formatBytes(c.historyDbBytes) })
  rows.push({
    key: 'dailyGrowth',
    label: tr('opsView.maintenanceCenter.dailyGrowth'),
    value: f.dailyGrowthBytes === null ? '—' : `${formatBytes(f.dailyGrowthBytes)}${tr('opsView.maintenanceCenter.perDay')}`,
    tag: forecastMethodText(f.method),
    tagType: f.reliable ? 'success' : 'info'
  })
  rows.push({
    key: 'weeklyGrowth',
    label: tr('opsView.maintenanceCenter.weeklyGrowth'),
    value: f.weeklyGrowthBytes === null ? '—' : `${formatBytes(f.weeklyGrowthBytes)}${tr('opsView.maintenanceCenter.perWeek')}`
  })
  rows.push({
    key: 'diskFree',
    label: tr('opsView.maintenanceCenter.remainingDisk'),
    value: `${formatBytes(c.diskFreeBytes)} / ${formatBytes(c.diskTotalBytes)}`,
    ...(c.scanComplete ? {} : { tag: tr('opsView.maintenanceCenter.scanIncomplete'), tagType: 'warning' as McTagType })
  })
  rows.push({
    key: 'daysRemaining',
    label: tr('opsView.maintenanceCenter.remainingDays'),
    value: f.daysRemaining === null ? tr('opsView.maintenanceCenter.warmingUp') : tr('opsView.maintenanceCenter.daysValue', [f.daysRemaining.toFixed(1)]),
    tag: f.severity === 'critical' ? tr('opsView.maintenanceCenter.severityCritical') : f.severity === 'warning' ? tr('opsView.maintenanceCenter.severityWarning') : f.severity === 'ok' ? tr('opsView.maintenanceCenter.severityOk') : tr('opsView.maintenanceCenter.severityUnknown'),
    tagType: severityTagType(f.severity)
  })
  rows.push({
    key: 'lastBackup',
    label: tr('opsView.maintenanceCenter.lastBackup'),
    value: b.at ? `${ageText(b.ageSeconds)}${b.fileName ? ` · ${b.fileName}` : ''}` : tr('opsView.maintenanceCenter.never'),
    tag: b.ok === null ? undefined : b.ok ? tr('opsView.maintenanceCenter.backupSucceeded') : tr('opsView.maintenanceCenter.backupFailed'),
    tagType: b.ok === false ? 'danger' : 'success'
  })
  rows.push({
    key: 'lastIntegrity',
    label: tr('opsView.maintenanceCenter.lastIntegrityCheck'),
    value: integrity ? formatTime(Date.parse(integrity.checkedAt)) : tr('opsView.maintenanceCenter.integrityNever'),
    tag: integrity ? (integrity.ok ? tr('opsView.maintenanceCenter.integrityOk') : tr('opsView.maintenanceCenter.integrityFailed')) : undefined,
    tagType: integrity?.ok === false ? 'danger' : 'success'
  })
  rows.push({ key: 'wal', label: tr('opsView.maintenanceCenter.walFiles'), value: formatBytes(c.walBytes) })
  rows.push({ key: 'spool', label: tr('opsView.maintenanceCenter.spoolFiles'), value: formatBytes(c.spoolBytes) })
  rows.push({ key: 'report', label: tr('opsView.maintenanceCenter.reportSpace'), value: formatBytes(c.reportBytes) })
  rows.push({ key: 'systemDb', label: tr('opsView.maintenanceCenter.systemDatabase'), value: formatBytes(c.systemDbBytes) })
  rows.push({
    key: 'load',
    label: tr('opsView.maintenanceCenter.runtimeLoad'),
    value: tr('opsView.maintenanceCenter.loadSummary', [m.load.activeHistoryQueries, m.load.maxConcurrentQueries, m.load.busBacklog, formatBytes(m.load.spoolBytes), formatBytes(m.load.processMemoryBytes)]),
    tag: m.load.writerDegraded ? tr('opsView.maintenanceCenter.writerDegraded') : undefined,
    tagType: 'danger'
  })
  return rows
})
const previewRows = computed<McMetricRow[]>(() => {
  const p = mcPreview.value
  if (!p) return []
  return [
    { key: 'cutoff', label: tr('opsView.maintenanceCenter.rawCutoff', [p.rawRetentionMonths]), value: p.rawCutoffMonth },
    { key: 'retention', label: tr('opsView.maintenanceCenter.retentionPolicy'), value: tr('opsView.maintenanceCenter.retentionPolicyValue', [p.rawRetentionMonths, p.fiveMinuteRetentionDays, p.hourRetentionDays]) },
    { key: 'rawFiles', label: tr('opsView.maintenanceCenter.rawFilesCount'), value: String(p.rawFilesToDelete) },
    { key: 'rawBytes', label: tr('opsView.maintenanceCenter.rawBytes'), value: formatBytes(p.rawBytesToDelete) },
    { key: 'rawSamples', label: tr('opsView.maintenanceCenter.rawSamples'), value: String(p.rawSamplesToDelete) },
    { key: 'agg5', label: tr('opsView.maintenanceCenter.agg5MinRows'), value: String(p.agg5MinRowsToDelete) },
    { key: 'aggHour', label: tr('opsView.maintenanceCenter.aggHourRows'), value: String(p.aggHourRowsToDelete) },
    { key: 'total', label: tr('opsView.maintenanceCenter.totalRows'), value: String(p.totalRowsToDelete) },
    { key: 'deferred', label: tr('opsView.maintenanceCenter.rawDeferred', [p.rawDeferredFiles.length]), value: tr('opsView.maintenanceCenter.rawDeferredPending', [p.rawDeferredPendingWindows]) },
    { key: 'backup', label: tr('opsView.maintenanceCenter.cleanupBackupFiles'), value: String(p.cleanupBackupFiles ?? 0) },
    { key: 'archive', label: tr('opsView.maintenanceCenter.archiveBytesAfter'), value: formatBytes(p.estimatedArchiveBytesAfter ?? 0) }
  ]
})
async function refreshMaintenance(): Promise<void> {
  mcBusy.value = true
  try {
    maintenance.value = await opsApi.maintenanceOverview()
    mcError.value = ''
  } catch (e) {
    mcError.value = errorMessage(e, tr('opsView.maintenanceCenter.loadFailed'))
  } finally {
    mcBusy.value = false
    await refreshHistoryBackend()
  }
}
async function refreshHistoryBackend(): Promise<void> {
  try {
    historyBackend.value = await opsApi.historyBackendStatus()
    historyBackendError.value = ''
  } catch (e) {
    historyBackendError.value = errorMessage(e, tr('opsView.historyBackend.loadFailed'))
  }
}
async function createPgHistoryBackup(): Promise<void> {
  if (pgBackupBusy.value) return
  pgBackupBusy.value = true
  try {
    const result = await opsApi.createPgHistoryBackup()
    ElMessage.success(tr('opsView.historyBackend.backupCreated', [result.fileName, result.totalRows]))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('opsView.historyBackend.backupFailed')))
  } finally {
    pgBackupBusy.value = false
    await refreshHistoryBackend()
  }
}
async function drillPgHistoryBackup(): Promise<void> {
  const fileName = historyBackend.value?.backup?.lastBackupFileName
  if (!fileName || pgDrillBusy.value) return
  pgDrillBusy.value = true
  try {
    const result = await opsApi.drillPgHistoryBackup(fileName)
    if (result.ok) ElMessage.success(tr('opsView.historyBackend.drillOk', [result.durationMs]))
    else ElMessage.warning(tr('opsView.historyBackend.drillFailed', [result.problems.join('；') || String(result.durationMs)]))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('opsView.historyBackend.drillFailed', [''])))
  } finally {
    pgDrillBusy.value = false
    await refreshHistoryBackend()
  }
}
async function runIntegrityCheck(): Promise<void> {
  if (mcIntegrityBusy.value) return
  mcIntegrityBusy.value = true
  try {
    const outcome = await opsApi.integrityCheck()
    if (outcome.ok) ElMessage.success(outcome.summary)
    else ElMessage.warning(outcome.summary)
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('opsView.maintenanceCenter.operationFailed')))
  } finally {
    mcIntegrityBusy.value = false
    await refreshMaintenance()
  }
}
async function previewRetention(): Promise<void> {
  if (mcPreviewBusy.value) return
  mcPreviewBusy.value = true
  try {
    mcPreview.value = await opsApi.retentionPreview()
    mcPreviewVisible.value = true
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('opsView.maintenanceCenter.previewFailed')))
  } finally {
    mcPreviewBusy.value = false
  }
}
async function confirmCleanup(): Promise<void> {
  const p = mcPreview.value
  if (!p || mcCleanupBusy.value) return
  try {
    await ElMessageBox.confirm(tr('opsView.maintenanceCenter.cleanupConfirm', [p.rawFilesToDelete, p.rawSamplesToDelete, p.agg5MinRowsToDelete + p.aggHourRowsToDelete]), tr('opsView.maintenanceCenter.cleanupTitle'), { type: 'warning', confirmButtonText: tr('opsView.maintenanceCenter.cleanupAction'), cancelButtonText: tr('opsView.cancel') })
  } catch { return }
  mcCleanupBusy.value = true
  try {
    const outcome = await opsApi.retentionCleanup(p.previewId ?? null)
    if (outcome.ok) { ElMessage.success(outcome.summary); mcPreviewVisible.value = false }
    else ElMessage.warning(outcome.summary)
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('opsView.maintenanceCenter.cleanupFailed')))
  } finally {
    mcCleanupBusy.value = false
    await refreshMaintenance()
  }
}
async function runFullMaintenance(): Promise<void> {
  if (mcRunBusy.value) return
  try {
    await ElMessageBox.confirm(tr('opsView.maintenanceCenter.runConfirm'), tr('opsView.maintenanceCenter.runConfirmTitle'), { type: 'warning', confirmButtonText: tr('opsView.maintenanceCenter.runMaintenance'), cancelButtonText: tr('opsView.cancel') })
  } catch { return }
  mcRunBusy.value = true
  try {
    const outcome = await opsApi.runMaintenance()
    if (outcome.ok) ElMessage.success(outcome.summary)
    else ElMessage.warning(outcome.error ?? outcome.summary)
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('opsView.maintenanceCenter.operationFailed')))
  } finally {
    mcRunBusy.value = false
    await refreshMaintenance()
  }
}
async function ackException(id: string): Promise<void> {
  if (mcAcking.value) return
  mcAcking.value = id
  try {
    await opsApi.ackMaintenanceException(id)
    ElMessage.success(tr('opsView.maintenanceCenter.acknowledged'))
    await refreshMaintenance()
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('opsView.maintenanceCenter.ackFailed')))
  } finally {
    mcAcking.value = ''
  }
}
const running = ref(false)
const verifying = ref('')
const downloading = ref('')
const diagnosticsBusy = ref(false)
// 交接要等对端同步，期间再点一次会再发一次切换/接管（备机上还可能走到强制接管）
const haBusy = ref(false)
const drilling = ref('')
const readError = ref(''), statusError = ref(''), actionError = ref('')
const impactItems = computed(() => {
  const items: { key: string; type: 'danger' | 'warning'; count: number }[] = []
  if (readError.value || statusError.value) items.push({ key: 'opsView.impactService', type: 'danger', count: 1 })
  const lag = haLagCounts()
  const lagCount = lag.history + lag.runtime + lag.spool
  if (lagCount > 0 || lag.spoolBytes > 0) items.push({ key: 'opsView.impactHa', type: 'warning', count: Math.max(1, lagCount) })
  const historyCount = healthWarnings.value.filter(warning => /history|spool|bus/i.test(warning.code)).length
  if (historyCount > 0) items.push({ key: 'opsView.impactHistory', type: 'warning', count: historyCount })
  const backupCount = healthWarnings.value.filter(warning => /backup/i.test(warning.code)).length
  if (backupCount > 0) items.push({ key: 'opsView.impactBackup', type: 'warning', count: backupCount })
  return items
})

const roleText = (role: string) => ({ Primary: tr('opsView.primary'), Standby: tr('opsView.standby'), Standalone: tr('opsView.standalone') } as Record<string, string>)[role] ?? role
const eventKinds: Record<string, string> = { start: tr('opsView.eventStart'), stop: tr('opsView.eventStop'), promote: tr('opsView.eventPromote'), 'sessions-trusted': tr('haOps.eventSessionsTrusted'), 'sessions-untrusted': tr('haOps.eventSessionsUntrusted'), demote: tr('opsView.eventDemote'), handover: tr('opsView.eventHandover'), 'first-write': tr('haOps.eventFirstWrite') }
function eventKind(kind: string): string { return eventKinds[kind] ?? kind }
const takeoverKinds: Record<string, string> = {
  initial_election: tr('haOps.takeoverKind_initialElection'),
  restart_recovery: tr('haOps.takeoverKind_restartRecovery'),
  handover_timeout: tr('haOps.takeoverKind_handoverTimeout'),
  primary_shutdown: tr('haOps.takeoverKind_primaryShutdown'),
  lease_expired: tr('haOps.takeoverKind_leaseExpired'),
  manual_switchover: tr('haOps.takeoverKind_manualSwitchover'),
  manual_promote: tr('haOps.takeoverKind_manualPromote'),
  forced_promote: tr('haOps.takeoverKind_forcedPromote'),
  switchover_recovered: tr('haOps.takeoverKind_switchoverRecovered')
}
function takeoverKindLabel(kind: string): string { return takeoverKinds[kind] ?? kind }
function lastSyncText(row: HaTakeoverRecord): string {
  const config = row.lastConfigSyncTs ? formatTime(row.lastConfigSyncTs) : '—'
  const history = row.lastHistorySyncTs ? formatTime(row.lastHistorySyncTs) : '—'
  const runtime = row.lastRuntimeSyncTs ? formatTime(row.lastRuntimeSyncTs) : '—'
  const cursors = Object.keys(row.syncCursors ?? {}).length
  return tr('haOps.lastSyncDetail', [config, history, row.historyRowsBehind, runtime, row.runtimeRowsBehind, cursors])
}
function gapWindowText(row: HaTakeoverRecord): string {
  if (!row.gapFromTs) return '—'
  return row.gapToTs
    ? tr('haOps.gapWindowRange', [formatTime(row.gapFromTs), formatTime(row.gapToTs)])
    : tr('haOps.gapWindowOpen', [formatTime(row.gapFromTs)])
}
function targetKind(kind: string): string {
  const key = kind.trim().toLowerCase()
  if (key === 'directory') return tr('opsView.targetDirectory')
  if (key === 's3') return tr('opsView.targetS3')
  return kind
}
const targetKinds: Record<string, string> = {
  screen: tr('opsView.desktopClients.kind.screen'),
  layout: tr('opsView.desktopClients.kind.layout'),
  workstation: tr('opsView.desktopClients.kind.workstation'),
  workspace: tr('opsView.desktopClients.kind.workspace')
}
function targetText(row: DesktopClient): string {
  const kind = row.targetKind ? targetKinds[row.targetKind] ?? row.targetKind : ''
  const name = row.targetName || (row.targetId ? `#${row.targetId}` : '')
  return [kind, name].filter(Boolean).join(' · ') || '—'
}
function sourceText(scope: string | null): string {
  if (scope === 'machine') return tr('opsView.desktopClients.sourceMachine')
  if (scope === 'user') return tr('opsView.desktopClients.sourceUser')
  return tr('opsView.desktopClients.sourceLocal')
}
async function refreshDesktop(): Promise<void> {
  desktopBusy.value = true
  try {
    desktop.value = await opsApi.desktopClients()
    desktopError.value = ''
  } catch (e) {
    desktopError.value = errorMessage(e, tr('opsView.desktopClients.loadFailed'))
  } finally {
    desktopBusy.value = false
  }
}
const roleLabel = computed(() => (ha.value ? roleText(ha.value.role) : ''))
const roleType = computed(() => (ha.value?.role === 'Standby' ? 'warning' : undefined))
const problems = (run: BackupRun) => [run.error, ...(run.drill?.problems ?? []), ...run.targets.filter(t => !t.ok).map(t => `${t.target}：${t.error}`)].filter(Boolean).join('；')

async function authorizedDownload(url: string, method: 'GET' | 'POST', fallbackName: string): Promise<string> {
  const token = auth.token
  const r = await fetch(url, { method, headers: token ? { Authorization: `Bearer ${token}` } : {} })
  if (!r.ok) {
    const body = await r.text().catch(() => '')
    let detail = body
    try { detail = (JSON.parse(body) as { message?: string }).message ?? body } catch { /* 非 JSON 就按原文 */ }
    throw new Error(detail.slice(0, 200) || tr('opsView.actionFailed'))
  }
  const blob = await r.blob()
  const disposition = r.headers.get('content-disposition') ?? ''
  const match = /filename\*?=(?:UTF-8'')?["']?([^";]+)/i.exec(disposition)
  downloadBlob(blob, match ? decodeURIComponent(match[1]) : fallbackName)
  return match ? decodeURIComponent(match[1]) : fallbackName
}

async function refresh(): Promise<void> {
  try {
    const [s, r, b, t, security, health, pf] = await Promise.all([
      opsApi.status(), opsApi.runs(), opsApi.backups(), opsApi.targets(),
      opsApi.backupSecurity().then(value => { backupSecurityError.value = ''; return value }).catch((error) => { backupSecurityError.value = errorMessage(error, tr('opsView.backupSecurityFailed')); return null }),
      healthApi.get().then(value => { healthError.value = ''; return value }).catch((error) => { healthError.value = errorMessage(error, tr('opsView.healthCertFailed')); return null }),
      opsApi.preflight().then(value => { preflightError.value = ''; return value }).catch((error) => { preflightError.value = errorMessage(error, tr('haOps.preflightLoadFailed')); return null })
    ])
    ha.value = s; runs.value = r; backups.value = b; targets.value = t; preflight.value = pf
    backupSecurity.value = security
    // 全部系统告警都展示：证书、审计投递积压、HA、配置快照失败等。原先只看证书，且只在主备面板里渲染，
    // 单机部署等于完全看不到 /health 的告警。
    healthWarnings.value = health?.warnings ?? []
    readError.value = ''; statusError.value = ''
  } catch (e) {
    readError.value = errorMessage(e, tr('opsView.actionFailed'))
  }
}

function haLagCounts() {
  return {
    history: ha.value?.historyRowsBehind ?? 0,
    runtime: ha.value?.runtimeRowsBehind ?? 0,
    spool: ha.value?.peerSpoolApproxCount ?? 0,
    spoolBytes: ha.value?.peerSpoolBytes ?? 0
  }
}
function haIsBehind() {
  const lag = haLagCounts()
  return lag.history > 0 || lag.runtime > 0 || lag.spool > 0 || lag.spoolBytes > 0
}

async function trustSessions(): Promise<void> {
  if (!ha.value) return
  try {
    await ElMessageBox.confirm(tr('haOps.sessionTrustConfirm'), tr('haOps.sessionTrustTitle'), { type: 'warning', confirmButtonText: tr('haOps.sessionTrustAction') })
  } catch { return }
  haBusy.value = true
  actionError.value = ''
  try {
    await opsApi.trustSessions(tr('haOps.sessionTrustAction'))
    await refresh()
  } catch (e) {
    actionError.value = errorMessage(e, tr('haOps.sessionTrustAction'))
  } finally { haBusy.value = false }
}

async function act(kind: 'switchover' | 'promote'): Promise<void> {
  if (haBusy.value) return
  const title = kind === 'switchover' ? tr('opsView.switchStandby') : tr('opsView.takeOverHere')
  const lag = haLagCounts()
  const lagText = tr('haOps.lagSummary', [lag.history, lag.runtime, lag.spool])
  let reason: string
  try {
    const result = await ElMessageBox.prompt((kind === 'switchover'
      ? tr('opsView.nodeWillStopCollectionControl')
      : tr('opsView.ifPrimaryOnlinePerformsNormal')) + '\n' + lagText, title,
      { inputValidator: (v: string) => (!!v && v.trim().length > 0 && v.length <= 200) || tr('opsView.enterReason'), confirmButtonText: tr('opsView.ok'), cancelButtonText: tr('opsView.cancel') })
    reason = result.value.trim()
    if (haIsBehind()) {
      await ElMessageBox.confirm(tr('haOps.lagConfirm', [lag.history, lag.runtime, lag.spool]), tr('haOps.lagConfirmTitle'), { type: 'warning', confirmButtonText: tr('haOps.lagConfirmOk'), cancelButtonText: tr('opsView.cancel') })
    }
  } catch { return }
  if (haBusy.value) return
  haBusy.value = true
  actionError.value = ''
  try {
    if (kind === 'switchover') await opsApi.switchover(reason)
    else {
      try { await opsApi.promote(reason, false) }
      catch (e) {
        if (ha.value?.witness) throw e
        const forceLag = haLagCounts()
        await ElMessageBox.confirm(tr('opsView.forceTakeoverOnlyAfterConfirming', [errorMessage(e, tr('opsView.actionFailed'))]) + '\n' + tr('haOps.lagSummary', [forceLag.history, forceLag.runtime, forceLag.spool]), tr('opsView.forceTakeover'), { type: 'warning', confirmButtonText: tr('opsView.forceTakeover'), cancelButtonText: tr('opsView.cancel') })
        await opsApi.promote(reason, true)
      }
    }
    actionError.value = ''
    ElMessage.success(tr('opsView.completed'))
  } catch (e) { if (e !== 'cancel' && e !== 'close') actionError.value = errorMessage(e, tr('opsView.actionFailed')) }
  finally { haBusy.value = false }
  await refresh()
}

async function runBackup(): Promise<void> {
  running.value = true
  actionError.value = ''
  try {
    const run = await opsApi.run()
    if (run.ok) { actionError.value = ''; ElMessage.success(tr('opsView.backupCompletedPassedRestoreDrill', [run.fileName])) }
    else actionError.value = tr('opsView.backupCompletedWithProblems', [problems(run)])
  } catch (e) { actionError.value = errorMessage(e, tr('opsView.actionFailed')) }
  finally { running.value = false; await refresh() }
}

async function drill(fileName: string): Promise<void> {
  if (drilling.value) return
  drilling.value = fileName
  actionError.value = ''
  try {
    const result = await opsApi.drill(fileName)
    if (result.ok) { actionError.value = ''; ElMessage.success(tr('opsView.restoreDrillPassedMsTags', [result.durationMs, result.tags])) }
    else actionError.value = tr('opsView.restoreDrillFailed', [result.problems.join('；')])
  } catch (e) { actionError.value = errorMessage(e, tr('opsView.actionFailed')) }
  finally { drilling.value = '' }
}

async function verify(fileName: string): Promise<void> {
  if (verifying.value) return
  verifying.value = fileName
  actionError.value = ''
  try {
    const result = await opsApi.verify(fileName)
    if (result.valid) {
      actionError.value = ''
      ElMessage.success(tr('opsView.verifyOk', [fileName]))
    } else actionError.value = tr('opsView.verifyFailed', [result.problems.join('；') || tr('opsView.verifyUnknown')])
  } catch (e) { actionError.value = errorMessage(e, tr('opsView.actionFailed')) }
  finally { verifying.value = '' }
}

async function downloadBackup(fileName: string): Promise<void> {
  if (downloading.value) return
  downloading.value = fileName
  actionError.value = ''
  try {
    await authorizedDownload(opsApi.downloadUrl(fileName), 'GET', fileName)
    actionError.value = ''
  } catch (e) { actionError.value = errorMessage(e, tr('opsView.actionFailed')) }
  finally { downloading.value = '' }
}

async function downloadDiagnostics(): Promise<void> {
  if (diagnosticsBusy.value) return
  diagnosticsBusy.value = true
  actionError.value = ''
  try {
    await authorizedDownload(opsApi.diagnosticsUrl(), 'POST', `diag_${Date.now()}.zip`)
    actionError.value = ''
    ElMessage.success(tr('opsView.diagnosticsReady'))
  } catch (e) { actionError.value = errorMessage(e, tr('opsView.actionFailed')) }
  finally { diagnosticsBusy.value = false }
}

// HA 状态 5s 兜底轮询：主备切换要在页面上看得出来
// Status polling must not clear a failed backup, run, or target load.
usePolling(async () => {
  try {
    ha.value = await opsApi.status()
    statusError.value = ''
  } catch (e) {
    statusError.value = errorMessage(e, tr('opsView.statusLoadFailed'))
  }
}, 5000)
usePolling(refreshDesktop, 15000, { immediate: true })
const route = useRoute()
function scrollToBackup(): void {
  if (route.hash !== '#backup') return
  void nextTick(() => document.getElementById('backup')?.scrollIntoView({ block: 'start' }))
}
watch(() => route.hash, scrollToBackup)
onMounted(() => { void refresh(); void refreshMaintenance(); scrollToBackup() })
</script>

<style scoped>
.ha-facets { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 8px; margin-top: 8px; }
.ha-facet { border: 1px solid var(--el-border-color-lighter); border-radius: 4px; padding: 8px; }
.ha-facet h4 { margin: 0 0 6px; font-size: 13px; }
.ha-facet p { margin: 4px 0 0; }
.mc-precheck { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin-top: 8px; }
.mc-recovery { margin: 0; padding-left: 18px; font-size: 12px; line-height: 1.5; }
</style>
