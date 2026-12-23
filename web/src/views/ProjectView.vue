<template>
  <div class="page" v-loading="loading"><div class="panel">
    <div class="toolbar"><span class="spacer" />
      <el-button data-test="project-export" @click="exportProject()">{{ $t('projectView.exportProject') }}</el-button>
    </div>
    <p class="page-desc">{{ $t('projectView.projectPackagesReferenceByName') }}</p>
    <section class="plant-shift-zone" data-test="project-shift-timezone">
      <h3>{{ $t('shiftZone.plantEntryTitle') }}</h3>
      <p class="tiny muted">{{ $t('shiftZone.plantEntryHint') }}</p>
      <ShiftTimeZoneBar />
    </section>
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="project-action-error" />
    <div v-if="publishIssue" class="publish-issue" data-test="project-publish-issue">
      <el-alert :title="$t('projectView.savedNotApplied', [publishIssue.versionId, publishStageLabels[publishIssue.stage] ?? publishIssue.stage])" type="warning" :closable="true" show-icon @close="publishIssue = null" />
      <span v-if="publishIssue.error" class="tiny muted">{{ publishIssue.error }}</span>
      <el-button size="small" :loading="busy" data-test="project-publish-retry" @click="retryPublish()">{{ $t('projectView.retryPublish') }}</el-button>
    </div>
    <div v-if="publishStatus" class="publish-issue" data-test="project-publish-status">
      <el-tag :type="publishStatus.saved ? 'success' : 'info'" size="small">{{ $t('projectView.publishSaved') }}</el-tag>
      <el-tag :type="publishStatus.runtimeLoaded ? 'success' : 'danger'" size="small">{{ publishStatus.runtimeLoaded ? $t('projectView.publishRuntimeLoaded') : $t('projectView.publishRuntimePending') }}</el-tag>
      <el-tag :type="publishStatus.gatewaysApplied ? 'success' : 'warning'" size="small">{{ publishStatus.gatewaysApplied ? $t('projectView.publishGatewayApplied') : $t('projectView.publishGatewayPending') }}</el-tag>
      <span v-if="!publishStatus.gatewaysApplied && publishStatus.gateways.length" class="tiny muted">{{ gatewayPendingText }}</span>
      <span v-if="verificationText" class="tiny muted" data-test="project-rollback-verification">{{ verificationText }}</span>
      <el-button size="small" @click="publishStatus = null; rollbackVerification = null">{{ $t('projectView.dismiss') }}</el-button>
    </div>
    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('projectView.versionSnapshots')" name="versions">
        <div class="toolbar">
          <el-input v-model="note" :placeholder="$t('projectView.snapshotNoteEGPre')" :aria-label="$t('projectView.snapshotNoteEGPre')" style="width: 260px" maxlength="200" data-test="project-note" />
          <el-input v-model="snapshotReason" :placeholder="$t('projectView.snapshotReasonPlaceholder')" :aria-label="$t('projectView.snapshotReasonPlaceholder')" style="width: 230px" maxlength="200" data-test="project-snapshot-reason" />
          <el-button type="primary" :loading="busy" data-test="project-snapshot" @click="snapshot()">{{ $t('projectView.takeSnapshot') }}</el-button>
          <span class="spacer" />
          <span class="tiny">{{ $t('projectView.compare') }}</span>
          <el-select v-model="compareFrom" filterable remote :remote-method="searchCompareVersions" :loading="compareLoading" style="width: 210px" :aria-label="$t('common.compareFrom')" data-test="project-from">
            <el-option v-for="v in compareOptions" :key="v.id" :value="String(v.id)" :label="`#${v.id} ${v.note}`" />
          </el-select>
          <span class="tiny">→</span>
          <el-select v-model="compareTo" filterable remote :remote-method="searchCompareVersions" :loading="compareLoading" style="width: 210px" :aria-label="$t('common.compareTo')" data-test="project-to">
            <el-option value="current" :label="$t('projectView.currentConfiguration')" />
            <el-option v-for="v in compareOptions" :key="v.id" :value="String(v.id)" :label="`#${v.id} ${v.note}`" />
          </el-select>
          <el-button :disabled="!compareFrom" data-test="project-compare" @click="compare()">{{ $t('projectView.compare') }}</el-button>
        </div>
        <div class="toolbar">
          <el-input v-model="versionIdQuery" :placeholder="$t('projectView.versionIdPlaceholder')" :aria-label="$t('projectView.versionIdPlaceholder')" style="width: 110px" data-test="project-version-id" />
          <el-input v-model="versionNoteQuery" :placeholder="$t('projectView.versionNotePlaceholder')" :aria-label="$t('projectView.versionNotePlaceholder')" style="width: 170px" data-test="project-version-note" />
          <el-input v-model="versionUserQuery" :placeholder="$t('projectView.versionUserPlaceholder')" :aria-label="$t('projectView.versionUserPlaceholder')" style="width: 120px" data-test="project-version-user" />
          <el-date-picker
            v-model="versionRange"
            type="daterange"
            value-format="x"
            :range-separator="$t('projectView.versionRangeSeparator')"
            :start-placeholder="$t('projectView.versionRangeStart')"
            :end-placeholder="$t('projectView.versionRangeEnd')"
            style="width: 250px"
            data-test="project-version-range"
          />
          <el-button data-test="project-version-search" @click="searchVersions()">{{ $t('projectView.searchVersions') }}</el-button>
          <el-button data-test="project-version-reset" @click="resetVersionQuery()">{{ $t('projectView.resetFilters') }}</el-button>
        </div>
        <el-alert v-if="readError" :title="readError" type="error" :closable="false" show-icon data-test="project-read-error" />
        <el-button v-if="readError" data-test="project-retry" @click="refresh()">{{ $t('common.retry') }}</el-button>
        <el-alert v-if="compareError" :title="compareError" type="error" :closable="false" show-icon data-test="project-compare-error" />
        <el-table :data="versions" row-key="id" size="small" :empty-text="readError && !versions.length ? readError : $t('projectView.noSnapshotsYet')" data-test="project-versions" max-height="360">
          <el-table-column :label="$t('projectView.version')" width="80" show-overflow-tooltip><template #default="{ row }">#{{ row.id }}</template></el-table-column>
          <el-table-column :label="$t('projectView.type')" width="110" show-overflow-tooltip><template #default="{ row }"><el-tag size="small" :type="row.kind === 'manual' ? 'primary' : 'info'">{{ kindLabels[row.kind] ?? row.kind }}</el-tag></template></el-table-column>
          <el-table-column prop="note" :label="$t('projectView.description')" min-width="180" show-overflow-tooltip />
          <el-table-column :label="$t('projectView.changeReason')" min-width="180" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.changeReason || row.note }}</span></template></el-table-column>
          <el-table-column :label="$t('projectView.create')" min-width="170" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ formatTime(row.createdTs) }} · {{ row.createdBy }}</span></template></el-table-column>
          <el-table-column :label="$t('projectView.content')" min-width="200" show-overflow-tooltip><template #default="{ row }"><span class="tiny muted">{{ summaryText(row.summary) }}</span></template></el-table-column>
          <el-table-column :label="$t('projectView.actions')" width="160"><template #default="{ row }">
            <el-button link type="warning" :data-test="`project-rollback-${row.id}`" @click="previewRollback(row as ConfigVersion)">{{ $t('projectView.rollBackHere') }}</el-button>
            <el-button v-if="globalConfigure" link @click="downloadVersion(row as ConfigVersion)">{{ $t('projectView.download') }}</el-button></template></el-table-column>
        </el-table>
        <el-pagination :current-page="versionPage" :page-size="versionPageSize" :total="versionTotal" :pager-count="5" layout="total, prev, pager, next" hide-on-single-page data-test="project-version-pagination" @current-change="changeVersionPage" />
        <template v-if="diff">
          <h4>{{ $t('projectView.differences', [diffTitle]) }}</h4>
          <p class="tiny muted">{{ $t('projectView.propertyDiffHint') }}</p>
          <el-table :data="diff.changeRows ?? []" size="small" max-height="420" :empty-text="$t('projectView.noDifferences')" data-test="project-diff-rows">
            <el-table-column :label="$t('projectView.action')" width="90"><template #default="{ row }"><el-tag size="small" :type="actionTypes[row.action] as never">{{ actionLabels[row.action] ?? row.action }}</el-tag></template></el-table-column>
            <el-table-column :label="$t('projectView.object')" min-width="200" show-overflow-tooltip><template #default="{ row }"><span>{{ row.object }}</span><span v-if="row.objectKey && row.objectKey !== row.object" class="tiny muted"> · {{ row.objectKey }}</span></template></el-table-column>
            <el-table-column :label="$t('projectView.property')" min-width="130" show-overflow-tooltip><template #default="{ row }"><span :title="row.property">{{ row.propertyLabel && row.propertyLabel !== row.property ? row.propertyLabel : row.property }}</span></template></el-table-column>
            <el-table-column :label="$t('projectView.oldValue')" min-width="170" show-overflow-tooltip><template #default="{ row }"><span class="mono old">{{ row.oldValue ?? '—' }}</span></template></el-table-column>
            <el-table-column :label="$t('projectView.newValue')" min-width="170" show-overflow-tooltip><template #default="{ row }"><span class="mono new">{{ row.newValue ?? '—' }}</span></template></el-table-column>
          </el-table>
          <h5 class="section-title">{{ $t('projectView.groupedDiffTitle') }}</h5>
          <plan-table :plan="diff" />
        </template>
      </el-tab-pane>
      <el-tab-pane :label="$t('projectView.importPublish')" name="import">
        <div class="toolbar">
          <input ref="fileInput" type="file" accept=".json,application/json" data-test="project-file" @change="loadFile" />
          <span class="tiny">{{ $t('projectView.defaultConflictHandling') }}</span>
          <el-select v-model="resolution" style="width: 120px" :disabled="busy" data-test="project-resolution" @change="markPlanStale()">
            <el-option value="Skip" :label="$t('projectView.skip')" /><el-option value="Overwrite" :label="$t('projectView.overwrite')" /><el-option value="Rename" :label="$t('projectView.importWithRename')" /></el-select>
          <el-input v-model="importReason" :placeholder="$t('projectView.importReasonPlaceholder')" :aria-label="$t('projectView.importReasonPlaceholder')" style="width: 230px" maxlength="200" data-test="project-import-reason" />
          <el-button :disabled="!pkg" :loading="busy" data-test="project-preview" @click="previewImport()">{{ $t('projectView.previewDifferences') }}</el-button>
          <el-button type="primary" :disabled="!canApply" :loading="busy" data-test="project-apply" @click="applyImport()">{{ $t('projectView.importPublish2') }}</el-button>
        </div>
        <el-alert v-if="planStale" :title="$t('projectView.planStale')" type="info" :closable="false" show-icon data-test="project-plan-stale" />
        <el-alert v-if="importError" :title="importError" type="error" :closable="false" show-icon data-test="project-import-error" />
        <p v-if="pkg" class="tiny muted">{{ $t('projectView.projectPackageExported', [fileName, formatTime(pkg.exportedTs), pkg.exportedBy, pkg.partial ? $t('projectView.partialExportByPermission') : '']) }}</p>
        <plan-table v-if="importPlan" :plan="importPlan" :resolutions="resolutions" @resolve="resolveOne" />
      </el-tab-pane>
      <el-tab-pane v-if="globalConfigure" :label="$t('projectView.cloneTab')" name="clone">
        <p class="tiny muted">{{ $t('projectView.cloneHint') }}</p>
        <div class="toolbar">
          <el-select v-model="clonePackId" filterable style="width: 260px" :placeholder="$t('projectView.cloneTemplate')" :aria-label="$t('projectView.cloneTemplate')" data-test="clone-template" @change="onCloneTemplateChange">
            <el-option v-for="t in cloneTemplates" :key="t.packId" :value="t.packId" :label="`${t.name} (${t.version})`" />
          </el-select>
          <el-button :disabled="!clonePackId" :loading="busy" data-test="clone-preview" @click="previewClone()">{{ $t('projectView.clonePreview') }}</el-button>
          <el-button type="primary" :disabled="!clonePreview?.ready" :loading="busy" data-test="clone-commit" @click="commitClone()">{{ $t('projectView.cloneCommit') }}</el-button>
        </div>
        <p v-if="cloneTemplate?.description" class="tiny muted">{{ cloneTemplate.description }}</p>
        <div v-if="cloneTemplate?.parameters?.length" class="clone-params">
          <div v-for="p in cloneTemplate.parameters" :key="p.key" class="clone-param">
            <label class="tiny" :for="`clone-param-${p.key}`">{{ p.label }}<span v-if="p.required" class="req">*</span></label>
            <el-input :id="`clone-param-${p.key}`" v-model="cloneParams[p.key]" :placeholder="p.default ?? ''" :maxlength="p.maxLength ?? undefined" :data-test="`clone-param-${p.key}`" />
            <span v-if="p.description" class="tiny muted">{{ p.description }}</span>
          </div>
        </div>
        <el-alert v-if="cloneError" :title="cloneError" type="error" :closable="false" show-icon data-test="clone-error" />
        <template v-if="clonePreview">
          <el-alert :title="clonePreview.ready ? $t('projectView.cloneReady') : $t('projectView.cloneNotReady')" :type="clonePreview.ready ? 'success' : 'warning'" :closable="false" show-icon data-test="clone-ready" />
          <p class="tiny" data-test="clone-summary">
            {{ $t('projectView.cloneSummary', [clonePreview.summary.total, clonePreview.summary.added, clonePreview.summary.reused, clonePreview.summary.conflicts, clonePreview.summary.excluded, clonePreview.summary.pendingBindings, clonePreview.summary.manualReviews]) }}
          </p>
          <el-alert v-for="e in clonePreview.errors" :key="`ce-${e}`" :title="e" type="error" :closable="false" show-icon />
          <el-alert v-for="e in clonePreview.forbidden" :key="`cf-${e}`" :title="e" type="error" :closable="false" show-icon />
          <el-alert v-for="w in clonePreview.warnings" :key="`cw-${w}`" :title="w" type="warning" :closable="false" show-icon />
          <div data-test="clone-safety">
            <h4>{{ $t('projectView.cloneSafety') }}</h4>
            <ul><li v-for="n in clonePreview.safety.notes" :key="n" class="tiny">{{ n }}</li></ul>
            <p v-if="clonePreview.excludedSections.length" class="tiny muted">{{ clonePreview.excludedSections.map(x => `${x.sectionLabel}(${x.count})：${x.reason}`).join('；') }}</p>
          </div>
          <template v-if="clonePreview.externalConnections.length">
            <h4>{{ $t('projectView.cloneExternal') }}</h4>
            <el-table :data="clonePreview.externalConnections" size="small" data-test="clone-external">
              <el-table-column prop="key" :label="$t('projectView.device')" min-width="160" show-overflow-tooltip />
              <el-table-column prop="protocol" label="Protocol" width="120" />
              <el-table-column prop="host" label="Host" min-width="140" />
              <el-table-column prop="port" label="Port" width="80" />
              <el-table-column prop="stationNumber" :label="$t('projectView.cloneStation')" width="90" />
            </el-table>
          </template>
          <template v-if="clonePreview.pendingBindings.length">
            <h4>{{ $t('projectView.clonePending') }}</h4>
            <el-table :data="clonePreview.pendingBindings" size="small" data-test="clone-pending">
              <el-table-column prop="section" :label="$t('projectView.category')" width="110" />
              <el-table-column prop="key" :label="$t('projectView.object')" min-width="180" show-overflow-tooltip />
              <el-table-column prop="field" :label="$t('projectView.cloneField')" min-width="140" />
              <el-table-column prop="reason" min-width="200" show-overflow-tooltip />
            </el-table>
          </template>
          <h4>{{ $t('projectView.cloneMappings') }}</h4>
          <el-table :data="clonePreview.mappings" size="small" max-height="360" data-test="clone-mappings">
            <el-table-column prop="sectionLabel" :label="$t('projectView.category')" width="110" />
            <el-table-column prop="sourceKey" :label="$t('projectView.cloneSource')" min-width="180" show-overflow-tooltip />
            <el-table-column prop="targetKey" :label="$t('projectView.cloneTarget')" min-width="180" show-overflow-tooltip />
            <el-table-column :label="$t('projectView.action')" width="120"><template #default="{ row }"><el-tag size="small" :type="row.action === 'add' ? 'success' : row.action === 'unchanged' ? 'info' : 'warning'">{{ row.actionLabel }}</el-tag></template></el-table-column>
            <el-table-column :label="$t('projectView.cloneManual')" min-width="160" show-overflow-tooltip><template #default="{ row }">{{ row.manualReview.join('；') }}</template></el-table-column>
          </el-table>
        </template>
      </el-tab-pane>
    </el-tabs>
  </div>

  <el-dialog v-model="rollbackDialog" :title="$t('projectView.rollBackConfigVersion', [rollbackTarget?.id])" width="1000px">
    <p class="tiny">{{ $t('projectView.impactRollbackCurrentConfigAdd') }}</p>
    <el-alert v-if="rollbackDeleteSummary" type="warning" :closable="false" show-icon :title="$t('projectView.willDeleteItems', [rollbackDeleteSummary])" data-test="project-rollback-deletions" />
    <el-alert v-if="rollbackError" :title="rollbackError" type="error" :closable="false" show-icon data-test="project-rollback-error" />
    <el-input v-model="rollbackReason" :placeholder="$t('projectView.rollbackReasonPlaceholder')" :aria-label="$t('projectView.rollbackReasonPlaceholder')" maxlength="200" style="margin: 8px 0" data-test="project-rollback-reason" />
    <plan-table v-if="rollbackPlan" :plan="rollbackPlan" />
    <template #footer><el-button @click="rollbackDialog = false">{{ $t('projectView.cancel') }}</el-button>
      <el-button
        type="danger"
        :disabled="!rollbackPlan || rollbackPlan.errors.length > 0 || rollbackPlan.forbidden.length > 0 || rollbackPlan.entries.length === 0 || !rollbackPlan.previewToken || precheckBlocked(rollbackPlan)"
        :loading="busy"
        data-test="project-rollback-confirm"
        @click="rollback()"
      >{{ $t('projectView.confirmRollback') }}</el-button></template>
  </el-dialog>
  </div>
