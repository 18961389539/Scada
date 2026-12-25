import axios from 'axios'
import { tr } from '../i18n'
import { isMobileUserAgent } from '../clientKind'
import { currentRedirectTarget } from '../nav/query'
import { invalidateCatalogs, writeInvalidatesCatalogs } from './catalogCache'
import { parseApiError, type StructuredApiError } from './apiError'

export interface SessionUpdate {
  token: string
  expiresAt?: string
  user?: unknown
  csrfToken?: string
  /** 会话被清空（登出或续期失败）：订阅方需要同步清掉用户态。 */
  cleared?: boolean
}

type SessionListener = (update: SessionUpdate) => void
let sessionListener: SessionListener | null = null

// 续期发生在 axios 拦截器里，不能直接 import Pinia store（会和 http 循环引用）。
// 登录状态在创建时注册，把新令牌和用户写回内存，避免 persist() 用旧令牌盖掉续期结果。
export function bindSessionListener(listener: SessionListener): void {
  sessionListener = listener
}

function notifySession(update: SessionUpdate): void {
  sessionListener?.(update)
}

export const TOKEN_KEY = 'scada_token'
export const USER_KEY = 'scada_user'
export const EXPIRES_KEY = 'scada_token_expires'
export const MONITOR_ONLY_KEY = 'scada_monitor_only'
export const SHARED_WORKSTATION_KEY = 'scada_shared_workstation'
export const REFRESH_COOKIE = 'scada_refresh'
export const CSRF_COOKIE = 'scada_csrf'
export const CSRF_HEADER = 'X-Scada-CSRF'

export function isSharedWorkstation(): boolean {
  try { return localStorage.getItem(SHARED_WORKSTATION_KEY) === '1' } catch { return false }
}

export function setSharedWorkstation(on: boolean): void {
  try {
    if (on) localStorage.setItem(SHARED_WORKSTATION_KEY, '1')
    else localStorage.removeItem(SHARED_WORKSTATION_KEY)
  } catch { /* 存储不可用时退回普通模式 */ }
  // 公共工位标记参与服务端续期校验，切换时必须结束当前会话并重新登录。
  clearStoredSession()
}

function safeStore(store: Storage): Storage | null {
  try { return typeof store === 'undefined' ? null : store } catch { return null }
}

// 公共工位：非敏感的用户信息/到期时间只放 sessionStorage（关标签页即清）；普通工位放 localStorage。
// JWT 与普通工位会话凭据一律不落 Web Storage，只保存在内存里。
function sessionStore(): Storage {
  if (isSharedWorkstation() && typeof sessionStorage !== 'undefined') return sessionStorage
  return localStorage
}

function readCookie(name: string): string {
  if (typeof document === 'undefined') return ''
  try {
    const prefix = `${name}=`
    for (const part of document.cookie.split(';')) {
      const item = part.trim()
      if (item.startsWith(prefix)) return decodeURIComponent(item.slice(prefix.length))
    }
  } catch { /* 无法读取 Cookie 时仍可用内存中的 CSRF 令牌 */ }
  return ''
}

// 内存态短期 Access Token：XSS 即使拿到脚本执行权，也只是当前页面存活期内可用，
// 关标签页/刷新即丢，无法像 localStorage 那样被长期窃取和离线重放。
let accessToken = ''
let accessExpiresMs = 0
let csrfToken = ''

export function readStoredToken(): string {
  // 仅 E2E 测试构建（--mode e2e）支持从 localStorage 注入现成令牌；生产构建已折叠掉此分支。
  if (typeof __SCADA_E2E_TOKEN__ !== 'undefined' && __SCADA_E2E_TOKEN__) {
    try { return localStorage.getItem(TOKEN_KEY) ?? accessToken } catch { return accessToken }
  }
  return accessToken
}

export function readCsrfToken(): string {
  return csrfToken || readCookie(CSRF_COOKIE)
}

export function storeToken(token: string): void {
  accessToken = token
}

export function storeCsrfToken(token: string): void {
  csrfToken = token
}

export function readStoredUser(): string | null {
  try { return sessionStore().getItem(USER_KEY) } catch { return null }
}

export function readStoredExpires(): string | null {
  try { return sessionStore().getItem(EXPIRES_KEY) } catch { return null }
}

export function storeUser(user: unknown): void {
  try { sessionStore().setItem(USER_KEY, JSON.stringify(user)) } catch { /* ignore */ }
}

