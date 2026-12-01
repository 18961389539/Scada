import { describe, expect, it } from 'vitest'
import { SCREEN_SNAPSHOT_RECONCILE_MS, shouldRefreshScreenSnapshot } from './screenSnapshot'

describe('shouldRefreshScreenSnapshot', () => {
  const now = 1_000_000

  it('keeps pulling while the hub is down', () => {
    expect(shouldRefreshScreenSnapshot(false, now, now)).toBe(true)
  })

  it('waits out the reconcile window while the hub is connected', () => {
    expect(shouldRefreshScreenSnapshot(true, now - SCREEN_SNAPSHOT_RECONCILE_MS + 1, now)).toBe(false)
    expect(shouldRefreshScreenSnapshot(true, now - SCREEN_SNAPSHOT_RECONCILE_MS, now)).toBe(true)
  })

  it('pulls immediately when no snapshot has landed yet', () => {
    expect(shouldRefreshScreenSnapshot(true, 0, now)).toBe(true)
  })
})