<template>
  <section class="overview-section role-digest" data-test="role-digest">
    <div class="toolbar">
      <strong>{{ $t('overviewUx.digest.title') }}</strong>
      <span class="muted tiny">{{ $t('overviewUx.digest.hint') }}</span>
      <span class="spacer" />
      <el-select v-model="role" size="small" class="digest-picker" data-test="role-digest-picker">
        <el-option :label="$t('overviewUx.digest.duty')" value="duty" />
        <el-option :label="$t('overviewUx.digest.leader')" value="leader" />
        <el-option :label="$t('overviewUx.digest.ops')" value="ops" />
      </el-select>
    </div>
    <div class="digest-grid">
      <button
        v-for="item in items" :key="item.id" type="button" class="digest-item"
        :class="{ clickable: canOpen(item.to), [`is-${item.tone}`]: item.tone }"
        :data-test="item.test" @click="open(item.to)"
      >
        <span class="digest-label">{{ item.label }}</span>
        <span class="digest-value">{{ item.value }}</span>
        <span v-if="item.detail" class="digest-detail">{{ item.detail }}</span>
      </button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { oeeApi, type OeeReport, type ProductionShift } from '../api/oee'
import { errorMessage } from '../api/http'
import { visibleNavItems } from '../nav/catalog'
import { useAuthStore } from '../stores/auth'
import { taskAudience } from '../tasks/catalog'
import type { AlarmEvent, AlarmSummary, Health } from '../types'
import { tr } from '../i18n'

type DigestRole = 'duty' | 'leader' | 'ops'
interface DigestItem {
  id: string
  label: string
  value: string
  detail?: string
  test: string
  to: string
  tone?: 'warn' | 'alarm'
}

const props = defineProps<{
  health: Health | null
  summary: AlarmSummary | null
  alarms: AlarmEvent[]
  healthFailed?: boolean
  summaryFailed?: boolean
}>()

const router = useRouter()
const auth = useAuthStore()
const role = ref<DigestRole>(defaultRole())
const oee = ref<OeeReport | null>(null)
const oeeLoading = ref(false)
const oeeLoaded = ref(false)
const oeeError = ref('')
const storageKey = computed(() => `scada_digest_role_${auth.user?.userName || 'anon'}`)
const allowedPaths = computed(() => new Set(visibleNavItems(auth.user).map(item => item.path)))

function defaultRole(): DigestRole {
  const audience = taskAudience(auth.user)
  return audience === 'admin' || audience === 'engineer' ? 'ops' : 'duty'
}

function currentShiftWindow(shifts: ProductionShift[], now: number): { from: number; to: number } | null {
  const date = new Date(now)
  const minute = date.getHours() * 60 + date.getMinutes()
  const shift = shifts.find(item => item.enabled && (item.startMinute <= item.endMinute
    ? minute >= item.startMinute && minute < item.endMinute
    : minute >= item.startMinute || minute < item.endMinute))
  if (!shift) return null
  const from = new Date(now)
  from.setHours(Math.floor(shift.startMinute / 60), shift.startMinute % 60, 0, 0)
  if (shift.startMinute > shift.endMinute && minute < shift.endMinute) from.setDate(from.getDate() - 1)
  const to = new Date(now)
  to.setHours(Math.floor(shift.endMinute / 60), shift.endMinute % 60, 0, 0)
  if (shift.endMinute <= shift.startMinute && minute >= shift.startMinute) to.setDate(to.getDate() + 1)
  return { from: from.getTime(), to: Math.min(to.getTime(), now) }
}

async function loadOee(): Promise<void> {
  if (oeeLoading.value || oeeLoaded.value) return
  oeeLoading.value = true
  oeeError.value = ''
  try {
    const shifts = await oeeApi.shifts()
    const window = currentShiftWindow(shifts, Date.now())
    if (!window) {
      oeeLoaded.value = true
      return
    }
    oee.value = await oeeApi.analytics({ from: window.from, to: window.to })
    oeeLoaded.value = true
  } catch (error) {
    oeeError.value = errorMessage(error, tr('overviewUx.digest.oeeUnavailable'))
    oeeLoaded.value = true
  } finally {
    oeeLoading.value = false
  }
}

const longRunning = computed(() => {
  const cutoff = Date.now() - 8 * 60 * 60 * 1000
  return props.alarms.filter(alarm => !alarm.endTs && alarm.startTs < cutoff).length
})

