#!/usr/bin/env node
// CI 测试清单门禁：
//   1. 解决方案里的普通测试项目必须恰好出现在一个覆盖率分片里（提交检查）；
//   2. 长时/故障注入测试项目（*.Endurance.Tests）必须在提交检查的冒烟清单里恰好登记一次，
//      不能混入覆盖率分片（避免秒级冒烟档污染覆盖率基线）；
//   3. 长时测试项目必须同时接入夜间/发布前工作流（.github/workflows/endurance.yml），
//      且该工作流必须保留定时触发与统一运行脚本。
import { readFileSync, existsSync } from 'node:fs'
import { resolve } from 'node:path'

const root = resolve(import.meta.dirname, '..', '..')
const solution = readFileSync(resolve(root, 'Scada.sln'), 'utf8')
const workflow = readFileSync(resolve(root, '.github', 'workflows', 'ci.yml'), 'utf8')

const solutionProjects = [...solution.matchAll(/Project\("[^"]*"\) = "([^"]+)", "([^"]+\.csproj)"/g)]
  .filter(match => match[2].startsWith('tests\\'))
  .map(match => ({ name: match[1], path: match[2].replaceAll('\\', '/') }))
const solutionProjectNames = solutionProjects.map(project => project.name)
const lists = [...workflow.matchAll(/foreach \(\$project in @\(([^)]*)\)\)/g)]
  .map(match => [...match[1].matchAll(/"([^"]+)"/g)].map(item => item[1]))

const problems = []
if (lists.length !== 3) problems.push(`预期 3 份 CI 测试项目清单（2 份覆盖率分片 + 1 份长时回归冒烟清单），实际 ${lists.length} 份`)

const [shardA = [], shardB = [], endurance = []] = lists
const shardListed = [...shardA, ...shardB]
const listed = [...shardListed, ...endurance]
const duplicates = listed.filter((name, index) => listed.indexOf(name) !== index)
if (duplicates.length) problems.push(`CI 重复登记测试项目：${[...new Set(duplicates)].join('、')}`)

const enduranceProjects = solutionProjects.filter(project => project.name.endsWith('.Endurance.Tests')).map(project => project.name)
const regressionProjects = solutionProjects.filter(project => !project.name.endsWith('.Endurance.Tests')).map(project => project.name)

const missingShard = regressionProjects.filter(name => !shardListed.includes(name))
if (missingShard.length) problems.push(`覆盖率分片漏掉的普通测试项目：${missingShard.join('、')}`)
const enduranceInShard = shardListed.filter(name => name.endsWith('.Endurance.Tests'))
if (enduranceInShard.length) problems.push(`长时测试项目不应放入覆盖率分片：${enduranceInShard.join('、')}`)
const missingEndurance = enduranceProjects.filter(name => !endurance.includes(name))
if (missingEndurance.length) problems.push(`提交检查的长时冒烟清单漏掉：${missingEndurance.join('、')}`)
const extraEndurance = endurance.filter(name => !enduranceProjects.includes(name))
if (extraEndurance.length) problems.push(`长时冒烟清单包含非长时测试项目：${extraEndurance.join('、')}`)
const extra = listed.filter(name => !solutionProjectNames.includes(name))
if (extra.length) problems.push(`CI 清单中的项目不在解决方案里：${extra.join('、')}`)
for (const name of listed) {
  const project = solutionProjects.find(item => item.name === name)
  if (project && !existsSync(resolve(root, project.path))) problems.push(`测试项目路径不存在：${project.path}`)
}

if (enduranceProjects.length > 0) {
  const nightlyPath = resolve(root, '.github', 'workflows', 'endurance.yml')
  const runnerPath = resolve(root, 'tools', 'ci', 'run-endurance.ps1')
  if (!existsSync(runnerPath)) problems.push('缺少长时测试运行脚本：tools/ci/run-endurance.ps1')
  if (!existsSync(nightlyPath)) problems.push('缺少夜间/发布前长时测试工作流：.github/workflows/endurance.yml')
  else {
    const nightly = readFileSync(nightlyPath, 'utf8')
    if (!/^\s*schedule:/m.test(nightly)) problems.push('endurance.yml 缺少 schedule 定时触发（夜间长测）')
    if (!nightly.includes('run-endurance.ps1')) problems.push('endurance.yml 未调用 tools/ci/run-endurance.ps1')
    if (!nightly.includes('verify-endurance-report.ps1')) problems.push('endurance.yml 缺少验收报告完整性校验步骤（verify-endurance-report.ps1），缺少报告时无法判定验收失败')
    if (/if-no-files-found:\s*ignore/.test(nightly)) problems.push('endurance.yml 上传报告不得使用 if-no-files-found: ignore（正式验收缺少报告必须判失败）')
    for (const name of enduranceProjects)
      if (!nightly.includes(name)) problems.push(`endurance.yml 未登记长时测试项目：${name}`)
  }
  const verifierPath = resolve(root, 'tools', 'ci', 'verify-endurance-report.ps1')
  if (!existsSync(verifierPath)) problems.push('缺少验收报告完整性校验脚本：tools/ci/verify-endurance-report.ps1')
  const scenariosPath = resolve(root, 'tests', 'Scada.Endurance.Tests', 'endurance-scenarios.json')
  if (!existsSync(scenariosPath)) problems.push('缺少长时测试必需场景清单：tests/Scada.Endurance.Tests/endurance-scenarios.json')
  else {
    try {
      const catalog = JSON.parse(readFileSync(scenariosPath, 'utf8'))
      if (!Array.isArray(catalog.scenarios) || catalog.scenarios.length === 0) problems.push('endurance-scenarios.json 的 scenarios 必须为非空数组')
    } catch (error) {
      problems.push(`endurance-scenarios.json 无法解析：${error.message}`)
    }
  }
  if (existsSync(runnerPath)) {
    const runner = readFileSync(runnerPath, 'utf8')
    if (!runner.includes('verify-endurance-report.ps1')) problems.push('run-endurance.ps1 未调用验收报告完整性校验脚本 verify-endurance-report.ps1')
    if (!runner.includes('Reset-EnduranceReportDirectory')) problems.push('run-endurance.ps1 未在运行前清理旧报告清单与场景报告')
  }
}

if (problems.length) {
  console.error('[test-projects] CI 测试清单与解决方案不一致：')
  for (const problem of problems) console.error(`  - ${problem}`)
  process.exit(1)
}
console.log(`[test-projects] ${listed.length} 个测试项目与解决方案一致：覆盖率分片 ${shardListed.length} 个，长时回归 ${endurance.length} 个。`)
