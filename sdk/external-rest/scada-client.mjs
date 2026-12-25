// Dependency-free JavaScript/ESM client for the SCADA External REST API v1.
// Node.js 22+ (uses global fetch/URL/AbortSignal).

export class ScadaApiError extends Error {
  constructor(status, problem, traceId) {
    const message = problem?.message || problem?.detail || problem?.title || `HTTP ${status}`
    super(message)
    this.name = 'ScadaApiError'
    this.status = status
    this.code = problem?.code || 'error'
    this.traceId = problem?.traceId || traceId || null
    this.problem = problem
  }
}

export class ScadaExternalClient {
  /**
   * @param {{ baseUrl: string, apiKey?: string, bearerToken?: string, fetchImpl?: typeof fetch,
   *           maxRetries?: number, defaultHeaders?: Record<string,string> }} options
   */
  constructor(options) {
    if (!options?.baseUrl) throw new TypeError('baseUrl is required')
    this.baseUrl = options.baseUrl.replace(/\/+$/, '') + '/'
    this.apiKey = options.apiKey
    this.bearerToken = options.bearerToken
    this.fetchImpl = options.fetchImpl || globalThis.fetch
    this.maxRetries = options.maxRetries ?? 2
    this.defaultHeaders = { ...(options.defaultHeaders || {}) }
    this.lastRateLimit = null
    this.lastTraceId = null
  }

  /**
   * Low-level request helper. Returns parsed JSON, text, or null for 204.
   * Throws ScadaApiError on non-2xx responses.
   */
  async request(path, init = {}) {
    const method = init.method || 'GET'
    const url = new URL(String(path).replace(/^\/+/, ''), this.baseUrl)
    for (const [key, value] of Object.entries(init.query || {})) {
      if (value !== undefined && value !== null && value !== '') url.searchParams.set(key, String(value))
    }

    const headers = {
      Accept: 'application/json',
      'X-Api-Version': 'v1',
      ...this.defaultHeaders,
      ...(init.headers || {})
    }
    if (this.apiKey) headers['X-Api-Key'] = this.apiKey
    else if (this.bearerToken) headers.Authorization = `Bearer ${this.bearerToken}`
    if (init.traceId) {
      headers['X-Trace-Id'] = init.traceId
      headers['X-Correlation-Id'] = init.traceId
    }
    if (init.idempotencyKey) headers['Idempotency-Key'] = init.idempotencyKey

    let body
    if (init.body !== undefined) {
      if (typeof init.body === 'string' || init.body instanceof Uint8Array) body = init.body
      else {
        body = JSON.stringify(init.body)
        headers['Content-Type'] = 'application/json'
      }
    }

    for (let attempt = 0; ; attempt++) {
      const response = await this.fetchImpl(url, { method, headers, body, signal: init.signal })
      this.#captureHeaders(response)
      if (response.status === 429 && attempt < this.maxRetries) {
        const seconds = Number(response.headers.get('Retry-After') || '1')
        await new Promise(resolve => setTimeout(resolve, Math.min(Math.max(seconds, 0), 30) * 1000))
        continue
      }

      const text = response.status === 204 ? '' : await response.text()
      const contentType = response.headers.get('Content-Type') || ''
      let payload = null
      if (text) {
        if (contentType.includes('json')) {
          try { payload = JSON.parse(text) } catch { payload = null }
        } else {
          payload = text
        }
      }
      if (!response.ok) {
        throw new ScadaApiError(response.status, payload, this.lastTraceId)
      }
      if (response.status === 204) return null
      if (typeof payload === 'string' || payload === null) return payload
      return payload
    }
  }

  #captureHeaders(response) {
    const limit = response.headers.get('X-RateLimit-Limit')
    if (limit !== null) {
      this.lastRateLimit = {
        limit: Number(limit),
        remaining: Number(response.headers.get('X-RateLimit-Remaining') || '0'),
        reset: Number(response.headers.get('X-RateLimit-Reset') || '0')
      }
    }
    this.lastTraceId = response.headers.get('X-Trace-Id') || response.headers.get('X-Correlation-Id')
  }

  getMeta() { return this.request('/api/v1/meta') }
  health() { return this.request('/api/v1/health') }
  listTags(params = {}) { return this.request('/api/v1/tags/page', { query: params }) }
  async *iterateTags(params = {}) {
    let cursor = params.cursor
    while (true) {
      const page = await this.listTags({ ...params, cursor })
      for (const item of page.items) yield item
      if (!page.hasMore || !page.nextCursor) return
      cursor = page.nextCursor
    }
  }
  listAlarms(params = {}) { return this.request('/api/v1/alarms/page', { query: params }) }
  async *iterateAlarms(params = {}) {
    let cursor = params.cursor
    while (true) {
      const page = await this.listAlarms({ ...params, cursor })
      for (const item of page.items) yield item
      if (!page.hasMore || !page.nextCursor) return
      cursor = page.nextCursor
    }
  }
  getRealtime(tagIds) {
    return this.request('/api/v1/realtime', { query: { tagIds: Array.isArray(tagIds) ? tagIds.join(',') : tagIds } })
  }
  queryHistory(params) { return this.request('/api/v1/history', { query: params }) }
  command(body, idempotencyKey) {
    return this.request('/api/v1/commands', { method: 'POST', body, idempotencyKey })
  }
  createWebhook(body, idempotencyKey) {
    return this.request('/api/v1/webhooks', { method: 'POST', body, idempotencyKey })
  }
  listWebhooks() { return this.request('/api/v1/webhooks') }
  deleteWebhook(id) { return this.request(`/api/v1/webhooks/${id}`, { method: 'DELETE' }) }
  createExport(body) { return this.request('/api/v1/exports', { method: 'POST', body }) }
  getExport(id) { return this.request(`/api/v1/exports/${id}`) }
  getExportResult(id, format = 'json') {
    return this.request(`/api/v1/exports/${id}/result`, { query: { format } })
  }
}