export function storeExpires(expiresAt: string): void {
  const parsed = Date.parse(expiresAt)
  accessExpiresMs = Number.isFinite(parsed) ? parsed : 0
  try { sessionStore().setItem(EXPIRES_KEY, expiresAt) } catch { /* ignore */ }
}

// 切换账号/登出时两个存储一起清：顺带清理旧版本遗留在 localStorage/sessionStorage 的 JWT。
export function clearStoredSession(): void {
  accessToken = ''
  accessExpiresMs = 0
  csrfToken = ''
  for (const store of [safeStore(localStorage), safeStore(sessionStorage)]) {
    if (!store) continue
    try {
      store.removeItem(TOKEN_KEY)
      store.removeItem(USER_KEY)
      store.removeItem(EXPIRES_KEY)
    } catch { /* ignore */ }
  }
  notifySession({ token: '', cleared: true })
}

let monitorOnlySession: boolean | null = null

export function setMonitorOnlyClient(on: boolean): void {
  monitorOnlySession = null
  try {
    if (on) localStorage.setItem(MONITOR_ONLY_KEY, '1')
    else localStorage.removeItem(MONITOR_ONLY_KEY)
  } catch { /* 私密模式或存储不可用时仍可走 URL 参数 */ }
}

/** 会话级覆盖：不写 localStorage。预览或临时只读用，离开时传 null 恢复。 */
export function setMonitorOnlySession(on: boolean | null): void {
  monitorOnlySession = on
}

export function isMonitorOnlyClient(): boolean {
  if (monitorOnlySession === true) return true
  if (monitorOnlySession === false) return false
  try {
    if (typeof window !== 'undefined' && new URLSearchParams(window.location.search).get('monitorOnly') === '1') return true
    return localStorage.getItem(MONITOR_ONLY_KEY) === '1'
  } catch {
    return false
  }
}


export const API_VERSION = '1'

export const http = axios.create({
  baseURL: '/api',
  timeout: 30000,
  // 让 HttpOnly Refresh Cookie 与 CSRF Cookie 随同源请求发送；外部 REST 使用独立 Bearer/API Key，不经过本实例。
  withCredentials: true,
  headers: { 'X-Scada-Api-Version': API_VERSION }
})

// 令牌到期前 5 分钟主动续期：控制台跨班运行不应该在班中被踢回登录页、丢掉区域与面板状态。
const REFRESH_WINDOW_MS = 5 * 60 * 1000
let refreshInFlight: Promise<string | null> | null = null

function isAuthEndpoint(url?: string): boolean {
  return !!url && (url.includes('/auth/login') || url.includes('/auth/demo-session')
    || url.includes('/auth/site-info') || url.includes('/auth/refresh'))
}

function isSafeMethod(method?: string): boolean {
  const m = (method ?? 'get').toLowerCase()
  return m === 'get' || m === 'head' || m === 'options' || m === 'trace'
}

function tokenExpiresAt(): number {
  const parsed = Date.parse(readStoredExpires() ?? '')
  return Number.isFinite(parsed) ? parsed : 0
}

interface SessionPayload { token?: string; expiresAt?: string; user?: unknown; csrfToken?: string }

function applySession(data: SessionPayload): string | null {
  if (!data?.token) return null
  accessToken = data.token
  if (data.csrfToken) csrfToken = data.csrfToken
  if (data.expiresAt) storeExpires(data.expiresAt)
  if (data.user) storeUser(data.user)
  notifySession({ token: data.token, expiresAt: data.expiresAt, user: data.user, csrfToken: data.csrfToken })
  return data.token
}

// 单飞续期：并发请求同时到期时只发一次 POST。用裸 axios，避免再次进入本拦截器。
// 鉴权凭据是 HttpOnly Refresh Cookie（不读、不写 localStorage），CSRF 令牌随自定义头回送。
export async function refreshSession(): Promise<string | null> {
  if (refreshInFlight) return refreshInFlight
  refreshInFlight = (async () => {
    try {
      const locale = localStorage.getItem('scada_locale') || 'zh-CN'
      const headers: Record<string, string> = { 'X-Scada-Locale': locale }
      const csrf = readCsrfToken()
      if (csrf) headers[CSRF_HEADER] = csrf
      if (isSharedWorkstation()) headers['X-Scada-Shared-Workstation'] = '1'
      const response = await axios.post<SessionPayload>('/api/auth/refresh', null, {
        withCredentials: true,
        headers,
        timeout: 15000
      })
      const token = applySession(response.data)
      if (!token) clearStoredSession()
      return token
    } catch {
      clearStoredSession()
      return null
    } finally {
      refreshInFlight = null
    }
  })()
  return refreshInFlight
}

