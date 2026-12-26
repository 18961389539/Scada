import type { components } from './api/contract'

// 与后端契约逐字对应的枚举直接从 OpenAPI 生成物取（NonNullable 去掉 C# 可空枚举带来的 null）。
type ApiSchema = components['schemas']

export type Role = 'Admin' | 'Operator' | 'Viewer' | 'None'
export type Permission = 'View' | 'Control' | 'AckAlarm' | 'Configure' | 'ManageUsers' | 'System'

export interface AccessMatrixCell {
  resource: string
  action: string
  permission: Permission
  scope: 'Area' | 'Global'
}

export interface UserAccess {
  global: Permission[]
  areas: { areaId: number; permissions: Permission[] }[]
  matrix?: AccessMatrixCell[]
}

export interface Area {
  id: number
  name: string
  description?: string | null
  deviceCount?: number
  isDefault?: boolean
  revision?: number
}

export interface AccessRoleItem {
  id: number
  name: string
  description?: string | null
  permissions: Permission[]
  assignments: number
}

export interface RoleCatalog {
  permissions: Permission[]
  builtIn: { role: Role; permissions: Permission[] }[]
  roles: AccessRoleItem[]
}

export interface UserAssignment {
  id: number
  roleId: number
  roleName: string
  areaId: number | null
  areaName: string | null
  permissions: Permission[]
}
export type TagArea = NonNullable<ApiSchema['TagArea']>
export type TagDataType = NonNullable<ApiSchema['TagDataType']>
export type ByteOrder = ApiSchema['ByteOrder']
export type ArchiveMode = ApiSchema['ArchiveMode']
export type TagQuality = NonNullable<ApiSchema['TagQuality']>
export type AlarmType = 'High' | 'HighHigh' | 'Low' | 'LowLow' | 'StateChange' | 'Discrete' | 'BadQuality' | 'Expression'
export type AlarmActiveWhen = ApiSchema['AlarmActiveWhen']
export type AlarmLevel = ApiSchema['AlarmLevel']
export type AlarmCategory = ApiSchema['AlarmCategory']
export type AlarmConsequence = ApiSchema['AlarmConsequence']

export interface AuthUser {
  id: number
  userName: string
  displayName: string
  role: Role
  access?: UserAccess
  locale?: string | null
  /** 首登或口令被管理员重置后为 true：改密前服务端只放行查自己与改密。 */
  mustChangePassword?: boolean
}

export interface LoginResult {
  token: string
  expiresAt: string
  user: AuthUser
  /** 浏览器 Cookie 会话下由服务端签发，写请求需随 X-Scada-CSRF 头回送。 */
  csrfToken?: string
}

export interface Device {
  id: number
  gatewayId: number | null
  /** 绑定的物理通道；设置后端点（host/port 或串口参数）由通道下发。 */
  channelId: number | null
  revision?: number
  areaId?: number
  name: string
  protocol: string
  host: string
  port: number
  stationNumber: number
  byteOrder: ByteOrder
  pollIntervalMs: number
  timeoutMs: number
  enabled: boolean
  critical?: boolean
  serialPort: string
  baudRate: number
  dataBits: number
  parity: 'None' | 'Odd' | 'Even'
  stopBits: 'One' | 'Two'
  cpu: 'S7200' | 'S7300' | 'S7400' | 'S71200' | 'S71500'
  rack: number
  slot: number
  opcEndpointUrl: string
  opcSecurityMode: 'None' | 'Sign' | 'SignAndEncrypt'
  opcSecurityPolicy: 'None' | 'Basic256Sha256' | 'Aes128Sha256RsaOaep' | 'Aes256Sha256RsaPss'
  opcUserName: string
  hasOpcPassword: boolean
  protocolOptions?: string
  simulationEnabled: boolean
  simulationOptions: string
  failoverHoldMs?: number
  switchbackHoldMs?: number
  activeGatewayId?: number | null
  configuredStandby?: boolean
  acquisitionPaths?: DeviceAcquisitionPathDraft[]
}

export interface DeviceAcquisitionPathDraft {
  id?: number
  sortOrder?: number
  enabled?: boolean
  gatewayId?: number | null
  channelId?: number | null
  host?: string | null
  port?: number | null
  serialPort?: string | null
  baudRate?: number | null
  dataBits?: number | null
  parity?: 'None' | 'Odd' | 'Even' | null
  stopBits?: 'One' | 'Two' | null
  timeoutMs?: number | null
}

export type AcquisitionPathKind = NonNullable<ApiSchema['AcquisitionPathKind']>
export interface DeviceAcquisitionPathInfo {
  pathId: number
  sortOrder: number
  enabled: boolean
  active: boolean
  isLocal: boolean
  gatewayId: number | null
  channelId: number | null
  host: string | null
  port: number | null
  serialPort: string | null
}
export interface AcquisitionValueSnapshot { tagId: number; name: string; value: number; text: string | null; unit: string | null; quality: TagQuality; ts: number }
export interface AcquisitionOldPathLastValid { goodCount: number; totalCount: number; lastGoodTs: number | null; values: AcquisitionValueSnapshot[] }
export interface AcquisitionNewPathFirstFrame { ts: number; latencyMs: number; goodCount: number; totalCount: number; values: AcquisitionValueSnapshot[] }
export interface AcquisitionSwitchEvidence {
  deviceId: number
  fromPathId: number
  toPathId: number
  fromLabel: string
  toLabel: string
  reason: string
  changedBy: string
  changedTs: number
  manualLock: boolean
  oldPathLastValid: AcquisitionOldPathLastValid | null
  newPathFirstFrame: AcquisitionNewPathFirstFrame | null
  barrierGeneration?: number
}
export interface AcquisitionSwitchbackCondition {
  onPrimary: boolean
  autoSwitchbackAllowed: boolean
  manualLock: boolean
  blockedByLocalCollection: boolean
  holdMs: number
  primaryHealthySince: number | null
  eligibleAtTs: number | null
}

