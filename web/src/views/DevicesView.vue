<template>
  <div class="page page--fill">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('devicesView.devices') }}</h3>
        <el-button v-if="gatewayFilter !== null" link @click="clearFilter">{{ $t('devicesView.showAllDevices') }}</el-button>
        <span class="spacer" />
        <template v-if="selected.length">
          <el-text data-test="device-batch-count">{{ $t('devicesView.selected', [selected.length]) }}</el-text>
          <el-button data-test="device-batch-enable" :loading="batching" @click="batchSetEnabled(true)">{{ $t('devicesView.batchEnable') }}</el-button>
          <el-button data-test="device-batch-disable" :loading="batching" @click="batchSetEnabled(false)">{{ $t('devicesView.batchDisable') }}</el-button>
          <el-button type="danger" plain data-test="device-batch-delete" :loading="batching" @click="batchDelete">{{ $t('devicesView.batchDelete') }}</el-button>
          <el-button v-if="batching" type="warning" plain :disabled="batchCancel" data-test="device-batch-stop" @click="batchCancel = true">{{ $t('batchUx.stopBatch') }}</el-button>
        </template>
        <el-dropdown v-if="canOpenCertificates" trigger="click" @command="onMoreCommand">
          <el-button data-test="device-more-actions">{{ $t('uxImprove.more') }}<el-icon class="more-caret"><ArrowDown /></el-icon></el-button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item command="certificates" data-test="device-certificates">{{ $t('devicesView.opcUaCertificates') }}</el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
        <el-button data-test="protocol-capabilities-open" @click="openProtocolCapabilities">{{ $t('devicesView.protocolCapabilities') }}</el-button>
        <el-button v-if="configurableAreas.length" type="primary" :icon="Plus" data-test="device-create" @click="openCreate">{{ $t('devicesView.addDevice') }}</el-button>
      </div>
      <form class="catalog-filters" @submit.prevent="applyQuery">
        <el-input v-model="search" clearable :prefix-icon="Search" :placeholder="$t('devicesView.searchPlaceholder')" :aria-label="$t('devicesView.searchPlaceholder')" class="catalog-search" @keydown.enter="onSearchKey" />
        <el-select v-model="filterProtocol" :aria-label="$t('devicesView.protocolFilter')" class="catalog-select" data-test="device-filter-protocol">
          <el-option :label="$t('devicesView.allProtocols')" value="all" />
          <el-option v-for="protocol in protocols" :key="protocol" :label="protocolLabel(protocol)" :value="protocol" />
        </el-select>
        <el-select v-model="filterEnabled" :aria-label="$t('listFilters.status')" class="catalog-select" data-test="device-filter-enabled">
          <el-option :label="$t('listFilters.allStates')" value="all" />
          <el-option :label="$t('listFilters.enabled')" value="enabled" />
          <el-option :label="$t('listFilters.disabled')" value="disabled" />
        </el-select>
        <el-select v-model="filterHealth" :aria-label="$t('devicesView.statusFilter')" class="catalog-select" data-test="device-filter-health">
          <el-option :label="$t('devicesView.allHealth')" value="all" />
          <el-option :label="$t('devicesView.statusOnline')" value="online" />
          <el-option :label="$t('devicesView.statusOffline')" value="offline" />
          <el-option :label="$t('devicesView.statusFault')" value="fault" />
        </el-select>
        <el-button type="primary" :icon="Search" data-test="device-query" @click="applyQuery">{{ $t('configurationUx.query') }}</el-button>
        <el-button v-if="hasFilters" link type="primary" data-test="device-reset-filters" @click="resetFilters">{{ $t('listFilters.clear') }}</el-button>
        <span v-if="healthFilterUnavailable" class="catalog-count" role="status" data-test="device-health-unavailable">
          <el-tag type="warning" size="small">{{ $t('devicesView.healthUnavailable') }}</el-tag>
        </span>
        <span v-else-if="!loading || deviceTotal > 0 || devices.length" class="catalog-count muted" role="status" data-test="device-result-count">{{ $t('listFilters.resultCount', [deviceTotal, scopeTotal]) }}</span>
        <span v-if="filterHealth !== 'all' && !healthFilterUnavailable && healthSampledAt" class="tiny muted" data-test="device-health-sampled-at">{{ $t('devicesView.healthSampledAt', [formatTime(healthSampledAt)]) }}</span>
        <el-tag v-if="healthError && healthById.size" type="warning" size="small" data-test="device-health-stale">{{ $t('devicesView.healthStale') }}</el-tag>
        <el-button :icon="Refresh" :loading="loading" data-test="device-refresh" @click="load">{{ $t('listFilters.refresh') }}</el-button>
        <el-switch v-model="showEngineering" :active-text="$t('ux.tables.engineering')" data-test="device-engineering-columns" />
      </form>
      <el-alert v-if="catalog.pending.value" :title="$t('configurationUx.pendingQuery')" type="info" :closable="false" show-icon data-test="device-query-pending" />
      <p class="tiny muted" role="status" data-test="device-query-context">{{ $t('configurationUx.resultScope', [queryScope, page, deviceTotal]) }}</p>
      <el-alert v-if="batchProgress" :title="batchCancel ? $t('batchUx.stopping') : batchProgress" type="info" :closable="false" show-icon style="margin-bottom: 8px" data-test="device-batch-progress" />
      <PageStatusBar :issues="pageIssues" @action="onStatusAction" />
      <el-alert v-if="gatewayFilter !== null" :title="$t('devicesView.showingDevicesCurrentlyAcquiredBy', [gatewayFilter])" type="info" :closable="false" />
      <el-alert v-if="savedDevice" :title="$t('configurationUx.savedNext', [savedDevice.name])" type="success" :closable="true" data-test="device-saved-next" @close="savedDevice = null">
        <el-button v-if="can(auth.user, 'Control', savedDevice.areaId)" link type="primary" @click="openTest(savedDevice)">{{ $t('configurationUx.testConnection') }}</el-button>
        <el-button link @click="router.push({ path: '/config/tags', query: { deviceId: String(savedDevice.id) } })">{{ $t('configurationUx.addTags') }}</el-button>
      </el-alert>
      <el-table ref="tableRef" v-loading="loading" :data="devices" :default-sort="{ prop: sortKey, order: sortOrder }" size="small" height="100%" row-key="id" class="engineering-table" data-test="devices-table" @selection-change="onSelect" @sort-change="onSortChange">
        <template #empty>
          <PageState v-if="loadError" state="error" :description="loadError" :retry-text="$t('common.retry')" compact @retry="load()" />
          <PageState v-else-if="healthFilterUnavailable" state="error" :description="$t('devicesView.healthUnavailable')" :retry-text="$t('common.retry')" compact @retry="retryHealthFilter" />
          <PageState v-else-if="hasFilters" state="empty" :description="$t('listFilters.noMatches')" compact>
            <el-button link type="primary" @click="resetFilters">{{ $t('listFilters.clear') }}</el-button>
          </PageState>
          <PageState v-else state="empty" :description="$t('devicesView.noDevices')" compact />
        </template>
        <el-table-column type="selection" width="48" :selectable="canConfigureDevice" />
        <el-table-column v-if="showEngineering" prop="id" label="ID" width="60" sortable="custom" show-overflow-tooltip />
        <el-table-column prop="name" :label="$t('devicesView.name')" min-width="150" sortable="custom" show-overflow-tooltip>
          <template #default="{ row }">
            <div>{{ row.name }} <el-tag v-if="row.simulationEnabled" type="warning" size="small" data-test="device-simulation-badge">{{ $t('simulation.badge') }}</el-tag>
              <el-tag v-if="row.channelId != null" type="info" size="small" data-test="device-channel-badge">{{ channelName(row.channelId) }}</el-tag>
            </div>
            <router-link v-if="canConfigureDevice(row)" :to="{ path: '/config/tags', query: { deviceId: String(row.id) } }" class="tiny" data-test="device-tags">{{ $t('devicesView.viewTags') }}</router-link>
          </template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.area')" width="90" show-overflow-tooltip><template #default="{ row }">{{ areaName(row.areaId) }}</template></el-table-column>
        <el-table-column :label="$t('devicesView.protocol')" min-width="100" show-overflow-tooltip><template #default="{ row }">{{ protocolLabel(row.protocol) }}</template></el-table-column>
        <el-table-column :label="$t('devicesView.collectionSite')" width="130" show-overflow-tooltip data-test="device-active-gateway"><template #default="{ row }">
          <router-link v-if="displayGatewayId(row) !== null && globalConfigure" :to="{ path: '/config/gateways', query: { gatewayId: String(displayGatewayId(row)) } }">{{ $t('devicesView.gateway', [displayGatewayId(row)]) }}</router-link>
          <span v-else-if="displayGatewayId(row) !== null">{{ $t('devicesView.gateway', [displayGatewayId(row)]) }}</span>
          <span v-else>{{ $t('devicesView.centerLocal') }}</span>
          <el-tag v-if="row.configuredStandby || isConfiguredStandby(row)" size="small" type="warning" style="margin-left: 4px">{{ $t('devicesView.configuredStandby') }}</el-tag>
        </template></el-table-column>
        <el-table-column :label="$t('devicesView.address')" min-width="130" show-overflow-tooltip>
          <template #default="{ row }">{{ activeEndpointText(row) }}</template>
        </el-table-column>
        <el-table-column v-if="showEngineering" prop="stationNumber" :label="$t('devicesView.stationNumber')" width="70" sortable="custom" show-overflow-tooltip />
        <el-table-column v-if="showEngineering" prop="byteOrder" :label="$t('devicesView.byteOrder')" width="90" show-overflow-tooltip />
        <el-table-column v-if="showEngineering" prop="pollIntervalMs" :label="$t('devicesView.collectionPeriod')" width="95" sortable="custom" show-overflow-tooltip>
          <template #default="{ row }">{{ row.pollIntervalMs }} ms</template>
        </el-table-column>
        <el-table-column v-if="showEngineering" prop="timeoutMs" :label="$t('devicesView.timeout')" width="80" show-overflow-tooltip>
          <template #default="{ row }">{{ row.timeoutMs }} ms</template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.runtimeStatus')" width="110" data-test="device-health-column">
          <template #default="{ row }">
            <el-tooltip :content="healthTooltip(row)" placement="top">
              <el-tag :class="{ 'tag-quiet': deviceHealthKind(row.id) === 'online' }" :type="healthTagType(row.id)" size="small" :data-test="`device-health-${row.id}`">{{ healthLabel(row.id) }}</el-tag>
            </el-tooltip>
          </template>
        </el-table-column>
        <el-table-column v-if="showPathColumn" :label="$t('devicesView.activePath')" min-width="260" data-test="device-acquisition-path">
          <template #default="{ row }">
            <div v-if="hasRedundantPath(row)">
              <el-tag size="small" :type="activePathKind(row) === 'Standby' ? 'warning' : 'success'">{{ activePathLabel(row) }}</el-tag>
              <el-tag v-if="acquisitionByDevice[row.id]?.manualLock" size="small" type="danger" data-test="device-path-locked">{{ $t('devicesView.pathLocked') }}</el-tag>
              <div v-if="pathChangeText(row)" class="tiny muted" data-test="device-path-reason">{{ pathChangeText(row) }}</div>
              <div v-if="lastSwitchText(row)" class="tiny muted" data-test="device-path-last-switch">{{ lastSwitchText(row) }}</div>
              <div v-if="firstFrameText(row)" class="tiny muted" data-test="device-path-first-frame">{{ firstFrameText(row) }}</div>
              <div v-if="switchbackText(row)" class="tiny muted" data-test="device-path-switchback">{{ switchbackText(row) }}</div>
              <el-button
                v-for="path in switchablePaths(row)" :key="path.pathId" link :type="path.sortOrder === 0 ? 'primary' : 'warning'"
                :disabled="!!acquisitionError" :loading="switchingPath === row.id"
                :data-test="path.sortOrder === 0 ? 'device-switch-primary' : `device-switch-standby-${path.sortOrder}`"
                @click="switchAcquisition(row, path.pathId < 0 ? 'Standby' : path.pathId)">{{ path.sortOrder === 0 ? $t('devicesView.switchToPrimary') : $t('devicesView.switchToStandbyN', [path.sortOrder]) }}</el-button>
              <el-button
                v-if="!acquisitionError && activePathKind(row) === 'Standby' && acquisitionByDevice[row.id]?.manualLock" link
                :disabled="!!acquisitionError" :loading="switchingPath === row.id" data-test="device-resume-auto"
                @click="resumeAcquisitionAuto(row)">{{ $t('devicesView.resumeAuto') }}</el-button>
            </div>
            <span v-else class="muted">—</span>
          </template>
        </el-table-column>
        <el-table-column v-if="showEngineering" :label="$t('devicesView.lastPoll')" width="150" show-overflow-tooltip>
          <template #default="{ row }">{{ deviceHealth(row.id)?.lastPollTs ? formatTime(deviceHealth(row.id)!.lastPollTs) : '--' }}</template>
        </el-table-column>
        <el-table-column v-if="showEngineering" :label="$t('devicesView.commFailures')" width="100" show-overflow-tooltip>
          <template #default="{ row }">{{ deviceHealth(row.id)?.commFailures ?? '--' }}</template>
        </el-table-column>
        <el-table-column v-if="showEngineering" :label="$t('devicesView.lastError')" min-width="200" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag v-if="deviceHealth(row.id)?.error && deviceHealth(row.id)?.errorCause !== 'none'" size="small" class="cause-tag" :type="errorCauseTagType(deviceHealth(row.id)?.errorCause)" data-test="device-error-cause">
              {{ errorCauseLabel(deviceHealth(row.id)?.errorCause) }}
            </el-tag>
            {{ deviceHealth(row.id)?.error || '—' }}
          </template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.enable')" width="80" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'" size="small">{{ row.enabled ? $t('devicesView.enable') : $t('devicesView.disable') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.actions')" width="220" fixed="right">
          <template #default="{ row }"><div class="engineering-actions">
            <el-button link type="primary" :disabled="!can(auth.user, 'Configure', row.areaId)" @click="openEdit(row)">{{ $t('devicesView.edit') }}</el-button>
            <el-button link :disabled="!can(auth.user, 'Control', row.areaId)" @click="openTest(row)">{{ $t('devicesView.testConnection') }}</el-button>
            <el-dropdown trigger="click">
              <el-button link data-test="device-more">{{ $t('ux.tables.more') }}</el-button>
              <template #dropdown><el-dropdown-menu>
                <el-dropdown-item v-if="driverSupportsDiagnostics(row.protocol)" @click="diagnosticDevice = row; diagnosticsVisible = true">{{ $t('devicesView.collectionDiagnostics') }}</el-dropdown-item>
                <el-dropdown-item v-if="row.simulationEnabled && driverSupportsSimulation(row.protocol)" :disabled="!can(auth.user, 'Control', row.areaId)" data-test="device-simulation-open" @click="openSimulation(row)">{{ $t('simulation.open') }}</el-dropdown-item>
                <el-dropdown-item v-if="row.protocol === 'OpcUa'" :disabled="!canConfigureDevice(row)" @click="openBrowse(row)">{{ $t('devicesView.browseVariables') }}</el-dropdown-item>
                <el-dropdown-item :disabled="!canConfigureDevice(row)" data-test="device-copy" @click="openCopy(row)">{{ $t('devicesView.copy') }}</el-dropdown-item>
                <el-dropdown-item v-if="globalConfigure" data-test="device-assign" @click="openAssignment(row.id)">{{ $t('devicesView.changeCollectionSite') }}</el-dropdown-item>
                <el-dropdown-item divided :disabled="!canConfigureDevice(row)" data-test="device-delete" @click="remove(row)">{{ $t('devicesView.delete') }}</el-dropdown-item>
              </el-dropdown-menu></template>
            </el-dropdown>
          </div></template>
        </el-table-column>
      </el-table>
      <el-pagination :current-page="page" :page-size="PAGE_SIZE" :total="deviceTotal" :pager-count="5" layout="total, prev, pager, next" hide-on-single-page data-test="device-pagination" @update:current-page="page = $event" @current-change="onPageChange" />
    </div>

    <DeviceFormDialog ref="formDialog" :areas="configurableAreas" :channels="channels" :channels-error="channelsError" @saved="onFormSaved" />
    <DeviceTestDialog ref="testDialog" :can-open-certificates="canOpenCertificates" @diagnose="openDiagnostics" @certificates="certificatesVisible = true" />
    <OpcCertificatesDialog v-model="certificatesVisible" :devices="certificateDevices" :include-center="globalConfigure" />
    <SimulationDialog v-model="simulationVisible" :device="simulationDevice" />
    <GatewayAssignmentDialog v-if="assignmentDeviceId" v-model="assignmentVisible" :device-id="assignmentDeviceId" :suggested-gateway-id="assignmentSuggested" @changed="load" />
    <CollectorDiagnosticsDialog v-if="diagnosticDevice" v-model="diagnosticsVisible" :device="diagnosticDevice" />
    <OpcBrowserDialog v-if="browseDevice" v-model="browseVisible" :device="browseDevice" @imported="load" />
    <el-dialog v-model="capabilitiesVisible" :title="$t('devicesView.protocolCapabilities')" width="min(1340px, 96vw)" top="8vh" data-test="protocol-capabilities-dialog">
      <el-alert v-if="protocolCapabilityError" :title="$t('devicesView.protocolCapabilitiesUnavailable')" type="warning" :closable="false" show-icon style="margin-bottom: 8px" />
      <p class="tiny muted">{{ $t('devicesView.protocolCapabilitiesHint') }}</p>
      <p class="tiny muted" data-test="driver-capabilities-hint">{{ $t('devicesView.driverCapabilitiesHint') }}</p>
      <el-table v-loading="protocolCapabilityLoading" :data="protocolCapabilities" size="small" max-height="60vh" data-test="protocol-capabilities-table">
        <el-table-column :label="$t('devicesView.protocol')" min-width="140" fixed="left">
          <template #default="{ row }">{{ protocolLabel(row.protocol) }}</template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityConfigurable')" width="110">
          <template #default="{ row }">
            <el-tag :type="row.configurable ? 'success' : 'info'" size="small">{{ row.configurable ? $t('devicesView.capabilityConfigurable') : $t('devicesView.capabilityNotConfigurable') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityDriverInstalled')" min-width="140">
          <template #default="{ row }">
            <el-tag :type="row.driverInstalled ? 'success' : 'danger'" size="small">{{ row.driverInstalled ? $t('devicesView.capabilityDriverInstalled') : $t('devicesView.capabilityDriverMissing') }}</el-tag>
            <span v-if="row.driverName" class="tiny muted" style="margin-left: 6px">{{ row.driverName }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityOnlineVerified')" min-width="170">
          <template #default="{ row }">
            <el-tag :type="row.onlineVerified ? 'success' : 'warning'" size="small">{{ row.onlineVerified ? $t('devicesView.capabilityVerified') : $t('devicesView.capabilityNotVerified') }}</el-tag>
            <span v-if="row.onlineVerified" class="tiny muted" style="margin-left: 6px">{{ $t('devicesView.capabilityVerifiedCount', [row.verifiedDeviceCount, row.deviceCount]) }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityBatchRead')" width="72" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsBatchRead')" :data-test="`cap-${row.protocol}-batch-read`">{{ capabilitySymbol(row, 'supportsBatchRead') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityBatchWrite')" width="72" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsBatchWrite')" :data-test="`cap-${row.protocol}-batch-write`">{{ capabilitySymbol(row, 'supportsBatchWrite') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilitySubscription')" width="62" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsSubscription')" :data-test="`cap-${row.protocol}-subscription`">{{ capabilitySymbol(row, 'supportsSubscription') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityTimestamp')" width="62" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsTimestamp')" :data-test="`cap-${row.protocol}-timestamp`">{{ capabilitySymbol(row, 'supportsTimestamp') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityQualityCode')" width="62" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsQualityCode')" :data-test="`cap-${row.protocol}-quality`">{{ capabilitySymbol(row, 'supportsQualityCode') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityReconnect')" width="82" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsReconnect')" :data-test="`cap-${row.protocol}-reconnect`">{{ capabilitySymbol(row, 'supportsReconnect') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilitySimulation')" width="62" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsSimulation')" :data-test="`cap-${row.protocol}-simulation`">{{ capabilitySymbol(row, 'supportsSimulation') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.capabilityDiagnostics')" width="62" align="center">
          <template #default="{ row }"><span :class="capabilityClass(row, 'supportsDiagnostics')" :data-test="`cap-${row.protocol}-diagnostics`">{{ capabilitySymbol(row, 'supportsDiagnostics') }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.maxAddressRange')" width="105" align="right">
          <template #default="{ row }"><span :data-test="`cap-${row.protocol}-max-address`">{{ row.capabilities?.maxAddressRange ? row.capabilities.maxAddressRange : '—' }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.maxBatchPoints')" width="105" align="right">
          <template #default="{ row }"><span :data-test="`cap-${row.protocol}-max-batch`">{{ row.capabilities?.maxBatchPoints ?? '—' }}</span></template>
        </el-table-column>
        <el-table-column :label="$t('devicesView.recommendedScanPeriod')" width="120" align="right">
          <template #default="{ row }"><span :data-test="`cap-${row.protocol}-recommended-period`">{{ row.capabilities?.recommendedScanPeriodMs ? `${row.capabilities.recommendedScanPeriodMs} ms` : '—' }}</span></template>
        </el-table-column>
      </el-table>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, toRefs, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox, type TableInstance } from 'element-plus'
import { ArrowDown, Plus, Refresh, Search } from '@element-plus/icons-vue'
import { areaApi, deviceApi, healthApi } from '../api'
import { channelApi, type ChannelInfo } from '../api/channels'
import { useAuthStore } from '../stores/auth'
import { errorMessage } from '../api/http'
import type { AcquisitionValueSnapshot, Area, Device, DeviceDeleteBlocker, DeviceDeleteImpact, DeviceStatus } from '../types'
import { errorCauseLabel, errorCauseTagType } from '../errorCause'
import { can, canGlobal } from '../access/policies'
import { protocolLabel, protocolCapabilities, protocolCapabilityError, protocolCapabilityLoading, protocolCapabilitiesOf, refreshProtocolCapabilities, type ProtocolCapability } from '../protocols'
import OpcCertificatesDialog from '../components/OpcCertificatesDialog.vue'
import { opcApi } from '../api/opc'
import { summarizeCertificateExpiry } from '../composables/opcCertificateExpiry'
import OpcBrowserDialog from '../components/OpcBrowserDialog.vue'
import CollectorDiagnosticsDialog from '../components/CollectorDiagnosticsDialog.vue'
import GatewayAssignmentDialog from '../components/GatewayAssignmentDialog.vue'
import SimulationDialog from '../components/SimulationDialog.vue'
import DeviceFormDialog from '../components/devices/DeviceFormDialog.vue'
import PageState from '../components/PageState.vue'
import DeviceTestDialog from '../components/devices/DeviceTestDialog.vue'
import { tr } from '../i18n'
import { formatTime } from '../utils'
import { usePolling } from '../composables/usePolling'
import {
  deviceRuntimeKind,
  deviceStateI18nKey,
  deviceStateOf,
  deviceStateTagType,
  type DeviceRuntimeKind
} from '../composables/deviceRuntimeStatus'
import { runBatch, summarizeBatch } from '../composables/batchRunner'
import { useCatalogQuery } from '../composables/useCatalogQuery'
import { positiveQueryId } from '../nav/query'
import PageStatusBar, { type PageIssue } from '../components/PageStatusBar.vue'

const devices = ref<Device[]>([])
const deviceTotal = ref(0)
const scopeTotal = ref(0)
const protocolNames = ref<string[]>([])
const certificateList = ref<Device[]>([])
const route = useRoute(), router = useRouter()
const auth = useAuthStore()
const globalConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const areas = ref<Area[]>([])
const areasError = ref('')
// 通道是全局对象，只有全局配置权限能改；没有权限的用户只能沿用设备上已下发的端点。
const channels = ref<ChannelInfo[]>([])
const channelsError = ref('')
const configurableAreas = computed(() => areas.value.filter(a => can(auth.user, 'Configure', a.id)))
function canConfigureDevice(row: Device): boolean { return can(auth.user, 'Configure', row.areaId) }
type CapabilityFlagKey = 'supportsBatchRead' | 'supportsBatchWrite' | 'supportsSubscription' | 'supportsTimestamp' | 'supportsQualityCode' | 'supportsReconnect' | 'supportsSimulation' | 'supportsDiagnostics'
function capabilitySymbol(row: ProtocolCapability, key: CapabilityFlagKey): string {
  const value = row.capabilities?.[key]
  return value === undefined ? '—' : value ? '✓' : '—'
}
function capabilityClass(row: ProtocolCapability, key: CapabilityFlagKey): string {
  return row.capabilities?.[key] ? 'capability-yes' : 'capability-no'
}
function driverSupportsDiagnostics(protocol: string): boolean {
  return protocolCapabilitiesOf(protocol)?.supportsDiagnostics !== false
}
function driverSupportsSimulation(protocol: string): boolean {
  return protocolCapabilitiesOf(protocol)?.supportsSimulation !== false
}
const certificateDevices = computed(() => certificateList.value.filter(d => can(auth.user, 'Configure', d.areaId)))
function areaName(id?: number): string { return areas.value.find(a => a.id === id)?.name ?? (id ? `#${id}` : '-') }
const gatewayFilter = computed(() => typeof route.query.gatewayId === 'string' && /^[1-9]\d*$/.test(route.query.gatewayId) ? Number(route.query.gatewayId) : null)
function displayGatewayId(device: Device): number | null {
  if (device.activeGatewayId !== undefined) return device.activeGatewayId
  return acquisitionByDevice.value[device.id]?.activeGatewayId ?? device.gatewayId
}
function isConfiguredStandby(device: Device): boolean {
  if (gatewayFilter.value == null) return !!device.configuredStandby
  return displayGatewayId(device) === gatewayFilter.value && device.gatewayId !== gatewayFilter.value
}
const catalog = useCatalogQuery({ search: '', protocol: 'all', enabled: 'all' })
const { search, protocol: filterProtocol, enabled: filterEnabled } = toRefs(catalog.draft)
const filterHealth = ref<'all' | DeviceRuntimeKind>('all')
const healthById = ref(new Map<number, DeviceStatus>())
const healthError = ref('')
// 最近一次健康快照的成功时间：刷新失败时用它标注“上次在线 · 14:32”，不能继续假装在线。
const healthSampledAt = ref(0)
const healthUnavailable = computed(() => !!healthError.value && healthById.value.size === 0)
const healthFilterUnavailable = computed(() => filterHealth.value !== 'all' && healthUnavailable.value)
const showEngineering = ref(false)
const protocols = computed(() => {
  const source = protocolNames.value.length ? protocolNames.value : devices.value.map(device => device.protocol)
  return [...new Set(source)].sort((a, b) => protocolLabel(a).localeCompare(protocolLabel(b)))
})
const canOpenCertificates = computed(() => globalConfigure.value
  || (protocols.value.includes('OpcUa') && configurableAreas.value.length > 0)
  || devices.value.some(d => d.protocol === 'OpcUa' && d.gatewayId != null && canConfigureDevice(d))
  || certificateDevices.value.some(d => d.protocol === 'OpcUa' && d.gatewayId != null))
const hasFilters = computed(() => catalog.pending.value || !!catalog.applied.value.search || catalog.applied.value.protocol !== 'all' || catalog.applied.value.enabled !== 'all' || filterHealth.value !== 'all')
const queryScope = computed(() => [
  catalog.applied.value.search,
  catalog.applied.value.protocol !== 'all' ? protocolLabel(catalog.applied.value.protocol) : '',
  catalog.applied.value.enabled !== 'all' ? tr(catalog.applied.value.enabled === 'enabled' ? 'listFilters.enabled' : 'listFilters.disabled') : '',
  filterHealth.value !== 'all' ? tr(`devicesView.status${filterHealth.value[0].toUpperCase()}${filterHealth.value.slice(1)}`) : '',
  gatewayFilter.value ? tr('devicesView.gateway', [gatewayFilter.value]) : ''
].filter(Boolean).join(' · ') || tr('configurationUx.all'))
const tableRef = ref<TableInstance>()
const PAGE_SIZE = 100
const page = computed({
  get: () => catalog.page.value,
  set: value => { catalog.page.value = value }
})
const sortKey = computed(() => (['id', 'name', 'stationNumber', 'pollIntervalMs', 'timeoutMs'] as const).find(key => key === route.query.sort) ?? '')
const sortOrder = computed(() => route.query.order === 'ascending' || route.query.order === 'descending' ? route.query.order : null)
function onPageChange(): void { selected.value = []; tableRef.value?.clearSelection() }
function onSortChange({ prop, order }: { prop: string; order: 'ascending' | 'descending' | null }): void {
  void router.replace({ query: { ...route.query, sort: order ? prop : undefined, order: order ?? undefined, page: undefined } })
  onPageChange()
}
async function applyQuery(): Promise<void> { await catalog.apply(); onPageChange() }
function onSearchKey(event: KeyboardEvent): void {
  event.preventDefault()
  if (!event.isComposing && event.keyCode !== 229) void applyQuery()
}
async function resetFilters(): Promise<void> { filterHealth.value = 'all'; await catalog.apply(true); onPageChange() }
watch([() => JSON.stringify(catalog.applied.value), () => catalog.page.value, sortKey, sortOrder, gatewayFilter, filterHealth], () => { onPageChange(); void loadDevices() })
const assignmentDeviceId = ref<number | null>(null), assignmentVisible = ref(false), assignmentSuggested = ref<number | undefined>()
function clearFilter(): void { const query = { ...route.query }; delete query.gatewayId; void router.replace({ query }) }
function openAssignment(id: number, suggested?: number): void { assignmentDeviceId.value = id; assignmentSuggested.value = suggested; assignmentVisible.value = true }
const acquisitionByDevice = ref<Record<number, import('../types').DeviceAcquisitionInfo>>({})
const switchingPath = ref<number | null>(null)
const acquisitionError = ref('')
async function loadAcquisition(): Promise<void> {
  try {
    const rows = await deviceApi.acquisition()
    acquisitionByDevice.value = Object.fromEntries(rows.map(r => [r.deviceId, r]))
    acquisitionError.value = ''
  } catch (error) {
    acquisitionError.value = errorMessage(error, tr('devicesView.acquisitionLoadFailed'))
  }
}
// 同总线设备由服务端按主/备路径通道完整计算；查询失败必须中止切换，不能拿当前页的部分名单去确认。
async function busPeerNames(device: Device): Promise<string[] | null> {
  try {
    return (await deviceApi.busPeers(device.id)).map(peer => peer.name)
  } catch {
    return null
  }
}

function acquisitionOf(device: Device) { return acquisitionByDevice.value[device.id] }
function hasRedundantPath(device: Device): boolean {
  const acq = acquisitionOf(device)
  return !!acq && (acq.hasStandby || (acq.paths?.length ?? 0) > 1 || acq.activePath === 'Standby' || (acq.activePathId ?? 0) !== 0)
}
// 没有任何备用采集路径时整列都是“—”，直接隐藏，让设备名称和状态靠前。
const showPathColumn = computed(() => devices.value.some(hasRedundantPath))
function activePathKind(device: Device): 'Primary' | 'Standby' {
  const acq = acquisitionOf(device)
  if ((acq?.activePathId ?? 0) !== 0 || acq?.activePath === 'Standby') return 'Standby'
  return 'Primary'
}
function activePathLabel(device: Device): string {
  const acq = acquisitionOf(device)
  const current = acq?.paths?.find(path => path.active) ?? acq?.paths?.find(path => path.pathId === (acq?.activePathId ?? 0))
  if (current && current.sortOrder > 0) return tr('devicesView.pathStandbyN', [current.sortOrder])
  return activePathKind(device) === 'Standby' ? tr('devicesView.pathStandby') : tr('devicesView.pathPrimary')
}
function switchablePaths(device: Device) {
  const acq = acquisitionOf(device)
  const paths = acq?.paths?.filter(path => path.enabled) ?? []
  if (paths.length) return paths.filter(path => !path.active)
  if (acq?.hasStandby && acq.activePath !== 'Standby') return [{ pathId: -1, sortOrder: 1, enabled: true, active: false, isLocal: false, gatewayId: null, channelId: null, host: null, port: null, serialPort: null }]
  if (acq?.activePath === 'Standby') return [{ pathId: 0, sortOrder: 0, enabled: true, active: false, isLocal: false, gatewayId: null, channelId: null, host: null, port: null, serialPort: null }]
  return []
}
async function confirmPathChange(device: Device, path: 'Primary' | 'Standby' | 'auto' | number): Promise<boolean> {
  let peers: string[] | null = null
  while (peers === null) {
    peers = await busPeerNames(device)
    if (peers !== null) break
    try {
      await ElMessageBox.confirm(tr('devicesView.busPeersUnavailable'), tr('devicesView.busPeersUnavailableTitle'), {
        type: 'error',
        confirmButtonText: tr('common.retry'),
        cancelButtonText: tr('devicesView.cancel')
      })
    } catch { return false }
  }
  const lines: string[] = []
  if (path === 'auto') lines.push(tr('devicesView.resumeAutoConfirm'))
  else if (path === 'Primary' || path === 0) lines.push(tr('devicesView.switchPrimaryConfirm'))
  else if (typeof path === 'number') lines.push(tr('devicesView.switchStandbyNConfirm', [standbyOrder(device, path)]))
  else lines.push(tr('devicesView.switchStandbyConfirm'))
  if (peers.length) lines.push(tr('devicesView.switchSharedBusConfirm', [peers.join('、')]))
  try {
    await ElMessageBox.confirm(lines.join('\n\n'), tr('devicesView.switchConfirmTitle', [device.name]), {
      type: 'warning',
      confirmButtonText: path === 'auto' ? tr('devicesView.resumeAuto') : (path === 'Primary' || path === 0) ? tr('devicesView.switchToPrimary') : typeof path === 'number' ? tr('devicesView.switchToStandbyN', [standbyOrder(device, path)]) : tr('devicesView.switchToStandby'),
      cancelButtonText: tr('devicesView.cancel')
    })
    return true
  } catch { return false }
}
function pathChangeText(device: Device): string {
  const acq = acquisitionByDevice.value[device.id]
  if (!acq) return ''
  const parts = [acq.reason, acq.changedBy, acq.changedTs ? formatTime(acq.changedTs) : ''].filter(Boolean)
  return parts.join(' · ')
}
function snapshotValueText(snapshot: AcquisitionValueSnapshot): string {
  const text = snapshot.text ?? String(snapshot.value)
  return `${snapshot.name} ${text}${snapshot.unit ?? ''}`
}
// 切换证据：旧路径最后有效值、新路径首帧、回切条件——只看设备这一行就能回答“切前是什么值、接管多快、什么条件才切回”。
function lastSwitchText(device: Device): string {
  const evidence = acquisitionOf(device)?.lastSwitch
  if (!evidence) return ''
  const last = evidence.oldPathLastValid
  const old = !last
    ? tr('devicesView.lastSwitchOldUnknown')
    : last.goodCount > 0 && last.values.length
      ? tr('devicesView.lastSwitchOldValue', [last.values.slice(0, 2).map(snapshotValueText).join('、'), formatTime(last.lastGoodTs ?? 0), last.goodCount, last.totalCount])
      : tr('devicesView.lastSwitchOldNone', [last.goodCount, last.totalCount])
  return tr('devicesView.lastSwitchLine', [evidence.fromLabel, evidence.toLabel, old])
}
function firstFrameText(device: Device): string {
  const evidence = acquisitionOf(device)?.lastSwitch
  if (!evidence) return ''
  const frame = evidence.newPathFirstFrame
  return frame
    ? tr('devicesView.firstFrameLine', [frame.latencyMs, frame.values.length ? snapshotValueText(frame.values[0]) : '', frame.goodCount, frame.totalCount])
    : tr('devicesView.firstFrameWaiting')
}
function switchbackText(device: Device): string {
  const condition = acquisitionOf(device)?.switchback
  if (!condition) return ''
  if (condition.onPrimary) return tr('devicesView.switchbackOnPrimary')
  if (condition.manualLock) return tr('devicesView.switchbackManualLock')
  if (condition.blockedByLocalCollection) return tr('devicesView.switchbackLocalDisabled')
  if (condition.primaryHealthySince === null || condition.eligibleAtTs === null) return tr('devicesView.switchbackWaitingPrimary', [condition.holdMs])
  return tr('devicesView.switchbackEligibleAt', [formatTime(condition.eligibleAtTs), condition.holdMs])
}
function activeEndpointText(device: Device): string {
  const acq = acquisitionByDevice.value[device.id]
  if (!acq || (!acq.hasStandby && acq.activePath !== 'Standby')) return endpointText(device)
  const rtu = ['ModbusRtu', 'ModbusAscii'].includes(device.protocol) || (softElementProtocol(device.protocol) && /"transport"\s*:\s*"Rtu"/i.test(device.protocolOptions ?? ''))
  const serial = acq.activeSerialPort || device.serialPort
  const host = acq.activeHost || device.host
  const port = acq.activePort ?? device.port
  const address = rtu ? `${serial} · ${device.baudRate}` : `${host}:${port}`
  const path = activePathLabel(device)
  return `${address}（${path}）`
}
function standbyOrder(device: Device, pathId: number): number {
  return acquisitionOf(device)?.paths?.find(path => path.pathId === pathId)?.sortOrder ?? 1
}
async function switchAcquisition(device: Device, path: 'Primary' | 'Standby' | number): Promise<void> {
  if (acquisitionError.value) return
  if (!await confirmPathChange(device, path)) return
  switchingPath.value = device.id
  try {
    await deviceApi.switchAcquisitionPath(device.id, typeof path === 'number' ? { pathId: path } : path)
    await loadAcquisition()
    const toPrimary = path === 'Primary' || path === 0
    ElMessage.success(toPrimary ? tr('devicesView.switchSuccessPrimary') : typeof path === 'number' ? tr('devicesView.switchSuccessStandbyN', [standbyOrder(device, path)]) : tr('devicesView.switchSuccessStandby'))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('devicesView.switchFailed')))
  } finally { switchingPath.value = null }
}
async function resumeAcquisitionAuto(device: Device): Promise<void> {
  if (acquisitionError.value) return
  if (!await confirmPathChange(device, 'auto')) return
  switchingPath.value = device.id
  try {
    await deviceApi.resumeAcquisitionAuto(device.id)
    await loadAcquisition()
    ElMessage.success(tr('devicesView.resumeAutoSuccess'))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('devicesView.resumeAutoFailed')))
  } finally { switchingPath.value = null }
}
const loading = ref(false)
const loadError = ref('')
const actionError = ref('')
// 设备、区域与操作错误统一走状态条，避免三条 alert 依次把表格推下去。
const pageIssues = computed<PageIssue[]>(() => {
  const issues: PageIssue[] = []
  if (loadError.value) issues.push({ id: 'load', test: 'devices-load-error', level: 'error', message: loadError.value, detail: tr('configurationUx.loadHelp'), action: tr('common.retry'), actionTest: 'devices-load-retry' })
  if (areasError.value) issues.push({ id: 'areas', test: 'devices-areas-error', level: 'warning', message: areasError.value, action: tr('common.retry'), actionTest: 'devices-areas-retry' })
  if (channelsError.value) issues.push({ id: 'channels', test: 'devices-channels-error', level: 'warning', message: channelsError.value, action: tr('common.retry'), actionTest: 'devices-channels-retry' })
  if (healthError.value) issues.push({ id: 'health', test: 'devices-health-error', level: 'warning', message: healthError.value, action: tr('common.retry'), actionTest: 'devices-health-retry' })
  if (actionError.value) issues.push({ id: 'action', test: 'devices-action-error', level: 'error', message: actionError.value })
  if (acquisitionError.value) issues.push({ id: 'acquisition', test: 'devices-acquisition-error', level: 'error', message: acquisitionError.value, action: tr('common.retry'), actionTest: 'devices-acquisition-retry' })
  if (certWarning.value) issues.push({ id: 'certs', test: 'devices-cert-expiry', level: 'warning', message: certWarning.value, action: tr('devicesView.viewCertificates'), actionTest: 'devices-cert-open' })
  return issues
})
function onStatusAction(id: string): void {
  if (id === 'load' || id === 'areas') void load()
  if (id === 'channels') void loadAreasAndChannels()
  if (id === 'health') void loadHealth()
  if (id === 'acquisition') void loadAcquisition()
  if (id === 'certs') certificatesVisible.value = true
}
function onMoreCommand(command: string): void {
  if (command === 'certificates') certificatesVisible.value = true
}
const savedDevice = ref<Device | null>(null)
const selected = ref<Device[]>([])
const batching = ref(false)
const batchCancel = ref(false)
const batchProgress = ref('')
function onSelect(rows: Device[]): void { selected.value = rows }