// 只有进入续期窗口才主动换令牌；旧会话没有到期时间时交给 401 兜底，避免每次请求都续期。
// 页面刷新后内存为空，但有缓存的用户信息说明刚刚登录过：用 HttpOnly Cookie 静默恢复会话。
export async function freshToken(): Promise<string | null> {
  if (!accessToken) {
    if (typeof __SCADA_E2E_TOKEN__ !== 'undefined' && __SCADA_E2E_TOKEN__) {
      const injected = readStoredToken()
      if (injected) return injected
    }
    if (!readStoredUser()) return null
    return await refreshSession()
  }
  const expires = accessExpiresMs || tokenExpiresAt()
  if (expires === 0 || Date.now() < expires - REFRESH_WINDOW_MS) return accessToken
  return (await refreshSession()) ?? accessToken
}

http.interceptors.request.use(async (config) => {
  if (!isAuthEndpoint(config.url)) {
    const token = await freshToken()
    if (token) config.headers.Authorization = `Bearer ${token}`
  }
  const csrf = readCsrfToken()
  if (csrf && !isSafeMethod(config.method)) config.headers[CSRF_HEADER] = csrf
  // 公共工位声明：登录接口据此签发更短的会话，其余请求保持一致。
  if (isSharedWorkstation()) config.headers['X-Scada-Shared-Workstation'] = '1'
  // 本机登记的工作站：服务端据此执行“只监视工位不能下发”的策略。
  const workstation = localStorage.getItem('scada_workstation')
  const workstationId = localStorage.getItem('scada_workstation_id')
  if (workstationId != null) config.headers['X-Scada-Workstation-Id'] = workstationId
  if (workstation) config.headers['X-Scada-Workstation'] = workstation
  // 界面语言：服务端据此翻译错误提示与报表表头。
  const locale = localStorage.getItem('scada_locale') || 'zh-CN'
  config.headers['X-Scada-Locale'] = locale
  // 移动端按设备类型声明，不按窗口宽度：与 isMobileUserAgent / 服务端判定一致。
  if (isMobileUserAgent()) config.headers['X-Scada-Client'] = 'mobile'
  if (isMonitorOnlyClient()) config.headers['X-Scada-Monitor-Only'] = '1'
  return config
})

// 401/428 是整页跳转：把当前地址带进 redirect，重新认证后能回到原页面（含查询参数与锚点），
// 而不是每次都退回默认首页、丢掉已选的设备和时间范围。认证页自身不参与回跳（见 currentRedirectTarget）。
function goToAuthPage(path: string, options?: { expired?: boolean }): void {
  const from = currentRedirectTarget()
  const query = new URLSearchParams()
  if (from) query.set('redirect', from)
  // 会话过期是被动登出：登录页要说明原因，否则用户只看到一张空白表单。
  if (options?.expired) query.set('expired', '1')
  const text = query.toString()
  location.href = text ? `${path}?${text}` : path
}

http.interceptors.response.use(
  (response) => {
    if (writeInvalidatesCatalogs(response.config.method, response.config.url)) invalidateCatalogs()
    return response
  },
  async (error) => {
    const status = error.response?.status
    const config = error.config as (import('axios').InternalAxiosRequestConfig & { _retried?: boolean }) | undefined
    // 写请求失败也可能已部分落库（批量导入、超时后服务端仍完成），目录同样作废。
    if (writeInvalidatesCatalogs(config?.method, config?.url)) invalidateCatalogs()
    // 401 先尝试续期并重试一次原请求；只有续期也失败才按会话过期处理。
    if (status === 401 && config && !config._retried && !isAuthEndpoint(config.url)) {
      const token = await refreshSession()
      if (token) {
        config._retried = true
        config.headers.Authorization = `Bearer ${token}`
        const csrf = readCsrfToken()
        if (csrf) config.headers[CSRF_HEADER] = csrf
        return http(config)
      }
    }
    if (status === 401) {
      clearStoredSession()
      if (!location.pathname.startsWith('/login')) {
        goToAuthPage('/login', { expired: true })
      }
    }
    // 428 = 还没改出厂口令。路由守卫已经会拦，这里兜住「缓存的用户信息还没带标记」的情况。
    if (error.response?.status === 428 && !location.pathname.startsWith('/change-password')) {
      const raw = readStoredUser()
      if (raw) {
        try {
          const stored = JSON.parse(raw) as { mustChangePassword?: boolean }
          stored.mustChangePassword = true
          storeUser(stored)
        } catch { /* 缓存坏了就只跳转，改密页会再向服务端确认 */ }
      }
      goToAuthPage('/change-password')
    }
    return Promise.reject(error)
  }
)

