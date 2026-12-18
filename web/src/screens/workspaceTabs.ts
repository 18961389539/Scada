// 工作台标签的纯状态操作：不依赖 Vue、路由、存储或 Element Plus。
// 视图只负责把结果接回响应式状态；这些函数可以直接单测，覆盖关闭/固定/历史等回归高发点。

export interface TabHistoryEntry {
  screenId: number
  name: string
}

export interface WorkspaceTab {
  key: number
  screenId: number
  name: string
  mounted: boolean
  pinned: boolean
  reloadNonce: number
  history: TabHistoryEntry[]
  index: number
  /** 用于“标签达上限时替换最久未使用”；不持久化 */
  lastActiveAt: number
}

export type WorkspaceLayout = 'single' | 'grid2' | 'grid3'

export const MAX_HISTORY = 20

// 标签上限与最大的 3×3 网格容量对齐：9 格可以填满，不会出现“上限 8 个、第 9 格永远空着”。
export const MAX_TABS = 9

export function gridCapacity(layout: WorkspaceLayout): number {
  return layout === 'grid2' ? 4 : layout === 'grid3' ? 9 : 0
}

export function normalizeHistory(
  history: unknown,
  screenId: number,
  name: string,
  maxHistory = MAX_HISTORY
): { history: TabHistoryEntry[]; index: number } {
  const entries: TabHistoryEntry[] = []
  if (Array.isArray(history)) {
    for (const item of history) {
      if (!item || typeof item !== 'object') continue
      const id = Number((item as { screenId?: unknown }).screenId)
      const label = (item as { name?: unknown }).name
      if (!Number.isSafeInteger(id) || id <= 0 || typeof label !== 'string') continue
      entries.push({ screenId: id, name: label })
      if (entries.length >= maxHistory) break
    }
  }
  if (!entries.length) return { history: [{ screenId, name }], index: 0 }
  let index = entries.findIndex(entry => entry.screenId === screenId)
  if (index < 0) {
    entries.push({ screenId, name })
    index = entries.length - 1
  }
  return { history: entries, index }
}

export function createTab(
  key: number,
  screenId: number,
  name: string,
  history?: TabHistoryEntry[],
  index?: number,
  pinned = false,
  now = Date.now()
): WorkspaceTab {
  const entries = history?.length ? history.slice(-MAX_HISTORY) : [{ screenId, name }]
  const safeIndex = index != null && Number.isSafeInteger(index) && index >= 0 && index < entries.length ? index : entries.length - 1
  const current = entries[safeIndex] ?? { screenId, name }
  return {
    key,
    screenId: current.screenId,
    name: current.name,
    mounted: false,
    pinned,
    reloadNonce: 0,
    history: entries,
    index: safeIndex,
    lastActiveAt: now
  }
}

/** 当前历史位置之后的分支会被截断；超过上限时保留最近的一段。 */
export function appendHistory(tab: WorkspaceTab, screenId: number, name: string, maxHistory = MAX_HISTORY): void {
  tab.history = [...tab.history.slice(0, tab.index + 1), { screenId, name }].slice(-maxHistory)
  tab.index = tab.history.length - 1
  applyHistory(tab)
}

export function stepHistory(tab: WorkspaceTab, delta: -1 | 1): boolean {
  const next = tab.index + delta
  if (next < 0 || next >= tab.history.length) return false
  tab.index = next
  applyHistory(tab)
  return true
}

export function jumpHistory(tab: WorkspaceTab, index: number): boolean {
  if (index < 0 || index >= tab.history.length || index === tab.index) return false
  tab.history = tab.history.slice(0, index + 1)
  tab.index = index
  applyHistory(tab)
  return true
}

export function applyHistory(tab: WorkspaceTab): void {
  const entry = tab.history[tab.index] ?? { screenId: tab.screenId, name: tab.name }
  tab.screenId = entry.screenId
  tab.name = entry.name
  tab.mounted = true
}

/** 删除指定标签；返回删除后的数组、被删标签和原位置。 */
export function removeTab(tabs: WorkspaceTab[], key: number): { tabs: WorkspaceTab[]; removed: WorkspaceTab | null; index: number } {
  const index = tabs.findIndex(tab => tab.key === key)
  if (index < 0) return { tabs, removed: null, index: -1 }
  const removed = tabs[index]
  return { tabs: [...tabs.slice(0, index), ...tabs.slice(index + 1)], removed, index }
}

/** 关闭当前标签后优先激活右侧，其次左侧；都没有时返回 null。 */
export function nextTabAfterRemoval(tabs: WorkspaceTab[], removedIndex: number): WorkspaceTab | null {
  return tabs[removedIndex] ?? tabs[removedIndex - 1] ?? null
}

export function keepTabs(tabs: WorkspaceTab[], keep: (tab: WorkspaceTab) => boolean): { kept: WorkspaceTab[]; removed: WorkspaceTab[] } {
  return { kept: tabs.filter(keep), removed: tabs.filter(tab => !keep(tab)) }
}

export function closeRightTabs(tabs: WorkspaceTab[], key: number): { kept: WorkspaceTab[]; removed: WorkspaceTab[]; index: number } {
  const index = tabs.findIndex(tab => tab.key === key)
  if (index < 0) return { kept: tabs, removed: [], index: -1 }
  const removed = tabs.slice(index + 1).filter(tab => !tab.pinned)
  const kept = tabs.filter((tab, at) => at <= index || tab.pinned)
  return { kept, removed, index }
}

/** 固定标签始终排在前面；同组内保持原顺序。 */
export function reorderPinned(tabs: WorkspaceTab[]): WorkspaceTab[] {
  return [...tabs.filter(tab => tab.pinned), ...tabs.filter(tab => !tab.pinned)]
}

/** 拖拽排序：跨越固定/未固定分组时拒绝，避免固定标签被拖到后面。 */
export function moveTab(tabs: WorkspaceTab[], from: number, to: number): WorkspaceTab[] | null {
  if (from === to || from < 0 || to < 0 || from >= tabs.length || to >= tabs.length) return null
  if (tabs[from].pinned !== tabs[to].pinned) return null
  const next = [...tabs]
  const [moved] = next.splice(from, 1)
  if (!moved) return null
  next.splice(to, 0, moved)
  return next
}

export function cycleTab(tabs: WorkspaceTab[], activeKey: number | null, delta: number): WorkspaceTab | null {
  if (!tabs.length) return null
  const index = Math.max(0, tabs.findIndex(tab => tab.key === activeKey))
  return tabs[(index + delta + tabs.length) % tabs.length] ?? null
}
