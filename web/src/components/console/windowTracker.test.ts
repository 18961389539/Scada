import { afterEach, describe, expect, it } from 'vitest'
import {
  blockedPopupCount, clearPopupWindows, dismissPopupWindow, focusPopupWindow, openPopupCount,
  refreshPopupWindows, trackPopupWindow, trackedPopupWindows, untrackPopupWindow
} from './windowTracker'

function fakeWindow(closed = false): { win: Window; state: { closed: boolean; focused: number } } {
  const state = { closed, focused: 0 }
  const win = {
    get closed() { return state.closed },
    focus() { state.focused++ }
  } as unknown as Window
  return { win, state }
}

afterEach(() => { clearPopupWindows() })

describe('windowTracker', () => {
  it('tracks open windows and cleans them up once closed', () => {
    const { win, state } = fakeWindow()
    expect(trackPopupWindow('screen:1', { kind: 'screen', label: '总览', monitorLabel: '屏 2', handle: win })).toBe(true)
    expect(openPopupCount.value).toBe(1)
    expect(blockedPopupCount.value).toBe(0)
    expect(trackedPopupWindows.value.map(item => item.label)).toEqual(['总览'])

    expect(refreshPopupWindows()).toBe(false)
    state.closed = true
    expect(refreshPopupWindows()).toBe(true)
    expect(openPopupCount.value).toBe(0)
    expect(trackedPopupWindows.value).toEqual([])
  })

  it('records browser-blocked popups and lets the user dismiss them', () => {
    expect(trackPopupWindow('layout:1:1', { kind: 'layout', label: '布局 · 副屏', monitorLabel: '屏 2', handle: null })).toBe(false)
    expect(openPopupCount.value).toBe(0)
    expect(blockedPopupCount.value).toBe(1)
    expect(trackedPopupWindows.value[0]).toMatchObject({ state: 'blocked', label: '布局 · 副屏' })

    dismissPopupWindow('layout:1:1')
    expect(blockedPopupCount.value).toBe(0)
  })

  it('replaces the previous entry for the same key and focuses open windows', () => {
    const first = fakeWindow()
    const second = fakeWindow()
    trackPopupWindow('screen:9', { kind: 'screen', label: '旧', monitorLabel: '屏 1', handle: first.win })
    trackPopupWindow('screen:9', { kind: 'screen', label: '新', monitorLabel: '屏 2', handle: second.win })
    expect(trackedPopupWindows.value).toHaveLength(1)
    expect(trackedPopupWindows.value[0]).toMatchObject({ label: '新', state: 'open' })
    expect(focusPopupWindow('screen:9')).toBe(true)
    expect(second.state.focused).toBe(1)
    expect(first.state.focused).toBe(0)

    untrackPopupWindow('screen:9')
    expect(trackedPopupWindows.value).toEqual([])
  })

  it('does not keep growing across repeated open and close cycles', () => {
    for (let index = 0; index < 200; index++) {
      const { win, state } = fakeWindow()
      trackPopupWindow(`layout:1:${index % 3}`, { kind: 'layout', label: `窗口 ${index}`, monitorLabel: '屏 1', handle: win })
      state.closed = true
      refreshPopupWindows()
    }
    expect(trackedPopupWindows.value).toEqual([])
    expect(openPopupCount.value).toBe(0)
  })
})
