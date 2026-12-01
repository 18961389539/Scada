import { describe, expect, it } from 'vitest'
import { screenIndexFromRows } from './screenTagIndex'

describe('screenIndexFromRows', () => {
  it('keeps server order and drops empty rows', () => {
    const index = screenIndexFromRows([
      { tagId: 7, screens: [{ id: 2, name: '锅炉' }, { id: 9, name: '总览' }] },
      { tagId: 0, screens: [{ id: 1, name: '空' }] },
      { tagId: 3, screens: [] }
    ])

    expect([...index.keys()]).toEqual([7])
    expect(index.get(7)?.map(screen => screen.id)).toEqual([2, 9])
  })
})