const certificatesVisible = ref(false), browseVisible = ref(false), browseDevice = ref<Device | null>(null)
const certWarning = ref('')
let certScan = 0
let certController: AbortController | undefined
watch(certificatesVisible, visible => { if (visible) void loadCertificateDevices() })
async function loadCertificateDevices(): Promise<void> {
  try { certificateList.value = await deviceApi.list() } catch { /* 证书对话框保持上次列表；打不开时仍可看中心证书 */ }
}
async function scanCertificates(): Promise<void> {
  if (!canOpenCertificates.value) { certWarning.value = ''; return }
  const current = ++certScan
  certController?.abort()
  const request = certController = new AbortController()
  try {
    const expired: string[] = []
    const expiring: string[] = []
    const collect = (label: string, certs: { subject: string; notAfter: string; store: string }[]) => {
      const summary = summarizeCertificateExpiry(certs)
      if (summary.expired.length) expired.push(`${label}: ${summary.expired.map(x => x.subject || x.notAfter).join('、')}`)
      if (summary.expiring.length) expiring.push(`${label}: ${summary.expiring.map(x => x.subject || x.notAfter).join('、')}`)
    }
    if (globalConfigure.value) {
      try { collect(tr('opcCertificatesDialog.centerLocal'), await opcApi.certificates(undefined, request.signal)) }
      catch { /* 中心证书读失败不挡住设备页 */ }
    }
    const remotes = devices.value.filter(d => d.protocol === 'OpcUa' && d.gatewayId != null && canConfigureDevice(d))
    for (const device of remotes) {
      if (request.signal.aborted || current !== certScan) return
      try {
        collect(tr('opcCertificatesDialog.gateway2', [device.gatewayId, device.name]), await opcApi.certificates({ deviceId: device.id, gatewayId: device.gatewayId! }, request.signal))
      } catch { /* 单台网关失败时继续扫其余证书 */ }
    }
    if (current !== certScan) return
    if (expired.length) certWarning.value = tr('devicesView.certExpired', [expired.join('；')])
    else if (expiring.length) certWarning.value = tr('devicesView.certExpiring', [expiring.join('；')])
    else certWarning.value = ''
  } catch {
    if (current === certScan) certWarning.value = ''
  }
}
const diagnosticsVisible = ref(false), diagnosticDevice = ref<Device | null>(null)
const simulationVisible = ref(false), simulationDevice = ref<Device | null>(null)
const capabilitiesVisible = ref(false)
function openSimulation(device: Device): void { simulationDevice.value = device; simulationVisible.value = true }
function openBrowse(device: Device): void { browseDevice.value = device; browseVisible.value = true }

