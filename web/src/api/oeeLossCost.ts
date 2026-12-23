import { http } from './http'

// 生产损失金额分析（/api/oee/loss-cost）：手写视图类型与 OpenAPI schema 不同名，避免绕过契约漂移门禁。
export type LossCostCategory = 'Fault' | 'Starved' | 'Blocked' | 'Changeover' | 'Waiting' | 'MicroStop' | 'SpeedLoss' | 'Quality' | 'Other'
export type ImprovementProjectType = 'retrofit' | 'process' | 'maintenance' | 'other'
export type ImprovementProjectStatus = 'planned' | 'running' | 'completed' | 'closed'

export interface LossCostRateRule {
  lineId?: number | null
  productId?: number | null
  unitContributionMargin?: number | null
  unitScrapCost?: number | null
  unitRejectCost?: number | null
  note?: string | null
}
export interface LossCostAttributionRule {
  reasonCode?: string | null
  reasonKeyword?: string | null
  category: LossCostCategory
  note?: string | null
}
export interface LossCostConfig {
  currency: string
  defaultUnitContributionMargin?: number | null
  defaultUnitScrapCost?: number | null
  defaultUnitRejectCost?: number | null
  rates: LossCostRateRule[]
  attributionRules: LossCostAttributionRule[]
  revision: number
  updatedTs: number
  updatedBy?: string | null
}
export interface LossCostSummary {
  currency: string
  durationMs: number
  minutes: number
  estimatedLostUnits: number
  estimatedLossAmount?: number | null
  uncostedUnits: number
  qualityLostUnits: number
  qualityLossAmount?: number | null
  downtimeLossAmount?: number | null
  speedLossAmount?: number | null
  lossTimePercentOfPlanned: number
  plannedMs: number
  oee?: number | null
}
export interface LossCostRow {
  rank: number
  category: LossCostCategory
  durationMs: number
  minutes: number
  estimatedLostUnits: number
  estimatedLossAmount?: number | null
  uncostedUnits: number
  percentOfAmount: number
  percentOfUnits: number
  count: number
  attribution: string
  isQuality: boolean
  sources: string[]
}
export interface LossCostReasonRow {
  rank: number
  category: LossCostCategory
  key: string
  reasonId?: number | null
  reasonCode?: string | null
  reasonName?: string | null
  durationMs: number
  minutes: number
  estimatedLostUnits: number
  estimatedLossAmount?: number | null
  uncostedUnits: number
  percentOfAmount: number
  percentOfUnits: number
  count: number
  attribution: string
}
export interface LossCostDeviceRow {
  rank: number
  deviceId?: number | null
  deviceName: string
  lineIds: number[]
  lineNames: string[]
  durationMs: number
  minutes: number
  estimatedLostUnits: number
  estimatedLossAmount?: number | null
  uncostedUnits: number
  topCategory?: LossCostCategory | null
  topCategoryMs: number
  percentOfDuration: number
  percentOfAmount: number
}
export interface LossCostLineRow {
  lineId: number
  lineName: string
  productId?: number | null
  unitContributionMargin?: number | null
  unitScrapCost?: number | null
  unitRejectCost?: number | null
  scrapCostFallbackToMargin: boolean
  rejectCostFallbackToMargin: boolean
  rateBasis: string
  durationMs: number
  estimatedLostUnits: number
  rejectUnits: number
  scrapUnits: number
  estimatedLossAmount?: number | null
  uncostedUnits: number
}
export interface LossCostGap {
  code: string
  lineId?: number | null
  lineName?: string | null
}
export interface LossCostComparisonRow {
  category: LossCostCategory
  baselineMs: number
  currentMs: number
  baselineUnits: number
  currentUnits: number
  baselineAmount?: number | null
  currentAmount?: number | null
  amountDelta?: number | null
  amountChangePercent?: number | null
  improved: boolean
}
export interface LossCostComparison {
  baseline: LossCostSummary
  current: LossCostSummary
  lossAmountDelta?: number | null
  lossAmountChangePercent?: number | null
  lostUnitsDelta?: number | null
  lostUnitsChangePercent?: number | null
  oeeDelta?: number | null
  improved: boolean
  rows: LossCostComparisonRow[]
}
export interface LossCostReport {
  from: number
  to: number
  asOf: number
  currency: string
  summary: LossCostSummary
  rows: LossCostRow[]
  reasons: LossCostReasonRow[]
  devices: LossCostDeviceRow[]
  lines: LossCostLineRow[]
  gaps: LossCostGap[]
  comparison?: LossCostComparison | null
  usedRollups: boolean
  detailFrom: number
}
export interface LossCostTopCause {
  day: string
  category: LossCostCategory
  reasonId?: number | null
  reasonCode?: string | null
  reasonName?: string | null
  durationMs: number
  minutes: number
  estimatedLostUnits: number
  estimatedLossAmount?: number | null
  percentOfAmount: number
  uncostedUnits: number
}
export interface LossCostInsights {
  asOf: number
  currency: string
  todayTopCause?: LossCostTopCause | null
  monthTopDevices: LossCostDeviceRow[]
  mostValuableProject?: ImprovementEvaluation | null
  todaySummary?: LossCostSummary | null
  monthSummary?: LossCostSummary | null
}
export interface ImprovementProject {
  id: number
  name: string
  type: ImprovementProjectType
  lineId: number
  lineName?: string | null
  deviceId?: number | null
  deviceName?: string | null
  description: string
  baselineFrom: number
  baselineTo: number
  afterFrom: number
  afterTo: number
  investmentAmount: number
  status: ImprovementProjectStatus
  completedTs?: number | null
  createdTs: number
  createdBy: string
  updatedTs: number
  updatedBy: string
}
export interface ImprovementProjectInput {
  name: string
  type: ImprovementProjectType
  lineId: number
  deviceId?: number | null
  deviceName?: string | null
  description?: string | null
  baselineFrom: number
  baselineTo: number
  afterFrom: number
  afterTo: number
  investmentAmount: number
  status: ImprovementProjectStatus
  completedTs?: number | null
}
export interface ImprovementEvaluation {
  projectId: number
  name: string
  type: ImprovementProjectType
  lineId: number
  lineName?: string | null
  deviceId?: number | null
  deviceName?: string | null
  description: string
  baselineFrom: number
  baselineTo: number
  afterFrom: number
  afterTo: number
  investmentAmount: number
  status: ImprovementProjectStatus
  completedTs?: number | null
  currency: string
  baseline: LossCostSummary
  after: LossCostSummary
  baselinePerDay?: number | null
  afterPerDay?: number | null
  dailySaving?: number | null
  annualizedSaving?: number | null
  netAnnualBenefit?: number | null
  paybackMonths?: number | null
  roi?: number | null
  baselineOee?: number | null
  afterOee?: number | null
  oeeDelta?: number | null
  verdict: string
  basis: string
  realized: boolean
  dataGaps: string[]
}
export interface RepairRecoveryBucket {
  bucketTs: number
  bucketEndTs: number
  goodUnits: number
  runMs: number
  unitsPerHour?: number | null
  recoveryPercent?: number | null
}
export interface RepairRecoveryRow {
  eventId: number
  lineId: number
  lineName: string
  deviceId?: number | null
  deviceName?: string | null
  reasonName?: string | null
  faultStartTs: number
  repairEndTs: number
  repairMinutes: number
  baselineUnitsPerHour?: number | null
  firstHourUnitsPerHour?: number | null
  postAvgUnitsPerHour?: number | null
  firstHourRecoveryPercent?: number | null
  avgRecoveryPercent?: number | null
  timeToRecoverMs?: number | null
  status: string
  basis: string
  sustained: boolean
  buckets: RepairRecoveryBucket[]
}
export interface LossCostRecommendation {
  code: string
  severity: string
  category?: LossCostCategory | null
  deviceId?: number | null
  reasonId?: number | null
  amount?: number | null
  title: string
  detail: string
}
export interface ImprovementReportInfo {
  month: string
  from: number
  to: number
  generatedTs: number
  currency: string
  lineIds: number[]
  estimatedLossAmount?: number | null
  estimatedLostUnits: number
  durationMs: number
}
export interface ImprovementReportRecord {
  month: string
  from: number
  to: number
  generatedTs: number
  currency: string
  lineIds: number[]
  summary: LossCostSummary
  rows: LossCostRow[]
  topReasons: LossCostReasonRow[]
  topDevices: LossCostDeviceRow[]
  projects: ImprovementEvaluation[]
  mostValuableProject?: ImprovementEvaluation | null
  repairRecoveries: RepairRecoveryRow[]
  recommendations: ImprovementRecommendation[]
  gaps: LossCostGap[]
  markdown: string
}

