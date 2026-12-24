/// <reference types="vite/client" />

/** 仅 E2E 测试构建为 true；生产构建由 Vite 折叠为 false。 */
declare const __SCADA_E2E_TOKEN__: boolean

declare module '*.vue' {
  import type { DefineComponent } from 'vue'
  const component: DefineComponent<object, object, unknown>
  export default component
}
