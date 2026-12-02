import { describe, expect, it } from 'vitest'
import {
  GAUGE_RADIUS,
  GAUGE_TRACK_STROKE,
  gaugeBandPath,
  gaugePoint,
  gaugeTrackPath
} from './gaugeGeometry'

const node = { min: 0, max: 100 }

describe('gaugeTrackPath', () => {
  it('matches a full-span band on the same geometry as gauge bands', () => {
    expect(gaugeTrackPath(node)).toBe(gaugeBandPath(node, { from: node.min, to: node.max }))
    expect(gaugeTrackPath({ min: 20, max: 80 })).toBe(gaugeBandPath({ min: 20, max: 80 }, { from: 20, to: 80 }))
  })

  it('is a 250° arc around the shared center, not the old hardcoded semicircle', () => {
    const start = gaugePoint(node, node.min, GAUGE_RADIUS)
    const end = gaugePoint(node, node.max, GAUGE_RADIUS)
    const d = gaugeTrackPath(node)
    expect(d).toBe(`M${start.x.toFixed(2)} ${start.y.toFixed(2)} A${GAUGE_RADIUS} ${GAUGE_RADIUS} 0 1 1 ${end.x.toFixed(2)} ${end.y.toFixed(2)}`)
    expect(d).not.toBe('M25 78 A50 50 0 1 1 115 78')
  })

  it('uses a neutral track stroke that is not a status or range-band color', () => {
    expect(GAUGE_TRACK_STROKE).toBe('#334155')
    const stroke = GAUGE_TRACK_STROKE.toLowerCase()
    expect(stroke).not.toBe('#34d399')
    expect(stroke).not.toBe('#f87171')
    expect(stroke).not.toBe('#fbbf24')
  })
})
