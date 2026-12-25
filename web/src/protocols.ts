import { shallowRef } from 'vue'
import { tr } from './i18n'
import { http } from './api/http'

// 文本地址协议的设备参数表单、默认端口与地址语法提示。
// 元数据以后端 IProtocolSpec / GET /api/protocols 为唯一来源，此处只做本地化与缓存。
export interface ProtocolField {
  key: string
  label: string
  type: 'text' | 'number' | 'select' | 'bool' | 'textarea'
  default: string | number | boolean
  options?: string[]
  min?: number
  max?: number
  placeholder?: string
  help?: string
  locked?: boolean
  /** 依赖的驱动能力（subscription/timestamp）；驱动未声明该能力时前端隐藏此字段。 */
  capability?: string
}

export interface ProtocolDef {
  value: string
  label: string
  defaultPort: number
  hostPort: boolean
  credentials: boolean
  fields: ProtocolField[]
  addressPlaceholder: string
  addressHelp: string
  notice?: string
}

export interface ProtocolFieldDto {
  key: string
  type: ProtocolField['type']
  default: string | number | boolean
  labelKey?: string | null
  label?: string | null
  options?: string[] | null
  min?: number | null
  max?: number | null
  placeholderKey?: string | null
  placeholder?: string | null
  helpKey?: string | null
  help?: string | null
  locked?: boolean
  capability?: string | null
}

export interface ProtocolCatalogItem {
  value: string
  label?: string | null
  labelKey?: string | null
  defaultPort: number
  hostPort: boolean
  credentials: boolean
  fields: ProtocolFieldDto[]
  addressPlaceholder: string
  addressPlaceholderKey?: string | null
  addressHelpKey?: string | null
  noticeKey?: string | null
}

function text(key?: string | null, fallback?: string | null): string {
  if (key) return tr(key)
  return fallback ?? ''
}

export function localizeProtocol(item: ProtocolCatalogItem): ProtocolDef {
  return {
    value: item.value,
    label: text(item.labelKey, item.label) || item.value,
    defaultPort: item.defaultPort,
    hostPort: item.hostPort,
    credentials: item.credentials,
    fields: item.fields.map(field => ({
      key: field.key,
      label: text(field.labelKey, field.label) || field.key,
      type: field.type,
      default: field.default,
      options: field.options ?? undefined,
      min: field.min ?? undefined,
      max: field.max ?? undefined,
      placeholder: text(field.placeholderKey, field.placeholder) || undefined,
      help: text(field.helpKey, field.help) || undefined,
      locked: field.locked || undefined,
      capability: field.capability || undefined
    })),
    addressPlaceholder: text(item.addressPlaceholderKey, item.addressPlaceholder),
    addressHelp: text(item.addressHelpKey),
    notice: text(item.noticeKey) || undefined
  }
}

/** 驱动能力矩阵：前端据此动态显示配置项，后端配置校验使用同一份声明。 */
export interface DriverCapabilities {
  supportsBatchRead: boolean
  supportsBatchWrite: boolean
  supportsSubscription: boolean
  supportsTimestamp: boolean
  supportsQualityCode: boolean
  supportsReconnect: boolean
  supportsSimulation: boolean
  supportsDiagnostics: boolean
  /** 最大可寻址地址（含）；0 表示文本地址或不限。 */
  maxAddressRange: number
  /** 单次批量事务最大测点数。 */
  maxBatchPoints: number
  /** 推荐扫描周期（毫秒）。 */
  recommendedScanPeriodMs: number
  maxReadRegisters: number
  maxReadBits: number
  maxReadBytes: number
  maxReadBlocks: number
  maxReadTags: number
  supportsText: boolean
  supportsImmediateRead: boolean
  readBackDelayMs: number
  supportedPlatforms: string[]
  connectTimeoutMs?: number
  readTimeoutMs?: number
  writeTimeoutMs?: number
  maxConcurrency?: number
  maxBatchSize?: number
  supportedDataTypes?: string[]
  supportedByteOrders?: string[]
  reconnect?: {
    enabled: boolean
    maxAttempts: number
    initialDelayMs: number
    maxDelayMs: number
    backoffFactor: number
    stableResetMs: number
  }
}

/** 协议能力三级状态：支持组态 / 已装驱动 / 已联机验证，并携带驱动能力矩阵（GET /api/protocols/capabilities）。 */
export interface ProtocolCapability {
  protocol: string
  configurable: boolean
  driverInstalled: boolean
  driverName?: string | null
  driverSource?: string | null
  driverVersion?: string | null
  onlineVerified: boolean
  deviceCount: number
  verifiedDeviceCount: number
  lastVerifiedTs?: number | null
  capabilities?: DriverCapabilities | null
}

/** 响应式目录：登录后由 ensureProtocolCatalog 填充。模板中自动解包。 */
export const textProtocols = shallowRef<ProtocolDef[]>([])

let pending: Promise<void> | null = null
let loaded = false
// Session-local only: do not persist metadata across users or deployments.
export const protocolCatalogError = shallowRef(false)
export const protocolCatalogLoading = shallowRef(false)
let generation = 0

/** 协议能力快照（含在线验证，随设备轮询变化，刷新设备页时重新拉取）。 */
export const protocolCapabilities = shallowRef<ProtocolCapability[]>([])
export const protocolCapabilityLoading = shallowRef(false)
export const protocolCapabilityError = shallowRef(false)
export function resetProtocolCapabilities(): void {
  protocolCapabilities.value = []
  protocolCapabilityLoading.value = false
  protocolCapabilityError.value = false
}

