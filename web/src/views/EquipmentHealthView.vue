<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { Refresh } from '@element-plus/icons-vue'
import { alarmApi, areaApi, deviceApi } from '../api'
import { actionTimingApi, type ActionTimingSnapshot } from '../api/actionTiming'
import { errorMessage } from '../api/http'
import { incidentReplayApi, type IncidentManifest } from '../api/incidentReplay'
import { lineTaktApi, type LineTaktReport } from '../api/lineTakt'
import { usePolling } from '../composables/usePolling'
import { tr } from '../i18n'
import type { AlarmEvent, Area, Device } from '../types'
import { formatTime } from '../utils'
import { buildDeviceHealthRows, type DeviceHealthRow, type DeviceHealthStatus } from './faultAnalysis'

type TagType = 'primary' | 'success' | 'info' | 'warning' | 'danger'

const devices = ref<Device[]>([])
const areas = ref<Area[]>([])
const activeAlarms = ref<AlarmEvent[]>([])
const snapshot = ref<ActionTimingSnapshot | null>(null)
const incidents = ref<IncidentManifest[]>([])
const takt = ref<LineTaktReport | null>(null)

const loading = ref(false)
const loadError = ref('')
const snapshotError = ref('')
const incidentsError = ref('')
const taktError = ref('')
const lastLoadedTs = ref<number | null>(null)

const statusFilter = ref<DeviceHealthStatus | 'all'>('all')
const areaFilter = ref<number | null>(null)
const keyword = ref('')

let disposed = false
let loadSeq = 0

const areaNames = computed(() => new Map(areas.value.map(a => [a.id, a.name])))
const rows = computed<DeviceHealthRow[]>(() => buildDeviceHealthRows({
  devices: devices.value,
  areaNames: areaNames.value,
  activeAlarms: activeAlarms.value,
  snapshot: snapshot.value,
  incidents: incidents.value,
  takt: takt.value
}))

const counts = computed(() => {
  const result: Record<DeviceHealthStatus | 'all', number> = { all: rows.value.length, critical: 0, warning: 0, ok: 0, unknown: 0 }
  for (const row of rows.value) result[row.status]++
  return result
})

const filteredRows = computed(() => {
  const text = keyword.value.trim().toLowerCase()
  return rows.value.filter(row => {
    if (statusFilter.value !== 'all' && row.status !== statusFilter.value) return false
    if (areaFilter.value != null && row.device.areaId !== areaFilter.value) return false
    if (!text) return true
    return `${row.device.name} ${row.device.id} ${row.areaName} ${row.device.protocol}`.toLowerCase().includes(text)
  })
})

const activeAlarmTotal = computed(() => activeAlarms.value.length)
const anomalyTotal = computed(() => snapshot.value?.anomalies.length ?? 0)
const criticalAnomalyTotal = computed(() => (snapshot.value?.anomalies ?? []).filter(a => a.severity === 'critical').length)
const degradedSources = computed(() => {
  const parts: string[] = []
  if (snapshotError.value) parts.push(tr('equipmentHealth.sourceTiming'))
  if (incidentsError.value) parts.push(tr('equipmentHealth.sourceIncidents'))
  if (taktError.value) parts.push(tr('equipmentHealth.sourceTakt'))
  return parts.join(', ')
})

function statusLabel(status: DeviceHealthStatus): string {
  return (({
    critical: tr('equipmentHealth.statusCritical'),
    warning: tr('equipmentHealth.statusWarning'),
    ok: tr('equipmentHealth.statusOk'),
    unknown: tr('equipmentHealth.statusUnknown')
  } as Record<string, string>)[status] ?? status)
}
function statusType(status: DeviceHealthStatus): TagType {
  if (status === 'critical') return 'danger'
  if (status === 'warning') return 'warning'
  if (status === 'ok') return 'success'
  return 'info'
}

function reasonsFor(row: DeviceHealthRow): { label: string; type: TagType }[] {
  const result: { label: string; type: TagType }[] = []
  if (!row.device.enabled) result.push({ label: tr('equipmentHealth.reasonDisabled'), type: 'info' })
  if (row.criticalAlarms > 0) result.push({ label: tr('equipmentHealth.reasonCriticalAlarms', [row.criticalAlarms]), type: 'danger' })
  else if (row.activeAlarms > 0) result.push({ label: tr('equipmentHealth.reasonAlarms', [row.activeAlarms]), type: 'warning' })
  if (row.criticalAnomalies > 0) result.push({ label: tr('equipmentHealth.reasonCriticalAnomalies', [row.criticalAnomalies]), type: 'danger' })
  else if (row.anomalies > 0) result.push({ label: tr('equipmentHealth.reasonAnomalies', [row.anomalies]), type: 'warning' })
  if (row.isBottleneck) result.push({ label: tr('equipmentHealth.reasonBottleneck', [row.stationName ?? '']), type: 'warning' })
  if (row.incidents > 0) result.push({ label: tr('equipmentHealth.reasonIncidents', [row.incidents]), type: 'info' })
  if (!result.length && row.device.enabled) result.push({ label: tr('equipmentHealth.reasonOk'), type: 'success' })
  return result
}

