import type { ScreenNode } from './model'

// 控制动作签名：节点主动作与设备面板命令共同决定运行端能否下发控制。
// 版本比较与发布差异确认用它识别“控制动作变更”，与展示/布局类变更分开突出显示。
export function controlActionSignature(node: ScreenNode | undefined | null): string {
  if (!node) return ''
  return JSON.stringify({ action: node.action ?? null, commands: node.commands ?? null })
}

export function hasControlAction(node: ScreenNode | undefined | null): boolean {
  if (!node) return false
  return (node.action?.type ?? 'none') !== 'none' || (node.commands?.length ?? 0) > 0
}

// 一侧新增或删除时，只有存在控制动作才算“控制动作变更”；两侧都在时比较签名。
export function controlActionChanged(before: ScreenNode | undefined | null, after: ScreenNode | undefined | null): boolean {
  if (!before || !after) return hasControlAction(before) || hasControlAction(after)
  return controlActionSignature(before) !== controlActionSignature(after)
}