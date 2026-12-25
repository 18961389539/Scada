<template>
  <div class="page">
    <div class="panel">
      <el-tabs v-model="activeTab" class="system-tabs">
        <el-tab-pane v-if="canUsers" :label="$t('systemView.userManagement')" name="users">
          <SystemUsersPanel v-if="activeTab === 'users'" />
        </el-tab-pane>
        <el-tab-pane v-if="canSystem" :label="$t('systemView.operationLog')" name="logs">
          <SystemLogsPanel v-if="activeTab === 'logs'" />
        </el-tab-pane>
        <el-tab-pane v-if="canAccess" :label="$t('systemView.areasRoles')" name="access">
          <AccessManagement v-if="activeTab === 'access'" />
        </el-tab-pane>
        <el-tab-pane v-if="canSystem" :label="$t('systemView.systemStatus')" name="health">
          <SystemHealthPanel v-if="activeTab === 'health'" />
        </el-tab-pane>
      </el-tabs>
      <router-link class="app-meta tiny muted" to="/about" data-test="app-meta">{{ $t('uxImprove.appMeta') }}</router-link>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, defineAsyncComponent, ref } from 'vue'
import { useRoute } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import { canGlobal } from '../access/policies'

// 系统页按业务拆为可独立加载的面板：首屏只下载当前 tab 的代码与数据，切换 tab 时再按需加载，
// 用户管理/操作日志/系统健康互不阻塞，健康页的 10s 轮询也只在其面板挂载期间运行。
const SystemUsersPanel = defineAsyncComponent(() => import('./system/SystemUsersPanel.vue'))
const SystemLogsPanel = defineAsyncComponent(() => import('./system/SystemLogsPanel.vue'))
const SystemHealthPanel = defineAsyncComponent(() => import('./system/SystemHealthPanel.vue'))
const AccessManagement = defineAsyncComponent(() => import('../components/AccessManagement.vue'))

const auth = useAuthStore()
const canUsers = computed(() => canGlobal(auth.user, 'ManageUsers'))
const canSystem = computed(() => canGlobal(auth.user, 'System'))
const canAccess = computed(() => canGlobal(auth.user, 'ManageUsers') || canGlobal(auth.user, 'Configure'))
const requestedTab = useRoute().query.tab
const activeTab = ref(requestedTab === 'health' && canSystem.value ? 'health' : canUsers.value ? 'users' : canAccess.value ? 'access' : 'logs')
</script>

<style scoped>
.system-tabs :deep(.el-tabs__content) {
  padding-top: 8px;
}
.app-meta { display: block; margin: 18px 0 0; text-align: right; letter-spacing: 0.02em; }
</style>
