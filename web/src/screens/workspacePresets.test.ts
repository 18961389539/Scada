import { describe, expect, it } from 'vitest'
import {
  MAX_PRESETS, defaultPreset, findPresetByName, parsePresetStore, removePreset, serializePresetStore,
  setDefaultPreset, upsertPreset, validatePresetName, type WorkspacePreset
} from './workspacePresets'

function preset(id: string, name: string, overrides: Partial<WorkspacePreset> = {}): WorkspacePreset {
  return {
    id, name, screens: [{ screenId: 1, name: 'S1' }], activeIndex: 0, layout: 'single',
    createdAt: 100, updatedAt: 100, ...overrides
  }
}

describe('workspacePresets', () => {
  it('rejects empty and overly long names', () => {
    expect(validatePresetName('   ')).toBe('empty')
    expect(validatePresetName('x'.repeat(41))).toBe('too-long')
    expect(validatePresetName('1 号炉巡检')).toBeNull()
  })

  it('parses invalid storage safely and drops broken entries', () => {
    expect(parsePresetStore(null)).toEqual({ presets: [], defaultId: null })
    expect(parsePresetStore('not json')).toEqual({ presets: [], defaultId: null })
    const parsed = parsePresetStore(JSON.stringify({
      presets: [
        { id: 'p1', name: '巡检', screens: [{ screenId: 3, name: '三号炉' }, { screenId: 3, name: '重复' }, { screenId: 0, name: '坏' }], activeIndex: 9, layout: 'grid3', createdAt: 1 },
        { id: 'p1', name: '重复 id', screens: [{ screenId: 4, name: '四号炉' }] },
        { id: 'bad', name: '缺画面', screens: [] }
      ],
      defaultId: 'missing'
    }))
    expect(parsed.presets).toHaveLength(1)
    expect(parsed.presets[0]).toMatchObject({ id: 'p1', name: '巡检', activeIndex: 0, layout: 'grid3' })
    expect(parsed.presets[0].screens).toEqual([{ screenId: 3, name: '三号炉' }])
    expect(parsed.defaultId).toBeNull()
  })

  it('round-trips through storage and keeps the default only when it exists', () => {
    let store = upsertPreset({ presets: [], defaultId: null }, preset('p1', '1 号炉巡检', { layout: 'grid3' }))
    store = setDefaultPreset(store, 'p1')
    expect(parsePresetStore(serializePresetStore(store))).toEqual(store)
    expect(defaultPreset(store)?.name).toBe('1 号炉巡检')
    expect(setDefaultPreset(store, 'missing').defaultId).toBeNull()
  })

  it('updates by id, finds by name, and caps the number of presets without dropping the default', () => {
    let store = { presets: [] as WorkspacePreset[], defaultId: null as string | null }
    for (let index = 0; index < MAX_PRESETS + 3; index++) {
      store = upsertPreset(store, preset(`p${index}`, `组${index}`, { updatedAt: index + 1 }))
    }
    // p0..p2 已被上限淘汰，p3 是当前最早保留的一项；把它设为默认后新增时不能被淘汰。
    store = setDefaultPreset(store, 'p3')
    expect(store.defaultId).toBe('p3')
    store = upsertPreset(store, preset('new', '新组', { updatedAt: 999 }))
    expect(store.presets).toHaveLength(MAX_PRESETS)
    expect(store.presets.some(item => item.id === 'p3')).toBe(true)
    expect(store.presets.some(item => item.id === 'new')).toBe(true)
    expect(findPresetByName(store, ' 新组 ')?.id).toBe('new')
    store = upsertPreset(store, preset('new', '改名', { updatedAt: 1000, layout: 'grid2' }))
    expect(store.presets.find(item => item.id === 'new')).toMatchObject({ name: '改名', layout: 'grid2' })
  })

  it('clears the default when that preset is removed', () => {
    const store = setDefaultPreset(upsertPreset({ presets: [], defaultId: null }, preset('p1', '巡检')), 'p1')
    expect(removePreset(store, 'p1')).toEqual({ presets: [], defaultId: null })
  })
})
