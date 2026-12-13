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

**界面**

- 适配特殊屏幕比例：窗口按工作区自适应（2880×1920 @200% 也能正常显示），
  左右栏改为弹性宽度，不再写死尺寸

**内置 AI 逻辑（本轮重点）**

- **最长铁路**：车票做完后主动从主干线两端向外延伸，去抢那 10 分奖励。
  修复 `LongestChainAfter` 的真 bug——候选路不在快照里时永远算成「延长 0」，
  导致「优先延长最长链」策略此前从未生效
- **双线双色**：同一对城市的两条平行路颜色不同，现在按手上车卡颜色择优，
  不再规划「恰好排前面但凑不出颜色」的线
- **接车票**：车票全部/即将完成且车卡充足时主动接新票。
  修复分支顺序错误——原「赌暗卡」是无条件返回，接票分支永远走不到
- **接票前先算进路**：按 分数/(1+所需节数) 排序，已连通的必拿、
  修不通的直接排除、高分但绕远路的慎拿。开局三选 2~3，追加三选 1~3
- **修掉 5 个「看起来做了其实没做」的缺陷**：
  ① 无车票规划时乱修孤立路段（额外功真凶）→ 只修能接上自己网的
  ② 抽卡按「地图上所有空路」判断颜色 → 改按车票规划判断
  ③ 灰路单一色不够时返回张数最多的颜色 → 凑不够返回 null
  ④ 追加车票被强行凑到 2 张 → 允许只拿 1 张
  ⑤ 付不起也下发修路动作导致反复重试 → 付不起就改抽卡

**其他**

- 卡坦岛地图尺寸（小 / 中 / 大）、牛头王支持 2~16 人
- 修复「配置不起作用」：React 异步渲染导致校验读旧值、误报失败
- 修复「玩家进入后人数自动变 3 人且改不了」：
  App 层不再覆盖用户选择，房主 AI 设过一次就不再回改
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
