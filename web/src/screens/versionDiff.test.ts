import { describe, expect, it } from 'vitest'
import { createNode, emptyDocument, type ScreenDocument, type ScreenNode } from './model'
import { countScreenDiff, diffScreenDocuments, type ScreenDiffLabels } from './versionDiff'

const labels: ScreenDiffLabels = {
  groups: { geometry: '位置', text: '文字', style: '样式', data: '数据', action: '动作', structure: '结构' },
  added: '仅目标版本有',
  removed: '仅基准版本有'
}

function node(id: string, overrides: Partial<ScreenNode> = {}): ScreenNode {
  return { ...createNode('rectangle'), id, text: id, ...overrides }
}

function doc(nodes: ScreenNode[]): ScreenDocument {
  return { ...emptyDocument(), nodes }
}

describe('diffScreenDocuments', () => {
  it('separates added, removed and modified objects', () => {
    const before = doc([
      node('same'),
      node('removed'),
      node('changed', { x: 10, text: '旧标题' })
    ])
    const after = doc([
      node('same'),
      node('added'),
      node('changed', { x: 80, text: '旧标题' })
    ])

    const rows = diffScreenDocuments(before, after, labels)
    expect(countScreenDiff(rows)).toEqual({ added: 1, removed: 1, modified: 1 })
    expect(rows.find(row => row.id === 'added')).toMatchObject({ kind: 'added', fields: [labels.added] })
    expect(rows.find(row => row.id === 'removed')).toMatchObject({ kind: 'removed', fields: [labels.removed] })
    expect(rows.find(row => row.id === 'changed')).toMatchObject({ kind: 'modified', fields: ['位置'], actionChanged: false })
  })

  it('prioritizes rows whose control actions are added, removed or changed', () => {
    const action = { type: 'command' as const, tagId: 9, screenId: null, value: 1 }
    const before = doc([node('plain'), node('button', { action })])
    const after = doc([
      node('plain', { x: 20 }),
      node('button', { action: { ...action, value: 2 } }),
      node('new-button', { type: 'button', action })
    ])

    const rows = diffScreenDocuments(before, after, labels)
    expect(rows.slice(0, 2).every(row => row.actionChanged)).toBe(true)
    expect(rows.at(-1)).toMatchObject({ id: 'plain', kind: 'modified', actionChanged: false })
    expect(countScreenDiff(rows)).toEqual({ added: 1, removed: 0, modified: 2 })
  })
})
