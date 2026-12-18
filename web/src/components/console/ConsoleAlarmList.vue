<template>
  <div class="alarm-list" data-test="alarm-list">
    <div class="region-head alarm-list-head">
      <strong :id="headingId">{{ $t('layoutMonitor.alarmTitle') }}</strong>
      <span class="alarm-scope" :class="{ 'is-filtered': scopeBound }" data-test="alarm-list-scope" :title="$t(scopeBound ? 'layoutMonitor.scopeFilteredHint' : 'layoutMonitor.scopePlantHint')">{{ $t(scopeBound ? 'layoutMonitor.scopeFiltered' : 'layoutMonitor.scopePlant') }}</span>
      <span v-if="context" class="alarm-context" :title="context">{{ context }}</span>
      <span class="spacer" />
      <span class="alarm-keys" data-test="console-alarm-keys">{{ $t('consoleUx.alarmKeys') }}</span>
      <span v-if="truncated" class="alarm-limit" data-test="alarm-truncated" role="status" :title="$t('consoleView.truncated', [limit])">{{ $t('layoutMonitor.alarmLimit', [limit]) }}</span>
      <span v-if="ackProgress" class="alarm-batch-progress" role="status" data-test="batch-progress">{{ ackStopping ? $t('alarmsUx.stopping') : ackProgress }}</span>
      <el-button
        v-if="!preview && ackProgress" size="small" type="warning" plain :disabled="ackStopping"
        data-test="batch-stop" @click="emit('stopAck')">{{ $t('alarmsUx.stopBatch') }}</el-button>
      <el-button
        v-if="!preview && ackableCount" size="small" link data-test="alarm-ack-visible"
        :disabled="unavailable || !!scopeProblem || ackBusy" :loading="ackBusy" @click="emit('ackVisible')">{{ $t('consoleUx.ackVisible') }}</el-button>
      <router-link to="/alarms?state=live" class="alarm-all">{{ $t(scopeBound ? 'layoutMonitor.allPlantAlarms' : 'layoutMonitor.allAlarms') }}</router-link>
    </div>
    <p v-if="unavailable" class="alarm-error" data-test="console-alarm-error">{{ error || $t('layoutMonitor.alarmsStale') }}</p>
    <p v-else-if="scopeProblem" class="alarm-error" data-test="console-alarm-scope">{{ scopeProblem }}</p>
    <div v-if="!preview && ackOutcome" class="console-batch-result" data-test="console-batch-result">
      <AlarmBatchResult :outcome="ackOutcome" :show-retry="false" @close="emit('dismissAckOutcome')" />
    </div>
    <div class="alarm-table-scroll" role="region" tabindex="0" :aria-label="$t('layoutMonitor.alarmTable')" @keydown="emit('keydown', $event)">
      <table v-if="alarms.length" class="alarm-table" :aria-labelledby="headingId">
        <colgroup>
          <col class="alarm-level-col" /><col class="alarm-state-col" /><col class="alarm-time-col" /><col /><col class="alarm-action-col" />
        </colgroup>
        <thead><tr>
          <th scope="col">{{ $t('layoutMonitor.alarmLevel') }}</th><th scope="col">{{ $t('layoutMonitor.alarmState') }}</th>
          <th scope="col">{{ $t('layoutMonitor.alarmStartedAt') }}</th><th scope="col">{{ $t('layoutMonitor.alarmMessage') }}</th><th scope="col">{{ $t('layoutMonitor.alarmAction') }}</th>
        </tr></thead>
        <tbody>
          <tr
            v-for="a in alarms" :key="a.id" class="alarm-row" :class="[`lvl-${a.level}`, { 'is-selected': focusedAlarmId === a.id }]"
            tabindex="0" :data-alarm-id="a.id" @focus="focusedAlarmId = a.id">
            <td><span class="alarm-level">{{ levelLabel(a.level) }}</span></td>
            <td><span class="alarm-state" :class="{ 'is-returned': a.endTs != null }">{{ alarmStateLabel(a) }}</span></td>
            <td class="alarm-time">{{ formatTime(a.startTs) }}</td>
            <td>
              <span class="alarm-content" :title="alarmMessage(a)">{{ alarmMessage(a) }}<el-tag v-if="a.firstOut" size="small" effect="dark" type="danger" data-test="console-first-out">{{ $t('alarmsView.firstOut') }}</el-tag></span>
            </td>
            <td class="alarm-action">
              <WorkbenchTooltip v-if="!a.ackTs && canAck(a)" :content="$t('workbenchTips.acknowledge')" :disabled-trigger="(unavailable)">
                <el-button :disabled="unavailable" :aria-label="$t('layoutMonitor.ackAlarm', [alarmMessage(a)])" size="small" link @click="emit('ack', a)">{{ $t('consoleView.confirm') }}</el-button>
              </WorkbenchTooltip>
              <span v-else-if="a.ackTs" class="muted">{{ $t('consoleView.confirmed') }}</span>
              <span v-else class="muted">{{ $t('layoutMonitor.ackUnavailable') }}</span>
              <el-button v-if="a.tagId" size="small" link data-test="alarm-open-screen" @click="emit('openScreen', a)">{{ $t('alarmUx.openScreen') }}</el-button>
            </td>
          </tr>
        </tbody>
      </table>
      <p v-else-if="!unavailable && !scopeProblem" class="alarm-empty">{{ $t(scopeBound ? 'layoutMonitor.emptyFilteredAlarms' : 'layoutMonitor.emptyAlarms') }}</p>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { AlarmEvent } from '../../types'
