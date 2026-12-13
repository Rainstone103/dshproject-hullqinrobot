# 用 GitHub API 发布 Release 并上传安装包
#
# 背景：git push 走 github.com:443 不通（DNS 被污染），
# 但 api.github.com 可用，所以代码用 Git Data API 推、附件用 Release API 传。
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File packaging\publish-release.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $root

$repo = 'Rainstone103/dshproject-hullqinrobot'
$api = "https://api.github.com/repos/$repo"

# ---------- token ----------
$keyFile = 'C:\server\github.key'
if (-not (Test-Path $keyFile)) { throw "找不到 $keyFile" }
$token = (Get-Content $keyFile | Where-Object { $_.Trim().Length -gt 0 } | Select-Object -First 1).Trim()

$headers = @{
    'Authorization' = "token $token"
    'Accept'        = 'application/vnd.github+json'
    'User-Agent'    = 'RailwayTour-Release'
}

# ---------- 版本与安装包 ----------
$props = Get-Content 'Directory.Build.props' -Raw -Encoding UTF8
if ($props -notmatch '<Version>([\d\.]+)</Version>') { throw '读不到版本号' }
$version = $Matches[1]

$setup = Get-ChildItem 'dist' -Filter '*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $setup) { throw 'dist 里没有安装包，先跑 build-release.ps1' }

Write-Host "版本: $version" -ForegroundColor Cyan
Write-Host "安装包: $($setup.Name) ($([math]::Round($setup.Length/1MB,2)) MB)" -ForegroundColor Cyan

$tag = "v$version"

# ---------- 创建 release ----------
Write-Host "`n创建 Release $tag ..." -ForegroundColor Cyan

$body = @{
    tag_name         = $tag
    target_commitish = 'main'
    name             = "桌游 AI 对局台 $tag"
    body             = @"
## 桌游 AI 对局台 $tag

用 AI 自动玩 hullqin 上的桌游：卡坦岛、铁路环游（经典/欧洲）、牛头王。

### 下载

下载下面的 ``$($setup.Name)``，双击安装即可。**无需另装 .NET 运行时**（已自带）。

系统要求：Windows 10 1809 及以上（需要 WebView2 运行时，Win11 已内置）。

### 本版内容

- 卡坦岛地图尺寸（小 / 中 / 大）
- 牛头王支持 2~16 人
- 修复「配置不起作用」：React 异步渲染导致校验读旧值、误报失败
- 修复 AI 额外功：修路导航失败时不再乱修，规划线路自动连成一张网
- 模型池支持删除模型（本地算法与最后一个模型受保护）

详见 [提交记录](https://github.com/$repo/commits/main)。
"@
    draft            = $false
    prerelease       = $false
} | ConvertTo-Json -Depth 5

try {
    $release = Invoke-RestMethod -Uri "$api/releases" -Method Post -Headers $headers `
        -Body ([System.Text.Encoding]::UTF8.GetBytes($body)) -ContentType 'application/json; charset=utf-8' `
        -TimeoutSec 60
    Write-Host "  Release 已创建: $($release.html_url)" -ForegroundColor Green
}
catch {
    $msg = $_.Exception.Message
    if ($msg -match 'already_exists') {
        Write-Host "  Release $tag 已存在，取回现有记录" -ForegroundColor Yellow
        $release = Invoke-RestMethod -Uri "$api/releases/tags/$tag" -Headers $headers -TimeoutSec 60
    }
    else { throw }
}

# ---------- 上传附件 ----------
Write-Host "`n上传安装包..." -ForegroundColor Cyan

# 先删同名旧附件（重跑时避免 422）
$existing = Invoke-RestMethod -Uri "$api/releases/$($release.id)/assets" -Headers $headers -TimeoutSec 60
foreach ($a in $existing) {
    if ($a.name -eq $setup.Name) {
        Write-Host "  删除旧附件 $($a.name)" -ForegroundColor Yellow
        Invoke-RestMethod -Uri "$api/releases/assets/$($a.id)" -Method Delete -Headers $headers -TimeoutSec 60
    }
}

$uploadUrl = "https://uploads.github.com/repos/$repo/releases/$($release.id)/assets?name=$([uri]::EscapeDataString($setup.Name))"
$uploadHeaders = @{
    'Authorization'  = "token $token"
    'Accept'         = 'application/vnd.github+json'
    'User-Agent'     = 'RailwayTour-Release'
    'Content-Type'   = 'application/octet-stream'
}

$bytes = [System.IO.File]::ReadAllBytes($setup.FullName)
Write-Host "  上传 $([math]::Round($bytes.Length/1MB,2)) MB ..." -ForegroundColor Cyan

$asset = Invoke-RestMethod -Uri $uploadUrl -Method Post -Headers $uploadHeaders -Body $bytes -TimeoutSec 600

Write-Host "`n完成！" -ForegroundColor Green
Write-Host "  Release: $($release.html_url)" -ForegroundColor Green
Write-Host "  附件:    $($asset.name) ($([math]::Round($asset.size/1MB,2)) MB)" -ForegroundColor Green
Write-Host "  下载:    $($asset.browser_download_url)" -ForegroundColor Green
