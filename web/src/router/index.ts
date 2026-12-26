import { createRouter, createWebHistory } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import { canOperate } from '../utils'
import { allows, type AccessHolder } from '../access/policies'
import { resolveLandingPath } from '../access/landing'
import { tr } from '../i18n'
import { ensureProtocolCatalog } from '../protocols'
import { readLastText, rememberText } from '../composables/lastChoice'
import { shouldRememberRoute } from './lastVisit'
import { safeRedirect } from '../nav/query'

const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/login', name: 'login', component: () => import('../views/LoginView.vue'), meta: { public: true } },
    // 强制改密是登录后的第一站：不挂在 AppLayout 下，避免未授权的导航与轮询先跑起来。
    { path: '/change-password', name: 'change-password', component: () => import('../views/ChangePasswordView.vue'), meta: { title: tr('passwordChange.title') } },
    { path: '/console/:layoutId?', component: () => import('../views/ConsoleView.vue'), meta: { title: tr('workbench.navTitle') } },
    { path: '/config/layout-preview', component: () => import('../views/LayoutPreviewView.vue'), meta: { title: tr('layoutPreview.runtimePreview'), policy: 'global-configure', suppressAlarmSession: true } },
    { path: '/kiosk/screens/:id', component: () => import('../views/KioskScreenView.vue'), meta: { title: tr('common.kiosk') } },
    { path: '/kiosk/playlists/:id', component: () => import('../views/KioskScreenView.vue'), meta: { title: tr('common.kiosk') } },
    {
      path: '/',
      component: () => import('../layout/AppLayout.vue'),
      children: [
        { path: 'config/layouts', component: () => import('../views/LayoutsView.vue'), meta: { title: tr('workbench.configurationTitle'), policy: 'global-configure' } },
        { path: 'config/kiosk-playlists', component: () => import('../views/KioskPlaylistsView.vue'), meta: { title: tr('kioskPlaylists.title'), policy: 'global-configure' } },
        { path: 'config/hmi-library', component: () => import('../views/HmiLibraryView.vue'), meta: { title: tr('index.symbolsTemplates'), policy: 'global-configure' } },
        { path: 'config/object-templates', component: () => import('../views/ObjectTemplatesView.vue'), meta: { title: tr('index.deviceObjectsTemplates'), policy: 'global-configure' } },
        { path: 'config/industry-templates', component: () => import('../views/IndustryTemplatesView.vue'), meta: { title: tr('industryTemplates.title'), policy: 'global-configure' } },
        { path: 'config/gateways', component: () => import('../views/GatewaysView.vue'), meta: { title: tr('index.collectionGateways'), policy: 'global-configure' } },
        { path: 'calc-jobs', component: () => import('../views/CalcJobsView.vue'), meta: { title: tr('index.calculationJobs') } },
        { path: 'calculations/explain', component: () => import('../views/CalculationExplainView.vue'), meta: { title: tr('calculationExplain.title'), policy: 'any-view' } },
        { path: 'tags/diagnostics', component: () => import('../views/TagDiagnosticsView.vue'), meta: { title: tr('tagDiagnostics.title'), policy: 'any-view' } },
        { path: 'report-center', component: () => import('../views/ReportCenterView.vue'), meta: { title: tr('ux.reports.business') } },
        { path: 'config/calculations', component: () => import('../views/CalculationsView.vue'), meta: { title: tr('index.calculatedTags'), policy: 'any-configure' } },
        { path: 'config/oee', component: () => import('../views/OeeConfigView.vue'), meta: { title: tr('navMenu.oeeConfig'), policy: 'any-configure' } },
        { path: 'config/business-semantics', component: () => import('../views/BusinessSemanticsView.vue'), meta: { title: tr('navMenu.businessSemantics'), policy: 'global-configure' } },
        { path: 'config/object-templates/:id', component: () => import('../views/ObjectTemplateEditorView.vue'), meta: { title: tr('index.deviceTemplateEditor'), policy: 'global-configure' } },
        { path: 'screens', component: () => import('../views/ScreensView.vue'), meta: { title: tr('navMenu.screenCatalog') } },
        { path: 'workspace', component: () => import('../views/ScreenWorkspaceView.vue'), meta: { title: tr('workspace.title'), policy: 'any-view' } },
        { path: 'screens/:id', component: () => import('../views/ScreenRunView.vue'), meta: { title: tr('common.screenRun') } },
        { path: 'config/screens/:id', component: () => import('../views/ScreenDesignerView.vue'), meta: { title: tr('index.screenDesigner'), policy: 'any-configure' } },
        { path: 'license', name: 'license', component: () => import('../views/LicenseView.vue'), meta: { title: tr('license.title') } },
        { path: 'overview', name: 'overview', component: () => import('../views/OverviewView.vue'), meta: { title: tr('index.overview') } },
        { path: 'about', name: 'about', component: () => import('../views/AboutView.vue'), meta: { title: tr('navMenu.about'), policy: 'any-view' } },
        { path: 'health', name: 'system-health', component: () => import('../views/SystemHealthOverview.vue'), meta: { title: tr('healthCenter.title'), policy: 'any-view' } },
        { path: 'acceptance', name: 'project-acceptance', component: () => import('../views/ProjectAcceptanceView.vue'), meta: { title: tr('projectAcceptance.title'), policy: 'any-view' } },
        { path: 'acceptance/scenarios', name: 'project-scenarios', component: () => import('../views/ProjectScenariosView.vue'), meta: { title: tr('projectScenarios.title'), policy: 'any-view' } },
        {
          path: 'realtime',
          name: 'realtime',
          component: () => import('../views/RealtimeView.vue'),
          meta: { title: tr('index.realtime') }
        },
        { path: 'recipes', name: 'recipes', component: () => import('../views/RecipesView.vue'), meta: { title: tr('index.recipeManagement'), policy: 'any-view' } },
        { path: 'recipes/downloads/:id', name: 'recipe-download-check', component: () => import('../views/RecipePartialCheckView.vue'), meta: { title: tr('recipesView.partialCheckTitle'), policy: 'any-view' } },
        { path: 'production/batches', name: 'production-batches', component: () => import('../views/ProductionBatchesView.vue'), meta: { title: tr('productionBatches.title'), policy: 'any-view' } },
        { path: 'traceability', name: 'traceability', component: () => import('../views/TraceabilityView.vue'), meta: { title: tr('traceability.title'), policy: 'any-view' } },
        { path: 'control', name: 'control', component: () => import('../views/ControlView.vue'), meta: { title: tr('index.operatingPermits'), policy: 'any-control' } },
        { path: 'trends', name: 'trends', component: () => import('../views/TrendsView.vue'), meta: { title: tr('index.trends') } },
        { path: 'alarms', name: 'alarms', component: () => import('../views/AlarmsView.vue'), meta: { title: tr('index.alarms') } },
        { path: 'handover', name: 'handover', component: () => import('../views/HandoverView.vue'), meta: { title: tr('dutyHandover.title') } },
        { path: 'alarm-analytics', name: 'alarm-analytics', component: () => import('../views/AlarmAnalyticsView.vue'), meta: { title: tr('index.alarmAnalytics') } },
        { path: 'action-degradation', name: 'action-degradation', component: () => import('../views/ActionDegradationView.vue'), meta: { title: tr('actionDegradation.title'), policy: 'any-view' } },
        { path: 'fault-analysis', name: 'fault-analysis', component: () => import('../views/FaultAnalysisView.vue'), meta: { title: tr('faultAnalysis.title'), policy: 'any-view' } },
        { path: 'equipment-health', name: 'equipment-health', component: () => import('../views/EquipmentHealthView.vue'), meta: { title: tr('equipmentHealth.title'), policy: 'any-view' } },
        { path: 'action-timing', name: 'action-timing', component: () => import('../views/ActionTimingView.vue'), meta: { title: tr('actionTiming.title'), policy: 'any-view' } },
        { path: 'incident-replay', name: 'incident-replay', component: () => import('../views/IncidentReplayView.vue'), meta: { title: tr('incidentReplay.title'), policy: 'any-view' } },
        { path: 'line-takt', name: 'line-takt', component: () => import('../views/LineTaktView.vue'), meta: { title: tr('lineTakt.title'), policy: 'any-view' } },
        { path: 'oee', name: 'oee', component: () => import('../views/OeeView.vue'), meta: { title: tr('navMenu.oee') } },
        { path: 'oee/loss-cost', name: 'oee-loss-cost', component: () => import('../views/OeeLossCostView.vue'), meta: { title: tr('navMenu.oeeLossCost'), policy: 'any-view' } },
        { path: 'production/events', name: 'production-events', component: () => import('../views/OeeConfigView.vue'), props: { operationsOnly: true }, meta: { title: tr('ux.events.title'), policy: 'any-control' } },
        { path: 'assets', name: 'assets', component: () => import('../views/AssetsView.vue'), meta: { title: tr('assets.title'), policy: 'any-view' } },
        { path: 'spc', name: 'spc', component: () => import('../views/SpcView.vue'), meta: { title: tr('spc.title'), policy: 'any-view' } },
        { path: 'quality', name: 'quality', component: () => import('../views/QualityView.vue'), meta: { title: tr('quality.title'), policy: 'any-view' } },
        { path: 'config/notifications', name: 'notifications', component: () => import('../views/NotificationsView.vue'), meta: { title: tr('index.alarmNotifications'), policy: 'any-configure' } },
        { path: 'config/annunciators', name: 'annunciators', component: () => import('../views/AnnunciatorView.vue'), meta: { title: tr('navMenu.annunciator'), policy: 'annunciator' } },
        { path: 'config/external-api', name: 'external-api', component: () => import('../views/ExternalApiView.vue'), meta: { title: tr('navMenu.externalApi'), policy: 'global-system' } },
        { path: 'reports', name: 'reports', component: () => import('../views/ReportsView.vue'), meta: { title: tr('ux.reports.statistics') } },
        {
          path: 'config/devices',
          name: 'devices',
          component: () => import('../views/DevicesView.vue'),
          meta: { title: tr('index.deviceConfiguration'), policy: 'any-configure' }
        },
        {
          path: 'config/channels',
          name: 'channels',
          component: () => import('../views/ChannelsView.vue'),
          meta: { title: tr('navMenu.channels'), policy: 'global-configure' }
        },
        {
          path: 'config/serial-profiles',
          name: 'serial-profiles',
          component: () => import('../views/SerialProfilesView.vue'),
          meta: { title: tr('serialProfiles.title'), policy: 'global-configure' }
        },
        {
          path: 'config/project',
          name: 'project',
          component: () => import('../views/ProjectView.vue'),
          meta: { title: tr('index.projectManagement'), policy: 'any-configure' }
        },
        {
          path: 'config/project-sync',
          name: 'project-sync',
          component: () => import('../views/ProjectSyncView.vue'),
          meta: { title: tr('projectSync.title'), policy: 'global-configure' }
        },
        {
          path: 'config/translations',
          name: 'translation-workbench',
          component: () => import('../views/TranslationWorkbenchView.vue'),
          meta: { title: tr('localizationWorkbench.title'), policy: 'global-configure' }
        },
        {
          path: 'config/manual',
          name: 'delivery-manual',
          component: () => import('../views/ManualView.vue'),
          meta: { title: tr('manual.title'), policy: 'global-configure' }
        },
        {
          path: 'acceptance/cases',
          name: 'acceptance-cases',
          component: () => import('../views/AcceptanceCaseView.vue'),
          meta: { title: tr('acceptanceCases.title'), policy: 'any-view' }
        },
        {
          path: 'acceptance/checklist',
          name: 'delivery-checklist',
          component: () => import('../views/DeliveryChecklistView.vue'),
          meta: { title: tr('deliveryChecklist.title'), policy: 'any-view' }
        },
        {
          path: 'acceptance/commissioning',
          name: 'commissioning',
          component: () => import('../views/CommissioningView.vue'),
          meta: { title: tr('commissioning.title'), policy: 'any-view' }
        },
        { path: 'config/generation', name: 'project-generation', component: () => import('../views/ProjectGenerationView.vue'), meta: { title: tr('projectGeneration.title'), policy: 'global-configure' } },
        {
          path: 'config/tags',
          name: 'tags',
          component: () => import('../views/TagsView.vue'),
          meta: { title: tr('index.tagConfiguration'), policy: 'any-configure' }
        },
        {
          path: 'config/rules',
          name: 'rules',
          component: () => import('../views/AlarmRulesView.vue'),
          meta: { title: tr('index.alarmRules'), policy: 'any-configure' }
        },
        { path: 'ops', name: 'ops', component: () => import('../views/OpsView.vue'), meta: { title: tr('index.operationsHa'), policy: 'global-system' } },
        { path: 'ops/takeover-integrity', name: 'ha-takeover-integrity', component: () => import('../views/HaTakeoverIntegrityView.vue'), meta: { title: tr('haIntegrity.title'), policy: 'global-system' } },
        {
          path: 'system',
          name: 'system',
          component: () => import('../views/SystemView.vue'),
          meta: { title: tr('index.systemAdministration'), policy: 'system-admin' }
        },
        // 未知地址给出可解释的落点，而不是静默把人送回总览
        { path: ':pathMatch(.*)*', component: () => import('../views/NotFoundView.vue'), meta: { title: tr('uxShell.notFoundTitle') } }
      ]
    }
  ]
})

