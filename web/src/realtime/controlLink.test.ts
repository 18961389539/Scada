import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

const hub = vi.hoisted(() => ({
  state: { value: 'connecting' as 'disconnected' | 'connecting' | 'connected' | 'reconnecting' },
  listeners: new Set<(next: 'disconnected' | 'connecting' | 'connected' | 'reconnecting') => void>()
}))

vi.mock('./hub', () => ({
  hubState: () => hub.state,
  onHubStateChange: (listener: (next: 'disconnected' | 'connecting' | 'connected' | 'reconnecting') => void) => {
    hub.listeners.add(listener)
    listener(hub.state.value)
    return () => { hub.listeners.delete(listener) }
  }
}))

vi.mock('../i18n', () => ({ tr: (key: string) => key }))

import { ControlLinkBlockedError, assertControlLinkOpen, controlBlockReason, isControlLinkBlocked, useControlLink } from './controlLink'

function setHub(next: 'disconnected' | 'connecting' | 'connected' | 'reconnecting'): void {
  hub.state.value = next
  for (const listener of [...hub.listeners]) listener(next)
}

function setBrowserOnline(online: boolean): void {
  Object.defineProperty(window.navigator, 'onLine', { value: online, configurable: true })
  window.dispatchEvent(new Event(online ? 'online' : 'offline'))
}

describe('realtime control link guard', () => {
  beforeEach(() => {
    Object.defineProperty(window.navigator, 'onLine', { value: true, configurable: true })
    setHub('connecting')
  })
  afterEach(() => { setBrowserOnline(true); setHub('connected') })

  it('blocks hazardous controls on offline and hub loss, then releases automatically after recovery', () => {
    const link = useControlLink()
    expect(controlBlockReason()).toBe('')
    expect(isControlLinkBlocked()).toBe(false)
    expect(() => assertControlLinkOpen()).not.toThrow()

    setHub('connected')
    expect(link.blocked.value).toBe(false)
    expect(link.message.value).toBe('')

    // 共享实时连接断开/重连中：在重新对齐快照前禁止危险控制。
    setHub('reconnecting')
    expect(link.blocked.value).toBe(true)
    expect(link.reason.value).toBe('realtime')
    expect(link.message.value).not.toBe('')
    let thrown: unknown
    try { assertControlLinkOpen() } catch (error) { thrown = error }
    expect(thrown).toBeInstanceOf(ControlLinkBlockedError)
    expect((thrown as ControlLinkBlockedError).code).toBe('control_link_blocked')
    expect((thrown as ControlLinkBlockedError).reason).toBe('realtime')

    // 浏览器离线优先级最高：即使 hub 状态尚未切换也立即禁止。
    setBrowserOnline(false)
    expect(controlBlockReason()).toBe('offline')
    expect(() => assertControlLinkOpen()).toThrow(ControlLinkBlockedError)

    // 恢复联网但 hub 仍在重连：保持禁止；hub 重新 connected 后自动解除。
    setBrowserOnline(true)
    expect(controlBlockReason()).toBe('realtime')
    setHub('connected')
    expect(link.blocked.value).toBe(false)
    expect(() => assertControlLinkOpen()).not.toThrow()
  })

  it('does not block when the hub was never connected yet, but blocks once it has been connected and drops', async () => {
    vi.resetModules()
    const fresh = await import('./controlLink')
    setHub('disconnected')
    setBrowserOnline(false)
    expect(fresh.controlBlockReason()).toBe('offline')
    setBrowserOnline(true)
    // 初始 disconnected（例如尚无订阅者的配置页）不等于运行中断线。
    expect(fresh.controlBlockReason()).toBe('')

    setHub('connected')
    setHub('disconnected')
    expect(fresh.controlBlockReason()).toBe('realtime')
    setHub('connected')
    expect(fresh.controlBlockReason()).toBe('')
  })
})
