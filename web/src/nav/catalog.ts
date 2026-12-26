import type { Component } from 'vue'
import {
  Aim,
  Bell,
  Box,
  BellFilled,
  Clock,
  Coin,
  Collection,
  Compass,
  Connection,
  CopyDocument,
  Crop,
  Cpu,
  DataBoard,
  DataAnalysis,
  DataLine,
  Document,
  Files,
  FirstAidKit,
  FolderOpened,
  FullScreen,
  Grid,
  Histogram,
  InfoFilled,
  Key,
  Link,
  Message,
  Monitor,
  Odometer,
  Operation,
  Picture,
  PieChart,
  PriceTag,
  SetUp,
  Setting,
  Stopwatch,
  Tickets,
  Timer,
  Tools,
  TrendCharts,
  VideoPlay,
  Warning
} from '@element-plus/icons-vue'
import type { UserAccess } from '../types'
import { allows, type PolicyId } from '../access/policies'

/** 侧栏 / 命令面板 / 总览快捷入口共用的导航目录。 */
export interface NavItemDef {
  id: string
  path: string
  /** i18n key，如 navMenu.overview */
  titleKey: string
  /** i18n key：空格分隔的中英别名，供模糊搜索 */
  keywordsKey: string
  icon: Component
  group: NavGroupId
  /** 与路由 meta.policy 共用同一份策略，不再单独定义 require 口径 */
  policy?: PolicyId
  /** 总览页快捷入口 */
  quick?: boolean
}

type AccessHolder = { role?: string; access?: UserAccess } | null | undefined

export const CONFIG_GROUP_KEY = 'ux.nav.engineering'
export const NAV_GROUPS = {
  monitoring: { titleKey: 'ux.nav.monitoring', icon: Monitor },
  production: { titleKey: 'ux.nav.production', icon: DataAnalysis },
  config: { titleKey: CONFIG_GROUP_KEY, icon: Setting },
  system: { titleKey: 'ux.nav.system', icon: Tools }
} as const
export type NavGroupId = keyof typeof NAV_GROUPS
export const navGroupTitleKey = (group: NavGroupId): string => NAV_GROUPS[group].titleKey

