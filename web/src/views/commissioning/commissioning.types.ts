import type { CommissioningCategoryKey } from '../../api/commissioning'

export type TagType = 'success' | 'warning' | 'danger' | 'info' | 'primary'
export type IssueMode = 'rectify' | 'verify' | 'close'

export interface CategoryRow {
  key: CommissioningCategoryKey
  total: number
  passed: number
  failed: number
  warning: number
  unverified: number
  pending: number
  blocked: number
  waived: number
}
