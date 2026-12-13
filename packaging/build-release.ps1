# 生成自包含发布目录 + 安装包
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File packaging\build-release.ps1
#
# 产出：
#   publish\                              自包含运行目录（含 .NET 运行时）
#   dist\RailwayTour-Setup-<版本>.exe     安装包

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $root

# ---------- 版本号 ----------
$props = Get-Content 'Directory.Build.props' -Raw -Encoding UTF8
if ($props -notmatch '<Version>([\d\.]+)</Version>') {
    throw '读不到 Directory.Build.props 里的 Version'
}
$version = $Matches[1]
Write-Host "版本: $version" -ForegroundColor Cyan

# ---------- 清理 ----------
foreach ($d in @('publish', 'dist')) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force }
}

# ---------- 发布（自包含，用户无需装 .NET） ----------
Write-Host "`n[1/3] 发布自包含程序..." -ForegroundColor Cyan
dotnet publish src\RailwayTour.App\RailwayTour.App.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -o publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（$LASTEXITCODE）" }

$exe = Join-Path $root 'publish\RailwayTour.App.exe'
if (-not (Test-Path $exe)) { throw "发布目录里没有 RailwayTour.App.exe" }
$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 2)
Write-Host "  主程序: $sizeMb MB" -ForegroundColor Green

# 统计总大小
$total = (Get-ChildItem publish -Recurse -File | Measure-Object -Property Length -Sum).Sum
Write-Host ("  发布目录共: " + [math]::Round($total / 1MB, 2) + " MB") -ForegroundColor Green

# ---------- 找 ISCC ----------
Write-Host "`n[2/3] 查找 Inno Setup 编译器..." -ForegroundColor Cyan
$candidates = @(
    "${env:TEMP}\inno\app\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "找不到 ISCC.exe，请先安装 Inno Setup" }
Write-Host "  $iscc" -ForegroundColor Green

# ---------- 打安装包 ----------
Write-Host "`n[3/3] 生成安装包..." -ForegroundColor Cyan
& $iscc "/DMyVersion=$version" 'packaging\RailwayTour.iss'
if ($LASTEXITCODE -ne 0) { throw "ISCC 失败（$LASTEXITCODE）" }

$setup = Get-ChildItem dist -Filter '*.exe' | Select-Object -First 1
if (-not $setup) { throw "dist 里没有安装包" }
$setupMb = [math]::Round($setup.Length / 1MB, 2)

Write-Host "`n完成：" -ForegroundColor Green
Write-Host "  安装包: $($setup.FullName)" -ForegroundColor Green
Write-Host "  大小:   $setupMb MB" -ForegroundColor Green
Write-Host "  版本:   $version" -ForegroundColor Green

# 输出给调用方（GitHub 上传用）
Write-Output "SETUP_PATH=$($setup.FullName)"
Write-Output "SETUP_SIZE=$($setup.Length)"
Write-Output "VERSION=$version"
