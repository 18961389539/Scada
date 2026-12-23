<template>
  <div class="page">
    <div class="toolbar">
      <el-input v-model="search" clearable :placeholder="$t('productionBatches.search')" :aria-label="$t('productionBatches.search')" class="search" data-test="batch-search" @clear="reload" @keyup.enter="reload" />
      <el-button type="primary" :disabled="mobileBlocked || !canStart" data-test="batch-start" @click="openStart()">{{ $t('productionBatches.start') }}</el-button>
      <el-button data-test="batch-units" @click="openUnits">{{ $t('productionBatches.manageUnits') }}</el-button>
      <el-button data-test="batch-reviews" @click="openReviews">{{ $t('productionBatches.reviews') }}</el-button>
      <el-button :loading="loading" data-test="batch-refresh" @click="reload">{{ $t('productionBatches.refresh') }}</el-button>
    </div>
    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon />
    <el-table :data="rows" size="small" data-test="production-batches" :empty-text="loadError || $t('productionBatches.empty')" @row-click="openDetail">
      <el-table-column prop="batchNumber" :label="$t('productionBatches.batchNumber')" min-width="140" show-overflow-tooltip />
      <el-table-column :label="$t('productionBatches.unit')" min-width="140" show-overflow-tooltip>
        <template #default="{ row }">{{ row.unitName || (row.unitId ? `#${row.unitId}` : '—') }}</template>
      </el-table-column>
      <el-table-column :label="$t('productionBatches.product')" min-width="130" show-overflow-tooltip>
        <template #default="{ row }">{{ row.productName || row.recipeName || '—' }}</template>
      </el-table-column>
      <el-table-column prop="recipeName" :label="$t('productionBatches.recipe')" min-width="160" show-overflow-tooltip>
        <template #default="{ row }">{{ row.recipeName }} v{{ row.recipeVersion }}</template>
      </el-table-column>
      <el-table-column prop="sequenceName" :label="$t('productionBatches.sequence')" min-width="140" show-overflow-tooltip>
        <template #default="{ row }">{{ row.sequenceName || '—' }}</template>
      </el-table-column>
      <el-table-column :label="$t('productionBatches.status')" width="110">
        <template #default="{ row }"><el-tag size="small" :type="statusType[row.status]">{{ row.statusLabel }}</el-tag></template>
      </el-table-column>
      <el-table-column :label="$t('productionBatches.startedBy')" min-width="140" show-overflow-tooltip>
        <template #default="{ row }"><div>{{ row.startedBy }}</div><div class="muted tiny">{{ formatTime(row.startedTs) }}</div></template>
      </el-table-column>
      <el-table-column prop="message" :label="$t('productionBatches.message')" min-width="220" show-overflow-tooltip />
      <el-table-column width="160">
        <template #default="{ row }">
          <el-button size="small" link data-test="batch-open" @click.stop="openDetail(row)">{{ $t('productionBatches.detail') }}</el-button>
          <el-button v-if="canAbort(row)" size="small" type="danger" link :disabled="mobileBlocked" :data-test="`batch-abort-${row.id}`" @click.stop="abort(row)">{{ $t('productionBatches.abort') }}</el-button>
        </template>
      </el-table-column>
    </el-table>
    <el-button v-if="more" :loading="loadingOlder" data-test="batches-older" @click="loadOlder">{{ $t('designReview2.loadOlder') }}</el-button>

    <el-drawer v-model="detailOpen" :title="detailTitle" size="640px" data-test="batch-detail">
      <template v-if="detail">
        <p><strong>{{ $t('productionBatches.batchNumber') }}</strong> {{ detail.batch.batchNumber }} · {{ detail.batch.statusLabel }}</p>
        <p>{{ $t('productionBatches.unit') }}：{{ detail.batch.unitName || (detail.batch.unitId ? `#${detail.batch.unitId}` : '—') }}</p>
        <p class="muted">{{ detail.batch.message }}</p>
        <div class="snapshot-box" data-test="batch-snapshot">
          <div class="section-head">
            <h4>{{ $t('productionBatches.frozenVersions') }}</h4>
            <el-button v-if="canRestoreRecipe" size="small" :loading="restoring" data-test="batch-restore-recipe" @click="restoreRecipe">{{ $t('productionBatches.restoreRecipe') }}</el-button>
          </div>
          <p class="tiny">{{ $t('productionBatches.product') }}：{{ detail.snapshot.productName || detail.batch.productName || '—' }}</p>
          <p class="tiny">{{ $t('productionBatches.unit') }}：{{ detail.snapshot.unit?.name || detail.batch.unitName }} · {{ $t('productionBatches.revision', [detail.snapshot.unit?.revision ?? detail.batch.unitRevision]) }}</p>
          <p class="tiny">
            {{ $t('productionBatches.recipe') }}：{{ detail.snapshot.recipe?.recipeName || detail.batch.recipeName }} v{{ detail.snapshot.recipe?.version ?? detail.batch.recipeVersion }} ·
            {{ $t('productionBatches.templateRevision', [detail.snapshot.recipe?.templateRevision ?? detail.batch.recipeTemplateRevision]) }}
          </p>
          <p class="tiny">{{ $t('productionBatches.sequence') }}：{{ detail.snapshot.sequence?.name || detail.batch.sequenceName || '—' }} · {{ $t('productionBatches.revision', [detail.snapshot.sequence?.revision ?? detail.batch.sequenceRevision ?? '—']) }}</p>
          <p class="tiny">{{ $t('productionBatches.mappingVersion') }}：<span class="mono">{{ detail.snapshot.keyPointMappingVersion || detail.batch.keyPointMappingVersion || '—' }}</span></p>
          <p class="tiny">
            <el-tag size="small" :type="detail.batch.recipeEffective ? 'success' : 'info'" data-test="batch-recipe-effective">{{ detail.batch.recipeEffective ? $t('productionBatches.recipeEffectiveYes') : $t('productionBatches.recipeEffectiveNo') }}</el-tag>
            <span v-if="detail.batch.recipeEffectiveTs"> · {{ $t('productionBatches.recipeEffectiveEvidence') }} {{ formatTime(detail.batch.recipeEffectiveTs) }}</span>
            <span v-if="detail.batch.sequenceStartedTs"> · {{ $t('productionBatches.sequenceStartedAt') }} {{ formatTime(detail.batch.sequenceStartedTs) }}</span>
          </p>
          <template v-if="detail.snapshot.keyPointMapping?.length">
            <p class="tiny muted">{{ $t('productionBatches.mappingTable') }}</p>
            <el-table :data="detail.snapshot.keyPointMapping" size="small" data-test="batch-point-mapping">
              <el-table-column prop="source" :label="$t('productionBatches.mappingSource')" width="110" />
              <el-table-column prop="key" :label="$t('productionBatches.mappingKey')" min-width="90" show-overflow-tooltip />
              <el-table-column :label="$t('productionBatches.mappingTag')" min-width="130" show-overflow-tooltip><template #default="{ row }">{{ row.name }} (#{{ row.tagId }}{{ row.tagName ? ` ${row.tagName}` : '' }})</template></el-table-column>
              <el-table-column :label="$t('productionBatches.mappingDevice')" min-width="120" show-overflow-tooltip><template #default="{ row }">{{ row.deviceName || (row.deviceId ? `#${row.deviceId}` : '—') }}</template></el-table-column>
              <el-table-column :label="$t('productionBatches.mappingAddress')" width="100"><template #default="{ row }">{{ row.address ?? '—' }}</template></el-table-column>
              <el-table-column :label="$t('productionBatches.mappingStaging')" min-width="110" show-overflow-tooltip><template #default="{ row }">{{ row.stagingTagId ? `#${row.stagingTagId}${row.stagingTagName ? ` ${row.stagingTagName}` : ''}` : '—' }}</template></el-table-column>
            </el-table>
          </template>
        </div>
        <div v-if="detail.review.kind && detail.review.kind !== 'None'" class="review-box" data-test="batch-review-box">
          <h4>{{ $t('productionBatches.reviewSection') }}</h4>
          <p class="tiny">
            <strong>{{ $t('productionBatches.reviewKind') }}：</strong>{{ detail.review.kindLabel }}
            <el-tag size="small" :type="detail.review.resolved ? 'success' : 'warning'">{{ detail.review.resolved ? $t('productionBatches.reviewResolved') : $t('productionBatches.reviewOpen') }}</el-tag>
          </p>
          <p class="tiny muted">{{ $t('productionBatches.reviewDetailHint') }}</p>
          <p v-if="detail.review.reviewedTs" class="tiny">{{ $t('productionBatches.reviewStatus') }}：{{ detail.review.reviewedBy }} · {{ formatTime(detail.review.reviewedTs) }} · {{ detail.review.result || '—' }}<template v-if="detail.review.note"> · {{ detail.review.note }}</template></p>
          <p v-if="detail.traceability.attempts.length" class="tiny">{{ $t('productionBatches.traceabilityAttempts') }}：{{ detail.traceability.attempts.length }}</p>
          <el-table v-if="detail.traceability.attempts.length" :data="detail.traceability.attempts" size="small" data-test="batch-traceability-attempts">
            <el-table-column :label="$t('productionBatches.traceabilityAttemptTime')" width="150"><template #default="{ row }">{{ formatTime(row.startedTs) }}</template></el-table-column>
            <el-table-column prop="jobName" :label="$t('productionBatches.traceabilityJob')" min-width="120" show-overflow-tooltip />
            <el-table-column prop="sn" label="SN" min-width="110" show-overflow-tooltip />
            <el-table-column :label="$t('productionBatches.traceabilityFailure')" width="120"><template #default="{ row }"><el-tag v-if="row.interruption" size="small" type="danger">{{ row.failureKind }}</el-tag><span v-else>{{ row.failureKind }}</span></template></el-table-column>
            <el-table-column prop="error" :label="$t('productionBatches.traceabilityError')" min-width="180" show-overflow-tooltip />
          </el-table>
          <template v-if="!detail.review.resolved && canControlDetail">
            <el-input v-model="reviewNote" type="textarea" :rows="2" maxlength="500" :placeholder="$t('productionBatches.reviewNotePlaceholder')" data-test="batch-review-note" />
            <div class="review-actions">
              <el-button type="primary" :loading="reviewSubmitting" data-test="batch-review-resolve" @click="submitReview('Resolved')">{{ $t('productionBatches.reviewResolve') }}</el-button>
              <el-button :loading="reviewSubmitting" data-test="batch-review-pending" @click="submitReview('Pending')">{{ $t('productionBatches.reviewPending') }}</el-button>
            </div>
          </template>
        </div>
        <div v-if="detail.download" class="download-receipt" data-test="batch-download-receipt">
          <p class="tiny">
            <strong>{{ $t('productionBatches.downloadReceipt') }}</strong>
            #{{ detail.download.id }}
            <el-tag size="small" :type="downloadStatusType(detail.download.status)">{{ detail.download.statusLabel }}</el-tag>
            · {{ $t('recipesView.downloadSummary', [detail.download.doneCount, detail.download.unknownCount, detail.download.skippedCount]) }}
          </p>
          <p class="tiny">{{ $t('recipesView.requestedAt', [detail.download.requestedBy, formatTime(detail.download.createdTs)]) }}<span v-if="detail.download.approvedBy"> · {{ $t('recipesView.approval', [detail.download.approvedBy]) }}</span></p>
          <p v-if="detail.download.verifiedBy" class="tiny">{{ $t('recipesView.verifiedByAt', [detail.download.verifiedBy, formatTime(detail.download.verifiedTs)]) }} · {{ verifyResultLabels[detail.download.verifyResult] ?? detail.download.verifyResult }}</p>
          <p v-if="detail.download.message" class="tiny muted">{{ detail.download.message }}</p>
        </div>
        <h4>{{ $t('productionBatches.recipeResults') }}</h4>
        <el-table v-if="detail.download" :data="detail.download.results" size="small" data-test="batch-recipe-results">
          <el-table-column prop="name" :label="$t('productionBatches.parameter')" min-width="100" />
          <el-table-column prop="target" :label="$t('productionBatches.target')" width="90" />
          <el-table-column prop="readBack" :label="$t('productionBatches.readBack')" width="90" />
          <el-table-column prop="status" :label="$t('productionBatches.status')" width="90" />
          <el-table-column prop="message" :label="$t('productionBatches.message')" min-width="140" show-overflow-tooltip />
        </el-table>
        <p v-else class="muted">{{ $t('productionBatches.noDownload') }}</p>
        <h4>{{ $t('productionBatches.sequenceResults') }}</h4>
        <el-table v-if="detail.sequenceRun" :data="detail.sequenceRun.steps" size="small" data-test="batch-sequence-steps">
          <el-table-column prop="name" :label="$t('productionBatches.step')" min-width="120" />
          <el-table-column prop="status" :label="$t('productionBatches.status')" width="90" />
          <el-table-column prop="message" :label="$t('productionBatches.message')" min-width="160" show-overflow-tooltip />
        </el-table>
        <p v-else class="muted">{{ $t('productionBatches.noSequence') }}</p>
        <div class="quantity-box" data-test="batch-quantity-box">
          <div class="section-head">
            <h4>{{ $t('productionBatches.quantitySection') }}</h4>
            <el-tag size="small" :type="detail.batch.quantityReconciled ? 'success' : 'info'" data-test="batch-quantity-status">{{ detail.batch.quantityReconciled ? $t('productionBatches.quantityReconciled') : $t('productionBatches.quantityNotReconciled') }}</el-tag>
          </div>
          <p class="tiny muted">{{ $t('productionBatches.quantityHint') }}</p>
          <p v-if="detail.batch.quantityReconciledBy" class="tiny">
            {{ $t('productionBatches.quantityReconciledBy') }}：{{ detail.batch.quantityReconciledBy }} · {{ formatTime(detail.batch.quantityReconciledTs) }}<template v-if="detail.batch.quantityNote"> · {{ detail.batch.quantityNote }}</template>
          </p>
          <el-form :inline="true" size="small" class="quantity-form">
            <el-form-item :label="$t('productionBatches.goodCount')"><el-input-number v-model="quantityForm.goodCount" :min="0" :step="1" :disabled="!canReconcileQuantity" data-test="batch-good-count" /></el-form-item>
            <el-form-item :label="$t('productionBatches.scrapCount')"><el-input-number v-model="quantityForm.scrapCount" :min="0" :step="1" :disabled="!canReconcileQuantity" data-test="batch-scrap-count" /></el-form-item>
            <el-form-item :label="$t('productionBatches.reworkCount')"><el-input-number v-model="quantityForm.reworkCount" :min="0" :step="1" :disabled="!canReconcileQuantity" data-test="batch-rework-count" /></el-form-item>
            <el-form-item :label="$t('productionBatches.pendingInspectionCount')"><el-input-number v-model="quantityForm.pendingInspectionCount" :min="0" :step="1" :disabled="!canReconcileQuantity" data-test="batch-pending-count" /></el-form-item>
          </el-form>
          <p class="tiny">{{ $t('productionBatches.quantityTotal') }}：{{ quantityTotal }}</p>
          <el-input v-model="quantityForm.note" maxlength="500" :disabled="!canReconcileQuantity" :placeholder="$t('productionBatches.quantityNote')" data-test="batch-quantity-note" />
          <p v-if="!canReconcileQuantity" class="tiny muted">{{ $t('productionBatches.quantityNotEnded') }}</p>
          <div v-if="canReconcileQuantity" class="review-actions">
            <el-button type="primary" size="small" :loading="quantitySubmitting" data-test="batch-quantity-submit" @click="submitQuantities">{{ $t('productionBatches.quantityReconcile') }}</el-button>
          </div>
        </div>
        <h4>{{ $t('productionBatches.audits') }}</h4>
        <el-table :data="detail.audits" size="small" data-test="batch-audits">
          <el-table-column :label="$t('productionBatches.time')" width="150"><template #default="{ row }">{{ formatTime(row.ts) }}</template></el-table-column>
          <el-table-column prop="userName" :label="$t('productionBatches.operator')" width="110" show-overflow-tooltip />
          <el-table-column prop="action" :label="$t('productionBatches.action')" min-width="160" show-overflow-tooltip />
          <el-table-column prop="result" :label="$t('productionBatches.result')" min-width="180" show-overflow-tooltip />
        </el-table>
      </template>
    </el-drawer>

    <el-dialog v-model="startOpen" :title="$t('productionBatches.start')" width="560px" :close-on-click-modal="!submitting" data-test="batch-start-dialog">
      <el-form label-width="120px">
        <el-form-item :label="$t('productionBatches.batchNumber')" required>
          <el-input v-model="form.batchNumber" maxlength="100" data-test="batch-number" />
        </el-form-item>
        <el-form-item :label="$t('productionBatches.recipe')" required>
          <el-select v-model="form.recipeId" filterable :placeholder="$t('productionBatches.pickRecipe')" data-test="batch-recipe" @change="onRecipeChange">
            <el-option v-for="r in publishedRecipes" :key="r.id" :label="`${r.name} v${r.publishedVersion}`" :value="r.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('productionBatches.unit')" required>
          <el-select v-model="form.unitId" filterable :placeholder="$t('productionBatches.pickUnit')" data-test="batch-unit">
            <el-option v-for="unit in unitsForRecipe" :key="unit.id" :label="unit.name" :value="unit.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('productionBatches.sequence')">
          <el-select v-model="form.sequenceId" clearable filterable :placeholder="$t('productionBatches.optionalSequence')" data-test="batch-sequence">
            <el-option v-for="s in sequencesForUnit" :key="s.id" :label="s.name" :value="s.id" />
          </el-select>
        </el-form-item>
      </el-form>
      <el-alert v-if="catalogError" :title="catalogError" type="error" :closable="false" show-icon data-test="batch-catalog-error" style="margin-bottom: 8px">
        <el-button size="small" data-test="batch-catalog-retry" @click="reloadCatalog">{{ $t('batchStart.retryCatalog') }}</el-button>
      </el-alert>
      <el-alert v-if="startError" :title="startError" type="error" :closable="false" show-icon style="margin-bottom: 8px" />
      <ul v-if="check?.refusals?.length" class="refusals">
        <li v-for="item in check.refusals" :key="item">{{ item }}</li>
      </ul>
      <template #footer>
        <el-button :disabled="submitting" @click="startOpen = false">{{ $t('productionBatches.cancel') }}</el-button>
        <el-button :loading="checking" :disabled="!form.recipeId || !!catalogError" data-test="batch-check" @click="prepare">{{ $t('productionBatches.check') }}</el-button>
        <el-button type="primary" :loading="submitting" :disabled="!check?.ok || !!catalogError" data-test="batch-confirm" @click="confirm">{{ $t('productionBatches.confirm') }}</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="unitOpen" :title="$t('productionBatches.manageUnits')" width="640px" data-test="process-unit-dialog">
      <p class="muted tiny">{{ $t('productionBatches.modulesHint') }}</p>
      <el-form label-width="100px">
        <el-form-item :label="$t('productionBatches.unitName')"><el-input v-model="unitForm.name" maxlength="100" data-test="process-unit-name" /></el-form-item>
        <el-form-item :label="$t('recipesView.area')">
          <el-select v-model="unitForm.areaId" data-test="process-unit-area">
            <el-option v-for="area in unitAreas" :key="area.id" :label="area.name" :value="area.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('productionBatches.equipmentModules')"><el-input v-model="unitForm.modulesText" type="textarea" :rows="3" data-test="process-unit-modules" /></el-form-item>
      </el-form>
      <el-button type="primary" data-test="process-unit-save" :loading="unitSaving" @click="saveUnit">{{ $t('productionBatches.newUnit') }}</el-button>
      <el-alert v-if="unitError" :title="unitError" type="error" :closable="false" show-icon style="margin: 8px 0" />
      <el-table :data="units" size="small" data-test="process-units">
        <el-table-column prop="name" :label="$t('productionBatches.unitName')" min-width="140" />
        <el-table-column :label="$t('productionBatches.equipmentModules')" min-width="180"><template #default="{ row }">{{ (row.equipmentModules || []).join('、') || '—' }}</template></el-table-column>
        <el-table-column width="90"><template #default="{ row }"><el-button size="small" type="danger" link @click="removeUnit(row)">{{ $t('screensView.delete') }}</el-button></template></el-table-column>
      </el-table>
    </el-dialog>
    <el-dialog v-model="reviewsOpen" :title="$t('productionBatches.reviewQueueTitle')" width="900px" data-test="batch-reviews-dialog">
      <div class="review-toolbar">
        <el-radio-group v-model="reviewTab" size="small" data-test="batch-review-tabs">
          <el-radio-button value="recipe">{{ $t('productionBatches.reviewRecipeNotStarted') }} ({{ reviews?.counts.recipeEffectiveNotStarted ?? 0 }})</el-radio-button>
          <el-radio-button value="traceability">{{ $t('productionBatches.reviewTraceabilityInterrupted') }} ({{ reviews?.counts.startedTraceabilityInterrupted ?? 0 }})</el-radio-button>
        </el-radio-group>
        <el-button size="small" :loading="reviewsLoading" data-test="batch-review-refresh" @click="loadReviews">{{ $t('productionBatches.reviewRefresh') }}</el-button>
      </div>
      <el-alert v-if="reviewsError" :title="reviewsError" type="error" :closable="false" show-icon style="margin: 8px 0" />
      <el-table :data="reviewRows" size="small" data-test="batch-review-rows" :empty-text="$t('productionBatches.reviewEmpty')">
        <el-table-column :label="$t('productionBatches.batchNumber')" min-width="130" show-overflow-tooltip><template #default="{ row }">{{ row.batch.batchNumber }}</template></el-table-column>
        <el-table-column :label="$t('productionBatches.unit')" min-width="120" show-overflow-tooltip><template #default="{ row }">{{ row.batch.unitName || `#${row.batch.unitId}` }}</template></el-table-column>
        <el-table-column :label="$t('productionBatches.product')" min-width="120" show-overflow-tooltip><template #default="{ row }">{{ row.batch.productName || row.batch.recipeName }}</template></el-table-column>
        <el-table-column :label="$t('productionBatches.status')" width="100"><template #default="{ row }"><el-tag size="small" :type="statusType[row.batch.status]">{{ row.batch.statusLabel }}</el-tag></template></el-table-column>
        <el-table-column :label="$t('productionBatches.message')" min-width="200" show-overflow-tooltip><template #default="{ row }">{{ reviewEvidence(row) }}</template></el-table-column>
        <el-table-column :label="$t('productionBatches.reviewStatus')" width="120">
          <template #default="{ row }"><el-tag size="small" :type="row.resolved ? 'success' : 'warning'">{{ row.resolved ? $t('productionBatches.reviewResolved') : $t('productionBatches.reviewOpen') }}</el-tag></template>
        </el-table-column>
        <el-table-column width="140"><template #default="{ row }"><el-button size="small" link data-test="batch-review-open" @click="openReviewItem(row)">{{ $t('productionBatches.reviewOpenDetail') }}</el-button></template></el-table-column>
      </el-table>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { productionBatchApi, type ProductionBatch, type ProductionBatchCheck, type ProductionBatchDetail, type ProductionBatchReviewItem, type ProductionBatchReviewQueue } from '../api/productionBatches'
