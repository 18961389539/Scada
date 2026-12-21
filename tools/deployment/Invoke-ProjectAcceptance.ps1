<#
.SYNOPSIS
    Runs the SCADA pre-delivery project acceptance from a deployment workstation.

.DESCRIPTION
    Calls the server-side read-only acceptance API (POST /api/project-acceptance/runs), prints the
    11-category report, optionally rechecks failed items against the stored snapshot, compares two
    reports, and downloads the PDF/Excel export. The script exits 1 when the acceptance result is
    not "pass" (or "warning" with -AllowWarnings).

    Device write tests are NEVER part of the default flow. They require the explicit -RunWriteTest
    switch together with -WriteTagId, -WriteValue and -ConfirmWriteTest, and call the separate
    POST /api/project-acceptance/write-tests endpoint (Control permission + active control session).

.EXAMPLE
    ./Invoke-ProjectAcceptance.ps1 -ServerUrl http://scada-server:5080 -UserName admin -Password $env:SCADA_PASSWORD
.EXAMPLE
    ./Invoke-ProjectAcceptance.ps1 -ReportId <id> -RecheckFailed -Export pdf -OutputDir .\delivery
.EXAMPLE
    ./Invoke-ProjectAcceptance.ps1 -Compare
#>
[CmdletBinding()]
param(
    [string]$ServerUrl = 'http://127.0.0.1:5080',
    [string]$UserName = 'admin',
    [string]$Password = '',
    [string]$ReportId = '',
    [switch]$RecheckFailed,
    [string]$RuleKey = '',
    [ValidateSet('none', 'xlsx', 'pdf')]
    [string]$Export = 'none',
    [string]$OutputDir = '',
    [switch]$Compare,
    [string]$FromReportId = '',
    [string]$ToReportId = '',
    [switch]$AllowWarnings,
    [switch]$RunWriteTest,
    [int]$WriteTagId = 0,
    [double]$WriteValue = 0,
    [switch]$ConfirmWriteTest
)

$ErrorActionPreference = 'Stop'
$base = $ServerUrl.TrimEnd('/')
if (-not $Password) { $Password = $env:SCADA_ACCEPTANCE_PASSWORD }
if (-not $Password) {
    if ([Environment]::UserInteractive) {
        $secure = Read-Host "Password for $UserName" -AsSecureString
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try { $Password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    } else {
        throw 'Provide -Password or set SCADA_ACCEPTANCE_PASSWORD.'
    }
}

function Invoke-Api {
    param(
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)][string]$Path,
        [object]$Body = $null,
        [hashtable]$Headers = @{},
        [int]$TimeoutSec = 180
    )
    $request = @{
        Method     = $Method
        Uri        = "$base$Path"
        Headers    = $Headers
        TimeoutSec = $TimeoutSec
        ErrorAction = 'Stop'
    }
    if ($null -ne $Body) {
        $request.ContentType = 'application/json'
        $request.Body = $Body | ConvertTo-Json -Depth 12 -Compress
    }
    try {
        return Invoke-RestMethod @request
    } catch {
        $detail = $_.ErrorDetails.Message
        if (-not $detail) { $detail = $_.Exception.Message }
        throw "API $Method $Path failed: $detail"
    }
}

function Format-Timestamp([long]$epochMs) {
    if ($epochMs -le 0) { return '-' }
    return [DateTimeOffset]::FromUnixTimeMilliseconds($epochMs).LocalDateTime.ToString('yyyy-MM-dd HH:mm:ss')
}