// 每位登录用户在本机记住最后一次停留的应用内页面，下次从根地址或重新登录时直接回到这里。
// 只记路径不记查询串：筛选条件等临时参数的还原交给各页面自己的记忆逻辑。
const LAST_ROUTE_KEY = 'route'

function lastVisitedPath(user: AccessHolder): string | null {
  const saved = readLastText(LAST_ROUTE_KEY)
  if (!saved) return null
  const target = router.resolve(saved)
  // 地址已不存在（落到兜底路由）、是公开页/改密页或当前用户无权限时，按默认首页处理。
  if (!target.matched.length) return null
  if (target.matched.some(record => record.path === '/:pathMatch(.*)*')) return null
  if (target.meta.public || target.name === 'change-password') return null
  return allows(user, target.meta.policy) ? target.fullPath : null
}

/** 登录后或访问根地址时的落点：优先上次停留页面，否则回到角色默认首页。 */
export async function startPath(user: AccessHolder): Promise<string> {
  return lastVisitedPath(user) ?? await resolveLandingPath(user)
}

// 浏览器标签标题跟随路由，便于多标签页识别与屏幕阅读器播报当前页面。
router.afterEach((to) => {
  const title = typeof to.meta.title === 'string' ? to.meta.title : ''
  document.title = title ? `${title} · SCADA` : 'SCADA'
  // 主框架页面和控制室布局记入上次访问；Kiosk、布局预览、登录/改密和未知地址不记。
  if (shouldRememberRoute(to) && !to.meta.public) rememberText(LAST_ROUTE_KEY, to.path)
})

