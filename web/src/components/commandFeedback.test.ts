import { describe, expect, it } from 'vitest'
import { classifyCommandError, classifyCommandResult, classifyCommandStatus, feedbackForCommandError, feedbackForCommandResult } from './commandFeedback'

describe('命令反馈分类', () => {
  it('明确拒绝与未下发分开', () => {
    expect(classifyCommandResult({ success: false, message: '拒绝', readBack: null, outcome: 'NotSent', refusals: ['无权控制'] })).toBe('rejected')
    expect(classifyCommandResult({ success: false, message: '未下发', readBack: null, outcome: 'NotSent' })).toBe('not-sent')
    expect(classifyCommandResult({ success: false, message: '设备拒绝', readBack: null, outcome: 'Failed' })).toBe('rejected')
  })

  it('已受理、已确认和结果未知互不混淆', () => {
    expect(classifyCommandResult({ success: false, message: '待复核', readBack: null, outcome: 'NotSent', pending: true })).toBe('accepted')
    expect(classifyCommandResult({ success: true, message: '成功', readBack: 1, outcome: 'Confirmed' })).toBe('confirmed')
    expect(classifyCommandResult({ success: false, message: '未知', readBack: null, outcome: 'Unknown' })).toBe('unknown')
  })

  it('无响应是结果未知，服务端返回错误才是明确拒绝', () => {
    expect(classifyCommandError({ response: undefined })).toBe('unknown')
    expect(classifyCommandError({ response: { status: 400 } })).toBe('rejected')
  })

  it('设备超时与业务拒绝按结构化字段区分，不依赖中文文案', () => {
    const timeout = {
      response: {
        status: 504,
        data: {
          code: 'control.feedback_timeout',
          message: 'anything',
          category: 'communication',
          retryable: true,
          details: { requiresReconciliation: true, deviceTimeout: true }
        }
      }
    }
    const refusal = {
      response: {
        status: 409,
        data: {
          code: 'control_interlock_failed',
          message: 'anything',
          category: 'business',
          retryable: false,
          details: { interlock: 'permit.condition' }
        }
      }
    }

    expect(classifyCommandError(timeout)).toBe('unknown')
    expect(classifyCommandError(refusal)).toBe('rejected')
    expect(classifyCommandResult({
      success: false, message: 'anything', readBack: null, outcome: 'Unknown', errorCode: 'control.feedback_timeout',
      error: {
        code: 'control.feedback_timeout', message: 'anything', traceId: 'trace', category: 'communication',
        retryable: true, details: { requiresReconciliation: true, deviceTimeout: true }
      }
    })).toBe('unknown')
    expect(classifyCommandResult({
      success: false, message: 'anything', readBack: null, outcome: 'NotSent', errorCode: 'control_interlock_failed',
      error: {
        code: 'control_interlock_failed', message: 'anything', traceId: 'trace', category: 'business',
        retryable: false, details: { interlock: 'permit.condition' }
      }
    })).toBe('rejected')
  })

  it('点动保持原有反馈语义，普通写入才区分未知', () => {
    const unknown = { success: false, message: '未知', readBack: null, outcome: 'Unknown' as const }
    expect(feedbackForCommandResult(unknown, 'momentary')).toBe('rejected')
    expect(feedbackForCommandResult(unknown, 'write')).toBe('unknown')
    expect(feedbackForCommandError({ response: undefined }, 'momentary')).toBe('rejected')
    expect(feedbackForCommandError({ response: undefined }, 'write')).toBe('unknown')
  })

  it('回执状态按同一套四态映射', () => {
    expect(classifyCommandStatus({
      id: 'x', gatewayId: 1, deviceId: 1, tagId: 1, value: 1, state: 'Confirmed',
      createdTs: 1, expiresTs: 2, completedTs: 3, result: { outcome: 'Confirmed', message: 'ok', readBack: 1 }
    })).toBe('confirmed')
    expect(classifyCommandStatus({
      id: 'x', gatewayId: 1, deviceId: 1, tagId: 1, value: 1, state: 'Queued',
      createdTs: 1, expiresTs: 2, completedTs: null, result: null
    })).toBe('accepted')
    expect(classifyCommandStatus(null)).toBeNull()
  })
})
