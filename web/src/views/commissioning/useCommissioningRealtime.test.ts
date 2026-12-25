import { createApp, h, type App } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  useCommissioningRealtime,
  type CommissioningRealtime
} from './useCommissioningRealtime'

let app: App | null = null
let host: HTMLDivElement | null = null

function mountRealtime(
  state: { active: boolean; canPoll: boolean },
  poll: () => unknown
): CommissioningRealtime {
  let result!: CommissioningRealtime
  host = document.createElement('div')
  document.body.appendChild(host)
  app = createApp({
    setup() {
      result = useCommissioningRealtime({
        active: () => state.active,
        canPoll: () => state.canPoll,
        poll,
        intervalMs: 3000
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

beforeEach(() => { vi.useFakeTimers() })

afterEach(() => {
  unmount()
  vi.clearAllTimers()
  vi.useRealTimers()
})

describe('useCommissioningRealtime', () => {
  it('polls only while monitoring and skips busy foreground operations', async () => {
    const state = { active: false, canPoll: true }
    const poll = vi.fn(async () => undefined)
    const realtime = mountRealtime(state, poll)

    await vi.advanceTimersByTimeAsync(6000)
    expect(poll).not.toHaveBeenCalled()
    expect(realtime.isRunning()).toBe(false)

    state.active = true
    realtime.sync()
    expect(realtime.isRunning()).toBe(true)
    await vi.advanceTimersByTimeAsync(3000)
    expect(poll).toHaveBeenCalledTimes(1)

    state.canPoll = false
    await vi.advanceTimersByTimeAsync(6000)
    expect(poll).toHaveBeenCalledTimes(1)

    state.canPoll = true
    await vi.advanceTimersByTimeAsync(3000)
    expect(poll).toHaveBeenCalledTimes(2)

    state.active = false
    realtime.sync()
    expect(realtime.isRunning()).toBe(false)
    await vi.advanceTimersByTimeAsync(6000)
    expect(poll).toHaveBeenCalledTimes(2)
  })

  it('clears its interval on unmount', async () => {
    const state = { active: true, canPoll: true }
    const poll = vi.fn(async () => undefined)
    mountRealtime(state, poll)

    await vi.advanceTimersByTimeAsync(3000)
    expect(poll).toHaveBeenCalledTimes(1)
    unmount()
    await vi.advanceTimersByTimeAsync(9000)
    expect(poll).toHaveBeenCalledTimes(1)
    expect(vi.getTimerCount()).toBe(0)
  })
})
