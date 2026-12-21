import { describe, expect, it } from 'vitest'
import type { ChartPalette } from '../theme'
import type { HistoryGap, HistoryPoint } from '../types'
import { downsamplePointsByPixel } from './pixelSampling'
import { buildTrendChart, type TrendChartLabels, type TrendTrace } from './trendChart'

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

const T0 = 1_767_225_600_000
const HOUR = 3_600_000
const MIN = 60_000

function trace(tagId: number, points: HistoryPoint[], overrides: Partial<TrendTrace> = {}): TrendTrace {
  return { tagId, name: `Tag ${tagId}`, unit: '', isBoolean: false, color: '#1668dc', points, ...overrides }
}

function lineSeries(model: ReturnType<typeof buildTrendChart>) {
  const series = model.option.series
  if (!Array.isArray(series)) throw new Error('Expected series array')
  return series.filter(item => item.type === 'line')
}

describe('一小时内恒定开关量、断线与短尖峰的回放', () => {
  it('断线缺口使恒定开关量曲线断开，不被连线掩盖', () => {
    const points: HistoryPoint[] = [
      { ts: T0, value: 1, quality: 'Good' },
      { ts: T0 + 55 * MIN, value: 1, quality: 'Good' }
    ]
    const gaps: HistoryGap[] = [
      { tagId: 1, from: T0 + 20 * MIN, to: T0 + 35 * MIN, kind: 'Disconnected', detail: '设备失联' }
    ]
    const model = buildTrendChart([trace(1, points, { isBoolean: true })], {
      from: T0, to: T0 + HOUR, resolution: 'Raw', palette, labels, gaps
    })
    const main = lineSeries(model).find(item => item.id === '1') as { data?: (number | null)[][]; markArea?: { data?: unknown[] } } | undefined
    const data = main?.data ?? []
    // 两条保持段之间插入 null 断点，曲线不会用一条直线跨过失联窗口。
    expect(data.some(item => item[1] === null)).toBe(true)
    expect(data.filter(item => item[1] === 1)).toHaveLength(2)
    expect(main?.markArea?.data?.length).toBe(1)
  })

  it('像素抽稀在缩放前后都保留短尖峰与坏质量点', () => {
    const points: HistoryPoint[] = []
    for (let index = 0; index < 3600; index++) {
      points.push({
        ts: T0 + index * 1000,
        value: index === 2400 ? 999 : 20,
        quality: index === 3000 ? 'Bad' : 'Good'
      })
    }
    const full = downsamplePointsByPixel(points, { widthPx: 300, from: T0, to: T0 + HOUR, tagId: 2 })
    expect(full.sampled).toBe(true)
    expect(full.points.some(point => point.value === 999)).toBe(true)
    expect(full.points.some(point => point.ts === T0 + 2400_000 && point.value === 999)).toBe(true)
    expect(full.points.some(point => point.quality === 'Bad')).toBe(true)

    // 缩放（只看尖峰附近 10 分钟）使用同一套像素抽稀，峰值依然可查。
    const zoomFrom = T0 + 35 * MIN, zoomTo = T0 + 45 * MIN
    const zoomPoints = points.filter(point => point.ts >= zoomFrom && point.ts <= zoomTo)
    const zoomed = downsamplePointsByPixel(zoomPoints, { widthPx: 300, from: zoomFrom, to: zoomTo, tagId: 2 })
    expect(zoomed.sampled).toBe(true)
    expect(zoomed.points.some(point => point.value === 999)).toBe(true)
    expect(zoomed.points.some(point => point.quality === 'Bad')).toBe(false)

    // 图表在像素抽稀后不再交给 LTTB 二次抽稀，避免单点尖峰在渲染前被抹掉。
    const model = buildTrendChart([trace(2, points)], {
      from: T0, to: T0 + HOUR, resolution: 'Raw', palette, labels, pixelWidth: 388
    })
    expect(model.pixelSampled).toBe(true)
    const main = lineSeries(model).find(item => item.id === '2') as { data?: (number | null)[][]; sampling?: string } | undefined
    expect(main?.sampling).toBeUndefined()
    expect((main?.data ?? []).some(item => item[1] === 999)).toBe(true)
    const bad = lineSeries(model).find(item => item.id === '2:bad') as { data?: (number | null)[][] } | undefined
    expect((bad?.data ?? []).some(item => item[1] === 20)).toBe(true)
  })

  it('像素抽稀把 Disconnected 视为确认缺口，边界桶整桶保留', () => {
    const points: HistoryPoint[] = Array.from({ length: 3000 }, (_, index) => ({
      ts: T0 + Math.round((HOUR * index) / 2999),
      value: index < 1500 ? 20 : 30,
      quality: 'Good'
    }))
    const gaps: HistoryGap[] = [{ tagId: 7, kind: 'Disconnected', from: T0 + 1200_000, to: T0 + 1800_000 }]
    const result = downsamplePointsByPixel(points, { widthPx: 40, from: T0, to: T0 + HOUR, tagId: 7, gaps })
    expect(result.sampled).toBe(true)
    const boundary = points[1499]
    expect(result.points).toContain(boundary)
  })
})
