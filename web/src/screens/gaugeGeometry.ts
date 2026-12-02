/** 仪表弧：中心 (70, 62)、半径 50，角度 -125° 至 +125°，与指针和刻度共用。 */
export const GAUGE_CENTER = { x: 70, y: 62 } as const
export const GAUGE_RADIUS = 50
export const GAUGE_START_DEG = -125
export const GAUGE_SWEEP_DEG = 250

/** 底槽中性色：深色画布上可见，不是状态绿或量程分段色。 */
export const GAUGE_TRACK_STROKE = '#334155'

export function gaugeAngle(node: { min: number; max: number }, value: number): number {
  const span = node.max - node.min || 1
  return (GAUGE_START_DEG + Math.max(0, Math.min(1, (value - node.min) / span)) * GAUGE_SWEEP_DEG) * Math.PI / 180
}

export function gaugePoint(node: { min: number; max: number }, value: number, radius: number): { x: number; y: number } {
  const angle = gaugeAngle(node, value)
  return { x: GAUGE_CENTER.x + radius * Math.sin(angle), y: GAUGE_CENTER.y - radius * Math.cos(angle) }
}

export function gaugeBandPath(node: { min: number; max: number }, band: { from: number; to: number }): string {
  const start = gaugePoint(node, band.from, GAUGE_RADIUS)
  const end = gaugePoint(node, band.to, GAUGE_RADIUS)
  const large = Math.abs(gaugeAngle(node, band.to) - gaugeAngle(node, band.from)) > Math.PI ? 1 : 0
  return `M${start.x.toFixed(2)} ${start.y.toFixed(2)} A${GAUGE_RADIUS} ${GAUGE_RADIUS} 0 ${large} 1 ${end.x.toFixed(2)} ${end.y.toFixed(2)}`
}

export function gaugeTrackPath(node: { min: number; max: number }): string {
  return gaugeBandPath(node, { from: node.min, to: node.max })
}
