import { describe, expect, it } from 'vitest'
import { resolveScreenText, SCREEN_VARIABLE_NAME } from './expression'

describe('resolveScreenText', () => {
  const builtins = { date: '2026-12-21', time: '08:30:00' }

  it('replaces screen variables and built-in date/time values', () => {
    expect(resolveScreenText('线别 ${lineName} · ${date} ${time}', { lineName: 'A线' }, builtins))
      .toBe('线别 A线 · 2026-12-21 08:30:00')
  })

  it('trims whitespace inside braces and looks up inherited-free own keys only', () => {
    expect(resolveScreenText('${ name }', { name: '泵1' }, builtins)).toBe('泵1')
    expect(resolveScreenText('${toString}', undefined, builtins)).toBe('${toString}')
  })

  it('keeps unknown or malformed expressions verbatim and returns plain text untouched', () => {
    expect(resolveScreenText('${unknown}', undefined, builtins)).toBe('${unknown}')
    expect(resolveScreenText('${}', {}, builtins)).toBe('${}')
    expect(resolveScreenText('普通文本', undefined, builtins)).toBe('普通文本')
    expect(resolveScreenText('', undefined, builtins)).toBe('')
  })

  it('validates variable names with the same rule as the server', () => {
    expect(SCREEN_VARIABLE_NAME.test('line_1')).toBe(true)
    expect(SCREEN_VARIABLE_NAME.test('_x')).toBe(true)
    expect(SCREEN_VARIABLE_NAME.test('1abc')).toBe(false)
    expect(SCREEN_VARIABLE_NAME.test('含中文')).toBe(false)
    expect(SCREEN_VARIABLE_NAME.test('a'.repeat(33))).toBe(false)
  })
})