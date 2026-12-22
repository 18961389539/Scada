import type { Device, Tag } from '../types'
import { createTemplateNode, type LibraryItem, type ScreenNode } from './model'
import { textParamKeys } from './templateParams'

export interface TemplateInstanceRow {
  key: string
  textParams: Record<string, string>
  bindings: Record<string, number | null>
}

export interface TemplateLayout { x: number; y: number; columns: number; gapX: number; gapY: number }

let rowSequence = 0
export function emptyInstanceRow(item: Pick<LibraryItem, 'placeholders' | 'document'>): TemplateInstanceRow {
  return {
    key: `row-${++rowSequence}`,
    textParams: Object.fromEntries(textParamKeys(item.document).map(key => [key, ''])),
    bindings: Object.fromEntries((item.placeholders ?? []).map(key => [key, null]))
  }
}

export function rowComplete(item: Pick<LibraryItem, 'placeholders' | 'document'>, row: TemplateInstanceRow): boolean {
  return textParamKeys(item.document).every(key => (row.textParams[key] ?? '').trim().length > 0)
    && (item.placeholders ?? []).every(key => row.bindings[key] != null)
}

/**
 * 参数映射生成实例：每行参数（文字参数 + 测点绑定）生成一个模板实例，按网格布局排布。
 * 只跳过不完整的行由调用方决定；这里对传入的每一行都生成节点。
 */
export function generateTemplateInstances(
  item: Pick<LibraryItem, 'key' | 'name' | 'width' | 'height' | 'placeholders' | 'document'>,
  rows: readonly TemplateInstanceRow[],
  layout: TemplateLayout
): ScreenNode[] {
  const columns = Math.max(1, Math.floor(layout.columns) || 1)
  const textKeys = textParamKeys(item.document)
  return rows.map((row, index) => {
    const column = index % columns, line = Math.floor(index / columns)
    const x = layout.x + column * (item.width + layout.gapX)
    const y = layout.y + line * (item.height + layout.gapY)
    const node = createTemplateNode(item as LibraryItem, x, y)
    const params: Record<string, string> = {}
    for (const key of textKeys) {
      const value = (row.textParams[key] ?? '').trim()
      if (value) params[key] = value
    }
    node.bindings = (item.placeholders ?? []).map(key => ({ key, tagId: row.bindings[key] ?? null }))
    if (Object.keys(params).length) node.params = params
    // 实例标题优先用名称类参数（MotorName / DeviceName / Name），否则回退模板名。
    const titleKey = textKeys.find(key => /(name|\u540d\u79f0)$/i.test(key) && params[key])
    if (titleKey) node.text = params[titleKey]
    return node
  })
}

const KEYWORD_ALIASES: Record<string, string[]> = {
  run: ['run', 'running', 'start', '\u8fd0\u884c', '\u542f\u52a8'],
  stop: ['stop', '\u505c\u6b62'],
  fault: ['fault', 'alarm', 'error', 'err', '\u6545\u969c', '\u62a5\u8b66'],
  speed: ['speed', 'rpm', '\u8f6c\u901f', '\u901f\u5ea6'],
  current: ['current', 'amp', '\u7535\u6d41'],
  voltage: ['voltage', 'volt', '\u7535\u538b'],
  power: ['power', 'kw', '\u529f\u7387'],
  temp: ['temp', 'temperature', '\u6e29\u5ea6'],
  temperature: ['temp', 'temperature', '\u6e29\u5ea6'],
  status: ['status', 'state', '\u72b6\u6001'],
  state: ['status', 'state', '\u72b6\u6001']
}

function keywordOf(paramKey: string): string[] {
  const base = paramKey.replace(/(tag|\u6d4b\u70b9)$/i, '').replace(/([a-z0-9])([A-Z])/g, '$1_$2').toLowerCase()
  const aliases = KEYWORD_ALIASES[base] ?? [base]
  return [base, ...aliases].filter(Boolean)
}

function matchTagForParam(tags: readonly Tag[], paramKey: string, used: Set<number>): Tag | undefined {
  const keywords = keywordOf(paramKey)
  const score = (tag: Tag): number => {
    const name = tag.name.toLowerCase()
    // 以关键词结尾（如 Motor1_Run / ST01_Motor1_Run）最精确；其次包含关键词。
    for (const [index, keyword] of keywords.entries()) {
      if (name === keyword || name.endsWith(`_${keyword}`) || name.endsWith(`-${keyword}`) || name.endsWith(keyword) && name.length - keyword.length < 2) return 100 - index
    }
    for (const [index, keyword] of keywords.entries()) if (name.includes(keyword)) return 50 - index
    return -1
  }
  const candidates = tags.filter(tag => !used.has(tag.id) && score(tag) >= 0).sort((a, b) => score(b) - score(a) || a.name.length - b.name.length || a.id - b.id)
  return candidates[0]
}

/** 从设备目录自动推导参数映射行：每台设备一行，文字参数取设备名/编号，测点参数按参数名关键词匹配该设备下的测点。 */
export function suggestInstanceRows(item: Pick<LibraryItem, 'placeholders' | 'document'>, devices: readonly Device[], tags: readonly Tag[]): TemplateInstanceRow[] {
  const textKeys = textParamKeys(item.document)
  const rows: TemplateInstanceRow[] = []
  for (const device of devices) {
    const deviceTags = tags.filter(tag => tag.deviceId === device.id)
    if (!deviceTags.length && !textKeys.length) continue
    const used = new Set<number>()
    const bindings: Record<string, number | null> = {}
    let complete = true
    for (const key of item.placeholders ?? []) {
      const matched = matchTagForParam(deviceTags, key, used)
      if (matched) { used.add(matched.id); bindings[key] = matched.id }
      else { bindings[key] = null; complete = false }
    }
    if (!complete) continue
    const textParams: Record<string, string> = {}
    for (const key of textKeys) {
      if (/(device.?id|\u8bbe\u5907\u7f16\u53f7|\u8bbe\u5907id|\u5e8f\u53f7)$/i.test(key)) textParams[key] = String(device.id)
      else if (/(station|\u5de5\u7ad9|\u7ad9\u53f7)$/i.test(key)) textParams[key] = String(device.stationNumber ?? '')
      else if (/(name|\u540d\u79f0)/i.test(key)) textParams[key] = device.name
      else textParams[key] = device.name
    }
    rows.push({ key: `device-${device.id}`, textParams, bindings })
  }
  return rows
}