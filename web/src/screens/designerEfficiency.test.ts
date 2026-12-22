import { describe, expect, it } from 'vitest'
import { cleanNode, createNode, EditHistory, emptyDocument, expandNodes, type LibraryItem, type ScreenDocument, type ScreenNode } from './model'
import { snapMove } from './designerSnap'
import { adaptDocument, adaptNode, planResolutionAdapt, RESOLUTION_PRESETS } from './resolutionAdapter'
import { applyTagReplace, buildTagMapping, localTagName, planTagReplace } from './tagBatchReplace'
import { analyzeScreenPerformance, averageRefreshMs } from './perfAnalysis'
import { boundTagIds, simulateScreenValues, simulateTagValue } from './offlineSimulation'
import { generateTemplateInstances, rowComplete, suggestInstanceRows } from './deviceTemplates'
import { missingInstanceParams, substituteTextParams, templateParameters, textParamKeys } from './templateParams'
import type { Device, Tag } from '../types'

const node = (overrides: Partial<ScreenNode> = {}): ScreenNode => ({ ...createNode('rectangle'), ...overrides })
const doc = (nodes: ScreenNode[], width = 1000, height = 600): ScreenDocument => ({ ...emptyDocument(), width, height, nodes })

const motorTemplate = (): Pick<LibraryItem, 'key' | 'name' | 'width' | 'height' | 'placeholders' | 'document'> => ({
  key: 'motor', name: '电机', width: 160, height: 120,
  placeholders: ['RunTag', 'StopTag', 'FaultTag', 'SpeedTag', 'CurrentTag'],
  document: doc([
    node({ id: 'id', type: 'text', text: '${DeviceId}', x: 0, y: 0, width: 160, height: 20 }),
    node({ id: 'name', type: 'text', text: '${MotorName}', x: 0, y: 20, width: 160, height: 20 }),
    node({ id: 'run', type: 'value', bind: 'RunTag', text: 'Run', x: 0, y: 40, width: 80, height: 30 }),
    node({ id: 'stop', type: 'value', bind: 'StopTag', text: 'Stop', x: 80, y: 40, width: 80, height: 30 }),
    node({ id: 'fault', type: 'value', bind: 'FaultTag', text: 'Fault', x: 0, y: 70, width: 80, height: 30 }),
    node({ id: 'speed', type: 'value', bind: 'SpeedTag', text: 'Speed', x: 80, y: 70, width: 80, height: 30 }),
    node({ id: 'current', type: 'value', bind: 'CurrentTag', text: 'Current', x: 0, y: 90, width: 160, height: 30 })
  ])
})
const libraryItem = (template = motorTemplate()): LibraryItem => ({
  id: 1, kind: 'template', category: '设备', svg: null, revision: 1, updatedTs: 0, updatedBy: 'tester',
  ...template, document: template.document ?? null
})

const tag = (id: number, name: string, deviceId: number | null, overrides: Partial<Tag> = {}): Tag => ({
  id, name, deviceId, kind: 'Physical', expression: '', calculationEnabled: false, calculationIntervalMs: 1000, inputMaxAgeMs: 1000,
  calculationRevision: 0, area: 'HoldingRegister', address: 0, dbNumber: 0, bitOffset: 0, nodeId: '', dataType: 'Double', textLength: 0,
  scale: 1, offset: 0, unit: '', writable: true, archiveMode: 'None', deadband: 0, archivePeriodSec: 60, ...overrides
})
const device = (id: number, name: string, stationNumber: number): Device => ({
  id, gatewayId: null, channelId: null, areaId: 1, name, protocol: 'ModbusTcp', host: '', port: 502, stationNumber,
  byteOrder: 'ABCD', pollIntervalMs: 1000, timeoutMs: 1000, enabled: true, serialPort: '', baudRate: 9600, dataBits: 8,
  parity: 'None', stopBits: 'One', cpu: 'S71500', rack: 0, slot: 1, opcEndpointUrl: '', opcSecurityMode: 'None',
  opcSecurityPolicy: 'None', opcUserName: '', hasOpcPassword: false, simulationEnabled: false, simulationOptions: ''
} as Device)

