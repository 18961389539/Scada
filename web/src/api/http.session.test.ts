import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

type RequestInterceptor = (config: Record<string, unknown>) => Promise<Record<string, unknown>>

const requestInterceptors: RequestInterceptor[] = []
const post = vi.fn()
const create = vi.fn(() => ({
  interceptors: {
    request: { use: (fn: RequestInterceptor) => requestInterceptors.push(fn) },
    response: { use: () => {} }
  }
}))

vi.mock('axios', () => ({
  default: {
    create,
    post,
    isAxiosError: () => false
  }
}))

async function load() {
  vi.resetModules()
  requestInterceptors.length = 0
  post.mockReset()
  return await import('./http')
}

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  document.cookie = 'scada_csrf=; path=/; expires=Thu, 01 Jan 1970 00:00:00 GMT'
})

afterEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  document.cookie = 'scada_csrf=; path=/; expires=Thu, 01 Jan 1970 00:00:00 GMT'
})

describe('memory access token, refresh cookie and CSRF header', () => {
  it('refreshes via HttpOnly cookie without Authorization header and keeps the token in memory', async () => {
    const http = await load()
    document.cookie = 'scada_csrf=initial-csrf; path=/'
    post.mockResolvedValueOnce({
      data: { token: 'short-access', expiresAt: '2030-01-01T00:00:00Z', csrfToken: 'rotated-csrf', user: { id: 1 } }
    })
    const token = await http.refreshSession()

    expect(token).toBe('short-access')
    expect(http.readStoredToken()).toBe('short-access')
    expect(http.readCsrfToken()).toBe('rotated-csrf')
    expect(post).toHaveBeenCalledTimes(1)
    const [url, body, options] = post.mock.calls[0] as [string, unknown, { withCredentials?: boolean; headers: Record<string, string> }]
    expect(url).toBe('/api/auth/refresh')
    expect(body).toBeNull()
    expect(options.withCredentials).toBe(true)
    expect(options.headers.Authorization).toBeUndefined()
    expect(options.headers['X-Scada-CSRF']).toBe('initial-csrf')
    expect(localStorage.getItem('scada_token')).toBeNull()
    expect(sessionStorage.getItem('scada_token')).toBeNull()
  })

  it('sends CSRF header on writes only, and Bearer header from memory on API calls', async () => {
    const http = await load()
    http.storeToken('short-access')
    http.storeCsrfToken('csrf-abc')

    const write = await requestInterceptors[0]({ method: 'post', url: '/tags', headers: {} })
    expect(write.headers).toMatchObject({ Authorization: 'Bearer short-access', 'X-Scada-CSRF': 'csrf-abc' })

    const read = await requestInterceptors[0]({ method: 'get', url: '/tags', headers: {} })
    expect(read.headers).toMatchObject({ Authorization: 'Bearer short-access' })
    expect((read.headers as Record<string, string>)['X-Scada-CSRF']).toBeUndefined()
  })

  it('falls back to the non-HttpOnly CSRF cookie after a page reload', async () => {
    const http = await load()
    document.cookie = 'scada_csrf=cookie-csrf; path=/'
    expect(http.readCsrfToken()).toBe('cookie-csrf')

    const write = await requestInterceptors[0]({ method: 'delete', url: '/tags/1', headers: {} })
    expect((write.headers as Record<string, string>)['X-Scada-CSRF']).toBe('cookie-csrf')
  })

  it('clears in-memory session when refresh fails', async () => {
    const http = await load()
    localStorage.setItem('scada_user', JSON.stringify({ id: 1 }))
    post.mockRejectedValueOnce(new Error('401'))
    expect(await http.refreshSession()).toBeNull()
    expect(http.readStoredToken()).toBe('')
    expect(localStorage.getItem('scada_user')).toBeNull()
  })
})
