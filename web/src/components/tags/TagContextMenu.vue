<template>
  <Teleport to="body">
    <div
      v-if="visible && tag"
      class="tag-context-menu"
      role="menu"
      :style="{ left: `${x}px`, top: `${y}px` }"
      data-test="tag-context-menu"
      @contextmenu.prevent
    >
      <div class="ctx-title" :title="tag.name">
        <span class="ctx-name">{{ tag.name }}</span>
        <span class="muted">#{{ tag.id }}</span>
      </div>
      <button type="button" role="menuitem" data-test="tag-diagnostics-menu" @click="$emit('diagnose', tag)">
        {{ $t('tagDiagnostics.open') }}
      </button>
      <button type="button" role="menuitem" data-test="tag-track-menu" @click="$emit('track', tag)">
        {{ $t('tagDiagnostics.trackMenu') }}
      </button>
    </div>
  </Teleport>
</template>

<script setup lang="ts">
import { onBeforeUnmount, onMounted } from 'vue'

export interface TagMenuTarget {
  id: number
  name: string
}

const props = defineProps<{ visible: boolean; x: number; y: number; tag: TagMenuTarget | null }>()
const emit = defineEmits<{
  diagnose: [tag: TagMenuTarget]
  track: [tag: TagMenuTarget]
  close: []
}>()

function onPointerDown(event: MouseEvent): void {
  const target = event.target as HTMLElement | null
  if (props.visible && !target?.closest('.tag-context-menu')) emit('close')
}
function onKeyDown(event: KeyboardEvent): void {
  if (props.visible && event.key === 'Escape') emit('close')
}
function onScroll(): void {
  if (props.visible) emit('close')
}

onMounted(() => {
  window.addEventListener('mousedown', onPointerDown, true)
  window.addEventListener('keydown', onKeyDown)
  window.addEventListener('scroll', onScroll, true)
})
onBeforeUnmount(() => {
  window.removeEventListener('mousedown', onPointerDown, true)
  window.removeEventListener('keydown', onKeyDown)
  window.removeEventListener('scroll', onScroll, true)
})
</script>

<style scoped>
.tag-context-menu {
  position: fixed;
  z-index: 4000;
  min-width: 168px;
  padding: 4px;
  border: 1px solid var(--el-border-color-light);
  border-radius: 6px;
  background: var(--el-bg-color-overlay);
  box-shadow: var(--el-box-shadow-light);
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.ctx-title {
  display: flex;
  gap: 6px;
  align-items: baseline;
  padding: 4px 8px 6px;
  font-size: 12px;
  border-bottom: 1px solid var(--el-border-color-lighter);
  margin-bottom: 2px;
}
.ctx-name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  max-width: 180px;
  font-weight: 600;
}
.tag-context-menu button {
  appearance: none;
  border: 0;
  background: transparent;
  color: var(--el-text-color-primary);
  text-align: left;
  font-size: 13px;
  padding: 6px 8px;
  border-radius: 4px;
  cursor: pointer;
}
.tag-context-menu button:hover,
.tag-context-menu button:focus-visible {
  background: var(--el-color-primary-light-9);
  color: var(--el-color-primary);
  outline: none;
}
</style>