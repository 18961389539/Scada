#requires -Version 7.2
<#
.SYNOPSIS 在临时目录验证安装、更新包校验、升级、回滚、卸载；不创建计划任务、不启动 UI。
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$PackagePath,
  [string]$Version = '1.1.0'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DesktopClient.Common.ps1')
$root = Join-Path $env:TEMP ('scada-desktop-deploy-' + [Guid]::NewGuid().ToString('N'))
$manifest = Join-Path $root 'manifest'
$fixtures = Join-Path $root 'fixtures'

function New-PackageCopy([string]$Source, [string]$Destination) {
  if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
  Copy-Item -LiteralPath $Source -Destination $Destination -Recurse -Force
}

function Set-ManifestField([string]$PackageDir, [hashtable]$Updates) {
  $file = Join-Path $PackageDir 'release-manifest.json'
  $content = Get-Content -LiteralPath $file -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
  foreach ($key in $Updates.Keys) { $content[$key] = $Updates[$key] }
  $content | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $file -Encoding utf8
}

function Assert-Rejected([string]$Label, [scriptblock]$Action, [string]$ExpectedText) {
  $message = $null
  try { & $Action } catch { $message = $_.Exception.Message }
  if (-not $message) { throw "预期被拒绝：$Label" }
  if ($ExpectedText -and $message -notmatch $ExpectedText) { throw "$Label 的拒绝原因不明确：$message" }
  Write-Host "  已拒绝 $Label：$message"
}

function Assert-Current([string]$Expected) {
  $current = Get-CurrentRelease -InstallRoot $root
  if (-not $current -or -not $current.EndsWith($Expected, [StringComparison]::OrdinalIgnoreCase)) {
    throw "current 指向 $current，期望 $Expected"
  }
  if (-not (Test-Path -LiteralPath (Join-Path $root 'current\Scada.Desktop.exe') -PathType Leaf)) {
    throw 'current 下缺少可启动的 Scada.Desktop.exe'
  }
}

