#requires -Version 7.2
<#
.SYNOPSIS 为 C# 脚本 Worker 配置 Windows 低权限独立账户、目录 ACL、签名密钥、Job Object 运行身份与出站防火墙阻断。
.DESCRIPTION
  脚本先于 C# 脚本功能启用也可以执行；生成的 appsettings.Site.json 默认开启 RequireRestrictedIdentity、
  RequireScriptSignature，默认 AllowNetwork=false。Worker 以独立本地账户启动，只能访问 ScriptSandbox 下
  的 work/cache/log 与显式 -AllowedDirectories；Server 数据目录保持仅 SYSTEM/Administrators/服务账户可访问。
  防火墙规则按发布目录中的 Scada.ScriptWorker.exe 路径阻断入站/出站网络，升级后自动替换旧版本的规则。
#>
[CmdletBinding(SupportsShouldProcess)]
param(
  [Parameter(Mandatory)][string]$InstallRoot,
  [Parameter(Mandatory)][string]$DataPath,
  [string]$ServiceName = 'ScadaServer',
  [string]$ScriptUser = 'ScadaScript',
  [string]$SandboxRoot = '',
  [int]$MemoryLimitMb = 512,
  [int]$MaxChildProcesses = 0,
  [string[]]$AllowedDirectories = @(),
  [switch]$AllowNetwork,
  [switch]$EnableScripts,
  [string]$ScriptSigningKeyId = 'scada-server-script',
  [switch]$SkipFirewallRule
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ScadaService.Common.ps1')
Assert-Admin
if ($MemoryLimitMb -lt 128 -or $MemoryLimitMb -gt 2048) { throw 'MemoryLimitMb 必须在 128～2048 之间' }
if ($MaxChildProcesses -lt 0 -or $MaxChildProcesses -gt 16) { throw 'MaxChildProcesses 必须在 0～16 之间' }

$installRootFull = [IO.Path]::GetFullPath($InstallRoot)
$dataRootFull = [IO.Path]::GetFullPath($DataPath)
if ([string]::IsNullOrWhiteSpace($SandboxRoot)) { $SandboxRoot = Join-Path $env:ProgramData 'Scada\ScriptSandbox' }
$sandboxFull = [IO.Path]::GetFullPath($SandboxRoot)
$separator = [IO.Path]::DirectorySeparatorChar
if ($sandboxFull.Equals($dataRootFull, [StringComparison]::OrdinalIgnoreCase) -or
    $sandboxFull.StartsWith($dataRootFull.TrimEnd($separator) + $separator, [StringComparison]::OrdinalIgnoreCase) -or
    $dataRootFull.StartsWith($sandboxFull.TrimEnd($separator) + $separator, [StringComparison]::OrdinalIgnoreCase)) {
  throw '脚本沙箱目录必须与 Server 数据目录完全隔离，不能互为父子目录'
}
$work = Join-Path $sandboxFull 'work'
$cache = Join-Path $sandboxFull 'cache'
$logs = Join-Path $sandboxFull 'log'
$keys = Join-Path $sandboxFull 'keys'
$settingsPath = Join-Path $dataRootFull 'appsettings.Site.json'
if (-not (Test-Path -LiteralPath $settingsPath)) { throw "找不到站点配置 $settingsPath，请先安装 ScadaServer 服务" }

$serviceSid = "NT SERVICE\$ServiceName"
$scriptDirs = New-Object System.Collections.Generic.List[string]
foreach ($dir in @($work, $cache, $logs) + $AllowedDirectories) {
  if ([string]::IsNullOrWhiteSpace($dir)) { continue }
  $full = [IO.Path]::GetFullPath($dir)
  if (-not [IO.Path]::IsPathRooted($full) -or $full.TrimEnd($separator).Length -le 2) { throw "授权目录不能是磁盘根目录：$dir" }
  if ($full.Equals($dataRootFull, [StringComparison]::OrdinalIgnoreCase) -or
      $full.StartsWith($dataRootFull.TrimEnd($separator) + $separator, [StringComparison]::OrdinalIgnoreCase)) {
    throw "脚本授权目录不得位于 Server 数据目录内：$full"
  }
  if (-not ($scriptDirs | Where-Object { $_.Equals($full, [StringComparison]::OrdinalIgnoreCase) })) { $scriptDirs.Add($full) }
}

function Set-ProtectedDirectory([string]$Path, [string[]]$Principals) {
  if (-not (Test-Path -LiteralPath $Path)) { New-Item -ItemType Directory -Force -Path $Path | Out-Null }
  $grants = @($Principals | ForEach-Object { "${_}:(OI)(CI)M" })
  & icacls $Path /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' @grants | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "设置目录 ACL 失败：$Path" }
}

if ($PSCmdlet.ShouldProcess($sandboxFull, '创建脚本沙箱目录与独立账户')) {
  New-Item -ItemType Directory -Force -Path $sandboxFull, $work, $cache, $logs, $keys | Out-Null
  Set-ProtectedDirectory $sandboxFull @($serviceSid)
  foreach ($dir in $scriptDirs) {
    if (Test-Path -LiteralPath $dir -PathType Leaf) { throw "授权目录指向文件：$dir" }
    Set-ProtectedDirectory $dir @($serviceSid, $ScriptUser)
  }
  # 密钥目录只允许 SYSTEM/Administrators/服务账户读取，脚本账户无权读取私钥。
  & icacls $keys /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' "${serviceSid}:(OI)(CI)R" | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "设置签名密钥目录 ACL 失败：$keys" }

  $generatedPassword = 'S!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24)) + 'a1'
  $secure = ConvertTo-SecureString $generatedPassword -AsPlainText -Force
  if (Get-LocalUser -Name $ScriptUser -ErrorAction SilentlyContinue) {
    Set-LocalUser -Name $ScriptUser -Password $secure -PasswordNeverExpires $true -UserMayChangePassword $false
  } else {
    New-LocalUser -Name $ScriptUser -Password $secure -PasswordNeverExpires -UserMayNotChangePassword `
      -AccountNeverExpires -Description 'SCADA ScriptWorker low-privilege isolated account' | Out-Null
  }
  $admins = Get-LocalGroup -SID 'S-1-5-32-544'
  try { Remove-LocalGroupMember -Group $admins -Member $ScriptUser -ErrorAction Stop } catch [Microsoft.PowerShell.Commands.MemberNotFoundException] { } catch { }

  $privateKeyPath = Join-Path $keys 'script-signing-private.pem'
  if (-not (Test-Path -LiteralPath $privateKeyPath)) {
    $rsa = [Security.Cryptography.RSA]::Create(2048)
    try {
      [IO.File]::WriteAllText($privateKeyPath, $rsa.ExportPkcs8PrivateKeyPem())
      [IO.File]::WriteAllText((Join-Path $keys 'script-signing-public.pem'), $rsa.ExportSubjectPublicKeyInfoPem())
    } finally { $rsa.Dispose() }
  }
  & icacls $privateKeyPath /inheritance:r /grant:r 'SYSTEM:F' 'Administrators:F' "${serviceSid}:R" | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "设置脚本签名私钥 ACL 失败：$privateKeyPath" }

  $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json -AsHashtable
  if (-not ($settings.ContainsKey('Scada') -and $settings.Scada -is [System.Collections.IDictionary])) { $settings['Scada'] = @{} }
  if (-not ($settings.Scada.ContainsKey('CSharpScripts') -and $settings.Scada.CSharpScripts -is [System.Collections.IDictionary])) {
    $settings.Scada['CSharpScripts'] = @{}
  }
  $scripts = $settings.Scada.CSharpScripts
  $scripts['RequireRestrictedIdentity'] = $true
  $scripts['RunAsUser'] = $ScriptUser
  $scripts['RunAsPassword'] = $generatedPassword
  $scripts['RunAsDomain'] = $env:COMPUTERNAME
  $scripts['WorkingDirectoryRoot'] = $work
  $scripts['CacheDirectory'] = $cache
  $scripts['LogDirectory'] = $logs
  $scripts['AllowedDirectories'] = @($scriptDirs)
  $scripts['MaxChildProcesses'] = $MaxChildProcesses
  $scripts['MemoryLimitMb'] = $MemoryLimitMb
  $scripts['AllowNetwork'] = [bool]$AllowNetwork
  $scripts['RequireScriptSignature'] = $true
  $scripts['ScriptSigningPrivateKeyPath'] = $privateKeyPath
  $scripts['ScriptSigningKeyId'] = $ScriptSigningKeyId
  if (-not $scripts.ContainsKey('PolicyVersion') -or [string]::IsNullOrWhiteSpace([string]$scripts['PolicyVersion'])) {
    $scripts['PolicyVersion'] = 'windows-sandbox-1'
  }
  if ($EnableScripts) { $scripts['Enabled'] = $true }
  $settings | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $settingsPath -Encoding utf8
  Protect-DataDirectory -DataPath $dataRootFull -ServiceName $ServiceName

  if (-not $SkipFirewallRule) {
    Get-NetFirewallRule -DisplayName 'SCADA ScriptWorker*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    if ($AllowNetwork) {
      # 显式允许网络时移除阻断规则；编译期 ScriptPolicy 仍会拒绝 System.Net API。
    } else {
      $release = Get-CurrentRelease $installRootFull
      $candidates = @(
        (Join-Path $installRootFull 'current\ScriptWorker\Scada.ScriptWorker.exe'),
        (Join-Path $release 'ScriptWorker\Scada.ScriptWorker.exe')
      ) | ForEach-Object { [IO.Path]::GetFullPath($_) } | Select-Object -Unique
      $installed = 0
      foreach ($exe in $candidates) {
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
        $tag = Split-Path -Leaf (Split-Path -Parent (Split-Path -Parent $exe))
        foreach ($direction in @('Outbound', 'Inbound')) {
          New-NetFirewallRule -DisplayName "SCADA ScriptWorker $direction Deny - $tag" -Direction $direction `
            -Action Block -Program $exe -Profile Any -Enabled True | Out-Null
        }
        $installed++
      }
      if ($installed -eq 0) { throw '找不到 ScriptWorker\Scada.ScriptWorker.exe，无法建立按程序路径阻断的防火墙规则' }
    }
  }
}
Write-Host "已配置脚本隔离：账户 $ScriptUser；沙箱 $sandboxFull；网络$([bool]$AllowNetwork ? '允许（显式）' : '默认禁止')；签名必需"