</template>
<script setup lang="ts">
import { computed, defineComponent, h, onMounted, ref, watch, type PropType } from 'vue'
import { ElAlert, ElCheckbox, ElMessage, ElMessageBox, ElOption, ElSelect, ElTable, ElTableColumn, ElTag } from 'element-plus'
import { projectApi, type ConfigVersion, type ConflictResolution, type ImpactItem, type PlanEntry, type PlanView, type ProjectPackage, type PublishStatus, type RollbackVerification, type VersionQuery } from '../api/project'
import { errorMessage, errorText } from '../api/http'
import { industryPackApi, type IndustryPackTemplateSummary } from '../api/industryPacks'
import { projectCloneApi, type ProjectClonePreview } from '../api/projectClone'
import { formatTime } from '../utils'
import { canGlobal } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { tr } from '../i18n'
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'

const actionLabels: Record<string, string> = { add: tr('projectView.add'), update: tr('projectView.overwrite'), rename: tr('projectView.addWithRename'), skip: tr('projectView.skip'), delete: tr('projectView.delete') }
const actionTypes: Record<string, string> = { add: 'success', update: 'warning', rename: 'primary', skip: 'info', delete: 'danger' }
const sectionLabels: Record<string, string> = {
  areas: tr('projectView.area'), roles: tr('projectView.roles'), devices: tr('projectView.device'), tags: tr('projectView.tags'),
  calcJobs: tr('projectView.calculationJobs'), alarmRules: tr('projectView.alarmRules'), reportTemplates: tr('projectView.reportTemplates'), objectTemplates: tr('projectView.objectTemplates'),
  hmiLibrary: tr('projectView.section.hmiLibrary'), hmiLayouts: tr('projectView.section.hmiLayouts'), kioskPlaylists: tr('projectView.section.kioskPlaylists'), screens: tr('projectView.screen'),
  controlPoints: tr('projectView.controlPolicies'), controlSequences: tr('projectView.sequences'), recipeTemplates: tr('projectView.recipes'),
  productionLines: tr('projectView.section.productionLines'), productionProducts: tr('projectView.section.productionProducts'),
  productionShifts: tr('projectView.section.productionShifts'), downtimeReasons: tr('projectView.section.downtimeReasons'),
  annunciatorPanels: tr('projectView.section.annunciatorPanels')
}
const highImpactSections = new Set(['controlPoints', 'alarmRules'])
const precheckLabelKeys: Record<string, string> = {
  validation: 'projectView.precheckValidation', 'tag.references': 'projectView.precheckTagReferences',
  'version.integrity': 'projectView.precheckVersionIntegrity', 'package.compatibility': 'projectView.precheckCompatibility',
  'publish.snapshot': 'projectView.precheckSnapshot', 'failure.atomic': 'projectView.precheckFailureAtomic',
  'rollback.boundaries': 'projectView.precheckRollbackBoundaries', 'operator.audit': 'projectView.precheckOperatorAudit'
}
const precheckLabel = (item: { key: string; label: string }): string => precheckLabelKeys[item.key] ? tr(precheckLabelKeys[item.key]) : item.label
const precheckBlocked = (plan: PlanView | null): boolean => !!plan?.precheck && !plan.precheck.passed

