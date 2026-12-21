import { defineStore } from 'pinia'
import { resetProtocolCatalog } from '../protocols'
import { computed, ref } from 'vue'
import { authApi } from '../api'
import {
  bindSessionListener,
  clearStoredSession,
  readStoredToken,
  readStoredUser,
  setSharedWorkstation,
  storeExpires,
  storeToken,
  storeUser
} from '../api/http'
import { invalidateCatalogs } from '../api/catalogCache'
import { resetHub, retryDeniedSubscriptions } from '../realtime/hub'
import type { AuthUser } from '../types'
import { currentLocale, LOCALE_KEY, normalizeLocale, tr } from '../i18n'

export const useAuthStore = defineStore('auth', () => {
  const token = ref<string>(readStoredToken())
  const user = ref<AuthUser | null>(JSON.parse(readStoredUser() ?? 'null') as AuthUser | null)

  bindSessionListener((update) => {
    token.value = update.token
    if (update.expiresAt) storeExpires(update.expiresAt)
    if (update.user && typeof update.user === 'object') user.value = update.user as AuthUser
  })

  // 服务端也会拦（428），这里只负责把人引到改密页，避免每次刷新都撞一串失败提示。
  const mustChangePassword = computed(() => user.value?.mustChangePassword === true)

  function persist(): void {
    if (token.value) storeToken(token.value)
    else clearStoredSession()
    if (user.value) storeUser(user.value)
  }

  // 切换账号/登出统一清理：断开旧实时连接与订阅、清空目录缓存与上一账号的存储会话。
  function resetSessionCaches(): void {
    resetHub()
    resetProtocolCatalog()
    invalidateCatalogs()
  }

  // 返回 true 表示服务端保存的语言偏好与当前界面不同，调用方应整页跳转以加载该语言。
  async function login(userName: string, password: string, sharedWorkstation = false): Promise<boolean> {
    // 公共工位模式决定令牌存储位置（sessionStorage）与请求头，必须在登录请求前设置。
    setSharedWorkstation(sharedWorkstation)
    const result = await authApi.login(userName, password)
    resetSessionCaches()
    clearStoredSession()
    token.value = result.token
    user.value = result.user
    storeExpires(result.expiresAt)
    persist()
    return syncLocale(result.user.locale)
  }

  function syncLocale(locale: string | null | undefined): boolean {
    const preferred = normalizeLocale(locale)
    if (!preferred || preferred === currentLocale()) return false
    localStorage.setItem(LOCALE_KEY, preferred)
    return true
  }

  async function setLocale(locale: string): Promise<void> {
    await authApi.setLocale(locale)
    if (user.value) { user.value = { ...user.value, locale }; persist() }
  }

  async function confirmSession(): Promise<void> {
    if (!token.value) return
    user.value = await authApi.me()
    persist()
    // 权限变化后重新申请此前被拒绝的实时订阅，由最新授权决定是否放行。
    void retryDeniedSubscriptions()
  }

  async function ensureUser(): Promise<void> {
    // 旧版本缓存的用户信息没有权限明细时，重新拉取一次。
    if (!token.value || (user.value && user.value.access)) return
    try {
      user.value = await authApi.me()
      persist()
    } catch {
      logout()
      throw new Error(tr('auth.sessionExpired'))
    }
  }

  // 改密成功即换令牌：服务端按新口令派生了 CredentialsVersion，旧令牌已经不可用。
  async function changePassword(currentPassword: string, newPassword: string): Promise<boolean> {
    const result = await authApi.changePassword(currentPassword, newPassword)
    resetSessionCaches()
    clearStoredSession()
    token.value = result.token
    user.value = result.user
    storeExpires(result.expiresAt)
    persist()
    return syncLocale(result.user.locale)
  }

  function logout(): void {
    const current = token.value
    if (current) {
      // 通知服务端作废当前令牌并断开旧实时连接；网络不可达也不阻塞本地清理。
      void authApi.logout(current).catch(() => {})
    }
    resetSessionCaches()
    token.value = ''
    user.value = null
    clearStoredSession()
  }

  let demoSessionInFlight: Promise<{ entered: boolean; localeChanged: boolean }> | undefined

  // 演示模式由服务端签发默认管理员会话，不在前端保存或提交口令。
  async function enterDemoSession(): Promise<{ entered: boolean; localeChanged: boolean }> {
    if (token.value) return { entered: false, localeChanged: false }
    if (demoSessionInFlight) return demoSessionInFlight
    demoSessionInFlight = (async () => {
      try {
        const info = await authApi.siteInfo()
        if (!info.demoMode) return { entered: false, localeChanged: false }
        const result = await authApi.demoSession()
        resetSessionCaches()
        clearStoredSession()
        token.value = result.token
        user.value = result.user
        storeExpires(result.expiresAt)
        persist()
        return { entered: true, localeChanged: syncLocale(result.user.locale) }
      } catch {
        return { entered: false, localeChanged: false }
      }
    })()
    try { return await demoSessionInFlight }
    finally { demoSessionInFlight = undefined }
  }

  return { token, user, mustChangePassword, login, ensureUser, confirmSession, logout, setLocale, syncLocale, changePassword, enterDemoSession }
})