export async function refreshProtocolCapabilities(): Promise<void> {
  protocolCapabilityLoading.value = true
  try {
    const { data } = await http.get<ProtocolCapability[]>('/protocols/capabilities')
    if (!Array.isArray(data)) throw new Error('Invalid protocol capabilities')
    protocolCapabilities.value = data
    protocolCapabilityError.value = false
  } catch (error) {
    protocolCapabilityError.value = true
    throw error
  } finally {
    protocolCapabilityLoading.value = false
  }
}

export function protocolCapability(protocol?: string): ProtocolCapability | undefined {
  return protocolCapabilities.value.find(x => x.protocol === protocol)
}

/** 当前有效驱动的能力矩阵；能力快照尚未加载或后端为旧版本时返回 undefined（界面按“未知则保留”处理）。 */
export function protocolCapabilitiesOf(protocol?: string): DriverCapabilities | undefined {
  return protocolCapability(protocol)?.capabilities ?? undefined
}

/** 协议字段是否受当前驱动能力支持：未声明能力依赖、能力未知或驱动支持时为 true。 */
export function fieldSupportedByCapabilities(field: ProtocolField, capabilities?: DriverCapabilities): boolean {
  if (!field.capability) return true
  if (!capabilities) return true
  if (field.capability === 'subscription') return capabilities.supportsSubscription
  if (field.capability === 'timestamp') return capabilities.supportsTimestamp
  return true
}

/** 只保留当前驱动能力支持的协议字段。 */
export function visibleProtocolFields(def?: ProtocolDef, capabilities?: DriverCapabilities): ProtocolField[] {
  if (!def) return []
  return def.fields.filter(field => fieldSupportedByCapabilities(field, capabilities))
}

/** 保存前裁掉依赖当前驱动不支持能力的字段，避免把界面上已隐藏的默认值写给后端。 */
export function pruneUnsupportedOptions(
  def: ProtocolDef | undefined,
  values: Record<string, string | number | boolean>,
  capabilities?: DriverCapabilities
): Record<string, string | number | boolean> {
  if (!def || !capabilities) return values
  const unsupported = new Set(def.fields.filter(field => !fieldSupportedByCapabilities(field, capabilities)).map(field => field.key))
  if (unsupported.size === 0) return values
  return Object.fromEntries(Object.entries(values).filter(([key]) => !unsupported.has(key)))
}

export function resetProtocolCatalog(): void {
  generation++
  loaded = false
  pending = null
  textProtocols.value = []
  protocolCatalogError.value = false
  protocolCatalogLoading.value = false
  resetProtocolCapabilities()
}

export async function ensureProtocolCatalog(): Promise<void> {
  if (loaded) return
  if (!pending) {
    const requestGeneration = generation
    protocolCatalogLoading.value = true
    pending = (async () => {
      const { data } = await http.get<ProtocolCatalogItem[]>('/protocols')
      if (!Array.isArray(data) || data.length === 0) throw new Error('Empty protocol catalog')
      const catalog = data.map(localizeProtocol)
      if (requestGeneration !== generation) return
      textProtocols.value = catalog
      protocolCatalogError.value = false
      loaded = true
    })().catch(error => {
      if (requestGeneration === generation) {
        protocolCatalogError.value = true
        pending = null
      }
      throw error
    }).finally(() => {
      if (requestGeneration === generation) protocolCatalogLoading.value = false
    })
  }
  await pending
}

export function protocolDef(protocol?: string): ProtocolDef | undefined {
  return textProtocols.value.find(x => x.value === protocol)
}

export function protocolLabel(protocol: string): string {
  if (protocol === 'ModbusTcp') return 'Modbus TCP'
  if (protocol === 'ModbusRtu') return tr('devicesView.modbusRtuSerial')
  if (protocol === 'ModbusAscii') return 'Modbus ASCII'
  if (protocol === 'ModbusRtuOverTcp') return 'Modbus RTU over TCP'
  if (protocol === 'SiemensS7') return 'Siemens S7'
  if (protocol === 'OpcUa') return 'OPC UA'
  if (protocol === 'Inovance') return tr('protocols.inovanceLabel')
  if (protocol === 'Xinje') return tr('protocols.xinjeLabel')
  if (protocol === 'Delta') return tr('protocols.deltaLabel')
  if (protocol === 'Keyence') return tr('protocols.keyenceLabel')
  return protocolDef(protocol)?.label ?? protocol
}

export function isTextProtocol(protocol?: string): boolean { return protocolDef(protocol) !== undefined }

export function defaultOptions(def: ProtocolDef): Record<string, string | number | boolean> {
  // A numeric sentinel below the valid range means "must be explicitly entered".
  // Omit it, so Element Plus renders an empty input and JSON cannot silently send 0.
  return Object.fromEntries(def.fields.filter(f => !(f.type === 'number' && typeof f.default === 'number' && f.min != null && f.default < f.min)).map(f => [f.key, f.default]))
}

/** 解析已保存的协议参数 JSON，缺失字段补默认值，未知字段保留。 */
export function parseOptions(def: ProtocolDef | undefined, json: string | undefined): Record<string, string | number | boolean> {
  if (!def) return {}
  let saved: Record<string, string | number | boolean> = {}
  try { saved = json ? JSON.parse(json) : {} } catch { saved = {} }
  return { ...defaultOptions(def), ...saved }
}

/** Numeric metadata with an out-of-range default requires an explicit, finite input. */
export function protocolOptionsComplete(def: ProtocolDef | undefined, values: Record<string, string | number | boolean>): boolean {
  return !def || def.fields.every(f => {
    if (f.type !== 'number' || typeof f.default !== 'number' || f.min == null || f.default >= f.min) return true
    const value = values[f.key]
    return typeof value === 'number' && Number.isInteger(value) && value >= f.min && (f.max == null || value <= f.max)
  })
}
