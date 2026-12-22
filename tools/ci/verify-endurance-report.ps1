#Requires -Version 7.0
<#
.SYNOPSIS
    校验长时/故障注入测试报告目录的完整性（manifest.json + 每个必需场景的 JSON/Markdown 报告）。

.DESCRIPTION
    用于正式验收与报告归档门禁：
      - manifest.json 必须存在且 schemaVersion=1；
      - manifest.expectedScenarios 必须与 tests/Scada.Endurance.Tests/endurance-scenarios.json 完全一致；
      - 每个必需场景都必须有独立结论（Passed / Failed / Aborted / Incomplete），缺少任意场景即失败；
      - 结论为 Passed / Failed / Aborted 的场景必须同时存在 JSON 与 Markdown 报告，哈希与 manifest 一致，
        且 JSON、Markdown、manifest 三处结论以及 Complete 标记必须一致；
      - manifest.overallConclusion 必须与各场景结论汇总一致；
      - -RequireAcceptance 时要求 mode=Acceptance、正式档位、提交编号可识别且总体结论为 Passed；
      - -ExpectedCommit 时要求报告记录的提交编号与期望提交一致（支持 7 位以上的短编号前缀）；
      - -TestExitCode 时要求报告结论与 dotnet test 退出码一致（0 必须是 Passed，非 0 不得是 Passed）。

.PARAMETER ReportDir
    报告目录（包含 manifest.json 与各场景 {Scale}-{TestName}.json/.md）。

.PARAMETER ScenariosFile
    必需场景清单，默认仓库内 tests/Scada.Endurance.Tests/endurance-scenarios.json。

.PARAMETER ExpectedCommit
    期望的提交编号（完整 SHA 或 7 位以上前缀）。

.PARAMETER RequireAcceptance
    正式验收模式：必须为正式验收运行（Acceptance）且全部场景通过。

.PARAMETER RequirePassed
    要求总体结论为 Passed。

.PARAMETER TestExitCode
    dotnet test 的退出码；>=0 时校验报告结论与测试运行结果一致。

.EXAMPLE
    ./tools/ci/verify-endurance-report.ps1 -ReportDir TestResults/endurance -RequireAcceptance -RequirePassed -ExpectedCommit 4e4c159c
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ReportDir,
    [string]$ScenariosFile = '',
    [string]$ExpectedCommit = '',
    [switch]$RequireAcceptance,
    [switch]$RequirePassed,
    [int]$TestExitCode = -1
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $ScenariosFile) { $ScenariosFile = Join-Path $root 'tests/Scada.Endurance.Tests/endurance-scenarios.json' }
$resolvedDir = if ([System.IO.Path]::IsPathRooted($ReportDir)) {
    [System.IO.Path]::GetFullPath($ReportDir)
} else {
    [System.IO.Path]::GetFullPath($ReportDir, (Get-Location).Path)
}

function Fail-Fatal([string]$message) {
    $text = "[endurance-report] 报告完整性校验未通过：$message"
    Write-Host $text
    throw $text
}

$errors = [System.Collections.Generic.List[string]]::new()
function Add-Error([string]$message) { $script:errors.Add($message) }

# 1. 读取必需场景清单
if (-not (Test-Path -LiteralPath $ScenariosFile -PathType Leaf)) { Fail-Fatal "缺少必需场景清单文件：$ScenariosFile" }
try { $catalog = Get-Content -LiteralPath $ScenariosFile -Raw -Encoding utf8 | ConvertFrom-Json }
catch { Fail-Fatal "必需场景清单无法解析：$ScenariosFile（$($_.Exception.Message)）" }
$expected = @()
if ($null -ne $catalog.scenarios) { $expected = @($catalog.scenarios | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ }) }
if ($expected.Count -eq 0) { Fail-Fatal "必需场景清单为空：$ScenariosFile" }
$dupExpected = $expected | Group-Object | Where-Object { $_.Count -gt 1 } | Select-Object -First 1
if ($null -ne $dupExpected) { Fail-Fatal "必需场景清单存在重复项：$($dupExpected.Name)" }

