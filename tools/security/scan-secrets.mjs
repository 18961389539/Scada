#!/usr/bin/env node
// 配置密钥扫描：默认扫描 Git 跟踪文件，也可显式扫描日志/诊断解压目录。
// 只输出规则、位置与掩码片段，不回显完整密钥，避免扫描日志本身成为泄漏源。
import { execFileSync } from 'node:child_process'
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs'
import { extname, join, relative, resolve, sep } from 'node:path'

const SKIP_DIRS = new Set(['.git', 'node_modules', 'bin', 'obj', 'TestResults', 'dist', 'wwwroot', '.artifacts', '.screenshots', '.workbuddy'])
const MAX_BYTES = 2 * 1024 * 1024
const RULES = [
  { id: 'private-key', re: /-----BEGIN (?:RSA |EC |DSA |OPENSSH |ENCRYPTED )?PRIVATE KEY-----/g },
  { id: 'scada-api-key', re: /\bscada_[a-fA-F0-9]{40,}\b/g },
  {
    id: 'configured-secret',
    re: /\bjwt\b["']?\s*:\s*\{[^{}]{0,600}\b["']?key["']?\s*:\s*["']([^"']{24,})["']/gi,
    secretGroup: 1
  },
  {
    id: 'configured-secret',
    re: /\b(?:jwt[:_]key|(?:ha[:_])?sharedkey|(?:scada[:_])?backuppassword(?:previous)?|(?:scada[:_])?metricstoken|tls[:_]?certpassword|servercertpassword|kestrel[:_][a-z0-9_:]*password)\b["']?\s*[:=：]\s*["']?([^\s"'`,;#]{24,})/gi,
    secretGroup: 1
  },
  { id: 'bearer-token', re: /\bBearer\s+([A-Za-z0-9._~+/=-]{24,})/g, secretGroup: 1 }
]

const args = process.argv.slice(2)
const json = args.includes('--json')
const rootArg = argValue('--root')
const root = resolve(rootArg ?? process.cwd())
const pathArgs = []
for (let i = 0; i < args.length; i++) {
  if (args[i] === '--root' || args[i] === '--json') { if (args[i] === '--root') i++; continue }
  pathArgs.push(resolve(root, args[i]))
}

function argValue(name) {
  const i = args.indexOf(name)
  return i >= 0 && args[i + 1] ? args[i + 1] : undefined
}

function isPlaceholder(value) {
  const text = String(value).replace(/^["']|["']$/g, '').trim()
  if (text.length < 24) return true
  if (/^(?:\*+|x+|0+|-+|\.+|<.*>|\$\{.*\}|\$[A-Z0-9_]+)$/i.test(text)) return true
  // 逻辑配置键名（例如 Scada:BackupPasswordPrevious）与 C# 插值表达式不是字面量密钥。
  if (/^(?:Jwt|Ha|Scada|External|Kestrel|History):[A-Za-z0-9:]+$/.test(text)) return true
  if (text.startsWith('{') && /Convert|SHA256|HashData|GetBytes/.test(text)) return true
  return /(?:replace|example|placeholder|change[-_]?me|dummy|^test[-_]|sample|your[-_]|not[-_]a[-_]real)/i.test(text)
    || /^[a-z0-9]+(?:[-_][a-z0-9]+)*$/i.test(text) && /(?:test|fake|demo|rehearsal|fixture)/i.test(text)
}

function mask(value) {
  const text = String(value)
  return text.length <= 8 ? '***' : text.slice(0, 4) + '***(' + text.length + ')'
}

function listDefaultFiles() {
  try {
    // 同时覆盖已跟踪与待提交的新文件；只仍按 .gitignore 排除构建目录、临时数据库和缓存。
    const out = execFileSync('git', ['ls-files', '--cached', '--others', '--exclude-standard', '-z'], { cwd: root, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 })
    return out.split('\0').filter(Boolean).map(file => join(root, file))
  } catch {
    return walk(root)
  }
}

function walk(start) {
  const files = []
  const stack = [start]
  while (stack.length > 0) {
    const current = stack.pop()
    let entries
    try { entries = readdirSync(current, { withFileTypes: true }) } catch { continue }
    for (const entry of entries) {
      const full = join(current, entry.name)
      if (entry.isDirectory()) {
        if (!SKIP_DIRS.has(entry.name)) stack.push(full)
      } else if (entry.isFile()) files.push(full)
    }
  }
  return files
}

function listFiles() {
  const result = []
  for (const item of pathArgs) {
    if (!existsSync(item)) { console.error(`[secret-scan] 路径不存在：${item}`); process.exit(2) }
    const stat = statSync(item)
    if (stat.isDirectory()) result.push(...walk(item))
    else result.push(item)
  }
  return result.length > 0 ? result : listDefaultFiles()
}

function shouldScan(file) {
  if (file.split(sep).some(part => SKIP_DIRS.has(part))) return false
  const ext = extname(file).toLowerCase()
  if (['.png', '.jpg', '.jpeg', '.gif', '.webp', '.ico', '.zip', '.gz', '.7z', '.rar', '.pdf', '.dll', '.exe', '.so', '.dylib', '.woff', '.woff2', '.ttf', '.db', '.sqlite', '.pfx', '.p12'].includes(ext)) return false
  try {
    const stat = statSync(file)
    return stat.isFile() && stat.size > 0 && stat.size <= MAX_BYTES
  } catch { return false }
}

const findings = []
let scanned = 0
for (const file of listFiles()) {
  if (!shouldScan(file)) continue
  let bytes
  try { bytes = readFileSync(file) } catch { continue }
  if (bytes.includes(0)) continue
  const text = bytes.toString('utf8')
  scanned++
  for (const rule of RULES) {
    rule.re.lastIndex = 0
    for (const match of text.matchAll(rule.re)) {
      const candidate = rule.secretGroup ? match[rule.secretGroup] : match[0]
      if (isPlaceholder(candidate)) continue
      const line = text.slice(0, match.index).split(/\r?\n/).length
      findings.push({
        rule: rule.id,
        file: relative(root, file).split(sep).join('/'),
        line,
        preview: mask(candidate)
      })
    }
  }
}

if (json) {
  console.log(JSON.stringify({ scanned, findings }, null, 2))
} else if (findings.length > 0) {
  console.error(`[secret-scan] 发现 ${findings.length} 处疑似密钥（已扫描 ${scanned} 个文件）：`)
  for (const item of findings) console.error(`  - [${item.rule}] ${item.file}:${item.line} ${item.preview}`)
  console.error('请改用环境变量或受限权限密钥文件；已入库的密钥必须立即轮换，不能只删除文件。')
} else {
  console.log(`[secret-scan] 通过：已扫描 ${scanned} 个文件，未发现疑似密钥。`)
}
process.exit(findings.length > 0 ? 1 : 0)
