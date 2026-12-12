import { describe, expect, it } from 'vitest'
import type { AccessHolder } from '../access/policies'
import { taskAudience, taskCardsFor, visibleTasks } from './catalog'

const viewer: AccessHolder = { role: 'Viewer', access: { global: ['View'], areas: [] } }
const operator: AccessHolder = { role: 'None', access: { global: [], areas: [{ areaId: 1, permissions: ['View', 'Control', 'AckAlarm'] }] } }
const engineer: AccessHolder = { role: 'None', access: { global: [], areas: [{ areaId: 1, permissions: ['View', 'Configure'] }] } }
const admin: AccessHolder = { role: 'Admin', access: { global: ['Configure', 'System', 'View'], areas: [] } }

describe('task catalog', () => {
  it('maps access to an audience without treating role names as the permission policy', () => {
    expect(taskAudience(viewer)).toBe('viewer')
    expect(taskAudience(operator)).toBe('operator')
    expect(taskAudience(engineer)).toBe('engineer')
    expect(taskAudience(admin)).toBe('admin')
    expect(taskAudience({ role: 'None', access: { global: [], areas: [] } })).toBeNull()
  })

  it('shows at most three role tasks in the intended order', () => {
    expect(taskCardsFor(operator).map(task => task.id)).toEqual(['alarm-triage', 'handover', 'readonly-screen-check'])
    expect(taskCardsFor(viewer).map(task => task.id)).toEqual(['readonly-screen-check', 'alarm-triage', 'live-data-check'])
    expect(taskCardsFor(engineer).map(task => task.id)).toEqual(['first-tag-commission', 'alarm-triage', 'readonly-screen-check'])
    expect(taskCardsFor(admin).map(task => task.id)).toEqual(['site-health-check', 'handover', 'alarm-triage'])
  })

  it('never exposes tasks whose target page policy is unavailable', () => {
    expect(visibleTasks(viewer).map(task => task.id)).not.toContain('first-tag-commission')
    expect(visibleTasks(viewer).map(task => task.id)).not.toContain('site-health-check')
    expect(visibleTasks(engineer).map(task => task.id)).toContain('first-tag-commission')
  })
})