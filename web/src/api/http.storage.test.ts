import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import {
  clearStoredSession,
  isSharedWorkstation,
  readStoredExpires,
  readStoredToken,
  readStoredUser,
  setSharedWorkstation,
  storeExpires,
  storeToken,
  storeUser
} from './http'

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
})

afterEach(() => {
  localStorage.clear()
  sessionStorage.clear()
})

describe('session storage isolation', () => {
  it('keeps regular workstation sessions in localStorage', () => {
    setSharedWorkstation(false)
    storeToken('t1')
    storeUser({ userName: 'alice' })
    storeExpires('2030-01-01T00:00:00Z')

    expect(localStorage.getItem('scada_token')).toBe('t1')
    expect(sessionStorage.getItem('scada_token')).toBeNull()
    expect(readStoredToken()).toBe('t1')
    expect(readStoredUser()).toContain('alice')
    expect(readStoredExpires()).toBe('2030-01-01T00:00:00Z')
  })

  it('keeps shared workstation sessions in sessionStorage and clears previous storage when switching', () => {
    storeToken('old-token')
    storeUser({ userName: 'old' })
    storeExpires('old-expires')

    setSharedWorkstation(true)
    expect(isSharedWorkstation()).toBe(true)
    expect(localStorage.getItem('scada_token')).toBeNull()
    expect(localStorage.getItem('scada_user')).toBeNull()
    expect(sessionStorage.getItem('scada_token')).toBeNull()
    expect(readStoredToken()).toBe('')

    storeToken('shared-token')
    storeUser({ userName: 'bob' })
    storeExpires('shared-expires')
    expect(sessionStorage.getItem('scada_token')).toBe('shared-token')
    expect(localStorage.getItem('scada_token')).toBeNull()
    expect(readStoredToken()).toBe('shared-token')
    expect(readStoredUser()).toContain('bob')
    expect(readStoredExpires()).toBe('shared-expires')
  })

  it('clears both storages so no previous account session survives account switching', () => {
    setSharedWorkstation(true)
    storeToken('a')
    storeUser({ userName: 'a' })
    storeExpires('e')
    localStorage.setItem('scada_token', 'leftover')

    clearStoredSession()
    expect(localStorage.getItem('scada_token')).toBeNull()
    expect(localStorage.getItem('scada_user')).toBeNull()
    expect(sessionStorage.getItem('scada_token')).toBeNull()
    expect(sessionStorage.getItem('scada_user')).toBeNull()
    expect(sessionStorage.getItem('scada_token_expires')).toBeNull()
    expect(readStoredToken()).toBe('')
  })
})