import { recipeApi, type Recipe } from '../api/recipes'
import { processUnitApi, type ProcessUnit } from '../api/processUnits'
import { areaApi } from '../api'
import { controlApi, type ControlSequence } from '../api/control'
import { errorMessage } from '../api/http'
import { formatTime } from '../utils'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { usePolling } from '../composables/usePolling'
import { controlBlockedOnMobile, loadClientPolicy } from '../mobile'
import { tr } from '../i18n'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const mobileBlocked = computed(() => controlBlockedOnMobile())
const canStart = computed(() => can(auth.user, 'Control'))
function canAbort(row: ProductionBatch): boolean {
  return can(auth.user, 'Control', row.areaId) && (row.status === 'Starting' || row.status === 'Running')
}

const statusType: Record<string, 'warning' | 'danger' | 'info' | 'success' | undefined> = {
  Starting: 'warning', Running: 'warning', Completed: 'success', Failed: 'danger', Aborted: 'info', NeedsConfirmation: 'warning'
}
function downloadStatusType(status: string): 'success' | 'danger' | 'warning' {
  return status === 'Completed' ? 'success' : status === 'PartiallyApplied' || status === 'Failed' ? 'danger' : 'warning'
}
const verifyResultLabels: Record<string, string> = {
  Matched: tr('recipesView.verifyMatched'),
  Adjusted: tr('recipesView.verifyAdjusted'),
  Unresolved: tr('recipesView.verifyUnresolved'),
  Pending: tr('recipesView.verifyPending'),
  None: tr('recipesView.notVerified')
}

