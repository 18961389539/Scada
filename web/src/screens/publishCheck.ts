import type { ScreenIssue } from './model'

// 发布前检查分类：与后端 ScreenIssueCategories 的稳定字符串一一对应。
export type PublishIssueCategory = 'missing-binding' | 'unit-mismatch' | 'non-writable' | 'hidden-action' | 'restricted-navigation' | 'other'

export const publishIssueCategoryOrder: PublishIssueCategory[] = [
  'missing-binding', 'non-writable', 'unit-mismatch', 'hidden-action', 'restricted-navigation', 'other'
]

const knownCategories = new Set<string>(publishIssueCategoryOrder.filter(category => category !== 'other'))

export function publishIssueCategory(issue: ScreenIssue): PublishIssueCategory {
  const category = issue.category ?? ''
  return knownCategories.has(category) ? category as PublishIssueCategory : 'other'
}

export interface PublishCheckGroup {
  category: PublishIssueCategory
  issues: ScreenIssue[]
}

// 按固定分类顺序分组，只保留有内容的分类；空分类不占位，避免“已检查但没有问题”的噪音。
export function groupPublishIssues(list: ScreenIssue[]): PublishCheckGroup[] {
  if (!list.length) return []
  const buckets = new Map<PublishIssueCategory, ScreenIssue[]>()
  for (const issue of list) {
    const category = publishIssueCategory(issue)
    const bucket = buckets.get(category)
    if (bucket) bucket.push(issue)
    else buckets.set(category, [issue])
  }
  return publishIssueCategoryOrder
    .filter(category => buckets.has(category))
    .map(category => ({ category, issues: buckets.get(category)! }))
}