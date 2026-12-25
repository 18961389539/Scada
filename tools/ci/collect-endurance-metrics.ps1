#Requires -Version 7.0
<#
.SYNOPSIS
    固定测试机长稳指标采样器：按固定间隔输出进程树资源与可选 /metrics 指标到 metrics.jsonl。

.DESCRIPTION
    两种模式：
      1) -TargetPid <pid>：采样该进程及其子进程（用于直接包住 dotnet test / testhost），
         不依赖 Scada.Server HTTP 端点；输出 CPU、工作集、线程数、文件句柄数、进程重启次数等
         正式长稳必需时间序列。加 -StopWhenProcessExits 时目标进程退出后 1 秒内自行结束。
      2) 未指定 -TargetPid：按进程名发现 Scada.Server，同时抓取 /metrics 补充 GC、历史写入速率、
         采集超时、网关积压等服务器指标；进程指标作为 /metrics 不可达时的兜底。

    所有缺失字段都写 null 并在 pendingFields 标注，绝不用估算值伪造。

.EXAMPLE
    pwsh tools/ci/collect-endurance-metrics.ps1 -TargetPid 1234 -StopWhenProcessExits -IntervalSeconds 60 -OutputDir TestResults/endurance-small/metrics
#>
[CmdletBinding()]
param(
    [int]$DurationSeconds = 28800,
    [int]$IntervalSeconds = 60,
    [string]$ServerUrl = 'http://127.0.0.1:5080',
    [string]$MetricsToken = '',
    [string]$BearerToken = '',
    [string]$ServerProcessName = 'Scada.Server',
    [string]$OutputDir = 'TestResults/endurance-formal',
    [int]$TargetPid = 0,
    [switch]$StopWhenProcessExits
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$outFile = Join-Path $OutputDir 'metrics.jsonl'
$interval = [Math]::Max(1, $IntervalSeconds)
$startedAt = Get-Date
$deadline = (Get-Date).AddSeconds([Math]::Max(1, $DurationSeconds))
$script:LastRootPid = 0
$script:RestartCount = 0
$script:TargetObserved = $false

function Convert-NumberOrNull([string]$text) {
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    $value = 0d
    if ([double]::TryParse($text, [System.Globalization.NumberStyles]::Float,
            [System.Globalization.CultureInfo]::InvariantCulture, [ref]$value)) {
        return $value
    }
    return $null
}

function Get-PrometheusAggregate([string]$text, [string]$name, [ValidateSet('sum', 'max', 'first')][string]$mode = 'first') {
    if (-not $text) { return $null }
    $values = [System.Collections.Generic.List[double]]::new()
    foreach ($line in ($text -split "`n")) {
        $trimmed = $line.Trim()
        if (-not $trimmed -or $trimmed.StartsWith('#')) { continue }
        if (-not ($trimmed.StartsWith("$name{") -or $trimmed.StartsWith("$name "))) { continue }
        $parts = $trimmed -split '\s+'
        if ($parts.Count -lt 2) { continue }
        $value = Convert-NumberOrNull $parts[-1]
        if ($null -ne $value) { $values.Add([double]$value) }
    }
    if ($values.Count -eq 0) { return $null }
    switch ($mode) {
        'sum' { return ($values | Measure-Object -Sum).Sum }
        'max' { return ($values | Measure-Object -Maximum).Maximum }
        default { return $values[0] }
    }
}

function Get-ProcessTreeSample([int]$RootPid, [bool]$StopOnExit) {
    $procMap = @{}
    try {
        foreach ($p in Get-CimInstance -ClassName Win32_Process -ErrorAction Stop) {
            $procMap[[int]$p.ProcessId] = $p
        }
    }
    catch {
        return [ordered]@{ found = $false; exited = $false; workingSet = $null; privateBytes = $null; cpuSeconds = $null; threads = $null; handles = $null }
    }

    if ($RootPid -le 0 -or -not $procMap.ContainsKey($RootPid)) {
        return [ordered]@{ found = $false; exited = $StopOnExit; workingSet = $null; privateBytes = $null; cpuSeconds = $null; threads = $null; handles = $null }
    }

    $tree = [System.Collections.Generic.HashSet[int]]::new()
    [void]$tree.Add($RootPid)
    $changed = $true
    while ($changed) {
        $changed = $false
        foreach ($p in $procMap.Values) {
            $ppid = [int]$p.ParentProcessId
            if ($tree.Contains($ppid) -and -not $tree.Contains([int]$p.ProcessId)) {
                [void]$tree.Add([int]$p.ProcessId)
                $changed = $true
            }
        }
    }

    $workingSet = 0L
    $privateBytes = 0L
    $cpuSeconds = 0d
    $threads = 0
    $handles = 0
    foreach ($processId in $tree) {
        $p = $procMap[$processId]
        $workingSet += [long]$p.WorkingSetSize
        $privateBytes += [long]$p.PageFileUsage * 1024L
        $cpuSeconds += ([double]$p.UserModeTime + [double]$p.KernelModeTime) / 1e7
        $threads += [int]$p.ThreadCount
        $handles += [int]$p.HandleCount
    }
    return [ordered]@{
        found = $true
        exited = $false
        workingSet = $workingSet
        privateBytes = $privateBytes
        cpuSeconds = $cpuSeconds
        threads = $threads
        handles = $handles
    }
}

function Get-ServerRootPid {
    try {
        $proc = Get-Process -Name $ServerProcessName -ErrorAction Stop | Sort-Object Id | Select-Object -First 1
        return [int]$proc.Id
    }
    catch { return 0 }
}

function Get-PrometheusText {
    if ($TargetPid -gt 0) { return '' }
    try {
        $headers = @{}
        $token = if ($BearerToken) { $BearerToken } else { $MetricsToken }
        if ($token) { $headers.Authorization = "Bearer $token" }
        return (Invoke-WebRequest -Uri "$($ServerUrl.TrimEnd('/'))/metrics" -Headers $headers -TimeoutSec 5 -UseBasicParsing).Content
    }
    catch { return '' }
}

function New-MetricsSample {
    $now = Get-Date
    $rootPid = if ($TargetPid -gt 0) { $TargetPid } else { Get-ServerRootPid }
    $tree = Get-ProcessTreeSample -RootPid $rootPid -StopOnExit ([bool]$StopWhenProcessExits -and $TargetPid -gt 0)
    if ($tree.found) {
        $script:TargetObserved = $true
        if ($script:LastRootPid -gt 0 -and $rootPid -ne $script:LastRootPid) { $script:RestartCount++ }
        $script:LastRootPid = $rootPid
    }
    elseif (-not $tree.exited -and $TargetPid -gt 0 -and -not $script:TargetObserved) {
        $script:LastRootPid = 0
    }

    $metricsText = Get-PrometheusText
    $reachable = [bool]$metricsText

    $gc0 = Get-PrometheusAggregate $metricsText 'scada_process_gc_gen0_total' 'first'
    $gc1 = Get-PrometheusAggregate $metricsText 'scada_process_gc_gen1_total' 'first'
    $gc2 = Get-PrometheusAggregate $metricsText 'scada_process_gc_gen2_total' 'first'
    $workingSet = $tree.workingSet
    if ($null -eq $workingSet) { $workingSet = Get-PrometheusAggregate $metricsText 'scada_process_working_set_bytes' 'first' }
    $threads = $tree.threads
    if ($null -eq $threads) { $threads = Get-PrometheusAggregate $metricsText 'scada_process_thread_count' 'first' }
    $cpu = $tree.cpuSeconds
    if ($null -eq $cpu) { $cpu = Get-PrometheusAggregate $metricsText 'scada_process_cpu_seconds_total' 'first' }

    $realtimeP95 = Get-PrometheusAggregate $metricsText 'scada_collector_latency_p95_ms' 'max'
    $sample = [ordered]@{
        tsUtc = $now.ToUniversalTime().ToString('o')
        timestampUtc = $now.ToUniversalTime().ToString('o')
        source = if ($TargetPid -gt 0) { 'process-tree' } else { 'server-metrics' }
        targetPid = if ($rootPid -gt 0) { $rootPid } else { $null }
        serverPid = if ($rootPid -gt 0) { $rootPid } else { $null }
        processRestartCount = $script:RestartCount
        cpuSeconds = $cpu
        memoryWorkingSetBytes = $workingSet
        privateMemoryBytes = $tree.privateBytes
        gcGen0 = $gc0
        gcGen1 = $gc1
        gcGen2 = $gc2
        threadCount = $threads
        fileHandleCount = $tree.handles
        configDbBytes = Get-PrometheusAggregate $metricsText 'scada_config_db_bytes' 'first'
        runtimeDbBytes = $null
        historyDbBytes = Get-PrometheusAggregate $metricsText 'scada_history_db_bytes' 'first'
        historyWriteRateRowsPerSec = Get-PrometheusAggregate $metricsText 'scada_history_write_rate_per_second' 'first'
        queryP95Ms = $null
        queryP99Ms = $null
        realtimeLatencyP95Ms = $realtimeP95
        alarmTriggerLatencyMs = $null
        collectionTimeoutCount = Get-PrometheusAggregate $metricsText 'scada_device_comm_failures_total' 'sum'
        gatewayOfflineCacheCount = Get-PrometheusAggregate $metricsText 'scada_gateway_pending_batches_total' 'first'
        dataMissingCount = Get-PrometheusAggregate $metricsText 'scada_history_writer_reconciliation_unaccounted' 'first'
        dataDuplicateCount = $null
        controlDuplicateCommands = Get-PrometheusAggregate $metricsText 'scada_control_duplicate_commands_total' 'first'
        metricsEndpointReachable = $reachable
    }

    $optional = @('privateMemoryBytes', 'gcGen0', 'gcGen1', 'gcGen2', 'configDbBytes', 'runtimeDbBytes',
        'historyDbBytes', 'historyWriteRateRowsPerSec', 'queryP95Ms', 'queryP99Ms', 'realtimeLatencyP95Ms',
        'alarmTriggerLatencyMs', 'collectionTimeoutCount', 'gatewayOfflineCacheCount', 'dataMissingCount',
        'dataDuplicateCount', 'controlDuplicateCommands')
    $sample.pendingFields = @($optional | Where-Object { $null -eq $sample[$_] })
    return $sample
}

$modeText = if ($TargetPid -gt 0) { "process-tree(pid=$TargetPid)" } else { 'server-metrics' }
Write-Host "[endurance-metrics] 模式=$modeText，采样间隔 ${interval}s，持续 ${DurationSeconds}s，输出 $outFile"
$nextSample = [DateTime]::UtcNow
while ((Get-Date) -lt $deadline) {
    $now = [DateTime]::UtcNow
    if ($TargetPid -gt 0 -and $StopWhenProcessExits) {
        $alive = Get-Process -Id $TargetPid -ErrorAction SilentlyContinue
        if (-not $alive -and ($script:TargetObserved -or (Get-Date) -gt $startedAt.AddSeconds(5))) { break }
    }
    if ($now -ge $nextSample) {
        $sample = New-MetricsSample
        Add-Content -LiteralPath $outFile -Value ($sample | ConvertTo-Json -Compress -Depth 4) -Encoding utf8
        $nextSample = $now.AddSeconds($interval)
    }
    Start-Sleep -Milliseconds 500
}
$sampleCount = @(Get-Content -LiteralPath $outFile -ErrorAction SilentlyContinue).Count
Write-Host "[endurance-metrics] 采样完成：$outFile（$sampleCount 条）"
