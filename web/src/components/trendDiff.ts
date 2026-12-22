import type { HistoryGap, HistoryPoint } from '../types'

/**
 * 两条趋势曲线的差值与时偏分析（纯前端计算，不修改原始数据）。
 * 口径：
 *  - 只使用 Good 且非仿真的采样；坏质量/仿真/缺口区间内不取值，也不跨缺口保持上一条采样；
 *  - 采样保持（sample & hold）用于对齐不同采样周期的曲线，对应趋势图的阶梯/保持显示方式；
 *  - 时偏用均匀网格上的互相关估计：正 lag 表示曲线 A 滞后曲线 B（A(t) ≈ B(t - lag)）。
 */

export interface TrendDiffPoint {
  ts: number
  a: number
  b: number
  diff: number
}

export interface TrendDiffSummary {
  count: number
  mean: number
  meanAbs: number
  min: number
  max: number
  maxAbs: number
  minTs: number | null
  maxTs: number | null
}

export type TrendLagReason = 'insufficient' | 'constant' | 'uncorrelated'

export interface TrendLagResult {
  /** 正数：A 滞后 B；负数：A 超前 B；null 表示无法可靠估计 */
  lagMs: number | null
  correlation: number | null
  zeroLagCorrelation: number | null
  samples: number
  gridStepMs: number
  maxLagMs: number
  reliable: boolean
  reason?: TrendLagReason
}

export interface TrendDiffOptions {
  from: number
  to: number
  gaps?: HistoryGap[]
  tagIdA?: number
  tagIdB?: number
  maxPoints?: number
}

export interface TrendLagOptions extends TrendDiffOptions {
  gridPoints?: number
  /** 最大搜索时偏；默认取时间跨度的 10% */
  maxLagMs?: number
}

function isRecovered(gap: HistoryGap): boolean {
  return gap.recoveryStatus === 'Completed' || gap.kind === 'RecoveryCompleted'
}

/** 缺口会阻断采样保持；已恢复的缺口允许重新连接。 */
function blockingGapsFor(tagId: number | undefined, gaps: HistoryGap[] | undefined): HistoryGap[] {
  if (!gaps?.length) return []
  return gaps
    .filter(gap => !isRecovered(gap) && (tagId === undefined || gap.tagId == null || gap.tagId === tagId))
    .filter(gap => gap.to > gap.from)
    .sort((a, b) => a.from - b.from)
}

export function isUsablePoint(point: HistoryPoint): boolean {
  return point.quality === 'Good' && !point.simulated && Number.isFinite(point.value)
}

function prepareUsable(points: HistoryPoint[], from: number, to: number): HistoryPoint[] {
  return points
    .filter(point => point.ts >= from && point.ts <= to && isUsablePoint(point))
    .sort((a, b) => a.ts - b.ts)
}

function lowerBound(points: HistoryPoint[], ts: number): number {
  let low = 0
  let high = points.length
  while (low < high) {
    const mid = (low + high) >> 1
    if (points[mid].ts <= ts) low = mid + 1
    else high = mid
  }
  return low - 1
}

/**
 * 取 ts 时刻的值：使用 ts 之前（含）最后一条有效采样，但不跨过缺口区间。
 * 缺口覆盖 ts，或缺口起点落在 (采样点, ts] 之间时视为无有效值。
 */
export function heldValueAt(points: HistoryPoint[], gaps: HistoryGap[], ts: number): number | undefined {
  if (!points.length) return undefined
  const index = lowerBound(points, ts)
  if (index < 0) return undefined
  const point = points[index]
  for (const gap of gaps) {
    if (gap.from > ts) break
    if (gap.to > point.ts) return undefined
  }
  return point.value
}

/** 按两条曲线采样时间并集对齐，计算 A - B 差值序列；缺口/坏质量/仿真区间不参与。 */
export function buildValueDiff(aPoints: HistoryPoint[], bPoints: HistoryPoint[], options: TrendDiffOptions): TrendDiffPoint[] {
  const { from, to } = options
  if (!(to > from)) return []
  const a = prepareUsable(aPoints, from, to)
  const b = prepareUsable(bPoints, from, to)
  if (!a.length || !b.length) return []
  const gapsA = blockingGapsFor(options.tagIdA, options.gaps)
  const gapsB = blockingGapsFor(options.tagIdB, options.gaps)
  const timestamps = [...new Set([...a.map(point => point.ts), ...b.map(point => point.ts)])].sort((x, y) => x - y)
  const maxPoints = Math.max(4, options.maxPoints ?? 4000)
  const stride = timestamps.length > maxPoints ? Math.ceil(timestamps.length / maxPoints) : 1
  const diff: TrendDiffPoint[] = []
  for (let index = 0; index < timestamps.length; index += stride) {
    const ts = timestamps[index]
    const va = heldValueAt(a, gapsA, ts)
    const vb = heldValueAt(b, gapsB, ts)
    if (va === undefined || vb === undefined) continue
    diff.push({ ts, a: va, b: vb, diff: va - vb })
  }
  return diff
}