async function load(): Promise<void> {
  if (disposed || loading.value) return
  const seq = ++loadSeq
  loading.value = true
  loadError.value = ''
  try {
    const [deviceResult, areaResult, alarmResult, snapshotResult, incidentResult, taktResult] = await Promise.allSettled([
      deviceApi.list(),
      areaApi.list(),
      alarmApi.query({ activeOnly: true, limit: 1000, priorityFirst: true }),
      actionTimingApi.snapshot(),
      incidentReplayApi.list(),
      lineTaktApi.report()
    ])
    if (disposed || seq !== loadSeq) return
    if (deviceResult.status === 'fulfilled') devices.value = deviceResult.value
    else loadError.value = errorMessage(deviceResult.reason, tr('equipmentHealth.devicesLoadFailed'))
    if (areaResult.status === 'fulfilled') areas.value = areaResult.value
    if (alarmResult.status === 'fulfilled') activeAlarms.value = alarmResult.value
    else loadError.value = loadError.value || errorMessage(alarmResult.reason, tr('equipmentHealth.alarmsLoadFailed'))
    if (snapshotResult.status === 'fulfilled') { snapshot.value = snapshotResult.value; snapshotError.value = '' }
    else snapshotError.value = errorMessage(snapshotResult.reason, tr('faultAnalysis.timingLoadFailed'))
    if (incidentResult.status === 'fulfilled') { incidents.value = incidentResult.value; incidentsError.value = '' }
    else incidentsError.value = errorMessage(incidentResult.reason, tr('faultAnalysis.incidentsLoadFailed'))
    if (taktResult.status === 'fulfilled') { takt.value = taktResult.value; taktError.value = '' }
    else taktError.value = errorMessage(taktResult.reason, tr('faultAnalysis.taktError'))
    lastLoadedTs.value = Date.now()
  } finally {
    if (!disposed) loading.value = false
  }
}

function setFilter(status: DeviceHealthStatus | 'all'): void {
  statusFilter.value = status
}

function deviceRowKey(row: DeviceHealthRow): number {
  return row.device.id
}

usePolling(load, 10000)

onMounted(() => { void load() })
onBeforeUnmount(() => { disposed = true; loadSeq++ })
</script>

