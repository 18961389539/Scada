import { describe, expect, it } from 'vitest'
import { groupPublishIssues, publishIssueCategory } from './publishCheck'

describe('publishCheck 分组', () => {
  it('按固定分类顺序集中列出五类发布前检查结果', () => {
    const groups = groupPublishIssues([
      { nodeId: 'n5', message: '跳转受限', category: 'restricted-navigation' },
      { nodeId: 'n4', message: '隐藏控件仍关联动作', category: 'hidden-action' },
      { nodeId: 'n2', message: '动作必须绑定可写测点', category: 'non-writable' },
      { nodeId: 'n3', message: '单位不一致：图元单位为“℃”，测点单位为“K”', category: 'unit-mismatch' },
      { nodeId: 'n1', message: '绑定的测点不存在', category: 'missing-binding' },
      { nodeId: 'n1', message: '动作绑定的测点不存在或已删除', category: 'missing-binding' }
    ])
    expect(groups.map(group => group.category)).toEqual([
      'missing-binding', 'non-writable', 'unit-mismatch', 'hidden-action', 'restricted-navigation'
    ])
    expect(groups[0].issues.map(issue => issue.nodeId)).toEqual(['n1', 'n1'])
    expect(groups[1].issues).toHaveLength(1)
  })

  it('没有分类或未知分类归入“其他问题”，空列表不产生分组', () => {
    expect(publishIssueCategory({ nodeId: 'a', message: '目标画面不存在或尚未发布' })).toBe('other')
    expect(publishIssueCategory({ nodeId: 'a', message: 'x', category: 'unknown' })).toBe('other')
    expect(groupPublishIssues([])).toEqual([])
  })
})