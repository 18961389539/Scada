import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'

const realtime = readFileSync('src/views/RealtimeView.vue', 'utf8')
const runtime = readFileSync('src/components/ScreenRuntime.vue', 'utf8')
const catalogs = readFileSync('src/screens/useScreenCatalogs.ts', 'utf8')

describe('测点时效两个入口共用同一实现', () => {
  it('实时列表不再本地乘 3，也不把快照失败算作样本陈旧', () => {
    expect(realtime).toContain("from '../components/sampleFreshness'")
    expect(realtime).not.toContain('Math.max(30_000')
    expect(realtime).not.toContain('snapshotError.value || lastSnapshotAt.value')
  })

  it('运行画面不再本地乘 3', () => {
    expect(runtime).toContain("from './sampleFreshness'")
    expect(runtime).not.toContain('Math.max(15000')
  })

  it('画面目录不再自行计算测点时效', () => {
    expect(catalogs).not.toContain('Math.max(15000')
    expect(catalogs).toContain('realtimeApi.freshness')
  })
})