# 2. 读取 manifest.json
$manifestPath = Join-Path $resolvedDir 'manifest.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { Fail-Fatal "缺少报告清单文件 manifest.json：$manifestPath" }
try { $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json }
catch { Fail-Fatal "manifest.json 无法解析：$manifestPath（$($_.Exception.Message)）" }
if ($null -eq $manifest) { Fail-Fatal "manifest.json 为空：$manifestPath" }
if ([int]$manifest.schemaVersion -ne 1) { Add-Error "manifest.json schemaVersion 必须为 1（实际：$($manifest.schemaVersion)）" }

$allowedConclusions = @('Passed', 'Failed', 'Aborted', 'Incomplete')
$overall = [string]$manifest.overallConclusion
if ($allowedConclusions -notcontains $overall) { Add-Error "manifest.overallConclusion 无效：$overall（必须为 Passed/Failed/Aborted/Incomplete）" }

$mode = [string]$manifest.mode
if ($mode -notin @('Acceptance', 'Development')) { Add-Error "manifest.mode 无效：$mode（必须为 Acceptance/Development）" }
if ($manifest.isAcceptance -isnot [bool]) { Add-Error "manifest.isAcceptance 必须为布尔值" }
elseif ([bool]$manifest.isAcceptance -ne ($mode -eq 'Acceptance')) { Add-Error "manifest.isAcceptance（$($manifest.isAcceptance)）与 mode（$mode）不一致" }

# 3. 必需场景清单一致性
$manifestExpected = @()
if ($null -ne $manifest.expectedScenarios) { $manifestExpected = @($manifest.expectedScenarios | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ }) }
$expectedSorted = @($expected | Sort-Object -Unique)
$manifestExpectedSorted = @($manifestExpected | Sort-Object -Unique)
if ($manifestExpected.Count -ne $expected.Count -or (Compare-Object $expectedSorted $manifestExpectedSorted)) {
    Add-Error "manifest.expectedScenarios 与必需场景清单不一致（清单 $($expected.Count) 项，manifest $($manifestExpected.Count) 项）"
}

# 4. 场景结果逐项校验
$manifestScenarios = if ($null -eq $manifest.scenarios) { @() } else { @($manifest.scenarios) }
$byName = @{}
foreach ($scenario in $manifestScenarios) {
    $name = [string]$scenario.name
    if (-not $name) { Add-Error 'manifest.scenarios 存在缺少 name 的条目'; continue }
    if ($byName.ContainsKey($name)) { Add-Error "manifest.scenarios 存在重复场景：$name"; continue }
    $byName[$name] = $scenario
}
$missingScenario = $false
foreach ($name in $expected) {
    if (-not $byName.ContainsKey($name)) { Add-Error "缺少必需测试场景的结果：$name"; $missingScenario = $true }
}
foreach ($name in $byName.Keys) {
    if ($expected -notcontains $name) { Add-Error "manifest.scenarios 包含未登记的测试场景：$name" }
}

$expectedCommitNorm = ''
if ($ExpectedCommit) { $expectedCommitNorm = $ExpectedCommit.Trim().ToLowerInvariant() }
$manifestCommit = ([string]$manifest.commitSha).Trim()

