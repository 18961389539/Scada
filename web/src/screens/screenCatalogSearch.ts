import type { ScreenSummary } from './model'

// 画面目录的筛选与排序：集中成纯函数，ScreensView 与单测共用同一套匹配语义。
export type ScreenSort = 'updated' | 'name' | 'publishedBy' | 'area'
export type ScreenStatusFilter = 'all' | 'published' | 'draft' | 'changed'

export const screenSorts: readonly ScreenSort[] = ['updated', 'name', 'publishedBy', 'area']

// 现场常把「3 号炉」写成「3号炉」：统一转小写并去掉空白后再比较。
export function normalizeSearchText(value: string): string {
  return value.toLocaleLowerCase().replace(/\s+/g, '')
}

export function splitSearchTerms(search: string): string[] {
  return search.trim().split(/\s+/).map(normalizeSearchText).filter(Boolean)
}

// 搜索文本 = 画面名 + 修改人 + 发布人 + 布局名 + 扩展词（测点名/设备名）。
export function buildScreenHaystack(screen: ScreenSummary, extraTerms?: readonly string[] | null): string {
  const parts = [screen.name, screen.updatedBy, screen.publishedBy ?? '', ...(screen.layoutNames ?? []), ...(extraTerms ?? [])]
  return normalizeSearchText(parts.filter(Boolean).join(' '))
}

export function screenMatchesTerms(haystack: string, terms: readonly string[]): boolean {
  return terms.every(term => haystack.includes(term))
}

export interface ScreenCatalogFilters {
  terms: readonly string[]
  haystack: (screen: ScreenSummary) => string
  canFilterStatus: boolean
  status: ScreenStatusFilter
  areaFilter: number | ''
  folderFilter: number | ''
}

export function screenMatchesFilters(screen: ScreenSummary, filters: ScreenCatalogFilters): boolean {
  if (filters.canFilterStatus) {
    if (filters.status === 'published' && !screen.publishedRevision) return false
    if (filters.status === 'draft' && screen.publishedRevision) return false
    if (filters.status === 'changed' && (!screen.publishedRevision || !screen.hasDraftChanges)) return false
  }
  if (filters.areaFilter !== '') {
    if (filters.areaFilter === -1 ? screen.areaId != null : screen.areaId !== filters.areaFilter) return false
  }
  if (filters.folderFilter === 0 && screen.folderId != null) return false
  if (typeof filters.folderFilter === 'number' && filters.folderFilter > 0 && screen.folderId !== filters.folderFilter) return false
  return screenMatchesTerms(filters.haystack(screen), filters.terms)
}

function byName(a: ScreenSummary, b: ScreenSummary): number {
  return a.name.localeCompare(b.name, undefined, { numeric: true }) || a.id - b.id
}

function byUpdated(a: ScreenSummary, b: ScreenSummary): number {
  return b.updatedTs - a.updatedTs || b.id - a.id
}

export function compareScreens(a: ScreenSummary, b: ScreenSummary, sort: ScreenSort, areaName: (id: number) => string = id => `#${id}`): number {
  if (sort === 'name') return byName(a, b)
  if (sort === 'publishedBy') {
    const pa = (a.publishedBy ?? '').trim()
    const pb = (b.publishedBy ?? '').trim()
    if (!pa && pb) return 1
    if (pa && !pb) return -1
    return pa.localeCompare(pb, undefined, { numeric: true }) || (b.publishedTs ?? 0) - (a.publishedTs ?? 0) || byName(a, b)
  }
  if (sort === 'area') {
    if (a.areaId == null && b.areaId != null) return 1
    if (a.areaId != null && b.areaId == null) return -1
    const ka = a.areaId == null ? '' : (areaName(a.areaId) || `#${a.areaId}`)
    const kb = b.areaId == null ? '' : (areaName(b.areaId) || `#${b.areaId}`)
    return ka.localeCompare(kb, undefined, { numeric: true }) || byUpdated(a, b)
  }
  return byUpdated(a, b)
}