const search = ref('')
const rows = ref<ProductionBatch[]>([])
const loading = ref(false)
const loadError = ref('')
const more = ref(false)
const next = ref<number | null>(null)
const loadingOlder = ref(false)
let disposed = false
let seq = 0
const recipes = ref<Recipe[]>([])
const sequences = ref<ControlSequence[]>([])
const units = ref<ProcessUnit[]>([])
const unitAreas = ref<{ id: number; name: string }[]>([])
const unitOpen = ref(false)
const unitSaving = ref(false)
const unitError = ref('')
const unitForm = reactive({ name: '', areaId: 0, modulesText: '' })
async function openUnits(): Promise<void> {
  unitError.value = ''
  try { unitAreas.value = (await areaApi.list()).map(area => ({ id: area.id, name: area.name })) } catch (error) { unitError.value = errorMessage(error, tr('productionBatches.manageUnits')) }
  try { units.value = await processUnitApi.list() } catch (error) { unitError.value = errorMessage(error, tr('productionBatches.manageUnits')) }
  unitForm.areaId = unitForm.areaId || unitAreas.value[0]?.id || 0
  unitOpen.value = true
}
async function saveUnit(): Promise<void> {
  const name = unitForm.name.trim()
  if (!name || !unitForm.areaId) { unitError.value = tr('productionBatches.needUnit'); return }
  unitSaving.value = true
  try {
    await processUnitApi.save({ name, areaId: unitForm.areaId, equipmentModules: unitForm.modulesText.split(/[\n,，、]/).map(item => item.trim()).filter(Boolean) })
    unitForm.name = ''; unitForm.modulesText = ''
    units.value = await processUnitApi.list(); unitError.value = ''
  } catch (error) { unitError.value = errorMessage(error, tr('productionBatches.startFailed')) }
  finally { unitSaving.value = false }
}
async function removeUnit(row: ProcessUnit): Promise<void> {
  try {
    await ElMessageBox.confirm(tr('productionBatches.deleteUnitConfirm', [row.name]), tr('screensView.delete'))
    await processUnitApi.remove(row.id)
    units.value = await processUnitApi.list()
  } catch (error) {
    if (error === 'cancel' || error === 'close') return
    unitError.value = errorMessage(error, tr('productionBatches.startFailed'))
  }
}
const templates = ref<{ id: number; unitId?: number | null; areaId: number }[]>([])
const catalogError = ref('')
const catalogReady = ref(false)

