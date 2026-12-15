export type CommissioningState = 'done' | 'pending' | 'unknown'
export type CommissioningStepId = 'saved' | 'gateway' | 'sample' | 'binding'

export interface CommissioningFacts {
  saved: boolean
  tagCount: number
  configurationPending: boolean | null
  gatewayApplicable: boolean
  gatewayApplied: boolean | null
  diagnosticsAvailable: boolean
  sampleAvailable: boolean
  sampleGood: boolean
  bindingApplicable: boolean
  boundScreenCount: number | null
}

export interface CommissioningStep {
  id: CommissioningStepId
  state: CommissioningState
}

export function evaluateCommissioningSteps(facts: CommissioningFacts): CommissioningStep[] {
  let gateway: CommissioningState
  if (facts.configurationPending == null) gateway = 'unknown'
  else if (facts.configurationPending) gateway = 'pending'
  else if (!facts.gatewayApplicable) gateway = 'done'
  else if (facts.gatewayApplied == null) gateway = 'unknown'
  else gateway = facts.gatewayApplied ? 'done' : 'pending'

  let sample: CommissioningState
  if (!facts.diagnosticsAvailable) sample = 'unknown'
  else if (!facts.sampleAvailable) sample = 'pending'
  else sample = facts.sampleGood ? 'done' : 'pending'

  let binding: CommissioningState
  if (!facts.bindingApplicable) binding = 'done'
  else if (facts.boundScreenCount == null) binding = 'unknown'
  else binding = facts.boundScreenCount > 0 ? 'done' : 'pending'

  return [
    { id: 'saved', state: facts.saved && facts.tagCount > 0 ? 'done' : 'pending' },
    { id: 'gateway', state: gateway },
    { id: 'sample', state: sample },
    { id: 'binding', state: binding }
  ]
}