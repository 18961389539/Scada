<template>
  <nav class="screen-directory" :aria-label="$t('runtimeImprovements.screenDirectory')" data-test="nav-list">
    <div class="directory-heading">{{ $t('runtimeImprovements.screenDirectory') }}</div>
    <p v-if="targetLabel" class="directory-target" data-test="directory-target">{{ $t('consoleUx.openIntoRegion', [targetLabel]) }}</p>
    <div class="directory-search"><el-input v-model="search" size="small" clearable :placeholder="$t('runtimeImprovements.searchScreens')" :aria-label="$t('runtimeImprovements.searchScreens')" data-test="directory-search" /></div>
    <div class="directory-filters" :aria-label="$t('runtimeImprovements.screenFilter')">
      <button v-for="option in filters" :key="option.value" type="button" :aria-pressed="filter === option.value" :data-test="`directory-filter-${option.value}`" @click="filter = option.value">{{ $t(option.label) }}</button>
    </div>
    <div class="directory-results">
      <template v-if="treeNodes.length">
        <DirectoryTree :nodes="treeNodes" :active-screen-id="activeScreenId" :favorite-ids="favoriteIds" @navigate="navigate" @toggle-favorite="toggleFavorite" />
      </template>
      <p v-if="!treeNodes.length" class="directory-empty" data-test="directory-empty">
        {{ $t(search ? 'runtimeImprovements.noMatchingScreens'
          : filter === 'favorites' ? 'runtimeImprovements.noFavoriteScreens'
            : filter === 'recent' ? 'runtimeImprovements.noRecentScreens' : 'runtimeImprovements.noScreens') }}
      </p>
    </div>
  </nav>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { ScreenSummary } from '../../screens/model'
import type { ScreenFolder } from '../../api/screens'
import { tr } from '../../i18n'
import DirectoryTree, { type DirectoryNode } from './DirectoryTree.vue'

const props = defineProps<{ screens: ScreenSummary[]; folders?: ScreenFolder[]; activeScreenId?: number; storageKey: string; targetLabel?: string }>()
const emit = defineEmits<{ navigate: [screenId: number] }>()
const search = ref(''), filter = ref<'all' | 'favorites' | 'recent'>('all')
const favoriteIds = ref<number[]>([]), recentIds = ref<number[]>([])
const key = computed(() => `scada-console-directory:${encodeURIComponent(props.storageKey)}`)
const changeEvent = 'scada-console-directory-change'
const filters = [
  { value: 'all', label: 'runtimeImprovements.allScreens' },
  { value: 'favorites', label: 'runtimeImprovements.favorites' },
  { value: 'recent', label: 'runtimeImprovements.recent' }
] as const
const ids = (value: unknown): number[] => Array.isArray(value) ? [...new Set(value.filter((id): id is number => Number.isSafeInteger(id) && id > 0))].slice(0, 1000) : []
function load(): void {
  try {
    const stored = JSON.parse(localStorage.getItem(key.value) ?? '{}')
    favoriteIds.value = ids(stored?.favorites)
    recentIds.value = ids(stored?.recent).slice(0, 20)
  } catch { favoriteIds.value = []; recentIds.value = [] }
}
function persist(): void {
  try { localStorage.setItem(key.value, JSON.stringify({ favorites: favoriteIds.value, recent: recentIds.value })) } catch { /* Preferences remain available in this window. */ }
  window.dispatchEvent(new CustomEvent(changeEvent, { detail: key.value }))
}
function remember(id: number): void {
  if (!props.screens.some(screen => screen.id === id && screen.publishedRevision != null) || recentIds.value[0] === id) return
  recentIds.value = [id, ...recentIds.value.filter(previous => previous !== id)].slice(0, 20)
  persist()
}
function navigate(id: number): void { remember(id); emit('navigate', id) }
function toggleFavorite(id: number): void {
  favoriteIds.value = favoriteIds.value.includes(id) ? favoriteIds.value.filter(previous => previous !== id) : [...favoriteIds.value, id]
  persist()
}
watch(key, () => { search.value = ''; filter.value = 'all'; load() }, { immediate: true })
watch([() => props.activeScreenId, () => props.screens, key], ([id]) => { if (id != null) remember(id) }, { immediate: true })
function sync(event: Event): void {
  if ((event instanceof StorageEvent && event.key === key.value) || (event instanceof CustomEvent && event.detail === key.value)) load()
}
onMounted(() => { window.addEventListener('storage', sync); window.addEventListener(changeEvent, sync) })
onBeforeUnmount(() => { window.removeEventListener('storage', sync); window.removeEventListener(changeEvent, sync) })
function sortScreens(items: ScreenSummary[]): ScreenSummary[] {
  return [...items].sort((a, b) => a.name.localeCompare(b.name, undefined, { numeric: true }))
}
function folderChildren(parentId: number | null, folders: ScreenFolder[], screensByFolder: Map<number, ScreenSummary[]>, unfiled: ScreenSummary[], depth: number): DirectoryNode[] {
  const children = folders.filter(folder => (folder.parentId ?? null) === parentId)
    .sort((a, b) => (a.sortOrder - b.sortOrder) || a.name.localeCompare(b.name, undefined, { numeric: true }))
    .map((folder): DirectoryNode | null => {
      const nested = folderChildren(folder.id, folders, screensByFolder, [], depth + 1)
      const own = sortScreens(screensByFolder.get(folder.id) ?? [])
      if (!nested.length && !own.length) return null
      return { type: 'folder' as const, id: folder.id, name: folder.name, depth, children: [...nested, ...own.map(screen => ({ type: 'screen' as const, screen, depth: depth + 1 }))] }
    })
    .filter((node): node is DirectoryNode => node != null)
  if (parentId == null && unfiled.length) {
    children.push({ type: 'folder', id: 0, name: tr('screensView.unfiledScreens'), depth, children: sortScreens(unfiled).map(screen => ({ type: 'screen' as const, screen, depth: depth + 1 })) })
  }
  return children
}
const treeNodes = computed((): DirectoryNode[] => {
  const query = search.value.trim().toLocaleLowerCase()
  let screens = props.screens.filter(screen => screen.publishedRevision != null && (!query || screen.name.toLocaleLowerCase().includes(query)))
  if (filter.value === 'favorites') screens = screens.filter(screen => favoriteIds.value.includes(screen.id))
  if (filter.value === 'recent') {
    const byId = new Map(screens.map(screen => [screen.id, screen]))
    screens = recentIds.value.flatMap(id => byId.has(id) ? [byId.get(id)!] : [])
    return screens.map(screen => ({ type: 'screen', screen, depth: 0 }))
  }
  const folders = props.folders ?? []
  if (!folders.length) return sortScreens(screens).map(screen => ({ type: 'screen' as const, screen, depth: 0 }))
  const known = new Set(folders.map(folder => folder.id))
  const screensByFolder = new Map<number, ScreenSummary[]>()
  const unfiled: ScreenSummary[] = []
  for (const screen of screens) {
    const folderId = screen.folderId
    if (folderId != null && known.has(folderId)) {
      const list = screensByFolder.get(folderId) ?? []
      list.push(screen)
      screensByFolder.set(folderId, list)
    } else unfiled.push(screen)
  }
  return folderChildren(null, folders, screensByFolder, unfiled, 0)
})
</script>

