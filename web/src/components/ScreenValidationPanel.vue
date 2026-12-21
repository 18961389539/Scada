<template>
  <div class="validation-panel" data-test="screen-validation-panel">
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="designer-issues-error" />
    <template v-else>
      <el-result v-if="!results.length" icon="success" :title="t('screenDesignerView.validationPassed')" :sub-title="t('screenDesignerView.validationPassedHint')">
        <template #extra>
          <p v-if="durationText" class="muted tiny" data-test="designer-validation-duration">{{ durationText }}</p>
        </template>
      </el-result>
      <template v-else>
        <p class="muted tiny summary" data-test="designer-issues-summary">{{ summaryText }}</p>
        <section v-if="errorItems.length" class="issue-section" data-test="designer-errors">
          <h4><el-tag type="danger" size="small">{{ t('publishValidation.severityError') }}</el-tag> {{ t('publishValidation.errorsHeading', [errorItems.length]) }}</h4>
          <div v-for="group in errorGroups" :key="group.ruleId" class="issue-category" :data-category="group.ruleId">
            <h5>{{ groupTitle(group) }}（{{ group.items.length }}）</h5>
            <ul class="issue-list">
              <li v-for="(item, i) in group.items" :key="i" :data-category="group.category || group.ruleId" :data-rule-id="group.ruleId" tabindex="0"
                @dblclick="locate(item)" @keydown.enter.prevent="locate(item)">
                <button type="button" class="issue-node" @click="locate(item)" @dblclick.stop="locate(item)">{{ issueLabel(item.nodeId) }}</button>：{{ item.message }}
              </li>
            </ul>
          </div>
        </section>
        <section v-if="warningItems.length" class="issue-section" data-test="designer-warnings">
          <h4><el-tag type="warning" size="small">{{ t('publishValidation.severityWarning') }}</el-tag> {{ t('publishValidation.warningsHeading', [warningItems.length]) }}</h4>
          <div v-for="group in warningGroups" :key="group.ruleId" class="issue-category" :data-category="group.ruleId">
            <h5>{{ groupTitle(group) }}（{{ group.items.length }}）</h5>
            <ul class="issue-list">
              <li v-for="(item, i) in group.items" :key="i" :data-category="group.category || group.ruleId" :data-rule-id="group.ruleId" tabindex="0"
                @dblclick="locate(item)" @keydown.enter.prevent="locate(item)">
                <button type="button" class="issue-node" @click="locate(item)" @dblclick.stop="locate(item)">{{ issueLabel(item.nodeId) }}</button>：{{ item.message }}
              </li>
            </ul>
          </div>
        </section>
        <p class="muted tiny" data-test="designer-issues-hint">{{ t('screenDesignerView.selectAnItemToLocateTheShapeOnTheCanvas') }}</p>
        <p class="muted tiny" data-test="designer-issues-dblclick-hint">{{ t('publishValidation.doubleClickHint') }}</p>
      </template>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { ScreenValidationItem } from '../screens/model'

const props = withDefaults(defineProps<{
  results: ScreenValidationItem[]
  error?: string
  checking?: boolean
  durationMs?: number | null
  issueLabel: (nodeId: string) => string
}>(), { error: '', checking: false, durationMs: null })
const emit = defineEmits<{ locate: [item: ScreenValidationItem]; recheck: [] }>()
const { t, te } = useI18n()

interface RuleGroup { ruleId: string; category: string; items: ScreenValidationItem[] }

function groupByRule(list: ScreenValidationItem[]): RuleGroup[] {
  const groups = new Map<string, RuleGroup>()
  for (const item of list) {
    const key = item.ruleId || 'other'
    let group = groups.get(key)
    if (!group) { group = { ruleId: key, category: item.category ?? '', items: [] }; groups.set(key, group) }
    group.items.push(item)
  }
  return [...groups.values()]
}

const errorItems = computed(() => props.results.filter(item => item.severity === 'error'))
const warningItems = computed(() => props.results.filter(item => item.severity !== 'error'))
const errorGroups = computed(() => groupByRule(errorItems.value))
const warningGroups = computed(() => groupByRule(warningItems.value))

function groupTitle(group: RuleGroup): string {
  // 规则编号稳定：优先用前端本地化标题（随界面语言切换），未知规则退回接口返回的标题。
  const key = `publishValidation.rules.${group.ruleId}`
  if (te(key)) return t(key)
  return group.items[0]?.ruleTitle || t('publishValidation.rules.other')
}

function formatMs(ms: number): string {
  if (!Number.isFinite(ms) || ms <= 0) return '0'
  return ms >= 100 ? String(Math.round(ms)) : String(Math.round(ms * 10) / 10)
}

const durationText = computed(() => props.durationMs == null ? '' : t('publishValidation.duration', [formatMs(props.durationMs)]))
const summaryText = computed(() => {
  const base = t('publishValidation.summary', [errorItems.value.length, warningItems.value.length])
  return durationText.value ? `${base} · ${durationText.value}` : base
})

function locate(item: ScreenValidationItem): void { emit('locate', item) }

// checking 只用于外部按钮的加载态；保留 emit 让父级在“重新检查”期间可禁用操作。
defineExpose({ checking: computed(() => props.checking), recheck: () => emit('recheck') })
</script>

<style scoped>
.validation-panel { min-height: 96px; }
.summary { margin: 0 0 10px; }
.issue-section { margin-top: 10px; }
.issue-section h4 { display: flex; align-items: center; gap: 6px; margin: 0 0 8px; font-size: 14px; }
.issue-category { margin-bottom: 10px; padding: 8px 10px; border: 1px solid #2b3a4d; border-radius: 6px; background: #0f1b2a; }
.issue-category h5 { margin: 0 0 6px; font-size: 13px; color: #cbd5e1; font-weight: 600; }
.issue-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
.issue-list li { padding: 5px 6px; border-radius: 4px; line-height: 1.5; font-size: 13px; color: #d8e3ef; cursor: pointer; }
.issue-list li:hover, .issue-list li:focus { background: #1a2a3d; outline: none; }
.issue-node { padding: 0 4px; border: 0; border-radius: 3px; background: transparent; color: #79bbff; font: inherit; cursor: pointer; text-decoration: underline; }
.issue-node:hover { background: #22364d; }
.muted { color: #8ea2b8; }
.tiny { font-size: 12px; }
</style>