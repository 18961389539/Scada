import { describe, expect, it } from 'vitest'
import { buildTrendChart, formatTrendValue, type TrendAlarmMark, type TrendChartLabels, type TrendTrace } from './trendChart'
import type { ChartPalette } from '../theme'
import type { HistoryGap } from '../types'

const palette: ChartPalette = {
  text: '#333', muted: '#777', split: '#eee', annotationBg: '#fff', annotationText: '#333',
  zoom: {
    borderColor: '#eee', backgroundColor: '#fff', fillerColor: '#ccc',
    dataBackground: { lineStyle: { color: '#ccc' }, areaStyle: { color: '#eee' } },
    selectedDataBackground: { lineStyle: { color: '#333' }, areaStyle: { color: '#ccc' } },
    handleStyle: { color: '#fff', borderColor: '#333' }, moveHandleStyle: { color: '#333' }
  }
}
const labels: TrendChartLabels = {
  unitless: 'No unit', boolean: 'Boolean (0/1)', aggregateBoolean: 'Boolean sample mean (0-1)',
  zero: 'Clear (0)', one: 'Set (1)', formatNumber: value => value.toFixed(3),
  badQualityStyle: 'Bad quality', simulatedStyle: 'Simulated'
}

function trace(tagId: number, points: { ts: number; value: number; quality?: 'Good' | 'Bad' | 'Uncertain' | 'CommFailure'; simulated?: boolean }[], unit = 'C'): TrendTrace {
  return {
    tagId, name: `Device / Point ${tagId}`, unit, isBoolean: false, color: '#1668dc',
    points: points.map(point => ({ quality: 'Good' as const, ...point }))
  }
}

function lineSeries(model: ReturnType<typeof buildTrendChart>) {
  const series = model.option.series
  if (!Array.isArray(series)) throw new Error('Expected series array')
  return series.filter(item => item.type === 'line')
}