export interface DeviceAcquisitionInfo {
  deviceId: number
  name: string
  areaId: number
  activePath: AcquisitionPathKind
  activeGatewayId: number | null
  activeChannelId: number | null
  activeHost: string | null
  activePort: number | null
  hasStandby: boolean
  manualLock: boolean
  reason?: string | null
  changedBy?: string | null
  changedTs: number
  activeSerialPort?: string | null
  activePathId?: number
  paths?: DeviceAcquisitionPathInfo[]
  lastSwitch?: AcquisitionSwitchEvidence | null
  switchback?: AcquisitionSwitchbackCondition | null
}

export interface DeviceBusPeer {
  deviceId: number
  name: string
}

export interface DeviceDeleteBlocker {
  code: string
  count: number
  categories?: string[] | null
}

export interface DeviceDeleteImpact {
  deviceId: number
  name: string
  tagCount: number
  blockers: DeviceDeleteBlocker[]
}

export type DeviceInput = Omit<Device, 'id' | 'protocol' | 'hasOpcPassword' | 'gatewayId' | 'activeGatewayId' | 'configuredStandby'> & { protocol: string; opcPassword?: string | null; clearOpcPassword?: boolean }

export interface SimulationTagView {
  tagId: number
  name: string
  dataType: string
  value: number
  forced: boolean
  quality: string
  error?: string | null
}

export interface SimulationView {
  deviceId: number
  deviceName: string
  enabled: boolean
  waveform: string
  periodSec: number
  min?: number | null
  max?: number | null
  noisePercent: number
  fault: string
  faultUntilTs: number
  items: SimulationTagView[]
}

export interface Tag {
  id: number
  deviceId: number | null
  areaId?: number | null
  kind: 'Physical' | 'Calculated' | 'Derived'
  jobId?: number | null
  jobOutput?: string | null
  expression: string
  calculationEnabled: boolean
  calculationIntervalMs: number
  inputMaxAgeMs: number
  calculationRevision: number
  name: string
  description?: string | null
  area: TagArea
  address: number
  dbNumber: number
  bitOffset: number
  nodeId: string
  dataType: TagDataType
  /** 仅字符串测点：最大字节数（Modbus 寄存器块 / S7 STRING 字符区）。 */
  textLength: number
  scale: number
  offset: number
  unit?: string | null
  writable: boolean
  archiveMode: ArchiveMode
  deadband: number
  archivePeriodSec: number
  /** 采集周期（毫秒）；空表示跟随设备轮询周期。仅物理测点有效，同设备最多 4 个档位。 */
  scanRateMs?: number | null
  minValue?: number | null
  maxValue?: number | null
}

export type TagInput = Omit<Tag, 'id' | 'areaId' | 'kind' | 'jobId' | 'jobOutput' | 'expression' | 'calculationEnabled' | 'calculationIntervalMs' | 'inputMaxAgeMs' | 'calculationRevision' | 'deviceId'> & { deviceId: number; revision?: number }

export interface AlarmRule {
  id: number
  revision?: number
  tagId: number
  type: AlarmType
  /** 位报警（Discrete）的触发条件：On=读到 1 报警，Off=读到 0 报警，Change=每次翻转报警。 */
  activeWhen?: AlarmActiveWhen
  threshold: number
  level: AlarmLevel
  category: AlarmCategory
  consequence: AlarmConsequence
  responseTimeSec: number
  autoPriority: boolean
  delaySec: number
  recoverDeadband: number
  enabled: boolean
  message?: string | null
  cause?: string | null
  action?: string | null
  messageEn?: string | null
  causeEn?: string | null
  actionEn?: string | null
  offDelaySec?: number
  /** 数值字位报警的二进制位号（0 起）；Bool 测点为空。 */
  bitIndex?: number | null
  /** 复合条件表达式（#测点号引用多个测点）。 */
  expression?: string | null
  suppressTagId?: number | null
  suppressMode?: AlarmSuppressMode
  outOfService?: boolean
  outOfServiceReason?: string | null
}

export type AlarmSuppressMode = ApiSchema['AlarmSuppressMode']
export type AlarmRuleInput = Omit<AlarmRule, 'id' | 'outOfService' | 'outOfServiceReason'>
export type AlarmState = 'Unack' | 'Acked' | 'RtnUnack' | 'Normal'
export type AlarmStatus = 'Normal' | 'Active' | 'Acknowledged' | 'Shelved' | 'Suppressed' | 'OutOfService' | 'Returned' | 'Escalated' | 'Closed'
export type AlarmListState = 'active' | 'unack' | 'rtnUnack' | 'acked' | 'shelved' | 'suppressed'

export interface AlarmPageQuery {
  from?: number
  to?: number
  live?: boolean
  priorityFirst?: boolean
  state?: AlarmListState
  level?: AlarmLevel
  category?: AlarmCategory
  simulated?: boolean
  keyword?: string
  tagId?: number
  tagIds?: string
  offset?: number
  limit?: number
}

export interface AlarmPage {
  items: AlarmEvent[]
  total: number
  offset: number
  limit: number
  capped: boolean
}

export interface AlarmActivity {
  id: number
  alarmEventId: number
  ts: number
  user?: string | null
  action: string
  note?: string | null
}

export interface AlarmNotificationLog {
  id: number
  alarmEventId: number
  routeId: number
  channelId: number
  action: string
  ts: number
  success: boolean
  error?: string | null
}

export interface AlarmTimeline {
  alarm: AlarmEvent
  activities: AlarmActivity[]
  notifications: AlarmNotificationLog[]
  guidance?: { cause?: string | null; action?: string | null; causeEn?: string | null; actionEn?: string | null } | null
}

export interface AlarmShelve {
  id: number
  ruleId: number
  tagId: number
  reason: string
  user: string
  startTs: number
  untilTs: number
  clearedTs?: number | null
  clearedBy?: string | null
}

export interface AlarmFloodStatus {
  count: number
  threshold: number
  inFlood: boolean
  windowStartTs: number
  windowEndTs: number
}