// 差异/计划表：按条目展示动作与字段级变化；导入时冲突条目可单独选择处理方式。
// 高影响筛选只改变表格可见行，不改变发布内容，发布仍提交完整计划。
const PlanTable = defineComponent({
  props: { plan: { type: Object as PropType<PlanView>, required: true }, resolutions: { type: Object as PropType<Record<string, ConflictResolution>>, default: null } },
  emits: ['resolve'],
  setup(props, { emit }) {
    const onlyDelete = ref(false)
    const onlyHighImpact = ref(false)
    const areaFilter = ref('')
    const areaOptions = computed(() => [...new Set(props.plan.entries.flatMap(x => x.areas))].sort())
    const rows = computed(() => props.plan.entries.filter(row =>
      (!onlyDelete.value || row.action === 'delete') &&
      (!onlyHighImpact.value || highImpactSections.has(row.section)) &&
      (!areaFilter.value || (areaFilter.value === '__global__' ? row.areas.length === 0 : row.areas.includes(areaFilter.value)))
    ))
    const impactLines = computed(() => {
      const impact = props.plan.impact
      if (!impact) return []
      const groups: [string, ImpactItem[]][] = [
        [tr('projectView.impactWritableTags'), impact.writableTags],
        [tr('projectView.impactInUseRecipes'), impact.inUseRecipes],
        [tr('projectView.impactRunningScreens'), impact.runningScreens],
        [tr('projectView.impactAlarmRules'), impact.alarmRules],
        [tr('projectView.impactActiveBatches'), impact.activeBatches]
      ]
      return groups.filter(([, items]) => items.length > 0).map(([label, items]) =>
        `${label}: ${items.map(x => x.refs.length ? `${x.name} (${x.refs.join(', ')})` : x.name).join(', ')}`)
    })
    return () => {
      const p = props.plan
      const counts = Object.entries(p.counts).map(([k, v]) => tr('projectView.text3', [actionLabels[k] ?? tr('projectView.unchanged'), v])).join(' · ')
      const alerts = [
        ...p.forbidden.map(x => h(ElAlert, { type: 'error', title: tr('projectView.insufficientPermission') + x, closable: false, 'data-test': 'plan-forbidden' })),
        ...p.errors.map(x => h(ElAlert, { type: 'error', title: x, closable: false, 'data-test': 'plan-error' })),
        ...p.warnings.map(x => h(ElAlert, { type: 'warning', title: x, closable: false }))
      ]
      const conflict = (row: PlanEntry) => props.resolutions && (row.action === 'update' || row.action === 'skip' || (row.action === 'rename' && row.key !== row.finalKey && row.section !== 'tags'))
      const precheck = p.precheck
      const precheckBox = precheck ? h('div', { class: 'precheck-box', 'data-test': 'plan-precheck' }, [
        h('p', { class: 'tiny' }, tr('projectView.precheckSummary', [precheck.summary])),
        ...precheck.items.map(item => h('div', { class: 'precheck-item' }, [
          h(ElTag, { size: 'small', type: item.passed ? 'success' : (item.blocking ? 'danger' : 'warning') }, () => item.passed ? tr('projectView.precheckPassed') : tr('projectView.precheckFailed')),
          h('span', { class: 'tiny' }, `${precheckLabel(item)}：${item.detail}`)
        ])),
        h('div', { class: 'precheck-guarantees tiny muted' }, [
          h('p', tr('projectView.guaranteeHistory')),
          h('p', tr('projectView.guaranteeControl')),
          h('p', tr('projectView.guaranteeAtomic'))
        ])
      ]) : null
      const deletedRefs = p.deletedTagReferences ?? []
      const deletedRefsBox = deletedRefs.length ? h('div', { class: 'deleted-refs', 'data-test': 'plan-deleted-refs' }, [
        h('h5', { class: 'section-title' }, tr('projectView.deletedTagReferencesTitle')),
        ...deletedRefs.flatMap(group => [
          h('p', { class: 'tiny' }, tr('projectView.deletedTagReferenceItem', [group.tagName, group.tagKey, group.references.length])),
          h('ul', group.references.map(ref => h('li', { class: 'tiny' }, `${ref.categoryLabel} · ${ref.name}${ref.detail ? ` · ${ref.detail}` : ''}`)))
        ])
      ]) : null
      const upgrades = p.compatibilityUpgrades ?? []
      const upgradesBox = upgrades.length ? h('div', { class: 'precheck-box', 'data-test': 'plan-compat-upgrades' }, [
        h('p', { class: 'tiny' }, tr('projectView.compatibilityUpgradesTitle', [upgrades.length])),
        h('ul', upgrades.map(x => h('li', { class: 'tiny' }, x)))
      ]) : null
      return h('div', { class: 'plan', 'data-test': 'plan-table' }, [
        h('p', { class: 'tiny' }, tr('projectView.text2', [counts || tr('projectView.noDifferences'), p.hidden ? tr('projectView.moreOutsideYourPermissions', [p.hidden]) : ''])),
        ...alerts,
        precheckBox,
        deletedRefsBox,
        upgradesBox,
        impactLines.value.length ? h('div', { class: 'impact-preview', 'data-test': 'plan-impact' },
          impactLines.value.map(line => h('p', { class: 'tiny' }, line))) : null,
        h('div', { class: 'plan-filters' }, [
          h(ElCheckbox, { modelValue: onlyDelete.value, 'onUpdate:modelValue': (v: boolean | string | number) => { onlyDelete.value = v === true }, 'data-test': 'plan-only-delete' }, () => tr('projectView.onlyDeletes')),
          h(ElCheckbox, { modelValue: onlyHighImpact.value, 'onUpdate:modelValue': (v: boolean | string | number) => { onlyHighImpact.value = v === true }, 'data-test': 'plan-only-high-impact' }, () => tr('projectView.onlyHighImpact')),
          h(ElSelect, {
            modelValue: areaFilter.value, clearable: true, placeholder: tr('projectView.allAreas'), style: 'width: 160px', 'data-test': 'plan-area-filter',
            'onUpdate:modelValue': (v: string | null) => { areaFilter.value = v ?? '' }
          }, () => [h(ElOption, { value: '__global__', label: tr('projectView.global') }), ...areaOptions.value.map(area => h(ElOption, { value: area, label: area }))]),
          h('span', { class: 'tiny muted' }, tr('projectView.showingItems', [rows.value.length, p.entries.length]))
        ]),
        h(ElTable, { data: rows.value, size: 'small', maxHeight: 420, rowKey: ((r: PlanEntry) => `${r.section}:${r.key}:${r.action}`) as never, emptyText: tr('projectView.noDifferences') }, () => [
          h(ElTableColumn, { type: 'expand' }, { default: ({ row }: { row: PlanEntry }) => h('table', { class: 'changes' }, row.changes.map(c => h('tr', [h('td', { class: 'mono' }, c.field), h('td', { class: 'old' }, c.old ?? '—'), h('td', { class: 'new' }, c.new ?? '—')]))) }),
          h(ElTableColumn, { label: tr('projectView.category'), width: 100 }, { default: ({ row }: { row: PlanEntry }) => sectionLabels[row.section] ?? row.section }),
          h(ElTableColumn, { label: tr('projectView.object'), minWidth: 220 }, { default: ({ row }: { row: PlanEntry }) => row.finalKey !== row.key ? `${row.key} → ${row.finalKey}` : row.key }),
          h(ElTableColumn, { label: tr('projectView.action'), width: 100 }, { default: ({ row }: { row: PlanEntry }) => h(ElTag, { size: 'small', type: actionTypes[row.action] as never }, () => actionLabels[row.action] ?? row.action) }),
          h(ElTableColumn, { label: tr('projectView.area'), width: 120 }, { default: ({ row }: { row: PlanEntry }) => row.areas.join('、') || tr('projectView.global') }),
          h(ElTableColumn, { label: tr('projectView.changedFields'), minWidth: 200 }, { default: ({ row }: { row: PlanEntry }) => h('span', { class: 'tiny muted' }, row.changes.map(c => c.field).slice(0, 6).join('、')) }),
          props.resolutions ? h(ElTableColumn, { label: tr('projectView.conflictHandling'), width: 130 }, { default: ({ row }: { row: PlanEntry }) => conflict(row)
            ? h(ElSelect, { size: 'small', modelValue: props.resolutions[`${row.section}:${row.key}`] ?? '', placeholder: tr('projectView.default'), clearable: true, 'onUpdate:modelValue': (v: string) => emit('resolve', `${row.section}:${row.key}`, v) },
              () => [h(ElOption, { value: 'Overwrite', label: tr('projectView.overwrite') }), h(ElOption, { value: 'Skip', label: tr('projectView.skip') }), h(ElOption, { value: 'Rename', label: tr('projectView.importWithRename') })])
            : '' }) : null
        ])
      ])
    }
  }
})

