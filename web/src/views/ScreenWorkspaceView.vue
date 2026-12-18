<template>
  <div class="page page--fill page--workspace screen-workspace" data-test="screen-workspace">
    <div class="ws-toolbar">
      <div class="ws-heading">
        <strong>{{ $t('workspace.title') }}</strong>
        <span class="muted" data-test="workspace-count">{{ $t('workspace.tabCount', [tabs.length, MAX_TABS]) }}</span>
      </div>
      <div class="ws-actions">
        <el-radio-group :model-value="layoutMode" size="small" :aria-label="$t('workspace.layoutLabel')" data-test="workspace-layout" @change="onLayoutChange">
          <el-radio-button value="single" data-test="workspace-layout-single">{{ $t('workspace.layoutSingle') }}</el-radio-button>
          <el-radio-button value="grid2" data-test="workspace-layout-grid2">2×2</el-radio-button>
          <el-radio-button value="grid3" data-test="workspace-layout-grid3">3×3</el-radio-button>
        </el-radio-group>
        <el-tooltip :content="$t('workspace.cacheHint')" placement="bottom">
          <el-checkbox v-model="cachePages" :disabled="layoutMode !== 'single'" data-test="workspace-cache" @change="onCacheChange">{{ $t('workspace.cache') }}</el-checkbox>
        </el-tooltip>
        <el-button-group>
          <el-button :icon="ArrowLeft" :disabled="!canGoBack" :title="$t('workspace.back')" :aria-label="$t('workspace.back')" data-test="workspace-back" @click="goBack" />
          <el-button :icon="ArrowRight" :disabled="!canGoForward" :title="$t('workspace.forward')" :aria-label="$t('workspace.forward')" data-test="workspace-forward" @click="goForward" />
        </el-button-group>
        <el-dropdown v-if="tabs.length" trigger="click" popper-class="ws-all-tabs-popper" @command="activateFromList">
          <el-button :icon="List" :title="$t('workspace.allTabs')" :aria-label="$t('workspace.allTabs')" data-test="workspace-all-tabs" />
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item v-for="tab in tabs" :key="tab.key" :command="tab.key" :class="{ 'ws-all-active': tab.key === activeKey }" :data-test="`workspace-all-tab-${tab.key}`">
                <span class="ws-all-name">{{ tab.name }}</span>
                <span class="ws-all-id">#{{ tab.screenId }}</span>
                <button
                  v-if="tabAlarmBadgeText(tabAlarmSummary(tab))" type="button" class="ws-all-alarm is-button"
                  :class="{ 'is-incomplete': tabAlarmSummary(tab).incomplete }" :title="tabAlarmTitle(tab)"
                  :aria-label="tabAlarmTitle(tab)" data-test="workspace-all-alarm" @click.stop="openScreenAlarms(tab)">{{ tabAlarmBadgeText(tabAlarmSummary(tab)) }}</button>
              </el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
        <el-dropdown trigger="click" @command="onTabCommand">
          <el-button :icon="MoreFilled" :title="$t('workspace.tabActions')" :aria-label="$t('workspace.tabActions')" data-test="workspace-tab-actions" />
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item command="reopen" :disabled="!closedStack.length" data-test="workspace-reopen">{{ $t('workspace.reopenTab') }}</el-dropdown-item>
              <el-dropdown-item command="copyLink" :disabled="!tabs.length" data-test="workspace-copy-link">{{ $t('workspace.copyLink') }}</el-dropdown-item>
              <el-dropdown-item divided command="closeOthers" :disabled="tabs.length <= 1" data-test="workspace-close-others">{{ $t('workspace.closeOthers') }}</el-dropdown-item>
              <el-dropdown-item command="closeAll" :disabled="!tabs.length" data-test="workspace-close-all">{{ $t('workspace.closeAll') }}</el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
        <el-button :icon="Bell" :class="{ 'ws-alarm-entry': alarmSummaryTotal > 0 }" data-test="workspace-alarm-summary" @click="openAlarmSummary">
          {{ $t('workspace.alarmSummary') }}<span v-if="alarmSummaryTotal" class="ws-alarm-total" data-test="workspace-alarm-summary-count">{{ alarmSummaryTotal }}</span>
        </el-button>
        <el-dropdown trigger="click" popper-class="ws-presets-popper" @command="onPresetCommand">
          <el-button :icon="FolderOpened" data-test="workspace-presets">{{ $t('workspace.presets') }}</el-button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item v-for="preset in presets" :key="preset.id" :command="`apply:${preset.id}`" data-test="workspace-preset-option">
                <span class="ws-preset-name">{{ preset.name }}</span>
                <el-tag v-if="preset.id === defaultPresetId" size="small" type="success" class="tag-quiet ws-preset-badge">{{ $t('workspace.presetsDefault') }}</el-tag>
                <span class="ws-all-id">{{ preset.screens.length }}</span>
              </el-dropdown-item>
              <el-dropdown-item v-if="!presets.length" disabled data-test="workspace-preset-empty">{{ $t('workspace.presetsEmpty') }}</el-dropdown-item>
              <el-dropdown-item :divided="presets.length > 0" command="save" :disabled="!tabs.length" data-test="workspace-preset-save">{{ $t('workspace.presetsSave') }}</el-dropdown-item>
              <el-dropdown-item divided command="manage" data-test="workspace-presets-manage">{{ $t('workspace.presetsManage') }}</el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
        <el-button type="primary" :icon="Plus" data-test="workspace-open" @click="openCatalog">{{ $t('workspace.openScreen') }}</el-button>
        <span class="muted tiny ws-shortcuts">{{ $t('workspace.shortcuts') }}</span>
      </div>
    </div>

    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon data-test="workspace-load-error">
      <el-button link type="primary" @click="loadScreens">{{ $t('workspace.retry') }}</el-button>
    </el-alert>
    <el-alert v-if="notice" :title="notice" type="warning" closable show-icon data-test="workspace-notice" @close="notice = ''" />
    <el-alert v-if="gridOverflowCount" :title="$t('workspace.grid2Overflow', [gridOverflowCount])" type="warning" :closable="false" show-icon data-test="workspace-grid-overflow" />

    <div ref="tabStrip" class="ws-tabs" role="tablist" :aria-label="$t('workspace.title')" data-test="workspace-tabs" @wheel="onTabsWheel" @dblclick.self="openCatalog">
      <div
        v-for="(tab, index) in tabs"
        :key="tab.key"
        :id="`ws-tab-${tab.key}`"
        class="ws-tab"
        :class="{ active: tab.key === activeKey, dragging: dragIndex === index, 'drag-over': dragOverIndex === index && dragIndex !== index }"
        role="tab"
        :tabindex="tab.key === activeKey ? 0 : -1"
        draggable="true"
        :aria-selected="tab.key === activeKey"
        :aria-controls="`ws-pane-${tab.key}`"
        :data-test="`workspace-tab-${tab.key}`"
        :data-screen-id="tab.screenId"
        @click="activate(tab.key)"
        @keydown="onTabKeydown($event, index)"
        @mousedown.middle.prevent
        @auxclick="onAuxClick($event, tab.key)"
        @contextmenu.prevent.stop="openMenu($event, tab.key)"
        @dragstart="startDrag(index, $event)"
        @dragover.prevent="dragOverIndex = index"
        @drop.prevent="dropTab(index)"
        @dragend="endDrag"
      >
        <span v-if="tab.pinned" class="ws-tab-pin" data-test="workspace-pin-icon" :title="$t('workspace.pinned')"><el-icon><StarFilled /></el-icon></span>
        <span class="ws-tab-name" :title="tab.name">{{ tab.name }}</span>
        <span class="ws-tab-id">#{{ tab.screenId }}</span>
        <span v-if="tabLockouts(tab).length" class="ws-tab-lockout" :class="{ 'is-no-operate': tabLockOutNoOperate(tab) }" :title="tabLockoutTitle(tab)" data-test="workspace-tab-lockout">{{ tabLockoutSummary(tab) }}</span>
        <button
          v-if="tabAlarmBadgeText(tabAlarmSummary(tab))" type="button" class="ws-tab-alarm is-button"
          :class="{ 'is-incomplete': tabAlarmSummary(tab).incomplete }" :title="tabAlarmTitle(tab)"
          :aria-label="tabAlarmTitle(tab)" data-test="workspace-tab-alarm" @click.stop="openScreenAlarms(tab)">{{ tabAlarmBadgeText(tabAlarmSummary(tab)) }}</button>
        <span
          v-if="tabTrustViews[tab.key]" class="ws-tab-paused ws-tab-trust"
          :class="`is-${tabTrustViews[tab.key]?.level}`"
          :title="tabTrustTitle(tab)" :aria-label="tabTrustTitle(tab)"
          :data-trust-state="tabTrustViews[tab.key]?.state ?? 'paused'"
          data-test="workspace-tab-trust"
        >{{ tabTrustViews[tab.key]?.icon === 'warn' ? '⚠' : 'Ⅱ' }}</span>
        <span
          v-if="!tab.pinned"
          class="ws-tab-close"
          role="button"
          tabindex="0"
          :aria-label="$t('workspace.close', [tab.name])"
          :title="$t('workspace.close', [tab.name])"
          @click.stop="closeTab(tab.key)"
          @keydown.enter.stop="closeTab(tab.key)"
          @keydown.space.stop.prevent="closeTab(tab.key)"
        ><el-icon><Close /></el-icon></span>
      </div>
      <span v-if="!tabs.length" class="muted ws-tabs-empty">{{ $t('workspace.noTabs') }}</span>
    </div>

    <nav v-if="activeTab && activeTab.history.length > 1" class="ws-trail" :aria-label="$t('workspace.trail')" data-test="workspace-trail">
      <button
        v-for="(entry, index) in activeTab.history"
        :key="`${entry.screenId}-${index}`"
        type="button"
        :class="{ current: index === activeTab.index }"
        :aria-current="index === activeTab.index ? 'page' : undefined"
        @click="jumpTrail(index)"
      >{{ entry.name }}</button>
    </nav>

    <div class="ws-body">
      <el-empty v-if="!tabs.length" :description="$t('workspace.emptyHint')" :image-size="90" data-test="workspace-empty">
        <el-button type="primary" :icon="Plus" @click="openCatalog">{{ $t('workspace.openScreen') }}</el-button>
      </el-empty>
      <template v-else-if="layoutMode === 'single'">
        <div v-for="tab in tabs" v-show="tab.key === activeKey" :id="`ws-pane-${tab.key}`" :key="tab.key" class="ws-pane" role="tabpanel" :aria-labelledby="`ws-tab-${tab.key}`" :data-test="`workspace-pane-${tab.key}`">
          <ScreenRuntime
            v-if="tab.mounted"
            :key="`${tab.key}-${tab.reloadNonce}`"
            :screen-id="tab.screenId"
            fill
            initial-zoom="fit"
            navigate-mode="tabs"
            toolbar-mode="embedded"
            :suspended="tab.key !== activeKey"
            :highlight-tag-ids="highlightTagsFor(tab.key)"
            @navigate="onNavigate"
            @screen-loaded="screen => onScreenLoaded(tab.key, screen)"
            @data-trust="snapshot => onDataTrust(tab.key, snapshot)"
          />
        </div>
      </template>
      <div v-else class="ws-grid" :class="`is-${layoutMode}`" data-test="workspace-grid">
        <section
          v-for="tab in gridTabs"
          :key="`${tab.key}-${tab.reloadNonce}`"
          class="ws-cell"
          :class="{ active: tab.key === activeKey }"
          :data-screen-id="tab.screenId"
          data-test="workspace-cell"
          @click.self="activate(tab.key)"
        >
          <header class="ws-cell-head" @click="activate(tab.key)">
            <span class="ws-cell-name" :title="tab.name">{{ tab.name }}</span>
            <span class="ws-tab-id">#{{ tab.screenId }}</span>
            <span v-if="tabLockouts(tab).length" class="ws-tab-lockout" :class="{ 'is-no-operate': tabLockOutNoOperate(tab) }" :title="tabLockoutTitle(tab)" data-test="workspace-cell-lockout">{{ tabLockoutSummary(tab) }}</span>
            <button
              v-if="tabAlarmBadgeText(tabAlarmSummary(tab))" type="button" class="ws-tab-alarm is-button"
              :class="{ 'is-incomplete': tabAlarmSummary(tab).incomplete }" :title="tabAlarmTitle(tab)"
              :aria-label="tabAlarmTitle(tab)" data-test="workspace-cell-alarm" @click.stop="openScreenAlarms(tab)">{{ tabAlarmBadgeText(tabAlarmSummary(tab)) }}</button>
            <button v-if="!tab.pinned" type="button" class="ws-cell-close" :aria-label="$t('workspace.close', [tab.name])" data-test="workspace-cell-close" @click.stop="closeTab(tab.key)"><el-icon><Close /></el-icon></button>
          </header>
          <ScreenRuntime
            :screen-id="tab.screenId"
            fill
            initial-zoom="fit"
            navigate-mode="tabs"
            toolbar-mode="embedded"
            :highlight-tag-ids="highlightTagsFor(tab.key)"
            @navigate="onNavigate"
            @screen-loaded="screen => onScreenLoaded(tab.key, screen)"
            @data-trust="snapshot => onDataTrust(tab.key, snapshot)"
          />
        </section>
        <button v-if="gridTabs.length < gridSize" type="button" class="ws-cell is-empty" data-test="workspace-grid-empty" @click="openCatalog">
          <el-icon><Plus /></el-icon>
          <span>{{ $t('workspace.gridEmpty') }}</span>
        </button>
      </div>
    </div>

    <el-dialog v-model="catalogVisible" :title="$t('workspace.openScreen')" width="760px" destroy-on-close data-test="workspace-catalog">
      <div class="catalog-toolbar">
        <el-input
          v-model="search"
          clearable
          :prefix-icon="Search"
          :placeholder="$t('workspace.searchPlaceholder')"
          :aria-label="$t('workspace.searchPlaceholder')"
          data-test="workspace-search"
        />
        <el-button :icon="Refresh" :loading="loading" :title="$t('workspace.refresh')" :aria-label="$t('workspace.refresh')" data-test="workspace-refresh" @click="loadScreens" />
      </div>
      <p class="muted tiny">{{ $t('workspace.publishedHint') }}</p>
      <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon>
        <el-button link type="primary" @click="loadScreens">{{ $t('workspace.retry') }}</el-button>
      </el-alert>
      <div v-else v-loading="loading" class="catalog-list">
        <div v-for="screen in filteredScreens" :key="screen.id" class="catalog-row-wrap">
          <el-checkbox
            :model-value="catalogSelection.includes(screen.id)"
            :aria-label="$t('workspace.selectScreen', [screen.name])"
            :data-test="`workspace-catalog-check-${screen.id}`"
            @change="toggleCatalogSelection(screen.id)"
          />
          <button type="button" class="catalog-row" :data-test="`workspace-catalog-${screen.id}`" @click="openScreen(screen.id)">
            <span class="catalog-name">{{ screen.name }}</span>
            <span class="catalog-meta">#{{ screen.id }} · r{{ screen.publishedRevision }}</span>
            <el-tag v-if="isOpen(screen.id)" size="small" class="tag-quiet" :type="undefined">{{ $t('workspace.opened') }}</el-tag>
            <el-icon class="catalog-open"><Plus /></el-icon>
          </button>
        </div>
        <el-empty
          v-if="!loading && !filteredScreens.length"
          :description="search ? $t('workspace.noMatches') : $t('workspace.noScreens')"
          :image-size="70"
        />
      </div>
      <template #footer>
        <el-button type="primary" :disabled="!catalogSelection.length" data-test="workspace-catalog-add" @click="addSelectedScreens">{{ $t('workspace.batchAdd', [catalogSelection.length]) }}</el-button>
        <el-button @click="catalogVisible = false">{{ $t('workspace.closeDialog') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="presetsVisible" :title="$t('workspace.presetsManage')" width="680px" destroy-on-close data-test="workspace-presets-dialog">
      <div class="ws-preset-save-row">
        <el-input
          v-model="presetName" :maxlength="MAX_PRESET_NAME" :placeholder="$t('workspace.presetsNamePlaceholder')"
          :aria-label="$t('workspace.presetsNamePlaceholder')" data-test="workspace-preset-name" @keyup.enter="savePresetFromDialog"
        />
        <el-button type="primary" :disabled="!tabs.length" data-test="workspace-preset-save-current" @click="savePresetFromDialog">{{ $t('workspace.presetsSaveCurrent') }}</el-button>
      </div>
      <p class="muted tiny">{{ $t('workspace.presetsDefaultHint') }}</p>
      <el-alert v-if="presetError" :title="presetError" type="warning" :closable="false" show-icon data-test="workspace-preset-error" />
      <div v-if="presets.length" class="ws-preset-list">
        <div v-for="preset in presets" :key="preset.id" class="ws-preset-row" data-test="workspace-preset-row">
          <div class="ws-preset-info">
            <div class="ws-preset-title">
              <strong>{{ preset.name }}</strong>
              <el-tag v-if="preset.id === defaultPresetId" size="small" type="success" class="tag-quiet">{{ $t('workspace.presetsDefault') }}</el-tag>
              <span class="muted tiny">{{ $t('workspace.presetsMeta', [preset.screens.length, layoutLabel(preset.layout)]) }}</span>
            </div>
            <span class="muted tiny ws-preset-screens" :title="presetScreenNames(preset)">{{ presetScreenNames(preset) }}</span>
          </div>
          <div class="ws-preset-actions">
            <el-button size="small" type="primary" plain data-test="workspace-preset-apply" @click="applyPresetFromDialog(preset.id)">{{ $t('workspace.presetsApply') }}</el-button>
            <el-button size="small" data-test="workspace-preset-default" @click="toggleDefaultPreset(preset.id)">{{ preset.id === defaultPresetId ? $t('workspace.presetsUnsetDefault') : $t('workspace.presetsSetDefault') }}</el-button>
            <el-button size="small" type="danger" plain data-test="workspace-preset-delete" @click="deletePreset(preset)">{{ $t('workspace.presetsDelete') }}</el-button>
          </div>
        </div>
      </div>
      <el-empty v-else :description="$t('workspace.presetsEmpty')" :image-size="70" data-test="workspace-presets-empty" />
      <template #footer>
        <el-button @click="presetsVisible = false">{{ $t('workspace.closeDialog') }}</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="alarmSummaryVisible" :title="$t('workspace.alarmSummaryTitle')" width="680px" destroy-on-close data-test="workspace-alarm-summary-dialog">
      <el-alert v-if="alarmSummaryIssue" :title="alarmSummaryIssue" type="warning" :closable="false" show-icon data-test="workspace-alarm-summary-incomplete" />
      <div v-if="alarmSummaryGroups.length" class="ws-summary-groups">
        <section v-for="group in alarmSummaryGroups" :key="group.tab.key" class="ws-summary-group" :data-test="`workspace-summary-group-${group.tab.screenId}`">
          <header class="ws-summary-head">
            <strong>{{ group.tab.name }}</strong>
            <span class="ws-tab-id">#{{ group.tab.screenId }}</span>
            <span v-if="group.summary.count" class="ws-summary-count">{{ $t('workspace.alarmSummaryGroupCount', [group.summary.count]) }}</span>
            <span v-if="group.summary.reason" class="ws-summary-incomplete">{{ alarmReasonText(group.summary.reason) }}</span>
            <el-button v-if="group.summary.reason === 'prefetch-failed'" size="small" link type="primary" data-test="workspace-summary-retry-tags" @click="retryTabTags(group.tab)">{{ $t('workspaceAlarms.retryBindings') }}</el-button>
            <el-button size="small" link type="primary" class="ws-summary-locate" data-test="workspace-summary-locate" @click="locateSummaryTab(group.tab)">{{ $t('workspace.alarmSummaryLocate') }}</el-button>
          </header>
          <ul v-if="group.summary.alarms.length" class="ws-alarm-list">
            <li v-for="alarm in group.summary.alarms" :key="alarm.id">
              <button type="button" class="ws-alarm-item ws-summary-alarm" :data-test="`workspace-summary-alarm-${alarm.id}`" @click="locateSummaryAlarm(group.tab, alarm)">
                <span class="ws-summary-level">{{ levelLabel(alarm.level) }}</span>
                <span class="ws-summary-message">{{ alarm.message }}</span>
                <span class="ws-tab-id">#{{ alarm.tagId }}</span>
              </button>
            </li>
          </ul>
          <p v-else class="muted tiny ws-summary-empty">{{ alarmReasonText(group.summary.reason) }}</p>
        </section>
      </div>
      <el-empty v-else :description="$t('workspace.alarmSummaryEmpty')" :image-size="70" data-test="workspace-alarm-summary-empty" />
      <template #footer>
        <el-button @click="alarmSummaryVisible = false">{{ $t('workspace.closeDialog') }}</el-button>
      </template>
    </el-dialog>

    <div
      v-if="menu && menuTab"
      class="ws-menu"
      :style="{ left: `${menu.x}px`, top: `${menu.y}px` }"
      role="menu"
      :aria-label="$t('workspace.tabMenu')"
      data-test="workspace-context-menu"
      @click.stop
    >
      <button type="button" role="menuitem" data-test="workspace-menu-reload" @click="onMenuCommand('reload')">{{ $t('workspace.reloadTab') }}</button>
      <button type="button" role="menuitem" data-test="workspace-menu-duplicate" @click="onMenuCommand('duplicate')">{{ $t('workspace.duplicateTab') }}</button>
      <button type="button" role="menuitem" data-test="workspace-menu-pin" @click="onMenuCommand('pin')">{{ menuTab.pinned ? $t('workspace.unpinTab') : $t('workspace.pinTab') }}</button>
      <template v-if="tabAlarmSummary(menuTab).alarms.length">
        <div class="ws-menu-sep"></div>
        <p class="ws-menu-label">{{ $t('workspaceAlarms.openList') }}</p>
        <ul class="ws-alarm-list" data-test="workspace-tab-alarms">
          <li v-for="alarm in tabAlarmSummary(menuTab).alarms" :key="alarm.id">
            <button type="button" role="menuitem" class="ws-alarm-item" :data-test="`workspace-tab-alarm-item-${alarm.id}`" @click="focusMenuAlarm(alarm)">{{ alarm.message }}</button>
          </li>
        </ul>
      </template>
      <div class="ws-menu-sep"></div>
      <button type="button" role="menuitem" data-test="workspace-menu-close" :disabled="menuTab.pinned" @click="onMenuCommand('close')">{{ $t('workspace.closeTab') }}</button>
      <button type="button" role="menuitem" data-test="workspace-menu-close-right" @click="onMenuCommand('closeRight')">{{ $t('workspace.closeRight') }}</button>
      <button type="button" role="menuitem" data-test="workspace-menu-close-others" @click="onMenuCommand('closeOthers')">{{ $t('workspace.closeOthers') }}</button>
      <button type="button" role="menuitem" data-test="workspace-menu-close-all" @click="onMenuCommand('closeAll')">{{ $t('workspace.closeAll') }}</button>
    </div>
  </div>

</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter, type LocationQuery } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { ArrowLeft, ArrowRight, Bell, Close, FolderOpened, List, MoreFilled, Plus, Refresh, Search, StarFilled } from '@element-plus/icons-vue'
import ScreenRuntime from '../components/ScreenRuntime.vue'
import { screenApi } from '../api/screens'
import { tagApi } from '../api'
import { lockoutKindLabel, lockoutsFor, useActiveLockouts } from '../composables/useControlLockouts'

import { useWorkspaceAlarms, type WorkspaceAlarmIncomplete, type WorkspaceTabRef } from '../composables/useWorkspaceAlarms'
import type { ScreenSummary } from '../screens/model'
import {
  MAX_TABS, appendHistory, closeRightTabs, createTab, cycleTab, gridCapacity, jumpHistory, keepTabs, moveTab,
  nextTabAfterRemoval, normalizeHistory, removeTab, reorderPinned, stepHistory,
  type TabHistoryEntry, type WorkspaceLayout, type WorkspaceTab
} from '../screens/workspaceTabs'
import {
  MAX_PRESET_NAME, defaultPreset, findPresetByName, parsePresetStore, removePreset, serializePresetStore,
  setDefaultPreset, upsertPreset, validatePresetName,
  type WorkspacePreset, type WorkspacePresetStore
} from '../screens/workspacePresets'
import { backgroundTrustView, type BackgroundTrustView, type WorkspaceTrustSnapshot } from '../screens/workspaceTrust'
import { useAuthStore } from '../stores/auth'
import { tr } from '../i18n'
import { levelLabel } from '../utils'
import type { AlarmEvent } from '../types'

interface StoredTab {
  screenId: number
  name: string
  pinned?: boolean
  history?: TabHistoryEntry[]
  index?: number
}
interface StoredState { tabs: StoredTab[]; activeIndex: number; cache: boolean; layout?: WorkspaceLayout }

const MAX_CLOSED = 10
const route = useRoute(), router = useRouter(), auth = useAuthStore()
const screens = ref<ScreenSummary[]>([])
const tabs = ref<WorkspaceTab[]>([])
const activeKey = ref<number | null>(null)
const cachePages = ref(true)
// 单页 = 现有标签切换；grid2/grid3 = 同时显示 4/9 格。标签上限与 3×3 容量对齐，3×3 可填满。
const layoutMode = ref<WorkspaceLayout>('single')
const gridSize = computed(() => gridCapacity(layoutMode.value))
const gridTabs = computed(() => layoutMode.value === 'single' ? [] : tabs.value.slice(0, gridSize.value))
const gridOverflowCount = computed(() => layoutMode.value === 'grid2' ? Math.max(0, tabs.value.length - gridSize.value) : 0)
const catalogVisible = ref(false)
const search = ref('')
const loading = ref(false)
const loadError = ref('')
const notice = ref('')
const dragIndex = ref<number | null>(null)
const dragOverIndex = ref<number | null>(null)
const tabStrip = ref<HTMLElement | null>(null)
const menu = ref<{ x: number; y: number; tabKey: number } | null>(null)
const closedStack = ref<StoredTab[]>([])
const alarmSummaryVisible = ref(false)
const presetsVisible = ref(false)
const presetName = ref('')
const presetError = ref('')
const presetStore = ref<WorkspacePresetStore>({ presets: [], defaultId: null })
let nextKey = 1
// 报警摘要（标签红点）与绑定测点预取拆到 composable：视图只负责展示与交互。
const { tabAlarmSummary, tabAlarmBadgeText, tabBoundTagIds, tabTagsReady, alarmFetchIssue, pollTabAlarms, retryTabTags, setTabTags } = useWorkspaceAlarms(tabs)
const { lockouts: activeLockouts } = useActiveLockouts()
const workspaceTags = ref<{ id: number; deviceId: number | null }[]>([])
const workspaceTagMap = computed(() => new Map(workspaceTags.value.map(tag => [tag.id, tag])))
function tabLockouts(tab: WorkspaceTabRef): import('../api/control').ControlLockout[] {
  const found = new Map<number, import('../api/control').ControlLockout>()
  for (const tagId of tabBoundTagIds(tab)) {
    const tag = workspaceTagMap.value.get(tagId)
    for (const lockout of lockoutsFor({ id: tagId, deviceId: tag?.deviceId ?? null }, activeLockouts.value)) found.set(lockout.id, lockout)
  }
  return [...found.values()]
}
function tabLockOutNoOperate(tab: WorkspaceTabRef): boolean { return tabLockouts(tab).some(item => item.kind === 'NoOperate') }
function tabLockoutSummary(tab: WorkspaceTabRef): string {
  const list = tabLockouts(tab)
  return list.some(item => item.kind === 'NoOperate') ? tr('controlView.doNotOperate') : lockoutKindLabel(list[0]?.kind ?? 'Maintenance')
}
function tabLockoutTitle(tab: WorkspaceTabRef): string {
  return tabLockouts(tab).map(item => `${lockoutKindLabel(item.kind)}（${item.placedBy}：${item.reason}）`).join('；')
}
// 后台标签保留“暂停/隐藏前最后一帧”的数据可信状态；只记录实时可见时的上抛，暂停后不再更新。
const tabTrust = reactive(new Map<number, WorkspaceTrustSnapshot & { screenId: number }>())

const highlightTagMap = ref<Record<number, number[]>>({})
function highlightTagsFor(key: number): number[] { return highlightTagMap.value[key] ?? [] }
function alarmReasonText(reason: WorkspaceAlarmIncomplete | null): string {
  if (reason === 'capped') return tr('workspaceAlarms.incompleteCapped')
  if (reason === 'fetch-failed') return tr('workspaceAlarms.incompleteFetch')
  if (reason === 'prefetch-failed') return tr('workspaceAlarms.incompletePrefetch')
  return ''
}
function tabAlarmTitle(tab: Parameters<typeof tabAlarmSummary>[0]): string {
  const summary = tabAlarmSummary(tab)
  if (summary.reason) return alarmReasonText(summary.reason)
  return tr('workspace.tabAlarms', [summary.count])
}
function screenAlarmTagIds(tab: typeof tabs.value[number]): number[] {
  const bound = tabBoundTagIds(tab)
  if (bound.length) return bound
  return [...new Set(tabAlarmSummary(tab).alarms.map(item => item.tagId).filter((id): id is number => !!id))]
}
async function openScreenAlarms(tab: typeof tabs.value[number]): Promise<void> {
  let tagIds = screenAlarmTagIds(tab)
  // 预取失败时先重试一次测点绑定，避免直接把值班员带到“全部未确认报警”。
  if (!tagIds.length && !tabTagsReady(tab)) {
    await retryTabTags(tab)
    tagIds = screenAlarmTagIds(tab)
  }
  if (!tagIds.length && !tabTagsReady(tab)) {
    // 仍拿不到绑定测点：必须先明确告知将回退到全部未确认报警，不能悄悄跳过筛选。
    try {
      await ElMessageBox.confirm(tr('workspaceAlarms.fallbackConfirm'), tr('workspaceAlarms.fallbackTitle'), {
        type: 'warning',
        confirmButtonText: tr('workspaceAlarms.fallbackAll'),
        cancelButtonText: tr('common.cancel')
      })
    } catch {
      return
    }
    void router.push({ path: '/alarms', query: { state: 'unack', workspaceFallback: '1' } })
    return
  }
  void router.push({ path: '/alarms', query: tagIds.length ? { state: 'unack', tagIds: tagIds.join(',') } : { state: 'unack' } })
}
function revealTab(tab: typeof tabs.value[number]): void {
  // 网格里未显示的标签（如 2×2 下的第 5 个）定位时切回单页，保证目标画面真的可见。
  if (layoutMode.value !== 'single' && !gridTabs.value.some(item => item.key === tab.key)) layoutMode.value = 'single'
  activate(tab.key)
  persist()
}
function focusTabAlarm(tab: typeof tabs.value[number], alarm: AlarmEvent): void {
  if (alarm.tagId) highlightTagMap.value = { ...highlightTagMap.value, [tab.key]: [alarm.tagId] }
  revealTab(tab)
}
function focusMenuAlarm(alarm: AlarmEvent): void {
  if (!menuTab.value) return
  focusTabAlarm(menuTab.value, alarm)
  menu.value = null
}
function locateSummaryAlarm(tab: typeof tabs.value[number], alarm: AlarmEvent): void {
  focusTabAlarm(tab, alarm)
  alarmSummaryVisible.value = false
}
function locateSummaryTab(tab: typeof tabs.value[number]): void {
  revealTab(tab)
  alarmSummaryVisible.value = false
}

// 后台标签可信标识：单页非活动标签、2×2 下未显示的标签都算后台；只记录实时可见时的最后一帧。
function isTabLive(tab: WorkspaceTab): boolean {
  if (layoutMode.value === 'single') return tab.key === activeKey.value
  return gridTabs.value.some(item => item.key === tab.key)
}
function trustSnapshotFor(tab: WorkspaceTab): WorkspaceTrustSnapshot | undefined {
  const entry = tabTrust.get(tab.key)
  return entry && entry.screenId === tab.screenId ? entry : undefined
}
const tabTrustViews = computed<Record<number, BackgroundTrustView>>(() => {
  const views: Record<number, BackgroundTrustView> = {}
  for (const tab of tabs.value) {
    const view = backgroundTrustView({ live: isTabLive(tab), mounted: tab.mounted, snapshot: trustSnapshotFor(tab) })
    if (view) views[tab.key] = view
  }
  return views
})
function tabTrustTitle(tab: WorkspaceTab): string {
  const view = tabTrustViews.value[tab.key]
  if (!view) return ''
  return view.stateKey ? tr(view.messageKey, [tr(view.stateKey)]) : tr(view.messageKey)
}
function onDataTrust(key: number, snapshot: WorkspaceTrustSnapshot): void {
  const tab = tabs.value.find(item => item.key === key)
  // 暂停期间运行时仍会因本地计时器把状态算成过期；后台只保留暂停前的最后一帧，切回后由运行时刷新。
  if (!tab || !isTabLive(tab)) return
  tabTrust.set(key, { ...snapshot, screenId: tab.screenId })
}

const storageKey = computed(() => `scada-screen-workspace:${auth.user?.id ?? auth.user?.userName ?? 'anonymous'}`)
const presetStorageKey = computed(() => `${storageKey.value}:presets`)
const presets = computed(() => presetStore.value.presets)
const defaultPresetId = computed(() => presetStore.value.defaultId)
const activeTab = computed(() => tabs.value.find(tab => tab.key === activeKey.value) ?? null)
const menuTab = computed(() => tabs.value.find(tab => tab.key === menu.value?.tabKey) ?? null)
const activeIndex = computed(() => tabs.value.findIndex(tab => tab.key === activeKey.value))
const alarmSummaryGroups = computed(() => tabs.value
  .map(tab => ({ tab, summary: tabAlarmSummary(tab) }))
  .filter(group => group.summary.alarms.length > 0 || group.summary.reason === 'prefetch-failed'))
const alarmSummaryTotal = computed(() => alarmSummaryGroups.value.reduce((sum, group) => sum + group.summary.alarms.length, 0))
const alarmSummaryIssue = computed(() => alarmReasonText(alarmFetchIssue.value))
const canGoBack = computed(() => !!activeTab.value && activeTab.value.index > 0)
const canGoForward = computed(() => !!activeTab.value && activeTab.value.index < activeTab.value.history.length - 1)
const filteredScreens = computed(() => {
  const keyword = search.value.trim().toLowerCase()
  return screens.value
    .filter(screen => screen.publishedRevision != null)
    .filter(screen => !keyword || screen.name.toLowerCase().includes(keyword) || String(screen.id).includes(keyword))
    .sort((a, b) => a.name.localeCompare(b.name, 'zh-CN'))
})

function parseIds(value: unknown): number[] {
  if (typeof value !== 'string') return []
  return value.split(',').map(item => Number(item)).filter(id => Number.isSafeInteger(id) && id > 0)
}

function screenName(id: number, fallback?: string): string {
  return screens.value.find(screen => screen.id === id)?.name ?? fallback ?? `#${id}`
}

function makeTab(screenId: number, name: string, history?: TabHistoryEntry[], index?: number, pinned = false): WorkspaceTab {
  return createTab(nextKey++, screenId, name, history, index, pinned)
}

function openAlarmSummary(): void {
  alarmSummaryVisible.value = true
  void pollTabAlarms()
}

function loadPresetStore(): void {
  try {
    presetStore.value = parsePresetStore(localStorage.getItem(presetStorageKey.value))
  } catch {
    presetStore.value = { presets: [], defaultId: null }
  }
}

function persistPresetStore(): void {
  try {
    localStorage.setItem(presetStorageKey.value, serializePresetStore(presetStore.value))
  } catch {
    // 隐私模式或存储已满时预设只在当前页面内有效。
  }
}

function layoutLabel(layout: WorkspaceLayout): string {
  return layout === 'grid2' ? '2×2' : layout === 'grid3' ? '3×3' : tr('workspace.layoutSingle')
}

function presetScreenNames(preset: WorkspacePreset): string {
  return preset.screens.map(screen => screenName(screen.screenId, screen.name)).join(', ')
}

function openPresetManager(clearName = false): void {
  presetError.value = ''
  if (clearName) presetName.value = ''
  presetsVisible.value = true
}

function onPresetCommand(command: string | number | object): void {
  if (typeof command !== 'string') return
  if (command === 'save') openPresetManager(true)
  else if (command === 'manage') openPresetManager()
  else if (command.startsWith('apply:')) applyPreset(command.slice('apply:'.length))
}

function savePresetFromDialog(): void {
  const problem = validatePresetName(presetName.value)
  if (problem) {
    presetError.value = tr(problem === 'empty' ? 'workspace.presetsNameRequired' : 'workspace.presetsNameTooLong')
    return
  }
  if (!tabs.value.length) return
  const name = presetName.value.trim()
  const existing = findPresetByName(presetStore.value, name)
  const now = Date.now()
  const preset: WorkspacePreset = {
    id: existing?.id ?? `preset-${now}-${Math.random().toString(36).slice(2, 8)}`,
    name,
    screens: tabs.value.map(tab => ({ screenId: tab.screenId, name: tab.name, pinned: tab.pinned })),
    activeIndex: Math.max(0, activeIndex.value),
    layout: layoutMode.value,
    createdAt: existing?.createdAt ?? now,
    updatedAt: now
  }
  presetStore.value = upsertPreset(presetStore.value, preset)
  persistPresetStore()
  presetError.value = ''
  presetName.value = ''
  ElMessage.success(tr(existing ? 'workspace.presetsUpdated' : 'workspace.presetsSaved', [name]))
}

/**
 * 调出命名标签组：保留已固定标签（固定标签不能被批量关闭），其余标签替换为预设里的画面。
 * 不可用或超出上限的画面会跳过并提示；返回是否真的调出了至少一个预设画面。
 */
function applyPreset(id: string, options: { silent?: boolean; keepLayout?: boolean } = {}): boolean {
  const preset = presets.value.find(item => item.id === id)
  if (!preset) return false
  const catalogKnown = screens.value.length > 0
  const publishedIds = new Set(screens.value.filter(screen => screen.publishedRevision != null).map(screen => screen.id))
  const pinnedTabs = tabs.value.filter(tab => tab.pinned)
  const nextTabs: WorkspaceTab[] = [...pinnedTabs]
  let skipped = 0
  let matched = 0
  let presetIndex = 0
  let preferredKey: number | null = null
  let firstAdded: WorkspaceTab | null = null
  for (const item of preset.screens) {
    if (catalogKnown && !publishedIds.has(item.screenId)) { skipped++; continue }
    const pinnedMatch = nextTabs.find(tab => tab.screenId === item.screenId)
    if (pinnedMatch) {
      matched++
      if (presetIndex === preset.activeIndex) preferredKey = pinnedMatch.key
      presetIndex++
      continue
    }
    if (nextTabs.length >= MAX_TABS) { skipped++; continue }
    const tab = makeTab(item.screenId, screenName(item.screenId, item.name))
    nextTabs.push(tab)
    matched++
    if (!firstAdded) firstAdded = tab
    if (presetIndex === preset.activeIndex) preferredKey = tab.key
    presetIndex++
  }
  if (!matched) {
    if (!options.silent) ElMessage.warning(tr('workspace.presetsNoScreens'))
    return false
  }
  const removed = tabs.value.filter(tab => !tab.pinned)
  if (removed.length) rememberClosedTabs(removed)
  tabs.value = nextTabs
  const target = nextTabs.find(tab => tab.key === preferredKey) ?? firstAdded ?? nextTabs[0] ?? null
  if (target) {
    target.mounted = true
    target.lastActiveAt = Date.now()
    activeKey.value = target.key
  }
  if (!cachePages.value) {
    for (const tab of nextTabs) if (tab.key !== target?.key) tab.mounted = false
  }
  if (!options.keepLayout && preset.layout !== layoutMode.value) layoutMode.value = preset.layout
  // 预设的激活项若落在 2×2 网格之外，网格里必须有可见的激活格，不能停在隐藏标签上。
  if (layoutMode.value !== 'single' && !gridTabs.value.some(tab => tab.key === activeKey.value)) {
    const firstGrid = gridTabs.value[0]
    if (firstGrid) {
      firstGrid.mounted = true
      firstGrid.lastActiveAt = Date.now()
      activeKey.value = firstGrid.key
    }
  }
  persist()
  if (!options.silent) {
    ElMessage.success(tr('workspace.presetsApplied', [preset.name]))
    if (skipped > 0) ElMessage.warning(tr('workspace.presetsSkipped', [skipped]))
  }
  return true
}

function applyPresetFromDialog(id: string): void {
  if (applyPreset(id)) presetsVisible.value = false
}

function toggleDefaultPreset(id: string): void {
  const preset = presets.value.find(item => item.id === id)
  if (!preset) return
  const nextId = defaultPresetId.value === id ? null : id
  presetStore.value = setDefaultPreset(presetStore.value, nextId)
  persistPresetStore()
  ElMessage.success(nextId ? tr('workspace.presetsDefaultSet', [preset.name]) : tr('workspace.presetsDefaultCleared'))
}

async function deletePreset(preset: WorkspacePreset): Promise<void> {
  try {
    await ElMessageBox.confirm(tr('workspace.presetsDeleteConfirm', [preset.name]), tr('workspace.presetsDeleteTitle'), {
      type: 'warning',
      confirmButtonText: tr('workspace.presetsDelete'),
      cancelButtonText: tr('common.cancel')
    })
  } catch {
    return
  }
  presetStore.value = removePreset(presetStore.value, preset.id)
  persistPresetStore()
  ElMessage.success(tr('workspace.presetsRemoved', [preset.name]))
}

function readStored(): StoredState | null {
  try {
    // sessionStorage 按浏览器窗口/标签隔离：同一窗口刷新能恢复，新窗口各自一组，不会互相覆盖。
    // 首次升级时从旧的 localStorage 迁移一次，避免已打开的窗口丢掉标签组。
    let raw = sessionStorage.getItem(storageKey.value)
    if (raw == null) {
      const legacy = localStorage.getItem(storageKey.value)
      if (legacy != null) {
        sessionStorage.setItem(storageKey.value, legacy)
        localStorage.removeItem(storageKey.value)
        raw = legacy
      }
    }
    if (!raw) return null
    const parsed = JSON.parse(raw) as { tabs?: unknown; activeIndex?: unknown; cache?: unknown; layout?: unknown }
    if (!Array.isArray(parsed.tabs)) return null
    const storedTabs: StoredTab[] = []
    for (const item of parsed.tabs) {
      if (!item || typeof item !== 'object') continue
      const screenId = Number((item as { screenId?: unknown }).screenId)
      const name = (item as { name?: unknown }).name
      if (!Number.isSafeInteger(screenId) || screenId <= 0 || typeof name !== 'string') continue
      const normalized = normalizeHistory((item as { history?: unknown }).history, screenId, name)
      const rawIndex = Number((item as { index?: unknown }).index)
      storedTabs.push({
        screenId,
        name,
        pinned: Boolean((item as { pinned?: unknown }).pinned),
        history: normalized.history,
        index: Number.isSafeInteger(rawIndex) && rawIndex >= 0 ? rawIndex : normalized.index
      })
      if (storedTabs.length >= MAX_TABS) break
    }
    const active = Number(parsed.activeIndex)
    const layout: WorkspaceLayout | undefined = parsed.layout === 'grid2' || parsed.layout === 'grid3' ? parsed.layout : undefined
    return { tabs: storedTabs, activeIndex: Number.isSafeInteger(active) && active >= 0 ? active : 0, cache: parsed.cache !== false, layout }
  } catch {
    return null
  }
}

function persist(): void {
  try {
    sessionStorage.setItem(storageKey.value, JSON.stringify({
      tabs: tabs.value.map(tab => ({ screenId: tab.screenId, name: tab.name, pinned: tab.pinned, history: tab.history, index: tab.index })),
      activeIndex: activeIndex.value,
      cache: cachePages.value,
      layout: layoutMode.value
    }))
  } catch {
    // 隐私模式或存储已满时不影响当前会话。
  }
  syncRoute()
}

function syncRoute(): void {
  if (route.path !== '/workspace') return
  const nextScreens = tabs.value.map(tab => tab.screenId).join(',')
  const nextActive = activeIndex.value >= 0 ? String(activeIndex.value) : ''
  const nextLayout = layoutMode.value === 'single' ? '' : layoutMode.value
  const currentScreens = typeof route.query.screens === 'string' ? route.query.screens : ''
  const currentActive = typeof route.query.active === 'string' ? route.query.active : ''
  const currentLayout = typeof route.query.layout === 'string' ? route.query.layout : ''
  if (currentScreens === nextScreens && currentActive === nextActive && currentLayout === nextLayout && !('screen' in route.query)) return
  const query: LocationQuery = { ...route.query }
  delete query.screen
  if (nextLayout) query.layout = nextLayout
  else delete query.layout
  if (nextScreens) {
    query.screens = nextScreens
    query.active = nextActive
  } else {
    delete query.screens
    delete query.active
  }
  void router.replace({ path: '/workspace', query })
}

async function loadScreens(): Promise<void> {
  loading.value = true
  loadError.value = ''
  try {
    screens.value = await screenApi.list(false)
    for (const tab of tabs.value) {
      const current = tab.history[tab.index]
      tab.name = screenName(tab.screenId, tab.name)
      if (current) current.name = screenName(current.screenId, current.name)
      for (const entry of tab.history) entry.name = screenName(entry.screenId, entry.name)
    }
    pruneTabs()
  } catch (error) {
    loadError.value = error instanceof Error && error.message ? error.message : tr('workspace.loadFailed')
  } finally {
    loading.value = false
  }
}

function pruneTabs(): void {
  const visible = new Set(screens.value.filter(screen => screen.publishedRevision != null).map(screen => screen.id))
  const next: WorkspaceTab[] = []
  let changed = false
  for (const tab of tabs.value) {
    const history = tab.history.filter(entry => visible.has(entry.screenId))
    if (history.length !== tab.history.length) changed = true
    if (!history.length) {
      changed = true
      continue
    }
    let index = Math.min(tab.index, history.length - 1)
    if (!visible.has(tab.screenId) || history[index]?.screenId !== tab.screenId) {
      const found = history.findIndex(entry => entry.screenId === tab.screenId)
      index = found >= 0 ? found : Math.max(0, index)
      changed = true
    }
    tab.history = history
    tab.index = index
    tab.screenId = history[index].screenId
    tab.name = history[index].name
    next.push(tab)
  }
  if (!changed) return
  tabs.value = next
  if (!tabs.value.some(tab => tab.key === activeKey.value)) {
    const fallback = tabs.value[0] ?? null
    activeKey.value = fallback?.key ?? null
    if (fallback) fallback.mounted = true
  }
  notice.value = tr('workspace.removed')
  persist()
}

function activate(key: number): void {
  const tab = tabs.value.find(item => item.key === key)
  if (!tab || activeKey.value === key) return
  const previous = activeTab.value
  if (previous && !cachePages.value) {
    previous.mounted = false
    tabTrust.delete(previous.key)
  }
  tab.mounted = true
  tab.lastActiveAt = Date.now()
  activeKey.value = key
  persist()
}

/** "全部标签"下拉把命令值原样回传；只接受数字 key，字符串/对象一律忽略。 */
function activateFromList(key: number | string | object): void {
  if (typeof key === 'number') activate(key)
}

/** 平铺模式：网格里的画面全部保持实时（不像标签切换那样暂停非活动标签）。 */
function setLayout(mode: WorkspaceLayout): void {
  if (layoutMode.value === mode) return
  layoutMode.value = mode
  // 没有画面时直接打开选择器，避免用户切到一张空白网格。
  if (mode !== 'single' && !tabs.value.length) void openCatalog()
  // 激活标签若不在当前网格可见范围内（如 2×2 只有前 4 格），把激活格切到首个可见格。
  if (mode !== 'single' && tabs.value.length && !gridTabs.value.some(tab => tab.key === activeKey.value)) {
    const first = gridTabs.value[0]
    if (first) activate(first.key)
  }
  persist()
}

/** el-radio-group 的 change 回传 string|number|boolean，先收窄再交给 setLayout。 */
function onLayoutChange(value: string | number | boolean): void {
  if (value === 'single' || value === 'grid2' || value === 'grid3') setLayout(value)
}

/** 达上限时替换"最久未激活"的非固定、非当前标签；由调用方确认后才关闭。 */
async function makeRoomForNewTab(): Promise<boolean> {
  const candidates = tabs.value.filter(tab => !tab.pinned && tab.key !== activeKey.value)
  if (!candidates.length) {
    ElMessage.warning(tr('workspace.maxTabs', [MAX_TABS]))
    return false
  }
  const oldest = candidates.reduce((left, right) => (left.lastActiveAt <= right.lastActiveAt ? left : right))
  try {
    await ElMessageBox.confirm(tr('workspace.replaceOldest', [MAX_TABS, oldest.name]), tr('workspace.replaceTitle'), {
      type: 'warning',
      confirmButtonText: tr('workspace.replaceConfirm'),
      cancelButtonText: tr('common.cancel')
    })
  } catch {
    return false
  }
  closeTab(oldest.key)
  return true
}

async function openScreen(id: number): Promise<void> {
  const summary = screens.value.find(screen => screen.id === id)
  if (!summary || summary.publishedRevision == null) {
    ElMessage.warning(tr('workspace.openFailed'))
    return
  }
  const existing = tabs.value.find(tab => tab.screenId === id)
  if (existing) {
    activate(existing.key)
    catalogVisible.value = false
    search.value = ''
    return
  }
  if (tabs.value.length >= MAX_TABS && !await makeRoomForNewTab()) return
  const tab = makeTab(id, summary.name)
  tabs.value.push(tab)
  activate(tab.key)
  catalogVisible.value = false
  search.value = ''
}

async function openCatalog(): Promise<void> {
  catalogVisible.value = true
  search.value = ''
  catalogSelection.value = []
  await loadScreens()
}

async function onNavigate(id: number): Promise<void> {
  const tab = activeTab.value
  if (!tab) {
    if (!screens.value.some(screen => screen.id === id)) await loadScreens()
    openScreen(id)
    return
  }
  if (!screens.value.some(screen => screen.id === id)) await loadScreens()
  if (!tabs.value.includes(tab) || activeKey.value !== tab.key) return
  const summary = screens.value.find(screen => screen.id === id)
  if (!summary || summary.publishedRevision == null) {
    ElMessage.warning(tr('workspace.openFailed'))
    return
  }
  if (tab.screenId === id) return
  appendHistory(tab, id, summary.name)
  persist()
}

function goBack(): void {
  const tab = activeTab.value
  if (!tab || !stepHistory(tab, -1)) return
  persist()
}

function goForward(): void {
  const tab = activeTab.value
  if (!tab || !stepHistory(tab, 1)) return
  persist()
}

function jumpTrail(index: number): void {
  const tab = activeTab.value
  if (!tab || !jumpHistory(tab, index)) return
  persist()
}

function rememberClosed(tab: WorkspaceTab): void {
  closedStack.value.unshift({
    screenId: tab.screenId,
    name: tab.name,
    history: tab.history.map(entry => ({ ...entry })),
    index: tab.index
  })
  if (closedStack.value.length > MAX_CLOSED) closedStack.value.length = MAX_CLOSED
}

function rememberClosedTabs(list: WorkspaceTab[]): void {
  for (const tab of list) rememberClosed(tab)
}

function reopenClosed(): void {
  while (closedStack.value.length) {
    const item = closedStack.value.shift()!
    if (screens.value.length && !screens.value.some(screen => screen.id === item.screenId && screen.publishedRevision != null)) continue
    if (tabs.value.length >= MAX_TABS) {
      closedStack.value.unshift(item)
      ElMessage.warning(tr('workspace.maxTabs', [MAX_TABS]))
      return
    }
    const normalized = normalizeHistory(item.history, item.screenId, screenName(item.screenId, item.name))
    const tab = makeTab(item.screenId, screenName(item.screenId, item.name), normalized.history, item.index ?? normalized.index)
    tabs.value.push(tab)
    activate(tab.key)
    return
  }
  ElMessage.info(tr('workspace.noClosedTabs'))
}

function closeTab(key: number): void {
  const index = tabs.value.findIndex(tab => tab.key === key)
  if (index < 0) return
  if (tabs.value[index].pinned) {
    ElMessage.warning(tr('workspace.pinBlocked'))
    return
  }
  rememberClosed(tabs.value[index])
  const wasActive = key === activeKey.value
  const result = removeTab(tabs.value, key)
  tabs.value = result.tabs
  if (wasActive) {
    const next = nextTabAfterRemoval(result.tabs, result.index)
    activeKey.value = null
    if (next) activate(next.key)
    else persist()
  } else {
    persist()
  }
}

function closeOthers(keepKey = activeKey.value): void {
  const keep = tabs.value.find(tab => tab.key === keepKey) ?? activeTab.value
  if (!keep) return
  const result = keepTabs(tabs.value, tab => tab.pinned || tab.key === keep.key)
  rememberClosedTabs(result.removed)
  tabs.value = result.kept
  keep.mounted = true
  activeKey.value = keep.key
  persist()
}

function closeAll(): void {
  const result = keepTabs(tabs.value, tab => tab.pinned)
  rememberClosedTabs(result.removed)
  tabs.value = result.kept
  if (!result.kept.some(tab => tab.key === activeKey.value)) {
    const next = result.kept[0] ?? null
    activeKey.value = next?.key ?? null
    if (next) next.mounted = true
  }
  persist()
}

function closeRight(key: number): void {
  const result = closeRightTabs(tabs.value, key)
  if (result.index < 0 || !result.removed.length) return
  rememberClosedTabs([...result.removed].reverse())
  tabs.value = result.kept
  if (!tabs.value.some(tab => tab.key === activeKey.value)) activate(key)
  else persist()
}

function reorderTabs(): void {
  tabs.value = reorderPinned(tabs.value)
}

function togglePin(key: number): void {
  const tab = tabs.value.find(item => item.key === key)
  if (!tab) return
  tab.pinned = !tab.pinned
  reorderTabs()
  persist()
}

function duplicateTab(key: number): void {
  const source = tabs.value.find(tab => tab.key === key)
  if (!source) return
  if (tabs.value.length >= MAX_TABS) {
    ElMessage.warning(tr('workspace.maxTabs', [MAX_TABS]))
    return
  }
  const duplicate = makeTab(source.screenId, source.name)
  tabs.value.push(duplicate)
  activate(duplicate.key)
}

function reloadTab(key: number): void {
  const tab = tabs.value.find(item => item.key === key)
  if (!tab) return
  tab.reloadNonce += 1
}

function openMenu(event: MouseEvent, key: number): void {
  activate(key)
  menu.value = {
    x: Math.max(8, Math.min(event.clientX, window.innerWidth - 208)),
    y: Math.max(8, Math.min(event.clientY, window.innerHeight - 320)),
    tabKey: key
  }
}

function closeMenu(): void {
  menu.value = null
}

function onMenuCommand(command: string): void {
  const tab = menuTab.value
  closeMenu()
  if (!tab) return
  if (command === 'reload') reloadTab(tab.key)
  else if (command === 'duplicate') duplicateTab(tab.key)
  else if (command === 'pin') togglePin(tab.key)
  else if (command === 'close') closeTab(tab.key)
  else if (command === 'closeRight') closeRight(tab.key)
  else if (command === 'closeOthers') closeOthers(tab.key)
  else if (command === 'closeAll') closeAll()
}

function onTabsWheel(event: WheelEvent): void {
  const strip = tabStrip.value
  if (!strip || Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return
  strip.scrollLeft += event.deltaY
  event.preventDefault()
}

function onTabCommand(command: string | number | object): void {
  if (command === 'reopen') reopenClosed()
  else if (command === 'copyLink') void copyGroupLink()
  else if (command === 'closeOthers') closeOthers()
  else if (command === 'closeAll') closeAll()
}

/** 只把画面列表与当前激活页写进链接：固定状态与每标签历史属于本机会话，不随链接分享。 */
async function copyGroupLink(): Promise<void> {
  if (!tabs.value.length) return
  const screens = tabs.value.map(tab => tab.screenId).join(',')
  const active = Math.max(0, tabs.value.findIndex(tab => tab.key === activeKey.value))
  const layout = layoutMode.value === 'single' ? '' : `&layout=${layoutMode.value}`
  const link = `${location.origin}/workspace?screens=${screens}&active=${active}${layout}`
  try {
    await navigator.clipboard.writeText(link)
    ElMessage.success(tr('workspace.copyLinkDone'))
  } catch {
    // 非安全上下文（http + 内网 IP）没有 clipboard 权限：把链接直接显示出来，允许手动复制。
    ElMessage.warning(tr('workspace.copyLinkFailed', [link]))
  }
}

function nextTab(): void {
  const tab = cycleTab(tabs.value, activeKey.value, 1)
  if (tab) activate(tab.key)
}

function previousTab(): void {
  const tab = cycleTab(tabs.value, activeKey.value, -1)
  if (tab) activate(tab.key)
}

function onAuxClick(event: MouseEvent, key: number): void {
  if (event.button !== 1) return
  event.preventDefault()
  closeTab(key)
}

function startDrag(index: number, event: DragEvent): void {
  dragIndex.value = index
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'move'
    event.dataTransfer.setData('text/plain', String(index))
  }
}

function dropTab(index: number): void {
  const from = dragIndex.value
  dragIndex.value = null
  dragOverIndex.value = null
  if (from == null) return
  const next = moveTab(tabs.value, from, index)
  if (!next) return
  tabs.value = next
  persist()
}

function endDrag(): void {
  dragIndex.value = null
  dragOverIndex.value = null
}

function onScreenLoaded(key: number, screen: { id: number; name: string; tagIds: number[] } | null): void {
  if (!screen) return
  const tab = tabs.value.find(item => item.key === key)
  if (!tab || tab.screenId !== screen.id) return
  // 绑定测点随画面一起更新：标签报警徽标依赖这份映射，缺失时标签不会亮红点。
  setTabTags(key, screen.tagIds)
  let changed = tab.name !== screen.name
  tab.name = screen.name
  for (const entry of tab.history) {
    if (entry.screenId === screen.id && entry.name !== screen.name) {
      entry.name = screen.name
      changed = true
    }
  }
  if (changed) persist()
}

function onCacheChange(): void {
  if (!cachePages.value) {
    for (const tab of tabs.value) {
      if (tab.key === activeKey.value) continue
      tab.mounted = false
      tabTrust.delete(tab.key)
    }
  }
  persist()
}

function isOpen(id: number): boolean {
  return tabs.value.some(tab => tab.screenId === id)
}

/** 目录多选：勾选后一次性加入；单个点行仍是即时打开（保持原有快捷路径）。 */
const catalogSelection = ref<number[]>([])
function toggleCatalogSelection(id: number): void {
  catalogSelection.value = catalogSelection.value.includes(id)
    ? catalogSelection.value.filter(item => item !== id)
    : [...catalogSelection.value, id]
}

function addSelectedScreens(): void {
  const ids = catalogSelection.value
  if (!ids.length) return
  const room = Math.max(0, MAX_TABS - tabs.value.length)
  const accepted: number[] = []
  let skipped = 0
  for (const id of ids) {
    if (tabs.value.some(tab => tab.screenId === id) || accepted.length >= room) { skipped++; continue }
    const summary = screens.value.find(screen => screen.id === id)
    if (!summary || summary.publishedRevision == null) { skipped++; continue }
    tabs.value.push(makeTab(id, summary.name))
    accepted.push(id)
  }
  if (accepted.length) {
    const last = tabs.value[tabs.value.length - 1]
    if (last) activate(last.key)
    persist()
    catalogVisible.value = false
    search.value = ''
  }
  // 已打开与超上限的画面不静默丢弃：明确告诉用户有多少个没加进来。
  if (skipped) ElMessage.warning(tr('workspace.batchSkipped', [skipped]))
  catalogSelection.value = []
}

function onTabKeydown(event: KeyboardEvent, index: number): void {
  let nextIndex: number | null = null
  if (event.key === 'ArrowRight') nextIndex = (index + 1) % tabs.value.length
  else if (event.key === 'ArrowLeft') nextIndex = (index - 1 + tabs.value.length) % tabs.value.length
  else if (event.key === 'Home') nextIndex = 0
  else if (event.key === 'End') nextIndex = tabs.value.length - 1
  if (nextIndex == null) return
  event.preventDefault()
  const tab = tabs.value[nextIndex]
  if (!tab) return
  activate(tab.key)
  void nextTick(() => tabStrip.value?.querySelector<HTMLElement>(`[data-test="workspace-tab-${tab.key}"]`)?.focus())
}

function onKeydown(event: KeyboardEvent): void {
  if (event.key === 'Escape' && menu.value) {
    event.preventDefault()
    closeMenu()
    return
  }
  if (catalogVisible.value) return
  const target = event.target as HTMLElement | null
  if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable)) return
  if (event.ctrlKey && event.shiftKey && !event.altKey && event.key.toLowerCase() === 't') {
    event.preventDefault()
    reopenClosed()
    return
  }
  if (event.ctrlKey && !event.altKey && event.key === 'Tab') {
    if (!tabs.value.length) return
    event.preventDefault()
    if (event.shiftKey) previousTab()
    else nextTab()
    return
  }
  if (event.ctrlKey && !event.shiftKey && !event.altKey && event.key.toLowerCase() === 'w') {
    if (activeKey.value == null) return
    event.preventDefault()
    closeTab(activeKey.value)
    return
  }
  if (event.altKey && !event.ctrlKey && event.key === 'ArrowLeft') {
    event.preventDefault()
    goBack()
    return
  }
  if (event.altKey && !event.ctrlKey && event.key === 'ArrowRight') {
    event.preventDefault()
    goForward()
  }
}

