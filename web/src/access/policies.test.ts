import { describe, expect, it } from 'vitest'
import { allows } from './policies'

describe('annunciator policy', () => {
  it('lets operators with AckAlarm and area configurers reach annunciator testing', () => {
    expect(allows({ role: 'Operator' }, 'annunciator')).toBe(true)
    expect(allows({ role: 'None', access: { global: [], areas: [{ areaId: 1, permissions: ['AckAlarm'] }] } }, 'annunciator')).toBe(true)
    expect(allows({ role: 'None', access: { global: [], areas: [{ areaId: 1, permissions: ['Configure'] }] } }, 'annunciator')).toBe(true)
  })

  it('still rejects view-only accounts', () => {
    expect(allows({ role: 'Viewer' }, 'annunciator')).toBe(false)
    expect(allows({ role: 'None', access: { global: [], areas: [{ areaId: 1, permissions: ['View'] }] } }, 'annunciator')).toBe(false)
    expect(allows(null, 'annunciator')).toBe(false)
  })
})