const auth = useAuthStore()
const globalConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const kindLabels: Record<string, string> = { manual: tr('projectView.manual'), import: tr('projectView.importPublish'), 'pre-import': tr('projectView.beforeImport'), rollback: tr('projectView.afterRollback'), 'pre-rollback': tr('projectView.beforeRollback'), 'screen-publish': tr('projectView.screenPublishing') }
const publishStageLabels: Record<string, string> = { alarms: tr('projectView.publishStageAlarms'), runtime: tr('projectView.publishStageRuntime'), done: tr('projectView.publishStageDone') }
const tab = ref('versions'), versions = ref<ConfigVersion[]>([]), note = ref(''), snapshotReason = ref(''), busy = ref(false), loading = ref(true), readError = ref('')
const compareFrom = ref(''), compareTo = ref('current'), compareOptions = ref<ConfigVersion[]>([]), compareLoading = ref(false), diff = ref<PlanView | null>(null), diffTitle = ref(''), compareError = ref('')
const versionPage = ref(1), versionPageSize = ref(50), versionTotal = ref(0)
const versionIdQuery = ref(''), versionNoteQuery = ref(''), versionUserQuery = ref(''), versionRange = ref<[string, string] | null>(null)
const rollbackDialog = ref(false), rollbackTarget = ref<ConfigVersion | null>(null), rollbackPlan = ref<PlanView | null>(null), rollbackError = ref(''), rollbackReason = ref('')
const fileInput = ref<HTMLInputElement | null>(null), fileName = ref(''), pkg = ref<ProjectPackage | null>(null)
const resolution = ref<ConflictResolution>('Skip'), resolutions = ref<Record<string, ConflictResolution>>({}), importPlan = ref<PlanView | null>(null), importError = ref(''), actionError = ref(''), importReason = ref('')
const planStale = ref(false)
const publishIssue = ref<{ versionId: number; stage: string; error: string } | null>(null)
const publishStatus = ref<PublishStatus | null>(null)
const rollbackVerification = ref<RollbackVerification | null>(null)
const gatewayPendingText = computed(() => {
  const pending = publishStatus.value?.gateways.filter(x => !x.applied) ?? []
  return pending.length ? tr('projectView.publishGatewayPendingList', [pending.map(x => x.name).join('、')]) : ''
})
const verificationText = computed(() => {
  const v = rollbackVerification.value
  if (!v) return ''
  const applied = v.gateways.filter(x => x.applied).length
  return tr('projectView.rollbackVerificationText', [v.runtime.version, v.devices.length, applied, v.gateways.length])
    + (v.siteSettingsPreserved ? ' · ' + tr('projectView.siteSettingsPreserved') : '')
    + (v.localCredentialsPreserved ? ' · ' + tr('projectView.localCredentialsPreserved') : '')
})
const canApply = computed(() => !!importPlan.value?.baseSha && !!importPlan.value.previewToken && !planStale.value && importPlan.value.errors.length === 0 && importPlan.value.forbidden.length === 0 && !precheckBlocked(importPlan.value) && importPlan.value.entries.some(x => x.action !== 'skip'))
const summaryText = (s: Record<string, number>) => Object.entries(s).filter(([, v]) => v > 0).map(([k, v]) => `${sectionLabels[k] ?? k} ${v}`).join(' · ')
const rollbackDeleteSummary = computed(() => {
  if (!rollbackPlan.value) return ''
  const groups = new Map<string, number>()
  for (const entry of rollbackPlan.value.entries) if (entry.action === 'delete') groups.set(entry.section, (groups.get(entry.section) ?? 0) + 1)
  return [...groups.entries()].map(([section, count]) => tr('projectView.deleteCount', [count, sectionLabels[section] ?? section])).join('、')
})

