import { describe, expect, it } from 'vitest'
import {
  deriveHealthSnapshotState,
  healthRetryDelayMs,
  healthSnapshotAgeSeconds,
  healthSnapshotTagType,
  isStaleHealthSnapshot
} from './healthFreshness'

const INTERVAL = 5000
const T0 = 1_000_000

describe('deriveHealthSnapshotState', () => {
  it('最近一次刷新成功且未超过 2 个周期时为有效', () => {
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0, intervalMs: INTERVAL, failureStreak: 0 })).toBe('live')
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + INTERVAL * 2, intervalMs: INTERVAL, failureStreak: 0 })).toBe('live')
  })

  it('超过 2 个刷新周期进入延迟状态', () => {
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + INTERVAL * 2 + 1, intervalMs: INTERVAL, failureStreak: 0 })).toBe('delayed')
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + INTERVAL * 3, intervalMs: INTERVAL, failureStreak: 0 })).toBe('delayed')
  })

  it('超过 3 个刷新周期进入过期状态', () => {
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + INTERVAL * 3 + 1, intervalMs: INTERVAL, failureStreak: 0 })).toBe('expired')
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + 60_000, intervalMs: INTERVAL, failureStreak: 0 })).toBe('expired')
  })

  it('连续失败优先判定为连接中断，恢复后回到有效', () => {
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + 1000, intervalMs: INTERVAL, failureStreak: 1 })).toBe('disconnected')
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + 60_000, intervalMs: INTERVAL, failureStreak: 3 })).toBe('disconnected')
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + 1000, intervalMs: INTERVAL, failureStreak: 0 })).toBe('live')
  })

  it('从未成功刷新时等待数据，首次请求失败即为连接中断', () => {
    expect(deriveHealthSnapshotState({ lastSuccessAt: null, now: T0, intervalMs: INTERVAL, failureStreak: 0 })).toBe('unknown')
    expect(deriveHealthSnapshotState({ lastSuccessAt: null, now: T0, intervalMs: INTERVAL, failureStreak: 1 })).toBe('disconnected')
  })

  it('5 秒周期断网 15 秒后不可能仍是正常状态', () => {
    const state = deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + 15_000, intervalMs: 5000, failureStreak: 2 })
    expect(state).toBe('disconnected')
    expect(deriveHealthSnapshotState({ lastSuccessAt: T0, now: T0 + 15_001, intervalMs: 5000, failureStreak: 0 })).toBe('expired')
  })

  it('仅延迟、过期、中断属于失效状态', () => {
    expect(isStaleHealthSnapshot('live')).toBe(false)
    expect(isStaleHealthSnapshot('unknown')).toBe(false)
    expect(isStaleHealthSnapshot('delayed')).toBe(true)
    expect(isStaleHealthSnapshot('expired')).toBe(true)
    expect(isStaleHealthSnapshot('disconnected')).toBe(true)
    expect(healthSnapshotTagType('live')).toBe('success')
    expect(healthSnapshotTagType('delayed')).toBe('warning')
    expect(healthSnapshotTagType('expired')).toBe('info')
    expect(healthSnapshotTagType('disconnected')).toBe('danger')
  })

  it('计算距上次成功刷新的秒数', () => {
    expect(healthSnapshotAgeSeconds(null, T0)).toBeNull()
    expect(healthSnapshotAgeSeconds(T0, T0 + 12_900)).toBe(12)
    expect(healthSnapshotAgeSeconds(T0, T0 - 1000)).toBe(0)
  })
})

describe('healthRetryDelayMs', () => {
  it('连续失败后按周期翻倍退避', () => {
    expect([1, 2, 3, 4, 5].map(streak => healthRetryDelayMs(streak, 5000))).toEqual([5000, 10000, 20000, 40000, 60000])
  })

  it('退避封顶 60 秒，基础周期较大时封顶为基础周期的 8 倍', () => {
    expect(healthRetryDelayMs(10, 2000)).toBe(60000)
    expect(healthRetryDelayMs(2, 30000)).toBe(60000)
    expect([1, 2, 3, 4, 5].map(streak => healthRetryDelayMs(streak, 60000))).toEqual([60000, 120000, 240000, 300000, 300000])
  })
})