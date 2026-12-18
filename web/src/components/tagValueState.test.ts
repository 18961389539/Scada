import { describe, expect, it } from 'vitest'
import { deriveTagValueState } from './tagValueState'

describe('deriveTagValueState', () => {
  it('marks a missing value before any other state', () => {
    expect(deriveTagValueState({ hasValue: false, quality: 'Good', stale: true })).toBe('missing')
  })

  it('keeps an old value pending verification after a reconnect', () => {
    expect(deriveTagValueState({ hasValue: true, quality: 'Good', receivedSinceReconnect: false })).toBe('pending-verify')
  })

  it('marks simulated values independently of quality', () => {
    expect(deriveTagValueState({ hasValue: true, quality: 'Good', simulated: true })).toBe('simulated')
  })

  it('marks bad quality before stale', () => {
    expect(deriveTagValueState({ hasValue: true, quality: 'Bad', stale: true })).toBe('bad-quality')
  })

  it('marks only stale good values as last-valid', () => {
    expect(deriveTagValueState({ hasValue: true, quality: 'Good', stale: true })).toBe('last-valid')
    expect(deriveTagValueState({ hasValue: true, quality: 'Good' })).toBe('live')
  })
})