import { describe, expect, it, vi } from 'vitest'
import { createFrameBatcher } from './frameBatcher'

function manualFrames() {
  let next = 1
  const callbacks = new Map<number, () => void>()
  return {
    requestFrame: vi.fn((callback: () => void) => {
      const id = next++
      callbacks.set(id, callback)
      return id
    }),
    cancelFrame: vi.fn((id: number) => { callbacks.delete(id) }),
    setTimer: vi.fn(() => 99),
    clearTimer: vi.fn(),
    tick(): void {
      const entries = [...callbacks.entries()]
      callbacks.clear()
      for (const [, callback] of entries) callback()
    },
    get size(): number { return callbacks.size }
  }
}

describe('createFrameBatcher', () => {
  it('同一帧内多次 push 只触发一次 flush，并按到达顺序交出全部数据', () => {
    const frames = manualFrames()
    const flush = vi.fn()
    const batcher = createFrameBatcher<number>(flush, frames)

    batcher.push(1)
    batcher.push(2)
    batcher.push(3)
    expect(frames.requestFrame).toHaveBeenCalledTimes(1)
    expect(flush).not.toHaveBeenCalled()

    frames.tick()
    expect(flush).toHaveBeenCalledTimes(1)
    expect(flush).toHaveBeenCalledWith([1, 2, 3])
    expect(batcher.pending).toBe(0)
  })

  it('rAF 期间保留隐藏页兜底定时器，帧先到时取消定时器', () => {
    const frames = manualFrames()
    const batcher = createFrameBatcher<number>(vi.fn(), { ...frames, hiddenFlushMs: 250 })

    batcher.push(1)
    expect(frames.setTimer).toHaveBeenCalledWith(expect.any(Function), 250)
    frames.tick()
    expect(frames.clearTimer).toHaveBeenCalledWith(99)

    // 定时器已取消；再次 push 会重新安排
    frames.setTimer.mockClear()
    batcher.push(2)
    expect(frames.setTimer).toHaveBeenCalledTimes(1)
  })

  it('隐藏页 rAF 不触发时由兜底定时器刷新', () => {
    const callbacks: Array<() => void> = []
    const flush = vi.fn()
    const batcher = createFrameBatcher<number>(flush, {
      requestFrame: () => 1,
      cancelFrame: vi.fn(),
      setTimer: (callback) => { callbacks.push(callback); return 7 },
      clearTimer: vi.fn(),
      hiddenFlushMs: 250
    })
    batcher.push(5)
    callbacks[0]()
    expect(flush).toHaveBeenCalledWith([5])
  })

  it('没有 requestAnimationFrame 时退化为定时器刷新', () => {
    const timers = new Map<number, () => void>()
    let next = 1
    const flush = vi.fn()
    const batcher = createFrameBatcher<number>(flush, {
      requestFrame: null,
      setTimer: (callback, ms) => { expect(ms).toBe(16); const id = next++; timers.set(id, callback); return id },
      clearTimer: id => { timers.delete(id) },
      fallbackFlushMs: 16
    })

    batcher.push(8)
    batcher.push(9)
    expect(timers.size).toBe(1)
    for (const callback of [...timers.values()]) callback()
    expect(flush).toHaveBeenCalledTimes(1)
    expect(flush).toHaveBeenCalledWith([8, 9])
  })

  it('clear 丢弃待刷新数据并取消已安排的帧', () => {
    const frames = manualFrames()
    const flush = vi.fn()
    const batcher = createFrameBatcher<number>(flush, frames)

    batcher.push(1)
    batcher.clear()
    expect(frames.cancelFrame).toHaveBeenCalledWith(1)
    expect(frames.clearTimer).toHaveBeenCalledWith(99)
    frames.tick()
    expect(flush).not.toHaveBeenCalled()
    expect(batcher.pending).toBe(0)
  })

  it('dispose 后拒绝新数据且不再刷新', () => {
    const frames = manualFrames()
    const flush = vi.fn()
    const batcher = createFrameBatcher<number>(flush, frames)

    batcher.push(1)
    batcher.dispose()
    batcher.push(2)
    frames.tick()
    batcher.flush()
    expect(flush).not.toHaveBeenCalled()
    expect(frames.requestFrame).toHaveBeenCalledTimes(1)
  })

  it('flush 可主动触发，取消已安排的帧', () => {
    const frames = manualFrames()
    const flush = vi.fn()
    const batcher = createFrameBatcher<number>(flush, frames)

    batcher.push(3)
    batcher.flush()
    expect(frames.cancelFrame).toHaveBeenCalledWith(1)
    expect(flush).toHaveBeenCalledWith([3])
  })
})