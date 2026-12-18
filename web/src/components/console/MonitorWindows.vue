<template>
  <el-dialog v-model="visible" :title="$t('layoutMonitor.monitorMapping')" class="monitor-windows-dialog" data-test="console-mapping-dialog">
    <el-alert v-if="monitors.length < layout.document.monitors.length || !windowManagementSupported()" :title="$t('layoutMonitor.monitorFallback')" type="warning" :closable="false" show-icon />
    <el-alert v-if="mappingUnavailable" :title="$t('monitorImprovements.mappingUnavailable')" type="warning" :closable="false" show-icon />
    <el-alert v-if="mappingDuplicates" :title="$t('layoutMonitor.monitorDuplicates')" type="warning" :closable="false" show-icon />
    <el-alert v-if="windowError" :title="windowError" type="error" :closable="false" show-icon data-test="console-mapped-window-error" />
    <el-alert v-else-if="monitorNotice" :title="$t(monitorNotice === 'denied' ? 'screenUx.monitorsDenied' : 'screenUx.monitorsUnavailable')" type="info" :closable="false" show-icon data-test="console-monitor-notice" />
    <p class="mapping-help">{{ $t('monitorImprovements.remembered') }}</p>
    <el-form label-position="top">
      <el-form-item v-for="(logical, index) in layout.document.monitors" :key="index" :label="logical.name || $t('consoleView.monitor', [index + 1])">
        <div class="monitor-mapping-row">
          <span v-if="index === monitorIndex">{{ $t('layoutMonitor.currentWindow') }}<template v-if="currentPhysical >= 0"> ({{ monitors[currentPhysical]?.label }})</template></span>
          <template v-else>
            <WorkbenchTooltip :content="$t('workbenchTips.mapMonitor')"><el-select v-model="mappings[index]" :aria-label="logical.name || String(index + 1)" :data-test="`console-monitor-map-${index}`" @change="saveMappings">
              <el-option :value="-1" :label="$t('layoutMonitor.regularWindow')" />
              <el-option v-for="(physical, physicalIndex) in monitors" :key="physicalIndex" :value="physicalIndex" :label="`${physical.label} (${physical.width}×${physical.height})`" />
            </el-select></WorkbenchTooltip>
            <el-tag :class="{ 'tag-quiet': statuses[index] === 'open' }" :type="statuses[index] === 'open' ? undefined : 'info'" size="small" :data-test="`console-monitor-status-${index}`">{{ statusLabel(index) }}</el-tag>
            <WorkbenchTooltip :content="$t('workbenchTips.openMonitor')"><el-button size="small" :data-test="`console-monitor-reopen-${index}`" @click="openOne(index)">{{ $t('monitorImprovements.openScreen') }}</el-button></WorkbenchTooltip>
            <WorkbenchTooltip :content="$t('workbenchTips.focusMonitor')" :disabled-trigger="(statuses[index] !== 'open')">
              <el-button size="small" :disabled="statuses[index] !== 'open'" :data-test="`console-monitor-focus-${index}`" @click="focusWindow(index)">{{ $t('monitorImprovements.findWindow') }}</el-button>
            </WorkbenchTooltip>
          </template>
        </div>
      </el-form-item>
    </el-form>
    <template #footer>
      <el-button @click="visible = false">{{ $t('consoleView.cancel') }}</el-button>
      <WorkbenchTooltip :content="$t('workbenchTips.openAll')">
        <el-button type="primary" data-test="console-open-mapped" @click="openAll">{{ $t('consoleView.open') }}</el-button>
      </WorkbenchTooltip>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import WorkbenchTooltip from './WorkbenchTooltip.vue'
import { computed, ref, watch } from 'vue'
import { hmiLayoutApi, type HmiLayout, type HmiMonitorMapping } from '../../api/hmiLayouts'
import { usePolling } from '../../composables/usePolling'
import { tr } from '../../i18n'
import { queryMonitors, openOnMonitor, windowManagementSupported, bindReportedDisplays, type MonitorInfo, type MonitorNotice } from './windowing'
import { trackPopupWindow, untrackPopupWindow } from './windowTracker'