import type { AlarmBatchOutcome } from '../../composables/alarmAckBatch'
import AlarmBatchResult from '../AlarmBatchResult.vue'
import { alarmMessage, alarmStateLabel, formatTime, levelLabel } from '../../utils'
import WorkbenchTooltip from './WorkbenchTooltip.vue'

/** 控制台布局里的报警列表区域：只负责展示，数据范围、确认与键盘导航由 ConsoleView 处理。 */
const props = defineProps<{
  regionId: string
  /** 区域绑定的设备/区域/画面名称，没有绑定时用区域标题 */
  context: string
  /** true 表示列表只显示按区域/设备/画面筛选出的子集；false 表示全厂口径 */
  scopeBound: boolean
  alarms: AlarmEvent[]
  ackableCount: number
  scopeProblem: string
  truncated: boolean
  limit: number
  unavailable: boolean
  error: string
  ackBusy: boolean
  ackProgress?: string
  ackStopping?: boolean
  ackOutcome?: AlarmBatchOutcome | null
  preview: boolean
  canAck: (alarm: AlarmEvent) => boolean
}>()
const emit = defineEmits<{
  ackVisible: []
  stopAck: []
  dismissAckOutcome: []
  ack: [alarm: AlarmEvent]
  openScreen: [alarm: AlarmEvent]
  keydown: [event: KeyboardEvent]
}>()
const focusedAlarmId = defineModel<number | null>('focusedAlarmId', { required: true })
const headingId = computed(() => `alarm-heading-${props.regionId}`)
</script>

