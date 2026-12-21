import { http } from './http'
import type { components } from './contract'

type Schema = components['schemas']

export type ProjectAcceptanceReport = Schema['ProjectAcceptanceReport']
export type ProjectAcceptanceReportSummary = Schema['ProjectAcceptanceReportSummary']
export type ProjectAcceptanceSummary = Schema['ProjectAcceptanceSummary']
export type ProjectAcceptanceCategoryResult = Schema['ProjectAcceptanceCategoryResult']
export type ProjectAcceptanceCheckResult = Schema['ProjectAcceptanceCheckResult']
export type ProjectAcceptanceFinding = Schema['ProjectAcceptanceFinding']
export type ProjectAcceptanceFindingDelta = Schema['ProjectAcceptanceFindingDelta']
export type ProjectAcceptanceComparison = Schema['ProjectAcceptanceComparison']
export type ProjectAcceptanceComparisonSummary = Schema['ProjectAcceptanceComparisonSummary']
export type ProjectAcceptanceCheckComparison = Schema['ProjectAcceptanceCheckComparison']
export type ProjectAcceptanceWriteTestReport = Schema['ProjectAcceptanceWriteTestReport']
export type ProjectAcceptanceWriteTestRequest = Schema['ProjectAcceptanceWriteTestRequest']
export type ProjectAcceptanceExportFormat = 'xlsx' | 'pdf'

function reportPath(id: string): string {
  return `/project-acceptance/reports/${encodeURIComponent(id)}`
}

export const projectAcceptanceApi = {
  run: async (): Promise<ProjectAcceptanceReport> =>
    (await http.post<ProjectAcceptanceReport>('/project-acceptance/runs', undefined, { timeout: 180000 })).data,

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

  writeTests: async (limit = 30): Promise<ProjectAcceptanceWriteTestReport[]> =>
    (await http.get<ProjectAcceptanceWriteTestReport[]>('/project-acceptance/write-tests', { params: { limit } })).data,

  runWriteTest: async (input: ProjectAcceptanceWriteTestRequest): Promise<ProjectAcceptanceWriteTestReport> =>
    (await http.post<ProjectAcceptanceWriteTestReport>('/project-acceptance/write-tests', input, { timeout: 120000 })).data
}