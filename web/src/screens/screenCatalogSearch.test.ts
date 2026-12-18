import { describe, expect, it } from 'vitest'
import type { ScreenSummary } from './model'
import { buildScreenHaystack, compareScreens, screenMatchesFilters, screenMatchesTerms, splitSearchTerms } from './screenCatalogSearch'

function screen(overrides: Partial<ScreenSummary> = {}): ScreenSummary {
  return {
    id: 1, name: 'Pump 2', revision: 1, publishedRevision: 2, updatedTs: 1000, updatedBy: 'Engineer',
    hasDraftChanges: false, layoutNames: [], publishedBy: 'operator', publishedTs: 900, ...overrides
  }
}

describe('screen catalog search', () => {
  it('matches name, editor and layout names ignoring case and whitespace', () => {
    const target = screen({ name: '3 号炉主画面', updatedBy: 'Wang', layoutNames: ['主布局'] })
    const haystack = buildScreenHaystack(target)
    expect(screenMatchesTerms(haystack, splitSearchTerms('  pump ENGINEER  '))).toBe(false)
    expect(screenMatchesTerms(haystack, splitSearchTerms('3号炉 Wang'))).toBe(true)
    expect(screenMatchesTerms(haystack, splitSearchTerms('主布局'))).toBe(true)
  })

  it('includes published author and extra tag/device terms', () => {
    const target = screen({ publishedBy: 'LiGong', updatedBy: 'Wang' })
    expect(screenMatchesTerms(buildScreenHaystack(target), splitSearchTerms('ligong'))).toBe(true)
    const withTags = buildScreenHaystack(target, ['3号炉温度', '3 号炉'])
    expect(screenMatchesTerms(withTags, splitSearchTerms('3 号炉温度'))).toBe(true)
  })

  it('stacks status, area, folder and search filters', () => {
    const target = screen({ id: 7, areaId: 2, folderId: 5, hasDraftChanges: true })
    const base = { terms: splitSearchTerms('pump'), haystack: () => 'pump', canFilterStatus: true, status: 'changed' as const, areaFilter: 2 as number | '', folderFilter: 5 as number | '' }
    expect(screenMatchesFilters(target, base)).toBe(true)
    expect(screenMatchesFilters(target, { ...base, areaFilter: -1 })).toBe(false)
    expect(screenMatchesFilters(target, { ...base, folderFilter: 0 })).toBe(false)
    expect(screenMatchesFilters(target, { ...base, status: 'published' })).toBe(true)
    expect(screenMatchesFilters({ ...target, hasDraftChanges: false }, base)).toBe(false)
  })

  it('sorts by updated, name, publisher and area with empty values last', () => {
    const older = screen({ id: 1, name: 'B', updatedTs: 1000, publishedBy: 'zhao', areaId: 3 })
    const newer = screen({ id: 2, name: 'A', updatedTs: 2000, publishedBy: '', areaId: 1 })
    const middle = screen({ id: 3, name: 'C', updatedTs: 1500, publishedBy: 'li', areaId: null })
    expect([older, newer, middle].sort((a, b) => compareScreens(a, b, 'updated')).map(item => item.id)).toEqual([2, 3, 1])
    expect([older, newer, middle].sort((a, b) => compareScreens(a, b, 'name')).map(item => item.id)).toEqual([2, 1, 3])
    expect([older, newer, middle].sort((a, b) => compareScreens(a, b, 'publishedBy')).map(item => item.id)).toEqual([3, 1, 2])
    const names: Record<number, string> = { 1: 'Zone 1', 3: 'Zone 2' }
    expect([older, newer, middle].sort((a, b) => compareScreens(a, b, 'area', id => names[id] ?? `#${id}`)).map(item => item.id)).toEqual([2, 1, 3])
  })
})
