<template>
  <div class="page template-editor" v-loading="loading">
    <div class="toolbar" :inert="busy"><el-button @click="router.push('/config/object-templates')">{{ $t('objectTemplateEditorView.templates') }}</el-button>
      <el-input v-model="name" :aria-label="$t('objectTemplateEditorView.templateName')" maxlength="100" style="width: 240px" />
      <el-tag :class="{ 'tag-quiet': !dirty }" :type="dirty ? 'warning' : undefined">{{ dirty ? $t('objectTemplateEditorView.unsaved') : $t('objectTemplateEditorView.saved') }}</el-tag>
      <span class="muted">{{ $t('objectTemplateEditorView.draftRLatestPublished', [revision, latestVersion ? `v${latestVersion}` : $t('objectTemplateEditorView.none')]) }}</span><span class="spacer" />
      <el-button @click="validate">{{ $t('objectTemplateEditorView.validateTemplate') }}</el-button><el-button @click="save">{{ $t('objectTemplateEditorView.saveTemplate') }}</el-button><el-button type="primary" @click="publish">{{ $t('objectTemplateEditorView.publishNewVersion') }}</el-button>
    </div>
    <el-alert v-if="loadError" type="error" :title="loadError" :closable="false" />
    <el-button v-if="loadError && validId" class="mt" data-test="template-editor-retry" @click="load()">{{ $t('common.retry') }}</el-button>
    <el-alert v-if="actionError" type="error" :title="actionError" :closable="false" show-icon data-test="template-editor-error" />
    <template v-if="definition">
      <el-alert :title="$t('objectTemplateEditorView.tagLogicalKeysMatchAcross')" type="info" :closable="false" />
      <div :inert="busy">
      <el-tabs v-model="tab">
        <el-tab-pane :label="$t('objectTemplateEditorView.tagDefinitions')" name="tags">
          <div class="toolbar"><span>{{ $t('objectTemplateEditorView.addressInstanceBaseRelativeOffset') }}</span><span class="spacer" /><el-button @click="addTag">{{ $t('objectTemplateEditorView.addTemplateTag') }}</el-button></div>
          <el-table :data="definition.tags" border size="small">
            <el-table-column :label="$t('objectTemplateEditorView.logicalKey')" width="145"><template #default="{ row }"><el-input v-model="row.key" :aria-label="$t('objectTemplateEditorView.tagLogicalKey')" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.name')" width="140"><template #default="{ row }"><el-input v-model="row.properties.name" :aria-label="$t('objectTemplateEditorView.templateTagName')" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.direction')" width="120">
              <template #default="{ row }">
                <el-select v-model="row.direction" clearable :placeholder="$t('objectTemplateEditorView.auto')">
                  <el-option :label="$t('objectTemplateEditorView.directionRead')" value="read" />
                  <el-option :label="$t('objectTemplateEditorView.directionWrite')" value="write" />
                  <el-option :label="$t('objectTemplateEditorView.directionReadWrite')" value="readwrite" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.required')" width="80"><template #default="{ row }"><el-switch v-model="row.required" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.aliases')" width="190">
              <template #default="{ row }"><el-select v-model="row.aliases" multiple filterable allow-create default-first-option style="width: 100%"><el-option v-for="alias in row.aliases ?? []" :key="alias" :label="alias" :value="alias" /></el-select></template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.area')" width="155">
              <template #default="{ row }">
                <el-select v-model="row.properties.area" @change="areaChanged(row)">
                  <el-option v-for="(label, value) in areas" :key="value" :label="label" :value="value" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.offset2')" width="105"><template #default="{ row }"><el-input-number v-model="row.addressOffset" :min="0" :max="65535" :controls="false" style="width: 85px" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.nodeId')" width="260">
              <template #default="{ row }">
                <el-input
                  v-if="row.properties.area === 'OpcNode' || row.properties.area === 'Address'" v-model="row.properties.nodeId"
                  :placeholder="row.properties.area === 'Address' ? $t('objectTemplateEditorView.softElementPlaceholder') : $t('objectTemplateEditorView.supportsInstanceAddress')" />
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.type')" width="120">
              <template #default="{ row }">
                <el-select v-model="row.properties.dataType" @change="typeChanged(row)">
                  <el-option v-for="type in dataTypes" :key="type" :value="type" :label="dataTypeLabels[type] ?? type" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.textLength')" width="90">
              <template #default="{ row }">
                <el-input-number v-if="row.properties.dataType === 'String'" v-model="row.properties.textLength" :min="1" :max="254" :controls="false" style="width: 70px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.s7Db')" width="95"><template #default="{ row }"><el-input-number v-if="row.properties.area === 'DataBlock'" v-model="row.properties.dbNumber" :min="1" :max="65535" :controls="false" style="width: 75px" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.s7Bit')" width="85">
              <template #default="{ row }">
                <el-input-number
                  v-if="['DataBlock', 'Memory', 'Input', 'Output'].includes(row.properties.area) && row.properties.dataType === 'Bool'"
                  v-model="row.properties.bitOffset" :min="0" :max="7" :controls="false" style="width: 65px" />
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.unit')" width="85"><template #default="{ row }"><el-input v-if="!['Bool', 'String'].includes(row.properties.dataType)" v-model="row.properties.unit" maxlength="32" /><span v-else class="muted">—</span></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.scale')" width="100">
              <template #default="{ row }">
                <el-input-number v-if="!['Bool', 'String'].includes(row.properties.dataType)" v-model="row.properties.scale" :controls="false" style="width: 80px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.offset')" width="100">
              <template #default="{ row }">
                <el-input-number v-if="!['Bool', 'String'].includes(row.properties.dataType)" v-model="row.properties.offset" :controls="false" style="width: 80px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.lowLimit')" width="95">
              <template #default="{ row }">
                <el-input-number v-if="!['Bool', 'String'].includes(row.properties.dataType)" v-model="row.properties.minValue" :controls="false" style="width: 75px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.highLimit')" width="95">
              <template #default="{ row }">
                <el-input-number v-if="!['Bool', 'String'].includes(row.properties.dataType)" v-model="row.properties.maxValue" :controls="false" style="width: 75px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.writable')" width="65"><template #default="{ row }"><el-switch v-if="!readOnlyAreas.includes(row.properties.area)" v-model="row.properties.writable" /><span v-else class="muted">—</span></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.archive')" width="120">
              <template #default="{ row }">
                <el-select v-model="row.properties.archiveMode">
                  <el-option :label="$t('objectTemplateEditorView.noArchiving')" value="None" />
                  <el-option :label="$t('objectTemplateEditorView.storeChange')" value="OnChange" />
                  <el-option :label="$t('objectTemplateEditorView.periodicStorage')" value="Periodic" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.archiveDeadband')" width="110">
              <template #default="{ row }">
                <el-input-number
                  v-if="!['Bool', 'String'].includes(row.properties.dataType) && row.properties.archiveMode !== 'None'"
                  v-model="row.properties.deadband" :min="0" :controls="false" style="width: 85px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.archiveSeconds')" width="110">
              <template #default="{ row }">
                <el-input-number
                  v-if="!['Bool', 'String'].includes(row.properties.dataType) && row.properties.archiveMode === 'Periodic'"
                  v-model="row.properties.archivePeriodSec" :min="1" :controls="false" style="width: 85px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.description')" min-width="170"><template #default="{ row }"><el-input v-model="row.properties.description" maxlength="500" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.actions')" width="70" fixed="right"><template #default="{ $index }"><el-button type="danger" link @click="definition!.tags.splice($index, 1)">{{ $t('objectTemplateEditorView.remove') }}</el-button></template></el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane :label="$t('objectTemplateEditorView.alarmDefinitions')" name="alarms">
          <div class="toolbar"><span>{{ $t('objectTemplateEditorView.alarmBoundTemplateTagLogical') }}</span><span class="spacer" /><el-button @click="addAlarm">{{ $t('objectTemplateEditorView.addTemplateAlarm') }}</el-button></div>
          <el-table :data="definition.alarms" border size="small">
            <el-table-column :label="$t('objectTemplateEditorView.logicalKey')" width="135"><template #default="{ row }"><el-input v-model="row.key" :aria-label="$t('objectTemplateEditorView.alarmLogicalKey')" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.tags')" min-width="160">
              <template #default="{ row }">
                <el-select v-model="row.tagKey">
                  <el-option v-for="t in definition!.tags" :key="t.key" :label="`${t.properties.name} (${t.key})`" :value="t.key" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.type')" width="135"><template #default="{ row }"><el-select v-model="row.properties.type"><el-option v-for="(label, value) in alarmTypes" :key="value" :label="label" :value="value" /></el-select></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.activeWhen')" width="120">
              <template #default="{ row }">
                <el-select v-if="row.properties.type === 'Discrete'" v-model="row.properties.activeWhen">
                  <el-option v-for="(label, value) in activeWhenLabels" :key="value" :label="label" :value="value" />
                </el-select>
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.threshold')" width="120">
              <template #default="{ row }">
                <el-input-number v-if="isLevelAlarm(row.properties.type)" v-model="row.properties.threshold" :controls="false" style="width: 100px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.level')" width="120"><template #default="{ row }"><el-select v-model="row.properties.level"><el-option v-for="(label, value) in levels" :key="value" :label="label" :value="value" /></el-select></template></el-table-column>
            <el-table-column :label="$t('alarmRulesView.alarmCategory')" width="110">
              <template #default="{ row }">
                <el-select v-model="row.properties.category">
                  <el-option v-for="(label, value) in alarmCategoryLabels" :key="value" :label="label" :value="value" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column :label="$t('alarmRulesView.consequence')" width="105">
              <template #default="{ row }">
                <el-select v-model="row.properties.consequence">
                  <el-option v-for="(label, value) in alarmConsequenceLabels" :key="value" :label="label" :value="value" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column :label="$t('alarmRulesView.allowedResponseTimeS')" width="115"><template #default="{ row }"><el-input-number v-model="row.properties.responseTimeSec" :min="0" :max="86400" :controls="false" style="width: 95px" /></template></el-table-column>
            <el-table-column :label="$t('alarmRulesView.automaticPriority')" width="90"><template #default="{ row }"><el-switch v-model="row.properties.autoPriority" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.delayS')" width="120">
              <template #default="{ row }">
                <el-input-number
                  v-if="showsAlarmTiming(row.properties.type, row.properties.activeWhen)" v-model="row.properties.delaySec" :min="0"
                  :controls="false" style="width: 95px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.returnDeadband')" width="120">
              <template #default="{ row }">
                <el-input-number v-if="isLevelAlarm(row.properties.type)" v-model="row.properties.recoverDeadband" :min="0" :controls="false" style="width: 95px" />
                <span v-else class="muted">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.message')" min-width="200"><template #default="{ row }"><el-input v-model="row.properties.message" maxlength="500" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.enable')" width="70"><template #default="{ row }"><el-switch v-model="row.properties.enabled" /></template></el-table-column>
            <el-table-column :label="$t('objectTemplateEditorView.actions')" width="70"><template #default="{ $index }"><el-button type="danger" link @click="definition!.alarms.splice($index, 1)">{{ $t('objectTemplateEditorView.remove') }}</el-button></template></el-table-column>
          </el-table>
        </el-tab-pane>
        <el-tab-pane :label="$t('objectTemplateEditorView.faceplateTemplate')" name="panel" lazy>
          <ScreenDesignerView v-if="tab === 'panel'" :key="editorKey" embedded :disabled="busy" :model-value="editorDocument" :binding-tags="editorTags" @update:model-value="acceptPanel" @save="save" />
        </el-tab-pane>
        <el-tab-pane :label="$t('objectTemplateEditorView.publishHistory')" name="versions">
          <el-table :data="versions">
            <el-table-column prop="version" :label="$t('objectTemplateEditorView.publishedVersion')" show-overflow-tooltip />
            <el-table-column :label="$t('objectTemplateEditorView.time')" show-overflow-tooltip>
              <template #default="{ row }">{{ formatTime(row.createdTs) }}</template>
            </el-table-column>
            <el-table-column prop="createdBy" :label="$t('objectTemplateEditorView.publishedBy')" show-overflow-tooltip />
            <el-table-column :label="$t('objectTemplateEditorView.actions')"><template #default="{ row }"><el-button link type="primary" @click="viewVersion(row.version)">{{ $t('objectTemplateEditorView.viewVersion') }}</el-button></template></el-table-column></el-table>
        </el-tab-pane>
      </el-tabs>
      </div>
    </template>
    <el-dialog v-model="issuesVisible" :title="$t('objectTemplateEditorView.templateValidation')" width="640px" data-test="template-editor-issues">
      <el-alert v-if="issuesError" type="error" :title="issuesError" :closable="false" show-icon data-test="template-editor-issues-error" />
      <template v-else><el-result v-if="!issues.length" icon="success" :title="$t('objectTemplateEditorView.validationPassed')" /><ul v-else><li v-for="(issue, index) in issues" :key="index">{{ issue }}</li></ul></template></el-dialog>
    <el-dialog v-model="historyVisible" :title="$t('objectTemplateEditorView.publishedVersionV', [historyVersion])" width="80%" destroy-on-close data-test="template-version-dialog">
      <el-alert v-if="historyError" type="error" :title="historyError" :closable="false" show-icon data-test="template-version-error" />
      <template v-else-if="historyDoc">
        <p>{{ $t('objectTemplateEditorView.tagsAlarmsSnapshotCannotModified', [historyDoc.tags.length, historyDoc.alarms.length]) }}</p>
        <el-table :data="historyDoc.tags" data-test="template-version-tags">
          <el-table-column prop="key" :label="$t('objectTemplateEditorView.logicalKey')" show-overflow-tooltip />
          <el-table-column prop="properties.name" :label="$t('objectTemplateEditorView.name')" show-overflow-tooltip />
          <el-table-column prop="addressOffset" :label="$t('objectTemplateEditorView.offset2')" show-overflow-tooltip />
          <el-table-column :label="$t('objectTemplateEditorView.type')" show-overflow-tooltip>
            <template #default="{ row }">{{ dataTypeLabels[row.properties.dataType] ?? row.properties.dataType }}</template>
          </el-table-column>
        </el-table>
        <div class="history-preview"><ScreenCanvas :document="historyDoc.panel" editing :zoom=".6" /></div></template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { objectTemplateApi } from '../api/objectTemplates'