export interface AlarmFloodAreaStatus {
  areaId: number | null
  areaName: string | null
  count: number
  threshold: number
  exitThreshold: number
  inFlood: boolean
  windowStartTs: number
  windowEndTs: number
  floodStartTs: number | null
  peak: number
  firstOutEventId: number | null
  suppressedCount: number
}

export interface AlarmFloodGuardStatus {
  autoSuppress: boolean
  firstOut: boolean
  suppressMaxLevel: AlarmLevel
  anyInFlood: boolean
  areas: AlarmFloodAreaStatus[]
}

export interface AlarmSummary {
  unack: number
  /** 当前用户能够确认的未确认报警；可选字段，界面目前未读取（确认按钮权限由 canAckAlarmEvent 计算）。 */
  ackableUnack?: number
  acked: number
  rtnUnack: number
  shelved: number
  suppressed: number
  chattering: number
  simulatedUnack?: number
  simulatedAcked?: number
  simulatedRtnUnack?: number
  shelvedRules: number
  outOfServiceRules: number
  flood: AlarmFloodStatus
  floodGuard?: AlarmFloodGuardStatus
}

export interface AlarmKpi {
  from: number
  to: number
  hours: number
  total: number
  annunciated: number
  shelved: number
  suppressed: number
  chattering: number
  perHour: number
  per10Min: number
  peak10Min: number
  floodThreshold: number
  floodBuckets: number
  percentTimeInFlood: number
  floods: { startTs: number; count: number }[]
  operatorPositions: number
  perOperatorHour: number
  byLevel: Record<string, number>
  top: { ruleId?: number | null; tagId?: number | null; deviceId?: number | null; message: string; level: AlarmLevel; count: number; chattering: number }[]
  standing: { id: number; ruleId?: number | null; tagId?: number | null; message: string; level: AlarmLevel; startTs: number; hours: number; acked: boolean }[]
  operators: { user: string; acks: number; acksPerHour: number; avgAckSeconds: number; notes: number }[]
}

export type NotificationChannelType = NonNullable<ApiSchema['NotificationChannelType']>

export interface NotificationChannelSettings {
  host?: string | null
  port?: number
  useSsl?: boolean
  userName?: string | null
  from?: string | null
  url?: string | null
  headerName?: string | null
  supportsIdempotency?: boolean
  timeoutMs?: number
}

export interface NotificationChannel {
  id: number
  name: string
  type: NotificationChannelType
  enabled: boolean
  settings: NotificationChannelSettings
  hasSecret: boolean
  secret?: string | null
  revision?: number
}

export interface NotificationChannelInput {
  name: string
  type: NotificationChannelType
  enabled: boolean
  settings: NotificationChannelSettings
  secret?: string | null
  revision?: number
}

export interface DutyShift {
  id: number
  name: string
  startMinute: number
  endMinute: number
  days: number
  enabled: boolean
}

export interface NotificationRoute {
  id: number
  revision?: number
  name: string
  enabled: boolean
  channelId: number
  areaId: number | null
  minLevel: AlarmLevel
  shiftId: number | null
  recipients: string
  onRaise: boolean
  onRecover: boolean
  escalateAfterMinutes: number | null
  includeSimulated?: boolean
  shiftSwitch?: NotificationShiftSwitch
  fallbackChannelId?: number | null
}

export type NotificationShiftSwitch = 'Keep' | 'FollowOnDuty' | 'FallbackChannel'

export interface AlarmEvent {
  id: number
  tagId: number | null
  deviceId: number | null
  areas?: number[]
  gatewayId?: number | null
  endReason?: string | null
  ruleId: number | null
  level: AlarmLevel
  category?: AlarmCategory
  consequence?: AlarmConsequence
  responseTimeSec?: number
  value: number
  startTs: number
  endTs: number | null
  ackUser: string | null
  ackTs: number | null
  /** 首次确认时填写的处理说明（严重报警必填）。 */
  ackNote?: string | null
  message: string
  messageEn?: string | null
  shelved?: boolean
  suppressed?: boolean
  suppressReason?: string | null
  /** 抑制来源：Condition / Flood / Manual / Maintenance。 */
  suppressSource?: string | null
  suppressedBy?: string | null
  suppressedTs?: number | null
  suppressUntilTs?: number | null
  /** 未确认超时/人工升级标记与次数。 */
  escalated?: boolean
  escalatedTs?: number | null
  escalationCount?: number
  outOfService?: boolean
  /** 重复触发合并到同一未关闭记录的次数。 */
  mergedCount?: number
  floodAreaId?: number | null
  correlationId?: string | null
  chattering?: boolean
  firstOut?: boolean
  /** 设备级首出：同设备本次报警片段中最早触发的一条。 */
  firstUp?: boolean
  /** 演练或仿真触发的报警，官方 KPI 默认排除，仍可查看。 */
  simulated?: boolean
  state?: AlarmState
  /** 统一 9 态状态（P1-9）。 */
  status?: AlarmStatus
  /** 是否参与声光/外发（未暂挂/未抑制/未停用/未抖动）。 */
  annunciated?: boolean
}

export interface TagValue {
  tagId: number
  value: number
  quality: TagQuality
  ts: number
  sourceTs?: number | null
  error?: string | null
  definitionRevision?: number | null
  /** 字符串测点的文本；数值测点为 null。 */
  text?: string | null
  /** 来自仿真设备的值，质量仍可为 Good。 */
  simulated?: boolean
  /** 测点数据类型快照；值来自采集/计算侧时由后端填写，旧数据可能为 null。 */
  dataType?: ApiSchema['TagDataType'] | null
  /** 工程量单位快照（换算后的值对应 Unit）。 */
  unit?: string | null
  /** 数据来源标识，如 device:3 / calc-tag:5 / calc:12。 */
  source?: string | null
  /** 每测点单调递增的样本序号；跳号合法，不代表丢数。 */
  sequence?: number | null
  /** 来源代次：采集工作实例或计算运行实例重建后递增，旧代次的迟到值不会覆盖当前值。 */
  sourceGeneration?: number | null
}

