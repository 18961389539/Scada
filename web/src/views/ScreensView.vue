<template>
  <div class="page">
    <div class="toolbar">
      <h3>{{ $t('screensView.listTitle') }}</h3>
      <el-tooltip :content="admin ? $t('screensView.draftVisibilityHint') : $t('screensView.publishedRuntimeScreens')" placement="bottom-start" :show-after="200">
        <el-icon class="info-icon"><InfoFilled /></el-icon>
      </el-tooltip>
      <span class="spacer" />
      <router-link v-if="canViewWorkspace" to="/workspace" class="screens-path-link" data-test="screens-open-workspace">{{ $t('screensView.openWorkspace') }}</router-link>
      <router-link to="/console" class="screens-path-link" data-test="screens-open-console">{{ $t('screensView.openConsole') }}</router-link>
      <el-button v-if="admin" type="primary" :icon="Plus" data-test="screen-create" @click="create">{{ $t('screensView.newScreen') }}</el-button><el-button :icon="Refresh" :loading="loading" @click="load">{{ $t('screensView.refresh') }}</el-button></div>
    <p class="tiny muted screens-path-hint" data-test="screens-path-hint">{{ $t('screensView.pathHint') }}</p>
    <RoleTaskCards />
    <div class="screen-filters">
      <el-input v-model="search" clearable :prefix-icon="Search" :placeholder="$t('screensView.searchPlaceholder')" :aria-label="$t('screensView.searchPlaceholder')" class="screen-search" data-test="screens-search" />
      <el-select v-if="admin" v-model="status" :aria-label="$t('screensView.statusLabel')" class="screen-select" data-test="screens-status">
        <el-option :label="$t('screensView.allStatuses')" value="all" />
        <el-option :label="$t('screensView.published')" value="published" />
        <el-option :label="$t('screensView.unpublished')" value="draft" />
        <el-option :label="$t('screensView.pendingChanges')" value="changed" />
      </el-select>
      <el-select v-model="sort" :aria-label="$t('screensView.sortLabel')" class="screen-select" data-test="screens-sort">
        <el-option :label="$t('screensView.sortUpdated')" value="updated" />
        <el-option :label="$t('screensView.sortName')" value="name" />
      </el-select>
      <el-select v-model="areaFilter" :aria-label="$t('screensView.area')" class="screen-select" data-test="screens-area">
        <el-option :label="$t('screensView.allAreas')" value="" />
        <el-option v-for="area in areas" :key="area.id" :label="`${area.name}（#${area.id}）`" :value="area.id" />
        <el-option :label="$t('screensView.crossArea')" :value="-1" />
      </el-select>
      <el-button v-if="hasFilters" link type="primary" data-test="screens-reset" @click="resetFilters">{{ $t('screensView.resetFilters') }}</el-button>
      <span v-if="!loading || screens.length" class="screen-count muted" role="status" data-test="screens-count">{{ $t('screensView.resultCount', [filteredScreens.length, screens.length]) }}</span>
    </div>
    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="screens-load-error" />
    <el-alert v-if="areasError" :title="areasError" type="warning" :closable="false" show-icon data-test="screens-areas-error">
      <el-button size="small" data-test="screens-areas-retry" @click="loadAreas">{{ $t('screensView.areasRetry') }}</el-button>
    </el-alert>
    <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="screens-action-error" />
    <el-alert v-if="foldersError" :title="foldersError" type="warning" :closable="false" show-icon data-test="screens-folders-error">
      <el-button size="small" data-test="screens-folders-retry" @click="loadFolders">{{ $t('screensView.folderRetry') }}</el-button>
    </el-alert>
    <div class="screen-body">
    <aside class="folder-tree" data-test="screens-folder-tree">
      <div class="folder-tree-heading">
        <strong>{{ $t('screensView.folders') }}</strong>
        <el-button v-if="admin" link type="primary" data-test="screen-folder-new" @click="editFolder()">{{ $t('screensView.newFolder') }}</el-button>
      </div>
      <button type="button" class="folder-item" :class="{ active: folderFilter === '' }" data-test="screens-folder-all" @click="folderFilter = ''">{{ $t('screensView.allFolders') }}</button>
      <button type="button" class="folder-item" :class="{ active: folderFilter === 0 }" data-test="screens-folder-unfiled" @click="folderFilter = 0">{{ $t('screensView.unfiledScreens') }}</button>
      <div v-for="node in folderTree" :key="node.id" class="folder-item-row">
        <button type="button" class="folder-item" :class="{ active: folderFilter === node.id }" :style="{ paddingLeft: `${8 + node.depth * 14}px` }" :data-test="`screens-folder-${node.id}`" @click="folderFilter = node.id">{{ node.name }}</button>
        <el-dropdown v-if="admin && canEditArea(node.areaId)" trigger="click" @command="folderAction($event, node)">
          <el-button link :aria-label="node.name" :data-test="`screens-folder-more-${node.id}`">···</el-button>
          <template #dropdown><el-dropdown-menu>
            <el-dropdown-item command="rename">{{ $t('screensView.renameFolder') }}</el-dropdown-item>
            <el-dropdown-item command="delete">{{ $t('screensView.deleteFolder') }}</el-dropdown-item>
          </el-dropdown-menu></template>
        </el-dropdown>
      </div>
    </aside>
    <div class="screen-list" ref="screenListRef" v-loading="loading">
      <template v-for="section in screenSections" :key="section.key">
      <h4 v-if="section.title" class="screen-section" :data-test="`screens-section-${section.key}`">{{ section.title }}</h4>
      <article v-for="screen in section.screens" :key="screen.id" class="screen-card" :data-test="`screen-card-${screen.id}`">
        <div
          class="screen-preview" :class="{ 'is-openable': primaryAction(screen) }" :data-screen-thumb="screen.id"
          aria-hidden="true" @click="openPrimary(screen)">
          <ScreenThumbnail v-if="thumbnails[screen.id]" :document="thumbnails[screen.id] ?? emptyThumbnail" />
          <div v-else class="screen-preview-empty" aria-hidden="true" />
        </div>
        <div class="screen-info">
          <div class="screen-heading">
            <button
              type="button" class="screen-favorite" :class="{ selected: favoriteIds.includes(screen.id) }"
              :aria-pressed="favoriteIds.includes(screen.id)"
              :aria-label="$t(favoriteIds.includes(screen.id) ? 'screenListUx.unfavorite' : 'screenListUx.favorite', [screen.name])"
              :data-test="`screen-favorite-${screen.id}`" @click="toggleFavorite(screen.id)">{{ favoriteIds.includes(screen.id) ? '★' : '☆' }}</button>
            <h3>
              <button
                v-if="primaryAction(screen)" type="button" class="screen-name-link"
                :title="$t(primaryAction(screen) === 'run' ? 'screensView.run' : 'screensView.edit')"
                :data-test="`screen-open-${screen.id}`" @click="openPrimary(screen)">{{ screen.name }}</button>
              <template v-else>{{ screen.name }}</template>
            </h3>
            <el-tag
              :disable-transitions="true" size="small" :class="{ 'tag-quiet': screen.publishedRevision && !screen.hasDraftChanges }"
              :type="screen.publishedRevision && screen.hasDraftChanges ? 'warning' : screen.publishedRevision ? undefined : 'info'">{{ screen.publishedRevision && screen.hasDraftChanges ? $t('screensView.pendingChanges') : screen.publishedRevision ? $t('screensView.published') : $t('screensView.draft') }}</el-tag>
          </div>
          <p class="screen-meta muted"><span v-if="admin && screen.hasDraftChanges">{{ $t('screenMonitor.draftName') }}</span><span data-test="screen-area">{{ areaLabel(screen) }}</span><span>{{ screen.updatedBy }}</span><span>{{ formatTime(screen.updatedTs) }}</span></p>
        </div>
        <div class="screen-versions">
          <span data-test="screen-published-version">{{ screen.publishedRevision ? $t('screenMonitor.publishedVersion', [screen.publishedRevision]) : $t('screensView.unpublished') }}</span>
          <span v-if="admin" class="muted" data-test="screen-draft-version">{{ $t('screenMonitor.draftVersion', [screen.revision]) }}</span>
          <span v-if="layoutLabel(screen)" data-test="screen-layouts">{{ layoutLabel(screen) }}</span>
          <el-tag v-else-if="screen.layoutCount" class="tag-quiet" :type="undefined" size="small" data-test="screen-layout-count">{{ $t('screensView.layoutUsage', [screen.layoutCount]) }}</el-tag>
        </div>
        <div class="card-actions">
          <el-button v-if="admin || screen.publishedRevision" :icon="View" :aria-label="$t('screensView.preview')" :data-test="`screen-preview-${screen.id}`" @click="preview(screen)">{{ $t('screensView.preview') }}</el-button>
          <el-button
            v-if="screen.publishedRevision"
            :type="screenCardPrimaryAction(screen, canEdit(screen)) === 'run' ? 'primary' : undefined" :icon="VideoPlay"
            :aria-label="$t('screenMonitor.runVersion', [screen.publishedRevision])" :data-test="`screen-run-${screen.id}`"
            @click="router.push({ path: `/screens/${screen.id}`, query: route.query })">{{ $t('screensView.run') }}</el-button>
          <el-button v-if="canEdit(screen) && screenCardPrimaryAction(screen, true) === 'edit'" type="primary" :icon="Edit" :data-test="`screen-edit-${screen.id}`" @click="router.push(`/config/screens/${screen.id}`)">{{ $t('screensView.edit') }}</el-button>
          <el-dropdown v-if="canEdit(screen) || screen.publishedRevision" trigger="click" @command="screenAction($event, screen)">
            <el-button :icon="MoreFilled" :title="$t('screenMonitor.more')" :aria-label="$t('screenMonitor.moreFor', [screen.name])" :data-test="`screen-more-${screen.id}`" circle />
            <template #dropdown><el-dropdown-menu>
              <el-dropdown-item v-if="screen.publishedRevision" command="workspace" :icon="Collection" :data-test="`screen-workspace-${screen.id}`">{{ $t('screensView.openWorkspace') }}</el-dropdown-item>
              <el-dropdown-item v-if="admin && screen.publishedRevision" command="createWorkbench" :data-test="`screen-create-workbench-${screen.id}`">{{ $t('workbench.createFromScreen') }}</el-dropdown-item>
              <template v-if="canEdit(screen)">
                <el-dropdown-item v-if="screenCardPrimaryAction(screen, true) !== 'edit'" command="edit" :icon="Edit" :divided="!!screen.publishedRevision">{{ $t('screensView.edit') }}</el-dropdown-item>
                <el-dropdown-item command="duplicate" :icon="CopyDocument">{{ $t('screensView.duplicate') }}</el-dropdown-item>
                <el-dropdown-item command="move">{{ $t('screensView.moveToFolder') }}</el-dropdown-item>
                <el-dropdown-item command="delete" :icon="Delete" divided>{{ $t('screensView.delete') }}</el-dropdown-item>
              </template>
            </el-dropdown-menu></template>
          </el-dropdown>
        </div>
      </article>
      </template>
    </div>
    </div>
    <el-empty v-if="!loading && !screens.length" :description="loadError || (admin ? $t('screensView.firstScreenHint') : $t('screensView.noPublishedScreensYet'))" :image-size="80">
      <el-button v-if="loadError" @click="load">{{ $t('screensView.retry') }}</el-button>
      <el-button v-if="admin && !loadError" type="primary" @click="create">{{ $t('screensView.newScreen') }}</el-button>
    </el-empty>
    <el-empty v-else-if="!loading && screens.length && !filteredScreens.length" :description="$t('screensView.noMatches')" :image-size="80" data-test="screens-no-matches">
      <el-button @click="resetFilters">{{ $t('screensView.resetFilters') }}</el-button>
    </el-empty>
    <QuickLayoutCreate v-if="admin" ref="quickCreate" @published="id => router.push(`/console/${id}`)" />
    <el-dialog v-model="previewVisible" :title="$t('screensView.previewTitle', [previewName])" width="94%" destroy-on-close data-test="screen-preview-dialog">
      <ScreenRuntime v-if="previewVisible && previewDoc" :preview-document="previewDoc" :preview-name="previewName" />
    </el-dialog>
    <el-dialog v-model="createVisible" :title="$t('screensView.newProcessScreen')" width="420px" :close-on-click-modal="false">
      <el-alert v-if="createError" :title="createError" type="error" :closable="false" show-icon data-test="screen-create-error" style="margin-bottom: 12px" />
      <el-form label-width="90px">
        <el-form-item :label="$t('screensView.screenName')"><el-input v-model="createName" maxlength="100" data-test="screen-create-name" /></el-form-item>
        <el-form-item :label="$t('screensView.area')">
          <el-select v-model="createAreaId" :clearable="isGlobal" :placeholder="isGlobal ? $t('screensView.crossArea') : $t('screensView.areaRequired')" style="width: 100%" data-test="screen-create-area">
            <el-option v-for="area in configurableAreas" :key="area.id" :label="area.name" :value="area.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('screensView.folders')">
          <el-select v-model="createFolderId" clearable :placeholder="$t('screensView.unfiledScreens')" style="width: 100%" data-test="screen-create-folder">
            <el-option v-for="folder in foldersForArea(createAreaId)" :key="folder.id" :label="folder.label" :value="folder.id" />
          </el-select>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createVisible = false">{{ $t('screensView.cancel') }}</el-button>
        <el-button type="primary" data-test="screen-create-confirm" @click="confirmCreate">{{ $t('screensView.confirm') }}</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="folderVisible" :title="folderForm.id ? $t('screensView.renameFolder') : $t('screensView.newFolder')" width="420px" :close-on-click-modal="false">
      <el-form label-width="90px">
        <el-form-item :label="$t('screensView.folderName')"><el-input v-model="folderForm.name" maxlength="80" data-test="screen-folder-name" /></el-form-item>
        <el-form-item v-if="!folderForm.id" :label="$t('screensView.area')">
          <el-select v-model="folderForm.areaId" :clearable="isGlobal" :placeholder="$t('screensView.crossArea')" style="width: 100%" data-test="screen-folder-area">
            <el-option v-for="area in configurableAreas" :key="area.id" :label="area.name" :value="area.id" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('screensView.folderParent')">
          <el-select v-model="folderForm.parentId" clearable :placeholder="$t('screensView.unfiledScreens')" style="width: 100%" data-test="screen-folder-parent">
            <el-option v-for="folder in foldersForArea(folderForm.areaId).filter(item => item.id !== folderForm.id)" :key="folder.id" :label="folder.label" :value="folder.id" />
          </el-select>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="folderVisible = false">{{ $t('screensView.cancel') }}</el-button>
        <el-button type="primary" data-test="screen-folder-confirm" @click="confirmFolder">{{ $t('screensView.confirm') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>
<script setup lang="ts">
import ScreenThumbnail from '../components/ScreenThumbnail.vue'
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { CopyDocument, Collection, Delete, Edit, InfoFilled, MoreFilled, Plus, Refresh, Search, VideoPlay, View } from '@element-plus/icons-vue'
import { screenApi, type ScreenFolder } from '../api/screens'
import type { ScreenThumbnail as ScreenThumbnailData } from '../api/screens'
import { areaApi } from '../api'
import { errorMessage } from '../api/http'
import { useAuthStore } from '../stores/auth'
import { formatTime } from '../utils'
import { can, canGlobal } from '../access/policies'
import { screenCardPrimaryAction } from '../screens/screenCardActions'
import type { ScreenDocument, ScreenSummary } from '../screens/model'
import { readCatalogMemory, toggleScreenFavorite } from '../screens/screenMemory'
import { tr } from '../i18n'
import RoleTaskCards from '../components/RoleTaskCards.vue'
import QuickLayoutCreate from '../components/console/QuickLayoutCreate.vue'
import ScreenRuntime from '../components/ScreenRuntime.vue'
const auth = useAuthStore(), route = useRoute(), router = useRouter()
const admin = computed(() => can(auth.user, 'Configure'))
const isGlobal = computed(() => canGlobal(auth.user, 'Configure'))
const canViewWorkspace = computed(() => can(auth.user, 'View'))
const configurableAreas = ref<{ id: number; name: string }[]>([])
const createVisible = ref(false), createName = ref(''), createAreaId = ref<number | null>(null), createFolderId = ref<number | null>(null), createError = ref('')
const folders = ref<ScreenFolder[]>([]), foldersError = ref(''), folderFilter = ref<number | ''>('')
const folderVisible = ref(false)
const folderForm = ref<{ id?: number; name: string; areaId: number | null; parentId: number | null; revision?: number }>({ name: '', areaId: null, parentId: null })
function canEditArea(areaId: number | null | undefined): boolean { return areaId == null ? isGlobal.value : can(auth.user, 'Configure', areaId) }
const folderTree = computed(() => {
  const visible = areaFilter.value === '' ? folders.value : folders.value.filter(folder => areaFilter.value === -1 ? folder.areaId == null : folder.areaId === areaFilter.value)
  const nodes: { id: number; name: string; areaId: number | null; depth: number }[] = []
  const walk = (parentId: number | null, depth: number): void => {
    for (const folder of visible.filter(item => (item.parentId ?? null) === parentId).sort((a, b) => (a.sortOrder - b.sortOrder) || a.name.localeCompare(b.name, undefined, { numeric: true }))) {
      nodes.push({ id: folder.id, name: folder.name, areaId: folder.areaId ?? null, depth })
      walk(folder.id, depth + 1)
    }
  }
  walk(null, 0)
  return nodes
})
function foldersForArea(areaId: number | null | undefined): { id: number; label: string }[] {
  const visible = folders.value.filter(folder => (folder.areaId ?? null) === (areaId ?? null))
  const labels: { id: number; label: string }[] = []
  const walk = (parentId: number | null, prefix: string): void => {
    for (const folder of visible.filter(item => (item.parentId ?? null) === parentId).sort((a, b) => a.name.localeCompare(b.name, undefined, { numeric: true }))) {
      const label = prefix ? `${prefix} / ${folder.name}` : folder.name
      labels.push({ id: folder.id, label })
      walk(folder.id, label)
    }
  }
  walk(null, '')
  return labels
}
function canEdit(screen: ScreenSummary): boolean {
  return screen.areaId == null ? isGlobal.value : can(auth.user, 'Configure', screen.areaId)
}
const quickCreate = ref<InstanceType<typeof QuickLayoutCreate>>()
const previewVisible = ref(false), previewDoc = ref<ScreenDocument | null>(null), previewName = ref('')
const screens = ref<ScreenSummary[]>([]), loading = ref(false), loadError = ref(''), actionError = ref(''), areasError = ref('')
const areas = ref<{ id: number; name: string }[]>([])
const areaFilter = ref<number | ''>('')
const screenListRef = ref<HTMLElement>()
const thumbnails = ref<Record<number, ScreenThumbnailData | undefined>>({})
const emptyThumbnail: ScreenThumbnailData = { width: 16, height: 9, background: '#101b2d', truncated: false, nodes: [] }
const thumbnailKeys = new Map<number, string>()
const thumbnailLoading = new Set<number>()
let thumbObserver: IntersectionObserver | undefined
const search = ref(''), status = ref<'all' | 'published' | 'draft' | 'changed'>('all'), sort = ref<'updated' | 'name'>('updated')
const favoriteIds = ref<number[]>([]), recentIds = ref<number[]>([])
const catalogUser = computed(() => auth.user?.id ?? 0)
function reloadMemory(): void {
  const memory = readCatalogMemory(catalogUser.value)
  favoriteIds.value = memory.favorites
  recentIds.value = memory.recent
}
function toggleFavorite(id: number): void { favoriteIds.value = toggleScreenFavorite(catalogUser.value, id) }
function layoutLabel(screen: ScreenSummary): string {
  const names = (screen.layoutNames ?? []).map(name => name.trim()).filter(Boolean)
  return names.length ? tr('screenListUx.layouts', [names.join('\u3001')]) : ''
}
function readFilters(): void {
  if (route.path !== '/screens') return
  search.value = typeof route.query.q === 'string' ? route.query.q : ''
  status.value = route.query.status === 'published' || route.query.status === 'draft' || route.query.status === 'changed' ? route.query.status : 'all'
  sort.value = route.query.sort === 'name' ? 'name' : 'updated'
  const area = Number(route.query.area)
  areaFilter.value = Number.isSafeInteger(area) && area !== 0 ? area : ''
}
readFilters()
watch(() => route.fullPath, readFilters)
watch([search, status, sort, areaFilter], () => {
  if (route.path !== '/screens') return
  const query = { ...route.query, q: search.value || undefined, status: status.value === 'all' ? undefined : status.value,
    sort: sort.value === 'updated' ? undefined : sort.value, area: areaFilter.value === '' ? undefined : String(areaFilter.value) }
  if (route.query.q !== query.q || route.query.status !== query.status || route.query.sort !== query.sort || route.query.area !== query.area) void router.replace({ query })
})
const hasFilters = computed(() => !!search.value || status.value !== 'all' || sort.value !== 'updated' || areaFilter.value !== '')
function areaLabel(screen: ScreenSummary): string {
  if (screen.areaId == null) return tr('screensView.crossArea')
  const name = areas.value.find(area => area.id === screen.areaId)?.name
  return name ? `${name}（#${screen.areaId}）` : `#${screen.areaId}`
}
function compareScreens(a: ScreenSummary, b: ScreenSummary): number {
  return sort.value === 'name'
    ? a.name.localeCompare(b.name, undefined, { numeric: true }) || a.id - b.id
    : b.updatedTs - a.updatedTs || b.id - a.id
}
const screenSections = computed(() => {
  const terms = search.value.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean)
  const matched = screens.value.filter(screen => {
    if (admin.value && status.value === 'published' && !screen.publishedRevision) return false
    if (admin.value && status.value === 'draft' && screen.publishedRevision) return false
    if (admin.value && status.value === 'changed' && (!screen.publishedRevision || !screen.hasDraftChanges)) return false
    if (areaFilter.value !== '' && (areaFilter.value === -1 ? screen.areaId != null : screen.areaId !== areaFilter.value)) return false
    if (folderFilter.value === 0 && screen.folderId != null) return false
    if (typeof folderFilter.value === 'number' && folderFilter.value > 0 && screen.folderId !== folderFilter.value) return false
    const text = `${screen.name} ${screen.updatedBy} ${(screen.layoutNames ?? []).join(' ')}`.toLocaleLowerCase()
    return terms.every(term => text.includes(term))
  })
  const byId = new Map(matched.map(screen => [screen.id, screen]))
  const favorites = favoriteIds.value.flatMap(id => byId.has(id) ? [byId.get(id)!] : [])
  const favoriteSet = new Set(favorites.map(screen => screen.id))
  const recent = recentIds.value.filter(id => !favoriteSet.has(id)).flatMap(id => byId.has(id) ? [byId.get(id)!] : [])
  const pinned = new Set([...favorites, ...recent].map(screen => screen.id))
  const rest = matched.filter(screen => !pinned.has(screen.id)).sort(compareScreens)
  const titled = favorites.length + recent.length > 0
  return [
    { key: 'favorites', title: titled ? tr('screenListUx.favorites') : '', screens: favorites },
    { key: 'recent', title: titled ? tr('screenListUx.recent') : '', screens: recent },
    { key: 'rest', title: titled && rest.length ? tr('screenListUx.others') : '', screens: rest }
  ].filter(section => section.screens.length)
})
const filteredScreens = computed(() => screenSections.value.flatMap(section => section.screens))
function resetFilters(): void { search.value = ''; status.value = 'all'; sort.value = 'updated'; areaFilter.value = '' }
function primaryAction(screen: ScreenSummary): 'edit' | 'run' | null {
  return screenCardPrimaryAction(screen, canEdit(screen))
}
function openPrimary(screen: ScreenSummary): void {
  const action = primaryAction(screen)
  if (action === 'run') void router.push({ path: `/screens/${screen.id}`, query: route.query })
  else if (action === 'edit') void router.push(`/config/screens/${screen.id}`)
}
function screenAction(command: string, screen: ScreenSummary): void {
  if (command === 'workspace') openInWorkspace(screen)
  else if (command === 'createWorkbench') quickCreate.value?.open(screen.id)
  else if (command === 'edit') void router.push(`/config/screens/${screen.id}`)
  else if (command === 'duplicate') void duplicate(screen)
  else if (command === 'move') void moveScreen(screen)
  else if (command === 'delete') void remove(screen)
}
async function moveScreen(screen: ScreenSummary): Promise<void> {
  const options = foldersForArea(screen.areaId)
  const choices = options.map(item => item.label).join('\n')
  try {
    const { value } = await ElMessageBox.prompt(choices || tr('screensView.unfiledScreens'), tr('screensView.moveToFolder'), {
      inputPlaceholder: tr('screensView.unfiledScreens'),
      inputValue: options.find(item => item.id === screen.folderId)?.label ?? ''
    })
    const selected = options.find(item => item.label === value.trim())
    await screenApi.moveToFolder(screen.id, selected ? selected.id : null)
    await load()
  } catch (error) {
    if (error === 'cancel' || error === 'close') return
    actionError.value = errorMessage(error, tr('screensView.actionFailed'))
  }
}
function folderAction(command: string, node: { id: number; name: string; areaId: number | null }): void {
  if (command === 'rename') editFolder(folders.value.find(item => item.id === node.id))
  else if (command === 'delete') void removeFolder(node)
}
function editFolder(row?: ScreenFolder): void {
  folderForm.value = { id: row?.id, name: row?.name ?? '', areaId: row?.areaId ?? (typeof areaFilter.value === 'number' && areaFilter.value > 0 ? areaFilter.value : null), parentId: row?.parentId ?? null, revision: row?.revision }
  folderVisible.value = true
}
async function confirmFolder(): Promise<void> {
  const name = folderForm.value.name.trim()
  if (name.length < 1 || name.length > 80) { actionError.value = tr('screensView.folderNameRule'); return }
  try {
    if (folderForm.value.id) await screenApi.saveFolder(folderForm.value.id, { name, areaId: folderForm.value.areaId, parentId: folderForm.value.parentId, revision: folderForm.value.revision })
    else await screenApi.createFolder({ name, areaId: folderForm.value.areaId, parentId: folderForm.value.parentId })
    folderVisible.value = false
    actionError.value = ''
    await loadFolders()
  } catch (error) { actionError.value = errorMessage(error, tr('screensView.actionFailed')) }
}
async function removeFolder(node: { id: number; name: string }): Promise<void> {
  try {
    await ElMessageBox.confirm(tr('screensView.deleteFolderConfirm', [node.name]), tr('screensView.deleteFolder'))
    await screenApi.removeFolder(node.id)
    if (folderFilter.value === node.id) folderFilter.value = ''
    await load()
  } catch (error) {
    if (error === 'cancel' || error === 'close') return
    actionError.value = errorMessage(error, tr('screensView.actionFailed'))
  }
}
async function loadFolders(): Promise<void> {
  try { folders.value = await screenApi.folders(); foldersError.value = '' }
  catch (error) { foldersError.value = errorMessage(error, tr('screensView.folderLoadError')) }
}
function openInWorkspace(screen: ScreenSummary): void {
  void router.push({ path: '/workspace', query: { screen: String(screen.id) } })
}
async function preview(screen: ScreenSummary): Promise<void> {
  actionError.value = ''
  try {
    const detail = await screenApi.get(screen.id, canEdit(screen))
    previewDoc.value = detail.document; previewName.value = detail.name; previewVisible.value = true
  } catch (e) { actionError.value = errorMessage(e, tr('screensView.actionFailed')) }
}
async function duplicate(screen: ScreenSummary): Promise<void> {
  actionError.value = ''
  let created = false
  try {
    const detail = await screenApi.get(screen.id, true)
    const name = tr('screensView.duplicateName', [screen.name]).slice(0, 100)
    const row = await screenApi.create(name, screen.areaId ?? null)
    created = true
    await screenApi.save(row.id, name, row.revision, detail.document, screen.areaId ?? null, true)
    await load(); ElMessage.success(tr('screensView.duplicated', [name]))
  } catch (e) {
    // create 已成功但 save 的回执没回来时，画面可能已经写进去了：刷新列表让用户核对，
    // 不能只报「操作失败」，否则会留下一个没有提示的孤儿空画面。
    await load()
    actionError.value = created
      ? tr('actionUx.duplicateUnknown')
      : errorMessage(e, tr('screensView.actionFailed'))
  }
}
function thumbnailKey(screen: ScreenSummary): string {
  return `${screen.id}:${canEdit(screen) ? screen.revision : screen.publishedRevision ?? 0}`
}
async function ensureThumbnail(screen: ScreenSummary): Promise<void> {
  const key = thumbnailKey(screen)
  if (thumbnailKeys.get(screen.id) === key || thumbnailLoading.has(screen.id)) return
  thumbnailLoading.add(screen.id)
  try {
    const thumbnail = await screenApi.thumbnail(screen.id, canEdit(screen))
    if (!screens.value.some(item => item.id === screen.id)) return
    thumbnails.value[screen.id] = thumbnail
    thumbnailKeys.set(screen.id, key)
  } catch { /* 缩略图失败保留占位，不影响列表使用 */ }
  finally { thumbnailLoading.delete(screen.id) }
}
// 只给进入视口附近的卡片拉缩略图，避免画面多时首屏发起几十个文档请求。
function observeThumbnails(): void {
  const container = screenListRef.value
  if (!container) return
  const elements = [...container.querySelectorAll<HTMLElement>('[data-screen-thumb]')]
  if (!elements.length) return
  if (typeof IntersectionObserver === 'undefined') {
    for (const element of elements) {
      const screen = screens.value.find(item => item.id === Number(element.dataset.screenThumb))
      if (screen) void ensureThumbnail(screen)
    }
    return
  }
  if (!thumbObserver) {
    thumbObserver = new IntersectionObserver(entries => {
      for (const entry of entries) {
        if (!entry.isIntersecting) continue
        const id = Number((entry.target as HTMLElement).dataset.screenThumb)
        const screen = screens.value.find(item => item.id === id)
        if (screen) void ensureThumbnail(screen)
        thumbObserver?.unobserve(entry.target)
      }
    }, { rootMargin: '160px' })
  }
  for (const element of elements) thumbObserver.observe(element)
}
async function loadAreas(): Promise<void> {
  try {
    areas.value = (await areaApi.list()).map(area => ({ id: area.id, name: area.name }))
    areasError.value = ''
  } catch (error) {
    areasError.value = errorMessage(error, tr('screensView.areasFailed'))
  }
}
async function load(): Promise<void> {
  if (loading.value) return
  loading.value = true
  try {
    screens.value = await screenApi.list(admin.value)
    loadError.value = ''
    await loadFolders()
    for (const screen of screens.value) {
      if (thumbnailKeys.get(screen.id) === thumbnailKey(screen)) continue
      thumbnailKeys.delete(screen.id)
      delete thumbnails.value[screen.id]
    }
    await nextTick()
    observeThumbnails()
  }
  catch (e) { loadError.value = errorMessage(e, tr('screensView.actionFailed')) }
  finally { loading.value = false }
}
async function create(): Promise<void> {
  if (!configurableAreas.value.length) {
    try { configurableAreas.value = (await areaApi.list()).filter(area => isGlobal.value || can(auth.user, 'Configure', area.id)).map(area => ({ id: area.id, name: area.name })) }
    catch (e) { actionError.value = errorMessage(e, tr('screensView.actionFailed')); return }
  }
  createName.value = ''
  createAreaId.value = isGlobal.value ? null : configurableAreas.value[0]?.id ?? null
  createFolderId.value = typeof folderFilter.value === 'number' && folderFilter.value > 0 ? folderFilter.value : null
  createError.value = ''
  createVisible.value = true
}
// 创建失败留在对话框里提示：页面上的 actionError 会被模态遮罩挡住，用户只看到按钮没反应。
async function confirmCreate(): Promise<void> {
  const name = createName.value.trim()
  if (!name || name.length > 100) { createError.value = tr('screensView.enter1100Characters'); return }
  if (!isGlobal.value && createAreaId.value == null) { createError.value = tr('screensView.areaRequired'); return }
  createError.value = ''
  try {
    const screen = await screenApi.create(name, createAreaId.value, createFolderId.value)
    createVisible.value = false
    await router.push(`/config/screens/${screen.id}`)
  } catch (e) { createError.value = errorMessage(e, tr('screensView.actionFailed')) }
}
async function remove(screen: ScreenSummary): Promise<void> {
  let extra = ''
  try {
    const usage = await screenApi.usage(screen.id)
    const layouts = usage.layouts.filter(item => item.inDraft || item.inPublished).map(item => item.publishedName || item.name)
    const stations = usage.workstations.map(item => item.name)
    const instances = (usage.objectInstances ?? []).map(item => item.name)
    const referenced = (usage.referencedBy ?? []).map(item => item.name)
    const blocked = layouts.length + stations.length + instances.length + referenced.length > 0
    if (blocked) {
      const parts = [tr('designReview2.screenDeleteBlocked', [screen.name])]
      if (layouts.length || stations.length) parts.push(tr('designReview2.screenDeleteUsage', [layouts.join('、') || tr('designReview2.none'), stations.join('、') || tr('designReview2.none')]))
      if (instances.length) parts.push(tr('designReview2.screenDeleteInstances', [instances.join('、')]))
      if (referenced.length) parts.push(tr('designReview2.screenDeleteScreens', [referenced.join('、')]))
      if (usage.unreadable) parts.push(tr('designReview2.screenDeleteUnreadable'))
      await ElMessageBox.alert(parts.join(''), tr('screensView.deleteScreen'), { type: 'warning' })
      return
    }
    extra = usage.unreadable ? ` ${tr('designReview2.screenDeleteUnreadable')}` : ''
  } catch { extra = tr('designReview2.screenDeleteUsageUnknown') }
  try { await ElMessageBox.confirm(tr('screensView.deleteItIsAlsoRemovedFromRuntimeScreens', [screen.name]) + extra, tr('screensView.deleteScreen'), { type: 'warning' }) }
  catch { return }
  actionError.value = ''
  try { await screenApi.remove(screen.id, screen.revision); actionError.value = ''; await load() }
  catch (e) { actionError.value = errorMessage(e, tr('screensView.actionFailed')) }
}
onMounted(() => { reloadMemory(); void loadAreas(); void load() })
onBeforeUnmount(() => thumbObserver?.disconnect())
</script>
<style scoped>
.screen-filters { display: flex; align-items: center; flex-wrap: wrap; gap: 12px; margin-bottom: 16px; }
.screen-search { width: 280px; }
.screen-select { width: 160px; }
.screen-count { margin-left: auto; font-size: 13px; }
.screen-body { display: flex; align-items: stretch; min-height: 0; border-top: 1px solid var(--scada-border); }
.folder-tree { width: 220px; flex-shrink: 0; border-right: 1px solid var(--scada-border); padding: 8px; }
.folder-tree-heading { display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px; }
.folder-item { display: block; width: 100%; text-align: left; background: transparent; border: 0; color: inherit; padding: 6px 8px; cursor: pointer; border-radius: 4px; }
.folder-item.active { background: var(--scada-tag-info-bg, #244d46); color: var(--el-color-white); font-weight: 600; }
.folder-item-row { display: flex; align-items: center; }
.screen-list { flex: 1; min-width: 0; }
.screen-card { display: grid; grid-template-columns: 128px minmax(0, 1fr) minmax(160px, .4fr) auto; align-items: center; gap: 16px; min-width: 0; padding: 14px 0; border-bottom: 1px solid var(--scada-border); }
.screen-preview { width: 128px; align-self: center; }
.screen-preview.is-openable { cursor: pointer; }
.screen-preview.is-openable:hover { opacity: .85; }
.screen-name-link { padding: 0; border: 0; background: transparent; color: inherit; font: inherit; text-align: left; cursor: pointer; overflow-wrap: anywhere; }
.screen-name-link:hover { color: var(--scada-primary); text-decoration: underline; }
.screen-name-link:focus-visible { outline: 2px solid var(--scada-primary); outline-offset: 2px; border-radius: 2px; }
.screen-preview-empty { aspect-ratio: 16 / 9; border: 1px solid var(--scada-border); border-radius: 4px; background: var(--scada-panel-muted); }
.screen-info { min-width: 0; }
.screen-section { margin: 14px 0 0; font-size: 12px; font-weight: 600; color: var(--scada-text-muted); }
.screen-favorite { border: 0; background: transparent; color: var(--scada-text-muted); cursor: pointer; font-size: 16px; line-height: 1; padding: 0; }
.screen-favorite.selected { color: var(--el-color-warning); }
.screen-heading, .screen-meta, .card-actions { display: flex; align-items: center; gap: 8px; }
.screen-heading, .screen-meta { flex-wrap: wrap; }
.screen-heading .el-tag { flex-shrink: 0; }
.screen-card h3 { margin: 0; font-size: 15px; line-height: 1.5; }
.screen-meta { margin: 4px 0 0; font-size: 12px; }
.screen-versions { display: flex; flex-wrap: wrap; gap: 4px 16px; font-size: 13px; }
.card-actions { justify-content: flex-end; flex-wrap: wrap; }
.card-actions :deep(.el-button + .el-button) { margin-left: 0; }
.screen-card h3, .screen-card p { overflow-wrap: anywhere; }
.toolbar h3 { margin: 0; }
.screens-path-link { font-size: 13px; margin-right: 8px; }
.screens-path-hint { margin: 0 0 12px; }
.info-icon { color: var(--scada-text-muted); cursor: help; }
@media (max-width: 760px) {
  .screen-search { width: 100%; }
  .screen-select { flex: 1; min-width: 120px; }
  .screen-count { width: 100%; margin-left: 0; }
  .screen-card { grid-template-columns: minmax(0, 1fr) auto; align-items: start; gap: 8px 12px; padding: 12px 0; }
  .screen-preview { display: none; }
  .screen-versions { grid-column: 1 / -1; grid-row: 2; }
  .card-actions { grid-column: 1 / -1; grid-row: 3; justify-content: flex-start; }
  .screen-heading { gap: 4px 8px; }
}
</style>
