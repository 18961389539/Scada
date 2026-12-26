#!/usr/bin/env node
// .NET SDK 版本一致性门禁：
//   global.json 是仓库 SDK 版本的唯一事实来源；
//   README.md 的「环境要求」与 .github/workflows 中 actions/setup-dotnet 的 dotnet-version
//   以及路线图/落地计划/基线/构建信息文档中的 `.NET SDK x.y.z` 声明、build-info.json 的 sdk 字段
//   必须与 global.json 的 sdk.version 完全一致，避免文档/CI 与 SDK 解析规则漂移。
// 用法：node tools/ci/check-dotnet-version.mjs [--root <仓库根目录>]
import { existsSync, readFileSync, readdirSync } from 'node:fs'
import { join, resolve } from 'node:path'

const args = process.argv.slice(2)
const rootIndex = args.indexOf('--root')
const root = rootIndex >= 0 && args[rootIndex + 1]
  ? resolve(args[rootIndex + 1])
  : resolve(import.meta.dirname, '..', '..')

const problems = []
const semver = /^\d+\.\d+\.\d+$/
const rollForwardPolicies = new Set([
  'patch', 'feature', 'minor', 'major',
  'latestPatch', 'latestFeature', 'latestMinor', 'latestMajor',
  'disable',
])

// 1. global.json：版本格式与 rollForward 配置合法性
let sdkVersion
const globalJsonPath = join(root, 'global.json')
if (!existsSync(globalJsonPath)) {
  problems.push('缺少 global.json')
} else {
  try {
    const config = JSON.parse(readFileSync(globalJsonPath, 'utf8'))
    const sdk = config?.sdk
    if (!sdk || typeof sdk !== 'object') {
      problems.push('global.json 缺少 sdk 配置节')
    } else {
      sdkVersion = String(sdk.version ?? '').trim()
      if (!semver.test(sdkVersion)) {
        problems.push(`global.json 的 sdk.version 格式无效：${sdkVersion || '(空)'}（应为 x.y.z）`)
      }
      const policy = String(sdk.rollForward ?? '').trim()
      if (!policy) {
        problems.push('global.json 缺少 sdk.rollForward（建议 latestPatch，允许同特性带的补丁版本前滚）')
      } else if (!rollForwardPolicies.has(policy)) {
        problems.push(`global.json 的 sdk.rollForward 取值无效：${policy}`)
      } else if (policy === 'latestPatch' && sdkVersion) {
        // 提示性校验：latestPatch 只允许同一特性带（sdkVersion 的第三段前缀）内前滚，
        // CI 安装的 SDK 若跨特性带（如 10.0.302 → 10.0.401）会解析失败，必须精确一致。
        const band = sdkVersion.split('.').slice(0, 2).join('.')
        if (!band) problems.push('global.json 的 sdk.version 无法解析特性带')
      }
      if (sdk.allowPrerelease !== undefined && typeof sdk.allowPrerelease !== 'boolean') {
        problems.push('global.json 的 sdk.allowPrerelease 必须为布尔值')
      }
    }
  } catch (error) {
    problems.push(`global.json 无法解析：${error.message}`)
  }
}

if (!sdkVersion) {
  for (const problem of problems) console.error(`[dotnet-sdk] ${problem}`)
  console.error('[dotnet-sdk] 无法确定 global.json 中的 SDK 版本，校验终止。')
  process.exit(1)
}

// 2. README.md：所有 `.NET SDK \`x.y.z\`` 声明必须与 global.json 一致
const readmePath = join(root, 'README.md')
let readmeMatches = 0
if (!existsSync(readmePath)) {
  problems.push('缺少 README.md')
} else {
  const readme = readFileSync(readmePath, 'utf8')
  const pattern = /\.NET\s+SDK\s+`?(\d+\.\d+\.\d+)`?/gi
  for (const match of readme.matchAll(pattern)) {
    readmeMatches++
    if (match[1] !== sdkVersion) {
      problems.push(`README.md 声明的 .NET SDK ${match[1]} 与 global.json (${sdkVersion}) 不一致`)
    }
  }
  if (readmeMatches === 0) {
    problems.push('README.md 未找到 `.NET SDK x.y.z` 版本声明（无法校验文档与 global.json 一致）')
  }
}

