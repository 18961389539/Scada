<template>
  <div data-test="system-users-panel">
    <div class="toolbar">
      <el-button type="primary" :icon="Plus" @click="openCreate">{{ $t('systemView.newUser') }}</el-button>
      <span class="spacer" />
      <el-button :icon="Refresh" @click="loadUsers">{{ $t('systemView.refresh') }}</el-button>
    </div>
    <el-alert v-if="usersError" :title="usersError" type="error" :closable="false" show-icon data-test="users-error" style="margin-bottom: 12px" />
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="users-action-error" style="margin-bottom: 12px" />
    <el-table :data="users" v-loading="usersLoading" border stripe :empty-text="usersError || undefined">
      <el-table-column prop="id" label="ID" width="70" show-overflow-tooltip />
      <el-table-column prop="userName" :label="$t('systemView.userName')" min-width="140" show-overflow-tooltip />
      <el-table-column prop="displayName" :label="$t('systemView.displayName')" min-width="140" show-overflow-tooltip />
      <el-table-column :label="$t('systemView.roles')" width="110" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag class="tag-quiet" :type="undefined">
            {{ roleLabels[row.role as Role] ?? row.role }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('systemView.status')" width="100" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag :class="{ 'tag-quiet': row.enabled }" :type="row.enabled ? undefined : 'warning'">{{ row.enabled ? $t('systemView.enable') : $t('systemView.disable') }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column :label="$t('systemView.actions')" width="340" fixed="right">
        <template #default="{ row }">
          <el-button link type="primary" @click="openEdit(row)">{{ $t('systemView.edit') }}</el-button>
          <el-button link data-test="user-assign" @click="openAssign(row)">{{ $t('systemView.areaGrants') }}</el-button>
          <el-button link @click="openPassword(row)">{{ $t('systemView.resetPassword') }}</el-button>
          <el-button link type="danger" :disabled="row.id === auth.user?.id" @click="removeUser(row)">
            {{ $t('systemView.delete') }}
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="userDialog" :title="editingUser ? $t('systemView.editUser') : $t('systemView.newUser')" width="460px">
      <el-alert v-if="userError" :title="userError" type="error" :closable="false" show-icon data-test="user-save-error" />
      <el-form :model="userForm" label-width="90px">
        <el-form-item :label="$t('systemView.userName')">
          <el-input v-model="userForm.userName" :disabled="!!editingUser" maxlength="32" data-test="user-name" />
        </el-form-item>
        <el-form-item v-if="!editingUser" :label="$t('systemView.initialPassword')">
          <el-input v-model="userForm.password" type="password" show-password maxlength="64" data-test="user-password" />
        </el-form-item>
        <el-form-item :label="$t('systemView.displayName')">
          <el-input v-model="userForm.displayName" maxlength="32" data-test="user-display" />
        </el-form-item>
        <el-form-item :label="$t('systemView.roles')">
          <el-select v-model="userForm.role" style="width: 100%">
            <el-option :label="$t('systemView.administrator')" value="Admin" />
            <el-option :label="$t('systemView.operator2')" value="Operator" />
            <el-option :label="$t('systemView.viewer')" value="Viewer" />
            <el-option :label="$t('systemView.noGlobalRoleAreaGrants')" value="None" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('systemView.enable')">
          <el-switch v-model="userForm.enabled" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="userDialog = false">{{ $t('systemView.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" @click="saveUser">{{ $t('systemView.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="passwordDialog" :title="$t('systemView.resetPassword')" width="400px">
      <el-alert v-if="passwordError" :title="passwordError" type="error" :closable="false" show-icon data-test="password-error" />
      <el-form label-width="90px" @submit.prevent="resetPassword">
        <el-form-item :label="$t('systemView.user')">
          <span>{{ passwordTarget?.userName }}</span>
        </el-form-item>
        <el-form-item :label="$t('systemView.newPassword')">
          <el-input v-model="newPassword" type="password" show-password maxlength="64" />
        </el-form-item>
      </el-form>
      <p class="tiny muted" data-test="password-revoke-hint">{{ $t('designReview.passwordRevokes') }}</p>
      <template #footer>
        <el-button @click="passwordDialog = false">{{ $t('systemView.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" @click="resetPassword">{{ $t('systemView.ok') }}</el-button>
      </template>
    </el-dialog>
    <UserAssignmentsDialog v-model="assignDialog" :user="assignTarget" @saved="loadUsers" />
  </div>
</template>

<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import { userApi } from '../../api'
import UserAssignmentsDialog from '../../components/UserAssignmentsDialog.vue'
import { errorMessage } from '../../api/http'
import { useAuthStore } from '../../stores/auth'
import type { Role, UserItem } from '../../types'
import { roleLabels } from '../../utils'
import { tr } from '../../i18n'

const auth = useAuthStore()
const assignDialog = ref(false)
const assignTarget = ref<UserItem | null>(null)

function openAssign(user: UserItem): void {
  assignTarget.value = user
  assignDialog.value = true
}

const users = ref<UserItem[]>([])
const usersLoading = ref(false)
const usersError = ref('')
const actionError = ref('')
const userError = ref('')
const passwordError = ref('')
const userDialog = ref(false)
const editingUser = ref<UserItem | null>(null)
const saving = ref(false)
const userForm = ref({
  userName: '',
  password: '',
  displayName: '',
  role: 'Viewer' as Role,
  enabled: true
})

const passwordDialog = ref(false)
const passwordTarget = ref<UserItem | null>(null)
const newPassword = ref('')

async function loadUsers(): Promise<void> {
  usersLoading.value = true
  try {
    users.value = await userApi.list()
    usersError.value = ''
  } catch (error) {
    usersError.value = errorMessage(error, tr('systemView.failedLoadUsers'))
  } finally {
    usersLoading.value = false
  }
}

function openCreate(): void {
  editingUser.value = null
  userForm.value = { userName: '', password: '', displayName: '', role: 'Viewer', enabled: true }
  userError.value = ''
  userDialog.value = true
}

function openEdit(user: UserItem): void {
  editingUser.value = user
  userForm.value = {
    userName: user.userName,
    password: '',
    displayName: user.displayName,
    role: user.role,
    enabled: user.enabled
  }
  userError.value = ''
  userDialog.value = true
}

async function saveUser(): Promise<void> {
  userError.value = ''
  if (!editingUser.value) {
    if (userForm.value.userName.trim().length < 3) {
      userError.value = tr('systemView.userNameMustLeast3')
      return
    }
    if (userForm.value.password.length < 6) {
      userError.value = tr('systemView.passwordMustLeast6Characters')
      return
    }
  }

  // 服务端在角色变化或停用时立即吊销该用户的全部会话
  const before = editingUser.value
  if (before && (before.role !== userForm.value.role || (before.enabled && !userForm.value.enabled))) {
    const self = before.userName === auth.user?.userName
    try {
      await ElMessageBox.confirm(tr(self ? 'designReview.userRevokeSelf' : 'designReview.userRevoke', [before.userName]), tr('systemView.editUser'), {
        type: 'warning', confirmButtonText: tr(self ? 'designReview.saveAndSignOut' : 'systemView.save')
      })
    } catch { return }
  }

  saving.value = true
  try {
    if (editingUser.value) {
      await userApi.update(editingUser.value.id, {
        displayName: userForm.value.displayName,
        role: userForm.value.role,
        enabled: userForm.value.enabled
      })
    } else {
      await userApi.create({
        userName: userForm.value.userName.trim(),
        password: userForm.value.password,
        displayName: userForm.value.displayName.trim(),
        role: userForm.value.role,
        enabled: userForm.value.enabled
      })
    }
    userError.value = ''
    ElMessage.success(tr('systemView.saved'))
    userDialog.value = false
    await loadUsers()
  } catch (error) {
    userError.value = errorMessage(error, tr('systemView.saveFailed'))
  } finally {
    saving.value = false
  }
}

function openPassword(user: UserItem): void {
  passwordTarget.value = user
  newPassword.value = ''
  passwordError.value = ''
  passwordDialog.value = true
}

async function resetPassword(): Promise<void> {
  if (!passwordTarget.value || saving.value) return
  passwordError.value = ''
  if (newPassword.value.length < 6) {
    passwordError.value = tr('systemView.passwordMustLeast6Characters')
    return
  }

  saving.value = true
  try {
    await userApi.resetPassword(passwordTarget.value.id, newPassword.value)
    passwordError.value = ''
    ElMessage.success(tr('systemView.passwordReset'))
    passwordDialog.value = false
  } catch (error) {
    passwordError.value = errorMessage(error, tr('systemView.resetFailed'))
  } finally {
    saving.value = false
  }
}

async function removeUser(user: UserItem): Promise<void> {
  try {
    await ElMessageBox.confirm(tr('systemView.deleteUser2', [user.userName]), tr('systemView.deleteUser'), { type: 'warning' })
  } catch {
    return
  }

  actionError.value = ''
  try {
    await userApi.remove(user.id)
    actionError.value = ''
    ElMessage.success(tr('systemView.deleted'))
    await loadUsers()
  } catch (error) {
    actionError.value = errorMessage(error, tr('systemView.deleteFailed'))
  }
}

onMounted(() => { void loadUsers() })
</script>