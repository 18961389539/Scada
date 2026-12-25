import { http } from './http'

export interface HaPeer { nodeId: string; role: string; term: number; selfUrl: string | null; ts: number }
export interface HaLease { holder: string; term: number; expiresTs: number; handoverTo: string | null }
export interface HaEvent { ts: number; kind: string; message: string; term: number; actor: string | null }
export interface HaHostQualification {
  qualified: boolean; state: string; reason: string; leaseHeld: boolean; leaseExpiresTs: number; term: number; witnessAvailable: boolean | null; witnessError: string | null
}
export interface HaControlPermissionFacet {
  allowed: boolean; reason: string; primary: boolean; runtimeSessionsTrusted: boolean; runtimeCaughtUp: boolean; historyCaughtUp: boolean; generation: number
}
export interface HaReplicationLagFacet {
  configSyncTs: number; historySyncTs: number; runtimeSyncTs: number; configAgeMs: number | null; historyAgeMs: number | null; runtimeAgeMs: number | null
  historyRowsBehind: number; runtimeRowsBehind: number; historyLagStreak: number; runtimeLagStreak: number; runtimeLagTables: string[]
  configApplied: number; historyRowsApplied: number; runtimeRowsApplied: number; peerSpoolApproxCount: number; peerSpoolBytes: number; lastError: string | null
}
export interface HaPendingFacet {
  unknownCommands: number; verifiedCommands: number; interruptedSequences: number; interruptedRecipes: number; interruptedBatches: number; unreleasedMomentary: number
}
export interface HaUnreplayedHistoryFacet {
  spoolApproxCount: number; spoolBytes: number; spoolSegments: number; spoolFrom: number | null; spoolTo: number | null; lossWindows: number; lossOldestFrom: number | null
}
export interface HaTakeoverRecord {
  id: string; ts: number; nodeId: string; term: number; reasonKind: string; reason: string; actor: string | null
  lastConfigSyncTs: number; lastHistorySyncTs: number; lastRuntimeSyncTs: number; historyRowsBehind: number; runtimeRowsBehind: number
  configSha: string | null; syncCursors: Record<string, number>; runtimeWatermarkAtTakeover: number
  recoveryFromTs: number | null; recoveryMs: number | null; lastPeerContactTs: number | null
  gapFromTs: number | null; gapToTs: number | null; firstWriteTs: number | null; firstWriteTable: string | null; firstWriteWatermark: number | null
}
export interface HaPreflightCheck { code: string; category: string; ok: boolean; blocking: boolean; message: string }
export interface HaPreflightReport { enabled: boolean; ready: boolean; production: boolean; checkedTs: number; checks: HaPreflightCheck[] }
export interface HaVerifyCommandResponse {
  commandId: string; result: string; note: string; verifiedTs: number; verifiedBy: string; pendingUnknownCommands: number; verifiedCommands: number
}
// 评审项 15：接管后完整性核对（7 个业务模块的差异报告与人工核实工作台）
export interface TakeoverIntegrityFact { key: string; label: string; baseline: string | null; current: string | null; status: string; detail: string | null }
export interface TakeoverIntegrityModule { module: string; status: string; summary: string; facts: TakeoverIntegrityFact[] }
export interface TakeoverIntegrityDiff {
  key: string; module: string; title: string; detail: string; baseline: string | null; current: string | null; severity: string; needsReview: boolean
}
export interface TakeoverIntegrityReview { itemKey: string; result: string; note: string; reviewer: string; ts: number }
export interface TakeoverIntegrityGap {
  from: number | null; to: number | null; lastHistorySyncTs: number | null; lastRuntimeSyncTs: number | null; open: boolean; sources: string[]
}
export interface TakeoverIntegrityReport {
  takeoverId: string; nodeId: string; takeoverTs: number; createdTs: number; startedTs: number | null; completedTs: number | null
  status: string; error: string | null; runCount: number
  baseline: unknown | null; gap: TakeoverIntegrityGap | null; modules: TakeoverIntegrityModule[]; diffs: TakeoverIntegrityDiff[]
  reviews: TakeoverIntegrityReview[]; summary: string | null
}
export interface HaStatus {
  enabled: boolean; nodeId: string; role: 'Primary' | 'Standby' | 'Standalone'; term: number; generation: number; selfUrl: string | null; peerUrl: string | null
  peer: HaPeer | null; peerSeenTs: number; witness: string | null; lease: HaLease | null; witnessError: string | null; autoFailover: boolean; promotedTs: number
  configSyncTs: number; historySyncTs: number; historyRowsBehind: number; configApplied: number; historyRowsApplied: number; replicationError: string | null
  runtimeSyncTs?: number; runtimeRowsApplied?: number; runtimeRowsBehind?: number; peerSpoolBytes?: number; peerSpoolApproxCount?: number; runtimeSessionsTrusted?: boolean
  switchovers: number; events: HaEvent[]
  qualification?: HaHostQualification | null; control?: HaControlPermissionFacet | null; replication?: HaReplicationLagFacet | null
  pending?: HaPendingFacet | null; historyBacklog?: HaUnreplayedHistoryFacet | null; takeovers?: HaTakeoverRecord[]
}
export interface BackupDrill { fileName: string; ok: boolean; problems: string[]; durationMs: number; devices: number; tags: number; historyFiles: number; ts: string }
export interface BackupTargetResult { target: string; kind: string; ok: boolean; error: string | null; pruned: string[] }
export interface BackupRun {
  trigger: string; startedAt: string; finishedAt: string; fileName: string | null; bytes: number; ok: boolean; error: string | null
  drill: BackupDrill | null; targets: BackupTargetResult[]; pruned: string[]
}
export interface BackupSummary { fileName: string; bytes: number; createdAt: string; encrypted?: boolean; path?: string }
export interface BackupSecurity { development: boolean; passwordConfigured: boolean; plaintextRisk: boolean; warning?: string | null }
export interface BackupVerification { valid: boolean; problems: string[]; manifest?: { createdAt?: string; devices?: number; tags?: number; historyFiles?: number } | null }
export interface DesktopClient {
  clientId: string; machineName: string; windowsUser: string; userId: number | null; userName: string | null
  targetKind: string | null; targetId: number | null; targetName: string | null
  appVersion: string; webView2Version: string; configScope: string | null; nodeId: string; remoteAddress: string | null
  firstSeenTs: number; lastSeenTs: number; online: boolean; blockedReason: string | null
  conflict: boolean; previousMachineName: string | null
}
export interface DesktopClientPolicy {
  minimumVersion: string | null; latestVersion: string | null; downloadUrl: string | null
  updateRequired: boolean; updateAvailable: boolean
}
export interface DesktopClientList {
  node: string; haRole: string; onlineThresholdSeconds: number; total: number
  /** 全量口径：列表最多返回最近上报的 500 条，计数不受截断影响。 */
  online: number; blocked: number; outdated: number
  /** true 表示 clients 只包含最近 500 条，total 是全场数量。 */
  truncated: boolean; policy: DesktopClientPolicy
  clients: DesktopClient[]
}

