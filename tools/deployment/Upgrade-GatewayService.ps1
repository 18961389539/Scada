#Requires -Version 7.2
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string] $ProgramPath,
    [Parameter(Mandatory)][string] $ServiceName,
    [Parameter(Mandatory)][string] $VersionRoot,
    [switch] $NoStart,
    # 显式指定当前运行目录：SCM 查询受限或做预演时可省略服务查询。
    [string] $CurrentProgramPath = '',
    # 预演：完整生成快照与清单、算出要执行的切换命令，但不停止服务、不改 SCM。
    [switch] $Rehearse,
    [switch] $RequireSignature,
    [string] $PublicKeyPath = ''
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'GatewayService.Common.ps1')
Assert-GatewayWindows
if ($RequireSignature) {
    Test-ReleasePackage -PackagePath $ProgramPath -ExpectedProduct 'Scada.Gateway' `
        -RequiredFiles @('Scada.Gateway.Host.exe', 'Scada.Gateway.Host.dll', 'Scada.Gateway.Host.runtimeconfig.json') `
        -RequireSignature -PublicKeyPath $PublicKeyPath -RequireMetadata | Out-Null
}

$oldProgram = if ($CurrentProgramPath) { Get-GatewayDirectory $CurrentProgramPath } else { Get-GatewayServiceProgramPath $ServiceName }
$oldManifest = Read-GatewayInstallation $oldProgram
if ($oldManifest.serviceName -ne $ServiceName) { throw "服务 $ServiceName 的安装清单属于 $($oldManifest.serviceName)，拒绝跨服务升级。" }
$dataPath = $oldManifest.dataPath
try { $gatewayId = [int](Get-Content -LiteralPath $oldManifest.configPath -Raw | ConvertFrom-Json).GatewayAgent.GatewayId }
catch { throw '当前安装的网关配置无法读取身份，拒绝升级。' }

$newProgram = Get-GatewayDirectory $ProgramPath
if ($newProgram -eq $oldProgram) { throw '新发布目录与当前运行目录相同，没有可升级的内容。' }
Assert-GatewaySeparateDirectories $newProgram $dataPath
foreach ($file in @('Scada.Gateway.Host.exe', 'Scada.Gateway.Host.dll', 'Scada.Gateway.Host.runtimeconfig.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path $newProgram $file) -PathType Leaf)) { throw '新发布目录不完整，请先生成网关部署包。' }
}
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $newProgram 'Scada.Gateway.Host.dll')).Name -ne 'Scada.Gateway.Host') { throw '新发布目录中的网关程序集不匹配。' }
foreach ($name in @('gateway-installation.json', 'gateway-service.json')) {
    if (Test-Path -LiteralPath (Join-Path $newProgram $name)) { throw "新发布目录已含 $name，拒绝覆盖另一套安装。" }
}
$versionRoot = Get-GatewayDirectory $VersionRoot
Assert-GatewaySeparateDirectories $versionRoot $newProgram
Assert-GatewaySeparateDirectories $versionRoot $dataPath
# 升级前目标机兼容性预检：新版本程序在目标机器上校验"最后一次确认的配置"与驱动是否兼容。
# 不通过时直接拒绝：不停旧服务、不改 SCM、不留快照（旧程序与上次确认的配置、队列原样保留）。
$precheck = Invoke-GatewayUpgradePrecheck $newProgram $oldManifest.configPath

$snapshot = Join-Path (Join-Path $versionRoot $ServiceName) (Get-Date -Format 'yyyyMMdd-HHmmss')
$plan = [pscustomobject]@{
    ServiceName = $ServiceName; From = $oldProgram; To = $newProgram; Snapshot = $snapshot
    DataPath = $dataPath; GatewayId = $gatewayId; Start = -not $NoStart; Rehearse = [bool]$Rehearse
    Precheck = $precheck
    BinaryPath = (Get-GatewayBinaryPath $newProgram (Join-Path $newProgram 'gateway-service.json'))
}
if (-not $PSCmdlet.ShouldProcess("$ServiceName : $oldProgram -> $newProgram", '备份当前版本、切换服务启动路径并验证')) { return $plan }

if (-not $Rehearse) { Assert-GatewayAdministrator }
$serviceStopped = $false
try {
    # 先留快照再动机器：升级失败时能原路退回，而不是靠现场重新出包。
    Copy-GatewayDirectory $oldProgram $snapshot
    Write-GatewayNewFile (Join-Path $snapshot 'snapshot.json') (@{
        product = 'Scada.Gateway'; format = 1; serviceName = $ServiceName
        programPath = $oldProgram; dataPath = $dataPath; configPath = $oldManifest.configPath
        takenAt = (Get-Date).ToString('o'); fingerprint = (Get-GatewayPackageFingerprint $oldProgram)
    } | ConvertTo-Json -Depth 4)

    $newConfig = Join-Path $newProgram 'gateway-service.json'
    Copy-Item -LiteralPath $oldManifest.configPath -Destination $newConfig -Force
    Write-GatewayNewFile (Join-Path $newProgram 'gateway-installation.json') (@{
        product = 'Scada.Gateway'; format = 1; serviceName = $ServiceName
        programPath = $newProgram; dataPath = $dataPath; configPath = $newConfig
    } | ConvertTo-Json)

    if ($Rehearse) {
        Write-Host "预演完成：快照 $snapshot 已生成，新目录清单已写入，服务未改动。实际切换命令：sc config $ServiceName binPath= $($plan.BinaryPath)"
        return $plan
    }

    $serviceStopped = Stop-GatewayServiceIfRunning $ServiceName
    # 旧服务尚未真正退出（仍持有进程租约）时不切换，避免新旧两个实例并存；等不到就失败并自动回退。
    Wait-GatewayLeaseReleased $dataPath 60

    $sid = Get-GatewayServiceSid $ServiceName
    foreach ($item in @(Get-ChildItem -LiteralPath $newProgram -Force -Recurse)) { Set-GatewayAcl $item.FullName $sid $false -AdministratorsOwn }
    Set-GatewayAcl $newProgram $sid $false -AdministratorsOwn

    Set-GatewayServiceBinary $ServiceName $newProgram $newConfig
    if (-not $NoStart) {
        $switchedAt = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        Start-GatewayServiceAndWait $ServiceName
        # 只认切换之后新进程写出的状态（updatedTs/startedTs 不早于切换时间且进程活着），旧 status.json 不算数。
        Wait-GatewayStatus $dataPath $gatewayId 45 $switchedAt | Out-Null
    }
    $plan
} catch {
    $failure = $_.Exception.Message
    $rollbackError = $null
    $recovered = $false
    try {
        if ($serviceStopped) { Wait-GatewayLeaseReleased $dataPath 30 }
        Set-GatewayServiceBinary $ServiceName $oldProgram $oldManifest.configPath
        if (-not $NoStart) {
            $restoredAt = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            Start-GatewayServiceAndWait $ServiceName
            Wait-GatewayStatus $dataPath $gatewayId 45 $restoredAt | Out-Null
        }
        $recovered = $true
    } catch { $rollbackError = $_.Exception.Message }

    if ($recovered) { throw "升级失败并已自动回退到 $oldProgram：$failure" }
    throw "升级失败且自动回退未成功。原错误：$failure；回退错误：$rollbackError。请按快照 $snapshot 手工恢复；数据目录未改动：$dataPath"
}
