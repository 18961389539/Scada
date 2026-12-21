import { describe, expect, it } from 'vitest'
import { derivePagePresence, errorStatus, isForbiddenError, isNetworkFailure } from './pagePresence'

describe('derivePagePresence', () => {
  it('未授权优先于一切，即使已有数据', () => {
    expect(derivePagePresence({ forbidden: true, hasData: true, loading: false })).toBe('forbidden')
    expect(derivePagePresence({ forbidden: true, error: new Error('x') })).toBe('forbidden')
  })

  it('首次加载且无数据时为 loading；有数据时后台刷新不遮挡', () => {
    expect(derivePagePresence({ loading: true, hasData: false })).toBe('loading')
    expect(derivePagePresence({ refreshing: true, hasData: true })).toBe('refreshing')
    expect(derivePagePresence({ loading: true, hasData: true })).toBe('ready')
  })

  it('无数据失败为 error，有数据失败降级为 stale 而不是清空', () => {
    expect(derivePagePresence({ error: new Error('boom'), hasData: false })).toBe('error')
    expect(derivePagePresence({ stale: true, hasData: true })).toBe('stale')
    expect(derivePagePresence({ error: new Error('boom'), stale: true, hasData: true })).toBe('stale')
  })

  it('失联优先于过期与后台刷新，且仅在已有数据时出现', () => {
    expect(derivePagePresence({ disconnected: true, hasData: true, stale: true, refreshing: true })).toBe('disconnected')
    expect(derivePagePresence({ disconnected: true, hasData: false, empty: true })).toBe('empty')
  })

  it('空数据与正常态', () => {
    expect(derivePagePresence({ empty: true, hasData: false })).toBe('empty')
    expect(derivePagePresence({ hasData: true })).toBe('ready')
    expect(derivePagePresence({})).toBe('empty')
  })
})

describe('error classifiers', () => {
  it('识别 axios 风格响应状态', () => {
    expect(errorStatus({ response: { status: 403 } })).toBe(403)
    expect(errorStatus({ status: 401 })).toBe(401)
    expect(errorStatus(new Error('network down'))).toBeUndefined()
    expect(isForbiddenError({ response: { status: 403 } })).toBe(true)
    expect(isForbiddenError({ response: { status: 401 } })).toBe(true)
    expect(isForbiddenError({ response: { status: 500 } })).toBe(false)
  })

  it('无 HTTP 状态的错误视为网络类失败', () => {
    expect(isNetworkFailure(new TypeError('Failed to fetch'))).toBe(true)
    expect(isNetworkFailure({ response: { status: 500 } })).toBe(false)
    expect(isNetworkFailure(null)).toBe(false)
  })
})