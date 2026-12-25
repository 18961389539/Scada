#requires -Version 7.2
# 桌面客户端部署公共函数：版本目录、计划任务、快捷方式与安装清单。
function Assert-Admin {
  $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
  if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw '需要管理员终端' }
}

function Set-CurrentRelease([string]$InstallRoot, [string]$Release) {
  $current = Join-Path $InstallRoot 'current'
  if (Test-Path $current) { (Get-Item $current).Delete() }
  New-Item -ItemType Junction -Path $current -Target $Release | Out-Null
}

function Get-CurrentRelease([string]$InstallRoot) {
  $current = Join-Path $InstallRoot 'current'
  if (-not (Test-Path $current)) { return $null }
  return (Get-Item $current).Target | Select-Object -First 1
}

function Stop-DesktopClient([string]$TaskName = 'ScadaDesktop') {
  $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
  if ($task) { try { Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue } catch { } }
  Get-Process -Name 'Scada.Desktop' -ErrorAction SilentlyContinue | ForEach-Object {
    try { $_.Kill($true); $_.WaitForExit(5000) } catch { }
  }
  Start-Sleep -Milliseconds 300
}

function Register-DesktopTask([string]$ExePath, [string]$TaskName, [string]$Scope) {
  $action = New-ScheduledTaskAction -Execute $ExePath -Argument '--supervise' -WorkingDirectory (Split-Path $ExePath)
  $settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -RestartCount 999 `
    -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable
  if ($Scope -eq 'AllUsers') {
    $trigger = New-ScheduledTaskTrigger -AtLogOn
    $principal = New-ScheduledTaskPrincipal -GroupId 'Users' -LogonType Group -RunLevel Limited
  } else {
    $user = "$env:USERDOMAIN\$env:USERNAME"
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
  }
  Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings `
    -Principal $principal -Force | Out-Null
}

function Remove-DesktopTask([string]$TaskName = 'ScadaDesktop') {
  $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
  if ($task) { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false }
}

function New-DesktopShortcut([string]$ShortcutPath, [string]$ExePath, [string]$WorkingDirectory) {
  $directory = Split-Path $ShortcutPath -Parent
  New-Item -ItemType Directory -Force -Path $directory | Out-Null
  $shell = New-Object -ComObject WScript.Shell
  $shortcut = $shell.CreateShortcut($ShortcutPath)
  $shortcut.TargetPath = $ExePath
  $shortcut.WorkingDirectory = $WorkingDirectory
  $shortcut.IconLocation = $ExePath
  $shortcut.Description = 'SCADA 桌面客户端'
  $shortcut.Save()
}

function Write-InstallManifest([string]$Directory, [string]$Version, [string]$Scope, [string]$InstallRoot, [bool]$ManagedAutostart) {
  New-Item -ItemType Directory -Force -Path $Directory | Out-Null
  $autostartState = if ($ManagedAutostart) { 'task' } else { 'none' }
  @{
    version = $Version
    scope = $Scope
    installRoot = $InstallRoot
    managedAutostart = $autostartState
  } | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $Directory 'install.json') -Encoding utf8
}

function Resolve-InstallRoot([string]$InstallRoot, [string]$Scope) {
  if ($InstallRoot) { return [System.IO.Path]::GetFullPath($InstallRoot) }
  if ($Scope -eq 'AllUsers') { return (Join-Path $env:ProgramFiles 'Scada Desktop') }
  return (Join-Path $env:LOCALAPPDATA 'Programs\Scada Desktop')
}