function versionParams(): VersionQuery {
  const params: VersionQuery = { page: versionPage.value, pageSize: versionPageSize.value }
  const id = Number(versionIdQuery.value)
  if (Number.isInteger(id) && id > 0) params.version = id
  if (versionNoteQuery.value.trim()) params.note = versionNoteQuery.value.trim()
  if (versionUserQuery.value.trim()) params.createdBy = versionUserQuery.value.trim()
  if (versionRange.value?.[0]) params.fromTs = Number(versionRange.value[0])
  if (versionRange.value?.[1]) params.toTs = Number(versionRange.value[1])
  return params
}
async function refresh(): Promise<void> {
  loading.value = true
  try {
    const data = await projectApi.versions(versionParams())
    versions.value = data.items; versionTotal.value = data.total
    if (!compareFrom.value && data.items[0]) compareFrom.value = String(data.items[0].id)
    if (!compareOptions.value.length) compareOptions.value = data.items
    readError.value = ''
  } catch (e) { readError.value = errorMessage(e, tr('projectView.failedReadVersion')) }
  finally { loading.value = false }
}
function changeVersionPage(page: number): void { versionPage.value = page; void refresh() }
function searchVersions(): void { versionPage.value = 1; void refresh() }
function resetVersionQuery(): void { versionIdQuery.value = ''; versionNoteQuery.value = ''; versionUserQuery.value = ''; versionRange.value = null; versionPage.value = 1; void refresh() }
async function searchCompareVersions(keyword: string): Promise<void> {
  compareLoading.value = true
  try {
    const id = Number(keyword)
    const data = await projectApi.versions({ page: 1, pageSize: 50, note: keyword.trim() || undefined, version: Number.isInteger(id) && id > 0 ? id : undefined })
    compareOptions.value = data.items
  } catch { /* 保留上次候选，避免远程检索失败把比较框清空 */ }
  finally { compareLoading.value = false }
}
function save(blob: Blob, name: string): void { const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = name; a.click(); URL.revokeObjectURL(a.href) }
async function exportProject(): Promise<void> {
  actionError.value = ''
  try { save(await projectApi.exportPackage(), `scada-project-${new Date().toISOString().slice(0, 19).replace(/[:T]/g, '')}.json`) } catch (e) { actionError.value = await errorText(e, tr('projectView.exportFailed')) }
}
async function downloadVersion(v: ConfigVersion): Promise<void> {
  actionError.value = ''
  try { save(await projectApi.downloadVersion(v.id), `scada-version-${v.id}.json`) } catch (e) { actionError.value = await errorText(e, tr('projectView.downloadFailed')) }
}
async function snapshot(): Promise<void> {
  if (!note.value.trim()) { actionError.value = tr('projectView.enterSnapshotNote'); return }
  busy.value = true
  actionError.value = ''
  try {
    const v = await projectApi.snapshot(note.value.trim(), snapshotReason.value.trim() || undefined)
    note.value = ''; snapshotReason.value = ''
    versionIdQuery.value = ''; versionNoteQuery.value = ''; versionUserQuery.value = ''; versionRange.value = null; versionPage.value = 1
    ElMessage.success(tr('projectView.snapshotCreated', [v.id]))
    compareOptions.value = []
    await refresh()
    await searchCompareVersions('')
  } catch (e) { actionError.value = errorMessage(e, tr('projectView.snapshotCreationFailed')) } finally { busy.value = false }
}
let compareSeq = 0
async function compare(): Promise<void> {
  const seq = ++compareSeq
  compareError.value = ''
  try {
    const plan = await projectApi.diff(compareFrom.value, compareTo.value)
    if (seq !== compareSeq) return
    diff.value = plan
    diffTitle.value = tr('projectView.text', [compareFrom.value, compareTo.value === 'current' ? tr('projectView.currentConfiguration') : '#' + compareTo.value])
    compareError.value = ''
  } catch (e) { if (seq !== compareSeq) return; compareError.value = errorMessage(e, tr('projectView.compareFailed')); diff.value = null }
}
let rollbackSeq = 0
async function previewRollback(v: ConfigVersion): Promise<void> {
  const seq = ++rollbackSeq
  rollbackTarget.value = v; rollbackPlan.value = null; rollbackError.value = ''; rollbackDialog.value = true; rollbackVerification.value = null; publishStatus.value = null; rollbackReason.value = ''
  try {
    const plan = await projectApi.rollbackPreview(v.id)
    if (seq !== rollbackSeq) return
    rollbackPlan.value = plan; rollbackError.value = ''
  } catch (e) { if (seq !== rollbackSeq) return; rollbackError.value = errorMessage(e, tr('projectView.impactPreviewFailed')) }
}
async function rollback(): Promise<void> {
  if (!rollbackTarget.value || !rollbackPlan.value?.baseSha || !rollbackPlan.value.previewToken) return
  const n = rollbackPlan.value.entries.length
  const message = tr('projectView.rollBackConfigItemsVersion', [n, rollbackTarget.value.id]) + (rollbackDeleteSummary.value ? tr('projectView.willDeleteSuffix', [rollbackDeleteSummary.value]) : '')
  try { await ElMessageBox.confirm(message, tr('projectView.confirmRollback'), { type: 'warning', confirmButtonText: tr('projectView.rollback') }) } catch { return }
  busy.value = true; rollbackError.value = ''
  try {
    const result = await projectApi.rollback(rollbackTarget.value.id, rollbackPlan.value.baseSha, rollbackPlan.value.previewToken, rollbackReason.value.trim() || undefined)
    publishStatus.value = result.status ?? result.publish?.status ?? null
    if (result.verification) rollbackVerification.value = result.verification
    if (result.versionId && result.publish && result.publish.stage !== 'done') {
      publishIssue.value = { versionId: result.versionId, stage: result.publish.stage, error: result.publish.error ?? '' }
      ElMessage.warning(tr('projectView.savedNotAppliedShort', [result.versionId]))
    } else if (result.status && !result.status.gatewaysApplied) {
      ElMessage.warning(tr('projectView.savedNotAppliedShort', [result.versionId]))
    } else {
      ElMessage.success(tr('projectView.rolledBackVersionCreated', [result.versionId]))
    }
    rollbackDialog.value = false; await refresh()
  } catch (e) {
    const message = errorMessage(e, tr('projectView.rollbackFailed'))
    await previewRollback(rollbackTarget.value)
    if (!rollbackError.value) rollbackError.value = message
  } finally { busy.value = false }
}
async function loadFile(event: Event): Promise<void> {
  const file = (event.target as HTMLInputElement).files?.[0]; if (!file) return
  try { pkg.value = JSON.parse(await file.text()); fileName.value = file.name; resolutions.value = {}; importError.value = ''; planStale.value = false; await previewImport() }
  catch { importError.value = tr('projectView.fileNotValidProjectPackage'); pkg.value = null; importPlan.value = null }
}
function markPlanStale(): void { if (importPlan.value) planStale.value = true }
function resolveOne(key: string, value: string): void {
  if (value) resolutions.value[key] = value as ConflictResolution; else delete resolutions.value[key]
  markPlanStale()
}
const resolutionLabel = (value: ConflictResolution): string =>
  ({ Skip: tr('projectView.skip'), Overwrite: tr('projectView.overwrite'), Rename: tr('projectView.importWithRename') })[value]
