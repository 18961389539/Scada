import type { LibraryItem, ScreenDocument, ScreenNode } from './model'

export interface TemplateParameter { key: string; kind: 'tag' | 'text'; required: boolean }

const BUILTIN_VARS = new Set(['date', 'time'])
const TOKEN = /\$\{([A-Za-z][A-Za-z0-9_-]{0,63})\}/g

/** 模板文本参数：文档节点 text / texts 中出现的 ${名称}，内置变量 date/time 除外。 */
export function textParamKeys(document: ScreenDocument | null | undefined): string[] {
  const keys: string[] = []
  if (!document?.nodes) return keys
  const add = (text: string | null | undefined) => {
    if (!text) return
    for (const match of text.matchAll(TOKEN)) {
      const key = match[1]
      if (!BUILTIN_VARS.has(key) && !keys.includes(key)) keys.push(key)
    }
  }
  for (const node of document.nodes) {
    add(node.text)
    for (const value of Object.values(node.texts ?? {})) add(value)
  }
  return keys
}

/** 用实例参数替换文本中的 ${名称}；未提供的参数（含画面变量/内置变量）原样保留。 */
export function substituteTextParams(text: string, params: Record<string, string> | null | undefined): string {
  if (!text || !params || !text.includes('${')) return text
  return text.replace(TOKEN, (match, key: string) => {
    const value = params[key]
    return typeof value === 'string' && value.length > 0 ? value : match
  })
}

/** 模板参数清单：文字参数（${Key}）在前，测点占位符（TagKey）在后。 */
export function templateParameters(item: Pick<LibraryItem, 'placeholders' | 'document'>): TemplateParameter[] {
  return [
    ...textParamKeys(item.document).map(key => ({ key, kind: 'text' as const, required: true })),
    ...(item.placeholders ?? []).map(key => ({ key, kind: 'tag' as const, required: true }))
  ]
}

/** 实例缺少的参数：未填写的文字参数与未绑定的测点占位符。 */
export function missingInstanceParams(
  item: Pick<LibraryItem, 'placeholders' | 'document'>,
  node: Pick<ScreenNode, 'params' | 'bindings'>
): { text: string[]; tags: string[] } {
  const text = textParamKeys(item.document).filter(key => !(node.params?.[key] ?? '').trim())
  const bound = new Map((node.bindings ?? []).map(binding => [binding.key, binding.tagId]))
  const tags = (item.placeholders ?? []).filter(key => bound.get(key) == null)
  return { text, tags }
}