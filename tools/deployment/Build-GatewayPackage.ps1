#Requires -Version 7.2
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string] $OutputPath,
    [ValidateSet('win-x64', 'win-arm64')][string] $Runtime = 'win-x64',
    [switch] $SelfContained
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not [IO.Path]::IsPathFullyQualified($OutputPath)) { throw '部署包输出须使用绝对路径。' }
$output = [IO.Path]::GetFullPath($OutputPath)
if ((Test-Path -LiteralPath $output) -and @(Get-ChildItem -LiteralPath $output -Force).Count -gt 0) { throw '输出目录非空，拒绝覆盖已有部署包或运行数据。' }
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../src/Scada.Gateway.Host/Scada.Gateway.Host.csproj'))
if (-not $PSCmdlet.ShouldProcess($output, "发布 $Runtime 网关及部署脚本（SelfContained=$([bool]$SelfContained)）")) { return }
& dotnet publish $project -c Release -r $Runtime --self-contained ([bool]$SelfContained).ToString().ToLowerInvariant() -o $output --nologo
if ($LASTEXITCODE -ne 0) { throw '网关发布失败；输出目录保留供排查，请勿作为完整安装包使用。' }
foreach ($name in @('ReleasePackage.Common.ps1', 'GatewayService.Common.ps1', 'Install-GatewayService.ps1', 'Upgrade-GatewayService.ps1',
        'Rollback-GatewayService.ps1', 'Uninstall-GatewayService.ps1', 'Test-GatewayDeployment.ps1', 'Test-GatewayUpgrade.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $output $name)
}
$docsPath = Join-Path $output 'docs'
New-Item -ItemType Directory -Path $docsPath | Out-Null
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '../../docs') -Filter '*.md' | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $docsPath $_.Name) }
$installText = @'
# SCADA Gateway Windows 服务部署包

1. 校验发布包：`node tools/release/verify-release-package.mjs <解压目录> --public-key release-public.pem --product Scada.Gateway`
2. 首次安装（管理员 PowerShell）：
   `pwsh -File Install-GatewayService.ps1 -ProgramPath <解压目录> -DataPath <独立数据目录> -IdentityFile <identity.json> -Start -RequireSignature -PublicKeyPath release-public.pem`
3. 升级（失败自动回退）：
   `pwsh -File Upgrade-GatewayService.ps1 -ProgramPath <新解压目录> -ServiceName ScadaGateway -VersionRoot <快照根> -RequireSignature -PublicKeyPath release-public.pem`
4. 回滚：`pwsh -File Rollback-GatewayService.ps1 -ServiceName ScadaGateway -VersionRoot <快照根>`
5. 卸载：`pwsh -File Uninstall-GatewayService.ps1 -ServiceName ScadaGateway`

数据目录必须与程序目录相互独立且保留；签名或清单校验失败时脚本在改动 SCM 之前拒绝安装。
'@
[IO.File]::WriteAllText((Join-Path $output 'INSTALL.md'), $installText, [Text.UTF8Encoding]::new($false))
Write-Output "部署包：$output"
