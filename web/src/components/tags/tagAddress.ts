import type { Tag, TagArea, TagDataType } from '../../types'

export interface AddressFootprint {
  unit: 'register' | 'byte'
  start: number
  /** 独占上界：end - 1 是最后一个被占用的寄存器/字节。 */
  end: number
}

export interface BatchAddressRow {
  area: TagArea
  address: number
  dbNumber: number
  dataType: TagDataType
  textLength: number
  writable: boolean
}

export interface AddressConflictInfo {
  rowIndex: number
  kind: 'internal' | 'existing'
  otherRowIndex?: number
  otherTagId?: number
  otherName?: string
}

const BYTE_AREAS: TagArea[] = ['DataBlock', 'Memory', 'Input', 'Output']

export function isByteArea(area: TagArea): boolean {
  return BYTE_AREAS.includes(area)
}

export function registerCount(dataType: TagDataType, textLength = 0): number {
  if (dataType === 'String') return Math.max(1, Math.ceil(textLength / 2))
  if (dataType === 'Int32' || dataType === 'UInt32' || dataType === 'Float') return 2
  if (dataType === 'Double') return 4
  return 1
}

export function byteCount(dataType: TagDataType, textLength = 0): number {
  if (dataType === 'Bool') return 1
  if (dataType === 'String') return textLength + 2
  return registerCount(dataType) * 2
}

export function footprintOf(row: Pick<BatchAddressRow, 'area' | 'address' | 'dataType' | 'textLength'>): AddressFootprint | null {
  if (row.area === 'Address' || row.area === 'OpcNode') return null
  const bytes = isByteArea(row.area)
  const count = bytes ? byteCount(row.dataType, row.textLength) : registerCount(row.dataType, row.textLength)
  return { unit: bytes ? 'byte' : 'register', start: row.address, end: row.address + count }
}

export function footprintLabel(footprint: AddressFootprint | null): string {
  if (!footprint) return ''
  return footprint.end - footprint.start === 1 ? String(footprint.start) : `${footprint.start}–${footprint.end - 1}`
}

/** 当前数据类型在指定区域每个测点至少占多少个地址单位，也就是不会自重叠的最小步长。 */
export function minimumStep(area: TagArea, dataType: TagDataType, textLength: number): number {
  const footprint = footprintOf({ area, address: 0, dataType, textLength })
  return footprint ? footprint.end - footprint.start : 1
}

function overlaps(a: AddressFootprint, b: AddressFootprint): boolean {
  return a.unit === b.unit && a.start < b.end && b.start < a.end
}

function allowsBitShare(area: TagArea): boolean {
  return area === 'HoldingRegister' || area === 'InputRegister' || area === 'DataBlock' || area === 'Memory' || area === 'Input' || area === 'Output'
}

/** 与后端 AddressOverlap 的合法共享规则保持一致：别名/只读映射、同一字下的不同位不视为冲突。 */
function existingConflicts(row: BatchAddressRow, existing: Tag): boolean {
  if (existing.kind !== 'Physical') return false
  if (existing.area === 'Address' || existing.area === 'OpcNode') return false
  if (row.area !== existing.area) return false
  if (row.area === 'DataBlock' && row.dbNumber !== existing.dbNumber) return false
  const a = footprintOf(row)
  const b = footprintOf({
    area: existing.area,
    address: existing.address,
    dataType: existing.dataType,
    textLength: existing.textLength ?? 0
  })
  if (!a || !b || !overlaps(a, b)) return false

  const aBit = row.dataType === 'Bool'
  const bBit = existing.dataType === 'Bool'
  if (aBit && bBit) {
    if (allowsBitShare(row.area)) {
      if (a.start !== b.start) return true
      const sameBit = row.address === existing.address && existing.bitOffset === 0
      return sameBit && row.writable && existing.writable
    }
    if (a.start !== b.start) return false
    return row.writable && existing.writable
  }

  if (aBit !== bBit && allowsBitShare(row.area)) {
    const bit = aBit ? a : b
    const word = aBit ? b : a
    if (bit.start >= word.start && bit.start < word.end) {
      return row.writable && existing.writable
    }
  }

  const sameSpan = a.start === b.start && a.end === b.end && row.dataType === existing.dataType

  if (sameSpan && !aBit && !bBit) return row.writable && existing.writable
  return true
}

/**
 * 批量建点预览的地址冲突：先查批次内部，再查与当前设备已有测点。
 * 返回每个冲突行的描述信息；同一行可能同时与多行/多个已有测点冲突。
 */
export function findBatchAddressConflicts(rows: BatchAddressRow[], existingTags: Tag[]): AddressConflictInfo[] {
  const conflicts: AddressConflictInfo[] = []
  const footprints = rows.map(row => footprintOf(row))
  for (let i = 0; i < rows.length; i++) {
    const a = footprints[i]
    if (!a) continue
    for (let j = i + 1; j < rows.length; j++) {
      const b = footprints[j]
      if (!b || rows[i].area !== rows[j].area) continue
      if (rows[i].area === 'DataBlock' && rows[i].dbNumber !== rows[j].dbNumber) continue
      if (!overlaps(a, b)) continue
      conflicts.push({ rowIndex: i, kind: 'internal', otherRowIndex: j })
      conflicts.push({ rowIndex: j, kind: 'internal', otherRowIndex: i })
    }
    for (const tag of existingTags) {
      if (!existingConflicts(rows[i], tag)) continue
      conflicts.push({ rowIndex: i, kind: 'existing', otherTagId: tag.id, otherName: tag.name })
    }
  }
  return conflicts
}