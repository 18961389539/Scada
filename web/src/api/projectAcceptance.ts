import { http } from './http'
import type { components } from './contract'

type Schema = components['schemas']

export type ProjectAcceptancePhase = 'fat' | 'sat' | 'precheck'
export type ProjectAcceptanceExportFormat = 'xlsx' | 'pdf'
export type ProjectAcceptanceDeliveryDocument =
  | 'all'
  | 'fat'
  | 'sat'
  | 'points'
  | 'alarms'
  | 'communication'
  | 'performance'
  | 'issues'

export interface ProjectAcceptanceBinding {
  softwareVersion: string
  configVersion: string
  configContentHash: string
  configHash: string
  snapshotHash: string
  dataHash: string
  resultHash: string
}

export interface ProjectAcceptanceDeviceAction {
  planKey: string
  kind: string
  name: string
  targetType: string
  targetId?: string | null
  targetName?: string | null
  status: string
  detail: string
  recordId?: string | null
  authorizationId?: string | null
  authorizedBy?: string | null
  siteConfirmedBy?: string | null
  checkedTs?: number | null
  checkedBy?: string | null
  productVersion?: string | null
  configVersion?: string | null
}

export interface ProjectAcceptanceSiteConditions {
  fieldPersonnelPresent: boolean
  equipmentInSafeState: boolean
  siteConditionsChecked: boolean
  confirmedBy: string
  note?: string | null
}

export interface ProjectAcceptanceDeviceActionAuthorization {
  id: string
  kind: string
  targetType: string
  targetId: string
  targetName: string
  requestedBy: string
  authorizedBy: string
  reason: string
  createdTs: number
  expiresTs: number
  status: string
  consumedTs?: number | null
  consumedBy?: string | null
  consumedByRecordId?: string | null
}

export interface ProjectAcceptanceAuthorizationRequest {
  kind: string
  tagId: number
  authorizedBy: string
  reason: string
  validMinutes?: number
}

export type ProjectAcceptanceSummary = Schema['ProjectAcceptanceSummary'] & {
  notExecuted: number
  notApplicable: number
  deviceActions: number
  deviceActionsPassed: number
  deviceActionsFailed: number
  deviceActionsNotExecuted: number
  deviceActionsNotApplicable: number
}

export type ProjectAcceptanceCategoryResult = Schema['ProjectAcceptanceCategoryResult'] & {
  notExecuted: number
  notApplicable: number
}

export type ProjectAcceptanceCheckResult = Schema['ProjectAcceptanceCheckResult'] & {
  execution?: string
}

export type ProjectAcceptanceFinding = Schema['ProjectAcceptanceFinding']
export type ProjectAcceptanceFindingDelta = Schema['ProjectAcceptanceFindingDelta']
export type ProjectAcceptanceComparison = Schema['ProjectAcceptanceComparison']
export type ProjectAcceptanceComparisonSummary = Schema['ProjectAcceptanceComparisonSummary']
export type ProjectAcceptanceCheckComparison = Schema['ProjectAcceptanceCheckComparison']

export type ProjectAcceptanceReport = Omit<Schema['ProjectAcceptanceReport'], 'summary' | 'categories'> & {
  phase: ProjectAcceptancePhase
  configContentHash: string
  binding: ProjectAcceptanceBinding
  deviceActions: ProjectAcceptanceDeviceAction[]
  summary: ProjectAcceptanceSummary
  categories: ProjectAcceptanceCategoryResult[]
}

export type ProjectAcceptanceReportSummary = Schema['ProjectAcceptanceReportSummary'] & {
  phase?: ProjectAcceptancePhase
  notExecuted?: number
  notApplicable?: number
  deviceActionsPending?: number
}

export type ProjectAcceptanceWriteTestReport = Schema['ProjectAcceptanceWriteTestReport'] & {
  configVersion?: string
  configContentHash?: string
  authorizationId?: string | null
  authorizedBy?: string | null
  siteConditionsConfirmed?: boolean
  siteConfirmedBy?: string | null
  siteConditionNote?: string | null
}

export interface ProjectAcceptanceWriteTestRequest {
  tagId: number
  value: number
  confirm: boolean
  authorizationId: string
  siteConditions: ProjectAcceptanceSiteConditions
}

function reportPath(id: string): string {
  return `/project-acceptance/reports/${encodeURIComponent(id)}`
}

export const projectAcceptanceApi = {
  run: async (phase: ProjectAcceptancePhase = 'fat'): Promise<ProjectAcceptanceReport> =>
    (await http.post<ProjectAcceptanceReport>('/project-acceptance/runs', undefined, {
      params: { phase },
      timeout: 180000
    })).data,

  recheck: async (id: string, ruleKeys?: string[]): Promise<ProjectAcceptanceReport> =>
    (await http.post<ProjectAcceptanceReport>(`${reportPath(id)}/recheck`, { ruleKeys: ruleKeys ?? null }, { timeout: 180000 })).data,

  reports: async (limit = 50): Promise<ProjectAcceptanceReportSummary[]> =>
    (await http.get<ProjectAcceptanceReportSummary[]>('/project-acceptance/reports', { params: { limit } })).data,

  report: async (id: string): Promise<ProjectAcceptanceReport> =>
    (await http.get<ProjectAcceptanceReport>(reportPath(id))).data,

  compare: async (from?: string, to?: string): Promise<ProjectAcceptanceComparison> =>
    (await http.get<ProjectAcceptanceComparison>('/project-acceptance/compare', { params: { from, to } })).data,

  exportReport: async (id: string, format: ProjectAcceptanceExportFormat): Promise<Blob> =>
    (await http.get<Blob>(`${reportPath(id)}/export`, { params: { format }, responseType: 'blob', timeout: 180000 })).data,

  exportDelivery: async (
    id: string,
    format: ProjectAcceptanceExportFormat,
    doc: ProjectAcceptanceDeliveryDocument
  ): Promise<Blob> =>
    (await http.get<Blob>(`${reportPath(id)}/delivery`, {
      params: { format, doc },
      responseType: 'blob',
      timeout: 180000
    })).data,

  writeTests: async (limit = 30): Promise<ProjectAcceptanceWriteTestReport[]> =>
    (await http.get<ProjectAcceptanceWriteTestReport[]>('/project-acceptance/write-tests', { params: { limit } })).data,

  runWriteTest: async (input: ProjectAcceptanceWriteTestRequest): Promise<ProjectAcceptanceWriteTestReport> =>
    (await http.post<ProjectAcceptanceWriteTestReport>('/project-acceptance/write-tests', input, { timeout: 120000 })).data,

  authorizations: async (limit = 50): Promise<ProjectAcceptanceDeviceActionAuthorization[]> =>
    (await http.get<ProjectAcceptanceDeviceActionAuthorization[]>('/project-acceptance/device-action-authorizations', {
      params: { limit }
    })).data,

  issueAuthorization: async (
    input: ProjectAcceptanceAuthorizationRequest
  ): Promise<ProjectAcceptanceDeviceActionAuthorization> =>
    (await http.post<ProjectAcceptanceDeviceActionAuthorization>(
      '/project-acceptance/device-action-authorizations',
      input,
      { timeout: 60000 }
    )).data
}