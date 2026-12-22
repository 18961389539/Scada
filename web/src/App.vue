<template>
  <el-config-provider :locale="locale">
    <main v-if="showProtocolError" role="alert" data-test="protocol-catalog-error" style="padding: 32px">
      <h1>{{ $t('protocolRecovery.title') }}</h1>
      <router-link v-if="route.path.startsWith('/config/')" to="/overview">{{ $t('index.overview') }}</router-link>
      <p>{{ $t('protocolRecovery.hint') }}</p>
      <el-button type="primary" :loading="protocolCatalogLoading" data-test="protocol-catalog-retry" @click="retryProtocols">{{ $t('protocolRecovery.retry') }}</el-button>
    </main>
    <router-view v-if="!showProtocolError || !route.path.startsWith('/config/')" />
  </el-config-provider>
</template>

<script setup lang="ts">
import { computed, onMounted, watch } from 'vue'
import { useRoute } from 'vue-router'
import zhCn from 'element-plus/es/locale/lang/zh-cn'
import en from 'element-plus/es/locale/lang/en'
import { currentLocale } from './i18n'
import { ensureProtocolCatalog, protocolCatalogError, protocolCatalogLoading } from './protocols'
import { useAuthStore } from './stores/auth'
import { shouldRunAlarmSession, useAlarmSession } from './composables/useAlarmSession'
import { recoverAfterFailover, recoverAfterPageRecovery } from './composables/failoverRecovery'
import { allows } from './access/policies'
const route = useRoute()
const auth = useAuthStore()
const alarmSession = useAlarmSession()
watch(
  () => shouldRunAlarmSession({ token: auth.token, mustChangePassword: auth.mustChangePassword, isPublic: !!route.meta.public, suppressAlarmSession: !!route.meta.suppressAlarmSession }),
  (on) => { on ? alarmSession.start() : alarmSession.stop() },
  { immediate: true }
)
const showProtocolError = computed(() => protocolCatalogError.value && !route.meta.public && route.name !== 'change-password')
// 桌面客户端主备切换/页面自动恢复后：只从服务器重新查询待处理控制，不重放任何控制提交。
onMounted(() => {
  const canQueryPending = () => !route.meta.public && allows(auth.user, 'any-control')
  void recoverAfterFailover({ canQueryPending })
  void recoverAfterPageRecovery({ canQueryPending })
})
async function retryProtocols(): Promise<void> {
  try { await ensureProtocolCatalog() } catch { /* Keep the recovery screen; never expose an incomplete form. */ }
}

const locale = currentLocale() === 'en-US' ? en : zhCn
</script>
