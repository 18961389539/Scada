import type { HistoryGap, HistoryGapKind, HistoryPoint, TagQuality } from '../types'

export interface TrendCursorValue {
  tagId: number
  name: string
  color: string
  value: number | null
  quality?: TagQuality
  displayValue?: string
  source?: TrendCursorSource
  sourceLabel?: string
  sourceTime?: string
  reference?: string
  unreliable?: boolean
}

export interface TrendCompareValue {
  tagId: number
  name: string
  color: string
  aDisplay: string
  bDisplay: string
  diffDisplay: string | null
  reason?: string
}

export type TrendCursorSource = 'sample' | 'previous' | 'aggregate' | 'gap' | 'none'

export interface TrendCursorReading {
  tagId: number
  /** How the main reading relates to the cursor timestamp. */
  source: TrendCursorSource
  /** Main value shown for the cursor; null when the cursor is in a known gap or has no record. */
  value: number | null
  quality?: TagQuality
  simulated: boolean
  /** Timestamp of the sample or aggregate bucket backing the main value. */
  sourceTs: number | null
  /** Aggregate bucket bounds when source === 'aggregate'. */
  bucketFrom?: number
  bucketTo?: number
  /** Last recorded point at or before the cursor, used as reference when the main value is unavailable. */
  referenceTs: number | null
  referenceValue: number | null
  referenceQuality?: TagQuality
  referenceSimulated: boolean
  gapKind?: HistoryGapKind
  gapFrom?: number
  gapTo?: number
  /** True only when the main value is a trustworthy measured/aggregate reading at the cursor. */
  reliable: boolean
}

export type TrendCompareReason = 'ok' | 'gap' | 'no-reading' | 'quality' | 'same-record' | 'boolean'

export interface TrendComparison {
  comparable: boolean
  diff: number | null
  reason: TrendCompareReason
}

const gapPriority: Record<HistoryGapKind, number> = {
  Rejected: 0,
  SampleRejected: 0,
  GapMarkerRejected: 0.25,
  Disconnected: 0.5,
  DeviceOffline: 0.5,
  DatabaseFailure: 0.8,
  RecoveryPending: 0.9,
  SpoolDropped: 1,
  Quarantined: 1.5,
  BadQuality: 2,
  InvalidQuality: 2,
  Simulated: 3,
  Missing: 4,
  RecoveryCompleted: 5
}

export function aggregateBucketMs(resolution: string): number {
  if (resolution === 'FiveMinute') return 5 * 60_000
  if (resolution === 'Hour') return 60 * 60_000
  return 0
}

function gapCovers(gap: HistoryGap, ts: number): boolean {
  // Missing gaps are bounded by recorded samples; the boundary instant itself has a record.
  if (gap.kind === 'Missing') return ts > gap.from && ts < gap.to
  return ts >= gap.from && ts < gap.to
}

export function activeGapFor(gaps: HistoryGap[], tagId: number, ts: number): HistoryGap | null {
  let best: HistoryGap | null = null
  for (const gap of gaps) {
    if (gap.tagId != null && gap.tagId !== tagId) continue
    if (gap.recoveryStatus === 'Completed' || gap.kind === 'RecoveryCompleted') continue
    if (!gapCovers(gap, ts)) continue
    if (!best || gapPriority[gap.kind] < gapPriority[best.kind]) best = gap
  }
  return best
}

export function pointAtOrBefore(points: HistoryPoint[], ts: number): HistoryPoint | null {
  let low = 0
  let high = points.length - 1
  let found = -1
  while (low <= high) {
    const mid = (low + high) >> 1
    if (points[mid].ts <= ts) {
      found = mid
      low = mid + 1
    } else {
      high = mid - 1
    }
  }
  return found >= 0 ? points[found] : null
}

function pointAt(points: HistoryPoint[], ts: number): HistoryPoint | null {
  const point = pointAtOrBefore(points, ts)
  return point && point.ts === ts ? point : null
}