describe('designer alignment snapping', () => {
  it('snaps edges and centers within threshold with zero final error', () => {
    const moving = [node({ id: 'm', x: 110, y: 100, width: 100, height: 50 })]
    const fixed = [node({ id: 'f', x: 300, y: 200, width: 100, height: 50 })]
    const edge = snapMove(moving, fixed, { width: 1000, height: 600 }, 187, 0, 6)
    expect(edge.dx).toBe(190)
    expect(Math.abs((110 + edge.dx) - 300)).toBeLessThanOrEqual(1)

    const custom = [node({ id: 'm', x: 110, y: 100, width: 80, height: 50 })]
    const center = snapMove(custom, fixed, { width: 1000, height: 600 }, 197, 60, 6)
    expect(Math.abs((110 + center.dx + 40) - 350)).toBeLessThanOrEqual(1)
    // 远离目标时不吸附
    expect(snapMove(moving, fixed, { width: 1000, height: 600 }, 20, 0, 6).dx).toBe(20)
  })

  it('snaps equal spacing between two neighbors and reports guides', () => {
    const moving = [node({ id: 'm', x: 300, y: 100, width: 100, height: 50 })]
    const fixed = [node({ id: 'a', x: 0, y: 100, width: 100, height: 50 }), node({ id: 'b', x: 220, y: 100, width: 100, height: 50 })]
    const result = snapMove(moving, fixed, { width: 1000, height: 600 }, -188, 0, 6)
    const left = 300 + result.dx
    const leftGap = left - 100, rightGap = 220 - (left + 100)
    expect(left).toBe(110)
    expect(Math.abs(leftGap - rightGap)).toBeLessThanOrEqual(1)
    expect(result.guides?.vertical.length).toBeGreaterThan(0)
  })

  it('snaps gaps after existing neighbors and vertical gaps', () => {
    const moving = [node({ id: 'm', x: 400, y: 100, width: 80, height: 40 })]
    const fixed = [node({ id: 'a', x: 0, y: 100, width: 100, height: 40 }), node({ id: 'b', x: 180, y: 100, width: 100, height: 40 })]
    // a 与 b 间距 80；放在 b 后保持 80 → left = 360
    const result = snapMove(moving, fixed, { width: 1000, height: 600 }, -42, 0, 6)
    expect(400 + result.dx).toBe(360)

    const vertical = snapMove([node({ id: 'v', x: 500, y: 30, width: 60, height: 40 })],
      [node({ id: 'a', x: 500, y: 0, width: 60, height: 80 }), node({ id: 'b', x: 500, y: 160, width: 60, height: 80 })],
      { width: 1000, height: 600 }, 0, 12, 6)
    // a 与 b 间距 80；放在 b 前保持 80 → top = 160 - 80 - 40 = 40
    expect(30 + vertical.dy).toBe(40)
  })
})

describe('resolution adapter', () => {
  it('keeps anchored edges exact across 1080P, 2K and 4K', () => {
    const base = doc([
      node({ id: 'left', x: 100, y: 100, width: 200, height: 100 }),
      node({ id: 'center', x: 860, y: 400, width: 200, height: 100, anchorX: 0.5 }),
      node({ id: 'right', x: 1620, y: 500, width: 200, height: 100, anchorX: 1 }),
      node({ id: 'bottom', x: 100, y: 930, width: 200, height: 100, anchorY: 1 }),
      node({ id: 'fixed', type: 'button', x: 1700, y: 950, width: 120, height: 40, anchorX: 1, anchorY: 1, scaleRule: 'fixed' })
    ], 1920, 1080)
    expect(RESOLUTION_PRESETS.map(preset => preset.key)).toEqual(['1080p', '2k', '4k'])
    for (const preset of RESOLUTION_PRESETS) {
      const adapted = adaptDocument(base, { width: preset.width, height: preset.height })
      const byId = new Map(adapted.nodes.map(item => [item.id, item]))
      expect(adapted.width).toBe(preset.width)
      const scaleX = preset.width / 1920, scaleY = preset.height / 1080
      const clock = Math.abs(byId.get('left')!.x - 100 * scaleX)
      const center = Math.abs(byId.get('center')!.x + byId.get('center')!.width / 2 - preset.width / 2)
      const rightMargin = Math.abs(preset.width - (byId.get('right')!.x + byId.get('right')!.width) - 100 * scaleX)
      const bottomMargin = Math.abs(preset.height - (byId.get('bottom')!.y + byId.get('bottom')!.height) - 50 * scaleY)
      const fixedMargin = Math.abs(preset.width - (byId.get('fixed')!.x + byId.get('fixed')!.width) - 100 * scaleX)
        + Math.abs(preset.height - (byId.get('fixed')!.y + byId.get('fixed')!.height) - 90 * scaleY)
      for (const error of [clock, center, rightMargin, bottomMargin, fixedMargin]) expect(error).toBeLessThanOrEqual(1)
      expect(byId.get('fixed')).toMatchObject({ width: 120, height: 40 })
    }
    expect(planResolutionAdapt(base, { width: 3840, height: 2160 }).changed).toBe(5)
  })

  it('supports proportional scaling and keeps size for fixed nodes', () => {
    const source = doc([node({ id: 'a', x: 0, y: 0, width: 100, height: 100 })], 1200, 720)
    const proportional = adaptNode(source.nodes[0], source, { width: 1920, height: 1080, rule: 'proportional' })
    expect(proportional.width).toBe(150)
    expect(proportional.height).toBe(150)
    // 画布中心即锚点的控件在目标分辨率仍居中；fixed 不改变尺寸。
    const fixed = adaptNode(node({ x: 540, y: 340, width: 120, height: 40, anchorX: 0.5, anchorY: 0.5 }), source, { width: 1920, height: 1080, rule: 'fixed' })
    expect(fixed).toMatchObject({ width: 120, height: 40, x: 900, y: 520 })
  })
})

