<template>
  <div class="login-page">
    <div class="login-card">
      <div class="login-title" data-test="login-site-name">{{ siteInfo?.siteName ?? $t('loginView.scadaMonitoringSystem') }}</div>
      <div class="login-sub">{{ $t('loginView.dataAcquisitionRealtimeMonitoringAlarms') }}</div>
      <el-alert v-if="siteError" :title="siteError" type="error" :closable="false" show-icon data-test="login-site-error"><el-button link type="primary" :loading="siteLoading" data-test="login-site-retry" @click="reloadSite">{{ $t('common.retry') }}</el-button></el-alert>
      <el-alert v-if="siteInfo?.demoMode" :title="$t('ux.login.demo')" type="warning" :closable="false" show-icon data-test="login-demo-mode" />
      <el-alert v-if="sessionExpired" :title="$t('loginUx.sessionExpired')" type="info" :closable="false" show-icon data-test="login-session-expired" class="login-expired" />
      <el-form ref="formRef" :model="form" :rules="rules" label-position="top" @keyup.enter="submit">
        <el-form-item :label="$t('loginView.userName')" prop="userName">
          <el-input v-model="form.userName" size="large" autocomplete="username" data-test="login-user-name" :placeholder="$t('loginView.enterUserName')" :prefix-icon="User" />
        </el-form-item>
        <el-form-item :label="$t('loginView.password')" prop="password">
          <el-input
            v-model="form.password"
            type="password"
            size="large"
            show-password
            :placeholder="$t('loginView.enterPassword')"
            :prefix-icon="Lock"
            autocomplete="current-password"
            data-test="login-password"
            @keydown="onPasswordKeydown"
            @blur="capsLock = false"
          />
        </el-form-item>
        <p v-if="capsLock" class="login-caps" role="status" data-test="login-caps-lock">{{ $t('loginUx.capsLockOn') }}</p>
        <el-checkbox v-model="rememberMe" class="login-remember" data-test="login-remember">{{ $t('loginView.rememberAccountPassword') }}</el-checkbox>
        <el-checkbox v-model="sharedWorkstation" class="login-shared" data-test="login-shared-workstation">{{ $t('loginView.sharedWorkstation') }}</el-checkbox>
        <p v-if="sharedWorkstation" class="login-hint" data-test="login-shared-workstation-hint">{{ $t('loginView.sharedWorkstationHint') }}</p>
        <el-button type="primary" size="large" style="width: 100%" :loading="loading" @click="submit">
          {{ $t('loginView.sign') }}
        </el-button>
      </el-form>
      <el-alert v-if="loginError" :title="loginError" type="error" :closable="false" show-icon style="margin-top: 12px" data-test="login-error" />
      <el-select :model-value="locale" size="small" class="login-locale" data-test="login-locale" @change="switchLocale"><el-option v-for="l in locales" :key="l.value" :label="l.label" :value="l.value" /></el-select>
      <div v-if="siteInfo?.demoMode" class="login-tip" data-test="login-demo-credentials">{{ $t('loginView.defaultAdministratorAdminAdmin123') }}<el-button link type="primary" @click="fillDemoCredentials">{{ $t('ux.login.fillDemo') }}</el-button></div>
      <div v-else class="login-tip">{{ $t('ux.login.productionHint') }}</div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { applyLocale, currentLocale, locales, type AppLocale } from '../i18n'
