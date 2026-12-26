<#
.SYNOPSIS
    采集并冻结正式长稳固定测试机的 CPU、内存、磁盘、操作系统、网络与工具链条件。

.DESCRIPTION
    -Mode probe  : 只采集当前机器并写出探测报告，不修改 docs/quality/endurance/machine-freeze.json。
    -Mode freeze : 在当前机器写出正式冻结文件（仅允许在专用 scada-endurance runner 上执行）。
    -Mode verify : 重新采集并与已冻结文件比对，环境漂移时返回非零退出码。

    输出包含 commit、机器环境指纹与发布包 SHA-256，供正式长稳报告与 Release 门禁核对。
    本脚本不伪造任何字段：不可获取的项写 null 并在 missingFields 中列出。

.EXAMPLE
    pwsh tools/ci/collect-machine-freeze.ps1 -Mode probe -Output TestResults/machine-probe.json
    pwsh tools/ci/collect-machine-freeze.ps1 -Mode freeze -Commit <sha> -Package 'dist/scada-server-linux-x64-1.0.0.zip'
    pwsh tools/ci/collect-machine-freeze.ps1 -Mode verify
#>
[CmdletBinding()]
param(
    [ValidateSet('probe', 'freeze', 'verify')]
    [string]$Mode = 'probe',

    [string]$Output = 'docs/quality/endurance/machine-freeze.json',

    [string]$Commit = '',

    [string[]]$Package = @(),

    [string]$RunnerLabels = 'self-hosted,windows,scada-endurance',

    [switch]$BackgroundLoadSuppressed,

    [switch]$AllowNonDedicated
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path

function Get-CommandOutput([string]$Exe, [string[]]$CommandArgs) {
    try {
        $out = & $Exe @CommandArgs 2>$null
        if ($LASTEXITCODE -ne 0) { return $null }
        return ($out | ForEach-Object { "$_" }) -join "`n"
    } catch {
        return $null
    }
}

function Get-Sha256([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "发布包不存在：$Path"
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-CimSafe([string]$Class, [string[]]$Properties = @()) {
    try {
        if ($Properties.Count -gt 0) {
            return @(Get-CimInstance -ClassName $Class -Property $Properties -ErrorAction Stop)
        }
        return @(Get-CimInstance -ClassName $Class -ErrorAction Stop)
    } catch {
        return @()
    }
}

function Get-MachineConfig {
    $missing = [System.Collections.Generic.List[string]]::new()

    $os = Get-CimSafe 'Win32_OperatingSystem' @('Caption', 'Version', 'BuildNumber', 'OSArchitecture', 'TotalVisibleMemorySize', 'FreePhysicalMemory')
    $cs = Get-CimSafe 'Win32_ComputerSystem' @('Name', 'TotalPhysicalMemory', 'Manufacturer', 'Model')
    $cpu = Get-CimSafe 'Win32_Processor' @('Name', 'NumberOfCores', 'NumberOfLogicalProcessors', 'ProcessorId')
    $disks = Get-CimSafe 'Win32_DiskDrive' @('Model', 'MediaType', 'Size', 'InterfaceType')
    $logical = Get-CimSafe 'Win32_LogicalDisk' @('DeviceID', 'DriveType', 'Size', 'FreeSpace')
    $adapters = Get-CimSafe 'Win32_NetworkAdapter' @('Name', 'MACAddress', 'Speed', 'NetEnabled', 'AdapterType')

    $hostName = if ($cs.Count -gt 0 -and $cs[0].Name) { [string]$cs[0].Name } else { $env:COMPUTERNAME }
    $osCaption = if ($os.Count -gt 0) { [string]$os[0].Caption } else { $null }
    $osVersion = if ($os.Count -gt 0) { [string]$os[0].Version } else { [string][Environment]::OSVersion.Version }
    $osBuild = if ($os.Count -gt 0) { [string]$os[0].BuildNumber } else { $null }
    $osArch = if ($os.Count -gt 0) { [string]$os[0].OSArchitecture } else { [string][Environment]::Is64BitOperatingSystem }

    if (-not $osCaption) { $missing.Add('osCaption') }
    if (-not $osBuild) { $missing.Add('osBuildNumber') }

    $cpuModel = if ($cpu.Count -gt 0) { [string]$cpu[0].Name } else { $null }
    $physicalCores = if ($cpu.Count -gt 0 -and $cpu[0].NumberOfCores) { [int]$cpu[0].NumberOfCores } else { $null }
    $logicalCores = if ($cpu.Count -gt 0 -and $cpu[0].NumberOfLogicalProcessors) { [int]$cpu[0].NumberOfLogicalProcessors } else { [int][Environment]::ProcessorCount }
    if (-not $cpuModel) { $missing.Add('cpuModel') }
    if ($null -eq $physicalCores) { $missing.Add('physicalCores') }

    $memoryBytes = if ($cs.Count -gt 0 -and $cs[0].TotalPhysicalMemory) { [long]$cs[0].TotalPhysicalMemory } else { $null }
    if ($null -eq $memoryBytes) { $missing.Add('memoryBytes') }

    $diskList = @()
    foreach ($d in $disks) {
        if (-not $d.Model) { continue }
        $diskList += [ordered]@{
            model         = [string]$d.Model
            mediaType     = [string]$d.MediaType
            interfaceType = [string]$d.InterfaceType
            sizeBytes     = if ($d.Size) { [long]$d.Size } else { $null }
        }
    }
    $volumeList = @()
    foreach ($v in $logical) {
        if ([int]$v.DriveType -ne 3) { continue }
        $volumeList += [ordered]@{
            deviceId     = [string]$v.DeviceID
            sizeBytes    = if ($v.Size) { [long]$v.Size } else { $null }
            freeBytes    = if ($v.FreeSpace) { [long]$v.FreeSpace } else { $null }
        }
    }
    if ($diskList.Count -eq 0) { $missing.Add('disks') }
    if ($volumeList.Count -eq 0) { $missing.Add('volumes') }

    $network = @()
    foreach ($a in $adapters) {
        if (-not $a.Name -or -not $a.NetEnabled) { continue }
        $network += [ordered]@{
            name       = [string]$a.Name
            macAddress = [string]$a.MACAddress
            speedBits  = if ($a.Speed) { [long]$a.Speed } else { $null }
            adapterType = [string]$a.AdapterType
        }
    }
    if ($network.Count -eq 0) { $missing.Add('networkAdapters') }

    $tz = $null
    try { $tz = Get-TimeZone -ErrorAction Stop; } catch { }
    $timezone = if ($tz) { [ordered]@{ id = [string]$tz.Id; baseUtcOffsetMinutes = [int]$tz.BaseUtcOffset.TotalMinutes } } else { $null }
    if (-not $timezone) { $missing.Add('timezone') }

    $powerPlan = Get-CommandOutput 'powercfg' @('/getactivescheme')
    if (-not $powerPlan) { $missing.Add('powerPlan') }

    $dotnetSdks = Get-CommandOutput 'dotnet' @('--list-sdks')
    $nodeVersion = Get-CommandOutput 'node' @('--version')
    $pwshVersion = if ($PSVersionTable.PSVersion) { [string]$PSVersionTable.PSVersion } else { $null }
    if (-not $dotnetSdks) { $missing.Add('dotnetSdks') }
    if (-not $nodeVersion) { $missing.Add('nodeVersion') }

    [ordered]@{
        hostName             = $hostName
        osCaption            = $osCaption
        osVersion            = $osVersion
        osBuildNumber        = $osBuild
        osArchitecture       = $osArch
        cpuModel             = $cpuModel
        physicalCores        = $physicalCores
        logicalCores         = $logicalCores
        memoryBytes          = $memoryBytes
        disks                = $diskList
        volumes              = $volumeList
        networkAdapters      = $network
        timezone             = $timezone
        powerPlan            = $powerPlan
        dotnetSdks           = $dotnetSdks
        nodeVersion          = $nodeVersion
        pwshVersion          = $pwshVersion
        backgroundLoadPolicy = if ($BackgroundLoadSuppressed) { 'suppressed' } else { 'pending-manual-confirmation' }
        missingFields        = @($missing.ToArray())
    }
}

function Get-EnvironmentFingerprint([object]$Config) {
    # 排除磁盘剩余空间等随运行变化的字段，仅对固定环境条件计算指纹。
    $stable = [ordered]@{
        hostName       = $Config.hostName
        osCaption      = $Config.osCaption
        osVersion      = $Config.osVersion
        osBuildNumber  = $Config.osBuildNumber
        osArchitecture = $Config.osArchitecture
        cpuModel       = $Config.cpuModel
        physicalCores  = $Config.physicalCores
        logicalCores   = $Config.logicalCores
        memoryBytes    = $Config.memoryBytes
        disks          = @($Config.disks | ForEach-Object { [ordered]@{ model = $_.model; mediaType = $_.mediaType; interfaceType = $_.interfaceType; sizeBytes = $_.sizeBytes } })
        volumes        = @($Config.volumes | ForEach-Object { [ordered]@{ deviceId = $_.deviceId; sizeBytes = $_.sizeBytes } })
        networkAdapters = @($Config.networkAdapters | ForEach-Object { [ordered]@{ name = $_.name; macAddress = $_.macAddress; adapterType = $_.adapterType } })
        timezone       = $Config.timezone
        powerPlan      = $Config.powerPlan
        dotnetSdks     = $Config.dotnetSdks
        nodeVersion    = $Config.nodeVersion
        pwshVersion    = $Config.pwshVersion
        backgroundLoadPolicy = $Config.backgroundLoadPolicy
    }
    $canonical = $stable | ConvertTo-Json -Depth 12 -Compress
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($canonical)
    return (Get-FileHash -InputStream ([System.IO.MemoryStream]::new($bytes)) -Algorithm SHA256).Hash.ToLowerInvariant()
}

$config = Get-MachineConfig
$fingerprint = Get-EnvironmentFingerprint $config
if (-not $Commit) {
    $Commit = (git -C $repoRoot rev-parse HEAD 2>$null)
    if ($LASTEXITCODE -ne 0) { $Commit = '' }
}

$packageHashes = [ordered]@{}
foreach ($p in $Package) {
    $resolved = if ([System.IO.Path]::IsPathRooted($p)) { $p } else { Join-Path $repoRoot $p }
    $packageHashes[$p] = Get-Sha256 $resolved
}

$record = [ordered]@{
    schemaVersion        = 1
    frozenAt             = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    status               = if ($Mode -eq 'freeze') { 'frozen' } else { 'probe' }
    commit               = [string]$Commit
    runnerLabels         = $RunnerLabels
    environmentFingerprint = $fingerprint
    packageSha256        = $packageHashes
    machineConfig        = $config
    note                 = if ($Mode -eq 'freeze') {
        '专用固定测试机环境冻结；正式长稳 run-report.machineConfig 必须与本文件一致。'
    } else {
        '环境探测报告，仅用于链路验证，不作为正式固定机冻结证据。'
    }
}

if ($Mode -eq 'verify') {
    $target = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $repoRoot $Output }
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
        throw "固定机冻结文件不存在：$target"
    }
    $frozen = Get-Content -LiteralPath $target -Raw -Encoding utf8 | ConvertFrom-Json
    $drift = @()
    if ($frozen.environmentFingerprint -ne $fingerprint) {
        $drift += "环境指纹漂移：冻结 $($frozen.environmentFingerprint) / 当前 $fingerprint"
    }
    foreach ($key in @('hostName', 'cpuModel', 'physicalCores', 'logicalCores', 'memoryBytes', 'osCaption', 'osBuildNumber', 'dotnetSdks')) {
        if ("$($frozen.machineConfig.$key)" -ne "$($config[$key])") {
            $drift += "$key 漂移：冻结 $($frozen.machineConfig.$key) / 当前 $($config[$key])"
        }
    }
    if ($drift.Count -gt 0) {
        Write-Host '[machine-freeze] 校验失败：'
        $drift | ForEach-Object { Write-Host "  - $_" }
        exit 1
    }
    Write-Host "[machine-freeze] 通过：环境与 $target 一致（$fingerprint）"
    exit 0
}

if ($Mode -eq 'freeze' -and -not $AllowNonDedicated) {
    $labels = ($RunnerLabels -split ',' | ForEach-Object { $_.Trim() })
    if ($labels -notcontains 'scada-endurance') {
        throw '固定机冻结必须包含 scada-endurance 标签；如仅做探测请使用 -Mode probe'
    }
    if (-not $Commit) { throw '固定机冻结必须记录 commit；请使用 -Commit <sha>' }
    if ($config.missingFields.Count -gt 0) {
        throw "固定机环境采集缺失字段：$($config.missingFields -join ', ')"
    }
    if ($config.backgroundLoadPolicy -ne 'suppressed') {
        throw '固定机必须先冻结后台负载策略（关闭自动更新/杀毒扫描/电源节能）并将 backgroundLoadPolicy 置为 suppressed'
    }
}

$target = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $repoRoot $Output }
$parent = Split-Path -Parent $target
if (-not (Test-Path -LiteralPath $parent)) {
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
}
$json = $record | ConvertTo-Json -Depth 15
[System.IO.File]::WriteAllText($target, "$json`n", [System.Text.UTF8Encoding]::new($false))
Write-Host "[machine-freeze] 已写出 $Mode 记录：$target"
Write-Host "[machine-freeze] 环境指纹：$fingerprint；commit：$Commit；发布包数：$($packageHashes.Count)；缺失字段：$($config.missingFields.Count)"
