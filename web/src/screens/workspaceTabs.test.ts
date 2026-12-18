import { describe, expect, it } from 'vitest'
import {
  MAX_HISTORY, MAX_TABS, appendHistory, closeRightTabs, createTab, cycleTab, gridCapacity, jumpHistory, keepTabs, moveTab,
  nextTabAfterRemoval, normalizeHistory, removeTab, reorderPinned, stepHistory,
  type WorkspaceTab
} from './workspaceTabs'

function tab(key: number, overrides: Partial<WorkspaceTab> = {}): WorkspaceTab {
  return {
    key,
    screenId: key,
    name: `S${key}`,
    mounted: false,
    pinned: false,
    reloadNonce: 0,
    history: [{ screenId: key, name: `S${key}` }],
    index: 0,
    lastActiveAt: key,
    ...overrides
  }
}

describe('workspaceTabs', () => {
  it('aligns the tab limit with the 3×3 grid capacity', () => {
    expect(MAX_TABS).toBe(9)
    expect(gridCapacity('grid2')).toBe(4)
    expect(gridCapacity('grid3')).toBe(MAX_TABS)
    expect(gridCapacity('single')).toBe(0)
  })

  it('normalizes missing or invalid history to the current screen', () => {
    expect(normalizeHistory(undefined, 7, 'seven')).toEqual({ history: [{ screenId: 7, name: 'seven' }], index: 0 })
    expect(normalizeHistory([{ screenId: 0, name: 'bad' }, { screenId: 2 }], 7, 'seven')).toEqual({
      history: [{ screenId: 7, name: 'seven' }], index: 0
    })
  })

  it('keeps the current entry and appends it when missing', () => {
    const found = normalizeHistory([{ screenId: 1, name: 'one' }, { screenId: 2, name: 'two' }], 2, 'two')
    expect(found.history.map(entry => entry.screenId)).toEqual([1, 2])
    expect(found.index).toBe(1)

    const appended = normalizeHistory([{ screenId: 1, name: 'one' }], 3, 'three')
    expect(appended.history.map(entry => entry.screenId)).toEqual([1, 3])
    expect(appended.index).toBe(1)
  })

  it('caps restored history to the maximum length', () => {
    const history = Array.from({ length: MAX_HISTORY + 5 }, (_, index) => ({ screenId: index + 1, name: `S${index + 1}` }))
    const normalized = normalizeHistory(history, MAX_HISTORY, `S${MAX_HISTORY}`)
    expect(normalized.history).toHaveLength(MAX_HISTORY)
    expect(normalized.index).toBe(MAX_HISTORY - 1)
  })

  it('creates a tab with a clamped index and pinned flag', () => {
    const created = createTab(9, 3, 'three', [{ screenId: 1, name: 'one' }, { screenId: 3, name: 'three' }], 99, true, 123)
    expect(created).toMatchObject({ key: 9, screenId: 3, name: 'three', pinned: true, index: 1, lastActiveAt: 123, mounted: false })
    expect(createTab(1, 3, 'three').index).toBe(0)
  })

  it('truncates the forward branch when navigating and applies the entry', () => {
    const current = tab(1, {
      history: [{ screenId: 1, name: 'one' }, { screenId: 2, name: 'two' }, { screenId: 3, name: 'three' }],
      index: 1
    })
    appendHistory(current, 4, 'four')
    expect(current.history.map(entry => entry.screenId)).toEqual([1, 2, 4])
    expect(current.index).toBe(2)
    expect(current).toMatchObject({ screenId: 4, name: 'four', mounted: true })
  })

  it('caps history and steps within bounds', () => {
    const current = tab(1)
    const history = Array.from({ length: MAX_HISTORY }, (_, index) => ({ screenId: index + 1, name: `S${index + 1}` }))
    current.history = history
    current.index = MAX_HISTORY - 1
    appendHistory(current, MAX_HISTORY + 1, 'next')
    expect(current.history).toHaveLength(MAX_HISTORY)
    expect(current.history.at(-1)?.screenId).toBe(MAX_HISTORY + 1)

    current.index = 1
    expect(stepHistory(current, -1)).toBe(true)
    expect(current.index).toBe(0)
    expect(stepHistory(current, -1)).toBe(false)
    expect(stepHistory(current, 1)).toBe(true)
    expect(current.index).toBe(1)
  })

  it('jumps to a trail entry and drops the forward branch', () => {
    const current = tab(1, {
      history: [{ screenId: 1, name: 'one' }, { screenId: 2, name: 'two' }, { screenId: 3, name: 'three' }],
      index: 2
    })
    expect(jumpHistory(current, 1)).toBe(true)
    expect(current.history.map(entry => entry.screenId)).toEqual([1, 2])
    expect(current).toMatchObject({ index: 1, screenId: 2, name: 'two', mounted: true })
    expect(jumpHistory(current, 1)).toBe(false)
    expect(jumpHistory(current, 5)).toBe(false)
  })

  it('removes a tab and picks the right neighbour before the left one', () => {
    const tabs = [tab(1), tab(2), tab(3)]
    const result = removeTab(tabs, 2)
    expect(result.index).toBe(1)
    expect(result.removed?.key).toBe(2)
    expect(result.tabs.map(item => item.key)).toEqual([1, 3])
    expect(nextTabAfterRemoval(result.tabs, result.index)?.key).toBe(3)
    const last = removeTab(tabs, 3)
    expect(nextTabAfterRemoval(last.tabs, last.index)?.key).toBe(2)
    expect(nextTabAfterRemoval([], 0)).toBeNull()
    expect(removeTab(tabs, 9).removed).toBeNull()
  })

  it('keeps pinned tabs when closing others, all, or right', () => {
    const tabs = [tab(1, { pinned: true }), tab(2), tab(3, { pinned: true }), tab(4)]
    const others = keepTabs(tabs, item => item.pinned || item.key === 4)
    expect(others.kept.map(item => item.key)).toEqual([1, 3, 4])
    expect(others.removed.map(item => item.key)).toEqual([2])

    const all = keepTabs(tabs, item => item.pinned)
    expect(all.kept.map(item => item.key)).toEqual([1, 3])
    expect(all.removed.map(item => item.key)).toEqual([2, 4])

    const right = closeRightTabs(tabs, 1)
    expect(right.kept.map(item => item.key)).toEqual([1, 3])
    expect(right.removed.map(item => item.key)).toEqual([2, 4])
    expect(right.index).toBe(0)
  })

  it('reorders pinned tabs first and moves tabs only within the same pin group', () => {
    const tabs = [tab(1), tab(2, { pinned: true }), tab(3), tab(4, { pinned: true })]
    expect(reorderPinned(tabs).map(item => item.key)).toEqual([2, 4, 1, 3])
    expect(moveTab(tabs, 0, 2)?.map(item => item.key)).toEqual([2, 3, 1, 4])
    expect(moveTab(tabs, 0, 1)).toBeNull()
    expect(moveTab(tabs, 1, 0)).toBeNull()
    expect(moveTab(tabs, 0, 9)).toBeNull()
  })

  it('cycles through tabs with wrap-around', () => {
    const tabs = [tab(1), tab(2), tab(3)]
    expect(cycleTab(tabs, 1, 1)?.key).toBe(2)
    expect(cycleTab(tabs, 3, 1)?.key).toBe(1)
    expect(cycleTab(tabs, 1, -1)?.key).toBe(3)
    expect(cycleTab(tabs, null, 1)?.key).toBe(2)
    expect(cycleTab([], 1, 1)).toBeNull()
  })
})
