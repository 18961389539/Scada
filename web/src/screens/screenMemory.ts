import type { MonitorInfo } from '../components/console/windowing'

export interface StoredMonitor { label: string; left: number; top: number; width: number; height: number }

interface CatalogMemory { favorites: number[]; recent: number[] }

const catalogKey = (userId: number) => `scada-screen-catalog:${userId}`
const monitorKey = (userId: number) => `scada-screen-monitor:${userId}`
const runIntentKey = (userId: number) => `scada-screen-run:${userId}`
const RUN_INTENT_TTL_MS = 120_000
const ids = (value: unknown): number[] => Array.isArray(value)
  ? [...new Set(value.filter((id): id is number => Number.isSafeInteger(id) && id > 0))].slice(0, 1000)
  : []

export function readCatalogMemory(userId: number | null | undefined): CatalogMemory {
  if (!userId) return { favorites: [], recent: [] }
  try {
    const stored = JSON.parse(localStorage.getItem(catalogKey(userId)) ?? '{}') as { favorites?: unknown; recent?: unknown }
    return { favorites: ids(stored?.favorites), recent: ids(stored?.recent).slice(0, 8) }
  } catch { return { favorites: [], recent: [] } }
}

function writeCatalog(userId: number, memory: CatalogMemory): void {
  try { localStorage.setItem(catalogKey(userId), JSON.stringify(memory)) } catch { /* the choice stays in this window */ }
}

export function toggleScreenFavorite(userId: number | null | undefined, id: number): number[] {
  const memory = readCatalogMemory(userId)
  if (!userId) return memory.favorites
  memory.favorites = memory.favorites.includes(id) ? memory.favorites.filter(previous => previous !== id) : [...memory.favorites, id]
  writeCatalog(userId, memory)
  return memory.favorites
}

export function rememberScreen(userId: number | null | undefined, id: number): void {
  if (!userId || !Number.isSafeInteger(id) || id <= 0) return
  const memory = readCatalogMemory(userId)
  if (memory.recent[0] === id) return
  memory.recent = [id, ...memory.recent.filter(previous => previous !== id)].slice(0, 8)
  writeCatalog(userId, memory)
}

// 从画面列表点「运行 Vn」时记下当时看到的发布版本，运行页只消费一次：
// 列表可能过期，运行页加载后拿实际发布版本与它比对，不一致就提示用户。
interface RunIntent { revision: number; at: number }
function readRunIntents(userId: number | null | undefined): Record<string, RunIntent> {
  if (!userId) return {}
  try {
    const stored = JSON.parse(localStorage.getItem(runIntentKey(userId)) ?? '{}') as Record<string, Partial<RunIntent>>
    const intents: Record<string, RunIntent> = {}
    for (const [key, value] of Object.entries(stored ?? {})) {
      if (Number.isSafeInteger(Number(key)) && typeof value?.revision === 'number' && Number.isInteger(value.revision) && typeof value?.at === 'number') {
        intents[key] = { revision: value.revision, at: value.at }
      }
    }
    return intents
  } catch { return {} }
}
export function rememberRunIntent(userId: number | null | undefined, screenId: number, publishedRevision: number): void {
  if (!userId || !Number.isSafeInteger(screenId) || screenId <= 0 || !Number.isInteger(publishedRevision) || publishedRevision <= 0) return
  const intents = readRunIntents(userId)
  intents[screenId] = { revision: publishedRevision, at: Date.now() }
  try { localStorage.setItem(runIntentKey(userId), JSON.stringify(intents)) } catch { /* 记不住时运行页不做版本比对 */ }
}
export function consumeRunIntent(userId: number | null | undefined, screenId: number): number | null {
  if (!userId || !Number.isSafeInteger(screenId) || screenId <= 0) return null
  const intents = readRunIntents(userId)
  const entry = intents[screenId]
  if (!entry) return null
  delete intents[screenId]
  try { localStorage.setItem(runIntentKey(userId), JSON.stringify(intents)) } catch { /* ignore */ }
  return Date.now() - entry.at > RUN_INTENT_TTL_MS ? null : entry.revision
}

export function readScreenMonitor(userId: number | null | undefined): StoredMonitor | null {
  if (!userId) return null
  try {
    const stored = JSON.parse(localStorage.getItem(monitorKey(userId)) ?? 'null') as Partial<StoredMonitor> | null
    if (!stored || typeof stored.label !== 'string' || !['left', 'top', 'width', 'height'].every(key => Number.isFinite(stored[key as keyof StoredMonitor]))) return null
    return { label: stored.label, left: stored.left!, top: stored.top!, width: stored.width!, height: stored.height! }
  } catch { return null }
}

export function writeScreenMonitor(userId: number | null | undefined, monitor: MonitorInfo): void {
  if (!userId) return
  const stored: StoredMonitor = { label: monitor.label, left: monitor.left, top: monitor.top, width: monitor.width, height: monitor.height }
  try { localStorage.setItem(monitorKey(userId), JSON.stringify(stored)) } catch { /* the dialog remains available */ }
}

export function matchMonitor(saved: StoredMonitor, monitors: MonitorInfo[]): number {
  const exact = monitors.findIndex(item => item.label === saved.label && item.width === saved.width && item.height === saved.height && item.left === saved.left && item.top === saved.top)
  if (exact >= 0) return exact
  const matches = monitors.map((item, index) => ({ item, index })).filter(({ item }) => item.label === saved.label && item.width === saved.width && item.height === saved.height)
  return matches.length === 1 ? matches[0].index : -1
}
