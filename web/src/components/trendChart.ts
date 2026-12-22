import type { EChartsOption, GridComponentOption, LineSeriesOption, XAXisComponentOption, YAXisComponentOption } from 'echarts'
import type { HistoryGap, HistoryPoint, HistorySeries } from '../types'
import type { ChartPalette } from '../theme'
import { downsamplePointsByPixel } from './pixelSampling'

export interface TrendTrace extends HistorySeries {
  name: string
  unit: string
  isBoolean: boolean
  color: string
}

export type TrendAlarmEventKind = 'start' | 'ack' | 'return'

export interface TrendAlarmMark {
  tagId: number
  alarmId: number
  ts: number
  /** Present only when the event has a real measured value (alarm record value or an exact sample). */
  y?: number
  kind: TrendAlarmEventKind
  shortLabel: string
  label: string
  color: string
}

export interface TrendChartLabels {
  unitless: string
  boolean: string
  aggregateBoolean: string
  zero: string
  one: string
  formatNumber: (value: number) => string
  /** Legend suffix for recorded bad-quality segments; defaults to an empty suffix. */
  badQualityStyle?: string
  /** Legend suffix for recorded simulated segments; defaults to an empty suffix. */
  simulatedStyle?: string
  /** Color used for bad-quality overlay segments; defaults to a warning red. */
  badQualityColor?: string
  /** Color used for simulated overlay segments; defaults to purple. */
  simulatedColor?: string
}

export function formatTrendValue(value: number, trace: Pick<TrendTrace, 'unit' | 'isBoolean'>, aggregated: boolean, labels: TrendChartLabels): string {
  if (trace.isBoolean && !aggregated) {
    if (value === 0) return labels.zero
    if (value === 1) return labels.one
  }
  return [labels.formatNumber(value), trace.unit].filter(Boolean).join(' ')
}

type TracePointClass = 'good' | 'bad' | 'sim'
type DataItem = [number, number | null]

const confirmedGapKinds = new Set<HistoryGap['kind']>([
  'Rejected', 'SampleRejected', 'GapMarkerRejected', 'SpoolDropped', 'Disconnected', 'DeviceOffline',
  'Quarantined', 'DatabaseFailure', 'RecoveryPending'
])

/** Only recorded acquisition/archive loss windows are confirmed gaps; heuristic Missing gaps must not break the line. Recovered gaps may connect again. */
export function isConfirmedGap(gap: HistoryGap): boolean {
  if (gap.recoveryStatus === 'Completed' || gap.kind === 'RecoveryCompleted') return false
  return confirmedGapKinds.has(gap.kind)
}

// 坏质量/仿真点会被拆到单独图层，不需要再用底色缺口断线；其余缺口（含数据缺失）都不允许插值连线。
const nonBreakingGapKinds = new Set<HistoryGap['kind']>(['BadQuality', 'InvalidQuality', 'Simulated'])

/** 会阻断连线的缺口：已恢复的缺口可以重新连接，坏质量/仿真由专用图层处理，其余（含 Missing）直接断线。 */
export function isLineBreakGap(gap: HistoryGap): boolean {
  if (gap.recoveryStatus === 'Completed' || gap.kind === 'RecoveryCompleted') return false
  return !nonBreakingGapKinds.has(gap.kind)
}

function lineBreakGapsFor(tagId: number, gaps: HistoryGap[]): HistoryGap[] {
  return gaps
    .filter(gap => (gap.tagId == null || gap.tagId === tagId) && isLineBreakGap(gap))
    .sort((a, b) => a.from - b.from)
}

function confirmedGapBetween(gaps: HistoryGap[], from: number, to: number): boolean {
  return gaps.some(gap => gap.from < to && gap.to > from)
}

function pointClass(point: HistoryPoint): TracePointClass {
  if (point.simulated) return 'sim'
  return point.quality === 'Good' ? 'good' : 'bad'
}

function breakMarker(previousTs: number, nextTs: number): DataItem {
  const ts = previousTs < nextTs ? Math.floor((previousTs + nextTs) / 2) : nextTs
  return [ts, null]
}

interface TrendPointSegment {
  points: HistoryPoint[]
  previous?: HistoryPoint
  next?: HistoryPoint
}

interface TraceLines {
  main: DataItem[]
  bad: DataItem[]
  sim: DataItem[]
  hasSpecial: boolean
  originalCount: number
  keptCount: number
  sampled: boolean
}

interface PixelSamplingWindow {
  /** 绘图区像素宽度（已扣除左右留白） */
  width: number
  from: number
  to: number
}