async function reload(): Promise<void> {
  const token = ++seq
  loading.value = true
  try {
    const page = await productionBatchApi.list(search.value.trim() || undefined)
    if (disposed || token !== seq) return
    rows.value = page.items
    more.value = page.more
    next.value = page.next
    loadError.value = ''
  } catch (e) {
    if (!disposed && token === seq) loadError.value = errorMessage(e, tr('productionBatches.loadFailed'))
  } finally { if (token === seq) loading.value = false }
}

async function loadOlder(): Promise<void> {
  if (loadingOlder.value || next.value == null) return
  loadingOlder.value = true
  try {
    const page = await productionBatchApi.list(search.value.trim() || undefined, next.value)
    const ids = new Set(rows.value.map(r => r.id))
    rows.value = [...rows.value, ...page.items.filter(r => !ids.has(r.id))]
    more.value = page.more
    next.value = page.next
  } catch (e) {
    loadError.value = errorMessage(e, tr('productionBatches.loadFailed'))
  } finally { loadingOlder.value = false }
}

const active = computed(() => rows.value.some(r => r.status === 'Starting' || r.status === 'Running'))
usePolling(reload, 1000, { enabled: () => !loading.value && active.value })

const detailOpen = ref(false)
const detail = ref<ProductionBatchDetail | null>(null)
const detailTitle = computed(() => detail.value ? `${tr('productionBatches.detail')} ${detail.value.batch.batchNumber}` : tr('productionBatches.detail'))
const quantityForm = reactive({ goodCount: 0, scrapCount: 0, reworkCount: 0, pendingInspectionCount: 0, note: '' })
const quantitySubmitting = ref(false)
const restoring = ref(false)
const reviewNote = ref('')
const reviewSubmitting = ref(false)
const quantityTotal = computed(() => (quantityForm.goodCount || 0) + (quantityForm.scrapCount || 0) + (quantityForm.reworkCount || 0) + (quantityForm.pendingInspectionCount || 0))
const canControlDetail = computed(() => !!detail.value && can(auth.user, 'Control', detail.value.batch.areaId))
const canRestoreRecipe = computed(() => !!detail.value && can(auth.user, 'Configure', detail.value.batch.areaId) && detail.value.batch.recipeId > 0)
const canReconcileQuantity = computed(() => canControlDetail.value && !!detail.value && !['Starting', 'Running'].includes(detail.value.batch.status))

