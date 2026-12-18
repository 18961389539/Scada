import { describe, expect, it } from 'vitest'
import type { ChannelDeviceRef, ChannelInput } from '../api/channels'
import { channelCommunicationChanges, standbyOnlyCount } from './channelImpact'

const base: ChannelInput = {
  name: '网关通道',
  description: '',
  protocol: 'ModbusTcp',
  host: '10.0.0.10',
  port: 502,
  serialPort: 'COM3',
  baudRate: 9600,
  dataBits: 8,
  parity: 'None',
  stopBits: 'One',
  timeoutMs: 3000,
  enabled: true
}

describe('channelCommunicationChanges', () => {
  it('忽略名称与描述这类不改变通讯的编辑', () => {
    expect(channelCommunicationChanges(base, { ...base, name: '改名', description: '备注' })).toEqual([])
  })

  it('报告地址、串口参数与超时的旧值与新值', () => {
    expect(channelCommunicationChanges(base, { ...base, host: '10.0.0.20', baudRate: 19200, dataBits: 7, timeoutMs: 5000 }))
      .toEqual([
        { field: 'host', before: '10.0.0.10', after: '10.0.0.20' },
        { field: 'baudRate', before: 9600, after: 19200 },
        { field: 'dataBits', before: 8, after: 7 },
        { field: 'timeoutMs', before: 3000, after: 5000 }
      ])
  })

  it('停用要确认，启回不打断操作', () => {
    expect(channelCommunicationChanges(base, { ...base, enabled: false }))
      .toEqual([{ field: 'enabled', before: true, after: false }])
    expect(channelCommunicationChanges({ ...base, enabled: false }, base)).toEqual([])
  })
})

describe('standbyOnlyCount', () => {
  it('只把仅作备用的设备计入，主用兼备用不算', () => {
    const devices: ChannelDeviceRef[] = [
      { deviceId: 1, name: '主用表', station: 1, primary: true, standby: false },
      { deviceId: 2, name: '备用表', station: 2, primary: false, standby: true },
      { deviceId: 3, name: '双角色表', station: 3, primary: true, standby: true }
    ]
    expect(standbyOnlyCount(devices)).toBe(1)
  })
})