function softElementProtocol(protocol: string): boolean {
  return protocol === 'Inovance' || protocol === 'Xinje' || protocol === 'Delta'
}
function endpointText(row: { protocol: string; opcEndpointUrl?: string; serialPort: string; baudRate: number; host: string; port: number; protocolOptions?: string }): string {
  if (row.protocol === 'OpcUa') return row.opcEndpointUrl ?? ''
  const rtu = ['ModbusRtu', 'ModbusAscii'].includes(row.protocol) || (softElementProtocol(row.protocol) && /"transport"\s*:\s*"Rtu"/i.test(row.protocolOptions ?? ''))
  return rtu ? `${row.serialPort} · ${row.baudRate}` : `${row.host}:${row.port}`
}
function channelName(id: number | null): string {
  return id == null ? '' : channels.value.find(c => c.id === id)?.name ?? `#${id}`
}

function deviceHealth(id: number): DeviceStatus | undefined { return healthById.value.get(id) }
function deviceHealthKind(id: number): DeviceRuntimeKind { return deviceRuntimeKind(deviceHealth(id)) }
function deviceHealthLabel(id: number): string {
  const state = deviceStateOf(deviceHealth(id))
  if (state) return tr(deviceStateI18nKey(state))
  const kind = deviceHealthKind(id)
  return tr(`devicesView.status${kind[0].toUpperCase()}${kind.slice(1)}`)
}
function healthLabel(id: number): string {
  const status = deviceHealth(id)
  const label = deviceHealthLabel(id)
  if (healthError.value && status) {
    const ts = status.lastPollTs || healthSampledAt.value
    return tr('devicesView.lastKnownHealth', [label, ts ? formatTime(ts) : '--'])
  }
  return label
}
function healthTagType(id: number): 'success' | 'danger' | 'info' | 'warning' | undefined {
  if (healthError.value && deviceHealth(id)) return 'info'
  const status = deviceHealth(id)
  const state = deviceStateOf(status)
  if (state) return deviceStateTagType(state)
  const kind = deviceHealthKind(id)
  if (kind === 'online') return undefined
  if (kind === 'unknown') return 'info'
  return 'danger'
}
function healthTooltip(device: Device): string {
  const status = deviceHealth(device.id)
  const poll = status?.lastPollTs ? formatTime(status.lastPollTs) : '--'
  const base = tr('devicesView.healthTooltip', [healthLabel(device.id), poll, status?.commFailures ?? '--'])
  const extras = [status?.stateReason, status?.recoveryAction].filter(Boolean).join(' · ')
  let detail = status?.error ? `${base} · ${tr('devicesView.lastError')}: ${status.error}` : base
  if (extras) detail = `${detail} · ${extras}`
  return healthError.value ? `${detail} · ${tr('devicesView.healthStale')}` : detail
}
async function loadHealth(): Promise<void> {
  try {
    const health = await healthApi.get()
    healthById.value = new Map(health.devices.map(item => [item.deviceId, item]))
    healthSampledAt.value = Date.now()
    healthError.value = ''
  } catch (error) {
    healthError.value = errorMessage(error, tr('devicesView.healthFailed'))
  }
}
async function retryHealthFilter(): Promise<void> {
  await loadHealth()
  await loadDevices()
}
let loadVersion = 0
let catalogVersion = 0
async function loadDevices(): Promise<void> {
  const version = ++loadVersion
  loading.value = true
  try {
    // 健康数据不可用时不能把筛选结果解释成“0 台故障设备”；筛选区改为提示状态数据不可用。
    if (filterHealth.value !== 'all' && !healthById.value.size) await loadHealth()
    if (version !== loadVersion) return
    if (filterHealth.value !== 'all' && healthUnavailable.value) {
      devices.value = []
      deviceTotal.value = 0
      loadError.value = ''
      return
    }
    const applied = catalog.applied.value
    const filtered = !!applied.search.trim() || applied.protocol !== 'all' || applied.enabled !== 'all' || filterHealth.value !== 'all'
    const pageRequest = deviceApi.page({
      search: applied.search,
      protocol: applied.protocol,
      enabled: applied.enabled,
      health: filterHealth.value,
      gatewayId: gatewayFilter.value,
      skip: Math.max(0, (catalog.page.value - 1) * PAGE_SIZE),
      take: PAGE_SIZE,
      sort: sortKey.value,
      order: sortOrder.value
    })
    const scopeRequest = filtered
      ? deviceApi.page({ gatewayId: gatewayFilter.value, skip: 0, take: 1 })
      : null
    const result = await pageRequest
    if (version !== loadVersion) return
    const maxPage = Math.max(1, Math.ceil(result.total / PAGE_SIZE))
    if (catalog.page.value > maxPage) {
      catalog.page.value = maxPage
      return
    }
    const scope = scopeRequest ? await scopeRequest : null
    if (version !== loadVersion) return
    devices.value = result.items
    deviceTotal.value = result.total
    scopeTotal.value = scope?.total ?? result.total
    protocolNames.value = result.protocols.length ? result.protocols : (scope?.protocols ?? [])
    if (result.healthSampledAt) healthSampledAt.value = result.healthSampledAt
    selected.value = []
    loadError.value = ''
  } catch (error) {
    if (version === loadVersion) loadError.value = errorMessage(error, tr('devicesView.failedLoadDevices'))
  } finally {
    if (version === loadVersion) loading.value = false
  }
}
async function loadAreasAndChannels(): Promise<void> {
  const version = ++catalogVersion
  const [channelList, areaList] = await Promise.all([
    // 通道读取失败不该挡住设备列表：保留上次成功的目录，并禁止在目录未知时改绑定。
    channelApi.list().then(list => { if (version === catalogVersion) channelsError.value = ''; return list }).catch((error) => { if (version === catalogVersion) channelsError.value = errorMessage(error, tr('devicesView.channelsLoadFailed')); return channels.value }),
    areaApi.list().then(list => { if (version === catalogVersion) areasError.value = ''; return list }).catch((error) => { if (version === catalogVersion) areasError.value = errorMessage(error, tr('devicesView.areasLoadFailed')); return areas.value })
  ])
  if (version !== catalogVersion) return
  channels.value = channelList
  areas.value = areaList
}
async function load(): Promise<void> {
  const healthTask = loadHealth()
  const catalogTask = loadAreasAndChannels()
  const capabilityTask = refreshProtocolCapabilities().catch(() => {})
  if (filterHealth.value !== 'all') await healthTask
  await Promise.all([loadDevices(), catalogTask, healthTask, loadAcquisition(), capabilityTask])
  void scanCertificates()
}

