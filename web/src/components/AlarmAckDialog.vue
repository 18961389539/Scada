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
import { computed } from 'vue'
import { tr } from '../i18n'
import type { AlarmEvent } from '../types'
import { alarmMessage, levelLabel, levelType } from '../utils'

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
.ack-shortcut { margin: 8px 0 0; }
</style>
