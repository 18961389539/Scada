<template>
  <div class="traceability-lot-reverse">
    <p class="tiny muted trace-page-hint" data-test="trace-lot-hint">{{ $t('traceability.lotReverseHint') }}</p>
    <form class="toolbar trace-filters" @submit.prevent="emit('search', 1)">
      <el-input
        v-model="lotQueryModel"
        clearable
        maxlength="100"
        :prefix-icon="Search"
        :placeholder="$t('traceability.lotQuery')"
        :aria-label="$t('traceability.lotQuery')"
        data-test="trace-lot-query"
      />
      <el-button
        native-type="submit"
        type="primary"
        :icon="Search"
        :loading="loading"
        :disabled="!lotQueryModel.trim()"
        data-test="trace-lot-search"
      >
        {{ $t('traceability.lotSearch') }}
      </el-button>
    </form>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="trace-lot-error" />
    <div v-if="loading" v-loading="true" class="trace-history-loading" />
    <template v-else-if="result">
      <el-descriptions :column="3" border class="trace-lot-info" data-test="trace-lot-info">
        <el-descriptions-item :label="$t('traceability.lotNo')">{{ result.lot.lotNo }}</el-descriptions-item>
        <el-descriptions-item :label="$t('traceability.materialName')">{{ result.lot.materialName || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('traceability.materialCode')">{{ result.lot.materialCode || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('traceability.supplier')">{{ result.lot.supplier || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('traceability.area')">{{ result.lot.areaName || '-' }}</el-descriptions-item>
        <el-descriptions-item :label="$t('traceability.lotAffectedCount')">{{ result.total }}</el-descriptions-item>
      </el-descriptions>
      <el-table :data="result.items" size="small" data-test="trace-lot-products" :empty-text="$t('traceability.empty')">
        <el-table-column label="SN" min-width="180" show-overflow-tooltip>
          <template #default="{ row }">
            <el-button link type="primary" class="trace-sn-link" data-test="trace-lot-product-sn" @click="emit('open-lifecycle', row.sn)">
              {{ row.sn }}
            </el-button>
          </template>
        </el-table-column>
        <el-table-column :label="$t('traceability.productModel')" min-width="140" show-overflow-tooltip>
          <template #default="{ row }">
            {{ row.productModel || '-' }}<span v-if="row.productCode" class="tiny muted"> · {{ row.productCode }}</span>
          </template>
        </el-table-column>
        <el-table-column prop="batchNumber" :label="$t('traceability.batch')" min-width="120" show-overflow-tooltip />
        <el-table-column :label="$t('traceability.stations')" min-width="180" show-overflow-tooltip>
          <template #default="{ row }">{{ row.stationNames.join(' → ') || '-' }}</template>
        </el-table-column>
        <el-table-column prop="recordCount" :label="$t('traceability.recordCount')" width="100" />
        <el-table-column :label="$t('traceability.latestResult')" width="110">
          <template #default="{ row }">
            <el-tag size="small" :type="outcomeTagType(row.latestResult)">{{ outcomeStatusLabel(row.latestResult) }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column prop="bindingCount" :label="$t('traceability.bindingCount')" width="100" />
        <el-table-column :label="$t('traceability.lastBound')" min-width="150">
          <template #default="{ row }">{{ formatTime(row.lastBoundTs) }}</template>
        </el-table-column>
        <el-table-column :label="$t('traceability.reworkType')" width="110">
          <template #default="{ row }">
            <el-tag v-if="row.hasReworkRetest" size="small" type="warning">{{ $t('traceability.hasReworkRetest') }}</el-tag>
            <span v-else>-</span>
          </template>
        </el-table-column>
      </el-table>
      <el-pagination
        :current-page="page"
        :page-size="20"
        :total="result.total"
        :disabled="loading"
        layout="prev, pager, next, total"
        data-test="trace-lot-pagination"
        @current-change="emit('search', $event)"
      />
    </template>
    <el-empty v-else-if="searched && !error" :description="$t('traceability.lotNotFound')" />
  </div>
</template>

<script setup lang="ts">
import { Search } from '@element-plus/icons-vue'
import type { TraceabilityLotAffectedProducts } from '../../api/traceability'
import { formatTime } from '../../utils'
import { outcomeStatusLabel, outcomeTagType } from './traceability.mapper'

withDefaults(defineProps<{
  result: TraceabilityLotAffectedProducts | null
  loading?: boolean
  error?: string
  searched?: boolean
  page?: number
}>(), {
  loading: false,
  error: '',
  searched: false,
  page: 1
})

const lotQueryModel = defineModel<string>('lotQuery', { required: true })
const emit = defineEmits<{
  search: [page: number]
  'open-lifecycle': [sn: string]
}>()
</script>
