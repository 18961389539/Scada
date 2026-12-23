import { http } from './http'

/** 产线节拍瓶颈分析（只读报告；工站拓扑/样本导入只写服务端内存/JSON，不触碰 PLC）。 */

export interface StationDefinition {
  id: string
  name: string
  sequence: number
  standardCycleMs: number
  deviceId?: number | null
  areaId?: number | null
  targetCycleMs?: number | null
  enabled: boolean
  revision: number
  updatedTs?: number | null
}

export interface StationCycleSample {
  stationId: string
  ts: number
  cycleMs: number
  machineMs?: number | null
  starvedMs?: number | null
  blockedMs?: number | null
  manualWaitMs?: number | null
  repeatActionCount?: number | null
  repeatActionMs?: number | null
  source?: string | null
  simulated: boolean
  qualityInvalid: boolean
}

export interface StationCycleStats {
  stationId: string
  name: string
  sequence: number
  sampleCount: number
  standardCycleMs: number
  targetCycleMs?: number | null
  meanCycleMs: number
  p50CycleMs: number
  p95CycleMs: number
  p99CycleMs: number
  minCycleMs: number
  maxCycleMs: number
  stdDevMs: number
  meanOccupiedCycleMs: number
  meanMachineMs?: number | null
  meanStarvedMs?: number | null
  meanBlockedMs?: number | null
  meanManualWaitMs?: number | null
  meanRepeatActionMs?: number | null
  meanUnattributedMs?: number | null
  repeatActionRate?: number | null
  passiveWaitRatio?: number | null
  manualWaitRatio?: number | null
  utilization: number
  p95ExcessRatio: number
  occupiedTrendMsPer100?: number | null
  judgement: string
  basis: string
  dataGaps: string[]
  evidences: string[]
}

export interface WaitAttribution {
  stationId: string
  stationName: string
  sequence: number
  meanWaitMs: number
  shareOfTotalWait: number
  shareOfStationCycle: number
  likelyConstraintStationId: string
  likelyConstraintStationName: string
  basis: string
  evidence: string
}

export interface BottleneckAssessment {
  constraintStationId?: string | null
  constraintStationName?: string | null
  constraintOccupiedMs?: number | null
  rawMaxCycleStationId?: string | null
  p95MaxStationId?: string | null
  candidateStationIds: string[]
  basis: string
  confidence: string
  explanation: string
  nextBottleneckAfterImprovementId?: string | null
  nextBottleneckAfterImprovementName?: string | null
  upstreamStarvation: WaitAttribution[]
  downstreamBlocking: WaitAttribution[]
}

export interface CapacityScenario {
  id: string
  name: string
  description: string
  assumptions: string[]
  evidenceStationIds: string[]
  baselineUnitsPerHour: number
  simulatedUnitsPerHour: number
  gainUnitsPerHour: number
  gainPercent: number
  theoreticalUpperBoundPercent: number
  newBottleneckStationId?: string | null
  newBottleneckStationName?: string | null
  bottleneckShifted: boolean
  estimateKind: string
  confidence: string
}

export interface CapacitySimulation {
  observedLineCycleMs?: number | null
  effectiveLineCycleMs?: number | null
  baselineUnitsPerHour?: number | null
  theoreticalMaxUnitsPerHour?: number | null
  theoreticalUpperBoundPercent?: number | null
  scenarios: CapacityScenario[]
  estimateKind: string
  estimateVsActualNote: string
  realizationRisks: string[]
  validationPlan: string[]
}

export interface ImprovementRecommendation {
  rank: number
  priority: string
  category: string
  stationId: string
  stationName: string
  finding: string
  evidences: string[]
  action: string
  estimatedGainPercent?: number | null
  estimateKind: string
  validationMethod: string
  findingBasis: string
}

export interface LineTaktReport {
  from: number
  to: number
  generatedTs: number
  readOnly: boolean
  stations: StationDefinition[]
  stats: StationCycleStats[]
  bottleneck: BottleneckAssessment
  capacity: CapacitySimulation
  recommendations: ImprovementRecommendation[]
  dataGaps: string[]
  precisionNote: string
  totalSamples: number
  rejectedSamples: number
}

export interface LineTaktExample {
  definitions: StationDefinition[]
  samples: StationCycleSample[]
  source: string
  note: string
  readOnly: boolean
}

export interface LineTaktObserveResult {
  received: number
  imported: number
  replaced: number
  duplicates: number
  ignored: number
  persisted: number
  evicted: number
  totalSampleCount: number
  readOnly: boolean
}

export const lineTaktApi = {
  report: async (params?: { from?: number; to?: number }, signal?: AbortSignal) =>
    (await http.get<LineTaktReport>('/line-takt', { params, signal })).data,
  definitions: async (signal?: AbortSignal) =>
    (await http.get<StationDefinition[]>('/line-takt/definitions', { signal })).data,
  saveDefinitions: async (definitions: StationDefinition[]) =>
    (await http.put<StationDefinition[]>('/line-takt/definitions', definitions)).data,
  example: async (signal?: AbortSignal) =>
    (await http.get<LineTaktExample>('/line-takt/example', { signal })).data,
  importSamples: async (samples: StationCycleSample[]) =>
    (await http.post<LineTaktObserveResult>('/line-takt/samples', { samples })).data
}