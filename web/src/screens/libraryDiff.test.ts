import { describe, expect, it } from 'vitest'
import { diffTemplate, templatePlaceholderUsage } from './libraryDiff'
import type { ScreenDocument, ScreenNode } from './model'

const node = (id: string, fields: Partial<ScreenNode> = {}): ScreenNode => ({
  id, type: 'value', x: 0, y: 0, width: 100, height: 40, rotation: 0, text: id, color: '#7394b8', activeColor: '#34d399',
  unit: '', decimals: 1, min: 0, max: 100, activeThreshold: .5, tagId: null,
  action: { type: 'none', screenId: null, tagId: null, value: 1 }, ...fields
})

const documentWith = (nodes: ScreenNode[]): ScreenDocument => ({ schemaVersion: 1, width: 400, height: 300, background: '#101b2d', nodes })

describe('diffTemplate', () => {
  it('reports no changes for identical template content', () => {
    const doc = documentWith([node('speed', { bind: 'speed' })])
    expect(diffTemplate(doc, ['speed'], structuredClone(doc), ['speed']).hasChanges).toBe(false)
  })

  it('detects renamed placeholders without duplicating binding changes', () => {
    const before = documentWith([node('speed', { bind: 'speed' }), node('start', { type: 'button', action: { type: 'command', screenId: null, tagId: null, bind: 'cmd', value: 1 } })])
    const after = documentWith([node('speed', { bind: 'rpm' }), node('start', { type: 'button', action: { type: 'command', screenId: null, tagId: null, bind: 'cmd', value: 1 } })])
    const diff = diffTemplate(before, ['speed', 'cmd'], after, ['rpm', 'cmd'])
    expect(diff.placeholdersRenamed).toEqual([{ from: 'speed', to: 'rpm' }])
    expect(diff.placeholdersRemoved).toEqual([])
    expect(diff.placeholdersAdded).toEqual([])
    expect(diff.bindingsChanged).toEqual([])
  })

  it('lists removed/added placeholders, binding changes and node add/remove', () => {
    const before = documentWith([
      node('speed', { bind: 'speed' }),
      node('old-panel', { type: 'equipment-panel', commands: [{ key: 'start', label: 'Start', tagId: null, bind: 'start', value: 1 }] })
    ])
    const after = documentWith([
      node('speed', { bind: 'speed', alarmBind: 'alarm' }),
      node('new-chart', { type: 'chart-line', tagBinds: ['speed', 'alarm'] })
    ])
    const diff = diffTemplate(before, ['speed', 'start'], after, ['speed', 'alarm', 'extra'])
    expect(diff.placeholdersRemoved).toEqual(['start'])
    expect(diff.placeholdersAdded).toEqual(['alarm', 'extra'])
    expect(diff.nodesRemoved).toEqual(['old-panel'])
    expect(diff.nodesAdded).toEqual(['new-chart'])
    expect(diff.bindingsChanged).toEqual([{ nodeId: 'speed', slot: 'alarm', from: null, to: 'alarm' }])
    expect(diff.hasChanges).toBe(true)
  })

  it('detects command and multi-tag binding changes on shared nodes', () => {
    const before = documentWith([node('panel', { commands: [{ key: 'run', label: 'Run', tagId: null, bind: 'start', value: 1 }], tagBinds: ['a', 'b'] })])
    const after = documentWith([node('panel', { commands: [{ key: 'run', label: 'Run', tagId: null, bind: 'a', value: 1 }], tagBinds: ['start', 'b'] })])
    const diff = diffTemplate(before, ['start', 'a', 'b'], after, ['start', 'a', 'b'])
    expect(diff.bindingsChanged).toEqual([
      { nodeId: 'panel', slot: 'command:run', from: 'start', to: 'a' },
      { nodeId: 'panel', slot: 'tags:0', from: 'a', to: 'start' }
    ])
    expect(diff.placeholdersRemoved).toEqual([])
    expect(diff.placeholdersAdded).toEqual([])
  })

  it('handles missing documents as empty templates', () => {
    const diff = diffTemplate(null, ['a'], null, [])
    expect(diff).toMatchObject({ placeholdersRemoved: ['a'], placeholdersAdded: [], bindingsChanged: [], nodesAdded: [], nodesRemoved: [], hasChanges: true })
  })
})

describe('templatePlaceholderUsage', () => {
  it('maps placeholders to the nodes that bind them', () => {
    const doc = documentWith([
      node('speed', { text: '转速', bind: 'speed' }),
      node('panel', { text: '泵面板', type: 'equipment-panel', commands: [{ key: 'start', label: '启动', tagId: null, bind: 'speed', value: 1 }] })
    ])
    expect(templatePlaceholderUsage(doc, ['speed', 'unused'])).toEqual([
      { placeholder: 'speed', nodes: [{ id: 'panel', type: 'equipment-panel', label: '泵面板' }, { id: 'speed', type: 'value', label: '转速' }] },
      { placeholder: 'unused', nodes: [] }
    ])
  })
})
