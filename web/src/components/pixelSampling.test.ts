import { describe, expect, it } from 'vitest'
import type { HistoryGap, HistoryPoint } from '../types'
import { downsamplePointsByPixel } from './pixelSampling'

function point(ts: number, value: number, overrides: Partial<HistoryPoint> = {}): HistoryPoint {
  return { ts, value, quality: 'Good', ...overrides }
}

function makeSeries(count: number, fn: (index: number) => number = index => index, span = 100_000): HistoryPoint[] {
  return Array.from({ length: count }, (_, index) => point(Math.round((span * index) / (count - 1)), fn(index)))
}

describe('downsamplePointsByPixel', () => {
  it('点数不超过像素宽度的阈值时原样返回', () => {
    const source = makeSeries(50)
    const result = downsamplePointsByPixel(source, { widthPx: 100, from: 0, to: 100_000 })
    expect(result.sampled).toBe(false)
    expect(result.points).toBe(source)
    expect(result.keptCount).toBe(50)
  })

  it('每个像素桶保留首尾与峰谷，峰值与谷值不丢失且时间有序', () => {
    const source: HistoryPoint[] = []
    for (let index = 0; index < 10_000; index++) {
      let value = Math.sin(index / 30)
      if (index === 4321) value = 999 // 单点尖峰
      if (index === 8765) value = -999 // 单点深谷
      source.push(point(index * 10, value))
    }
    const result = downsamplePointsByPixel(source, { widthPx: 100, from: 0, to: 100_000 })
    expect(result.sampled).toBe(true)
    expect(result.keptCount).toBeLessThan(source.length)
    expect(result.keptCount).toBeGreaterThan(100)
    expect(result.points.some(item => item.value === 999)).toBe(true)
    expect(result.points.some(item => item.value === -999)).toBe(true)
    expect(result.points[0]).toBe(source[0])
    expect(result.points[result.points.length - 1]).toBe(source[source.length - 1])
    for (let index = 1; index < result.points.length; index++) {
      expect(result.points[index].ts).toBeGreaterThanOrEqual(result.points[index - 1].ts)
    }
    expect(new Set(result.points.map(item => item.ts)).size).toBe(result.points.length)
  })

  it('布尔阶跃序列的跳变边沿保留', () => {
    const source = Array.from({ length: 4000 }, (_, index) => point(index * 25, index % 500 < 250 ? 0 : 1))
    const result = downsamplePointsByPixel(source, { widthPx: 80, from: 0, to: 100_000 })
    // 每个桶同时包含 0 与 1 时，min/max 都会保留，跳变不丢。
    const keptValues = new Set(result.points.map(item => item.value))
    expect(keptValues).toEqual(new Set([0, 1]))
    expect(result.keptCount).toBeLessThan(source.length)
  })

  it('含质量不良或仿真点的桶整桶保留，不改变虚线/点线分段', () => {
    const source = makeSeries(4000)
    source[1234] = { ...source[1234], quality: 'Bad' }
    source[2345] = { ...source[2345], simulated: true }
    const result = downsamplePointsByPixel(source, { widthPx: 50, from: 0, to: 100_000 })
    expect(result.sampled).toBe(true)
    const bucketStart = Math.floor((source[1234].ts / 100_000) * 50)
    const bucketEnd = Math.floor((source[2345].ts / 100_000) * 50)
    // 与对应桶内全部原始点一致（被整桶保留）
    for (const special of [source[1234], source[2345]]) {
      const bucket = Math.floor((special.ts / 100_000) * 50)
      const originals = source.filter(item => Math.min(49, Math.floor((item.ts / 100_000) * 50)) === bucket)
      const kept = result.points.filter(item => Math.min(49, Math.floor((item.ts / 100_000) * 50)) === bucket)
      expect(kept).toHaveLength(originals.length)
    }
    expect(bucketStart).toBeLessThan(bucketEnd)
  })

  it('确认缺口边界所在的桶整桶保留', () => {
    const source = makeSeries(3000)
    // 边界两侧落在同一像素桶内（跨桶的缺口由桶首尾点天然保留）。
    const previous = source[1501]
    const boundary = source[1502]
    const gaps: HistoryGap[] = [{ kind: 'Rejected', from: previous.ts + 1, to: boundary.ts - 1 }]
    const result = downsamplePointsByPixel(source, { widthPx: 40, from: 0, to: 100_000, tagId: 7, gaps })
    const bucket = Math.min(39, Math.floor((boundary.ts / 100_000) * 40))
    const originals = source.filter(item => Math.min(39, Math.floor((item.ts / 100_000) * 40)) === bucket)
    const kept = result.points.filter(item => Math.min(39, Math.floor((item.ts / 100_000) * 40)) === bucket)
    expect(kept).toHaveLength(originals.length)
    expect(kept).toContain(boundary)
  })

  it('非确认缺口（Missing/Simulated 区间）不阻止抽稀，也不按同样规则整桶保留', () => {
    const source = makeSeries(3000)
    const gaps: HistoryGap[] = [{ kind: 'Missing', from: 0, to: 100_000 }]
    const result = downsamplePointsByPixel(source, { widthPx: 40, from: 0, to: 100_000, tagId: 7, gaps })
    expect(result.sampled).toBe(true)
    expect(result.keptCount).toBeLessThan(300)
  })

  it('其他测点的缺口不影响当前测点', () => {
    const source = makeSeries(3000)
    const gaps: HistoryGap[] = [{ kind: 'Rejected', from: 0, to: 100_000, tagId: 99 }]
    const result = downsamplePointsByPixel(source, { widthPx: 40, from: 0, to: 100_000, tagId: 7, gaps })
    expect(result.keptCount).toBeLessThan(300)
  })

  it('无效宽度或时间范围时不抽稀', () => {
    const source = makeSeries(3000)
    expect(downsamplePointsByPixel(source, { widthPx: 0, from: 0, to: 100_000 }).sampled).toBe(false)
    expect(downsamplePointsByPixel(source, { widthPx: 100, from: 100, to: 100 }).sampled).toBe(false)
  })
})