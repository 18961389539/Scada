import { createApp, h, type App } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useTraceabilityRealtime, type TraceabilityRealtime } from './useTraceabilityRealtime'

let hidden = false
let app: App | null = null
let host: HTMLDivElement | null = null

function mountRealtime(active: () => boolean, pollJobs: () => unknown): TraceabilityRealtime {
  let result!: TraceabilityRealtime
  host = document.createElement('div')
  document.body.appendChild(host)
  app = createApp({
    setup() {
      result = useTraceabilityRealtime({
        active,
        pollJobs,
        pollIntervalMs: 2000,
        clockIntervalMs: 1000
      })
      return () => h('div')
    }
  })
  app.mount(host)
  return result
}

function unmount(): void {
  app?.unmount()
  app = null
  host?.remove()
  host = null
}

beforeEach(() => {
  vi.useFakeTimers()
  vi.setSystemTime(10_000)
  hidden = false
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden })
})

afterEach(() => {
  unmount()
  vi.clearAllTimers()
  vi.useRealTimers()
})

describe('useTraceabilityRealtime', () => {
  it('ticks the clock and polls only while the current tab is active', async () => {
    let active = false
    const pollJobs = vi.fn(async () => undefined)
    const realtime = mountRealtime(() => active, pollJobs)

    await vi.advanceTimersByTimeAsync(2000)
    expect(pollJobs).not.toHaveBeenCalled()
    expect(realtime.clock.value).toBe(12_000)

    active = true
    await vi.advanceTimersByTimeAsync(2000)
    expect(pollJobs).toHaveBeenCalledTimes(1)

    active = false
    await vi.advanceTimersByTimeAsync(4000)
    expect(pollJobs).toHaveBeenCalledTimes(1)
  })

  it('does not overlap slow polls and skips hidden pages', async () => {
    let release!: () => void
    const pollJobs = vi.fn(() => new Promise<void>(resolve => { release = resolve }))
    mountRealtime(() => true, pollJobs)

    await vi.advanceTimersByTimeAsync(6000)
    expect(pollJobs).toHaveBeenCalledTimes(1)
    release()
    await vi.advanceTimersByTimeAsync(2000)
    expect(pollJobs).toHaveBeenCalledTimes(2)
    release()

    hidden = true
    await vi.advanceTimersByTimeAsync(4000)
    expect(pollJobs).toHaveBeenCalledTimes(2)
  })

  it('releases polling and clock timers when the page unmounts', async () => {
    const pollJobs = vi.fn(async () => undefined)
    const realtime = mountRealtime(() => true, pollJobs)

    await vi.advanceTimersByTimeAsync(2000)
    expect(pollJobs).toHaveBeenCalledTimes(1)
    const clockAtUnmount = realtime.clock.value
    expect(clockAtUnmount).toBe(12_000)

    unmount()
    expect(realtime.isDisposed()).toBe(true)
    await vi.advanceTimersByTimeAsync(10_000)
    expect(pollJobs).toHaveBeenCalledTimes(1)
    expect(realtime.clock.value).toBe(clockAtUnmount)
    expect(vi.getTimerCount()).toBe(0)
  })

  it('stops immediately when stop is called without unmounting', async () => {
    const pollJobs = vi.fn(async () => undefined)
    const realtime = mountRealtime(() => true, pollJobs)

    await vi.advanceTimersByTimeAsync(2000)
    realtime.stop()
    await vi.advanceTimersByTimeAsync(5000)
    expect(pollJobs).toHaveBeenCalledTimes(1)
    expect(vi.getTimerCount()).toBe(0)
  })
})
