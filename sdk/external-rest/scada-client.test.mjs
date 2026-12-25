import test from 'node:test'
import assert from 'node:assert/strict'
import { ScadaApiError, ScadaExternalClient } from './scada-client.mjs'

const response = (status, body, headers = {}) => new Response(
  body === null ? null : JSON.stringify(body),
  { status, headers: { 'Content-Type': 'application/json', ...headers } }
)

test('sends authentication, trace, idempotency and captures rate limit metadata', async () => {
  const calls = []
  const client = new ScadaExternalClient({
    baseUrl: 'http://scada.local/',
    apiKey: 'scada_test',
    fetchImpl: async (url, init) => {
      calls.push({ url: String(url), init })
      return response(200, { ok: true }, {
        'X-RateLimit-Limit': '120',
        'X-RateLimit-Remaining': '119',
        'X-RateLimit-Reset': '1800000000',
        'X-Trace-Id': 'trace-1'
      })
    }
  })
  const result = await client.request('/api/v1/webhooks', {
    method: 'POST',
    body: { url: 'http://127.0.0.1/hook' },
    idempotencyKey: 'key-1',
    traceId: 'trace-client'
  })
  assert.deepEqual(result, { ok: true })
  assert.equal(calls.length, 1)
  assert.equal(calls[0].init.headers['X-Api-Key'], 'scada_test')
  assert.equal(calls[0].init.headers['Idempotency-Key'], 'key-1')
  assert.equal(calls[0].init.headers['X-Trace-Id'], 'trace-client')
  assert.equal(client.lastRateLimit.remaining, 119)
  assert.equal(client.lastTraceId, 'trace-1')
})

test('retries 429 using Retry-After and returns the retried response', async () => {
  let calls = 0
  const client = new ScadaExternalClient({
    baseUrl: 'http://scada.local',
    bearerToken: 'scada_key',
    maxRetries: 1,
    fetchImpl: async (_url, init) => {
      calls++
      assert.equal(init.headers.Authorization, 'Bearer scada_key')
      return calls === 1
        ? response(429, { code: 'rate_limited', message: 'slow down' }, { 'Retry-After': '0', 'X-Trace-Id': 'trace-429' })
        : response(200, { status: 'ok' })
    }
  })
  assert.deepEqual(await client.health(), { status: 'ok' })
  assert.equal(calls, 2)
})

test('maps ProblemDetails to ScadaApiError', async () => {
  const client = new ScadaExternalClient({
    baseUrl: 'http://scada.local',
    apiKey: 'scada_key',
    maxRetries: 0,
    fetchImpl: async () => response(403, {
      code: 'forbidden', message: 'missing scope', traceId: 'trace-error'
    }, { 'X-Trace-Id': 'trace-error' })
  })
  await assert.rejects(() => client.getMeta(), error => {
    assert.ok(error instanceof ScadaApiError)
    assert.equal(error.status, 403)
    assert.equal(error.code, 'forbidden')
    assert.equal(error.traceId, 'trace-error')
    return true
  })
})

test('iterates cursor pages without dropping or duplicating items', async () => {
  const pages = {
    '': { items: [{ id: 1 }, { id: 2 }], nextCursor: 'c2', hasMore: true },
    c2: { items: [{ id: 3 }], nextCursor: null, hasMore: false }
  }
  const client = new ScadaExternalClient({
    baseUrl: 'http://scada.local',
    apiKey: 'scada_key',
    fetchImpl: async url => {
      const cursor = new URL(url).searchParams.get('cursor') || ''
      return response(200, pages[cursor])
    }
  })
  const ids = []
  for await (const tag of client.iterateTags({ limit: 2 })) ids.push(tag.id)
  assert.deepEqual(ids, [1, 2, 3])
})