export interface HistoryPoint {
  ts: number
  value: number
  quality: TagQuality
  text?: string | null
  simulated?: boolean
}

export interface HistorySeries {
  tagId: number
  points: HistoryPoint[]
}

/** 历史原始记录表的单行（/api/history/rows 游标分页）。 */
export interface HistoryRawRow {
  tagId: number
  ts: number
  value: number
  quality: TagQuality
  text?: string | null
  simulated?: boolean
}

export interface HistoryRawRowPage {
  items: HistoryRawRow[]
  nextCursor: string | null
  hasMore: boolean
  limit: number
  /** 可选的总行数提示（部分服务端实现提供；缺省时前端按 hasMore 继续追加）。 */
  total?: number | null
}

export interface HistorySnapshotItem {
  tagId: number
  value?: number | null
  quality?: TagQuality | null
  sourceTs?: number | null
  error?: string | null
  text?: string | null
  simulated?: boolean
}

export interface HistorySnapshotResult {
  ts: number
  items: HistorySnapshotItem[]
}

export type HistoryGapKind = 'BadQuality' | 'Missing' | 'Rejected' | 'SpoolDropped' | 'Simulated' | 'Disconnected' | 'Quarantined' | 'SampleRejected' | 'GapMarkerRejected' | 'DatabaseFailure' | 'DeviceOffline' | 'InvalidQuality' | 'RecoveryPending' | 'RecoveryCompleted'
export type HistoryGapRangeConfidence = 'Exact' | 'Estimated'
export type HistoryGapRecoveryStatus = 'None' | 'Pending' | 'Completed'

export interface HistoryGap {
  tagId?: number | null
  from: number
  to: number
  kind: HistoryGapKind
  detail?: string | null
  deviceId?: number | null
  eventId?: string | null
  rangeConfidence?: HistoryGapRangeConfidence
  recoveryStatus?: HistoryGapRecoveryStatus
  lostSamples?: number | null
  diagnosticEvents?: number | null
  recoveredTs?: number | null
}

export interface HistoryHoldEvidence {
  tagId: number
  from: number
  to: number
  value: number
  sampleTs: number
  archiveMode: string
}

export interface HistoryResult {
  resolution: string
  downsampled?: boolean
  pointLimit?: number
  series: HistorySeries[]
  gaps?: HistoryGap[]
  holds?: HistoryHoldEvidence[] | null
}

/** 大范围历史查询自动转后台任务（HTTP 202）后的作业视图。 */
export interface HistoryJobView {
  jobId: string
  status: 'queued' | 'running' | 'succeeded' | 'failed' | 'cancelled'
  progress: number
  tagIds: number[]
  from: number
  to: number
  resolution?: string | null
  priority: string
  createdBy: string
  createdAt: number
  startedAt?: number | null
  completedAt?: number | null
  cancelledAt?: number | null
  estimatedSourceRows: number
  attempts: number
  failureReason?: string | null
  errorCode?: string | null
  resultBytes: number
  resultRows: number
  traceId: string
  resultAvailable: boolean
  statusUrl: string
  resultUrl: string
}

export interface HistoryJobSnapshot {
  job: HistoryJobView
  result?: HistoryResult | null
}

export interface HistoryQualityInterval {
  quality: TagQuality
  from: number
  to: number
  simulated?: boolean
}

export interface HistoryTagAnalysis {
  tagId: number
  samples: number
  goodSamples: number
  spanMs: number
  goodMs: number
  coverage: number
  timeWeightedAvg: number | null
  min: number | null
  max: number | null
  integralHours: number
  quality: HistoryQualityInterval[]
  qualityTruncated: boolean
  simulatedMs?: number
  stdDev?: number | null
  slopePerHour?: number | null
  maxRatePerMinute?: number | null
}

export interface HistoryAnalysisResult {
  from: number
  to: number
  resolution: string
  tags: HistoryTagAnalysis[]
  gaps?: HistoryGap[]
  holds?: HistoryHoldEvidence[] | null
}

export interface TrendBaselineBatch {
  batchNumber: string
  samples: number
  mean: number
  stdDev: number
  from: number
  to: number
}

export interface TrendDriftTag {
  tagId: number
  baselineSamples: number
  baselineMean: number | null
  baselineStdDev: number | null
  baselineBatches: number
  recentMean: number | null
  recentSlopePerHour: number | null
  recentMaxRatePerMinute: number | null
  zScore: number | null
  sustainedOutMs: number
  batches: TrendBaselineBatch[]
}

export interface TrendAdvisory {
  tagId: number
  code: string
  level: 'Observation'
  summary: string
  evidence: Record<string, number>
  from: number
  to: number
}

export interface TrendDriftReport {
  from: number
  to: number
  baselineHours: number
  recentHours: number
  tags: TrendDriftTag[]
  advisories: TrendAdvisory[]
}

export interface TrendDriftValidationWindow {
  from: number
  to: number
  advisories: number
  confirmedByAlarm: number
  unconfirmed: number
}

export interface TrendDriftValidationReport {
  windows: number
  advisories: number
  confirmedByAlarm: number
  unconfirmed: number
  potentialFalsePositiveRate: number | null
  note: string
  items: TrendDriftValidationWindow[]
}

export interface ReportPoint {
  ts: number
  avg: number
  min: number
  max: number
  count: number
}

export interface ReportSeries {
  tagId: number
  points: ReportPoint[]
  /** 无有效样本时的可确认原因：simulated / badQuality / empty；有数据为 null。 */
  noDataReason?: string | null
}

export interface ReportResult {
  type: string
  from: number
  to: number
  /** 本次请求的测点数（含无有效样本的占位项）。 */
  selected?: number
  /** 其中有有效样本的测点数。 */
  withData?: number
  series: ReportSeries[]
}