function syncQuantityForm(batch: ProductionBatch): void {
  quantityForm.goodCount = batch.goodCount ?? 0
  quantityForm.scrapCount = batch.scrapCount ?? 0
  quantityForm.reworkCount = batch.reworkCount ?? 0
  quantityForm.pendingInspectionCount = batch.pendingInspectionCount ?? 0
  quantityForm.note = batch.quantityNote ?? ''
}

async function openDetail(row: ProductionBatch): Promise<void> {
  try {
    detail.value = await productionBatchApi.get(row.id)
    syncQuantityForm(detail.value.batch)
    reviewNote.value = detail.value.review?.note ?? ''
    detailOpen.value = true
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('productionBatches.loadFailed')))
  }
}

async function reloadDetail(): Promise<void> {
  if (!detail.value) return
  detail.value = await productionBatchApi.get(detail.value.batch.id)
}

async function submitReview(result: 'Resolved' | 'Pending'): Promise<void> {
  const current = detail.value
  if (!current || reviewSubmitting.value) return
  reviewSubmitting.value = true
  try {
    await productionBatchApi.review(current.batch.id, current.review.kind, result, reviewNote.value.trim() || null)
    ElMessage.success(tr('productionBatches.reviewSubmitted'))
    await reloadDetail()
    await reload()
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('productionBatches.reviewFailed')))
  } finally { reviewSubmitting.value = false }
}

