import { describe, expect, it } from 'vitest'
import { commandErrorMessage, errorMessage } from './http'

describe('structured HTTP error messages', () => {
  it('uses the stable revision-conflict code instead of trusting arbitrary message text', () => {
    const message = errorMessage({
      response: {
        status: 409,
        data: { code: 'config_revision_conflict', message: 'arbitrary text', traceId: 'trace-abc' }
      }
    })

    expect(message).not.toContain('arbitrary text')
    expect(message).toContain('trace-abc')
    expect(message).toContain('配置')
  })

  it('falls back to a localized code message when the server message is absent', () => {
    const message = errorMessage({
      response: {
        status: 400,
        data: { code: 'control_interlock_failed', message: '', traceId: 'trace-2' }
      }
    })

    expect(message).toContain('联锁')
    expect(message).toContain('trace-2')
  })

  it('classifies a command timeout response as outcome unknown but keeps a business refusal explicit', () => {
    const timeout = commandErrorMessage({
      response: {
        status: 504,
        data: {
          code: 'control.feedback_timeout',
          message: 'anything',
          category: 'communication',
          retryable: true,
          traceId: 'trace-timeout',
          details: { requiresReconciliation: true, deviceTimeout: true }
        }
      }
    })
    const refusal = commandErrorMessage({
      response: {
        status: 409,
        data: {
          code: 'control_interlock_failed',
          message: '联锁未通过',
          category: 'business',
          retryable: false,
          traceId: 'trace-refusal'
        }
      }
    })

    expect(timeout).not.toContain('anything')
    expect(timeout).toContain('trace-timeout')
    expect(refusal).toContain('联锁未通过')
    expect(refusal).toContain('trace-refusal')
  })

  it('keeps the no-response command path as outcome unknown', () => {
    expect(commandErrorMessage({ response: undefined })).toContain('结果未知')
  })
})
