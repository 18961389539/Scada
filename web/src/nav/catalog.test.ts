import { describe, expect, it } from 'vitest'
import zhJson from '../i18n/locales/zh-CN.json'
import enJson from '../i18n/locales/en-US.json'
import zhFlow from '../i18n/locales/zh-CN'
import enFlow from '../i18n/locales/en-US'
import { NAV_ITEMS, navTitleForPath } from './catalog'

describe('navigation labels', () => {
  it('names the three screen paths distinctly, and uses permit wording for lockouts', () => {
    expect(NAV_ITEMS.find(item => item.id === 'screens')?.titleKey).toBe('navMenu.screenCatalog')
    expect(NAV_ITEMS.find(item => item.id === 'workspace')?.titleKey).toBe('workspace.title')
    expect(NAV_ITEMS.find(item => item.id === 'console')?.titleKey).toBe('workbench.navTitle')
    expect(NAV_ITEMS.find(item => item.id === 'control')?.titleKey).toBe('navMenu.operatingPermits')

    expect(enJson.navMenu.screenCatalog).toBe('Screen catalog')
    expect(enJson.workspace.title).toBe('Multi-tab monitor')
    expect(enFlow.workbench.navTitle).toBe('Control room layout')
    expect(enJson.navMenu.operatingPermits).toBe('Operating permits')

    expect(zhJson.navMenu.screenCatalog).not.toBe(zhJson.index.processScreens)
    expect(zhJson.workspace.title).not.toBe(zhFlow.workbench.runtimeTitle)
    expect(zhJson.navMenu.operatingPermits).not.toBe(zhJson.index.processScreens)
    expect(zhJson.navMenu.operatingPermits).toBeTruthy()
    expect(zhFlow.workbench.navTitle).toBeTruthy()
  })

})

describe('navTitleForPath', () => {
  const translate = (key: string) => ({
    'navMenu.externalApi': '对外接口',
    'navMenu.alarms': '报警',
    'dutyHandover.title': '值班摘要'
  }[key] ?? key)

  it('uses the navigation title and falls back when the path is unknown', () => {
    expect(navTitleForPath('/config/external-api', translate)).toBe('对外接口')
    expect(navTitleForPath('/config/external-api?x=1', translate)).toBe('对外接口')
    expect(navTitleForPath('/alarms?state=unack', translate)).toBe('报警')
    expect(navTitleForPath('/handover', translate)).toBe('值班摘要')
    expect(navTitleForPath('/not-a-page', translate)).toBeUndefined()
  })
})
