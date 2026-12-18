<template>
  <el-dialog v-model="visible" :title="$t('tagUsage.title')" width="680px" data-test="tag-usage-dialog" @closed="reset">
    <div class="usage-head">
      <strong>{{ tag?.name }}</strong><span class="tiny muted">#{{ tag?.id }}</span><span class="spacer" />
      <el-button size="small" :loading="loading" data-test="tag-usage-refresh" @click="loadUsage">{{ $t('tagUsage.refresh') }}</el-button>
    </div>
    <p class="tiny muted">{{ $t('tagUsage.hint') }}</p>
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="tag-usage-error" />
    <el-alert v-if="candidatesError" :title="candidatesError" type="warning" :closable="false" show-icon data-test="tag-usage-candidates-error">
      <el-button size="small" data-test="tag-usage-candidates-retry" @click="loadCandidates">{{ $t('common.retry') }}</el-button>
    </el-alert>
    <el-alert v-if="usage?.unreadable" :title="$t('tagUsage.unreadable')" type="warning" :closable="false" show-icon />
    <div v-loading="loading" class="usage-body">
      <el-empty v-if="usageComplete && !usage?.references.length" :description="$t('tagUsage.empty')" :image-size="48" data-test="tag-usage-empty" />
      <section v-for="group in groups" :key="group.key" class="usage-group" :data-test="`tag-usage-${group.key}`">
        <h4>{{ group.label }} <small>{{ group.items.length }}</small></h4>
        <ul>
          <li v-for="item in group.items" :key="`${group.key}-${item.id}-${item.name}`">
            <span>{{ item.name }}<small v-if="item.detail"> · {{ item.detail }}</small></span>
            <el-tag v-if="!item.editable" size="small" type="info">{{ $t('tagUsage.noPermission') }}</el-tag>
            <el-tag v-else-if="item.requiresRepublish" size="small" type="warning">{{ $t('tagUsage.republish') }}</el-tag>
            <ul v-if="item.components?.length" class="usage-components">
              <li v-for="component in item.components" :key="`${item.id}-${component.nodeId}-${component.field}`" :data-test="`tag-usage-component-${component.nodeId}`">
                {{ component.nodeId }} · {{ component.nodeType }}<span v-if="component.nodeText"> · {{ component.nodeText }}</span> · {{ component.field }}
              </li>
            </ul>
          </li>
        </ul>
      </section>
      <section v-if="usage?.layouts?.length" class="usage-group" data-test="tag-usage-layouts">
        <h4>{{ $t('tagUsage.layouts') }} <small>{{ usage.layouts.length }}</small></h4>
        <ul>
          <li v-for="layout in usage.layouts" :key="layout.id">
            <span>{{ layout.publishedName || layout.name }}</span>
            <el-tag v-if="layout.inPublished" size="small" type="warning">{{ $t('tagUsage.layoutPublished') }}</el-tag>
            <el-tag v-if="layout.inDraft" size="small" type="info">{{ $t('tagUsage.layoutDraft') }}</el-tag>
          </li>
        </ul>
      </section>
    </div>
    <el-alert v-if="blocked" :title="$t('tagUsage.calculatedBlocked')" type="warning" :closable="false" show-icon />
    <el-alert v-else-if="hasForbidden" :title="$t('tagUsage.notEditable')" type="warning" :closable="false" show-icon />
    <el-alert v-if="notice" :title="notice" :type="published.length ? 'warning' : 'success'" :closable="false" show-icon data-test="tag-usage-result">
      <ul v-if="published.length"><li v-for="item in published" :key="item.id">{{ item.name }}</li></ul>
    </el-alert>
    <section v-if="usage?.references.length" class="usage-replace">
      <strong>{{ $t('tagUsage.target') }}</strong>
      <el-select v-model="targetId" filterable clearable :placeholder="$t('tagUsage.targetPlaceholder')" data-test="tag-usage-target" style="width: 100%">
        <el-option v-for="item in targets" :key="item.id" :label="`#${item.id} · ${item.name}`" :value="item.id" />
      </el-select>
      <p class="tiny muted">{{ $t('tagUsage.publishedHint') }}</p>
      <el-button type="primary" :loading="busy" :disabled="!targetId || !usageComplete || blocked || hasForbidden" data-test="tag-usage-replace" @click="rebind">{{ $t('tagUsage.replace') }}</el-button>
    </section>
    <template #footer><el-button @click="visible = false">{{ $t('tagUsage.close') }}</el-button></template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { ElMessageBox } from 'element-plus'
import { tagApi, type TagRebindResult, type TagUsage, type TagUsageRef } from '../../api'
import { errorMessage } from '../../api/http'
import type { Tag } from '../../types'
import { tr } from '../../i18n'

const props = defineProps<{ canConfigureTag: (tag: Tag) => boolean; fallbackCandidates: Tag[] }>()
const emit = defineEmits<{ changed: [] }>()

const visible = ref(false)
const tag = ref<Tag | null>(null)
const usage = ref<TagUsage | null>(null)
const loading = ref(false), error = ref(''), candidatesError = ref('')
const targetId = ref<number | null>(null), busy = ref(false)
const candidates = ref<Tag[]>([])
const notice = ref(''), published = ref<TagUsageRef[]>([])

