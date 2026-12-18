import { describe, expect, it } from 'vitest'
import type { Tag } from '../../types'
import { clearedByStringSwitch, tagMeaningChanges, tagValueEstimate } from './tagChangeImpact'

function tag(overrides: Partial<Tag> = {}): Tag & { deviceId: number } {
  return {
    id: 1,
    deviceId: 10,
    kind: 'Physical',
    expression: '',
    calculationEnabled: false,
    calculationIntervalMs: 1000,
    inputMaxAgeMs: 5000,
    calculationRevision: 1,
    name: '温度',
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
    unit: 'bar',
    writable: false,
    archiveMode: 'OnChange',
    deadband: 0,
    archivePeriodSec: 600,
    scanRateMs: null,
    minValue: null,
    maxValue: null,
    ...overrides
  } as Tag & { deviceId: number }
}

describe('tagMeaningChanges', () => {
  it('识别地址、类型与换算系数的变化，忽略名称和备注', () => {
    const before = tag()
    const after = {
      ...before,
      name: '改名',
      description: '新备注',
      address: 101,
      dataType: 'Int16' as const,
      scale: 10,
      offset: 5
    }
    const changes = tagMeaningChanges(before, after)
    expect(changes.map(change => change.field)).toEqual(['address', 'dataType', 'scale', 'offset'])
    expect(changes.find(change => change.field === 'address')).toMatchObject({ before: 100, after: 101 })
  })

  it('只改名称或备注时不触发确认', () => {
    const before = tag()
    expect(tagMeaningChanges(before, { ...before, name: '新名字', description: '新描述' })).toEqual([])
  })

  it('从数值改为字符串时列出会清空的字段', () => {
    const before = tag({ scale: 10, offset: 5, minValue: 0, maxValue: 100, deadband: 1 })
    const after = { ...before, dataType: 'String' as const, scale: 1, offset: 0, unit: null, minValue: null, maxValue: null, deadband: 0, textLength: 32 }
    expect(clearedByStringSwitch(before, after)).toEqual(['unit', 'minValue', 'maxValue', 'deadband', 'scale', 'offset'])
  })

  it('原本就是字符串时不提示清空', () => {
    const before = tag({ dataType: 'String', textLength: 16 })
    expect(clearedByStringSwitch(before, { ...before, name: '字符串' })).toEqual([])
  })
})

describe('tagValueEstimate', () => {
  it('按原始值 100 展示换算前后的工程量', () => {
    const before = tag({ scale: 0.1, offset: 0, unit: 'bar' })
    const after = { ...before, scale: 1, offset: 0 }
    expect(tagValueEstimate(before, after)).toEqual({ before: 10, after: 100, beforeUnit: 'bar', afterUnit: 'bar' })
  })

  it('字符串测点不估算显示值', () => {
    const before = tag()
    expect(tagValueEstimate(before, { ...before, dataType: 'String' })).toBeNull()
  })
})