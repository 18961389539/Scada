<template>
  <div class="page" data-test="kiosk-playlists-page">
    <header class="page-header">
      <div>
        <h1>{{ $t('kioskPlaylists.title') }}</h1>
        <p class="help">{{ $t('kioskPlaylists.subtitle') }}</p>
      </div>
      <div class="header-actions">
        <el-button :loading="loading" data-test="kiosk-playlists-refresh" @click="reload">{{ $t('kioskPlaylists.refresh') }}</el-button>
        <el-button type="primary" data-test="kiosk-playlists-add" @click="openEditor()">{{ $t('kioskPlaylists.add') }}</el-button>
      </div>
    </header>
    <el-alert v-if="loadError" :title="loadError" type="error" show-icon :closable="false" data-test="kiosk-playlists-error" />
    <el-alert v-if="screenError" :title="screenError" type="warning" show-icon :closable="false" data-test="kiosk-playlists-screens-error">
      <template #default><el-button link type="primary" :loading="loading" data-test="kiosk-playlists-screens-retry" @click="reload">{{ $t('common.retry') }}</el-button></template>
    </el-alert>
    <el-table v-loading="loading" :data="playlists" stripe empty-text="" data-test="kiosk-playlists-table">
      <el-table-column :label="$t('kioskPlaylists.name')" prop="name" min-width="160" />
      <el-table-column :label="$t('kioskPlaylists.screens')" min-width="260">
        <template #default="{ row }">
          <div class="screen-ref-list" data-test="kiosk-playlist-screen-refs">
            <span v-for="(id, index) in row.screenIds" :key="id" class="screen-ref" :class="{ 'screen-ref-missing': !screenName(id) }">
              <template v-if="index"> → </template>{{ screenText(id) }}
            </span>
          </div>
          <el-button v-if="!screenError && row.screenIds.some((id: number) => !screenName(id))" link type="primary" data-test="kiosk-playlist-replace-screens" @click="openEditor(row)">{{ $t('kioskPlaylists.replaceMissingScreens') }}</el-button>
        </template>
      </el-table-column>
      <el-table-column :label="$t('kioskPlaylists.interval')" width="120">
        <template #default="{ row }">{{ $t('kioskPlaylists.intervalValue', [row.intervalSeconds]) }}</template>
      </el-table-column>
      <el-table-column :label="$t('kioskPlaylists.mode')" width="120">
        <template #default="{ row }">{{ $t(row.monitorOnly ? 'kioskPlaylists.monitorOnly' : 'kioskPlaylists.controlAllowed') }}</template>
      </el-table-column>
      <el-table-column :label="$t('kioskPlaylists.lastSaved')" min-width="180">
        <template #default="{ row }">{{ row.updatedBy }} · {{ formatTime(row.updatedTs) }}</template>
      </el-table-column>
      <el-table-column :label="$t('kioskPlaylists.terminalAck')" min-width="200">
        <template #default="{ row }">
          <span v-if="row.ackRevision == null || row.ackTs == null" class="muted" data-test="kiosk-playlist-unacknowledged">{{ $t('kioskPlaylists.notAcknowledged') }}</span>
          <span v-else-if="row.ackRevision === row.revision" data-test="kiosk-playlist-acknowledged">{{ ackText(row) }}</span>
          <span v-else class="warning" data-test="kiosk-playlist-old-ack">{{ $t('kioskPlaylists.oldRevisionAcknowledged', [row.ackRevision]) }}<br />{{ ackText(row) }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('kioskPlaylists.actions')" width="330" fixed="right">
        <template #default="{ row }">
          <el-button size="small" data-test="kiosk-playlist-start" @click="startKiosk(row)">{{ $t('kioskPlaylists.start') }}</el-button>
          <el-button size="small" data-test="kiosk-playlist-edit" @click="openEditor(row)">{{ $t('kioskPlaylists.edit') }}</el-button>
          <el-button size="small" data-test="kiosk-playlist-records" @click="openRecords(row)">{{ $t('kioskPlaylists.records') }}</el-button>
          <el-button size="small" type="danger" plain data-test="kiosk-playlist-delete" @click="remove(row)">{{ $t('kioskPlaylists.delete') }}</el-button>
        </template>
      </el-table-column>
    </el-table>
    <el-empty v-if="!loading && !playlists.length && !loadError" :description="$t('kioskPlaylists.empty')" data-test="kiosk-playlists-empty" />

    <el-dialog v-model="editorVisible" :title="$t(editing ? 'kioskPlaylists.editTitle' : 'kioskPlaylists.addTitle')" class="playlist-dialog" data-test="kiosk-playlist-editor" @closed="resetEditor">
      <el-form label-position="top" @submit.prevent>
        <el-form-item :label="$t('kioskPlaylists.name')">
          <el-input v-model="form.name" maxlength="100" show-word-limit data-test="kiosk-playlist-name" />
        </el-form-item>
        <el-form-item :label="$t('kioskPlaylists.screenOrder')">
          <p class="help">{{ $t('kioskPlaylists.screenOrderHelp') }}</p>
          <el-alert v-if="screenError" :title="screenError" type="warning" show-icon :closable="false">
            <template #default><el-button link type="primary" :loading="loading" data-test="kiosk-playlist-editor-screens-retry" @click="reload">{{ $t('common.retry') }}</el-button></template>
          </el-alert>
          <div v-if="missingScreenIds.length" class="missing-screens" data-test="kiosk-playlist-missing-screens">
            <p class="hint">{{ $t('kioskPlaylists.missingScreensHelp') }}</p>
            <div v-for="id in missingScreenIds" :key="id" class="missing-screen-row">
              <span class="warning">{{ $t('kioskPlaylists.screenMissing', [id]) }}</span>
              <el-button link type="danger" :data-test="`kiosk-playlist-remove-missing-${id}`" @click="removeScreen(id)">{{ $t('kioskPlaylists.removeMissingScreen') }}</el-button>
            </div>
          </div>
          <div class="screen-picker">
            <el-checkbox-group v-model="form.screenIds" data-test="kiosk-playlist-screens">
              <el-checkbox v-for="screen in publishedScreens" :key="screen.id" :value="screen.id">{{ screen.name }}</el-checkbox>
            </el-checkbox-group>
          </div>
          <div v-if="form.screenIds.length" class="screen-order" data-test="kiosk-playlist-order">
            <div v-for="(id, index) in form.screenIds" :key="id" class="screen-order-row">
              <span :class="{ warning: !screenName(id) }">{{ index + 1 }}. {{ screenText(id) }}</span>
              <el-button size="small" :disabled="index === 0" @click="moveScreen(index, -1)">{{ $t('kioskPlaylists.moveUp') }}</el-button>
              <el-button size="small" :disabled="index === form.screenIds.length - 1" @click="moveScreen(index, 1)">{{ $t('kioskPlaylists.moveDown') }}</el-button>
            </div>
          </div>
        </el-form-item>
        <el-form-item :label="$t('kioskPlaylists.interval')">
          <el-input-number v-model="form.intervalSeconds" :min="2" :max="600" data-test="kiosk-playlist-interval" />
        </el-form-item>
        <el-form-item>
          <el-checkbox v-model="form.monitorOnly" data-test="kiosk-playlist-monitor-only">{{ $t('kioskPlaylists.monitorOnly') }}</el-checkbox>
          <p class="hint" data-test="kiosk-playlist-monitor-hint">{{ $t('kioskPlaylists.monitorOnlyHint') }}</p>
        </el-form-item>
        <el-form-item :label="$t('kioskPlaylists.alarmPause')">
          <el-checkbox v-model="form.pauseOnAlarm" data-test="kiosk-playlist-pause-on-alarm" @change="onPauseToggle">{{ $t('kioskPlaylists.pauseOnAlarm') }}</el-checkbox>
          <p class="hint" data-test="kiosk-playlist-pause-hint">{{ $t('kioskPlaylists.pauseOnAlarmHint') }}</p>
          <el-checkbox-group v-if="form.pauseOnAlarm" v-model="form.pauseAlarmLevels" data-test="kiosk-playlist-pause-levels">
            <el-checkbox value="Critical" data-test="kiosk-playlist-pause-critical">{{ $t('kioskPlaylists.levelCritical') }}</el-checkbox>
            <el-checkbox value="Warning" data-test="kiosk-playlist-pause-warning">{{ $t('kioskPlaylists.levelWarning') }}</el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="editorVisible = false">{{ $t('kioskPlaylists.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" data-test="kiosk-playlist-save" @click="save">{{ $t('kioskPlaylists.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="recordsVisible" :title="recordsTitle" class="records-dialog" data-test="kiosk-records-dialog">
      <div class="records-toolbar">
        <el-button size="small" :loading="recordsLoading" data-test="kiosk-records-refresh" @click="loadRecords">{{ $t('kioskPlaylists.recordsRefresh') }}</el-button>
      </div>
      <el-alert v-if="recordsError" :title="recordsError" type="error" show-icon :closable="false" data-test="kiosk-records-error" />
      <section class="records-section">
        <h3>{{ $t('kioskPlaylists.displays') }}</h3>
        <el-table v-loading="recordsLoading" :data="displays" size="small" stripe empty-text="" data-test="kiosk-displays-table">
          <el-table-column :label="$t('kioskPlaylists.displayUser')" min-width="150">
            <template #default="{ row }">{{ row.userName }} · {{ row.terminalId }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.displaySite')" prop="siteName" min-width="100" />
          <el-table-column :label="$t('kioskPlaylists.displayScreen')" min-width="140">
            <template #default="{ row }">{{ row.screenId != null ? screenText(row.screenId) : '—' }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.displayVersion')" width="96">
            <template #default="{ row }">{{ row.screenRevision != null ? `r${row.screenRevision}` : '—' }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.displayLastData')" min-width="150">
            <template #default="{ row }">{{ row.lastValidDataTs != null ? formatTime(row.lastValidDataTs) : '—' }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.displayOnline')" width="88">
            <template #default="{ row }">
              <el-tag :type="row.online ? 'success' : 'info'" size="small" :data-test="`kiosk-display-online-${row.dutyId}`" :data-online="row.online ? 'true' : 'false'">
                {{ $t(row.online ? 'kioskPlaylists.displayOnlineYes' : 'kioskPlaylists.displayOnlineNo') }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.displayLastSeen')" min-width="150">
            <template #default="{ row }">{{ formatTime(row.lastSeenTs) }}</template>
          </el-table-column>
        </el-table>
        <p v-if="!recordsLoading && !displays.length" class="muted" data-test="kiosk-displays-empty">{{ $t('kioskPlaylists.displaysEmpty') }}</p>
      </section>
      <section class="records-section">
        <h3>{{ $t('kioskPlaylists.dwells') }}</h3>
        <el-table :data="dwells" size="small" stripe empty-text="" data-test="kiosk-dwells-table">
          <el-table-column :label="$t('kioskPlaylists.dwellPeriod')" min-width="220">
            <template #default="{ row }">{{ formatTime(row.startedTs) }} → {{ formatTime(row.endedTs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.dwellDuration')" width="90">
            <template #default="{ row }">{{ $t('kioskPlaylists.intervalValue', [Math.max(0, Math.round(row.durationMs / 1000))]) }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.dwellScreen')" min-width="140">
            <template #default="{ row }">{{ screenText(row.screenId) }}{{ row.screenRevision != null ? ` · r${row.screenRevision}` : '' }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.dwellTrigger')" min-width="100">
            <template #default="{ row }">{{ labelText('triggerKeys', row.trigger) }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.dwellEndReason')" min-width="100">
            <template #default="{ row }">{{ labelText('endReasonKeys', row.endReason) }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.displayUser')" min-width="140">
            <template #default="{ row }">{{ row.userName }} · {{ row.terminalId }}</template>
          </el-table-column>
        </el-table>
        <p v-if="!recordsLoading && !dwells.length" class="muted" data-test="kiosk-dwells-empty">{{ $t('kioskPlaylists.dwellsEmpty') }}</p>
      </section>
      <section class="records-section">
        <h3>{{ $t('kioskPlaylists.confirmations') }}</h3>
        <el-table :data="confirmations" size="small" stripe empty-text="" data-test="kiosk-confirmations-table">
          <el-table-column :label="$t('kioskPlaylists.confirmationTime')" min-width="160">
            <template #default="{ row }">{{ formatTime(row.confirmedTs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.confirmationRevision')" width="110">
            <template #default="{ row }">r{{ row.playlistRevision }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.confirmationOperator')" min-width="150">
            <template #default="{ row }">{{ row.userName }} · {{ row.terminalId }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.confirmationWorkstation')" min-width="120">
            <template #default="{ row }">{{ row.workstation || '—' }}</template>
          </el-table-column>
          <el-table-column :label="$t('kioskPlaylists.dwellScreen')" min-width="120">
            <template #default="{ row }">{{ row.screenId != null ? screenText(row.screenId) : '—' }}</template>
          </el-table-column>
        </el-table>
        <p v-if="!recordsLoading && !confirmations.length" class="muted" data-test="kiosk-confirmations-empty">{{ $t('kioskPlaylists.confirmationsEmpty') }}</p>
      </section>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { openUrl } from '../runtime/openUrl'
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { errorMessage } from '../api/http'
import {
  kioskPlaylistApi,
  type KioskConfirmationRecord,
  type KioskDisplayStatus,
  type KioskDwellRecord,
  type KioskPlaylist
} from '../api/kioskPlaylists'
import { screenApi } from '../api/screens'
import { tr } from '../i18n'
import { formatTime } from '../utils'
import type { ScreenSummary } from '../screens/model'

const loading = ref(false), saving = ref(false), loadError = ref(''), screenError = ref('')
const playlists = ref<KioskPlaylist[]>([])
const publishedScreens = ref<ScreenSummary[]>([])
const editorVisible = ref(false)
const editing = ref<KioskPlaylist | null>(null)
const form = reactive({
  name: '',
  screenIds: [] as number[],
  intervalSeconds: 20,
  monitorOnly: false,
  pauseOnAlarm: true,
  pauseAlarmLevels: ['Critical', 'Warning'] as string[]
})

const recordsVisible = ref(false)
const recordsLoading = ref(false)
const recordsError = ref('')
const recordsPlaylist = ref<KioskPlaylist | null>(null)
const displays = ref<KioskDisplayStatus[]>([])
const dwells = ref<KioskDwellRecord[]>([])
const confirmations = ref<KioskConfirmationRecord[]>([])

const triggerKeys: Record<string, string> = {
  initial: 'kioskPlaylists.triggerInitial',
  carousel: 'kioskPlaylists.triggerCarousel',
  jump: 'kioskPlaylists.triggerJump',
  'alarm-focus': 'kioskPlaylists.triggerAlarmFocus',
  resume: 'kioskPlaylists.triggerResume',
  restored: 'kioskPlaylists.triggerRestored'
}
const endReasonKeys: Record<string, string> = {
  rotated: 'kioskPlaylists.endRotated',
  jump: 'kioskPlaylists.endJump',
  'alarm-focus': 'kioskPlaylists.endAlarmFocus',
  left: 'kioskPlaylists.endLeft',
  offline: 'kioskPlaylists.endOffline',
  stopped: 'kioskPlaylists.endStopped'
}
const labelMaps: Record<string, Record<string, string>> = { triggerKeys, endReasonKeys }
function labelText(mapName: string, value: string): string {
  const key = labelMaps[mapName]?.[value]
  return key ? tr(key) : value
}

const recordsTitle = computed(() => recordsPlaylist.value ? tr('kioskPlaylists.recordsTitle', [recordsPlaylist.value.name]) : '')

function screenName(id: number): string | undefined {
  return publishedScreens.value.find(item => item.id === id)?.name
}
function screenText(id: number): string {
  const name = screenName(id)
  if (name) return name
  return screenError.value ? tr('kioskPlaylists.screenUnverified', [id]) : tr('kioskPlaylists.screenMissing', [id])
}
const missingScreenIds = computed(() => screenError.value ? [] : form.screenIds.filter(id => !screenName(id)))
function removeScreen(id: number): void { form.screenIds = form.screenIds.filter(item => item !== id) }
function ackText(row: KioskPlaylist): string { return `${row.ackBy || '—'} · ${formatTime(row.ackTs ?? 0)}` }
async function reload(): Promise<void> {
  loading.value = true
  loadError.value = ''
  try {
    const [listResult, screensResult] = await Promise.allSettled([
      kioskPlaylistApi.list(),
      screenApi.list()
    ])
    if (listResult.status === 'fulfilled') {
      playlists.value = listResult.value
      loadError.value = ''
    } else {
      loadError.value = errorMessage(listResult.reason, tr('kioskPlaylists.loadFailed'))
    }
    if (screensResult.status === 'fulfilled') {
      publishedScreens.value = screensResult.value.filter(item => item.publishedRevision != null)
      screenError.value = ''
    } else {
      screenError.value = errorMessage(screensResult.reason, tr('kioskPlaylists.screensFailed'))
    }
  } finally {
    loading.value = false
  }
}
function openEditor(row?: KioskPlaylist): void {
  editing.value = row ?? null
  form.name = row?.name ?? ''
  form.screenIds = [...(row?.screenIds ?? [])]
  form.intervalSeconds = row?.intervalSeconds ?? 20
  form.monitorOnly = row?.monitorOnly ?? false
  form.pauseOnAlarm = row?.pauseOnAlarm ?? true
  const levels = row?.pauseAlarmLevels
  form.pauseAlarmLevels = Array.isArray(levels) && levels.length ? [...levels] : ['Critical', 'Warning']
  editorVisible.value = true
}
function onPauseToggle(enabled: unknown): void {
  if (enabled && !form.pauseAlarmLevels.length) form.pauseAlarmLevels = ['Critical', 'Warning']
}
function resetEditor(): void {
  editing.value = null
}
function moveScreen(index: number, delta: number): void {
  const next = index + delta
  if (next < 0 || next >= form.screenIds.length) return
  const copy = [...form.screenIds]
  const [item] = copy.splice(index, 1)
  copy.splice(next, 0, item!)
  form.screenIds = copy
}
async function save(): Promise<void> {
  const name = form.name.trim()
  if (!name) { ElMessage.warning(tr('kioskPlaylists.nameRequired')); return }
  if (form.screenIds.length < 1) { ElMessage.warning(tr('kioskPlaylists.screensRequired')); return }
  saving.value = true
  try {
    const payload = {
      name,
      screenIds: form.screenIds,
      intervalSeconds: form.intervalSeconds,
      monitorOnly: form.monitorOnly,
      pauseOnAlarm: form.pauseOnAlarm,
      pauseAlarmLevels: form.pauseOnAlarm ? [...form.pauseAlarmLevels] : [],
      revision: editing.value?.revision
    }
    if (editing.value) await kioskPlaylistApi.save(editing.value.id, payload)
    else await kioskPlaylistApi.create(payload)
    ElMessage.success(tr('kioskPlaylists.saved'))
    editorVisible.value = false
    await reload()
  } catch (reason) {
    ElMessage.error(errorMessage(reason, tr('kioskPlaylists.saveFailed')))
  } finally {
    saving.value = false
  }
}
async function remove(row: KioskPlaylist): Promise<void> {
  try {
    await ElMessageBox.confirm(tr('kioskPlaylists.deleteConfirm', [row.name]), tr('kioskPlaylists.delete'), { type: 'warning' })
  } catch { return }
  try {
    await kioskPlaylistApi.remove(row.id, row.revision)
    ElMessage.success(tr('kioskPlaylists.deleted'))
    await reload()
  } catch (reason) {
    ElMessage.error(errorMessage(reason, tr('kioskPlaylists.deleteFailed')))
  }
}
function startKiosk(row: KioskPlaylist): void {
  const url = `/kiosk/playlists/${row.id}`
  void openUrl(url, `scada-kiosk-playlist-${row.id}`, 'noopener')
}
function openRecords(row: KioskPlaylist): void {
  recordsPlaylist.value = row
  displays.value = []
  dwells.value = []
  confirmations.value = []
  recordsError.value = ''
  recordsVisible.value = true
  void loadRecords()
}
async function loadRecords(): Promise<void> {
  const target = recordsPlaylist.value
  if (!target) return
  recordsLoading.value = true
  recordsError.value = ''
  try {
    const [displayList, dwellList, confirmationList] = await Promise.all([
      kioskPlaylistApi.listDisplays(target.id),
      kioskPlaylistApi.listDwells(target.id, 50),
      kioskPlaylistApi.listConfirmations(target.id, 50)
    ])
    if (recordsPlaylist.value?.id !== target.id) return
    displays.value = displayList
    dwells.value = dwellList
    confirmations.value = confirmationList
  } catch (reason) {
    if (recordsPlaylist.value?.id !== target.id) return
    recordsError.value = errorMessage(reason, tr('kioskPlaylists.recordsFailed'))
  } finally {
    if (recordsPlaylist.value?.id === target.id) recordsLoading.value = false
  }
}
onMounted(() => { void reload() })
</script>

<style scoped>
.page { display: flex; flex-direction: column; gap: 16px; }
.page-header { display: flex; justify-content: space-between; gap: 16px; flex-wrap: wrap; align-items: flex-start; }
.page-header h1 { margin: 0 0 6px; }
.help { margin: 0; color: var(--scada-text-muted); font-size: 13px; line-height: 1.6; }
.header-actions { display: flex; gap: 8px; }
.screen-picker { max-height: 220px; overflow: auto; padding: 8px 0; }
.screen-picker .el-checkbox { display: flex; margin: 4px 0; }
.screen-ref-list { display: inline-flex; flex-wrap: wrap; gap: 2px; }
.screen-ref-missing, .warning { color: var(--el-color-warning); }
.missing-screens { margin: 8px 0; padding: 8px 10px; border: 1px solid var(--el-color-warning-light-5); border-radius: 6px; background: var(--el-color-warning-light-9); }
.missing-screens .hint { margin: 0 0 6px; }
.missing-screen-row { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 2px 0; }
.screen-order { display: flex; flex-direction: column; gap: 6px; margin-top: 8px; }
.screen-order-row { display: flex; align-items: center; gap: 8px; }
.screen-order-row span { flex: 1; min-width: 0; }
.records-toolbar { display: flex; justify-content: flex-end; margin-bottom: 8px; }
.records-section { margin-top: 12px; }
.records-section h3 { margin: 0 0 8px; font-size: 15px; }
:global(.playlist-dialog) { width: min(680px, calc(100vw - 24px)); }
:global(.records-dialog) { width: min(980px, calc(100vw - 24px)); }
</style>