export interface OperationLog {
  id: number
  userId: number | null
  userName: string
  ts: number
  action: string
  tagId: number | null
  oldValue: string | null
  newValue: string | null
  result: string | null
  targetType?: string | null
  targetId?: string | null
  details?: string | null
  source?: string | null
  reason?: string | null
  commandId?: string | null
  correlationId?: string | null
}

export interface UserItem {
  id: number
  userName: string
  displayName: string
  role: Role
  enabled: boolean
}

export type DeviceErrorCause = 'none' | 'communication' | 'gateway_queue_full' | 'configuration_mismatch' | 'storage' | 'other'

/** 统一设备状态（评审项 05）：所有页面只按这一套状态展示。 */
export type DeviceState = 'Created' | 'Connecting' | 'Connected' | 'Degraded' | 'Disconnected' | 'Recovering' | 'Disabled' | 'Faulted'

export interface DeviceStatus {
  deviceId: number
  name: string
  online: boolean
  error: string | null
  lastPollTs: number
  lastCycleMs: number
  tagCount: number
  reconnectAttempts: number
  commFailures: number
  errorCause?: DeviceErrorCause
  state?: DeviceState | null
  stateReason?: string | null
  stateChangedTs?: number | null
  recoveryAction?: string | null
  operator?: string | null
}

export interface HistoryCapacity {
  checkedAt: string
  totalBytes: number
  rawBytes: number
  aggregateBytes: number
  journalBytes: number
  spoolBytes: number
  otherBytes: number
  rawFiles: number
  aggregateFiles: number
  scanComplete: boolean
  disk: { root: string; totalBytes: number | null; freeBytes: number | null }
  growthBytesPerDay: number | null
  daysUntilDiskWarn: number | null
  rawRetentionMonths: number
  fiveMinuteRetentionDays: number
  hourRetentionDays: number
}

export interface Health {
  status: string
  environment: string
  serverTime: string
  /** 进程运行秒数（服务重启即归零） */
  uptimeSeconds: number
  /** 主机开机秒数（机器重启才归零） */
  hostUptimeSeconds?: number
  devices: DeviceStatus[]
  onlineDevices: number
  totalDevices: number
  configuredTags: number
  busBacklog: number
  busDropped?: number
  busHistoryRejected?: number
  busHistoryGapRejected?: number
  warnings?: { code: string; message: string }[]
  historyCapacity?: HistoryCapacity | null
  historyQueries?: {
    active: number; maxConcurrent: number; timeoutSeconds: number; maxReadPoints: number
    analysisMaxPoints: number; rejected: number; timedOut: number; readLimited: number
  } | null
  disk: { root: string; totalGb: number; freeGb: number }
  storage: { configDb: string; configDbBytes: number; historyBytes: number }
  ha?: { node: string; role: 'Primary' | 'Standby'; primaryUrl: string | null } | null
  simulationDevices?: { id: number; name: string }[]
  takeoverRecovery?: { active: boolean; promotedTs: number; message: string } | null
  spaceReclaim?: {
    targets: { id: string; path: string; autoVacuumMode: string; pageSize: number; pageCount: number; freelistPages: number; fileBytes: number; freelistBytes: number }[]
    lastRuns: { targetId: string; action: string; ok: boolean; reason?: string | null; beforeBytes: number; afterBytes: number; durationMs: number; ts: string }[]
    lastOkTs?: string | null
    checkedAt: string
  } | null
  historyLoss?: {
    persistent: boolean
    windows: number
    oldestFrom?: number | null
    note: string
    actualLostSamples?: number
    diagnosticEvents?: number
    estimatedRangeWindows?: number
    recoveryPendingWindows?: number
    recoveryCompletedWindows?: number
    kinds?: { kind: HistoryGapKind; windows: number; actualLostSamples: number; diagnosticEvents: number; estimatedRangeWindows: number; recoveryPendingWindows: number; recoveryCompletedWindows: number }[]
  } | null
  takeoverReview?: {
    unknownCommands: number
    interruptedSequences: number
    interruptedRecipes: number
    interruptedBatches: number
    items: { kind: string; id: string; name: string; message: string; ts?: number | null }[]
    unreplayedSpool?: { segments: number; bytes: number; approxCount: number; from?: number | null; to?: number | null } | null
    lossWindows?: number
    lossOldestFrom?: number | null
    unreleasedMomentary?: number
    verifiedCommands?: number
  } | null
  alarmWebhook?: {
    enabled: boolean
    sent: number
    suppressed: number
    failed: number
    dropped: number
    lastError: string | null
  }
  alarmNotifications?: {
    sent: number
    failed: number
    dropped: number
    lastError: string | null
    pending: number
    finalFailed: number
  } | null
}

export interface ImportResult {
  created: number
  updated: number
  skipped: number
  conflicts?: number
  errors: string[]
}

export interface ImportIssue {
  row: number
  field: string
  message: string
  code?: string | null
}

export interface TagImportFieldChange {
  field: string
  before?: string | null
  after?: string | null
  meaningChange?: boolean
  readOnlyToWritable?: boolean
}

export interface TagImportChange {
  row: number
  device: string
  name: string
  action: string
  fields: TagImportFieldChange[]
}

export interface TagImportDeviceChange {
  row: number
  device: string
  field: string
  before?: string | null
  after?: string | null
}

export interface TagImportRangeImpact {
  tagName: string
  category: string
  name: string
  detail: string
  value?: number | null
}

export interface TagImportSample {
  row: number
  device: string
  name: string
  dataType: string
  unit?: string | null
  rawValue: string
  convertedValue: string
  writeBack: string
  writeBackOk: boolean
}

export interface ExcelImportPreview {
  id: string
  created: number
  updated: number
  skipped: number
  conflicts: number
  errors: string[]
  warnings: string[]
  canApply: boolean
  expiresAt: string
  issues?: ImportIssue[]
  changes?: TagImportChange[]
  deviceChanges?: TagImportDeviceChange[]
  impacts?: TagImportRangeImpact[]
  samples?: TagImportSample[]
}

export interface Paged<T> {
  total: number
  page: number
  pageSize: number
  items: T[]
}

