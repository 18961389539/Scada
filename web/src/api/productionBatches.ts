import { http, readPage } from './http'
import type { RecipeDownload, RecipeParamCheck } from './recipes'

export interface ProductionBatch {
  id: number
  batchNumber: string
  areaId: number
  unitId: number
  unitName: string
  unitRevision: number
  productName: string
  recipeId: number
  recipeName: string
  recipeVersion: number
  recipeTemplateId: number
  recipeTemplateRevision: number
  sequenceId: number | null
  sequenceName: string | null
  sequenceRevision: number | null
  keyPointMappingVersion: string
  recipeEffective: boolean
  recipeEffectiveTs: number | null
  sequenceStartedTs: number | null
  recipeDownloadId: number | null
  controlSequenceRunId: number | null
  sequenceRequestId: string | null
  status: string
  statusLabel: string
  startedTs: number
  endedTs: number | null
  startedBy: string
  message: string | null
  goodCount: number
  scrapCount: number
  reworkCount: number
  pendingInspectionCount: number
  quantityTotal: number
  quantityReconciled: boolean
  quantityReconciledBy: string | null
  quantityReconciledTs: number | null
  quantityNote: string | null
  reviewKind: string
  reviewKindLabel: string
  reviewResolved: boolean
  reviewResult: string | null
  reviewNote: string | null
  reviewedBy: string | null
  reviewedTs: number | null
}

export interface ProductionBatchAudit {
  ts: number
  userName: string
  action: string
  result: string
  details: string | null
  targetType: string
}

export interface ProductionBatchSequenceRun {
  id: number
  sequenceId: number
  sequenceName: string
  areaId: number
  status: string
  startedTs: number
  endedTs: number | null
  startedBy: string
  approvedBy: string | null
  message: string | null
  steps: { index: number; name: string; status: string; message: string | null; tagId: number | null; value: number }[]
}

export interface ProductionBatchSnapshotUnit {
  id: number
  areaId: number
  name: string
  description: string | null
  equipmentModules: string[]
  revision: number
  updatedTs: number
  updatedBy: string
}

export interface ProductionBatchSnapshotRecipe {
  recipeId: number
  recipeName: string
  templateId: number
  templateName: string
  templateRevision: number
  version: number
  versionId: number
  note: string | null
  source: string | null
  stagingApplyTagId: number | null
  publishedBy: string | null
  publishedTs: number | null
  parameters: { key: string; name: string; tagId: number; unit: string | null; min: number | null; max: number | null; defaultValue: number | null; stagingTagId?: number | null }[]
  values: { key: string; value: number }[]
}

export interface ProductionBatchSnapshotSequence {
  id: number
  name: string
  areaId: number
  unitId: number | null
  description: string | null
  dualApproval: boolean
  revision: number
  steps: { id: string | null; type: string; name: string; tagId: number | null; value: number }[]
}

export interface ProductionBatchPointMapping {
  source: string
  key: string
  name: string
  tagId: number
  tagName: string | null
  deviceId: number | null
  deviceName: string | null
  protocol: string | null
  address: number | null
  nodeId: string | null
  dataType: string | null
  scale: number | null
  offset: number | null
  unit: string | null
  stagingTagId: number | null
  stagingTagName: string | null
}

export interface ProductionBatchTraceabilityAttempt {
  id: string
  jobId: number
  jobName: string
  areaId: number
  sn: string | null
  startedTs: number
  closedTs: number | null
  reply: number
  failureKind: string
  error: string | null
  acknowledged: boolean
  interruption?: boolean
}

export interface ProductionBatchReviewEvidence {
  recipeDownloadId: number | null
  recipeEffective: boolean
  recipeEffectiveTs: number | null
  sequenceId: number | null
  sequenceName: string | null
  sequenceStartedTs: number | null
  controlSequenceRunId: number | null
  traceabilityAttempts: ProductionBatchTraceabilityAttempt[]
}

