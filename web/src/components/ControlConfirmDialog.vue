<template>
  <el-dialog v-model="visible" :title="$t('controlConfirmDialog.controlConfirmation')" width="480px" append-to-body data-test="control-confirm" @update:model-value="finish(false)">
    <div v-loading="loading">
      <el-descriptions v-if="check" :column="1" size="small" border>
        <el-descriptions-item :label="$t('controlConfirmDialog.actions')">{{ title }}</el-descriptions-item>
        <el-descriptions-item :label="$t('controlConfirmDialog.tags')">{{ check.tagName }}（#{{ check.tagId }}）</el-descriptions-item>
        <el-descriptions-item :label="$t('controlConfirmDialog.currentValueTargetValue')"><strong>{{ currentLabel }} → {{ value }}{{ unit ? ` ${unit}` : '' }}</strong></el-descriptions-item>
        <el-descriptions-item v-if="check.qualityReason" :label="$t('controlConfirmDialog.quality')">{{ check.qualityReason }}</el-descriptions-item>
        <el-descriptions-item v-if="check.limitMin != null || check.limitMax != null" :label="$t('controlConfirmDialog.operatingLimits')">[{{ check.limitMin ?? '-' }}, {{ check.limitMax ?? '-' }}]</el-descriptions-item>
        <el-descriptions-item v-if="check.maxStep != null" :label="$t('controlConfirmDialog.maxChangePerStep')">{{ check.maxStep }}</el-descriptions-item>
        <el-descriptions-item v-if="check.feedback" :label="$t('controlConfirmDialog.feedbackCondition')">{{ check.feedback }}</el-descriptions-item>
        <el-descriptions-item :label="$t('controlConfirmDialog.controlOwnership')">{{ check.mode === 'Local' ? $t('controlConfirmDialog.local') : $t('controlConfirmDialog.remote') }}</el-descriptions-item>
        <el-descriptions-item v-if="check.lockouts.length" :label="$t('controlConfirmDialog.tagOut')">{{ check.lockouts.join('；') }}</el-descriptions-item>
      </el-descriptions>
      <el-alert v-if="checkError" :title="checkError" type="error" :closable="false" show-icon style="margin-top: 8px" data-test="control-check-error" />
      <el-alert v-for="r in check?.refusals ?? []" :key="r" :title="r" type="error" :closable="false" show-icon style="margin-top: 8px" data-test="control-refusal" />
      <el-alert v-if="check && !check.refusals.length && check.dualApproval" type="warning" :closable="false" show-icon style="margin-top: 8px"
        :title="$t('controlConfirmDialog.tagRequiresDualApprovalAfter')" />
      <el-alert v-if="check && !check.refusals.length && !check.dualApproval" type="info" :closable="false" show-icon style="margin-top: 8px"
        :title="$t('controlConfirmDialog.afterConfirmationValuesWrittenSequentially')" />
    </div>
    <template #footer>
      <el-button @click="finish(false)">{{ $t('controlConfirmDialog.cancel') }}</el-button>
      <el-button type="primary" :disabled="!check || check.refusals.length > 0" data-test="control-confirm-ok" @click="finish(true)">{{ check?.dualApproval ? $t('controlConfirmDialog.submitApproval') : $t('controlConfirmDialog.confirmDownload') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue'
import { controlApi, type ControlCheck } from '../api/control'
import { controlConfirmCurrentLabel, controlConfirmKind } from './controlConfirmDisplay'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'

const visible = ref(false), loading = ref(false), check = ref<ControlCheck | null>(null), checkError = ref(''), title = ref(''), value = ref<number | string>(0), unit = ref('')
const currentLabel = computed(() => controlConfirmCurrentLabel(controlConfirmKind(value.value), check.value?.current, tr('controlConfirmDialog.noValidValue'), check.value?.qualityReason))
let resolver: ((ok: boolean) => void) | null = null
let generation = 0

function finish(ok: boolean): void { generation++; visible.value = false; const r = resolver; resolver = null; r?.(ok) }

// 先做服务端预检查（限幅、变化率、许可、就地/远程、挂牌），通过后由操作人确认；返回是否确认。
// 调用方已预检查时传入 loaded，避免同一目标重复请求。文本目标走 checkText，不把数值当前值当成文本。
function open(tagId: number, target: number | string, label: string, loaded?: ControlCheck | null, unitText?: string | null): Promise<boolean> {
  finish(false)
  const currentGeneration = generation
  title.value = label; value.value = target; unit.value = unitText ?? ''; check.value = loaded ?? null; checkError.value = ''; visible.value = true; loading.value = !loaded
  const decision = new Promise<boolean>(resolve => { resolver = resolve })
  if (loaded) return decision
  const request = typeof target === 'string' ? controlApi.checkText(tagId, target) : controlApi.check(tagId, target)
  void request.then(result => {
    if (currentGeneration === generation) check.value = result
  }).catch(e => {
    if (currentGeneration === generation) checkError.value = errorMessage(e, tr('controlConfirmDialog.controlCheckFailed'))
  }).finally(() => {
    if (currentGeneration === generation) loading.value = false
  })
  return decision
}
onBeforeUnmount(() => finish(false))
defineExpose({ open })
</script>