router.beforeEach(async (to) => {
  const auth = useAuthStore()

  const afterDemoSession = async (entered: boolean, localeChanged: boolean) => {
    if (!entered) return null
    const landing = await startPath(auth.user)
    const target = to.name === 'login'
      ? safeRedirect(to.query.redirect, landing)
      : (to.path === '/' ? landing : to.fullPath)
    if (localeChanged) {
      location.replace(target)
      return false
    }
    return target !== to.fullPath ? target : true
  }

  // 页面刷新后内存 Access Token 为空：先用 HttpOnly Refresh Cookie 静默恢复会话。
  await auth.bootstrapSession()

  if (!auth.token) {
    const demo = await auth.enterDemoSession()
    const next = await afterDemoSession(demo.entered, demo.localeChanged)
    if (next !== null) return next
    if (to.meta.public) return true
    return { name: 'login', query: { redirect: to.fullPath } }
  }

  if (to.meta.public) return true

  try {
    await auth.ensureUser()
  } catch {
    // 令牌失效后，演示模式再签发一次默认管理员会话；否则仍回登录页并记住原地址。
    const demo = await auth.enterDemoSession()
    const next = await afterDemoSession(demo.entered, demo.localeChanged)
    if (next !== null) return next
    return { name: 'login', query: { redirect: to.fullPath } }
  }

  // 未改密前服务端只放行「查自己」与「改密」，前端先把人送到改密页，
  // 否则每进一个页面都会撞一次 428 提示。改完再回原来要去的地方。
  if (auth.mustChangePassword && to.name !== 'change-password') {
    return { name: 'change-password', query: { redirect: to.fullPath } }
  }
  // 已改密的账号仍可从账户菜单主动打开改密页；提交成功后由页面跳回 redirect 或首页。
  if (to.name === 'change-password') {
    try { await auth.confirmSession() } catch { return true }
  }

  if (!auth.mustChangePassword) {
    try { await ensureProtocolCatalog() } catch { /* App renders a blocking recovery screen with an explicit retry. */ }
  }

  if (to.path === '/') return await startPath(auth.user)

  // 路由与导航共用同一份策略表；路径前缀、页面特判不再参与判权。
  if (!allows(auth.user, to.meta.policy)) {
    const landing = await resolveLandingPath(auth.user)
    // 落地页本身被拒绝时不再重定向，否则 denied 带上自己会形成无限重定向
    if (to.path === landing) return true
    // AppLayout 用 findNavByPath 把 denied 路径显示成页面中文名。
    return { path: landing, query: { denied: to.fullPath } }
  }

  return true
})

export { canOperate }
export default router
