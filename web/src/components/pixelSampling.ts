import type { HistoryGap, HistoryPoint } from '../types'

export interface PixelSamplingOptions {
  /** 绘图区宽度（像素）。每个像素列对应一个桶。 */
  widthPx: number
  /** 时间范围（与 x 轴 min/max 一致）。 */
  from: number
  to: number
  /** 当前序列所属测点：只采用全局或该测点的确认缺口。 */
  tagId?: number
  gaps?: HistoryGap[]
  /** 每像素桶超过多少个点才值得抽稀（默认 2）。 */
  pointsPerPixelThreshold?: number
}

export interface PixelSamplingResult {
  points: HistoryPoint[]
  sampled: boolean
  originalCount: number
  keptCount: number
  buckets: number
}

const confirmedGapKinds = new Set<HistoryGap['kind']>([
  'Rejected', 'SampleRejected', 'GapMarkerRejected', 'SpoolDropped', 'Disconnected', 'DeviceOffline',
  'Quarantined', 'DatabaseFailure', 'RecoveryPending'
])

function isConfirmedGap(gap: HistoryGap): boolean {
  if (gap.recoveryStatus === 'Completed' || gap.kind === 'RecoveryCompleted') return false
  return confirmedGapKinds.has(gap.kind)
}

function isSpecialPoint(point: HistoryPoint): boolean {
  return point.simulated === true || point.quality !== 'Good'
}

/**
 * 按图表像素宽度做保峰降采样：把时间轴切成与像素列等宽的桶，
 * 每个桶保留首点、末点、最小值和最大值（按时间顺序去重）。
 * - 布尔/阶跃序列的最小/最大正好保留跳变两侧，不丢边沿；
 * - 含质量不良/仿真点或确认缺口边界的桶整桶保留，避免破坏虚线分段、断线与 gap 标记；
 * - 点数不超过「像素宽度 × 阈值」时直接返回原数组，不引入无谓副本。
 */
export function downsamplePointsByPixel(points: HistoryPoint[], options: PixelSamplingOptions): PixelSamplingResult {
  const originalCount = points.length
  const width = Math.floor(options.widthPx)
  const span = options.to - options.from
  const threshold = options.pointsPerPixelThreshold ?? 2
  const unsampled = (): PixelSamplingResult => ({
    points, sampled: false, originalCount, keptCount: originalCount, buckets: 0
  })
  if (width < 4 || !Number.isFinite(span) || span <= 0 || originalCount <= Math.max(8, width * threshold)) return unsampled()

  const sorted = [...points].sort((a, b) => a.ts - b.ts)
  const gaps = (options.gaps ?? [])
    .filter(gap => (gap.tagId == null || gap.tagId === options.tagId) && isConfirmedGap(gap))
    .sort((a, b) => a.from - b.from)
  const bucketOf = (ts: number): number => {
    const clamped = Math.min(options.to, Math.max(options.from, ts))
    return Math.min(width - 1, Math.floor(((clamped - options.from) / span) * width))
  }
  const crossesGap = (previous: HistoryPoint, next: HistoryPoint): boolean =>
    gaps.some(gap => gap.from < next.ts && gap.to > previous.ts)

  const kept: HistoryPoint[] = []
  let buckets = 0
  let start = 0
  while (start < sorted.length) {
    const bucket = bucketOf(sorted[start].ts)
    let end = start + 1
    while (end < sorted.length && bucketOf(sorted[end].ts) === bucket) end++
    buckets++
    let hasBoundary = false
    let hasSpecial = false
    for (let index = start; index < end; index++) {
      if (isSpecialPoint(sorted[index])) { hasSpecial = true; break }
      if (index > start && crossesGap(sorted[index - 1], sorted[index])) { hasBoundary = true; break }
    }
    if (hasBoundary || hasSpecial || end - start <= 2) {
      for (let index = start; index < end; index++) kept.push(sorted[index])
    } else {
      let minIndex = start
      let maxIndex = start
      for (let index = start + 1; index < end; index++) {
        const value = sorted[index].value
        if (value < sorted[minIndex].value) minIndex = index
        if (value > sorted[maxIndex].value) maxIndex = index
      }
      const picks = [...new Set([start, minIndex, maxIndex, end - 1])].sort((a, b) => a - b)
      for (const index of picks) kept.push(sorted[index])
    }
    start = end
  }
  return {
    points: kept,
    sampled: kept.length < originalCount,
    originalCount,
    keptCount: kept.length,
    buckets
  }
}