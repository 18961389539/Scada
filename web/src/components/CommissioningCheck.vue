<template>
  <section class="commissioning-check" data-test="commissioning-check">
    <div class="commissioning-head">
      <strong>{{ $t('commissioningCheck.title') }}</strong>
      <el-select v-if="points.length" v-model="selectedTagId" size="small" :aria-label="$t('commissioningCheck.tag')" style="width: 220px">
        <el-option v-for="point in points" :key="point.tagId" :label="`#${point.tagId} ${point.name}`" :value="point.tagId" />
      </el-select>
    </div>
    <ol class="commissioning-steps">
      <li v-for="step in steps" :key="step.id" :data-test="`commissioning-step-${step.id}`" :data-state="step.state">
        <div class="commissioning-step-head">
          <strong>{{ $t(`commissioningCheck.${step.id}`) }}</strong>
          <el-tag :class="{ 'tag-quiet': step.state === 'done' }" :type="step.state === 'done' ? undefined : step.state === 'unknown' ? 'warning' : 'info'" size="small">
            {{ $t(`configurationUx.${step.state}`) }}
          </el-tag>
        </div>
        <p class="tiny">{{ stepHint(step.id) }}</p>
        <el-button v-if="step.state !== 'done' && stepPath(step.id)" link type="primary" @click="router.push(stepPath(step.id)!)">{{ $t('configurationUx.openStep') }}</el-button>
      </li>
    </ol>
    <el-button v-if="nextStep" type="primary" size="small" data-test="commissioning-next" @click="router.push(stepPath(nextStep.id)!)">
      {{ $t('configurationUx.continueSetup', [$t(`commissioningCheck.${nextStep.id}`)]) }}
    </el-button>
    <p v-else class="tiny muted" data-test="commissioning-all-done">{{ $t('commissioningCheck.allDone') }}</p>
  </section>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRouter, type RouteLocationRaw } from 'vue-router'
import { realtimeApi } from '../api'
import { gatewayApi } from '../api/gateways'
import type { CollectorDiagnostics } from '../api/diagnostics'
import { errorMessage } from '../api/http'
import { loadPublishedScreenIndex } from '../screens/screenTagIndex'
import { useAuthStore } from '../stores/auth'
import { can } from '../access/policies'
import { tr } from '../i18n'
import type { Device, TagValue } from '../types'
import { evaluateCommissioningSteps, type CommissioningStepId } from './commissioningCheck'
import { isSampleStale } from './sampleFreshness'

const props = defineProps<{ device: Device; snapshot: CollectorDiagnostics | null; diagnosticsError?: string }>()
const router = useRouter(), auth = useAuthStore()
const points = computed(() => props.snapshot?.points ?? [])
const selectedTagId = ref<number | null>(null)
const value = ref<TagValue | null>(null)
const staleAfterMs = ref<number | null>(null)
const gatewayApplied = ref<boolean | null>(null)
const screenIndex = ref<Map<number, { id: number; name: string }[]> | null>(null)
const screenIndexError = ref('')

watch(() => props.device.id, () => {
  selectedTagId.value = null
  screenIndex.value = null
  screenIndexError.value = ''
  void load()
}, { immediate: true })

watch(points, rows => {
  if (selectedTagId.value == null && rows.length) selectedTagId.value = rows[0]!.tagId
}, { immediate: true })

watch(selectedTagId, () => { void load() })