// 具体原因可能落在 message（自定义错误）、detail（ProblemDetails）或 errors（逐条校验）里。
// 只读 message/title 会把 ASP.NET 的通用英文短语（Bad Request、Service Unavailable、Conflict）显示给中文界面，
// 而 Results.Problem("…") 把中文原因放在 detail，errors 数组则来自批量保存/发布校验。
export function serverMessage(body: unknown): string {
  if (!body || typeof body !== 'object') return ''
  const data = body as { message?: unknown; detail?: unknown; title?: unknown; errors?: unknown }
  const text = (value: unknown) => (typeof value === 'string' && value.trim() ? value.trim() : '')
  const message = text(data.message)
  if (message) return message
  const detail = text(data.detail)
  if (detail) return detail
  if (Array.isArray(data.errors)) {
    const list = data.errors.filter((item): item is string => !!text(item))
    if (list.length) return list.join('；')
  }
  return text(data.title)
}

const ERROR_MESSAGE_KEYS: Record<string, string> = {
  bad_request: 'badRequest',
  invalid_argument: 'invalidArgument',
  invalid_cursor: 'invalidArgument',
  validation_failed: 'validationFailed',
  unauthorized: 'unauthorized',
  invalid_credentials: 'invalidCredentials',
  forbidden: 'forbidden',
  csrf_invalid: 'csrfInvalid',
  must_change_password: 'mustChangePassword',
  license_blocked: 'licenseBlocked',
  license_quota_exceeded: 'licenseQuotaExceeded',
  not_found: 'notFound',
  route_not_found: 'routeNotFound',
  conflict: 'conflict',
  state_conflict: 'conflict',
  config_revision_conflict: 'configRevisionConflict',
  version_conflict: 'versionConflict',
  concurrency_conflict: 'concurrencyConflict',
  idempotency_key_conflict: 'idempotencyKeyConflict',
  database_unavailable: 'databaseUnavailable',
  database_timeout: 'databaseTimeout',
  device_timeout: 'deviceTimeout',
  external_device_timeout: 'externalDeviceTimeout',
  gateway_timeout: 'externalDeviceTimeout',
  request_timeout: 'requestTimeout',
  rate_limited: 'rateLimited',
  service_unavailable: 'serviceUnavailable',
  bad_gateway: 'serviceUnavailable',
  internal_error: 'internalError',
  platform_not_supported: 'platformNotSupported',
  standby_read_only: 'standbyReadOnly',
  control_interlock_failed: 'controlInterlockFailed',
  'control.feedback_timeout': 'controlFeedbackTimeout',
  'control.command.result_unknown': 'controlOutcomeUnknown',
  'control.device_local': 'controlDeviceLocal',
  'control.lockout_no_operate': 'controlLockoutNoOperate',
  'control.lockout_maintenance': 'controlLockoutMaintenance',
  'control.confirm_required': 'controlConfirmRequired',
  query_budget_exhausted: 'rateLimited',
  history_query_busy: 'rateLimited',
  history_query_timeout: 'requestTimeout',
  export_row_limit_exceeded: 'exportRowLimitExceeded'
}

function localizedCodeMessage(code: string | undefined): string {
  if (!code) return ''
  const key = ERROR_MESSAGE_KEYS[code]
  if (!key) return ''
  const path = `requestErrors.codes.${key}`
  const text = tr(path)
  return text === path ? '' : text
}

function appendTrace(text: string, traceId: string | undefined): string {
  return traceId ? text + tr('requestErrors.withTrace', [traceId]) : text
}

function responseBodyMessage(body: unknown, fallback: string): string {
  const api = parseApiError(body)
  const server = serverMessage(body)
  if (server) return appendTrace(server, api?.traceId)
  const byCode = localizedCodeMessage(api?.code)
  return byCode ? appendTrace(byCode, api?.traceId) : fallback
}

type RequestError = {
  response?: { status?: number; data?: unknown }
  code?: string
  message?: string
}

export interface ItemPage<T> { items: T[]; more: boolean; moreKnown: boolean; next: number | null }

