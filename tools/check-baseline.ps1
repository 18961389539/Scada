#requires -Version 7.2
# 统一构建信息与文档基线门禁（Windows / PowerShell 入口）。
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$checker = Join-Path (Join-Path $PSScriptRoot 'ci') 'check-baseline.py'
$launchers = @(
    @{ Name = 'py'; Prefix = @('-3') },
    @{ Name = 'python'; Prefix = @() },
    @{ Name = 'python3'; Prefix = @() }
)
foreach ($launcher in $launchers) {
    $command = Get-Command $launcher.Name -ErrorAction SilentlyContinue
    if (-not $command) { continue }
    $prefix = $launcher.Prefix
    & $command.Source @prefix --version *> $null
    if ($LASTEXITCODE -ne 0) { continue }
    & $command.Source @prefix $checker @args
    exit $LASTEXITCODE
}
throw '未找到可用的 Python 3，无法执行基线门禁。'
