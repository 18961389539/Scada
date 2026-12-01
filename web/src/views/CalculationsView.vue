<template>
  <div class="page"><div class="panel">
    <div class="toolbar"><el-input v-model="search" :placeholder="$t('calculationsView.ke4d900')" :aria-label="$t('calculationsView.ke4d900')" clearable style="width: 240px" />
      <span v-if="stale && lastRead" class="tiny muted" data-test="calc-snapshot">{{ $t('designReview.calcSnapshot', [formatTime(lastRead)]) }}</span><span class="spacer" />
      <el-switch v-model="automatic" :active-text="$t('calculationsView.k1646aa')" /><el-button :loading="loading" :disabled="saving" @click="refresh()">{{ $t('calculationsView.kef5297') }}</el-button>
      <el-button v-if="canCreate" type="primary" :disabled="saving" data-test="calc-new" @click="open(null)">{{ $t('calculationsView.ke33a29') }}</el-button>
    </div>
    <el-alert v-if="readError" :title="readError" type="error" :closable="false" show-icon data-test="calc-read-error" />
    <el-alert v-if="areasError" :title="areasError" type="error" :closable="false" show-icon data-test="calc-areas-error" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="calc-action-error" />
    <p class="page-desc">{{ $t('calculationsView.k698e88') }}</p>
    <el-table :data="filtered" v-loading="loading" row-key="tag.id" :empty-text="readError && !filtered.length ? readError : $t('calculationsView.k4180bf')">
      <el-table-column :label="$t('calculationsView.k8cff1c')" min-width="165" show-overflow-tooltip>
        <template #default="{ row }">
          <strong>#{{ row.tag.id }} · {{ row.tag.name }}</strong>
          <div class="tiny muted">{{ $t('calculationsView.kf41ad7', [row.tag.unit || $t('calculationsView.k8f4056'), row.tag.calculationRevision]) }}</div>
        </template>
      </el-table-column>
      <el-table-column :label="$t('calculationsView.kc89b06')" min-width="240" show-overflow-tooltip>
        <template #default="{ row }">
          <code class="formula">{{ row.tag.expression }}</code>
          <div class="tiny muted">{{ row.dependencies.map((id: number) => `#${id}`).join('、') || $t('calculationsView.k353fcf') }}</div>
        </template>
      </el-table-column>
      <el-table-column :label="$t('calculationsView.k1ffb1e')" width="160" show-overflow-tooltip>
        <template #default="{ row }">{{ row.tag.calculationEnabled ? $t('calculationsView.kd4e9ca') : $t('calculationsView.kd989e5') }} · {{ row.tag.calculationIntervalMs }} ms<div class="tiny muted">{{ $t('calculationsView.k6ed298', [row.tag.inputMaxAgeMs]) }}</div>
        </template>
      </el-table-column>
      <el-table-column :label="$t('calculationsView.k05b199')" width="170" show-overflow-tooltip><template #default="{ row }"><strong>{{ row.current ? formatValue(row.current.value) : '--' }}</strong>
        <div>
          <el-tag
            :class="{ 'tag-quiet': !stale && row.current?.quality === 'Good' }"
            :type="stale ? 'info' : row.current?.quality === 'Good' ? undefined : 'warning'" data-test="calc-quality">{{ qualityLabel(row.current) }}</el-tag>
          <span v-if="stale" class="tiny muted" data-test="calc-stale"> {{ $t('calculationsView.k98f3fb') }}</span>
        </div>
      </template></el-table-column>
      <el-table-column :label="$t('calculationsView.kc23cba')" min-width="220" show-overflow-tooltip>
        <template #default="{ row }">
          <div class="tiny">{{ row.current ? formatTime(row.current.ts) : $t('calculationsView.k046113') }}</div>
          <span>{{ row.definitionError || row.current?.error }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('calculationsView.kf3ea6d')" width="125">
        <template #default="{ row }">
          <el-button v-if="canEditCalc(row)" link type="primary" :disabled="saving" @click="open(row.tag)">{{ $t('calculationsView.ka7f814') }}</el-button>
          <el-button v-if="canEditCalc(row)" link type="danger" :disabled="saving" @click="remove(row.tag)">{{ $t('calculationsView.k3755f5') }}</el-button>
        </template>
      </el-table-column>
    </el-table>
  </div>
    <el-dialog v-model="editor" :title="editing === null ? $t('calculationsView.ke33a29') : $t('calculationsView.kc07dfd')" width="820px" :close-on-click-modal="false" :before-close="beforeClose">
      <el-alert v-if="mutationError" :title="mutationError" type="error" :closable="false" data-test="calc-form-error" />
      <el-alert v-if="editing === null" type="info" :closable="false" show-icon data-test="calc-defaults-tip" :title="$t('calculationsView.kfb511f')" style="margin-bottom: 12px" />
      <el-form label-width="125px" :disabled="saving" @submit.prevent>
        <el-row :gutter="12"><el-col :span="16"><el-form-item :label="$t('calculationsView.k1be7ae')" required><el-input v-model="form.name" data-test="calc-name" maxlength="100" :aria-label="$t('calculationsView.k099dcc')" /></el-form-item></el-col>
          <el-col :span="8"><el-form-item :label="$t('calculationsView.kd4e9ca')"><el-switch v-model="form.enabled" /></el-form-item></el-col></el-row>
        <el-form-item :label="$t('calculationsView.k412f54')"><el-input v-model="form.description" maxlength="500" /></el-form-item>
        <el-form-item :label="$t('calculationsView.area')">
          <el-select v-model="form.areaId" data-test="calc-area" :clearable="globalConfigure" :placeholder="$t('calculationsView.areaAuto')" style="width: 100%">
            <el-option v-for="a in configurableAreas" :key="a.id" :label="a.name" :value="a.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('calculationsView.k6587de')"><el-select v-model="selectedInput" filterable :placeholder="$t('calculationsView.kefa7ad')" style="flex: 1; min-width: 0" :aria-label="$t('calculationsView.kbec1bf')">
          <el-option v-for="tag in configurableInputs.filter(t => t.id !== editing)" :key="tag.id" :value="tag.id" :label="$t('calculationsView.k19043a', [tag.id, tag.name, tag.deviceId === null ? $t('calculationsView.k27849e') : $t('calculationsView.k9d4c63', [tag.deviceId])])" />
        </el-select><el-button style="margin-left: 8px" :disabled="!selectedInput" @click="form.expression += `#${selectedInput}`">{{ $t('calculationsView.k7fa8aa') }}</el-button></el-form-item>
        <el-form-item :label="$t('calculationsView.k513c1c')" required><el-input v-model="form.expression" data-test="calc-expression" type="textarea" :rows="4" maxlength="4096" show-word-limit :aria-label="$t('calculationsView.k80a343')" /></el-form-item>
        <p class="tiny muted expression-help">{{ $t('calculationsView.k5de168') }}</p>
        <el-row :gutter="12"><el-col :span="12"><el-form-item :label="$t('calculationsView.kb1fbaf')"><el-input-number v-model="form.intervalMs" :min="100" :max="600000" :step="100" /></el-form-item></el-col>
          <el-col :span="12"><el-form-item :label="$t('calculationsView.ka59f03')"><el-input-number v-model="form.inputMaxAgeMs" :min="100" :max="3600000" :step="1000" /></el-form-item></el-col>
          <el-col :span="12">
            <el-form-item :label="$t('calculationsView.k8ec8c8')">
              <el-input v-model="form.unit" maxlength="32" />
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item :label="$t('calculationsView.k30a088')">
              <el-select v-model="form.archiveMode">
                <el-option v-for="(label, value) in archiveModeLabels" :key="value" :value="value" :label="label" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col v-if="form.archiveMode !== 'None'" :span="12">
            <el-form-item :label="$t('calculationsView.kd020e2')">
              <el-input-number v-model="form.deadband" :min="0" />
            </el-form-item>
          </el-col>
          <el-col v-if="form.archiveMode === 'Periodic'" :span="12">
            <el-form-item :label="$t('calculationsView.k9ed289')">
              <el-input-number v-model="form.archivePeriodSec" :min="1" />
            </el-form-item>
          </el-col>
        </el-row>
      </el-form>
      <el-alert v-if="preview" :type="preview.value.quality === 'Good' ? 'info' : 'warning'" :closable="false" :title="$t('calculationsView.kfe0166', [formatValue(preview.value.value), qualityLabels[preview.value.quality], preview.value.error ? `：${preview.value.error}` : ''])" />
      <p v-if="preview" class="tiny muted">{{ $t('calculationsView.kdc2401', [preview.dependencies.map(id => `#${id}`).join('、') || $t('calculationsView.k720777')]) }}</p>
      <template #footer>
        <el-button v-if="editing !== null" :disabled="saving" @click="reread">{{ $t('calculationsView.k1bedea') }}</el-button>
        <el-button :disabled="saving" @click="close">{{ $t('calculationsView.k4d0b46') }}</el-button>
        <el-button :loading="previewing" :disabled="saving" @click="evaluate">{{ $t('calculationsView.k0de057') }}</el-button>
        <el-button type="primary" data-test="calc-save" :loading="saving" :disabled="!form.name.trim() || !form.expression.trim()" @click="save">{{ $t('calculationsView.k33d0d9') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { onBeforeRouteLeave, useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { calculationApi, type CalculationInfo, type CalculationInput, type CalculationPreview } from '../api/calculations'
import { areaApi, deviceApi, ruleApi } from '../api'
import { errorMessage } from '../api/http'
import { archiveModeLabels, formatTime, formatValue, qualityLabels, withSimulationLabel } from '../utils'
import { can, canGlobal } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import type { Area, Device, Tag, TagValue } from '../types'
import { usePolling } from '../composables/usePolling'
import { useNowTicker } from '../composables/useNowTicker'
import { tr } from '../i18n'
const route = useRoute(), router = useRouter(), auth = useAuthStore()
const rows = ref<CalculationInfo[]>([]), inputs = ref<Tag[]>([]), devices = ref<Device[]>([]), areas = ref<Area[]>([]), search = ref('')
const globalConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const configurableAreas = computed(() => areas.value.filter(a => can(auth.user, 'Configure', a.id)))
const canCreate = computed(() => globalConfigure.value || configurableAreas.value.length > 0)
function defaultCalcArea(): number | null {
  if (globalConfigure.value) return null
  return configurableAreas.value[0]?.id ?? null
}
const automatic = ref(true)
const loading = ref(false), saving = ref(false), readError = ref(''), areasError = ref(''), actionError = ref(''), mutationError = ref(''), editor = ref(false), editing = ref<number | null>(null), selectedInput = ref<number>()
const preview = ref<CalculationPreview | null>(null), previewing = ref(false), lastRead = ref(0)
const { now: tick } = useNowTicker()
const empty = (): CalculationInput => ({ name: '', expression: '', description: '', unit: '', enabled: true, intervalMs: 1000, inputMaxAgeMs: 15000, archiveMode: 'OnChange', deadband: 0, archivePeriodSec: 600, revision: 0, areaId: null })
const form = reactive<CalculationInput>(empty()), baseline = ref('')
const dirty = computed(() => editor.value && JSON.stringify(form) !== baseline.value)
const filtered = computed(() => rows.value.filter(x => `${x.tag.id} ${x.tag.name} ${x.tag.expression}`.toLowerCase().includes(search.value.trim().toLowerCase())))
function tagConfigurable(tag: Tag | undefined): boolean {
  if (!tag) return false
  if (tag.areaId != null) return can(auth.user, 'Configure', tag.areaId)
  if (tag.deviceId != null) return can(auth.user, 'Configure', devices.value.find(d => d.id === tag.deviceId)?.areaId)
  return false
}
const configurableInputs = computed(() => inputs.value.filter(tagConfigurable))
function canEditCalc(row: CalculationInfo): boolean {
  if (row.tag.areaId != null) return can(auth.user, 'Configure', row.tag.areaId)
  if (!row.dependencies.length) return can(auth.user, 'Configure', 1)
  return row.dependencies.every(id => tagConfigurable(inputs.value.find(t => t.id === id)))
}
const stale = computed(() => !!readError.value || !lastRead.value || tick.value - lastRead.value > 5000)
function qualityLabel(value: TagValue | null): string { return withSimulationLabel(qualityLabels[value?.quality ?? 'Uncertain'], value?.simulated) }
let alive = true, generation = 0, previewGeneration = 0, readController: AbortController | undefined, previewController: AbortController | undefined
// background=true 表示定时轮询：不点亮全表 loading 遮罩（遮罩会挡住点击，2 秒一次等于无法操作）
async function refresh(force = false, background = false): Promise<boolean> {
  if (!alive || saving.value && !force) return false
  const current = ++generation; readController?.abort(); const controller = readController = new AbortController(); if (!background) loading.value = true
  try {
    // 2 秒兜底轮询只需要计算点状态行；输入测点/设备/区域是慢变化目录，留在首屏与手动刷新。
    const catalog = background ? null : Promise.all([
      calculationApi.inputs(controller.signal), deviceApi.list(),
      areaApi.list().then(list => { areasError.value = ''; return list }).catch((error) => { areasError.value = errorMessage(error, tr('calculationsView.areasLoadFailed')); return areas.value })
    ])
    const [list, catalogResult] = await Promise.all([calculationApi.list(controller.signal), catalog])
    if (!alive || current !== generation) return false
    rows.value = list
    if (catalogResult) {
      inputs.value = catalogResult[0]; devices.value = catalogResult[1]; areas.value = catalogResult[2]
      const id = Number(route.query.tagId); if (!editor.value && id > 0) { const item = list.find(x => x.tag.id === id); if (item && canEditCalc(item)) open(item.tag) }
    }
    readError.value = ''; lastRead.value = Date.now()
    return true
  } catch (e) { if (alive && current === generation && !controller.signal.aborted) readError.value = errorMessage(e, tr('calculationsView.k92ac3f')); return false }
  finally { if (alive && current === generation && !background) loading.value = false }
}
function open(tag: Tag | null): void {
  editing.value = tag?.id ?? null; Object.assign(form, tag ? { name: tag.name, expression: tag.expression, description: tag.description ?? '', unit: tag.unit ?? '', enabled: tag.calculationEnabled,
    intervalMs: tag.calculationIntervalMs, inputMaxAgeMs: tag.inputMaxAgeMs, archiveMode: tag.archiveMode, deadband: tag.deadband, archivePeriodSec: tag.archivePeriodSec, revision: tag.calculationRevision, areaId: tag.areaId ?? null } : { ...empty(), areaId: defaultCalcArea() })
  baseline.value = JSON.stringify(form); mutationError.value = ''; selectedInput.value = undefined; preview.value = null; editor.value = true
}
async function permitClose(): Promise<boolean> {
  if (saving.value) return false
  if (!dirty.value) return true
  try { await ElMessageBox.confirm(tr('calculationsView.k39daf2'), tr('calculationsView.kbe1bff'), { confirmButtonText: tr('calculationsView.k1cead0'), type: 'warning' }); return true } catch { return false }
}
function clearEditor(): void {
  editor.value = false; previewGeneration++; previewController?.abort(); preview.value = null
  if (route.query.tagId) { const query = { ...route.query }; delete query.tagId; void router.replace({ query }) }
}
async function close(): Promise<void> { if (await permitClose()) clearEditor() }
async function beforeClose(done: () => void): Promise<void> { if (await permitClose()) { clearEditor(); done() } }
async function reread(): Promise<void> {
  if (!(await permitClose()) || !(await refresh())) return
  const tag = rows.value.find(x => x.tag.id === editing.value)?.tag
  if (tag) open(tag); else mutationError.value = tr('calculationsView.k8587f2')
}
async function evaluate(): Promise<void> {
  const serialized = JSON.stringify(form), current = ++previewGeneration; previewController?.abort(); const controller = previewController = new AbortController(); previewing.value = true; mutationError.value = ''
  try { const result = await calculationApi.preview(editing.value, { ...form }, controller.signal); if (alive && editor.value && current === previewGeneration && serialized === JSON.stringify(form)) preview.value = result }
  catch (e) { if (alive && current === previewGeneration && !controller.signal.aborted) mutationError.value = errorMessage(e, tr('calculationsView.previewFailed')) }
  finally { if (alive && current === previewGeneration) previewing.value = false }
}
async function save(): Promise<void> {
  if (saving.value) return
  if (!form.name.trim() || !form.expression.trim()) { mutationError.value = tr('calculationsView.k72929d'); return }
  saving.value = true; mutationError.value = ''; generation++; readController?.abort(); loading.value = false
  previewGeneration++; previewController?.abort(); preview.value = null; previewing.value = false
  try { await calculationApi.save(editing.value, { ...form }); if (alive) { baseline.value = JSON.stringify(form); clearEditor(); ElMessage.success(tr('calculationsView.k042552')); await refresh(true) } }
  catch (e) { if (alive) { mutationError.value = tr('calculationsView.kc70c7d', [errorMessage(e)]); await refresh(true) } }
  finally { if (alive) saving.value = false }
}
async function remove(tag: Tag): Promise<void> {
  if (saving.value) return
  // 测点上的报警规则（及其搁置）随测点级联删除，活动报警被结束
  let ruleCount: number | null
  try { ruleCount = (await ruleApi.list(tag.id)).length } catch { ruleCount = null }
  const rules = ruleCount === null ? tr('designReview.calcDeleteRulesUnknown') : ruleCount ? tr('designReview.calcDeleteRules', [ruleCount]) : ''
  try { await ElMessageBox.confirm(tr('calculationsView.ka442e1', [tag.id, tag.name]) + rules, tr('calculationsView.k10b8b0'), { type: 'warning', confirmButtonText: tr('calculationsView.k3c06ab') }) } catch { return }
  if (!alive) return
  saving.value = true
  actionError.value = ''
  try { await calculationApi.remove(tag); if (alive) { actionError.value = ''; ElMessage.success(tr('calculationsView.kc8f7a1')); await refresh(true) } }
  catch (e) { if (alive) { actionError.value = errorMessage(e, tr('calculationsView.actionFailed')); await refresh(true) } }
  finally { if (alive) saving.value = false }
}
watch(() => JSON.stringify(form), () => { previewGeneration++; previewController?.abort(); preview.value = null; previewing.value = false })
watch(() => route.query.tagId, () => { void refresh() })
onBeforeRouteLeave(async () => { const allowed = await permitClose(); if (allowed) { editor.value = false; previewController?.abort() } return allowed })
// 计算点状态 2s 兜底轮询；关闭自动刷新、正在加载或保存时跳过本轮。
usePolling(() => refresh(false, true), 2000, { enabled: () => automatic.value && !loading.value && !saving.value })
onMounted(() => { void refresh() })
onBeforeUnmount(() => { alive = false; generation++; previewGeneration++; readController?.abort(); previewController?.abort() })
</script>
<style scoped>.formula { overflow-wrap: anywhere; white-space: pre-wrap; font-size: 12px; }.expression-help { margin: -10px 0 18px 125px; line-height: 1.6; }</style>
