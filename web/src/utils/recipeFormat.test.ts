import { describe, expect, it } from 'vitest'
import { formatRecipeNumber } from './recipeFormat'

describe('formatRecipeNumber', () => {
  it('常规值最多显示三位小数且去掉尾零', () => {
    expect(formatRecipeNumber(12.123456)).toBe('12.123')
    expect(formatRecipeNumber(120)).toBe('120')
    expect(formatRecipeNumber(null)).toBe('—')
  })

  it('小容差与偏差保留足够有效位', () => {
    expect(formatRecipeNumber(0.0005, 0.0005)).toBe('0.0005')
    expect(formatRecipeNumber(0.00005, 0.00005)).toBe('0.00005')
    expect(formatRecipeNumber(-0.0005)).toBe('-0.0005')
  })
})