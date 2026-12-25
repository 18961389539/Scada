import { describe, expect, it } from 'vitest'
import {
  lineDiff,
  nameSet,
  parseCheckValues,
  snapshotText,
  tokenSet
} from './calcJobs.mapper'

describe('calcJobs.mapper', () => {
  it('normalizes tag and library lists independent of order and whitespace', () => {
    const resolve = (token: string): number | null => token === '#1' ? 1 : null
    expect(tokenSet(' #2, #1 ;@outside ', resolve)).toBe('#1,#2,@outside')
    expect(nameSet(' LibB, LibA ; LibC ')).toBe('LibA,LibB,LibC')
  })

  it('produces deterministic line operations for script diff preview', () => {
    const diff = lineDiff('a\nb\nc', 'a\nx\nc')
    expect(diff.map(line => line.kind)).toEqual(['eq', 'del', 'add', 'eq'])
    expect(diff.filter(line => line.kind === 'eq').map(line => line.text)).toEqual(['a', 'c'])
  })

  it('formats snapshot and test values safely', () => {
    expect(snapshotText('{"answer":42,"ratio":1.5}')).toBe('answer=42.00  ratio=1.50')
    expect(snapshotText('not-json')).toBe('not-json')
    expect(parseCheckValues('{"x":2}')).toEqual({ x: 2 })
    expect(parseCheckValues('bad')).toEqual({})
  })
})
