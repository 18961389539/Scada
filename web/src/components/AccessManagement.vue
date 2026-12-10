<template>
  <div>
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="access-action-error" style="margin-bottom: 12px" />
    <el-tabs v-model="tab">
      <el-tab-pane v-if="canAreas" :label="$t('accessManagement.area')" name="areas">
        <div class="toolbar">
          <el-button type="primary" data-test="area-create" @click="openArea()">{{ $t('accessManagement.newArea') }}</el-button>
          <span class="spacer" />
          <el-button @click="loadAreas">{{ $t('accessManagement.refresh') }}</el-button>
        </div>
        <el-alert v-if="areasError" :title="areasError" type="error" :closable="false" show-icon data-test="access-areas-error" style="margin-bottom: 12px" />
        <el-table :data="areas" border stripe data-test="area-table" :empty-text="areasError || undefined">
          <el-table-column prop="id" label="ID" width="70" show-overflow-tooltip />
          <el-table-column prop="name" :label="$t('accessManagement.name')" min-width="160" show-overflow-tooltip />
          <el-table-column prop="description" :label="$t('accessManagement.description')" min-width="200" show-overflow-tooltip />
          <el-table-column prop="deviceCount" :label="$t('accessManagement.devices')" width="90" show-overflow-tooltip />
          <el-table-column :label="$t('accessManagement.actions')" width="160">
            <template #default="{ row }">
              <el-button link type="primary" @click="openArea(row)">{{ $t('accessManagement.edit') }}</el-button>
              <el-button link type="danger" :disabled="row.isDefault" @click="removeArea(row)">{{ $t('accessManagement.delete') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
      <el-tab-pane v-if="canRoles" :label="$t('accessManagement.roles')" name="roles">
        <div class="toolbar">
          <el-button type="primary" data-test="role-create" @click="openRole()">{{ $t('accessManagement.newRole') }}</el-button>
          <span class="spacer" />
          <el-button @click="loadRoles">{{ $t('accessManagement.refresh') }}</el-button>
        </div>
        <el-alert type="info" :closable="false" show-icon class="hint"
          :title="$t('accessManagement.builtRolesAdminOperatorViewer')" />
        <el-alert v-if="rolesError" :title="rolesError" type="error" :closable="false" show-icon data-test="access-roles-error" style="margin-bottom: 12px" />
        <el-table :data="catalog?.roles ?? []" border stripe data-test="role-table" :empty-text="rolesError || undefined">
          <el-table-column prop="name" :label="$t('accessManagement.roles')" min-width="140" show-overflow-tooltip />
          <el-table-column :label="$t('accessManagement.permissions')" min-width="260">
            <template #default="{ row }">
              <el-tag v-for="p in row.permissions" :key="p" size="small" class="perm">{{ permissionLabels[p as Permission] }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="assignments" :label="$t('accessManagement.grants')" width="90" show-overflow-tooltip />
          <el-table-column :label="$t('accessManagement.actions')" width="160">
            <template #default="{ row }">
              <el-button link type="primary" @click="openRole(row)">{{ $t('accessManagement.edit') }}</el-button>
              <el-button link type="danger" :disabled="row.assignments > 0" @click="removeRole(row)">{{ $t('accessManagement.delete') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>

    <el-dialog v-model="areaDialog" :title="areaForm.id ? $t('accessManagement.editArea') : $t('accessManagement.newArea')" width="420px">
      <el-alert v-if="areaError" :title="areaError" type="error" :closable="false" show-icon data-test="area-save-error" />
      <el-form label-width="70px">
        <el-form-item :label="$t('accessManagement.name')"><el-input v-model="areaForm.name" maxlength="100" data-test="area-name" /></el-form-item>
        <el-form-item :label="$t('accessManagement.description')"><el-input v-model="areaForm.description" maxlength="500" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="areaDialog = false">{{ $t('accessManagement.cancel') }}</el-button>
        <el-button type="primary" data-test="area-save" @click="saveArea">{{ $t('accessManagement.save') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="roleDialog" :title="roleForm.id ? $t('accessManagement.editRole') : $t('accessManagement.newRole')" width="480px">
      <el-alert v-if="roleError" :title="roleError" type="error" :closable="false" show-icon data-test="role-save-error" />
      <el-form label-width="70px">
        <el-form-item :label="$t('accessManagement.name')"><el-input v-model="roleForm.name" maxlength="100" data-test="role-name" /></el-form-item>
        <el-form-item :label="$t('accessManagement.description')"><el-input v-model="roleForm.description" maxlength="500" /></el-form-item>
        <el-form-item :label="$t('accessManagement.permissions')">
          <el-checkbox-group v-model="roleForm.permissions" data-test="role-permissions">
            <el-checkbox v-for="p in allPermissions" :key="p" :value="p">{{ permissionLabels[p] }}</el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="roleDialog = false">{{ $t('accessManagement.cancel') }}</el-button>
        <el-button type="primary" data-test="role-save" @click="saveRole">{{ $t('accessManagement.save') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { areaApi, roleApi } from '../api'
import { errorMessage } from '../api/http'
import { useAuthStore } from '../stores/auth'
import type { AccessRoleItem, Area, Permission, RoleCatalog } from '../types'
import { permissionLabels } from '../utils'
import { canGlobal } from '../access/policies'
import { tr } from '../i18n'

const auth = useAuthStore()
const canAreas = computed(() => canGlobal(auth.user, 'Configure'))
const canRoles = computed(() => canGlobal(auth.user, 'ManageUsers'))
const tab = ref(canAreas.value ? 'areas' : 'roles')
const areas = ref<Area[]>([])
const catalog = ref<RoleCatalog | null>(null)
const areasError = ref('')
const rolesError = ref('')
const actionError = ref('')
const areaError = ref('')
const roleError = ref('')
const allPermissions: Permission[] = ['View', 'Control', 'AckAlarm', 'Configure', 'ManageUsers', 'System']

const areaDialog = ref(false)
const areaForm = reactive<{ id: number | null; name: string; description: string; revision?: number }>({ id: null, name: '', description: '', revision: undefined })
const roleDialog = ref(false)
const roleForm = reactive<{ id: number | null; name: string; description: string; permissions: Permission[] }>({ id: null, name: '', description: '', permissions: [] })

async function loadAreas(): Promise<void> {
  try { areas.value = await areaApi.list(); areasError.value = '' }
  catch (e) { areasError.value = errorMessage(e, tr('accessManagement.areasLoadFailed')) }
}
async function loadRoles(): Promise<void> {
  if (!canRoles.value) return
  try { catalog.value = await roleApi.list(); rolesError.value = '' }
  catch (e) { rolesError.value = errorMessage(e, tr('accessManagement.rolesLoadFailed')) }
}
function openArea(area?: Area): void {
  areaForm.id = area?.id ?? null; areaForm.name = area?.name ?? ''; areaForm.description = area?.description ?? ''; areaForm.revision = area?.revision
  areaError.value = ''
  areaDialog.value = true
}
async function saveArea(): Promise<void> {
  areaError.value = ''
  try {
    const input = { name: areaForm.name, description: areaForm.description || null, revision: areaForm.id ? areaForm.revision : undefined }
    if (areaForm.id) await areaApi.update(areaForm.id, input)
    else await areaApi.create(input)
    areaError.value = ''
    areaDialog.value = false
    ElMessage.success(tr('accessManagement.saved'))
    await loadAreas()
  } catch (e) { areaError.value = errorMessage(e, tr('accessManagement.saveFailed')) }
}
async function removeArea(area: Area): Promise<void> {
  try { await ElMessageBox.confirm(tr('accessManagement.deleteArea', [area.name]), tr('accessManagement.confirm'), { type: 'warning' }) }
  catch { return }
  actionError.value = ''
  try { await areaApi.remove(area.id); actionError.value = ''; await loadAreas() }
  catch (e) { actionError.value = errorMessage(e, tr('accessManagement.deleteFailed')) }
}
function openRole(role?: AccessRoleItem): void {
  roleForm.id = role?.id ?? null; roleForm.name = role?.name ?? ''; roleForm.description = role?.description ?? ''
  roleForm.permissions = [...(role?.permissions ?? ['View'])]
  roleError.value = ''
  roleDialog.value = true
}
async function saveRole(): Promise<void> {
  roleError.value = ''
  try {
    const input = { name: roleForm.name, description: roleForm.description || null, permissions: roleForm.permissions }
    if (roleForm.id) await roleApi.update(roleForm.id, input)
    else await roleApi.create(input)
    roleError.value = ''
    roleDialog.value = false
    ElMessage.success(tr('accessManagement.saved'))
    await loadRoles()
  } catch (e) { roleError.value = errorMessage(e, tr('accessManagement.saveFailed')) }
}
async function removeRole(role: AccessRoleItem): Promise<void> {
  try { await ElMessageBox.confirm(tr('accessManagement.deleteRole', [role.name]), tr('accessManagement.confirm'), { type: 'warning' }) }
  catch { return }
  actionError.value = ''
  try { await roleApi.remove(role.id); actionError.value = ''; await loadRoles() }
  catch (e) { actionError.value = errorMessage(e, tr('accessManagement.deleteFailed')) }
}

onMounted(async () => { await Promise.all([loadAreas(), loadRoles()]) })
</script>

<style scoped>
.toolbar { display: flex; gap: 8px; margin-bottom: 12px; }
.spacer { flex: 1; }
.hint { margin-bottom: 12px; }
.perm { margin-right: 4px; }
</style>
