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
})