async function submitQuantities(): Promise<void> {
  const current = detail.value
  if (!current || quantitySubmitting.value) return
  const values = [quantityForm.goodCount, quantityForm.scrapCount, quantityForm.reworkCount, quantityForm.pendingInspectionCount]
  if (values.some(value => !Number.isInteger(value) || value < 0)) {
    ElMessage.warning(tr('productionBatches.quantityInvalid'))
    return
  }
  quantitySubmitting.value = true
  try {
    await productionBatchApi.reconcileQuantities(current.batch.id, {
      goodCount: quantityForm.goodCount,
      scrapCount: quantityForm.scrapCount,
      reworkCount: quantityForm.reworkCount,
      pendingInspectionCount: quantityForm.pendingInspectionCount,
      note: quantityForm.note.trim() || null
    })
    ElMessage.success(tr('productionBatches.quantitySaved'))
    await reloadDetail()
    syncQuantityForm(detail.value!.batch)
    await reload()
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('productionBatches.quantityFailed')))
  } finally { quantitySubmitting.value = false }
}

async function restoreRecipe(): Promise<void> {
  const current = detail.value
  if (!current || restoring.value) return
  try {
    await ElMessageBox.confirm(
      tr('productionBatches.restoreRecipeConfirm', [current.batch.batchNumber, current.batch.recipeVersion]),
      tr('productionBatches.restoreRecipe'), { type: 'warning' })
  } catch { return }
  restoring.value = true
  try {
    const restored = await productionBatchApi.restoreRecipe(current.batch.id)
    ElMessage.success(tr('productionBatches.restoreRecipeDone', [restored.version]))
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('productionBatches.restoreRecipeFailed')))
  } finally { restoring.value = false }
}

