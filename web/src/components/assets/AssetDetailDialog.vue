<template>
  <el-dialog v-model="visible" :title="$t('assets.detail.title', [asset?.name ?? ''])" width="940px" destroy-on-close>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="asset-detail-error" />
    <div v-if="asset" class="asset-meta">
      <span>{{ asset.code }}</span>
      <el-tag :type="assetStatusType(asset.status)" size="small">{{ $t(`assets.status.${asset.status}`) }}</el-tag>
      <span>{{ areaName(asset.areaId) }}</span>
      <span>{{ asset.location || $t('assets.none') }}</span>
    </div>
    <el-tabs v-model="innerTab" class="detail-tabs">
      <el-tab-pane :label="$t('assets.detail.openOrders')" name="open">
        <el-table :data="view?.openOrders ?? []" size="small" v-loading="loading"
          :empty-text="$t('assets.detail.noOpenOrders')" data-test="asset-detail-orders">
          <el-table-column prop="number" :label="$t('assets.workOrder.number')" width="170" show-overflow-tooltip />
          <el-table-column prop="title" :label="$t('assets.workOrder.title')" min-width="160" show-overflow-tooltip />
          <el-table-column :label="$t('assets.workOrder.status')" width="100">
            <template #default="{ row }">
              <el-tag :type="orderStatusType(row.status)" size="small">{{ statusLabel(row.status) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="assignee" :label="$t('assets.workOrder.assignee')" width="110" show-overflow-tooltip />
          <el-table-column :label="$t('assets.workOrder.plannedEnd')" width="160">
            <template #default="{ row }">{{ row.plannedEndTs ? formatTime(row.plannedEndTs) : '-' }}</template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
      <el-tab-pane :label="$t('assets.detail.recentOrders')" name="recent">
        <el-table :data="view?.recentOrders ?? []" size="small" :empty-text="$t('assets.detail.noRecentOrders')" data-test="asset-detail-recent">
          <el-table-column prop="number" :label="$t('assets.workOrder.number')" width="170" show-overflow-tooltip />
          <el-table-column prop="title" :label="$t('assets.workOrder.title')" min-width="150" show-overflow-tooltip />
          <el-table-column :label="$t('assets.workOrder.type')" width="110">
            <template #default="{ row }">{{ typeLabel(row.type) }}</template>
          </el-table-column>
          <el-table-column :label="$t('assets.workOrder.status')" width="100">
            <template #default="{ row }">{{ statusLabel(row.status) }}</template>
          </el-table-column>
          <el-table-column :label="$t('assets.workOrder.priority')" width="90">
            <template #default="{ row }">{{ priorityLabel(row.priority) }}</template>
          </el-table-column>
          <el-table-column :label="$t('assets.workOrder.completedAt')" width="160">
            <template #default="{ row }">{{ row.completedTs ? formatTime(row.completedTs) : '-' }}</template>
          </el-table-column>
          <el-table-column prop="resolution" :label="$t('assets.workOrder.resolution')" min-width="160" show-overflow-tooltip />
        </el-table>
      </el-tab-pane>
      <el-tab-pane :label="$t('assets.detail.partUsages')" name="parts">
        <el-table :data="view?.partUsages ?? []" size="small" :empty-text="$t('assets.detail.noPartUsages')" data-test="asset-detail-parts">
          <el-table-column :label="$t('assets.part.time')" width="160">
            <template #default="{ row }">{{ formatTime(row.ts) }}</template>
          </el-table-column>
          <el-table-column prop="partName" :label="$t('assets.part.name')" min-width="140" show-overflow-tooltip />
          <el-table-column :label="$t('assets.part.quantity')" width="100">
            <template #default="{ row }">{{ row.quantity }} {{ row.unit }}</template>
          </el-table-column>
          <el-table-column prop="orderNumber" :label="$t('assets.workOrder.number')" width="170" show-overflow-tooltip />
          <el-table-column prop="operator" :label="$t('assets.part.operator')" width="110" show-overflow-tooltip />
        </el-table>
      </el-tab-pane>
      <el-tab-pane :label="$t('assets.detail.plans')" name="plans">
        <div class="toolbar plan-toolbar">
          <span class="hint">{{ $t('assets.detail.intervalHint') }}</span>
          <span class="spacer" />
          <el-button v-if="asset && canConfigureArea(asset.areaId)" type="primary" data-test="plan-add" @click="openPlan()">
            {{ $t('assets.detail.addPlan') }}
          </el-button>
        </div>
        <el-table :data="view?.plans ?? []" size="small" :empty-text="$t('assets.detail.noPlans')" data-test="asset-detail-plans">
          <el-table-column prop="title" :label="$t('assets.detail.planTitle')" min-width="160" show-overflow-tooltip />
          <el-table-column prop="owner" :label="$t('assets.detail.owner')" width="110" show-overflow-tooltip />
          <el-table-column :label="$t('assets.detail.intervalDays')" width="110">
            <template #default="{ row }">{{ row.intervalDays }}</template>
          </el-table-column>
          <el-table-column :label="$t('assets.detail.lastCompleted')" width="160">
            <template #default="{ row }">{{ row.lastCompletedTs ? formatTime(row.lastCompletedTs) : '-' }}</template>
          </el-table-column>
          <el-table-column :label="$t('assets.detail.nextDue')" width="160">
            <template #default="{ row }">{{ row.nextDueTs ? formatTime(row.nextDueTs) : $t('assets.detail.noDue') }}</template>
          </el-table-column>
          <el-table-column :label="$t('assets.actions')" width="220" fixed="right">
            <template #default="{ row }">
              <el-button v-if="asset && canControlArea(asset.areaId)" link type="primary" data-test="plan-dispatch" @click="dispatchPlan(row)">
                {{ $t('assets.detail.dispatch') }}
              </el-button>
              <el-button v-if="asset && canConfigureArea(asset.areaId)" link data-test="plan-edit" @click="openPlan(row)">{{ $t('assets.edit') }}</el-button>
              <el-popconfirm v-if="asset && canConfigureArea(asset.areaId)" :title="$t('assets.detail.confirmDeletePlan', [row.title])" @confirm="removePlan(row)">
                <template #reference><el-button link type="danger">{{ $t('assets.delete') }}</el-button></template>
              </el-popconfirm>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>
    <template #footer>
      <el-button v-if="asset && canControlArea(asset.areaId)" type="primary" data-test="asset-report" @click="report">
        {{ $t('assets.detail.report') }}
      </el-button>
      <el-button @click="visible = false">{{ $t('assets.close') }}</el-button>
    </template>
  </el-dialog>

  <el-dialog v-model="planDialog" :title="planForm.id ? $t('assets.edit') : $t('assets.detail.addPlan')" width="560px" destroy-on-close>
    <el-alert v-if="planError" :title="planError" type="error" :closable="false" show-icon data-test="plan-error" />
    <el-form label-width="120px" size="small">
      <el-form-item :label="$t('assets.detail.planTitle')"><el-input v-model="planForm.title" data-test="plan-title" /></el-form-item>
      <el-form-item :label="$t('assets.detail.intervalDays')">
        <el-input-number v-model="planForm.intervalDays" :min="1" :max="3650" data-test="plan-interval" />
      </el-form-item>
      <el-form-item :label="$t('assets.detail.owner')"><el-input v-model="planForm.owner" data-test="plan-owner" /></el-form-item>
      <el-form-item :label="$t('assets.detail.nextDue')">
        <el-date-picker v-model="planForm.nextDue" type="datetime" style="width: 100%" data-test="plan-due" />
      </el-form-item>
      <el-form-item :label="$t('assets.asset.enabled')"><el-switch v-model="planForm.enabled" /></el-form-item>
    </el-form>
    <template #footer>
      <el-button @click="planDialog = false">{{ $t('assets.cancel') }}</el-button>
      <el-button type="primary" :loading="planSaving" data-test="plan-save" @click="savePlan">{{ $t('assets.save') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { assetApi, maintenancePlanApi } from '../../api'
import { errorMessage } from '../../api/http'
import { tr } from '../../i18n'
import { formatTime } from '../../utils'
import type {
  Area, Asset, AssetMaintenanceView, AssetStatus, MaintenancePlan,
  WorkOrderPriority, WorkOrderStatus, WorkOrderType
} from '../../types'

const props = defineProps<{
  areas: Area[]
  canControlArea: (areaId: number) => boolean
  canConfigureArea: (areaId: number) => boolean
}>()
const emit = defineEmits<{
  changed: []
  report: [asset: Asset]
  openOrder: [number: string]
}>()

const visible = ref(false)
const loading = ref(false)
const error = ref('')
const asset = ref<Asset | null>(null)
const view = ref<AssetMaintenanceView | null>(null)
const innerTab = ref('open')

const workOrderStatusLabels: Record<WorkOrderStatus, string> = {
  Open: tr('assets.workOrderStatus.Open'), InProgress: tr('assets.workOrderStatus.InProgress'),
  OnHold: tr('assets.workOrderStatus.OnHold'), Completed: tr('assets.workOrderStatus.Completed'),
  Cancelled: tr('assets.workOrderStatus.Cancelled')
}
const workOrderTypeLabels: Record<WorkOrderType, string> = {
  Corrective: tr('assets.type.Corrective'), Preventive: tr('assets.type.Preventive'),
  Inspection: tr('assets.type.Inspection'), Improvement: tr('assets.type.Improvement')
}
const workOrderPriorityLabels: Record<WorkOrderPriority, string> = {
  Low: tr('assets.priority.Low'), Normal: tr('assets.priority.Normal'),
  High: tr('assets.priority.High'), Urgent: tr('assets.priority.Urgent')
}
const statusLabel = (status: WorkOrderStatus) => workOrderStatusLabels[status]
const typeLabel = (type: WorkOrderType) => workOrderTypeLabels[type]
const priorityLabel = (priority: WorkOrderPriority) => workOrderPriorityLabels[priority]
function orderStatusType(status: WorkOrderStatus): string {
  if (status === 'Completed') return 'success'
  if (status === 'InProgress' || status === 'OnHold') return 'warning'
  if (status === 'Cancelled') return 'info'
  return 'info'
}
function assetStatusType(status: AssetStatus): string {
  if (status === 'InService') return 'success'
  if (status === 'Maintenance') return 'warning'
  if (status === 'Retired') return 'danger'
  return 'info'
}
function areaName(areaId: number): string {
  return props.areas.find(a => a.id === areaId)?.name ?? String(areaId)
}

function open(row: Asset): void {
  asset.value = row
  view.value = null
  error.value = ''
  innerTab.value = 'open'
  visible.value = true
  void load()
}
async function load(): Promise<void> {
  if (!asset.value) return
  loading.value = true
  try {
    view.value = await assetApi.maintenance(asset.value.id)
    error.value = ''
  } catch (e) {
    error.value = errorMessage(e, tr('assets.loadFailed'))
  } finally {
    loading.value = false
  }
}

async function dispatchPlan(row: MaintenancePlan): Promise<void> {
  error.value = ''
  try {
    const result = await maintenancePlanApi.generateOrder(row.id)
    if (result.reused) {
      ElMessage.info(tr('assets.detail.reused'))
      const number = view.value?.openOrders.find(o => o.id === result.orderId)?.number
      if (number) emit('openOrder', number)
    } else {
      ElMessage.success(tr('assets.detail.created'))
      emit('changed')
    }
    await load()
  } catch (e) {
    error.value = errorMessage(e, tr('assets.actionFailed'))
  }
}

const planDialog = ref(false)
const planSaving = ref(false)
const planError = ref('')
const planForm = reactive({ id: 0, title: '', intervalDays: 30, owner: '', nextDue: null as Date | null, enabled: true })
function openPlan(row?: MaintenancePlan): void {
  planForm.id = row?.id ?? 0
  planForm.title = row?.title ?? ''
  planForm.intervalDays = row?.intervalDays ?? 30
  planForm.owner = row?.owner ?? ''
  planForm.nextDue = row?.nextDueTs ? new Date(row.nextDueTs) : null
  planForm.enabled = row?.enabled ?? true
  planError.value = ''
  planDialog.value = true
}
async function savePlan(): Promise<void> {
  if (!asset.value) return
  planSaving.value = true
  planError.value = ''
  try {
    const input = {
      title: planForm.title.trim(), intervalDays: planForm.intervalDays,
      owner: planForm.owner.trim(), nextDueTs: planForm.nextDue?.getTime() ?? null, enabled: planForm.enabled
    }
    if (planForm.id) await maintenancePlanApi.update(planForm.id, input)
    else await maintenancePlanApi.createForAsset(asset.value.id, input)
    planDialog.value = false
    await load()
    ElMessage.success(tr('assets.saved'))
  } catch (e) {
    planError.value = errorMessage(e, tr('assets.saveFailed'))
  } finally {
    planSaving.value = false
  }
}
async function removePlan(row: MaintenancePlan): Promise<void> {
  error.value = ''
  try {
    await maintenancePlanApi.remove(row.id)
    await load()
    ElMessage.success(tr('assets.deleted'))
  } catch (e) {
    error.value = errorMessage(e, tr('assets.deleteFailed'))
  }
}

function report(): void {
  if (!asset.value) return
  emit('report', asset.value)
  visible.value = false
}

defineExpose({ open })
</script>

<style scoped>
.asset-meta {
  display: flex;
  gap: 12px;
  align-items: center;
  margin-bottom: 8px;
  color: var(--el-text-color-regular);
}
.detail-tabs :deep(.el-tabs__header) { margin-bottom: 8px; }
.plan-toolbar { flex-wrap: wrap; margin-bottom: 4px; }
</style>