// 发布必须提交与屏幕上这份计划相同的冲突策略：只采纳最后一次预览，并记下它用的策略
let previewSeq = 0
let plannedWith: { resolution: ConflictResolution; resolutions: Record<string, ConflictResolution>; reason: string } | null = null
async function previewImport(): Promise<void> {
  if (!pkg.value) return
  const seq = ++previewSeq
  const request = { resolution: resolution.value, resolutions: { ...resolutions.value }, reason: importReason.value.trim() }
  busy.value = true; importError.value = ''; publishStatus.value = null; rollbackVerification.value = null
  try {
    const plan = await projectApi.importPreview(pkg.value, request.resolution, request.resolutions, request.reason || undefined)
    if (seq !== previewSeq) return
    importPlan.value = plan; plannedWith = request; importError.value = ''; planStale.value = false
  } catch (e) {
    if (seq !== previewSeq) return
    importError.value = errorMessage(e, tr('projectView.previewFailed')); importPlan.value = null; plannedWith = null
  } finally { if (seq === previewSeq) busy.value = false }
}
async function applyImport(): Promise<void> {
  if (!pkg.value || !importPlan.value?.baseSha || !importPlan.value.previewToken || !plannedWith) return
  const planned = plannedWith
  const counts = { add: 0, update: 0, rename: 0, delete: 0 }
  for (const entry of importPlan.value.entries) if (entry.action in counts) counts[entry.action as keyof typeof counts]++
  const n = counts.add + counts.update + counts.rename + counts.delete
  const detail = tr('designReview.importPlanDetail', [resolutionLabel(planned.resolution), counts.add, counts.update, counts.rename, counts.delete])
  try { await ElMessageBox.confirm(`${tr('projectView.publishImportedChangesIfAny', [n])}${detail}`, tr('projectView.confirmPublish'), { type: 'warning', confirmButtonText: tr('projectView.publish') }) } catch { return }
  busy.value = true; importError.value = ''
  try {
    const result = await projectApi.importApply(pkg.value, planned.resolution, planned.resolutions, importPlan.value.baseSha, importPlan.value.previewToken, planned.reason || undefined)
    publishStatus.value = result.status ?? result.publish?.status ?? null
    if (result.versionId && result.publish && result.publish.stage !== 'done') {
      publishIssue.value = { versionId: result.versionId, stage: result.publish.stage, error: result.publish.error ?? '' }
      ElMessage.warning(tr('projectView.savedNotAppliedShort', [result.versionId]))
    } else if (result.status && !result.status.gatewaysApplied) {
      ElMessage.warning(tr('projectView.savedNotAppliedShort', [result.versionId]))
    } else {
      ElMessage.success(tr('projectView.publishedVersionCreated', [result.versionId]))
    }
    importPlan.value = null; pkg.value = null; planStale.value = false; if (fileInput.value) fileInput.value.value = ''; await refresh()
  } catch (e) {
    const message = errorMessage(e, tr('projectView.importFailedEverythingWasRolled'))
    await previewImport()
    if (!importError.value) importError.value = message
  } finally { busy.value = false }
}
async function retryPublish(): Promise<void> {
  const issue = publishIssue.value
  if (!issue) return
  busy.value = true
  try {
    const result = await projectApi.retryPublish(issue.versionId)
    publishStatus.value = result.status ?? null
    if (result.stage === 'done') {
      publishIssue.value = null
      ElMessage.success(tr('projectView.publishRetried', [issue.versionId]))
    } else {
      publishIssue.value = { versionId: issue.versionId, stage: result.stage, error: result.error ?? '' }
      ElMessage.warning(tr('projectView.savedNotApplied', [issue.versionId, publishStageLabels[result.stage] ?? result.stage]))
    }
  } catch (e) { actionError.value = errorMessage(e, tr('projectView.publishRetryFailed')) }
  finally { busy.value = false; await refresh() }
}
const cloneTemplates = ref<IndustryPackTemplateSummary[]>([]), cloneTemplatesLoaded = ref(false)
const clonePackId = ref(''), cloneParams = ref<Record<string, string>>({}), clonePreview = ref<ProjectClonePreview | null>(null), cloneError = ref('')
const cloneTemplate = computed(() => cloneTemplates.value.find(t => t.packId === clonePackId.value) ?? null)
async function loadCloneTemplates(): Promise<void> {
  if (cloneTemplatesLoaded.value || !globalConfigure.value) return
  try { cloneTemplates.value = await industryPackApi.listTemplates(); cloneTemplatesLoaded.value = true } catch (e) { cloneError.value = errorMessage(e, tr('projectView.clonePreviewFailed')) }
}
function onCloneTemplateChange(): void {
  clonePreview.value = null; cloneError.value = ''
  const params: Record<string, string> = {}
  for (const p of cloneTemplate.value?.parameters ?? []) params[p.key] = p.default ?? ''
  cloneParams.value = params
}
function cloneParamPayload(): Record<string, string> {
  const out: Record<string, string> = {}
  for (const [key, value] of Object.entries(cloneParams.value)) if (value !== undefined && value !== '') out[key] = value
  return out
}
async function previewClone(): Promise<void> {
  if (!clonePackId.value) return
  busy.value = true; cloneError.value = ''
  try { clonePreview.value = await projectCloneApi.preview(clonePackId.value, cloneParamPayload()) }
  catch (e) { clonePreview.value = null; cloneError.value = errorMessage(e, tr('projectView.clonePreviewFailed')) }
  finally { busy.value = false }
}
async function commitClone(): Promise<void> {
  const preview = clonePreview.value
  if (!preview?.ready || !preview.previewToken || !preview.baseSha) return
  try { await ElMessageBox.confirm(tr('projectView.cloneConfirm'), tr('projectView.cloneCommit'), { type: 'warning', confirmButtonText: tr('projectView.cloneCommit') }) } catch { return }
  busy.value = true; cloneError.value = ''
  try {
    const result = await projectCloneApi.commit(clonePackId.value, cloneParamPayload(), preview.baseSha, preview.previewToken)
    if (result.apply.versionId) {
      ElMessage.success(tr('projectView.cloneCommitSuccess', [result.apply.versionId, result.recordId ?? '—']))
      clonePreview.value = null
      await refresh()
    } else {
      cloneError.value = result.apply.errors.join('；') || tr('projectView.cloneCommitFailed')
    }
  } catch (e) { cloneError.value = errorMessage(e, tr('projectView.cloneCommitFailed')) }
  finally { busy.value = false }
}
watch(tab, (value) => { if (value === 'clone') void loadCloneTemplates() })
onMounted(refresh)
</script>
<style scoped>
:deep(.changes) { font-size: 12px; border-collapse: collapse; margin: 4px 24px; }
:deep(.changes td) { padding: 2px 8px; border-bottom: 1px solid var(--el-border-color-lighter); vertical-align: top; word-break: break-all; }
:deep(.changes .old), :deep(.old) { color: var(--el-color-danger); }
:deep(.changes .new), :deep(.new) { color: var(--el-color-success); }
:deep(.mono) { font-family: ui-monospace, Consolas, monospace; }
.plan-filters { display: flex; align-items: center; gap: 12px; margin: 4px 0 8px; flex-wrap: wrap; }
.publish-issue { display: flex; align-items: center; gap: 12px; margin: 8px 0; flex-wrap: wrap; }
.precheck-box { border: 1px solid var(--el-border-color-lighter); border-radius: 4px; padding: 8px 10px; margin: 8px 0; }
.precheck-item { display: flex; align-items: flex-start; gap: 8px; margin: 3px 0; }
.precheck-guarantees { margin-top: 6px; }
.precheck-guarantees p { margin: 2px 0; }
.deleted-refs { margin: 8px 0; }
.deleted-refs ul { margin: 2px 0 6px 18px; padding: 0; }
.section-title { margin: 14px 0 6px; }
.clone-params { display: flex; flex-wrap: wrap; gap: 10px 16px; margin: 8px 0; }
.clone-param { display: flex; flex-direction: column; gap: 2px; width: 220px; }
.clone-param .req { color: var(--el-color-danger); margin-left: 2px; }
h4 { margin: 16px 0 6px; }
</style>
