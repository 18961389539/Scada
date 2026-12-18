import { computed, reactive } from 'vue'

export type PopupWindowKind = 'layout' | 'screen'
export type PopupWindowState = 'open' | 'blocked'

export interface TrackedPopupWindow {
  key: string
  kind: PopupWindowKind
  label: string
  monitorLabel: string
  state: PopupWindowState
  openedAt: number
}

interface InternalPopupWindow extends TrackedPopupWindow {
  handle: Window | null
}

const entries = reactive<InternalPopupWindow[]>([])

/** 主界面展示用的窗口快照（不暴露 Window 句柄）。 */
export const trackedPopupWindows = computed<TrackedPopupWindow[]>(() =>
  entries.map(({ handle: _handle, ...entry }) => ({ ...entry }))
)
export const openPopupCount = computed(() => entries.filter(entry => entry.state === 'open').length)
export const blockedPopupCount = computed(() => entries.filter(entry => entry.state === 'blocked').length)

function removeKey(key: string): void {
  for (let index = entries.length - 1; index >= 0; index--) {
    if (entries[index]!.key === key) entries.splice(index, 1)
  }
}

export interface TrackPopupInput {
  kind: PopupWindowKind
  label: string
  monitorLabel: string
  handle: Window | null
}

/**
 * 登记一个弹出窗口。浏览器拦截或句柄已关闭时记为 blocked 并返回 false；
 * 成功打开时替换同 key 的旧记录并返回 true。
 */
export function trackPopupWindow(key: string, input: TrackPopupInput): boolean {
  removeKey(key)
  let open = false
  if (input.handle) {
    try { open = !input.handle.closed } catch { open = false }
  }
  entries.push({
    key,
    kind: input.kind,
    label: input.label,
    monitorLabel: input.monitorLabel,
    state: open ? 'open' : 'blocked',
    openedAt: Date.now(),
    handle: open ? input.handle : null
  })
  return open
}

export function untrackPopupWindow(key: string): void {
  removeKey(key)
}

export function dismissPopupWindow(key: string): void {
  removeKey(key)
}

/**
 * 轮询窗口句柄：已关闭的窗口立即从跟踪表清理，返回是否发生了清理。
 * 被拦截的记录没有句柄，保留到用户关闭提示或重新打开同一窗口。
 */
export function refreshPopupWindows(): boolean {
  let changed = false
  for (let index = entries.length - 1; index >= 0; index--) {
    const entry = entries[index]!
    if (entry.state !== 'open') continue
    const handle = entry.handle
    let closed = !handle
    if (handle) {
      try { closed = handle.closed } catch { closed = true }
    }
    if (closed) {
      entries.splice(index, 1)
      changed = true
    }
  }
  return changed
}

export function focusPopupWindow(key: string): boolean {
  const entry = entries.find(item => item.key === key)
  const handle = entry?.handle
  if (!entry || entry.state !== 'open' || !handle) return false
  try {
    handle.focus()
    return true
  } catch {
    removeKey(key)
    return false
  }
}

export function clearPopupWindows(): void {
  entries.splice(0)
}
