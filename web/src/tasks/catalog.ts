import type { Component } from 'vue'
import { Aim, Bell, DataLine, Document, Histogram, Monitor, Setting, Tickets } from '@element-plus/icons-vue'
import { can, canGlobal, allows, type PolicyId } from '../access/policies'
import type { AccessHolder } from '../access/policies'

export type TaskAudience = 'viewer' | 'operator' | 'engineer' | 'admin'

export interface TaskTarget {
  path: string
  query?: Record<string, string>
}

export interface TaskDef {
  id: string
  titleKey: string
  hintKey: string
  keywordsKey: string
  target: TaskTarget
  icon: Component
  policy?: PolicyId
  audiences: TaskAudience[]
  cardRank: Partial<Record<TaskAudience, number>>
}

export function taskAudience(user: AccessHolder): TaskAudience | null {
  if (canGlobal(user, 'System') || canGlobal(user, 'ManageUsers')) return 'admin'
  if (can(user, 'Configure')) return 'engineer'
  if (can(user, 'Control') || can(user, 'AckAlarm')) return 'operator'
  if (can(user, 'View')) return 'viewer'
  return null
}

export const TASKS: TaskDef[] = [
  {
    id: 'site-health-check',
    titleKey: 'tasks.siteHealthTitle',
    hintKey: 'tasks.siteHealthHint',
    keywordsKey: 'tasks.keywords.siteHealth',
    target: { path: '/ops' },
    icon: Monitor,
    policy: 'global-system',
    audiences: ['admin'],
    cardRank: { admin: 5 }
  },
  {
    id: 'first-tag-commission',
    titleKey: 'tasks.firstTagTitle',
    hintKey: 'tasks.firstTagHint',
    keywordsKey: 'tasks.keywords.firstTag',
    target: { path: '/overview', query: { setup: '1' } },
    icon: Setting,
    policy: 'any-configure',
    audiences: ['engineer', 'admin'],
    cardRank: { engineer: 10, admin: 20 }
  },
  {
    id: 'readonly-screen-check',
    titleKey: 'tasks.readonlyScreenTitle',
    hintKey: 'tasks.readonlyScreenHint',
    keywordsKey: 'tasks.keywords.readonlyScreen',
    target: { path: '/screens' },
    icon: Monitor,
    policy: 'any-view',
    audiences: ['viewer', 'operator', 'engineer', 'admin'],
    cardRank: { viewer: 10, operator: 30, engineer: 25, admin: 25 }
  },
  {
    id: 'alarm-triage',
    titleKey: 'tasks.alarmTriageTitle',
    hintKey: 'tasks.alarmTriageHint',
    keywordsKey: 'tasks.keywords.alarmTriage',
    target: { path: '/alarms', query: { state: 'unack' } },
    icon: Bell,
    policy: 'any-view',
    audiences: ['viewer', 'operator', 'engineer', 'admin'],
    cardRank: { viewer: 20, operator: 10, engineer: 20, admin: 15 }
  },
  {
    id: 'handover',
    titleKey: 'tasks.handoverTitle',
    hintKey: 'tasks.handoverHint',
    keywordsKey: 'tasks.keywords.handover',
    target: { path: '/handover' },
    icon: Tickets,
    policy: 'any-view',
    audiences: ['operator', 'admin'],
    cardRank: { operator: 20, admin: 10 }
  },
  {
    id: 'live-data-check',
    titleKey: 'tasks.liveCheckTitle',
    hintKey: 'tasks.liveCheckHint',
    keywordsKey: 'tasks.keywords.liveCheck',
    target: { path: '/realtime' },
    icon: DataLine,
    policy: 'any-view',
    audiences: ['viewer', 'operator', 'engineer', 'admin'],
    cardRank: { viewer: 30, operator: 35, engineer: 30, admin: 30 }
  },
  {
    id: 'traceability-sn',
    titleKey: 'tasks.traceabilityTitle',
    hintKey: 'tasks.traceabilityHint',
    keywordsKey: 'tasks.keywords.traceability',
    target: { path: '/traceability' },
    icon: Aim,
    policy: 'any-view',
    audiences: ['viewer', 'operator', 'admin'],
    cardRank: { viewer: 40, operator: 40, admin: 40 }
  },
  {
    id: 'report-archive',
    titleKey: 'tasks.reportArchiveTitle',
    hintKey: 'tasks.reportArchiveHint',
    keywordsKey: 'tasks.keywords.reportArchive',
    target: { path: '/report-center' },
    icon: Document,
    policy: 'any-view',
    audiences: ['viewer', 'operator', 'admin'],
    cardRank: { viewer: 50, operator: 50, admin: 50 }
  },
  {
    id: 'oee-shift',
    titleKey: 'tasks.oeeShiftTitle',
    hintKey: 'tasks.oeeShiftHint',
    keywordsKey: 'tasks.keywords.oeeShift',
    target: { path: '/oee' },
    icon: Histogram,
    policy: 'any-view',
    audiences: ['viewer', 'operator', 'admin'],
    cardRank: { viewer: 60, operator: 60, admin: 60 }
  }
]

export function visibleTasks(user: AccessHolder): TaskDef[] {
  const audience = taskAudience(user)
  if (!audience) return []
  return TASKS.filter(task => task.audiences.includes(audience) && allows(user, task.policy))
}

export function taskCardsFor(user: AccessHolder): TaskDef[] {
  const audience = taskAudience(user)
  if (!audience) return []
  return visibleTasks(user)
    .slice()
    .sort((left, right) => (left.cardRank[audience] ?? 999) - (right.cardRank[audience] ?? 999))
    .slice(0, 3)
}

export function taskSearchText(task: TaskDef, translate: (key: string) => string): string {
  return `${translate(task.titleKey)} ${translate(task.hintKey)} ${translate(task.keywordsKey)} ${task.target.path}`
}