# 更新包校验：先核对发布者（product）和版本，再按清单逐个核对 SHA-256 与文件集合。
# 任何一项失败都抛错，由调用方保留 current 指向的可启动版本；解压/复制不完整与清单外文件同样拒绝。
function Test-DesktopPackage {
  param(
    [Parameter(Mandatory)][string]$PackagePath,
    [string]$ExpectedVersion = '',
    [string]$ExpectedProduct = 'Scada.Desktop',
    [string[]]$RequiredFiles = @('Scada.Desktop.exe', 'Microsoft.Web.WebView2.Core.dll', 'WebView2Loader.dll'),
    [switch]$RequireSignature,
    [string]$PublicKeyPath = ''
  )
  if (-not (Test-Path -LiteralPath $PackagePath -PathType Container)) {
    throw "更新包目录不存在：$PackagePath，已拒绝安装并保留当前可启动版本"
  }
  $root = (Resolve-Path -LiteralPath $PackagePath).Path.TrimEnd('\', '/')
  $manifestPath = Join-Path $root 'release-manifest.json'
  if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw '更新包缺少 release-manifest.json，无法核对发布者和版本，已拒绝安装并保留当前可启动版本'
  }
  try {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
  } catch {
    throw "更新包清单无法解析：$($_.Exception.Message)，已拒绝安装并保留当前可启动版本"
  }
  if ($manifest -isnot [System.Collections.IDictionary]) {
    throw '更新包清单格式不正确，已拒绝安装并保留当前可启动版本'
  }
  if ($manifest['format'] -ne 1) {
    throw "更新包清单格式不受支持（format=$($manifest['format'])），已拒绝安装并保留当前可启动版本"
  }
  $product = [string]$manifest['product']
  if ($product -cne $ExpectedProduct) {
    throw "更新包发布者不匹配：期望 $ExpectedProduct，实际 $product，已拒绝安装并保留当前可启动版本"
  }
  $version = [string]$manifest['version']
  if ([string]::IsNullOrWhiteSpace($version)) {
    throw '更新包清单缺少版本号，已拒绝安装并保留当前可启动版本'
  }
  if ($ExpectedVersion -and $version -ne $ExpectedVersion.Trim()) {
    throw "更新包版本不匹配：清单版本 $version，指定安装版本 $ExpectedVersion，已拒绝安装并保留当前可启动版本"
  }
  if ([string]$manifest['algorithm'] -ne 'SHA256') {
    throw "更新包清单算法不受支持（$($manifest['algorithm'])），已拒绝安装并保留当前可启动版本"
  }
  $files = $manifest['files']
  if ($files -isnot [System.Collections.IDictionary] -or $files.Count -eq 0) {
    throw '更新包清单缺少文件列表，已拒绝安装并保留当前可启动版本'
  }
  foreach ($required in $RequiredFiles) {
    if (-not $files.Contains($required)) {
      throw "更新包清单缺少必需文件 $required，已拒绝安装并保留当前可启动版本"
    }
  }
  $signaturePath = Join-Path $root 'release-manifest.sig'
  if ($RequireSignature) {
    if ([string]::IsNullOrWhiteSpace($PublicKeyPath) -or -not (Test-Path -LiteralPath $PublicKeyPath -PathType Leaf)) {
      throw '已要求发布者签名校验，但未提供可读的公钥文件，已拒绝安装并保留当前可启动版本'
    }
    if (-not (Test-Path -LiteralPath $signaturePath -PathType Leaf)) {
      throw '更新包缺少 release-manifest.sig，无法验证发布者真实性，已拒绝安装并保留当前可启动版本'
    }
    try {
      $rsa = [System.Security.Cryptography.RSA]::Create()
      try {
        $rsa.ImportFromPem((Get-Content -LiteralPath $PublicKeyPath -Raw -Encoding utf8))
        $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
        $signatureBytes = [Convert]::FromBase64String(((Get-Content -LiteralPath $signaturePath -Raw -Encoding ascii) -replace '\s+', ''))
        $valid = $rsa.VerifyData($manifestBytes, $signatureBytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
      } finally { $rsa.Dispose() }
    } catch {
      throw "更新包签名校验异常：$($_.Exception.Message)，已拒绝安装并保留当前可启动版本"
    }
    if (-not $valid) {
      throw '更新包发布者签名不匹配（清单被替换或签名密钥不一致），已拒绝安装并保留当前可启动版本'
    }
  }
  $listed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
  foreach ($rel in $files.Keys) {
    $normalized = ([string]$rel).Replace('\', '/')
    if ([string]::IsNullOrWhiteSpace($normalized) -or $normalized.StartsWith('/') -or $normalized -match '(^|/)\.\.(/|$)' -or $normalized -match '^[A-Za-z]:') {
      throw "更新包清单包含非法路径 $rel，已拒绝安装并保留当前可启动版本"
    }
    if ($normalized -eq 'release-manifest.json') {
      throw '更新包清单不应包含 release-manifest.json 自身，已拒绝安装并保留当前可启动版本'
    }
    $full = [System.IO.Path]::GetFullPath((Join-Path $root $normalized))
    if (-not $full.StartsWith($root + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
      throw "更新包清单路径越界：$rel，已拒绝安装并保留当前可启动版本"
    }
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
      throw "更新包缺少文件 $normalized，已拒绝安装并保留当前可启动版本"
    }
    $actual = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
    $expected = ([string]$files[$rel]).Trim().ToLowerInvariant()
    if ($actual -ne $expected) {
      throw "更新包文件 $normalized 校验和不匹配（可能被篡改或复制不完整），已拒绝安装并保留当前可启动版本"
    }
    [void]$listed.Add($normalized)
  }
  $reparse = [System.IO.FileAttributes]::ReparsePoint
  foreach ($item in Get-ChildItem -LiteralPath $root -Recurse -Force) {
    if ($item.Attributes -band $reparse) {
      throw "更新包不允许包含链接：$($item.FullName)，已拒绝安装并保留当前可启动版本"
    }
    if ($item.PSIsContainer) { continue }
    $relative = [System.IO.Path]::GetRelativePath($root, $item.FullName).Replace('\', '/')
    if ($relative -eq 'release-manifest.json') { continue }
    if ($relative -eq 'release-manifest.sig') { continue }
    if ($relative -eq 'SHA256SUMS.txt') { continue }
    if ($relative -eq 'checksums.txt') { continue }
    if (-not $listed.Contains($relative)) {
      throw "更新包包含清单外文件 $relative，已拒绝安装并保留当前可启动版本"
    }
  }
  return $manifest
}

# 离线升级后确认新版本确实驻留：按可执行文件路径核对新版本进程，而不是只看同名进程数量。
function Test-DesktopReleaseRunning {
  param(
    [Parameter(Mandatory)][string]$InstallRoot,
    [Parameter(Mandatory)][string]$Version,
    [int]$Seconds = 8
  )
  $releaseExe = [System.IO.Path]::GetFullPath((Join-Path $InstallRoot "releases\$Version\Scada.Desktop.exe"))
  $currentExe = [System.IO.Path]::GetFullPath((Join-Path $InstallRoot 'current\Scada.Desktop.exe'))
  $deadline = (Get-Date).AddSeconds([Math]::Max(1, $Seconds))
  do {
    try {
      $rows = Get-CimInstance Win32_Process -Filter "Name='Scada.Desktop.exe'" -ErrorAction Stop
      foreach ($row in $rows) {
        if (-not $row.ExecutablePath) { continue }
        try { $path = [System.IO.Path]::GetFullPath([string]$row.ExecutablePath) } catch { continue }
        if ($path.Equals($releaseExe, [StringComparison]::OrdinalIgnoreCase) -or $path.Equals($currentExe, [StringComparison]::OrdinalIgnoreCase)) {
          return $true
        }
      }
    } catch { }
    Start-Sleep -Milliseconds 500
  } while ((Get-Date) -lt $deadline)
  return $false
}
