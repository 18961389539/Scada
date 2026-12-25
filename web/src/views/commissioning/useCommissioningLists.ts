import { computed, ref, watch, type Ref } from 'vue'
import {
  COMMISSIONING_CATEGORIES,
  type CommissioningBottleneckView,
  type CommissioningCategoryKey,
  type CommissioningIssueRecord,
  type CommissioningPointRecord,
  type CommissioningSessionDetail,
  type CommissioningSessionSummary,
  type CommissioningTaskRecord
} from '../../api/commissioning'
import type { CategoryRow } from './commissioning.types'

export function useCommissioningLists(
  detail: Ref<CommissioningSessionDetail | null>,
  categories: CommissioningCategoryKey[] = COMMISSIONING_CATEGORIES,
  pageSize = 50
) {
  const summary = computed<CommissioningSessionSummary | null>(() => detail.value?.summary ?? null)
  const tasks = computed<CommissioningTaskRecord[]>(() => detail.value?.tasks ?? [])
  const points = computed<CommissioningPointRecord[]>(() => detail.value?.points ?? [])
  const issues = computed<CommissioningIssueRecord[]>(() => detail.value?.issues ?? [])
  const bottleneck = computed<CommissioningBottleneckView | null>(() => detail.value?.bottleneck ?? null)
  const acceptanceView = computed(() => detail.value?.acceptance ?? null)

  const categoryRows = computed<CategoryRow[]>(() => categories.map(key => {
    const row: CategoryRow = {
      key, total: 0, passed: 0, failed: 0, warning: 0,
      unverified: 0, pending: 0, blocked: 0, waived: 0
    }
    for (const item of tasks.value) {
      if (item.category !== key) continue
      row.total++
      switch (item.status) {
        case 'passed': row.passed++; break
        case 'failed': row.failed++; break
        case 'warning': row.warning++; break
        case 'unverified': row.unverified++; break
        case 'pending': row.pending++; break
        case 'blocked': row.blocked++; break
        case 'waived': row.waived++; break
        default: break
      }
    }
    return row
  }))

  const taskCategory = ref('all')
  const taskStatus = ref('all')
  const filteredTasks = computed(() => tasks.value.filter(task =>
    (taskCategory.value === 'all' || task.category === taskCategory.value)
    && (taskStatus.value === 'all' || task.status === taskStatus.value)))
  const taskPage = ref(1)
  const pagedTasks = computed(() =>
    filteredTasks.value.slice((taskPage.value - 1) * pageSize, taskPage.value * pageSize))
  watch([taskCategory, taskStatus], () => { taskPage.value = 1 })

  const pointFilter = ref('all')
  const pointKeyword = ref('')
  const pointPage = ref(1)
  const filteredPoints = computed(() => {
    const keyword = pointKeyword.value.trim().toLowerCase()
    return points.value.filter(point => {
      if (pointFilter.value !== 'all' && point.verification !== pointFilter.value) return false
      if (!keyword) return true
      return [point.code, point.name, point.key, point.device, point.station, point.address, point.tagName]
        .some(value => (value ?? '').toLowerCase().includes(keyword))
    })
  })
  const pagedPoints = computed(() =>
    filteredPoints.value.slice((pointPage.value - 1) * pageSize, pointPage.value * pageSize))
  watch([pointFilter, pointKeyword], () => { pointPage.value = 1 })

  const issueStatusFilter = ref('all')
  const issueCategoryFilter = ref('all')
  const issueSeverityFilter = ref('all')
  const filteredIssues = computed(() => issues.value.filter(issue =>
    (issueStatusFilter.value === 'all' || issue.status === issueStatusFilter.value)
    && (issueCategoryFilter.value === 'all' || issue.category === issueCategoryFilter.value)
    && (issueSeverityFilter.value === 'all' || issue.severity === issueSeverityFilter.value)))
  const issuePage = ref(1)
  const pagedIssues = computed(() =>
    filteredIssues.value.slice((issuePage.value - 1) * pageSize, issuePage.value * pageSize))
  watch([issueStatusFilter, issueCategoryFilter, issueSeverityFilter], () => { issuePage.value = 1 })

  function resetFilters(): void {
    taskCategory.value = 'all'
    taskStatus.value = 'all'
    pointFilter.value = 'all'
    pointKeyword.value = ''
    pointPage.value = 1
    issueStatusFilter.value = 'all'
    issueCategoryFilter.value = 'all'
    issueSeverityFilter.value = 'all'
  }

  return {
    summary,
    tasks,
    points,
    issues,
    bottleneck,
    acceptanceView,
    categoryRows,
    taskCategory,
    taskStatus,
    filteredTasks,
    taskPage,
    pagedTasks,
    pointFilter,
    pointKeyword,
    pointPage,
    filteredPoints,
    pagedPoints,
    issueStatusFilter,
    issueCategoryFilter,
    issueSeverityFilter,
    filteredIssues,
    issuePage,
    pagedIssues,
    resetFilters
  }
}
