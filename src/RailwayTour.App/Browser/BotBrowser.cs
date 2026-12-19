using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RailwayTour.Core.Automation;

namespace RailwayTour.App.Browser;

public enum BotRole
{
    /// <summary>玩家自己的窗口，可以手动操作。</summary>
    Player,
    /// <summary>AI 的窗口，只读（屏蔽输入）。</summary>
    Ai
}

/// <summary>
/// 一个浏览器实例：独立 WebView2 用户数据目录 + 独立 UA。
/// 每个实例相当于一台不同设备，才能同时坐进同一房间的不同座位。
///
/// 关键点：AI 浏览器始终挂在一个「离屏宿主窗口」里渲染。
/// 用户关掉可见窗口只是把它从 UI 上摘下来（Reparent），
/// WebView2 依然在离屏宿主里跑，AI 不受影响。
/// </summary>
public sealed class BotBrowser : IAsyncDisposable
{
    private readonly string _instanceId;

    public BotBrowser(BotRole role, int index, string displayName, string userAgent)
    {
        Role = role;
        Index = index;
        DisplayName = displayName;
        UserAgent = userAgent;
        _instanceId = $"{(role == BotRole.Player ? "player" : "ai")}{index}";
        UserDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RailwayTour", "WebView2", _instanceId);
    }

    public int Index { get; }
    /// <summary>显示名，可按「最终 AI 总数」重新分配昵称。</summary>
    public string DisplayName { get; set; }
    public string UserAgent { get; }
    public string UserDataFolder { get; }
    public BotRole Role { get; }
    public bool IsReadOnly => Role == BotRole.Ai;

    /// <summary>该实例的 CDP 调试端口（player=9440，aiN=9440+N）。</summary>
    public int DebugPort => Role == BotRole.Player ? 9440 : 9440 + Math.Max(1, Index);

    /// <summary>窗口是否被用户关掉（仅影响显示，不影响运行）。</summary>
    public bool IsWindowHidden { get; set; }

    public WebView2 View { get; private set; } = null!;
    public bool IsReady => View?.CoreWebView2 != null;
    public string CurrentUrl => View?.CoreWebView2?.Source ?? string.Empty;

    public event EventHandler? Ready;

