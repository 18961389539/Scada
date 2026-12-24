import { beforeEach, describe, expect, it, vi } from 'vitest'
const { get } = vi.hoisted(() => ({ get: vi.fn() }))
vi.mock('./api/http', () => ({ http: { get } }))
vi.mock('./i18n', () => ({ tr: (key: string) => key }))
import { defaultOptions, ensureProtocolCatalog, parseOptions, protocolOptionsComplete, protocolCatalogError, protocolCapabilities, protocolCapability, protocolCapabilitiesOf, protocolCapabilityError, refreshProtocolCapabilities, resetProtocolCatalog, textProtocols, visibleProtocolFields, pruneUnsupportedOptions, type DriverCapabilities, type ProtocolDef } from './protocols'
const catalog = [{ value: 'BacnetIp', defaultPort: 47808, hostPort: true, credentials: false, fields: [{ key: 'deviceInstance', type: 'number' as const, default: -1, min: 0, max: 4194302 }], addressPlaceholder: '' }]
beforeEach(() => { resetProtocolCatalog(); get.mockReset() })
describe('protocol catalog recovery', () => {
  it('makes failure visible, then retries to a complete catalog', async () => {
    get.mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce({ data: catalog })
    await expect(ensureProtocolCatalog()).rejects.toThrow('offline')
    expect(protocolCatalogError.value).toBe(true)
    expect(textProtocols.value).toEqual([])
    await ensureProtocolCatalog()
    expect(protocolCatalogError.value).toBe(false)
    expect(textProtocols.value[0]?.value).toBe('BacnetIp')
  })
  it('rejects empty success responses instead of enabling incomplete forms', async () => {
    get.mockResolvedValueOnce({ data: [] })
    await expect(ensureProtocolCatalog()).rejects.toThrow('Empty protocol catalog')
    expect(protocolCatalogError.value).toBe(true)
  })
  it('does not accept a response from a previous session', async () => {
    let resolve!: (value: { data: typeof catalog }) => void
    get.mockReturnValueOnce(new Promise(r => { resolve = r }))
    const pending = ensureProtocolCatalog()
    resetProtocolCatalog()
    resolve({ data: catalog }); await pending
    expect(textProtocols.value).toEqual([])
  })
  it('leaves required instance blank, preserving an explicit zero', async () => {
    get.mockResolvedValueOnce({ data: catalog }); await ensureProtocolCatalog()
    const def = textProtocols.value[0]!
    expect(defaultOptions(def)).not.toHaveProperty('deviceInstance')
    expect(protocolOptionsComplete(def, {})).toBe(false)
    expect(protocolOptionsComplete(def, { deviceInstance: 0 })).toBe(true)
    expect(protocolOptionsComplete(def, { deviceInstance: 0.5 })).toBe(false)
    expect(parseOptions(def, '{"deviceInstance":0}').deviceInstance).toBe(0)
  })
})

