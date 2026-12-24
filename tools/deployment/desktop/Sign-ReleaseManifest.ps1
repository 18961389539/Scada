#requires -Version 7.2
<#
.SYNOPSIS 用离线 RSA 私钥为 release-manifest.json 生成分离签名 release-manifest.sig。
离线客户端只保存公钥；私钥留在受控发布环境，不随升级包分发。
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$PackagePath,
  [Parameter(Mandatory)][string]$PrivateKeyPath
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $PackagePath -PathType Container)) { throw "发布包目录不存在：$PackagePath" }
$manifest = Join-Path ([System.IO.Path]::GetFullPath($PackagePath)) 'release-manifest.json'
if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { throw '缺少 release-manifest.json，不能签名' }
if (-not (Test-Path -LiteralPath $PrivateKeyPath -PathType Leaf)) { throw "签名私钥不存在：$PrivateKeyPath" }
$rsa = [System.Security.Cryptography.RSA]::Create()
try {
  $rsa.ImportFromPem((Get-Content -LiteralPath $PrivateKeyPath -Raw -Encoding utf8))
  $bytes = [System.IO.File]::ReadAllBytes($manifest)
  $signature = $rsa.SignData($bytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
  Set-Content -LiteralPath (Join-Path (Split-Path $manifest -Parent) 'release-manifest.sig') -Value ([Convert]::ToBase64String($signature)) -Encoding ascii
} finally { $rsa.Dispose() }
Write-Host "已生成发布清单签名：$(Join-Path (Split-Path $manifest -Parent) 'release-manifest.sig')"