function buildTraceLines(trace: TrendTrace, gaps: HistoryGap[], pixel?: PixelSamplingWindow): TraceLines {
  let points = [...trace.points].sort((a, b) => a.ts - b.ts)
  let sampled = false
  let originalCount = points.length
  let keptCount = points.length
  if (pixel && pixel.width >= 4) {
    // 只对「显示」做按像素保峰抽稀：导出会重新按原始采样读取，不依赖这里抽稀后的点。
    const reduced = downsamplePointsByPixel(points, {
      widthPx: pixel.width, from: pixel.from, to: pixel.to, tagId: trace.tagId, gaps
    })
    points = reduced.points
    sampled = reduced.sampled
    originalCount = reduced.originalCount
    keptCount = reduced.keptCount
  }
  // 数据缺失（Missing）与各类写入/采集缺口一样直接断线，不能把缺失区间画成连续的正常曲线。
  const confirmed = lineBreakGapsFor(trace.tagId, gaps)
  const runs: { cls: TracePointClass; points: HistoryPoint[] }[] = []
  for (let index = 0; index < points.length; index++) {
    const point = points[index]
    const cls = pointClass(point)
    const previous = points[index - 1]
    const lastRun = runs[runs.length - 1]
    const broken = previous != null && confirmedGapBetween(confirmed, previous.ts, point.ts)
    if (lastRun && lastRun.cls === cls && !broken) lastRun.points.push(point)
    else runs.push({ cls, points: [point] })
  }

  const main: DataItem[] = []
  let lastGoodTs: number | null = null
  let specialSinceLastGood = false
  for (const run of runs) {
    if (run.cls !== 'good') { specialSinceLastGood = true; continue }
    const first = run.points[0]
    if (lastGoodTs != null && (specialSinceLastGood || confirmedGapBetween(confirmed, lastGoodTs, first.ts))) {
      main.push(breakMarker(lastGoodTs, first.ts))
    }
    for (const point of run.points) main.push([point.ts, point.value])
    lastGoodTs = run.points[run.points.length - 1].ts
    specialSinceLastGood = false
  }

  const specialSegments: Record<'bad' | 'sim', TrendPointSegment[]> = { bad: [], sim: [] }
  runs.forEach((run, runIndex) => {
    if (run.cls === 'good') return
    const previousRun = runs[runIndex - 1]
    const nextRun = runs[runIndex + 1]
    const first = run.points[0]
    const last = run.points[run.points.length - 1]
    const segment: TrendPointSegment = { points: run.points }
    // Only good neighbours anchor a dashed/dotted segment; do not draw across confirmed gaps.
    if (previousRun?.cls === 'good') {
      const previous = previousRun.points[previousRun.points.length - 1]
      if (!confirmedGapBetween(confirmed, previous.ts, first.ts)) segment.previous = previous
    }
    if (nextRun?.cls === 'good') {
      const next = nextRun.points[0]
      if (!confirmedGapBetween(confirmed, last.ts, next.ts)) segment.next = next
    }
    specialSegments[run.cls].push(segment)
  })

  const flatten = (segments: TrendPointSegment[]): DataItem[] => {
    const data: DataItem[] = []
    for (const segment of segments) {
      const merged: HistoryPoint[] = []
      if (segment.previous) merged.push(segment.previous)
      merged.push(...segment.points)
      if (segment.next) merged.push(segment.next)
      if (!merged.length) continue
      if (data.length) data.push(breakMarker(data[data.length - 1][0], merged[0].ts))
      for (const point of merged) data.push([point.ts, point.value])
    }
    return data
  }

  const bad = flatten(specialSegments.bad)
  const sim = flatten(specialSegments.sim)
  return { main, bad, sim, hasSpecial: bad.length > 0 || sim.length > 0, originalCount, keptCount, sampled }
}