export interface CapacitySample {
  ts: number; historyDbBytes: number; systemDbBytes: number; walBytes: number; spoolBytes: number
  reportBytes: number; otherBytes: number; totalBytes: number; diskFreeBytes: number; diskTotalBytes: number; scanComplete: boolean
}
export interface CapacityForecast {
  checkedAt: string; dailyGrowthBytes: number | null; weeklyGrowthBytes: number | null; method: string; reliable: boolean
  sampleCount: number; sampleSpanDays: number; firstSampleAt: string | null; lastSampleAt: string | null
  diskFreeBytes: number; diskTotalBytes: number; reserveBytes: number; daysRemaining: number | null
  severity: string; warnDays: number; criticalDays: number; reason: string | null
}
export interface MaintenanceLoadInfo {
  activeHistoryQueries: number; maxConcurrentQueries: number; busBacklog: number; spoolBytes: number; spoolWarnBytes: number
  writerDegraded: boolean; writerSummary: string | null; maintenanceBusy: boolean; processMemoryBytes: number; processorCount: number
}
export interface MaintenancePrecheckItem { code: string; category: string; ok: boolean; blocking: boolean; severity: string; message: string }
export interface MaintenancePrecheckReport { checkedAt: string; ok: boolean; canRunHeavy: boolean; items: MaintenancePrecheckItem[] }
export interface MaintenanceBackupInfo { at: string | null; fileName: string | null; ok: boolean | null; ageSeconds: number | null; source: string | null; restoreDrillOk: boolean | null }
export interface IntegrityDatabaseResult { name: string; path: string; ok: boolean; bytes: number; durationMs: number; problems: string[] }
export interface DatabaseIntegrityReport { checkedAt: string; ok: boolean; durationMs: number; databases: IntegrityDatabaseResult[] }
export interface HistoryCleanupCapacityReport {
  measuredAt: string; totalBytes: number; rawBytes: number; aggregateBytes: number; archiveBytes: number
  journalBytes: number; spoolBytes: number; diskFreeBytes: number
  rawFiles: number; aggregateFiles: number; archiveFiles: number; scanComplete: boolean
}
export interface HistoryCleanupBackupInfo { fileName: string; fullPath: string; bytes: number; sha256: string; files: number; rows: number; createdAt: string }
export interface HistoryArchiveResult {
  archiveId: string; fileName: string; ok: boolean; created: boolean; originalBytes: number; archiveBytes: number
  compressionRatio: number; sha256: string; sampleCount: number; packageCount: number; problems: string[]
}
export interface HistoryRetentionCleanupResult {
  startedAt: string; finishedAt: string; rawCutoffMonth: string
  rawFilesDeleted: number; rawBytesDeleted: number; rawSamplesDeleted: number
  agg5MinRowsDeleted: number; aggHourRowsDeleted: number
  rawFilesDeferred: string[]; failedFiles: string[]; scanComplete: boolean
  freedBytes?: number; capacityBefore?: HistoryCleanupCapacityReport | null; capacityAfter?: HistoryCleanupCapacityReport | null
  cleanupBackup?: HistoryCleanupBackupInfo | null; archived?: HistoryArchiveResult[] | null; backupError?: string | null
}
export interface MaintenanceRetentionInfo {
  rawRetentionMonths: number; fiveMinuteRetentionDays: number; hourRetentionDays: number
  lastCleanup: HistoryRetentionCleanupResult | null; lastCleanupAt: string | null
}
export interface MaintenanceCapacityAlert { code: string; severity: string; message: string; daysRemaining: number | null }
export interface MaintenanceExceptionRecord {
  id: string; ts: string; operation: string; stage: string; errorType: string; message: string; context: string | null
  recoveryPath: string[]; acknowledged: boolean; acknowledgedAt: string | null; acknowledgedBy: string | null
}
export interface MaintenanceOperationRecord {
  id: string; kind: string; startedAt: string; finishedAt: string; ok: boolean; summary: string; error: string | null
  exceptionId: string | null; recoveryPath: string[]; precheckIssues: string[]; details: string | null
}
export interface MaintenanceCenterOverview {
  generatedAt: string; capacity: CapacitySample; forecast: CapacityForecast; load: MaintenanceLoadInfo
  precheck: MaintenancePrecheckReport; lastBackup: MaintenanceBackupInfo
  lastIntegrityCheck: DatabaseIntegrityReport | null; retention: MaintenanceRetentionInfo
  recentOperations: MaintenanceOperationRecord[]; openExceptions: MaintenanceExceptionRecord[]; alerts: MaintenanceCapacityAlert[]
}
export interface HistoryRetentionPreview {
  checkedAt: string; rawRetentionMonths: number; fiveMinuteRetentionDays: number; hourRetentionDays: number; rawCutoffMonth: string
  rawFiles: string[]; rawFilesToDelete: number; rawBytesToDelete: number; rawSamplesToDelete: number
  rawDeferredFiles: string[]; rawDeferredPendingWindows: number
  agg5MinRowsToDelete: number; aggHourRowsToDelete: number; aggregateFilesScanned: number
  scanComplete: boolean; totalRowsToDelete: number; totalFilesToDelete: number
  previewId?: string | null; expiresAt?: string | null; rawFilesToArchive?: string[] | null
  aggregateFilesToChange?: string[] | null; cleanupBackupFiles?: number; estimatedArchiveBytesAfter?: number
}
export interface HistoryArchiveEntry {
  archiveId: string; kind: string; granularity: string; fileName: string; sha256: string
  originalBytes: number; archiveBytes: number; sampleCount: number; fromTs: number; toTs: number
  distinctTags: number; createdAt: string; sourceShard: string; formatVersion: number
  verifiedAt?: string | null; restoredAt?: string | null; compressionRatio?: number
}
export interface HistoryArchiveCatalog {
  scannedAt: string; archiveRoot: string; entries: HistoryArchiveEntry[]
  totalArchiveBytes: number; totalOriginalBytes: number; totalSamples: number; scanComplete: boolean; count?: number; compressionRatio?: number
}
export interface HistoryArchiveVerification {
  archiveId: string; fileName: string; ok: boolean; archiveHashOk: boolean; payloadHashOk: boolean
  integrityOk: boolean; countOk: boolean; expectedSha256: string; actualSha256: string; sampleCount: number; problems: string[]; checkedAt: string
}
export interface HistoryArchiveRestoreResult {
  archiveId: string; ok: boolean; targetDirectory: string; restoredFile: string; restoredFiles: string[]
  restoredSamples: number; restoredBytes: number; sha256: string; problems: string[]
}
export interface HistoryBackendCapabilities {
  providerId: string; supportsRaw: boolean; supportsFiveMinuteAggregates: boolean; supportsHourAggregates: boolean
  supportsRetentionPreview: boolean; supportsArchive: boolean; supportsBackupPacking: boolean; supportsReplication: boolean
  supportsIdempotentBatchWrite: boolean; supportsCompression: boolean; supportsPartitioning: boolean; supportsConcurrentQueries: boolean
  experimental: boolean
}
export interface HistoryBackendCapabilityView { key: string; name: string; supported: boolean; experimental: boolean; detail: string }
export interface PostgresReplicationStatusView {
  isInRecovery: boolean; role: string; connectedStandbys: number; syncState: string | null
  replicationLagBytes: number | null; plan: string; notes: string[]
}
export interface PostgresBackupFileView { fileName: string; bytes: number; sha256: string; createdAt: string; totalRows: number; verified: boolean; problem: string | null }
export interface PostgresBackupStatusView {
  lastSuccessfulBackupAt: string | null; lastBackupFileName: string | null; lastBackupSha256: string | null
  lastBackupBytes: number | null; lastBackupTotalRows: number | null; lastBackupVerifiedAt: string | null; lastBackupVerifyOk: boolean | null
  lastRestoreDrillAt: string | null; lastRestoreDrillOk: boolean | null; lastRestoreDrillDatabase: string | null
  lastRestoreDrillDurationMs: number | null; lastRestoreDrillError: string | null; lastBackupAgeHours: number | null
  backupOverdue: boolean; backupExpired: boolean; backupFileCount: number; totalBackupBytes: number
  backups: PostgresBackupFileView[]; warnings: string[]
}
export interface HistoryBackendStatusView {
  generatedAt: string; providerId: string; displayName: string; experimental: boolean; supportLevel: string; notice: string
  capabilities: HistoryBackendCapabilities; capabilityItems: HistoryBackendCapabilityView[]; storageLayout: string
  partitionStrategy: string | null; partitionCount: number; partitions: string[]; archiveRoot: string; archiveCount: number
  archiveBytes: number; archiveOriginalBytes: number; archiveCompressionRatio: number | null; lastArchiveAt: string | null
  backup: PostgresBackupStatusView | null; replication: PostgresReplicationStatusView; warnings: string[]
}
export interface PostgresBackupResult { backupId: string; fileName: string; sha256: string; bytes: number; createdAt: string; totalRows: number }
export interface PostgresRestoreDrillResult { backupFileName: string; ok: boolean; temporaryDatabase: string; durationMs: number; problems: string[] }
export interface HistoryTierUsage { tier: string; name: string; bytes: number; files: number; location: string; retention: string; description: string }
export interface HistoryRetentionRule { id: string; tier: string; name: string; settingName: string; configuredValue: number; unit: string; enabled: boolean; cutoff: string | null; description: string }
export interface HistoryRetentionPolicySnapshot {
  evaluatedAt: string; rawRetentionMonths: number; fiveMinuteRetentionDays: number; hourRetentionDays: number
  archiveRetentionMonths: number; rawCutoffMonth: string; rules: HistoryRetentionRule[]
}
export interface HistoryTierReport {
  generatedAt: string; tiers: HistoryTierUsage[]; totalBytes: number; archiveBytes: number
  archiveOriginalBytes: number; archiveCompressionRatio: number; policy: HistoryRetentionPolicySnapshot
  thresholds: { code: string; name: string; settingName: string; settingValueGb: number; observedBytes: number; exceeded: boolean; message: string }[]
  warnings: string[]
}
export interface MaintenanceOperationOutcome {
  operationId: string; kind: string; ok: boolean; blocked: boolean; summary: string; error: string | null
  exceptionId: string | null; recoveryPath: string[]; precheck: MaintenancePrecheckReport; precheckIssues: string[]
  result: unknown; startedAt: string; finishedAt: string
}

