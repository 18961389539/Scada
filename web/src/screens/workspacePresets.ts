import { MAX_TABS, type WorkspaceLayout } from './workspaceTabs'

/** 命名标签组预设：把一组画面、当前激活项与布局持久化到本机账号下，换班或重启后可一键调出。 */
export interface WorkspacePresetScreen {
  screenId: number
  name: string
  pinned?: boolean
}

export interface WorkspacePreset {
  id: string
  name: string
  screens: WorkspacePresetScreen[]
  activeIndex: number
  layout: WorkspaceLayout
  createdAt: number
  updatedAt: number
}

export interface WorkspacePresetStore {
  presets: WorkspacePreset[]
  defaultId: string | null
}

export const MAX_PRESETS = 30
export const MAX_PRESET_NAME = 40

export function validatePresetName(value: string): 'empty' | 'too-long' | null {
  const name = value.trim()
  if (!name) return 'empty'
  if (name.length > MAX_PRESET_NAME) return 'too-long'
  return null
}

function normalizeLayout(value: unknown): WorkspaceLayout {
  return value === 'grid2' || value === 'grid3' ? value : 'single'
}

function normalizePreset(raw: unknown): WorkspacePreset | null {
  if (!raw || typeof raw !== 'object') return null
  const record = raw as Record<string, unknown>
  const id = typeof record.id === 'string' ? record.id.trim() : ''
  const name = typeof record.name === 'string' ? record.name.trim().slice(0, MAX_PRESET_NAME) : ''
  if (!id || !name || !Array.isArray(record.screens)) return null
  const screens: WorkspacePresetScreen[] = []
  const seen = new Set<number>()
  for (const item of record.screens) {
    if (!item || typeof item !== 'object') continue
    const screenId = Number((item as { screenId?: unknown }).screenId)
    const label = (item as { name?: unknown }).name
    if (!Number.isSafeInteger(screenId) || screenId <= 0 || typeof label !== 'string' || seen.has(screenId)) continue
    seen.add(screenId)
    const entry: WorkspacePresetScreen = { screenId, name: label.slice(0, 100) }
    if ((item as { pinned?: unknown }).pinned) entry.pinned = true
    screens.push(entry)
    if (screens.length >= MAX_TABS) break
  }
  if (!screens.length) return null
  const activeRaw = Number(record.activeIndex)
  const activeIndex = Number.isSafeInteger(activeRaw) && activeRaw >= 0 && activeRaw < screens.length ? activeRaw : 0
  const createdAtRaw = Number(record.createdAt)
  const updatedAtRaw = Number(record.updatedAt)
  const createdAt = Number.isFinite(createdAtRaw) && createdAtRaw > 0 ? createdAtRaw : 0
  const updatedAt = Number.isFinite(updatedAtRaw) && updatedAtRaw > 0 ? updatedAtRaw : createdAt
  return { id, name, screens, activeIndex, layout: normalizeLayout(record.layout), createdAt, updatedAt }
}

export function parsePresetStore(raw: string | null): WorkspacePresetStore {
  if (!raw) return { presets: [], defaultId: null }
  try {
    const parsed = JSON.parse(raw) as unknown
    if (!parsed || typeof parsed !== 'object') return { presets: [], defaultId: null }
    const record = parsed as Record<string, unknown>
    const presets: WorkspacePreset[] = []
    const ids = new Set<string>()
    if (Array.isArray(record.presets)) {
      for (const item of record.presets) {
        const preset = normalizePreset(item)
        if (!preset || ids.has(preset.id)) continue
        ids.add(preset.id)
        presets.push(preset)
        if (presets.length >= MAX_PRESETS) break
      }
    }
    const defaultId = typeof record.defaultId === 'string' && ids.has(record.defaultId) ? record.defaultId : null
    return { presets, defaultId }
  } catch {
    return { presets: [], defaultId: null }
  }
}

export function serializePresetStore(store: WorkspacePresetStore): string {
  return JSON.stringify({ presets: store.presets, defaultId: store.defaultId })
}

export function findPresetByName(store: WorkspacePresetStore, name: string): WorkspacePreset | null {
  const normalized = name.trim()
  return store.presets.find(preset => preset.name === normalized) ?? null
}

/** 新增或按 id 覆盖；超过上限时优先淘汰最久未更新的非默认项。 */
export function upsertPreset(store: WorkspacePresetStore, preset: WorkspacePreset, max = MAX_PRESETS): WorkspacePresetStore {
  const exists = store.presets.some(item => item.id === preset.id)
  let presets = exists
    ? store.presets.map(item => (item.id === preset.id ? preset : item))
    : [...store.presets, preset]
  if (presets.length > max) {
    const protectedIds = new Set([preset.id, store.defaultId].filter((id): id is string => !!id))
    const removable = presets
      .filter(item => !protectedIds.has(item.id))
      .sort((left, right) => left.updatedAt - right.updatedAt)
    const drop = new Set(removable.slice(0, presets.length - max).map(item => item.id))
    presets = presets.filter(item => !drop.has(item.id))
  }
  return { presets, defaultId: store.defaultId }
}

export function removePreset(store: WorkspacePresetStore, id: string): WorkspacePresetStore {
  const presets = store.presets.filter(item => item.id !== id)
  return { presets, defaultId: store.defaultId === id ? null : store.defaultId }
}

/** 传入不存在的 id 视为取消默认；传 null 同样取消。 */
export function setDefaultPreset(store: WorkspacePresetStore, id: string | null): WorkspacePresetStore {
  const defaultId = id && store.presets.some(item => item.id === id) ? id : null
  return { presets: store.presets, defaultId }
}

export function defaultPreset(store: WorkspacePresetStore): WorkspacePreset | null {
  return store.defaultId ? store.presets.find(item => item.id === store.defaultId) ?? null : null
}