describe('trend chart honesty', () => {
  it('breaks the solid line only across confirmed acquisition or archive gaps', () => {
    const points = [
      { ts: 1_000, value: 10 }, { ts: 2_000, value: 11 }, { ts: 3_000, value: 12 }, { ts: 4_000, value: 13 }
    ]
    const confirmed: HistoryGap[] = [{ tagId: 1, from: 2_100, to: 2_900, kind: 'Rejected' }]
    const broken = lineSeries(buildTrendChart([trace(1, points)], { from: 0, to: 5_000, resolution: 'Raw', palette, labels, gaps: confirmed }))
    const brokenData = broken[0].data as unknown as (number | null)[][]
    expect(brokenData.some(item => item[1] === null)).toBe(true)
    expect(brokenData).toHaveLength(5)

    // Missing gaps also break the line: missing intervals must not be interpolated as normal data.
    const inferred: HistoryGap[] = [{ tagId: 1, from: 2_100, to: 2_900, kind: 'Missing' }]
    const continuous = lineSeries(buildTrendChart([trace(1, points)], { from: 0, to: 5_000, resolution: 'Raw', palette, labels, gaps: inferred }))
    const continuousData = continuous[0].data as unknown as (number | null)[][]
    expect(continuousData).toHaveLength(5)
    expect(continuousData.some(item => item[1] === null)).toBe(true)
    expect(continuousData.filter(item => item[1] !== null)).toEqual([[1_000, 10], [2_000, 11], [3_000, 12], [4_000, 13]])
  })

  it('keeps recorded bad-quality and simulated values with distinct line styles and labels', () => {
    const items = [
      { ts: 1_000, value: 10 }, { ts: 2_000, value: 99, quality: 'Bad' as const }, { ts: 3_000, value: 11 },
      { ts: 4_000, value: 77, simulated: true }, { ts: 5_000, value: 12 }
    ]
    const model = buildTrendChart([trace(1, items)], { from: 0, to: 6_000, resolution: 'Raw', palette, labels })
    const series = lineSeries(model)
    const main = series.find(item => item.id === '1') as { step?: boolean; data?: unknown } | undefined
    const bad = series.find(item => item.id === '1:bad') as { name?: string; lineStyle?: { type?: string }; data?: unknown } | undefined
    const sim = series.find(item => item.id === '1:sim') as { name?: string; lineStyle?: { type?: string }; data?: unknown } | undefined
    expect(main?.step).toBe(false)
    expect(bad).toBeDefined()
    expect(sim).toBeDefined()
    expect(bad?.name).toContain('Bad quality')
    expect(sim?.name).toContain('Simulated')
    expect(bad?.lineStyle).toMatchObject({ type: 'dashed' })
    expect(sim?.lineStyle).toMatchObject({ type: 'dotted' })
    // Recorded special points stay visible in the overlays rather than being dropped.
    expect((bad?.data as unknown as (number | null)[][]).some(item => item[1] === 99)).toBe(true)
    expect((sim?.data as unknown as (number | null)[][]).some(item => item[1] === 77)).toBe(true)
    // The solid line breaks around untrusted segments.
    const mainData = main?.data as unknown as (number | null)[][]
    expect(mainData.some(item => item[1] === null)).toBe(true)
  })

  it('shows alarm occurrence at its recorded value and time-only events as vertical lines', () => {
    const marks: TrendAlarmMark[] = [
      { tagId: 1, alarmId: 7, ts: 2_000, y: 500, kind: 'start', shortLabel: 'Start', label: 'Start · high', color: '#d4380d' },
      { tagId: 1, alarmId: 7, ts: 2_500, kind: 'ack', shortLabel: 'Ack', label: 'Ack · high', color: '#d48806' },
      { tagId: 1, alarmId: 7, ts: 3_500, kind: 'return', shortLabel: 'Return', label: 'Return · high', color: '#389e0d' }
    ]
    const model = buildTrendChart([trace(1, [{ ts: 1_000, value: 10 }, { ts: 4_000, value: 20 }])], {
      from: 0, to: 5_000, resolution: 'Raw', palette, labels, marks
    })
    const main = lineSeries(model)[0]
    const markPoint = main.markPoint as { data?: { alarmId: number; xAxis: number; yAxis: number }[] }
    expect(markPoint.data).toHaveLength(1)
    expect(markPoint.data?.[0]).toMatchObject({ alarmId: 7, xAxis: 2_000, yAxis: 500 })
    const markLine = main.markLine as { data?: { alarmId: number; xAxis: number }[] }
    expect(markLine.data?.map(item => item.xAxis)).toEqual([2_500, 3_500])
    expect(markLine.data?.every(item => item.alarmId === 7)).toBe(true)
    expect(markLine.data?.every(item => !('yAxis' in item))).toBe(true)
  })

  it('keeps existing unit grouping, Boolean steps and value formatting behavior', () => {
    const model = buildTrendChart([trace(1, [{ ts: 1_000, value: 100 }]), trace(2, [{ ts: 1_000, value: 0.2 }], 'MPa')], {
      from: 0, to: 2_000, resolution: 'Raw', palette, labels
    })
    expect(model.tracks.map(track => track.traces.map(item => item.tagId))).toEqual([[1], [2]])
    expect(formatTrendValue(1, trace(3, [{ ts: 1, value: 1 }]), false, { ...labels })).toBe('1.000 C')
  })

  it('按绘图区像素宽度做保峰降采样，不丢失单点尖峰', () => {
    const points = Array.from({ length: 6000 }, (_, index) => ({
      ts: Math.round(index * 1_000_000 / 6000),
      value: index === 3210 ? 500 : Math.sin(index / 10) * 100
    }))
    const sampled = buildTrendChart([trace(1, points)], {
      from: 0, to: 1_000_000, resolution: 'Raw', palette, labels, pixelWidth: 388
    })
    expect(sampled.pixelSampled).toBe(true)
    expect(sampled.pixelOriginal).toBe(6000)
    expect(sampled.pixelKept).toBeLessThan(6000)
    const sampledData = lineSeries(sampled)[0].data as unknown as [number, number | null][]
    expect(sampledData.some(([, value]) => value === 500)).toBe(true)
    expect(sampledData[0][0]).toBe(0)
    expect(sampledData[sampledData.length - 1][0]).toBe(points[points.length - 1].ts)

    // 没有像素宽度（或在阈值内）时保持原始数据，供导出与既有行为使用。
    const full = buildTrendChart([trace(1, points)], {
      from: 0, to: 1_000_000, resolution: 'Raw', palette, labels
    })
    expect(full.pixelSampled).toBe(false)
    expect(full.pixelKept).toBe(6000)
    expect(lineSeries(full)[0].data).toHaveLength(6000)
  })

  it('breaks for classified unrecovered gaps but reconnects after replay recovery', () => {
    const points = [{ ts: 1_000, value: 10 }, { ts: 2_000, value: 11 }, { ts: 3_000, value: 12 }, { ts: 4_000, value: 13 }]
    const sampleRejected: HistoryGap[] = [{ tagId: 1, from: 2_100, to: 2_900, kind: 'SampleRejected', lostSamples: 1000 }]
    const broken = lineSeries(buildTrendChart([trace(1, points)], { from: 0, to: 5_000, resolution: 'Raw', palette, labels, gaps: sampleRejected }))
    expect((broken[0].data as unknown as (number | null)[][]).some(item => item[1] === null)).toBe(true)

    const markerRejected: HistoryGap[] = [{ tagId: 1, from: 2_100, to: 2_900, kind: 'GapMarkerRejected', diagnosticEvents: 100, rangeConfidence: 'Estimated' }]
    const markerBroken = lineSeries(buildTrendChart([trace(1, points)], { from: 0, to: 5_000, resolution: 'Raw', palette, labels, gaps: markerRejected }))
    expect((markerBroken[0].data as unknown as (number | null)[][]).some(item => item[1] === null)).toBe(true)
    const markerArea = (markerBroken[0].markArea as { data: { itemStyle?: { borderType?: string } }[][] }).data
    expect(markerArea[0][0].itemStyle?.borderType).toBe('dashed')

    const pendingDb: HistoryGap[] = [{ tagId: 1, from: 2_100, to: 2_900, kind: 'DatabaseFailure', recoveryStatus: 'Pending', rangeConfidence: 'Estimated' }]
    const pendingBroken = lineSeries(buildTrendChart([trace(1, points)], { from: 0, to: 5_000, resolution: 'Raw', palette, labels, gaps: pendingDb }))
    expect((pendingBroken[0].data as unknown as (number | null)[][]).some(item => item[1] === null)).toBe(true)

    const recoveredDb: HistoryGap[] = [{ tagId: 1, from: 2_100, to: 2_900, kind: 'DatabaseFailure', recoveryStatus: 'Completed', rangeConfidence: 'Estimated' }]
    const recovered = lineSeries(buildTrendChart([trace(1, points)], { from: 0, to: 5_000, resolution: 'Raw', palette, labels, gaps: recoveredDb }))
    const recoveredData = recovered[0].data as unknown as (number | null)[][]
    expect(recoveredData).toEqual([[1_000, 10], [2_000, 11], [3_000, 12], [4_000, 13]])
    const recoveredArea = (recovered[0].markArea as { data: { itemStyle?: { color?: string } }[][] }).data
    expect(recoveredArea[0][0].itemStyle?.color).toContain('rgba(30, 150, 90')
  })
})