const props = defineProps<{ layout: HmiLayout; monitorIndex: number; stationKey: string }>()
const visible = ref(false), monitors = ref<MonitorInfo[]>([]), mappings = ref<number[]>([]), currentPhysical = ref(-1), monitorNotice = ref<MonitorNotice>('')
const windowError = ref(''), mappingUnavailable = ref(false)
type WindowStatus = 'open' | 'closed' | 'unknown'
const statuses = ref<Record<number, WindowStatus>>({})
const handles = new Map<number, Window>()
let preparedLayout = '', preparation = 0
const storageKey = computed(() => `scada_monitor_mapping:${props.stationKey}:${props.layout.id}`)
const migratedKey = computed(() => `scada_monitor_mapping_migrated:${props.stationKey}`)
function boundStationId(): number | null {
  const match = /^station-(\d+)$/.exec(props.stationKey)
  return match ? Number(match[1]) : null
}
const mappingDuplicates = computed(() => {
  const targets = mappings.value.filter(target => target >= 0)
  return targets.length !== new Set(targets).size
})

function trackKey(index: number): string { return `layout:${props.layout.id}:${index}` }
function logicalLabel(index: number): string {
  const logical = props.layout.document.monitors[index]
  return `${props.layout.name} · ${logical?.name || tr('consoleView.monitor', [index + 1])}`
}
function monitorLabel(target?: MonitorInfo): string {
  return target ? `${target.label} (${target.width}×${target.height})` : tr('layoutMonitor.regularWindow')
}
function statusLabel(index: number): string {
  return tr(statuses.value[index] === 'open' ? 'monitorImprovements.open' : statuses.value[index] === 'closed' ? 'monitorImprovements.closed' : 'monitorImprovements.unknown')
}
function updateStatuses(): void {
  for (const [index, handle] of handles) {
    try {
      if (handle.closed) {
        statuses.value[index] = 'closed'
        handles.delete(index)
        untrackPopupWindow(trackKey(index))
      } else statuses.value[index] = 'open'
    } catch {
      statuses.value[index] = 'unknown'
      handles.delete(index)
      untrackPopupWindow(trackKey(index))
    }
  }
}
usePolling(updateStatuses, 1000, { enabled: () => visible.value })
watch(() => `${props.stationKey}:${props.layout.id}`, () => {
  preparation++; visible.value = false; handles.clear(); statuses.value = {}; windowError.value = ''
})