<style scoped>
.screen-directory { display: flex; flex-direction: column; height: 100%; min-height: 0; color: var(--console-text); font-size: 12px; }
.directory-heading { padding: 6px 8px; font-weight: 600; background: var(--console-header); }
.directory-target { margin: 0; padding: 4px 8px; color: var(--console-accent-ink); background: #17352e; }
.directory-search { padding: 8px; }
.directory-filters { display: flex; flex-wrap: wrap; gap: 4px; padding: 0 8px 8px; }
.directory-filters button { flex: 1; min-height: 28px; border: 1px solid var(--console-border-strong); border-radius: 4px; background: transparent; color: inherit; cursor: pointer; font-size: 12px; padding: 3px 6px; }
.directory-filters button[aria-pressed="true"] { background: var(--console-accent-bg); color: var(--console-accent-ink); border-color: var(--console-accent); }
.directory-results { overflow: auto; min-height: 0; flex: 1; }
.directory-group h3 { font-size: 11px; color: var(--console-text-muted); background: var(--console-group); padding: 6px 8px; margin: 0; overflow-wrap: anywhere; }
.directory-row { display: flex; align-items: stretch; border-bottom: 1px solid var(--console-divider); }
.directory-screen, .directory-favorite { border: 0; background: transparent; color: inherit; cursor: pointer; }
.directory-screen { min-width: 0; flex: 1; text-align: left; padding: 9px 8px; overflow-wrap: anywhere; }
.directory-favorite { flex-shrink: 0; width: 30px; min-height: 34px; font-size: 17px; color: var(--console-text-muted); }
.directory-favorite.selected { color: #f4cd72; }
.directory-row.current { background: #203c3a; box-shadow: inset 3px 0 var(--console-accent); }
.directory-row:hover { background: var(--console-header); }
.directory-screen[aria-current="page"] { color: var(--console-accent-ink); font-weight: 600; }
button:focus-visible { outline: 2px solid var(--console-accent); outline-offset: -2px; }
.directory-empty { margin: 0; padding: 12px 8px; color: var(--console-text-muted); overflow-wrap: anywhere; }
</style>
