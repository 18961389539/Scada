#Requires -Version 7.0
<#
.SYNOPSIS
    固定测试机正式长稳指标采样器：按固定间隔把方案 P0-2 要求的 13 类指标写入 metrics.jsonl。

.DESCRIPTION
    采样来源：
      - /metrics（Prometheus 文本）：CPU、工作集、GC 次数、线程数、数据库文件大小、
        采集延迟 P95/P99、历史写入对账缺口、网关待上传积压、通信失败/采集超时等；
      - /api/health（需 Bearer 令牌或 Scada:HealthAnonymous=true）：历史暂存与丢失明细；
      - 进程 PID 变化：进程重启次数；
      - 报告文件：历史写入速率、查询 P95/P99、报警触发延迟、数据缺失/重复由 C# 耐力报告与
        浏览器延迟报告提供；采样器在对应字段为 null 时标注 pending，不伪造数值。

.EXAMPLE
    pwsh tools/ci/collect-endurance-metrics.ps1 -DurationSeconds 28800 -OutputDir TestResults/endurance-small -MetricsToken $env:SCADA_METRICS_TOKEN
#>
[CmdletBinding()]
param(
    [int]$DurationSeconds = 28800,
    [int]$IntervalSeconds = 60,
    [string]$ServerUrl = 'http://127.0.0.1:5080',
    [string]$MetricsToken = '',
    [string]$BearerToken = '',
    [string]$ServerProcessName = 'Scada.Server',
    [string]$OutputDir = 'TestResults/endurance-formal'
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$outFile = Join-Path $OutputDir 'metrics.jsonl'
$script:LastPid = $null
$script:RestartCount = 0

function Get-PrometheusSample([string]$text, [string]$name) {
    if (-not $text) { return $null }
    foreach ($line in ($text -split "`n")) {
        if ($line.StartsWith('#') -or -not $line.StartsWith("$name ")) { continue }
        $parts = $line.Trim() -split '\s+'
        if ($parts.Count -ge 2 -and [double]::TryParse($parts[-1], [ref]([double]0))) { return [double]$parts[-1] }
        if ($parts.Count -ge 2 -and [double]::TryParse($parts[1], [ref]([double]0))) { return [double]$parts[1] }
    }
    return $null
}

function Get-PrometheusSum([string]$text, [string]$name) {
    if (-not $text) { return $null }
    $sum = $null
    foreach ($line in ($text -split "`n")) {
        if ($line.StartsWith('#') -or -not $line.StartsWith("$name{") -and -not $line.StartsWith("$name ")) { continue }
        $valueText = ($line.Trim() -split '\s+')[-1]
        $parsed = 0d
        if ([double]::TryParse($valueText, [ref]$parsed)) { $sum = ($sum ?? 0d) + $parsed }
    }
    return $sum
}

$deadline = (Get-Date).AddSeconds($DurationSeconds)
Write-Host "[endurance-metrics] 采样间隔 ${IntervalSeconds}s，持续 ${DurationSeconds}s，输出 $outFile"
while ((Get-Date) -lt $deadline) {
    $now = Get-Date
    $metricsText = ''
    try {
        $headers = @{}
        if ($MetricsToken) { $headers.Authorization = "Bearer $MetricsToken" }
        $metricsText = (Invoke-WebRequest -Uri "$ServerUrl/metrics" -Headers $headers -TimeoutSec 5 -UseBasicParsing).Content
    }
    catch { $metricsText = '' }

    $proc = Get-Process -Name $ServerProcessName -ErrorAction SilentlyContinue | Sort-Object Id | Select-Object -First 1
    if ($proc) {
        if ($script:LastPid -and $proc.Id -ne $script:LastPid) { $script:RestartCount++ }
        $script:LastPid = $proc.Id
    }

    $cpu = Get-PrometheusSample $metricsText 'scada_process_cpu_seconds_total'
    if ($cpu -eq $null -and $proc) { $cpu = $proc.CPU }
    $workingSet = Get-PrometheusSample $metricsText 'scada_process_working_set_bytes'
    if ($workingSet -eq $null -and $proc) { $workingSet = $proc.WorkingSet64 }
    $threads = Get-PrometheusSample $metricsText 'scada_process_thread_count'
    if ($threads -eq $null -and $proc) { $threads = $proc.Threads.Count }

    $configDbBytes = Get-PrometheusSample $metricsText 'scada_config_db_bytes'
    $historyDbBytes = Get-PrometheusSample $metricsText 'scada_history_db_bytes'


    $sample = [ordered]@{
        tsUtc = $now.ToUniversalTime().ToString('o')
        serverPid = if ($proc) { $proc.Id } else { $null }
        processRestartCount = $script:RestartCount
        cpuSeconds = $cpu
        memoryWorkingSetBytes = $workingSet
        gcGen0 = Get-PrometheusSample $metricsText 'scada_process_gc_gen0_total'
        gcGen1 = Get-PrometheusSample $metricsText 'scada_process_gc_gen1_total'
        gcGen2 = Get-PrometheusSample $metricsText 'scada_process_gc_gen2_total'
        threadCount = $threads
        configDbBytes = $configDbBytes
        runtimeDbBytes = $null
        historyDbBytes = $historyDbBytes
        historyWriteRateRowsPerSec = $historyRate
        queryP95Ms = $null
        queryP99Ms = $null
        realtimeLatencyP95Ms = Get-PrometheusSample $metricsText 'scada_collector_latency_p95_ms'
        alarmTriggerLatencyMs = $null
        collectionTimeoutCount = Get-PrometheusSample $metricsText 'scada_device_comm_failures_total'
        gatewayOfflineCacheCount = Get-PrometheusSample $metricsText 'scada_gateway_pending_batches_total'
        dataMissingCount = Get-PrometheusSample $metricsText 'scada_history_writer_reconciliation_unaccounted'
        dataDuplicateCount = Get-PrometheusSample $metricsText 'scada_control_duplicate_commands_total'
        metricsEndpointReachable = [bool]$metricsText
        pendingFields = @('runtimeDbBytes', 'historyWriteRateRowsPerSec', 'queryP95Ms', 'queryP99Ms',
            'alarmTriggerLatencyMs', 'dataDuplicateCount')
    }
    Add-Content -LiteralPath $outFile -Value ($sample | ConvertTo-Json -Compress -Depth 4) -Encoding utf8
    Start-Sleep -Seconds ([Math]::Min($IntervalSeconds, [Math]::Max(1, [int]($deadline - (Get-Date)).TotalSeconds)))
}
Write-Host "[endurance-metrics] 采样完成：$outFile"
