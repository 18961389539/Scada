<template>
  <div class="page">
    <div class="panel about-panel">
      <div class="about-head">
        <div>
          <h2>{{ $t('about.title') }}</h2>
          <p class="muted">{{ $t('about.subtitle') }}</p>
        </div>
        <el-button :loading="loading" data-test="about-refresh" @click="load">{{ $t('about.refresh') }}</el-button>
      </div>

      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon data-test="about-error" />

      <div v-if="info" class="about-grid" data-test="about-info">
        <div class="about-card">
          <div class="about-label">{{ $t('about.product') }}</div>
          <div class="about-value" data-test="about-product">{{ info.product || '—' }}</div>
        </div>
        <div class="about-card">
          <div class="about-label">{{ $t('about.version') }}</div>
          <div class="about-value" data-test="about-version">{{ info.version || '—' }}</div>
        </div>
        <div class="about-card">
          <div class="about-label">{{ $t('about.commit') }}</div>
          <div class="about-value mono" data-test="about-commit">{{ info.commit || '—' }}</div>
        </div>
        <div class="about-card">
          <div class="about-label">{{ $t('about.buildTime') }}</div>
          <div class="about-value mono" data-test="about-build-time">{{ info.buildTime || '—' }}</div>
        </div>
        <div class="about-card about-card-wide">
          <div class="about-label">{{ $t('about.schemaVersion') }}</div>
          <div class="about-value" data-test="about-schema">{{ schemaSummary }}</div>
        </div>
      </div>

      <p class="about-hint muted">{{ $t('about.fieldHint') }}</p>
      <router-link class="about-health-link" to="/health">{{ $t('about.openHealthCenter') }}</router-link>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { errorMessage } from '../api/http'
import { systemApi, type SystemBuildInfo } from '../api/system'
import { tr } from '../i18n'

const info = ref<SystemBuildInfo | null>(null)
const loading = ref(false)
const error = ref('')

const schemaSummary = computed(() => {
  const schema = info.value?.schema
  if (!schema) return '—'
  return tr('about.schemaVersionValue', [schema.config ?? '—', schema.runtime ?? '—', schema.history ?? '—'])
})

async function load(): Promise<void> {
  loading.value = true
  try {
    info.value = await systemApi.buildInfo()
    error.value = ''
  } catch (cause) {
    error.value = errorMessage(cause, tr('about.loadFailed'))
  } finally {
    loading.value = false
  }
}

onMounted(() => { void load() })
</script>

<style scoped>
.about-panel { max-width: 980px; }
.about-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 16px; margin-bottom: 18px; }
.about-head h2 { margin: 0 0 6px; }
.about-head p { margin: 0; }
.about-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 12px; }
.about-card { padding: 14px 16px; border: 1px solid var(--scada-border); border-radius: var(--scada-radius); background: var(--scada-panel-muted); min-width: 0; }
.about-card-wide { grid-column: 1 / -1; }
.about-label { color: var(--scada-text-muted); font-size: 12px; margin-bottom: 7px; }
.about-value { font-size: 18px; font-weight: 600; overflow-wrap: anywhere; }
.about-value.mono { font-family: var(--scada-font-mono); font-size: 15px; }
.about-hint { margin: 16px 0 8px; }
.about-health-link { font-size: 13px; }
</style>
