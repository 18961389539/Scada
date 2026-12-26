<template>
  <section class="hmi-component-manager" data-test="hmi-component-manager">
    <div class="manager-bar">
      <p class="manager-hint">{{ $t('hmiComponent.managerHint') }}</p>
      <span class="spacer" />
      <el-button v-if="canManage" type="primary" :loading="previewing" data-test="component-upload-button" @click="packageInput?.click()">
        {{ $t('hmiComponent.selectPackage') }}
      </el-button>
      <el-button :loading="loading" data-test="component-refresh-button" @click="refresh">{{ $t('hmiComponent.refresh') }}</el-button>
      <input ref="packageInput" class="hidden-file" type="file" accept=".zip,application/zip"
        data-test="component-package-input" @change="onFileSelected" />
    </div>
    <el-alert v-if="!canManage" type="info" :closable="false" show-icon :title="$t('hmiComponent.uploadPermissionHint')" />
    <el-alert v-if="loadError" type="error" :closable="false" show-icon :title="loadError" data-test="component-load-error" />
    <el-alert v-if="actionError" type="error" :closable="false" show-icon :title="actionError" data-test="component-action-error" />
    <p v-if="lifecycleError" class="manager-warning" role="status" data-test="component-lifecycle-error">{{ lifecycleError }}</p>
    <el-table v-loading="loading" :data="rows" size="small" row-key="key" data-test="component-manager-table"
      :empty-text="$t('hmiComponent.empty')">
      <el-table-column type="expand">
        <template #default="{ row }">
          <div class="component-expand">
            <p>{{ hmiComponentDescription(row.active.manifest, locale) }}</p>
            <p><strong>{{ $t('hmiComponent.expandParameters') }}:</strong>
              <span v-if="row.active.manifest.params.length">
                {{ row.active.manifest.params.map((param: HmiComponentParamDefinition) => `${hmiParamLabel(row.active.manifest, param, locale)} (${param.type})`).join(' · ') }}
              </span>
              <span v-else>{{ $t('hmiComponent.noParameters') }}</span>
            </p>
            <p><strong>{{ $t('hmiComponent.expandBindings') }}:</strong>
              <span v-if="row.active.manifest.bindings.length">
                {{ row.active.manifest.bindings.map((binding: HmiComponentBindingDefinition) => `${hmiBindingLabel(row.active.manifest, binding, locale)} (${binding.required ? $t('hmiComponent.required') : $t('hmiComponent.optional')})`).join(' · ') }}
              </span>
              <span v-else>{{ $t('hmiComponent.noBindings') }}</span>
            </p>
            <p><strong>{{ $t('hmiComponent.expandPermissions') }}:</strong> {{ row.active.manifest.permissions.join(', ') }}</p>
            <p><strong>{{ $t('hmiComponent.size') }}:</strong> {{ $t('hmiComponent.sizeValue', [row.active.manifest.size.defaultWidth, row.active.manifest.size.defaultHeight, row.active.manifest.size.minWidth, row.active.manifest.size.minHeight]) }}</p>
            <p class="mono"><strong>{{ $t('hmiComponent.expandManifestHash') }}:</strong> {{ row.active.manifestSha256 }}</p>
          </div>
        </template>
      </el-table-column>
      <el-table-column :label="$t('hmiComponent.columnName')" min-width="180">
        <template #default="{ row }">
          <strong>{{ hmiComponentName(row.active.manifest, locale) }}</strong>
          <span class="row-key">{{ row.key }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('hmiComponent.columnActiveVersion')" width="128">
        <template #default="{ row }"><el-tag type="success" size="small">v{{ row.active.version }}</el-tag></template>
      </el-table-column>
      <el-table-column :label="$t('hmiComponent.columnInstalledVersions')" min-width="180">
        <template #default="{ row }">
          <el-tag v-for="version in row.versions" :key="version.version" size="small" :type="version.active ? 'primary' : 'info'" class="version-tag">
            v{{ version.version }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('hmiComponent.columnSignature')" min-width="120">
        <template #default="{ row }">
          <el-tag size="small" :type="row.active.signatureVerified ? 'success' : 'warning'" :data-test="`component-signature-${row.key}`">
            {{ row.active.signatureVerified ? $t('hmiComponent.signatureVerified') : $t('hmiComponent.signatureUnverified') }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('hmiComponent.columnPreviousVersion')" width="120">
        <template #default="{ row }">
          <span v-if="row.previousVersion">v{{ row.previousVersion }}</span>
          <span v-else>{{ $t('hmiLibraryView.none') }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="$t('hmiComponent.columnUpdatedAt')" min-width="160">
        <template #default="{ row }"><span class="date">{{ formatDate(row.updatedTs) }}</span></template>
      </el-table-column>
      <el-table-column :label="$t('hmiComponent.columnActions')" width="150">
        <template #default="{ row }">
          <el-button size="small" :disabled="!canManage || !row.previousVersion" :loading="rollbackKey === row.key"
            :data-test="`component-rollback-${row.key}`" @click="rollback(row)">
            {{ row.previousVersion ? $t('hmiComponent.rollbackTo', [row.previousVersion]) : $t('hmiComponent.rollback') }}
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="previewVisible" width="min(720px, calc(100vw - 24px))" :title="$t('hmiComponent.precheckTitle')"
      :close-on-click-modal="!submitting" :show-close="!submitting" data-test="component-precheck-dialog"
      @closed="resetPackageDialog">
      <div v-loading="previewing" class="precheck-body">
        <p v-if="selectedFile" class="tiny muted">{{ $t('hmiComponent.selectedFile', [selectedFile.name, selectedFile.size]) }}</p>
        <el-alert v-if="checkError" type="error" :closable="false" show-icon :title="checkError" />
        <template v-else-if="precheck">
          <el-alert v-if="precheck.ok" type="success" :closable="false" show-icon :title="$t('hmiComponent.precheckPassed')" data-test="component-precheck-passed" />
          <el-alert v-else type="error" :closable="false" show-icon
            :title="$t('hmiComponent.precheckIssues', [precheck.issues.length])" data-test="component-precheck-failed" />
          <div v-if="precheck.manifest" class="manifest-card" data-test="component-manifest-summary">
            <div class="manifest-head">
              <strong>{{ hmiComponentName(precheck.manifest, locale) }}</strong>
              <el-tag size="small">{{ precheck.manifest.id }}</el-tag>
              <el-tag size="small">v{{ precheck.manifest.version }}</el-tag>
              <el-tag size="small" :type="precheck.signatureVerified ? 'success' : 'warning'">
                {{ precheck.signatureVerified ? $t('hmiComponent.signatureVerified') : $t('hmiComponent.signatureUnverified') }}
              </el-tag>
            </div>
            <p>{{ hmiComponentDescription(precheck.manifest, locale) }}</p>
            <p class="tiny muted">{{ $t('hmiComponent.sdkHostSummary', [precheck.manifest.sdkVersion, precheck.manifest.minimumHostVersion]) }}</p>
            <p class="tiny muted">{{ $t('hmiComponent.sizeValue', [precheck.manifest.size.defaultWidth, precheck.manifest.size.defaultHeight, precheck.manifest.size.minWidth, precheck.manifest.size.minHeight]) }}</p>
            <p class="tiny muted">{{ $t('hmiComponent.manifestCounts', [precheck.manifest.params.length, precheck.manifest.bindings.length, precheck.manifest.permissions.join(', ')]) }}</p>
            <p class="tiny mono">{{ precheck.manifestSha256 }}</p>
          </div>
          <p v-if="existingActive" class="tiny muted" data-test="component-existing-version">
            {{ $t('hmiComponent.existingVersionHint', [existingActive.version]) }}
          </p>
          <el-alert v-if="versionOrderInvalid" type="warning" :closable="false" show-icon
            :title="$t('hmiComponent.upgradeVersionTooLow', [precheck.manifest?.version ?? '', existingActive?.version ?? ''])"
            data-test="component-version-order-warning" />
          <ul v-if="precheck.issues.length" class="issue-list" data-test="component-precheck-issues">
            <li v-for="(issue, index) in precheck.issues" :key="`${issue.code}-${index}`">
              <code>{{ issue.code }}</code> {{ issue.message }}
            </li>
          </ul>
          <el-alert v-if="submitError" type="error" :closable="false" show-icon :title="submitError" data-test="component-submit-error" />
          <ul v-if="operation?.issues?.length" class="issue-list" data-test="component-operation-issues">
            <li v-for="(issue, index) in operation.issues" :key="`${issue.code}-${index}`">
              <code>{{ issue.code }}</code> {{ issue.message }}
            </li>
          </ul>
        </template>
      </div>
      <template #footer>
        <el-button :disabled="submitting" @click="previewVisible = false">{{ $t('common.cancel') }}</el-button>
        <el-button v-if="precheck?.ok && canManage" type="primary" :loading="submitting" :disabled="!canSubmit"
          data-test="component-submit-button" @click="submitPackage">
          {{ existingActive ? $t('hmiComponent.upgrade') : $t('hmiComponent.install') }}
        </el-button>
      </template>
    </el-dialog>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import { hmiComponentApi } from '../api/hmiComponents'
import { errorMessage } from '../api/http'
import { useAuthStore } from '../stores/auth'
import { useHmiComponentsStore } from '../stores/hmiComponents'
import { canGlobal } from '../access/policies'
import { tr } from '../i18n'
import {
  compareHmiVersions, hmiBindingLabel, hmiComponentDescription, hmiComponentName, hmiParamLabel,
  type HmiComponentBindingDefinition, type HmiComponentCatalogSnapshot, type HmiComponentOperationResult,
  type HmiComponentPackageView, type HmiComponentParamDefinition,
  type HmiComponentPrecheckResult
} from '../screens/hmiComponents'

interface ManagerRow {
  key: string
  active: HmiComponentPackageView
  versions: HmiComponentPackageView[]
  previousVersion: string | null
  updatedTs: number
}

const { locale } = useI18n()
const auth = useAuthStore()
const hmiComponents = useHmiComponentsStore()
const canManage = computed(() => canGlobal(auth.user, 'Configure'))
const loading = ref(false), loadError = ref(''), actionError = ref(''), lifecycleError = ref('')
const lifecycleSnapshot = shallowRef<HmiComponentCatalogSnapshot | null>(null)
const packageInput = ref<HTMLInputElement>()
const previewVisible = ref(false), previewing = ref(false), submitting = ref(false)
const selectedFile = shallowRef<File | null>(null)
const precheck = shallowRef<HmiComponentPrecheckResult | null>(null)
const operation = shallowRef<HmiComponentOperationResult | null>(null)
const checkError = ref(''), submitError = ref('')
const rollbackKey = ref('')

const rows = computed<ManagerRow[]>(() => {
  const grouped = new Map<string, HmiComponentPackageView[]>()
  for (const pkg of hmiComponents.packages) {
    const list = grouped.get(pkg.id)
    if (list) list.push(pkg)
    else grouped.set(pkg.id, [pkg])
  }
  return [...grouped.entries()].map(([key, versions]) => {
    const active = versions.find(item => item.active) ?? versions[0]!
    const lifecycle = lifecycleSnapshot.value?.lifecycle.find(item => item.componentKey === key)
    return {
      key, active, versions,
      previousVersion: lifecycle?.previousVersion ?? null,
      updatedTs: lifecycle?.updatedTs ?? active.installedTs
    }
  }).sort((left, right) => hmiComponentName(left.active.manifest, locale.value)
    .localeCompare(hmiComponentName(right.active.manifest, locale.value), locale.value))
})
const existingActive = computed(() => {
  const id = precheck.value?.manifest?.id
  return id ? hmiComponents.resolve(id) : undefined
})
const versionOrderInvalid = computed(() => {
  const manifest = precheck.value?.manifest
  const active = existingActive.value
  return !!manifest && !!active && compareHmiVersions(manifest.version, active.version) < 0
})
const canSubmit = computed(() => !!precheck.value?.ok && !!selectedFile.value && !submitting.value && !versionOrderInvalid.value)

async function refresh(): Promise<void> {
  loading.value = true; loadError.value = ''; lifecycleError.value = ''
  try {
    await hmiComponents.reload()
    if (canManage.value) {
      try { lifecycleSnapshot.value = await hmiComponentApi.lifecycle() }
      catch (error) { lifecycleError.value = errorMessage(error, tr('hmiComponent.lifecycleLoadFailed')) }
    } else lifecycleSnapshot.value = null
  } catch (error) {
    loadError.value = errorMessage(error, tr('hmiComponent.loadFailed'))
  } finally {
    loading.value = false
  }
}
onMounted(() => { void refresh() })

function resetPackageDialog(): void {
  selectedFile.value = null; precheck.value = null; operation.value = null
  checkError.value = ''; submitError.value = ''; previewing.value = false
}
async function onFileSelected(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  actionError.value = ''
  if (!file) return
  if (!file.name.toLowerCase().endsWith('.zip') || file.size <= 0) {
    actionError.value = tr('hmiComponent.invalidFile')
    return
  }
  selectedFile.value = file; precheck.value = null; operation.value = null
  checkError.value = ''; submitError.value = ''
  previewVisible.value = true; previewing.value = true
  try { precheck.value = await hmiComponentApi.precheck(file) }
  catch (error) { checkError.value = errorMessage(error, tr('hmiComponent.precheckFailed')) }
  finally { previewing.value = false }
}
async function submitPackage(): Promise<void> {
  const file = selectedFile.value
  if (!file || !canSubmit.value) return
  submitting.value = true; submitError.value = ''; operation.value = null
  try {
    const result = existingActive.value
      ? await hmiComponentApi.upgrade(file)
      : await hmiComponentApi.install(file)
    operation.value = result
    if (!result.ok) { submitError.value = result.message; return }
    ElMessage.success(existingActive.value
      ? tr('hmiComponent.upgradeSuccess', [result.componentKey, result.activeVersion ?? ''])
      : tr('hmiComponent.installSuccess', [result.componentKey, result.activeVersion ?? '']))
    previewVisible.value = false
    await refresh()
  } catch (error) {
    submitError.value = errorMessage(error, tr('hmiComponent.operationFailed'))
  } finally {
    submitting.value = false
  }
}
async function rollback(row: ManagerRow): Promise<void> {
  if (!canManage.value || !row.previousVersion || rollbackKey.value) return
  try {
    await ElMessageBox.confirm(
      tr('hmiComponent.rollbackConfirm', [hmiComponentName(row.active.manifest, locale.value), row.previousVersion]),
      tr('hmiComponent.rollbackConfirmTitle'),
      { type: 'warning', confirmButtonText: tr('hmiComponent.rollback'), cancelButtonText: tr('common.cancel') })
  } catch { return }
  rollbackKey.value = row.key; actionError.value = ''
  try {
    const result = await hmiComponentApi.rollback(row.key)
    if (!result.ok) { actionError.value = result.message; return }
    ElMessage.success(tr('hmiComponent.rollbackSuccess', [row.key, result.activeVersion ?? row.previousVersion]))
    await refresh()
  } catch (error) {
    actionError.value = errorMessage(error, tr('hmiComponent.rollbackFailed'))
  } finally {
    rollbackKey.value = ''
  }
}
function formatDate(ts: number): string {
  return ts > 0 ? new Date(ts).toLocaleString(locale.value) : '-'
}
</script>

<style scoped>
.hmi-component-manager { display: grid; gap: 10px; }
.manager-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.manager-hint { margin: 0; max-width: 720px; color: var(--scada-text-muted); font-size: 12px; line-height: 1.6; }
.hidden-file { display: none; }
.manager-warning { margin: 0; color: var(--el-color-warning); font-size: 12px; }
.row-key { display: block; color: var(--scada-text-muted); font-size: 11px; }
.version-tag { margin: 2px 4px 2px 0; }
.date { color: var(--scada-text-muted); font-size: 11px; }
.component-expand { display: grid; gap: 4px; padding: 4px 12px 8px; color: var(--scada-text-secondary); font-size: 12px; }
.component-expand p { margin: 0; line-height: 1.6; }
.precheck-body { display: grid; gap: 10px; min-height: 120px; }
.manifest-card { display: grid; gap: 4px; padding: 12px; border: 1px solid var(--scada-border); border-radius: 8px; background: var(--scada-panel-muted); }
.manifest-card p { margin: 0; font-size: 12px; line-height: 1.6; }
.manifest-head { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.issue-list { margin: 0; padding-left: 18px; color: var(--el-color-danger); font-size: 12px; line-height: 1.7; }
.issue-list code { padding: 1px 4px; border-radius: 3px; background: var(--scada-panel-muted); color: var(--el-color-danger); }
.mono { font-family: ui-monospace, SFMono-Regular, Consolas, monospace; overflow-wrap: anywhere; }
</style>