describe('tag batch replacement', () => {
  const devices = [device(1, 'Motor1', 1), device(2, 'Motor2', 2)]
  const tags = [
    tag(1, 'Motor1_Run', 1), tag(2, 'Motor1_Stop', 1),
    tag(3, 'Motor2_Run', 2), tag(4, 'Motor2_Stop', 2),
    tag(5, 'ST01_Temp', null), tag(6, 'ST02_Temp', null),
    tag(7, 'Orphan', null)
  ]

  it('maps tags by device, prefix and station with unresolved reported', () => {
    const byDevice = buildTagMapping(tags, devices, { kind: 'device', source: '1', target: '2' })
    expect(byDevice.mapping).toEqual({ 1: 3, 2: 4 })
    expect(byDevice.pairs.map(pair => pair.to.name)).toEqual(['Motor2_Run', 'Motor2_Stop'])

    const byPrefix = buildTagMapping(tags, devices, { kind: 'prefix', source: 'ST01_', target: 'ST02_' })
    expect(byPrefix.mapping).toEqual({ 5: 6 })

    const byStation = buildTagMapping(tags, devices, { kind: 'station', source: '1', target: '2' })
    expect(byStation.mapping).toEqual({ 1: 3, 2: 4 })

    const missing = buildTagMapping(tags, devices, { kind: 'prefix', source: 'Nope_', target: 'X_' })
    expect(missing.mapping).toEqual({})
    expect(localTagName('Motor1_Run', 'Motor1')).toBe('Run')
  })

  it('previews every reference (including bindings, arrays, commands, actions) before applying', () => {
    const screen = doc([
      node({ id: 'n1', text: '电机1', tagId: 1, alarmTagId: 2, action: { type: 'command', screenId: null, tagId: 1, value: 1 },
        tags: [1, 2], commands: [{ key: 'run', label: '启动', tagId: 2, value: 1 }], bindings: [{ key: 'RunTag', tagId: 1 }] })
    ])
    const mapping = { 1: 3, 2: 4 }
    const plan = planTagReplace(screen, mapping, tags)
    expect(plan.changes.length).toBe(7)
    expect(plan.changes.every(change => change.nodeId === 'n1')).toBe(true)
    expect(new Set(plan.changes.map(change => change.slot))).toEqual(new Set(['value', 'alarm', 'action', 'trend', 'command', 'binding']))
    const next = applyTagReplace(screen, mapping)
    expect(next.nodes[0]).toMatchObject({ tagId: 3, alarmTagId: 4, action: { tagId: 3 }, tags: [3, 4], bindings: [{ key: 'RunTag', tagId: 3 }] })
    expect(next.nodes[0].commands?.[0].tagId).toBe(4)
    // 原文档不被修改
    expect(screen.nodes[0].tagId).toBe(1)
  })
})

