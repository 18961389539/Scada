import type { Device, Tag } from '../types'
import type { ScreenDocument, ScreenNode } from './model'

export type TagReplaceKind = 'prefix' | 'device' | 'station'
export interface TagReplaceRule { kind: TagReplaceKind; source: string; target: string }
export interface TagReplacePair { from: Tag; to: Tag }
export interface TagReplaceUnresolved { tag: Tag; reason: 'noTarget' | 'targetNotFound' | 'ambiguous' }
export interface TagReplaceMappingResult { mapping: Record<number, number>; pairs: TagReplacePair[]; unresolved: TagReplaceUnresolved[] }

const normalize = (value: string): string => value.trim().toLowerCase().replace(/[\s_\-./]+/g, '_').replace(/^_+|_+$/g, '')

/** 去掉测点名里携带的设备名前缀，得到「本地名」（如 Motor1_Run → Run），用于跨设备/工站匹配同名测点。 */
export function localTagName(tagName: string, deviceName: string | undefined): string {
  const name = tagName.trim(), device = deviceName?.trim()
  if (!device) return name
  const lower = name.toLowerCase(), prefix = device.toLowerCase()
  if (!lower.startsWith(prefix)) return name
  return name.slice(device.length).replace(/^[\s_\-./]+/, '') || name
}

function uniqueMatch(candidates: Tag[], from: Tag, localName: string, deviceName: string | undefined): { tag?: Tag; reason?: TagReplaceUnresolved['reason'] } {
  const exact = candidates.filter(tag => tag.name === from.name)
  if (exact.length === 1) return { tag: exact[0] }
  const local = normalize(localName)
  const byLocal = candidates.filter(tag => {
    const candidateLocal = normalize(localTagName(tag.name, deviceName))
    return candidateLocal === local || normalize(tag.name) === local || normalize(tag.name).endsWith(`_${local}`)
  })
  if (byLocal.length === 1) return { tag: byLocal[0] }
  if (byLocal.length > 1) return { reason: 'ambiguous' }
  return { reason: 'noTarget' }
}

/**
 * 按规则生成「源测点 → 目标测点」映射：
 * - prefix：测点名把 source 前缀替换为 target 前缀（如 ST01_ → ST02_）
 * - device：设备 source(id) 上的测点映射到设备 target(id) 上的同名/同本地名测点
 * - station：工站 source(stationNumber) 的设备逐台对应到工站 target 的设备，再按本地名映射测点
 * 只返回能唯一确定目标的映射；未匹配的源测点单列，供替换前预览。
 */
export function buildTagMapping(tags: readonly Tag[], devices: readonly Device[], rule: TagReplaceRule): TagReplaceMappingResult {
  const mapping: Record<number, number> = {}, pairs: TagReplacePair[] = [], unresolved: TagReplaceUnresolved[] = []
  const byName = new Map(tags.map(tag => [tag.name, tag]))
  const deviceById = new Map(devices.map(device => [device.id, device]))
  const source = rule.source.trim(), target = rule.target.trim()
  if (!source || !target || source === target) return { mapping, pairs, unresolved }

  if (rule.kind === 'prefix') {
    for (const tag of tags) {
      if (!tag.name.startsWith(source)) continue
      const candidate = target + tag.name.slice(source.length)
      const to = byName.get(candidate)
      if (to && to.id !== tag.id) { mapping[tag.id] = to.id; pairs.push({ from: tag, to }) }
      else unresolved.push({ tag, reason: to ? 'noTarget' : 'targetNotFound' })
    }
    return { mapping, pairs, unresolved }
  }

  // device / station 都先建立「源设备 → 目标设备」配对。
  const devicePairs: { from: Device; to: Device }[] = []
  if (rule.kind === 'device') {
    const from = deviceById.get(Number(source)), to = deviceById.get(Number(target))
    if (from && to && from.id !== to.id) devicePairs.push({ from, to })
  } else {
    const fromStation = Number(source), toStation = Number(target)
    const sources = devices.filter(device => device.stationNumber === fromStation)
    const targets = devices.filter(device => device.stationNumber === toStation)
    for (const from of sources) {
      const bySameName = targets.filter(device => device.name === from.name)
      if (bySameName.length === 1) devicePairs.push({ from, to: bySameName[0] })
      else if (sources.length === targets.length && sources.length > 0 && targets.length > 0) {
        const index = [...sources].sort((a, b) => a.id - b.id).indexOf(from)
        const to = [...targets].sort((a, b) => a.id - b.id)[index]
        if (to) devicePairs.push({ from, to })
      }
    }
  }
  for (const { from, to } of devicePairs) {
    const sourceTags = tags.filter(tag => tag.deviceId === from.id)
    const targetTags = tags.filter(tag => tag.deviceId === to.id)
    for (const tag of sourceTags) {
      const local = localTagName(tag.name, from.name)
      const match = uniqueMatch(targetTags, tag, local, to.name)
      if (match.tag && match.tag.id !== tag.id) { mapping[tag.id] = match.tag.id; pairs.push({ from: tag, to: match.tag }) }
      else unresolved.push({ tag, reason: match.reason ?? 'noTarget' })
    }
  }
  return { mapping, pairs, unresolved }
}

