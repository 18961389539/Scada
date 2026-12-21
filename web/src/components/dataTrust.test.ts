import { describe, expect, it } from 'vitest'
import { deriveDataTrustState } from './dataTrust'

describe('deriveDataTrustState', () => {
  it('连接中断优先于已有值和质量状态', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', connected: false })).toBe('disconnected')
  })

  it('没有收到值时为等待状态', () => {
    expect(deriveDataTrustState({ hasValue: false, connected: true })).toBe('waiting')
  })

  it('质量不良优先于过期提示', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Bad', stale: true, connected: true })).toBe('bad-quality')
  })

  it('部分测点未就绪与过期区分', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', stale: true, connected: true })).toBe('stale')
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', unreadCount: 2, connected: true })).toBe('partial')
  })

  it('全部正常时为实时状态', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', stale: false, unreadCount: 0, connected: true })).toBe('live')
  })

  it('快照无法核实与坏值、过期分开', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', unverified: true, connected: true })).toBe('unverified')
  })

  it('重连后还没收到新值时不显示实时', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', receivedSinceReconnect: false, connected: true })).toBe('waiting')
  })

  it('坏质量优先于快照未核实', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Bad', unverified: true, connected: true })).toBe('bad-quality')
  })

  it('仿真数据单独成态，过期与坏质量仍优先', () => {
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', stale: false, simulated: true, connected: true })).toBe('simulated')
    expect(deriveDataTrustState({ hasValue: true, quality: 'Good', stale: true, simulated: true, connected: true })).toBe('stale')
    expect(deriveDataTrustState({ hasValue: true, quality: 'Bad', stale: false, simulated: true, connected: true })).toBe('bad-quality')
  })
})