async function openProtocolCapabilities(): Promise<void> {
  capabilitiesVisible.value = true
  await refreshProtocolCapabilities().catch(() => {})
}
usePolling(loadHealth, 15000)

const formDialog = ref<InstanceType<typeof DeviceFormDialog>>()
const testDialog = ref<InstanceType<typeof DeviceTestDialog>>()

function openCreate(): void {
  if (!configurableAreas.value.length) return
  const gatewayId = gatewayFilter.value
  if (gatewayId !== null) clearFilter()
  formDialog.value?.open(null, { gatewayId })
}

function openEdit(device: Device): void { formDialog.value?.open(device) }
function openCopy(device: Device): void { formDialog.value?.open(device, { copy: true }) }

function openDiagnostics(device: Device): void {
  if (!driverSupportsDiagnostics(device.protocol)) return
  diagnosticDevice.value = device
  diagnosticsVisible.value = true
}

async function onFormSaved(device: Device, gatewayId: number | null): Promise<void> {
  savedDevice.value = device
  if (gatewayId !== null && globalConfigure.value) openAssignment(device.id, gatewayId)
  await load()
}


async function reportBatch(report: Awaited<ReturnType<typeof runBatch>>, okText: string): Promise<void> {
  batchProgress.value = ''
  batchCancel.value = false
  const pending = report.total - report.ok - report.failed.length
  if (report.failed.length === 0) {
    if (report.canceled) ElMessage.info(tr('batchUx.stoppedOnly', [report.ok, report.total, pending]))
    else ElMessage.success(okText)
  } else {
    const summary = summarizeBatch(report, tr('devicesView.deviceS2'))
    const body = report.canceled ? `${summary}\n\n${tr('batchUx.stoppedSuffix', [pending])}` : summary
    await ElMessageBox.alert(body, tr('devicesView.batchResult'), { type: report.ok ? 'warning' : 'error', confirmButtonText: tr('devicesView.ok') })
  }
  await load()
}

