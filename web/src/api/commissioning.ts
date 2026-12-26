import { http } from './http'
import type { components } from './contract'

type Schema = components['schemas']

export type CommissioningSessionSummary = Schema['CommissioningSessionSummary']
export type CommissioningSessionDetail = Schema['CommissioningSessionDetail']
export type CommissioningPointRecord = Schema['CommissioningPointRecord']
export type CommissioningTaskRecord = Schema['CommissioningTaskRecord']
export type CommissioningIssueRecord = Schema['CommissioningIssueRecord']
export type CommissioningReport = Schema['CommissioningReport']
export type CommissioningReportSummary = Schema['CommissioningReportSummary']
export type CommissioningAcceptanceView = Schema['CommissioningAcceptanceView']
export type CommissioningAcceptanceLink = Schema['CommissioningAcceptanceLink']
export type CommissioningParsedImport = Schema['CommissioningParsedImport']
export type CommissioningImportResult = Schema['CommissioningImportResult']
export type CommissioningImportBatch = Schema['CommissioningImportBatch']
export type CommissioningTemplatesView = Schema['CommissioningTemplatesView']
export type CommissioningTemplateColumn = Schema['CommissioningTemplateColumn']
export type CommissioningTemplateField = Schema['CommissioningTemplateField']
export type CommissioningTaskCounts = Schema['CommissioningTaskCounts']
export type CommissioningImportRequest = Schema['CommissioningImportRequest']
export type CommissioningSessionCreateRequest = Schema['CommissioningSessionCreateRequest']
export type CommissioningTaskConfirmRequest = Schema['CommissioningTaskConfirmRequest']
export type CommissioningPointMappingRequest = Schema['CommissioningPointMappingRequest']
export type CommissioningIssueVerifyRequest = Schema['CommissioningIssueVerifyRequest']
export type CommissioningAcceptanceLinkRequest = Schema['CommissioningAcceptanceLinkRequest']
export type CommissioningThresholds = Schema['CommissioningThresholds']
export type CommissioningCategoryView = Schema['CommissioningCategoryView']
export type CommissioningBottleneckView = Schema['CommissioningBottleneckView']
export type CommissioningFindingRecord = Schema['CommissioningFindingRecord']
export type CommissioningActionRecord = Schema['CommissioningActionRecord']
export type CommissioningStationRecord = Schema['CommissioningStationRecord']
export type CommissioningVerificationRecord = Schema['CommissioningVerificationRecord']
export type CommissioningImportRowError = Schema['CommissioningImportRowError']
export type CommissioningEdgeRecord = Schema['CommissioningEdgeRecord']
export type CommissioningManualRecord = Schema['CommissioningManualRecord']
export type CommissioningPointSummary = Schema['CommissioningPointSummary']
export type CommissioningIssueSummary = Schema['CommissioningIssueSummary']
export type CommissioningTaktStationView = Schema['CommissioningTaktStationView']

export type CommissioningTaskStatus = 'pending' | 'unverified' | 'passed' | 'warning' | 'failed' | 'blocked' | 'waived'
export type CommissioningPointVerification = 'unmapped' | 'verified' | 'manually-confirmed' | 'unverified'
export type CommissioningIssueStatus = 'open' | 'rectified' | 'verified' | 'reopened' | 'closed'
export type CommissioningReportResult = 'pass' | 'warning' | 'fail' | 'in-progress'
export type CommissioningCategoryKey = 'io' | 'cylinder' | 'servo' | 'robot' | 'vacuum' | 'sequence' | 'takt' | 'alarm'
export type CommissioningImportKind = 'plc' | 'io' | 'actions' | 'takt'
export type CommissioningExportFormat = 'xlsx' | 'pdf'
export type CommissioningSessionStatus = 'draft' | 'monitoring' | 'stopped'
export type CommissioningTaskConfirmResult = 'pass' | 'fail' | 'waive' | 'clear'
export type CommissioningAcceptancePhase = 'fat' | 'sat'

export const COMMISSIONING_CATEGORIES: CommissioningCategoryKey[] = [
  'io', 'cylinder', 'servo', 'robot', 'vacuum', 'sequence', 'takt', 'alarm'
]

export const COMMISSIONING_IMPORT_KINDS: CommissioningImportKind[] = ['io', 'plc', 'actions', 'takt']

function sessionPath(id: string): string {
  return `/commissioning/sessions/${encodeURIComponent(id)}`
}

function issuePath(sessionId: string, issueId: string): string {
  return `${sessionPath(sessionId)}/issues/${encodeURIComponent(issueId)}`
}

