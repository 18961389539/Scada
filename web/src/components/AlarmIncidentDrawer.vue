<template>
  <el-drawer v-model="visible" :title="$t('alarmsView.incidentTitle')" size="min(960px, 100%)" data-test="alarm-incidents">
    <p class="tiny muted">{{ $t('alarmsView.incidentHint') }}</p>
    <div class="toolbar wrap incident-toolbar">
      <el-date-picker v-model="range" type="datetimerange" :start-placeholder="$t('alarmAnalytics.from')" :end-placeholder="$t('alarmAnalytics.to')" :aria-label="$t('common.timeRange')" style="width: 340px" data-test="alarm-incident-range" />
      <el-select v-model="windowMinutes" style="width: 160px" data-test="alarm-incident-window" :aria-label="$t('alarmsView.incidentWindow')">
        <el-option v-for="m in [5, 10, 30, 60]" :key="m" :value="m" :label="$t('alarmsView.incidentWindowOption', [m])" />
      </el-select>
      <el-button :icon="Refresh" :loading="loading" data-test="alarm-incidents-refresh" @click="load">{{ $t('alarmsView.incidentRefresh') }}</el-button>
    </div>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="alarm-incidents-error" />
    <el-empty v-if="!loading && report && !report.groups.length" :description="$t('alarmsView.incidentEmpty')" data-test="alarm-incidents-empty" />
    <el-collapse v-else-if="report" v-model="openGroups" class="incident-groups">
      <el-collapse-item v-for="(group, index) in report.groups" :key="`${group.deviceId}-${group.startTs}-${index}`" :name="String(index)">
        <template #title>
          <div class="incident-title">
            <strong>{{ group.deviceName }}</strong>
            <el-tag size="small" :type="group.rootCause ? 'warning' : 'info'">{{ group.rootCause ? $t('alarmsView.incidentRootCommunication') : $t('alarmsView.incidentNoRoot') }}</el-tag>
            <span class="tiny muted">{{ formatTime(group.startTs) }} → {{ formatTime(group.endTs) }} · {{ $t('alarmsView.incidentCount', [group.events.length]) }}</span>
          </div>
        </template>
        <p class="tiny"><span class="muted">{{ $t('alarmsView.incidentFirst') }}：</span>{{ group.firstEvent.message }} · {{ formatTime(group.firstEvent.startTs) }}</p>
        <p v-if="group.rootCause" class="tiny" data-test="alarm-incident-root">
          <span class="muted">{{ $t('alarmsView.incidentEvidence') }}：</span>
          <el-tag v-for="id in group.rootCause.evidenceEventIds" :key="id" size="small" type="warning">#{{ id }}</el-tag>
        </p>
        <el-table :data="group.events" size="small" :row-class-name="rowClassFor(group)">
          <el-table-column :label="$t('alarmAnalytics.start')" width="165" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.startTs) }}</template></el-table-column>
          <el-table-column prop="message" :label="$t('alarmAnalytics.alarm')" min-width="200" show-overflow-tooltip />
          <el-table-column :label="$t('alarmAnalytics.priority')" width="90" show-overflow-tooltip><template #default="{ row }"><el-tag :type="levelType(row.level)" size="small">{{ levelLabel(row.level) }}</el-tag></template></el-table-column>
          <el-table-column :label="$t('alarmsView.incidentAckState')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.acknowledged ? $t('overviewStatus.acked') : $t('alarmsView.unacknowledged') }}</template></el-table-column>
          <el-table-column :label="$t('alarmsView.incidentRecoveryState')" width="110" show-overflow-tooltip><template #default="{ row }">{{ row.recovered ? $t('overviewStatus.returned') : $t('alarmAnalytics.active') }}</template></el-table-column>
          <el-table-column :label="$t('alarmsView.incidentFlags')" width="150" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag v-if="row.firstUp" size="small" type="warning">FirstUp</el-tag>
              <el-tag v-if="row.firstOut" size="small" type="danger">FirstOut</el-tag>
              <span v-if="!row.firstUp && !row.firstOut">—</span>
            </template>
          </el-table-column>
        </el-table>
      </el-collapse-item>
    </el-collapse>
  </el-drawer>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Refresh } from '@element-plus/icons-vue'
import { alarmAnalyticsApi, type AlarmIncidentEvent, type AlarmIncidentGroup, type AlarmIncidentReport } from '../api/alarmAnalytics'
import { errorMessage } from '../api/http'
import { formatTime, levelLabel, levelType } from '../utils'
import { tr } from '../i18n'

const props = defineProps<{ modelValue: boolean }>()
const emit = defineEmits<{ 'update:modelValue': [boolean] }>()
const visible = computed({ get: () => props.modelValue, set: value => emit('update:modelValue', value) })
const range = ref<[Date, Date]>([new Date(Date.now() - 24 * 3600_000), new Date()])
const windowMinutes = ref(10)
const report = ref<AlarmIncidentReport | null>(null)
const openGroups = ref<string[]>([])
const loading = ref(false), error = ref('')

function rowClassFor(group: AlarmIncidentGroup) {
  return ({ row }: { row: AlarmIncidentEvent }): string => incidentRowClass(group, row)
}
function incidentRowClass(group: AlarmIncidentGroup, row: AlarmIncidentEvent): string {
  const classes: string[] = []
  if (row.id === group.firstEvent.id) classes.push('incident-first-row')
  if (group.rootCause?.evidenceEventIds.includes(row.id)) classes.push('incident-evidence-row')
  return classes.join(' ')
}
async function load(): Promise<void> {
  if (loading.value) return
  const [from, to] = range.value ?? []
  if (!from || !to || from.getTime() >= to.getTime()) { error.value = tr('trendsView.invalidRange'); return }
  loading.value = true; error.value = ''
  try {
    report.value = await alarmAnalyticsApi.incidents({ from: from.getTime(), to: to.getTime(), windowMinutes: windowMinutes.value })
    openGroups.value = report.value.groups.map((_, index) => String(index))
  } catch (cause) { error.value = errorMessage(cause, tr('alarmAnalytics.loadFailed')) }
  finally { loading.value = false }
}
watch(() => props.modelValue, open => { if (open) void load() }, { immediate: true })
</script>

<style scoped>
.incident-toolbar { margin-bottom: 12px; }
.incident-title { display: flex; align-items: center; gap: 10px; min-width: 0; }
.incident-groups :deep(.incident-first-row) { background: var(--el-color-warning-light-9); }
.incident-groups :deep(.incident-evidence-row) { outline: 1px solid var(--el-color-warning); }
</style>