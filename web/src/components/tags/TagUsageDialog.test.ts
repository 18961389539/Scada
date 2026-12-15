import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { tagApi } from '../../api'
import type { Tag } from '../../types'
import TagUsageDialog from './TagUsageDialog.vue'

vi.mock('../../api', async importOriginal => {
  const actual = await importOriginal<typeof import('../../api')>()
  return { ...actual, tagApi: { ...actual.tagApi, usage: vi.fn(), list: vi.fn() } }
})

const tag = { id: 201, name: 'T', kind: 'Physical', deviceId: 1, areaId: 1 } as Tag

const stubs = {
  'el-dialog': { template: '<div><slot /><slot name="footer" /></div>' },
  'el-tag': { template: '<span class="tag"><slot /></span>' },
  'el-select': { template: '<div><slot /></div>' },
  'el-option': true,
  'el-button': { template: '<button><slot /></button>' },
  'el-alert': { template: '<div><slot /></div>' },
  'el-empty': { template: '<div />' }
}

describe('TagUsageDialog 渲染', () => {
  beforeEach(() => {
    vi.mocked(tagApi.list).mockResolvedValue([])
    vi.mocked(tagApi.usage).mockResolvedValue({
      tagId: tag.id,
      tagName: tag.name,
      unreadable: false,
      references: [
        { category: 'screenPublished', id: 701, name: '已发布画面', detail: '2', editable: true, requiresRepublish: true, components: [{ nodeId: 'n1', nodeType: 'value', nodeText: '温度', field: 'tagId' }] },
        { category: 'screenDraft', id: 702, name: '草稿画面', detail: '1', editable: true, components: [{ nodeId: 'n2', nodeType: 'button', nodeText: '启动', field: 'action.tagId' }] }
      ],
      layouts: [{ id: 1, name: '布局一', publishedName: '运行布局一', inDraft: true, inPublished: true, screenIds: [701] }]
    })
  })

  it('在 DOM 中显示组件级引用和受影响布局', async () => {
    const wrapper = mount(TagUsageDialog, {
      props: { canConfigureTag: () => true, fallbackCandidates: [] },
      global: {
        stubs,
        directives: { loading: {} },
        mocks: { $t: (key: string) => ({ 'tagUsage.layoutPublished': '运行中引用', 'tagUsage.layoutDraft': '草稿引用' }[key] ?? key) }
      }
    })

    await (wrapper.vm as unknown as { open: (row: Tag) => void }).open(tag)
    await flushPromises()

    expect(wrapper.find('[data-test="tag-usage-component-n1"]').text()).toContain('tagId')
    expect(wrapper.find('[data-test="tag-usage-component-n2"]').text()).toContain('action.tagId')
    expect(wrapper.find('[data-test="tag-usage-layouts"]').text()).toContain('运行布局一')
    expect(wrapper.find('[data-test="tag-usage-layouts"]').text()).toContain('运行中引用')
    expect(wrapper.find('[data-test="tag-usage-layouts"]').text()).toContain('草稿引用')
  })
})