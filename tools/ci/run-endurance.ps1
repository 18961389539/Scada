#Requires -Version 7.0
<#
.SYNOPSIS
    运行 Scada.Endurance.Tests 的指定规模档位（regression / small / medium / large），
    并为 large（168h）提供脱离工作流作业生命周期的持久化测试进程。

.DESCRIPTION
    评审项 16 / 修复项 06：不同档位采用不同执行策略：
      - regression：提交检查冒烟档（秒级，非正式验收）；
      - small（8h）/ medium（72h）：由工作流作业在满足实际时长的 timeout 内同步执行（-Mode run）；
      - large（168h）：工作流作业只负责发起（-Mode start），实际测试在独立测试机上以持久化进程执行，
        作业结束或超时不会终止测试；通过 -Mode status 查询状态、-Mode collect 收集结果。
    持久化运行每 5 分钟追加一次运行指标（metrics/metrics.jsonl），每小时生成一份阶段报告
    （phases/phase-NNN.md），并在意外中断时保留已产生的数据、将状态标记为 interrupted：
    正式 168 小时测试中断后必须重新发起完整连续窗口。
    只要覆盖运行时长或故障循环次数（调试运行），验收分类即为“调试运行（非正式验收）”，
    不得显示为正式验收通过。

.PARAMETER Mode
    run（默认，同步执行，仅 regression/small/medium）/ start（发起持久化运行）/ status（查询状态）/
    collect（收集结果与阶段报告）/ worker（内部使用，由 start 拉起）。

.PARAMETER Scale
    regression / small / medium / large。小型 8h、中型 72h、大型 168h。

.PARAMETER DurationSeconds
    覆盖连续运行时长（秒）；0 表示使用档位标准时长。只用于本地调试，非 0 即标记为调试运行（非正式验收）。

.PARAMETER FaultCycles
    覆盖故障注入循环次数；0 表示使用档位默认值。非 0 即标记为调试运行（非正式验收）。

.PARAMETER Project
    长时测试项目名，默认 Scada.Endurance.Tests。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER ReportDir
    同步运行时的报告输出目录；collect 模式的结果输出目录。留空时同步运行只输出控制台摘要。

.PARAMETER SkipBuild
    跳过构建，直接使用已有产物运行。

.PARAMETER StateRoot
    持久化运行状态根目录，默认 %ProgramData%\Scada\endurance（或环境变量 SCADA_ENDURANCE_STATE_ROOT）。

.PARAMETER RunId
    指定运行 ID（status/collect 留空表示最近一次运行；start 留空自动生成）。

.PARAMETER Commit
    提交版本（工作流传入 github.sha；留空时回退 GITHUB_SHA / git rev-parse HEAD / unknown）。

.EXAMPLE
    pwsh tools/ci/run-endurance.ps1 -Mode run -Scale regression
    pwsh tools/ci/run-endurance.ps1 -Mode run -Scale small -ReportDir TestResults/endurance -Commit abc123
    pwsh tools/ci/run-endurance.ps1 -Mode start -Scale large -Commit abc123
    pwsh tools/ci/run-endurance.ps1 -Mode status
    pwsh tools/ci/run-endurance.ps1 -Mode collect -ReportDir TestResults/endurance-collected
#>
[CmdletBinding()]
param(
    [ValidateSet('run', 'start', 'status', 'collect', 'worker')]
    [string]$Mode = 'run',
    [ValidateSet('regression', 'small', 'medium', 'large')]
    [string]$Scale = 'regression',
    [int]$DurationSeconds = 0,
    [int]$FaultCycles = 0,
    [string]$Project = 'Scada.Endurance.Tests',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$ReportDir = '',
    [switch]$SkipBuild,
    [string]$StateRoot = '',
    [string]$RunId = '',
    [string]$Commit = '',
    [int]$StartupTimeoutSeconds = 30,
    [int]$HeartbeatIntervalSeconds = 30,
    [int]$MetricsIntervalSeconds = 60,
    [int]$PhaseReportIntervalSeconds = 3600
)

$ErrorActionPreference = 'Stop'
$script:Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$script:PwshExe = try { (Get-Process -Id $PID).Path } catch { (Get-Command pwsh).Source }
$script:ScaleDurations = [ordered]@{
    regression = [TimeSpan]::FromSeconds(6)
    small = [TimeSpan]::FromHours(8)
    medium = [TimeSpan]::FromHours(72)
    large = [TimeSpan]::FromHours(168)
}
$script:ScaleNames = [ordered]@{
    regression = '回归冒烟'
    small = '小型'
    medium = '中型'
    large = '大型'
}

function ConvertTo-SingleQuoted {
    param([string]$Value)
    return "'" + ($Value -replace "'", "''") + "'"
}

function Write-TextAtomicFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Content
    )
    $dir = Split-Path -Parent $Path
    if ($dir) { [void][System.IO.Directory]::CreateDirectory($dir) }
    $tmp = "$Path.$PID.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($Content)
        $stream = [System.IO.FileStream]::new($tmp, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try {
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush($true)
        }
        finally {
            $stream.Dispose()
        }
        [System.IO.File]::Move($tmp, $Path, $true)
    }
    catch {
        try { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue } } catch { }
        throw
    }
}

function Write-JsonAtomic {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][AllowNull()]$Value
    )
    $json = $Value | ConvertTo-Json -Depth 12
    Write-TextAtomicFile -Path $Path -Content $json
}

function Read-JsonFile {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $raw = [System.IO.File]::ReadAllText($Path)
    if ([string]::IsNullOrWhiteSpace($raw)) { return $null }
    return $raw | ConvertFrom-Json -AsHashtable
}

