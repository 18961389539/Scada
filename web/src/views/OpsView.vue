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
import { useRoute } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { opsApi } from '../api/ops'
import { healthApi } from '../api'
import type { Health } from '../types'
import type { BackupRun, BackupSecurity, BackupSummary, DesktopClient, DesktopClientList, HaPreflightReport, HaStatus, HaTakeoverRecord } from '../api/ops'
import { errorMessage } from '../api/http'
import { downloadBlob, formatBytes, formatTime } from '../utils'
import { usePolling } from '../composables/usePolling'
import { useAuthStore } from '../stores/auth'
import { tr } from '../i18n'

const auth = useAuthStore()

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
onMounted(() => { void refresh(); scrollToBackup() })
</script>

<style scoped>
.ha-facets { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 8px; margin-top: 8px; }
.ha-facet { border: 1px solid var(--el-border-color-lighter); border-radius: 4px; padding: 8px; }
.ha-facet h4 { margin: 0 0 6px; font-size: 13px; }
.ha-facet p { margin: 4px 0 0; }
</style>