export function readTrendCursor(input: {
  tagId: number
  points: HistoryPoint[]
  ts: number
  resolution: string
  gaps: HistoryGap[]
  isBoolean?: boolean
}): TrendCursorReading {
  const { tagId, points, ts, resolution, gaps } = input
  const last = pointAtOrBefore(points, ts)
  const reference = {
    referenceTs: last?.ts ?? null,
    referenceValue: last?.value ?? null,
    referenceQuality: last?.quality,
    referenceSimulated: last?.simulated === true
  }
  const gap = activeGapFor(gaps, tagId, ts)

  const gapReading = (kind?: HistoryGapKind, from?: number, to?: number): TrendCursorReading => ({
    tagId, source: 'gap', value: null, simulated: false, sourceTs: null,
    ...reference, gapKind: kind, gapFrom: from, gapTo: to, reliable: false
  })

  if (resolution !== 'Raw') {
    const bucket = aggregateBucketMs(resolution)
    // A Missing gap starts at the last existing bucket; that bucket still covers its own window.
    const blockingGap = gap && gap.kind !== 'Missing' ? gap : null
    if (!blockingGap && last && bucket > 0 && ts >= last.ts && ts < last.ts + bucket) {
      return {
        tagId, source: 'aggregate', value: last.value, quality: last.quality,
        simulated: last.simulated === true, sourceTs: last.ts,
        bucketFrom: last.ts, bucketTo: last.ts + bucket,
        ...reference,
        reliable: last.quality === 'Good' && last.simulated !== true
      }
    }
    if (gap) return gapReading(gap.kind, gap.from, gap.to)
    if (last) {
      return {
        tagId, source: 'none', value: null, simulated: false, sourceTs: null,
        ...reference, reliable: false
      }
    }
    return {
      tagId, source: 'none', value: null, simulated: false, sourceTs: null,
      referenceTs: null, referenceValue: null, referenceSimulated: false, reliable: false
    }
  }

  if (gap) return gapReading(gap.kind, gap.from, gap.to)

  const exact = pointAt(points, ts)
  if (exact) {
    if (exact.quality !== 'Good' || exact.simulated) {
      return gapReading(exact.simulated ? 'Simulated' : 'BadQuality', exact.ts, exact.ts)
    }
    return {
      tagId, source: 'sample', value: exact.value, quality: exact.quality,
      simulated: false, sourceTs: exact.ts,
      referenceTs: exact.ts, referenceValue: exact.value,
      referenceQuality: exact.quality, referenceSimulated: false, reliable: true
    }
  }

  if (last) {
    if (last.quality !== 'Good' || last.simulated) {
      return gapReading(last.simulated ? 'Simulated' : 'BadQuality', last.ts, ts)
    }
    return {
      tagId, source: 'previous', value: last.value, quality: last.quality,
      simulated: false, sourceTs: last.ts,
      ...reference, reliable: last.quality === 'Good'
    }
  }

  return {
    tagId, source: 'none', value: null, simulated: false, sourceTs: null,
    referenceTs: null, referenceValue: null, referenceSimulated: false, reliable: false
  }
}

export function compareTrendReadings(
  a: TrendCursorReading,
  b: TrendCursorReading,
  options: { isBoolean?: boolean } = {}
): TrendComparison {
  if (a.source === 'gap' || b.source === 'gap') return { comparable: false, diff: null, reason: 'gap' }
  if (a.source === 'none' || b.source === 'none' || a.value === null || b.value === null) {
    return { comparable: false, diff: null, reason: 'no-reading' }
  }
  if (!a.reliable || !b.reliable || a.simulated || b.simulated) {
    return { comparable: false, diff: null, reason: 'quality' }
  }
  if (options.isBoolean) return { comparable: false, diff: null, reason: 'boolean' }
  if (a.sourceTs !== null && a.sourceTs === b.sourceTs) {
    return { comparable: false, diff: null, reason: 'same-record' }
  }
  return { comparable: true, diff: b.value - a.value, reason: 'ok' }
}
