import { describe, expect, it } from 'vitest'
import { isBusinessRejection, isDeviceTimeoutCode, parseApiError, requiresReconciliation } from './apiError'

describe('structured API errors', () => {
  it('reads code, category, retryable, traceId and details from an axios-like error', () => {
    const error = parseApiError({
      response: {
        status: 504,
        data: {
          code: 'control.feedback_timeout',
          message: 'feedback timeout',
          category: 'communication',
          retryable: true,
          traceId: 'trace-1',
          details: { deviceId: 12, requiresReconciliation: true }
        }
      }
    })

    expect(error).toMatchObject({
      code: 'control.feedback_timeout',
      category: 'communication',
      retryable: true,
      traceId: 'trace-1',
      details: { deviceId: 12, requiresReconciliation: true }
    })
    expect(requiresReconciliation(error)).toBe(true)
    expect(isBusinessRejection(error)).toBe(false)
  })

  it('distinguishes a business refusal from a device timeout without reading Chinese text', () => {
    const refusal = parseApiError({
      response: {
        data: {
          code: 'control_interlock_failed',
          message: 'whatever',
          category: 'business',
          retryable: false,
          details: { deviceId: 3, interlock: 'permit.condition' }
        }
      }
    })

    expect(isBusinessRejection(refusal)).toBe(true)
    expect(requiresReconciliation(refusal)).toBe(false)
    expect(isDeviceTimeoutCode(refusal?.code)).toBe(false)
    expect(isDeviceTimeoutCode('control.feedback_timeout')).toBe(true)
  })

  it('returns null for legacy plain errors without a structured body', () => {
    expect(parseApiError(new Error('plain error'))).toBeNull()
    expect(parseApiError(undefined)).toBeNull()
  })
})
