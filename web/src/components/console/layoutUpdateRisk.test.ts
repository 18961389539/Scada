import { describe, expect, it } from 'vitest'
import type { HmiLayout, HmiRegion } from '../../api/hmiLayouts'
import { assessLayoutUpdate } from './layoutUpdateRisk'

const region = (id: string, overrides: Partial<HmiRegion> = {}): HmiRegion => ({
  id, kind: 'screen', screenId: 1, title: id, row: 1, col: 1, rowSpan: 1, colSpan: 1, ...overrides
})

function layout(id: number, monitors: HmiRegion[][]): HmiLayout {
  return {
    id, name: `layout-${id}`, revision: id, updatedTs: 1, updatedBy: 'admin',
    document: {
      monitors: monitors.map((regions, index) => ({ name: `monitor-${index}`, columns: 12, rows: 12, regions }))
    }
  }
}

describe('assessLayoutUpdate', () => {
  it('keeps title-only changes normal', () => {
    const current = layout(1, [[region('main', { title: '主工艺区' })]])
    const next = layout(2, [[region('main', { title: '主工艺区-新' })]])
    expect(assessLayoutUpdate(current, next, 0)).toEqual({ risk: 'normal', closedRegions: [], changedRegions: [], monitorRemoved: false })
  })

  it('marks removed regions as dangerous', () => {
    const current = layout(1, [[region('main'), region('side')]])
    const next = layout(2, [[region('main')]])
    const result = assessLayoutUpdate(current, next, 0)
    expect(result.risk).toBe('danger')
    expect(result.closedRegions).toEqual(['side'])
  })

  it('marks changed screen bindings, kinds and alarm scopes as dangerous', () => {
    const current = layout(1, [[
      region('main', { screenId: 1 }),
      region('list', { kind: 'alarmList', screenId: null, alarmAreaId: 1 }),
      region('nav', { kind: 'navigation', screenId: null })
    ]])
    const next = layout(2, [[
      region('main', { screenId: 2 }),
      region('list', { kind: 'alarmList', screenId: null, alarmAreaId: 2 }),
      region('nav', { kind: 'screen', screenId: 3 })
    ]])
    const result = assessLayoutUpdate(current, next, 0)
    expect(result.risk).toBe('danger')
    expect(result.closedRegions).toEqual([])
    expect(result.changedRegions).toEqual(['main', 'list', 'nav'])
  })

  it('treats removing the current monitor as dangerous', () => {
    const current = layout(1, [[region('main')], [region('side')]])
    const next = layout(2, [[region('main')]])
    const result = assessLayoutUpdate(current, next, 1)
    expect(result.risk).toBe('danger')
    expect(result.monitorRemoved).toBe(true)
    expect(result.closedRegions).toEqual(['side'])
  })

  it('only inspects the current monitor', () => {
    const current = layout(1, [[region('main')], [region('side')]])
    const next = layout(2, [[region('main')], []])
    expect(assessLayoutUpdate(current, next, 0).risk).toBe('normal')
    expect(assessLayoutUpdate(current, next, 1).risk).toBe('danger')
  })
})
