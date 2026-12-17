import { describe, expect, it } from 'vitest'
import { diffRecipeChecks } from './useRecipeDownloadConfirmation'
import type { RecipeCheck, RecipeParamCheck } from '../api/recipes'

function check(current: number | null, overrides: Partial<RecipeParamCheck> = {}): RecipeCheck {
  return {
    recipeId: 1, version: 2, dualApproval: false, ok: true, refusals: [], lastDownload: null, confirmationChallenge: 'challenge', confirmationExpiresTs: 0,
    parameters: [{
      key: 'temp', name: '温度', tagId: 11, tagName: '温度', unit: '℃', target: 120, current, currentTolerance: 0.5, checkedTs: 1,
      refusals: [], refusalItems: [], lastValue: null, dualApproval: false, ...overrides
    }]
  }
}

describe('diffRecipeChecks', () => {
  it('容差内现场值波动不打断确认', () => {
    expect(diffRecipeChecks(check(1), check(1.2))).toEqual([])
  })

  it('超出容差时标记现场值差异', () => {
    expect(diffRecipeChecks(check(1), check(1.6)).map(difference => difference.field)).toEqual(['current'])
  })

  it('绑定测点变化时标记差异', () => {
    expect(diffRecipeChecks(check(1), check(1, { tagId: 12 })).map(difference => difference.field)).toContain('tag')
  })

  it('目标值变化时标记差异', () => {
    expect(diffRecipeChecks(check(1), check(1, { target: 121 })).map(difference => difference.field)).toContain('target')
  })

  it('没有首次核对结果时不报告差异', () => {
    expect(diffRecipeChecks(null, check(1))).toEqual([])
  })
})