<template>
  <div class="audit-replay" data-test="audit-replay-panel">
    <div class="toolbar">
      <span class="title">{{ tr('auditReplay.title') }}</span>
      <el-input
        v-model="queryTraceId"
        :placeholder="tr('auditReplay.traceIdPlaceholder')"
        clearable
        style="width: 320px"
        @keyup.enter="loadReplay"
      />
      <el-button type="primary" :icon="Search" @click="loadReplay">{{ tr('auditReplay.replay') }}</el-button>
      <span class="spacer" />
      <el-button :icon="Close" @click="emit('close')">{{ tr('auditReplay.close') }}</el-button>
    </div>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon style="margin-bottom: 12px" />
    <div v-if="reply" class="summary" data-test="audit-replay-summary">
      {{ tr('auditReplay.summary', [String(reply.summary.steps), String(reply.summary.fieldChanges)]) }}
    </div>
    <el-table :data="reply?.steps ?? []" v-loading="loading" border stripe :empty-text="emptyText" size="small">
      <el-table-column :label="tr('auditReplay.time')" width="170">
        <template #default="{ row }">{{ formatTime(row.ts) }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.tier')" width="110">
        <template #default="{ row }">
          <el-tag :type="tierType(row.audit.tier)" size="small">{{ row.audit.tier }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.tool')" width="180" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.toolName }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.caller')" width="160" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.caller }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.apiKeyOrSession')" width="180" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.apiKeyOrSession }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.siteScope')" width="120" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.siteScope }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.areaScope')" width="110" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.areaScope }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.inputDigest')" width="190" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.inputDigest }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.outputDigest')" width="190" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.outputDigest }}</template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.fieldChanged')" width="90">
        <template #default="{ row }">
          <el-tag :type="row.audit.fieldChanged ? 'danger' : 'info'" size="small">
            {{ row.audit.fieldChanged ? tr('auditReplay.yes') : tr('auditReplay.no') }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="tr('auditReplay.outcome')" min-width="140" show-overflow-tooltip>
        <template #default="{ row }">{{ row.audit.outcome }}</template>
      </el-table-column>
    </el-table>
  </div>
</template>

<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { Close, Search } from '@element-plus/icons-vue'
import { logApi, type InvocationReplayResponse } from '../../api'
import { errorMessage } from '../../api/http'
import { formatTime } from '../../utils'
import { tr } from '../../i18n'

const props = withDefaults(defineProps<{ traceId?: string }>(), { traceId: '' })
const emit = defineEmits<{ close: [] }>()

const queryTraceId = ref(props.traceId)
const reply = ref<InvocationReplayResponse | null>(null)
const loading = ref(false)
const error = ref('')
const emptyText = ref('')

function tierType(tier: string): 'info' | 'warning' | 'primary' | 'danger' {
  if (tier === 'read-only') return 'info'
  if (tier === 'analysis') return 'primary'
  if (tier === 'configuration') return 'warning'
  return 'danger'
}

async function loadReplay(): Promise<void> {
  const id = queryTraceId.value.trim()
  if (!id) {
    reply.value = null
    emptyText.value = ''
    return
  }
  loading.value = true
  error.value = ''
  try {
    reply.value = await logApi.replay(id)
    emptyText.value = reply.value.steps.length ? '' : tr('auditReplay.noSteps')
  } catch (err) {
    error.value = errorMessage(err, tr('auditReplay.noSteps'))
    reply.value = null
  } finally {
    loading.value = false
  }
}

watch(() => props.traceId, value => {
  queryTraceId.value = value
  if (value) void loadReplay()
})

onMounted(() => { if (queryTraceId.value) void loadReplay() })
</script>

<style scoped>
.audit-replay { margin: 12px 0; }
.toolbar { display: flex; align-items: center; gap: 8px; margin-bottom: 10px; }
.title { font-weight: 600; }
.spacer { flex: 1; }
.summary { font-size: 12px; color: var(--el-text-color-secondary); margin-bottom: 8px; }
</style>
