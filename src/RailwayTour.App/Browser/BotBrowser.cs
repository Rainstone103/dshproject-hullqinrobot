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
    /// </summary>
    private const string ReadOnlyGuardScript = """
        (function(){
          if (window.__railwayTourReadOnly) return;
          window.__railwayTourReadOnly = true;
          function block(e){
            if (e && e.isTrusted) { e.stopPropagation(); e.preventDefault(); }
          }
          ['pointerdown','pointerup','mousedown','mouseup','click','dblclick',
           'contextmenu','wheel','touchstart','touchend','keydown','keyup','keypress']
            .forEach(function(t){ window.addEventListener(t, block, true); });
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
