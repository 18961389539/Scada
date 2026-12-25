#requires -Version 7.2
<#
.SYNOPSIS 构建 SCADA 桌面客户端发布包（ZIP + release-manifest.json + SHA-256）。
.EXAMPLE pwsh -File Build-DesktopPackage.ps1 -OutputPath D:\pkg\desktop -Version 1.1.0
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$OutputPath,
  [string]$Version = '1.1.0',
  [string]$Runtime = 'win-x64',
  [string]$SigningKeyPath = ''
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$project = Join-Path $repo 'src\Scada.Desktop\Scada.Desktop.csproj'

if (Test-Path $OutputPath) { Remove-Item $OutputPath -Recurse -Force }
New-Item -ItemType Directory -Force -Path $OutputPath | Out-Null

dotnet publish $project -c Release -r $Runtime --self-contained true `
  -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=$Version -o $OutputPath --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 失败' }
if (-not (Test-Path (Join-Path $OutputPath 'Scada.Desktop.exe'))) { throw '发布目录缺少 Scada.Desktop.exe' }

Copy-Item (Join-Path $PSScriptRoot '*.ps1') $OutputPath -Force
@{
  serverUrl = 'http://scada.example.com:5080'
  userName = 'kiosk01'
  target = @{ kind = 'screen'; screenId = 1 }
  display = @{ fullScreen = $true }
  autoStart = $true
  allowDownloads = $false
} | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutputPath 'client.sample.json') -Encoding utf8

$commit = if ($env:SCADA_COMMIT) { $env:SCADA_COMMIT } else { (git -C $repo rev-parse HEAD).Trim() }
if ($LASTEXITCODE -ne 0 -or -not $commit) { throw '无法解析构建提交号；请设置 SCADA_COMMIT 或在 Git 工作树内执行' }
$build = if ($env:SCADA_BUILD) { $env:SCADA_BUILD } elseif ($env:GITHUB_RUN_NUMBER) { $env:GITHUB_RUN_NUMBER } else { 'local' }
Copy-Item -LiteralPath (Join-Path $repo 'tools\release\verify-release-package.mjs') -Destination (Join-Path $OutputPath 'verify-release-package.mjs') -Force
$zip = "$OutputPath.zip"
$finalizeArgs = @(
  (Join-Path $repo 'tools\release\finalize-package.mjs'), $OutputPath,
  '--product', 'Scada.Desktop', '--version', $Version, '--commit', $commit,
  '--runtime', $Runtime, '--build', $build,
  '--require', 'Scada.Desktop.exe,Microsoft.Web.WebView2.Core.dll,WebView2Loader.dll,Install-DesktopClient.ps1,Upgrade-DesktopClient.ps1,Rollback-DesktopClient.ps1,verify-release-package.mjs',
  '--zip', $zip
)
if ($SigningKeyPath) { $finalizeArgs += @('--private-key', $SigningKeyPath) }
node @finalizeArgs
if ($LASTEXITCODE -ne 0) { throw '桌面客户端包收口失败' }
Write-Host "桌面客户端包：$zip"
