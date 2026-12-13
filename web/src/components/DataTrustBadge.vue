<template>
  <el-tag :type="tagType" :class="{ 'tag-quiet': state === 'live' }" :disable-transitions="true" size="small" data-test="data-trust" :data-state="state">
    {{ label }}<template v-if="state !== 'live' && lastSuccessAt"> · {{ tr('dataTrust.lastSuccess', [formatTime(lastSuccessAt)]) }}</template>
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
const tagType = computed(() => props.state === 'live' ? 'success' : props.state === 'bad-quality' || props.state === 'disconnected' ? 'danger' : 'warning')
</script>