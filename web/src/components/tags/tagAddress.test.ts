import { describe, expect, it } from 'vitest'
import type { Tag } from '../../types'
import { findBatchAddressConflicts, footprintLabel, footprintOf, minimumStep } from './tagAddress'

function existing(overrides: Partial<Tag> = {}): Tag {
  return {
    id: 900,
    deviceId: 10,
    kind: 'Physical',
    expression: '',
    calculationEnabled: false,
    calculationIntervalMs: 1000,
    inputMaxAgeMs: 5000,
    calculationRevision: 1,
    name: '已有测点',
    description: '',
    area: 'HoldingRegister',
    address: 100,
    dbNumber: 1,
    bitOffset: 0,
    nodeId: '',
    dataType: 'Float',
    textLength: 0,
    scale: 1,
    offset: 0,
    unit: '',
    writable: false,
    archiveMode: 'None',
    deadband: 0,
    archivePeriodSec: 600,
    scanRateMs: null,
    minValue: null,
    maxValue: null,
    ...overrides
  }
}

describe('地址占用计算', () => {
  it('Modbus Float 占两个寄存器并显示完整区间', () => {
    const first = footprintOf({ area: 'HoldingRegister', address: 100, dataType: 'Float', textLength: 0 })
    const second = footprintOf({ area: 'HoldingRegister', address: 101, dataType: 'Float', textLength: 0 })
    expect(footprintLabel(first)).toBe('100–101')
    expect(footprintLabel(second)).toBe('101–102')
    expect(minimumStep('HoldingRegister', 'Float', 0)).toBe(2)
  })

  it('S7 按字节计算，Double 占 8 字节', () => {
    const span = footprintOf({ area: 'DataBlock', address: 100, dataType: 'Double', textLength: 0 })
    expect(span).toEqual({ unit: 'byte', start: 100, end: 108 })
    expect(footprintLabel(span)).toBe('100–107')
    expect(minimumStep('DataBlock', 'Double', 0)).toBe(8)
  })

  it('字符串按文本长度占寄存器', () => {
    expect(minimumStep('HoldingRegister', 'String', 32)).toBe(16)
    expect(minimumStep('DataBlock', 'String', 32)).toBe(34)
  })
})

describe('findBatchAddressConflicts', () => {
  const row = (address: number, overrides: Record<string, unknown> = {}) => ({
    area: 'HoldingRegister' as const,
    address,
    dbNumber: 1,
    dataType: 'Float' as const,
    textLength: 0,
    writable: false,
    ...overrides
  })

  it('步长 1 的两个 Float 会互相重叠并提示冲突', () => {
    const conflicts = findBatchAddressConflicts([row(100), row(101)], [])
    expect(conflicts).toHaveLength(2)
    expect(conflicts.every(conflict => conflict.kind === 'internal')).toBe(true)
  })

  it('步长 2 时不再冲突', () => {
    expect(findBatchAddressConflicts([row(100), row(102)], [])).toEqual([])
  })

  it('与已有测点范围重叠会标出冲突', () => {
    const conflicts = findBatchAddressConflicts([row(101)], [existing({ address: 100 })])
    expect(conflicts).toHaveLength(1)
    expect(conflicts[0]).toMatchObject({ kind: 'existing', otherTagId: 900, otherName: '已有测点' })
  })

  it('只读别名与同地址同类型不视为冲突，双方可写才冲突', () => {
    expect(findBatchAddressConflicts([row(100)], [existing({ address: 100, writable: false })])).toEqual([])
    expect(findBatchAddressConflicts([row(100, { writable: true })], [existing({ address: 100, writable: true })])).toHaveLength(1)
  })

  it('同一寄存器下的不同位可共享，相同位且都可写才冲突', () => {
    const boolRow = row(100, { dataType: 'Bool', writable: true })
    expect(findBatchAddressConflicts([boolRow], [existing({ address: 100, dataType: 'Bool', bitOffset: 3, writable: true })])).toEqual([])
    expect(findBatchAddressConflicts([boolRow], [existing({ address: 100, dataType: 'Bool', bitOffset: 0, writable: true })])).toHaveLength(1)
  })

  it('不同区域或不同 DB 不互相检查', () => {
    expect(findBatchAddressConflicts([row(100)], [existing({ area: 'InputRegister' })])).toEqual([])
    expect(findBatchAddressConflicts([row(100, { area: 'DataBlock' })], [existing({ area: 'DataBlock', dbNumber: 2 })])).toEqual([])
  })
})