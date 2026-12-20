#!/usr/bin/env node
// 架构守护：项目引用白名单 + 时间规则（Core/Data/Engine 不得使用本地时间）。
// 新增依赖时先改 ALLOWED_REFERENCES 并说明理由；禁止通过删规则绕过。
import { readFileSync, readdirSync, statSync, existsSync } from 'node:fs'
import { resolve, join, basename } from 'node:path'

const root = resolve(import.meta.dirname, '..', '..')
const srcDir = resolve(root, 'src')

// 依赖方向：箭头只能从上层指向下层；Core 不依赖任何项目。
const ALLOWED_REFERENCES = {
  'Scada.Core': [],
  'Scada.Protocols': ['Scada.Core'],
  'Scada.Data': ['Scada.Core'],
  'Scada.Collector': ['Scada.Core', 'Scada.Protocols'],
  'Scada.Engine': ['Scada.Core', 'Scada.Data'],
  'Scada.Gateway': ['Scada.Core'],
  'Scada.Gateway.Host': ['Scada.Gateway', 'Scada.Collector'],
  'Scada.ScriptWorker': ['Scada.Core'],
  'Scada.Desktop': ['Scada.Core'],
  'Scada.Server': ['Scada.Core', 'Scada.Protocols', 'Scada.Data', 'Scada.Collector', 'Scada.Engine'],
}

const problems = []
const projects = readdirSync(srcDir).filter(name => existsSync(join(srcDir, name, `${name}.csproj`)))
for (const name of projects) {
  if (!(name in ALLOWED_REFERENCES)) {
    problems.push(`src/${name} 未在 ALLOWED_REFERENCES 中登记`)
    continue
  }
  const xml = readFileSync(join(srcDir, name, `${name}.csproj`), 'utf8')
  const refs = [...xml.matchAll(/<ProjectReference\s+Include="([^"]+)"/g)]
    .map(match => basename(match[1].replaceAll('\\', '/')).replace(/\.csproj$/i, ''))
  for (const ref of refs) {
    if (!projects.includes(ref)) problems.push(`${name} 引用了 src 之外的项目 ${ref}（禁止反向依赖 tests/tools）`)
    else if (!ALLOWED_REFERENCES[name].includes(ref)) problems.push(`${name} 新增了未登记的依赖 ${ref}；请先更新 tools/ci/check-architecture.mjs`)
  }
  for (const allowed of ALLOWED_REFERENCES[name])
    if (!refs.includes(allowed)) problems.push(`${name} 登记的依赖 ${allowed} 已不存在；请同步 ALLOWED_REFERENCES`)
}

// 时间规则：领域/数据/引擎层只允许 UTC（ScadaTime.NowMs / DateTime.UtcNow），本地时间只属于展示层。
const UTC_ONLY_PROJECTS = ['Scada.Core', 'Scada.Data', 'Scada.Engine']
const localTime = /DateTime(?:Offset)?\.(?:Now|Today)\b/
function* csFiles(dir) {
  for (const entry of readdirSync(dir)) {
    if (entry === 'bin' || entry === 'obj') continue
    const full = join(dir, entry)
    if (statSync(full).isDirectory()) yield* csFiles(full)
    else if (entry.endsWith('.cs')) yield full
  }
}
for (const name of UTC_ONLY_PROJECTS) {
  for (const file of csFiles(join(srcDir, name))) {
    const lines = readFileSync(file, 'utf8').split(/\r?\n/)
    lines.forEach((line, index) => {
      if (localTime.test(line))
        problems.push(`${file.slice(root.length + 1)}:${index + 1} 使用了本地时间，请改用 UTC（ScadaTime.NowMs / DateTime.UtcNow）：${line.trim()}`)
    })
  }
}

if (problems.length) {
  console.error('[architecture] 架构约束检查失败：')
  for (const problem of problems) console.error(`  - ${problem}`)
  process.exit(1)
}
console.log(`[architecture] ${projects.length} 个项目引用符合白名单；${UTC_ONLY_PROJECTS.join('/')} 未发现本地时间。`)