const reviewsOpen = ref(false)
const reviewsLoading = ref(false)
const reviewsError = ref('')
const reviews = ref<ProductionBatchReviewQueue | null>(null)
const reviewTab = ref<'recipe' | 'traceability'>('recipe')
const reviewRows = computed<ProductionBatchReviewItem[]>(() => reviewTab.value === 'recipe'
  ? reviews.value?.recipeEffectiveNotStarted ?? []
  : reviews.value?.startedTraceabilityInterrupted ?? [])

async function loadReviews(): Promise<void> {
  reviewsLoading.value = true
  try {
    reviews.value = await productionBatchApi.reviews()
    reviewsError.value = ''
  } catch (e) {
    reviewsError.value = errorMessage(e, tr('productionBatches.loadFailed'))
  } finally { reviewsLoading.value = false }
}

async function openReviews(): Promise<void> {
  reviewsOpen.value = true
  await loadReviews()
}

async function openReviewItem(item: ProductionBatchReviewItem): Promise<void> {
  reviewsOpen.value = false
  await openDetail(item.batch)
}

function reviewEvidence(item: ProductionBatchReviewItem): string {
  if (item.reviewKind === 'RecipeEffectiveNotStarted') {
    const suffix = item.evidence.recipeDownloadId ? ` · #${item.evidence.recipeDownloadId}` : ''
    return tr('productionBatches.recipeNotStartedEvidence') + suffix
  }
  return `${tr('productionBatches.traceabilityEvidence')} (${item.evidence.traceabilityAttempts.length})`
}

async function abort(row: ProductionBatch): Promise<void> {
  try {
    await ElMessageBox.confirm(tr('productionBatches.confirmAbort', [row.batchNumber]), tr('productionBatches.abort'), { type: 'warning' })
  } catch { return }
  try {
    await productionBatchApi.abort(row.id)
    await reload()
    if (detail.value?.batch.id === row.id) detail.value = await productionBatchApi.get(row.id)
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('productionBatches.abortFailed')))
  }
}

const startOpen = ref(false)
const submitting = ref(false)
const checking = ref(false)
const startError = ref('')
const check = ref<ProductionBatchCheck | null>(null)
const form = reactive({ batchNumber: '', recipeId: null as number | null, sequenceId: null as number | null, unitId: null as number | null })
const selectedRecipe = computed(() => recipes.value.find(item => item.id === form.recipeId))
const publishedRecipes = computed(() => recipes.value.filter(recipe => recipe.publishedVersion != null))
const unitsForRecipe = computed(() => {
  const recipe = selectedRecipe.value
  if (!recipe) return units.value
  const template = templates.value.find(item => item.id === recipe.templateId)
  if (template?.unitId) return units.value.filter(unit => unit.id === template.unitId)
  return units.value.filter(unit => unit.areaId === recipe.areaId)
})
const sequencesForUnit = computed(() => sequences.value.filter(item => form.unitId == null || item.unitId == null || item.unitId === form.unitId))

function onRecipeChange(): void {
  check.value = null
  const recipe = recipes.value.find(item => item.id === form.recipeId)
  const template = recipe ? templates.value.find(item => item.id === recipe.templateId) : null
  form.unitId = template?.unitId ?? unitsForRecipe.value[0]?.id ?? null
  if (form.sequenceId != null && !sequencesForUnit.value.some(item => item.id === form.sequenceId)) form.sequenceId = null
}

async function reloadCatalog(): Promise<void> {
  catalogError.value = ''
  const [recipeResult, sequenceResult, unitResult, templateResult] = await Promise.allSettled([recipeApi.list(), controlApi.sequences(), processUnitApi.list(), recipeApi.templates()])
  const failed: string[] = []
  if (recipeResult.status === 'fulfilled') recipes.value = recipeResult.value
  else failed.push(errorMessage(recipeResult.reason, tr('productionBatches.recipe')))
  if (sequenceResult.status === 'fulfilled') sequences.value = sequenceResult.value
  else failed.push(errorMessage(sequenceResult.reason, tr('productionBatches.sequence')))
  if (unitResult.status === 'fulfilled') units.value = unitResult.value
  else failed.push(errorMessage(unitResult.reason, tr('productionBatches.unit')))
  if (templateResult.status === 'fulfilled') templates.value = templateResult.value
  if (failed.length) {
    catalogReady.value = false
    catalogError.value = tr('batchStart.catalogFailed') + ' ' + failed.join('；')
  } else {
    catalogReady.value = true
    catalogError.value = ''
  }
}