async function batchSetEnabled(enabled: boolean): Promise<void> {
  const rows = selected.value.filter(d => canConfigureDevice(d))
  if (!rows.length) return
  if (!enabled) {
    const critical = rows.filter(d => d.critical)
    const message = critical.length
      ? tr('devicesView.batchDisableCriticalConfirm', [rows.length, critical.length, critical.map(d => d.name).join('、')])
      : tr('devicesView.batchDisableConfirm', [rows.length])
    try {
      await ElMessageBox.confirm(message, tr('devicesView.batchDisable'), { type: 'warning', confirmButtonText: tr('devicesView.disable'), cancelButtonText: tr('devicesView.cancel') })
    } catch { return }
  }
  batching.value = true
  batchCancel.value = false
  const report = await runBatch(rows, (d) => `#${d.id} ${d.name}`, async (d) => { await deviceApi.setEnabled(d.id, enabled, d.revision) }, (p) => {
    batchProgress.value = tr('devicesView.text', [enabled ? tr('devicesView.enable') : tr('devicesView.disable'), p.done + (p.current ? 1 : 0), p.total, p.current ? ` · ${p.current}` : ''])
  }, () => batchCancel.value)
  batching.value = false
  await reportBatch(report, tr('devicesView.deviceS', [enabled ? tr('devicesView.enable') : tr('devicesView.disable'), report.ok]))
}