export const commissioningApi = {
  catalog: async (): Promise<CommissioningTemplatesView> =>
    (await http.get<CommissioningTemplatesView>('/commissioning/catalog')).data,

  sessions: async (): Promise<CommissioningSessionSummary[]> =>
    (await http.get<CommissioningSessionSummary[]>('/commissioning/sessions')).data,

  createSession: async (input: CommissioningSessionCreateRequest): Promise<CommissioningSessionSummary> =>
    (await http.post<CommissioningSessionSummary>('/commissioning/sessions', input)).data,

  session: async (id: string, signal?: AbortSignal): Promise<CommissioningSessionDetail> =>
    (await http.get<CommissioningSessionDetail>(sessionPath(id), { timeout: 60000, signal })).data,

  summary: async (id: string, signal?: AbortSignal): Promise<CommissioningSessionSummary> =>
    (await http.get<CommissioningSessionSummary>(`${sessionPath(id)}/summary`, { signal })).data,

  previewImport: async (id: string, input: CommissioningImportRequest, signal?: AbortSignal): Promise<CommissioningParsedImport> =>
    (await http.post<CommissioningParsedImport>(`${sessionPath(id)}/imports/preview`, input, { timeout: 120000, signal })).data,

  importFile: async (id: string, input: CommissioningImportRequest, signal?: AbortSignal): Promise<CommissioningImportResult> =>
    (await http.post<CommissioningImportResult>(`${sessionPath(id)}/imports`, input, { timeout: 180000, signal })).data,

  startMonitor: async (id: string, signal?: AbortSignal): Promise<CommissioningSessionSummary> =>
    (await http.post<CommissioningSessionSummary>(`${sessionPath(id)}/monitor/start`, undefined, { timeout: 60000, signal })).data,

  stopMonitor: async (id: string, signal?: AbortSignal): Promise<CommissioningSessionSummary> =>
    (await http.post<CommissioningSessionSummary>(`${sessionPath(id)}/monitor/stop`, undefined, { timeout: 60000, signal })).data,

  evaluate: async (id: string, signal?: AbortSignal): Promise<CommissioningSessionSummary> =>
    (await http.post<CommissioningSessionSummary>(`${sessionPath(id)}/evaluate`, undefined, { timeout: 60000, signal })).data,

  confirmTask: async (id: string, input: CommissioningTaskConfirmRequest): Promise<CommissioningSessionSummary> =>
    (await http.post<CommissioningSessionSummary>(`${sessionPath(id)}/tasks/confirm`, input)).data,

  remapPoint: async (id: string, input: CommissioningPointMappingRequest): Promise<CommissioningSessionSummary> =>
    (await http.put<CommissioningSessionSummary>(`${sessionPath(id)}/points/mapping`, input)).data,

  rectifyIssue: async (id: string, issueId: string, note: string): Promise<CommissioningIssueRecord> =>
    (await http.post<CommissioningIssueRecord>(`${issuePath(id, issueId)}/rectify`, { note })).data,

  verifyIssue: async (id: string, issueId: string, input: CommissioningIssueVerifyRequest, signal?: AbortSignal): Promise<CommissioningIssueRecord> =>
    (await http.post<CommissioningIssueRecord>(`${issuePath(id, issueId)}/verify`, input, { timeout: 60000, signal })).data,

  closeIssue: async (id: string, issueId: string, note: string): Promise<CommissioningIssueRecord> =>
    (await http.post<CommissioningIssueRecord>(`${issuePath(id, issueId)}/close`, { note })).data,

  generateReport: async (id: string, signal?: AbortSignal): Promise<CommissioningReport> =>
    (await http.post<CommissioningReport>(`${sessionPath(id)}/reports`, undefined, { timeout: 180000, signal })).data,

  reports: async (id: string, signal?: AbortSignal): Promise<CommissioningReportSummary[]> =>
    (await http.get<CommissioningReportSummary[]>(`${sessionPath(id)}/reports`, { signal })).data,

  allReports: async (sessionId?: string, signal?: AbortSignal): Promise<CommissioningReportSummary[]> =>
    (await http.get<CommissioningReportSummary[]>('/commissioning/reports', { params: { sessionId }, signal })).data,

  report: async (reportId: string, signal?: AbortSignal): Promise<CommissioningReport> =>
    (await http.get<CommissioningReport>(`/commissioning/reports/${encodeURIComponent(reportId)}`, { timeout: 60000, signal })).data,

  exportReport: async (reportId: string, format: CommissioningExportFormat, signal?: AbortSignal): Promise<Blob> =>
    (await http.get<Blob>(`/commissioning/reports/${encodeURIComponent(reportId)}/export`, {
      params: { format },
      responseType: 'blob',
      timeout: 180000,
      signal
    })).data,

  acceptance: async (id: string, signal?: AbortSignal): Promise<CommissioningAcceptanceView> =>
    (await http.get<CommissioningAcceptanceView>(`${sessionPath(id)}/acceptance`, { signal })).data,

  linkAcceptance: async (id: string, input: CommissioningAcceptanceLinkRequest, signal?: AbortSignal): Promise<CommissioningAcceptanceLink> =>
    (await http.post<CommissioningAcceptanceLink>(`${sessionPath(id)}/acceptance`, input, { timeout: 180000, signal })).data
}