import type { ObjectTemplateDocument, TemplateDetail } from '../api/objectTemplates'
import type { ScreenDocument } from '../screens/model'
import type { Tag } from '../types'
import ScreenDesignerView from './ScreenDesignerView.vue'
import ScreenCanvas from '../components/ScreenCanvas.vue'
import { errorMessage } from '../api/http'
import { activeWhenLabels, alarmCategoryLabels, alarmConsequenceLabels, dataTypeLabels, formatTime } from '../utils'
import { tr } from '../i18n'
const route = useRoute(), router = useRouter(), id = Number(route.params.id), validId = Number.isFinite(id) && id > 0
const loading = ref(true), loadError = ref(''), actionError = ref(''), busy = ref(false), name = ref(''), revision = ref(0), latestVersion = ref(0)
const definition = ref<ObjectTemplateDocument>(), versions = ref<TemplateDetail['versions']>([]), tab = ref('tags'), editorKey = ref(0)
const saved = ref(''), issues = ref<string[]>([]), issuesError = ref(''), issuesVisible = ref(false), historyVisible = ref(false), historyDoc = ref<ObjectTemplateDocument>(), historyError = ref(''), historyVersion = ref(0)
let disposed = false
const areas = { Coil: tr('objectTemplateEditorView.coil'), DiscreteInput: tr('objectTemplateEditorView.discreteInput'), HoldingRegister: tr('objectTemplateEditorView.holdingRegister'), InputRegister: tr('objectTemplateEditorView.inputRegister'), DataBlock: 'S7 DB', Memory: 'S7 M', Input: 'S7 I', Output: 'S7 Q', OpcNode: tr('objectTemplateEditorView.opcUaNodes'), Address: tr('objectTemplateEditorView.softElementArea') }
// 只读区域不允许设为可写，切换区域时自动关闭。
const readOnlyAreas = ['DiscreteInput', 'InputRegister', 'Input']
function areaChanged(row: { properties: { area: string; writable: boolean } }): void { if (readOnlyAreas.includes(row.properties.area)) row.properties.writable = false }
const dataTypes = ['Bool', 'Int16', 'UInt16', 'Int32', 'UInt32', 'Float', 'Double', 'String']
function typeChanged(row: { properties: { dataType: string; bitOffset: number; textLength: number; scale: number; offset: number; minValue: number | null; maxValue: number | null } }): void {
  row.properties.bitOffset = 0
  if (row.properties.dataType === 'String') {
    if (!row.properties.textLength) row.properties.textLength = 32
    row.properties.scale = 1; row.properties.offset = 0; row.properties.minValue = null; row.properties.maxValue = null
  } else {
    row.properties.textLength = 0
  }
}
const alarmTypes = { High: tr('objectTemplateEditorView.highLimit2'), HighHigh: tr('objectTemplateEditorView.highHighLimit'), Low: tr('objectTemplateEditorView.lowLimit2'), LowLow: tr('objectTemplateEditorView.lowLowLimit'), StateChange: tr('objectTemplateEditorView.stateChange'), Discrete: tr('objectTemplateEditorView.discrete') }, levels = { Info: tr('objectTemplateEditorView.hint'), Warning: tr('objectTemplateEditorView.warning'), Critical: tr('objectTemplateEditorView.critical') }
const levelAlarmTypes = ['High', 'HighHigh', 'Low', 'LowLow']
function isLevelAlarm(type: string): boolean { return levelAlarmTypes.includes(type) }
function showsAlarmTiming(type: string, activeWhen?: string): boolean { return isLevelAlarm(type) || (type === 'Discrete' && (activeWhen ?? 'On') !== 'Change') }
const snapshot = () => JSON.stringify({ name: name.value, document: definition.value })
const dirty = computed(() => !!saved.value && snapshot() !== saved.value)
const keyIds = new Map<string, number>()
function keyId(key: string): number { if (!keyIds.has(key)) keyIds.set(key, keyIds.size + 1); return keyIds.get(key)! }
const editorTags = computed<Tag[]>(() => definition.value?.tags.map(t => ({ ...t.properties, id: keyId(t.key), name: `${t.properties.name} (${t.key})` })) ?? [])
function logicalKey(id: number | null | undefined, reverse: Map<number, string>): string | undefined {
  return id && reverse.has(id) ? reverse.get(id) : undefined
}
const editorDocument = computed<ScreenDocument>(() => {
  const doc = JSON.parse(JSON.stringify(definition.value!.panel)) as ScreenDocument
  for (const n of doc.nodes) {
    const key = n.bind || definition.value!.bindings[n.id]
    n.tagId = key ? keyId(key) : null
    n.bind = null
    n.alarmTagId = n.alarmBind ? keyId(n.alarmBind) : null
    n.alarmBind = null
    const actionKey = n.action.bind || definition.value!.actionBindings[n.id]
    n.action.tagId = actionKey ? keyId(actionKey) : null
    n.action.bind = null
    if (n.animationBind && n.animation) { n.animation.tagId = keyId(n.animationBind); n.animationBind = null }
    if (n.tagBinds?.length) { n.tags = n.tagBinds.map(bind => keyId(bind)); n.tagBinds = null }
    n.commands = n.commands?.map(command => ({ ...command, tagId: command.bind ? keyId(command.bind) : command.tagId, bind: null }))
  }
  return doc
})
function acceptPanel(doc: ScreenDocument): void {
  const reverse = new Map([...keyIds].map(([key, value]) => [value, key])), bindings: Record<string, string> = {}, actions: Record<string, string> = {}
  for (const node of doc.nodes) {
    const key = logicalKey(node.tagId, reverse)
    if (key) bindings[node.id] = key
    node.bind = key ?? null
    node.tagId = null
    node.alarmBind = logicalKey(node.alarmTagId, reverse) ?? null
    node.alarmTagId = null
    if (node.action.type === 'command') {
      const actionKey = logicalKey(node.action.tagId, reverse)
      if (actionKey) actions[node.id] = actionKey
      node.action.bind = actionKey ?? null
    }
    node.action.tagId = null
    if (node.animation) {
      node.animationBind = logicalKey(node.animation.tagId, reverse) ?? null
      node.animation.tagId = null
    }
    if (node.tags?.length) node.tagBinds = node.tags.flatMap(id => { const bound = logicalKey(id, reverse); return bound ? [bound] : [] })
    else node.tagBinds = null
    node.tags = null
    node.commands = node.commands?.map(command => ({ ...command, bind: logicalKey(command.tagId, reverse) ?? null, tagId: null }))
  }
  definition.value!.panel = doc; definition.value!.bindings = bindings; definition.value!.actionBindings = actions
}
function addTag(): void { definition.value!.tags.push({ key: `tag${definition.value!.tags.length + 1}`, addressOffset: 0, direction: '', required: true, aliases: [], properties: { id: 0, deviceId: 1, kind: 'Physical', expression: '', calculationEnabled: true, calculationIntervalMs: 1000, inputMaxAgeMs: 15000, calculationRevision: 1, name: tr('objectTemplateEditorView.newTag'), area: 'HoldingRegister', address: 0, dbNumber: 1, bitOffset: 0, nodeId: '', dataType: 'Float', textLength: 0, scale: 1, offset: 0, unit: '', writable: false, archiveMode: 'OnChange', deadband: 0, archivePeriodSec: 600, minValue: 0, maxValue: 100 } }) }
function addAlarm(): void { definition.value!.alarms.push({ key: `alarm${definition.value!.alarms.length + 1}`, tagKey: definition.value!.tags[0]?.key ?? '', properties: { id: 0, tagId: 1, type: 'High', activeWhen: 'On', threshold: 100, level: 'Warning', category: 'Process', consequence: 'Major', responseTimeSec: 600, autoPriority: false, delaySec: 0, recoverDeadband: 1, enabled: true, message: '' } }) }
function structuredErrors(e: unknown): string[] | null {
  const errors = (e as { response?: { data?: { errors?: string[] } } }).response?.data?.errors
  return errors?.length ? errors : null
}
function showIssues(list: string[]): void { issues.value = list; issuesError.value = ''; issuesVisible.value = true }
async function save(): Promise<boolean> {
  if (!definition.value || busy.value) return false
  busy.value = true; actionError.value = ''; const sent = snapshot()
  try { const payload = JSON.parse(sent); const result = await objectTemplateApi.save(id, payload.name, revision.value, payload.document); revision.value = result.revision; saved.value = sent; actionError.value = ''; ElMessage.success(tr('objectTemplateEditorView.templateDraftSaved')); return true }
  catch (e) { const errors = structuredErrors(e); if (errors) showIssues(errors); else actionError.value = errorMessage(e, tr('objectTemplateEditorView.actionFailed')); return false }
  finally { busy.value = false }
}
async function validate(): Promise<void> {
  try { issues.value = await objectTemplateApi.validate(definition.value!); issuesError.value = ''; issuesVisible.value = true }
  catch (e) { const errors = structuredErrors(e); if (errors) showIssues(errors); else { issues.value = []; issuesError.value = errorMessage(e, tr('objectTemplateEditorView.validateFailed')); issuesVisible.value = true } }
}
async function publish(): Promise<void> {
  if (busy.value || dirty.value && !await save()) return
  busy.value = true; actionError.value = ''
  try { const result = await objectTemplateApi.publish(id, revision.value); revision.value = result.revision; latestVersion.value = result.latestVersion; versions.value = (await objectTemplateApi.get(id)).versions; actionError.value = ''; ElMessage.success(tr('objectTemplateEditorView.templateVPublished', [latestVersion.value])) }
  catch (e) { const errors = structuredErrors(e); if (errors) showIssues(errors); else actionError.value = errorMessage(e, tr('objectTemplateEditorView.actionFailed')) }
  finally { busy.value = false }
}
async function viewVersion(version: number): Promise<void> {
  historyVersion.value = version
  try { historyDoc.value = (await objectTemplateApi.version(id, version)).document; historyError.value = ''; historyVisible.value = true }
  catch (e) { historyDoc.value = undefined; historyError.value = errorMessage(e, tr('objectTemplateEditorView.actionFailed')); historyVisible.value = true }
}
function unload(e: BeforeUnloadEvent): void { if (dirty.value) { e.preventDefault(); e.returnValue = '' } }
async function confirmLeave(): Promise<boolean> { if (!dirty.value) return true; try { await ElMessageBox.confirm(tr('objectTemplateEditorView.templateHasUnsavedChangesLeave'), tr('objectTemplateEditorView.unsavedChanges'), { confirmButtonText: tr('objectTemplateEditorView.leave'), cancelButtonText: tr('objectTemplateEditorView.keepEditing'), type: 'warning' }); return true } catch { return false } }
onBeforeRouteLeave(confirmLeave)
onBeforeRouteUpdate(confirmLeave)
async function load(): Promise<void> {
  loading.value = true; loadError.value = ''
  if (!validId) { loadError.value = tr('common.notFound'); loading.value = false; return }
  try { const result = await objectTemplateApi.get(id); name.value = result.name; revision.value = result.revision; latestVersion.value = result.latestVersion; definition.value = result.document; for (const tag of result.document.tags) if (readOnlyAreas.includes(tag.properties.area)) tag.properties.writable = false; versions.value = result.versions; saved.value = snapshot(); editorKey.value++ }
  catch (e) { loadError.value = errorMessage(e, tr('objectTemplateEditorView.loadFailed')) }
  finally { loading.value = false }
}
onMounted(() => { void load(); if (!disposed) window.addEventListener('beforeunload', unload) })
onBeforeUnmount(() => { disposed = true; window.removeEventListener('beforeunload', unload) })
</script>
<style scoped>
.template-editor :deep(.el-tabs__content) { overflow: visible; }.template-editor :deep(.el-table) { margin-top: 8px; }.template-editor :deep(.el-alert) { margin: 12px 0; }
.history-preview { overflow: auto; margin-top: 20px; }li { line-height: 2; }
</style>