function deleteBlockerText(blocker: DeviceDeleteBlocker): string {
  if (blocker.code === 'objectInstances') return tr('devicesView.deleteBlockerObjectInstances', [blocker.count])
  if (blocker.code === 'calculatedTagDependencies') return tr('devicesView.deleteBlockerCalculatedTags', [blocker.count])
  if (blocker.code === 'configurationReferences') {
    const categories = (blocker.categories ?? []).map(code => tr(`tagUsage.category.${code}`)).join('、')
    return tr('devicesView.deleteBlockerReferences', [blocker.count, categories])
  }
  if (blocker.code === 'unreadableReferences') return tr('devicesView.deleteBlockerUnreadable')
  if (blocker.code === 'activeMomentaryLeases') return tr('devicesView.deleteBlockerMomentary', [blocker.count])
  return blocker.code
}
function deleteImpactLines(impact: DeviceDeleteImpact): string[] {
  return [impact.name, ...impact.blockers.map(blocker => `· ${deleteBlockerText(blocker)}`)]
}
async function loadDeleteImpacts(rows: Device[]): Promise<DeviceDeleteImpact[] | null> {
  try {
    return await Promise.all(rows.map(row => deviceApi.deleteImpact(row.id)))
  } catch (error) {
    actionError.value = errorMessage(error, tr('devicesView.deleteImpactFailed'))
    return null
  }
}

