import type { ScreenDocument, ScreenNode } from './model'

export type ScaleRule = 'stretch' | 'proportional' | 'fixed'
export type AnchorValue = 0 | 0.5 | 1

export const RESOLUTION_PRESETS: readonly { key: string; width: number; height: number }[] = [
  { key: '1080p', width: 1920, height: 1080 },
  { key: '2k', width: 2560, height: 1440 },
  { key: '4k', width: 3840, height: 2160 }
]

export interface ResolutionTarget { width: number; height: number; rule?: ScaleRule }

const round = (value: number): number => Math.round(value * 100) / 100
const clamp = (value: number, min: number, max: number): number => Math.max(min, Math.min(max, value))

/** 读取图元锚点：0 左/上，0.5 中，1 右/下；缺省贴左上角。 */
export function anchorOf(node: ScreenNode): { x: AnchorValue; y: AnchorValue } {
  const normalize = (value: number | null | undefined): AnchorValue => value === 0.5 ? 0.5 : value === 1 ? 1 : 0
  return { x: normalize(node.anchorX), y: normalize(node.anchorY) }
}

/**
 * 分辨率适配：按锚点与缩放规则把图元从原画布换算到目标画布。
 * - stretch：宽高分别缩放（默认，旧画面保持满画布拉伸行为）
 * - proportional：按较小比例等比缩放，保持控件长宽比
 * - fixed：控件尺寸不变，只按锚点重新定位（适合按钮、文字标签）
 * 结果保留两位小数，锚定边缘误差为 0（≤1 逻辑像素）。
 */
export function adaptNode(node: ScreenNode, doc: Pick<ScreenDocument, 'width' | 'height'>, target: ResolutionTarget): ScreenNode {
  const rule = node.scaleRule ?? target.rule ?? 'stretch'
  const sx = target.width / doc.width, sy = target.height / doc.height
  const uniform = Math.min(sx, sy)
  const scaleW = rule === 'fixed' ? 1 : rule === 'proportional' ? uniform : sx
  const scaleH = rule === 'fixed' ? 1 : rule === 'proportional' ? uniform : sy
  const anchor = anchorOf(node)
  const positionScaleX = rule === 'proportional' ? uniform : sx
  const positionScaleY = rule === 'proportional' ? uniform : sy
  const width = Math.min(target.width, Math.max(16, node.width * scaleW))
  const height = Math.min(target.height, Math.max(16, node.height * scaleH))
  const position = (start: number, size: number, nextSize: number, scale: number, base: number, targetSize: number, anchorValue: AnchorValue): number => {
    if (anchorValue === 1) return targetSize - (base - start - size) * scale - nextSize
    if (anchorValue === 0.5) return targetSize / 2 + (start + size / 2 - base / 2) * scale - nextSize / 2
    return start * scale
  }
  // 位置按坐标比例换算（锚点决定从哪一侧量距离），尺寸按节点缩放规则换算：fixed 保持像素尺寸与边距比例。
  const x = clamp(round(position(node.x, node.width, width, positionScaleX, doc.width, target.width, anchor.x)), 0, Math.max(0, target.width - width))
  const y = clamp(round(position(node.y, node.height, height, positionScaleY, doc.height, target.height, anchor.y)), 0, Math.max(0, target.height - height))
  const next: ScreenNode = { ...node, x, y, width: round(width), height: round(height) }
  if (node.fontSize != null) {
    const scaled = round(clamp(node.fontSize * (rule === 'fixed' ? 1 : uniform), 8, 96))
    next.fontSize = scaled
  }
  return next
}

export function adaptDocument(doc: ScreenDocument, target: ResolutionTarget): ScreenDocument {
  return {
    ...doc,
    width: Math.round(target.width),
    height: Math.round(target.height),
    nodes: doc.nodes.map(node => adaptNode(node, doc, target))
  }
}

/** 画布尺寸调整预览：返回目标文档与尺寸发生变化的图元数量（不修改原文档）。 */
export function planResolutionAdapt(doc: ScreenDocument, target: ResolutionTarget): { document: ScreenDocument; changed: number } {
  const document = adaptDocument(doc, target)
  const changed = document.nodes.filter((node, index) => node.x !== doc.nodes[index].x || node.y !== doc.nodes[index].y
    || node.width !== doc.nodes[index].width || node.height !== doc.nodes[index].height).length
  return { document, changed }
}