describe('parameterized device templates', () => {
  it('detects text parameters and lists them before tag placeholders', () => {
    const template = motorTemplate()
    expect(textParamKeys(template.document)).toEqual(['DeviceId', 'MotorName'])
    expect(templateParameters(template)).toEqual([
      { key: 'DeviceId', kind: 'text', required: true }, { key: 'MotorName', kind: 'text', required: true },
      { key: 'RunTag', kind: 'tag', required: true }, { key: 'StopTag', kind: 'tag', required: true },
      { key: 'FaultTag', kind: 'tag', required: true }, { key: 'SpeedTag', kind: 'tag', required: true },
      { key: 'CurrentTag', kind: 'tag', required: true }
    ])
    // 内置变量与未提供的参数保持原样
    expect(substituteTextParams('${MotorName} ${date} ${Missing}', { MotorName: 'M1' })).toBe('M1 ${date} ${Missing}')
    const instance = node({ type: 'template', templateKey: 'motor', bindings: template.placeholders.map((key, index) => ({ key, tagId: index + 1 })),
      params: { DeviceId: 'D1', MotorName: 'M1' } })
    expect(missingInstanceParams(template, instance)).toEqual({ text: [], tags: [] })
    expect(missingInstanceParams(template, { ...instance, params: { DeviceId: 'D1' }, bindings: [] })).toEqual({
      text: ['MotorName'], tags: ['RunTag', 'StopTag', 'FaultTag', 'SpeedTag', 'CurrentTag']
    })
  })

  it('expands instance text and tag parameters into concrete nodes', () => {
    const template = motorTemplate()
    const instance = node({ id: 'inst', type: 'template', templateKey: 'motor', x: 100, y: 50, width: 320, height: 240,
      bindings: template.placeholders.map((key, index) => ({ key, tagId: index + 10 })),
      params: { DeviceId: 'M-01', MotorName: '1号电机' } })
    const expanded = expandNodes([instance], [libraryItem()]).filter(item => item.ownerId === 'inst')
    expect(expanded.map(item => item.text)).toEqual(['M-01', '1号电机', 'Run', 'Stop', 'Fault', 'Speed', 'Current'])
    const byId = new Map(expanded.map(item => [item.id, item]))
    expect(byId.get('inst--id')?.width).toBe(320)
    expect(byId.get('inst--run')?.tagId).toBe(10)
    expect(byId.get('inst--current')?.tagId).toBe(14)
  })

  it('generates 20 motor instances from parameter mapping in one batch', () => {
    const template = motorTemplate()
    const devices = Array.from({ length: 20 }, (_, index) => device(index + 1, `M${String(index + 1).padStart(2, '0')}`, 1))
    const tags: Tag[] = []
    let tagId = 100
    for (const item of devices) for (const suffix of ['Run', 'Stop', 'Fault', 'Speed', 'Current']) tags.push(tag(++tagId, `${item.name}_${suffix}`, item.id))
    const rows = suggestInstanceRows(template, devices, tags)
    expect(rows).toHaveLength(20)
    expect(rows[0].bindings).toEqual({ RunTag: 101, StopTag: 102, FaultTag: 103, SpeedTag: 104, CurrentTag: 105 })
    expect(rows[0].textParams).toMatchObject({ DeviceId: '1', MotorName: 'M01' })
    expect(rowComplete(template, rows[0])).toBe(true)

    const instances = generateTemplateInstances(template, rows, { x: 20, y: 30, columns: 5, gapX: 10, gapY: 20 })
    expect(instances).toHaveLength(20)
    expect(new Set(instances.map(item => item.id)).size).toBe(20)
    expect(instances[0]).toMatchObject({ type: 'template', templateKey: 'motor', x: 20, y: 30, text: 'M01' })
    expect(instances[5]).toMatchObject({ x: 20, y: 30 + 120 + 20 })
    expect(instances[19]).toMatchObject({ x: 20 + 4 * (160 + 10), y: 30 + 3 * (120 + 20) })
    expect(instances[19].params).toMatchObject({ DeviceId: '20', MotorName: 'M20' })
    expect(instances[19].bindings?.map(binding => binding.tagId)).toEqual([196, 197, 198, 199, 200])
    // 生成结果展开后每个实例都解析到各自测点与文字
    const expanded = expandNodes(instances, [libraryItem()])
    expect(expanded.filter(item => item.ownerId === instances[19].id)[0].text).toBe('20')
    expect(expanded.find(item => item.id === `${instances[19].id}--run`)?.tagId).toBe(196)
  })

  it('skips devices missing a required tag when suggesting rows', () => {
    const template = motorTemplate()
    const devices = [device(1, 'M01', 1), device(2, 'M02', 1)]
    const tags = [tag(1, 'M01_Run', 1), tag(2, 'M01_Stop', 1), tag(3, 'M01_Fault', 1), tag(4, 'M01_Speed', 1), tag(5, 'M01_Current', 1),
      tag(6, 'M02_Run', 2), tag(7, 'M02_Stop', 2)]
    expect(suggestInstanceRows(template, devices, tags).map(row => row.textParams.MotorName)).toEqual(['M01'])
  })
})