export type AssetStatus = NonNullable<ApiSchema['AssetStatus']>
export type WorkOrderType = NonNullable<ApiSchema['WorkOrderType']>
export type WorkOrderPriority = NonNullable<ApiSchema['WorkOrderPriority']>
export type WorkOrderStatus = NonNullable<ApiSchema['WorkOrderStatus']>
export type SparePartMovementType = NonNullable<ApiSchema['SparePartMovementType']>

export interface Asset {
  id: number
  code: string
  name: string
  category: string
  model: string
  manufacturer: string
  serialNumber: string
  location: string
  areaId: number
  deviceId: number | null
  status: AssetStatus
  commissionedTs: number | null
  warrantyUntilTs: number | null
  description: string
  enabled: boolean
  createdTs: number
  updatedTs: number
  updatedBy: string
}

export type AssetInput = Omit<Asset, 'id' | 'createdTs' | 'updatedTs' | 'updatedBy'> & { statusReason?: string }

export interface MaintenanceWorkOrder {
  id: number
  number: string
  title: string
  assetId: number | null
  deviceId: number | null
  areaId: number
  type: WorkOrderType
  priority: WorkOrderPriority
  status: WorkOrderStatus
  description: string
  assignee: string
  reporter: string
  plannedStartTs: number | null
  plannedEndTs: number | null
  startedTs: number | null
  completedTs: number | null
  downtimeMinutes: number
  resolution: string
  faultCode: string
  planId: number | null
  createdTs: number
  updatedTs: number
  updatedBy: string
}

export type WorkOrderInput = Pick<MaintenanceWorkOrder,
  'title' | 'assetId' | 'deviceId' | 'areaId' | 'type' | 'priority' | 'description' | 'assignee' | 'reporter' | 'plannedStartTs' | 'plannedEndTs' | 'planId' | 'faultCode'>

/** 按日历周期重复的保养计划：完成后推进下次到期日。 */
export interface MaintenancePlan {
  id: number
  assetId: number
  title: string
  intervalDays: number
  owner: string
  lastCompletedTs: number | null
  nextDueTs: number | null
  enabled: boolean
  createdTs: number
  updatedTs: number
  updatedBy: string
}

export type MaintenancePlanInput = Pick<MaintenancePlan, 'title' | 'intervalDays' | 'owner' | 'nextDueTs' | 'enabled'>

export interface GeneratedWorkOrder {
  orderId: number
  reused: boolean
}

export interface AssetPartUsage {
  ts: number
  partId: number
  partCode: string
  partName: string
  unit: string
  quantity: number
  orderNumber: string | null
  operator: string
  note: string
  requestNo: string | null
}

export interface WorkOrderConsumableView {
  ts: number
  partId: number
  partCode: string
  partName: string
  specification: string
  unit: string
  quantity: number
  operator: string
  note: string
  requestNo: string | null
}

export interface WorkOrderRecurrenceView {
  workOrderId: number
  number: string
  title: string
  faultCode: string
  resolution: string
  downtimeMinutes: number
  completedTs: number | null
  daysBetween: number | null
}

export interface WorkOrderCompletionReviewView {
  workOrderId: number
  number: string
  title: string
  assetId: number | null
  deviceId: number | null
  areaId: number
  type: WorkOrderType
  status: WorkOrderStatus
  priority: WorkOrderPriority
  faultCode: string
  description: string
  startedTs: number | null
  completedTs: number | null
  downtimeMinutes: number
  elapsedMinutes: number | null
  reason: string
  resolution: string
  assignee: string
  reporter: string
  consumables: WorkOrderConsumableView[]
  isRecurrence: boolean
  recurrenceCount: number
  previousOrders: WorkOrderRecurrenceView[]
}

export interface AssetMaintenanceView {
  openOrders: MaintenanceWorkOrder[]
  recentOrders: MaintenanceWorkOrder[]
  partUsages: AssetPartUsage[]
  plans: MaintenancePlan[]
}

export interface SparePart {
  id: number
  code: string
  name: string
  specification: string
  unit: string
  stock: number
  minStock: number
  location: string
  supplier: string
  unitPrice: number | null
  description: string
  enabled: boolean
  createdTs: number
  updatedTs: number
}

export type SparePartInput = Omit<SparePart, 'id' | 'createdTs' | 'updatedTs'> & { stockReason?: string }

export interface SparePartMovement {
  id: number
  partId: number
  type: SparePartMovementType
  quantity: number
  balanceAfter: number
  workOrderId: number | null
  operator: string
  note: string
  requestNo: string | null
  ts: number
}

export type SpcChartType = NonNullable<ApiSchema['SpcChartType']>
export type SpcSamplingMode = 'Timer' | 'PerPiece' | 'PerNewSample'
export type SpcViolationRule = 'Beyond3Sigma' | 'TwoOfThreeBeyond2Sigma' | 'FourOfFiveBeyond1Sigma' | 'EightOnOneSide' | 'RangeBeyondLimit'

export interface SpcSample {
  id: number
  ts: number
  mean: number
  range: number
  subgroupSize: number
  valuesJson: string
  centerLine: number | null
  upperControlLimit: number | null
  lowerControlLimit: number | null
  rangeCenter: number | null
  rangeUpperControlLimit: number | null
  rangeLowerControlLimit: number | null
  ruleCodes: string
  cp: number | null
  cpk: number | null
  gapBefore: boolean
  rangeValid: boolean
  limitsProvisional: boolean
  ruleVersion?: number
  ruleSetHash?: string
}