const items = computed<DigestItem[]>(() => {
  if (role.value === 'leader') {
    if (oeeLoading.value) {
      return [{
        id: 'leader',
        label: tr('overviewUx.digest.shiftOutput'),
        value: '…',
        detail: tr('overviewUx.digest.loading'),
        test: 'digest-leader-output',
        to: '/oee'
      }]
    }
    if (!oee.value) {
      return [{
        id: 'leader',
        label: tr('overviewUx.digest.shiftOutput'),
        value: '--',
        detail: oeeError.value || tr('overviewUx.digest.oeeUnavailable'),
        test: 'digest-leader-output',
        to: '/oee'
      }]
    }
    const kpi = oee.value.kpi
    return [
      {
        id: 'leader-output',
        label: tr('overviewUx.digest.shiftOutput'),
        value: `${kpi.good} / ${kpi.total}`,
        detail: tr('overviewUx.digest.shiftOutputDetail', [kpi.good, kpi.total]),
        test: 'digest-leader-output',
        to: '/oee'
      },
      {
        id: 'leader-quality',
        label: tr('overviewUx.digest.shiftQuality'),
        value: kpi.quality == null ? '--' : `${(kpi.quality * 100).toFixed(1)}%`,
        detail: tr('overviewUx.digest.shiftQualityDetail'),
        test: 'digest-leader-quality',
        to: '/oee'
      }
    ]
  }
  if (role.value === 'ops') {
    const health = props.health
    if (!health) {
      return [{
        id: 'ops',
        label: tr('overviewUx.digest.backlog'),
        value: '--',
        detail: props.healthFailed ? tr('overviewUx.fetchFailed') : tr('overviewUx.digest.unavailable'),
        test: 'digest-ops-backlog',
        to: '/realtime'
      }]
    }
    const warnings = health.warnings?.length ?? 0
    return [
      {
        id: 'ops-backlog',
        label: tr('overviewUx.digest.backlog'),
        value: `${health.busBacklog}`,
        detail: tr('overviewUx.digest.backlogDetail'),
        test: 'digest-ops-backlog',
        to: '/realtime',
        tone: health.busBacklog > 0 ? 'warn' : undefined
      },
      {
        id: 'ops-disk',
        label: tr('overviewUx.digest.disk'),
        value: `${health.disk?.freeGb ?? '-'} GB`,
        detail: tr('overviewUx.digest.diskDetail'),
        test: 'digest-ops-disk',
        to: '/system?tab=health',
        tone: (health.disk?.freeGb ?? 99) < 5 ? 'alarm' : undefined
      },
      {
        id: 'ops-warnings',
        label: tr('overviewUx.digest.warnings'),
        value: `${warnings}`,
        detail: tr('overviewUx.digest.warningsDetail'),
        test: 'digest-ops-warnings',
        to: '/system?tab=health',
        tone: warnings > 0 ? 'warn' : undefined
      }
    ]
  }
  const summary = props.summary
  const unack = summary?.unack ?? 0
  const returned = summary?.rtnUnack ?? 0
  const failed = props.summaryFailed ? tr('overviewUx.fetchFailed') : ''
  return [
    {
      id: 'duty-handover',
      label: tr('overviewUx.digest.handover'),
      value: `${unack + returned}`,
      detail: failed || tr('overviewUx.digest.handoverDetail', [unack, returned]),
      test: 'digest-duty-handover',
      to: '/handover',
      tone: unack + returned > 0 ? 'warn' : undefined
    },
    {
      id: 'duty-long',
      label: tr('overviewUx.digest.longRunning'),
      value: `${longRunning.value}`,
      detail: failed || tr('overviewUx.digest.longRunningDetail'),
      test: 'digest-duty-long',
      to: '/alarms?state=unack',
      tone: longRunning.value > 0 ? 'warn' : undefined
    }
  ]
})

function canOpen(to: string): boolean {
  return allowedPaths.value.has(to.split('?')[0])
}

function open(to: string): void {
  if (canOpen(to)) void router.push(to)
}

onMounted(() => {
  try {
    const saved = localStorage.getItem(storageKey.value)
    if (saved === 'duty' || saved === 'leader' || saved === 'ops') role.value = saved
  } catch {
    /* local storage unavailable */
  }
  if (role.value === 'leader') void loadOee()
})

watch(role, value => {
  try {
    localStorage.setItem(storageKey.value, value)
  } catch {
    /* local storage unavailable */
  }
  if (value === 'leader') void loadOee()
})
</script>

<style scoped>
.role-digest .toolbar { margin-bottom: 10px; }
.digest-picker { width: 116px; }
.digest-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 180px), 1fr));
  gap: 10px;
}
.digest-item {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 3px;
  padding: 12px 14px;
  border: 1px solid var(--scada-border);
  border-radius: var(--scada-radius-sm);
  background: var(--scada-panel-muted);
  color: var(--scada-text);
  text-align: left;
  font: inherit;
}
.digest-item.clickable { cursor: pointer; }
.digest-item.clickable:hover,
.digest-item.clickable:focus-visible {
  border-color: var(--scada-accent-ink);
  box-shadow: var(--scada-shadow-sm);
  outline: none;
}
.digest-item.is-warn { border-left: 3px solid var(--scada-alarm-warning); }
.digest-item.is-alarm { border-left: 3px solid var(--scada-alarm-critical); }
.digest-label { color: var(--scada-text-muted); font-size: 11px; font-weight: 600; letter-spacing: 0.08em; }
.digest-value { font-size: 22px; font-weight: 650; }
.digest-detail { color: var(--scada-text-secondary); font-size: 12px; }
@media (max-width: 767px) {
  .digest-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .digest-picker { width: 104px; }
}
</style>