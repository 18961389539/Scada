<template>
  <div class="page">
    <div class="panel">
      <div class="toolbar">
        <el-input v-model="keyword" :placeholder="$t('gatewaysView.nameId')" :aria-label="$t('gatewaysView.nameId')" clearable style="width: 200px" />
        <span class="spacer" />
        <span class="tiny muted" data-test="last-read">{{ lastRead ? `${$t('gatewaysView.lastRefresh', [formatTime(lastRead)])} · ${lastReadAgo}` : $t('gatewaysView.notRefreshedYet') }}</span>
        <el-switch v-model="autoRefresh" :active-text="$t('gatewaysView.refreshEvery5S')" />
        <el-button :loading="loading" :disabled="busy" @click="refresh()">{{ $t('gatewaysView.refreshGateways') }}</el-button>
        <el-button type="primary" :disabled="busy || loading" @click="openCreate">{{ $t('gatewaysView.newGateway') }}</el-button>
      </div>
      <el-alert v-if="readError" :title="readError" type="error" :closable="false" show-icon data-test="gateway-read-error" />
      <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="gateway-action-error" />
      <el-alert v-else-if="stale" :title="$t('gatewaysView.statusNotUpdatedYetRefresh')" type="warning" :closable="false" />
      <el-table :data="filtered" v-loading="loading" :empty-text="readError && !filtered.length ? readError : $t('gatewaysView.noMatchingGateways')" row-key="id">
        <el-table-column :label="$t('gatewaysView.gateway2')" min-width="200" show-overflow-tooltip>
          <template #default="{ row }">
            <strong>#{{ row.id }} · {{ row.name }}</strong>
            <div class="tiny muted">{{ row.agentVersion ? $t('gatewaysView.processVersion', [row.agentVersion]) : $t('gatewaysView.processHasNotReportedYet') }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('gatewaysView.centerConnection')" width="100" show-overflow-tooltip><template #default="{ row }"><el-tag :class="{ 'tag-quiet': connectionType(row) == null }" :type="connectionType(row)">{{ connectionLabel(row) }}</el-tag></template></el-table-column>
        <el-table-column :label="$t('gatewaysView.currentConfiguration')" min-width="150" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag :class="{ 'tag-quiet': confirmed(row) }" :type="confirmed(row) ? undefined : 'info'">{{ configurationLabel(row) }}</el-tag>
            <div v-if="rotationActive(row)" style="margin-top: 4px" data-test="gateway-rotation-brief">
              <el-tag size="small" :type="rotationType(row.keyRotation!.phase)">{{ rotationPhaseLabel(row.keyRotation!.phase) }}</el-tag>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('gatewaysView.hostHealth')" min-width="185" show-overflow-tooltip data-test="gateway-health-brief">
          <template #default="{ row }">
            <div v-if="row.health" class="health-brief">
              <el-tooltip v-for="facet in healthFacets(row.health)" :key="facet.key" :content="facet.detail ? `${facet.title}：${facet.detail}` : facet.title" placement="top">
                <el-tag size="small" :type="facet.type" :class="{ 'tag-quiet': facet.ok }" :data-test="`gateway-facet-${facet.key}`">{{ facet.short }}</el-tag>
              </el-tooltip>
            </div>
            <span v-else class="muted">{{ $t('gatewaysView.hostHealthNotReportedShort') }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('gatewaysView.device')" width="105" show-overflow-tooltip><template #default="{ row }">{{ $t('gatewaysView.units', [row.deviceCount]) }}<div class="tiny muted">{{ $t('gatewaysView.enableDevices', [row.enabledDeviceCount]) }}</div></template></el-table-column>
        <el-table-column :label="$t('gatewaysView.lastHeartbeat')" width="175" show-overflow-tooltip><template #default="{ row }">{{ time(row.lastSeenTs) }}</template></el-table-column>
        <el-table-column :label="$t('gatewaysView.pendingCenter')" min-width="230" show-overflow-tooltip data-test="gateway-backlog">
          <template #default="{ row }">
            <template v-if="row.pendingBatches < 0">{{ $t('gatewaysView.notReported') }}</template>
            <template v-else>
              <div :class="{ muted: !connected(row) }" data-test="gateway-pending">
                {{ connected(row) ? $t('gatewaysView.gatewayPending') : $t('gatewaysView.lastReported') }}
                {{ $t('gatewaysView.batches', [row.pendingBatches, bytes(row.pendingBytes)]) }}<span v-if="row.pendingBatches > 0 && row.oldestPendingTs"> · {{ $t('gatewaysView.oldestPendingAge', [age(row.oldestPendingTs)]) }}</span>
              </div>
              <div v-if="row.storage" class="tiny storage-brief" data-test="gateway-storage-brief">
                <el-tag size="small" :type="capacityType(row.storage.level)" :class="{ 'tag-quiet': row.storage.level === 'Normal' }">{{ capacityLabel(row.storage.level) }}</el-tag>
                <el-tag v-if="row.storage.activePause" size="small" type="danger">{{ $t('gatewaysView.storagePaused') }}</el-tag>
                <span v-else class="muted">{{ offlineEstimateLabel(row.storage) }}</span>
              </div>
              <div v-if="row.storage?.backfill && row.storage.backfill.state !== 'Idle'" class="tiny muted" data-test="gateway-backfill-brief">{{ backfillBrief(row.storage.backfill) }}</div>
              <div class="tiny muted" data-test="gateway-inbox-pending">{{ $t('gatewaysView.centerPending', [row.inboxBatches, bytes(row.inboxBytes)]) }}</div>
              <div v-if="row.deadLetterBatches > 0" class="tiny dead-letter" data-test="gateway-dead-letter-count">{{ $t('designReview2.deadLetterCount', [row.deadLetterBatches, bytes(row.deadLetterBytes)]) }}</div>
            </template>
          </template>
        </el-table-column>
        <el-table-column :label="$t('gatewaysView.actions2')" width="205" fixed="right"><template #default="{ row }">
          <el-button link type="primary" :disabled="busy" @click="openDetails(row.id)">{{ $t('gatewaysView.details') }}</el-button>
          <el-button link :disabled="busy" @click="openEdit(row)">{{ $t('gatewaysView.edit') }}</el-button>
          <el-dropdown :disabled="busy" @command="(command: unknown) => action(row, command)">
            <el-button link :disabled="busy" :aria-label="$t('gatewaysView.moreGatewayActions')">{{ $t('gatewaysView.actions') }}</el-button>
            <template #dropdown><el-dropdown-menu>
              <el-dropdown-item command="toggle">{{ row.enabled ? $t('gatewaysView.disableGateway') : $t('gatewaysView.enableGateway') }}</el-dropdown-item>
              <el-dropdown-item command="rotate">{{ $t('gatewaysView.rotateKey') }}</el-dropdown-item>
              <!-- 释放会话是危险操作，与启停/轮换分隔并标红，避免顺手点到 -->
              <el-dropdown-item divided command="release"><span class="danger-item">{{ $t('gatewaysView.releaseSession') }}</span></el-dropdown-item>
            </el-dropdown-menu></template>
          </el-dropdown>
        </template></el-table-column>
      </el-table>
      <p class="tiny muted">{{ $t('gatewaysView.centerConnectionMeansSessionLease') }}</p>
    </div>

    <el-dialog v-model="editVisible" :title="editing ? $t('gatewaysView.editGateway') : $t('gatewaysView.newGateway')" width="520px" :before-close="editDialog.beforeClose" :close-on-click-modal="false" :close-on-press-escape="!busy" :show-close="!busy" @keydown="editDialog.onKey">
      <el-alert v-if="mutationError" :title="mutationError" type="error" :closable="false" show-icon data-test="gateway-save-error" />
      <el-form label-width="80px" @submit.prevent="saveName"><el-form-item :label="$t('gatewaysView.gatewayName')" required><el-input v-model="name" maxlength="100" show-word-limit :aria-label="$t('gatewaysView.gatewayName')" data-test="gateway-name" /></el-form-item></el-form>
      <template #footer><el-button :disabled="busy" @click="editDialog.close()">{{ $t('gatewaysView.cancel') }}</el-button><el-button type="primary" :loading="busy" @click="saveName">{{ editing ? $t('gatewaysView.saveName') : $t('gatewaysView.createGenerateKey') }}</el-button></template>
    </el-dialog>

    <el-dialog v-if="secret" :model-value="true" :title="$t('gatewaysView.saveGatewayKey')" width="650px" :close-on-click-modal="false" :close-on-press-escape="false" @close="secret = null">
      <el-alert :title="$t('gatewaysView.keyShownOnlyOnceStore')" type="warning" :closable="false" />
      <el-descriptions :column="1" border><el-descriptions-item :label="$t('gatewaysView.gateway2')">#{{ secret.id }} · {{ secret.name }}</el-descriptions-item><el-descriptions-item :label="$t('gatewaysView.centerAddress')">{{ centreUrl }}</el-descriptions-item></el-descriptions>
      <el-input :model-value="secret.token" type="password" show-password readonly :aria-label="$t('gatewaysView.gatewayKeySession')" style="margin-top: 15px" />
      <el-alert v-if="copyError" :title="copyError" type="error" :closable="false" show-icon data-test="gateway-copy-error" style="margin-top: 8px" />
      <p class="tiny muted">{{ $t('gatewaysView.fieldGatewaysShouldConnectCenter') }}</p>
      <template #footer><el-button @click="copyKey">{{ $t('gatewaysView.copyKey') }}</el-button><el-button @click="downloadKey">{{ $t('gatewaysView.downloadKeyRecord') }}</el-button><el-button type="primary" @click="secret = null">{{ $t('gatewaysView.closeClear') }}</el-button></template>
    </el-dialog>

    <el-dialog v-model="releaseVisible" :title="$t('gatewaysView.releaseGatewaySession')" width="620px" :close-on-click-modal="false">
      <el-alert type="warning" :closable="false" :title="$t('gatewaysView.releasingInvalidatesOldSessionLets')" />
      <p>{{ $t('gatewaysView.target', [releaseTarget?.id, releaseTarget?.name]) }}</p>
      <el-checkbox v-model="stopped">{{ $t('gatewaysView.confirmedOldGatewayProcessField') }}</el-checkbox>
      <el-alert v-if="mutationError" :title="mutationError" type="error" :closable="false" />
      <template #footer><el-button :disabled="busy" @click="releaseVisible = false">{{ $t('gatewaysView.cancel') }}</el-button><el-button type="danger" :disabled="!stopped" :loading="busy" @click="release">{{ $t('gatewaysView.releaseSessionStoppedProcess') }}</el-button></template>
    </el-dialog>

    <el-dialog v-model="impactVisible" :title="impactCommand === 'rotate' ? $t('gatewaysView.rotateGatewayKey') : $t('gatewaysView.disableGateway')" width="820px" :close-on-click-modal="false" data-test="gateway-impact-dialog">
      <el-alert v-if="impactError" :title="impactError" type="error" :closable="false" show-icon data-test="gateway-impact-error" />
      <div v-else-if="impactLoading" v-loading="true" style="min-height: 160px" />
      <template v-else-if="impact">
        <el-alert v-if="impactCommand === 'rotate'" type="warning" :closable="false" show-icon :title="$t('gatewaysView.rotateKeyGatewayCenterRejects', [impact.gatewayId, impact.name])" />
        <el-alert v-else type="warning" :closable="false" show-icon :title="$t('gatewaysView.gateway', [$t('gatewaysView.disable'), impact.gatewayId, impact.name, $t('gatewaysView.centerWillRejectOldIdentity')])" />
        <el-descriptions :column="2" border style="margin-top: 12px">
          <el-descriptions-item :label="$t('gatewaysView.impactActiveDevices')">{{ $t('gatewaysView.units', [impactActiveCount]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.impactCriticalDevices')">{{ impactCriticalNames || $t('gatewaysView.none') }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.impactStandbyConfigured')">{{ $t('gatewaysView.units', [impactStandbyCount]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.impactTakenOver')">{{ $t('gatewaysView.units', [impactTakenOverCount]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.impactPending')">
            <template v-if="!impact.reported">{{ $t('gatewaysView.notReported') }}</template>
            <template v-else>{{ $t('gatewaysView.batches', [impact.pendingBatches, bytes(impact.pendingBytes)]) }}<span v-if="impact.pendingBatches > 0 && impact.oldestPendingTs"> · {{ $t('gatewaysView.oldestPendingAge', [age(impact.oldestPendingTs)]) }}</span></template>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.impactLastSeen')">{{ time(impact.lastSeenTs) }}</el-descriptions-item>
        </el-descriptions>
        <div class="toolbar" style="margin-top: 14px"><strong>{{ $t('gatewaysView.impactDeviceBreakdown') }}</strong></div>
        <el-table :data="impact.devices" max-height="280" size="small" data-test="gateway-impact-devices">
          <el-table-column prop="name" :label="$t('gatewaysView.device')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('gatewaysView.impactPath')" width="190">
            <template #default="{ row }">
              <el-tag v-if="row.primary" size="small">{{ $t('gatewaysView.impactPrimary') }}</el-tag>
              <el-tag v-if="row.standbyConfigured" size="small" type="warning" style="margin-left: 4px">{{ $t('gatewaysView.configuredStandby') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('gatewaysView.impactTakenOver')" width="110">
            <template #default="{ row }"><el-tag v-if="row.takenOver" size="small" type="success">{{ $t('gatewaysView.impactYes') }}</el-tag><span v-else class="muted">—</span></template>
          </el-table-column>
          <el-table-column :label="$t('gatewaysView.impactCritical')" width="100">
            <template #default="{ row }"><el-tag v-if="row.critical" size="small" type="danger">{{ $t('gatewaysView.impactYes') }}</el-tag><span v-else class="muted">—</span></template>
          </el-table-column>
        </el-table>
        <p class="tiny muted">{{ $t('gatewaysView.impactStandbyHint') }}</p>
      </template>
      <template #footer>
        <el-button :disabled="busy" @click="impactVisible = false">{{ $t('gatewaysView.cancel') }}</el-button>
        <el-button :loading="impactLoading" :disabled="busy" data-test="gateway-impact-retry" @click="loadImpact">{{ $t('gatewaysView.retry') }}</el-button>
        <el-button type="danger" :loading="busy" :disabled="!impact || impactLoading" data-test="gateway-impact-confirm" @click="confirmImpact">{{ impactCommand === 'rotate' ? $t('gatewaysView.confirmRotation') : $t('gatewaysView.confirmOperation') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-if="detail" v-model="detailsVisible" :title="$t('gatewaysView.gateway3', [detail.id, detail.name])" width="1080px" top="4vh" @closed="closeDetails">
      <el-alert v-if="stale" :title="$t('gatewaysView.connectionConfigStatusNotUpdated')" type="warning" :closable="false" />
      <el-descriptions :column="3" border>
        <el-descriptions-item :label="$t('gatewaysView.centerConnection')">{{ connectionLabel(detail) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.lastHeartbeat')">{{ time(detail.lastSeenTs) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.leaseExpires')">{{ time(detail.leaseUntilTs) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.processVersion2')">{{ detail.agentVersion ?? $t('gatewaysView.notReported') }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.configConfirmation')">{{ configurationLabel(detail) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.remoteProject')">{{ detail.capabilities.includes('engineering-v1') ? $t('gatewaysView.supported') : detail.agentVersion ? $t('gatewaysView.gatewayUpgradeRequired') : $t('gatewaysView.notReported') }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.uploadBacklog')">{{ detail.pendingBatches < 0 ? $t('gatewaysView.notReported') : $t('gatewaysView.batches2', [detail.pendingBatches, bytes(detail.pendingBytes)]) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.oldestPending')">{{ time(detail.oldestPendingTs) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.pendingCenter2')">{{ $t('gatewaysView.batches2', [detail.inboxBatches, bytes(detail.inboxBytes)]) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.centerConfigDigest')" :span="3"><code class="digest">{{ detail.currentRevision }}</code></el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.latestConfirmationDigest')" :span="3"><code class="digest">{{ detail.appliedRevision ?? $t('gatewaysView.notConfirmedYet') }}</code></el-descriptions-item>
      </el-descriptions>
      <el-alert v-if="detail.reportedError" :title="$t('gatewaysView.gatewayReports', [detail.reportedError])" type="warning" :closable="false" />
      <el-alert v-if="detail.inboxError" :title="$t('gatewaysView.centerHandling', [detail.inboxError])" type="error" :closable="false" />
      <div class="toolbar" style="margin-top: 18px">
        <strong>{{ $t('gatewaysView.hostHealthSection') }}</strong>
        <span v-if="detail.health" class="tiny muted" style="margin-left: 8px">{{ $t('gatewaysView.hostHealthObserved', [time(detail.health.observedTs)]) }}</span>
      </div>
      <template v-if="detail.health">
        <div class="health-grid" data-test="gateway-health-details">
          <div v-for="facet in healthFacets(detail.health)" :key="facet.key" class="health-card" :data-test="`gateway-health-${facet.key}`">
            <div class="tiny muted">{{ facet.title }}</div>
            <el-tag size="small" :type="facet.type" :class="{ 'tag-quiet': facet.ok }">{{ facet.ok ? $t('gatewaysView.facetOk') : $t('gatewaysView.facetFailed') }}</el-tag>
            <div v-if="facet.detail" class="tiny muted">{{ facet.detail }}</div>
          </div>
        </div>
      </template>
      <p v-else class="tiny muted" data-test="gateway-health-empty">{{ $t('gatewaysView.hostHealthNotReported') }}</p>
      <template v-if="rotationActive(detail)">
        <div class="toolbar" style="margin-top: 14px">
          <strong>{{ $t('gatewaysView.keyRotationSection') }}</strong>
          <el-tag size="small" :type="rotationType(detail.keyRotation!.phase)" data-test="gateway-rotation-phase">{{ rotationPhaseLabel(detail.keyRotation!.phase) }}</el-tag>
          <span class="spacer" />
          <el-button v-if="detail.keyRotation!.phase !== 'completed'" size="small" :disabled="busy" data-test="gateway-rotation-cancel" @click="cancelRotation(detail)">{{ $t('gatewaysView.cancelKeyRotation') }}</el-button>
        </div>
        <el-descriptions :column="3" border size="small" data-test="gateway-rotation-details">
          <el-descriptions-item :label="$t('gatewaysView.rotationRequestedAt')">{{ time(detail.keyRotation!.requestedTs) }}<span v-if="detail.keyRotation!.requestedBy" class="muted"> · {{ detail.keyRotation!.requestedBy }}</span></el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.rotationExpiresAt')">{{ detail.keyRotation!.phase === 'completed' ? '—' : time(detail.keyRotation!.expiresTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.rotationCompletedAt')">
            {{ detail.keyRotation!.completedTs ? `${time(detail.keyRotation!.completedTs)}${detail.keyRotation!.completedBy ? ' · ' + detail.keyRotation!.completedBy : ''}` : $t('gatewaysView.rotationNotCompleted') }}
          </el-descriptions-item>
        </el-descriptions>
        <p class="tiny muted">{{ $t('gatewaysView.keyRotationHint') }}</p>
      </template>
      <div class="toolbar" style="margin-top: 18px">
        <strong>{{ $t('gatewaysView.storageSection') }}</strong>
        <span v-if="detail.storage" class="tiny muted" style="margin-left: 8px">{{ $t('gatewaysView.capacityReportUpdated', [time(detail.storage.updatedTs)]) }}</span>
      </div>
      <p v-if="!detail.storage" class="tiny muted" data-test="gateway-storage-empty">{{ $t('gatewaysView.storageNotReported') }}</p>
      <template v-else>
        <el-alert v-if="detail.storage.level !== 'Normal'" :type="detail.storage.level === 'Full' ? 'error' : 'warning'" :closable="false" show-icon
          :title="$t('gatewaysView.capacityReasons', [capacityReasons(detail.storage)])" data-test="gateway-capacity-alert" />
        <el-descriptions :column="3" border size="small" style="margin-top: 10px" data-test="gateway-storage-details">
          <el-descriptions-item :label="$t('gatewaysView.storageQueue')">{{ $t('gatewaysView.storageQueueValue', [detail.storage.pendingBatches, bytes(detail.storage.maxPendingBytes), percent(detail.storage.queueUsageRatio)]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.storageOfflineEstimate')">
            <el-tag v-if="detail.storage.activePause" size="small" type="danger">{{ $t('gatewaysView.storagePaused') }}</el-tag>
            <span v-else>{{ offlineEstimateLabel(detail.storage) }}</span>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.storageNetRate')">
            {{ $t('gatewaysView.storageNetRateValue', [rate(detail.storage.netBytesPerSecond), bytes(detail.storage.windowAddedBytes), bytes(detail.storage.windowAcknowledgedBytes), detail.storage.windowSeconds]) }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.storageDisk')">{{ $t('gatewaysView.storageDiskValue', [bytes(detail.storage.diskFreeBytes), bytes(detail.storage.diskTotalBytes), bytes(detail.storage.diskReserveBytes)]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.storageOldestPending')">
            {{ detail.storage.oldestPendingTs ? $t('gatewaysView.storageOldestPendingValue', [time(detail.storage.oldestPendingTs), durationText(detail.storage.oldestPendingAgeMs ?? 0)]) : $t('gatewaysView.none') }}
          </el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.storageCommandJournal')">{{ $t('gatewaysView.storageCommandJournalValue', [detail.storage.commandJournal.total, detail.storage.commandJournal.limit, detail.storage.commandJournal.unreported]) }}</el-descriptions-item>
        </el-descriptions>
        <div class="storage-split">
          <div class="storage-card" data-test="gateway-storage-saved">
            <div class="tiny muted">{{ $t('gatewaysView.storageSaved') }}</div>
            <strong>{{ $t('gatewaysView.storageSavedValue', [detail.storage.pendingBatches, bytes(detail.storage.pendingBytes)]) }}</strong>
          </div>
          <div class="storage-card" data-test="gateway-storage-paused">
            <div class="tiny muted">{{ $t('gatewaysView.storageUncollected') }}</div>
            <strong>{{ $t('gatewaysView.storageUncollectedValue', [detail.storage.pauseCount, durationText(detail.storage.pausedTotalMs), detail.storage.activePause ? $t('gatewaysView.storageUncollectedActive') : '']) }}</strong>
          </div>
        </div>
        <p class="tiny muted" data-test="gateway-storage-pause-hint">{{ $t('gatewaysView.storagePauseHint') }}</p>
        <template v-if="detail.storage.recentPauses.length">
          <div class="tiny muted" style="margin-top: 6px">{{ $t('gatewaysView.storagePauseIntervals') }}</div>
          <el-table :data="detail.storage.recentPauses" size="small" max-height="220" data-test="gateway-pause-intervals">
            <el-table-column :label="$t('gatewaysView.storagePauseStart')" width="170"><template #default="{ row }">{{ time(row.startTs) }}</template></el-table-column>
            <el-table-column :label="$t('gatewaysView.storagePauseResumed')" width="200"><template #default="{ row }">
              <span v-if="row.resumedFirstSampleTs">{{ time(row.resumedFirstSampleTs) }}</span>
              <el-tag v-else size="small" type="danger">{{ $t('gatewaysView.storagePauseOngoing') }}</el-tag>
            </template></el-table-column>
            <el-table-column :label="$t('gatewaysView.storagePauseDuration')" width="130"><template #default="{ row }">{{ durationText((row.resumedFirstSampleTs ?? estimatedNow()) - row.startTs) }}</template></el-table-column>
            <el-table-column :label="$t('gatewaysView.storagePauseReason')" min-width="140"><template #default="{ row }">{{ pauseReasonLabel(row.reason) }}</template></el-table-column>
            <el-table-column :label="$t('gatewaysView.storagePauseAtStart')" min-width="130"><template #default="{ row }">{{ $t('gatewaysView.storageSavedValue', [row.pendingBatchesAtStart, bytes(row.pendingBytesAtStart)]) }}</template></el-table-column>
          </el-table>
        </template>
        <p v-else class="tiny muted">{{ $t('gatewaysView.storageNoPause') }}</p>
        <template v-if="detail.storage.backfill || detail.storage.uploadBudget">
          <div class="toolbar" style="margin-top: 14px"><strong>{{ $t('gatewaysView.backfillSection') }}</strong></div>
          <el-descriptions v-if="detail.storage.backfill" :column="3" border size="small" data-test="gateway-backfill-details">
            <el-descriptions-item :label="$t('gatewaysView.backfillState')">
              <el-tag size="small" :type="backfillStateType(detail.storage.backfill.state)">{{ backfillStateLabel(detail.storage.backfill.state) }}</el-tag>
            </el-descriptions-item>
            <el-descriptions-item :label="$t('gatewaysView.backfillProgress')">
              {{ $t('gatewaysView.backfillProgressValue', [detail.storage.backfill.recoveredBatches, detail.storage.backfill.totalBatches, bytes(detail.storage.backfill.recoveredBytes), bytes(detail.storage.backfill.totalBytes), percent(detail.storage.backfill.progressRatio)]) }}
            </el-descriptions-item>
            <el-descriptions-item :label="$t('gatewaysView.backfillRemaining')">
              {{ $t('gatewaysView.backfillRemainingValue', [detail.storage.backfill.pendingBatches, bytes(detail.storage.backfill.pendingBytes)]) }}
            </el-descriptions-item>
            <el-descriptions-item :label="$t('gatewaysView.backfillEta')">{{ backfillEtaLabel(detail.storage.backfill) }}</el-descriptions-item>
            <el-descriptions-item :label="$t('gatewaysView.backfillThroughput')">
              {{ $t('gatewaysView.backfillThroughputValue', [rate(detail.storage.backfill.throughputBytesPerSecond), detail.storage.backfill.throughputBatchesPerSecond.toFixed(1)]) }}
            </el-descriptions-item>
            <el-descriptions-item :label="$t('gatewaysView.remainingCapacity')">
              {{ $t('gatewaysView.remainingCapacityValue', [bytes(detail.storage.remainingCapacityBytes ?? 0), bytes(detail.storage.remainingQueueBytes ?? 0), bytes(detail.storage.remainingDiskBytes ?? 0)]) }}
            </el-descriptions-item>
          </el-descriptions>
          <el-descriptions v-if="detail.storage.uploadBudget" :column="3" border size="small" style="margin-top: 8px" data-test="gateway-upload-budget">
            <el-descriptions-item :label="$t('gatewaysView.uploadBudgetRealtime')">
              {{ $t('gatewaysView.uploadBudgetRealtimeValue', [detail.storage.uploadBudget.realtimeIntervalMs]) }}
            </el-descriptions-item>
            <el-descriptions-item :label="$t('gatewaysView.uploadBudgetBackfill')">
              {{ $t('gatewaysView.uploadBudgetBackfillValue', [detail.storage.uploadBudget.backfillIntervalMs, detail.storage.uploadBudget.effectiveBackfillIntervalMs, budgetBytes(detail.storage.uploadBudget.effectiveBackfillBytesPerSecond)]) }}
            </el-descriptions-item>
            <el-descriptions-item :label="$t('gatewaysView.uploadBudgetLoad')">
              {{ $t('gatewaysView.uploadBudgetLoadValue', [serverLoadLabel(detail.storage.uploadBudget), detail.storage.uploadBudget.centerLoadScore.toFixed(2), detail.storage.uploadBudget.backfillThrottled ? $t('gatewaysView.uploadBudgetLoadThrottled') : '']) }}
            </el-descriptions-item>
          </el-descriptions>
          <div v-if="detail.storage.uploadFlow" class="tiny muted" style="margin-top: 6px" data-test="gateway-upload-lane-flow">
            {{ $t('gatewaysView.uploadBudgetLaneFlow', [detail.storage.uploadFlow.windowSeconds]) }}
            · {{ $t('gatewaysView.uploadBudgetLaneFlowValue', [detail.storage.uploadFlow.realtimeBatches, bytes(detail.storage.uploadFlow.realtimeBytes), detail.storage.uploadFlow.backfillBatches, bytes(detail.storage.uploadFlow.backfillBytes)]) }}
            <span v-if="detail.storage.uploadBudget"> · {{ $t('gatewaysView.uploadBudgetWait', [durationText(detail.storage.uploadBudget.throttledWaitMs)]) }}</span>
          </div>
          <div v-if="detail.storage.quarantine" class="tiny muted" style="margin-top: 4px" data-test="gateway-quarantine-summary">
            {{ $t('gatewaysView.quarantineSummary', [detail.storage.quarantine.openCount, detail.storage.quarantine.totalCount]) }}
          </div>
        </template>
      </template>
      <template v-if="recovery && recoveryGatewayId === detail.id">
        <div class="toolbar" style="margin-top: 18px">
          <strong>{{ $t('gatewaysView.recoveryReport') }}</strong>
          <span class="tiny muted" style="margin-left: 8px">{{ $t('gatewaysView.recoveryReportGenerated', [time(recovery.generatedTs)]) }}</span>
          <span class="spacer" />
          <el-button size="small" :loading="recoveryLoading" data-test="gateway-recovery-refresh" @click="loadRecovery(detail.id)">{{ $t('gatewaysView.recoveryRefresh') }}</el-button>
        </div>
        <el-alert v-if="recoveryError" :title="recoveryError" type="warning" :closable="false" show-icon data-test="gateway-recovery-error" />
        <el-descriptions :column="3" border size="small" data-test="gateway-recovery-report">
          <el-descriptions-item :label="$t('gatewaysView.backfillState')">
            <el-tag size="small" :type="backfillStateType(recovery.state)">{{ backfillStateLabel(recovery.state) }}</el-tag>
            <el-tag v-if="recovery.storagePaused" size="small" type="danger" style="margin-left: 4px">{{ $t('gatewaysView.recoveryStoragePaused') }}</el-tag>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.backfillRemaining')">{{ $t('gatewaysView.backfillRemainingValue', [recovery.pendingBatches, bytes(recovery.pendingBytes)]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.backfillEta')">
            <span v-if="recovery.estimatedRecoverySeconds != null">{{ $t('gatewaysView.backfillEtaValue', [durationText(recovery.estimatedRecoverySeconds * 1000)]) }}<span v-if="recovery.estimatedCompletionTs"> · {{ time(recovery.estimatedCompletionTs) }}</span></span>
            <span v-else>{{ $t('gatewaysView.backfillEtaUnknown') }}</span>
          </el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.recoveryCenterPending')">{{ $t('gatewaysView.recoveryCenterPendingValue', [recovery.centerPendingBatches, bytes(recovery.centerPendingBytes)]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.recoveryDeadLetters')">{{ $t('gatewaysView.recoveryDeadLettersValue', [recovery.centerDeadLetterBatches, bytes(recovery.centerDeadLetterBytes)]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.recoveryGatewayQuarantine')">{{ $t('gatewaysView.recoveryGatewayQuarantineValue', [recovery.gatewayQuarantineOpen, recovery.gatewayQuarantineTotal]) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.recoveryRecent')" :span="3">{{ $t('gatewaysView.recoveryRecentValue', [recovery.recentReceivedBatches, recovery.recentCompletedBatches, recovery.recentDeadLetteredBatches]) }}</el-descriptions-item>
        </el-descriptions>
        <ul v-if="recovery.notes.length" class="tiny muted replay-notes" data-test="gateway-recovery-notes">
          <li v-for="note in recovery.notes" :key="note">{{ note }}</li>
        </ul>
      </template>
      <p v-else-if="recoveryError && detail.storage" class="tiny muted" data-test="gateway-recovery-error">{{ recoveryError }}</p>
      <div class="toolbar" style="margin-top: 18px">
        <strong>{{ $t('gatewaysView.batchesSection') }}</strong>
        <span class="tiny muted" style="margin-left: 8px">{{ $t('gatewaysView.batchesHint') }}</span>
      </div>
      <el-alert v-if="batchError" :title="batchError" type="error" :closable="false" show-icon data-test="gateway-batch-error" />
      <el-table :data="visibleBatches" v-loading="batchLoading" size="small" max-height="260" :empty-text="$t('gatewaysView.batchesEmpty')" data-test="gateway-batches">
        <el-table-column prop="sequence" :label="$t('gatewaysView.batchSeq')" width="80" />
        <el-table-column :label="$t('gatewaysView.device')" min-width="120" show-overflow-tooltip><template #default="{ row }">{{ assigned.find(d => d.id === row.deviceId)?.name ?? `#${row.deviceId}` }}</template></el-table-column>
        <el-table-column :label="$t('gatewaysView.batchSubmitted')" width="160"><template #default="{ row }">{{ time(row.submittedTs) }}</template></el-table-column>
        <el-table-column :label="$t('gatewaysView.batchReceived')" width="160"><template #default="{ row }">{{ time(row.receivedTs) }}</template></el-table-column>
        <el-table-column :label="$t('gatewaysView.batchCompleted')" width="160"><template #default="{ row }">{{ row.historyCompletedTs ? time(row.historyCompletedTs) : '—' }}</template></el-table-column>
        <el-table-column :label="$t('gatewaysView.batchState')" min-width="110"><template #default="{ row }"><el-tag size="small" :type="batchStateType(row)">{{ batchStateLabel(row) }}</el-tag></template></el-table-column>
      </el-table>
      <div class="toolbar" style="margin-top: 18px">
        <strong>{{ $t('gatewaysView.devicesCurrentlyAcquiredByGateway') }}</strong>
        <el-input
          v-model="deviceKeyword" size="small" clearable :placeholder="$t('gatewaysView.deviceFilter')"
          style="width: 180px; margin-left: 8px" data-test="gateway-device-filter" />
        <span class="spacer" />
        <el-button :disabled="busy" @click="router.push({ path: '/config/devices', query: { gatewayId: String(detail.id) } })">{{ $t('gatewaysView.openDeviceConfig') }}</el-button>
      </div>
      <el-alert v-if="deviceError" :title="deviceError" type="error" :closable="false" show-icon data-test="gateway-device-error" />
      <div v-if="deviceError" class="toolbar">
        <span class="tiny muted">{{ $t('gatewaysView.deviceListStaleWhileGatewayStatusKeepsUpdating') }}</span>
        <span class="spacer" />
        <el-button size="small" :loading="deviceLoading" data-test="gateway-device-retry" @click="refresh(true)">{{ $t('gatewaysView.retry') }}</el-button>
      </div>
      <el-table :data="visibleAssigned" v-loading="deviceLoading" :empty-text="$t('gatewaysView.noDevicesCurrentlyAcquiredBy')" max-height="320" data-test="gateway-devices">
        <el-table-column prop="name" :label="$t('gatewaysView.device')" min-width="180" show-overflow-tooltip />
        <el-table-column :label="$t('gatewaysView.configuredPath')" width="110" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag v-if="row.configuredStandby" type="warning">{{ $t('gatewaysView.configuredStandby') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('gatewaysView.protocol')" min-width="150" show-overflow-tooltip>
          <template #default="{ row }">{{ protocolLabel(row.protocol) }}</template>
        </el-table-column>
        <el-table-column prop="tagCount" :label="$t('gatewaysView.tags')" width="75" show-overflow-tooltip />
        <el-table-column :label="$t('gatewaysView.status')" width="120" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag
              :class="{ 'tag-quiet': managedStateQuiet(row) }"
              :type="managedStateType(row)"
              :title="row.stateReason ?? undefined"
              data-test="gateway-device-state"
            >{{ managedStateText(row) }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column prop="error" :label="$t('gatewaysView.collectionHint')" min-width="150" show-overflow-tooltip />
        <el-table-column :label="$t('gatewaysView.actions2')" width="140" show-overflow-tooltip>
          <template #default="{ row }">
            <el-button link type="primary" :disabled="busy" @click="assignmentId = row.id; assignmentVisible = true">{{ $t('gatewaysView.changeCollectionSite') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
      <template v-if="detail.deadLetterBatches > 0 || deadLetters.length">
        <div class="toolbar" style="margin-top: 18px"><strong>{{ $t('designReview2.deadLetters') }}</strong>
          <span class="tiny muted" style="margin-left: 8px">{{ $t('designReview2.deadLetterHint') }}</span><span class="spacer" />
          <el-button size="small" :loading="deadLetterLoading" @click="loadDeadLetters()">{{ $t('gatewaysView.refreshGateways') }}</el-button></div>
        <el-alert v-if="deadLetterError" :title="deadLetterError" type="error" :closable="false" show-icon data-test="gateway-dead-letter-error" />
        <el-table :data="deadLetters" v-loading="deadLetterLoading" max-height="280" data-test="gateway-dead-letters">
          <el-table-column prop="sequence" :label="$t('designReview2.deadLetterSeq')" width="90" />
          <el-table-column :label="$t('gatewaysView.device')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ assigned.find(d => d.id === row.deviceId)?.name ?? `#${row.deviceId}` }}</template></el-table-column>
          <el-table-column :label="$t('designReview2.deadLetterFailedAt')" width="170"><template #default="{ row }">{{ time(row.failedTs) }}</template></el-table-column>
          <el-table-column prop="attempts" :label="$t('designReview2.deadLetterAttempts')" width="90" />
          <el-table-column prop="error" :label="$t('gatewaysView.collectionHint')" min-width="220" show-overflow-tooltip />
          <el-table-column :label="$t('designReview2.deadLetterSize')" width="90"><template #default="{ row }">{{ bytes(row.payloadBytes) }}</template></el-table-column>
          <el-table-column :label="$t('gatewaysView.actions2')" width="150"><template #default="{ row }">
            <el-button link type="primary" :disabled="!!letterBusy" data-test="gateway-dead-letter-view" @click="viewDeadLetter(row)">{{ $t('designReview2.deadLetterView') }}</el-button>
            <el-button link type="primary" :disabled="!!letterBusy" data-test="gateway-dead-letter-replay" @click="openReplay(row)">{{ $t('designReview2.deadLetterReplay') }}</el-button>
            <el-button link type="danger" :disabled="!!letterBusy" :loading="letterBusy === letterKey(row)" data-test="gateway-dead-letter-discard" @click="discardDeadLetter(row)">{{ $t('designReview2.deadLetterDiscard') }}</el-button>
          </template></el-table-column>
        </el-table>
        <div v-if="deadLettersMore" class="toolbar">
          <span class="tiny muted">{{ $t('designReview2.deadLetterLimit') }}</span>
          <el-button :loading="deadLettersLoadingOlder" data-test="gateway-dead-letter-older" @click="loadDeadLetters(true)">{{ $t('designReview2.loadOlder') }}</el-button>
        </div>
      </template>
      <template #footer><el-button :disabled="busy" @click="refresh()">{{ $t('gatewaysView.refreshDetails') }}</el-button><el-button @click="detailsVisible = false">{{ $t('gatewaysView.close') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="payloadVisible" :title="$t('designReview2.deadLetterPayload', [payloadLetter?.sequence])" width="760px" append-to-body data-test="gateway-dead-letter-payload">
      <el-descriptions v-if="payloadLetter" :column="2" border size="small">
        <el-descriptions-item :label="$t('designReview2.deadLetterReceivedAt')">{{ time(payloadLetter.receivedTs) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('designReview2.deadLetterFailedAt')">{{ time(payloadLetter.failedTs) }}</el-descriptions-item>
        <el-descriptions-item :label="$t('gatewaysView.collectionHint')" :span="2">{{ payloadLetter.error ?? '--' }}</el-descriptions-item>
      </el-descriptions>
      <pre class="payload">{{ prettyPayload }}</pre>
    </el-dialog>

    <el-dialog v-model="replayVisible" :title="$t('designReview2.deadLetterReplayPreview')" width="720px" :close-on-click-modal="false" append-to-body data-test="gateway-dead-letter-replay-dialog" @closed="resetReplay">
      <el-alert v-if="replayError" :title="replayError" type="error" :closable="false" show-icon data-test="gateway-dead-letter-replay-error" />
      <div v-else-if="replayLoading" v-loading="true" style="min-height: 140px" />
      <template v-else-if="replayPreview">
        <el-descriptions :column="2" border size="small">
          <el-descriptions-item :label="$t('designReview2.deadLetterSeq')">{{ replayTarget?.streamId }} / {{ replayTarget?.sequence }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.device')">{{ replayDeviceName }}</el-descriptions-item>
          <el-descriptions-item :label="$t('designReview2.deadLetterFailedAt')">{{ time(replayTarget?.failedTs) }}</el-descriptions-item>
          <el-descriptions-item :label="$t('designReview2.deadLetterAttempts')">{{ replayTarget?.attempts }}</el-descriptions-item>
          <el-descriptions-item :label="$t('gatewaysView.collectionHint')" :span="2">{{ replayTarget?.error ?? '--' }}</el-descriptions-item>
        </el-descriptions>
        <el-alert v-if="replayPreview.alreadyReplayed" type="info" :closable="false" :title="$t('designReview2.deadLetterAlready')" />
        <el-alert v-else-if="!replayPreview.canReplay" type="warning" :closable="false" :title="$t('designReview2.deadLetterCannot', [replayPreview.reason || ''])" />
        <template v-else>
          <el-descriptions :column="2" border size="small" style="margin-top: 12px">
            <el-descriptions-item :label="$t('designReview2.deadLetterPlannedWrite')">{{ replayPreview.writeCount }}</el-descriptions-item>
            <el-descriptions-item :label="$t('designReview2.deadLetterPlannedSkip')">{{ replayPreview.skipCount }}</el-descriptions-item>
          </el-descriptions>
          <ul v-if="replayPreview.notes.length" class="tiny muted replay-notes">
            <li v-for="note in replayPreview.notes" :key="note">{{ note }}</li>
          </ul>
        </template>
        <el-alert v-if="replayResult" :type="replayResult.alreadyReplayed && !replayResult.writeCount ? 'info' : 'success'" :closable="false" data-test="gateway-dead-letter-replay-result"
          :title="replayResult.alreadyReplayed && !replayResult.writeCount ? $t('designReview2.deadLetterAlready') : $t('designReview2.deadLetterReplayOk', [replayResult.writeCount, replayResult.skipCount])" />
      </template>
      <template #footer>
        <el-button :disabled="replaying" @click="replayVisible = false">{{ $t('gatewaysView.close') }}</el-button>
        <el-button v-if="!replayResult" :disabled="replaying" :loading="replayLoading" data-test="gateway-dead-letter-replay-reload" @click="loadReplayPreview">{{ $t('designReview2.deadLetterPreview') }}</el-button>
        <el-button v-if="!replayResult" type="primary" :loading="replaying" :disabled="!replayPreview?.canReplay || replayLoading" data-test="gateway-dead-letter-replay-confirm" @click="confirmReplay">{{ $t('designReview2.deadLetterReplay') }}</el-button>
      </template>
    </el-dialog>
    <GatewayAssignmentDialog v-if="assignmentId" v-model="assignmentVisible" :device-id="assignmentId" @changed="refresh()" />
  </div>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { gatewayApi, type GatewayBackfillProgress, type GatewayInfo, type GatewayDevice, type GatewayDeadLetter, type GatewayDeadLetterPreview, type GatewayImpactInfo, type GatewayRecoveryReport, type GatewayStorageReport, type GatewayUploadBudgetStatus, type GatewayBatchTrace, type GatewayHostHealth, type GatewayKeyRotationInfo } from '../api/gateways'
import { errorMessage } from '../api/http'
import { downloadBlob, formatTime } from '../utils'
import GatewayAssignmentDialog from '../components/GatewayAssignmentDialog.vue'
import { usePolling } from '../composables/usePolling'
import { deviceStateI18nKey, deviceStateTagType, normalizeDeviceState } from '../composables/deviceRuntimeStatus'
import { useNowTicker } from '../composables/useNowTicker'
import { useEditDialog } from '../composables/useEditDialog'
import { protocolLabel } from '../protocols'
import { tr } from '../i18n'
const route = useRoute(), router = useRouter(), centreUrl = `${location.origin}/`
const rows = ref<GatewayInfo[]>([]), assigned = ref<GatewayDevice[]>([]), assignedGatewayId = ref<number | null>(null)
const batches = ref<GatewayBatchTrace[]>([]), batchesGatewayId = ref<number | null>(null), batchLoading = ref(false), batchError = ref('')
const recovery = ref<GatewayRecoveryReport | null>(null), recoveryGatewayId = ref<number | null>(null), recoveryLoading = ref(false), recoveryError = ref('')
let recoverySeq = 0
const keyword = ref(''), autoRefresh = ref(true)
const loading = ref(false), deviceLoading = ref(false), busy = ref(false)
const readError = ref(''), deviceError = ref(''), actionError = ref(''), copyError = ref(''), mutationError = ref(''), lastRead = ref(0)
const { now: tick } = useNowTicker()
const editVisible = ref(false), editing = ref<GatewayInfo | null>(null), name = ref('')
const secret = ref<{ id: number; name: string; token: string } | null>(null)
const releaseVisible = ref(false), releaseTarget = ref<GatewayInfo | null>(null), stopped = ref(false)
const detailsVisible = ref(false), detailId = ref<number | null>(null), assignmentId = ref<number | null>(null), assignmentVisible = ref(false)
const detail = computed(() => rows.value.find(x => x.id === detailId.value) ?? null)
const filtered = computed(() => rows.value.filter(x => `${x.id} ${x.name}`.toLocaleLowerCase().includes(keyword.value.trim().toLocaleLowerCase())))
let alive = true, generation = 0, controller: AbortController | undefined, refreshedAt = 0, serverAtRead = 0
const stale = computed(() => !lastRead.value || !!readError.value || tick.value - refreshedAt > 10000)
// 设备明细有独立的读取结果：明细失败不能把网关连接、租约和积压一起判成旧数据。
const deviceReadAt = ref(0)
const deviceStale = computed(() => !detailId.value || assignedGatewayId.value !== detailId.value || !deviceReadAt.value || !!deviceError.value || tick.value - deviceReadAt.value > 10000)
function managedState(row: GatewayDevice) {
  return normalizeDeviceState(row.state)
}
function managedStateQuiet(row: GatewayDevice): boolean {
  const state = managedState(row)
  if (state) return state === 'Connected' && row.enabled && !deviceStale.value
  return row.enabled && row.online && !deviceStale.value
}
function managedStateType(row: GatewayDevice): 'success' | 'danger' | 'info' | 'warning' | undefined {
  const state = managedState(row)
  if (state) return deviceStateTagType(state)
  return !row.enabled ? 'info' : deviceStale.value ? 'warning' : row.online ? undefined : 'danger'
}
function managedStateText(row: GatewayDevice): string {
  const state = managedState(row)
  if (state) return tr(deviceStateI18nKey(state))
  return !row.enabled ? tr('gatewaysView.disable') : deviceStale.value ? tr('gatewaysView.refresh') : row.online ? tr('gatewaysView.online') : tr('gatewaysView.offlineWaiting')
}

// 绝对时间用来对照日志，相对时间用来判断数据是否新鲜（tick 每秒推进）
const lastReadAgo = computed(() => {
  if (!lastRead.value) return ''
  const seconds = Math.floor(Math.max(0, (tick.value - refreshedAt) / 1000))
  if (seconds < 60) return tr('gatewaysView.agoSec', [seconds])
  const minutes = Math.floor(seconds / 60)
  return minutes < 60 ? tr('gatewaysView.agoMin', [minutes]) : tr('gatewaysView.agoHour', [Math.floor(minutes / 60)])
})

// 详情里的设备清单可能很长，加个就地筛选
const deviceKeyword = ref('')
const filteredAssigned = computed(() => {
  const kw = deviceKeyword.value.trim().toLocaleLowerCase()
  if (!kw) return assigned.value
  return assigned.value.filter((d) => `${d.name} ${d.protocol} ${protocolLabel(d.protocol)}`.toLocaleLowerCase().includes(kw))
})
// 只有当前详情网关自己的清单才能上屏，切换网关的瞬间不显示上一台设备。
const visibleAssigned = computed(() => assignedGatewayId.value === detail.value?.id ? filteredAssigned.value : [])
const visibleBatches = computed(() => batchesGatewayId.value === detail.value?.id ? batches.value : [])
const estimatedNow = () => serverAtRead + Math.max(0, tick.value - refreshedAt)
function age(ts?: number | null): string {
  if (!ts || ts <= 0) return ''
  const seconds = Math.floor(Math.max(0, estimatedNow() - ts) / 1000)
  if (seconds < 60) return tr('gatewaysView.agoSec', [seconds])
  const minutes = Math.floor(seconds / 60)
  return minutes < 60 ? tr('gatewaysView.agoMin', [minutes]) : tr('gatewaysView.agoHour', [Math.floor(minutes / 60)])
}
const connected = (gateway: GatewayInfo) => !stale.value && gateway.enabled && gateway.connected && gateway.leaseUntilTs > estimatedNow()
const confirmed = (gateway: GatewayInfo) => connected(gateway) && gateway.appliedRevision === gateway.currentRevision
function connectionLabel(gateway: GatewayInfo): string { return !gateway.enabled ? tr('gatewaysView.disable') : stale.value ? tr('gatewaysView.refresh') : connected(gateway) ? tr('gatewaysView.connected') : tr('gatewaysView.notConnected') }
function connectionType(gateway: GatewayInfo): 'info' | 'warning' | undefined { return !gateway.enabled ? 'info' : stale.value ? 'warning' : connected(gateway) ? undefined : 'warning' }
function configurationLabel(gateway: GatewayInfo): string { return stale.value ? tr('gatewaysView.refresh') : confirmed(gateway) ? tr('gatewaysView.currentConfigConfirmed') : !gateway.appliedRevision ? tr('gatewaysView.notConfirmedYet') : gateway.appliedRevision !== gateway.currentRevision ? tr('gatewaysView.configPendingApply') : tr('gatewaysView.versionMatchesConnectionLost') }
const healthFacetDefs: { key: keyof Omit<GatewayHostHealth, 'observedTs'>; title: string; short: string }[] = [
  { key: 'processAlive', title: 'gatewaysView.facetProcessAlive', short: 'gatewaysView.facetProcessAliveShort' },
  { key: 'configurationUsable', title: 'gatewaysView.facetConfigurationUsable', short: 'gatewaysView.facetConfigurationUsableShort' },
  { key: 'acquisitionValid', title: 'gatewaysView.facetAcquisitionValid', short: 'gatewaysView.facetAcquisitionValidShort' },
  { key: 'uploadSmooth', title: 'gatewaysView.facetUploadSmooth', short: 'gatewaysView.facetUploadSmoothShort' },
  { key: 'commandDispatchAllowed', title: 'gatewaysView.facetCommandDispatchAllowed', short: 'gatewaysView.facetCommandDispatchAllowedShort' }
]
// 五态各自独立展示：进程活着、配置可用、采集有效、上传畅通、允许下发，任何一项不通过都带出自己的原因。
function healthFacets(health: GatewayHostHealth) {
  return healthFacetDefs.map(d => {
    const facet = health[d.key]
    return { key: d.key, title: tr(d.title), short: tr(d.short), ok: facet.ok, detail: facet.detail, type: facet.ok ? ('success' as const) : ('danger' as const) }
  })
}
const rotationActive = (gateway: GatewayInfo) => !!gateway.keyRotation && gateway.keyRotation.phase !== 'none'
function rotationPhaseLabel(phase: GatewayKeyRotationInfo['phase']): string {
  return phase === 'pending' ? tr('gatewaysView.rotationPhasePending') : phase === 'expired' ? tr('gatewaysView.rotationPhaseExpired')
    : phase === 'completed' ? tr('gatewaysView.rotationPhaseCompleted') : tr('gatewaysView.rotationPhaseNone')
}
function rotationType(phase: GatewayKeyRotationInfo['phase']): 'warning' | 'danger' | 'success' | 'info' {
  return phase === 'expired' ? 'danger' : phase === 'pending' ? 'warning' : phase === 'completed' ? 'success' : 'info'
}
async function cancelRotation(gateway: GatewayInfo): Promise<void> {
  if (busy.value) return
  try {
    await ElMessageBox.confirm(tr('gatewaysView.cancelKeyRotationConfirm', [gateway.id, gateway.name]), tr('gatewaysView.cancelKeyRotation'), { type: 'warning', confirmButtonText: tr('gatewaysView.confirmOperation') })
  } catch { return }
  const original = { ...gateway }; begin()
  try {
    await gatewayApi.cancelRotate(original)
    if (alive) { actionError.value = ''; ElMessage.success(tr('gatewaysView.keyRotationCancelled')); await refresh(true) }
  } catch (e) { if (alive) { ElMessage.error(uncertain(e)); await refresh(true) } }
  finally { if (alive) busy.value = false }
}
function time(ts?: number | null): string { return ts && ts > 0 ? formatTime(ts) : tr('gatewaysView.notReported') }
function bytes(value: number): string { return value < 1024 ? `${value} B` : value < 1048576 ? `${(value / 1024).toFixed(1)} KiB` : `${(value / 1048576).toFixed(1)} MiB` }
function percent(value: number): string { return `${(value * 100).toFixed(1)}%` }
function durationText(ms: number): string {
  const total = Math.max(0, Math.round(ms / 1000))
  if (total < 60) return tr('gatewaysView.durationSecond', [total])
  const days = Math.floor(total / 86400), hours = Math.floor(total % 86400 / 3600), minutes = Math.floor(total % 3600 / 60), seconds = total % 60
  const parts: string[] = []
  if (days) parts.push(tr('gatewaysView.durationDay', [days]))
  if (hours) parts.push(tr('gatewaysView.durationHour', [hours]))
  if (minutes && !days) parts.push(tr('gatewaysView.durationMinute', [minutes]))
  if (!days && !hours && !minutes) parts.push(tr('gatewaysView.durationSecond', [seconds]))
  return parts.join(' ')
}
function rate(value: number): string {
  const abs = Math.abs(value)
  const text = abs >= 1048576 ? `${(abs / 1048576).toFixed(2)} MiB/s` : abs >= 1024 ? `${(abs / 1024).toFixed(1)} KiB/s` : `${abs.toFixed(2)} B/s`
  return value < 0 ? `-${text}` : text
}
function capacityLabel(level: GatewayStorageReport['level']): string {
  return level === 'Full' ? tr('gatewaysView.capacityFull') : level === 'Warning' ? tr('gatewaysView.capacityWarning') : tr('gatewaysView.capacityNormal')
}
function capacityType(level: GatewayStorageReport['level']): 'success' | 'warning' | 'danger' {
  return level === 'Full' ? 'danger' : level === 'Warning' ? 'warning' : 'success'
}
function reasonLabel(reason: string): string {
  switch (reason) {
    case 'queue_threshold': return tr('gatewaysView.reasonQueueThreshold')
    case 'offline_duration_low': return tr('gatewaysView.reasonOfflineDurationLow')
    case 'disk_low': return tr('gatewaysView.reasonDiskLow')
    case 'spool_full': return tr('gatewaysView.reasonSpoolFull')
    case 'storage_pause_active': return tr('gatewaysView.reasonStoragePauseActive')
    default: return reason
  }
}
function capacityReasons(report: GatewayStorageReport): string { return report.reasons.map(reasonLabel).join('; ') }
function offlineEstimateLabel(report: GatewayStorageReport): string {
  if (report.estimatedOfflineSeconds == null) return report.netBytesPerSecond <= 0 ? tr('gatewaysView.storageNoGrowth') : '—'
  const limit = report.limitSource === 'disk' ? tr('gatewaysView.storageLimitDisk') : tr('gatewaysView.storageLimitQueue')
  return tr('gatewaysView.storageOfflineFor', [durationText(report.estimatedOfflineSeconds * 1000), limit])
}
function pauseReasonLabel(reason: string): string {
  return reason === 'queue_full' ? tr('gatewaysView.pauseReasonQueueFull')
    : reason === 'storage_error' ? tr('gatewaysView.pauseReasonStorageError') : reason
}
function backfillStateLabel(state: GatewayBackfillProgress['state']): string {
  return state === 'Recovering' ? tr('gatewaysView.backfillStateRecovering')
    : state === 'Completed' ? tr('gatewaysView.backfillStateCompleted')
    : state === 'Waiting' ? tr('gatewaysView.backfillStateWaiting') : tr('gatewaysView.backfillStateIdle')
}
function backfillStateType(state: GatewayBackfillProgress['state']): 'success' | 'warning' | 'info' | undefined {
  return state === 'Recovering' ? undefined : state === 'Completed' ? 'success' : state === 'Waiting' ? 'warning' : 'info'
}
function backfillEtaLabel(progress: GatewayBackfillProgress): string {
  return progress.remainingSeconds == null ? tr('gatewaysView.backfillEtaUnknown')
    : tr('gatewaysView.backfillEtaValue', [durationText(progress.remainingSeconds * 1000)])
}
function backfillBrief(progress: GatewayBackfillProgress): string {
  const eta = progress.remainingSeconds == null ? tr('gatewaysView.backfillEtaUnknown') : durationText(progress.remainingSeconds * 1000)
  if (progress.state === 'Recovering') return tr('gatewaysView.backfillBriefRecovering', [percent(progress.progressRatio), progress.pendingBatches, bytes(progress.pendingBytes), eta])
  if (progress.state === 'Completed') return tr('gatewaysView.backfillBriefCompleted', [progress.recoveredBatches])
  return tr('gatewaysView.backfillBriefWaiting', [progress.pendingBatches, bytes(progress.pendingBytes), eta])
}
function serverLoadLabel(budget: GatewayUploadBudgetStatus): string {
  return budget.centerLoadLevel === 'Overloaded' ? tr('gatewaysView.serverLoadOverloaded')
    : budget.centerLoadLevel === 'Busy' ? tr('gatewaysView.serverLoadBusy') : tr('gatewaysView.serverLoadNormal')
}
function budgetBytes(value: number): string { return value > 0 ? bytes(value) : tr('gatewaysView.uploadBudgetBytesUnlimited') }
function batchStateLabel(trace: GatewayBatchTrace): string {
  return trace.historyCompletedTs != null ? tr('gatewaysView.batchStateCompleted')
    : trace.deadLetteredTs != null ? tr('gatewaysView.batchStateDeadLetter')
    : trace.failure ? tr('gatewaysView.batchStateRetrying') : tr('gatewaysView.batchStateReceived')
}
function batchStateType(trace: GatewayBatchTrace): 'success' | 'danger' | 'warning' | 'info' {
  return trace.historyCompletedTs != null ? 'success' : trace.deadLetteredTs != null ? 'danger' : trace.failure ? 'warning' : 'info'
}
async function loadRecovery(id: number, signal?: AbortSignal): Promise<void> {
  const seq = ++recoverySeq
  recoveryLoading.value = true; recoveryError.value = ''
  try {
    const report = await gatewayApi.recoveryReport(id, signal)
    if (alive && seq === recoverySeq) { recovery.value = report; recoveryGatewayId.value = id; recoveryError.value = '' }
  } catch (e) {
    if (alive && seq === recoverySeq) {
      recovery.value = null; recoveryGatewayId.value = null
      recoveryError.value = errorMessage(e, tr('gatewaysView.recoveryReportFailed'))
    }
  } finally { if (alive && seq === recoverySeq) recoveryLoading.value = false }
}
async function refresh(force = false, background = false): Promise<void> {
  if (!alive || busy.value && !force) return
  const current = ++generation; controller?.abort(); const request = controller = new AbortController()
  if (!background) loading.value = true
  const started = Date.now(), selected = detailId.value
  if (selected !== assignedGatewayId.value) { assigned.value = []; assignedGatewayId.value = null; deviceError.value = ''; deviceReadAt.value = 0 }
  if (selected !== batchesGatewayId.value) { batches.value = []; batchesGatewayId.value = null; batchError.value = '' }
  if (selected !== recoveryGatewayId.value) { recovery.value = null; recoveryGatewayId.value = null; recoveryError.value = '' }
  if (selected && !background) { deviceLoading.value = true; batchLoading.value = true; recoveryLoading.value = true }
  // 网关列表、设备明细、批次与恢复报告各自结算：任何一边失败都不影响另一边已经拿到的结果。
  const listTask = gatewayApi.list(request.signal).then(list => ({ ok: true as const, list }), error => ({ ok: false as const, error }))
  const deviceTask = selected == null ? Promise.resolve(null) : gatewayApi.devices(selected, request.signal)
    .then(devices => ({ ok: true as const, devices }), error => ({ ok: false as const, error }))
  const batchTask = selected == null ? Promise.resolve(null) : gatewayApi.batches(selected, 50, request.signal)
    .then(items => ({ ok: true as const, items }), error => ({ ok: false as const, error }))
  const recoveryTask = selected == null ? Promise.resolve(null) : gatewayApi.recoveryReport(selected, request.signal)
    .then(report => ({ ok: true as const, report }), error => ({ ok: false as const, error }))
  const [listResult, deviceResult, batchResult, recoveryResult] = await Promise.all([listTask, deviceTask, batchTask, recoveryTask])
  if (!alive || current !== generation) return
  if (listResult.ok) {
    rows.value = listResult.list; readError.value = ''; lastRead.value = Date.now(); refreshedAt = Date.now()
    serverAtRead = (listResult.list[0]?.serverTs ?? Date.now()) + Math.max(0, refreshedAt - started)
  } else if (!request.signal.aborted) {
    readError.value = errorMessage(listResult.error, tr('gatewaysView.failedReadGatewayStatus'))
  }
  if (deviceResult && selected === detailId.value) {
    if (deviceResult.ok) {
      assigned.value = deviceResult.devices; assignedGatewayId.value = selected; deviceReadAt.value = Date.now(); deviceError.value = ''
    } else if (!request.signal.aborted) {
      deviceError.value = errorMessage(deviceResult.error, tr('gatewaysView.failedReadDevices'))
      deviceReadAt.value = 0
    }
  }
  if (batchResult && selected === detailId.value) {
    if (batchResult.ok) { batches.value = batchResult.items; batchesGatewayId.value = selected; batchError.value = '' }
    else if (!request.signal.aborted) { batchError.value = errorMessage(batchResult.error, tr('gatewaysView.batchReadFailed')); batchesGatewayId.value = null }
  }
  if (recoveryResult && selected === detailId.value) {
    if (recoveryResult.ok) { recovery.value = recoveryResult.report; recoveryGatewayId.value = selected; recoveryError.value = '' }
    else if (!request.signal.aborted) { recovery.value = null; recoveryGatewayId.value = null; recoveryError.value = errorMessage(recoveryResult.error, tr('gatewaysView.recoveryReportFailed')) }
  }
  if (!background) { loading.value = false; deviceLoading.value = false; batchLoading.value = false; recoveryLoading.value = false }
}
function begin(): void { busy.value = true; generation++; controller?.abort(); loading.value = false; deviceLoading.value = false; batchLoading.value = false; recoveryLoading.value = false; mutationError.value = '' }
function openCreate(): void { editing.value = null; name.value = ''; mutationError.value = ''; editVisible.value = true }
function openEdit(gateway: GatewayInfo): void { editing.value = { ...gateway }; name.value = gateway.name; mutationError.value = ''; editVisible.value = true }
function uncertain(e: unknown): string { return tr('gatewaysView.refreshVerifyActualStateWill', [errorMessage(e)]) }
// 关闭网关编辑弹窗时保留未保存的输入：新建中断或误点遮罩不再直接丢数据。
const editDialog = useEditDialog({
  visible: editVisible,
  saving: busy,
  snapshot: () => JSON.stringify({ id: editing.value?.id ?? null, name: name.value }),
  save: saveName
})
function validKey(id: number, token: string): void { if (!Number.isInteger(id) || id < 1 || typeof token !== 'string' || !/^[A-Za-z0-9_-]{40,256}$/.test(token)) throw new Error(tr('gatewaysView.gatewayKeyInfoReturnedBy')) }
async function saveName(): Promise<void> {
  const value = name.value.trim(); if (!value || value.length > 100 || busy.value) { if (!busy.value) mutationError.value = tr('gatewaysView.gatewayNameMust1100'); return }
  const original = editing.value; begin()
  try {
    if (original) await gatewayApi.update(original, value, original.enabled)
    else { const created = await gatewayApi.create(value); validKey(created.id, created.token); if (alive) { copyError.value = ''; secret.value = { ...created, name: value } } }
    if (alive) { editVisible.value = false; ElMessage.success(original ? tr('gatewaysView.nameSaved') : tr('gatewaysView.gatewayCreated')); await refresh(true) }
  } catch (e) { if (alive) { mutationError.value = uncertain(e); await refresh(true) } }
  finally { if (alive) busy.value = false }
}
const impactVisible = ref(false), impactCommand = ref<'toggle' | 'rotate'>('toggle'), impactTarget = ref<GatewayInfo | null>(null)
const impact = ref<GatewayImpactInfo | null>(null), impactLoading = ref(false), impactError = ref('')
let impactSeq = 0
const impactActiveCount = computed(() => impact.value?.devices.filter(d => d.primary || d.takenOver).length ?? 0)
const impactCriticalNames = computed(() => impact.value?.devices.filter(d => d.critical && (d.primary || d.takenOver)).map(d => d.name).join('、') ?? '')
const impactStandbyCount = computed(() => impact.value?.devices.filter(d => d.standbyConfigured).length ?? 0)
const impactTakenOverCount = computed(() => impact.value?.devices.filter(d => d.takenOver).length ?? 0)
async function loadImpact(): Promise<void> {
  const target = impactTarget.value
  if (!target) return
  const seq = ++impactSeq
  impactLoading.value = true; impactError.value = ''
  try {
    const data = await gatewayApi.impact(target.id)
    if (alive && seq === impactSeq) impact.value = data
  } catch (e) {
    if (alive && seq === impactSeq) { impact.value = null; impactError.value = errorMessage(e, tr('gatewaysView.impactReadFailed')) }
  } finally { if (alive && seq === impactSeq) impactLoading.value = false }
}
function openImpact(gateway: GatewayInfo, command: 'toggle' | 'rotate'): void {
  impactTarget.value = gateway; impactCommand.value = command
  impact.value = null; impactError.value = ''
  impactVisible.value = true
  void loadImpact()
}
async function confirmImpact(): Promise<void> {
  if (!impact.value || !impactTarget.value || impactLoading.value) return
  const target = { ...impactTarget.value }, rotate = impactCommand.value === 'rotate'
  impactVisible.value = false
  await submitChange(target, rotate ? null : false, rotate)
}
async function action(gateway: GatewayInfo, command: unknown): Promise<void> {
  if (busy.value || command !== 'toggle' && command !== 'rotate' && command !== 'release') return
  const original = { ...gateway }
  if (command === 'release') { releaseTarget.value = original; stopped.value = false; mutationError.value = ''; releaseVisible.value = true; return }
  if (command === 'rotate' || original.enabled) { openImpact(original, command === 'rotate' ? 'rotate' : 'toggle'); return }
  try {
    await ElMessageBox.confirm(tr('gatewaysView.gateway', [tr('gatewaysView.enable'), gateway.id, gateway.name, tr('gatewaysView.newControlAcceptedOnlyAfter')]),
      tr('gatewaysView.enableGateway'), { type: 'warning', confirmButtonText: tr('gatewaysView.confirmOperation') })
  } catch { return }
  await submitChange(original, true, false)
}
async function submitChange(original: GatewayInfo, enabled: boolean | null, rotate: boolean): Promise<void> {
  begin(); let submitted = false
  try {
    submitted = true; actionError.value = ''
    if (rotate) { const result = await gatewayApi.rotate(original); validKey(original.id, result.token); if (alive) { copyError.value = ''; secret.value = { id: original.id, name: original.name, token: result.token } } }
    else if (enabled !== null) await gatewayApi.update(original, original.name, enabled)
    if (alive) { actionError.value = ''; ElMessage.success(rotate ? tr('gatewaysView.keyRotatedSaveNewKey') : tr('gatewaysView.gatewaySettingsUpdated')); await refresh(true) }
  } catch (e) { if (alive) { actionError.value = submitted ? uncertain(e) : errorMessage(e, tr('gatewaysView.actionFailed')); await refresh(true) } }
  finally { if (alive) busy.value = false }
}
async function release(): Promise<void> {
  if (!stopped.value || !releaseTarget.value || busy.value) return
  const original = releaseTarget.value; begin()
  try { await gatewayApi.release(original); if (alive) { releaseVisible.value = false; ElMessage.success(tr('gatewaysView.previousSessionReleased')); await refresh(true) } }
  catch (e) { if (alive) { mutationError.value = uncertain(e); await refresh(true) } }
  finally { if (alive) busy.value = false }
}
// 死信：处理失败已被跳过的批次，原始载荷保留在服务端；不查看就删除等于丢掉一段历史数据
const deadLetters = ref<GatewayDeadLetter[]>([]), deadLetterLoading = ref(false), deadLetterError = ref('')
const deadLettersMore = ref(false), deadLettersLoadingOlder = ref(false)
const letterBusy = ref(''), payloadVisible = ref(false), payloadLetter = ref<GatewayDeadLetter | null>(null)
const letterKey = (letter: GatewayDeadLetter) => `${letter.streamId}/${letter.sequence}`
const prettyPayload = computed(() => {
  const raw = payloadLetter.value?.payloadJson
  if (!raw) return '--'
  try { return JSON.stringify(JSON.parse(raw), null, 2) } catch { return raw }
})
let deadLetterSeq = 0

const replayVisible = ref(false), replayTarget = ref<GatewayDeadLetter | null>(null)
const replayPreview = ref<GatewayDeadLetterPreview | null>(null), replayResult = ref<GatewayDeadLetterPreview | null>(null)
const replayLoading = ref(false), replaying = ref(false), replayError = ref('')
let replaySeq = 0
const replayDeviceName = computed(() => {
  const target = replayTarget.value
  return target ? assigned.value.find(d => d.id === target.deviceId)?.name ?? `#${target.deviceId}` : ''
})
function openReplay(letter: GatewayDeadLetter): void {
  replayTarget.value = letter; replayPreview.value = null; replayResult.value = null; replayError.value = ''
  replayVisible.value = true
  void loadReplayPreview()
}
async function loadReplayPreview(): Promise<void> {
  const letter = replayTarget.value
  if (!letter || replaying.value) return
  const seq = ++replaySeq
  replayLoading.value = true; replayError.value = ''
  try {
    const preview = await gatewayApi.previewDeadLetter(letter)
    if (alive && seq === replaySeq) replayPreview.value = preview
  } catch (error) {
    if (alive && seq === replaySeq) { replayPreview.value = null; replayError.value = errorMessage(error, tr('designReview2.deadLetterPreviewFailed')) }
  } finally { if (alive && seq === replaySeq) replayLoading.value = false }
}
async function confirmReplay(): Promise<void> {
  const letter = replayTarget.value, preview = replayPreview.value
  if (!letter || !preview?.canReplay || replaying.value) return
  replaying.value = true
  try {
    const result = await gatewayApi.replayDeadLetter(letter)
    if (alive) { replayResult.value = result; replayPreview.value = result; await loadDeadLetters() }
  } catch (error) {
    if (alive) replayError.value = errorMessage(error, tr('designReview2.deadLetterCannot', ['']))
  } finally { if (alive) replaying.value = false }
}
function resetReplay(): void {
  replayTarget.value = null; replayPreview.value = null; replayResult.value = null; replayError.value = ''
  replayLoading.value = false; replaying.value = false; replaySeq++
}

async function loadDeadLetters(append = false): Promise<void> {
  const id = detailId.value, seq = ++deadLetterSeq
  if (!id) { deadLetters.value = []; deadLettersMore.value = false; return }
  if (append) deadLettersLoadingOlder.value = true
  else deadLetterLoading.value = true
  try {
    const last = append ? deadLetters.value[deadLetters.value.length - 1] : undefined
    const page = await gatewayApi.deadLetters(id, last ? { failedTs: last.failedTs, sequence: last.sequence, streamId: last.streamId } : undefined)
    if (!alive || seq !== deadLetterSeq) return
    const seen = new Set(deadLetters.value.map(letterKey))
    deadLetters.value = append ? [...deadLetters.value, ...page.items.filter(row => !seen.has(letterKey(row)))] : page.items
    deadLettersMore.value = page.moreKnown ? page.more : page.items.length >= 200
    deadLetterError.value = ''
  } catch (e) { if (alive && seq === deadLetterSeq) deadLetterError.value = errorMessage(e, append ? tr('designReview2.loadOlderFailed') : tr('designReview2.deadLetterLoadFailed')) }
  finally { if (alive && seq === deadLetterSeq) { deadLetterLoading.value = false; deadLettersLoadingOlder.value = false } }
}
async function viewDeadLetter(letter: GatewayDeadLetter): Promise<void> {
  if (letterBusy.value) return
  letterBusy.value = letterKey(letter)
  try { payloadLetter.value = await gatewayApi.deadLetter(letter); payloadVisible.value = true; deadLetterError.value = '' }
  catch (e) { deadLetterError.value = errorMessage(e, tr('designReview2.deadLetterLoadFailed')) }
  finally { letterBusy.value = '' }
}
async function discardDeadLetter(letter: GatewayDeadLetter): Promise<void> {
  if (letterBusy.value) return
  try {
    await ElMessageBox.confirm(tr('designReview2.deadLetterDiscardConfirm', [letter.sequence, bytes(letter.payloadBytes)]), tr('designReview2.deadLetterDiscard'),
      { type: 'warning', confirmButtonText: tr('designReview2.deadLetterDiscard') })
  } catch { return }
  letterBusy.value = letterKey(letter)
  try {
    await gatewayApi.discardDeadLetter(letter)
    ElMessage.success(tr('designReview2.deadLetterDiscarded')); deadLetterError.value = ''
    await Promise.all([loadDeadLetters(), refresh(true)])
  } catch (e) { deadLetterError.value = errorMessage(e, tr('gatewaysView.actionFailed')) }
  finally { letterBusy.value = '' }
}
watch(() => [detailId.value, detail.value?.deadLetterBatches ?? 0] as const, ([id, count], previous) => {
  if (!id) { deadLetters.value = []; deadLettersMore.value = false; deadLetterError.value = ''; return }
  if (count > 0 && (id !== previous?.[0] || count !== previous?.[1])) void loadDeadLetters()
})
function openDetails(id: number): void { void router.replace({ query: { ...route.query, gatewayId: String(id) } }) }
function closeDetails(): void { if (detailsVisible.value) return; const query = { ...route.query }; delete query.gatewayId; void router.replace({ query }) }
async function copyKey(): Promise<void> {
  if (!secret.value) return
  copyError.value = ''
  try { await navigator.clipboard.writeText(secret.value.token); ElMessage.success(tr('gatewaysView.keyCopied')) }
  catch { copyError.value = tr('gatewaysView.copyFailedDownloadKeyRecord') }
}
function downloadKey(): void { if (!secret.value) return; downloadBlob(new Blob([JSON.stringify({ gatewayId: secret.value.id, serverUrl: centreUrl, token: secret.value.token }, null, 2)], { type: 'application/json' }), `scada-gateway-${secret.value.id}-key.json`) }
watch(() => route.query.gatewayId, value => { const id = typeof value === 'string' && /^[1-9]\d*$/.test(value) ? Number(value) : null; detailId.value = id; detailsVisible.value = id !== null; void refresh() }, { immediate: true })
watch(() => route.fullPath, () => { secret.value = null })
// 网关状态 5s 兜底轮询；关闭自动刷新、正在加载或有写操作在途时跳过本轮。
usePolling(() => refresh(false, true), 5000, { enabled: () => autoRefresh.value && !loading.value && !busy.value })
onBeforeUnmount(() => { alive = false; generation++; controller?.abort(); secret.value = null })
</script>
<style scoped>
.digest { overflow-wrap: anywhere; font-size: 12px; user-select: all; }
.danger-item { color: var(--el-color-danger); }
.dead-letter { color: var(--el-color-danger); }
.storage-brief { margin-top: 2px; display: flex; flex-wrap: wrap; align-items: center; gap: 4px; }
.storage-split { display: flex; gap: 12px; margin-top: 10px; flex-wrap: wrap; }
.storage-card { flex: 1 1 240px; padding: 8px 12px; border: 1px solid var(--el-border-color-lighter); border-radius: var(--scada-radius-sm); display: flex; flex-direction: column; gap: 2px; }
.health-brief { display: flex; flex-wrap: wrap; gap: 4px; }
.health-grid { display: flex; gap: 8px; flex-wrap: wrap; }
.health-card { flex: 1 1 150px; min-width: 150px; padding: 8px 10px; border: 1px solid var(--el-border-color-lighter); border-radius: var(--scada-radius-sm); display: flex; flex-direction: column; gap: 4px; }
.payload { max-height: 420px; overflow: auto; margin: 12px 0 0; padding: 10px; background: var(--scada-panel-muted); border-radius: var(--scada-radius-sm); font-size: 12px; white-space: pre-wrap; overflow-wrap: anywhere; }
</style>
