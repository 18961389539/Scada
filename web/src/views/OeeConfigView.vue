<template>
  <div class="page" v-loading="loading">
    <el-alert v-if="metaError" :title="metaError" type="error" :closable="false" show-icon data-test="oee-meta-error" />
    <el-button v-if="metaError" data-test="oee-meta-retry" @click="refreshMeta()">{{ $t('common.retry') }}</el-button>
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="oee-action-error" />
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t(operationsOnly ? 'ux.events.title' : 'oee.configTitle') }}</h3>
        <span class="spacer" />
        <router-link v-if="operationsOnly" to="/oee"><el-button>{{ $t('navMenu.oee') }}</el-button></router-link>
        <router-link v-else-if="can(auth.user, 'Control')" to="/production/events"><el-button data-test="oee-production-events">{{ $t('ux.events.title') }}</el-button></router-link>
        <el-button v-if="!operationsOnly && isGlobalConfigure" :loading="thOpening" data-test="oee-thresholds" @click="openThresholds">{{ $t('oee.thresholds') }}</el-button>
      </div>
      <p class="tiny muted">{{ $t(operationsOnly ? 'ux.events.hint' : 'ux.events.configHint') }}</p>
      <el-tabs v-model="cfgTab">
        <el-tab-pane v-if="!operationsOnly" :label="$t('oee.lines')" name="lines">
          <el-button v-if="canConfigure" type="primary" size="small" data-test="oee-add-line" @click="editLine()">{{ $t('oee.add') }}</el-button>
          <el-table :data="lines" size="small" class="mt" data-test="oee-lines" :empty-text="metaError || undefined">
            <el-table-column prop="name" :label="$t('oee.name')" min-width="140" show-overflow-tooltip />
            <el-table-column :label="$t('oee.area')" width="100" show-overflow-tooltip><template #default="{ row }">{{ areaName(row.areaId) }}</template></el-table-column>
            <el-table-column prop="idealCycleSec" :label="$t('oee.idealCycle')" width="100" show-overflow-tooltip />
            <el-table-column :label="$t('oee.strictMode')" width="100" show-overflow-tooltip><template #default="{ row }">{{ yesNo(!!row.stateMapStrict) }}</template></el-table-column>
            <el-table-column :label="$t('oee.enabled')" width="80" show-overflow-tooltip><template #default="{ row }">{{ yesNo(row.enabled) }}</template></el-table-column>
            <el-table-column width="140"><template #default="{ row }">
              <el-button v-if="canEditArea(row.areaId)" link type="primary" @click="editLine(row)">{{ $t('oee.edit') }}</el-button>
              <el-button v-if="canEditArea(row.areaId)" link type="danger" @click="removeLine(row.id)">{{ $t('oee.remove') }}</el-button>
            </template></el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane v-if="!operationsOnly" :label="$t('oee.products')" name="products">
          <el-button v-if="canConfigure" type="primary" size="small" data-test="oee-add-product" @click="editProduct()">{{ $t('oee.add') }}</el-button>
          <el-table :data="products" size="small" class="mt" data-test="oee-products">
            <el-table-column prop="name" :label="$t('oee.name')" min-width="140" show-overflow-tooltip />
            <el-table-column prop="code" :label="$t('oee.code')" width="100" show-overflow-tooltip />
            <el-table-column prop="idealCycleSec" :label="$t('oee.idealCycle')" width="100" show-overflow-tooltip />
            <el-table-column width="140"><template #default="{ row }">
              <el-button v-if="canEditArea(row.areaId)" link type="primary" @click="editProduct(row)">{{ $t('oee.edit') }}</el-button>
              <el-button v-if="canEditArea(row.areaId)" link type="danger" @click="removeProduct(row.id)">{{ $t('oee.remove') }}</el-button>
            </template></el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane v-if="!operationsOnly" :label="$t('oee.shifts')" name="shifts">
          <ShiftTimeZoneBar />
          <el-button v-if="canConfigure" type="primary" size="small" data-test="oee-add-shift" @click="editShift()">{{ $t('oee.add') }}</el-button>
          <el-table :data="shifts" size="small" class="mt" data-test="oee-shifts">
            <el-table-column prop="name" :label="$t('oee.name')" min-width="120" show-overflow-tooltip />
            <el-table-column :label="$t('oee.area')" width="100" show-overflow-tooltip><template #default="{ row }">{{ areaName(row.areaId) }}</template></el-table-column>
            <el-table-column :label="$t('oee.time')" width="140" show-overflow-tooltip><template #default="{ row }">{{ fmtMin(row.startMinute) }}–{{ fmtMin(row.endMinute) }}</template></el-table-column>
            <el-table-column width="140"><template #default="{ row }">
              <el-button v-if="canEditArea(row.areaId)" link type="primary" @click="editShift(row)">{{ $t('oee.edit') }}</el-button>
              <el-button v-if="canEditArea(row.areaId)" link type="danger" @click="removeShift(row.id)">{{ $t('oee.remove') }}</el-button>
            </template></el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane v-if="!operationsOnly" :label="$t('oee.reasons')" name="reasons">
          <el-button v-if="canConfigure" type="primary" size="small" data-test="oee-add-reason" @click="editReason()">{{ $t('oee.add') }}</el-button>
          <el-table :data="reasons" size="small" class="mt" data-test="oee-reasons">
            <el-table-column prop="code" :label="$t('oee.code')" width="100" show-overflow-tooltip />
            <el-table-column prop="name" :label="$t('oee.name')" min-width="140" show-overflow-tooltip />
            <el-table-column :label="$t('oee.category')" width="120" show-overflow-tooltip><template #default="{ row }">{{ labelOf(categoryLabels, row.category) }}</template></el-table-column>
            <el-table-column :label="$t('oee.planned')" width="80" show-overflow-tooltip><template #default="{ row }">{{ yesNo(row.isPlanned) }}</template></el-table-column>
            <el-table-column width="140"><template #default="{ row }">
              <el-button v-if="canEditArea(row.areaId)" link type="primary" @click="editReason(row)">{{ $t('oee.edit') }}</el-button>
              <el-button v-if="canEditArea(row.areaId)" link type="danger" @click="removeReason(row.id)">{{ $t('oee.remove') }}</el-button>
            </template></el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane v-if="operationsOnly" :label="$t('oee.downtimes')" name="downtimes">
          <div class="toolbar event-filters">
            <el-select v-model="eventLineId" clearable :placeholder="$t('oee.allLines')" :aria-label="$t('oee.line')" data-test="production-event-line"><el-option v-for="line in lines" :key="line.id" :value="line.id" :label="line.name" /></el-select>
            <el-date-picker v-model="eventRange" type="datetimerange" :range-separator="$t('ux.events.rangeSeparator')" :start-placeholder="$t('oee.start')" :end-placeholder="$t('oee.end')" :aria-label="$t('common.timeRange')" data-test="production-event-range" />
            <div class="event-quick" role="group" :aria-label="$t('ux.events.eventStatus')">
              <el-button v-for="option in quickFilters" :key="option.value" size="small" :type="eventQuick === option.value ? 'primary' : 'default'" :data-test="`production-event-quick-${option.value}`" @click="eventQuick = option.value">{{ $t(option.label) }}</el-button>
            </div>
            <el-button type="primary" :loading="eventsLoading" data-test="production-event-query" @click="loadDowntimes">{{ $t('ux.events.query') }}</el-button>
          </div>
          <el-alert v-if="eventsError" :title="eventsError" type="error" :closable="false" show-icon data-test="production-events-error" />
          <el-alert v-if="eventsPending" :title="$t('ux.events.pending')" type="warning" :closable="false" show-icon />
          <el-alert v-if="downtimes.length >= 2000" :title="$t('ux.events.limit')" type="warning" :closable="false" show-icon />
          <div class="event-actions">
            <el-button v-if="controllableLines.length" type="primary" size="small" data-test="oee-add-downtime" @click="editDowntime()">{{ $t('ux.events.logOngoing') }}</el-button>
            <el-button v-if="controllableLines.length" size="small" data-test="oee-backfill-downtime" @click="editDowntime(undefined, true)">{{ $t('ux.events.backfill') }}</el-button>
            <el-button v-if="controllableLines.length" size="small" data-test="oee-add-correction" @click="editCorrection()">{{ $t('oee.correction') }}</el-button>
            <el-button v-if="controllableLines.length" size="small" data-test="oee-declare-reset" @click="openResetDlg">{{ $t('oee.declareCounterReset') }}</el-button>
            <el-button v-if="controllableLines.length" size="small" data-test="oee-correction-history" @click="openCorrHistory">{{ $t('ux.events.correctionHistory') }}</el-button>
          </div>
          <el-table v-loading="eventsLoading" :data="pagedDowntimes" size="small" class="mt" data-test="oee-downtimes" :empty-text="eventsError || undefined">
            <el-table-column prop="lineName" :label="$t('oee.line')" min-width="130" show-overflow-tooltip />
            <el-table-column :label="$t('ux.events.period')" min-width="180" show-overflow-tooltip><template #default="{ row }"><div>{{ formatTime(row.startTs) }}</div><div class="tiny muted">{{ row.endTs ? formatTime(row.endTs) : $t('ux.events.ongoing') }}</div></template></el-table-column>
            <el-table-column :label="$t('ux.events.duration')" width="150" show-overflow-tooltip><template #default="{ row }">{{ durationText(row) }}</template></el-table-column>
            <el-table-column :label="$t('oee.reason')" min-width="140" show-overflow-tooltip><template #default="{ row }">{{ reasons.find(reason => reason.id === row.reasonId)?.name || $t('ux.events.unassigned') }}</template></el-table-column>
            <el-table-column :label="$t('oee.state')" width="85" show-overflow-tooltip><template #default="{ row }">{{ labelOf(stateLabels, row.state) }}</template></el-table-column>
            <el-table-column :label="$t('oee.source')" width="75" show-overflow-tooltip><template #default="{ row }">{{ labelOf(sourceLabels, row.source) }}</template></el-table-column>
            <el-table-column :label="$t('ux.events.eventStatus')" min-width="170" show-overflow-tooltip><template #default="{ row }">
              <span>{{ eventStatusText(row) }}</span>
              <el-tag v-if="isCarriedOver(row)" size="small" type="warning" class="event-flag">{{ $t('ux.events.carriedOver') }}</el-tag>
            </template></el-table-column>
            <el-table-column width="260"><template #default="{ row }"><div class="event-actions">
              <el-button v-if="canControlLine(row.lineId)" link type="primary" :disabled="eventsLocked" data-test="oee-dt-edit" @click="editDowntime(row)">{{ $t('oee.edit') }}</el-button>
              <el-button v-if="canControlLine(row.lineId) && !row.confirmed" link type="primary" :disabled="eventsLocked" :loading="confirming.includes(row.id)" data-test="oee-dt-confirm" @click="confirmDt(row.id)">{{ $t('ux.events.confirmReason') }}</el-button>
              <el-button v-if="canControlLine(row.lineId) && row.endTs == null" link type="primary" :disabled="eventsLocked" data-test="oee-dt-recover" @click="openRecover(row)">{{ $t('ux.events.recordRecovery') }}</el-button>
              <el-button v-if="canControlLine(row.lineId)" link type="danger" :disabled="eventsLocked" @click="removeDt(row.id)">{{ $t('oee.remove') }}</el-button>
            </div>
            </template></el-table-column>
          </el-table>
          <el-pagination v-if="downtimes.length" v-model:current-page="eventsPage" :page-size="50" :total="downtimes.length" layout="total, prev, pager, next" class="mt" />
        </el-tab-pane>
      </el-tabs>
    </div>

    <el-dialog v-model="lineDlg" :title="$t('oee.line')" width="520px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="lineGuard.beforeClose" @keydown="lineGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <el-form ref="lineFormRef" :model="lineForm" :rules="lineRules" label-width="120px" status-icon :disabled="saving">
        <el-form-item :label="$t('oee.name')" prop="name" :error="fieldErrors.name"><el-input v-model="lineForm.name" maxlength="100" data-test="oee-line-name" /></el-form-item>
        <el-form-item :label="$t('oee.area')" prop="areaId"><el-select v-model="lineForm.areaId" class="dialog-select" data-test="oee-line-area"><el-option v-for="a in configurableAreas" :key="a.id" :value="a.id" :label="a.name" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.idealCycle')" prop="idealCycleSec" :error="fieldErrors.idealCycleSec"><el-input-number v-model="lineForm.idealCycleSec" :min="0.001" :step="1" /></el-form-item>
        <el-form-item :label="$t('oee.product')"><el-select v-model="lineForm.productId" clearable class="dialog-select"><el-option v-for="p in products" :key="p.id" :value="p.id" :label="p.name" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.stateMap')"><el-input v-model="lineForm.stateMapJson" type="textarea" :rows="2" maxlength="500" data-test="oee-line-state-map" /></el-form-item>
        <el-form-item :label="$t('oee.strictMode')"><el-switch v-model="lineForm.stateMapStrict" data-test="oee-line-strict" /></el-form-item>
        <el-form-item :label="$t('oee.stateFreshness')"><el-input-number v-model="lineForm.stateFreshnessSec" :min="0" :max="86400" data-test="oee-line-state-fresh" /></el-form-item>
        <el-form-item :label="$t('oee.countFreshness')"><el-input-number v-model="lineForm.countFreshnessSec" :min="0" :max="86400" data-test="oee-line-count-fresh" /></el-form-item>
        <el-form-item :label="$t('oee.counterModulus')"><el-input-number v-model="lineForm.counterModulus" :min="0" :step="1" data-test="oee-line-counter-modulus" /></el-form-item>
        <el-form-item :label="$t('oee.enabled')"><el-switch v-model="lineForm.enabled" /></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="lineGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-line-save" @click="saveLine">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="productDlg" :title="$t('oee.product')" width="520px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="productGuard.beforeClose" @keydown="productGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <el-form ref="productFormRef" :model="productForm" :rules="productRules" label-width="120px" status-icon :disabled="saving">
        <el-form-item :label="$t('oee.name')" prop="name" :error="fieldErrors.name"><el-input v-model="productForm.name" maxlength="100" data-test="oee-product-name" /></el-form-item>
        <el-form-item :label="$t('oee.code')" prop="code" :error="fieldErrors.code"><el-input v-model="productForm.code" maxlength="60" /></el-form-item>
        <el-form-item :label="$t('oee.area')">
          <el-select v-model="productForm.areaId" :clearable="isGlobalConfigure" :placeholder="$t('oee.global')" class="dialog-select" data-test="oee-product-area">
            <el-option v-for="a in configurableAreas" :key="a.id" :value="a.id" :label="a.name" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('oee.idealCycle')" prop="idealCycleSec" :error="fieldErrors.idealCycleSec"><el-input-number v-model="productForm.idealCycleSec" :min="0.001" /></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="productGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-product-save" @click="saveProduct">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="shiftDlg" :title="$t('oee.shift')" width="480px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="shiftGuard.beforeClose" @keydown="shiftGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <el-form ref="shiftFormRef" :model="shiftForm" :rules="shiftRules" label-width="120px" status-icon :disabled="saving">
        <el-form-item :label="$t('oee.name')" prop="name" :error="fieldErrors.name"><el-input v-model="shiftForm.name" maxlength="100" data-test="oee-shift-name" /></el-form-item>
        <el-form-item :label="$t('oee.area')" prop="areaId"><el-select v-model="shiftForm.areaId" class="dialog-select" data-test="oee-shift-area"><el-option v-for="a in configurableAreas" :key="a.id" :value="a.id" :label="a.name" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.startMin')" prop="startMinute"><el-input-number v-model="shiftForm.startMinute" :min="0" :max="1439" /></el-form-item>
        <el-form-item :label="$t('oee.endMin')" prop="endMinute"><el-input-number v-model="shiftForm.endMinute" :min="0" :max="1439" /></el-form-item>
        <el-form-item :label="$t('oee.enabled')"><el-switch v-model="shiftForm.enabled" /></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="shiftGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-shift-save" @click="saveShift">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="reasonDlg" :title="$t('oee.reason')" width="480px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="reasonGuard.beforeClose" @keydown="reasonGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <el-form ref="reasonFormRef" :model="reasonForm" :rules="reasonRules" label-width="120px" status-icon :disabled="saving">
        <el-form-item :label="$t('oee.code')" prop="code" :error="fieldErrors.code"><el-input v-model="reasonForm.code" maxlength="30" data-test="oee-reason-code" /></el-form-item>
        <el-form-item :label="$t('oee.name')" prop="name" :error="fieldErrors.name"><el-input v-model="reasonForm.name" maxlength="100" data-test="oee-reason-name" /></el-form-item>
        <el-form-item :label="$t('oee.category')"><el-select v-model="reasonForm.category" class="dialog-select" data-test="oee-reason-category"><el-option v-for="(label, key) in categoryLabels" :key="key" :value="key" :label="label" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.area')">
          <el-select v-model="reasonForm.areaId" :clearable="isGlobalConfigure" :placeholder="$t('oee.global')" class="dialog-select" data-test="oee-reason-area">
            <el-option v-for="a in configurableAreas" :key="a.id" :value="a.id" :label="a.name" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('oee.planned')"><el-switch v-model="reasonForm.isPlanned" /></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="reasonGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-reason-save" @click="saveReason">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="dtDlg" :title="$t('oee.downtime')" width="520px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="dtGuard.beforeClose" @keydown="dtGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <el-alert v-if="dtEditId === null" :title="dtBackfill ? $t('ux.events.backfillHint') : $t('ux.events.logOngoingHint')" type="info" :closable="false" show-icon class="dialog-alert" />
      <el-form ref="dtFormRef" :model="dtForm" :rules="dtRules" label-width="120px" status-icon :disabled="saving">
        <el-form-item :label="$t('oee.line')" prop="lineId"><el-select v-model="dtForm.lineId" :disabled="dtEditId !== null" class="dialog-select" data-test="oee-dt-line"><el-option v-for="l in controllableLines" :key="l.id" :value="l.id" :label="l.name" /></el-select></el-form-item>
        <el-form-item :label="dtOngoing ? $t('ux.events.logStartLabel') : $t('oee.start')" prop="start"><el-date-picker v-model="dtForm.start" type="datetime" class="dialog-select" /></el-form-item>
        <el-form-item :label="$t('oee.end')" prop="end" :error="fieldErrors.end"><el-date-picker v-if="!dtOngoing" v-model="dtForm.end" type="datetime" class="dialog-select" /><el-checkbox v-model="dtOngoing">{{ $t('ux.events.ongoing') }}</el-checkbox></el-form-item>
        <el-form-item :label="$t('oee.state')"><el-select v-model="dtForm.state" class="dialog-select" data-test="oee-dt-state"><el-option v-for="key in downtimeStates" :key="key" :value="key" :label="stateLabels[key]" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.reason')"><el-select v-model="dtForm.reasonId" clearable class="dialog-select" data-test="oee-dt-reason"><el-option v-for="r in reasons" :key="r.id" :value="r.id" :label="`${r.code} ${r.name}`" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.note')"><el-input v-model="dtForm.note" maxlength="500" /></el-form-item>
        <el-form-item :label="$t('oee.confirmed')"><el-checkbox v-model="dtForm.confirmed">{{ $t('ux.events.confirmed') }}</el-checkbox></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="dtGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-dt-save" @click="saveDt">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="recoverDlg" :title="$t('ux.events.recoverTitle')" width="480px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="recoverGuard.beforeClose" @keydown="recoverGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <p class="tiny muted">{{ $t('ux.events.recoverHint') }}</p>
      <el-form label-width="120px" :disabled="saving">
        <el-form-item :label="$t('oee.line')">{{ recoverRow?.lineName ?? '' }}</el-form-item>
        <el-form-item :label="$t('oee.start')">{{ recoverRow ? formatTime(recoverRow.startTs) : '' }}</el-form-item>
        <el-form-item :label="$t('ux.events.recovered')"><el-date-picker v-model="recoverAt" type="datetime" class="dialog-select" data-test="oee-dt-recover-at" /></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="recoverGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-dt-recover-save" @click="saveRecover">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="corrDlg" :title="$t('oee.correction')" width="520px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="corrGuard.beforeClose" @keydown="corrGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <el-form ref="corrFormRef" :model="corrForm" :rules="corrRules" label-width="120px" status-icon :disabled="saving">
        <el-form-item :label="$t('oee.line')" prop="lineId"><el-select v-model="corrForm.lineId" class="dialog-select" data-test="oee-corr-line"><el-option v-for="l in controllableLines" :key="l.id" :value="l.id" :label="l.name" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.start')" prop="start"><el-date-picker v-model="corrForm.start" type="datetime" class="dialog-select" /></el-form-item>
        <el-form-item :label="$t('oee.end')" prop="end" :error="fieldErrors.end"><el-date-picker v-model="corrForm.end" type="datetime" class="dialog-select" /></el-form-item>
        <el-form-item :label="$t('oee.good')"><el-input-number v-model="corrForm.goodDelta" data-test="oee-corr-good" /></el-form-item>
        <el-form-item :label="$t('oee.reject')"><el-input-number v-model="corrForm.rejectDelta" /></el-form-item>
        <el-form-item :label="$t('oee.scrap')"><el-input-number v-model="corrForm.scrapDelta" /></el-form-item>
        <el-form-item :label="$t('oee.reason')" prop="reason" :error="fieldErrors.reason"><el-input v-model="corrForm.reason" maxlength="200" data-test="oee-corr-reason" /></el-form-item>
        <el-form-item :label="$t('businessSemantics.reasonCode')">
          <el-select v-model="corrForm.reasonCode" class="dialog-select" data-test="oee-corr-reason-code">
            <el-option v-for="code in correctionReasonCodes" :key="code" :value="code" :label="correctionReasonCodeLabel(code)" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('businessSemantics.requireApproval')">
          <el-switch v-model="corrForm.requireApproval" data-test="oee-corr-require-approval" />
          <span class="tiny muted form-hint">{{ $t('businessSemantics.approvalHint') }}</span>
        </el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="corrGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-corr-save" @click="saveCorr">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="corrHistDlg" :title="$t('ux.events.correctionHistory')" width="1080px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving">
      <el-alert v-if="corrHistError" :title="corrHistError" type="error" :closable="false" show-icon class="dialog-alert" />
      <div class="toolbar">
        <el-select v-model="corrHistStatus" clearable :placeholder="$t('businessSemantics.approvalStatus')" :aria-label="$t('businessSemantics.approvalStatus')" style="width: 160px" data-test="oee-corr-status-filter" @change="loadCorrHistory">
          <el-option v-for="status in correctionStatuses" :key="status" :value="status" :label="correctionStatusLabel(status)" />
        </el-select>
      </div>
      <el-table v-loading="corrHistLoading" :data="corrHistRows" size="small" data-test="oee-correction-history" :empty-text="corrHistError || $t('ux.events.correctionHistoryEmpty')">
        <el-table-column prop="lineName" :label="$t('oee.line')" min-width="110" show-overflow-tooltip />
        <el-table-column :label="$t('ux.events.correctionRecordedAt')" width="150" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.createdTs) }}</template></el-table-column>
        <el-table-column :label="$t('ux.events.correctionImpact')" min-width="190" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.periodFrom) }} – {{ formatTime(row.periodTo) }}</template></el-table-column>
        <el-table-column :label="$t('ux.events.correctionAmount')" min-width="160" show-overflow-tooltip><template #default="{ row }">{{ correctionAmountText(row) }}</template></el-table-column>
        <el-table-column :label="$t('ux.events.correctionShift')" min-width="100" show-overflow-tooltip><template #default="{ row }">{{ shiftNameFor(row.lineId, row.periodFrom) }}</template></el-table-column>
        <el-table-column prop="reason" :label="$t('oee.reason')" min-width="140" show-overflow-tooltip />
        <el-table-column :label="$t('businessSemantics.reasonCode')" width="130" show-overflow-tooltip><template #default="{ row }">{{ correctionReasonCodeLabel(row.reasonCode || 'Other') }}</template></el-table-column>
        <el-table-column prop="createdBy" :label="$t('ux.events.correctionOperator')" min-width="100" show-overflow-tooltip />
        <el-table-column :label="$t('businessSemantics.approvalStatus')" width="110" show-overflow-tooltip>
          <template #default="{ row }"><el-tag size="small" :type="correctionStatusType(row.status)">{{ correctionStatusLabel(row.status || 'Approved') }}</el-tag></template>
        </el-table-column>
        <el-table-column :label="$t('businessSemantics.approvedBy')" min-width="130" show-overflow-tooltip>
          <template #default="{ row }">
            <span>{{ row.approvedBy || '—' }}</span>
            <span v-if="row.approvalNote" class="tiny muted"> · {{ row.approvalNote }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('common.actions')" width="130" fixed="right">
          <template #default="{ row }">
            <template v-if="row.status === 'Pending' && canApproveCorrection(row)">
              <el-button link type="primary" size="small" data-test="oee-corr-approve" @click="decideCorrection(row, true)">{{ $t('businessSemantics.approve') }}</el-button>
              <el-button link type="danger" size="small" data-test="oee-corr-reject" @click="decideCorrection(row, false)">{{ $t('businessSemantics.reject') }}</el-button>
            </template>
            <span v-else class="muted">—</span>
          </template>
        </el-table-column>
      </el-table>
      <template #footer><el-button :disabled="saving" @click="corrHistDlg = false">{{ $t('common.cancel') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="resetDlg" :title="$t('oee.declareCounterReset')" width="480px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="resetGuard.beforeClose" @keydown="resetGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <p class="tiny muted">{{ $t('oee.declareCounterResetHint') }}</p>
      <el-form label-width="120px" :disabled="saving">
        <el-form-item :label="$t('oee.line')"><el-select v-model="resetForm.lineId" class="dialog-select" data-test="oee-reset-line"><el-option v-for="l in controllableLines" :key="l.id" :value="l.id" :label="l.name" /></el-select></el-form-item>
        <el-form-item :label="$t('oee.note')"><el-input v-model="resetForm.note" maxlength="200" data-test="oee-reset-note" /></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="resetGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-reset-save" @click="saveReset">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
    <el-dialog v-model="thDlg" :title="$t('oee.thresholds')" width="480px" :close-on-click-modal="!saving" :close-on-press-escape="!saving" :show-close="!saving" :before-close="thGuard.beforeClose" @keydown="thGuard.onKey">
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="dialog-alert" data-test="oee-form-error" />
      <el-form label-width="160px" v-if="thForm" :disabled="saving">
        <el-form-item :label="$t('oee.targetOee')"><el-input-number v-model="thForm.targetOee" :min="0" :max="1" :step="0.01" /></el-form-item>
        <el-form-item :label="$t('oee.targetA')"><el-input-number v-model="thForm.targetAvailability" :min="0" :max="1" :step="0.01" /></el-form-item>
        <el-form-item :label="$t('oee.targetP')"><el-input-number v-model="thForm.targetPerformance" :min="0" :max="1" :step="0.01" /></el-form-item>
        <el-form-item :label="$t('oee.targetQ')"><el-input-number v-model="thForm.targetQuality" :min="0" :max="1" :step="0.01" /></el-form-item>
        <el-form-item :label="$t('oee.clampP')"><el-switch v-model="thForm.clampPerformance" /></el-form-item>
        <el-form-item :label="$t('oee.microStopMaxSec')"><el-input-number v-model="thForm.microStopMaxSec" :min="1" :max="3600" :step="10" data-test="oee-th-microstop" /></el-form-item>
      </el-form>
      <template #footer><el-button :disabled="saving" @click="thGuard.close">{{ $t('oee.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="oee-th-save" @click="saveTh">{{ $t('oee.save') }}</el-button></template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox, type FormInstance, type FormRules } from 'element-plus'
import { oeeApi, type DowntimeReason, type OeeThresholds, type ProductionLine, type ProductionProduct, type ProductionShift, type DowntimeEvent, type LineState, type CountCorrectionRow } from '../api/oee'
import { areaApi } from '../api'
import { useAuthStore } from '../stores/auth'
import { formatTime } from '../utils'
import { can, canGlobal } from '../access/policies'
import { errorMessage } from '../api/http'
import { useEntityEditor } from '../composables/useEntityEditor'
import { useEditDialog } from '../composables/useEditDialog'
import { t } from '../i18n'
import { useNowTicker } from '../composables/useNowTicker'
import { createQuerySync, replaceQuery } from '../composables/routeQuery'

const props = withDefaults(defineProps<{ operationsOnly?: boolean }>(), { operationsOnly: false })
const route = useRoute(), router = useRouter()
const querySync = createQuerySync(() => route.query, ['from', 'to', 'lineId', 'quick', 'page'])
const { now } = useNowTicker()
const auth = useAuthStore()
const categoryLabels: Record<string, string> = { Availability: t('oee.availability'), Performance: t('oee.performance'), Quality: t('oee.quality') }
const stateLabels: Record<string, string> = { Unknown: t('oee.stateUnknown'), Running: t('oee.stateRunning'), Stopped: t('oee.stateStopped'), Fault: t('oee.stateFault'), Setup: t('oee.stateSetup') }
const sourceLabels: Record<string, string> = { manual: t('oee.sourceManual'), tag: t('oee.sourceTag'), alarm: t('oee.sourceAlarm') }
const downtimeStates = ['Stopped', 'Fault', 'Setup']
function labelOf(map: Record<string, string>, value: string): string { return map[value] ?? value }
function yesNo(value: boolean): string { return value ? t('oee.yes') : t('oee.no') }
const canConfigure = computed(() => can(auth.user, 'Configure'))
const isGlobalConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const canEditArea = (areaId?: number | null): boolean =>
  areaId == null ? isGlobalConfigure.value : can(auth.user, 'Configure', areaId)

const cfgTab = ref(props.operationsOnly ? 'downtimes' : 'lines')
const loading = ref(true)
const actionError = ref('')
const metaError = ref('')
let disposed = false
const { saving, fieldErrors, formError, resetErrors, saveWith, remove: confirmRemove } = useEntityEditor(actionError, {
  validationFailed: t('oee.validationFailed'),
  saveFailed: t('oee.saveFailed'),
  saved: t('oee.saved'),
  conflictHint: message => t('oee.conflictHint', [message]),
  removeConfirm: t('oee.removeConfirm'),
  removeTitle: t('oee.remove'),
  removeText: t('oee.remove'),
  cancelText: t('oee.cancel'),
  removeFailed: t('oee.removeFailed')
})
const lineFormRef = ref<FormInstance>(), productFormRef = ref<FormInstance>(), shiftFormRef = ref<FormInstance>()
const reasonFormRef = ref<FormInstance>(), dtFormRef = ref<FormInstance>(), corrFormRef = ref<FormInstance>()

const areas = ref<{ id: number; name: string }[]>([]), lines = ref<ProductionLine[]>([]), products = ref<ProductionProduct[]>([])
const shifts = ref<ProductionShift[]>([]), reasons = ref<DowntimeReason[]>([]), downtimes = ref<DowntimeEvent[]>([])
const confirming = ref<number[]>([])
const configurableAreas = computed(() => areas.value.filter(a => can(auth.user, 'Configure', a.id)))
const controllableLines = computed(() => lines.value.filter(l => can(auth.user, 'Control', l.areaId)))
function canControlLine(lineId: number): boolean { return controllableLines.value.some(l => l.id === lineId) }
const areaName = (id: number) => areas.value.find(a => a.id === id)?.name ?? String(id)
const fmtMin = (m: number) => `${String(Math.floor(m / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`

// 待办筛选：进行中 / 未归因由后端按当前权限与时段计算，前端不臆造总数。
const quickValues = ['all', 'ongoing', 'unassigned', 'pending', 'confirmed'] as const
type QuickFilter = typeof quickValues[number]
const quickFilters: { value: QuickFilter; label: string }[] = [
  { value: 'all', label: 'ux.events.allEvents' },
  { value: 'ongoing', label: 'ux.events.quickFilterOngoing' },
  { value: 'unassigned', label: 'ux.events.quickFilterUnassigned' },
  { value: 'pending', label: 'ux.events.pendingConfirmation' },
  { value: 'confirmed', label: 'ux.events.confirmed' }
]
const eventLineId = ref<number>(), eventRange = ref<[Date, Date] | null>([new Date(Date.now() - 7 * 86400000), new Date()])
const eventQuick = ref<QuickFilter>('all')
const eventsLoading = ref(false), eventsError = ref(''), eventsPage = ref(1), displayedEventsKey = ref('')
// 查询失败时保留上次成功的行；在重新查询成功前暂停确认/编辑/删除，避免对着陈旧数据操作。
const eventsStale = ref(false), eventsLastSuccessTs = ref<number | null>(null)
let eventsQueryVersion = 0
const eventParams = computed(() => {
  const params: { from: number; to: number; lineId?: number; confirmed?: boolean; ongoing?: boolean; unassigned?: boolean } = {
    from: eventRange.value?.[0].getTime() ?? NaN, to: eventRange.value?.[1].getTime() ?? NaN, lineId: eventLineId.value
  }
  if (eventQuick.value === 'ongoing') params.ongoing = true
  else if (eventQuick.value === 'unassigned') params.unassigned = true
  else if (eventQuick.value === 'pending') params.confirmed = false
  else if (eventQuick.value === 'confirmed') params.confirmed = true
  return params
})
const eventsPending = computed(() => !!displayedEventsKey.value && displayedEventsKey.value !== JSON.stringify(eventParams.value))
const eventsLocked = computed(() => eventsPending.value || eventsLoading.value || eventsStale.value)
const pagedDowntimes = computed(() => downtimes.value.slice((eventsPage.value - 1) * 50, eventsPage.value * 50))
function defaultEventLineId(): number | undefined {
  return eventLineId.value === undefined ? controllableLines.value[0]?.id : controllableLines.value.find(line => line.id === eventLineId.value)?.id
}

// 按产线所在区域的班次窗口（支持跨零点）判断事件落在哪个班；找不到时返回 null，调用方回退为只显示总时长。
function shiftWindowFor(lineId: number, at: number): { start: number; end: number; name: string } | null {
  const line = lines.value.find(item => item.id === lineId)
  if (!line) return null
  const midnight = new Date(at); midnight.setHours(0, 0, 0, 0)
  for (const offset of [-1, 0]) {
    const day = new Date(midnight.getTime() + offset * 86400000)
    const dow = day.getDay()
    for (const shift of shifts.value) {
      if (!shift.enabled || shift.areaId !== line.areaId || (shift.days & (1 << dow)) === 0) continue
      const start = day.getTime() + shift.startMinute * 60000
      const minutes = shift.endMinute > shift.startMinute ? shift.endMinute - shift.startMinute : shift.endMinute - shift.startMinute + 1440
      const end = start + minutes * 60000
      if (at >= start && at < end) return { start, end, name: shift.name }
    }
  }
  return null
}
function shiftNameFor(lineId: number, at: number): string { return shiftWindowFor(lineId, at)?.name ?? '—' }
function minutesBetween(from: number, to: number): number { return Math.max(0, (to - from) / 60000) }
function durationText(row: DowntimeEvent): string {
  const end = row.endTs ?? now.value
  const total = minutesBetween(row.startTs, end)
  const window = shiftWindowFor(row.lineId, end)
  if (!window) return total.toFixed(1)
  const inShift = minutesBetween(Math.max(row.startTs, window.start), Math.min(end, window.end))
  return t('ux.events.durationSplit', [inShift.toFixed(1), total.toFixed(1)])
}
// 运行状态与原因状态分开显示：设备恢复了不代表原因已经确认。
function eventStatusText(row: DowntimeEvent): string {
  const runtime = row.endTs == null ? t('ux.events.running') : t('ux.events.recovered')
  const reason = row.confirmed && row.reasonId ? t('ux.events.reasonConfirmed') : t('ux.events.reasonPending')
  return `${runtime} · ${reason}`
}
// 上班遗留：事件跨进了当前班次，但开始时间在当前班次窗口之前。
function isCarriedOver(row: DowntimeEvent): boolean {
  const window = shiftWindowFor(row.lineId, now.value)
  return !!window && row.startTs < window.start && (row.endTs == null || row.endTs > window.start)
}
function signed(value: number): string { return value > 0 ? `+${value}` : String(value) }
function correctionAmountText(row: CountCorrectionRow): string {
  return `${t('oee.good')} ${signed(row.goodDelta)} / ${t('oee.reject')} ${signed(row.rejectDelta)} / ${t('oee.scrap')} ${signed(row.scrapDelta)}`
}
const correctionReasonCodes = ['ManualCount', 'SensorFault', 'CounterReset', 'Rework', 'ScrapReclassification', 'Other']
const correctionStatuses = ['Pending', 'Approved', 'Rejected']
function correctionReasonCodeLabel(code: string): string {
  const key = `businessSemantics.reasonCodes.${code}`
  const text = t(key)
  return text === key ? code : text
}
function correctionStatusLabel(status: string): string {
  const key = `businessSemantics.statuses.${status}`
  const text = t(key)
  return text === key ? status : text
}
function correctionStatusType(status?: string): 'warning' | 'success' | 'danger' {
  return status === 'Approved' ? 'success' : status === 'Rejected' ? 'danger' : 'warning'
}
function canApproveCorrection(row: CountCorrectionRow): boolean {
  const line = lines.value.find(item => item.id === row.lineId)
  return !!line && can(auth.user, 'Configure', line.areaId) && auth.user?.userName !== row.createdBy
}

function applyEventRoute(): boolean {
  const { from, to, lineId, quick, confirmed } = route.query
  if (from !== undefined || to !== undefined) {
    if (typeof from !== 'string' || typeof to !== 'string' || !Number.isFinite(Number(from)) || !Number.isFinite(Number(to)) || Number(from) >= Number(to)) {
      eventsError.value = t('ux.events.invalidRange'); return false
    }
    eventRange.value = [new Date(Number(from)), new Date(Number(to))]
  }
  if (lineId !== undefined) {
    if (typeof lineId !== 'string' || !lines.value.some(line => line.id === Number(lineId))) {
      eventsError.value = t('oee.lineRequired'); return false
    }
    eventLineId.value = Number(lineId)
  } else eventLineId.value = undefined
  const raw = typeof quick === 'string' ? quick : typeof confirmed === 'string' ? confirmed : ''
  eventQuick.value = (quickValues as readonly string[]).includes(raw) ? raw as QuickFilter : 'all'
  return true
}

async function refreshMeta() {
  try {
    const [a, l, p, s, r] = await Promise.all([areaApi.list(), oeeApi.lines(), oeeApi.products(), oeeApi.shifts(), oeeApi.reasons()])
    if (disposed) return
    areas.value = a; lines.value = l; products.value = p; shifts.value = s; reasons.value = r
    metaError.value = ''
  } catch (error) {
    if (!disposed) metaError.value = errorMessage(error, t('oee.loadFailed'))
  }
}

async function loadDowntimes() {
  const params = eventParams.value, version = ++eventsQueryVersion
  if (!Number.isFinite(params.from) || !Number.isFinite(params.to) || params.from >= params.to || params.to - params.from > 366 * 86400000) {
    eventsLoading.value = false; eventsError.value = t('ux.events.invalidRange'); return
  }
  eventsLoading.value = true
  eventsError.value = ''
  try {
    const result = await oeeApi.downtimes(params)
    if (!disposed && version === eventsQueryVersion) {
      downtimes.value = result; eventsPage.value = 1; displayedEventsKey.value = JSON.stringify(params)
      eventsStale.value = false; eventsLastSuccessTs.value = Date.now()
      if (props.operationsOnly) {
        const patch = { from: params.from, to: params.to, lineId: params.lineId, quick: eventQuick.value, page: eventsPage.value }
        querySync.note(route.query, patch)
        replaceQuery(router, route.query, patch)
      }
    }
  } catch (error) {
    if (!disposed && version === eventsQueryVersion) {
      const lastSuccess = eventsLastSuccessTs.value
      // 已有行可看时，明确标为"刷新失败"并暂停写操作；首次加载失败没有旧数据，按普通加载失败处理。
      if (lastSuccess == null || !downtimes.value.length) eventsError.value = errorMessage(error, t('oee.loadFailed'))
      else { eventsError.value = t('ux.events.refreshFailed', [formatTime(lastSuccess)]); eventsStale.value = true }
    }
  } finally { if (!disposed && version === eventsQueryVersion) eventsLoading.value = false }
}

// ---- 表单校验与服务端约束保持一致，避免提交后才被拒 ----
type RuleCallback = (error?: string | Error) => void
const textRule = (message: string) => [{ required: true, whitespace: true, message, trigger: 'blur' as const }]
const cycleRule = (read: () => { idealCycleSec?: number; ratedUnitsPerHour?: number | null }) => [{
  trigger: 'change',
  validator: (_rule: unknown, _value: unknown, callback: RuleCallback) => {
    const form = read()
    if ((form.idealCycleSec ?? 0) > 0 || (form.ratedUnitsPerHour ?? 0) > 0) callback()
    else callback(new Error(t('oee.cycleRequired')))
  }
}]
const rangeRule = (read: () => { start?: Date | null; end?: Date | null }) => [{
  trigger: 'change',
  validator: (_rule: unknown, _value: unknown, callback: RuleCallback) => {
    const form = read()
    if (!form.start || !form.end) callback(new Error(t('oee.timeRequired')))
    else if (form.end.getTime() <= form.start.getTime()) callback(new Error(t('oee.endAfterStart')))
    else callback()
  }
}]

const lineRules = computed<FormRules>(() => ({
  name: textRule(t('oee.nameRequired')),
  areaId: [{ required: true, message: t('oee.areaRequired'), trigger: 'change' }],
  idealCycleSec: cycleRule(() => lineForm.value)
}))
const productRules = computed<FormRules>(() => ({
  name: textRule(t('oee.nameRequired')),
  idealCycleSec: cycleRule(() => productForm.value)
}))
const shiftRules = computed<FormRules>(() => ({
  name: textRule(t('oee.nameRequired')),
  areaId: [{ required: true, message: t('oee.areaRequired'), trigger: 'change' }]
}))
const reasonRules = computed<FormRules>(() => ({
  code: textRule(t('oee.codeRequired')),
  name: textRule(t('oee.nameRequired'))
}))
const dtRules = computed<FormRules>(() => ({
  lineId: [{ required: true, message: t('oee.lineRequired'), trigger: 'change' }],
  start: [{ trigger: 'change', validator: (_rule, _value, callback) => validateDowntimeRange(callback) }],
  end: [{ trigger: 'change', validator: (_rule, _value, callback) => validateDowntimeRange(callback) }]
}))
const corrRules = computed<FormRules>(() => ({
  lineId: [{ required: true, message: t('oee.lineRequired'), trigger: 'change' }],
  start: rangeRule(() => corrForm.value),
  end: rangeRule(() => corrForm.value),
  reason: textRule(t('oee.reasonRequired'))
}))

type LineForm = Omit<ProductionLine, 'id' | 'areaId' | 'revision' | 'updatedTs' | 'updatedBy'> & { areaId?: number; revision?: number }
const lineDlg = ref(false), lineForm = ref<LineForm>({
  name: '', areaId: configurableAreas.value[0]?.id, idealCycleSec: 60, enabled: true, stateMapJson: '{}',
  stateMapStrict: false, stateFreshnessSec: 60, countFreshnessSec: 120, counterModulus: 0
}), lineIdEdit = ref<number | null>(null)
function editLine(row?: ProductionLine) {
  if (disposed || saving.value || thOpening.value) return
  lineIdEdit.value = row?.id ?? null
  resetErrors()
  lineForm.value = row
    ? { ...row, stateMapStrict: row.stateMapStrict ?? false, stateFreshnessSec: row.stateFreshnessSec ?? 60, countFreshnessSec: row.countFreshnessSec ?? 120, counterModulus: row.counterModulus ?? 0 }
    : { name: '', areaId: configurableAreas.value[0]?.id, idealCycleSec: 60, enabled: true, stateMapJson: '{}', stateMapStrict: false, stateFreshnessSec: 60, countFreshnessSec: 120, counterModulus: 0 }
  lineDlg.value = true
}
async function saveLine(): Promise<void> {
  if (disposed || !lineDlg.value) return
  if (await saveWith(lineFormRef.value, () => oeeApi.saveLine(lineIdEdit.value, { ...lineForm.value } as Omit<ProductionLine, 'id' | 'updatedTs' | 'updatedBy'>), refreshMeta)) lineDlg.value = false
}

async function removeLine(id: number) { await confirmRemove(() => oeeApi.removeLine(id), refreshMeta) }

type ProductForm = Omit<ProductionProduct, 'id' | 'revision'> & { revision?: number }
const productDlg = ref(false), productForm = ref<ProductForm>({ name: '', code: '', areaId: defaultAreaId(), idealCycleSec: 60 }), productIdEdit = ref<number | null>(null)
function defaultAreaId(): number | null {
  if (canGlobal(auth.user, 'Configure')) return null
  return configurableAreas.value[0]?.id ?? null
}
function editProduct(row?: ProductionProduct) {
  if (disposed || saving.value || thOpening.value) return
  productIdEdit.value = row?.id ?? null
  resetErrors()
  productForm.value = row ? { ...row } : { name: '', code: '', areaId: defaultAreaId(), idealCycleSec: 60 }
  productDlg.value = true
}
async function saveProduct(): Promise<void> {
  if (disposed || !productDlg.value) return
  if (await saveWith(productFormRef.value, () => oeeApi.saveProduct(productIdEdit.value, { ...productForm.value }), refreshMeta)) productDlg.value = false
}
async function removeProduct(id: number) { await confirmRemove(() => oeeApi.removeProduct(id), refreshMeta) }

type ShiftForm = Omit<ProductionShift, 'id' | 'areaId' | 'revision'> & { areaId?: number | null; revision?: number }
const shiftDlg = ref(false), shiftForm = ref<ShiftForm>({ name: '', areaId: configurableAreas.value[0]?.id ?? null, startMinute: 480, endMinute: 1200, days: 127, enabled: true }), shiftIdEdit = ref<number | null>(null)
function editShift(row?: ProductionShift) {
  if (disposed || saving.value || thOpening.value) return
  shiftIdEdit.value = row?.id ?? null
  resetErrors()
  shiftForm.value = row ? { ...row } : { name: '', areaId: configurableAreas.value[0]?.id, startMinute: 480, endMinute: 1200, days: 127, enabled: true }
  shiftDlg.value = true
}
async function saveShift(): Promise<void> {
  if (disposed || !shiftDlg.value) return
  if (await saveWith(shiftFormRef.value, () => oeeApi.saveShift(shiftIdEdit.value, { ...shiftForm.value }), refreshMeta)) shiftDlg.value = false
}
async function removeShift(id: number) { await confirmRemove(() => oeeApi.removeShift(id), refreshMeta) }

type ReasonForm = Omit<DowntimeReason, 'id' | 'revision'> & { revision?: number }
const reasonDlg = ref(false), reasonForm = ref<ReasonForm>({ code: '', name: '', category: 'Availability', isPlanned: false, enabled: true, areaId: defaultAreaId() }), reasonIdEdit = ref<number | null>(null)
function editReason(row?: DowntimeReason) {
  if (disposed || saving.value || thOpening.value) return
  reasonIdEdit.value = row?.id ?? null
  resetErrors()
  reasonForm.value = row ? { ...row } : { code: '', name: '', category: 'Availability', isPlanned: false, enabled: true, areaId: defaultAreaId() }
  reasonDlg.value = true
}
async function saveReason(): Promise<void> {
  if (disposed || !reasonDlg.value) return
  if (await saveWith(reasonFormRef.value, () => oeeApi.saveReason(reasonIdEdit.value, { ...reasonForm.value }), refreshMeta)) reasonDlg.value = false
}
async function removeReason(id: number) { await confirmRemove(() => oeeApi.removeReason(id), refreshMeta) }

interface DowntimeForm { lineId?: number; start: Date | null; end: Date | null; state: LineState; reasonId: number | null; note: string; confirmed: boolean }
const dtDlg = ref(false), dtForm = ref<DowntimeForm>({ start: null, end: null, state: 'Stopped', reasonId: null, note: '', confirmed: false })
const dtEditId = ref<number | null>(null), dtOngoing = ref(false), dtBackfill = ref(false)
function validateDowntimeRange(callback: RuleCallback) {
  const { start, end } = dtForm.value
  if (!start || !Number.isFinite(start.getTime()) || !dtOngoing.value && (!end || !Number.isFinite(end.getTime()))) callback(new Error(t('oee.timeRequired')))
  else if (!dtOngoing.value && end && end.getTime() <= start.getTime()) callback(new Error(t('oee.endAfterStart')))
  else callback()
}
// 登记当前停机（默认进行中、待确认）与补录历史停机（必须显式填写起止时间）是两个入口；都不默认认定为"故障"。
function editDowntime(row?: DowntimeEvent, backfill = false) {
  if (disposed || saving.value || thOpening.value || eventsStale.value) return
  resetErrors()
  dtEditId.value = row?.id ?? null
  dtBackfill.value = backfill
  if (row) {
    dtOngoing.value = row.endTs == null
    dtForm.value = { lineId: row.lineId, start: new Date(row.startTs), end: row.endTs == null ? null : new Date(row.endTs), state: row.state, reasonId: row.reasonId ?? null, note: row.note ?? '', confirmed: row.confirmed }
  } else if (backfill) {
    dtOngoing.value = false
    dtForm.value = { lineId: defaultEventLineId(), start: new Date(Date.now() - 3600000), end: new Date(), state: 'Stopped', reasonId: null, note: '', confirmed: false }
  } else {
    dtOngoing.value = true
    dtForm.value = { lineId: defaultEventLineId(), start: new Date(), end: null, state: 'Stopped', reasonId: null, note: '', confirmed: false }
  }
  dtDlg.value = true
}
async function saveDt(): Promise<void> {
  if (disposed || !dtDlg.value) return
  const form = dtForm.value
  if (!form.lineId || !form.start || !canControlLine(form.lineId)) { formError.value = t('oee.lineRequired'); return }
  if (form.confirmed && !(form.reasonId && form.reasonId > 0)) { formError.value = t('oee.reasonRequiredWhenConfirmed'); return }
  const body = { lineId: form.lineId, startTs: form.start.getTime(), endTs: dtOngoing.value ? null : form.end?.getTime(),
    state: form.state, reasonId: form.reasonId, note: form.note, confirmed: form.confirmed }
  const ok = await saveWith(dtFormRef.value, () => dtEditId.value === null ? oeeApi.createDowntime(body) : oeeApi.updateDowntime(dtEditId.value, body), loadDowntimes)
  if (ok) dtDlg.value = false
}
async function confirmDt(id: number) {
  const row = downtimes.value.find(event => event.id === id)
  if (disposed || !row || row.confirmed || !canControlLine(row.lineId) || confirming.value.includes(id) || eventsStale.value) return
  confirming.value.push(id)
  actionError.value = ''
  try {
    if (!row.reasonId) {
      actionError.value = t('oee.reasonRequiredWhenConfirmed')
      editDowntime(row)
      return
    }
    await oeeApi.confirmDowntime(id, row.reasonId)
    if (!disposed) await loadDowntimes()
  } catch (error) {
    if (!disposed) actionError.value = errorMessage(error, t('oee.saveFailed'))
  } finally { confirming.value = confirming.value.filter(value => value !== id) }
}
async function removeDt(id: number) { await confirmRemove(() => oeeApi.removeDowntime(id), loadDowntimes) }

// 记录恢复时间：独立于"确认原因"，只补结束时间，不改动原因与确认状态。
const recoverDlg = ref(false), recoverId = ref<number | null>(null), recoverAt = ref<Date | null>(null)
const recoverRow = computed(() => downtimes.value.find(event => event.id === recoverId.value) ?? null)
function openRecover(row: DowntimeEvent) {
  if (disposed || saving.value || thOpening.value || eventsStale.value || !canControlLine(row.lineId)) return
  resetErrors()
  recoverId.value = row.id
  recoverAt.value = new Date()
  recoverDlg.value = true
}
async function saveRecover(): Promise<void> {
  if (disposed || !recoverDlg.value || eventsStale.value) return
  const row = recoverRow.value
  if (!row) { formError.value = t('oee.saveFailed'); return }
  const at = recoverAt.value
  if (!at || !Number.isFinite(at.getTime()) || at.getTime() <= row.startTs) { formError.value = t('oee.endAfterStart'); return }
  const ok = await saveWith(undefined, () => oeeApi.updateDowntime(row.id, {
    lineId: row.lineId, startTs: row.startTs, endTs: at.getTime(),
    state: row.state, reasonId: row.reasonId ?? null, note: row.note ?? '', confirmed: row.confirmed
  }), loadDowntimes)
  if (ok) recoverDlg.value = false
}

interface CorrectionForm { lineId?: number; start: Date; end: Date; goodDelta: number; rejectDelta: number; scrapDelta: number; reason: string; reasonCode: string; requireApproval: boolean }
const corrDlg = ref(false), corrForm = ref<CorrectionForm>({ lineId: defaultEventLineId(), start: new Date(), end: new Date(), goodDelta: 0, rejectDelta: 0, scrapDelta: 0, reason: '', reasonCode: 'Other', requireApproval: false })
function editCorrection() {
  if (disposed || saving.value || thOpening.value) return
  resetErrors()
  const to = Date.now()
  corrForm.value = { lineId: defaultEventLineId(), start: new Date(to - 3600000), end: new Date(to), goodDelta: 0, rejectDelta: 0, scrapDelta: 0, reason: '', reasonCode: 'Other', requireApproval: false }
  corrDlg.value = true
}
async function saveCorr(): Promise<void> {
  if (disposed || !corrDlg.value) return
  const form = corrForm.value
  const lineId = form.lineId
  if (!lineId) { formError.value = t('oee.lineRequired'); return }
  const ok = await saveWith(corrFormRef.value, () => oeeApi.correct({
    lineId, periodFrom: form.start.getTime(), periodTo: form.end.getTime(),
    goodDelta: form.goodDelta, rejectDelta: form.rejectDelta, scrapDelta: form.scrapDelta, reason: form.reason,
    reasonCode: form.reasonCode, requireApproval: form.requireApproval
  }), async () => { await loadDowntimes(); if (corrHistDlg.value) await loadCorrHistory() })
  if (ok) corrDlg.value = false
}

// 声明计数复位：操作员在复位计数器前/后声明，采集器下一拍检测到下降时按复位事件核算。
const resetDlg = ref(false), resetForm = ref<{ lineId?: number; note: string }>({ note: '' })
function openResetDlg() {
  if (disposed || saving.value || thOpening.value || eventsStale.value) return
  resetErrors()
  resetForm.value = { lineId: defaultEventLineId(), note: '' }
  resetDlg.value = true
}
async function saveReset() {
  if (disposed || !resetDlg.value) return
  const lineId = resetForm.value.lineId
  if (!lineId || !canControlLine(lineId)) { formError.value = t('oee.lineRequired'); return }
  const ok = await saveWith(undefined, () => oeeApi.declareCounterReset({ lineId, note: resetForm.value.note }), async () => { await loadDowntimes() })
  if (ok) resetDlg.value = false
}

// 产量修正留痕：交班时可回看某笔修正的产线、修正量、原因、操作人与影响班次。
const corrHistDlg = ref(false), corrHistRows = ref<CountCorrectionRow[]>([]), corrHistLoading = ref(false), corrHistError = ref(''), corrHistStatus = ref('')
async function openCorrHistory(): Promise<void> {
  if (disposed) return
  corrHistDlg.value = true
  await loadCorrHistory()
}
async function loadCorrHistory(): Promise<void> {
  const from = eventRange.value?.[0].getTime(), to = eventRange.value?.[1].getTime()
  if (from == null || to == null || !Number.isFinite(from) || !Number.isFinite(to) || from >= to) {
    corrHistRows.value = []; corrHistError.value = t('ux.events.invalidRange'); return
  }
  corrHistLoading.value = true
  corrHistError.value = ''
  try {
    const rows = await oeeApi.corrections({ from, to, lineId: eventLineId.value, status: corrHistStatus.value || undefined })
    if (!disposed) corrHistRows.value = rows
  } catch (error) {
    if (!disposed) corrHistError.value = errorMessage(error, t('oee.loadFailed'))
  } finally { if (!disposed) corrHistLoading.value = false }
}
async function decideCorrection(row: CountCorrectionRow, approve: boolean): Promise<void> {
  if (disposed || corrHistLoading.value || !canApproveCorrection(row)) return
  let note = ''
  try {
    const result = await ElMessageBox.prompt(
      t(approve ? 'businessSemantics.approvalNotePrompt' : 'businessSemantics.rejectionNotePrompt'),
      t(approve ? 'businessSemantics.approve' : 'businessSemantics.reject'),
      { confirmButtonText: t(approve ? 'businessSemantics.approve' : 'businessSemantics.reject'), cancelButtonText: t('common.cancel'), inputPlaceholder: t('businessSemantics.approvalNote') }
    )
    note = result.value ?? ''
  } catch {
    return
  }
  corrHistLoading.value = true
  corrHistError.value = ''
  try {
    if (approve) await oeeApi.approveCorrection(row.id, note || undefined)
    else await oeeApi.rejectCorrection(row.id, note || undefined)
    if (disposed) return
    ElMessage.success(t(approve ? 'businessSemantics.approved' : 'businessSemantics.rejected'))
    await loadCorrHistory()
  } catch (error) {
    if (!disposed) corrHistError.value = errorMessage(error, t('oee.saveFailed'))
  } finally { if (!disposed) corrHistLoading.value = false }
}

const thDlg = ref(false), thOpening = ref(false), thForm = ref<OeeThresholds | null>(null), thRev = ref(0)
function isConflict(error: unknown): boolean {
  return (error as { response?: { status?: number } } | undefined)?.response?.status === 409
}
async function openThresholds() {
  if (disposed || saving.value || thOpening.value || !isGlobalConfigure.value) return
  thOpening.value = true
  actionError.value = ''
  formError.value = ''
  try {
    const r = await oeeApi.thresholds()
    if (disposed) return
    thForm.value = { ...r.thresholds, microStopMaxSec: r.thresholds.microStopMaxSec ?? 120 }; thRev.value = r.revision; formError.value = ''; thDlg.value = true
  } catch (error) {
    if (!disposed) actionError.value = errorMessage(error, t('oee.loadFailed'))
  } finally { if (!disposed) thOpening.value = false }
}
async function saveTh(): Promise<void> {
  if (disposed || !isGlobalConfigure.value || !thDlg.value || !thForm.value || saving.value) return
  const thresholds = { ...thForm.value }, revision = thRev.value
  saving.value = true
  formError.value = ''
  try {
    await oeeApi.saveThresholds(thresholds, revision)
    if (disposed) return
    ElMessage.success(t('oee.saved'))
    thDlg.value = false
  } catch (error) {
    if (disposed) return
    const message = errorMessage(error, t('oee.saveFailed'))
    formError.value = isConflict(error) ? t('oee.conflictHint', [message]) : message
  } finally {
    saving.value = false
  }
}

watch(() => route.fullPath, () => {
  if (!props.operationsOnly || disposed) return
  if (!querySync.changed()) return
  if (applyEventRoute()) void loadDowntimes()
})
onMounted(async () => { try { await refreshMeta(); if (props.operationsOnly && !metaError.value && applyEventRoute()) await loadDowntimes() } finally { loading.value = false } })
onBeforeUnmount(() => { disposed = true })

// 配置弹窗的编辑守卫（未保存确认 / Ctrl+Enter 保存）。
// 必须同时绑定到弹窗的 :before-close 与 @keydown，只创建不绑定等于没有守卫。
const lineGuard = useEditDialog({ visible: lineDlg, saving, snapshot: () => JSON.stringify({ id: lineIdEdit.value, form: lineForm.value }), save: saveLine })
const productGuard = useEditDialog({ visible: productDlg, saving, snapshot: () => JSON.stringify({ id: productIdEdit.value, form: productForm.value }), save: saveProduct })
const shiftGuard = useEditDialog({ visible: shiftDlg, saving, snapshot: () => JSON.stringify({ id: shiftIdEdit.value, form: shiftForm.value }), save: saveShift })
const reasonGuard = useEditDialog({ visible: reasonDlg, saving, snapshot: () => JSON.stringify({ id: reasonIdEdit.value, form: reasonForm.value }), save: saveReason })
const dtGuard = useEditDialog({ visible: dtDlg, saving, snapshot: () => JSON.stringify({ ...dtForm.value, backfill: dtBackfill.value, ongoing: dtOngoing.value }), save: saveDt })
const recoverGuard = useEditDialog({ visible: recoverDlg, saving, snapshot: () => JSON.stringify({ id: recoverId.value, at: recoverAt.value }), save: saveRecover })
const corrGuard = useEditDialog({ visible: corrDlg, saving, snapshot: () => JSON.stringify(corrForm.value), save: saveCorr })
const resetGuard = useEditDialog({ visible: resetDlg, saving, snapshot: () => JSON.stringify(resetForm.value), save: saveReset })
const thGuard = useEditDialog({ visible: thDlg, saving, snapshot: () => JSON.stringify(thForm.value), save: saveTh })
</script>

<style scoped>
/* 弹窗内重复出现的内联宽度/间距收敛成语义类；等价值已由 token 表达。 */
.dialog-select { width: 100%; }
.dialog-alert { margin-bottom: var(--scada-space-2); }
.toolbar { display: flex; gap: var(--scada-space-2); align-items: center; margin-bottom: var(--scada-space-3); }
.spacer { flex: 1; }
.mt { margin-top: var(--scada-space-2); }
.event-filters { flex-wrap: wrap; }
.event-filters :deep(.el-select) { width: 180px; }
.event-filters :deep(.el-date-editor) { max-width: 100%; }
.event-quick { display: flex; flex-wrap: wrap; gap: 4px; min-width: 0; }
.event-actions { display: flex; gap: 4px; flex-wrap: wrap; }
.event-actions :deep(.el-button + .el-button) { margin-left: 0; }
.event-flag { margin-left: var(--scada-space-1); }
</style>