onMounted(async () => {
  void tagApi.list().then(list => { workspaceTags.value = list.map(tag => ({ id: tag.id, deviceId: tag.deviceId ?? null })) }).catch(() => undefined)
  loadPresetStore()
  const stored = readStored()
  if (stored) {
    cachePages.value = stored.cache
    if (stored.layout) layoutMode.value = stored.layout
  }
  // URL 优先于本窗口快照：分享链接里带了布局就按链接打开。
  if (route.query.layout === 'grid2' || route.query.layout === 'grid3') layoutMode.value = route.query.layout
  await loadScreens()
  const queryIds = parseIds(route.query.screens)
  const directId = Number(route.query.screen)
  const hasDirect = Number.isSafeInteger(directId) && directId > 0
  let preferredIndex = 0
  let presetApplied = false
  if (queryIds.length) {
    const storedMatches = stored && stored.tabs.length === queryIds.length
      && stored.tabs.every((tab, index) => tab.screenId === queryIds[index])
    const source: StoredTab[] = storedMatches
      ? stored!.tabs
      : queryIds.map(id => ({ screenId: id, name: screenName(id) }))
    for (const item of source) {
      if (tabs.value.length >= MAX_TABS) break
      const normalized = normalizeHistory(item.history, item.screenId, screenName(item.screenId, item.name))
      tabs.value.push(makeTab(item.screenId, screenName(item.screenId, item.name), normalized.history, item.index ?? normalized.index, Boolean(item.pinned)))
    }
    const requested = Number(route.query.active)
    preferredIndex = Number.isSafeInteger(requested) && requested >= 0 && requested < tabs.value.length
      ? requested
      : Math.min(stored?.activeIndex ?? 0, Math.max(0, tabs.value.length - 1))
  } else if (stored && stored.tabs.length) {
    for (const item of stored.tabs) {
      if (tabs.value.length >= MAX_TABS) break
      const normalized = normalizeHistory(item.history, item.screenId, screenName(item.screenId, item.name))
      tabs.value.push(makeTab(item.screenId, screenName(item.screenId, item.name), normalized.history, item.index ?? normalized.index, Boolean(item.pinned)))
    }
    preferredIndex = Math.min(stored.activeIndex, Math.max(0, tabs.value.length - 1))
  } else if (!hasDirect) {
    // 新窗口/换班重启且没有 URL 画面时，值班台设置的默认组自动调出。
    const fallback = defaultPreset(presetStore.value)
    if (fallback) {
      presetApplied = applyPreset(fallback.id, {
        silent: true,
        keepLayout: route.query.layout === 'grid2' || route.query.layout === 'grid3'
      })
    }
  }
  if (hasDirect) {
    const summary = screens.value.find(screen => screen.id === directId)
    if (summary?.publishedRevision != null) {
      const existing = tabs.value.find(tab => tab.screenId === directId)
      if (existing) preferredIndex = tabs.value.indexOf(existing)
      else if (tabs.value.length < MAX_TABS) {
        const tab = makeTab(directId, summary.name)
        tabs.value.push(tab)
        preferredIndex = tabs.value.length - 1
      }
    }
  }
  if (!presetApplied) {
    if (tabs.value.length && !loadError.value) pruneTabs()
    const preferred = tabs.value[preferredIndex] ?? tabs.value[0] ?? null
    if (preferred) activate(preferred.key)
    else persist()
  } else if (tabs.value.length && !loadError.value) {
    pruneTabs()
  }
  window.addEventListener('keydown', onKeydown)
  document.addEventListener('click', closeMenu)
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKeydown)
  document.removeEventListener('click', closeMenu)
})

