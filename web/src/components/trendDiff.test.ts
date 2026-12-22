import { describe, expect, it } from 'vitest'
import type { HistoryGap, HistoryPoint } from '../types'
import { buildValueDiff, estimateTimeLag, heldValueAt, summarizeDiff } from './trendDiff'

function good(points: [number, number][]): HistoryPoint[] {
  return points.map(([ts, value]) => ({ ts, value, quality: 'Good' as const }))
}

describe('trend difference and time-offset analysis', () => {
  it('aligns two curves with sample-and-hold and computes A - B', () => {
    const a = good([[0, 10], [1000, 20], [2000, 30]])
    const b = good([[0, 1], [500, 2], [2000, 4]])
    const diff = buildValueDiff(a, b, { from: 0, to: 2000 })
    expect(diff.map(point => [point.ts, point.diff])).toEqual([[0, 9], [500, 8], [1000, 18], [2000, 26]])
    const summary = summarizeDiff(diff)
    expect(summary.count).toBe(4)
    expect(summary.min).toBe(8)
    expect(summary.max).toBe(26)
    expect(summary.maxAbs).toBe(26)
    expect(summary.mean).toBeCloseTo((9 + 8 + 18 + 26) / 4, 6)
  })

  it('does not use bad-quality points, simulated points or hold across gaps', () => {
    const a = good([[0, 10], [1000, 10], [2000, 10], [3000, 10], [4000, 10]])
    const b: HistoryPoint[] = [
      { ts: 0, value: 1, quality: 'Bad' },
      { ts: 1000, value: 2, quality: 'Good' },
      { ts: 2000, value: 99, quality: 'Good', simulated: true },
      { ts: 3000, value: 3, quality: 'Good' },
      { ts: 4000, value: 3, quality: 'Good' }
    ]
    const gaps: HistoryGap[] = [{ tagId: 2, from: 1500, to: 2500, kind: 'Missing' }]
    const diff = buildValueDiff(a, b, { from: 0, to: 4000, gaps, tagIdA: 1, tagIdB: 2 })
    // ts=0 has only a Bad B sample; ts=2000 is simulated and inside a Missing gap.
    expect(diff.map(point => point.ts)).toEqual([1000, 3000, 4000])
    expect(diff.map(point => point.diff)).toEqual([8, 7, 7])
    expect(heldValueAt(good([[0, 5], [4000, 6]]), [{ from: 1000, to: 2000, kind: 'Missing' }], 2500)).toBeUndefined()
    expect(heldValueAt(good([[0, 5], [4000, 6]]), [{ from: 1000, to: 2000, kind: 'Missing' }], 4000)).toBe(6)
  })

  it('summarizes an empty comparison safely', () => {
    expect(summarizeDiff([])).toEqual({ count: 0, mean: 0, meanAbs: 0, min: 0, max: 0, maxAbs: 0, minTs: null, maxTs: null })
    expect(buildValueDiff([], good([[0, 1]]), { from: 0, to: 1000 })).toEqual([])
  })

  it('estimates a known lag by cross-correlation and reports direction', () => {
    const span = 319_000
    const points = 320
    const period = 60_000
    const leadMs = 5_000
    const b = good(Array.from({ length: points }, (_, i) => [i * 1000, Math.sin(2 * Math.PI * (i * 1000) / period)]))
    // A(t) = B(t - lead): A lags B by leadMs.
    const a = good(Array.from({ length: points }, (_, i) => [i * 1000, Math.sin(2 * Math.PI * (i * 1000 - leadMs) / period)]))
    const lag = estimateTimeLag(a, b, { from: 0, to: span, gridPoints: 320 })
    expect(lag.reliable).toBe(true)
    expect(lag.lagMs).toBeGreaterThan(0)
    expect(Math.abs((lag.lagMs ?? 0) - leadMs)).toBeLessThanOrEqual(lag.gridStepMs)
    expect(lag.correlation ?? 0).toBeGreaterThan(0.95)
    expect(lag.zeroLagCorrelation ?? 0).toBeLessThan(lag.correlation ?? 0)
  })

  it('refuses to claim a lag for constant or insufficient data', () => {
    const flatA = good(Array.from({ length: 100 }, (_, i) => [i * 1000, 5]))
    const flatB = good(Array.from({ length: 100 }, (_, i) => [i * 1000, 8]))
    const constant = estimateTimeLag(flatA, flatB, { from: 0, to: 99_000, gridPoints: 100 })
    expect(constant.reliable).toBe(false)
    expect(constant.lagMs).toBeNull()
    expect(constant.reason).toBe('constant')

    const short = estimateTimeLag(good([[0, 1]]), good([[0, 2]]), { from: 0, to: 1000, gridPoints: 64 })
    expect(short.reliable).toBe(false)
    expect(short.reason).toBe('insufficient')
  })
})