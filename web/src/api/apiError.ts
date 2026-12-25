export interface StructuredApiError {
  code?: string
  message?: string
  traceId?: string
  category?: string
  retryable?: boolean
  details: Record<string, unknown>
}

const DEVICE_TIMEOUT_CODES = new Set([
  'device_timeout',
  'external_device_timeout',
  'gateway_timeout',
  'control.feedback_timeout',
  'control.command.result_unknown',
  'control.release.unknown'
])

function nonEmpty(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim() ? value.trim() : undefined
}

function record(value: unknown): Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
    ? value as Record<string, unknown>
    : {}
}

/** 从 axios 错误或响应体中提取统一错误结构；旧接口缺字段时返回 undefined，不依赖中文文案。 */
export function parseApiError(source: unknown): StructuredApiError | null {
  if (source === null || source === undefined) return null
  const container = source as { response?: { data?: unknown } }
  const raw = container.response && typeof container.response === 'object' ? container.response.data : source
  if (raw === null || typeof raw !== 'object') return null
  const body = raw as Record<string, unknown>
  const details = record(body.details)
  const error: StructuredApiError = {
    code: nonEmpty(body.code),
    message: nonEmpty(body.message),
    traceId: nonEmpty(body.traceId),
    category: nonEmpty(body.category),
    retryable: typeof body.retryable === 'boolean' ? body.retryable : undefined,
    details
  }
  // 只把带结构化字段的响应体视为统一错误；普通 Error 的 message 不能冒充错误码。
  return error.code || error.traceId || error.category || error.retryable !== undefined || Object.keys(details).length > 0
    ? error
    : null
}

export function isDeviceTimeoutCode(code: string | null | undefined): boolean {
  return !!code && DEVICE_TIMEOUT_CODES.has(code)
}

export function requiresReconciliation(error: Pick<StructuredApiError, 'code' | 'details'> | null | undefined): boolean {
  if (!error) return false
  return error.details.requiresReconciliation === true
    || error.details.deviceTimeout === true
    || isDeviceTimeoutCode(error.code)
}

export function isBusinessRejection(error: Pick<StructuredApiError, 'category' | 'retryable'> | null | undefined): boolean {
  return !!error && (error.category === 'business' || error.retryable === false)
}
