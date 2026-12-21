// 画面文本表达式：${变量名} 在渲染时替换为画面变量或内置变量（date / time）的取值。
// 发布前检查（服务端 ScreenValidationService）会校对表达式引用的变量是否存在；这里只负责展示时的替换，
// 未定义变量保持原样，避免旧画面或草稿在设计器里显示成空白。
export const SCREEN_VARIABLE_NAME = /^[A-Za-z_][A-Za-z0-9_]{0,31}$/
export const SCREEN_EXPRESSION = /\$\{([^{}]*)\}/g
export const SCREEN_BUILT_IN_VARIABLES = ['date', 'time'] as const

export interface ScreenBuiltInValues { date: string; time: string }

export function resolveScreenText(text: string, variables: Record<string, string> | null | undefined, builtins: ScreenBuiltInValues): string {
  if (!text || !text.includes('${')) return text
  return text.replace(SCREEN_EXPRESSION, (match, raw: string) => {
    const name = raw.trim()
    if (name === 'date') return builtins.date
    if (name === 'time') return builtins.time
    if (variables && Object.prototype.hasOwnProperty.call(variables, name) && typeof variables[name] === 'string') return variables[name]
    return match
  })
}