async function batchDelete(): Promise<void> {
  const rows = selected.value.filter(d => canConfigureDevice(d))
  if (!rows.length) return
  actionError.value = ''
  const impacts = await loadDeleteImpacts(rows)
  if (!impacts) return
  const blocked = impacts.filter(impact => impact.blockers.length)
  if (blocked.length) {
    await ElMessageBox.alert(blocked.map(impact => deleteImpactLines(impact).join('\n')).join('\n\n'), tr('devicesView.deleteBlockedTitle'), { type: 'warning', confirmButtonText: tr('devicesView.ok') })
    return
  }
  const totalTags = impacts.reduce((sum, impact) => sum + impact.tagCount, 0)
  const lines = [
    tr('devicesView.deleteImpactBatch', [rows.length, totalTags]),
    ...impacts.map(impact => tr('devicesView.deleteImpactLine', [impact.name, impact.tagCount]))
  ]
  try {
    await ElMessageBox.confirm(`${lines.join('\n')}\n\n${tr('actionUx.deleteDeviceCascade')}`, tr('devicesView.batchDelete'), { type: 'warning', confirmButtonText: tr('devicesView.delete'), cancelButtonText: tr('devicesView.cancel') })
  } catch { return }
  batching.value = true
  batchCancel.value = false
  const report = await runBatch(rows, (d) => `#${d.id} ${d.name}`, async (d) => { await deviceApi.remove(d.id) }, (p) => {
    batchProgress.value = tr('devicesView.deleting', [p.done + (p.current ? 1 : 0), p.total, p.current ? ` · ${p.current}` : ''])
  }, () => batchCancel.value)
  batching.value = false
  await reportBatch(report, tr('devicesView.deletedDeviceS', [report.ok]))
}

