import { http } from './http'

export type LicenseStatus = 'Trial' | 'Active' | 'ExpiringSoon' | 'Expired' | 'Invalid' | 'Tampered'
export type LicenseCapability = 'Monitoring' | 'Alarms' | 'Export' | 'Maintenance' | 'WriteControl'
export type LicenseDisposition = 'Allowed' | 'Warned' | 'Denied'
export type LicenseChangeKind = 'New' | 'Renewal' | 'MachineReplacement' | 'Shortened' | 'Reissue'
export type LicenseRenewalPurpose = 'Renewal' | 'MachineReplacement' | 'RecoveryDrill'

export interface LicenseImpactItem {
  capability: LicenseCapability
  current: LicenseDisposition
  afterExpiry: LicenseDisposition
  backgroundContinues: boolean
}

export interface LicenseReminderStage {
  daysBefore: number
  dueAt: string
  reached: boolean
}

export interface LicenseSnapshot {
  status: LicenseStatus
  machineId: string
  message: string
  licenseId: string | null
  customer: string | null
  expiresAt: string | null
  daysRemaining: number
  maxDevices: number
  maxTags: number
  features: string[]
  trialEndsAt: string | null
  trialDays: number
  blocked: boolean
  impact?: LicenseImpactItem[]
  reminders?: LicenseReminderStage[]
  nextReminderAt?: string | null
  renewalContact?: string
}

export interface LicensePreview {
  licenseId: string
  customer: string
  expiresAt: string
  daysRemaining: number
  maxDevices: number
  maxTags: number
  features: string[]
  devices: number
  tags: number
  changeKind?: LicenseChangeKind
  previousLicenseId?: string | null
  previousExpiresAt?: string | null
}

export interface LicenseRenewalRequest {
  requestId: string
  purpose: LicenseRenewalPurpose
  siteName: string
  machineId: string
  previousMachineId: string
  licenseId: string | null
  customer: string | null
  currentExpiresAt: string | null
  note: string | null
  requestedAt: string
  checksum: string
  text: string
}

export interface LicenseRecoveryReport {
  verifiedAt: string
  trigger: string
  status: string
  licenseId: string | null
  customer: string | null
  expiresAt: string | null
  realtimeSessionsActive: number
  realtimeSessionsAborted: number
  pendingControlRequests: number
  expiredControlRequests: number
  pendingRecipeDownloads: number
  activeMomentaryLeases: number
  summary: string
}

export interface LicenseHistoryEntry {
  ts: number
  event: string
  status: string
  licenseId: string | null
  customer: string | null
  detail: string | null
}

export interface LicenseMachineReplacementRecord {
  id: string
  previousMachineId: string
  newMachineId: string
  licenseId: string
  newSiteReceipt: string
  recordedTs: number
  status: 'pending-writeoff' | 'closed' | string
  oldSiteDeactivationProof?: string | null
  closedTs?: number | null
  closedBy?: string | null
  note?: string | null
}

export const licenseApi = {
  get: async (): Promise<LicenseSnapshot> => (await http.get<LicenseSnapshot>('/license')).data,
  preview: async (code: string): Promise<LicensePreview> => (await http.post<LicensePreview>('/license/preview', { code })).data,
  activate: async (code: string): Promise<LicenseSnapshot> =>
    (await http.post<LicenseSnapshot>('/license/activate', { code })).data,
  renewalRequest: async (payload: { purpose: LicenseRenewalPurpose; previousMachineId?: string; note?: string }): Promise<LicenseRenewalRequest> =>
    (await http.post<LicenseRenewalRequest>('/license/renewal-request', payload)).data,
  history: async (): Promise<LicenseHistoryEntry[]> => (await http.get<LicenseHistoryEntry[]>('/license/history')).data,
  recovery: async (): Promise<LicenseRecoveryReport | null> => (await http.get<LicenseRecoveryReport | null>('/license/recovery')).data,
  verifyRecovery: async (): Promise<LicenseRecoveryReport> => (await http.post<LicenseRecoveryReport>('/license/recovery/verify')).data,
  machineReplacements: async (): Promise<LicenseMachineReplacementRecord[]> =>
    (await http.get<LicenseMachineReplacementRecord[]>('/license/machine-replacements')).data,
  recordMachineWriteOff: async (id: string, proof: string, note?: string): Promise<LicenseMachineReplacementRecord> =>
    (await http.post<LicenseMachineReplacementRecord>(`/license/machine-replacements/${id}/writeoff`, { proof, note })).data
}