try {
  & (Join-Path $PSScriptRoot 'Install-DesktopClient.ps1') -PackagePath $PackagePath -InstallRoot $root `
    -Scope CurrentUser -Version $Version -NoStart -SkipTask -NoShortcut -ManifestDirectory $manifest
  Assert-Current $Version
  if (-not (Test-Path (Join-Path $manifest 'install.json'))) { throw '安装清单缺失' }
  if (-not (Test-Path (Join-Path $PackagePath 'release-manifest.json'))) { throw '发布包缺少 release-manifest.json' }

  # 生成一个版本号正确、哈希完整的第二版更新包（模拟正式升级包）。
  $second = "$Version-2"
  $secondPackage = Join-Path $fixtures 'second'
  New-PackageCopy $PackagePath $secondPackage
  Set-ManifestField $secondPackage @{ version = $second }

  # 发布者不匹配：拒绝升级，current 仍是原可启动版本。
  $badProduct = Join-Path $fixtures 'bad-product'
  New-PackageCopy $PackagePath $badProduct
  Set-ManifestField $badProduct @{ product = 'Scada.Other' }
  Assert-Rejected '发布者不匹配的更新包' {
    & (Join-Path $PSScriptRoot 'Upgrade-DesktopClient.ps1') -PackagePath $badProduct -InstallRoot $root `
      -Scope CurrentUser -Version $second -TaskName 'ScadaDesktopTest' -NoStart -SkipTask -NoShortcut
  } '发布者'
  Assert-Current $Version

  # 版本不匹配：拒绝升级，current 不变。
  Assert-Rejected '版本不匹配的更新包' {
    & (Join-Path $PSScriptRoot 'Upgrade-DesktopClient.ps1') -PackagePath $secondPackage -InstallRoot $root `
      -Scope CurrentUser -Version "$Version-9" -TaskName 'ScadaDesktopTest' -NoStart -SkipTask -NoShortcut
  } '版本不匹配'
  Assert-Current $Version

  # 文件被篡改：SHA-256 不匹配，拒绝升级，current 不变。
  $tampered = Join-Path $fixtures 'tampered'
  New-PackageCopy $PackagePath $tampered
  Add-Content -LiteralPath (Join-Path $tampered 'Scada.Desktop.exe') -Value 'tampered' -Encoding ascii
  Assert-Rejected '文件被篡改的更新包' {
    & (Join-Path $PSScriptRoot 'Upgrade-DesktopClient.ps1') -PackagePath $tampered -InstallRoot $root `
      -Scope CurrentUser -Version $Version -TaskName 'ScadaDesktopTest' -NoStart -SkipTask -NoShortcut
  } '校验和'
  Assert-Current $Version

  # 清单外文件：拒绝升级，current 不变。
  $extra = Join-Path $fixtures 'unlisted'
  New-PackageCopy $PackagePath $extra
  Set-Content -LiteralPath (Join-Path $extra 'unlisted.txt') -Value 'not in manifest' -Encoding ascii
  Assert-Rejected '包含清单外文件的更新包' {
    & (Join-Path $PSScriptRoot 'Upgrade-DesktopClient.ps1') -PackagePath $extra -InstallRoot $root `
      -Scope CurrentUser -Version $Version -TaskName 'ScadaDesktopTest' -NoStart -SkipTask -NoShortcut
  } '清单外'
  Assert-Current $Version

  # 正常升级到第二版。
  & (Join-Path $PSScriptRoot 'Install-DesktopClient.ps1') -PackagePath $secondPackage -InstallRoot $root `
    -Scope CurrentUser -Version $second -NoStart -SkipTask -NoShortcut -ManifestDirectory $manifest
  Assert-Current $second

  # 回滚目标不完整（缺少清单）：拒绝回滚，current 仍是可启动的第二版。
  $brokenRelease = Join-Path $root "releases\$Version-broken"
  New-Item -ItemType Directory -Force -Path $brokenRelease | Out-Null
  Copy-Item -LiteralPath (Join-Path $root "releases\$Version\Scada.Desktop.exe") -Destination $brokenRelease
  Assert-Rejected '不完整的回滚目标' {
    & (Join-Path $PSScriptRoot 'Rollback-DesktopClient.ps1') -InstallRoot $root -Scope CurrentUser -Version "$Version-broken" -TaskName 'ScadaDesktopTest' -NoStart
  } 'release-manifest.json'
  Assert-Current $second

  # 正常回滚到第一版。
  & (Join-Path $PSScriptRoot 'Rollback-DesktopClient.ps1') -InstallRoot $root -Scope CurrentUser -Version $Version -TaskName 'ScadaDesktopTest' -NoStart
  Assert-Current $Version

  # 离线发布者签名：私钥只用于发布端签名，客户端用公钥校验；签名不匹配必须拒绝且 current 不变。
  $keys = Join-Path $root 'keys'
  New-Item -ItemType Directory -Force -Path $keys | Out-Null
  $privateKey = Join-Path $keys 'release-private.pem'
  $publicKey = Join-Path $keys 'release-public.pem'
  $rsa = [System.Security.Cryptography.RSA]::Create(2048)
  try {
    Set-Content -LiteralPath $privateKey -Value $rsa.ExportPkcs8PrivateKeyPem() -Encoding utf8
    Set-Content -LiteralPath $publicKey -Value $rsa.ExportSubjectPublicKeyInfoPem() -Encoding utf8
  } finally { $rsa.Dispose() }
  $signed = Join-Path $fixtures 'signed'
  New-PackageCopy $PackagePath $signed
  & (Join-Path $PSScriptRoot 'Sign-ReleaseManifest.ps1') -PackagePath $signed -PrivateKeyPath $privateKey
  Test-DesktopPackage -PackagePath $signed -ExpectedVersion $Version -RequireSignature -PublicKeyPath $publicKey | Out-Null
  # 明文篡改签名内容：签名验证先于安装，必须拒绝。
  Set-Content -LiteralPath (Join-Path $signed 'release-manifest.sig') -Value ([Convert]::ToBase64String([byte[]](1..64))) -Encoding ascii
  Assert-Rejected '发布者签名不匹配的更新包' {
    & (Join-Path $PSScriptRoot 'Upgrade-DesktopClient.ps1') -PackagePath $signed -InstallRoot $root `
      -Scope CurrentUser -Version $Version -TaskName 'ScadaDesktopTest' -NoStart -SkipTask -NoShortcut `
      -RequireSignature -PublicKeyPath $publicKey
  } '签名'
  Assert-Current $Version

  & (Join-Path $PSScriptRoot 'Uninstall-DesktopClient.ps1') -InstallRoot $root -Scope CurrentUser -TaskName 'ScadaDesktopTest'
  if (Test-Path $root) { throw '卸载后程序目录仍存在' }
  Write-Host '桌面客户端部署验证通过'
} finally {
  Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}