async function remove(device: Device): Promise<void> {
  actionError.value = ''
  const impact = await loadDeleteImpacts([device])
  if (!impact) return
  const single = impact[0]
  if (single.blockers.length) {
    await ElMessageBox.alert(deleteImpactLines(single).join('\n'), tr('devicesView.deleteBlockedTitle'), { type: 'warning', confirmButtonText: tr('devicesView.ok') })
    return
  }
  try {
    const message = `${tr('devicesView.deleteImpactTags', [single.name, single.tagCount])}\n\n${tr('actionUx.deleteDeviceCascade')}`
    await ElMessageBox.confirm(message, tr('ux.tables.confirmDelete', [device.name]), { type: 'warning', confirmButtonText: tr('devicesView.delete'), cancelButtonText: tr('devicesView.cancel') })
    await deviceApi.remove(device.id)
    ElMessage.success(tr('devicesView.deleted'))
    await load()
  } catch (error) {
    if (error === 'cancel' || error === 'close') return
    actionError.value = errorMessage(error, tr('devicesView.deleteFailed'))
  }
}

function openTest(device: Device): void { testDialog.value?.open(device, acquisitionByDevice.value[device.id]) }

watch([() => route.query.diagnoseId, devices], () => { void openDiagnoseFromQuery() })
async function openDiagnoseFromQuery(): Promise<void> {
  const id = positiveQueryId(route.query.diagnoseId)
  if (!id) return
  let device = devices.value.find(item => item.id === id)
  if (!device) {
    try { device = await deviceApi.get(id) } catch { return }
  }
  if (device && canConfigureDevice(device) && driverSupportsDiagnostics(device.protocol)) { diagnosticDevice.value = device; diagnosticsVisible.value = true }
}
onBeforeUnmount(() => { loadVersion++; catalogVersion++; certScan++; certController?.abort() })
onMounted(load)
</script>

<style scoped>
.more-caret { margin-left: 4px; }
.cause-tag { margin-right: 4px; }
.capability-yes { color: var(--el-color-success); font-weight: 600; }
.capability-no { color: var(--el-text-color-placeholder); }
</style>