export function buildTrendChart(traces: TrendTrace[], options: {
  from: number
  to: number
  resolution: string
  palette: ChartPalette
  labels: TrendChartLabels
  marks?: TrendAlarmMark[]
  gaps?: HistoryGap[]
  /** 图表容器像素宽度；提供后按绘图区像素宽度对序列做保峰降采样，避免超长序列拖慢渲染。 */
  pixelWidth?: number
}) {
  const { from, to, palette, labels } = options
  const aggregated = options.resolution !== 'Raw'
  const gaps = options.gaps ?? []
  // 绘图区左右留白与 grid 配置保持一致（left: 64, right: 24）。
  const plotWidth = Math.max(0, Math.floor(options.pixelWidth ?? 0) - 88)
  const pixelWindow: PixelSamplingWindow | undefined = plotWidth >= 4 ? { width: plotWidth, from, to } : undefined
  let pixelOriginal = 0
  let pixelKept = 0
  let pixelSampled = false
  const hasGap = (tagId: number) => gaps.some(gap => gap.tagId == null || gap.tagId === tagId)
  const tracks: { key: string; label: string; isBoolean: boolean; traces: TrendTrace[] }[] = []
  for (const trace of traces.filter(trace => trace.points.length || hasGap(trace.tagId))) {
    const unit = trace.unit.trim()
    // Missing units do not establish that two points have compatible dimensions.
    const key = trace.isBoolean ? `boolean:${trace.tagId}` : unit ? `unit:${unit}` : `tag:${trace.tagId}`
    let track = tracks.find(track => track.key === key)
    if (!track) {
      track = {
        key, isBoolean: trace.isBoolean, traces: [],
        label: trace.isBoolean ? `${trace.name} - ${aggregated ? labels.aggregateBoolean : labels.boolean}` : unit || `${trace.name} - ${labels.unitless}`
      }
      tracks.push(track)
    }
    track.traces.push(trace)
  }

  const grid: GridComponentOption[] = []
  const xAxis: XAXisComponentOption[] = []
  const yAxis: YAXisComponentOption[] = []
  const series: LineSeriesOption[] = []
  let top = 56
  tracks.forEach((track, index) => {
    const height = tracks.length === 1 ? 240 : track.isBoolean ? 76 : 160
    grid.push({ left: 64, right: 24, top, height })
    xAxis.push({
      type: 'time', gridIndex: index, min: from, max: to,
      axisLabel: { show: index === tracks.length - 1, hideOverlap: true, color: palette.muted },
      axisTick: { show: index === tracks.length - 1 }
    })
    yAxis.push({
      type: 'value', gridIndex: index, scale: !track.isBoolean,
      name: track.label, nameLocation: 'end', nameRotate: 0, nameGap: 12,
      nameTruncate: { maxWidth: 240, ellipsis: '...' },
      nameTextStyle: { align: 'left', color: palette.text },
      min: track.isBoolean ? 0 : undefined,
      max: track.isBoolean ? 1 : undefined,
      interval: track.isBoolean ? aggregated ? 0.5 : 1 : undefined,
      axisLabel: { color: palette.muted },
      splitLine: { lineStyle: { color: palette.split } }
    })
    for (const trace of track.traces) {
      const baseName = trace.unit && !trace.isBoolean ? `${trace.name} [${trace.unit}]` : trace.name
      const lines = buildTraceLines(trace, gaps, pixelWindow)
      pixelOriginal += lines.originalCount
      pixelKept += lines.keptCount
      if (lines.sampled) pixelSampled = true
      const step = trace.isBoolean && !aggregated ? 'end' as const : false
      const hasBreaks = lines.main.some(item => item[1] === null)
      const hasConfirmed = gaps.some(gap => (gap.tagId == null || gap.tagId === trace.tagId) && isLineBreakGap(gap))
      const tooltip = { valueFormatter: (value: unknown) => formatTrendValue(Number(Array.isArray(value) ? value[1] : value), trace, aggregated, labels) }
      const mainId = String(trace.tagId)
      series.push({
        id: mainId,
        name: baseName,
        type: 'line', xAxisIndex: index, yAxisIndex: index,
        step,
        connectNulls: false,
        showSymbol: lines.main.length === 1 && trace.points.length === 1, symbolSize: 6,
        // 已按像素保留极值/坏质量/尖峰，并包含缺口断线标记后不再交给 LTTB 二次抽稀，避免单点尖峰或断线被抹掉。
        sampling: trace.isBoolean || hasConfirmed || hasBreaks || lines.hasSpecial || lines.sampled ? undefined : 'lttb',
        lineStyle: { width: 1.6 }, itemStyle: { color: trace.color },
        tooltip,
        data: lines.main,
        markPoint: markPoint(trace.tagId, options.marks ?? []),
        markLine: eventMarkLines(trace.tagId, options.marks ?? []),
        markArea: gapAreas(trace.tagId, gaps)
      })
      const badColor = labels.badQualityColor ?? '#d4380d'
      const simColor = labels.simulatedColor ?? '#722ed1'
      const addOverlay = (kind: 'bad' | 'sim', data: DataItem[], suffix: string | undefined) => {
        if (!data.length) return
        const suffixText = suffix ? ` · ${suffix}` : ''
        const color = kind === 'bad' ? badColor : simColor
        series.push({
          id: `${mainId}:${kind}`,
          name: `${baseName}${suffixText}`,
          type: 'line', xAxisIndex: index, yAxisIndex: index,
          step,
          connectNulls: false,
          showSymbol: data.filter(item => item[1] !== null).length === 1, symbolSize: 5,
          sampling: undefined,
          lineStyle: { width: 1.6, type: kind === 'bad' ? 'dashed' : 'dotted', color },
          itemStyle: { color },
          tooltip,
          data
        })
      }
      addOverlay('bad', lines.bad, labels.badQualityStyle)
      addOverlay('sim', lines.sim, labels.simulatedStyle)
    }
    top += height + 44
  })
  const height = Math.max(300, top + 20)
  const axisIndices = tracks.map((_, index) => index)
  const option: EChartsOption = {
    textStyle: { color: palette.text },
    tooltip: { trigger: 'axis', confine: true, axisPointer: { type: 'cross' } },
    axisPointer: { link: [{ xAxisIndex: 'all' }] },
    legend: { type: 'scroll', top: 4, textStyle: { color: palette.text }, tooltip: { show: true } },
    grid, xAxis, yAxis, series, animation: false,
    brush: {
      xAxisIndex: axisIndices,
      brushMode: 'single',
      brushLink: 'all',
      outOfBrush: { colorAlpha: 0.35 },
      brushStyle: { color: 'rgba(22,104,220,0.10)', borderColor: '#1668dc', borderWidth: 1 }
    },
    dataZoom: [
      { type: 'inside', xAxisIndex: axisIndices, filterMode: 'none', start: 0, end: 100 },
      { type: 'slider', xAxisIndex: axisIndices, filterMode: 'none', height: 18, bottom: 8, showDetail: false, ...palette.zoom, handleSize: '80%', moveHandleSize: 3 }
    ]
  }
  return { tracks, height, option, pixelSampled, pixelOriginal, pixelKept }
}