export function summarizeDiff(points: TrendDiffPoint[]): TrendDiffSummary {
  if (!points.length) {
    return { count: 0, mean: 0, meanAbs: 0, min: 0, max: 0, maxAbs: 0, minTs: null, maxTs: null }
  }
  let sum = 0
  let sumAbs = 0
  let min = points[0].diff
  let max = points[0].diff
  let minTs = points[0].ts
  let maxTs = points[0].ts
  for (const point of points) {
    sum += point.diff
    sumAbs += Math.abs(point.diff)
    if (point.diff < min) { min = point.diff; minTs = point.ts }
    if (point.diff > max) { max = point.diff; maxTs = point.ts }
  }
  return {
    count: points.length,
    mean: sum / points.length,
    meanAbs: sumAbs / points.length,
    min,
    max,
    maxAbs: Math.max(Math.abs(min), Math.abs(max)),
    minTs,
    maxTs
  }
}

function pearson(xs: number[], ys: number[]): number | null {
  const n = xs.length
  if (n < 2) return null
  let sumX = 0, sumY = 0
  for (let i = 0; i < n; i++) { sumX += xs[i]; sumY += ys[i] }
  const meanX = sumX / n
  const meanY = sumY / n
  let cov = 0, varX = 0, varY = 0
  for (let i = 0; i < n; i++) {
    const dx = xs[i] - meanX
    const dy = ys[i] - meanY
    cov += dx * dy
    varX += dx * dx
    varY += dy * dy
  }
  if (varX <= 1e-12 * n || varY <= 1e-12 * n) return null
  return cov / Math.sqrt(varX * varY)
}

/**
 * 互相关估计两条曲线的时间偏差（整网格步长）。
 * 返回可靠结果需要：有效配对足够、相关系数 >= 0.5、且相对零偏差有实质改善（否则归零）。
 */
export function estimateTimeLag(aPoints: HistoryPoint[], bPoints: HistoryPoint[], options: TrendLagOptions): TrendLagResult {
  const { from, to } = options
  const gridPoints = Math.max(32, Math.min(1200, options.gridPoints ?? 320))
  const gridStepMs = (to - from) / (gridPoints - 1)
  const maxLagSteps = Math.max(1, Math.min(gridPoints - 1, Math.floor((options.maxLagMs ?? (to - from) * 0.1) / Math.max(1, gridStepMs))))
  const maxLagMs = maxLagSteps * gridStepMs
  const base: TrendLagResult = {
    lagMs: null, correlation: null, zeroLagCorrelation: null, samples: 0,
    gridStepMs, maxLagMs, reliable: false
  }
  if (!(to > from) || !Number.isFinite(gridStepMs)) return { ...base, reason: 'insufficient' }

  const a = prepareUsable(aPoints, from, to)
  const b = prepareUsable(bPoints, from, to)
  if (!a.length || !b.length) return { ...base, reason: 'insufficient' }
  // 单点数据经采样保持后在网格上也是常数，但不足以判断趋势是否为恒定，直接判为样本不足。
  if (a.length < 2 || b.length < 2) return { ...base, samples: 0, reason: 'insufficient' }
  const gapsA = blockingGapsFor(options.tagIdA, options.gaps)
  const gapsB = blockingGapsFor(options.tagIdB, options.gaps)
  const aGrid: (number | undefined)[] = []
  const bGrid: (number | undefined)[] = []
  for (let i = 0; i < gridPoints; i++) {
    const ts = from + i * gridStepMs
    aGrid.push(heldValueAt(a, gapsA, ts))
    bGrid.push(heldValueAt(b, gapsB, ts))
  }

  const correlate = (lagSteps: number): { correlation: number | null; pairs: number } => {
    const xs: number[] = []
    const ys: number[] = []
    for (let i = 0; i < gridPoints; i++) {
      const j = i - lagSteps
      if (j < 0 || j >= gridPoints) continue
      const va = aGrid[i]
      const vb = bGrid[j]
      if (va === undefined || vb === undefined) continue
      xs.push(va)
      ys.push(vb)
    }
    return { correlation: pearson(xs, ys), pairs: xs.length }
  }

  const zero = correlate(0)
  base.zeroLagCorrelation = zero.correlation
  const minPairs = Math.max(12, Math.round(gridPoints * 0.25))
  let bestLag = 0
  let bestCorrelation: number | null = zero.correlation
  let bestPairs = zero.pairs
  let sawVariation = zero.correlation !== null
  for (let lag = -maxLagSteps; lag <= maxLagSteps; lag++) {
    if (lag === 0) continue
    const { correlation, pairs } = correlate(lag)
    if (correlation !== null) sawVariation = true
    if (correlation === null || pairs < minPairs) continue
    if (bestCorrelation === null || correlation > bestCorrelation + 1e-9
      || (Math.abs(correlation - bestCorrelation) <= 1e-9 && Math.abs(lag) < Math.abs(bestLag))) {
      bestCorrelation = correlation
      bestLag = lag
      bestPairs = pairs
    }
  }
  if (!sawVariation) return { ...base, samples: zero.pairs, reason: zero.pairs >= minPairs ? 'constant' : 'insufficient' }
  if (bestCorrelation === null || bestPairs < minPairs) return { ...base, samples: bestPairs, reason: 'insufficient' }

  let lagMs = bestLag * gridStepMs
  let correlation = bestCorrelation
  if (bestLag !== 0 && zero.correlation !== null && bestCorrelation - zero.correlation < 0.02) {
    // 零偏差已经同样好：不宣称存在时间偏差，避免把噪声当成时移。
    lagMs = 0
    correlation = zero.correlation
  }
  if (correlation < 0.5) {
    return { ...base, samples: bestPairs, correlation, reason: 'uncorrelated' }
  }
  return {
    ...base,
    lagMs: Math.round(lagMs),
    correlation,
    samples: bestLag === 0 ? zero.pairs : bestPairs,
    reliable: true
  }
}