import { controlActionChanged, hasControlAction } from './controlActions'
import type { ScreenDocument, ScreenNode } from './model'

export type ScreenObjectDiffKind = 'added' | 'removed' | 'modified'
export type ScreenDiffGroupKey = 'geometry' | 'text' | 'style' | 'data' | 'action' | 'structure'

export interface ScreenObjectDiffRow {
  id: string
  label: string
  kind: ScreenObjectDiffKind
  fields: string[]
  actionChanged: boolean
}

export interface ScreenDiffLabels {
  groups: Record<ScreenDiffGroupKey, string>
  added: string
  removed: string
}

const diffGroups: { group: ScreenDiffGroupKey; keys: (keyof ScreenNode)[] }[] = [
  { group: 'geometry', keys: ['x', 'y', 'width', 'height', 'rotation'] },
  { group: 'text', keys: ['text', 'texts', 'fontSize'] },
  { group: 'style', keys: ['color', 'activeColor'] },
  { group: 'data', keys: ['tagId', 'alarmTagId', 'unit', 'min', 'max', 'decimals', 'activeThreshold', 'states', 'tags', 'tagBinds', 'windowSec', 'lineId', 'animation', 'animationBind'] },
  { group: 'action', keys: ['action', 'commands'] },
  { group: 'structure', keys: ['type', 'symbol', 'templateKey', 'bindings', 'bind', 'alarmBind', 'points', 'source', 'target'] }
]

function nodeLabel(node: ScreenNode): string {
  return `${node.text || node.type} (#${node.id})`
}

/**
 * 比较两个画面文档，按对象稳定输出 added / removed / modified。
 * before 为基准版本，after 为目标版本（当前草稿或较新发布版）。
 */
export function diffScreenDocuments(
  before: ScreenDocument,
  after: ScreenDocument,
  labels: ScreenDiffLabels
): ScreenObjectDiffRow[] {
  const beforeNodes = new Map(before.nodes.map(node => [node.id, node]))
  const afterNodes = new Map(after.nodes.map(node => [node.id, node]))
  const rows: ScreenObjectDiffRow[] = []
  for (const [id, node] of afterNodes) {
    const previous = beforeNodes.get(id)
    if (!previous) {
      rows.push({ id, label: nodeLabel(node), kind: 'added', fields: [labels.added], actionChanged: hasControlAction(node) })
      continue
    }
    const fields = diffGroups
      .filter(group => JSON.stringify(group.keys.map(key => previous[key])) !== JSON.stringify(group.keys.map(key => node[key])))
      .map(group => labels.groups[group.group])
    if (fields.length) {
      rows.push({
        id,
        label: nodeLabel(node),
        kind: 'modified',
        fields,
        actionChanged: fields.includes(labels.groups.action) || controlActionChanged(previous, node)
      })
    }
  }
  for (const [id, node] of beforeNodes) {
    if (!afterNodes.has(id)) {
      rows.push({ id, label: nodeLabel(node), kind: 'removed', fields: [labels.removed], actionChanged: hasControlAction(node) })
    }
  }
  // 控制动作变更优先，提醒发布者先核对“哪些按钮会写现场”。
  return rows.sort((left, right) => Number(right.actionChanged) - Number(left.actionChanged))
}

export function countScreenDiff(rows: ScreenObjectDiffRow[]): Record<ScreenObjectDiffKind, number> {
  return {
    added: rows.filter(row => row.kind === 'added').length,
    removed: rows.filter(row => row.kind === 'removed').length,
    modified: rows.filter(row => row.kind === 'modified').length
  }
}