export type TagReplaceSlot = 'value' | 'alarm' | 'action' | 'animation' | 'trend' | 'command' | 'binding'
export interface TagReplaceChange {
  nodeId: string; nodeLabel: string; nodeType: string
  slot: TagReplaceSlot; detail: string
  fromTagId: number; toTagId: number
}

function nodeLabel(node: ScreenNode): string {
  return node.text?.trim() || `${node.type} · ${node.id.slice(0, 6)}`
}

/** 扫描画面中所有测点引用（含模板实例绑定、数组测点、命令与动画），与目标映射比对生成替换预览。 */
export function planTagReplace(doc: ScreenDocument, mapping: Record<number, number>, tags: readonly Tag[] = []): TagReplacePlan {
  const names = new Map(tags.map(tag => [tag.id, tag.name]))
  const changes: TagReplaceChange[] = []
  const add = (node: ScreenNode, slot: TagReplaceSlot, detail: string, fromTagId: number | null | undefined) => {
    if (fromTagId == null) return
    const toTagId = mapping[fromTagId]
    if (toTagId == null || toTagId === fromTagId) return
    changes.push({ nodeId: node.id, nodeLabel: nodeLabel(node), nodeType: node.type, slot, detail, fromTagId, toTagId })
  }
  for (const node of doc.nodes) {
    add(node, 'value', names.get(node.tagId ?? -1) ?? '', node.tagId)
    add(node, 'alarm', '', node.alarmTagId)
    add(node, 'action', '', node.action?.tagId)
    add(node, 'animation', '', node.animation?.tagId)
    ;(node.tags ?? []).forEach((id, index) => add(node, 'trend', `#${index + 1}`, id))
    ;(node.commands ?? []).forEach((command, index) => add(node, 'command', command.label || `#${index + 1}`, command.tagId))
    ;(node.bindings ?? []).forEach(binding => add(node, 'binding', binding.key, binding.tagId))
    ;(node.componentBindings ?? []).forEach(binding => add(node, 'binding', `component:${binding.key}`, binding.tagId))
  }
  return { changes, nodeIds: [...new Set(changes.map(change => change.nodeId))] }
}

export interface TagReplacePlan { changes: TagReplaceChange[]; nodeIds: string[] }

/** 应用测点替换（不可变返回新文档）；同一映射只替换一次，整份文档作为一步撤销。 */
export function applyTagReplace(doc: ScreenDocument, mapping: Record<number, number>): ScreenDocument {
  const replace = (id: number | null | undefined): number | null | undefined => id == null ? id : mapping[id] ?? id
  const replaceRequired = (id: number | null | undefined): number | null => {
    const next = replace(id); return next == null ? null : next
  }
  return {
    ...doc,
    nodes: doc.nodes.map(node => {
      let changed = false
      const next: ScreenNode = { ...node }
      if (node.tagId != null && mapping[node.tagId] != null) { next.tagId = replaceRequired(node.tagId); changed = true }
      if (node.alarmTagId != null && mapping[node.alarmTagId] != null) { next.alarmTagId = replaceRequired(node.alarmTagId); changed = true }
      if (node.action?.tagId != null && mapping[node.action.tagId] != null) { next.action = { ...node.action, tagId: replaceRequired(node.action.tagId) }; changed = true }
      if (node.animation?.tagId != null && mapping[node.animation.tagId] != null) { next.animation = { ...node.animation, tagId: replaceRequired(node.animation.tagId) }; changed = true }
      if (node.tags?.some(id => mapping[id] != null)) { next.tags = node.tags.map(id => mapping[id] ?? id); changed = true }
      if (node.commands?.some(command => command.tagId != null && mapping[command.tagId] != null)) {
        next.commands = node.commands.map(command => command.tagId != null && mapping[command.tagId] != null ? { ...command, tagId: mapping[command.tagId] } : command); changed = true
      }
      if (node.bindings?.some(binding => binding.tagId != null && mapping[binding.tagId] != null)) {
        next.bindings = node.bindings.map(binding => binding.tagId != null && mapping[binding.tagId] != null ? { ...binding, tagId: mapping[binding.tagId] } : binding); changed = true
      }
      if (node.componentBindings?.some(binding => binding.tagId != null && mapping[binding.tagId] != null)) {
        next.componentBindings = node.componentBindings.map(binding => binding.tagId != null && mapping[binding.tagId] != null ? { ...binding, tagId: mapping[binding.tagId] } : binding); changed = true
      }
      return changed ? next : node
    })
  }
}
