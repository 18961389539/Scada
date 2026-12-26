<template>
  <div class="traceability-table">
    <el-table
      :data="records"
      v-loading="loading"
      row-key="id"
      data-test="trace-records"
      :empty-text="emptyText"
    >
      <el-table-column type="expand">
        <template #default="{ row }">
          <el-table :data="row.values" class="trace-values" size="small">
            <el-table-column prop="name" :label="$t('traceability.fieldName')" min-width="140" show-overflow-tooltip />
            <el-table-column prop="value" :label="$t('traceability.value')" min-width="120" show-overflow-tooltip />
            <el-table-column prop="unit" :label="$t('traceability.unit')" min-width="80" show-overflow-tooltip />
            <el-table-column :label="$t('ux.trace.result')" min-width="110" show-overflow-tooltip>
              <template #default="{ row: value }">
                <el-tag v-if="value.outcome" :type="outcomeType(value.outcome)">{{ outcomeLabel(value.outcome) }}</el-tag>
                <span v-else>-</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('traceability.sampledAt')" min-width="150" show-overflow-tooltip>
              <template #default="{ row: value }">{{ value.ts ? formatTime(value.ts) : '-' }}</template>
            </el-table-column>
            <el-table-column :label="$t('traceability.quality')" width="100" show-overflow-tooltip>
              <template #default="{ row: value }">{{ value.quality ?? '-' }}</template>
            </el-table-column>
          </el-table>
        </template>
      </el-table-column>
      <el-table-column prop="sn" label="SN" min-width="210" show-overflow-tooltip>
        <template #default="{ row }">
          <el-button link type="primary" class="trace-sn-link" data-test="trace-sn-history" @click="emit('history', row.sn)">
            {{ row.sn }}
          </el-button>
          <el-tag v-if="(row.occurrenceCount ?? 1) > 1" size="small" type="warning" class="trace-occurrence">
            {{ $t('traceability.occurrence', [row.occurrenceCount]) }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.cycleNo')" width="140" show-overflow-tooltip>
        <template #default="{ row }">{{ row.cycleNo || '-' }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.rawSn')" min-width="160" show-overflow-tooltip>
        <template #default="{ row }">
          <span>{{ row.rawSn || row.sn }}</span>
          <span v-if="row.snPath" class="tiny muted"> · {{ row.snPath }}</span>
        </template>
      </el-table-column>
      <el-table-column prop="jobName" :label="$t('traceability.job')" min-width="160" show-overflow-tooltip />
      <el-table-column :label="$t('traceability.runKind')" width="110" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag v-if="row.runKind && row.runKind !== 'Normal'" size="small" type="warning">
            {{ runKindLabel(row.runKind) }}
          </el-tag>
          <span v-else>-</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('ux.trace.result')" width="120" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag :type="outcomeType(row.outcome)" :data-test="'trace-outcome-' + row.id">
            {{ outcomeLabel(row.outcome) }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.time')" min-width="170" show-overflow-tooltip>
        <template #default="{ row }">
          <div>{{ formatTime(Date.parse(row.capturedAt)) }}</div>
          <span class="tiny muted">{{ $t('ux.trace.saved') }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.sampledAt')" min-width="170" show-overflow-tooltip>
        <template #default="{ row }">{{ row.sampledAt ? formatTime(row.sampledAt) : '-' }}</template>
      </el-table-column>
      <el-table-column :label="$t('traceability.jobRevision')" width="120" show-overflow-tooltip>
        <template #default="{ row }">
          <el-button
            v-if="row.jobRevision && canConfigure"
            link
            type="primary"
            data-test="trace-view-version"
            @click="emit('version', row)"
          >
            {{ 'r' + row.jobRevision }}
          </el-button>
          <span v-else>{{ row.jobRevision ? 'r' + row.jobRevision : '-' }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.snSource')" width="120" show-overflow-tooltip>
        <template #default="{ row }">{{ row.snSource ? sourceLabel(row.snSource) : '-' }}</template>
      </el-table-column>
      <el-table-column :label="$t('businessSemantics.ruleHash')" width="130" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tooltip v-if="row.ruleSnapshotHash" :content="row.ruleSnapshotHash" placement="top">
            <code data-test="trace-rule-hash">{{ row.ruleSnapshotHash.slice(0, 12) }}…</code>
          </el-tooltip>
          <span v-else>-</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('traceability.ack')" width="140" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag :class="{ 'tag-quiet': row.acknowledged }" :type="row.acknowledged ? undefined : 'warning'">
            {{ $t(row.acknowledged ? 'traceability.acknowledged' : 'traceability.awaitingReply') }}
          </el-tag>
        </template>
      </el-table-column>
    </el-table>
    <p class="tiny muted" data-test="trace-outcome-hint">{{ $t('ux.trace.historyHint') }}</p>
    <el-pagination
      :current-page="page"
      :page-size="50"
      :total="total"
      :disabled="loading || pendingConditions || !displayedQuery"
      layout="prev, pager, next, total"
      data-test="trace-pagination"
      @current-change="emit('page-change', $event)"
    />
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { TraceabilityRecord } from '../../api/traceability'
import { tr } from '../../i18n'
import { formatTime } from '../../utils'
import {
  outcomeLabel,
  outcomeType,
  runKindLabel,
  sourceLabel
} from './traceability.mapper'
import type { DisplayedQuery } from './traceability.types'

const props = withDefaults(defineProps<{
  records: TraceabilityRecord[]
  total: number
  page: number
  loading?: boolean
  error?: string
  displayedQuery: DisplayedQuery | null
  pendingConditions?: boolean
  canConfigure?: boolean
}>(), {
  loading: false,
  error: '',
  pendingConditions: false,
  canConfigure: false
})

const emit = defineEmits<{
  history: [sn: string]
  version: [row: TraceabilityRecord]
  'page-change': [page: number]
}>()

const emptyText = computed(() => {
  if (props.error) return props.error
  if (!props.displayedQuery) return tr('traceQueryReview.notQueried')
  if (props.displayedQuery.conditions.sn) return tr('designReview2.traceSnNotFound', [props.displayedQuery.conditions.sn])
  return tr('traceability.empty')
})
</script>
