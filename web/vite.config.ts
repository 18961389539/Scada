import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { VitePWA } from 'vite-plugin-pwa'
import Components from 'unplugin-vue-components/vite'
import { ElementPlusResolver } from 'unplugin-vue-components/resolvers'
import ElementPlus from 'unplugin-element-plus/vite'

// 按页签/弹窗懒加载的业务块：首屏和安装 PWA 时都不需要，
// 访问对应页签后再由 runtimeCaching 缓存，避免把整页所有面板塞进预缓存。
const deferredFeatureChunks = [
  'TraceabilityLifecyclePanel',
  'TraceabilityJobDialog',
  'TraceabilityScanPanel',
  'TraceabilityManualDialog',
  'TraceabilityAttemptsPanel',
  'TraceabilityLotReversePanel',
  'TraceabilityManualRecordsPanel',
  'TraceabilityDetailDrawer',
  'TraceabilityBindLotDialog',
  'TraceabilityJobConfigPanel',
  'TraceabilityExportDialog',
  'TraceabilityVersionDialog',
  'HmiComponentManagerPanel',
  'BusinessSemanticsView'
]

export default defineConfig(({ mode }) => ({
  // 仅 E2E 测试构建（vite build --mode e2e）允许从 localStorage 注入令牌；
  // 生产构建常量折叠为 false，相关分支会被打包器整段移除。
  define: { __SCADA_E2E_TOKEN__: JSON.stringify(mode === 'e2e') },
  plugins: [
    vue(),
    Components({ resolvers: [ElementPlusResolver()], dts: false }),
    ElementPlus({ useSource: false }),
    // 现场常用 localhost 访问，补 Service Worker 后浏览器才会判定“可安装”。
    // manifest 继续用 public/manifest.webmanifest，避免插件生成的清单覆盖现有站点配置。
    VitePWA({
      registerType: 'autoUpdate',
      injectRegister: 'auto',
      manifest: false,
      workbox: {
        globPatterns: ['**/*.{js,css,html,svg,png,webmanifest,woff2}'],
        // 这些资源只在少数页面按需加载，却占了预缓存体积的大头：Monaco 编辑器约 3.1 MB，
        // 两种语言的帮助内容约 354 KB（当前语言永远用不到另一份）。安装时全量预取会拖慢首屏，
        // 改为「访问过再缓存」，Shell 与图表库仍保持预缓存以便离线可用。
        globIgnores: [
          '**/vendor-monaco*',
          '**/editor.worker*',
          '**/zh-*.js',
          '**/en-*.js',
          ...deferredFeatureChunks.flatMap(name => [`**/${name}-*.js`, `**/${name}-*.css`])
        ],
        navigateFallback: 'index.html',
        // 实时接口、SignalR 与健康检查必须直连服务端，不能被 SW 接管。
        navigateFallbackDenylist: [/^\/api\//, /^\/hubs\//, /^\/health$/, /^\/metrics$/, /^\/openapi\//],
        runtimeCaching: [
          {
            urlPattern: new RegExp(
              `/assets/(?:vendor-monaco|editor\\.worker|zh|en|${deferredFeatureChunks.join('|')})-[^/]*\\.(?:js|css)$`
            ),
            handler: 'CacheFirst',
            options: {
              cacheName: 'scada-optional-assets',
              cacheableResponse: { statuses: [0, 200] },
              expiration: { maxEntries: 24, maxAgeSeconds: 30 * 24 * 60 * 60 }
            }
          }
        ],
        cleanupOutdatedCaches: true,
        maximumFileSizeToCacheInBytes: 4 * 1024 * 1024
      }
    })
  ],
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://localhost:5080',
        changeOrigin: true
      },
      '/hubs': {
        target: 'http://localhost:5080',
        changeOrigin: true,
        ws: true
      },
      '/health': {
        target: 'http://localhost:5080',
        changeOrigin: true
      }
    }
  },
  build: {
    // i18n 语言包用顶层 await 按当前语言动态加载（见 src/i18n/index.ts），目标环境必须支持。
    target: 'es2022',
    manifest: true,
    outDir: 'dist',
    chunkSizeWarningLimit: 1500,
    rollupOptions: {
      output: {
        onlyExplicitManualChunks: true,
        manualChunks(id) {
          if (!id.includes('node_modules')) return
          if (id.includes('monaco-editor') || id.includes('dompurify') || id.includes('/marked/')) return 'vendor-monaco'
          if (id.includes('echarts') || id.includes('zrender')) return 'vendor-echarts'
        }
      }
    }
  }
}))
