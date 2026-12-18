import { siteSuffix } from '../nav/siteStorage'

export type TagViewState = '' | 'bad' | 'stale' | 'missing'
export type TagViewQuality = 'all' | 'abnormal' | 'good'
export type TagViewSort = 'configuration' | 'abnormal'

export interface TagViewFilters {
  deviceId?: number
  search?: string
  quality: TagViewQuality
  state: TagViewState
  sort: TagViewSort
  deviceState: '' | 'offline'
}

export interface TagView {
  id: string
  name: string
  filters: TagViewFilters
}

const PREFIX = 'scada_tag_views_'
const MAX_VIEWS = 20

function storageKey(userName: string | null | undefined): string {
  return `${PREFIX}${siteSuffix()}_${userName || 'anon'}`
}

function normalize(raw: unknown): TagView[] {
  if (!Array.isArray(raw)) return []
  return raw.flatMap(item => {
    if (!item || typeof item !== 'object') return []
    const view = item as Partial<TagView>
    const filters = view.filters as Partial<TagViewFilters> | undefined
    if (typeof view.id !== 'string' || typeof view.name !== 'string' || !filters) return []
    const quality: TagViewQuality = filters.quality === 'abnormal' || filters.quality === 'good' ? filters.quality : 'all'
    const state: TagViewState = filters.state === 'bad' || filters.state === 'stale' || filters.state === 'missing' ? filters.state : ''
    const sort: TagViewSort = filters.sort === 'abnormal' ? 'abnormal' : 'configuration'
    const deviceState: '' | 'offline' = filters.deviceState === 'offline' ? 'offline' : ''
    return [{
      id: view.id,
      name: view.name,
      filters: {
        deviceId: typeof filters.deviceId === 'number' ? filters.deviceId : undefined,
        search: typeof filters.search === 'string' ? filters.search : '',
        quality,
        state,
        sort,
        deviceState
      }
    }]
  }).slice(0, MAX_VIEWS)
}

export function loadTagViews(userName: string | null | undefined): TagView[] {
  try {
    return normalize(JSON.parse(localStorage.getItem(storageKey(userName)) ?? '[]'))
  } catch {
    return []
  }
}

function write(userName: string | null | undefined, views: TagView[]): void {
  try {
    localStorage.setItem(storageKey(userName), JSON.stringify(views.slice(0, MAX_VIEWS)))
  } catch {
    /* quota */
  }
}

export function addTagView(userName: string | null | undefined, name: string, filters: TagViewFilters): TagView[] {
  const views = loadTagViews(userName)
  const view: TagView = {
    id: crypto.randomUUID?.() ?? `view-${Date.now()}`,
    name: name.trim().slice(0, 40),
    filters
  }
  const next = [view, ...views].slice(0, MAX_VIEWS)
  write(userName, next)
  return next
}

export function removeTagView(userName: string | null | undefined, id: string): TagView[] {
  const next = loadTagViews(userName).filter(view => view.id !== id)
  write(userName, next)
  return next
}