// 服务端用响应头标出还有没有更早的一页。旧的模拟响应没有这个头时，满页就当作还有。
export function readPage<T>(response: { data: T[]; headers: unknown }): ItemPage<T> {
  const text = (name: string) => {
    const headers = response.headers
    let value: unknown
    if (headers && typeof headers === 'object' && typeof (headers as { get?: unknown }).get === 'function') value = (headers as { get(name: string): unknown }).get(name)
    else if (headers && typeof headers === 'object') {
      const record = headers as Record<string, unknown>
      value = record[name] ?? record[name.toLowerCase()]
    }
    return value == null ? '' : String(Array.isArray(value) ? value[0] : value)
  }
  const moreText = text('x-scada-more')
  const nextText = text('x-scada-next')
  const next = nextText === '' ? null : Number(nextText)
  return { items: response.data, more: moreText === '1', moreKnown: moreText === '0' || moreText === '1', next: Number.isFinite(next) ? next : null }
}

export function continueFrom<T extends { id: number }>(page: ItemPage<T>, pageSize: number): { more: boolean; next: number | null } {
  const more = page.moreKnown ? page.more : page.items.length >= pageSize
  if (!more) return { more: false, next: null }
  const next = page.next ?? page.items[page.items.length - 1]?.id ?? null
  return { more: next != null, next }
}

export function errorMessage(error: unknown, fallback = tr('http.operationFailed')): string {
  const err = error as RequestError
  const api = parseApiError(error)
  const data = err.response?.data as { traceId?: string; issues?: { code?: string }[] } | undefined
  if (api?.code === 'config_revision_conflict'
    || api?.code === 'version_conflict'
    || (err.response?.status === 409 && data?.issues?.some(issue => issue.code === 'config.revision.conflict'))) {
    return appendTrace(tr('requestErrors.revisionConflict'), api?.traceId ?? data?.traceId)
  }
  const server = serverMessage(data)
  const byCode = localizedCodeMessage(api?.code)
  // 兜底异常会在错误体里带追踪号，便于对着服务端日志定位。
  if (server || byCode) return appendTrace(server || byCode, api?.traceId ?? data?.traceId)
  // 服务端没有给出提示时补上状态码；axios 的英文兜底（Request failed with status code N）不直接展示。
  if (err.response) return fallback + tr('requestErrors.status', [err.response.status ?? '?'])
  // 无响应说明请求没到服务端，按超时/取消/网络故障分类，别把英文细节抛给用户。
  if (!axios.isAxiosError(error)) return err.message || fallback
  if (err.code === 'ECONNABORTED' || err.code === 'ETIMEDOUT') return tr('requestErrors.timeout')
  if (err.code === 'ERR_CANCELED') return fallback
  return tr('requestErrors.network')
}

// 下发控制命令和「保存配置」不是一回事，失败措辞不能共用。
// errorMessage() 对超时/断网的兜底是「请稍后重试」——保存配置这样提示没问题，
// 但命令可能已经写进现场设备了，只是回执没回来；照着「重试」做就会重复下发一次。
// 所以：服务端回了错误码 = 命令被拒绝、现场没被改；完全没有响应 = 结果未知。
export function commandErrorMessage(error: unknown, fallback = tr('http.operationFailed')): string {
  const err = error as RequestError
  if (!err?.response) return tr('commandUx.outcomeUnknown')
  const api = parseApiError(error)
  if (commandOutcomeUnknown(api)) return appendTrace(tr('commandUx.outcomeUnknown'), api?.traceId)
  return errorMessage(error, fallback)
}

function commandOutcomeUnknown(api: StructuredApiError | null): boolean {
  if (!api) return false
  return api.code === 'control.feedback_timeout'
    || api.code === 'control.command.result_unknown'
    || api.code === 'control.release.unknown'
    || api.details.requiresReconciliation === true
    || api.details.deviceTimeout === true
}

// Blob downloads put the JSON error body on a Blob, which errorMessage cannot read.
export async function errorText(error: unknown, fallback = tr('http.operationFailed')): Promise<string> {
  const data = (error as { response?: { data?: unknown } }).response?.data
  if (typeof Blob !== 'undefined' && data instanceof Blob) {
    try {
      const body = JSON.parse(await data.text())
      const server = responseBodyMessage(body, '')
      if (server) return server
    } catch { /* A non-JSON body keeps the localized fallback. */ }
    return fallback
  }
  return errorMessage(error, fallback)
}
