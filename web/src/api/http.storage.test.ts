import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import {
  clearStoredSession,
  isSharedWorkstation,
  readCsrfToken,
  readStoredExpires,
  readStoredToken,
  readStoredUser,
  setSharedWorkstation,
  storeCsrfToken,
  storeExpires,
  storeToken,
  storeUser,
  TOKEN_KEY
} from './http'

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  clearStoredSession()
})

afterEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  clearStoredSession()
})

describe('session storage isolation', () => {
  it('keeps the short-lived access token in memory only and never persists it to Web Storage', () => {
    setSharedWorkstation(false)
    storeToken('t1')
    storeCsrfToken('csrf-1')
    storeUser({ userName: 'alice' })
    storeExpires('2030-01-01T00:00:00Z')

    expect(localStorage.getItem(TOKEN_KEY)).toBeNull()
    expect(sessionStorage.getItem(TOKEN_KEY)).toBeNull()
    expect(readStoredToken()).toBe('t1')
    expect(readCsrfToken()).toBe('csrf-1')
    expect(localStorage.getItem('scada_user')).toContain('alice')
    expect(sessionStorage.getItem('scada_user')).toBeNull()
    expect(readStoredUser()).toContain('alice')
    expect(readStoredExpires()).toBe('2030-01-01T00:00:00Z')
  })

  it('keeps shared workstation metadata in sessionStorage and clears previous storage when switching', () => {
    storeToken('old-token')
    storeCsrfToken('old-csrf')
    storeUser({ userName: 'old' })
    storeExpires('old-expires')

    setSharedWorkstation(true)
    expect(isSharedWorkstation()).toBe(true)
    expect(localStorage.getItem('scada_user')).toBeNull()
    expect(sessionStorage.getItem('scada_user')).toBeNull()
    expect(readStoredToken()).toBe('')
    expect(readCsrfToken()).toBe('')

    storeToken('shared-token')
    storeCsrfToken('shared-csrf')
    storeUser({ userName: 'bob' })
    storeExpires('shared-expires')
    expect(sessionStorage.getItem(TOKEN_KEY)).toBeNull()
    expect(localStorage.getItem(TOKEN_KEY)).toBeNull()
    expect(readStoredToken()).toBe('shared-token')
    expect(readCsrfToken()).toBe('shared-csrf')
    expect(readStoredUser()).toContain('bob')
    expect(readStoredExpires()).toBe('shared-expires')
    expect(localStorage.getItem('scada_user')).toBeNull()
  })

  it('clears both storages and legacy tokens so no previous account session survives account switching', () => {
    setSharedWorkstation(true)
    storeToken('a')
    storeUser({ userName: 'a' })
    storeExpires('e')
    localStorage.setItem(TOKEN_KEY, 'legacy-leftover')
    sessionStorage.setItem(TOKEN_KEY, 'legacy-leftover-shared')

    clearStoredSession()
    expect(localStorage.getItem(TOKEN_KEY)).toBeNull()
    expect(localStorage.getItem('scada_user')).toBeNull()
    expect(sessionStorage.getItem(TOKEN_KEY)).toBeNull()
    expect(sessionStorage.getItem('scada_user')).toBeNull()
    expect(sessionStorage.getItem('scada_token_expires')).toBeNull()
    expect(readStoredToken()).toBe('')
    expect(readCsrfToken()).toBe('')
  })
})
