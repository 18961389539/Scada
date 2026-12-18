import { describe, expect, it } from 'vitest'
import type { HistoryGap, HistoryPoint } from '../types'
import { activeGapFor, aggregateBucketMs, compareTrendReadings, pointAtOrBefore, readTrendCursor } from './trendCursor'

const points: HistoryPoint[] = [
  { ts: 1_000, value: 10, quality: 'Good' },
  { ts: 2_000, value: 20, quality: 'Good' },
  { ts: 3_000, value: 99, quality: 'Bad' },
  { ts: 4_000, value: 30, quality: 'Good' }
]

describe('trend cursor reading provenance', () => {
  it('distinguishes an exact sample from a previous record', () => {
    const exact = readTrendCursor({ tagId: 1, points, ts: 2_000, resolution: 'Raw', gaps: [] })
    expect(exact.source).toBe('sample')
    expect(exact.value).toBe(20)
    expect(exact.sourceTs).toBe(2_000)
    expect(exact.reliable).toBe(true)

    const previous = readTrendCursor({ tagId: 1, points, ts: 2_500, resolution: 'Raw', gaps: [] })
    expect(previous.source).toBe('previous')
    expect(previous.value).toBe(20)
    expect(previous.sourceTs).toBe(2_000)
  })

  it('shows no reliable reading inside a confirmed gap and keeps the previous record as reference', () => {
    const gaps: HistoryGap[] = [{ tagId: 1, from: 2_100, to: 2_900, kind: 'Rejected' }]
    const reading = readTrendCursor({ tagId: 1, points, ts: 2_500, resolution: 'Raw', gaps })
    expect(reading.source).toBe('gap')
    expect(reading.value).toBeNull()
    expect(reading.reliable).toBe(false)
    expect(reading.gapKind).toBe('Rejected')
    expect(reading.referenceTs).toBe(2_000)
    expect(reading.referenceValue).toBe(20)
  })

  it('keeps bad-quality records on the curve but does not present them as a reliable reading', () => {
    const gaps: HistoryGap[] = [{ tagId: 1, from: 3_000, to: 4_000, kind: 'BadQuality' }]
    const inside = readTrendCursor({ tagId: 1, points, ts: 3_500, resolution: 'Raw', gaps })
    expect(inside.source).toBe('gap')
    expect(inside.gapKind).toBe('BadQuality')
    expect(inside.referenceTs).toBe(3_000)
    expect(inside.referenceValue).toBe(99)

    const exactBad = readTrendCursor({ tagId: 1, points, ts: 3_000, resolution: 'Raw', gaps })
    expect(exactBad.source).toBe('gap')
    expect(exactBad.gapKind).toBe('BadQuality')

    // The gap ends exclusively at the next good sample.
    const nextGood = readTrendCursor({ tagId: 1, points, ts: 4_000, resolution: 'Raw', gaps })
    expect(nextGood.source).toBe('sample')
    expect(nextGood.value).toBe(30)
  })

  it('treats simulated samples as recorded but not trustworthy field readings', () => {
    const simulated: HistoryPoint[] = [
      { ts: 1_000, value: 10, quality: 'Good' },
      { ts: 2_000, value: 55, quality: 'Good', simulated: true },
      { ts: 3_000, value: 12, quality: 'Good' }
    ]
    const gaps: HistoryGap[] = [{ tagId: 1, from: 2_000, to: 3_000, kind: 'Simulated' }]
    const reading = readTrendCursor({ tagId: 1, points: simulated, ts: 2_500, resolution: 'Raw', gaps })
    expect(reading.source).toBe('gap')
    expect(reading.gapKind).toBe('Simulated')
    expect(reading.referenceValue).toBe(55)
    expect(reading.referenceSimulated).toBe(true)
  })

  it('reports aggregate values with their bucket rather than pretending it is a sample', () => {
    expect(aggregateBucketMs('FiveMinute')).toBe(300_000)
    expect(aggregateBucketMs('Hour')).toBe(3_600_000)
    expect(aggregateBucketMs('Raw')).toBe(0)
    const aggregated: HistoryPoint[] = [
      { ts: 300_000, value: 5, quality: 'Good' },
      { ts: 600_000, value: 7, quality: 'Uncertain' }
    ]
    const reading = readTrendCursor({ tagId: 1, points: aggregated, ts: 420_000, resolution: 'FiveMinute', gaps: [] })
    expect(reading.source).toBe('aggregate')
    expect(reading.value).toBe(5)
    expect(reading.bucketFrom).toBe(300_000)
    expect(reading.bucketTo).toBe(600_000)
    expect(reading.sourceTs).toBe(300_000)

    const uncertain = readTrendCursor({ tagId: 1, points: aggregated, ts: 650_000, resolution: 'FiveMinute', gaps: [] })
    expect(uncertain.source).toBe('aggregate')
    expect(uncertain.quality).toBe('Uncertain')
    expect(uncertain.reliable).toBe(false)

    const expired = readTrendCursor({ tagId: 1, points: aggregated, ts: 1_200_000, resolution: 'FiveMinute', gaps: [] })
    expect(expired.source).toBe('none')
    expect(expired.referenceTs).toBe(600_000)

    // A spacing-derived Missing gap starts at the last bucket but must not hide that bucket's own window.
    const missingAfterBucket: HistoryGap[] = [{ tagId: 1, from: 300_000, to: 600_000, kind: 'Missing' }]
    const covered = readTrendCursor({ tagId: 1, points: aggregated, ts: 420_000, resolution: 'FiveMinute', gaps: missingAfterBucket })
    expect(covered.source).toBe('aggregate')
    expect(covered.value).toBe(5)
    const afterLastBucket = readTrendCursor({ tagId: 1, points: aggregated, ts: 1_000_000, resolution: 'FiveMinute', gaps: [{ tagId: 1, from: 900_000, to: 1_200_000, kind: 'Missing' }] })
    expect(afterLastBucket.source).toBe('gap')
    expect(afterLastBucket.gapKind).toBe('Missing')
    expect(afterLastBucket.referenceTs).toBe(600_000)

    // Confirmed archive loss still overrides an aggregate bucket.
    const rejected = readTrendCursor({ tagId: 1, points: aggregated, ts: 420_000, resolution: 'FiveMinute', gaps: [{ tagId: 1, from: 400_000, to: 500_000, kind: 'Rejected' }] })
    expect(rejected.source).toBe('gap')
    expect(rejected.gapKind).toBe('Rejected')
  })

  it('finds the most specific active gap including database-wide gaps', () => {
    const gaps: HistoryGap[] = [
      { tagId: null, from: 0, to: 10_000, kind: 'SpoolDropped' },
      { tagId: 1, from: 4_000, to: 6_000, kind: 'Missing' }
    ]
    expect(activeGapFor(gaps, 1, 5_000)?.kind).toBe('SpoolDropped')
    // Missing gaps do not swallow their boundary sample.
    expect(activeGapFor([{ tagId: 1, from: 1_000, to: 5_000, kind: 'Missing' }], 1, 1_000)).toBeNull()
    expect(activeGapFor([{ tagId: 1, from: 1_000, to: 5_000, kind: 'Missing' }], 1, 3_000)?.kind).toBe('Missing')
  })

  it('locates the last point at or before a timestamp', () => {
    expect(pointAtOrBefore(points, 2_999)?.ts).toBe(2_000)
    expect(pointAtOrBefore(points, 0)).toBeNull()
  })
})

