<template>
  <div class="page" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <h3>{{ $t('manual.title') }}</h3>
        <span class="tiny muted">{{ $t('manual.subtitle') }}</span>
        <span class="spacer" />
        <el-select v-model="role" :aria-label="$t('manual.role')" style="width: 170px" data-test="manual-role">
          <el-option v-for="item in roles" :key="item" :value="item" :label="$t(`manual.roles.${item}`)" />
        </el-select>
        <el-input v-model="title" :placeholder="$t('manual.optionalTitle')" style="width: 200px" maxlength="200" data-test="manual-title" />
        <el-button type="primary" :loading="busy" data-test="manual-generate" @click="generate">{{ $t('manual.generate') }}</el-button>
        <el-button :loading="loading" @click="refresh">{{ $t('manual.refresh') }}</el-button>
      </div>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="block-gap" data-test="manual-error" />

      <el-table :data="list" size="small" max-height="220" :empty-text="$t('manual.empty')" class="block-gap" data-test="manual-list" @row-click="onRowClick">
        <el-table-column prop="title" :label="$t('manual.docTitle')" min-width="200" show-overflow-tooltip />
        <el-table-column :label="$t('manual.role')" width="120">
          <template #default="{ row }">{{ $t(`manual.roles.${row.role}`) }}</template>
        </el-table-column>
        <el-table-column :label="$t('manual.status')" width="100">
          <template #default="{ row }">
            <el-tag size="small" :type="row.status === 'published' ? 'success' : 'info'">{{ statusLabel(row.status) }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('manual.version')" width="80">
          <template #default="{ row }">v{{ row.version }}</template>
        </el-table-column>
        <el-table-column prop="configVersion" :label="$t('manual.configVersion')" width="110" />
        <el-table-column :label="$t('manual.conflicts')" width="90">
          <template #default="{ row }">
            <el-tag v-if="row.conflictCount" size="small" type="danger">{{ row.conflictCount }}</el-tag>
            <span v-else class="muted">—</span>
          </template>
        </el-table-column>
        <el-table-column :label="$t('manual.updatedAt')" min-width="160">
          <template #default="{ row }"><span class="tiny">{{ formatTime(row.updatedTs) }} · {{ row.updatedBy }}</span></template>
        </el-table-column>
        <el-table-column width="90">
          <template #default="{ row }">
            <el-button link type="primary" size="small" data-test="manual-open" @click.stop="select(row.id)">{{ $t('manual.open') }}</el-button>
          </template>
        </el-table-column>
      </el-table>

      <template v-if="detail">
        <div class="detail-head">
          <div>
            <strong>{{ detail.title }}</strong>
            <span class="tiny muted"> · {{ $t(`manual.roles.${detail.role}`) }} · {{ statusLabel(detail.status) }} · v{{ detail.version }}</span>
          </div>
          <div class="toolbar">
            <el-tag size="small" type="info">{{ $t('manual.binding', [detail.productVersion, detail.configVersion]) }}</el-tag>
            <span class="mono tiny">{{ shortHash(detail.sourceHash) }}</span>
            <el-button type="primary" :loading="busy" :disabled="detail.conflicts.length > 0" data-test="manual-publish" @click="publish">{{ $t('manual.publish') }}</el-button>
            <el-button :loading="rendering === 'html'" data-test="manual-render-html" @click="render('html')">{{ $t('manual.renderHtml') }}</el-button>
            <el-button :loading="rendering === 'pdf'" data-test="manual-render-pdf" @click="render('pdf')">{{ $t('manual.renderPdf') }}</el-button>
          </div>
        </div>
        <p class="tiny muted">{{ $t('manual.boundary') }}</p>

        <el-alert v-if="detail.conflicts.length" type="warning" :closable="false" show-icon class="block-gap" data-test="manual-conflicts">
          <template #title>{{ $t('manual.conflictHint', [detail.conflicts.length]) }}</template>
          <div v-for="conflict in detail.conflicts" :key="conflict.sectionKey" class="conflict-row">
            <span>{{ conflict.title }}：{{ conflict.reason }}</span>
            <el-button size="small" data-test="manual-keep-human" @click="resolve(conflict.sectionKey, false)">{{ $t('manual.keepHuman') }}</el-button>
            <el-button size="small" type="primary" data-test="manual-accept-auto" @click="resolve(conflict.sectionKey, true)">{{ $t('manual.acceptAuto') }}</el-button>
          </div>
        </el-alert>

        <el-tabs v-model="activeTab">
          <el-tab-pane :label="$t('manual.sectionsTab')" name="sections">
            <div v-for="section in detail.sections" :key="section.key" class="section-card" :data-test="`manual-section-${section.key}`">
              <div class="section-head">
                <strong>{{ section.order }}. {{ section.title }}</strong>
                <el-tag size="small" type="info">{{ $t('manual.requiredPermission', [section.requiredPermission]) }}</el-tag>
                <el-tag v-if="section.hasHumanEdit" size="small" type="warning">{{ $t('manual.humanTag') }}</el-tag>
                <el-tag v-if="section.conflict" size="small" type="danger">{{ $t('manual.conflictTag') }}</el-tag>
              </div>
              <div class="auto-text">{{ section.autoText }}</div>
              <div v-if="section.visibleObjects.length" class="object-tags">
                <el-tag v-for="obj in section.visibleObjects.slice(0, 16)" :key="obj" size="small" effect="plain">{{ obj }}</el-tag>
                <span v-if="section.visibleObjects.length > 16" class="tiny muted">+{{ section.visibleObjects.length - 16 }}</span>
              </div>
              <el-input
                v-model="humanDrafts[section.key]"
                type="textarea"
                :rows="3"
                maxlength="20000"
                show-word-limit
                :placeholder="$t('manual.humanPlaceholder')"
                :data-test="`manual-human-${section.key}`"
              />
              <div class="section-actions">
                <el-button size="small" :loading="saving === section.key" data-test="manual-save-section" @click="saveSection(section)">{{ $t('manual.saveHuman') }}</el-button>
              </div>
            </div>
          </el-tab-pane>
          <el-tab-pane :label="$t('manual.screenshotsTab')" name="screenshots">
            <p class="tiny muted">{{ $t('manual.screenshotsHint') }}</p>
            <el-empty v-if="!detail.screenshots.length" :description="$t('manual.noScreenshots')" />
            <div v-for="shot in detail.screenshots" :key="shot.key" class="shot-card">
              <div class="section-head">
                <strong>{{ shot.title }}</strong>
                <el-tag size="small" type="info">{{ shot.area }}</el-tag>
                <el-tag size="small" type="warning">{{ $t('manual.simulatedTag') }}</el-tag>
              </div>
              <img :src="svgSrc(shot.svg)" :alt="shot.title" class="shot-image" />
              <div v-if="shot.simulatedValues.length" class="object-tags">
                <el-tag v-for="value in shot.simulatedValues.slice(0, 12)" :key="value.tagRef + value.name" size="small" effect="plain">
                  {{ value.name }} = {{ value.displayValue }}
                </el-tag>
              </div>
              <p class="tiny muted">{{ shot.note }}</p>
            </div>
          </el-tab-pane>
        </el-tabs>
      </template>
    </div>
  </div>
</template>

<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { deliveryManualApi, type ManualDocumentDetail, type ManualListItem, type ManualSectionItem } from '../api/deliveryManual'
import { errorMessage } from '../api/http'
import { downloadBlob, formatTime } from '../utils'
import { tr } from '../i18n'

const roles = ['operator', 'maintenance', 'integrator', 'delivery'] as const
const role = ref<string>('operator')
const title = ref('')
const list = ref<ManualListItem[]>([])
const detail = ref<ManualDocumentDetail | null>(null)
const loading = ref(false)
const busy = ref(false)
const saving = ref('')
const rendering = ref('')
const error = ref('')
const activeTab = ref('sections')
const humanDrafts = reactive<Record<string, string>>({})

function statusLabel(value: string): string {
  return value === 'published' ? tr('manual.statusPublished') : tr('manual.statusDraft')
}

function shortHash(value: string): string {
  return value ? value.slice(0, 12) + '…' : '-'
}

function svgSrc(svg: string): string {
  return 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg)
}

