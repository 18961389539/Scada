import type { Tag, TagValue } from '../types'
import { expandNodes, type LibraryItem, type ScreenDocument, type ScreenNode } from './model'

function nodeTagIds(node: ScreenNode): (number | null | undefined)[] {
  return [node.tagId, node.alarmTagId, node.action?.tagId, node.animation?.tagId, ...(node.tags ?? []),
    ...(node.commands ?? []).map(command => command.tagId), ...(node.bindings ?? []).map(binding => binding.tagId)]
}

/** 画面（含模板实例展开结果）用到的全部测点编号；离线预览只为这些测点生成仿真值。 */
export function boundTagIds(document: ScreenDocument, library: readonly LibraryItem[] = []): number[] {
  const ids = new Set<number>()
  for (const node of document.nodes ?? []) for (const id of nodeTagIds(node)) if (id != null) ids.add(id)
  for (const node of expandNodes(document.nodes ?? [], [...library])) for (const id of nodeTagIds(node)) if (id != null) ids.add(id)
  return [...ids].sort((a, b) => a - b)
}

function isDiscrete(tag: Tag | undefined, tagId: number): boolean {
  if (tag) {
    if (/^(bool|bit|switch)/i.test(tag.dataType ?? '')) return true
    if (/(_?(run|stop|fault|alarm|ready|enable|start|stop|on|off|switch|motor|err))$/i.test(tag.name)) return true
  }
  return tagId % 3 === 0
}

/**
 * 确定性仿真值（无网络、无随机状态）：同一 tagId + 时刻永远得到相同值，便于离线预览与测试复现。
 * 离散量按名称区分运行/停止/故障语义；连续量在量程内做多频率正弦叠加。
 */
export function simulateTagValue(tagId: number, tag: Tag | undefined, elapsedMs: number): number {
  const t = Math.max(0, elapsedMs) / 1000
  const phase = (Math.abs(tagId) * 1.6180339887) % (Math.PI * 2)
  if (isDiscrete(tag, tagId)) {
    const name = tag?.name ?? ''
    const period = 8 + (Math.abs(tagId) * 1373 % 7000) / 1000
    const cycle = ((t + phase) % period + period) % period
    const runWindow = cycle > period * 0.12 && cycle < period * 0.94
    if (/(fault|alarm|err)/i.test(name)) return cycle > period * 0.86 ? 1 : 0
    if (/(stop)/i.test(name)) return runWindow ? 0 : 1
    if (/(run|start|on|enable)/i.test(name)) return runWindow ? 1 : 0
    return cycle < period / 2 ? 1 : 0
  }
  const min = tag?.minValue != null && Number.isFinite(tag.minValue) ? tag.minValue : 0
  const max = tag?.maxValue != null && Number.isFinite(tag.maxValue) && tag.maxValue > min ? tag.maxValue : 100
  const span = max - min
  const period = 9 + (Math.abs(tagId) * 7919 % 9000) / 1000
  const wave = 0.5 + 0.34 * Math.sin(t * Math.PI * 2 / period + phase) + 0.11 * Math.sin(t * Math.PI * 2 * 2.7 / period + phase * 0.5)
  const value = min + span * Math.min(1, Math.max(0, wave))
  return Math.round(value * 100) / 100
}

/** 生成整幅画面的离线仿真快照：不访问采集服务，也不包含任何写操作。 */
export function simulateScreenValues(
  document: ScreenDocument,
  tags: readonly Tag[],
  library: readonly LibraryItem[],
  elapsedMs: number,
  nowMs: number = Date.now()
): Record<number, TagValue> {
  const byId = new Map(tags.map(tag => [tag.id, tag]))
  const values: Record<number, TagValue> = {}
  for (const tagId of boundTagIds(document, library)) {
    const tag = byId.get(tagId)
    values[tagId] = {
      tagId,
      value: simulateTagValue(tagId, tag, elapsedMs),
      quality: 'Good',
      ts: nowMs,
      sourceTs: nowMs,
      error: null,
      text: null,
      simulated: true,
      dataType: tag?.dataType ?? null,
      unit: tag?.unit ?? null,
      source: 'offline-simulation'
    }
  }
  return values
}