async function openStart(preset?: { recipeId?: number; version?: number; sequenceId?: number }): Promise<void> {
  startError.value = ''
  check.value = null
  form.batchNumber = form.batchNumber || `B${Date.now().toString().slice(-8)}`
  await reloadCatalog()
  if (preset?.recipeId) form.recipeId = preset.recipeId
  if (preset?.sequenceId) form.sequenceId = preset.sequenceId
  onRecipeChange()
  startOpen.value = true
}

async function prepare(): Promise<void> {
  if (!form.recipeId) return
  checking.value = true
  startError.value = ''
  try {
    const recipe = recipes.value.find(r => r.id === form.recipeId)
    if (form.unitId == null) { startError.value = tr('productionBatches.needUnit'); checking.value = false; return }
    if (!recipe?.publishedVersion) { startError.value = tr('recipesView.noPublished'); checking.value = false; return }
    check.value = await productionBatchApi.check(form.recipeId, recipe.publishedVersion, form.sequenceId, form.unitId)
    if (!check.value.ok) startError.value = check.value.refusals.join('；') || tr('productionBatches.checkFailed')
  } catch (e) {
    check.value = null
    startError.value = errorMessage(e, tr('productionBatches.checkFailed'))
  } finally { checking.value = false }
}

async function confirm(): Promise<void> {
  if (!form.recipeId || !check.value?.ok || !form.batchNumber.trim()) {
    startError.value = tr('productionBatches.needNumber')
    return
  }
  if (controlBlockedOnMobile()) { startError.value = tr('screenRuntime.mobileControlBlocked'); return }
  if (form.sequenceId != null) {
    const sequence = sequences.value.find(item => item.id === form.sequenceId)
    if (sequence) {
      let running: { id: number; sequenceName: string; startedBy: string }[] = []
      try {
        const page = await controlApi.runs()
        running = page.items
          .filter(run => run.status === 'Running' && run.areaId === sequence.areaId && run.sequenceId !== sequence.id)
          .map(run => ({ id: run.id, sequenceName: run.sequenceName, startedBy: run.startedBy }))
      } catch { running = [] }
      if (running.length) {
        const runningText = running.map(run => `#${run.id} ${run.sequenceName}（${run.startedBy}）`).join('、')
        try {
          await ElMessageBox.confirm(tr('controlFilters.areaRunningMessage', [`#${sequence.areaId}`, runningText]), tr('controlFilters.areaRunningTitle'), {
            type: 'warning', confirmButtonText: tr('controlFilters.continueRun'), cancelButtonText: tr('productionBatches.cancel')
          })
        } catch { return }
      }
    }
  }
  submitting.value = true
  startError.value = ''
  try {

    if (form.unitId == null) { startError.value = tr('productionBatches.needUnit'); return }
    const created = await productionBatchApi.start(form.batchNumber.trim(), form.recipeId, check.value.version, form.sequenceId, form.unitId, check.value.confirmationChallenge)
    startOpen.value = false
    await reload()
    await openDetail(created)
    await router.replace({ query: {} })
  } catch (e) {
    startError.value = errorMessage(e, tr('productionBatches.startFailed'))
    check.value = null
  } finally { submitting.value = false }
}

watch(() => route.query, q => {
  const recipeId = Number(q.recipeId)
  const sequenceId = Number(q.sequenceId)
  if (recipeId > 0 || sequenceId > 0) void openStart({ recipeId: recipeId > 0 ? recipeId : undefined, sequenceId: sequenceId > 0 ? sequenceId : undefined })
})

onMounted(async () => {
  await loadClientPolicy()
  await reload()
  const recipeId = Number(route.query.recipeId)
  const sequenceId = Number(route.query.sequenceId)
  if (recipeId > 0 || sequenceId > 0) await openStart({ recipeId: recipeId > 0 ? recipeId : undefined, sequenceId: sequenceId > 0 ? sequenceId : undefined })
})
onBeforeUnmount(() => { disposed = true; seq++ })
</script>

<style scoped>
.page { display: flex; flex-direction: column; gap: 12px; }
.toolbar { display: flex; gap: 8px; align-items: center; }
.search { max-width: 240px; }
.muted { color: var(--el-text-color-secondary); }
.tiny { font-size: 12px; }
.refusals { margin: 0 0 8px; padding-left: 1.2em; color: var(--el-color-danger); }
.snapshot-box, .review-box, .quantity-box { margin: 10px 0; padding: 10px; border: 1px solid var(--el-border-color-lighter); border-radius: 4px; }
.section-head, .review-toolbar { display: flex; align-items: center; justify-content: space-between; gap: 8px; flex-wrap: wrap; }
.section-head h4 { margin: 0 0 6px; }
.review-actions { display: flex; gap: 8px; margin-top: 8px; }
.quantity-form { margin: 6px 0; }
.mono { font-family: monospace; word-break: break-all; }
</style>
