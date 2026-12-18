import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { tagApi, type TagUsage } from '../../api'
import type { Tag } from '../../types'
import TagUsageDialog from './TagUsageDialog.vue'

vi.mock('../../api', async importOriginal => {
  const actual = await importOriginal<typeof import('../../api')>()
  return { ...actual, tagApi: { ...actual.tagApi, usage: vi.fn(), list: vi.fn() } }
})

const tag = { id: 201, name: 'T', kind: 'Physical', deviceId: 1, areaId: 1 } as Tag
const tagA = { ...tag, id: 201, name: 'A' } as Tag
const tagB = { ...tag, id: 202, name: 'B' } as Tag

const stubs = {
  'el-dialog': { template: '<div><slot /><slot name="footer" /></div>' },
  'el-tag': { template: '<span class="tag"><slot /></span>' },
  'el-select': { template: '<div><slot /></div>' },
  'el-option': true,
  'el-button': { props: ['disabled', 'loading'], emits: ['click'], template: '<button :disabled="disabled" @click="$emit(\'click\')"><slot /></button>' },
  'el-alert': { template: '<div><slot /></div>' },
  'el-empty': { template: '<div data-test="tag-usage-empty" />' }
}

function mountDialog() {
  return mount(TagUsageDialog, {
    props: { canConfigureTag: () => true, fallbackCandidates: [] },
    global: {
      stubs,
      directives: { loading: {} },
      mocks: { $t: (key: string) => ({ 'tagUsage.layoutPublished': '运行中引用', 'tagUsage.layoutDraft': '草稿引用' }[key] ?? key) }
    }
  })
}

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason?: unknown) => void
  const promise = new Promise<T>((resolvePromise, rejectPromise) => { resolve = resolvePromise; reject = rejectPromise })
  return { promise, resolve, reject }
}

function usage(tagId: number, tagName: string, referenceName: string): TagUsage {
  return {
    tagId, tagName, unreadable: false,
    references: [{ category: 'screenDraft', id: 800 + tagId, name: referenceName, detail: '1', editable: true }]
  }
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
    const wrapper = mountDialog()

    await (wrapper.vm as unknown as { open: (row: Tag) => void }).open(tag)
    await flushPromises()

    expect(wrapper.find('[data-test="tag-usage-component-n1"]').text()).toContain('tagId')
    expect(wrapper.find('[data-test="tag-usage-component-n2"]').text()).toContain('action.tagId')
    expect(wrapper.find('[data-test="tag-usage-layouts"]').text()).toContain('运行布局一')
    expect(wrapper.find('[data-test="tag-usage-layouts"]').text()).toContain('运行中引用')
    expect(wrapper.find('[data-test="tag-usage-layouts"]').text()).toContain('草稿引用')
  })

  it('引用查询失败时显示错误，不把“无引用”当作依据', async () => {
    vi.mocked(tagApi.usage).mockRejectedValueOnce(new Error('network down'))
    const wrapper = mountDialog()

    await (wrapper.vm as unknown as { open: (row: Tag) => void }).open(tag)
    await flushPromises()

    expect(wrapper.find('[data-test="tag-usage-error"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="tag-usage-empty"]').exists()).toBe(false)
    expect((wrapper.vm as unknown as { $: { setupState: { usageComplete: boolean } } }).$.setupState.usageComplete).toBe(false)
  })

  it('刷新失败时清掉上一次引用清单并禁止替换', async () => {
    const wrapper = mountDialog()
    await (wrapper.vm as unknown as { open: (row: Tag) => void }).open(tag)
    await flushPromises()
    expect(wrapper.text()).toContain('已发布画面')

    vi.mocked(tagApi.usage).mockRejectedValueOnce(new Error('refresh failed'))
    await wrapper.find('[data-test="tag-usage-refresh"]').trigger('click')
    await flushPromises()

    expect(wrapper.text()).not.toContain('已发布画面')
    expect(wrapper.find('[data-test="tag-usage-error"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="tag-usage-empty"]').exists()).toBe(false)
    expect((wrapper.vm as unknown as { $: { setupState: { usageComplete: boolean } } }).$.setupState.usageComplete).toBe(false)
  })

  it('切换测点后忽略前一个测点的迟到响应', async () => {
    const first = deferred<TagUsage>()
    const second = deferred<TagUsage>()
    vi.mocked(tagApi.usage).mockImplementation((id: number) => id === tagA.id ? first.promise : second.promise)
    const wrapper = mountDialog()

    await (wrapper.vm as unknown as { open: (row: Tag) => void }).open(tagA)
    await (wrapper.vm as unknown as { open: (row: Tag) => void }).open(tagB)
    second.resolve(usage(tagB.id, tagB.name, 'B 引用'))
    await flushPromises()
    first.resolve(usage(tagA.id, tagA.name, 'A 引用'))
    await flushPromises()

    expect(wrapper.text()).toContain('B 引用')
    expect(wrapper.text()).not.toContain('A 引用')
  })
})