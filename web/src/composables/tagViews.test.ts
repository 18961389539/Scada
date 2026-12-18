import { beforeEach, describe, expect, it } from 'vitest'
import { addTagView, loadTagViews, removeTagView } from './tagViews'

beforeEach(() => localStorage.clear())

describe('tagViews', () => {
  it('saves and reloads filters per user and site', () => {
    const filters = { deviceId: 7, search: '泵', quality: 'abnormal' as const, state: 'stale' as const, sort: 'abnormal' as const, deviceState: '' as const }
    const saved = addTagView('Alice', '本班关键点', filters)

    expect(saved).toHaveLength(1)
    expect(loadTagViews('Alice')[0]).toMatchObject({ name: '本班关键点', filters })
    expect(loadTagViews('Bob')).toEqual([])
  })

  it('removes a view by id', () => {
    const saved = addTagView('Alice', '某产线异常', { quality: 'all', state: 'missing', sort: 'configuration', deviceState: '' })
    expect(removeTagView('Alice', saved[0].id)).toEqual([])
  })

  it('ignores corrupt storage and caps the list', () => {
    localStorage.setItem('scada_tag_views__alice', '{bad json')
    expect(loadTagViews('Alice')).toEqual([])
    for (let index = 0; index < 25; index++) addTagView('Alice', `view-${index}`, { quality: 'all', state: '', sort: 'configuration', deviceState: '' })
    expect(loadTagViews('Alice')).toHaveLength(20)
  })
})