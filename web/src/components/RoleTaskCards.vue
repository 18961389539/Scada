<template>
  <section v-if="tasks.length" class="role-tasks" data-test="role-tasks">
    <div class="role-tasks-head">
      <strong>{{ $t('tasks.section') }}</strong>
      <span class="tiny muted">{{ $t('tasks.hint') }}</span>
      <span class="spacer" />
      <el-button v-if="dismissed" link size="small" data-test="role-tasks-restore" @click="restore">{{ $t('tasks.restore') }}</el-button>
      <template v-else>
        <el-button link size="small" data-test="role-tasks-toggle" @click="toggle">{{ $t(collapsed ? 'tasks.expand' : 'tasks.collapse') }}</el-button>
        <el-button link size="small" data-test="role-tasks-dismiss" @click="dismiss">{{ $t('tasks.dismiss') }}</el-button>
      </template>
    </div>
    <div v-if="!dismissed && !collapsed" class="role-tasks-grid">
      <button v-for="task in tasks" :key="task.id" type="button" class="role-task" :data-test="`role-task-${task.id}`" @click="open(task)">
        <span class="role-task-title">{{ $t(task.titleKey) }}</span>
        <span class="role-task-hint">{{ $t(task.hintKey) }}</span>
      </button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { taskCardsFor, type TaskDef } from '../tasks/catalog'
import { useAuthStore } from '../stores/auth'

const props = withDefaults(defineProps<{ defaultCollapsed?: boolean }>(), { defaultCollapsed: false })
const router = useRouter()
const auth = useAuthStore()
const tasks = computed(() => taskCardsFor(auth.user))
const collapsed = ref(false)
const dismissed = ref(false)

function key(name: string): string {
  return `scada_${name}_${auth.user?.userName || 'anon'}`
}

function readFlag(name: string): boolean {
  try { return localStorage.getItem(key(name)) === '1' } catch { return false }
}

function writeFlag(name: string, value: boolean): void {
  try {
    if (value) localStorage.setItem(key(name), '1')
    else localStorage.removeItem(key(name))
  } catch {
    /* local storage unavailable */
  }
}

watch([tasks, () => props.defaultCollapsed], () => {
  collapsed.value = readFlag('task_cards_collapsed') ||
    (props.defaultCollapsed && !readFlag('task_cards_expanded'))
  dismissed.value = readFlag('task_cards_dismissed')
}, { immediate: true })

function toggle(): void {
  collapsed.value = !collapsed.value
  writeFlag('task_cards_collapsed', collapsed.value)
  writeFlag('task_cards_expanded', !collapsed.value)
}

function dismiss(): void {
  dismissed.value = true
  writeFlag('task_cards_dismissed', true)
}

function restore(): void {
  dismissed.value = false
  writeFlag('task_cards_dismissed', false)
}

function open(task: TaskDef): void {
  void router.push(task.target)
}
</script>

<style scoped>
.role-tasks { padding: 12px 16px; border: 1px solid var(--el-border-color); border-radius: 8px; margin-bottom: 16px; background: var(--el-bg-color); }
.role-tasks-head { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.role-tasks-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 220px), 1fr)); gap: 8px; margin-top: 10px; }
.role-task { display: flex; flex-direction: column; align-items: flex-start; gap: 4px; padding: 10px 12px; border: 1px solid var(--el-border-color); border-radius: 8px; background: var(--el-fill-color-lighter); color: var(--el-text-color-primary); text-align: left; cursor: pointer; font: inherit; }
.role-task:hover, .role-task:focus-visible { border-color: var(--el-color-primary); }
.role-task:focus-visible { outline: 2px solid var(--el-color-primary); outline-offset: 2px; }
.role-task-title { font-weight: 600; }
.role-task-hint { font-size: 12px; line-height: 1.5; color: var(--el-text-color-secondary); }
</style>