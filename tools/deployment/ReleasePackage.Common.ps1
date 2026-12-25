#requires -Version 7.2
# 发布包统一验签与完整性校验：Server / Gateway / Desktop 安装、升级脚本共用。
# 任何一项失败都抛错，由调用方在改动目录、服务或 current 联接之前拒绝安装。
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:ReleasePackageMetadata = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@('release-manifest.json', 'release-manifest.sig', 'SHA256SUMS.txt', 'checksums.txt'),
    [StringComparer]::OrdinalIgnoreCase)

function Test-ReleasePackageSignature {
    param(
        [Parameter(Mandatory)][string]$PackagePath,
        [Parameter(Mandatory)][string]$PublicKeyPath
    )
    $root = (Resolve-Path -LiteralPath $PackagePath).Path.TrimEnd('\', '/')
    $manifestPath = Join-Path $root 'release-manifest.json'
    $signaturePath = Join-Path $root 'release-manifest.sig'
    if (-not (Test-Path -LiteralPath $PublicKeyPath -PathType Leaf)) { throw '已要求签名校验，但公钥文件不存在或不可读，已拒绝安装。' }
    if (-not (Test-Path -LiteralPath $signaturePath -PathType Leaf)) { throw '发布包缺少 release-manifest.sig，无法验证发布者真实性，已拒绝安装。' }
    try {
        $rsa = [System.Security.Cryptography.RSA]::Create()
        try {
            $rsa.ImportFromPem((Get-Content -LiteralPath $PublicKeyPath -Raw -Encoding utf8))
            $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
            $signatureBytes = [Convert]::FromBase64String(((Get-Content -LiteralPath $signaturePath -Raw -Encoding ascii) -replace '\s+', ''))
            $valid = $rsa.VerifyData($manifestBytes, $signatureBytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
        } finally { $rsa.Dispose() }
    } catch {
        throw "发布包签名校验异常：$($_.Exception.Message)，已拒绝安装。"
    }
    if (-not $valid) { throw '发布包发布者签名不匹配（清单被替换或签名密钥不一致），已拒绝安装。' }
}

function Test-ReleasePackage {
    param(
        [Parameter(Mandatory)][string]$PackagePath,
        [string]$ExpectedProduct = '',
        [string]$ExpectedVersion = '',
        [string[]]$RequiredFiles = @(),
        [switch]$RequireSignature,
        [string]$PublicKeyPath = '',
        [switch]$RequireMetadata
    )
    if (-not (Test-Path -LiteralPath $PackagePath -PathType Container)) { throw "发布包目录不存在：$PackagePath，已拒绝安装。" }
    $root = (Resolve-Path -LiteralPath $PackagePath).Path.TrimEnd('\', '/')
    $manifestPath = Join-Path $root 'release-manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw '发布包缺少 release-manifest.json，已拒绝安装。' }
    try { $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable }
    catch { throw "发布包清单无法解析：$($_.Exception.Message)，已拒绝安装。" }
    if ($manifest -isnot [System.Collections.IDictionary]) { throw '发布包清单格式不正确，已拒绝安装。' }
    if ($manifest['format'] -ne 1) { throw "发布包清单格式不受支持（format=$($manifest['format'])），已拒绝安装。" }
    if ($ExpectedProduct -and [string]$manifest['product'] -cne $ExpectedProduct) {
        throw "发布包产品不匹配：期望 $ExpectedProduct，实际 $($manifest['product'])，已拒绝安装。"
    }
    $version = [string]$manifest['version']
    if ([string]::IsNullOrWhiteSpace($version)) { throw '发布包清单缺少版本号，已拒绝安装。' }
    if ($ExpectedVersion -and $version -ne $ExpectedVersion.Trim()) {
        throw "发布包版本不匹配：清单版本 $version，期望 $ExpectedVersion，已拒绝安装。"
    }
    $commit = [string]$manifest['commit']
    if ($RequireMetadata -and ($commit -notmatch '^[0-9a-fA-F]{40}$' -or [string]$manifest['revision'] -ne $commit)) {
        throw '发布包清单缺少有效的构建提交号，已拒绝安装。'
    }
    if ($RequireMetadata -and ($manifest['dependenciesFile'] -ne 'dependencies.json' -or $manifest['dependencies'] -isnot [System.Collections.IEnumerable])) {
        throw '发布包清单缺少依赖清单，已拒绝安装。'
    }
    if ($RequireMetadata -and (-not $manifest['sbom'] -or $manifest['sbom']['file'] -ne 'sbom.cdx.json')) {
        throw '发布包清单缺少 SBOM 引用，已拒绝安装。'
    }
    if ($RequireMetadata) {
        foreach ($metadataFile in @('build-info.json', 'release-notes.md', 'sbom.spdx.json', 'migration-report.json')) {
            if (-not $manifest['files'].Contains($metadataFile)) {
                throw "发布包缺少必需元数据 $metadataFile，已拒绝安装。"
            }
        }
        if (-not (Test-Path -LiteralPath (Join-Path $root 'checksums.txt') -PathType Leaf)) {
            throw '发布包缺少 checksums.txt，已拒绝安装。'
        }
        try { $buildInfo = Get-Content -LiteralPath (Join-Path $root 'build-info.json') -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable }
        catch { throw "build-info.json 无法解析：$($_.Exception.Message)，已拒绝安装。" }
        if ([string]$buildInfo['version'] -cne $version) {
            throw "build-info.json 版本 $($buildInfo['version']) 与发布包版本 $version 不一致，已拒绝安装。"
        }
        if (-not $commit.StartsWith([string]$buildInfo['commit'], [StringComparison]::OrdinalIgnoreCase)) {
            throw "build-info.json 提交号 $($buildInfo['commit']) 与发布提交 $commit 不一致，已拒绝安装。"
        }
    }
    if ($manifest['algorithm'] -ne 'SHA256') { throw "发布包清单哈希算法不受支持（$($manifest['algorithm'])），已拒绝安装。" }

    if ($RequireSignature) {
        if ([string]::IsNullOrWhiteSpace($PublicKeyPath)) { throw '已要求发布者签名校验，但未提供公钥文件，已拒绝安装。' }
        Test-ReleasePackageSignature -PackagePath $root -PublicKeyPath $PublicKeyPath
    }

    $files = $manifest['files']
    if ($files -isnot [System.Collections.IDictionary] -or $files.Count -eq 0) { throw '发布包清单缺少文件列表，已拒绝安装。' }
    foreach ($required in $RequiredFiles) {
        if (-not $files.Contains($required)) { throw "发布包缺少必需文件 $required，已拒绝安装。" }
    }
    $listed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($rel in $files.Keys) {
        $normalized = ([string]$rel).Replace('\', '/')
        if ([string]::IsNullOrWhiteSpace($normalized) -or $normalized.StartsWith('/') -or $normalized -match '(^|/)\.\.(/|$)' -or $normalized -match '^[A-Za-z]:') {
            throw "发布包清单包含非法路径 $rel，已拒绝安装。"
        }
        if ($script:ReleasePackageMetadata.Contains($normalized)) { throw "发布包清单不应包含元数据文件 $normalized，已拒绝安装。" }
        $full = [System.IO.Path]::GetFullPath((Join-Path $root $normalized))
        if (-not $full.StartsWith($root + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "发布包清单路径越界：$rel，已拒绝安装。"
        }
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "发布包缺少文件 $normalized，已拒绝安装。" }
        $actual = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne ([string]$files[$rel]).Trim().ToLowerInvariant()) {
            throw "发布包文件 $normalized 校验和不匹配（可能被篡改或复制不完整），已拒绝安装。"
        }
        [void]$listed.Add($normalized)
    }
    $reparse = [System.IO.FileAttributes]::ReparsePoint
    foreach ($item in Get-ChildItem -LiteralPath $root -Recurse -Force) {
        if ($item.Attributes -band $reparse) { throw "发布包不允许包含链接：$($item.FullName)，已拒绝安装。" }
        if ($item.PSIsContainer) { continue }
        $relative = [System.IO.Path]::GetRelativePath($root, $item.FullName).Replace('\', '/')
        if ($script:ReleasePackageMetadata.Contains($relative)) { continue }
        if (-not $listed.Contains($relative)) { throw "发布包包含清单外文件 $relative，已拒绝安装。" }
    }
    foreach ($sumsName in @('SHA256SUMS.txt', 'checksums.txt')) {
        $sumsFile = Join-Path $root $sumsName
        if (-not (Test-Path -LiteralPath $sumsFile -PathType Leaf)) { continue }
        $sums = Get-Content -LiteralPath $sumsFile -Encoding ascii
        foreach ($line in $sums) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $match = [regex]::Match($line, '^([0-9a-fA-F]{64}) {2}(.+)$')
            if (-not $match.Success) { throw "$sumsName 存在无法解析的行，已拒绝安装。" }
            $path = Join-Path $root $match.Groups[2].Value.Replace('/', [System.IO.Path]::DirectorySeparatorChar)
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "$sumsName 引用文件缺失：$($match.Groups[2].Value)，已拒绝安装。" }
            $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($actual -ne $match.Groups[1].Value.ToLowerInvariant()) { throw "$sumsName 摘要不匹配：$($match.Groups[2].Value)，已拒绝安装。" }
        }
    }
    return $manifest
}
