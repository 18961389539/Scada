import type { Tag, TagInput } from '../../types'

/** 会改变读数含义或写入目标的字段。名称、备注、归档方式等不在此列。 */
export type TagMeaningField =
  | 'deviceId' | 'area' | 'address' | 'dbNumber' | 'bitOffset' | 'nodeId'
  | 'dataType' | 'textLength' | 'scale' | 'offset' | 'unit'

export type TagClearedField = 'unit' | 'minValue' | 'maxValue' | 'deadband' | 'scale' | 'offset'

export interface TagFieldChange {
  field: TagMeaningField
  before: string | number | null
  after: string | number | null
}

export interface TagValueEstimate {
  before: number
  after: number
  beforeUnit: string | null
  afterUnit: string | null
}

const MEANING_FIELDS: TagMeaningField[] = [
  'deviceId', 'area', 'address', 'dbNumber', 'bitOffset', 'nodeId',
  'dataType', 'textLength', 'scale', 'offset', 'unit'
]

function same(a: unknown, b: unknown): boolean {
  if (a == null && b == null) return true
  if (typeof a === 'number' || typeof b === 'number') return Number(a ?? NaN) === Number(b ?? NaN)
  return String(a ?? '') === String(b ?? '')
}

/** 返回编辑前后真正变化的“读数含义/写入目标”字段，按固定顺序，便于确认框稳定展示。 */
export function tagMeaningChanges(before: Tag, after: TagInput): TagFieldChange[] {
  return MEANING_FIELDS
    .filter(field => !same(before[field], after[field]))
    .map(field => ({ field, before: (before[field] ?? null) as string | number | null, after: (after[field] ?? null) as string | number | null }))
}

/** 数值测点切换为字符串时，服务端会清空这些字段；只报告原本有值的项。 */
export function clearedByStringSwitch(before: Tag, after: TagInput): TagClearedField[] {
  if (before.dataType === 'String' || after.dataType !== 'String') return []
  const cleared: TagClearedField[] = []
  if (before.unit) cleared.push('unit')
  if (before.minValue != null) cleared.push('minValue')
  if (before.maxValue != null) cleared.push('maxValue')
  if (before.deadband !== 0) cleared.push('deadband')
  if (before.scale !== 1) cleared.push('scale')
  if (before.offset !== 0) cleared.push('offset')
  return cleared
}

/** 按原始值 100 估算换算前后工程量；任一侧为字符串时返回 null。 */
export function tagValueEstimate(before: Tag, after: TagInput, raw = 100): TagValueEstimate | null {
  if (before.dataType === 'String' || after.dataType === 'String') return null
  return {
    before: raw * before.scale + before.offset,
    after: raw * after.scale + after.offset,
    beforeUnit: before.unit ?? null,
    afterUnit: after.unit ?? null
  }
}