function gapAreas(tagId: number, gaps: HistoryGap[]): LineSeriesOption['markArea'] {
  const items = gaps.filter(gap => gap.tagId == null || gap.tagId === tagId)
  if (!items.length) return undefined
  const color = (kind: HistoryGap['kind']) => kind === 'BadQuality' || kind === 'InvalidQuality' ? 'rgba(200, 80, 80, 0.18)'
    : kind === 'Rejected' || kind === 'SampleRejected' ? 'rgba(180, 120, 0, 0.22)'
    : kind === 'GapMarkerRejected' ? 'rgba(120, 110, 90, 0.16)'
    : kind === 'SpoolDropped' ? 'rgba(160, 60, 160, 0.18)'
    : kind === 'Quarantined' ? 'rgba(200, 110, 30, 0.22)'
    : kind === 'Disconnected' || kind === 'DeviceOffline' ? 'rgba(170, 60, 30, 0.22)'
    : kind === 'DatabaseFailure' || kind === 'RecoveryPending' ? 'rgba(200, 40, 120, 0.18)'
    : kind === 'RecoveryCompleted' ? 'rgba(30, 150, 90, 0.14)'
    : kind === 'Simulated' ? 'rgba(30, 120, 180, 0.18)'
    : 'rgba(120, 120, 120, 0.16)'
  return {
    silent: true,
    data: items.map(gap => [
      {
        xAxis: gap.from,
        itemStyle: {
          color: gap.recoveryStatus === 'Completed' ? 'rgba(30, 150, 90, 0.12)' : color(gap.kind),
          borderType: gap.rangeConfidence === 'Estimated' ? 'dashed' : 'solid',
          borderColor: gap.rangeConfidence === 'Estimated' ? 'rgba(180, 120, 0, 0.6)' : 'transparent',
          borderWidth: gap.rangeConfidence === 'Estimated' ? 1 : 0
        },
        name: gap.kind
      },
      { xAxis: gap.to }
    ])
  }
}

function hasFiniteY(mark: TrendAlarmMark): boolean {
  return typeof mark.y === 'number' && Number.isFinite(mark.y)
}

function markPoint(tagId: number, marks: TrendAlarmMark[]): LineSeriesOption['markPoint'] {
  const mine = marks.filter(mark => mark.tagId === tagId && hasFiniteY(mark))
  if (!mine.length) return undefined
  return {
    symbol: 'circle',
    symbolSize: 12,
    z: 5,
    tooltip: { trigger: 'item' },
    data: mine.map(mark => ({
      name: mark.label,
      xAxis: mark.ts,
      yAxis: mark.y as number,
      alarmId: mark.alarmId,
      itemStyle: { color: mark.color, borderColor: '#fff', borderWidth: 1 }
    }))
  }
}

function eventMarkLines(tagId: number, marks: TrendAlarmMark[]): LineSeriesOption['markLine'] {
  const mine = marks.filter(mark => mark.tagId === tagId && !hasFiniteY(mark))
  if (!mine.length) return undefined
  return {
    symbol: 'none',
    animation: false,
    silent: false,
    data: mine.map(mark => ({
      xAxis: mark.ts,
      name: mark.label,
      alarmId: mark.alarmId,
      lineStyle: { color: mark.color, type: 'dashed', width: 1 },
      label: { show: true, formatter: mark.shortLabel, position: 'insideEndTop', color: mark.color, fontSize: 10 }
    })) as never
  }
}