foreach ($name in $expected) {
    if (-not $byName.ContainsKey($name)) { continue }
    $scenario = $byName[$name]
    $conclusion = [string]$scenario.conclusion
    if ($allowedConclusions -notcontains $conclusion) {
        Add-Error "$name 的结论无效：$conclusion（必须为 Passed/Failed/Aborted/Incomplete）"
        continue
    }
    $complete = [bool]$scenario.complete
    $state = [string]$scenario.state
    $isFinishedOnDisk = ($null -ne $scenario.startedAtUtc -and $null -eq $scenario.finishedAtUtc) -or $state -eq 'Running'

    if ($conclusion -in @('Passed', 'Failed') -and -not $complete) {
        Add-Error "$name 的结论为 $conclusion 但 complete=false，兜底/未完成数据不得视为完整测试结果"
    }
    if ($conclusion -eq 'Aborted' -and $complete) {
        Add-Error "$name 的结论为 Aborted 但 complete=true，结论与完整性标记矛盾"
    }
    if ($isFinishedOnDisk -or $state -eq 'Running') {
        if ($conclusion -notin @('Aborted', 'Incomplete') -or $complete) {
            Add-Error "$name 处于运行中/未完成状态（state=$state），测试中途退出，结论必须为 Aborted 或 Incomplete 且 complete=false（实际结论 $conclusion，complete=$complete）"
        }
    }
    if ($conclusion -eq 'Passed' -and $null -ne $scenario.error -and ([string]$scenario.error).Trim().Length -gt 0) {
        Add-Error "$name 的结论为 Passed 但记录了错误：$($scenario.error)"
    }

    $reportJson = [string]$scenario.reportJson
    $reportMarkdown = [string]$scenario.reportMarkdown
    if ($conclusion -in @('Passed', 'Failed', 'Aborted')) {
        if (-not $complete -and $conclusion -ne 'Aborted') { Add-Error "$name 缺少完整结果却登记了报告文件" }

        foreach ($entry in @(
            @{ Kind = 'JSON'; File = $reportJson; Hash = [string]$scenario.jsonSha256 },
            @{ Kind = 'Markdown'; File = $reportMarkdown; Hash = [string]$scenario.markdownSha256 }
        )) {
            if (-not $entry.File) { Add-Error "$name 缺少 $($entry.Kind) 报告文件名"; continue }
            if ([System.IO.Path]::GetFileName($entry.File) -ne $entry.File) { Add-Error "$name 的 $($entry.Kind) 报告文件名非法（不得包含路径）：$($entry.File)"; continue }
            $filePath = Join-Path $resolvedDir $entry.File
            if (-not (Test-Path -LiteralPath $filePath -PathType Leaf)) { Add-Error "$name 缺少 $($entry.Kind) 报告文件：$($entry.File)"; continue }
            if (-not $entry.Hash) { Add-Error "$name 的 manifest 缺少 $($entry.Kind) 报告 sha256 校验值" }
            else {
                $actualHash = (Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash.ToLowerInvariant()
                if ($actualHash -ne $entry.Hash.ToLowerInvariant()) {
                    Add-Error "$name 的 $($entry.Kind) 报告文件哈希不匹配（可能被篡改或未完整写入）：$($entry.File)"
                }
            }
            if ($entry.Kind -eq 'JSON') {
                try { $report = Get-Content -LiteralPath $filePath -Raw -Encoding utf8 | ConvertFrom-Json }
                catch { Add-Error "$name 的 JSON 报告无法解析：$($entry.File)（$($_.Exception.Message)）"; continue }
                if ([string]$report.TestName -ne $name) { Add-Error "$name 的 JSON 报告 TestName（$($report.TestName)）与场景名不一致" }
                if ([string]$report.Conclusion -ne $conclusion) {
                    Add-Error "$name 的 JSON 报告结论（$($report.Conclusion)）与 manifest 结论（$conclusion）不一致"
                }
                if ([bool]$report.Complete -ne $complete) {
                    Add-Error "$name 的 JSON 报告 Complete（$($report.Complete)）与 manifest complete（$complete）不一致"
                }
                $reportScale = [string]$report.Scale
                if ($reportScale -and $reportScale -ne [string]$manifest.scale) {
                    Add-Error "$name 的 JSON 报告档位（$reportScale）与 manifest 档位（$($manifest.scale)）不一致"
                }
                $reportCommit = ([string]$report.Commit).Trim()
                if ($manifestCommit -and $manifestCommit -ne 'unknown' -and $reportCommit -and $reportCommit.ToLowerInvariant() -ne $manifestCommit.ToLowerInvariant()) {
                    Add-Error "$name 的 JSON 报告提交编号（$reportCommit）与 manifest.commitSha（$manifestCommit）不一致"
                }
                if ($expectedCommitNorm) {
                    $rc = $reportCommit.ToLowerInvariant()
                    if (-not $rc -or ($rc -ne $expectedCommitNorm -and -not ($expectedCommitNorm.Length -ge 7 -and $rc.StartsWith($expectedCommitNorm)))) {
                        Add-Error "$name 的 JSON 报告提交编号（$reportCommit）与期望提交（$ExpectedCommit）不一致"
                    }
                }
            }
            else {
                $markdownText = Get-Content -LiteralPath $filePath -Raw -Encoding utf8
                $match = [regex]::Match($markdownText, '(?m)^- 测试结论：\s*(Passed|Failed|Aborted|Incomplete)\s*$')
                if (-not $match.Success) { Add-Error "$name 的 Markdown 报告缺少“- 测试结论：Passed|Failed|Aborted|Incomplete”行" }
                elseif ($match.Groups[1].Value -ne $conclusion) {
                    Add-Error "$name 的 Markdown 报告结论（$($match.Groups[1].Value)）与 manifest 结论（$conclusion）不一致"
                }
            }
        }
    }
    elseif ($reportJson -or $reportMarkdown) {
        Add-Error "$name 的结论为 Incomplete 却登记了报告文件（$reportJson / $reportMarkdown）"
    }
}

# 5. 总体结论必须与各场景结论汇总一致
$anyFailed = $false; $anyAborted = $false; $anyIncomplete = $false; $allPassedComplete = $true
foreach ($scenario in $manifestScenarios) {
    $c = [string]$scenario.conclusion
    if ($c -eq 'Failed') { $anyFailed = $true }
    elseif ($c -eq 'Aborted') { $anyAborted = $true }
    elseif ($c -eq 'Incomplete') { $anyIncomplete = $true }
    if ($c -ne 'Passed' -or -not [bool]$scenario.complete) { $allPassedComplete = $false }
    $running = [string]$scenario.state -eq 'Running' -or ($null -ne $scenario.startedAtUtc -and $null -eq $scenario.finishedAtUtc)
    if ($running) { $anyAborted = $true }
}
$computed = if ($anyFailed) { 'Failed' } elseif ($anyAborted) { 'Aborted' } elseif ($anyIncomplete -or $missingScenario -or -not $allPassedComplete) { 'Incomplete' } else { 'Passed' }
if ($overall -ne $computed) {
    Add-Error "manifest 总体结论（$overall）与场景结论汇总（$computed）不一致"
}
if ($overall -eq 'Passed' -and $null -ne $manifest.errors -and @($manifest.errors).Count -gt 0) {
    Add-Error "manifest 总体结论为 Passed 但仍记录了错误：$(@($manifest.errors) -join '；')"
}

# 6. 运行模式 / 提交编号 / 测试退出码一致性
if ($RequirePassed -or $RequireAcceptance) {
    if ($overall -ne 'Passed') { Add-Error "要求通过，但报告总体结论为 $overall" }
}
if ($RequireAcceptance) {
    if ($mode -ne 'Acceptance' -or -not [bool]$manifest.isAcceptance) {
        Add-Error "正式验收要求 mode=Acceptance/isAcceptance=true（实际 mode=$mode，isAcceptance=$($manifest.isAcceptance)），调试/回归运行不得作为正式验收结果"
    }
    if ([string]$manifest.scale -notin @('Small', 'Medium', 'Large')) {
        Add-Error "正式验收要求正式档位 Small/Medium/Large（实际：$($manifest.scale)）"
    }
    if (-not $manifestCommit -or $manifestCommit -eq 'unknown') {
        Add-Error '正式验收报告必须记录可识别的提交编号（manifest.commitSha 为空或 unknown）'
    }
}
if ($expectedCommitNorm) {
    $mc = $manifestCommit.ToLowerInvariant()
    if (-not $mc -or $mc -eq 'unknown') { Add-Error "manifest 缺少提交编号，无法按提交 $ExpectedCommit 查找验收报告" }
    elseif ($mc -ne $expectedCommitNorm -and -not ($expectedCommitNorm.Length -ge 7 -and $mc.StartsWith($expectedCommitNorm))) {
        Add-Error "manifest.commitSha（$manifestCommit）与期望提交（$ExpectedCommit）不一致，报告可能来自其他提交"
    }
}
if ($TestExitCode -ge 0) {
    if ($TestExitCode -eq 0 -and $overall -ne 'Passed') {
        Add-Error "dotnet test 退出码为 0，但报告总体结论为 $overall，报告与测试运行结果不一致"
    }
    if ($TestExitCode -ne 0 -and $overall -eq 'Passed') {
        Add-Error "dotnet test 退出码为 $TestExitCode，但报告总体结论为 Passed，报告与测试运行结果不一致"
    }
}

if ($errors.Count -gt 0) {
    $message = "[endurance-report] 报告完整性校验未通过（$($errors.Count) 项，目录 $resolvedDir）：`n  - " + ($errors -join "`n  - ")
    Write-Host $message
    throw $message
}

$commitShort = if ($manifestCommit) { $manifestCommit.Substring(0, [Math]::Min(12, $manifestCommit.Length)) } else { 'unknown' }
Write-Host "[endurance-report] 报告完整性校验通过：commit=$commitShort scale=$($manifest.scale) mode=$mode 结论=$overall 场景=$($expected.Count)/$($expected.Count) 目录=$resolvedDir"