export interface SpcChart {
  id: number
  name: string
  enabled: boolean
  areaId: number
  tagId: number
  tagName: string
  unit: string | null
  chartType: SpcChartType
  subgroupSize: number
  samplingMode: SpcSamplingMode
  samplingIntervalSec: number
  productId: number | null
  deviceId: number | null
  processVersion: string
  baselineSubgroups: number
  autoLimits: boolean
  centerLine: number | null
  upperControlLimit: number | null
  lowerControlLimit: number | null
  rangeCenter: number | null
  rangeUpperControlLimit: number | null
  rangeLowerControlLimit: number | null
  limitsEstablishedTs: number | null
  limitsProvisional: boolean
  specUpperLimit: number | null
  specLowerLimit: number | null
  ruleBeyond3Sigma: boolean
  ruleTwoOfThreeBeyond2Sigma: boolean
  ruleFourOfFiveBeyond1Sigma: boolean
  ruleEightOnOneSide: boolean
  ruleRangeBeyondLimit: boolean
  alarmDuringBaseline: boolean
  formalAlarmLevel: 'Info' | 'Warning' | 'Critical' | null
  description: string
  revision: number
  validSubgroups: number
  latestSample: SpcSample | null
  skipReason?: string | null
  activeRules: SpcViolationRule[]
  ruleVersion?: number
  ruleSetHash?: string
}

export interface SpcChartInput {
  name: string
  enabled: boolean
  areaId: number
  tagId: number
  chartType: SpcChartType
  subgroupSize: number
  samplingMode?: SpcSamplingMode
  samplingIntervalSec: number
  productId?: number | null
  deviceId?: number | null
  processVersion?: string
  baselineSubgroups: number
  autoLimits: boolean
  centerLine: number | null
  upperControlLimit: number | null
  lowerControlLimit: number | null
  specUpperLimit: number | null
  specLowerLimit: number | null
  ruleBeyond3Sigma: boolean
  ruleTwoOfThreeBeyond2Sigma: boolean
  ruleFourOfFiveBeyond1Sigma: boolean
  ruleEightOnOneSide: boolean
  ruleRangeBeyondLimit: boolean
  description: string
  revision: number
  alarmDuringBaseline?: boolean
  formalAlarmLevel?: 'Info' | 'Warning' | 'Critical' | null
}

export interface SpcBaseline {
  id: number
  chartId: number
  revision: number
  productId: number | null
  deviceId: number | null
  processVersion: string
  establishedTs: number
  subgroupCount: number
  centerLine: number
  upperControlLimit: number
  lowerControlLimit: number
  rangeCenter: number | null
  rangeUpperControlLimit: number | null
  rangeLowerControlLimit: number | null
  sigmaWithin: number
}

export interface SpcViolation {
  id: number
  chartId: number
  sampleId: number
  rule: SpcViolationRule
  ts: number
  alarmEventId: number | null
  recoveredTs: number | null
  message: string
  isProvisional: boolean
}

export type QualityResult = NonNullable<ApiSchema['QualityResult']>

export type QualityMatchStatus = 'None' | 'Unique' | 'Ambiguous'
export type QualityMatchSource = 'Manual' | 'Scan' | 'ScanFallback'
export type QualityDispositionState = 'Pending' | 'Rework' | 'Scrap' | 'Recheck' | 'Closed'
export type QualityDispositionAction = 'None' | 'Rework' | 'Scrap'
export type QualityStandardState = 'Draft' | 'Active' | 'Retired'

export interface ProductionProductItem {
  id: number
  name: string
  code: string | null
  areaId: number | null
  idealCycleSec: number
  ratedUnitsPerHour: number | null
  description: string | null
}

export interface ProcessUnitItem {
  id: number
  areaId: number
  name: string
  description: string | null
  equipmentModules: string[]
}

export interface QualitySnCandidate {
  source: string
  bindingId: number | null
  sn: string
  batchNo: string
  product: string
  productId: number | null
  areaId: number
  deviceId: number | null
  processUnitId: number | null
  ts: number
}

export interface QualitySnMatch {
  status: QualityMatchStatus
  candidates: QualitySnCandidate[]
}

export interface QualitySnBinding {
  id: number
  sn: string
  batchNo: string
  product: string
  productId: number | null
  areaId: number
  deviceId: number | null
  processUnitId: number | null
  active: boolean
  source: string
  createdBy: string
  createdTs: number
  updatedTs: number
}

export interface QualitySnBindingInput {
  sn: string
  batchNo: string
  product: string
  productId: number | null
  areaId: number
  deviceId: number | null
  processUnitId: number | null
  active: boolean
  source: string
}

export interface QualityInspectionItem {
  id: number
  standardItemId: number | null
  tagId: number | null
  seq: number
  name: string
  unit: string
  nominal: number | null
  lowerTolerance: number | null
  upperTolerance: number | null
  measuredValue: number | null
  passed: boolean
  note: string
  required: boolean
  measured: boolean
  instrument: string
  rawReading: number | null
}

export interface QualityInspectionItemInput {
  standardItemId: number | null
  name?: string
  unit?: string
  nominal?: number | null
  lowerTolerance?: number | null
  upperTolerance?: number | null
  measuredValue: number | null
  note?: string
  seq?: number
  instrument?: string | null
  rawReading?: number | null
}

export interface QualityDispositionEvent {
  id: number
  ts: number
  user: string
  action: string
  fromStatus: QualityDispositionState
  toStatus: QualityDispositionState
  basis: string
  note: string
}

export interface QualityDisposition {
  id: number
  inspectionId: number
  round: number
  status: QualityDispositionState
  method: QualityDispositionAction
  owner: string
  basis: string
  openedTs: number
  openedBy: string
  dueTs: number | null
  decidedTs: number | null
  decidedBy: string
  closedTs: number | null
  closedBy: string
  closeNote: string
  recheckInspectionId: number | null
  updatedTs: number
  events: QualityDispositionEvent[]
}

export interface QualityDispositionSummary {
  id: number
  inspectionId: number
  round: number
  sn: string
  batchNo: string
  product: string
  areaId: number
  inspectionResult: QualityResult
  status: QualityDispositionState
  method: QualityDispositionAction
  owner: string
  basis: string
  openedTs: number
  dueTs: number | null
  closedTs: number | null
}

export interface QualityStandardItem {
  id: number
  seq: number
  name: string
  unit: string
  nominal: number | null
  lowerTolerance: number | null
  upperTolerance: number | null
  required: boolean
  method: string | null
  tagId: number | null
  description: string | null
}

