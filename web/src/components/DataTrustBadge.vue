<template>
  <el-tag :type="tagType" :class="{ 'tag-quiet': state === 'live' }" :disable-transitions="true" size="small" data-test="data-trust" :data-state="state">
    <!-- 图标 + 文本 + 时间共同表达过期 / 坏质量 / 仿真等状态，不只依赖颜色。 -->
    <svg class="trust-icon" data-test="data-trust-icon" viewBox="0 0 12 12" width="11" height="11" aria-hidden="true">
      <template v-if="state === 'stale' || state === 'waiting'">
        <circle cx="6" cy="6" r="5" fill="none" stroke="currentColor" stroke-width="1.4" />
        <path d="M6 3.2v3l1.9 1.2" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
      </template>
      <template v-else-if="state === 'simulated'">
        <path d="M4.2 1.6h3.6M4.8 1.6v3.1L2.2 10.2h7.6L7.2 4.7V1.6" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" stroke-linecap="round" />
        <path d="M3.7 8.1h4.6" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linecap="round" />
      </template>
      <template v-else-if="state === 'bad-quality' || state === 'disconnected'">
        <path d="M6 1.5 11 10.5H1z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
        <path d="M6 4.4v2.8M6 9v.2" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
      </template>
      <template v-else-if="state === 'live'">
        <path d="M2.2 6.3 4.8 8.8 9.8 3.4" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" />
      </template>
      <template v-else>
        <circle cx="6" cy="6" r="4.6" fill="none" stroke="currentColor" stroke-width="1.4" />
        <path d="M6 3.4v2.8M6 8v.2" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
      </template>
    </svg>
    <span>{{ label }}</span>
    <template v-if="state !== 'live' && lastSuccessAt"> · {{ tr('dataTrust.lastSuccess', [formatTime(lastSuccessAt)]) }}</template>
  </el-tag>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { tr } from '../i18n'
import { formatTime } from '../utils'
import { dataTrustLabelKeys, type DataTrustState } from './dataTrust'

const props = withDefaults(defineProps<{ state: DataTrustState; lastSuccessAt?: number | null; count?: number }>(), {
  lastSuccessAt: null,
  count: 0
})

const label = computed(() => props.state === 'partial' ? tr('dataTrust.partial', [props.count]) : tr(dataTrustLabelKeys[props.state]))
const tagType = computed(() => props.state === 'live' ? 'success' : props.state === 'bad-quality' || props.state === 'disconnected' ? 'danger' : props.state === 'simulated' ? 'primary' : 'warning')
</script>

<style scoped>
.trust-icon { margin-right: 4px; vertical-align: -1px; flex-shrink: 0; }
</style>