export const NAV_ITEMS: NavItemDef[] = [
  { id: 'overview', path: '/overview', titleKey: 'navMenu.overview', keywordsKey: 'nav.kw.overview', icon: Odometer, group: 'monitoring', quick: true },
  { id: 'health', path: '/health', titleKey: 'healthCenter.title', keywordsKey: 'healthCenter.keywords', icon: DataBoard, group: 'monitoring', policy: 'any-view', quick: true },
  { id: 'project-acceptance', path: '/acceptance', titleKey: 'projectAcceptance.title', keywordsKey: 'projectAcceptance.keywords', icon: Files, group: 'system', policy: 'any-view' },
  { id: 'project-scenarios', path: '/acceptance/scenarios', titleKey: 'projectScenarios.title', keywordsKey: 'projectScenarios.keywords', icon: Stopwatch, group: 'system', policy: 'any-view' },
  { id: 'realtime', path: '/realtime', titleKey: 'navMenu.realtime', keywordsKey: 'nav.kw.realtime', icon: DataLine, group: 'monitoring', quick: true },
  { id: 'screens', path: '/screens', titleKey: 'navMenu.screenCatalog', keywordsKey: 'nav.kw.screens', icon: FullScreen, group: 'monitoring', quick: true },
  { id: 'workspace', path: '/workspace', titleKey: 'workspace.title', keywordsKey: 'workspace.keywords', icon: Collection, group: 'monitoring', policy: 'any-view' },
  { id: 'console', path: '/console', titleKey: 'workbench.navTitle', keywordsKey: 'nav.kw.console', icon: Grid, group: 'monitoring' },
  { id: 'control', path: '/control', titleKey: 'navMenu.operatingPermits', keywordsKey: 'nav.kw.control', icon: Operation, group: 'monitoring', policy: 'any-control', quick: true },
  { id: 'recipes', path: '/recipes', titleKey: 'navMenu.recipeManagement', keywordsKey: 'nav.kw.recipes', icon: Tickets, group: 'production', policy: 'any-view' },
  { id: 'production-batches', path: '/production/batches', titleKey: 'productionBatches.title', keywordsKey: 'nav.kw.productionBatches', icon: Tickets, group: 'production', policy: 'any-view' },
  { id: 'traceability', path: '/traceability', titleKey: 'traceability.title', keywordsKey: 'traceability.keywords', icon: Aim, group: 'production', policy: 'any-view' },
  { id: 'trends', path: '/trends', titleKey: 'navMenu.trends', keywordsKey: 'nav.kw.trends', icon: TrendCharts, group: 'monitoring' },
  { id: 'alarms', path: '/alarms', titleKey: 'navMenu.alarms', keywordsKey: 'nav.kw.alarms', icon: Bell, group: 'monitoring', quick: true },
  { id: 'handover', path: '/handover', titleKey: 'dutyHandover.title', keywordsKey: 'dutyHandover.keywords', icon: Tickets, group: 'monitoring' },
  { id: 'alarm-analytics', path: '/alarm-analytics', titleKey: 'navMenu.alarmAnalytics', keywordsKey: 'nav.kw.alarmAnalytics', icon: PieChart, group: 'monitoring' },
  { id: 'action-degradation', path: '/action-degradation', titleKey: 'navMenu.actionDegradation', keywordsKey: 'nav.kw.actionDegradation', icon: Odometer, group: 'monitoring', policy: 'any-view' },
  { id: 'fault-analysis', path: '/fault-analysis', titleKey: 'faultAnalysis.title', keywordsKey: 'faultAnalysis.keywords', icon: FirstAidKit, group: 'monitoring', policy: 'any-view', quick: true },
  { id: 'equipment-health', path: '/equipment-health', titleKey: 'equipmentHealth.title', keywordsKey: 'equipmentHealth.keywords', icon: Monitor, group: 'monitoring', policy: 'any-view' },
  { id: 'action-timing', path: '/action-timing', titleKey: 'actionTiming.title', keywordsKey: 'actionTiming.keywords', icon: Clock, group: 'monitoring', policy: 'any-view' },
  { id: 'incident-replay', path: '/incident-replay', titleKey: 'incidentReplay.title', keywordsKey: 'incidentReplay.keywords', icon: VideoPlay, group: 'monitoring', policy: 'any-view' },
  { id: 'line-takt', path: '/line-takt', titleKey: 'lineTakt.title', keywordsKey: 'lineTakt.keywords', icon: Timer, group: 'monitoring', policy: 'any-view' },
  { id: 'oee', path: '/oee', titleKey: 'navMenu.oee', keywordsKey: 'nav.kw.oee', icon: Histogram, group: 'production' },
  { id: 'oee-loss-cost', path: '/oee/loss-cost', titleKey: 'navMenu.oeeLossCost', keywordsKey: 'nav.kw.oeeLossCost', icon: Coin, group: 'production', policy: 'any-view' },
  { id: 'production-events', path: '/production/events', titleKey: 'ux.events.title', keywordsKey: 'ux.events.keywords', icon: Timer, group: 'production', policy: 'any-control' },
  { id: 'assets', path: '/assets', titleKey: 'navMenu.assets', keywordsKey: 'nav.kw.assets', icon: Box, group: 'production', policy: 'any-view' },
  { id: 'spc', path: '/spc', titleKey: 'navMenu.spc', keywordsKey: 'nav.kw.spc', icon: TrendCharts, group: 'production', policy: 'any-view' },
  { id: 'quality', path: '/quality', titleKey: 'navMenu.quality', keywordsKey: 'nav.kw.quality', icon: DataAnalysis, group: 'production', policy: 'any-view' },
  { id: 'reports', path: '/reports', titleKey: 'ux.reports.statistics', keywordsKey: 'nav.kw.reports', icon: Document, group: 'production' },
  { id: 'report-center', path: '/report-center', titleKey: 'ux.reports.business', keywordsKey: 'nav.kw.reportCenter', icon: Files, group: 'production' },
  { id: 'calc-jobs', path: '/calc-jobs', titleKey: 'navMenu.calculationJobs', keywordsKey: 'nav.kw.calcJobs', icon: Stopwatch, group: 'production' },
  { id: 'calculation-explain', path: '/calculations/explain', titleKey: 'calculationExplain.title', keywordsKey: 'calculationExplain.keywords', icon: DataAnalysis, group: 'production', policy: 'any-view' },

  { id: 'devices', path: '/config/devices', titleKey: 'navMenu.deviceConfiguration', keywordsKey: 'nav.kw.devices', icon: Cpu, group: 'config', policy: 'any-configure', quick: true },
  { id: 'gateways', path: '/config/gateways', titleKey: 'navMenu.collectionGateways', keywordsKey: 'nav.kw.gateways', icon: Connection, group: 'config', policy: 'global-configure' },
  { id: 'channels', path: '/config/channels', titleKey: 'navMenu.channels', keywordsKey: 'nav.kw.channels', icon: Link, group: 'config', policy: 'global-configure' },
  { id: 'serial-profiles', path: '/config/serial-profiles', titleKey: 'serialProfiles.title', keywordsKey: 'serialProfiles.keywords', icon: Link, group: 'config', policy: 'global-configure' },
  { id: 'hmi-library', path: '/config/hmi-library', titleKey: 'navMenu.symbolsTemplates', keywordsKey: 'nav.kw.hmiLibrary', icon: Picture, group: 'config', policy: 'global-configure' },
  { id: 'layouts', path: '/config/layouts', titleKey: 'workbench.configurationTitle', keywordsKey: 'nav.kw.layouts', icon: Crop, group: 'config', policy: 'global-configure' },
  { id: 'kiosk-playlists', path: '/config/kiosk-playlists', titleKey: 'kioskPlaylists.title', keywordsKey: 'nav.kw.kioskPlaylists', icon: Monitor, group: 'config', policy: 'global-configure' },
  { id: 'object-templates', path: '/config/object-templates', titleKey: 'navMenu.deviceObjectsTemplates', keywordsKey: 'nav.kw.objectTemplates', icon: CopyDocument, group: 'config', policy: 'global-configure' },
  { id: 'industry-templates', path: '/config/industry-templates', titleKey: 'industryTemplates.title', keywordsKey: 'industryTemplates.keywords', icon: Files, group: 'config', policy: 'global-configure' },
  { id: 'tags', path: '/config/tags', titleKey: 'navMenu.tagConfiguration', keywordsKey: 'nav.kw.tags', icon: PriceTag, group: 'config', policy: 'any-configure', quick: true },
  { id: 'project', path: '/config/project', titleKey: 'navMenu.projectManagement', keywordsKey: 'nav.kw.project', icon: FolderOpened, group: 'config', policy: 'any-configure' },
  { id: 'project-sync', path: '/config/project-sync', titleKey: 'projectSync.title', keywordsKey: 'projectSync.keywords', icon: Connection, group: 'config', policy: 'global-configure' },
  { id: 'translation-workbench', path: '/config/translations', titleKey: 'localizationWorkbench.title', keywordsKey: 'localizationWorkbench.keywords', icon: Message, group: 'config', policy: 'global-configure' },
  { id: 'delivery-manual', path: '/config/manual', titleKey: 'manual.title', keywordsKey: 'manual.keywords', icon: Document, group: 'config', policy: 'global-configure' },
  { id: 'acceptance-cases', path: '/acceptance/cases', titleKey: 'acceptanceCases.title', keywordsKey: 'acceptanceCases.keywords', icon: Tickets, group: 'system', policy: 'any-view' },
  { id: 'delivery-checklist', path: '/acceptance/checklist', titleKey: 'deliveryChecklist.title', keywordsKey: 'deliveryChecklist.subtitle', icon: Tickets, group: 'system', policy: 'any-view' },
  { id: 'commissioning', path: '/acceptance/commissioning', titleKey: 'commissioning.title', keywordsKey: 'commissioning.keywords', icon: Tools, group: 'system', policy: 'any-view' },
  { id: 'project-generation', path: '/config/generation', titleKey: 'projectGeneration.title', keywordsKey: 'projectGeneration.keywords', icon: Files, group: 'config', policy: 'global-configure' },
  { id: 'calculations', path: '/config/calculations', titleKey: 'navMenu.calculatedTags', keywordsKey: 'nav.kw.calculations', icon: SetUp, group: 'config', policy: 'any-configure' },
  { id: 'oee-config', path: '/config/oee', titleKey: 'navMenu.oeeConfig', keywordsKey: 'nav.kw.oee', icon: DataBoard, group: 'config', policy: 'any-configure' },
  { id: 'business-semantics', path: '/config/business-semantics', titleKey: 'navMenu.businessSemantics', keywordsKey: 'nav.kw.businessSemantics', icon: DataBoard, group: 'config', policy: 'global-configure' },
  { id: 'rules', path: '/config/rules', titleKey: 'navMenu.alarmRules', keywordsKey: 'nav.kw.rules', icon: Warning, group: 'config', policy: 'any-configure' },
  { id: 'notifications', path: '/config/notifications', titleKey: 'navMenu.alarmNotifications', keywordsKey: 'nav.kw.notifications', icon: Message, group: 'config', policy: 'any-configure' },
  { id: 'annunciators', path: '/config/annunciators', titleKey: 'navMenu.annunciator', keywordsKey: 'nav.kw.annunciators', icon: BellFilled, group: 'config', policy: 'annunciator' },
  { id: 'external-api', path: '/config/external-api', titleKey: 'navMenu.externalApi', keywordsKey: 'nav.kw.externalApi', icon: Link, group: 'system', policy: 'global-system' },

  { id: 'ops', path: '/ops', titleKey: 'navMenu.operationsHa', keywordsKey: 'nav.kw.ops', icon: Compass, group: 'system', policy: 'global-system' },
  { id: 'ha-takeover-integrity', path: '/ops/takeover-integrity', titleKey: 'haIntegrity.title', keywordsKey: 'haIntegrity.keywords', icon: Document, group: 'system', policy: 'global-system' },
  { id: 'license', path: '/license', titleKey: 'license.title', keywordsKey: 'license.keywords', icon: Key, group: 'system', policy: 'system-admin' },
  {
    id: 'system',
    path: '/system',
    titleKey: 'navMenu.systemAdministration',
    keywordsKey: 'nav.kw.system',
    icon: Tools,
    group: 'system',
    policy: 'system-admin'
  },
  {
    id: 'about',
    path: '/about',
    titleKey: 'navMenu.about',
    keywordsKey: 'nav.kw.about',
    icon: InfoFilled,
    group: 'system',
    policy: 'any-view'
  }
]

