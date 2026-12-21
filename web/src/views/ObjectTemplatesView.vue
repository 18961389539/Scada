<template>
  <div class="page object-library" v-loading="loading">
    <div class="panel">
    <div class="toolbar">
      <span class="hint">{{ $t('objectTemplatesView.bulkGenerateTagsAlarmsDevice') }}</span>
      <span class="spacer" />
      <el-button @click="load">{{ $t('objectTemplatesView.refresh') }}</el-button>
      <el-button data-test="object-template-new-test-bench" @click="createTestBenchTemplate">{{ $t('objectTemplatesView.newTestBenchTemplate') }}</el-button>
      <el-button type="primary" @click="createTemplate">{{ $t('objectTemplatesView.newTemplate') }}</el-button>
    </div>
    <TemplateSafetyNotice data-test="object-template-safety" />
    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="object-load-error" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="object-action-error" />
    <el-tabs v-model="tab">
      <el-tab-pane :label="$t('objectTemplatesView.deviceTemplates')" name="templates">
        <div class="template-cards"><article v-for="template in templates" :key="template.id" class="template-card">
          <div class="card-top">
            <span class="template-icon">▦</span>
            <el-tag :class="{ 'tag-quiet': !!template.latestVersion }" :type="template.latestVersion ? undefined : 'info'">{{ template.latestVersion ? $t('objectTemplatesView.publishedV', [template.latestVersion]) : $t('objectTemplatesView.draft') }}</el-tag>
          </div>
          <h3>{{ template.name }}</h3><p class="muted">{{ $t('objectTemplatesView.objectInstances2', [template.instanceCount, formatTime(template.updatedTs)]) }}</p>
          <div class="toolbar">
            <el-button @click="router.push(`/config/object-templates/${template.id}`)">{{ $t('objectTemplatesView.editTemplate') }}</el-button>
            <el-button type="primary" data-test="tpl-instantiate" :disabled="!template.latestVersion" @click="openCreate(template)">{{ $t('objectTemplatesView.bulkGenerateObjects') }}</el-button>
            <el-button type="danger" link @click="deleteTemplate(template)">{{ $t('objectTemplatesView.delete') }}</el-button>
          </div>
        </article></div>
        <el-empty v-if="!templates.length && !loading" :description="loadError || $t('objectTemplatesView.createTemplateGenerateConfigurationSimilar')" :image-size="80">
          <el-button v-if="!loadError" type="primary" @click="createTemplate">{{ $t('objectTemplatesView.newTemplate') }}</el-button>
        </el-empty>
      </el-tab-pane>
      <el-tab-pane :label="$t('objectTemplatesView.objectInstances')" name="instances">
        <div class="toolbar"><el-select v-model="filterTemplate" clearable :placeholder="$t('objectTemplatesView.allTemplates')" style="width: 220px"><el-option v-for="t in templates" :key="t.id" :label="t.name" :value="t.id" /></el-select><span class="spacer" />
          <el-button :disabled="!selected.length" type="primary" @click="openUpgrade(selected)">{{ $t('objectTemplatesView.upgradeSelected') }}</el-button></div>
        <el-table :data="filteredInstances" row-key="id" @selection-change="setSelection">
          <el-table-column type="selection" width="45" /><el-table-column prop="name" :label="$t('objectTemplatesView.objectName')" min-width="130" show-overflow-tooltip /><el-table-column prop="deviceName" :label="$t('objectTemplatesView.collectionDevice')" min-width="130" show-overflow-tooltip />
          <el-table-column prop="templateName" :label="$t('objectTemplatesView.sourceTemplate')" min-width="130" show-overflow-tooltip />
          <el-table-column :label="$t('objectTemplatesView.start')" width="110" show-overflow-tooltip>
            <template #default="{ row }">{{ row.startAddress || row.baseAddress }}</template>
          </el-table-column>
          <el-table-column :label="$t('objectTemplatesView.version')" width="140" show-overflow-tooltip>
            <template #default="{ row }">
              <el-tag :class="{ 'tag-quiet': !(row.appliedVersion < row.latestVersion) }" :type="row.appliedVersion < row.latestVersion ? 'warning' : undefined">v{{ row.appliedVersion }} / v{{ row.latestVersion }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('objectTemplatesView.actions')" min-width="240">
            <template #default="{ row }">
              <el-button link type="primary" @click="router.push(`/config/screens/${row.screenId}`)">{{ $t('objectTemplatesView.faceplate') }}</el-button>
              <el-button link :disabled="row.appliedVersion >= row.latestVersion" @click="openUpgrade([row])">{{ $t('objectTemplatesView.previewUpgrade') }}</el-button>
              <el-button link type="danger" @click="detach(row)">{{ $t('objectTemplatesView.unlink') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>
    </div>

    <el-dialog v-model="createVisible" :title="$t('objectTemplatesView.bulkGenerate', [creatingTemplate?.name ?? ''])" width="900px" :close-on-click-modal="false" :before-close="createGuard.beforeClose">
      <div :inert="busy"><el-form inline label-width="90px">
        <el-form-item :label="$t('objectTemplatesView.templateVersion')">
          <el-select v-model="createVersion" style="width: 130px" :aria-label="$t('objectTemplatesView.instanceTemplateVersion')" @change="loadCreateDocument">
            <el-option v-for="v in createVersions" :key="v.version" :label="`v${v.version}`" :value="v.version" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('objectTemplatesView.collectionDevice')"><el-select v-model="batch.deviceId" filterable style="width: 220px" :aria-label="$t('objectTemplatesView.instanceDevice')"><el-option v-for="d in devices" :key="d.id" :label="d.name" :value="d.id" /></el-select></el-form-item>
        <el-form-item :label="$t('objectTemplatesView.namePrefix')"><el-input v-model="batch.prefix" data-test="tpl-batch-prefix" :aria-label="$t('objectTemplatesView.objectNamePrefix')" maxlength="35" style="width: 160px" /></el-form-item>
        <el-form-item :label="$t('objectTemplatesView.startNumber')"><el-input-number v-model="batch.first" :min="1" :max="99999" :aria-label="$t('objectTemplatesView.startNumber')" /></el-form-item>
        <el-form-item :label="$t('objectTemplatesView.objectCount')"><el-input-number v-model="batch.count" :min="1" :max="100" :aria-label="$t('objectTemplatesView.objectCount')" /></el-form-item>
        <el-form-item :label="$t('objectTemplatesView.startAddress')"><el-input v-model="batch.startAddress" data-test="tpl-start-address" :placeholder="textAddresses ? 'D1000' : '0'" :aria-label="$t('objectTemplatesView.startAddress')" style="width: 140px" /></el-form-item>
        <el-form-item :label="$t('objectTemplatesView.addressSpacing')"><el-input-number v-model="batch.stride" :min="0" :max="65535" :aria-label="$t('objectTemplatesView.addressSpacing')" /></el-form-item>
        <el-form-item :label="$t('objectTemplatesView.reuseExistingTags')"><el-switch v-model="reuseExistingTags" data-test="tpl-reuse-tags" /><span class="muted tiny">{{ $t('objectTemplatesView.reuseExistingTagsHint') }}</span></el-form-item>
      </el-form>
      <el-alert :title="$t('objectTemplatesView.tagsAlarmsDeviceFaceplateCreated')" type="info" :closable="false" />
      <el-alert v-if="createDocumentError" data-test="object-document-error" :title="createDocumentError" type="error" :closable="false" />
      <el-alert v-if="createError" data-test="object-create-error" :title="createError" type="error" :closable="false" />
      <el-alert v-if="createBlockReason" data-test="object-address-error" :title="createBlockReason" type="warning" :closable="false" />
      <el-table :data="createParameters" max-height="230" size="small" :row-class-name="createRowClass">
        <el-table-column prop="name" :label="$t('objectTemplatesView.objectName')" show-overflow-tooltip />
        <el-table-column prop="startAddress" :label="$t('objectTemplatesView.start')" show-overflow-tooltip />
        <el-table-column :label="$t('objectTemplatesView.tagAddress')" show-overflow-tooltip>
          <template #default="{ row }">{{ $t('objectTemplatesView.text2', [row.startAddress, shiftAddress(row.startAddress, maxTagOffset)]) }}</template>
        </el-table-column>
      </el-table>
      <div v-if="createPlan" class="preview-results"><el-alert v-for="(error, i) in createPlan.errors" :key="i" :title="error" type="error" :closable="false" />
        <div v-for="plan in createPlan.plans" :key="plan.name" class="plan-row">
          <strong>{{ plan.name }}</strong>
          <span data-test="tpl-plan-tag-summary">{{ $t('objectTemplatesView.tagCreateReuseSummary', [planTagStats(plan).create, planTagStats(plan).reuse]) }}</span>
          <span class="muted">{{ $t('objectTemplatesView.alarmElementSummary', [plan.alarmCount, plan.panelNodeCount]) }}</span>
          <el-tag :type="plan.canApply ? 'success' : 'danger'">{{ plan.canApply ? $t('objectTemplatesView.canGenerate') : $t('objectTemplatesView.needsCorrection') }}</el-tag>
          <details v-if="planTagStats(plan).reuse" class="reuse-details" data-test="tpl-plan-reuse-details">
            <summary>{{ $t('objectTemplatesView.reusedTagDetails', [planTagStats(plan).reuse]) }}</summary>
            <ul>
              <li v-for="link in reusedTags(plan)" :key="link.key">
                <span class="mono">{{ link.key }}</span>
                <span> → {{ link.tagName }} · #{{ link.tagId }} · {{ link.address }}</span>
                <el-tag v-if="link.writable" size="small" type="warning">{{ $t('objectTemplatesView.writable') }}</el-tag>
              </li>
            </ul>
          </details>
          <p v-for="error in plan.errors" :key="error" class="error">{{ error }}</p>
        </div>
      </div></div>
      <template #footer>
        <el-button :disabled="busy" @click="createGuard.close()">{{ $t('objectTemplatesView.cancel') }}</el-button>
        <el-button :loading="busy" :disabled="!!createBlockReason || !!createDocumentError" @click="previewCreate">{{ $t('objectTemplatesView.previewGeneration') }}</el-button>
        <el-button type="primary" :loading="busy" :disabled="!createPlan?.canApply" @click="applyCreate">{{ $t('objectTemplatesView.confirmGeneration') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="upgradeVisible" :title="$t('objectTemplatesView.previewTemplateUpgrade')" width="1000px" :close-on-click-modal="false">
      <div :inert="busy">
        <div class="toolbar">
          <span>{{ $t('objectTemplatesView.objectsSelected', [upgrading.length]) }}</span>
          <el-select v-model="upgradeVersion" :aria-label="$t('objectTemplatesView.targetVersion')" style="width: 180px">
            <el-option v-for="v in upgradeVersions" :key="v.version" :value="v.version" :label="$t('objectTemplatesView.targetV', [v.version])" />
          </el-select>
          <span class="spacer" />
          <el-button @click="resetResolutions">{{ $t('objectTemplatesView.resetHandlingChoices') }}</el-button>
          <el-button :loading="busy" @click="previewUpgrade">{{ upgradeHadPlan ? $t('objectTemplatesView.previewAgain') : $t('objectTemplatesView.previewUpgrade') }}</el-button>
        </div>
      <el-alert :title="$t('objectTemplatesView.comparesGenerationBaselineFieldConfig')" type="info" :closable="false" />
      <el-alert v-if="upgradeError" data-test="object-upgrade-error" :title="upgradeError" type="error" :closable="false" />
      <el-alert v-if="upgradePendingCount" data-test="object-upgrade-pending-hint" :title="$t('objectTemplatesView.upgradePendingHint')" type="warning" :closable="false" />
      <section v-for="row in upgradeRows" :key="row.instance.id" class="upgrade-plan" :data-test="`object-upgrade-plan-${row.instance.id}`">
        <div class="toolbar"><strong>{{ row.instance.name }} → v{{ upgradeVersion }}</strong><span class="spacer" />
          <el-tag v-if="row.error" type="danger" data-test="object-upgrade-preview-failed">{{ $t('objectTemplatesView.previewFailed') }}</el-tag>
          <el-tag v-else-if="!row.plan" type="info">{{ $t('objectTemplatesView.notVerified') }}</el-tag>
          <el-tag v-else :type="row.plan.canApply ? 'success' : 'warning'">{{ row.plan.canApply ? $t('objectTemplatesView.upgradable') : $t('objectTemplatesView.itemsPending') }}</el-tag>
        </div>
        <el-alert v-if="row.error" :title="row.error" type="error" :closable="false" />
        <template v-else-if="row.plan">
          <el-alert v-for="error in row.plan.errors" :key="error" :title="error" type="error" :closable="false" />
          <div v-for="conflict in row.plan.conflicts" :key="conflict.key" class="conflict">
            <div class="toolbar"><strong>{{ conflictLabel(conflict) }}</strong><span class="spacer" />
              <el-select v-model="resolutions[row.instance.id][conflict.key]" :placeholder="$t('objectTemplatesView.chooseHowHandle')" :aria-label="$t('objectTemplatesView.conflictHandlingMode')" style="width: 270px" @change="markResolutionChanged(row.instance.id)">
                <el-option v-for="choice in conflict.choices" :key="choice" :value="choice" :label="choice === 'keepLocal' ? $t('objectTemplatesView.keepFieldUnlinkRemoval') : $t('objectTemplatesView.adoptTemplateDeleteConfigRemoval')" /></el-select>
            </div>
            <div v-if="[conflict.baseline, conflict.local, conflict.incoming].every(v => v.length <= 120)" class="three-way">
              <div><small>{{ $t('objectTemplatesView.generationBaseline') }}</small><pre>{{ conflict.baseline }}</pre></div>
              <div><small>{{ $t('objectTemplatesView.currentField') }}</small><pre>{{ conflict.local }}</pre></div>
              <div><small>{{ $t('objectTemplatesView.newTemplateVersion') }}</small><pre>{{ conflict.incoming }}</pre></div>
            </div>
            <details v-else>
              <summary>{{ $t('objectTemplatesView.viewThirdPartyContent') }}</summary>
              <div class="three-way">
                <div><small>{{ $t('objectTemplatesView.generationBaseline') }}</small><pre>{{ conflict.baseline }}</pre></div>
                <div><small>{{ $t('objectTemplatesView.currentField') }}</small><pre>{{ conflict.local }}</pre></div>
                <div><small>{{ $t('objectTemplatesView.newTemplateVersion') }}</small><pre>{{ conflict.incoming }}</pre></div>
              </div>
            </details>
          </div>
          <ul class="change-list"><li v-for="(change, i) in row.plan.changes" :key="i">{{ change.key }} · {{ change.detail }}</li></ul>
          <p v-if="!row.plan.changes.length && !row.plan.conflicts.length" class="muted">{{ $t('objectTemplatesView.noConfigChangesNeededOnly') }}</p>
        </template>
      </section></div>
      <template #footer>
        <el-button :disabled="busy" @click="upgradeVisible = false">{{ $t('objectTemplatesView.cancel') }}</el-button>
        <el-button :loading="busy" @click="previewUpgrade">{{ $t('objectTemplatesView.previewAgain') }}</el-button>
        <el-button type="primary" :loading="busy" :disabled="!upgradeReady" data-test="object-upgrade-confirm" @click="applyUpgrade">{{ $t('objectTemplatesView.confirmUpgrade') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { objectTemplateApi } from '../api/objectTemplates'
import type { BatchPlan, Conflict, InstanceParameters, ObjectInstance, ObjectPlan, ObjectPlanTagLink, ObjectTemplateDocument, TemplateDetail, TemplateSummary, UpgradeInput } from '../api/objectTemplates'
import { deviceApi } from '../api'
import { errorMessage } from '../api/http'
import type { Device } from '../types'
import { formatTime } from '../utils'
import { tr } from '../i18n'
import TemplateSafetyNotice from '../components/TemplateSafetyNotice.vue'
import { useEditDialog } from '../composables/useEditDialog'
const router = useRouter(), templates = ref<TemplateSummary[]>([]), instances = ref<ObjectInstance[]>([]), devices = ref<Device[]>([])
const tab = ref('templates'), filterTemplate = ref<number>(), selected = ref<ObjectInstance[]>([]), loading = ref(false), busy = ref(false), loadError = ref(''), actionError = ref('')
const filteredInstances = computed(() => instances.value.filter(i => !filterTemplate.value || i.templateId === filterTemplate.value))
function setSelection(rows: ObjectInstance[]): void { selected.value = rows }
function conflictLabel(conflict: Conflict): string {
  const [kind, member, field] = conflict.key.split('.')
  const fields: Record<string, string> = { Name: tr('objectTemplatesView.name'), DeviceId: tr('objectTemplatesView.collectionDevice'), Address: tr('objectTemplatesView.address'), DataType: tr('objectTemplatesView.dataType'), Area: tr('objectTemplatesView.area'), Unit: tr('objectTemplatesView.unit'), Scale: tr('objectTemplatesView.scale'), Offset: tr('objectTemplatesView.offset'), MinValue: tr('objectTemplatesView.rangeLow'), MaxValue: tr('objectTemplatesView.rangeHigh'), Writable: tr('objectTemplatesView.writable'), Description: tr('objectTemplatesView.description'), ArchiveMode: tr('objectTemplatesView.archiveMode'), Deadband: tr('objectTemplatesView.archiveDeadband'), ArchivePeriodSec: tr('objectTemplatesView.archivePeriod'), TagId: tr('objectTemplatesView.boundTag'), Type: tr('objectTemplatesView.alarmType'), Threshold: tr('objectTemplatesView.threshold'), Level: tr('objectTemplatesView.alarmLevel'), DelaySec: tr('objectTemplatesView.delay'), RecoverDeadband: tr('objectTemplatesView.returnDeadband'), Message: tr('objectTemplatesView.message'), Enabled: tr('objectTemplatesView.enabled') }
  if (kind !== 'tag' && kind !== 'alarm') return conflict.label
  const label = tr('objectTemplatesView.text', [kind === 'tag' ? tr('objectTemplatesView.tags') : tr('objectTemplatesView.alarms'), member])
  return field === '$remove' ? tr('objectTemplatesView.wasRemovedFromTemplateChoose', [label]) : field === '$missing' ? tr('objectTemplatesView.missingLocallyRegenerate', [label]) : `${label} · ${fields[field] ?? field}`
}
const createVisible = ref(false), creatingTemplate = ref<TemplateSummary>(), createVersion = ref(0), createVersions = ref<TemplateDetail['versions']>([]), createDocument = ref<ObjectTemplateDocument>()
const batch = reactive({ deviceId: 0, prefix: tr('objectTemplatesView.device'), first: 1, count: 1, startAddress: '0', stride: 10 })
const reuseExistingTags = ref(false)
// 批量实例化要调前缀、起始号、数量、地址和步长，有时还要先在表格里核对预览。
// 误点遮罩或 Esc 就把这些丢掉，代价是重新算一遍地址，所以关之前问一句。
const createGuard = useEditDialog({ visible: createVisible, saving: busy, snapshot: () => JSON.stringify({ version: createVersion.value, batch }) })
const textAddresses = computed(() => (createDocument.value?.tags ?? []).some(tag => tag.properties.area === 'Address'))
function parseOrigin(text: string): { prefix: string; number: number } | null {
  const match = /^([A-Za-z]*)(\d+)$/.exec(text.trim())
  return match ? { prefix: match[1], number: Number(match[2]) } : null
}
function shiftAddress(text: string, delta: number): string {
  const origin = parseOrigin(text)
  return origin ? `${origin.prefix}${origin.number + delta}` : text
}
const createParameters = computed<InstanceParameters[]>(() => Array.from({ length: Math.min(100, Math.max(0, batch.count || 0)) }, (_, i) => {
  const startAddress = shiftAddress(batch.startAddress, batch.stride * i)
  return { name: `${batch.prefix}${String(batch.first + i).padStart(2, '0')}`, deviceId: batch.deviceId, baseAddress: parseOrigin(startAddress)?.number ?? 0, startAddress }
}))
const maxTagOffset = computed(() => (createDocument.value?.tags ?? []).reduce((max, tag) => Math.max(max, Number(tag.addressOffset) || 0), 0))
function addressOverflow(start: string): boolean {
  const origin = parseOrigin(start)
  if (!origin || origin.number < 0 || origin.number > 65535 || origin.number + maxTagOffset.value > 65535) return true
  if (textAddresses.value && !origin.prefix) return true
  if (!textAddresses.value && origin.prefix) return true
  return false
}
function nameInvalid(name: string): boolean { return name.length === 0 || name.length > 40 || name !== name.trim() }
const createBlockReason = computed(() => {
  if (!batch.deviceId) return tr('objectTemplatesView.noDevice')
  if (!createParameters.value.length) return tr('objectTemplatesView.batchEmpty')
  if (createParameters.value.some(p => addressOverflow(p.startAddress || ''))) return tr('objectTemplatesView.addressOverflow', [maxTagOffset.value])
  if (createParameters.value.some(p => nameInvalid(p.name))) return tr('objectTemplatesView.nameLength')
  return ''
})
function createRowClass({ row }: { row: InstanceParameters }): string { return addressOverflow(row.startAddress || '') || nameInvalid(row.name) ? 'address-bad' : '' }
function planTagStats(plan: ObjectPlan): { create: number; reuse: number } {
  const links = plan.tagLinks ?? []
  return { create: links.filter(link => link.status === 'create').length, reuse: links.filter(link => link.status === 'reuse').length }
}
function reusedTags(plan: ObjectPlan): ObjectPlanTagLink[] { return (plan.tagLinks ?? []).filter(link => link.status === 'reuse') }
const createPlan = ref<BatchPlan>(), reviewedCreate = ref<InstanceParameters[]>([]), createError = ref(''), createDocumentError = ref('')
watch([createParameters, createVersion, reuseExistingTags], () => { createPlan.value = undefined; createError.value = '' })
const upgradeVisible = ref(false), upgrading = ref<ObjectInstance[]>([]), upgradeVersion = ref(0), upgradeVersions = ref<TemplateDetail['versions']>([])
interface UpgradePreviewState { plan?: ObjectPlan; error?: string }
const upgradeStates = reactive<Record<number, UpgradePreviewState>>({})
const upgradeRows = computed(() => upgrading.value.map(instance => ({ instance, plan: upgradeStates[instance.id]?.plan, error: upgradeStates[instance.id]?.error })))
const upgradePendingCount = computed(() => upgrading.value.filter(row => !upgradeStates[row.id]?.plan).length)

const upgradeHadPlan = ref(false)
const upgradeStale = ref(false)
const upgradeReady = computed(() => !upgradeStale.value && upgrading.value.length > 0 && upgrading.value.every(row => !!upgradeStates[row.id]?.plan?.canApply))
const resolutions = reactive<Record<number, Record<string, string>>>({}), upgradeError = ref('')
watch(upgradeVersion, () => {
  upgradeError.value = ''; upgradeStale.value = true; upgradeHadPlan.value = false
  for (const row of upgrading.value) { resolutions[row.id] = {}; upgradeStates[row.id] = {} }
})
async function load(): Promise<void> {
  loading.value = true
  try {
    ;[templates.value, instances.value, devices.value] = await Promise.all([objectTemplateApi.list(), objectTemplateApi.instances(), deviceApi.list()])
    loadError.value = ''
  } catch (e) {
    loadError.value = errorMessage(e, tr('objectTemplatesView.actionFailed'))
  } finally { loading.value = false }
}
async function createTemplate(): Promise<void> {
  let name = ''
  try { name = (await ElMessageBox.prompt(tr('objectTemplatesView.enterDeviceTemplateNameStarts'), tr('objectTemplatesView.newTemplate'), { inputValue: tr('objectTemplatesView.pumpTemplate'), inputValidator: (v: string) => !!v?.trim() && v.trim().length <= 100 || tr('objectTemplatesView.enter1100Characters') })).value }
  catch { return }
  actionError.value = ''
  try { const created = await objectTemplateApi.create(name, await objectTemplateApi.pump()); actionError.value = ''; await router.push(`/config/object-templates/${created.id}`) }
  catch (e) { actionError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')) }
}
async function createTestBenchTemplate(): Promise<void> {
  let name = ''
  try { name = (await ElMessageBox.prompt(tr('objectTemplatesView.enterTestBenchTemplateName'), tr('objectTemplatesView.newTestBenchTemplate'), { inputValue: tr('objectTemplatesView.testBenchTemplate'), inputValidator: (v: string) => !!v?.trim() && v.trim().length <= 100 || tr('objectTemplatesView.enter1100Characters') })).value }
  catch { return }
  actionError.value = ''
  try { const created = await objectTemplateApi.create(name, await objectTemplateApi.testBench()); actionError.value = ''; await router.push(`/config/object-templates/${created.id}`) }
  catch (e) { actionError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')) }
}
async function deleteTemplate(template: TemplateSummary): Promise<void> {
  try { await ElMessageBox.confirm(tr('objectTemplatesView.deleteTemplateItsPublishHistory', [template.name]), tr('objectTemplatesView.deleteTemplate'), { type: 'warning' }) }
  catch { return }
  actionError.value = ''
  try { await objectTemplateApi.remove(template.id, template.revision); actionError.value = ''; await load() }
  catch (e) { actionError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')) }
}
type AreaFamily = 'modbus' | 's7' | 'opc' | 'text'
function areaFamily(area: string): AreaFamily {
  if (area === 'OpcNode') return 'opc'
  if (['DataBlock', 'Memory', 'Input', 'Output'].includes(area)) return 's7'
  if (['Coil', 'DiscreteInput', 'HoldingRegister', 'InputRegister'].includes(area)) return 'modbus'
  return 'text'
}
function protocolFamily(protocol: string): AreaFamily {
  if (protocol.startsWith('Opc')) return 'opc'
  if (protocol.startsWith('S7')) return 's7'
  if (protocol.startsWith('Modbus')) return 'modbus'
  return 'text'
}
// 默认选与模板测点区域兼容的设备，避免一打开弹窗就满屏“区域与设备协议不匹配”。
function preferredDeviceId(): number {
  const families = new Set((createDocument.value?.tags ?? []).map(tag => areaFamily(tag.properties.area)))
  const compatible = devices.value.find(device => families.has(protocolFamily(device.protocol)))
  return compatible?.id ?? devices.value[0]?.id ?? 0
}
async function openCreate(template: TemplateSummary): Promise<void> {
  actionError.value = ''
  try {
    const detail = await objectTemplateApi.get(template.id)
    createVersions.value = detail.versions
    creatingTemplate.value = template
    createVersion.value = template.latestVersion
    await loadCreateDocument()
    // 每次打开都从默认参数开始：上一轮取消掉的地址/数量如果留着，容易被当成模板自带的默认值。
    Object.assign(batch, { prefix: tr('objectTemplatesView.device'), first: 1, count: 1, startAddress: '0', stride: 10 })
    batch.deviceId = preferredDeviceId()
    createPlan.value = undefined
    createError.value = ''
    createVisible.value = true
  } catch (e) { actionError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')) }
}
let documentLoad = 0
async function loadCreateDocument(): Promise<void> {
  if (!creatingTemplate.value || !createVersion.value) return
  const load = ++documentLoad, id = creatingTemplate.value.id, version = createVersion.value
  try {
    const document = (await objectTemplateApi.version(id, version)).document
    if (load === documentLoad) { createDocument.value = document; createDocumentError.value = '' }
  } catch (e) {
    if (load !== documentLoad) return
    createDocument.value = undefined
    createDocumentError.value = errorMessage(e, tr('objectTemplatesView.actionFailed'))
  }
}
async function previewCreate(): Promise<void> {
  if (!creatingTemplate.value || busy.value || createBlockReason.value || createDocumentError.value) return
  busy.value = true; createError.value = ''; const parameters = JSON.parse(JSON.stringify(createParameters.value)), version = createVersion.value
  try { const result = await objectTemplateApi.previewCreate(creatingTemplate.value.id, version, parameters, reuseExistingTags.value); createPlan.value = result; reviewedCreate.value = parameters; createError.value = '' }
  catch (e) { createError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')); createPlan.value = undefined } finally { busy.value = false }
}
async function applyCreate(): Promise<void> {
  if (!creatingTemplate.value || !createPlan.value?.canApply || busy.value) return
  busy.value = true; createError.value = ''
  try { const result = await objectTemplateApi.instantiate(creatingTemplate.value.id, createVersion.value, reviewedCreate.value, reuseExistingTags.value); ElMessage.success(tr('objectTemplatesView.generatedObjectsDeviceFaceplatesAwait', [result.length])); createVisible.value = false; tab.value = 'instances'; await load() }
  catch (e) { createError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')) } finally { busy.value = false }
}
async function openUpgrade(rows: ObjectInstance[]): Promise<void> {
  if (new Set(rows.map(r => r.templateId)).size !== 1) { actionError.value = tr('objectTemplatesView.selectObjectsSameTemplateEach'); return }
  actionError.value = ''
  try {
    const template = await objectTemplateApi.get(rows[0].templateId)
    upgradeVersions.value = template.versions.filter(v => rows.every(r => v.version > r.appliedVersion))
    if (!upgradeVersions.value.length) { actionError.value = tr('objectTemplatesView.selectedObjectsAlreadyUseLatest'); return }
    upgrading.value = [...rows]
    for (const row of rows) { resolutions[row.id] = {}; upgradeStates[row.id] = {} }
    upgradeVersion.value = upgradeVersions.value[0].version; upgradeError.value = ''; upgradeStale.value = true; upgradeHadPlan.value = false; upgradeVisible.value = true
  } catch (e) { actionError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')) }
}
async function previewUpgrade(): Promise<void> {
  if (busy.value) return
  const version = upgradeVersion.value
  const pending = upgrading.value.filter(row => !upgradeStates[row.id]?.plan)
  const targets = pending.length ? pending : [...upgrading.value]
  if (!version || !targets.length) return
  busy.value = true; upgradeError.value = ''
  try {
    const results = await Promise.allSettled(targets.map(row => objectTemplateApi.previewUpgrade(row, version, resolutions[row.id])))
    if (version !== upgradeVersion.value) return
    results.forEach((result, index) => {
      const row = targets[index]!
      upgradeStates[row.id] = result.status === 'fulfilled'
        ? { plan: result.value }
        : { error: errorMessage(result.reason, tr('objectTemplatesView.previewUpgradeFailed')) }
    })
    const failed = results.find(result => result.status === 'rejected')
    upgradeError.value = failed?.status === 'rejected'
      ? errorMessage(failed.reason, tr('objectTemplatesView.previewUpgradeFailed'))
      : ''
    if (results.some(result => result.status === 'fulfilled')) upgradeHadPlan.value = true
    upgradeStale.value = upgradePendingCount.value > 0
  } finally { busy.value = false }
}
function markResolutionChanged(instanceId: number): void {
  upgradeStale.value = true
  const state = upgradeStates[instanceId]
  if (state) delete state.plan
}
async function resetResolutions(): Promise<void> {
  upgradeStale.value = true
  for (const row of upgrading.value) { resolutions[row.id] = {}; upgradeStates[row.id] = {} }
  await previewUpgrade()
}
async function applyUpgrade(): Promise<void> {
  if (busy.value || !upgradeReady.value) return
  const items: UpgradeInput[] = []
  for (const row of upgrading.value) {
    const plan = upgradeStates[row.id]?.plan
    if (!plan?.instanceId) return
    items.push({ id: plan.instanceId, version: plan.version, revision: plan.revision, expectedState: plan.state, resolutions: resolutions[row.id] ?? {} })
  }
  busy.value = true; upgradeError.value = ''
  try {
    await objectTemplateApi.upgrade(items)
    ElMessage.success(tr('objectTemplatesView.objectTemplateUpgradedFaceplateWas'))
    upgradeVisible.value = false; selected.value = []; await load()
  } catch (e) {
    upgradeError.value = errorMessage(e, tr('objectTemplatesView.actionFailed'))
    upgradeStale.value = true
  } finally { busy.value = false }
}
async function detach(instance: ObjectInstance): Promise<void> {
  try { await ElMessageBox.confirm(tr('objectTemplatesView.unlinkFromItsTemplateTags', [instance.name]), tr('objectTemplatesView.unlinkTemplate'), { type: 'warning' }) }
  catch { return }
  actionError.value = ''
  try { await objectTemplateApi.detach(instance.id, instance.revision); actionError.value = ''; await load() }
  catch (e) { actionError.value = errorMessage(e, tr('objectTemplatesView.actionFailed')) }
}
onMounted(load)
</script>
<style scoped>
.template-cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(360px, 1fr)); gap: 18px; }.template-card { border: 1px solid var(--scada-border); background: var(--scada-panel); border-radius: 10px; padding: 22px; }
.card-top { display: flex; align-items: center; justify-content: space-between; }.template-icon { font-size: 36px; color: var(--scada-primary); }.template-card p { font-size: 12px; }
.preview-results, .upgrade-plan { margin-top: 20px; }.plan-row { border-bottom: 1px solid var(--scada-border); padding: 8px; display: flex; align-items: center; gap: 20px; flex-wrap: wrap; }.error { color: var(--scada-danger); width: 100%; margin: 4px 0; }
.conflict { padding: 14px; margin-top: 10px; background: var(--el-color-warning-light-9); border: 1px solid var(--el-color-warning-light-5); border-radius: 6px; }.three-way { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px; }.three-way pre { max-height: 160px; overflow: auto; white-space: pre-wrap; word-break: break-all; font-size: 11px; background: var(--scada-panel-muted); padding: 8px; }
.upgrade-plan { border-top: 1px solid var(--scada-border); padding-top: 14px; }.change-list { font-size: 12px; color: var(--scada-text-muted); line-height: 1.9; }summary { cursor: pointer; color: var(--scada-warning); font-size: 12px; }.object-library :deep(.el-alert) { margin: 8px 0; }
.object-library :deep(.address-bad) { --el-table-tr-bg-color: var(--el-color-warning-light-9); }
</style>
