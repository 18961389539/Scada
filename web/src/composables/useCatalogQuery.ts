import { computed, reactive, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'

const DRAFT_PREFIX = 'scada_catalog_draft:'

export function useCatalogQuery(defaults: Record<string, string>) {
  const route = useRoute(), router = useRouter()
  const applied = computed(() => {
    const values: Record<string, string> = {}
    for (const [key, fallback] of Object.entries(defaults)) {
      const value = route.query[key]
      values[key] = typeof value === 'string' ? value : fallback
    }
    return values
  })
  // 弱网下尚未点「查询」的输入内容按路由暂存在 sessionStorage：
  // 断网重载/崩溃恢复后草稿仍在，已应用的筛选条件则始终在地址栏里。
  const draftKey = (): string => `${DRAFT_PREFIX}${route.path}`
  function readStoredDraft(): Record<string, string> {
    try {
      const raw = sessionStorage.getItem(draftKey())
      if (!raw) return {}
      const parsed = JSON.parse(raw) as Record<string, unknown>
      const restored: Record<string, string> = {}
      for (const key of Object.keys(defaults)) {
        const value = parsed[key]
        if (typeof value === 'string' && value !== applied.value[key]) restored[key] = value
      }
      return restored
    } catch {
      return {}
    }
  }
  const draft = reactive({ ...applied.value, ...readStoredDraft() })
  watch(() => JSON.stringify(applied.value), () => Object.assign(draft, applied.value))
  watch(draft, value => {
    try {
      const pendingKeys = Object.keys(defaults).filter(key => (value[key] ?? '').trim() !== applied.value[key])
      if (!pendingKeys.length) sessionStorage.removeItem(draftKey())
      else sessionStorage.setItem(draftKey(), JSON.stringify(Object.fromEntries(pendingKeys.map(key => [key, value[key]]))))
    } catch {
      // sessionStorage 不可用（隐私模式/配额满）时仅失去草稿恢复，不影响筛选本身。
    }
  }, { deep: true })
  const pending = computed(() => Object.keys(defaults).some(key => draft[key]?.trim() !== applied.value[key]))
  async function apply(reset = false): Promise<boolean> {
    const query = { ...route.query }
    for (const [key, fallback] of Object.entries(defaults)) {
      const value = reset ? fallback : (draft[key] ?? fallback).trim()
      if (value === fallback) delete query[key]
      else query[key] = value
    }
    delete query.page
    const changed = Object.keys(defaults).some(key => query[key] !== route.query[key])
    await router.replace({ query })
    Object.assign(draft, applied.value)
    return changed
  }
  const page = computed({
    get: () => {
      const value = Number(route.query.page)
      return Number.isSafeInteger(value) && value > 0 ? value : 1
    },
    set: value => { void router.replace({ query: { ...route.query, page: value > 1 ? String(value) : undefined } }) }
  })
  return { applied, draft, pending, apply, page }
}