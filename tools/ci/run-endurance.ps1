#Requires -Version 7.0
<#
.SYNOPSIS
    运行 Scada.Endurance.Tests 的指定规模档位（小型/中型/大型或 regression 冒烟档）。

.DESCRIPTION
    评审项 16：普通回归测试走 ci.yml 的 endurance-regression 作业（regression 冒烟档，秒级）；
    长时测试在本脚本中通过环境变量选择档位与真实墙钟时长。
    正式验收档位（small/medium/large）必须使用固定测试机，并设置 -ReportDir 归档每个用例的报告。

.PARAMETER Scale
    regression / small / medium / large。小型 8h、中型 72h、大型 168h。

.PARAMETER DurationSeconds
    覆盖连续运行时长（秒）；0 表示使用档位标准时长。只用于本地调试，不用于正式验收。

.PARAMETER FaultCycles
    覆盖故障注入循环次数；0 表示使用档位默认值。

.PARAMETER Project
    长时测试项目名，默认 Scada.Endurance.Tests。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER ReportDir
    报告输出目录（JSON + Markdown）；留空则不写文件，仅控制台摘要。

.PARAMETER SkipBuild
    跳过构建，直接使用已有产物运行。

.EXAMPLE
    pwsh tools/ci/run-endurance.ps1 -Scale regression
    pwsh tools/ci/run-endurance.ps1 -Scale small -ReportDir TestResults/endurance
    pwsh tools/ci/run-endurance.ps1 -Scale large -ReportDir D:\endurance-reports
#>
[CmdletBinding()]
param(
    [ValidateSet('regression', 'small', 'medium', 'large')]
    [string]$Scale = 'regression',
    [int]$DurationSeconds = 0,
    [int]$FaultCycles = 0,
    [string]$Project = 'Scada.Endurance.Tests',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$ReportDir = '',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$projectPath = Join-Path $root "tests/$Project/$Project.csproj"
if (-not (Test-Path -LiteralPath $projectPath)) { throw "测试项目不存在：$projectPath" }

# global.json 可能要求本机未安装的 SDK 精确版本；在仓库外调用 dotnet，用绝对路径操作项目。
$dotnetWorkDir = if ($root) { [System.IO.Path]::GetTempPath() } else { (Get-Location).Path }
Push-Location $dotnetWorkDir
try {
    if (-not $SkipBuild) {
        $buildArgs = @('build', $projectPath, '-c', $Configuration, '--nologo', '-v:minimal', '-p:SuppressTfmSupportBuildWarnings=true')
        & dotnet @buildArgs
        if ($LASTEXITCODE -ne 0) { throw "构建失败（退出码 $LASTEXITCODE）" }
    }

    $env:SCADA_ENDURANCE_SCALE = $Scale
    if ($DurationSeconds -gt 0) { $env:SCADA_ENDURANCE_DURATION_SECONDS = "$DurationSeconds" }
    else { Remove-Item Env:SCADA_ENDURANCE_DURATION_SECONDS -ErrorAction SilentlyContinue }
    if ($FaultCycles -gt 0) { $env:SCADA_ENDURANCE_FAULT_CYCLES = "$FaultCycles" }
    else { Remove-Item Env:SCADA_ENDURANCE_FAULT_CYCLES -ErrorAction SilentlyContinue }

    $testArgs = @('test', $projectPath, '-c', $Configuration, '--no-build', '--nologo')
    if ($Scale -eq 'regression') {
        # 冒烟档单条用例应在秒级完成；超过 5 分钟视为挂死，便于提交检查快速失败。
        # 正式长时档位有意连续运行数小时，不能启用 blame-hang 的“无输出超时”。
        $testArgs += @('--blame-hang', '--blame-hang-timeout', '5m', '--blame-hang-dump-type', 'none')
    }
    if ($ReportDir) {
        $resolvedReport = if ([System.IO.Path]::IsPathRooted($ReportDir)) { $ReportDir } else { Join-Path $root $ReportDir }
        New-Item -ItemType Directory -Force -Path $resolvedReport | Out-Null
        $env:SCADA_ENDURANCE_REPORT_DIR = $resolvedReport
        $testArgs += @('--results-directory', (Join-Path $resolvedReport 'trx'))
        Write-Host "[endurance] 档位=$Scale，时长覆盖=$DurationSeconds，故障循环=$FaultCycles，报告目录=$resolvedReport"
    }
    else {
        Remove-Item Env:SCADA_ENDURANCE_REPORT_DIR -ErrorAction SilentlyContinue
        Write-Host "[endurance] 档位=$Scale，时长覆盖=$DurationSeconds，故障循环=$FaultCycles（未指定 ReportDir，仅控制台摘要）"
    }

    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) { throw "长时测试失败（退出码 $LASTEXITCODE）" }
}
finally {
    Pop-Location
}