describe('offline preview simulation and performance analysis', () => {
  const template = motorTemplate()
  const library = [libraryItem(template)]
  const instance = node({ id: 'inst', type: 'template', templateKey: 'motor', x: 0, y: 0, width: 160, height: 120,
    bindings: template.placeholders.map((key, index) => ({ key, tagId: 100 + index })), params: { DeviceId: '1', MotorName: 'M01' } })
  const screen = doc([node({ id: 'chart', type: 'chart-line', x: 200, y: 0, width: 400, height: 300, tags: [1, 2, 3, 4, 5], windowSec: 300 }), instance], 1000, 600)

  it('produces deterministic finite simulated values without touching real devices', () => {
    const tags = [tag(1, 'Motor1_Run', null, { dataType: 'Bool' }), tag(2, 'Motor1_Temp', null, { minValue: 10, maxValue: 80 })]
    expect(simulateTagValue(1, tags[0], 5000)).toBe(simulateTagValue(1, tags[0], 5000))
    expect([0, 1]).toContain(simulateTagValue(1, tags[0], 5000))
    const temp = simulateTagValue(2, tags[1], 12345)
    expect(Number.isFinite(temp)).toBe(true)
    expect(temp).toBeGreaterThanOrEqual(10)
    expect(temp).toBeLessThanOrEqual(80)
    expect(boundTagIds(screen, library)).toEqual(expect.arrayContaining([1, 2, 3, 4, 5, 100, 104]))
    const values = simulateScreenValues(screen, tags, library, 2000, 1700000000000)
    expect(Object.keys(values).map(Number).sort((a, b) => a - b)).toEqual(boundTagIds(screen, library))
    expect(values[100]).toMatchObject({ quality: 'Good', simulated: true, source: 'offline-simulation', ts: 1700000000000 })
    expect(values[2]?.value).toBeGreaterThanOrEqual(10)
  })

  it('counts controls and ranks hotspots with locatable node ids', () => {
    const report = analyzeScreenPerformance(doc([...screen.nodes, node({ id: 'btn', type: 'button', action: { type: 'command', screenId: null, tagId: 9, value: 1 } })]), library)
    expect(report.nodeCount).toBe(3)
    expect(report.controlCount).toBe(1)
    expect(report.templateNodeCount).toBe(1)
    expect(report.expandedNodeCount).toBe(10)
    expect(report.boundTagCount).toBe(11)
    expect(report.estimatedRefreshMs).toBeGreaterThan(0)
    expect(report.hotspots[0].nodeId).toBe('chart')
    expect(report.hotspots[0].reasons).toContain('history')
    expect(report.hotspots.find(item => item.nodeId === 'inst')?.expandedCount).toBe(7)
    expect(report.hotspots.every(item => item.share >= 0 && item.share <= 100)).toBe(true)
    expect(averageRefreshMs([10, 20], 30)).toBe(20)
  })
})

describe('history, cleanNode and 100-step undo/redo', () => {
  it('supports 100 consecutive undo and redo steps', () => {
    const history = new EditHistory()
    let state = 'state-0'
    for (let index = 0; index < 100; index++) {
      history.push(state)
      state = `state-${index + 1}`
    }
    for (let index = 99; index >= 0; index--) {
      const previous = history.undo(state)
      expect(previous).toBe(`state-${index}`)
      state = previous!
    }
    expect(state).toBe('state-0')
    for (let index = 1; index <= 100; index++) {
      const next = history.redo(state)
      expect(next).toBe(`state-${index}`)
      state = next!
    }
    expect(state).toBe('state-100')
  })

  it('strips empty params and null anchors when saving', () => {
    const cleaned = cleanNode(node({ params: {}, anchorX: null, anchorY: null, scaleRule: null }))
    expect(cleaned).not.toHaveProperty('params')
    expect(cleaned).not.toHaveProperty('anchorX')
    expect(cleaned).not.toHaveProperty('scaleRule')
    expect(cleanNode(node({ params: { MotorName: 'M1' }, anchorX: 0.5, scaleRule: 'fixed' }))).toMatchObject({
      params: { MotorName: 'M1' }, anchorX: 0.5, scaleRule: 'fixed'
    })
  })
})