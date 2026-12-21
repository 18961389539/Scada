import { describe, expect, it } from 'vitest'
import { computeVirtualWindow } from './useVirtualRows'

describe('computeVirtualWindow', () => {
  it('空表返回零高度窗口', () => {
    expect(computeVirtualWindow(0, { scrollTop: 0, viewportHeight: 400, rowHeight: 48 })).toEqual({
      start: 0, end: 0, offset: 0, total: 0, totalHeight: 0
    })
  })

  it('只渲染可视区加 overscan 的行，画布总高度撑开滚动条', () => {
    const window = computeVirtualWindow(500, { scrollTop: 0, viewportHeight: 480, rowHeight: 48, overscan: 4 })
    // 可视 10 行 + 下方 4 行 overscan
    expect(window.start).toBe(0)
    expect(window.end).toBe(14)
    expect(window.offset).toBe(0)
    expect(window.totalHeight).toBe(500 * 48)
  })

  it('滚动后窗口随 scrollTop 移动且上下各留 overscan', () => {
    const window = computeVirtualWindow(500, { scrollTop: 48 * 100 + 10, viewportHeight: 480, rowHeight: 48, overscan: 3 })
    expect(window.start).toBe(97)
    expect(window.end).toBe(113)
    expect(window.offset).toBe(97 * 48)
  })

  it('滚到底部时不越界', () => {
    const window = computeVirtualWindow(120, { scrollTop: 48 * 1000, viewportHeight: 480, rowHeight: 48, overscan: 4 })
    expect(window.start).toBeLessThanOrEqual(window.end)
    expect(window.end).toBe(120)
    expect(window.total).toBe(120)
  })

  it('不足一屏时全部渲染', () => {
    const window = computeVirtualWindow(8, { scrollTop: 0, viewportHeight: 480, rowHeight: 48, overscan: 4 })
    expect(window.start).toBe(0)
    expect(window.end).toBe(8)
    expect(window.totalHeight).toBe(8 * 48)
  })
})