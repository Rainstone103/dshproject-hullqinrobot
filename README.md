<div align="center">

# ⚠️ 免责声明 · DISCLAIMER ⚠️

</div>

> <h3 align="center"><span style="color:#D32F2F">🔴 请务必先阅读本节再使用本项目 🔴</span></h3>

> **<span style="color:#D32F2F">1. 未复用任何 hullqin 相关代码。</span>**
> 本项目所有代码均为独立编写，**没有复用、复制、引用 hullqin 的任何源代码、构建产物或私有资源**。与 hullqin 官方及其开发团队**没有任何关系**，未获其授权、认可或背书。
>
> **<span style="color:#D32F2F">2. 未进行任何逆向工程等违规操作。</span>**
> 本项目**没有**对目标网站进行反编译、脱壳、破解、抓包篡改协议、绕过鉴权或任何形式的逆向工程。全部交互仅通过**公开可见的网页 DOM 与公开接口**完成，等价于真人在浏览器里的正常点击操作。
>
> **<span style="color:#D32F2F">3. 滥用服务造成的后果由使用人自行承担。</span>**
> 包括但不限于：因高频操作、多开浏览器、长时间挂机导致的**账号封禁、IP 限制、服务中断、数据丢失**，以及由此引发的任何直接或间接损失。**本项目作者不承担任何责任**，亦不提供任何形式的担保。请自行控制并发与频率，遵守目标网站的服务条款与 robots 协议。
>
> **<span style="color:#D32F2F">4. 仅供学习使用。</span>**
> 本项目仅用于**学习与研究**目的（浏览器自动化、AI 决策、WPF 桌面开发）。**严禁**用于刷分、代打、作弊、商业盈利、干扰其他玩家正常游戏，或任何违反当地法律法规的用途。
>
> **<span style="color:#D32F2F">5. 如权利人认为本项目侵犯其权益，请联系删除。</span>**
> 本项目无意侵犯任何方的合法权益。若 hullqin 官方或任何权利人认为本项目不妥，请通过 Issue 联系，作者将**立即停止分发并删除相关内容**。

---

# 桌游 AI 对局台

<p>
  <img alt="version" src="https://img.shields.io/badge/version-1.5.2-blue">
  <img alt="platform" src="https://img.shields.io/badge/platform-Windows%2010%2F11-lightgrey">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-8.0-purple">
  <img alt="license" src="https://img.shields.io/badge/license-MIT-green">
</p>

**当前版本：v1.5.2**

## 下载安装

去 [Releases](https://github.com/Rainstone103/dshproject-hullqinrobot/releases/latest) 下载 `RailwayTour-Setup-x.y.z.exe`，双击安装即可。

- **无需另装 .NET 运行时**（安装包自带 .NET 8 自包含运行时）
- 系统要求：Windows 10 1809 及以上（需要 WebView2 运行时；Win11 已内置）
- 安装到当前用户目录，**不需要管理员权限**
- **自动在桌面创建快捷方式**；若桌面已有旧版快捷方式，会直接替换成新版本
- 卸载：设置 → 应用 → 「桌游 AI 对局台」；用户设置与回放保留在 `%LOCALAPPDATA%\RailwayTour`

给 [hullqin 网页桌游](https://game.hullqin.cn) 加上「多个 AI 同桌对战」的 Windows 桌面客户端。

支持 **铁路环游（美国版 / 欧洲版）**、**卡坦岛**、**牛头王**、**截码战** 和 **拉密**。每个 AI 是一个独立的浏览器实例（独立 UA、独立 Cookie），由大模型或内置本地算法驱动，在网页上真实点击操作，和真人玩家同房对局。

纯 AI 对局也能跑（AI 斗蛐蛐）；玩家可以从其他设备进同一房间，也可以不参与。

## 支持的游戏

| 游戏 | 地址 | 人数 | 说明 |
|---|---|---|---|
| 铁路环游 · 经典 | `/tlhy` | 2–5 | 收集车厢卡修铁路、接车票 |
| 铁路环游 · 欧洲 | `/tlhyoz` | 2–5 | 欧洲地图与规则 |
| 卡坦岛 | `/ktd` | 2–8 | 采资源、修村庄城市道路 |
| 牛头王 | `/ntw` | 2–16 | 暗选出牌接龙，吃牛头最少者胜 |
| 截码战 | `/jmz` | 4–8 | 红蓝分队猜密码，必须用大模型 |
| 拉密 | `/lm` | 2–4 | 经典版 / 豪华版（8 百搭），拖拽摆牌 |

## 特性

- **三页界面**：主页（开局/座位/模型）、设置（API 池）、回放
- **多 API 池**：每个模型单独配地址、Key、思考强度、单价，按模型分别统计花费
- **每个窗口独立模型**：开局前给每个 AI 选模型，开局后锁定
- **本地算法兜底**：内置启发式 AI，不联网、不花钱；外部模型失败时自动回退
- **AI 窗口只读**：AI 的浏览器窗口不响应真人鼠标键盘；关掉窗口不影响 AI 继续跑
- **明暗主题**：Material Design 3 风格，一键切换
- **回放**：保留最近 5 局，可导出视频和思考文本

## 快速开始

1. 从 [Releases](../../releases) 下载并运行 `RailwayTour.App.exe`（需要 WebView2 运行时，Win10/11 通常自带）
2. 主页选模式 → 输入房间号（留空自动生成）→ 点「开始」
3. 点「+ 添加 AI」加 AI，给它选模型
4. 点「▶ 开始游戏」（房主会自动设人数、等人齐、点开局）

想用真模型，先去「设置」页「导入 API」录入 Key；不配也能玩，默认用本地算法。

## 版本与发布

当前版本 **v1.5.2**，版本号统一在 [`Directory.Build.props`](Directory.Build.props) 里维护，改一处即可。

发布节奏：**每积累 5 个版本发一次 Release**（例如 v1.4.8 → v1.5.2 时打包一次）。
中间的版本只提交代码，不单独发二进制，避免 Releases 页刷屏。

打包命令：

```powershell
# 一步到位：自包含发布 + 生成安装包，产物在 dist\
powershell -ExecutionPolicy Bypass -File packaging\build-release.ps1

# 再把安装包传到 GitHub Releases
powershell -ExecutionPolicy Bypass -File packaging\publish-release.ps1
```

安装包由 [Inno Setup](https://jrsoftware.org/isinfo.php) 生成，脚本在 [`packaging\RailwayTour.iss`](packaging/RailwayTour.iss)。
采用**自包含发布**（`--self-contained true`），安装包约 53 MB，用户无需预装 .NET 运行时。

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

**请先阅读文首的[完整免责声明](#️-免责声明--disclaimer-️)。** 摘要：

- 本项目**未复用** hullqin 的任何代码，与其官方**无任何关系**
- 本项目**未进行**逆向工程、破解或协议篡改，仅通过公开 DOM 操作
- 滥用服务（高频、多开、挂机）导致的封号、限流、服务中断等后果，**由使用人自行承担**
- **仅供学习研究**，严禁刷分、代打、作弊、商业盈利
- 权利人如有异议，联系即删

## 许可

[MIT](LICENSE) —— 可自由使用、修改、分发，但**不提供任何担保**，作者不对使用后果负责。
