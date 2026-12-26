import type {
  TraceabilityFailureKind,
  TraceabilityOutcome,
  TraceabilityQuery,
  TraceabilityRunKind
} from '../../api/traceability'

export type TagType = 'primary' | 'success' | 'info' | 'warning' | 'danger'
export type ScanTone = 'idle' | 'ready' | 'active' | 'success' | 'warning' | 'danger'

export const OUTCOMES: TraceabilityOutcome[] = ['Passed', 'Failed', 'Unknown', 'NotEvaluated']
export const FAILURE_KINDS: TraceabilityFailureKind[] = [
  'MissingSn', 'Duplicate', 'ReadFailed', 'AwaitingPlc', 'PersistenceFailed', 'Interrupted', 'Other'
]

export interface RecordFilterModel {
  sn: string
  cycleNo: string
  jobId?: number
  range: [Date, Date] | null
  outcome: TraceabilityOutcome | ''
  repeatedOnly: boolean
}

export type RecordConditions = Omit<TraceabilityQuery, 'page' | 'pageSize'>

export interface DisplayedQuery {
  conditions: RecordConditions
  key: string
  jobName: string
  generatedAt: number
}

export interface ManualRecordFilterModel {
  sn: string
  cycleNo: string
  jobId?: number
  range: [Date, Date] | null
  status?: string
}

export interface AttemptFilterModel {
  sn: string
  cycleNo: string
  jobId?: number
  kind: TraceabilityFailureKind | ''
  range: [Date, Date] | null
}

export interface ManualRecordValueInput {
  name: string
  tagId: number
  value: number
  unit: string
}

export interface ManualRecordFormModel {
  sn: string
  jobId?: number
  capturedAt: Date
  cycleNo: string
  reason: string
  source: string
  originalRecordId?: number
  values: ManualRecordValueInput[]
  requireApproval: boolean
}

export interface BindLotFormModel {
  lotNo: string
  materialCode: string
  materialName: string
  supplier: string
  jobId?: number
  quantity?: number
  unit: string
  note: string
}

export interface ScanStateView {
  title: string
  hint: string
  badge: string
  tagType: TagType
  tone: ScanTone
}

export type ExportFormat = 'pdf' | 'xlsx'

export const DEFAULT_RECORD_FILTERS: RecordFilterModel = {
  sn: '',
  cycleNo: '',
  jobId: undefined,
  range: null,
  outcome: '',
  repeatedOnly: false
}

export function createManualRecordFilters(): ManualRecordFilterModel {
  return { sn: '', cycleNo: '', jobId: undefined, range: null, status: '' }
}

export function createAttemptFilters(): AttemptFilterModel {
  return { sn: '', cycleNo: '', jobId: undefined, kind: '', range: null }
}

export function createManualRecordForm(): ManualRecordFormModel {
  return {
    sn: '',
    jobId: undefined,
    capturedAt: new Date(),
    cycleNo: '',
    reason: '',
    source: 'Manual',
    originalRecordId: undefined,
    values: [{ name: '', tagId: 0, value: 0, unit: '' }],
    requireApproval: false
  }
}

export function createBindLotForm(): BindLotFormModel {
  return {
    lotNo: '',
    materialCode: '',
    materialName: '',
    supplier: '',
    jobId: undefined,
    quantity: undefined,
    unit: '',
    note: ''
  }
}

export type { TraceabilityOutcome, TraceabilityRunKind }