export interface QualityStandard {
  id: number
  name: string
  productId: number
  productName: string | null
  processUnitId: number
  processUnitName: string | null
  version: number
  status: QualityStandardState
  effectiveFrom: number | null
  effectiveTo: number | null
  description: string
  revision: number
  updatedTs: number
  updatedBy: string
  items: QualityStandardItem[]
}

export interface QualityStandardItemInput {
  id: number | null
  seq: number
  name: string
  unit: string
  nominal: number | null
  lowerTolerance: number | null
  upperTolerance: number | null
  required: boolean
  method: string
  tagId: number | null
  description: string
}

export interface QualityStandardInput {
  name: string
  productId: number
  processUnitId: number
  description: string
  revision: number | null
  items: QualityStandardItemInput[]
}

export interface QualityDefectCode {
  id: number
  code: string
  name: string
  category: string
  enabled: boolean
  description: string
}

export type QualityDefectCodeInput = Omit<QualityDefectCode, 'id'>

export interface QualityInspection {
  id: number
  sn: string
  batchNo: string
  product: string
  areaId: number
  deviceId: number | null
  tagId: number | null
  result: QualityResult
  defectCodeId: number | null
  defectCode: string | null
  defectName: string | null
  defectCategory: string | null
  inspector: string
  ts: number
  note: string
  createdBy: string
  deviceName: string | null
  tagName: string | null
  createdTs: number
  updatedTs: number
  updatedBy: string
  amendmentReason?: string
  deletedTs?: number | null
  deletedBy?: string | null
  deleteReason?: string | null
  version: number
  recheckOfId: number | null
  productId: number | null
  productName: string | null
  processUnitId: number | null
  processUnitName: string | null
  standardId: number | null
  standardVersion: number | null
  matchSource: QualityMatchSource
  snBindingId: number | null
  dispositionStatus: QualityDispositionState | null
  dispositionId: number | null
  items: QualityInspectionItem[]
  instrument: string
  standardName: string | null
}

export interface QualityRevision {
  id: number
  inspectionId: number
  ts: number
  user: string
  reason: string
  action: string
  beforeJson?: string | null
  afterJson?: string | null
}

export interface QualityInspectionInput {
  sn: string
  batchNo: string
  product: string
  areaId: number
  deviceId: number | null
  tagId: number | null
  result: QualityResult
  defectCodeId: number | null
  inspector: string
  ts: number | null
  note: string
  amendmentReason?: string
  expectedVersion?: number
  productId?: number | null
  processUnitId?: number | null
  standardId?: number | null
  standardVersion?: number | null
  matchSource?: QualityMatchSource
  snBindingId?: number | null
  recheckOfId?: number | null
  items?: QualityInspectionItemInput[]
  instrument?: string | null
  rawReading?: number | null
}

export interface QualityInspectionPage {
  total: number
  page: number
  pageSize: number
  items: QualityInspection[]
}

export interface QualityDayPoint {
  date: string
  total: number
  passed: number
  failed: number
  rework: number
  scrap: number
  yield: number | null
  startTs: number
  endTs: number
}

export interface QualityDefectPoint {
  defectCodeId: number | null
  code: string
  name: string
  category: string
  count: number
  uniqueUnits: number
}

export interface QualityAreaPoint {
  areaId: number
  areaName: string
  total: number
  passed: number
  failed: number
  yield: number | null
}

export interface QualityDevicePoint {
  deviceId: number
  deviceName: string
  total: number
  passed: number
  failed: number
  yield: number | null
}

export interface QualityProcessUnitPoint {
  processUnitId: number
  processUnitName: string
  total: number
  passed: number
  failed: number
  yield: number | null
}

export interface QualitySummary {
  total: number
  passed: number
  failed: number
  rework: number
  scrap: number
  yield: number | null
  firstPassYield: number | null
  finalYield: number | null
  scrapRate: number | null
  reworkRate: number | null
  defectRate: number | null
  pendingDispositions: number
  overdueDispositions: number
  openDispositionsAll: number
  overdueDispositionsAll: number
  firstPassPassed: number
  firstPassTotal: number
  finalProductPassed: number
  finalProductSettled: number
  finalProductYield: number | null
  pendingUnits: number
  fromTs: number
  toTs: number
  byDay: QualityDayPoint[]
  byDefect: QualityDefectPoint[]
  byArea: QualityAreaPoint[]
  byDevice: QualityDevicePoint[]
  byProcessUnit: QualityProcessUnitPoint[]
  productionUnits: number
  firstPassFailed: number
  finalProductFailed: number
}

export interface QualityTraceEvent {
  kind: string
  ts: number
  title: string
  inspectionId: number | null
  dispositionId: number | null
  result: string | null
  note: string | null
  actor: string | null
  standardId: number | null
  standardVersion: number | null
  standardName: string | null
  items: QualityInspectionItem[] | null
}

export interface QualitySnTrace {
  sn: string
  product: string | null
  batchNo: string | null
  finalStatus: 'Released' | 'Rejected' | 'Pending'
  firstPassed: boolean
  firstPassCount: number
  recheckCount: number
  dispositionCount: number
  timeline: QualityTraceEvent[]
  inspections: QualityInspection[]
  dispositions: QualityDisposition[]
}

export interface QualityRecipeContext {
  batchNo: string
  recipeName: string
  recipeVersion: number
  status: string
  startedTs: number | null
  endedTs: number | null
}

export interface QualityAlarmContext {
  id: number
  message: string
  level: AlarmLevel
  category: string
  startTs: number
  endTs: number | null
  state: string
}

export interface QualityInspectionContext {
  inspectionId: number
  sn: string
  ts: number
  processUnitId: number | null
  processUnitName: string | null
  defectCode: string | null
  defectName: string | null
  recipe: QualityRecipeContext | null
  alarms: QualityAlarmContext[]
  trendTagId: number | null
  trendFrom: number
  trendTo: number
}
