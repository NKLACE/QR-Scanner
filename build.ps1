# QuickScan 一键构建脚本（在 Windows 上运行）
# 用法：
#   .\build.ps1                  # 免安装版（推荐），产出 dist\QuickScan-win-x64\ + zip
#   .\build.ps1 -Arch x86        # 32 位
#   .\build.ps1 -Arch arm64      # ARM64
#   .\build.ps1 -Msix            # 额外尝试 MSIX 安装包

[CmdletBinding()]
param(
    [ValidateSet('x64', 'x86', 'arm64')]
    [string]$Arch = 'x64',

    [switch]$Msix,

    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\QuickScan\QuickScan.csproj'
$dist = Join-Path $root 'dist'
$rid = "win-$Arch"
$platform = switch ($Arch) { 'x64' { 'x64' } 'x86' { 'x86' } 'arm64' { 'ARM64' } }

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '未找到 dotnet CLI。请先安装 .NET 8 SDK：https://dotnet.microsoft.com/download/dotnet/8.0'
}

$sdkVersion = (dotnet --version).Trim()
Write-Host "dotnet SDK: $sdkVersion" -ForegroundColor Cyan

if ([int]($sdkVersion.Split('.')[0]) -lt 8) {
    throw "需要 .NET 8 或更高版本的 SDK，当前为 $sdkVersion"
}

if (-not (Test-Path $dist)) { New-Item -ItemType Directory -Path $dist | Out-Null }

if ($Msix) {
    Write-Host "==> 构建 MSIX ($platform)" -ForegroundColor Cyan
    dotnet build $project -c $Configuration -p:Platform=$platform `
        -p:WindowsPackageType=MSIX -p:GenerateAppxPackageOnBuild=true `
        -p:AppxBundle=Never -p:AppxPackageSigningEnabled=false

    $appPackages = Get-ChildItem -Path $project -Recurse -Filter '*.msix' -ErrorAction SilentlyContinue |
                  Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($appPackages) {
        Copy-Item $appPackages.FullName (Join-Path $dist $appPackages.Name) -Force
        Write-Host "MSIX 已输出到 dist\$($appPackages.Name)" -ForegroundColor Green
        Write-Host '提示：未签名的 MSIX 需要先安装自签名证书，或在“设置 → 开发者选项”里打开旁加载。' -ForegroundColor Yellow
    }
    else {
        Write-Warning '没有找到 .msix 产物，MSIX 分支可能失败。请改用免安装版：.\build.ps1'
    }
    return
}

$outDir = Join-Path $dist "QuickScan-$rid"
if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }

Write-Host "==> 发布免安装版 ($rid, 自包含 + Windows App SDK 自包含)" -ForegroundColor Cyan
dotnet publish $project `
    -c $Configuration `
    -r $rid `
    -p:Platform=$platform `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    --self-contained true `
    -o $outDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }

# 附带一份使用说明
$readme = Join-Path $root 'README.md'
if (Test-Path $readme) { Copy-Item $readme (Join-Path $outDir 'README.md') -Force }

$zipPath = Join-Path $dist "QuickScan-$rid.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal

Write-Host ''
Write-Host "完成：" -ForegroundColor Green
Write-Host "  可执行文件  $(Join-Path $outDir 'QuickScan.exe')"
Write-Host "  压缩包      $zipPath"
Write-Host ''
Write-Host '首次运行提示：会创建 %LOCALAPPDATA%\QuickScan\settings.json，默认快捷键 Ctrl+Alt+S（屏幕）/ Ctrl+Alt+C（摄像头）。' -ForegroundColor Gray