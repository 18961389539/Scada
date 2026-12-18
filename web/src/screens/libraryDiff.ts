import type { ScreenDocument, ScreenNode } from './model'

export interface TemplateBindingChange {
  nodeId: string
  slot: string
  from: string | null
  to: string | null
}

export interface TemplatePlaceholderRename {
  from: string
  to: string
}

export interface TemplateDiff {
  placeholdersRemoved: string[]
  placeholdersAdded: string[]
  placeholdersRenamed: TemplatePlaceholderRename[]
  bindingsChanged: TemplateBindingChange[]
  nodesAdded: string[]
  nodesRemoved: string[]
  hasChanges: boolean
}

export interface TemplatePlaceholderUse {
  placeholder: string
  nodes: { id: string; type: string; label: string }[]
}

const SEP = '\u001f'

function bindingRefs(document: ScreenDocument | null | undefined): Map<string, string> {
  const refs = new Map<string, string>()
  const put = (nodeId: string, slot: string, placeholder: string | null | undefined) => {
    if (placeholder) refs.set(`${nodeId}${SEP}${slot}`, placeholder)
  }
  for (const node of document?.nodes ?? []) {
    if (!node) continue
    put(node.id, 'input', node.bind)
    put(node.id, 'alarm', node.alarmBind)
    put(node.id, 'action', node.action?.bind)
    put(node.id, 'animation', node.animationBind)
    for (const [index, command] of (node.commands ?? []).entries()) {
      if (!command) continue
      put(node.id, `command:${command.key || index}`, command.bind)
    }
    for (const [index, bind] of (node.tagBinds ?? []).entries()) put(node.id, `tags:${index}`, bind)
  }
  return refs
}

function refsByNode(refs: Map<string, string>): Map<string, Map<string, string>> {
  const byNode = new Map<string, Map<string, string>>()
  for (const [key, placeholder] of refs) {
    const at = key.indexOf(SEP)
    const nodeId = key.slice(0, at), slot = key.slice(at + 1)
    const slots = byNode.get(nodeId) ?? new Map<string, string>()
    slots.set(slot, placeholder)
    byNode.set(nodeId, slots)
  }
  return byNode
}

function slotsByPlaceholder(refs: Map<string, string>): Map<string, Set<string>> {
  const byPlaceholder = new Map<string, Set<string>>()
  for (const [key, placeholder] of refs) {
    const slots = byPlaceholder.get(placeholder) ?? new Set<string>()
    slots.add(key)
    byPlaceholder.set(placeholder, slots)
  }
  return byPlaceholder
}

function sameSet(left: Set<string>, right: Set<string>): boolean {
  if (left.size !== right.size) return false
  for (const value of left) if (!right.has(value)) return false
  return true
}

function nodeMap(document: ScreenDocument | null | undefined): Map<string, ScreenNode> {
  return new Map((document?.nodes ?? []).filter((node): node is ScreenNode => !!node).map(node => [node.id, node]))
}

// 覆盖前比较模板内容：优先给出占位符删除/改名、绑定变化与节点增删，供工程师判断是否影响画面绑定。
export function diffTemplate(
  oldDocument: ScreenDocument | null | undefined,
  oldPlaceholders: readonly string[],
  newDocument: ScreenDocument | null | undefined,
  newPlaceholders: readonly string[]
): TemplateDiff {
  const oldList = [...new Set(oldPlaceholders)]
  const newList = [...new Set(newPlaceholders)]
  const oldRefs = bindingRefs(oldDocument)
  const newRefs = bindingRefs(newDocument)
  const removed = oldList.filter(key => !newList.includes(key))
  const added = newList.filter(key => !oldList.includes(key))
  const oldSlots = slotsByPlaceholder(oldRefs)
  const newSlots = slotsByPlaceholder(newRefs)
  const renamed: TemplatePlaceholderRename[] = []
  const placeholdersRemoved: string[] = []
  const consumed = new Set<string>()
  for (const from of removed) {
    const signature = oldSlots.get(from)
    const to = signature?.size ? added.find(candidate => !consumed.has(candidate) && sameSet(signature, newSlots.get(candidate) ?? new Set())) : undefined
    if (to) { renamed.push({ from, to }); consumed.add(to) }
    else placeholdersRemoved.push(from)
  }
  const placeholdersAdded = added.filter(key => !consumed.has(key))
  const renameMap = new Map(renamed.map(item => [item.from, item.to]))

  const oldNodes = nodeMap(oldDocument), newNodes = nodeMap(newDocument)
  const oldByNode = refsByNode(oldRefs), newByNode = refsByNode(newRefs)
  const nodesAdded = [...newNodes.keys()].filter(id => !oldNodes.has(id)).sort()
  const nodesRemoved = [...oldNodes.keys()].filter(id => !newNodes.has(id)).sort()
  const bindingsChanged: TemplateBindingChange[] = []
  for (const nodeId of [...oldNodes.keys()].filter(id => newNodes.has(id)).sort()) {
    const before = oldByNode.get(nodeId), after = newByNode.get(nodeId)
    const slots = new Set([...(before?.keys() ?? []), ...(after?.keys() ?? [])])
    for (const slot of [...slots].sort()) {
      const from = before?.get(slot) ?? null
      const to = after?.get(slot) ?? null
      if (from === to || (from && to && renameMap.get(from) === to)) continue
      bindingsChanged.push({ nodeId, slot, from, to })
    }
  }
  return {
    placeholdersRemoved, placeholdersAdded, placeholdersRenamed: renamed, bindingsChanged, nodesAdded, nodesRemoved,
    hasChanges: placeholdersRemoved.length > 0 || placeholdersAdded.length > 0 || renamed.length > 0
      || bindingsChanged.length > 0 || nodesAdded.length > 0 || nodesRemoved.length > 0
  }
}

// 详情面板展示每个占位符被哪些图元绑定，便于不进编辑器也能判断素材用途。
export function templatePlaceholderUsage(document: ScreenDocument | null | undefined, placeholders: readonly string[]): TemplatePlaceholderUse[] {
  const refs = bindingRefs(document)
  const nodes = nodeMap(document)
  const byPlaceholder = slotsByPlaceholder(refs)
  const keys = placeholders.length ? [...placeholders] : [...byPlaceholder.keys()]
  return keys.map(placeholder => ({
    placeholder,
    nodes: [...(byPlaceholder.get(placeholder) ?? [])].sort().map(key => {
      const at = key.indexOf(SEP)
      const id = key.slice(0, at), node = nodes.get(id)
      return { id, type: node?.type ?? '', label: node?.text?.trim() || id }
    })
  }))
}