export function isNavVisible(item: NavItemDef, user: AccessHolder): boolean {
  return allows(user, item.policy)
}

export function visibleNavItems(user: AccessHolder): NavItemDef[] {
  return NAV_ITEMS.filter((item) => isNavVisible(item, user))
}

/** 简易模糊：连续子序列或空格分词全包含（大小写不敏感）。 */
export function fuzzyMatch(haystack: string, needle: string): boolean {
  const h = haystack.toLowerCase()
  const n = needle.trim().toLowerCase()
  if (!n) return true
  if (h.includes(n)) return true
  const parts = n.split(/\s+/).filter(Boolean)
  if (parts.length > 1 && parts.every((p) => h.includes(p))) return true
  // 子序列：alarm → a...l...a...r...m
  let i = 0
  for (const ch of h) {
    if (ch === n[i]) i++
    if (i >= n.length) return true
  }
  return false
}

export function navSearchText(item: NavItemDef, translate: (key: string) => string): string {
  const title = translate(item.titleKey)
  const keywords = translate(item.keywordsKey)
  const parent = translate(navGroupTitleKey(item.group))
  return `${title} ${keywords} ${parent} ${item.path}`
}

export function findNavByPath(path: string): NavItemDef | undefined {
  const bare = path.split(/[?#]/)[0].replace(/\/+$/, '') || '/'
  const normalized = bare.startsWith('/config/screens/') ? '/screens' : bare
  return NAV_ITEMS.find(item => item.path === normalized) ??
    NAV_ITEMS.filter(item => normalized.startsWith(item.path + '/'))
      .sort((a, b) => b.path.length - a.path.length)[0]
}

/** 把路径换成导航目录中的页面标题；没有标题时返回 undefined，调用方再回退到路径。 */
export function navTitleForPath(path: string, translate: (key: string) => string): string | undefined {
  const item = findNavByPath(path)
  return item ? translate(item.titleKey) : undefined
}
