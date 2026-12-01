<template>
  <div class="directory-tree">
    <template v-for="(node, index) in nodes" :key="node.type === 'folder' ? `f-${node.id}` : `s-${node.screen.id}-${index}`">
      <div v-if="node.type === 'folder'" class="directory-folder" :style="{ paddingLeft: `${8 + node.depth * 12}px` }">{{ node.name }}</div>
      <div v-else class="directory-row" :class="{ current: node.screen.id === activeScreenId }" :style="{ paddingLeft: `${node.depth * 12}px` }">
        <button type="button" class="directory-screen" :data-test="`nav-${node.screen.id}`" :aria-current="node.screen.id === activeScreenId ? 'page' : undefined" :title="node.screen.name" @click="emit('navigate', node.screen.id)">{{ node.screen.name }}</button>
        <button
          type="button" class="directory-favorite" :class="{ selected: favoriteIds.includes(node.screen.id) }"
          :aria-pressed="favoriteIds.includes(node.screen.id)"
          :aria-label="$t(favoriteIds.includes(node.screen.id) ? 'runtimeImprovements.removeFavorite' : 'runtimeImprovements.addFavorite', [node.screen.name])"
          :title="$t(favoriteIds.includes(node.screen.id) ? 'runtimeImprovements.removeFavorite' : 'runtimeImprovements.addFavorite', [node.screen.name])"
          :data-test="`directory-favorite-${node.screen.id}`" @click="emit('toggle-favorite', node.screen.id)">{{ favoriteIds.includes(node.screen.id) ? '★' : '☆' }}</button>
      </div>
      <DirectoryTree v-if="node.type === 'folder'" :nodes="node.children" :active-screen-id="activeScreenId" :favorite-ids="favoriteIds" @navigate="id => emit('navigate', id)" @toggle-favorite="id => emit('toggle-favorite', id)" />
    </template>
  </div>
</template>
<script setup lang="ts">
import type { ScreenSummary } from '../../screens/model'
export type DirectoryNode =
  | { type: 'folder'; id: number; name: string; depth: number; children: DirectoryNode[] }
  | { type: 'screen'; screen: ScreenSummary; depth: number }
defineProps<{ nodes: DirectoryNode[]; activeScreenId?: number; favoriteIds: number[] }>()
const emit = defineEmits<{ navigate: [screenId: number]; 'toggle-favorite': [screenId: number] }>()
</script>
<style scoped>
.directory-folder { font-size: 11px; color: var(--console-text-muted); background: var(--console-group); padding: 6px 8px; margin: 0; overflow-wrap: anywhere; }
.directory-row { display: flex; align-items: stretch; border-bottom: 1px solid var(--console-divider); }
.directory-screen, .directory-favorite { border: 0; background: transparent; color: inherit; cursor: pointer; }
.directory-screen { min-width: 0; flex: 1; text-align: left; padding: 9px 8px; overflow-wrap: anywhere; }
.directory-favorite { flex-shrink: 0; width: 30px; min-height: 34px; }
.directory-row.current .directory-screen { background: var(--console-accent-bg); color: var(--console-accent-ink); }
</style>