export interface ProductionBatchReviewItem {
  batch: ProductionBatch
  reviewKind: string
  reviewKindLabel: string
  resolved: boolean
  result: string | null
  note: string | null
  reviewedBy: string | null
  reviewedTs: number | null
  evidence: ProductionBatchReviewEvidence
}

export interface ProductionBatchReviewQueue {
  recipeEffectiveNotStarted: ProductionBatchReviewItem[]
  startedTraceabilityInterrupted: ProductionBatchReviewItem[]
  counts: { recipeEffectiveNotStarted: number; startedTraceabilityInterrupted: number }
}

export interface ProductionBatchDetail {
  batch: ProductionBatch
  snapshot: {
    unit: ProductionBatchSnapshotUnit | null
    productName: string
    recipe: ProductionBatchSnapshotRecipe | null
    sequence: ProductionBatchSnapshotSequence | null
    keyPointMapping: ProductionBatchPointMapping[] | null
    keyPointMappingVersion: string
    frozenAt: number
  }
  review: { kind: string; kindLabel: string; resolved: boolean; result: string | null; note: string | null; reviewedBy: string | null; reviewedTs: number | null }
  traceability: { interrupted: boolean; attempts: ProductionBatchTraceabilityAttempt[] }
  quantity: { goodCount: number; scrapCount: number; reworkCount: number; pendingInspectionCount: number; total: number; reconciled: boolean; reconciledBy: string | null; reconciledTs: number | null; note: string | null }
  download: RecipeDownload | null
  sequenceRun: ProductionBatchSequenceRun | null
  sequenceRequest: { id: string; status: string; requestedBy: string; decidedBy: string | null; comment: string | null; runId: number | null } | null
  audits: ProductionBatchAudit[]
}

export interface ProductionBatchCheck {
  recipeId: number
  version: number
  sequenceId: number | null
  sequenceName: string | null
  areaId: number
  unitId: number
  unitName?: string | null
  recipeName: string
  dualApproval: boolean
  ok: boolean
  refusals: string[]
  parameters: RecipeParamCheck[]
  confirmationChallenge: string
  confirmationExpiresTs: number
}

export const productionBatchApi = {
  list: async (batchNumber?: string, before?: number, recipeId?: number, recipeVersion?: number) =>
    readPage(await http.get<ProductionBatch[]>('/production-batches', { params: { batchNumber, before, recipeId, recipeVersion } })),
  get: async (id: number) => (await http.get<ProductionBatchDetail>(`/production-batches/${id}`)).data,
  check: async (recipeId: number, version: number, sequenceId: number | null | undefined, unitId: number) =>
    (await http.post<ProductionBatchCheck>('/production-batches/check', { recipeId, version, sequenceId: sequenceId ?? null, unitId })).data,
  start: async (batchNumber: string, recipeId: number, version: number, sequenceId: number | null | undefined, unitId: number, challenge: string) =>
    (await http.post<ProductionBatch>('/production-batches', { batchNumber, recipeId, version, sequenceId: sequenceId ?? null, unitId, confirmed: true, challenge })).data,
  abort: async (id: number) => { await http.post(`/production-batches/${id}/abort`) },
  reviews: async (kind?: string, includeResolved = false) =>
    (await http.get<ProductionBatchReviewQueue>('/production-batches/reviews', { params: { kind, includeResolved } })).data,
  review: async (id: number, kind: string, result: 'Resolved' | 'Pending' | 'Rejected', note: string | null) =>
    (await http.post<ProductionBatchReviewItem>(`/production-batches/${id}/review`, { kind, result, note })).data,
  reconcileQuantities: async (id: number, payload: { goodCount: number; scrapCount: number; reworkCount: number; pendingInspectionCount: number; totalCount?: number | null; note?: string | null }) =>
    (await http.post<ProductionBatch>(`/production-batches/${id}/quantities`, payload)).data,
  restoreRecipe: async (id: number) =>
    (await http.post<{ recipeId: number; recipeName: string; sourceBatchNumber: string; sourceVersion: number; version: number; status: string }>(`/production-batches/${id}/restore-recipe`, {})).data
}