watch(activeKey, async () => {
  await nextTick()
  tabStrip.value?.querySelector<HTMLElement>('.ws-tab.active')?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
})

// 标签关闭或换画面后丢弃不匹配的可信快照，避免把上一个画面的状态标到新画面上。
watch(() => tabs.value.map(tab => `${tab.key}:${tab.screenId}`), () => {
  const screensByKey = new Map(tabs.value.map(tab => [tab.key, tab.screenId] as const))
  for (const key of [...tabTrust.keys()]) {
    if (screensByKey.get(key) !== tabTrust.get(key)?.screenId) tabTrust.delete(key)
  }
})
</script>

<style scoped>
.screen-workspace { gap: var(--scada-space-3); }
.ws-toolbar { display: flex; align-items: center; gap: var(--scada-space-3); flex-wrap: wrap; }
.ws-heading { display: flex; align-items: baseline; gap: var(--scada-space-2); min-width: 0; }
.ws-heading strong { font-size: 16px; }
.ws-actions { margin-left: auto; display: flex; align-items: center; gap: var(--scada-space-2); flex-wrap: wrap; }
.ws-shortcuts { white-space: nowrap; }
.ws-tabs { display: flex; align-items: stretch; gap: 2px; overflow-x: auto; border-bottom: 1px solid var(--scada-border); flex: none; }
.ws-tab {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  padding: 7px 6px 7px 12px;
  border: 1px solid transparent;
  border-bottom: 0;
  border-radius: 6px 6px 0 0;
  background: transparent;
  color: var(--scada-text-muted);
  cursor: pointer;
  white-space: nowrap;
  font: inherit;
  font-size: 13px;
  user-select: none;
}
.ws-tab:hover { background: var(--scada-panel-hover); color: var(--scada-text); }
.ws-tab.active { background: var(--scada-panel); color: var(--scada-text); border-color: var(--scada-border); box-shadow: inset 0 2px 0 var(--scada-primary); }
.ws-tab.dragging { opacity: 0.5; }
.ws-tab.drag-over { box-shadow: inset 2px 0 0 var(--scada-primary); }
.ws-tab-id { font-size: 11px; opacity: 0.7; font-variant-numeric: tabular-nums; }
.ws-tab-lockout { padding: 0 5px; border-radius: 4px; background: var(--el-color-warning-light-7); color: var(--el-color-warning-dark-2); font-size: 11px; line-height: 18px; white-space: nowrap; }
.ws-tab-lockout.is-no-operate { background: var(--el-color-danger-light-7); color: var(--el-color-danger-dark-2); }
/* 后台标签的未确认报警徽标：与顶栏报警计数同色，切换前就能看到哪个画面有未确认报警。 */
.ws-tab-alarm,
.ws-all-alarm {
  min-width: 18px;
  padding: 0 5px;
  border-radius: 9px;
  background: var(--el-color-danger);
  color: var(--el-color-white);
  font-size: 11px;
  line-height: 18px;
  text-align: center;
  font-variant-numeric: tabular-nums;
}
.ws-all-name { flex: 1; margin-right: var(--scada-space-2); }
.ws-all-id { color: var(--scada-text-muted); font-size: 11px; }
.ws-tab-name { max-width: 180px; overflow: hidden; text-overflow: ellipsis; }
.ws-tab-paused { display: inline-flex; align-items: center; justify-content: center; min-width: 16px; height: 16px; padding: 0 2px; border-radius: 8px; font-size: 10px; line-height: 16px; letter-spacing: -1px; }
.ws-tab-trust.is-ok, .ws-tab-trust.is-paused { color: var(--scada-text-muted); background: color-mix(in srgb, var(--scada-text-muted) 12%, transparent); }
.ws-tab-trust.is-warn { color: var(--el-color-warning); background: color-mix(in srgb, var(--el-color-warning) 16%, transparent); letter-spacing: 0; font-size: 11px; }
.ws-tab-trust.is-bad { color: var(--el-color-danger); background: color-mix(in srgb, var(--el-color-danger) 16%, transparent); letter-spacing: 0; font-size: 11px; }
.ws-tab-pin { display: inline-flex; align-items: center; color: var(--scada-primary); font-size: 12px; }
.ws-tab-close { display: inline-flex; align-items: center; justify-content: center; width: 20px; height: 20px; border-radius: 4px; }
.ws-tab-close:hover { background: color-mix(in srgb, var(--el-color-danger) 14%, transparent); color: var(--el-color-danger); }
.ws-tabs-empty { padding: 8px 4px; font-size: 12px; pointer-events: none; }
.ws-trail { display: flex; align-items: center; gap: 4px; flex-wrap: wrap; font-size: 12px; min-height: 20px; }
.ws-trail button { background: transparent; border: 0; color: var(--scada-primary); cursor: pointer; padding: 0; font: inherit; }
.ws-trail button:hover { text-decoration: underline; }
.ws-trail button.current { color: var(--scada-text); cursor: default; text-decoration: none; }
.ws-trail button + button::before { content: '/'; margin-right: 4px; color: var(--scada-text-muted); }
.ws-body { flex: 1; min-height: 0; position: relative; }
.ws-pane { height: 100%; min-height: 0; }
/* 平铺模式：每格独立挂载运行时并保持实时（不像标签切换那样暂停非活动页）。 */
.ws-grid { height: 100%; min-height: 0; display: grid; gap: var(--scada-space-2); padding: var(--scada-space-1); }
.ws-grid.is-grid2 { grid-template-columns: repeat(2, minmax(0, 1fr)); grid-template-rows: repeat(2, minmax(0, 1fr)); }
.ws-grid.is-grid3 { grid-template-columns: repeat(3, minmax(0, 1fr)); grid-template-rows: repeat(3, minmax(0, 1fr)); }
.ws-cell { min-width: 0; min-height: 0; display: flex; flex-direction: column; overflow: hidden; border: 1px solid var(--scada-border); border-radius: 6px; background: var(--scada-panel); cursor: pointer; }
.ws-cell.active { border-color: var(--scada-primary); }
.ws-cell-head { display: flex; align-items: center; gap: var(--scada-space-2); padding: 4px 8px; font-size: 12px; background: var(--scada-panel-muted); }
.ws-cell-name { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.ws-cell :deep(.runtime) { flex: 1; min-height: 0; }
.ws-cell.is-empty { display: flex; align-items: center; justify-content: center; gap: var(--scada-space-2); color: var(--scada-text-muted); border-style: dashed; background: transparent; font: inherit; font-size: 13px; }
.ws-cell.is-empty:hover { border-color: var(--scada-primary); color: var(--scada-primary); }
.ws-cell-close { display: inline-flex; align-items: center; justify-content: center; width: 18px; height: 18px; border: 0; border-radius: 4px; background: transparent; color: var(--scada-text-muted); cursor: pointer; }
.ws-cell-close:hover { background: color-mix(in srgb, var(--el-color-danger) 14%, transparent); color: var(--el-color-danger); }
.catalog-toolbar { display: flex; align-items: center; gap: var(--scada-space-2); }
.catalog-toolbar .el-input { flex: 1; }
.catalog-list { max-height: 56vh; overflow: auto; margin-top: var(--scada-space-2); display: flex; flex-direction: column; gap: var(--scada-space-1); }
/* 勾选框与行按钮并列：不能把 checkbox 嵌进 <button>，否则是非法交互嵌套。 */
.catalog-row-wrap { display: flex; align-items: center; gap: var(--scada-space-2); }
.catalog-row-wrap .catalog-row { flex: 1; }
.catalog-row {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto auto 18px;
  gap: var(--scada-space-3);
  align-items: center;
  width: 100%;
  padding: 10px 12px;
  background: transparent;
  border: 1px solid var(--scada-border);
  border-radius: 6px;
  color: inherit;
  cursor: pointer;
  text-align: left;
  font: inherit;
}
.catalog-row:hover { border-color: var(--scada-primary); background: var(--scada-panel-hover); }
.catalog-name { font-weight: 500; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.catalog-meta { font-size: 12px; color: var(--scada-text-muted); font-variant-numeric: tabular-nums; }
.catalog-open { color: var(--scada-text-muted); }
.ws-menu {
  position: fixed;
  z-index: 80;
  min-width: 190px;
  padding: 4px;
  display: flex;
  flex-direction: column;
  background: var(--scada-panel);
  border: 1px solid var(--scada-border);
  border-radius: 6px;
  box-shadow: 0 12px 32px rgba(0, 0, 0, 0.28);
}
.ws-menu button {
  padding: 7px 10px;
  background: transparent;
  border: 0;
  border-radius: 4px;
  color: var(--scada-text);
  cursor: pointer;
  font: inherit;
  font-size: 12px;
  text-align: left;
}
.ws-menu button:hover { background: var(--scada-panel-hover); }
.ws-menu button:disabled { opacity: 0.45; cursor: default; }
.ws-menu-sep { height: 1px; margin: 4px 2px; background: var(--scada-border); }
.ws-menu-label { margin: 2px 10px 4px; font-size: 12px; color: var(--scada-text-muted); }
.ws-menu .ws-alarm-list { max-height: 160px; }
.ws-menu .ws-alarm-item { border: 0; padding: 7px 10px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
@media (max-width: 768px) {
  .ws-actions { margin-left: 0; }
  .ws-shortcuts { display: none; }
  .catalog-row { grid-template-columns: minmax(0, 1fr) auto 18px; }
  .catalog-row .el-tag { display: none; }
}
.ws-alarm-list { margin: 0; padding: 0; list-style: none; display: flex; flex-direction: column; gap: 6px; max-height: 50vh; overflow: auto; }
.ws-alarm-item { width: 100%; text-align: left; padding: 6px 8px; border: 1px solid var(--scada-border, var(--el-border-color)); border-radius: 4px; background: transparent; color: inherit; cursor: pointer; }
.ws-alarm-item:hover, .ws-alarm-item:focus-visible { border-color: var(--scada-accent-ink); }
.ws-alarm-total { display: inline-flex; align-items: center; justify-content: center; min-width: 18px; height: 18px; margin-left: 6px; padding: 0 5px; border-radius: 9px; background: var(--el-color-danger); color: var(--el-color-white); font-size: 11px; line-height: 18px; font-variant-numeric: tabular-nums; }
.ws-alarm-entry { border-color: color-mix(in srgb, var(--el-color-danger) 45%, var(--scada-border)); }
.ws-preset-name { flex: 1; min-width: 0; margin-right: 12px; overflow: hidden; text-overflow: ellipsis; }
.ws-preset-badge { margin-right: 6px; }
.ws-preset-save-row { display: flex; align-items: center; gap: 8px; margin-bottom: 8px; }
.ws-preset-save-row .el-input { flex: 1; }
.ws-preset-list { display: flex; flex-direction: column; gap: 8px; max-height: 50vh; overflow: auto; margin-top: 8px; }
.ws-preset-row { display: flex; align-items: center; gap: 12px; padding: 10px 12px; border: 1px solid var(--scada-border); border-radius: 6px; }
.ws-preset-info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 4px; }
.ws-preset-title { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.ws-preset-screens { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.ws-preset-actions { flex: none; display: flex; flex-wrap: wrap; justify-content: flex-end; gap: 6px; }
.ws-preset-actions .el-button { margin-left: 0; }
.ws-summary-groups { display: flex; flex-direction: column; gap: 12px; max-height: 56vh; overflow: auto; }
.ws-summary-group { display: flex; flex-direction: column; gap: 8px; padding: 10px 12px; border: 1px solid var(--scada-border); border-radius: 6px; }
.ws-summary-head { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.ws-summary-head strong { font-size: 13px; }
.ws-summary-count { font-size: 12px; color: var(--el-color-danger); font-variant-numeric: tabular-nums; }
.ws-summary-incomplete { font-size: 11px; color: var(--el-color-warning); }
.ws-summary-locate { margin-left: auto; }
.ws-summary-groups .ws-alarm-list { max-height: none; }
.ws-summary-alarm { display: flex; align-items: center; gap: 8px; }
.ws-summary-level { flex: none; font-size: 11px; color: var(--el-color-danger); }
.ws-summary-message { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.ws-summary-empty { margin: 0; }
</style>
