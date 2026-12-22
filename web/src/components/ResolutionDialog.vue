<template>
  <el-dialog
    :model-value="modelValue" :title="$t('designerEfficiency.resolutionTitle')" width="620px" destroy-on-close
    data-test="resolution-dialog" @update:model-value="(value: boolean) => emit('update:modelValue', value)"
  >
    <el-form label-width="110px" size="small">
      <el-form-item :label="$t('designerEfficiency.targetResolution')">
        <el-radio-group v-model="preset" data-test="resolution-preset" @change="applyPreset">
          <el-radio-button v-for="item in RESOLUTION_PRESETS" :key="item.key" :value="item.key">{{ $t(`designerEfficiency.preset_${item.key}`) }}</el-radio-button>
          <el-radio-button value="custom">{{ $t('designerEfficiency.preset_custom') }}</el-radio-button>
        </el-radio-group>
      </el-form-item>
      <el-form-item :label="$t('designerEfficiency.canvasSize')">
        <el-input-number v-model="width" :min="320" :max="7680" :step="20" :disabled="preset !== 'custom'" data-test="resolution-width" />
        <span class="times">×</span>
        <el-input-number v-model="height" :min="200" :max="4320" :step="20" :disabled="preset !== 'custom'" data-test="resolution-height" />
      </el-form-item>
      <el-form-item :label="$t('designerEfficiency.defaultScaleRule')">
        <el-select v-model="rule" :aria-label="$t('designerEfficiency.defaultScaleRule')" data-test="resolution-rule">
          <el-option :label="$t('designerEfficiency.ruleNodeDefault')" value="default" />
          <el-option :label="$t('designerEfficiency.ruleStretch')" value="stretch" />
          <el-option :label="$t('designerEfficiency.ruleProportional')" value="proportional" />
          <el-option :label="$t('designerEfficiency.ruleFixed')" value="fixed" />
        </el-select>
        <p class="field-hint">{{ $t('designerEfficiency.resolutionRuleHint') }}</p>
      </el-form-item>
    </el-form>
    <div class="resolution-summary" data-test="resolution-summary">
      <p>{{ $t('designerEfficiency.resolutionSummary', [document.width, document.height, plan.document.width, plan.document.height, plan.changed, anchoredCount]) }}</p>
      <p class="muted tiny">{{ $t('designerEfficiency.resolutionAnchorHint') }}</p>
    </div>
    <template #footer>
      <el-button @click="emit('update:modelValue', false)">{{ $t('screenDesignerView.cancel') }}</el-button>
      <el-button type="primary" data-test="resolution-apply" @click="apply">{{ $t('designerEfficiency.applyResolution') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { ScreenDocument } from '../screens/model'
import { anchorOf, planResolutionAdapt, RESOLUTION_PRESETS, type ScaleRule } from '../screens/resolutionAdapter'

const props = defineProps<{ modelValue: boolean; document: ScreenDocument }>()
const emit = defineEmits<{ 'update:modelValue': [value: boolean]; apply: [document: ScreenDocument] }>()

const preset = ref('1080p')
const width = ref(1920)
const height = ref(1080)
const rule = ref<'default' | ScaleRule>('default')

const plan = computed(() => planResolutionAdapt(props.document, {
  width: width.value, height: height.value,
  rule: rule.value === 'default' ? undefined : rule.value
}))
const anchoredCount = computed(() => props.document.nodes.filter(node => {
  const anchor = anchorOf(node)
  return anchor.x !== 0 || anchor.y !== 0 || (node.scaleRule && node.scaleRule !== 'stretch')
}).length)

function applyPreset(): void {
  if (preset.value === 'custom') return
  const item = RESOLUTION_PRESETS.find(entry => entry.key === preset.value)
  if (item) { width.value = item.width; height.value = item.height }
}
function apply(): void {
  emit('apply', plan.value.document)
  emit('update:modelValue', false)
}
watch(() => props.modelValue, visible => {
  if (!visible) return
  width.value = props.document.width; height.value = props.document.height
  const matched = RESOLUTION_PRESETS.find(item => item.width === props.document.width && item.height === props.document.height)
  preset.value = matched?.key ?? 'custom'
})
</script>

<style scoped>
.times { margin: 0 6px; color: var(--scada-text-muted); }
.resolution-summary { padding: 8px 10px; border: 1px solid var(--scada-border); border-radius: 6px; background: var(--scada-panel-muted); font-size: 13px; }
.resolution-summary p { margin: 0 0 4px; }
.muted { color: var(--scada-text-muted); }
.tiny { font-size: 12px; }
.field-hint { width: 100%; margin: 4px 0 0; font-size: 12px; color: var(--scada-text-muted); }
</style>