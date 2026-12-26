import { chartTypes, controlTypes, expandNodes, type LibraryItem, type ScreenDocument, type ScreenNode } from './model'

export type PerfReason = 'chart' | 'history' | 'alarmList' | 'manyTags' | 'animation' | 'states' | 'textFit' | 'template' | 'symbol' | 'image' | 'panel'

export interface NodePerfHotspot {
  nodeId: string; label: string; type: string
  costMs: number; share: number
  reasons: PerfReason[]
  tagCount: number
  expandedCount: number
}

export interface ScreenPerfReport {
  nodeCount: number
  visibleCount: number
  controlCount: number
  templateNodeCount: number
  expandedNodeCount: number
  boundTagCount: number
  boundTagIds: number[]
  estimatedRefreshMs: number
  hotspots: NodePerfHotspot[]
}

const baseCost: Record<string, number> = {
  'history-table': 1.8, table: 0.9, 'alarm-list': 1.2, 'alarm-banner': 0.55, 'alarm-stats': 0.55,
  'oee-kpi': 1.2, symbol: 0.45, image: 0.7, gauge: 0.65, dial: 0.65, 'equipment-panel': 0.7,
  progress: 0.35, button: 0.25, value: 0.25, text: 0.15, rectangle: 0.15, ellipse: 0.15
}

const controlSet = new Set<string>(controlTypes)
const chartSet = new Set<string>(chartTypes)

function tagsOf(node: ScreenNode): number[] {
  return [node.tagId, node.alarmTagId, node.action?.tagId, node.animation?.tagId, ...(node.tags ?? []),
    ...(node.commands ?? []).map(command => command.tagId), ...(node.bindings ?? []).map(binding => binding.tagId),
    ...(node.componentBindings ?? []).map(binding => binding.tagId)]
    .filter((id): id is number => id != null)
}

function singleCost(node: ScreenNode): { cost: number; reasons: PerfReason[] } {
  let cost = baseCost[node.type] ?? (chartSet.has(node.type) ? 1.6 : 0.2)
  const reasons: PerfReason[] = []
  if (chartSet.has(node.type)) { cost += node.windowSec ? 0.5 : 0.25; reasons.push(node.windowSec ? 'history' : 'chart') }
  if (node.type === 'history-table') { cost += node.windowSec ? 0.6 : 0.2; reasons.push('history') }
  if (node.type === 'alarm-list') reasons.push('alarmList')
  const tagCount = tagsOf(node).length
  if (tagCount > 1) { cost += 0.12 * (tagCount - 1); if (tagCount > 4) reasons.push('manyTags') }
  if (node.animation) { cost += 0.35; reasons.push('animation') }
  if ((node.states?.length ?? 0) > 4) { cost += 0.2; reasons.push('states') }
  if (node.wrap || node.autoFit) { cost += 0.12; reasons.push('textFit') }
  if (node.type === 'symbol') reasons.push('symbol')
  if (node.type === 'image') reasons.push('image')
  if (node.type === 'equipment-panel') reasons.push('panel')
  return { cost, reasons }
}

function estimateNode(node: ScreenNode, library: readonly LibraryItem[], depth = 0): { cost: number; reasons: PerfReason[]; expandedCount: number; tagCount: number } {
  if (node.type === 'template' && depth < 3) {
    const template = library.find(item => item.kind === 'template' && item.key === node.templateKey)
    const inner = template?.document?.nodes ?? []
    let cost = 0.3, expandedCount = 0, tagCount = (node.bindings ?? []).filter(binding => binding.tagId != null).length
    const reasonSet = new Set<PerfReason>(['template'])
    for (const child of inner) {
      const part = estimateNode(child, library, depth + 1)
      cost += part.cost * 1.15; expandedCount += 1 + part.expandedCount; tagCount += part.tagCount
      for (const reason of part.reasons) reasonSet.add(reason)
    }
    // 实例数量越多，模板展开与绑定解析的固定开销越明显。
    cost += Math.max(0, expandedCount - 4) * 0.06
    return { cost, reasons: [...reasonSet], expandedCount, tagCount }
  }
  const single = singleCost(node)
  return { ...single, expandedCount: 0, tagCount: tagsOf(node).length }
}

/**
 * 画面性能静态分析（不渲染、不请求）：估算每帧刷新耗时，给出控件数量与高开销控件排行。
 * 刷新耗时 = 所有可见图元的基础渲染成本、测点格式化、模板展开与图表/历史查询开销之和；
 * 真实运行/离线预览实测值由 ScreenRuntime 的 render-cost 事件补充，用于校核估算。
 */
export function analyzeScreenPerformance(doc: ScreenDocument, library: readonly LibraryItem[] = []): ScreenPerfReport {
  const nodes = doc.nodes ?? []
  const expanded = expandNodes(nodes, [...library])
  const visible = expanded.filter(node => !node.hidden)
  const tagIds = new Set<number>()
  const hotspots: NodePerfHotspot[] = []
  let estimated = 0.18 // 画布级底噪：背景、坐标换算
  for (const node of nodes) {
    if (node.hidden) continue
    const estimate = estimateNode(node, library)
    estimated += estimate.cost
    for (const id of tagsOf(node)) tagIds.add(id)
    if (node.type === 'template') {
      for (const binding of node.bindings ?? []) if (binding.tagId != null) tagIds.add(binding.tagId)
    }
    hotspots.push({
      nodeId: node.id,
      label: node.text?.trim() || `${node.type} · ${node.id.slice(0, 6)}`,
      type: node.type,
      costMs: Math.round(estimate.cost * 100) / 100,
      share: 0,
      reasons: estimate.reasons,
      tagCount: estimate.tagCount,
      expandedCount: estimate.expandedCount
    })
  }
  for (const node of visible) {
    if (node.ownerId) continue
    for (const id of tagsOf(node)) tagIds.add(id)
  }
  estimated += Math.max(0, tagIds.size - 8) * 0.02
  hotspots.sort((a, b) => b.costMs - a.costMs)
  for (const hotspot of hotspots) hotspot.share = estimated > 0 ? Math.round(hotspot.costMs / estimated * 1000) / 10 : 0
  return {
    nodeCount: nodes.length,
    visibleCount: nodes.filter(node => !node.hidden).length,
    controlCount: nodes.filter(node => !node.hidden && (controlSet.has(node.type) || (node.action && node.action.type !== 'none' && node.action.type !== undefined))).length,
    templateNodeCount: nodes.filter(node => node.type === 'template').length,
    expandedNodeCount: expanded.length,
    boundTagCount: tagIds.size,
    boundTagIds: [...tagIds].sort((a, b) => a - b),
    estimatedRefreshMs: Math.round(estimated * 100) / 100,
    hotspots
  }
}

/** 把一次实测刷新耗时并入滑动平均（预览/运行端上报的 render-cost）。 */
export function averageRefreshMs(samples: readonly number[], next: number): number {
  const finite = samples.filter(value => Number.isFinite(value) && value >= 0)
  const window = [...finite.slice(-19), Number.isFinite(next) && next >= 0 ? next : 0]
  return Math.round(window.reduce((sum, value) => sum + value, 0) / window.length * 100) / 100
}
