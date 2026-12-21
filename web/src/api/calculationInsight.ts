import { http } from './http'
import type { CalculationInput } from './calculations'
import type { CalcJobInput } from './calcJobs'

export type CalculationQuality = 'Good' | 'Bad' | 'Uncertain' | 'CommFailure' | 'Stale'

export interface CalculationInputTrace {
  tagId: number; name: string; value: number | null; ts: number | null; unit: string | null
  quality: CalculationQuality | null; simulated: boolean; ageMs: number | null; maxAgeMs: number | null
  fresh: boolean; abnormal: boolean; issue: string | null; treatment?: string | null; sourceTs?: number | null
}
export interface CalculationNodeTrace {
  tagId: number; name: string; formula: string; formulaVersion: number; evaluatedAtTs: number
  value: number | null; quality: CalculationQuality; simulated: boolean; error: string | null
  inputs: CalculationInputTrace[]
}
export interface CalculationExplanation {
  kind: string; tagId: number; name: string; output: string; unit: string | null
  formulaVersion: number; formula: string; evaluatedAtTs: number; value: number | null
  quality: CalculationQuality; simulated: boolean; error: string | null; inputs: CalculationInputTrace[]
  jobId?: number | null; periodKey?: string | null; timeZoneId?: string | null; calendarVersion?: number | null
  treatment?: string | null; source?: string | null; sourceTs?: number | null; configVersion?: number | null
  chain?: CalculationNodeTrace[] | null
}
export interface CalculationExplanationDetail {
  explanation: CalculationExplanation; versions: CalculationExplanation[]; currentFormulaVersion: number | null
}

export interface CalculationAbnormalWindow { tagId: number; name: string; from: number; to: number; kind: string; reason: string; samples: number }
export interface CalculationDownstreamEffect { tagId: number; name: string; output: string; abnormalSamples: number; changedSamples: number; maxDelta: number | null; example: string | null }
export interface CalculationAbnormalImpact { tagId: number; name: string; windows: CalculationAbnormalWindow[]; downstream: CalculationDownstreamEffect[] }
export interface CalculationOutputDiff {
  output: string; tagId: number; oldValue: number | null; newValue: number | null; delta: number | null
  maxAbsDelta: number | null; meanAbsDelta: number | null; sampleCount: number; changedSamples: number
  oldGoodSamples: number; newGoodSamples: number; abnormalInputSamples: number
  changedDuringAbnormal: number; maxDeltaDuringAbnormal: number | null
}
export interface CalculationCompareResult {
  kind: string; targetId: number | null; name: string; oldFormula: string; oldFormulaVersion: number | null
  newFormula: string; newFormulaVersion: number; from: number; to: number; timeZoneId: string; calendarVersion: number
  outputs: CalculationOutputDiff[]; abnormalImpacts: CalculationAbnormalImpact[]; truncated: boolean; summary: string
}

export interface ShiftSettlement {
  id: number; jobId: number; shiftKey: string; shiftStarts: string; fromTs: number; toTs: number
  timeZoneId: string; calendarVersion: number; formulaVersion: number; formulaHash: string; formula: string
  configJson: string; valuesJson: string; sampleCount: number; abnormalSamples: number; includesSimulation: boolean
  holdSec: number; zeroSec: number; skipSec: number; inputDigest: string; settledAtTs: number; settledBy: string; note: string | null
}
export interface ShiftOutputDifference { output: string; oldValue: number | null; newValue: number | null; delta: number | null; relativePercent: number | null }
export interface ShiftSettlementRecomputeResult {
  settlementId: number; jobId: number; shiftKey: string; fromTs: number; toTs: number; timeZoneId: string
  calendarVersion: number; formulaVersion: number; values: Record<string, number>; timeZoneMatches: boolean
  calendarVersionMatches: boolean; windowMatches: boolean; valuesMatch: boolean; inputDigestMatches: boolean
  consistent: boolean; differences: ShiftOutputDifference[]; sampleCount: number; abnormalSamples: number; summary: string
}
export interface ShiftSettlementCompareResult {
  settlementId: number; jobId: number; shiftKey: string; fromTs: number; toTs: number; timeZoneId: string
  calendarVersion: number; oldFormula: string; oldFormulaVersion: number; newFormula: string; newFormulaVersion: number
  oldValues: Record<string, number>; newValues: Record<string, number>; differences: ShiftOutputDifference[]
  abnormalImpacts: CalculationAbnormalImpact[]; differenceSources: string[]; summary: string
}

export const calculationInsightApi = {
  listExplanations: async (signal?: AbortSignal) => (await http.get<CalculationExplanation[]>('/calculations/explanations', { signal })).data,
  explanation: async (tagId: number, signal?: AbortSignal) => (await http.get<CalculationExplanationDetail>(`/calculations/explanations/${tagId}`, { signal })).data,
  compareCalculated: async (id: number | null, input: CalculationInput, from: number, to: number, signal?: AbortSignal) =>
    (await http.post<CalculationCompareResult>('/calculated-tags/compare', input, { params: { ...(id ? { id } : {}), from, to }, signal })).data,
  compareJob: async (id: number | null, input: CalcJobInput, from: number, to: number, signal?: AbortSignal) =>
    (await http.post<CalculationCompareResult>('/calc-jobs/compare', input, { params: { ...(id ? { id } : {}), from, to }, signal })).data,
  settle: async (jobId: number, atTs?: number, note?: string) =>
    (await http.post<ShiftSettlement>(`/calc-jobs/${jobId}/settlements`, null, { params: { ...(atTs ? { atTs } : {}), ...(note ? { note } : {}) } })).data,
  settlements: async (jobId: number, signal?: AbortSignal) => (await http.get<ShiftSettlement[]>(`/calc-jobs/${jobId}/settlements`, { signal })).data,
  recomputeSettlement: async (settlementId: number) => (await http.post<ShiftSettlementRecomputeResult>(`/calc-jobs/settlements/${settlementId}/recompute`)).data,
  compareSettlement: async (settlementId: number) => (await http.post<ShiftSettlementCompareResult>(`/calc-jobs/settlements/${settlementId}/compare`)).data
}
