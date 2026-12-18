<template>
  <el-dialog
    v-model="visible" :title="$t(mode === 'ack' ? 'alarmsView.acknowledgeAlarm' : 'alarmsView.addNote')"
    width="min(460px, calc(100vw - 24px))" :close-on-click-modal="!saving"
    :close-on-press-escape="!saving" :show-close="!saving" @keydown="onKey"
  >
    <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon class="ack-error" :data-test="errorTestId" />
    <el-alert v-if="notice" :title="notice === 'critical' ? $t('alarmUx.pendingCritical') : $t('alarmUx.pendingUpdate')" type="warning" :closable="false" show-icon class="ack-error" data-test="ack-pending-notice" />
    <div v-if="alarm" class="ack-context">
      <div class="ack-heading">
        <el-tag class="alarm-level-tag" :data-level="alarm.level" :type="levelType(alarm.level)" size="small">{{ levelLabel(alarm.level) }}</el-tag>
        <strong>{{ alarmMessage(alarm) }}</strong>
      </div>
      <div v-if="source" class="ack-meta">{{ $t('alarmListReview.source') }}: {{ source }}</div>
      <div v-if="valueText" class="ack-meta" data-test="ack-dialog-value">{{ $t('alarmsView.value') }}: {{ valueText }}</div>
      <div v-if="mode === 'ack'" class="ack-meta" data-test="ack-dialog-state">{{ $t(alarm.endTs == null ? 'layoutMonitor.activeUnack' : 'layoutMonitor.returnedUnack') }}</div>
    </div>
    <p v-if="mode === 'ack'" class="ack-meta ack-explanation">{{ $t('alarmUx.ackMeaning') }}</p>
    <div v-if="mode === 'ack' && alarm?.level === 'Critical' && actionText" class="ack-guidance" data-test="ack-guidance">
      <div class="ack-guidance-title">{{ $t('alarmUx.guidanceActionTitle') }}</div>
      <div class="ack-guidance-body" :class="{ 'is-clamped': !guidanceOpen && guidanceLong }" data-test="ack-guidance-action">{{ actionText }}</div>
      <el-button v-if="guidanceLong" link type="primary" size="small" data-test="ack-guidance-toggle" @click="guidanceOpen = !guidanceOpen">{{ $t(guidanceOpen ? 'alarmUx.guidanceCollapse' : 'alarmUx.guidanceExpand') }}</el-button>
    </div>
    <el-input
      v-model="note" :disabled="saving" type="textarea" :rows="3" maxlength="1000" show-word-limit
      :aria-label="noteLabel" :aria-required="mode === 'ack' && alarm?.level === 'Critical' ? true : undefined"
      :placeholder="noteLabel" data-test="note-input"
    />
    <p v-if="allowNext && mode === 'ack'" class="ack-meta ack-shortcut" data-test="ack-shortcut-hint">{{ $t('alarmUx.ackShortcutHint', [modKey]) }}</p>
    <template #footer>
      <el-button :disabled="saving" @click="visible = false">{{ $t('alarmsView.cancel') }}</el-button>
      <el-button :type="allowNext && mode === 'ack' ? 'default' : 'primary'" :loading="saving" data-test="note-submit" @click="$emit('submit', false)">{{ $t(mode === 'ack' ? 'alarmsView.confirm' : 'alarmsView.save') }}</el-button>
      <el-button v-if="allowNext && mode === 'ack'" type="primary" :loading="saving" data-test="ack-and-next" @click="$emit('submit', true)">{{ $t('alarmUx.ackAndNext') }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { alarmApi } from '../api'
import { tr } from '../i18n'
import type { AlarmEvent, AlarmTimeline } from '../types'
import { alarmMessage, levelLabel, levelType, localizedText } from '../utils'

const props = withDefaults(defineProps<{
  alarm: AlarmEvent | null
  mode?: 'ack' | 'note'
  source?: string
  valueText?: string
  saving: boolean
  error: string
  errorTestId?: string
  allowNext?: boolean
  notice?: '' | 'critical' | 'update'
}>(), { mode: 'ack', errorTestId: 'ack-error', notice: '' })
const visible = defineModel<boolean>('visible', { required: true })
const note = defineModel<string>('note', { required: true })
const emit = defineEmits<{ submit: [continueNext: boolean] }>()
const modKey = /Mac|iPhone|iPod|iPad/i.test(navigator.platform) ? '⌘' : 'Ctrl'
const noteLabel = computed(() => tr(props.mode === 'note' ? 'alarmsView.note'
  : props.alarm?.level === 'Critical' ? 'alarmUx.ackNoteRequired' : 'alarmsView.handlingNoteOptional'))
const guidance = ref<AlarmTimeline['guidance'] | null>(null)
const guidanceCache = new Map<number, AlarmTimeline['guidance'] | null>()
const guidanceOpen = ref(false)
let guidanceSeq = 0
const actionText = computed(() => localizedText(guidance.value?.action, guidance.value?.actionEn).trim())
const guidanceLong = computed(() => actionText.value.length > 48)
watch([visible, () => props.alarm?.id ?? 0, () => props.mode, () => props.alarm?.level], async ([open, id, mode, level]) => {
  const seq = ++guidanceSeq
  guidance.value = null
  guidanceOpen.value = false
  if (!open || !id || mode !== 'ack' || level !== 'Critical') return
  if (guidanceCache.has(id)) { guidance.value = guidanceCache.get(id) ?? null; return }
  try {
    const timeline = await alarmApi.timeline(id)
    if (seq !== guidanceSeq) return
    const found = timeline?.guidance ?? null
    guidanceCache.set(id, found)
    guidance.value = found
  } catch {
    // 建议动作读取失败不阻塞确认；操作员仍可从处理记录查看完整时间线。
  }
}, { immediate: true })

function onKey(event: KeyboardEvent): void {
  if (!visible.value || props.saving || event.defaultPrevented || event.isComposing || event.keyCode === 229) return
  if (event.key !== 'Enter' || !(event.ctrlKey || event.metaKey) || event.altKey) return
  event.preventDefault()
  emit('submit', !!props.allowNext && props.mode === 'ack')
}
</script>

<style scoped>
.ack-error, .ack-context { margin-bottom: 10px; }
.ack-context { display: grid; gap: 4px; overflow-wrap: anywhere; }
.ack-heading { display: flex; align-items: flex-start; gap: 8px; color: var(--scada-text); }
.ack-heading strong { min-width: 0; }
.ack-meta { color: var(--scada-text-secondary); font-size: 12px; }
.ack-explanation { margin: 0 0 8px; }
.ack-guidance { margin: 0 0 8px; padding: 8px 10px; border: 1px solid var(--scada-border); border-radius: 4px; background: var(--scada-panel-muted); overflow-wrap: anywhere; }
.ack-guidance-title { margin-bottom: 2px; color: var(--scada-text-secondary); font-size: 12px; font-weight: 600; }
.ack-guidance-body { color: var(--scada-text); font-size: 13px; line-height: 1.5; white-space: pre-wrap; }
.ack-guidance-body.is-clamped { display: -webkit-box; overflow: hidden; -webkit-line-clamp: 2; -webkit-box-orient: vertical; }
.ack-shortcut { margin: 8px 0 0; }
</style>
