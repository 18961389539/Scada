import { describe, expect, it } from 'vitest'
import { evaluateCommissioningSteps, type CommissioningFacts } from './commissioningCheck'

function facts(overrides: Partial<CommissioningFacts> = {}): CommissioningFacts {
  return {
    saved: true,
    tagCount: 1,
    configurationPending: false,
    gatewayApplicable: true,
    gatewayApplied: true,
    diagnosticsAvailable: true,
    sampleAvailable: true,
    sampleGood: true,
    bindingApplicable: true,
    boundScreenCount: 1,
    ...overrides
  }
}

describe('evaluateCommissioningSteps', () => {
  it('全部通过时四步都完成', () => {
    expect(evaluateCommissioningSteps(facts()).map(step => step.state)).toEqual(['done', 'done', 'done', 'done'])
  })

  it('网关版本未应用时停在第二步', () => {
    const steps = evaluateCommissioningSteps(facts({ gatewayApplied: false }))
    expect(steps.map(step => step.state)).toEqual(['done', 'pending', 'done', 'done'])
    expect(steps.find(step => step.state !== 'done')?.id).toBe('gateway')
  })

  it('诊断接口不可用时样本步骤显示未核实', () => {
    expect(evaluateCommissioningSteps(facts({ diagnosticsAvailable: false }))[2].state).toBe('unknown')
  })

  it('有连接但没有样本时停在样本步骤', () => {
    expect(evaluateCommissioningSteps(facts({ sampleAvailable: false }))[2].state).toBe('pending')
  })

  it('有读数但画面未绑定时停在绑定步骤', () => {
    expect(evaluateCommissioningSteps(facts({ boundScreenCount: 0 }))[3].state).toBe('pending')
  })

  it('本地设备不要求网关版本确认', () => {
    expect(evaluateCommissioningSteps(facts({ gatewayApplicable: false, gatewayApplied: null }))[1].state).toBe('done')
  })
})