function ConvertTo-UtcDateTime {
    param($Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [datetime]) { return $Value.ToUniversalTime() }
    $text = [string]$Value
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    try {
        return [datetime]::Parse($text, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
    }
    catch { return $null }
}

function Format-IsoTime {
    param($Value)
    if ($null -eq $Value) { return '' }
    if ($Value -is [datetime]) { return $Value.ToUniversalTime().ToString('o') }
    $text = [string]$Value
    if ([string]::IsNullOrWhiteSpace($text)) { return '' }
    $parsed = ConvertTo-UtcDateTime $Value
    if ($parsed) { return $parsed.ToString('o') }
    return $text
}

function Write-WorkerLine {
    param([string]$LogPath, [string]$Message)
    $line = "[{0}] {1}" -f (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss'), $Message
    Add-Content -LiteralPath $LogPath -Value $line -Encoding utf8
    Write-Host $line
}

function Get-BootTimeUtc {
    try {
        $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
        return $os.LastBootUpTime.ToUniversalTime()
    }
    catch {
        return (Get-Date).ToUniversalTime().AddMilliseconds(-[Environment]::TickCount64)
    }
}

function Get-MachineConfiguration {
    $os = $null; $cpu = $null; $disk = $null
    try { $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop } catch { }
    try { $cpu = Get-CimInstance -ClassName Win32_Processor -ErrorAction Stop | Select-Object -First 1 } catch { }
    try { $disk = Get-CimInstance -ClassName Win32_DiskDrive -ErrorAction Stop | Sort-Object Index | Select-Object -First 1 } catch { }
    $sdks = @()
    try { $sdks = @(& dotnet --list-sdks 2>$null) } catch { }
    $sdkVersion = if ($sdks.Count -gt 0) { (($sdks | Select-Object -Last 1) -split ' ')[0] } else { 'unknown' }
    $memoryGb = if ($os) { [math]::Round([double]$os.TotalVisibleMemorySize / 1048576d, 1) } else { 0 }
    $sysDrive = if ($env:SystemDrive) { $env:SystemDrive } else { 'C:' }
    $diskInfo = 'unknown'
    if ($disk) { $diskInfo = ("{0} {1} {2} GB" -f $disk.Model, $disk.MediaType, [math]::Round([double]$disk.Size / 1GB, 1)).Trim() }
    $driveSizeGb = 0; $driveFreeGb = 0
    try {
        $vol = Get-CimInstance -ClassName Win32_LogicalDisk -Filter "DeviceID='$sysDrive'" -ErrorAction Stop
        if ($vol) {
            $driveSizeGb = [math]::Round([double]$vol.Size / 1GB, 1)
            $driveFreeGb = [math]::Round([double]$vol.FreeSpace / 1GB, 1)
        }
    }
    catch { }
    $tz = ''
    try { $tz = (Get-TimeZone).Id } catch { }
    return [ordered]@{
        hostName = $env:COMPUTERNAME
        os = if ($os) { ("{0} {1} (Build {2})" -f $os.Caption, $os.Version, $os.BuildNumber).Trim() } else { [System.Runtime.InteropServices.RuntimeInformation]::OSDescription }
        cpu = if ($cpu) { ([string]$cpu.Name).Trim() } else { $env:PROCESSOR_IDENTIFIER }
        physicalCores = if ($cpu) { [int]$cpu.NumberOfCores } else { 0 }
        logicalProcessors = [int][Environment]::ProcessorCount
        memoryGb = $memoryGb
        systemDrive = $sysDrive
        systemDisk = $diskInfo
        systemDriveSizeGb = $driveSizeGb
        systemDriveFreeGb = $driveFreeGb
        dotnetSdk = $sdkVersion
        dotnetSdks = ($sdks -join '; ')
        powerShell = $PSVersionTable.PSVersion.ToString()
        timeZone = $tz
        bootTimeUtc = (Get-BootTimeUtc).ToString('o')
    }
}

function Format-MachineConfig {
    param([hashtable]$Config)
    if (-not $Config) { return 'unknown' }
    return ("{0} | {1} | CPU: {2} | {3} 物理核 / {4} 逻辑处理器 | 内存 {5} GB | 系统盘 {6} {7} GB（剩余 {8} GB） | .NET SDK {9}" -f `
            $Config.hostName, $Config.os, $Config.cpu, $Config.physicalCores, $Config.logicalProcessors, `
            $Config.memoryGb, $Config.systemDisk, $Config.systemDriveSizeGb, $Config.systemDriveFreeGb, $Config.dotnetSdk)
}

function Get-CommitHash {
    param([string]$Requested)
    if ($Requested) { return $Requested.Trim() }
    if ($env:SCADA_ENDURANCE_COMMIT) { return $env:SCADA_ENDURANCE_COMMIT.Trim() }
    if ($env:GITHUB_SHA) { return $env:GITHUB_SHA.Trim() }
    try {
        $output = & git -C $script:Root rev-parse HEAD 2>$null
        if ($LASTEXITCODE -eq 0 -and $output) { return ([string]$output).Trim() }
    }
    catch { }
    return 'unknown'
}

function Get-RunClassification {
    param(
        [string]$ScaleName,
        [int]$DurationOverride,
        [int]$FaultOverride,
        [string]$ProjectName = 'Scada.Endurance.Tests'
    )
    $officialScale = ($ScaleName -in @('small', 'medium', 'large')) -and ($ProjectName -eq 'Scada.Endurance.Tests')
    $durationOverridden = $DurationOverride -gt 0
    $faultOverridden = $FaultOverride -gt 0
    if (-not $officialScale) { $mode = 'regression' }
    elseif ($durationOverridden -or $faultOverridden) { $mode = 'debug' }
    else { $mode = 'official' }
    $label = switch ($mode) {
        'official' { '正式验收' }
        'debug' { '调试运行（非正式验收）' }
        default { '回归冒烟（非正式验收）' }
    }
    $parts = @()
    if ($durationOverridden -and $officialScale) {
        $std = $script:ScaleDurations[$ScaleName]
        $parts += ("运行时长覆盖为 {0}s（档位标准 {1}h={2}s）" -f $DurationOverride, [math]::Round($std.TotalHours, 0), $std.TotalSeconds)
    }
    if ($faultOverridden -and $officialScale) { $parts += ("故障注入循环覆盖为 {0} 次" -f $FaultOverride) }
    return [ordered]@{
        officialScale = $officialScale
        durationOverridden = $durationOverridden
        faultCyclesOverridden = $faultOverridden
        mode = $mode
        label = $label
        official = ($mode -eq 'official')
        overrideSummary = ($parts -join '；')
    }
}

function Resolve-StateRoot {
    param([string]$Value)
    if ($Value) { return [System.IO.Path]::GetFullPath($Value) }
    if ($env:SCADA_ENDURANCE_STATE_ROOT) { return [System.IO.Path]::GetFullPath($env:SCADA_ENDURANCE_STATE_ROOT) }
    $base = [Environment]::GetFolderPath('CommonApplicationData')
    if ([string]::IsNullOrWhiteSpace($base)) { $base = [System.IO.Path]::GetTempPath() }
    return [System.IO.Path]::GetFullPath((Join-Path $base 'Scada\endurance'))
}

function Get-RunDir {
    param([string]$StateRootValue, [string]$RunKey)
    return (Join-Path (Join-Path $StateRootValue 'runs') $RunKey)
}

function Get-LatestRunId {
    param([string]$StateRootValue)
    $latest = Read-JsonFile (Join-Path $StateRootValue 'latest.json')
    if ($latest -and $latest.runId) { return [string]$latest.runId }
    $runsDir = Join-Path $StateRootValue 'runs'
    if (Test-Path -LiteralPath $runsDir) {
        $dir = Get-ChildItem -LiteralPath $runsDir -Directory | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if ($dir) { return $dir.Name }
    }
    throw "未找到任何长时测试运行记录（状态目录：$StateRootValue）。请先通过 -Mode start 或 -Mode run 发起测试。"
}

function Test-ProcessAlive {
    param([int]$ProcessId)
    if (-not $ProcessId -or $ProcessId -le 0) { return $false }
    try {
        $p = Get-Process -Id $ProcessId -ErrorAction Stop
        return (-not $p.HasExited)
    }
    catch { return $false }
}

function Update-RunInterruptionIfNeeded {
    param([string]$StateRootValue, [string]$RunKey, [hashtable]$RunMeta, [hashtable]$RunState)
    if ($RunState.status -notin @('starting', 'running')) { return $false }
    $now = (Get-Date).ToUniversalTime()
    $reason = $null
    $workerPid = if ($RunState.ContainsKey('workerPid')) { [int]$RunState.workerPid } else { 0 }
    # 1) 测试机重启检测：当前启动时间晚于运行开始时记录的启动时间
    $bootNow = Get-BootTimeUtc
    $bootAtStart = [datetime]::MinValue
    if ($RunState.ContainsKey('bootTimeUtc') -and $RunState.bootTimeUtc) {
        $parsedBoot = ConvertTo-UtcDateTime $RunState.bootTimeUtc
        if ($parsedBoot) { $bootAtStart = $parsedBoot }
    }
    if ($bootAtStart -ne [datetime]::MinValue -and $bootNow -gt $bootAtStart.AddSeconds(10)) {
        $reason = "测试机重启（运行开始时启动时间 $($bootAtStart.ToString('o'))，当前启动时间 $($bootNow.ToString('o'))）"
    }
    # 2) 尚未登记 worker 的启动阶段给予宽限，避免与刚发起的 start 竞态
    if (-not $reason -and $RunState.status -eq 'starting' -and $workerPid -le 0) {
        $startedAt = $now
        if ($RunState.startedAtUtc) {
            $parsedStart = ConvertTo-UtcDateTime $RunState.startedAtUtc
            if ($parsedStart) { $startedAt = $parsedStart }
        }
        $grace = [math]::Max(60, $StartupTimeoutSeconds * 2)
        if (($now - $startedAt).TotalSeconds -le $grace) { return $false }
        $reason = "工作进程未在启动宽限期（${grace}s）内登记"
    }
    # 3) 工作进程不存在
    if (-not $reason -and $workerPid -gt 0 -and -not (Test-ProcessAlive $workerPid)) {
        $reason = "工作进程已不存在（workerPid=$workerPid），疑似异常中断或测试机重启"
    }
    # 4) 心跳超时（工作进程仍在但长时间未更新状态）
    if (-not $reason) {
        $heartbeat = $now
        if ($RunState.heartbeatAtUtc) {
            $parsedHeartbeat = ConvertTo-UtcDateTime $RunState.heartbeatAtUtc
            if ($parsedHeartbeat) { $heartbeat = $parsedHeartbeat }
        }
        $age = ($now - $heartbeat).TotalSeconds
        $limit = [math]::Max(180, $HeartbeatIntervalSeconds * 6)
        if ($age -gt $limit) { $reason = "心跳超时（最后心跳 $($heartbeat.ToString('o'))，距今 $([math]::Round($age))s）" }
    }
    if (-not $reason) { return $false }

    $RunState.status = 'interrupted'
    $RunState.stage = 'interrupted'
    $RunState.interruptionReason = $reason
    $RunState.interruptedAtUtc = $now.ToString('o')
    $RunState.finishedAtUtc = $now.ToString('o')
    $RunState.updatedAtUtc = $now.ToString('o')
    if ($RunState.testingStartedAtUtc) {
        $testingStartTime = ConvertTo-UtcDateTime $RunState.testingStartedAtUtc
        if ($testingStartTime) {
            $interruptedElapsed = [math]::Max(0, ($now - $testingStartTime).TotalSeconds)
            if ($interruptedElapsed -gt [double]$RunState.elapsedSeconds) { $RunState.elapsedSeconds = [math]::Round($interruptedElapsed, 1) }
        }
    }
    $runDir = Get-RunDir $StateRootValue $RunKey
    Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $RunState
    # 保留 metrics/、phases/、reports/ 等全部已产生数据，仅补充中断状态与报告
    try {
        Write-RunReportFile -StateRoot $StateRootValue -RunKey $RunKey -RunMeta $RunMeta -RunState $RunState -Status 'interrupted'
    }
    catch { }
    return $true
}

function Get-RunConclusion {
    param([hashtable]$RunMeta, [string]$Status, [bool]$AllTestsPassed, [double]$ActualDurationSeconds)
    $official = [bool]$RunMeta.official
    $label = [string]$RunMeta.classification.label
    $standard = [double]$RunMeta.standardDurationSeconds
    if ($Status -eq 'interrupted') {
        if ($official) { return '正式验收未通过（运行中断，须重新执行完整连续窗口）' }
        return "$label·运行中断（已保留已产生的数据）"
    }
    if ($Status -eq 'running') {
        if ($official) { return '正式验收进行中（当前为阶段性快照，非最终结论）' }
        return "$label·运行中（阶段性快照，非最终结论）"
    }
    if (-not $official) {
        if ($Status -eq 'completed') { return "$label——仅验证功能/链路，不得作为正式验收结果" }
        return "$label·运行未通过"
    }
    if ($Status -eq 'completed' -and $AllTestsPassed -and $ActualDurationSeconds -ge ($standard - 0.5)) { return '正式验收通过' }
    return '正式验收未通过'
}

function Get-RunTestSummaries {
    param([string]$ReportsSourceDir)
    $summaries = @()
    if (-not $ReportsSourceDir -or -not (Test-Path -LiteralPath $ReportsSourceDir)) { return $summaries }
    foreach ($file in Get-ChildItem -LiteralPath $ReportsSourceDir -Filter '*.json' -File | Sort-Object Name) {
        if ($file.Name -like '*.progress.json' -or $file.Name -like 'run-report*') { continue }
        try {
            $r = Read-JsonFile $file.FullName
            if (-not $r -or -not $r.ContainsKey('TestName')) { continue }
            $gates = @($r.Gates)
            $failedGates = @($gates | Where-Object { -not [bool]$_.Passed } | ForEach-Object { [string]$_.Name })
            $reportConclusion = if ($r.ContainsKey('Conclusion')) { [string]$r.Conclusion } else { '' }
            $reportComplete = if ($r.ContainsKey('Complete')) { [bool]$r.Complete } else { -not [bool]$r.Interrupted }
            $passed = if ($reportConclusion) { ($reportConclusion -eq 'Passed' -and $reportComplete -and $failedGates.Count -eq 0) } else { ($failedGates.Count -eq 0 -and $reportComplete -and -not [bool]$r.Interrupted) }
            $summaries += [ordered]@{
                testName = [string]$r.TestName
                conclusion = $reportConclusion
                complete = $reportComplete
                durationSeconds = [double]$r.DurationSeconds
                plannedDurationSeconds = [double]$r.PlannedDurationSeconds
                officialAcceptance = [bool]$r.OfficialAcceptance
                acceptanceLabel = [string]$r.AcceptanceLabel
                interrupted = [bool]$r.Interrupted
                gatesTotal = $gates.Count
                gatesPassed = ($gates.Count - $failedGates.Count)
                passed = $passed
                failedGates = $failedGates
                cpuPercent = [double]$r.CpuPercent
                workingSetPeakBytes = [long]$r.WorkingSetPeakBytes
                latencyP95Ms = if ($r.ContainsKey('LatencyP95Ms') -and $null -ne $r.LatencyP95Ms) { [double]$r.LatencyP95Ms } else { 0 }
            }
        }
        catch { }
    }
    return $summaries
}

function Get-RunProgressSummaries {
    param([string]$ReportsSourceDir)
    $list = @()
    if (-not $ReportsSourceDir -or -not (Test-Path -LiteralPath $ReportsSourceDir)) { return $list }
    foreach ($file in Get-ChildItem -LiteralPath $ReportsSourceDir -Filter '*.progress.json' -File | Sort-Object Name) {
        try {
            $p = Read-JsonFile $file.FullName
            if (-not $p) { continue }
            $list += [ordered]@{
                testName = [string]$p.TestName
                elapsedSeconds = [double]$p.ElapsedSeconds
                plannedDurationSeconds = [double]$p.PlannedDurationSeconds
                cpuPercent = [double]$p.CpuPercent
                workingSetBytes = [long]$p.WorkingSetBytes
                latencyP95Ms = [double]$p.LatencyP95Ms
                deadlockCount = [int]$p.DeadlockCount
                unhandledExceptions = [int]$p.UnhandledExceptions
                timestampUtc = [string]$p.TimestampUtc
                status = [string]$p.Status
            }
        }
        catch { }
    }
    return $list
}

function Write-RunReportFile {
    param(
        [string]$StateRootValue = '',
        [string]$RunKey,
        [hashtable]$RunMeta,
        [hashtable]$RunState,
        [string]$Status,
        [string]$ReportsSourceDir = '',
        [string]$OutputDir = '',
        [string]$RunDirOverride = '',
        [string]$FileNameBase = 'run-report',
        [double]$ActualDurationSeconds = -1
    )
    $runDir = if ($RunDirOverride) { $RunDirOverride } else { Get-RunDir $StateRootValue $RunKey }
    if (-not $OutputDir) { $OutputDir = $runDir }
    if (-not $ReportsSourceDir) { $ReportsSourceDir = Join-Path $runDir 'reports' }
    $tests = @(Get-RunTestSummaries -ReportsSourceDir $ReportsSourceDir)
    $progress = @(Get-RunProgressSummaries -ReportsSourceDir $ReportsSourceDir)
    $actual = if ($ActualDurationSeconds -ge 0) { $ActualDurationSeconds } else { [double]$RunState.elapsedSeconds }
    $allPassed = ($tests.Count -gt 0) -and (@($tests | Where-Object { -not $_.passed }).Count -eq 0)
    if ($Status -eq 'completed' -and [bool]$RunMeta.official -and -not $allPassed) { $Status = 'failed' }
    $conclusion = Get-RunConclusion -RunMeta $RunMeta -Status $Status -AllTestsPassed $allPassed -ActualDurationSeconds $actual
    $phases = @()
    $phasesDir = Join-Path $runDir 'phases'
    if (Test-Path -LiteralPath $phasesDir) {
        $phases = @(Get-ChildItem -LiteralPath $phasesDir -Filter 'phase-*.md' -File | Sort-Object Name | ForEach-Object { $_.Name })
    }
    $report = [ordered]@{
        reportType = 'endurance-run'
        generatedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        runId = [string]$RunMeta.runId
        status = $Status
        conclusion = $conclusion
        officialAcceptance = [bool]$RunMeta.official
        acceptanceMode = [string]$RunMeta.classification.mode
        acceptanceLabel = [string]$RunMeta.classification.label
        overrideSummary = [string]$RunMeta.classification.overrideSummary
        commit = [string]$RunMeta.commit
        scale = [string]$RunMeta.scale
        scaleName = [string]$RunMeta.scaleName
        project = [string]$RunMeta.project
        configuration = [string]$RunMeta.configuration
        standardDurationSeconds = [double]$RunMeta.standardDurationSeconds
        targetDurationSeconds = [double]$RunMeta.targetDurationSeconds
        actualDurationSeconds = [math]::Round($actual, 1)
        startedAtUtc = $RunMeta.startedAtUtc
        finishedAtUtc = $RunState.finishedAtUtc
        interruptionReason = if ($RunState.interruptionReason) { [string]$RunState.interruptionReason } else { $null }
        exitCode = $RunState.exitCode
        machineName = [string]$RunMeta.machineConfig.hostName
        machineConfigSummary = [string]$RunMeta.machineConfigSummary
        machineConfig = $RunMeta.machineConfig
        tests = $tests
        testProgress = $progress
        phaseReports = $phases
        metricsFile = Join-Path $runDir 'metrics\metrics.jsonl'
        runDirectory = $runDir
    }
    Write-JsonAtomic -Path (Join-Path $OutputDir "$FileNameBase.json") -Value $report

    $officialText = ([bool]$RunMeta.official).ToString().ToLowerInvariant()
    $mc = $RunMeta.machineConfig
    $mb = [System.Text.StringBuilder]::new()
    [void]$mb.AppendLine("# 长时运行与故障注入测试报告（$($RunMeta.runId)）")
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("- 验收结论：$conclusion")
    [void]$mb.AppendLine("- 运行状态：$Status")
    [void]$mb.AppendLine("- 验收模式：$($RunMeta.classification.label)（official=$officialText，mode=$($RunMeta.classification.mode)）")
    if ($RunMeta.classification.overrideSummary) { [void]$mb.AppendLine("- 调试覆盖：$($RunMeta.classification.overrideSummary)") }
    [void]$mb.AppendLine("- 提交版本：$($RunMeta.commit)")
    [void]$mb.AppendLine("- 运行 ID：$($RunMeta.runId)")
    [void]$mb.AppendLine("- 测试档位：$($RunMeta.scale)（$($RunMeta.scaleName)）")
    [void]$mb.AppendLine(("- 标准连续时长：{0:F1} h；本次目标时长：{1:F2} h；实际运行时长：{2:F1} s（{3:F2} h）" -f ([double]$RunMeta.standardDurationSeconds / 3600d), ([double]$RunMeta.targetDurationSeconds / 3600d), $actual, ($actual / 3600d)))
    [void]$mb.AppendLine("- 开始时间（UTC）：$(Format-IsoTime $RunMeta.startedAtUtc)")
    [void]$mb.AppendLine("- 结束时间（UTC）：$(Format-IsoTime $RunState.finishedAtUtc)")
    if ($RunState.interruptionReason) { [void]$mb.AppendLine("- 中断原因：$($RunState.interruptionReason)") }
    [void]$mb.AppendLine("- 测试机器：$($RunMeta.machineConfig.hostName) — $($RunMeta.machineConfigSummary)")
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("## 测试机器配置")
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("- 操作系统：$($mc.os)")
    [void]$mb.AppendLine("- CPU：$($mc.cpu)（$($mc.physicalCores) 物理核 / $($mc.logicalProcessors) 逻辑处理器）")
    [void]$mb.AppendLine("- 内存：$($mc.memoryGb) GB；系统盘：$($mc.systemDrive) $($mc.systemDisk)，总容量 $($mc.systemDriveSizeGb) GB，运行开始时剩余 $($mc.systemDriveFreeGb) GB")
    [void]$mb.AppendLine("- .NET SDK：$($mc.dotnetSdk)；PowerShell：$($mc.powerShell)；时区：$($mc.timeZone)")
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("## 测试用例结果")
    [void]$mb.AppendLine()
    if ($tests.Count -eq 0) {
        [void]$mb.AppendLine("（尚无已完成的用例报告：$Status）")
    }
    else {
        [void]$mb.AppendLine("| 用例 | 运行时长 s | 验收门 | 结果 | 失败门 |")
        [void]$mb.AppendLine("|---|---:|---:|---|---|")
        foreach ($t in $tests) {
            $failedText = if ($t.failedGates.Count -gt 0) { $t.failedGates -join '、' } else { '-' }
            [void]$mb.AppendLine(("| {0} | {1:F1} | {2}/{3} | {4} | {5} |" -f $t.testName, $t.durationSeconds, $t.gatesPassed, $t.gatesTotal, $(if ($t.passed) { '通过' } else { '失败' }), $failedText))
        }
    }
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("## 运行中进度快照（每 5 分钟保存）")
    [void]$mb.AppendLine()
    if ($progress.Count -eq 0) {
        [void]$mb.AppendLine("（无进度快照）")
    }
    else {
        [void]$mb.AppendLine("| 用例 | 已运行 s | 计划 s | CPU % | 工作集 MB | P95 ms | 死锁 | 未处理异常 | 快照时间（UTC） |")
        [void]$mb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---|")
        foreach ($p in $progress) {
            [void]$mb.AppendLine(("| {0} | {1:F1} | {2:F1} | {3:F2} | {4:F1} | {5:F1} | {6} | {7} | {8} |" -f $p.testName, $p.elapsedSeconds, $p.plannedDurationSeconds, $p.cpuPercent, ($p.workingSetBytes / 1024d / 1024d), $p.latencyP95Ms, $p.deadlockCount, $p.unhandledExceptions, (Format-IsoTime $p.timestampUtc)))
        }
    }
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("## 阶段报告（每小时生成）")
    [void]$mb.AppendLine()
    if ($phases.Count -eq 0) { [void]$mb.AppendLine("（尚未生成阶段报告）") }
    else { foreach ($phase in $phases) { [void]$mb.AppendLine("- phases/$phase") } }
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("## 产物")
    [void]$mb.AppendLine()
    [void]$mb.AppendLine("- 运行指标流水：metrics/metrics.jsonl")
    [void]$mb.AppendLine("- 用例报告目录：reports/")
    [void]$mb.AppendLine("- 运行目录：$runDir")
    Write-TextAtomicFile -Path (Join-Path $OutputDir "$FileNameBase.md") -Content $mb.ToString()
    return $report
}

function New-MetricsSample {
    param(
        [hashtable]$RunMeta,
        [hashtable]$RunState,
        [datetime]$TestingStartedAt,
        [hashtable]$Previous
    )
    $now = Get-Date
    $elapsed = [math]::Max(0, ($now.ToUniversalTime() - $TestingStartedAt.ToUniversalTime()).TotalSeconds)
    $rootPid = if ($RunState.ContainsKey('testPid')) { [int]$RunState.testPid } else { 0 }
    $procMap = @{}
    try {
        foreach ($p in Get-CimInstance -ClassName Win32_Process -ErrorAction Stop) { $procMap[[int]$p.ProcessId] = $p }
    }
    catch { }
    $treePids = [System.Collections.Generic.HashSet[int]]::new()
    if ($rootPid -gt 0 -and $procMap.ContainsKey($rootPid)) {
        [void]$treePids.Add($rootPid)
        $changed = $true
        while ($changed) {
            $changed = $false
            foreach ($p in $procMap.Values) {
                $ppid = [int]$p.ParentProcessId
                if ($treePids.Contains($ppid) -and -not $treePids.Contains([int]$p.ProcessId)) {
                    [void]$treePids.Add([int]$p.ProcessId)
                    $changed = $true
                }
            }
        }
    }
    $testWorkingSet = 0L
    $testPrivateBytes = 0L
    $testCpuSeconds = 0.0
    $testThreadCount = 0
    $testHandleCount = 0
    $procCount = 0
    foreach ($processId in $treePids) {
        $p = $procMap[$processId]
        $testWorkingSet += [long]$p.WorkingSetSize
        $testPrivateBytes += [long]$p.PageFileUsage * 1024L
        $testCpuSeconds += ([double]$p.UserModeTime + [double]$p.KernelModeTime) / 1e7
        $testThreadCount += [int]$p.ThreadCount
        $testHandleCount += [int]$p.HandleCount
        $procCount++
    }
    $processRestartCount = 0
    if ($Previous -and $Previous.ContainsKey('testPid') -and [int]$Previous.testPid -gt 0) {
        if ($Previous.ContainsKey('processRestartCount')) { $processRestartCount = [int]$Previous.processRestartCount }
        if ($rootPid -gt 0 -and $rootPid -ne [int]$Previous.testPid) { $processRestartCount++ }
    }
    $workerWorkingSet = 0L
    try { $workerWorkingSet = [long](Get-Process -Id $PID).WorkingSet64 } catch { }
    $os = $null
    try { $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop } catch { }
    $freeMb = if ($os) { [math]::Round([double]$os.FreePhysicalMemory / 1024d, 1) } else { 0 }
    $totalMb = if ($os) { [math]::Round([double]$os.TotalVisibleMemorySize / 1024d, 1) } else { 0 }
    $cpuPercent = $null
    if ($Previous -and $Previous.ContainsKey('testCpuSeconds') -and $Previous.ContainsKey('timestampUtc')) {
        try {
            $prevTime = ConvertTo-UtcDateTime $Previous.timestampUtc
            if (-not $prevTime) { throw '时间戳无法解析' }
            $dt = ($now.ToUniversalTime() - $prevTime).TotalSeconds
            if ($dt -gt 0.5) {
                $deltaCpu = $testCpuSeconds - [double]$Previous.testCpuSeconds
                $cpuPercent = [math]::Round([math]::Max(0, $deltaCpu) / ($dt * [math]::Max(1, [Environment]::ProcessorCount)) * 100d, 2)
            }
        }
        catch { }
    }
    $target = [double]$RunMeta.targetDurationSeconds
    return [ordered]@{
        timestampUtc = $now.ToUniversalTime().ToString('o')
        tsUtc = $now.ToUniversalTime().ToString('o')
        source = 'process-tree'
        runId = [string]$RunMeta.runId
        scale = [string]$RunMeta.scale
        acceptanceMode = [string]$RunMeta.classification.mode
        acceptanceLabel = [string]$RunMeta.classification.label
        elapsedSeconds = [math]::Round($elapsed, 1)
        targetDurationSeconds = $target
        standardDurationSeconds = [double]$RunMeta.standardDurationSeconds
        progressPercent = if ($target -gt 0) { [math]::Round([math]::Min(100d, $elapsed / $target * 100d), 2) } else { 0 }
        stage = [string]$RunState.stage
        targetPid = if ($rootPid -gt 0) { $rootPid } else { $null }
        testPid = $rootPid
        processRestartCount = $processRestartCount
        testProcessCount = $procCount
        testProcessAlive = ($procCount -gt 0)
        cpuSeconds = [math]::Round($testCpuSeconds, 2)
        memoryWorkingSetBytes = $testWorkingSet
        privateMemoryBytes = $testPrivateBytes
        threadCount = $testThreadCount
        fileHandleCount = $testHandleCount
        testWorkingSetBytes = $testWorkingSet
        testCpuSeconds = [math]::Round($testCpuSeconds, 2)
        testCpuPercent = $cpuPercent
        testThreadCount = $testThreadCount
        testHandleCount = $testHandleCount
        workerWorkingSetBytes = $workerWorkingSet
        systemFreeMemoryMb = $freeMb
        systemTotalMemoryMb = $totalMb
    }
}

function Write-PhaseReport {
    param(
        [hashtable]$RunMeta,
        [hashtable]$RunState,
        [string]$RunDir,
        [int]$PhaseIndex,
        [datetime]$TestingStartedAt
    )
    $now = (Get-Date).ToUniversalTime()
    $elapsed = [math]::Max(0, ($now - $TestingStartedAt.ToUniversalTime()).TotalSeconds)
    $target = [double]$RunMeta.targetDurationSeconds
    $pct = if ($target -gt 0) { [math]::Round([math]::Min(100d, $elapsed / $target * 100d), 2) } else { 0 }
    $lm = $RunState.lastMetrics
    $progressList = @(Get-RunProgressSummaries -ReportsSourceDir (Join-Path $RunDir 'reports'))
    $officialText = ([bool]$RunMeta.official).ToString().ToLowerInvariant()
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("# 长时测试阶段报告 #$('{0:D3}' -f $PhaseIndex)")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("- 报告性质：运行期间每 $([math]::Round($PhaseReportIntervalSeconds / 60d)) 分钟生成的阶段性报告（非最终结论，正式验收结论以最终 run-report 为准）")
    [void]$sb.AppendLine("- 运行 ID：$($RunMeta.runId)；状态：$($RunState.status)/$($RunState.stage)")
    [void]$sb.AppendLine("- 验收模式：$($RunMeta.classification.label)（official=$officialText，mode=$($RunMeta.classification.mode)）")
    if ($RunMeta.classification.overrideSummary) { [void]$sb.AppendLine("- 调试覆盖：$($RunMeta.classification.overrideSummary)") }
    [void]$sb.AppendLine("- 提交版本：$($RunMeta.commit)")
    [void]$sb.AppendLine("- 测试档位：$($RunMeta.scale)（$($RunMeta.scaleName)）")
    [void]$sb.AppendLine(("- 进度：已运行 {0:F1} s（{1:F2} h）/ 目标 {2:F2} h（{3:F1} s），{4:F2}%；标准连续时长 {5:F1} h" -f $elapsed, ($elapsed / 3600d), ($target / 3600d), $target, $pct, ([double]$RunMeta.standardDurationSeconds / 3600d)))
    [void]$sb.AppendLine("- 测试机器：$($RunMeta.machineConfig.hostName) — $($RunMeta.machineConfigSummary)")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("## 最新运行指标（每 $([math]::Round($MetricsIntervalSeconds / 60d)) 分钟保存一次）")
    [void]$sb.AppendLine()
    if (-not $lm) {
        [void]$sb.AppendLine("（尚无运行指标样本）")
    }
    else {
        [void]$sb.AppendLine("- 采样时间（UTC）：$(Format-IsoTime $lm.timestampUtc)")
        [void]$sb.AppendLine("- 已运行：$($lm.elapsedSeconds) s（$($lm.progressPercent)%），测试进程数：$($lm.testProcessCount)，存活：$($lm.testProcessAlive)")
        [void]$sb.AppendLine("- 测试进程工作集：$([math]::Round([double]$lm.testWorkingSetBytes / 1MB, 1)) MB；测试进程 CPU：$($lm.testCpuPercent)%（累计 $($lm.testCpuSeconds) s）；worker 工作集：$([math]::Round([double]$lm.workerWorkingSetBytes / 1MB, 1)) MB")
        [void]$sb.AppendLine("- 系统内存：可用 $($lm.systemFreeMemoryMb) MB / 总计 $($lm.systemTotalMemoryMb) MB")
    }
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("## 用例进度快照（每 5 分钟保存）")
    [void]$sb.AppendLine()
    if ($progressList.Count -eq 0) {
        [void]$sb.AppendLine("（尚无用例进度快照）")
    }
    else {
        [void]$sb.AppendLine("| 用例 | 已运行 s | 计划 s | CPU % | 工作集 MB | P95 ms | 死锁 | 未处理异常 | 快照时间（UTC） |")
        [void]$sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---|")
        foreach ($p in $progressList) {
            [void]$sb.AppendLine(("| {0} | {1:F1} | {2:F1} | {3:F2} | {4:F1} | {5:F1} | {6} | {7} | {8} |" -f $p.testName, $p.elapsedSeconds, $p.plannedDurationSeconds, $p.cpuPercent, ($p.workingSetBytes / 1024d / 1024d), $p.latencyP95Ms, $p.deadlockCount, $p.unhandledExceptions, (Format-IsoTime $p.timestampUtc)))
        }
    }
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("## 测试机器配置")
    [void]$sb.AppendLine()
    $mc = $RunMeta.machineConfig
    [void]$sb.AppendLine("- 操作系统：$($mc.os)")
    [void]$sb.AppendLine("- CPU：$($mc.cpu)（$($mc.physicalCores) 物理核 / $($mc.logicalProcessors) 逻辑处理器）；内存：$($mc.memoryGb) GB")
    [void]$sb.AppendLine("- 系统盘：$($mc.systemDrive) $($mc.systemDisk) $($mc.systemDriveSizeGb) GB（启动时剩余 $($mc.systemDriveFreeGb) GB）；.NET SDK：$($mc.dotnetSdk)")
    $content = $sb.ToString()
    $phasesDir = Join-Path $RunDir 'phases'
    [void][System.IO.Directory]::CreateDirectory($phasesDir)
    $enc = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText((Join-Path $phasesDir ("phase-{0:D3}.md" -f $PhaseIndex)), $content, $enc)
    [System.IO.File]::WriteAllText((Join-Path $phasesDir 'latest.md'), $content, $enc)
}

function Wait-ProcessWithHeartbeat {
    param(
        [System.Diagnostics.Process]$Process,
        [hashtable]$RunState,
        [string]$RunDir,
        [int]$HeartbeatSeconds
    )
    $nextHeartbeat = Get-Date
    while (-not $Process.HasExited) {
        $now = Get-Date
        if ($now -ge $nextHeartbeat) {
            $RunState.heartbeatAtUtc = $now.ToUniversalTime().ToString('o')
            $RunState.updatedAtUtc = $RunState.heartbeatAtUtc
            Write-JsonAtomic -Path (Join-Path $RunDir 'state.json') -Value $RunState
            $nextHeartbeat = $now.AddSeconds([math]::Max(1, $HeartbeatSeconds))
        }
        Start-Sleep -Milliseconds 500
    }
    return $Process.ExitCode
}

function Invoke-EnduranceBuild {
    param([string]$ProjectPath, [string]$ConfigurationName, [string]$LogPath = '')
    $dotnetWorkDir = [System.IO.Path]::GetTempPath()
    Push-Location $dotnetWorkDir
    try {
        $buildArgs = @('build', $ProjectPath, '-c', $ConfigurationName, '--nologo', '-v:minimal', '-p:SuppressTfmSupportBuildWarnings=true')
        if ($LogPath) {
            & dotnet @buildArgs *> $LogPath
            $code = $LASTEXITCODE
            if ($code -ne 0) { Get-Content -LiteralPath $LogPath -Tail 40 | ForEach-Object { Write-Host $_ } }
        }
        else {
            & dotnet @buildArgs
            $code = $LASTEXITCODE
        }
        if ($code -ne 0) { throw "构建失败（退出码 $code）" }
    }
    finally {
        Pop-Location
    }
}

function ConvertTo-ProcessArguments {
    param([string[]]$Arguments)
    $result = foreach ($arg in $Arguments) {
        if ($arg -match '[\s"]') { '"' + ($arg -replace '"', '\"') + '"' } else { $arg }
    }
    return @($result)
}

function Get-TestArguments {
    param([string]$ProjectPath, [string]$ConfigurationName, [string]$ScaleName, [string]$ResultsDirectory)
    $testArgs = @('test', $ProjectPath, '-c', $ConfigurationName, '--no-build', '--nologo')
    if ($ScaleName -eq 'regression') {
        # 冒烟档单条用例应在秒级完成；超过 5 分钟视为挂死，便于提交检查快速失败。
        # 正式长时档位有意连续运行数小时，不能启用 blame-hang 的“无输出超时”。
        $testArgs += @('--blame-hang', '--blame-hang-timeout', '5m', '--blame-hang-dump-type', 'none')
    }
    if ($ResultsDirectory) { $testArgs += @('--results-directory', $ResultsDirectory) }
    return $testArgs
}

function Set-EnduranceEnvironment {
    param([string]$ScaleName, [int]$DurationOverride, [int]$FaultOverride, [string]$CommitHash, [string]$RunKey, [string]$MachineSummary, [string]$ReportDirectory)
    $env:SCADA_ENDURANCE_SCALE = $ScaleName
    if ($DurationOverride -gt 0) { $env:SCADA_ENDURANCE_DURATION_SECONDS = [string]$DurationOverride }
    else { Remove-Item Env:SCADA_ENDURANCE_DURATION_SECONDS -ErrorAction SilentlyContinue }
    if ($FaultOverride -gt 0) { $env:SCADA_ENDURANCE_FAULT_CYCLES = [string]$FaultOverride }
    else { Remove-Item Env:SCADA_ENDURANCE_FAULT_CYCLES -ErrorAction SilentlyContinue }
    $env:SCADA_ENDURANCE_COMMIT = $CommitHash
    $env:SCADA_ENDURANCE_RUN_ID = $RunKey
    $env:SCADA_ENDURANCE_MACHINE_CONFIG = $MachineSummary
    if ($ReportDirectory) { $env:SCADA_ENDURANCE_REPORT_DIR = $ReportDirectory }
    else { Remove-Item Env:SCADA_ENDURANCE_REPORT_DIR -ErrorAction SilentlyContinue }
    $env:SCADA_ENDURANCE_RUN_ATTEMPT = if ($env:GITHUB_RUN_ATTEMPT) { $env:GITHUB_RUN_ATTEMPT } else { '0' }
    $env:SCADA_ENDURANCE_REF = if ($env:GITHUB_REF) { $env:GITHUB_REF } else { 'local' }
    $env:SCADA_ENDURANCE_WORKFLOW = if ($env:GITHUB_WORKFLOW) { $env:GITHUB_WORKFLOW } else { 'local' }
}

function Reset-EnduranceReportDirectory {
    param([string]$Directory)
    # 清除上次运行残留的清单与场景报告，防止旧结果冒充本次验收结果（保留 trx 等子目录）。
    if (-not $Directory) { return }
    [void][System.IO.Directory]::CreateDirectory($Directory)
    foreach ($file in Get-ChildItem -LiteralPath $Directory -File -ErrorAction SilentlyContinue) {
        if ($file.Name -eq 'manifest.json' -or $file.Name -like '*.json' -or $file.Name -like '*.jsonl' -or $file.Name -like '*.md' -or $file.Name -like '*.trx' -or $file.Name -like '*.tmp') {
            Remove-Item -LiteralPath $file.FullName -Force
        }
    }
    $metricsDir = Join-Path $Directory 'metrics'
    if (Test-Path -LiteralPath $metricsDir -PathType Container) {
        foreach ($file in Get-ChildItem -LiteralPath $metricsDir -File -ErrorAction SilentlyContinue) {
            Remove-Item -LiteralPath $file.FullName -Force
        }
    }
}

function Test-EnduranceReportDirectoryWritable {
    param([string]$Directory)
    $probe = Join-Path $Directory ('.endurance-write-probe-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [System.IO.File]::WriteAllText($probe, ' ')
        Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
        return $true
    }
    catch { return $false }
}

function Invoke-EnduranceReportVerification {
    param(
        [string]$Directory,
        [bool]$RequireAcceptance,
        [bool]$RequirePassed,
        [string]$ExpectedCommit = '',
        [int]$TestExitCode = -1
    )
    $verifier = Join-Path $PSScriptRoot 'verify-endurance-report.ps1'
    if (-not (Test-Path -LiteralPath $verifier -PathType Leaf)) { throw "缺少验收报告完整性校验脚本：$verifier" }
    $params = @{ ReportDir = $Directory; RequirePassed = $RequirePassed }
    if ($RequireAcceptance) { $params.RequireAcceptance = $true }
    if ($ExpectedCommit) { $params.ExpectedCommit = $ExpectedCommit }
    if ($TestExitCode -ge 0) { $params.TestExitCode = $TestExitCode }
    & $verifier @params
}

function Invoke-RunSync {
    if ($Scale -eq 'large') {
        throw '大型（large/168h）档位必须通过持久化进程执行：请使用 -Mode start 发起（工作流作业超时会提前终止同步测试，无法覆盖 168 小时）。'
    }
    $classification = Get-RunClassification -ScaleName $Scale -DurationOverride $DurationSeconds -FaultOverride $FaultCycles -ProjectName $Project
    $commitHash = Get-CommitHash -Requested $Commit
    $machine = Get-MachineConfiguration
    $machineSummary = Format-MachineConfig -Config $machine
    $standard = $script:ScaleDurations[$Scale]
    $target = if ($DurationSeconds -gt 0) { [TimeSpan]::FromSeconds($DurationSeconds) } else { $standard }
    $runIdValue = if ($RunId) { $RunId } else { "$Scale-$((Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss'))" }
    $projectPath = Join-Path $script:Root "tests/$Project/$Project.csproj"
    if (-not (Test-Path -LiteralPath $projectPath)) { throw "测试项目不存在：$projectPath" }

    $resolvedReport = ''
    if ($ReportDir) {
        $resolvedReport = if ([System.IO.Path]::IsPathRooted($ReportDir)) { [System.IO.Path]::GetFullPath($ReportDir) } else { [System.IO.Path]::GetFullPath((Join-Path $script:Root $ReportDir)) }
        try {
            Reset-EnduranceReportDirectory -Directory $resolvedReport
            if (-not (Test-EnduranceReportDirectoryWritable -Directory $resolvedReport)) { throw "报告目录不可写：$resolvedReport" }
        }
        catch {
            if ([bool]$classification.official) { throw "正式验收报告目录不可用，验收不通过：$($_.Exception.Message)" }
            Write-Host "[endurance] 警告：报告目录不可用（普通开发/调试运行继续）：$($_.Exception.Message)"
            $resolvedReport = ''
        }
    }
    if ([bool]$classification.official -and -not $resolvedReport) {
        throw "正式验收（档位 $Scale，未覆盖时长/故障循环）必须通过 -ReportDir 指定可写报告目录；缺少报告不得判定验收通过"
    }

    if (-not $SkipBuild) { Invoke-EnduranceBuild -ProjectPath $projectPath -ConfigurationName $Configuration }

    $testArgs = Get-TestArguments -ProjectPath $projectPath -ConfigurationName $Configuration -ScaleName $Scale -ResultsDirectory $(if ($resolvedReport) { Join-Path $resolvedReport 'trx' } else { '' })
    Set-EnduranceEnvironment -ScaleName $Scale -DurationOverride $DurationSeconds -FaultOverride $FaultCycles -CommitHash $commitHash -RunKey $runIdValue -MachineSummary $machineSummary -ReportDirectory $resolvedReport

    if ($resolvedReport) {
        Write-Host ("[endurance] 档位={0}，验收模式={1}，目标时长={2:N0}s，故障循环覆盖={3}，提交={4}，报告目录={5}" -f $Scale, $classification.label, $target.TotalSeconds, $DurationSeconds, $commitHash, $resolvedReport)
    }
    else {
        Write-Host ("[endurance] 档位={0}，验收模式={1}，目标时长={2:N0}s，故障循环覆盖={3}（未指定 ReportDir，仅控制台摘要）" -f $Scale, $classification.label, $target.TotalSeconds, $DurationSeconds)
    }

    $startedAt = (Get-Date).ToUniversalTime()
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $dotnetWorkDir = [System.IO.Path]::GetTempPath()
    $dotnetExe = try { (Get-Command dotnet -ErrorAction Stop).Source } catch { 'dotnet' }
    $testProcess = $null
    $samplerProcess = $null
    Push-Location $dotnetWorkDir
    try {
        if ($resolvedReport) {
            $metricsDir = Join-Path $resolvedReport 'metrics'
            [void][System.IO.Directory]::CreateDirectory($metricsDir)
            $testStdout = Join-Path $resolvedReport 'test.stdout.log'
            $testStderr = Join-Path $resolvedReport 'test.stderr.log'
            $testProcess = Start-Process -FilePath $dotnetExe -ArgumentList (ConvertTo-ProcessArguments $testArgs) `
                -WorkingDirectory $dotnetWorkDir -PassThru -RedirectStandardOutput $testStdout -RedirectStandardError $testStderr -WindowStyle Hidden
            $samplerScript = Join-Path $PSScriptRoot 'collect-endurance-metrics.ps1'
            $samplerOut = Join-Path $metricsDir 'sampler.stdout.log'
            $samplerErr = Join-Path $metricsDir 'sampler.stderr.log'
            $samplerArgs = @(
                '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $samplerScript,
                '-TargetPid', [string]$testProcess.Id, '-StopWhenProcessExits',
                '-IntervalSeconds', [string][Math]::Max(1, $MetricsIntervalSeconds),
                '-DurationSeconds', [string][Math]::Max(60, [int]$target.TotalSeconds + 300),
                '-OutputDir', $metricsDir
            )
            $samplerProcess = Start-Process -FilePath $script:PwshExe -ArgumentList (ConvertTo-ProcessArguments $samplerArgs) `
                -WorkingDirectory $script:Root -PassThru -RedirectStandardOutput $samplerOut -RedirectStandardError $samplerErr -WindowStyle Hidden
            $testProcess.WaitForExit()
            $exitCode = $testProcess.ExitCode
            if (-not $samplerProcess.WaitForExit(10000)) {
                try { Stop-Process -Id $samplerProcess.Id -Force -ErrorAction SilentlyContinue } catch { }
            }
            if ($exitCode -ne 0) {
                foreach ($log in @($testStdout, $testStderr)) {
                    if (Test-Path -LiteralPath $log) {
                        Write-Host "--- $(Split-Path -Leaf $log) ---"
                        Get-Content -LiteralPath $log -Tail 80 | ForEach-Object { Write-Host $_ }
                    }
                }
            }
        }
        else {
            & dotnet @testArgs
            $exitCode = $LASTEXITCODE
        }
    }
    finally {
        if ($testProcess -and -not $testProcess.HasExited) {
            try { Stop-Process -Id $testProcess.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
        if ($samplerProcess -and -not $samplerProcess.HasExited) {
            try { Stop-Process -Id $samplerProcess.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
        if ($testProcess) { try { $testProcess.Dispose() } catch { } }
        if ($samplerProcess) { try { $samplerProcess.Dispose() } catch { } }
        Pop-Location
    }
    $stopwatch.Stop()
    $finishedAt = (Get-Date).ToUniversalTime()
    $elapsed = $stopwatch.Elapsed.TotalSeconds
    $status = if ($exitCode -eq 0) { 'completed' } else { 'failed' }
    $failureReason = $null
    if ($classification.official -and $status -eq 'completed' -and $elapsed -lt ($standard.TotalSeconds - 0.5)) {
        $status = 'failed'
        $exitCode = 1
        $failureReason = "正式验收要求实际连续运行不少于 $($standard.TotalSeconds)s，实际 $([math]::Round($elapsed, 1))s"
        Write-Host "[endurance] $failureReason"
    }

    # 报告完整性门禁：正式验收必须生成 manifest.json 且全部必需场景报告齐全、结论一致并为 Passed；
    # 缺少任意报告或校验失败均判验收失败，同时保留原始测试失败/中断信息不被覆盖。
    if ($resolvedReport) {
        $verificationError = $null
        try {
            Invoke-EnduranceReportVerification -Directory $resolvedReport -RequireAcceptance ([bool]$classification.official) -RequirePassed $true -ExpectedCommit $commitHash -TestExitCode $exitCode
        }
        catch {
            $verificationError = $_.Exception.Message
        }
        if ($verificationError) {
            $original = if ($exitCode -ne 0) { if ($failureReason) { $failureReason } else { "长时测试失败（退出码 $exitCode）" } } else { $null }
            $status = 'failed'
            $exitCode = 1
            $failureReason = if ($original) { "$original；报告完整性校验失败：$verificationError" } else { "报告完整性校验失败：$verificationError" }
            Write-Host "[endurance] $failureReason"
        }
    }

    if ($resolvedReport) {
        $runMeta = [ordered]@{
            runId = $runIdValue
            scale = $Scale
            scaleName = $script:ScaleNames[$Scale]
            project = $Project
            configuration = $Configuration
            commit = $commitHash
            requestedDurationSeconds = $DurationSeconds
            requestedFaultCycles = $FaultCycles
            standardDurationSeconds = $standard.TotalSeconds
            targetDurationSeconds = $target.TotalSeconds
            official = [bool]$classification.official
            classification = $classification
            machineConfig = $machine
            machineConfigSummary = $machineSummary
            startedAtUtc = $startedAt.ToString('o')
            finishedAtUtc = $finishedAt.ToString('o')
        }
        $runState = [ordered]@{
            runId = $runIdValue
            status = $status
            stage = 'finished'
            startedAtUtc = $startedAt.ToString('o')
            testingStartedAtUtc = $startedAt.ToString('o')
            finishedAtUtc = $finishedAt.ToString('o')
            elapsedSeconds = [math]::Round($elapsed, 1)
            exitCode = $exitCode
            interruptionReason = $failureReason
        }
        $runReport = $null
        try {
            $runReport = Write-RunReportFile -RunKey $runIdValue -RunMeta $runMeta -RunState $runState -Status $status -ReportsSourceDir $resolvedReport -OutputDir $resolvedReport -RunDirOverride $resolvedReport -ActualDurationSeconds $elapsed
        }
        catch {
            $reportWriteError = $_.Exception.Message
            $status = 'failed'
            $exitCode = 1
            $failureReason = if ($failureReason) { "$failureReason；运行总报告写入失败：$reportWriteError" } else { "运行总报告写入失败：$reportWriteError" }
            Write-Host "[endurance] $failureReason"
        }
        if ($runReport) {
            if ($classification.official -and $runReport.status -ne 'completed') {
                $exitCode = 1
                if (-not $failureReason) { $failureReason = "正式验收未通过：$($runReport.conclusion)" }
            }
            Write-Host "[endurance] 验收结论：$($runReport.conclusion)"
        }
        if ([bool]$classification.official -and $exitCode -eq 0) {
            $thresholdScript = Join-Path $PSScriptRoot 'check-endurance-thresholds.mjs'
            $thresholdLines = @(& node $thresholdScript --report-dir $resolvedReport --scale $Scale --commit $commitHash 2>&1)
            $thresholdCode = $LASTEXITCODE
            foreach ($line in $thresholdLines) { Write-Host ([string]$line) }
            if ($thresholdCode -ne 0) {
                $status = 'failed'
                $exitCode = 1
                $detail = (@($thresholdLines | Select-Object -Last 8) -join '；')
                $failureReason = "正式验收阈值/指标/P0-21 验收矩阵门禁未通过：$detail"
                $runState.status = $status
                $runState.exitCode = $exitCode
                $runState.interruptionReason = $failureReason
                try {
                    $null = Write-RunReportFile -RunKey $runIdValue -RunMeta $runMeta -RunState $runState -Status $status `
                        -ReportsSourceDir $resolvedReport -OutputDir $resolvedReport -RunDirOverride $resolvedReport -ActualDurationSeconds $elapsed
                }
                catch { Write-Host "[endurance] 覆盖失败状态报告失败：$($_.Exception.Message)" }
                Write-Host "[endurance] $failureReason"
            }
        }
    }

    if ($exitCode -ne 0) {
        if ($failureReason) { throw "长时测试未通过：$failureReason" }
        throw "长时测试失败（退出码 $exitCode）"
    }
}

function Start-DetachedWorker {
    param(
        [string]$CommandLine,
        [string]$LaunchPath,
        [string]$WorkingDirectory,
        [string]$RunKey
    )
    # 1) WMI Win32_Process.Create：脱离 Actions runner 的作业对象，作业结束/超时不会终止进程。
    try {
        $result = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $CommandLine; CurrentDirectory = $WorkingDirectory } -ErrorAction Stop
        if ($null -ne $result -and [int]$result.ReturnValue -eq 0 -and [int]$result.ProcessId -gt 0) {
            return [ordered]@{ method = 'wmi'; pid = [int]$result.ProcessId; taskName = '' }
        }
    }
    catch { }
    # 2) 计划任务：同样脱离作业对象，WMI 不可用时回退。
    $taskName = "ScadaEndurance-$RunKey"
    try {
        Import-Module ScheduledTasks -ErrorAction Stop
        $action = New-ScheduledTaskAction -Execute $script:PwshExe -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$LaunchPath`""
        $trigger = New-ScheduledTaskTrigger -Once -At ((Get-Date).AddMinutes(10))
        Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Force -ErrorAction Stop | Out-Null
        Start-ScheduledTask -TaskName $taskName -ErrorAction Stop
        return [ordered]@{ method = 'scheduled-task'; pid = 0; taskName = $taskName }
    }
    catch {
        try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch { }
    }
    # 3) 回退：当前会话分离进程（本地手动执行可用；CI 作业结束时可能被回收，仅作最后兜底）。
    $proc = Start-Process -FilePath $script:PwshExe -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $LaunchPath) -WorkingDirectory $WorkingDirectory -WindowStyle Hidden -PassThru
    return [ordered]@{ method = 'start-process'; pid = $proc.Id; taskName = '' }
}

function Start-PersistentRun {
    $stateRootValue = Resolve-StateRoot -Value $StateRoot
    $classification = Get-RunClassification -ScaleName $Scale -DurationOverride $DurationSeconds -FaultOverride $FaultCycles -ProjectName $Project
    $commitHash = Get-CommitHash -Requested $Commit
    $machine = Get-MachineConfiguration
    $machineSummary = Format-MachineConfig -Config $machine
    $standard = $script:ScaleDurations[$Scale]
    $target = if ($DurationSeconds -gt 0) { [TimeSpan]::FromSeconds($DurationSeconds) } else { $standard }
    $projectPath = Join-Path $script:Root "tests/$Project/$Project.csproj"
    if (-not (Test-Path -LiteralPath $projectPath)) { throw "测试项目不存在：$projectPath" }

    $runsDir = Join-Path $stateRootValue 'runs'
    [void][System.IO.Directory]::CreateDirectory($runsDir)
    # 先识别上次未完成的运行（测试机重启/进程消失/心跳超时）：保留其数据并标记 interrupted，不阻止重新发起新的完整窗口。
    $active = @()
    foreach ($dir in @(Get-ChildItem -LiteralPath $runsDir -Directory)) {
        $runMeta = Read-JsonFile (Join-Path $dir.FullName 'run.json')
        $runState = Read-JsonFile (Join-Path $dir.FullName 'state.json')
        if (-not $runMeta -or -not $runState) { continue }
        if ($runState.status -in @('starting', 'running')) {
            $wasInterrupted = Update-RunInterruptionIfNeeded -StateRootValue $stateRootValue -RunKey $dir.Name -RunMeta $runMeta -RunState $runState
            if (-not $wasInterrupted -and $runState.status -in @('starting', 'running')) { $active += $dir.Name }
        }
    }
    if ($active.Count -gt 0) {
        throw "已有运行中的长时测试：$($active -join ', ')。请等待其完成，或先通过 -Mode status 查询；正式测试中断后不能续跑，只能重新发起完整连续窗口。"
    }

    $runIdValue = if ($RunId) { $RunId } else { "$Scale-$((Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss'))" }
    $runDir = Get-RunDir $stateRootValue $runIdValue
    if (Test-Path -LiteralPath $runDir) { throw "运行 ID 已存在：$runIdValue" }
    [void][System.IO.Directory]::CreateDirectory($runDir)
    [void][System.IO.Directory]::CreateDirectory((Join-Path $runDir 'reports'))
    [void][System.IO.Directory]::CreateDirectory((Join-Path $runDir 'metrics'))
    [void][System.IO.Directory]::CreateDirectory((Join-Path $runDir 'phases'))

    $now = (Get-Date).ToUniversalTime()
    $boot = Get-BootTimeUtc
    $dotnetExe = try { (Get-Command dotnet -ErrorAction Stop).Source } catch { 'dotnet' }
    $runMeta = [ordered]@{
        runId = $runIdValue
        scale = $Scale
        scaleName = $script:ScaleNames[$Scale]
        project = $Project
        configuration = $Configuration
        commit = $commitHash
        repoRoot = $script:Root
        dotnetPath = $dotnetExe
        requestedDurationSeconds = $DurationSeconds
        requestedFaultCycles = $FaultCycles
        standardDurationSeconds = $standard.TotalSeconds
        targetDurationSeconds = $target.TotalSeconds
        official = [bool]$classification.official
        classification = $classification
        machineConfig = $machine
        machineConfigSummary = $machineSummary
        startedAtUtc = $now.ToString('o')
        bootTimeUtc = $boot.ToString('o')
        skipBuild = [bool]$SkipBuild
        workerOptions = [ordered]@{
            heartbeatIntervalSeconds = [math]::Max(1, $HeartbeatIntervalSeconds)
            metricsIntervalSeconds = [math]::Max(1, $MetricsIntervalSeconds)
            phaseReportIntervalSeconds = [math]::Max(1, $PhaseReportIntervalSeconds)
            startupTimeoutSeconds = [math]::Max(5, $StartupTimeoutSeconds)
        }
    }
    $runState = [ordered]@{
        runId = $runIdValue
        version = 1
        status = 'starting'
        stage = 'launching'
        workerPid = 0
        testPid = 0
        launcher = ''
        launcherPid = 0
        startedAtUtc = $now.ToString('o')
        testingStartedAtUtc = $null
        updatedAtUtc = $now.ToString('o')
        heartbeatAtUtc = $now.ToString('o')
        finishedAtUtc = $null
        elapsedSeconds = 0
        targetDurationSeconds = $target.TotalSeconds
        standardDurationSeconds = $standard.TotalSeconds
        exitCode = $null
        interruptionReason = $null
        interruptedAtUtc = $null
        phaseCount = 0
        metricsCount = 0
        lastMetrics = $null
        bootTimeUtc = $boot.ToString('o')
        hostName = $env:COMPUTERNAME
    }
    Write-JsonAtomic -Path (Join-Path $runDir 'run.json') -Value $runMeta
    Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
    Write-JsonAtomic -Path (Join-Path $stateRootValue 'latest.json') -Value ([ordered]@{ runId = $runIdValue; updatedAtUtc = $now.ToString('o') })

    $scriptPath = Join-Path $PSScriptRoot 'run-endurance.ps1'
    $launchContent = @(
        '#Requires -Version 7.0'
        "`$ErrorActionPreference = 'Stop'"
        "& $(ConvertTo-SingleQuoted $script:PwshExe) -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $(ConvertTo-SingleQuoted $scriptPath) -Mode worker -RunId $(ConvertTo-SingleQuoted $runIdValue) -StateRoot $(ConvertTo-SingleQuoted $stateRootValue)"
    ) -join "`r`n"
    $launchPath = Join-Path $runDir 'launch.ps1'
    [System.IO.File]::WriteAllText($launchPath, $launchContent, [System.Text.UTF8Encoding]::new($false))
    $workerCommand = "`"$($script:PwshExe)`" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$launchPath`""

    $launchInfo = Start-DetachedWorker -CommandLine $workerCommand -LaunchPath $launchPath -WorkingDirectory $script:Root -RunKey $runIdValue
    Write-JsonAtomic -Path (Join-Path $runDir 'launch.json') -Value ([ordered]@{ launcher = $launchInfo.method; launcherPid = [int]$launchInfo.pid; taskName = [string]$launchInfo.taskName; launchedAtUtc = (Get-Date).ToUniversalTime().ToString('o') })

    # 等待 worker 登记（worker 进程脱离当前作业，因此这里只做有限等待校验）
    $deadline = (Get-Date).AddSeconds([math]::Max(5, $StartupTimeoutSeconds))
    $registered = $false
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $latestState = Read-JsonFile (Join-Path $runDir 'state.json')
        if ($latestState -and [int]$latestState.workerPid -gt 0) { $runState = $latestState; $registered = $true; break }
        if ($latestState -and $latestState.status -in @('completed', 'failed', 'interrupted')) { $runState = $latestState; $registered = ($latestState.status -eq 'completed'); break }
    }
    if (-not $registered) {
        $tail = if (Test-Path -LiteralPath (Join-Path $runDir 'worker.log')) { (Get-Content -LiteralPath (Join-Path $runDir 'worker.log') -Tail 20) -join "`n" } else { '(无 worker.log)' }
        throw "持久化工作进程未在 $StartupTimeoutSeconds 秒内启动（runId=$runIdValue，launch=$($launchInfo.method)）。日志：`n$tail"
    }
    $launcherText = [string]$launchInfo.method
    $workerPidText = if ([int]$runState.workerPid -gt 0) { [string]$runState.workerPid } else { [string]$launchInfo.pid }
    Write-Output "RUN_ID=$runIdValue"
    Write-Output "RUN_DIR=$runDir"
    Write-Output ("[endurance] 已发起持久化运行 {0}：档位={1}，验收模式={2}，目标时长={3:F1}s，提交={4}，启动方式={5}，workerPid={6}" -f $runIdValue, $Scale, $classification.label, $target.TotalSeconds, $commitHash, $launcherText, $workerPidText)
    Write-Output ("[endurance] 状态查询：./tools/ci/run-endurance.ps1 -Mode status -RunId {0}；结果收集：./tools/ci/run-endurance.ps1 -Mode collect -RunId {0}" -f $runIdValue)
}

function Show-RunStatus {
    $stateRootValue = Resolve-StateRoot -Value $StateRoot
    $runIdValue = if ($RunId) { $RunId } else { Get-LatestRunId -StateRootValue $stateRootValue }
    $runDir = Get-RunDir $stateRootValue $runIdValue
    $runMeta = Read-JsonFile (Join-Path $runDir 'run.json')
    $runState = Read-JsonFile (Join-Path $runDir 'state.json')
    if (-not $runMeta -or -not $runState) { throw "未找到运行记录：$runIdValue（$runDir）" }
    [void](Update-RunInterruptionIfNeeded -StateRootValue $stateRootValue -RunKey $runIdValue -RunMeta $runMeta -RunState $runState)
    $elapsed = [double]$runState.elapsedSeconds
    if ($runState.status -in @('starting', 'running') -and $runState.testingStartedAtUtc) {
        try {
            $testingStart = ConvertTo-UtcDateTime $runState.testingStartedAtUtc
            if ($testingStart) {
                $live = ((Get-Date).ToUniversalTime() - $testingStart).TotalSeconds
                if ($live -gt $elapsed) { $elapsed = $live }
            }
        }
        catch { }
    }
    $target = [double]$runMeta.targetDurationSeconds
    $pct = if ($target -gt 0) { [math]::Round([math]::Min(100d, $elapsed / $target * 100d), 1) } else { 0 }
    $workerAlive = ($runState.workerPid -and (Test-ProcessAlive ([int]$runState.workerPid)))
    $testAlive = ($runState.testPid -and (Test-ProcessAlive ([int]$runState.testPid)))
    $workerText = if ($workerAlive) { "存活（pid=$($runState.workerPid)）" } else { '不存在' }
    $testText = if ($testAlive) { "存活（pid=$($runState.testPid)）" } else { '未运行' }
    $lines = @(
        "## 长时测试状态：$runIdValue"
        ""
        "- 运行状态：$($runState.status)（阶段：$($runState.stage)）"
        "- 验收模式：$($runMeta.classification.label)（official=$(([bool]$runMeta.official).ToString().ToLowerInvariant())，mode=$($runMeta.classification.mode)）"
        "- 提交版本：$($runMeta.commit)"
        "- 测试档位：$($runMeta.scale)（$($runMeta.scaleName)），标准时长 $([math]::Round([double]$runMeta.standardDurationSeconds / 3600d, 1)) h，目标时长 $([math]::Round($target / 3600d, 2)) h"
        "- 已运行：$([math]::Round($elapsed, 1)) s（$([math]::Round($elapsed / 3600d, 2)) h，$pct%）"
        "- 开始时间（UTC）：$(Format-IsoTime $runMeta.startedAtUtc)"
        "- 最后心跳（UTC）：$(Format-IsoTime $runState.heartbeatAtUtc)"
        "- 工作进程：$workerText；测试进程：$testText"
        "- 测试机器：$($runMeta.machineConfig.hostName) — $($runMeta.machineConfigSummary)"
        "- 指标样本数：$($runState.metricsCount)；阶段报告数：$($runState.phaseCount)"
        "- 运行目录：$runDir"
    )
    if ($runState.interruptionReason) { $lines += "- 中断原因：$($runState.interruptionReason)" }
    if ($runState.status -in @('completed', 'failed', 'interrupted')) {
        $lines += "- 退出码：$($runState.exitCode)；结束时间（UTC）：$(Format-IsoTime $runState.finishedAtUtc)"
        if ($runState.status -eq 'interrupted' -and [bool]$runMeta.official) {
            $lines += "- 处理建议：正式 168h 测试中断后须重新执行完整连续窗口（再次 -Mode start -Scale large）；已产生数据保留在运行目录中。"
        }
    }
    $statusSnapshot = [ordered]@{
        generatedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        runId = $runIdValue
        status = $runState.status
        stage = $runState.stage
        acceptanceMode = $runMeta.classification.mode
        acceptanceLabel = $runMeta.classification.label
        official = [bool]$runMeta.official
        commit = $runMeta.commit
        scale = $runMeta.scale
        elapsedSeconds = [math]::Round($elapsed, 1)
        targetDurationSeconds = $target
        progressPercent = $pct
        workerAlive = [bool]$workerAlive
        testAlive = [bool]$testAlive
        metricsCount = $runState.metricsCount
        phaseCount = $runState.phaseCount
        interruptionReason = $runState.interruptionReason
        runDir = $runDir
    }
    Write-JsonAtomic -Path (Join-Path $runDir 'status.json') -Value $statusSnapshot
    Write-Output ($lines -join "`n")
}

function Collect-RunResults {
    $stateRootValue = Resolve-StateRoot -Value $StateRoot
    $runIdValue = if ($RunId) { $RunId } else { Get-LatestRunId -StateRootValue $stateRootValue }
    $runDir = Get-RunDir $stateRootValue $runIdValue
    $runMeta = Read-JsonFile (Join-Path $runDir 'run.json')
    $runState = Read-JsonFile (Join-Path $runDir 'state.json')
    if (-not $runMeta -or -not $runState) { throw "未找到运行记录：$runIdValue（$runDir）" }
    [void](Update-RunInterruptionIfNeeded -StateRootValue $stateRootValue -RunKey $runIdValue -RunMeta $runMeta -RunState $runState)
    $runState = Read-JsonFile (Join-Path $runDir 'state.json')

    $targetDir = if ($ReportDir) {
        if ([System.IO.Path]::IsPathRooted($ReportDir)) { [System.IO.Path]::GetFullPath($ReportDir) }
        else { [System.IO.Path]::GetFullPath((Join-Path $script:Root $ReportDir)) }
    }
    else { Join-Path $stateRootValue "collected\$runIdValue" }
    [void][System.IO.Directory]::CreateDirectory($targetDir)

    $copyFiles = @('run.json', 'state.json', 'status.json', 'run-report.json', 'run-report.md', 'worker.log', 'build.log', 'build.stdout.log', 'build.stderr.log', 'test.stdout.log', 'test.stderr.log', 'launch.ps1')
    $copyDirs = @('reports', 'phases', 'metrics')
    foreach ($name in $copyFiles) {
        $src = Join-Path $runDir $name
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $targetDir $name) -Force }
    }
    foreach ($name in $copyDirs) {
        $src = Join-Path $runDir $name
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $targetDir $name) -Recurse -Force }
    }

    if ($runState.status -in @('starting', 'running')) {
        [void](Write-RunReportFile -StateRootValue $stateRootValue -RunKey $runIdValue -RunMeta $runMeta -RunState $runState -Status 'running' -ReportsSourceDir (Join-Path $runDir 'reports') -OutputDir $targetDir -FileNameBase 'run-report.snapshot')
    }
    else {
        if (-not (Test-Path -LiteralPath (Join-Path $runDir 'run-report.md')) -and -not (Test-Path -LiteralPath (Join-Path $runDir 'run-report.json'))) {
            [void](Write-RunReportFile -StateRootValue $stateRootValue -RunKey $runIdValue -RunMeta $runMeta -RunState $runState -Status ([string]$runState.status))
            foreach ($name in @('run-report.json', 'run-report.md')) {
                $src = Join-Path $runDir $name
                if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $targetDir $name) -Force }
            }
        }
    }

    $reportFile = Join-Path $targetDir 'run-report.md'
    if (-not (Test-Path -LiteralPath $reportFile)) {
        $snapshot = Join-Path $targetDir 'run-report.snapshot.md'
        if (Test-Path -LiteralPath $snapshot) { $reportFile = $snapshot }
    }
    Write-Output "## 长时测试结果收集：$runIdValue"
    Write-Output ""
    Write-Output "- 运行状态：$($runState.status)；验收模式：$($runMeta.classification.label)；提交版本：$($runMeta.commit)；档位：$($runMeta.scale)"
    Write-Output "- 已运行：$($runState.elapsedSeconds) s / 目标 $($runMeta.targetDurationSeconds) s；指标样本 $($runState.metricsCount) 条；阶段报告 $($runState.phaseCount) 份"
    Write-Output "- 收集目录：$targetDir"
    if (Test-Path -LiteralPath $reportFile) { Write-Output "- 报告文件：$reportFile" }

    # 已结束的正式验收运行在收集阶段做报告完整性校验：缺少报告或结论不一致直接判验收失败。
    if ([bool]$runMeta.official -and $runState.status -notin @('starting', 'running')) {
        $collectedReports = Join-Path $targetDir 'reports'
        try {
            Invoke-EnduranceReportVerification -Directory $collectedReports -RequireAcceptance $true -RequirePassed $true -ExpectedCommit ([string]$runMeta.commit)
        }
        catch {
            throw "收集结果验收报告完整性校验失败（runId=$runIdValue）：$($_.Exception.Message)"
        }
    }
}

function Invoke-Worker {
    $stateRootValue = Resolve-StateRoot -Value $StateRoot
    if (-not $RunId) { throw 'worker 模式必须指定 -RunId' }
    $runDir = Get-RunDir $stateRootValue $RunId
    $runMeta = Read-JsonFile (Join-Path $runDir 'run.json')
    $runState = Read-JsonFile (Join-Path $runDir 'state.json')
    if (-not $runMeta -or -not $runState) { throw "运行记录不存在：$runDir" }
    $logPath = Join-Path $runDir 'worker.log'
    $options = $runMeta.workerOptions
    $heartbeatInterval = [int]$options.heartbeatIntervalSeconds
    $metricsInterval = [int]$options.metricsIntervalSeconds
    $phaseInterval = [int]$options.phaseReportIntervalSeconds

    try {
        $runState.workerPid = $PID
        $runState.status = 'running'
        $runState.stage = 'building'
        $bootNow = (Get-BootTimeUtc).ToString('o')
        $runState.bootTimeUtc = $bootNow
        $runState.hostName = $env:COMPUTERNAME
        $runState.heartbeatAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        $runState.updatedAtUtc = $runState.heartbeatAtUtc
        Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
        Write-WorkerLine $logPath "worker 启动（pid=$PID，runId=$RunId，档位=$($runMeta.scale)，验收模式=$($runMeta.classification.label)，目标时长=$($runMeta.targetDurationSeconds)s）"
    }
    catch {
        Write-WorkerLine $logPath "worker 初始化失败：$($_.Exception.Message)"
        exit 1
    }

    $reportsDir = Join-Path $runDir 'reports'
    [void][System.IO.Directory]::CreateDirectory($reportsDir)
    [void][System.IO.Directory]::CreateDirectory((Join-Path $runDir 'metrics'))
    [void][System.IO.Directory]::CreateDirectory((Join-Path $runDir 'phases'))
    $projectPath = Join-Path $runMeta.repoRoot "tests/$($runMeta.project)/$($runMeta.project).csproj"
    $dotnetExe = if ($runMeta.dotnetPath) { [string]$runMeta.dotnetPath } else { 'dotnet' }
    $dotnetWorkDir = [System.IO.Path]::GetTempPath()
    Set-EnduranceEnvironment -ScaleName ([string]$runMeta.scale) -DurationOverride ([int]$runMeta.requestedDurationSeconds) -FaultOverride ([int]$runMeta.requestedFaultCycles) -CommitHash ([string]$runMeta.commit) -RunKey $RunId -MachineSummary ([string]$runMeta.machineConfigSummary) -ReportDirectory $reportsDir

    $testProc = $null
    $exitCode = 1
    $failureReason = $null
    $testingStart = $null
    try {
        # ---- 构建（后台进程 + 心跳，避免构建耗时长被误判为心跳超时）----
        if (-not [bool]$runMeta.skipBuild) {
            Write-WorkerLine $logPath "开始构建测试项目：$projectPath"
            $buildStdout = Join-Path $runDir 'build.stdout.log'
            $buildStderr = Join-Path $runDir 'build.stderr.log'
            $buildArgs = @('build', $projectPath, '-c', [string]$runMeta.configuration, '--nologo', '-v:minimal', '-p:SuppressTfmSupportBuildWarnings=true')
            $buildProc = Start-Process -FilePath $dotnetExe -ArgumentList (ConvertTo-ProcessArguments $buildArgs) -WorkingDirectory $dotnetWorkDir -PassThru -RedirectStandardOutput $buildStdout -RedirectStandardError $buildStderr -WindowStyle Hidden
            $runState.buildPid = $buildProc.Id
            Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
            $buildExit = Wait-ProcessWithHeartbeat -Process $buildProc -RunState $runState -RunDir $runDir -HeartbeatSeconds $heartbeatInterval
            $buildLogText = @()
            if (Test-Path -LiteralPath $buildStdout) { $buildLogText += Get-Content -LiteralPath $buildStdout }
            if (Test-Path -LiteralPath $buildStderr) { $buildLogText += Get-Content -LiteralPath $buildStderr }
            [System.IO.File]::WriteAllText((Join-Path $runDir 'build.log'), ($buildLogText -join "`n"), [System.Text.UTF8Encoding]::new($false))
            Write-WorkerLine $logPath "构建结束，退出码=$buildExit"
            if ($buildExit -ne 0) {
                $tail = ($buildLogText | Select-Object -Last 40) -join "`n"
                Write-WorkerLine $logPath "构建失败：`n$tail"
                throw "构建失败（退出码 $buildExit）"
            }
        }

        # ---- 启动测试进程（独立于工作流的持久化 worker 的子进程）----
        $testArgs = Get-TestArguments -ProjectPath $projectPath -ConfigurationName ([string]$runMeta.configuration) -ScaleName ([string]$runMeta.scale) -ResultsDirectory (Join-Path $reportsDir 'trx')
        $testStdout = Join-Path $runDir 'test.stdout.log'
        $testStderr = Join-Path $runDir 'test.stderr.log'
        $testingStart = (Get-Date).ToUniversalTime()
        $testProc = Start-Process -FilePath $dotnetExe -ArgumentList (ConvertTo-ProcessArguments $testArgs) -WorkingDirectory $dotnetWorkDir -PassThru -RedirectStandardOutput $testStdout -RedirectStandardError $testStderr -WindowStyle Hidden
        $runState.testPid = $testProc.Id
        $runState.stage = 'testing'
        $runState.testingStartedAtUtc = $testingStart.ToString('o')
        $runState.heartbeatAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        $runState.updatedAtUtc = $runState.heartbeatAtUtc
        Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
        Write-WorkerLine $logPath "测试进程已启动（pid=$($testProc.Id)），开始持久化运行"

        $metricsPath = Join-Path $runDir 'metrics\metrics.jsonl'
        $lastSample = $null
        $nextHeartbeat = Get-Date
        $nextMetrics = Get-Date
        $nextPhase = (Get-Date).AddSeconds($phaseInterval)
        $phaseIndex = [int]$runState.phaseCount
        while (-not $testProc.HasExited) {
            $now = Get-Date
            if ($now -ge $nextHeartbeat) {
                $elapsedNow = ($now.ToUniversalTime() - $testingStart).TotalSeconds
                $runState.heartbeatAtUtc = $now.ToUniversalTime().ToString('o')
                $runState.updatedAtUtc = $runState.heartbeatAtUtc
                $runState.elapsedSeconds = [math]::Round([math]::Max(0, $elapsedNow), 1)
                Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
                $nextHeartbeat = $now.AddSeconds([math]::Max(1, $heartbeatInterval))
            }
            if ($now -ge $nextMetrics) {
                try {
                    $sample = New-MetricsSample -RunMeta $runMeta -RunState $runState -TestingStartedAt $testingStart -Previous $lastSample
                    $lastSample = $sample
                    Add-Content -LiteralPath $metricsPath -Value ($sample | ConvertTo-Json -Depth 6 -Compress) -Encoding utf8
                    $runState.metricsCount = [int]$runState.metricsCount + 1
                    $runState.lastMetrics = $sample
                    $runState.elapsedSeconds = $sample.elapsedSeconds
                    Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
                }
                catch { Write-WorkerLine $logPath "指标采样失败（不影响测试）：$($_.Exception.Message)" }
                $nextMetrics = $now.AddSeconds([math]::Max(1, $metricsInterval))
            }
            if ($now -ge $nextPhase) {
                try {
                    $phaseIndex++
                    $runState.phaseCount = $phaseIndex
                    Write-PhaseReport -RunMeta $runMeta -RunState $runState -RunDir $runDir -PhaseIndex $phaseIndex -TestingStartedAt $testingStart
                    Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
                    Write-WorkerLine $logPath "已生成阶段报告 phases/phase-$('{0:D3}' -f $phaseIndex).md"
                }
                catch { Write-WorkerLine $logPath "阶段报告生成失败（不影响测试）：$($_.Exception.Message)" }
                $nextPhase = $nextPhase.AddSeconds([math]::Max(1, $phaseInterval))
            }
            Start-Sleep -Milliseconds 500
        }

        $exitCode = $testProc.ExitCode
        $finished = (Get-Date).ToUniversalTime()
        $elapsedTotal = [math]::Max(0, ($finished - $testingStart).TotalSeconds)
        try {
            $finalSample = New-MetricsSample -RunMeta $runMeta -RunState $runState -TestingStartedAt $testingStart -Previous $lastSample
            Add-Content -LiteralPath $metricsPath -Value ($finalSample | ConvertTo-Json -Depth 6 -Compress) -Encoding utf8
            $runState.metricsCount = [int]$runState.metricsCount + 1
            $runState.lastMetrics = $finalSample
        }
        catch { }
        Write-WorkerLine $logPath "测试进程结束，退出码=$exitCode，实际运行=$([math]::Round($elapsedTotal, 1))s"

        $status = if ($exitCode -eq 0) { 'completed' } else { 'failed' }
        if ([bool]$runMeta.official -and $status -eq 'completed' -and $elapsedTotal -lt ([double]$runMeta.standardDurationSeconds - 0.5)) {
            $status = 'failed'
            $exitCode = 1
            $failureReason = "正式验收要求实际连续运行不少于 $([double]$runMeta.standardDurationSeconds)s，实际 $([math]::Round($elapsedTotal, 1))s"
            Write-WorkerLine $logPath $failureReason
        }
        # 报告完整性门禁：缺少 manifest.json/任意必需场景报告、JSON/Markdown/manifest 结论不一致或非 Passed 均判验收失败。
        if ($reportsDir) {
            $verificationError = $null
            try {
                Invoke-EnduranceReportVerification -Directory $reportsDir -RequireAcceptance ([bool]$runMeta.official) -RequirePassed $true -ExpectedCommit ([string]$runMeta.commit) -TestExitCode $exitCode
            }
            catch { $verificationError = $_.Exception.Message }
            if ($verificationError) {
                $original = if ($exitCode -ne 0) { if ($failureReason) { $failureReason } else { "测试进程失败（退出码 $exitCode）" } } else { $null }
                $status = 'failed'
                $exitCode = 1
                $failureReason = if ($original) { "$original；报告完整性校验失败：$verificationError" } else { "报告完整性校验失败：$verificationError" }
                Write-WorkerLine $logPath $failureReason
            }
        }
        $runState.status = $status
        $runState.stage = 'finished'
        $runState.exitCode = $exitCode
        $runState.interruptionReason = $failureReason
        $runState.elapsedSeconds = [math]::Round($elapsedTotal, 1)
        $runState.finishedAtUtc = $finished.ToString('o')
        $runState.heartbeatAtUtc = $finished.ToString('o')
        $runState.updatedAtUtc = $finished.ToString('o')
        $runState.testPid = 0
        Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
        $report = $null
        try {
            $report = Write-RunReportFile -StateRootValue $stateRootValue -RunKey $RunId -RunMeta $runMeta -RunState $runState -Status $status -ReportsSourceDir $reportsDir
        }
        catch {
            $reportWriteError = $_.Exception.Message
            $status = 'failed'
            $exitCode = 1
            $runState.status = $status
            $runState.exitCode = $exitCode
            $runState.interruptionReason = if ($runState.interruptionReason) { "$($runState.interruptionReason)；运行总报告写入失败：$reportWriteError" } else { "运行总报告写入失败：$reportWriteError" }
            Write-WorkerLine $logPath $runState.interruptionReason
            Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
        }
        if ($report -and $report.status -ne $status) {
            # 正式验收要求所有用例报告齐全且全部通过；若报告校验不通过则整体判失败
            $status = [string]$report.status
            $exitCode = 1
            $runState.status = $status
            $runState.exitCode = $exitCode
            if (-not $runState.interruptionReason) { $runState.interruptionReason = "正式验收未通过：$($report.conclusion)" }
            Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
        }
        if ([bool]$runMeta.official -and $exitCode -eq 0) {
            $thresholdScript = Join-Path $PSScriptRoot 'check-endurance-thresholds.mjs'
            $thresholdLines = @(& node $thresholdScript --report-dir $runDir --scale ([string]$runMeta.scale) --commit ([string]$runMeta.commit) 2>&1)
            $thresholdCode = $LASTEXITCODE
            foreach ($line in $thresholdLines) { Write-WorkerLine $logPath ([string]$line) }
            if ($thresholdCode -ne 0) {
                $status = 'failed'
                $exitCode = 1
                $detail = (@($thresholdLines | Select-Object -Last 8) -join '；')
                $runState.status = $status
                $runState.exitCode = $exitCode
                $runState.interruptionReason = "正式验收阈值/指标/P0-21 验收矩阵门禁未通过：$detail"
                Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState
                try {
                    $report = Write-RunReportFile -StateRootValue $stateRootValue -RunKey $RunId -RunMeta $runMeta -RunState $runState -Status $status -ReportsSourceDir $reportsDir
                }
                catch { Write-WorkerLine $logPath "覆盖阈值门禁失败报告失败：$($_.Exception.Message)" }
            }
        }
        if ($report) {
            Write-WorkerLine $logPath "运行结束：status=$status，验收结论=$($report.conclusion)，报告=$runDir\run-report.md"
        }
        else {
            Write-WorkerLine $logPath "运行结束：status=$status，运行总报告写入失败，报告=$runDir\run-report.md"
        }
    }
    catch {
        $err = $_.Exception.Message
        Write-WorkerLine $logPath "worker 异常：$err"
        if ($testProc -and -not $testProc.HasExited) {
            try { Stop-Process -Id $testProc.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
        $runState.status = 'failed'
        $runState.stage = 'finished'
        $runState.exitCode = 1
        $runState.interruptionReason = $err
        $runState.finishedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        $runState.updatedAtUtc = $runState.finishedAtUtc
        try { Write-JsonAtomic -Path (Join-Path $runDir 'state.json') -Value $runState } catch { }
        try { [void](Write-RunReportFile -StateRootValue $stateRootValue -RunKey $RunId -RunMeta $runMeta -RunState $runState -Status 'failed' -ReportsSourceDir $reportsDir) } catch { }
        exit 1
    }
    finally {
        if ($testProc -and -not $testProc.HasExited) {
            try { Stop-Process -Id $testProc.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
    if ($runState.status -ne 'completed') { exit 1 }
    exit 0
}

switch ($Mode) {
    'run' { Invoke-RunSync }
    'start' { Start-PersistentRun }
    'status' { Show-RunStatus }
    'collect' { Collect-RunResults }
    'worker' { Invoke-Worker }
}
