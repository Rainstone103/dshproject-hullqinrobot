# 桌游 AI 对局台

给 [hullqin 网页桌游](https://game.hullqin.cn) 加上「多个 AI 同桌对战」的 Windows 桌面客户端。

支持 **铁路环游（美国版 / 欧洲版）**、**卡坦岛** 和 **牛头王**。每个 AI 是一个独立的浏览器实例（独立 UA、独立 Cookie），由大模型或内置本地算法驱动，在网页上真实点击操作，和真人玩家同房对局。

纯 AI 对局也能跑（AI 斗蛐蛐）；玩家可以从其他设备进同一房间，也可以不参与。

## 支持的游戏

| 游戏 | 地址 | 人数 | 说明 |
|---|---|---|---|
| 铁路环游 · 经典 | `/tlhy` | 2–5 | 收集车厢卡修铁路、接车票 |
| 铁路环游 · 欧洲 | `/tlhyoz` | 2–5 | 欧洲地图与规则 |
| 卡坦岛 | `/ktd` | 2–8 | 采资源、修村庄城市道路 |
| 牛头王 | `/ntw` | 2–16 | 暗选出牌接龙，吃牛头最少者胜 |

## 特性

- **三页界面**：主页（开局/座位/模型）、设置（API 池）、回放
- **多 API 池**：每个模型单独配地址、Key、思考强度、单价，按模型分别统计花费
- **每个窗口独立模型**：开局前给每个 AI 选模型，开局后锁定
- **本地算法兜底**：内置启发式 AI，不联网、不花钱；外部模型失败时自动回退
- **AI 窗口只读**：AI 的浏览器窗口不响应真人鼠标键盘；关掉窗口不影响 AI 继续跑
- **明暗主题**：Material Design 3 风格，一键切换
- **回放**：保留最近 5 局，可导出视频和思考文本

## 快速开始

1. 从 Releases 下载并运行 `RailwayTour.App.exe`（需要 WebView2 运行时，Win10/11 通常自带）
2. 主页选模式 → 输入房间号（留空自动生成）→ 点「开始」
3. 点「+ 添加 AI」加 AI，给它选模型
4. 点「▶ 开始游戏」（房主会自动设人数、等人齐、点开局）

想用真模型，先去「设置」页「导入 API」录入 Key；不配也能玩，默认用本地算法。

## 项目结构

```
src/RailwayTour.Core/        核心逻辑（无 UI 依赖）
  Ai/                        本地算法、提示词构造
  Automation/                页面探测脚本（JS，嵌入资源）与驱动
  Engine/                    Bot 主循环（铁路 / 卡坦岛）
  Games/                     游戏配置
  Models/                    数据模型
  Settings/                  设置、密钥加密、厂商预设
src/RailwayTour.App/         WPF 界面（MD3 主题）
tests/RailwayTour.Tests/     单元测试
```

## 构建

需要 .NET 8 SDK 和 Windows。

```powershell
dotnet build src\RailwayTour.App\RailwayTour.App.csproj
dotnet test tests\RailwayTour.Tests\RailwayTour.Tests.csproj
```

> 仓库根目录的 `Directory.Build.props` 会把 `obj`/`bin` 重定向到 `%LOCALAPPDATA%\RailwayTourBuild\`。这是为了兼容含特殊字符（如 `...`）的路径 —— MSBuild 的通配符导入在这种路径下会报 MSB4019。

## 实现要点

几个踩过坑、值得记下来的地方：

**WebView2 必须先入可视化树。** `EnsureCoreWebView2Async` 在控件还没挂到已加载的窗口上时会一直挂住。

**AI 窗口的点击要用 JS 派发事件。** CDP 的 `Input.dispatchMouseEvent` 在 WebView2 里对页面完全无效（挂在 `window` 上的监听器收不到任何事件）。现在的做法是 `elementFromPoint` 找到目标元素，再在它身上派发完整的 `pointerdown/mousedown/pointerup/mouseup/click` 序列。

**铁路修建不能点地图。** 地图路线的点击不触发建造，必须用「上一条可修 / 下一条可修」循环选中，再点「XX 修建」，且两次点击之间要等约 130ms 让 React 重渲染。

**卡坦岛的地块是 `<use href="#trN">`。** `g#trN` 在 `<defs>` 里只是模板，`getBoundingClientRect` 全是 0。要拿地块位置必须查 `use`。

**结束回合不要用子串匹配。** 页面上第一个含「结束」的按钮是「结束游戏」，用 `contains('结束')` 会直接把整局终止掉。所有按钮匹配都改成去 emoji 后精确比较。

**React 受控组件不要同步读回状态。** 点完 radio 立刻读 `checked` 会读到旧值，误报失败。确认放到下一轮探测。

**坐下之后阶段会「消失」。** 入座后「可加入座位」和「昵称输入框」都不见了，如果阶段判定只认这两者，状态会变成 Unknown，房主就永远不点开始。要额外判「我已在座位上」。

**牛头王的出牌按钮文字会变。** 未选牌时是「选一张牌打出」，选中后变成「出 7」。所以必须先点牌、再重新按「出 N」找按钮。

## 免责声明

本项目仅用于学习和研究自动化测试与 AI 决策，与 hullqin 官方无关。请遵守目标网站的服务条款，不要用于刷分、作弊或干扰其他玩家。

## 许可

MIT
