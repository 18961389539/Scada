import { http } from './http'

export interface ChannelDeviceRef {
  deviceId: number
  name: string
  station: number
  primary: boolean
  standby: boolean
}

export interface ChannelInfo {
  id: number
  revision?: number
  name: string
  description: string
  protocol: string
  host: string
  port: number
  serialPort: string
  baudRate: number
  dataBits: number
  parity: 'None' | 'Odd' | 'Even'
  stopBits: 'One' | 'Two'
  timeoutMs: number
  enabled: boolean
  deviceCount: number
  devices: ChannelDeviceRef[]
}

export interface ChannelInput {
  revision?: number
  name: string
  protocol: string
  description: string
  host: string
  port: number
  serialPort: string
  baudRate: number
  dataBits: number
  parity: 'None' | 'Odd' | 'Even'
  stopBits: 'One' | 'Two'
  timeoutMs: number
  enabled: boolean
}

// 总线级观测：共享链路的瓶颈是"链路占用时间"，不是连接数。
export interface ChannelMemberStatistics {
  deviceId: number
  deviceName: string
  station: number
  transactions: number
  slowQueues: number
  failures: number
  waitAvgMs: number
  waitMaxMs: number
  busyMs: number
  busySharePercent: number
  lastTransactionTs: number
  timeouts: number
  timeoutMs: number
  busyAvgMs: number
  busyMaxMs: number
}

// 超时贡献最大的设备：按超时事务占用的总线时间排序。
export interface ChannelTimeoutContributor {
  deviceId: number
  deviceName: string
  station: number
  timeouts: number
  timeoutMs: number
  timeoutSharePercent: number
  busySharePercent: number
}

// 同一扫描周期档位下各设备的实际读取延迟（最近窗口的读取样本）。
export interface ChannelScanCycleMemberLatency {
  deviceId: number
  deviceName: string
  samples: number
  failures: number
  avgMs: number
  p95Ms: number
  maxMs: number
}

export interface ChannelScanCycleLatency {
  intervalMs: number
  deviceCount: number
  samples: number
  failures: number
  avgMs: number
  p95Ms: number
  maxMs: number
  members: ChannelScanCycleMemberLatency[]
}

export interface ChannelStatistics {
  channelId: number
  name: string
  protocol: string
  endpoint: string
  observed: boolean
  observer: string
  connected: boolean
  connections: number
  leaseCount: number
  transactions: number
  busyPercent: number
  waitAvgMs: number
  waitMaxMs: number
  slowQueues: number
  lastError: string | null
  capturedTs: number
  members: ChannelMemberStatistics[]
  topTimeoutContributor?: ChannelTimeoutContributor | null
  scanCycles?: ChannelScanCycleLatency[] | null
}

// 只有"一条总线上挂多从站"的协议可以共享物理链路。汇川、信捷、台达的通道只用于 RTU。
export const channelProtocols = ['ModbusTcp', 'ModbusRtuOverTcp', 'ModbusRtu', 'ModbusAscii', 'Inovance', 'Xinje', 'Delta'] as const
export const channelUsesSerial = (protocol: string): boolean =>
  protocol === 'ModbusRtu' || protocol === 'ModbusAscii' || protocol === 'Inovance' || protocol === 'Xinje' || protocol === 'Delta'

export const channelApi = {
  list: async (signal?: AbortSignal) => (await http.get<ChannelInfo[]>('/channels', { signal })).data,
  create: async (input: ChannelInput) => (await http.post<ChannelInfo>('/channels', input)).data,
  update: async (id: number, input: ChannelInput) => (await http.put<ChannelInfo>(`/channels/${id}`, input)).data,
  remove: async (id: number) => http.delete(`/channels/${id}`),
  diagnostics: async (id: number, signal?: AbortSignal) =>
    (await http.get<ChannelStatistics>(`/channels/${id}/diagnostics`, { signal })).data
}