const locale = currentLocale()
const switchLocale = (value: AppLocale) => applyLocale(value)
import { onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import type { FormInstance, FormRules } from 'element-plus'
import { Lock, User } from '@element-plus/icons-vue'
import { useAuthStore } from '../stores/auth'
import { errorMessage, isSharedWorkstation } from '../api/http'
import { tr } from '../i18n'
import { startPath } from '../router'
import { safeRedirect } from '../nav/query'
import { useSiteInfo } from '../composables/useSiteInfo'
import { clearRememberedLogin, loadRememberedLogin, saveRememberedLogin } from '../utils/rememberedLogin'

const auth = useAuthStore()
const router = useRouter()
const route = useRoute()
// 401 拦截器会带 expired=1：被动登出需要说明原因，否则用户只看到一张空白表单。
const sessionExpired = route.query.expired === '1'
const formRef = ref<FormInstance>()
const loading = ref(false)
const loginError = ref('')
const rememberMe = ref(false)
const sharedWorkstation = ref(isSharedWorkstation())
const form = reactive({ userName: '', password: '' })

// 公共工位不允许记住账号密码，勾选时立即清掉本机已保存的凭据。
watch(sharedWorkstation, on => {
  if (!on) return
  rememberMe.value = false
  clearRememberedLogin()
}, { immediate: true })
// 真实登录失败时也能提示；已保存的凭据在共享工位上不自动回填。
async function loadRemembered(): Promise<void> {
  if (sharedWorkstation.value) return
  const remembered = await loadRememberedLogin()
  if (!remembered) return
  form.userName = remembered.userName
  form.password = remembered.password
  rememberMe.value = true
  formRef.value?.clearValidate()
}
onMounted(loadRemembered)
// 大写锁定是登录失败最常见的原因之一，只在密码框内检测
const capsLock = ref(false)
function onPasswordKeydown(event: KeyboardEvent): void {
  if (typeof event.getModifierState === 'function') capsLock.value = event.getModifierState('CapsLock')
}
const { siteInfo, loading: siteLoading, error: siteError, reload: reloadSite } = useSiteInfo()
function fillDemoCredentials() { form.userName = 'admin'; form.password = 'admin123'; formRef.value?.clearValidate() }
watch(siteInfo, info => {
  if (info?.demoMode && !form.userName && !form.password) fillDemoCredentials()
}, { immediate: true })

const rules: FormRules = {
  userName: [{ required: true, message: tr('loginView.enterUserName'), trigger: 'blur' }],
  password: [{ required: true, message: tr('loginView.enterPassword'), trigger: 'blur' }]
}

async function submit(): Promise<void> {
  if (loading.value) return
  const valid = await formRef.value?.validate().catch(() => false)
  if (!valid) return

  if (!rememberMe.value || sharedWorkstation.value) clearRememberedLogin()
  loading.value = true
  loginError.value = ''
  try {
    const changed = await auth.login(form.userName, form.password, sharedWorkstation.value)
    if (rememberMe.value && !sharedWorkstation.value) await saveRememberedLogin(auth.user?.userName ?? form.userName, form.password)
    // 无显式回跳地址时回到该用户上次停留的页面；首次登录仍是角色默认首页。
    const redirect = safeRedirect(route.query.redirect, await startPath(auth.user))
    // 出厂口令还没换过：先改密，改完由改密页回到 redirect。
    if (auth.mustChangePassword) {
      await router.replace({ name: 'change-password', query: { redirect } })
      return
    }
    if (changed) { location.href = redirect; return }
    await router.replace(redirect)
  } catch (error) {
    loginError.value = errorMessage(error, tr('loginView.signFailed'))
  } finally {
    loading.value = false
  }
}
</script>

<style scoped>
.login-expired {
  margin-bottom: var(--scada-space-3);
}
.login-caps {
  margin: -4px 0 var(--scada-space-3);
  font-size: var(--scada-fs-caption);
  color: var(--scada-warning);
  text-align: left;
}
.login-remember {
  margin: -4px 0 var(--scada-space-3);
}
.login-shared {
  margin: -8px 0 var(--scada-space-3);
}
.login-hint {
  margin: -8px 0 var(--scada-space-3);
  color: var(--scada-text-muted);
  font-size: var(--scada-fs-caption);
  text-align: left;
  line-height: 1.5;
}
.login-tip {
  margin-top: var(--scada-space-5);
  color: var(--scada-text-muted);
  font-size: var(--scada-fs-caption);
  text-align: center;
  line-height: 1.5;
}
.login-locale {
  width: 132px;
  margin-top: var(--scada-space-4);
}
.login-card :deep(.el-form-item__label) {
  font-weight: 500;
  color: var(--scada-text-secondary);
}
.login-card :deep(.el-button--primary) {
  font-weight: 600;
  letter-spacing: 0.04em;
  margin-top: 4px;
}
</style>
