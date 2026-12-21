<template>
  <el-alert
    v-if="embedded && snapshot && (blocked || reminder)"
    :type="blocked ? 'error' : 'warning'"
    :closable="false"
    show-icon
    class="license-runtime-banner"
    data-test="license-runtime-banner"
    :title="headline"
  >
    <p class="license-hint">{{ blocked ? $t('license.blockedHint') : $t('license.warningHint') }}</p>
  </el-alert>
  <el-dialog
    v-if="!embedded" v-model="visible"
    :title="blocked ? $t('license.blockedTitle') : $t('license.reminderTitle')"
    width="560px"
    :close-on-click-modal="false"
    :close-on-press-escape="false"
    :show-close="false"
    append-to-body
    data-test="license-dialog"
  >
    <el-alert :type="blocked ? 'error' : 'warning'" :closable="false" :title="headline" show-icon />
    <p class="license-hint">{{ blocked ? $t('license.blockedHint') : $t('license.warningHint') }}</p>
    <el-descriptions v-if="snapshot" :column="1" border size="small">
      <el-descriptions-item :label="$t('license.machineId')">
        <code class="machine">{{ snapshot.machineId }}</code>
      </el-descriptions-item>
      <el-descriptions-item v-if="snapshot.expiresAt" :label="$t('license.expiresAt')">
        {{ formatTime(Date.parse(snapshot.expiresAt)) }}
      </el-descriptions-item>
      <el-descriptions-item :label="$t('license.daysRemaining')">{{ snapshot.daysRemaining }}</el-descriptions-item>
      <el-descriptions-item v-if="snapshot.nextReminderAt" :label="$t('license.nextReminderAt')">
        {{ formatTime(Date.parse(snapshot.nextReminderAt)) }}
      </el-descriptions-item>
      <el-descriptions-item v-if="snapshot.renewalContact" :label="$t('license.renewalContact')">
        {{ snapshot.renewalContact }}
      </el-descriptions-item>
    </el-descriptions>
    <el-table v-if="snapshot?.impact?.length" :data="snapshot.impact" size="small" border class="impact-table" data-test="license-impact">
      <el-table-column :label="$t('license.impactColumnCapability')" width="100">
        <template #default="{ row }">{{ $t(`license.capability.${row.capability}`) }}</template>
      </el-table-column>
      <el-table-column :label="$t('license.impactColumnCurrent')" width="120">
        <template #default="{ row }">{{ dispositionLabel(row.current) }}</template>
      </el-table-column>
      <el-table-column :label="$t('license.impactColumnAfterExpiry')" min-width="140">
        <template #default="{ row }">
          {{ dispositionLabel(row.afterExpiry) }}
          <span v-if="row.backgroundContinues" class="background-note">{{ $t(`license.background.${row.capability}`) }}</span>
        </template>
      </el-table-column>
    </el-table>
    <template #footer>
      <el-button v-if="!blocked" @click="dismissToday">{{ $t('license.later') }}</el-button>
      <el-button type="primary" @click="goActivate">{{ $t('license.goActivate') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import { licenseApi, type LicenseDisposition, type LicenseSnapshot } from '../api/license'
import { usePolling } from '../composables/usePolling'
import { tr } from '../i18n'
import { formatTime } from '../utils'

withDefaults(defineProps<{ embedded?: boolean }>(), { embedded: false })
const WARN_KEY = 'scada_license_warned_on'
const auth = useAuthStore()
const router = useRouter()
const snapshot = ref<LicenseSnapshot | null>(null)
const visible = ref(false)
const blocked = computed(() => snapshot.value?.blocked === true)
// 提醒节奏来自服务端（Scada:License:ReminderDays）：任一分档已到达即进入提醒；旧快照没有 reminders 时退回原 15 天规则。
const reminder = computed(() => {
  const current = snapshot.value
  if (!current || blocked.value) return false
  if (current.status === 'ExpiringSoon') return true
  if (current.reminders?.some(stage => stage.reached)) return true
  return current.status === 'Trial' && current.daysRemaining <= 15
})
const headline = computed(() => {
  const current = snapshot.value
  if (!current) return ''
  if (current.blocked) return current.message || tr('license.blockedTitle')
  if (current.status === 'ExpiringSoon') return current.message || tr('license.reminderTitle')
  return tr('license.reminderCountdown', [current.daysRemaining])
})

function dispositionLabel(value: LicenseDisposition): string {
  return tr(`license.disposition.${value}`)
}

function todayKey(): string {
  return new Date().toISOString().slice(0, 10)
}

function maybeWarn(): void {
  const current = snapshot.value
  if (!current) return
  if (current.blocked) {
    visible.value = true
    return
  }
  if (reminder.value && localStorage.getItem(WARN_KEY) !== todayKey()) visible.value = true
}

async function refresh(): Promise<void> {
  if (!auth.user) return
  try {
    snapshot.value = await licenseApi.get()
    maybeWarn()
  } catch {
    // 服务不可达或未登录：不打扰用户，等下一轮。
  }
}

function dismissToday(): void {
  if (blocked.value) return
  localStorage.setItem(WARN_KEY, todayKey())
  visible.value = false
}

function goActivate(): void {
  if (!blocked.value) localStorage.setItem(WARN_KEY, todayKey())
  visible.value = false
  void router.push('/license')
}

usePolling(refresh, 60_000)
onMounted(refresh)
</script>

<style scoped>
.license-hint {
  margin: 12px 0;
  color: var(--el-text-color-regular);
  line-height: 1.6;
}
.machine {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  letter-spacing: 0.5px;
}
.impact-table {
  margin-top: 12px;
}
.background-note {
  display: block;
  color: var(--el-text-color-secondary);
  font-size: 12px;
}
</style>