const categoryLabels: Record<string, string> = {
  screenDraft: tr('tagUsage.category.screenDraft'),
  screenPublished: tr('tagUsage.category.screenPublished'),
  template: tr('tagUsage.category.template'),
  alarmRule: tr('tagUsage.category.alarmRule'),
  sequence: tr('tagUsage.category.sequence'),
  recipe: tr('tagUsage.category.recipe'),
  calculatedTag: tr('tagUsage.category.calculatedTag')
}
const groups = computed(() => {
  const grouped = new Map<string, TagUsageRef[]>()
  for (const reference of usage.value?.references ?? []) {
    const items = grouped.get(reference.category) ?? []
    items.push(reference)
    grouped.set(reference.category, items)
  }
  return [...grouped].map(([key, items]) => ({ key, label: categoryLabels[key] ?? key, items }))
})
const targets = computed(() => candidates.value.filter(item => item.id !== tag.value?.id && item.kind === 'Physical' && props.canConfigureTag(item)))
const blocked = computed(() => (usage.value?.references ?? []).some(reference => reference.category === 'calculatedTag'))
const hasForbidden = computed(() => (usage.value?.references ?? []).some(reference => !reference.editable))
// 只有当前测点的引用查询成功、未在刷新、且不存在无法解析的配置时，才能把“无引用”当作可删除依据或允许替换。
const usageComplete = computed(() => !!usage.value && !loading.value && !error.value && !usage.value.unreadable)
let usageVersion = 0

function open(row: Tag): void {
  tag.value = row
  usage.value = null
  candidates.value = props.fallbackCandidates
  error.value = ''
  candidatesError.value = ''
  targetId.value = null
  notice.value = ''
  published.value = []
  visible.value = true
  void loadUsage()
  void loadCandidates()
}

async function loadCandidates(): Promise<void> {
  try {
    candidates.value = await tagApi.list()
    candidatesError.value = ''
  } catch (reason) {
    candidatesError.value = errorMessage(reason, tr('tagUsage.candidatesIncomplete'))
  }
}

function reset(): void {
  usageVersion++
  tag.value = null
  usage.value = null
  error.value = ''
  candidatesError.value = ''
  targetId.value = null
  notice.value = ''
  published.value = []
}

async function loadUsage(): Promise<void> {
  const current = tag.value
  if (!current) return
  const version = ++usageVersion
  loading.value = true
  error.value = ''
  try {
    const result = await tagApi.usage(current.id)
    // 切换测点后，前一个测点的迟到响应不能覆盖当前弹窗。
    if (version === usageVersion && tag.value?.id === current.id) usage.value = result
  } catch (reason) {
    if (version === usageVersion && tag.value?.id === current.id) {
      // 刷新失败时不能保留上一次结果，否则会拿旧引用清单做替换判断。
      usage.value = null
      error.value = tr('tagUsage.loadFailed', [errorMessage(reason, tr('tagsView.deleteFailed'))])
    }
  } finally {
    if (version === usageVersion) loading.value = false
  }
}

async function rebind(): Promise<void> {
  const row = tag.value, target = targetId.value
  if (!row || !target || !usageComplete.value) return
  const targetTag = candidates.value.find(item => item.id === target)
  const count = usage.value?.references.length ?? 0
  try {
    await ElMessageBox.confirm(
      tr('tagUsage.replaceConfirm', [count, row.name, targetTag?.name ?? `#${target}`]),
      tr('tagUsage.replace'),
      { type: 'warning', confirmButtonText: tr('tagUsage.replace'), cancelButtonText: tr('tagsView.cancel') })
  } catch { return }
  busy.value = true
  error.value = ''
  try {
    const result: TagRebindResult = await tagApi.rebind(row.id, target)
    published.value = result.publishedScreens ?? []
    const replaced = result.screens + result.templates + result.alarmRules + result.sequences + result.recipes
    notice.value = published.value.length
      ? tr('tagUsage.replaceDone', [replaced, published.value.length])
      : tr('tagUsage.replaceDoneNoPublish', [replaced])
    targetId.value = null
    emit('changed')
    await loadUsage()
  } catch (reason) {
    error.value = tr('tagUsage.replaceFailed', [errorMessage(reason, tr('tagsView.deleteFailed'))])
  } finally { busy.value = false }
}

defineExpose({ open })
</script>

<style scoped>
.usage-head { display: flex; align-items: center; gap: 8px; }
.usage-components { margin: 6px 0 0 16px; padding: 0; color: var(--scada-text-secondary); font-size: 12px; }
.usage-head .spacer { flex: 1; }
.usage-body { min-height: 80px; max-height: 320px; overflow: auto; margin: 10px 0; }
.usage-group h4 { margin: 12px 0 4px; font-size: 13px; }
.usage-group ul { margin: 0; padding-left: 18px; }
.usage-group li { display: flex; align-items: center; justify-content: space-between; gap: 8px; line-height: 1.8; font-size: 13px; }
.usage-replace { display: grid; gap: 8px; margin-top: 12px; padding-top: 12px; border-top: 1px solid var(--scada-border); }
</style>