function findPhysical(saved: MonitorInfo): number {
  if (saved.deviceName) {
    const byName = monitors.value.findIndex(item => item.deviceName === saved.deviceName)
    if (byName >= 0) return byName
  }
  const exact = monitors.value.findIndex(item => item.label === saved.label && item.width === saved.width && item.height === saved.height && item.left === saved.left && item.top === saved.top)
  if (exact >= 0) return exact
  const matches = monitors.value.map((item, index) => ({ item, index })).filter(({ item }) => item.label === saved.label && item.width === saved.width && item.height === saved.height)
  return matches.length === 1 ? matches[0].index : -1
}
function readMappings(): number[] {
  mappingUnavailable.value = false
  try {
    const stored = JSON.parse(localStorage.getItem(storageKey.value) ?? 'null') as unknown
    if (!Array.isArray(stored)) return []
    return stored.map(value => {
      if (value == null) return -1
      if (typeof value !== 'object' || typeof value.label !== 'string' || !['width', 'height', 'left', 'top'].every(key => Number.isFinite(value[key]))) { mappingUnavailable.value = true; return -1 }
      const index = findPhysical(value as MonitorInfo)
      if (index < 0) mappingUnavailable.value = true
      return index
    })
  } catch { mappingUnavailable.value = true; return [] }
}
function saveMappings(): void {
  try { localStorage.setItem(storageKey.value, JSON.stringify(mappings.value.map(index => monitors.value[index] ?? null))) }
  catch { windowError.value = tr('monitorImprovements.storageFailed') }
  const stationId = boundStationId()
  if (stationId == null) return
  const payload: HmiMonitorMapping[] = mappings.value.map((target, logicalIndex) => ({
    logicalIndex,
    deviceName: target >= 0 ? (monitors.value[target]?.deviceName || monitors.value[target]?.label || null) : null,
    label: target >= 0 ? (monitors.value[target]?.label ?? null) : null
  }))
  void hmiLayoutApi.saveMonitorMap(stationId, payload).catch(() => { /* 本机映射仍保留在浏览器。 */ })
}
async function loadMapping(): Promise<boolean> {
  const sequence = ++preparation
  const current = `${props.layout.id}:${props.layout.revision}`
  const physical = await queryMonitors()
  if (sequence !== preparation || `${props.layout.id}:${props.layout.revision}` !== current) return false
  monitors.value = physical.monitors
  monitorNotice.value = physical.notice
  let remembered = readMappings()
  const stationId = boundStationId()
  if (stationId != null) {
    try {
      const stations = await hmiLayoutApi.workstations()
      if (sequence !== preparation) return false
      const station = stations.find(item => item.id === stationId)
      monitors.value = bindReportedDisplays(physical.monitors, station?.reportedDisplays)
      const serverMap = station?.monitorMap ?? []
      if (serverMap.length) {
        remembered = props.layout.document.monitors.map((_, logicalIndex) => {
          const item = serverMap.find(entry => entry.logicalIndex === logicalIndex)
          const name = item?.deviceName || item?.label
          if (!name) return remembered[logicalIndex] ?? -1
          const index = monitors.value.findIndex(monitor => monitor.deviceName === name || monitor.label === name)
          return index >= 0 ? index : remembered[logicalIndex] ?? -1
        })
      } else if (remembered.some(index => index >= 0) && localStorage.getItem(migratedKey.value) == null) {
        mappings.value = props.layout.document.monitors.map((_, index) => index === props.monitorIndex ? currentPhysical.value : remembered[index] ?? -1)
        saveMappings()
        try { localStorage.setItem(migratedKey.value, '1') } catch { /* 下次仍可再迁一次。 */ }
        const centerEarlyX = window.screenX + window.outerWidth / 2, centerEarlyY = window.screenY + window.outerHeight / 2
        currentPhysical.value = monitors.value.findIndex(item => centerEarlyX >= item.left && centerEarlyX < item.left + item.width && centerEarlyY >= item.top && centerEarlyY < item.top + item.height)
        preparedLayout = current; windowError.value = ''; updateStatuses()
        return true
      }
    } catch { /* 工作站映射失败时沿用本机记录。 */ }
  }
  const centerX = window.screenX + window.outerWidth / 2, centerY = window.screenY + window.outerHeight / 2
  currentPhysical.value = monitors.value.findIndex(item => centerX >= item.left && centerX < item.left + item.width && centerY >= item.top && centerY < item.top + item.height)
  mappings.value = props.layout.document.monitors.map((_, index) => index === props.monitorIndex ? currentPhysical.value : remembered[index] ?? -1)
  preparedLayout = current; windowError.value = ''; updateStatuses()
  return true
}
async function prepare(): Promise<void> { if (await loadMapping()) visible.value = true }
async function openPublished(): Promise<void> {
  if (!await loadMapping()) return
  const incomplete = !windowManagementSupported() || !!monitorNotice.value || mappingUnavailable.value || mappingDuplicates.value
    || mappings.value.some((target, index) => index !== props.monitorIndex && target < 0)
  if (incomplete) { visible.value = true; return }
  openAll()
}
function isPrepared(): boolean { return preparedLayout === `${props.layout.id}:${props.layout.revision}` }
function openOne(index: number): boolean {
  if (!isPrepared() || index === props.monitorIndex) return false
  saveMappings()
  try {
    const target = monitors.value[mappings.value[index]]
    const opened = openOnMonitor(`/console/${props.layout.id}?monitor=${index}`, `scada-console-${props.layout.id}-${index}`, target)
    const tracked = trackPopupWindow(trackKey(index), { kind: 'layout', label: logicalLabel(index), monitorLabel: monitorLabel(target), handle: opened })
    if (!opened || opened.closed || !tracked) { windowError.value = tr('consoleView.browserBlockedNewWindowAllow'); updateStatuses(); return false }
    handles.set(index, opened); statuses.value[index] = 'open'; windowError.value = ''; return true
  } catch { windowError.value = tr('consoleView.browserBlockedNewWindowAllow'); updateStatuses(); return false }
}
function openAll(): void {
  if (!isPrepared()) return
  let blocked = false
  for (let index = 0; index < props.layout.document.monitors.length; index++) {
    if (index !== props.monitorIndex && !openOne(index)) blocked = true
  }
  if (blocked) windowError.value = tr('consoleView.browserBlockedNewWindowAllow')
  else visible.value = false
}
function focusWindow(index: number): void {
  updateStatuses()
  const handle = handles.get(index)
  if (!handle || statuses.value[index] !== 'open') return
  try { handle.focus(); windowError.value = '' }
  catch { statuses.value[index] = 'unknown'; handles.delete(index); windowError.value = tr('monitorImprovements.focusFailed') }
}
defineExpose({ prepare, openPublished })
</script>

<style scoped>
.mapping-help { font-size: 12px; color: var(--scada-text-muted); margin: 10px 0; }
.monitor-mapping-row { width: 100%; display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
.monitor-mapping-row .el-select { min-width: 160px; flex: 1 1 220px; }
:global(.monitor-windows-dialog) { width: min(680px, calc(100vw - 24px)); max-height: calc(100dvh - 32px); overflow: auto; }
</style>