async function load(): Promise<void> {
  const tagId = selectedTagId.value
  if (!tagId) {
    value.value = null
    staleAfterMs.value = null
    gatewayApplied.value = null
    return
  }
  try {
    const [values, freshness] = await Promise.all([realtimeApi.get([tagId]), realtimeApi.freshness([tagId])])
    value.value = values[0] ?? null
    staleAfterMs.value = freshness[0]?.staleAfterMs ?? null
  } catch {
    value.value = null
    staleAfterMs.value = null
  }
  if (props.device.gatewayId != null) {
    try {
      const rows = await gatewayApi.list()
      gatewayApplied.value = rows.find(item => item.id === props.device.gatewayId)?.configurationConfirmed ?? null
    } catch {
      gatewayApplied.value = null
    }
  } else {
    gatewayApplied.value = true
  }
  if (!can(auth.user, 'View')) {
    screenIndex.value = new Map()
    screenIndexError.value = ''
  } else {
    try {
      screenIndex.value = await loadPublishedScreenIndex()
      screenIndexError.value = ''
    } catch (e) {
      screenIndex.value = null
      screenIndexError.value = errorMessage(e, tr('commissioningCheck.bindingUnknown'))
    }
  }
}

const steps = computed(() => evaluateCommissioningSteps({
  saved: true,
  tagCount: points.value.length,
  configurationPending: props.snapshot?.configurationPending ?? null,
  gatewayApplicable: props.device.gatewayId != null,
  gatewayApplied: gatewayApplied.value,
  diagnosticsAvailable: !!props.snapshot && !props.diagnosticsError,
  sampleAvailable: value.value != null && value.value.quality != null,
  sampleGood: !!value.value && value.value.quality === 'Good' && !isSampleStale(value.value.ts, Date.now(), staleAfterMs.value),
  bindingApplicable: can(auth.user, 'View'),
  boundScreenCount: screenIndex.value ? (screenIndex.value.get(selectedTagId.value ?? 0)?.length ?? 0) : null
}))
const nextStep = computed(() => steps.value.find(step => step.state !== 'done') ?? null)

function stepPath(id: CommissioningStepId): RouteLocationRaw | undefined {
  if (id === 'saved') return { path: '/config/tags', query: { deviceId: String(props.device.id) } }
  if (id === 'gateway') return '/config/gateways'
  if (id === 'sample') return { path: '/config/devices', query: { diagnoseId: String(props.device.id) } }
  return can(auth.user, 'View') ? '/screens' : undefined
}

function stepHint(id: CommissioningStepId): string {
  if (id === 'saved') return tr('configurationUx.tagsSavedHint', [points.value.length])
  if (id === 'gateway') {
    if (props.snapshot?.configurationPending) return tr('configurationUx.configurationPendingHint')
    if (props.device.gatewayId != null && gatewayApplied.value === false) return tr('gatewaysView.configPendingApply')
    if (props.device.gatewayId != null && gatewayApplied.value == null) return tr('commissioningCheck.gatewayUnknown')
    return tr('gatewaysView.currentConfigConfirmed')
  }
  if (id === 'sample') {
    if (!props.snapshot || props.diagnosticsError) return tr('commissioningCheck.sampleUnknown')
    if (!value.value) return tr('commissioningCheck.sampleMissing')
    const quality = props.snapshot.quality
    if (value.value.quality !== 'Good' || isSampleStale(value.value.ts, Date.now(), staleAfterMs.value)) {
      return tr('configurationUx.valuesHintDetailed', [quality.good, points.value.length, 0, 0, 0])
    }
    return tr('configurationUx.valuesHint', [quality.good, points.value.length])
  }
  if (!can(auth.user, 'View')) return tr('commissioningCheck.notApplicable')
  if (screenIndexError.value) return screenIndexError.value
  const count = screenIndex.value?.get(selectedTagId.value ?? 0)?.length ?? 0
  return count > 0 ? tr('configurationUx.bindingReady', [1, count, points.value.length]) : tr('configurationUx.bindingPending', [0, points.value.length])
}
</script>

<style scoped>
.commissioning-check { margin: 0 0 12px; padding: 12px; border: 1px solid var(--scada-border); border-radius: 8px; background: var(--scada-panel); }
.commissioning-head { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; margin-bottom: 8px; }
.commissioning-steps { margin: 0; padding-left: 20px; }
.commissioning-steps li { margin: 0 0 8px; }
.commissioning-step-head { display: flex; align-items: center; gap: 8px; }
.commissioning-steps p { margin: 4px 0; }
</style>