<template>
  <el-dialog
    :model-value="modelValue"
    :title="$t('traceability.versionTitle', [jobId, revision])"
    width="min(720px, calc(100vw - 24px))"
    data-test="trace-version-dialog"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <div v-if="loading" v-loading="true" class="trace-history-loading" />
    <pre v-else class="trace-version-snapshot">{{ snapshot }}</pre>
  </el-dialog>
</template>

<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import { traceabilityGateway, type TraceabilityGateway } from './traceability.gateway'

const props = withDefaults(defineProps<{
  modelValue: boolean
  jobId: number
  revision: number
  gateway?: TraceabilityGateway
}>(), {
  gateway: undefined
})

const emit = defineEmits<{ 'update:modelValue': [value: boolean] }>()
const gateway = props.gateway ?? traceabilityGateway
const loading = ref(false)
const snapshot = ref('')
let version = 0
let disposed = false

async function load(): Promise<void> {
  const currentVersion = ++version
  loading.value = true
  snapshot.value = ''
  try {
    const versions = await gateway.versions(props.jobId)
    if (disposed || currentVersion !== version) return
    const found = versions.find(item => item.revision === props.revision)
    snapshot.value = found
      ? JSON.stringify(found.snapshot, null, 2)
      : tr('traceability.versionMissing')
  } catch (requestError) {
    if (disposed || currentVersion !== version) return
    snapshot.value = errorMessage(requestError, tr('traceability.versionMissing'))
  } finally {
    if (!disposed && currentVersion === version) loading.value = false
  }
}

watch(
  () => [props.modelValue, props.jobId, props.revision] as const,
  ([visible]) => {
    if (!visible) {
      version++
      loading.value = false
      return
    }
    void load()
  },
  { immediate: true }
)

onBeforeUnmount(() => {
  disposed = true
  version++
})
</script>