function Write-Report([object]$Report) {
    $summary = $Report.summary
    Write-Host ''
    Write-Host ("Project      : {0} (product {1}, config {2})" -f $Report.projectName, $Report.productVersion, $Report.configVersion)
    Write-Host ("Report       : #{0} {1} [{2}] by {3} at {4}" -f $Report.sequence, $Report.id, $Report.kind, $Report.checkedBy, (Format-Timestamp ([long]$Report.checkedTs)))
    Write-Host ("Snapshot     : {0}  Config: {1}  Result: {2}" -f $Report.snapshotHash, $Report.configHash, $Report.resultHash)
    Write-Host ("Verdict      : {0} - {1}" -f $summary.status.ToUpperInvariant(), $summary.resultText)
    Write-Host ("Checks       : {0} total, {1} passed, {2} warnings, {3} failed, {4} errors, {5} notice findings" -f `
            $summary.checks, $summary.passed, $summary.warnings, $summary.failed, $summary.errors, $summary.warningFindings)
    if ($Report.previousReportId) { Write-Host ("Recheck of   : {0} (rules: {1})" -f $Report.previousReportId, (@($Report.recheckedRuleKeys) -join ', ')) }
    Write-Host ''
    foreach ($category in @($Report.categories)) {
        Write-Host ("[{0,-7}] {1}  (pass {2} / warn {3} / fail {4})" -f $category.status.ToUpperInvariant(), $category.name, $category.passed, $category.warnings, $category.failed)
        foreach ($check in @($category.checks)) {
            if ($check.status -eq 'pass') { continue }
            Write-Host ("    [{0}] {1} ({2}) - {3}" -f $check.status.ToUpperInvariant(), $check.name, $check.ruleKey, $check.summary)
            foreach ($finding in @($check.findings)) {
                $targetParts = @($finding.targetType, $finding.targetName)
                if ($null -ne $finding.targetId -and "$($finding.targetId)" -ne '') { $targetParts += "#$($finding.targetId)" }
                $target = (@($targetParts) | Where-Object { $_ }) -join ' | '
                Write-Host ("        - [{0}] {1} | target: {2} | locate: {3}" -f $finding.severity, $finding.title, $target, $finding.linkPath)
                if ($finding.detail) { Write-Host ("          {0}" -f $finding.detail) }
            }
        }
    }
    Write-Host ''
}

try {
    $login = Invoke-Api -Method Post -Path '/api/auth/login' -Body @{ userName = $UserName; password = $Password }
    $token = $login.token
    if (-not $token) { throw 'Login did not return a token.' }
    $headers = @{ Authorization = "Bearer $token" }

    if ($ReportId) {
        $report = Invoke-Api -Method Get -Path "/api/project-acceptance/reports/$([uri]::EscapeDataString($ReportId))" -Headers $headers
    } else {
        $report = Invoke-Api -Method Post -Path '/api/project-acceptance/runs' -Body @{} -Headers $headers
    }

    $writeTestFailed = $false
    if ($RecheckFailed) {
        $checks = @($report.categories | ForEach-Object { $_.checks })
        if ($RuleKey) {
            $keys = @($RuleKey)
        } else {
            $keys = @($checks | Where-Object { $_.status -ne 'pass' } | ForEach-Object { $_.ruleKey })
        }
        if ($keys.Count -eq 0) {
            Write-Host 'No non-pass checks to recheck.'
        } else {
            $recheckBody = @{ ruleKeys = $keys }
            $report = Invoke-Api -Method Post -Path "/api/project-acceptance/reports/$([uri]::EscapeDataString($report.id))/recheck" -Body $recheckBody -Headers $headers
            Write-Host ("Rechecked {0} rule(s) against snapshot {1}." -f $keys.Count, $report.snapshotHash)
        }
    }

    Write-Report $report

    if ($Export -ne 'none') {
        if (-not $OutputDir) { $OutputDir = Join-Path (Get-Location) 'project-acceptance-exports' }
        if (-not (Test-Path -LiteralPath $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null }
        $file = Join-Path $OutputDir ("project-acceptance-{0}-{1}.{2}" -f $report.sequence, $report.id, $Export)
        $exportPath = "/api/project-acceptance/reports/$([uri]::EscapeDataString($report.id))/export?format=$Export"
        try {
            Invoke-WebRequest -Uri "$base$exportPath" -Headers $headers -OutFile $file -TimeoutSec 180 -ErrorAction Stop
        } catch {
            throw "Export download failed: $($_.Exception.Message)"
        }
        Write-Host ("Exported {0} ({1} bytes): {2}" -f $Export.ToUpperInvariant(), (Get-Item -LiteralPath $file).Length, $file)
    } elseif ($OutputDir) {
        if (-not (Test-Path -LiteralPath $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null }
        $jsonFile = Join-Path $OutputDir ("project-acceptance-{0}-{1}.json" -f $report.sequence, $report.id)
        $report | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $jsonFile -Encoding utf8NoBOM
        Write-Host ("Saved report JSON: {0}" -f $jsonFile)
    }

    if ($Compare -or $FromReportId -or $ToReportId) {
        $query = @()
        if ($FromReportId) { $query += "from=$([uri]::EscapeDataString($FromReportId))" }
        if ($ToReportId) { $query += "to=$([uri]::EscapeDataString($ToReportId))" }
        $comparePath = '/api/project-acceptance/compare'
        if ($query.Count -gt 0) { $comparePath += '?' + ($query -join '&') }
        $comparison = Invoke-Api -Method Get -Path $comparePath -Headers $headers
        $summary = $comparison.summary
        Write-Host ("Compare      : {0} -> {1}" -f $comparison.fromId, $comparison.toId)
        Write-Host ("Snapshot same: {0}  Config same: {1}  Results same: {2}" -f $comparison.sameSnapshot, $comparison.sameConfig, $comparison.sameResults)
        Write-Host ("Verdict      : {0}" -f $summary.verdict)
        Write-Host ("Delta        : unchanged {0}, improved {1}, regressed {2}, changed {3}, added {4}, removed {5}, new findings {6}, resolved findings {7}" -f `
                $summary.unchanged, $summary.improved, $summary.regressed, $summary.changed, $summary.added, $summary.removed, $summary.newFindings, $summary.resolvedFindings)
        foreach ($row in @($comparison.checks)) {
            if ($row.change -eq 'unchanged') { continue }
            Write-Host ("    {0}: {1} -> {2} [{3}] ({4} -> {5} findings) {6}" -f $row.ruleKey, $row.fromStatus, $row.toStatus, $row.change, $row.fromFindings, $row.toFindings, $row.name)
        }
        Write-Host ''
    }

    if ($RunWriteTest) {
        if (-not $ConfirmWriteTest) {
            throw 'Write tests act directly on field devices and are independent of read-only acceptance. Pass -ConfirmWriteTest to proceed.'
        }
        if (-not $PSBoundParameters.ContainsKey('WriteTagId') -or -not $PSBoundParameters.ContainsKey('WriteValue')) {
            throw 'Specify -WriteTagId and -WriteValue together with -RunWriteTest.'
        }
        Write-Host 'WARNING: running a standalone device write test (this is NOT part of the read-only acceptance).'
        $writeBody = @{ tagId = [int]$WriteTagId; value = [double]$WriteValue; confirm = $true }
        $writeResult = Invoke-Api -Method Post -Path '/api/project-acceptance/write-tests' -Body $writeBody -Headers $headers
        $writeState = if ($writeResult.success) { 'PASS' } else { 'FAIL' }
        Write-Host ("Write test   : {0} tag #{1} {2} value={3} readBack={4} by {5} source={6}" -f `
                $writeState, $writeResult.tagId, $writeResult.tagName, $writeResult.value, $writeResult.readBack, $writeResult.checkedBy, $writeResult.source)
        if ($writeResult.message) { Write-Host ("Message      : {0}" -f $writeResult.message) }
        if (-not $writeResult.success) { $writeTestFailed = $true }
        Write-Host ''
    }

    $status = "$($report.summary.status)".ToLowerInvariant()
    $accepted = $status -eq 'pass' -or ($status -eq 'warning' -and $AllowWarnings)
    if ($accepted -and -not $writeTestFailed) {
        Write-Host ("PASS: project acceptance {0} -> {1} (report {2})" -f $report.id, $report.summary.resultText, $status)
        exit 0
    }
    Write-Host ("FAIL: project acceptance {0} -> {1} (report {2})" -f $report.id, $report.summary.resultText, $status)
    exit 1
} catch {
    Write-Host ("ERROR: {0}" -f $_.Exception.Message)
    exit 2
}