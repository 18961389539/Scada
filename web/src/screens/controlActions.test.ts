import { describe, expect, it } from 'vitest'
import type { ScreenAction, ScreenNode } from './model'
import { controlActionChanged, controlActionSignature, hasControlAction } from './controlActions'

const none = (): ScreenAction => ({ type: 'none', screenId: null, tagId: null, value: 1 })
const command = (tagId: number | null, value = 1): ScreenAction => ({ type: 'command', screenId: null, tagId, value })
const node = (fields: Partial<ScreenNode> = {}): ScreenNode => ({
  id: 'n1', type: 'button', x: 0, y: 0, width: 80, height: 32, rotation: 0, text: '启动', color: '#7394b8', activeColor: '#34d399',
  unit: '', decimals: 1, min: 0, max: 100, activeThreshold: .5, tagId: null, action: none(), ...fields
})

describe('controlActions 控制动作变更识别', () => {
  it('没有动作且无面板命令的图元不算控制动作', () => {
    expect(hasControlAction(node())).toBe(false)
    expect(hasControlAction(node({ action: none() }))).toBe(false)
  })

  it('命令动作、导航与设备面板命令都算控制动作', () => {
    expect(hasControlAction(node({ action: command(7) }))).toBe(true)
    expect(hasControlAction(node({ action: { type: 'navigate', screenId: 3, tagId: null, value: 1 } }))).toBe(true)
    expect(hasControlAction(node({ commands: [{ key: 'open', label: '开', tagId: 7, value: 1 }] }))).toBe(true)
  })

  it('命令目标测点或固定值变化会识别为控制动作变更，纯位置变化不会', () => {
    const before = node({ action: command(7) })
    const targetChanged = node({ action: command(8) })
    const valueChanged = node({ action: command(7, 0) })
    const moved = node({ x: 40, action: command(7) })
    expect(controlActionSignature(before)).toBe(controlActionSignature(moved))
    expect(controlActionChanged(before, moved)).toBe(false)
    expect(controlActionChanged(before, targetChanged)).toBe(true)
    expect(controlActionChanged(before, valueChanged)).toBe(true)
  })

  it('设备面板命令变化同样计入控制动作变更', () => {
    const before = node({ commands: [{ key: 'open', label: '开', tagId: 7, value: 1 }] })
    const after = node({ commands: [{ key: 'open', label: '开', tagId: 8, value: 1 }] })
    expect(controlActionChanged(before, after)).toBe(true)
  })

  it('新增或删除的图元仅在带控制动作时计入控制动作变更', () => {
    const label = node({ type: 'text', text: '说明', action: none() })
    const button = node({ action: command(7) })
    expect(controlActionChanged(undefined, label)).toBe(false)
    expect(controlActionChanged(label, undefined)).toBe(false)
    expect(controlActionChanged(undefined, button)).toBe(true)
    expect(controlActionChanged(button, undefined)).toBe(true)
  })
})