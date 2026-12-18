import type { ChannelDeviceRef, ChannelInput } from '../api/channels'

export type ChannelCommunicationField =
  | 'protocol'
  | 'host'
  | 'port'
  | 'serialPort'
  | 'baudRate'
  | 'dataBits'
  | 'parity'
  | 'stopBits'
  | 'timeoutMs'
  | 'enabled'

export interface ChannelCommunicationChange {
  field: ChannelCommunicationField
  before: string | number | boolean
  after: string | number | boolean
}

// 名称与描述不影响通讯，不进入确认；启用改回是恢复通讯，也不需要拦截。
const communicationFields: ChannelCommunicationField[] = [
  'protocol', 'host', 'port', 'serialPort', 'baudRate', 'dataBits',
  'parity', 'stopBits', 'timeoutMs', 'enabled'
]

export function channelCommunicationChanges(before: ChannelInput, after: ChannelInput): ChannelCommunicationChange[] {
  return communicationFields.flatMap(field => {
    if (field === 'enabled' && !(before.enabled && !after.enabled)) return []
    const beforeValue = before[field] as string | number | boolean
    const afterValue = after[field] as string | number | boolean
    return beforeValue === afterValue ? [] : [{ field, before: beforeValue, after: afterValue }]
  })
}

export function standbyOnlyCount(devices: ChannelDeviceRef[]): number {
  return devices.filter(device => device.standby && !device.primary).length
}