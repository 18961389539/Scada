export class ScadaApiError extends Error {
  status: number
  code: string
  traceId: string | null
  problem: unknown
}

export interface ScadaClientOptions {
  baseUrl: string
  apiKey?: string
  bearerToken?: string
  fetchImpl?: typeof fetch
  maxRetries?: number
  defaultHeaders?: Record<string, string>
}

export interface CursorPage<T> {
  items: T[]
  nextCursor: string | null
  hasMore: boolean
}

export class ScadaExternalClient {
  constructor(options: ScadaClientOptions)
  lastRateLimit: { limit: number; remaining: number; reset: number } | null
  lastTraceId: string | null
  request<T = unknown>(path: string, init?: {
    method?: string
    query?: Record<string, string | number | boolean | undefined | null>
    body?: unknown
    headers?: Record<string, string>
    idempotencyKey?: string
    traceId?: string
    signal?: AbortSignal
  }): Promise<T>
  getMeta(): Promise<any>
  health(): Promise<any>
  listTags(params?: Record<string, unknown>): Promise<CursorPage<any>>
  iterateTags(params?: Record<string, unknown>): AsyncGenerator<any>
  listAlarms(params?: Record<string, unknown>): Promise<CursorPage<any>>
  iterateAlarms(params?: Record<string, unknown>): AsyncGenerator<any>
  getRealtime(tagIds: number[] | string): Promise<any>
  queryHistory(params: Record<string, unknown>): Promise<any>
  command(body: unknown, idempotencyKey?: string): Promise<any>
  createWebhook(body: unknown, idempotencyKey?: string): Promise<any>
  listWebhooks(): Promise<any>
  deleteWebhook(id: number): Promise<null>
  createExport(body: unknown): Promise<any>
  getExport(id: string): Promise<any>
  getExportResult(id: string, format?: 'json' | 'csv'): Promise<any>
}