<template>
  <div class="page health-page">
    <div class="toolbar health-toolbar">
      <div class="health-heading">
        <h2>{{ $t('equipmentHealth.title') }}</h2>
        <span class="tiny muted">{{ $t('equipmentHealth.subtitle') }}</span>
      </div>
      <span class="spacer" />
      <span v-if="lastLoadedTs" class="tiny muted">{{ $t('equipmentHealth.updatedAt', [formatTime(lastLoadedTs)]) }}</span>
      <el-button size="small" :icon="Refresh" :loading="loading" data-test="health-refresh" @click="load">{{ $t('faultCommon.refresh') }}</el-button>
    </div>

    <el-alert v-if="loadError" :title="loadError" type="warning" :closable="false" show-icon data-test="health-error" />
    <el-alert
      v-if="degradedSources" :title="$t('equipmentHealth.degraded', [degradedSources])"
      type="info" :closable="false" show-icon data-test="health-degraded"
    />

    <div class="health-kpis">
      <button type="button" class="health-kpi" :class="{ 'is-active': statusFilter === 'all' }" data-test="health-filter-all" @click="setFilter('all')">
        <span class="tiny muted">{{ $t('equipmentHealth.kpiDevices') }}</span><strong>{{ counts.all }}</strong>
      </button>
      <button type="button" class="health-kpi is-critical" :class="{ 'is-active': statusFilter === 'critical' }" data-test="health-filter-critical" @click="setFilter('critical')">
        <span class="tiny muted">{{ $t('equipmentHealth.statusCritical') }}</span><strong>{{ counts.critical }}</strong>
      </button>
      <button type="button" class="health-kpi is-warning" :class="{ 'is-active': statusFilter === 'warning' }" data-test="health-filter-warning" @click="setFilter('warning')">
        <span class="tiny muted">{{ $t('equipmentHealth.statusWarning') }}</span><strong>{{ counts.warning }}</strong>
      </button>
      <button type="button" class="health-kpi is-ok" :class="{ 'is-active': statusFilter === 'ok' }" data-test="health-filter-ok" @click="setFilter('ok')">
        <span class="tiny muted">{{ $t('equipmentHealth.statusOk') }}</span><strong>{{ counts.ok }}</strong>
      </button>
      <div class="health-kpi">
        <span class="tiny muted">{{ $t('equipmentHealth.kpiActiveAlarms') }}</span><strong>{{ activeAlarmTotal }}</strong>
      </div>
      <div class="health-kpi">
        <span class="tiny muted">{{ $t('equipmentHealth.kpiAnomalies') }}</span><strong>{{ anomalyTotal }}<small v-if="criticalAnomalyTotal" class="health-critical-count"> / {{ criticalAnomalyTotal }}</small></strong>
      </div>
      <div class="health-kpi">
        <span class="tiny muted">{{ $t('equipmentHealth.kpiIncidents') }}</span><strong>{{ incidents.length }}</strong>
      </div>
      <div class="health-kpi">
        <span class="tiny muted">{{ $t('equipmentHealth.kpiBottleneck') }}</span><strong class="health-kpi-text">{{ takt?.bottleneck.constraintStationName || '—' }}</strong>
      </div>
    </div>

    <div class="panel" data-test="health-table-panel">
      <div class="toolbar health-filters">
        <h3>{{ $t('equipmentHealth.tableTitle') }}</h3>
        <span class="spacer" />
        <el-input v-model="keyword" clearable size="small" :placeholder="$t('equipmentHealth.searchPlaceholder')" data-test="health-search" />
        <el-select v-model="areaFilter" clearable size="small" :placeholder="$t('equipmentHealth.allAreas')" data-test="health-area-filter">
          <el-option v-for="a in areas" :key="a.id" :label="a.name" :value="a.id" />
        </el-select>
      </div>
      <p v-if="loading && !devices.length" class="tiny muted">{{ $t('faultCommon.loading') }}</p>
      <p v-else-if="!filteredRows.length" class="tiny muted" data-test="health-empty">{{ $t('equipmentHealth.empty') }}</p>
      <el-table v-else :data="filteredRows" size="small" :row-key="deviceRowKey" data-test="health-table">
        <el-table-column :label="$t('equipmentHealth.colDevice')" min-width="170">
          <template #default="{ row }">
            <div class="health-device-cell">
              <strong>{{ row.device.name }}</strong>
              <span class="tiny muted">#{{ row.device.id }} · {{ row.device.protocol }}</span>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('equipmentHealth.colArea')" width="120" prop="areaName" />
        <el-table-column :label="$t('equipmentHealth.colStatus')" width="92">
          <template #default="{ row }">
            <el-tag size="small" :type="statusType(row.status)" effect="dark" :data-test="`health-status-${row.device.id}`">{{ statusLabel(row.status) }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('equipmentHealth.colReasons')" min-width="260">
          <template #default="{ row }">
            <div class="health-reasons">
              <el-tag v-for="(reason, index) in reasonsFor(row)" :key="index" size="small" :type="reason.type" effect="plain">{{ reason.label }}</el-tag>
            </div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('equipmentHealth.colStation')" min-width="130">
          <template #default="{ row }">
            <span v-if="row.stationName">{{ row.stationName }}</span>
            <span v-else class="tiny muted">—</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('equipmentHealth.colOps')" width="190">
          <template #default="{ row }">
            <div class="health-ops">
              <router-link :to="{ path: '/fault-analysis', query: { deviceId: row.device.id } }" data-test="health-analyze-link">
                {{ $t('equipmentHealth.analyze') }}
              </router-link>
              <router-link :to="{ path: '/action-timing', query: { deviceId: row.device.id } }">{{ $t('equipmentHealth.timingLink') }}</router-link>
            </div>
          </template>
        </el-table-column>
      </el-table>
      <p class="tiny muted health-note">{{ $t('equipmentHealth.note') }}</p>
    </div>
  </div>
</template>

<style scoped>
.health-page { display: flex; flex-direction: column; gap: 12px; }
.health-toolbar { flex-wrap: wrap; gap: 8px; align-items: center; }
.health-heading { display: flex; flex-direction: column; gap: 2px; }
.health-heading h2 { margin: 0; font-size: 18px; }
.health-kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(118px, 1fr)); gap: 10px; }
.health-kpi {
  display: flex; flex-direction: column; gap: 4px; padding: 10px 12px; text-align: left; color: inherit;
  border: 1px solid var(--el-border-color-lighter); border-radius: 8px; background: var(--el-bg-color);
}
button.health-kpi { cursor: pointer; }
button.health-kpi:hover { border-color: var(--el-color-primary-light-5); }
.health-kpi.is-active { border-color: var(--el-color-primary); background: var(--el-color-primary-light-9); }
.health-kpi strong { font-size: 22px; line-height: 1.1; }
.health-kpi .health-kpi-text { font-size: 15px; overflow-wrap: anywhere; }
.health-kpi.is-critical { border-left: 3px solid var(--el-color-danger); }
.health-kpi.is-warning { border-left: 3px solid var(--el-color-warning); }
.health-kpi.is-ok { border-left: 3px solid var(--el-color-success); }
.health-critical-count { font-size: 12px; color: var(--el-color-danger); font-weight: 600; }
.health-filters { flex-wrap: wrap; }
.health-filters :deep(.el-input) { width: 220px; }
.health-filters :deep(.el-select) { width: 160px; }
.health-device-cell { display: flex; flex-direction: column; gap: 1px; }
.health-reasons { display: flex; flex-wrap: wrap; gap: 4px; }
.health-ops { display: flex; gap: 10px; flex-wrap: wrap; }
.health-note { margin: 8px 0 0; }
</style>