describe('trend A/B comparison', () => {
  const base = { tagId: 1, gaps: [] as HistoryGap[], resolution: 'Raw' }
  const a = readTrendCursor({ ...base, points, ts: 1_000 })
  const b = readTrendCursor({ ...base, points, ts: 2_500 })
  const same = readTrendCursor({ ...base, points, ts: 2_100 })

  it('computes B minus A only when both readings come from distinct comparable records', () => {
    expect(compareTrendReadings(a, b)).toEqual({ comparable: true, diff: 10, reason: 'ok' })
  })

  it('does not compute a difference for the same underlying record', () => {
    expect(compareTrendReadings(b, same)).toEqual({ comparable: false, diff: null, reason: 'same-record' })
  })

  it('does not compute a difference across a gap, missing reading, bad quality or Boolean data', () => {
    const gap = readTrendCursor({ tagId: 1, points, ts: 2_500, resolution: 'Raw', gaps: [{ tagId: 1, from: 2_100, to: 2_900, kind: 'Rejected' }] })
    const none = readTrendCursor({ tagId: 1, points: [], ts: 2_500, resolution: 'Raw', gaps: [] })
    const bad = readTrendCursor({ tagId: 1, points, ts: 3_500, resolution: 'Raw', gaps: [{ tagId: 1, from: 3_000, to: 4_000, kind: 'BadQuality' }] })
    expect(compareTrendReadings(a, gap).reason).toBe('gap')
    expect(compareTrendReadings(a, none).reason).toBe('no-reading')
    expect(compareTrendReadings(a, bad).reason).toBe('gap')
    expect(compareTrendReadings(a, b, { isBoolean: true }).reason).toBe('boolean')
  })
})
