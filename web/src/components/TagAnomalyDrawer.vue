<template>
  <el-drawer v-model="open" :title="$t('realtimeView.anomalyPanelTitle')" size="520px" data-test="tag-anomaly-drawer">
    <div class="toolbar anomaly-toolbar">
      <el-radio-group v-model="groupBy" size="small" data-test="tag-anomaly-group">
        <el-radio-button value="device">{{ $t('realtimeView.anomalyGroupDevice') }}</el-radio-button>
        <el-radio-button value="area">{{ $t('realtimeView.anomalyGroupArea') }}</el-radio-button>
        <el-radio-button value="gateway">{{ $t('realtimeView.anomalyGroupGateway') }}</el-radio-button>
      </el-radio-group>
      <span class="spacer" />
      <el-button size="small" :loading="loading" data-test="tag-anomaly-refresh" @click="load">{{ $t('common.retry') }}</el-button>
    </div>
    <PageState v-if="error" state="error" :description="error" :retry-text="$t('common.retry')" compact @retry="load" />
    <PageState v-else-if="!loading && !items.length" state="empty" :description="$t('realtimeView.anomalyEmpty')" compact />
    <div v-else class="anomaly-list" data-test="tag-anomaly-list">
      <div v-for="item in items" :key="item.groupKey" class="anomaly-row" :data-test="`tag-anomaly-row-${item.groupKey}`">
        <div class="anomaly-heading">
          <strong>{{ item.name }}</strong>
          <span class="muted tiny">{{ $t('realtimeView.points', [item.total]) }}</span>
        </div>
        <div class="anomaly-tags">
          <el-tag size="small" type="danger">{{ $t('realtimeView.badQualityCount', [item.badQuality]) }}</el-tag>
          <el-tag size="small" type="warning">{{ $t('realtimeView.staleCountFilter', [item.stale]) }}</el-tag>
          <el-tag size="small" type="warning">{{ $t('realtimeView.missingCountFilter', [item.missing]) }}</el-tag>
          <el-tag size="small" type="info">{{ $t('realtimeView.offlineDeviceCount', [item.offline]) }}</el-tag>
        </div>
        <div v-if="deviceIdOf(item) !== null" class="anomaly-actions">
          <el-button link type="primary" data-test="tag-anomaly-select" @click="selectDevice(deviceIdOf(item)!)">{{ $t('realtimeView.anomalyViewTags') }}</el-button>
          <el-button link data-test="tag-anomaly-comms" @click="openDevice(deviceIdOf(item)!)">{{ $t('realtimeView.anomalyDeviceComms') }}</el-button>
        </div>
      </div>
    </div>
  </el-drawer>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { tagApi, type TagAnomalySummary } from '../api'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'
import PageState from './PageState.vue'

const props = defineProps<{
  visible: boolean
  deviceId?: number
  search?: string
  quality?: 'good' | 'abnormal'
  state?: 'bad' | 'stale' | 'missing' | ''
}>()
const emit = defineEmits<{ 'update:visible': [boolean]; 'select-device': [number] }>()
const router = useRouter()
const open = computed({ get: () => props.visible, set: value => emit('update:visible', value) })
const groupBy = ref<'device' | 'area' | 'gateway'>('device')
const items = ref<TagAnomalySummary[]>([])
const loading = ref(false)
const error = ref('')
let requestSeq = 0

async function load(): Promise<void> {
  if (!props.visible) return
  const seq = ++requestSeq
  loading.value = true
  error.value = ''
  try {
    const result = await tagApi.anomalySummary({
      groupBy: groupBy.value,
      deviceId: props.deviceId,
      search: props.search,
      quality: props.quality,
      state: props.state || undefined
    })
    if (seq === requestSeq) items.value = result
  } catch (failure) {
    if (seq === requestSeq) error.value = errorMessage(failure, tr('realtimeView.anomalyLoadFailed'))
  } finally {
    if (seq === requestSeq) loading.value = false
  }
}

function deviceIdOf(item: TagAnomalySummary): number | null {
  if (!item.groupKey.startsWith('device:')) return null
  const id = Number(item.groupKey.slice('device:'.length))
  return Number.isFinite(id) && id > 0 ? id : null
}

function selectDevice(id: number): void {
  emit('select-device', id)
  emit('update:visible', false)
}

function openDevice(id: number): void {
  void router.push({ path: '/config/devices', query: { deviceId: String(id) } })
}

watch([() => props.visible, groupBy], () => { void load() }, { immediate: true })
</script>

<style scoped>
.anomaly-toolbar { margin-bottom: 12px; }
.anomaly-list { display: flex; flex-direction: column; gap: 10px; }
.anomaly-row { border: 1px solid var(--scada-border); border-radius: var(--scada-radius-sm); padding: 12px; }
.anomaly-heading { display: flex; align-items: baseline; justify-content: space-between; gap: 8px; }
.anomaly-tags { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 8px; }
.anomaly-actions { display: flex; gap: 8px; margin-top: 6px; }
</style>