export const opsApi = {
  role: async () => (await http.get<{ enabled: boolean; node: string | null; role: string; primaryUrl: string | null }>('/ha/role')).data,
  status: async () => (await http.get<HaStatus>('/ha/status')).data,
  preflight: async () => (await http.get<HaPreflightReport>('/ha/preflight')).data,
  verifyUnknownCommand: async (id: string, result: string, note: string) =>
    (await http.post<HaVerifyCommandResponse>(`/ha/takeover-review/commands/${encodeURIComponent(id)}/verify`, { result, note })).data,
  takeoverIntegrityList: async () => (await http.get<TakeoverIntegrityReport[]>('/ha/takeover-integrity')).data,
  takeoverIntegrity: async (id: string) => (await http.get<TakeoverIntegrityReport>(`/ha/takeover-integrity/${encodeURIComponent(id)}`)).data,
  rerunTakeoverIntegrity: async (id: string) => (await http.post<TakeoverIntegrityReport>(`/ha/takeover-integrity/${encodeURIComponent(id)}/run`, null)).data,
  reviewTakeoverIntegrity: async (id: string, payload: { itemKey: string; result: string; note: string }) =>
    (await http.post<TakeoverIntegrityReport>(`/ha/takeover-integrity/${encodeURIComponent(id)}/review`, payload)).data,
  switchover: async (reason: string) => (await http.post('/ha/switchover', { reason })).data,
  promote: async (reason: string, force: boolean) => (await http.post('/ha/promote', { reason, force })).data,
  trustSessions: async (reason: string) => (await http.post('/ha/trust-sessions', { reason })).data,
  backups: async () => (await http.get<BackupSummary[]>('/maintenance/backups')).data,
  backupSecurity: async () => (await http.get<BackupSecurity>('/maintenance/backups/security')).data,
  verify: async (fileName: string) => (await http.post<BackupVerification>(`/maintenance/backups/${encodeURIComponent(fileName)}/verify`, null, { timeout: 600000 })).data,
  downloadUrl: (fileName: string) => `/api/maintenance/backups/${encodeURIComponent(fileName)}`,
  diagnosticsUrl: () => '/api/maintenance/diagnostics',
  runs: async () => (await http.get<BackupRun[]>('/maintenance/backups/runs')).data,
  targets: async () => (await http.get<{ name: string; kind: string; keepLatest: number }[]>('/maintenance/backups/targets')).data,
  run: async () => (await http.post<BackupRun>('/maintenance/backups/run', null, { timeout: 600000 })).data,
  drill: async (fileName: string) => (await http.post<BackupDrill>(`/maintenance/backups/${encodeURIComponent(fileName)}/drill`, null, { timeout: 600000 })).data,
  rebuildAggregates: async (from: number, to: number) => (await http.post<{ fiveMinuteWindows: number; hourWindows: number }>('/maintenance/aggregates/rebuild', { from, to }, { timeout: 600000 })).data,
  maintenanceOverview: async () => (await http.get<MaintenanceCenterOverview>('/maintenance/center')).data,
  capacityHistory: async (days = 14) => (await http.get<CapacitySample[]>(`/maintenance/capacity/history?days=${days}`)).data,
  retentionPreview: async () => (await http.get<HistoryRetentionPreview>('/maintenance/retention/preview')).data,
  retentionCleanup: async (previewId?: string | null) => (await http.post<MaintenanceOperationOutcome>('/maintenance/retention/cleanup', { previewId: previewId ?? null }, { timeout: 600000 })).data,
  historyTiers: async () => (await http.get<HistoryTierReport>('/maintenance/history/layers')).data,
  historyArchives: async () => (await http.get<HistoryArchiveCatalog>('/maintenance/history/archives')).data,
  archiveMonth: async (year: number, month: number) => (await http.post<{ results: HistoryArchiveResult[]; problems: string[] }>('/maintenance/history/archives', { year, month }, { timeout: 600000 })).data,
  archiveEligible: async () => (await http.post<{ results: HistoryArchiveResult[]; problems: string[] }>('/maintenance/history/archives', {}, { timeout: 600000 })).data,
  verifyArchive: async (archiveId: string) => (await http.post<HistoryArchiveVerification>(`/maintenance/history/archives/${encodeURIComponent(archiveId)}/verify`, null, { timeout: 600000 })).data,
  restoreArchive: async (archiveId: string, payload: { targetDirectory?: string | null; overwrite?: boolean } = {}) => (await http.post<HistoryArchiveRestoreResult>(`/maintenance/history/archives/${encodeURIComponent(archiveId)}/restore`, payload, { timeout: 600000 })).data,
  pruneArchives: async () => (await http.post<{ removed: number; freedBytes: number; removedArchives: string[] }>('/maintenance/history/archives/prune', null)).data,
  historyBackendStatus: async () => (await http.get<HistoryBackendStatusView>('/maintenance/history/backend')).data,
  createPgHistoryBackup: async () => (await http.post<PostgresBackupResult>('/maintenance/history/backups', null, { timeout: 600000 })).data,
  verifyPgHistoryBackup: async (fileName: string) => (await http.post<{ ok: boolean; problems: string[] }>(`/maintenance/history/backups/${encodeURIComponent(fileName)}/verify`, null, { timeout: 600000 })).data,
  drillPgHistoryBackup: async (fileName: string) => (await http.post<PostgresRestoreDrillResult>(`/maintenance/history/backups/${encodeURIComponent(fileName)}/restore-drill`, null, { timeout: 600000 })).data,
  integrityCheck: async () => (await http.post<MaintenanceOperationOutcome>('/maintenance/integrity-check', null, { timeout: 600000 })).data,
  runMaintenance: async () => (await http.post<MaintenanceOperationOutcome>('/maintenance/center/run', null, { timeout: 600000 })).data,
  maintenanceExceptions: async (limit = 50) => (await http.get<MaintenanceExceptionRecord[]>(`/maintenance/exceptions?limit=${limit}`)).data,
  ackMaintenanceException: async (id: string, note?: string) => (await http.post<MaintenanceExceptionRecord>(`/maintenance/exceptions/${encodeURIComponent(id)}/ack`, { note })).data,
  desktopClients: async () => (await http.get<DesktopClientList>('/desktop/clients')).data
}