describe('protocol capability levels', () => {
  const matrix: DriverCapabilities = {
    supportsBatchRead: true, supportsBatchWrite: false, supportsSubscription: false, supportsTimestamp: false,
    supportsQualityCode: false, supportsReconnect: true, supportsSimulation: true, supportsDiagnostics: true,
    maxAddressRange: 65535, maxBatchPoints: 125, recommendedScanPeriodMs: 1000,
    maxReadRegisters: 125, maxReadBits: 2000, maxReadBytes: 0, maxReadBlocks: 0, maxReadTags: 256,
    supportsText: true, supportsImmediateRead: true, readBackDelayMs: 100, supportedPlatforms: []
  }
  const capabilities = [
    { protocol: 'ModbusTcp', configurable: true, driverInstalled: true, driverName: 'ModbusTcp', driverSource: 'builtin', onlineVerified: true, deviceCount: 2, verifiedDeviceCount: 1, lastVerifiedTs: 1700000000000, capabilities: matrix },
    { protocol: 'Iec61850', configurable: true, driverInstalled: false, onlineVerified: false, deviceCount: 0, verifiedDeviceCount: 0 }
  ]
  it('refreshes and exposes configurable, driverInstalled and onlineVerified per protocol', async () => {
    get.mockResolvedValueOnce({ data: capabilities })
    await refreshProtocolCapabilities()
    expect(protocolCapabilityError.value).toBe(false)
    expect(protocolCapability('ModbusTcp')?.onlineVerified).toBe(true)
    expect(protocolCapability('Iec61850')?.driverInstalled).toBe(false)
  })
  it('surfaces capability fetch failures instead of claiming readiness', async () => {
    get.mockRejectedValueOnce(new Error('offline'))
    await expect(refreshProtocolCapabilities()).rejects.toThrow('offline')
    expect(protocolCapabilityError.value).toBe(true)
    expect(protocolCapabilities.value).toEqual([])
  })
  it('clears capabilities on session reset', async () => {
    get.mockResolvedValueOnce({ data: capabilities })
    await refreshProtocolCapabilities()
    resetProtocolCatalog()
    expect(protocolCapabilities.value).toEqual([])
  })
  it('exposes the driver capability matrix from the capability snapshot', async () => {
    get.mockResolvedValueOnce({ data: capabilities })
    await refreshProtocolCapabilities()
    expect(protocolCapabilitiesOf('ModbusTcp')).toEqual(matrix)
    expect(protocolCapabilitiesOf('Iec61850')).toBeUndefined()
  })
})

describe('capability-driven protocol fields', () => {
  const matrix: DriverCapabilities = {
    supportsBatchRead: false, supportsBatchWrite: false, supportsSubscription: false, supportsTimestamp: true,
    supportsQualityCode: false, supportsReconnect: true, supportsSimulation: false, supportsDiagnostics: false,
    maxAddressRange: 65535, maxBatchPoints: 64, recommendedScanPeriodMs: 500,
    maxReadRegisters: 0, maxReadBits: 0, maxReadBytes: 0, maxReadBlocks: 0, maxReadTags: 256,
    supportsText: false, supportsImmediateRead: false, readBackDelayMs: 0, supportedPlatforms: []
  }
  const def: ProtocolDef = {
    value: 'BacnetIp', label: 'BACnet/IP', defaultPort: 47808, hostPort: true, credentials: false,
    addressPlaceholder: '', addressHelp: '',
    fields: [
      { key: 'deviceInstance', label: 'instance', type: 'number', default: -1, min: 0 },
      { key: 'useCov', label: 'COV', type: 'bool', default: false, capability: 'subscription' },
      { key: 'deviceTimeUtc', label: 'UTC', type: 'bool', default: true, capability: 'timestamp' }
    ]
  }
  it('hides and prunes fields whose capability the driver does not declare', () => {
    expect(visibleProtocolFields(def, matrix).map(f => f.key)).toEqual(['deviceInstance', 'deviceTimeUtc'])
    const raw = { deviceInstance: 1, useCov: true, deviceTimeUtc: true }
    expect(pruneUnsupportedOptions(def, raw, matrix)).toEqual({ deviceInstance: 1, deviceTimeUtc: true })
    // helper 不修改调用方原对象
    expect(raw.useCov).toBe(true)
  })
  it('keeps fields and options when capability snapshot is unavailable', () => {
    expect(visibleProtocolFields(def, undefined).map(f => f.key)).toEqual(['deviceInstance', 'useCov', 'deviceTimeUtc'])
    expect(pruneUnsupportedOptions(def, { useCov: true }, undefined)).toEqual({ useCov: true })
  })
  it('localizes capability dependency metadata from the protocol catalog', async () => {
    get.mockResolvedValueOnce({ data: [{ value: 'BacnetIp', defaultPort: 47808, hostPort: true, credentials: false, fields: [{ key: 'useCov', type: 'bool', default: false, capability: 'subscription' }], addressPlaceholder: '' }] })
    await ensureProtocolCatalog()
    expect(textProtocols.value[0]?.fields[0]?.capability).toBe('subscription')
  })
})