// 2.1 路线图/落地计划/基线/构建信息文档：出现 `.NET SDK x.y.z` 声明时必须与 global.json 一致
const sdkDocs = [
  'docs/roadmap.md',
  'docs/quality/landing-plan-2026-12-25.md',
  'docs/quality/baseline-2026-12.md',
  'docs/quality/build-info.md',
  'docs/quality/status.md',
]
let docSdkMatches = 0
for (const relative of sdkDocs) {
  const path = join(root, relative)
  if (!existsSync(path)) continue
  const content = readFileSync(path, 'utf8')
  for (const match of content.matchAll(/\.NET\s+SDK\s+`?(\d+\.\d+\.\d+)`?/gi)) {
    docSdkMatches++
    if (match[1] !== sdkVersion) {
      problems.push(`${relative} 声明的 .NET SDK ${match[1]} 与 global.json (${sdkVersion}) 不一致`)
    }
  }
}

// 2.2 build-info.json：根目录统一构建信息的 sdk 字段必须与 global.json 一致
const buildInfoPath = join(root, 'build-info.json')
if (!existsSync(buildInfoPath)) {
  problems.push('缺少 build-info.json（无法校验 sdk 字段与 global.json 一致）')
} else {
  try {
    const sdk = JSON.parse(readFileSync(buildInfoPath, 'utf8'))?.sdk
    if (sdk !== sdkVersion) {
      problems.push(`build-info.json 的 sdk=${sdk ?? '(缺失)'} 与 global.json (${sdkVersion}) 不一致`)
    }
  } catch (error) {
    problems.push(`build-info.json 无法解析：${error.message}`)
  }
}

// 3. .github/workflows：所有 dotnet-version 必须与 global.json 一致
const workflowsDir = join(root, '.github', 'workflows')
let workflowRefs = 0
let workflowFiles = 0
if (!existsSync(workflowsDir)) {
  problems.push('缺少 .github/workflows 目录')
} else {
  const files = readdirSync(workflowsDir)
    .filter(name => /\.ya?ml$/i.test(name))
    .sort()
  workflowFiles = files.length
  for (const file of files) {
    const content = readFileSync(join(workflowsDir, file), 'utf8')
    const versionPattern = /^\s*(?:dotnet-version|DOTNET_VERSION)\s*:\s*['"]?([^\s'"]+)['"]?\s*$/gm
    const mismatched = []
    for (const match of content.matchAll(versionPattern)) {
      workflowRefs++
      if (match[1] !== sdkVersion) mismatched.push(match[1])
    }
    if (mismatched.length) {
      const unique = [...new Set(mismatched)].join('、')
      problems.push(`.github/workflows/${file} 的 dotnet-version ${unique}（${mismatched.length} 处）与 global.json (${sdkVersion}) 不一致`)
    }
    if (/actions\/setup-dotnet@/.test(content) && !/dotnet-version\s*:/.test(content)) {
      problems.push(`.github/workflows/${file} 使用了 actions/setup-dotnet 但未声明 dotnet-version`)
    }
  }
  if (workflowFiles === 0) problems.push('.github/workflows 下没有工作流文件')
  if (workflowRefs === 0) problems.push('CI 工作流中未找到任何 dotnet-version 声明')
}

if (problems.length) {
  console.error('[dotnet-sdk] .NET SDK 版本配置不一致：')
  for (const problem of problems) console.error(`  - ${problem}`)
  process.exit(1)
}

const rollForward = (() => {
  try { return JSON.parse(readFileSync(globalJsonPath, 'utf8')).sdk?.rollForward ?? '(未设置)' } catch { return '(未设置)' }
})()
console.log(`[dotnet-sdk] SDK ${sdkVersion}（rollForward=${rollForward}）在 global.json、build-info.json、README.md（${readmeMatches} 处）、文档（${docSdkMatches} 处）与 ${workflowFiles} 个工作流（${workflowRefs} 处 dotnet-version）中一致。`)