export const oeeLossCostApi = {
  config: async () => (await http.get<LossCostConfig>('/oee/loss-cost/config')).data,
  saveConfig: async (body: LossCostConfig) => (await http.put<LossCostConfig>('/oee/loss-cost/config', body)).data,
  analysis: async (params: Record<string, unknown>) => (await http.get<LossCostReport>('/oee/loss-cost/analysis', { params })).data,
  insights: async (params: { areaId?: number; lineId?: number } = {}) =>
    (await http.get<LossCostInsights>('/oee/loss-cost/insights', { params })).data,
  projects: async () => (await http.get<ImprovementEvaluation[]>('/oee/loss-cost/projects')).data,
  createProject: async (body: ImprovementProjectInput) => (await http.post<ImprovementProject>('/oee/loss-cost/projects', body)).data,
  updateProject: async (id: number, body: ImprovementProjectInput) =>
    (await http.put<ImprovementProject>(`/oee/loss-cost/projects/${id}`, body)).data,
  removeProject: async (id: number) => http.delete(`/oee/loss-cost/projects/${id}`),
  evaluateProject: async (id: number) => (await http.get<ImprovementEvaluation>(`/oee/loss-cost/projects/${id}/evaluation`)).data,
  repairRecovery: async (params: { days?: number; lineId?: number; threshold?: number }) =>
    (await http.get<RepairRecoveryRow[]>('/oee/loss-cost/repair-recovery', { params })).data,
  reports: async () => (await http.get<ImprovementReportInfo[]>('/oee/loss-cost/reports')).data,
  report: async (month: string) => (await http.get<ImprovementReportRecord>(`/oee/loss-cost/reports/${month}`)).data,
  generateReport: async (month?: string) =>
    (await http.post<ImprovementReportRecord>('/oee/loss-cost/reports/generate', null, { params: month ? { month } : {} })).data
}