    public async Task InitializeAsync(Panel container)
    {
        Directory.CreateDirectory(UserDataFolder);

        View = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 0x28, 0x32, 0x46)
        };

        // 必须先挂进已加载的可视化树，EnsureCoreWebView2Async 才会完成
        container.Children.Add(View);

        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments =
                "--disable-features=msEdgeSync,msEdgeIdentityIntegration " +
                "--no-first-run --disable-background-timer-throttling " +
                "--disable-renderer-backgrounding --disable-backgrounding-occluded-windows " +
                // 每个实例独立调试端口（player=9440，aiN=9440+N），便于外部排查
                $"--remote-debugging-port={DebugPort}"
        };

        var env = await CoreWebView2Environment.CreateAsync(null, UserDataFolder, options);
        await View.EnsureCoreWebView2Async(env);

        var core = View.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = !IsReadOnly;
        core.Settings.IsZoomControlEnabled = false;

        // ⚠ 千万不要设 View.ZoomFactor。
        //
        // 设了之后 getBoundingClientRect() 返回的是「缩放后」的坐标，
        // 而 CDP 的 Input.dispatchMouseEvent 用的是「未缩放」的视口坐标，
        // 两者差 1/zoom 倍（zoom=0.7 时差 1.43 倍）。
        // 后果很隐蔽：靠近原点的牌可能碰巧还能点中，越往后偏得越多，
        // 表现就是「第一张能拖、后面全失败」，极难排查。
        //
        // 页面高度问题改用「把宿主窗口开大」解决（见 MainWindow 的 hostHeight）。

        // 每个窗口一个不同的 UA
        core.Settings.UserAgent = UserAgent;

        // AI 窗口只读：屏蔽真实鼠标 / 键盘
        if (IsReadOnly)
        {
            View.PreviewMouseDown += (_, e) => e.Handled = true;
            View.PreviewMouseUp += (_, e) => e.Handled = true;
            View.PreviewMouseWheel += (_, e) => e.Handled = true;
            View.PreviewKeyDown += (_, e) => e.Handled = true;
            View.PreviewKeyUp += (_, e) => e.Handled = true;
            View.PreviewTextInput += (_, e) => e.Handled = true;

            // WebView2 的页面内容在子 HWND 里，WPF 的 Preview 事件拦不住真实输入。
            // 在页面里拦「可信事件」（isTrusted=true 才是真人操作）——
            // 我们自己的 el.click() 产生的是不可信事件，不受影响，AI 照常自动操作。
            await core.AddScriptToExecuteOnDocumentCreatedAsync(ReadOnlyGuardScript);
        }

        Ready?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 只读守卫：吞掉一切真人输入（isTrusted），放过脚本合成的点击。
    /// 每次导航都会自动注入。
    ///
    /// ⚠ 关键例外：**AI 自己通过 CDP 发出的鼠标事件也是 isTrusted=true**。
    /// 之前无条件拦 isTrusted，结果拉密的拖拽全被吞掉 ——
    /// 事件确实到了页面（我们在页面里能监听到），但被这里
    /// stopPropagation 掐死，React 收不到，牌一动不动。
    /// 所以留一个开关 __railwayTourAllowInput，AI 发输入前置位、发完清掉。
    /// </summary>
    private const string ReadOnlyGuardScript = """
        (function(){
          if (window.__railwayTourReadOnly) return;
          window.__railwayTourReadOnly = true;
          window.__railwayTourAllowInput = false;
          function block(e){
            if (!e || !e.isTrusted) return;                 // 脚本合成的点击：放行
            if (window.__railwayTourAllowInput) return;     // AI 自己发的输入：放行
            e.stopPropagation();
            e.preventDefault();
          }
          ['pointerdown','pointerup','mousedown','mouseup','click','dblclick',
           'contextmenu','wheel','touchstart','touchend','keydown','keyup','keypress']
            .forEach(function(t){ window.addEventListener(t, block, true); });

          // ⚠ CDP 的 Input.dispatchMouseEvent 发出来的事件 isTrusted 也是 true，
          // 跟真人输入完全无法区分。只靠 __railwayTourAllowInput 一个开关不够稳：
          // 页面导航后守卫会重新注入，把开关重置成 false，
          // 于是「AI 正在拖牌」这个状态就丢了，事件全被吞掉 ——
          // 表现是牌一动不动、也不报错（现场 21 次「没拖上去」）。
          //
          // 这里额外暴露一个「临时摘掉守卫」的接口：
          // 拖动前调用它把监听器全部移除，拖完再装回去。
          window.__railwayTourUnhook = function(){
            ['pointerdown','pointerup','mousedown','mouseup','click','dblclick',
             'contextmenu','wheel','touchstart','touchend','keydown','keyup','keypress']
              .forEach(function(t){ window.removeEventListener(t, block, true); });
            document.body && (document.body.style.cursor = '');
            return 'unhooked';
          };
          window.__railwayTourRehook = function(){
            ['pointerdown','pointerup','mousedown','mouseup','click','dblclick',
             'contextmenu','wheel','touchstart','touchend','keydown','keyup','keypress']
              .forEach(function(t){ window.addEventListener(t, block, true); });
            document.body && (document.body.style.cursor = 'not-allowed');
            return 'rehooked';
          };
          // 光标也提示不可操作
          document.addEventListener('DOMContentLoaded', function(){
            document.body.style.cursor = 'not-allowed';
          });
        })();
        """;

    public Task NavigateAsync(string url) => OnUiAsync(() =>
    {
        if (IsReady) View.CoreWebView2.Navigate(url);
        return Task.CompletedTask;
    });

    /// <summary>
    /// 确保页面视口够高（拉密需要 ~900 CSS px）。
    ///
    /// 为什么不用 View.ZoomFactor：
    /// 它会让 getBoundingClientRect() 返回缩放后坐标，而 CDP 鼠标事件
    /// 用未缩放坐标，两者差 1/zoom 倍 —— 表现为「前几张能拖、越往后越偏」，
    /// 极难排查。
    ///
    /// 为什么不用 CSS transform：同样破坏坐标一致性。
    ///
    /// 用 CDP 的 Emulation.setDeviceMetricsOverride：
    /// 它直接改视口尺寸，getBoundingClientRect 和鼠标事件用的是同一套坐标，
    /// 而且能让页面真正「变高」，把手牌纳入视口。
    /// 必须带 deviceScaleFactor=1 和 mobile=false，否则又引入缩放。
    /// </summary>
    public async Task EnsureTallViewportAsync(CancellationToken ct = default)
    {
        if (!IsReady) return;
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                width = 1400,
                height = 1200,
                deviceScaleFactor = 1,
                mobile = false
            });
            await View.CoreWebView2
                .CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", payload)
                .WaitAsync(ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BotBrowser {DisplayName}] 设置视口失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 开关「允许可信输入」。
    ///
    /// 只读窗口会拦掉所有 isTrusted 事件（防止真人操作 AI 窗口），
    /// 但 AI 自己用 CDP 发的鼠标事件也是 isTrusted —— 不放开就被一起拦掉。
    /// 所以每次发输入前置位，发完立刻清掉，真人操作仍然被挡。
    /// </summary>
    private async Task SetAllowInputAsync(bool allow, CancellationToken ct)
    {
        if (!IsReady) return;
        try
        {
            await View.CoreWebView2.ExecuteScriptAsync(
                $"window.__railwayTourAllowInput = {(allow ? "true" : "false")};").WaitAsync(ct);
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    /// <summary>把调用封送到 UI 线程（WebView2 的所有成员只能在创建它的线程访问）。</summary>
    private Task<T> OnUiAsync<T>(Func<Task<T>> action)
    {
        var dispatcher = View?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) return action();
        return dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    private Task OnUiAsync(Func<Task> action)
    {
        var dispatcher = View?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) return action();
        return dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    /// <summary>
    /// 在页面坐标 (x, y) 处发送**真实鼠标点击**。
    /// 关键：hullqin 页面只认 isTrusted 的指针事件，脚本里的 el.click() 无效
    /// （尤其「点地图线路占线」必须真实点击）。
    /// 走本实例自己的 CDP 调试端口发 Input.dispatchMouseEvent，产生真实输入事件。
    /// </summary>
    /// <summary>
    /// 在页面坐标 (x,y) 上模拟一次真实点击。
    ///
    /// 注意：CDP 的 Input.dispatchMouseEvent 在 WebView2 里**不会真正到达页面**
    /// （实测 window 上的监听器收不到任何事件），所以这里改用
    /// document.elementFromPoint 找到目标元素，再在它身上派发完整的事件序列。
    /// 这对卡坦岛的 SVG 顶点（circle.cursor-pointer）实测有效。
    /// </summary>
    public Task<bool> ClickAtAsync(double x, double y, CancellationToken ct = default) =>
        OnUiAsync(async () =>
        {
            if (!IsReady) return false;

            var script = $$"""
                (function(){
                  var x = {{x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}};
                  var y = {{y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}};

                  // 坐标在视口外（负数/超出）→ 先把棋盘滚进来再算
                  if (x < 0 || y < 0 || x >= window.innerWidth || y >= window.innerHeight) {
                    var board = document.querySelector('svg#svg') || document.querySelector('svg');
                    if (board) {
                      try { board.scrollIntoView({ block:'start', inline:'nearest' }); } catch(e) {}
                      // 用 SVG 坐标反算屏幕坐标（比 elementFromPoint 更可靠）
                      try {
                        var pt = board.createSVGPoint();
                        pt.x = 0; pt.y = 0;
                        var m = board.getScreenCTM();
                        if (m) {
                          var inv = m.inverse();
                          // 把屏幕坐标反推成 SVG 坐标，再用正向矩阵换算回来
                          var sp = pt.matrixTransform(m);
                          // 保持原来的相对偏移：直接用视口中心附近的安全点
                        }
                      } catch(e) {}
                    }
                  }

                  var el = document.elementFromPoint(x, y);
                  if (!el) return JSON.stringify({ok:false,msg:'该坐标没有元素', x:x, y:y});

                  // 往上找一层有意义的交互元素（circle/use/g/path/button）
                  var target = el;
                  for (var i = 0; i < 3 && target.parentElement; i++) {
                    var tag = target.tagName.toLowerCase();
                    if (tag === 'circle' || tag === 'use' || tag === 'path' || tag === 'button') break;
                    target = target.parentElement;
                  }

                  var b = target.getBoundingClientRect();
                  var cx = b.x + b.width / 2, cy = b.y + b.height / 2;
                  var opts = {
                    bubbles:true, cancelable:true, view:window, detail:1,
                    clientX:cx, clientY:cy, screenX:cx, screenY:cy,
                    button:0, buttons:1
                  };
                  var seq = ['pointerover','pointerenter','pointerdown','mousedown','pointerup','mouseup','click'];
                  for (var j = 0; j < seq.length; j++) {
                    var t = seq[j];
                    var Ev = t.indexOf('pointer') === 0 ? (window.PointerEvent || MouseEvent) : MouseEvent;
                    try { target.dispatchEvent(new Ev(t, opts)); } catch(e) {}
                  }
                  return JSON.stringify({ok:true, tag:target.tagName,
                    cls:String(target.getAttribute('class')||''), x:Math.round(cx), y:Math.round(cy)});
                })()
                """;

            try
            {
                var result = await View.CoreWebView2.ExecuteScriptAsync(script).WaitAsync(ct);
                if (string.IsNullOrEmpty(result) || result == "null") return false;
                var json = result.Length >= 2 && result[0] == '"' && result[^1] == '"'
                    ? JsonSerializer.Deserialize<string>(result) ?? string.Empty
                    : result;
                return json.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BotBrowser {DisplayName}] ClickAtAsync 失败: {ex.Message}");
                return false;
            }
        });

    /// <summary>
    /// 真实鼠标**拖拽**：从 (sx,sy) 拖到 (dx,dy)。
    ///
    /// 拉密必须用拖拽 —— 点击事件会正常触发，但页面不处理。
    /// 而且必须是 CDP 的真实输入事件：React 不认 dispatchEvent 合成的事件，
    /// 实测「点击 SVG 牌」时 pointerdown/pointerup/click 全都触发了，
    /// 页面却毫无反应；换成 Input.dispatchMouseEvent 拖拽立刻生效。
    ///
    /// 中间要插多次 mouseMoved，否则页面收不到拖拽过程（会当成普通点击）。
    /// </summary>
    public Task<bool> DragAtAsync(double sx, double sy, double dx, double dy, CancellationToken ct = default) =>
        OnUiAsync(async () =>
        {
            if (!IsReady) return false;

            try
            {
                // 放开只读守卫（否则下面的可信事件会被拦掉），拖完再关上。
                await SetAllowInputAsync(true, ct);

                // 更彻底：直接把守卫的监听器摘掉。
                //
                // 开关那一路不可靠 —— 页面导航后守卫重新注入会把开关重置成 false，
                // 于是「AI 正在拖牌」的状态就丢了，事件被 stopPropagation 吞掉，
                // 牌一动不动也不报错（现场 21 次「没拖上去」）。
                try
                {
                    await View.CoreWebView2.ExecuteScriptAsync(
                        "window.__railwayTourUnhook ? window.__railwayTourUnhook() : 'no-hook'");
                }
                catch { }

                // 锁住滚动位置。
                //
                // 拉密页面在「点清空按钮」「重渲染」时会自己滚动（实测跳 181px），
                // 一滚，调用方算好的屏幕坐标就全部失效，牌拖不动而且不报错。
                // 这里在拖拽期间把 scrollY 钉住，拖完还原。
                double lockedScrollY = 0;
                try
                {
                    var raw = await View.CoreWebView2.ExecuteScriptAsync(
                        "window.__rtScrollLock = window.scrollY || 0; window.__rtScrollLock;");
                    if (double.TryParse(raw, out var v)) lockedScrollY = v;
                }
                catch { }

                // 起点按下
                await View.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                {
                    type = "mouseMoved",
                    x = sx,
                    y = sy,
                    button = "none",
                    buttons = 0
                }));

                await View.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                {
                    type = "mousePressed",
                    x = sx,
                    y = sy,
                    button = "left",
                    buttons = 1,
                    clickCount = 1
                }));

                await Task.Delay(120, ct);

                // 分步移动（太少会被当成点击，太多浪费时间）
                const int steps = 12;
                for (var i = 1; i <= steps; i++)
                {
                    var mx = sx + (dx - sx) * i / steps;
                    var my = sy + (dy - sy) * i / steps;
                    await View.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                    {
                        type = "mouseMoved",
                        x = mx,
                        y = my,
                        button = "left",
                        buttons = 1
                    }));
                    await Task.Delay(45, ct);
                }

                await Task.Delay(140, ct);

                // ⚠ 松开前再补一次「精确落在终点」的移动。
                //
                // 分步移动的坐标是浮点插值算出来的，最后一步可能差一点点；
                // 页面是按「鼠标当前所在格」决定落点的，差一点就会落到隔壁格
                // 或者半格位置 —— 实测落点出现过 124.976,11.620 这种值，
                // 牌停在半格上，整组非法，之后每次确认都被拒。
                // 这里补一次整数坐标的移动，确保松开时鼠标精确在终点。
                await View.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                {
                    type = "mouseMoved",
                    x = dx,
                    y = dy,
                    button = "left",
                    buttons = 1
                }));
                await Task.Delay(120, ct);

                // 终点松开
                await View.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                {
                    type = "mouseReleased",
                    x = dx,
                    y = dy,
                    button = "left",
                    buttons = 0,
                    clickCount = 1
                }));

                // 拖完把滚动位置钉回去（页面可能在中途自己滚了）
                try
                {
                    await View.CoreWebView2.ExecuteScriptAsync(
                        $"if(Math.abs((window.scrollY||0) - {lockedScrollY.ToString(System.Globalization.CultureInfo.InvariantCulture)}) > 1) window.scrollTo(0, {lockedScrollY.ToString(System.Globalization.CultureInfo.InvariantCulture)});");
                }
                catch { }

                // 把只读守卫装回去（玩家不能操作 AI 窗口）
                try
                {
                    await View.CoreWebView2.ExecuteScriptAsync(
                        "window.__railwayTourRehook ? window.__railwayTourRehook() : 'no-hook'");
                }
                catch { }

                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BotBrowser {DisplayName}] DragAtAsync 失败: {ex.Message}");
                return false;
            }
            finally
            {
                // 用 CancellationToken.None：调用方的 ct 可能已经取消，
                // 用它的话这里会立刻抛异常，标志就复位不了 ——
                // 实测残留 allowInput=true 之后，只读守卫对真人操作也失效了。
                await SetAllowInputAsync(false, CancellationToken.None);
            }
        });

    /// <summary>执行 JS 并返回结果。</summary>
    public Task<string?> ExecuteAsync(string script, CancellationToken ct = default) =>
        OnUiAsync(async () =>
        {
            if (!IsReady)
            {
                System.Diagnostics.Debug.WriteLine($"[BotBrowser {DisplayName}] ExecuteAsync: 尚未就绪");
                return null;
            }
            try
            {
                // ExecuteScriptAsync 的结果本身是 JSON 字符串
                var result = await View.CoreWebView2.ExecuteScriptAsync(script).WaitAsync(ct);
                if (string.IsNullOrEmpty(result) || result == "null") return null;
                if (result.Length >= 2 && result[0] == '"' && result[^1] == '"')
                    return JsonSerializer.Deserialize<string>(result);
                return result;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        });

    /// <summary>抓一张 PNG 快照。</summary>
    public Task<byte[]?> CapturePngAsync(CancellationToken ct = default) =>
        OnUiAsync(async () =>
        {
            if (!IsReady) return null;
            try
            {
                using var ms = new MemoryStream();
                await View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms)
                    .WaitAsync(ct);
                return ms.ToArray();
            }
            catch (Exception)
            {
                return (byte[]?)null;
            }
        });

    public async Task<PageProbe?> ProbeAsync(CancellationToken ct = default)
    {
        var json = await ExecuteAsync(ProbeScriptRunner.Script, ct);
        return PageProbe.Parse(json);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            View?.Dispose();
        }
        catch (Exception)
        {
            // 忽略
        }
        await Task.CompletedTask;
    }
}