<style scoped>
.spacer { flex: 1; }
.muted { color: #8796a8; }
.region-head { font-weight: 600; padding: 4px 8px; background: var(--console-header); font-size: 12px; }
.alarm-list { height: 100%; display: flex; flex-direction: column; overflow: hidden; font-size: 12px; container-type: inline-size; }
.alarm-list-head { display: flex; align-items: center; flex-wrap: wrap; flex: 0 0 auto; gap: 4px 12px; min-height: 32px; }
.alarm-context { max-width: 220px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--console-text-secondary); font-weight: 400; }
.alarm-scope { flex-shrink: 0; padding: 0 5px; border: 1px solid var(--console-border-strong); border-radius: 3px; color: var(--console-text-secondary); font-size: 11px; font-weight: 500; line-height: 18px; white-space: nowrap; }
.alarm-scope.is-filtered { border-color: var(--console-accent); color: var(--console-accent); }
.alarm-limit { color: var(--console-text-secondary); font-weight: 400; }
.alarm-batch-progress { color: var(--console-text-secondary); font-weight: 400; }
.console-batch-result { flex: 0 0 auto; padding: 4px 8px; background: var(--console-panel); }
.alarm-all { flex-shrink: 0; padding: 2px; color: var(--console-link); text-underline-offset: 3px; }
.alarm-error { margin: 0; padding: 4px 8px; color: #ffc9c9; background: #5c1a1a; }
.alarm-table-scroll { flex: 1; min-height: 0; overflow: auto; scrollbar-color: #708298 #152238; }
.alarm-table-scroll:focus-visible { outline: 2px solid var(--console-focus); outline-offset: -2px; }
.alarm-table { width: 100%; min-width: 800px; border-collapse: collapse; table-layout: fixed; }
.alarm-level-col { width: 72px; } .alarm-state-col { width: 152px; } .alarm-time-col { width: 164px; } .alarm-action-col { width: 132px; }
.alarm-table th { position: sticky; top: 0; z-index: 1; background: var(--console-header); color: var(--console-text-secondary); text-align: left; font-weight: 500; white-space: nowrap; }
.alarm-table th, .alarm-table td { padding: 4px 8px; border-bottom: 1px solid var(--console-table-border); line-height: 20px; vertical-align: top; }
.alarm-row.lvl-Critical { border-left: 4px solid var(--scada-alarm-critical); } .alarm-row.lvl-Warning { border-left: 4px solid var(--scada-alarm-warning); } .alarm-row.lvl-Info { border-left: 4px solid var(--scada-alarm-info); }
.alarm-row.is-selected { background: #1c334c; }
.alarm-row:focus-visible { outline: 2px solid var(--console-focus); outline-offset: -2px; }
.alarm-keys { color: var(--console-text-secondary); font-weight: 400; }
.alarm-content :deep(.el-tag) { margin-left: 6px; }
.alarm-level { display: inline-block; padding: 0 5px; border-radius: 3px; font-weight: 600; }
.lvl-Critical .alarm-level { color: var(--scada-alarm-critical-ink); background: var(--scada-alarm-critical-chip); } .lvl-Warning .alarm-level { color: var(--scada-alarm-warning-ink); background: var(--scada-alarm-warning-chip); } .lvl-Info .alarm-level { color: var(--scada-alarm-info-ink); background: var(--scada-alarm-info-chip); }
.alarm-state { display: inline-block; margin: 0; padding: 0 5px; border: 1px solid #52647a; border-radius: 3px; font-size: 12px; line-height: 18px; }
.alarm-state.is-returned { border-style: dashed; color: var(--scada-alarm-returned-ink); border-color: var(--scada-alarm-returned); }
.alarm-time { color: var(--console-text-secondary); font-variant-numeric: tabular-nums; white-space: nowrap; }
.alarm-content { display: block; overflow-wrap: anywhere; }
.alarm-action, .alarm-table th:last-child { position: sticky; right: 0; background: var(--console-panel); }
.alarm-table th:last-child { z-index: 2; background: var(--console-header); }
.alarm-action .muted { color: var(--console-text-secondary); }
.alarm-action :deep(.el-button) { --el-button-text-color: var(--console-link); --el-button-hover-text-color: #e2efff; --el-button-disabled-text-color: #9ca8b8; min-height: 24px; margin: 0; padding: 2px 6px; }
.alarm-all:focus-visible, .alarm-action :deep(.el-button:focus-visible) { outline: 2px solid var(--console-focus); outline-offset: 2px; }
.alarm-empty { margin: 0; padding: 12px 8px; color: var(--console-text-secondary); }
@container (max-width: 640px) {
  .alarm-table { min-width: 0; }
  .alarm-table thead { display: none; }
  .alarm-table, .alarm-table tbody, .alarm-table tr, .alarm-table td { display: block; width: auto; }
  .alarm-table tr { padding: 6px 0; border-bottom: 1px solid var(--console-table-border); }
  .alarm-table td { border: 0; padding: 2px 8px; }
  .alarm-action, .alarm-table th:last-child { position: static; }
}
</style>
