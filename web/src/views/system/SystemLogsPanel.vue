<template>
  <div data-test="system-logs-panel">
    <div class="toolbar">
      <el-date-picker
        v-model="logRange"
        type="datetimerange"
        :start-placeholder="$t('systemView.startTime')"
        :end-placeholder="$t('systemView.endTime')"
        :aria-label="$t('common.timeRange')"
        style="width: 360px"
      />
      <span v-if="!logRange" class="tiny muted" data-test="log-default-range">{{ $t('designReview.logDefaultRange') }}</span>
      <el-input
        v-model="logKeyword"
        :placeholder="$t('systemView.userActionResult')"
        clearable
        style="width: 220px"
        @keyup.enter="searchLogs"
      />
      <el-button type="primary" :icon="Search" @click="searchLogs">{{ $t('systemView.query') }}</el-button>
      <el-input
        v-model="logTraceId"
        :placeholder="$t('auditReplay.traceIdPlaceholder')"
        clearable
        style="width: 240px"
        @keyup.enter="searchLogs"
      />
      <el-button :icon="Refresh" @click="loadLogs">{{ $t('systemView.refresh') }}</el-button>
      <el-button type="success" plain @click="openReplay(logTraceId.trim())" data-test="audit-replay-button">{{ $t('auditReplay.replay') }}</el-button>
      <span class="spacer" />
    </div>
    <AuditReplayPanel
      v-if="replayOpen"
      :trace-id="replayTraceId"
      @close="replayOpen = false"
    />
    <el-alert v-if="logsError" :title="logsError" type="error" :closable="false" show-icon data-test="logs-error" style="margin-bottom: 12px" />
    <el-table :data="logs" v-loading="logsLoading" border stripe :empty-text="logsError || undefined">
      <el-table-column :label="$t('systemView.time')" width="180" show-overflow-tooltip>
        <template #default="{ row }">{{ formatTime(row.ts) }}</template>
      </el-table-column>
      <el-table-column prop="userName" :label="$t('systemView.operator')" width="130" show-overflow-tooltip />
      <el-table-column prop="source" :label="$t('systemView.auditSource')" width="120" show-overflow-tooltip>
        <template #default="{ row }">{{ row.source || '-' }}</template>
      </el-table-column>
      <el-table-column prop="reason" :label="$t('systemView.auditReason')" width="140" show-overflow-tooltip>
        <template #default="{ row }">{{ row.reason || '-' }}</template>
      </el-table-column>
      <el-table-column prop="commandId" :label="$t('systemView.auditCommandId')" width="130" show-overflow-tooltip>
        <template #default="{ row }">{{ row.commandId || '-' }}</template>
      </el-table-column>
      <el-table-column :label="$t('auditReplay.traceId')" width="140" show-overflow-tooltip>
        <template #default="{ row }">
          <el-button v-if="traceOf(row)" link type="success" size="small" @click="openReplay(traceOf(row)!)">{{ traceOf(row) }}</el-button>
          <span v-else>-</span>
        </template>
      </el-table-column>
      <el-table-column prop="action" :label="$t('systemView.action')" min-width="160" show-overflow-tooltip />
      <el-table-column prop="tagId" :label="$t('systemView.tags2')" width="90" show-overflow-tooltip>
        <template #default="{ row }">{{ row.tagId ?? '-' }}</template>
      </el-table-column>
      <el-table-column prop="oldValue" :label="$t('systemView.previousValue')" width="120" show-overflow-tooltip>
        <template #default="{ row }">{{ row.oldValue ?? '-' }}</template>
      </el-table-column>
      <el-table-column prop="newValue" :label="$t('systemView.newValue')" width="120" show-overflow-tooltip>
        <template #default="{ row }">{{ row.newValue ?? '-' }}</template>
      </el-table-column>
      <el-table-column :label="$t('systemView.changeDetails')" min-width="200" show-overflow-tooltip>
        <template #default="{ row }">
          <el-popover v-if="row.details" placement="left" :width="460" trigger="click">
            <template #reference><el-button link type="primary" size="small">{{ row.targetType ?? $t('systemView.delta') }} #{{ row.targetId ?? '' }}</el-button></template>
            <pre class="diff">{{ prettyDetails(row.details) }}</pre>
          </el-popover>
          <span v-else>-</span>
        </template>
      </el-table-column>
      <el-table-column prop="result" :label="$t('systemView.result')" min-width="180" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag v-if="row.result" :class="{ 'tag-quiet': !resultType(row.result) }" :type="resultType(row.result)" size="small" data-test="log-result">{{ resultLabel(row.result) }}</el-tag>
          <span v-else>-</span>
        </template>
      </el-table-column>
    </el-table>
    <div class="pager">
      <el-pagination
        v-model:current-page="logPage"
        v-model:page-size="logPageSize"
        :total="logTotal"
        :page-sizes="[20, 50, 100, 200]"
        layout="total, sizes, prev, pager, next, jumper"
        @current-change="loadLogs"
        @size-change="searchLogs"
      />
    </div>
  </div>