function resetDrafts(value: ManualDocumentDetail): void {
  for (const section of value.sections) humanDrafts[section.key] = section.humanText || ''
}

async function select(id: number): Promise<void> {
  try {
    detail.value = await deliveryManualApi.get(id)
    resetDrafts(detail.value)
    activeTab.value = 'sections'
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('manual.loadFailed')))
  }
}

async function refresh(): Promise<void> {
  loading.value = true
  error.value = ''
  try {
    list.value = await deliveryManualApi.list()
    if (detail.value) {
      const exists = list.value.some(item => item.id === detail.value?.id)
      if (exists) await select(detail.value.id)
      else detail.value = null
    } else if (list.value.length) {
      await select(list.value[0].id)
    }
  } catch (err) {
    error.value = errorMessage(err, tr('manual.loadFailed'))
  } finally {
    loading.value = false
  }
}

function onRowClick(row: ManualListItem): void {
  void select(row.id)
}

async function generate(): Promise<void> {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    const result = await deliveryManualApi.generate(role.value, title.value.trim() || undefined)
    detail.value = result
    resetDrafts(result)
    ElMessage.success(tr('manual.generated', [result.roleLabel]))
    await refresh()
  } catch (err) {
    error.value = errorMessage(err, tr('manual.generateFailed'))
  } finally {
    busy.value = false
  }
}

