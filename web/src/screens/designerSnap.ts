import type { ScreenDocument, ScreenNode } from './model'

export interface SnapGuides { vertical: number[]; horizontal: number[] }
export interface SnapResult { dx: number; dy: number; guides: SnapGuides | null }

const round = (value: number): number => Math.round(value * 100) / 100

// 拖动吸附的唯一实现：边缘/中心对齐 + 等间距（与已有相邻图元间距相等、或在两侧邻居之间居中）。
// threshold 是逻辑像素（调用方按缩放换算），吸附后与目标的误差为 0，满足 ≤1 逻辑像素的对齐要求。
export function snapMove(
  originals: readonly ScreenNode[],
  others: readonly ScreenNode[],
  doc: Pick<ScreenDocument, 'width' | 'height'>,
  dx: number,
  dy: number,
  threshold: number
): SnapResult {
  if (!originals.length || threshold <= 0) return { dx, dy, guides: null }
  const left = Math.min(...originals.map(node => node.x)) + dx
  const right = Math.max(...originals.map(node => node.x + node.width)) + dx
  const top = Math.min(...originals.map(node => node.y)) + dy
  const bottom = Math.max(...originals.map(node => node.y + node.height)) + dy
  const width = right - left, height = bottom - top
  const vertical = new Set<number>(), horizontal = new Set<number>()

  // ── 边缘 / 中心对齐 ──
  const xTargets: number[] = [0, doc.width / 2, doc.width]
  const yTargets: number[] = [0, doc.height / 2, doc.height]
  for (const node of others) {
    xTargets.push(node.x, node.x + node.width / 2, node.x + node.width)
    yTargets.push(node.y, node.y + node.height / 2, node.y + node.height)
  }
  let edgeDx: number | null = null, edgeDy: number | null = null
  let edgeDxTarget = 0, edgeDyTarget = 0
  for (const value of [left, left + width / 2, right]) {
    for (const target of xTargets) {
      const delta = target - value
      if (Math.abs(delta) <= threshold && (edgeDx === null || Math.abs(delta) < Math.abs(edgeDx))) { edgeDx = delta; edgeDxTarget = target }
    }
  }
  for (const value of [top, top + height / 2, bottom]) {
    for (const target of yTargets) {
      const delta = target - value
      if (Math.abs(delta) <= threshold && (edgeDy === null || Math.abs(delta) < Math.abs(edgeDy))) { edgeDy = delta; edgeDyTarget = target }
    }
  }

  // ── 间距吸附（横向）：静态图元之间已有间距，移动框放在其前/其后保持同间距，或在两邻居之间等距居中 ──
  const rows = others.filter(node => node.y < bottom && node.y + node.height > top).sort((a, b) => a.x - b.x)
  let spaceDx: number | null = null, spaceDxGuide = 0
  const considerSpaceX = (candidateLeft: number, guide: number) => {
    const delta = candidateLeft - left
    if (Math.abs(delta) <= threshold && (spaceDx === null || Math.abs(delta) < Math.abs(spaceDx))) { spaceDx = delta; spaceDxGuide = guide }
  }
  for (let i = 0; i < rows.length; i++) {
    for (let j = i + 1; j < rows.length; j++) {
      const a = rows[i], b = rows[j]
      const gap = b.x - (a.x + a.width)
      if (gap < 0) continue
      // 保持与 a、b 相同间距：放在 a 之前、b 之后，或在两者之间紧贴 a 之后 / 紧贴 b 之前。
      considerSpaceX(a.x - gap - width, a.x)
      considerSpaceX(b.x + b.width + gap, b.x + b.width)
      considerSpaceX(a.x + a.width + gap, a.x + a.width)
      considerSpaceX(b.x - gap - width, b.x)
    }
  }
  // 两侧邻居等距：leftNeighbor.right + x === rightNeighbor.x - (left + x + width)
  const leftNeighbors = rows.filter(node => node.x + node.width <= left + threshold)
  const rightNeighbors = rows.filter(node => node.x >= right - threshold)
  for (const a of leftNeighbors) {
    for (const b of rightNeighbors) {
      if (b.x < a.x + a.width) continue
      const candidateLeft = (a.x + a.width + b.x - width) / 2
      if (b.x - (candidateLeft + width) < -0.01) continue
      considerSpaceX(candidateLeft, a.x + a.width)
    }
  }

  const cols = others.filter(node => node.x < right && node.x + node.width > left).sort((a, b) => a.y - b.y)
  let spaceDy: number | null = null, spaceDyGuide = 0
  const considerSpaceY = (candidateTop: number, guide: number) => {
    const delta = candidateTop - top
    if (Math.abs(delta) <= threshold && (spaceDy === null || Math.abs(delta) < Math.abs(spaceDy))) { spaceDy = delta; spaceDyGuide = guide }
  }
  for (let i = 0; i < cols.length; i++) {
    for (let j = i + 1; j < cols.length; j++) {
      const a = cols[i], b = cols[j]
      const gap = b.y - (a.y + a.height)
      if (gap < 0) continue
      considerSpaceY(a.y - gap - height, a.y)
      considerSpaceY(b.y + b.height + gap, b.y + b.height)
      considerSpaceY(a.y + a.height + gap, a.y + a.height)
      considerSpaceY(b.y - gap - height, b.y)
    }
  }
  const topNeighbors = cols.filter(node => node.y + node.height <= top + threshold)
  const bottomNeighbors = cols.filter(node => node.y >= bottom - threshold)
  for (const a of topNeighbors) {
    for (const b of bottomNeighbors) {
      if (b.y < a.y + a.height) continue
      const candidateTop = (a.y + a.height + b.y - height) / 2
      if (b.y - (candidateTop + height) < -0.01) continue
      considerSpaceY(candidateTop, a.y + a.height)
    }
  }

  // 边缘/中心优先于间距吸附；两者同时命中时取位移更小者。
  let finalDx = dx, finalDy = dy
  if (edgeDx !== null && (spaceDx === null || Math.abs(edgeDx) <= Math.abs(spaceDx))) {
    finalDx = dx + edgeDx; vertical.add(round(edgeDxTarget))
  } else if (spaceDx !== null) {
    finalDx = dx + spaceDx; vertical.add(round(spaceDxGuide))
  }
  if (edgeDy !== null && (spaceDy === null || Math.abs(edgeDy) <= Math.abs(spaceDy))) {
    finalDy = dy + edgeDy; horizontal.add(round(edgeDyTarget))
  } else if (spaceDy !== null) {
    finalDy = dy + spaceDy; horizontal.add(round(spaceDyGuide))
  }
  return {
    dx: round(finalDx), dy: round(finalDy),
    guides: vertical.size || horizontal.size ? { vertical: [...vertical], horizontal: [...horizontal] } : null
  }
}