</template>

<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { Refresh, Search } from '@element-plus/icons-vue'
import { logApi } from '../../api'
import { errorMessage } from '../../api/http'
import type { OperationLog } from '../../types'
import { formatTime } from '../../utils'
import { tr } from '../../i18n'
import AuditReplayPanel from './AuditReplayPanel.vue'

function prettyDetails(details: string): string {
  try { return JSON.stringify(JSON.parse(details), null, 2) } catch { return details }
}

function traceOf(row: OperationLog): string {
  if (row.correlationId) return row.correlationId
  if (!row.details) return ''
  try {
    const parsed = JSON.parse(row.details) as Record<string, unknown>
    return typeof parsed.traceId === 'string' ? parsed.traceId : ''
  } catch { return '' }
}

function openReplay(traceId: string): void {
  replayTraceId.value = traceId
  replayOpen.value = true
}

const logs = ref<OperationLog[]>([])
const logsLoading = ref(false)
const logsError = ref('')
const logKeyword = ref('')
const logTraceId = ref('')
const logRange = ref<[Date, Date] | null>(null)
const logPage = ref(1)
const logPageSize = ref(50)
const logTotal = ref(0)
const replayOpen = ref(false)
const replayTraceId = ref('')

function resultType(result: string): 'warning' | 'danger' | 'info' | undefined {
  if (result.startsWith('成功，但')) return 'warning' // i18n-ignore server result text
  if (result.includes('成功') || result.startsWith('消音 ') || result === '已触发全部输出' || result === '管理员请求' || result === '网关已接受重连请求') return undefined // i18n-ignore server result text
  if (result.includes('取消') || result.includes('无变化') || result.startsWith('待网关回执')) return 'info' // i18n-ignore server result text
  if (result.includes('失败') || result.includes('超时') || result.startsWith('拒绝')) return 'danger' // i18n-ignore server result text
  return 'warning'
}

const exactResults: Record<string, string> = {
  '成功': 'systemView.success', // i18n-ignore server result text
  '成功（未启用签名）': 'systemView.resultOkUnsigned', // i18n-ignore server result text
  '成功，已签名': 'systemView.resultOkSigned', // i18n-ignore server result text
  '管理员请求': 'systemView.resultAdminRequest', // i18n-ignore server result text
  '已触发全部输出': 'systemView.resultOutputsTriggered', // i18n-ignore server result text
  '待网关回执；修改结果未确认时须查询实际状态': 'systemView.resultGatewayPending', // i18n-ignore server result text
  '连接取消或超时，结果未确认，请查询实际状态': 'systemView.resultGatewayUnconfirmed', // i18n-ignore server result text
  '网关已接受重连请求': 'systemView.resultGatewayReconnect', // i18n-ignore server result text
  '失败，结果未确认': 'systemView.resultFailedUnconfirmed', // i18n-ignore server result text
  '取消': 'systemView.cancel', // i18n-ignore server result text
  '无变化': 'systemView.noChange', // i18n-ignore server result text
  '超时': 'systemView.resultTimeout' // i18n-ignore server result text
}

function resultLabel(result: string): string {
  const exact = exactResults[result]
  if (exact) return tr(exact)
  if (result.startsWith('成功，但')) return tr('systemView.resultOkBut', [result.slice(4)]) // i18n-ignore server result text
  if (result.startsWith('失败：')) return tr('systemView.resultFailedDetail', [result.slice(3)]) // i18n-ignore server result text
  if (result.startsWith('拒绝：')) return tr('systemView.resultDenied', [result.slice(3)]) // i18n-ignore server result text
  const silenced = /^消音 (\d+) 分钟$/.exec(result) // i18n-ignore server result text
  if (silenced) return tr('systemView.resultSilenced', [silenced[1]])
  return result
}

let logsSeq = 0
function searchLogs(): void {
  logPage.value = 1
  void loadLogs()
}

async function loadLogs(): Promise<void> {
  const seq = ++logsSeq
  logsLoading.value = true
  try {
    const result = await logApi.query({
      from: logRange.value?.[0].getTime(),
      to: logRange.value?.[1].getTime(),
      keyword: logKeyword.value.trim() || undefined,
      traceId: logTraceId.value.trim() || undefined,
      page: logPage.value,
      pageSize: logPageSize.value
    })
    if (seq !== logsSeq) return
    logs.value = result.items
    logTotal.value = result.total
    logsError.value = ''
  } catch (error) {
    if (seq !== logsSeq) return
    logsError.value = errorMessage(error, tr('systemView.failedLoadOperationLog'))
  } finally {
    if (seq === logsSeq) logsLoading.value = false
  }
}

onMounted(() => { void loadLogs() })
</script>

<style scoped>
.diff { max-height: 360px; overflow: auto; font-size: 12px; margin: 0; white-space: pre-wrap; }
</style>