async function saveSection(section: ManualSectionItem): Promise<void> {
  if (!detail.value || saving.value) return
  saving.value = section.key
  try {
    const result = await deliveryManualApi.saveSection(detail.value.id, section.key, humanDrafts[section.key] || '')
    detail.value = result
    resetDrafts(result)
    ElMessage.success(tr('manual.saved'))
    await refresh()
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('manual.saveFailed')))
  } finally {
    saving.value = ''
  }
}

async function resolve(sectionKey: string, acceptAuto: boolean): Promise<void> {
  if (!detail.value || busy.value) return
  busy.value = true
  try {
    const result = await deliveryManualApi.resolveConflict(detail.value.id, sectionKey, acceptAuto)
    detail.value = result
    resetDrafts(result)
    ElMessage.success(tr('manual.conflictResolved'))
    await refresh()
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('manual.resolveFailed')))
  } finally {
    busy.value = false
  }
}

async function publish(): Promise<void> {
  if (!detail.value || busy.value) return
  busy.value = true
  try {
    const result = await deliveryManualApi.publish(detail.value.id)
    detail.value = result
    ElMessage.success(tr('manual.published', [result.version]))
    await refresh()
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('manual.publishFailed')))
  } finally {
    busy.value = false
  }
}

async function render(format: 'html' | 'pdf'): Promise<void> {
  if (!detail.value || rendering.value) return
  rendering.value = format
  try {
    const blob = await deliveryManualApi.render(detail.value.id, format)
    downloadBlob(blob, `manual-${detail.value.role}-v${detail.value.version}.${format}`)
  } catch (err) {
    ElMessage.error(errorMessage(err, tr('manual.renderFailed')))
  } finally {
    rendering.value = ''
  }
}

onMounted(refresh)
</script>

<style scoped>
.detail-head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 10px; margin-top: 12px; }
.conflict-row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-top: 6px; }
.section-card { border: 1px solid var(--el-border-color-lighter); border-radius: 8px; padding: 12px; margin-bottom: 12px; }
.section-head { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-bottom: 8px; }
.auto-text { white-space: pre-wrap; font-size: 13px; line-height: 1.7; margin-bottom: 8px; }
.object-tags { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 8px; }
.section-actions { margin-top: 8px; }
.shot-card { border: 1px solid var(--el-border-color-lighter); border-radius: 8px; padding: 12px; margin-bottom: 12px; }
.shot-image { width: 100%; max-width: 900px; display: block; border-radius: 6px; }
</style>
