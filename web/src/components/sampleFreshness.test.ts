import { describe, expect, it } from 'vitest'
import { isSampleStale } from './sampleFreshness'

describe('isSampleStale', () => {
  it('与后端 TagFreshness 一样按严格大于判定边界', () => {
    expect(isSampleStale(1000, 16_000, 15_000)).toBe(false)
    expect(isSampleStale(1000, 16_001, 15_000)).toBe(true)
  })

  it('支持测点级采集周期算出的阈值', () => {
    expect(isSampleStale(1000, 61_000, 60_000)).toBe(false)
    expect(isSampleStale(1000, 61_001, 60_000)).toBe(true)
  })

  it('阈值缺失时不做陈旧判定', () => {
    expect(isSampleStale(1000, 999_999, undefined)).toBe(false)
  })
})