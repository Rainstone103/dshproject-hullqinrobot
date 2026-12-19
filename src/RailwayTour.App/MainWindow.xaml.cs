using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RailwayTour.App.Browser;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Engine;
using RailwayTour.Core.Games;
using RailwayTour.Core.Models;
using RailwayTour.Core.Replay;
using RailwayTour.Core.Settings;
using RailwayTour.Core.Usage;

namespace RailwayTour.App;

/// <summary>
/// 一个浏览器「槽位」：玩家或某个 AI。
/// AI 的 WebView2 常驻在离屏宿主窗口里，关掉可见窗口只影响显示。
/// </summary>
public sealed class BrowserSlot : INotifyPropertyChanged
{
    private bool _windowVisible;
    private string _status = "未启动";
    private int _seat;
    private string _lastAction = string.Empty;

    public required BotBrowser Browser { get; init; }
    public required BotRole Role { get; init; }
    public IGameBot? Bot { get; set; }

    public Window? HostWindow { get; set; }
    public Window? ViewWindow { get; set; }

    /// <summary>这个窗口的连续录屏器（开局启动，停止时合成视频）。</summary>
    public RailwayTour.Core.Replay.ScreenRecorder? Recorder { get; set; }

    public string DisplayName => Browser.DisplayName;
    public string UserAgent => Browser.UserAgent;
    public bool IsAi => Role == BotRole.Ai;

    public int Seat
    {
        get => _seat;
        set { _seat = value; OnPropertyChanged(); OnPropertyChanged(nameof(SeatText)); }
    }

    public string SeatText => _seat > 0 ? $"#{_seat}" : "—";

    public string Status
    {
        get => _status;
        set { _status = value; OnPropertyChanged(); }
    }

    public string LastAction
    {
        get => _lastAction;
        set { _lastAction = value; OnPropertyChanged(); }
    }

    public bool WindowVisible
    {
        get => _windowVisible;
        set { _windowVisible = value; OnPropertyChanged(); OnPropertyChanged(nameof(WindowToggleText)); }
    }

    public string WindowToggleText => WindowVisible ? "关闭窗口" : "打开窗口";

    // ---------------------------------------------------------- 每个窗口独立模型与花费

    private ApiEndpoint? _selectedModel;
    private bool _modelSelectable = true;
    private decimal _cost;
    private Currency _costCurrency = Currency.Cny;
    private int _callCount;

    /// <summary>可选的模型列表（设置页里配置的所有 API）。</summary>
    public IReadOnlyList<ApiEndpoint> ModelChoices
    {
        get => _modelChoices;
        set { _modelChoices = value; OnPropertyChanged(); }
    }
    private IReadOnlyList<ApiEndpoint> _modelChoices = Array.Empty<ApiEndpoint>();

    /// <summary>该窗口当前用的模型。</summary>
    public ApiEndpoint? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (ReferenceEquals(_selectedModel, value)) return;
            _selectedModel = value;
            OnPropertyChanged();
        }
    }

    /// <summary>开局后锁定模型，不能再改。</summary>
    public bool ModelSelectable
    {
        get => _modelSelectable;
        set { _modelSelectable = value; OnPropertyChanged(); }
    }

    /// <summary>该窗口累计花费。</summary>
    public decimal Cost
    {
        get => _cost;
        set { _cost = value; OnPropertyChanged(); OnPropertyChanged(nameof(CostText)); }
    }

    public Currency CostCurrency
    {
        get => _costCurrency;
        set { _costCurrency = value; OnPropertyChanged(); OnPropertyChanged(nameof(CostText)); }
    }

    public int CallCount
    {
        get => _callCount;
        set { _callCount = value; OnPropertyChanged(); OnPropertyChanged(nameof(CostText)); }
    }

    /// <summary>花费显示：¥0.0123（12 次）。未配置单价时显示 —。</summary>
    public string CostText
    {
        get
        {
            if (_callCount == 0) return "—";
            var symbol = _costCurrency == Currency.Usd ? "$" : "¥";
            return $"{symbol}{_cost:0.0000}";
        }
    }

    /// <summary>累加一次调用花费。</summary>
    public void AddCost(decimal cost, Currency currency, int calls = 1)
    {
        CostCurrency = currency;
        Cost += cost;
        CallCount += calls;
    }

    private int _promptTokens;
    private int _completionTokens;

    public int PromptTokens => _promptTokens;
    public int CompletionTokens => _completionTokens;
    public int TotalTokens => _promptTokens + _completionTokens;

    /// <summary>累加 token。</summary>
    public void AddTokens(int prompt, int completion)
    {
        _promptTokens += prompt;
        _completionTokens += completion;
        OnPropertyChanged(nameof(PromptTokens));
        OnPropertyChanged(nameof(CompletionTokens));
        OnPropertyChanged(nameof(TotalTokens));
        OnPropertyChanged(nameof(CostText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private AppSettings _settings = new();
    private readonly ObservableCollection<BrowserSlot> _slots = new();

    /// <summary>
    /// 输入法是否正在组字（拼音还没上屏）。
    /// 房间号只收字母数字，组字期间若去过滤会打断输入，
    /// 用户看到的现象是「框里什么都没有、像不能输入」。
    /// </summary>
    private bool _imeComposing;

    /// <summary>
    /// 伪输入框的光标闪烁定时器。
    /// 真实 TextBox 在该模板下画不出插入符，所以自己画一个并让它闪。
    /// </summary>
    private readonly System.Windows.Threading.DispatcherTimer RoomCaretTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(500)
    };
    private readonly List<string> _logLines = new();
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _running;
    private string _replayRoot = string.Empty;
    private ReplaySession? _activeReplay;
    private GameProfile _profile = GameProfile.RailwayUs;
    private BrowserSlot? _playerSlot;
    private readonly UsageLedger _ledger = new();

    public MainWindow()
    {
        InitializeComponent();
        FitToScreen();
        LoadSettings();
        SlotList.ItemsSource = _slots;
        UpdateBackendInfo();
        ShowVersion();
        Closing += OnClosing;

        // 伪输入框的自绘光标
        RoomCaretTimer.Tick += RoomCaretTick;
        SyncRoomDisplay();
    }

    /// <summary>
    /// 按屏幕工作区自适应窗口大小。
    ///
    /// 之前 XAML 里写死 1500x960，在 1366x768、1280x720 或高 DPI 缩放
    /// （125% / 150% / 200%）的屏幕上窗口会超出屏幕，右侧内容被切掉，
    /// 用户反馈「未适配特殊屏幕比」。
    ///
    /// 策略：优先用 1500x960（设计尺寸），但不超过工作区的 92%；
    /// 同时不低于 MinWidth/MinHeight（XAML 里设了 900x600）。
    /// </summary>
    private void FitToScreen()
    {
        // 用工作区（不含任务栏），不是整块屏幕
        var wa = SystemParameters.WorkArea;
        if (wa.Width <= 0 || wa.Height <= 0) return;

        const double designW = 1500, designH = 960;
        const double maxRatio = 0.92;

        // 工作区是 DIP 单位，和 Width/Height 一致，不需要再按 DPI 换算
        var w = Math.Min(designW, wa.Width * maxRatio);
        var h = Math.Min(designH, wa.Height * maxRatio);

        // 不能小于最小尺寸，否则布局会挤爆
        Width = Math.Max(w, MinWidth);
        Height = Math.Max(h, MinHeight);

        // 居中（CenterScreen 在尺寸变化后可能偏，这里显式摆一次）
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top + (wa.Height - Height) / 2;
    }

    /// <summary>标题栏显示版本号（取自程序集，避免和 csproj 两处不同步）。</summary>
    private void ShowVersion()
    {
        var asm = typeof(MainWindow).Assembly.GetName().Version;
        if (asm == null) return;

        // 1.3.1.0 → v1.3.1（末尾的 .0 去掉）
        var text = $"v{asm.Major}.{asm.Minor}.{asm.Build}";
        VersionText.Text = text;
        Title = $"桌游 AI 对局台 {text}";
    }

    // ------------------------------------------------------------ 设置

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RailwayTour", "settings.json");

    private static string ReplayRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RailwayTour", "replays");

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                _settings = AppSettings.FromJson(File.ReadAllText(SettingsPath));
        }
        catch (IOException)
        {
            _settings = new AppSettings();
        }

        _replayRoot = ReplayRoot;
        Directory.CreateDirectory(_replayRoot);

        ModeCombo.ItemsSource = GameProfile.All;
        ModeCombo.SelectedItem = GameProfile.FromVariant(_settings.Variant);
        if (ModeCombo.SelectedItem == null) ModeCombo.SelectedIndex = 0;

        RoomIdBox.Text = string.Empty;
        UaBox.Text = _settings.UserAgent;
        AutoPlayCheck.IsChecked = _settings.AutoPlay;
        AutoSitCheck.IsChecked = _settings.AutoSit;
        CaptureCheck.IsChecked = _settings.CaptureSnapshots;
        DelayBox.Text = _settings.ActionDelayMs.ToString();
        StepMsBox.Text = _settings.ReplayStepMs.ToString();

        RefreshPlayerCountChoices();

        RefreshModelCombos();
        RefreshReplayList();
        UpdateSeatPanel();
    }

    private void SaveSettings()
    {
        try
        {
            if (ModeCombo.SelectedItem is GameProfile p)
            {
                _settings.Variant = p.Kind switch
                {
                    GameKind.RailwayEu => "eu",
                    GameKind.Catan => "ktd",
                    GameKind.Nimmt => "ntw",
                    GameKind.Jmz => "jmz",
                    GameKind.Lm => "lm",
                    _ => "us"
                };
            }

            _settings.UserAgent = string.IsNullOrWhiteSpace(UaBox.Text) ? _settings.UserAgent : UaBox.Text.Trim();
            _settings.AutoPlay = AutoPlayCheck.IsChecked == true;
            _settings.AutoSit = AutoSitCheck.IsChecked == true;
            _settings.CaptureSnapshots = CaptureCheck.IsChecked == true;
            if (int.TryParse(DelayBox.Text, out var d)) _settings.ActionDelayMs = Math.Max(100, d);
            if (int.TryParse(StepMsBox.Text, out var s)) _settings.ReplayStepMs = Math.Max(200, s);

            if (PlayerModelCombo.SelectedValue is string pid) _settings.PlayerModelId = pid;
            if (TranslatorModelCombo.SelectedValue is string tid) _settings.TranslatorModelId = tid;
            _settings.NpcModelIds = NpcModelList.SelectedItems.Cast<ApiEndpoint>().Select(x => x.Id).ToList();

            if (DeckCombo.SelectedItem is string deck) _settings.DeckName = deck;

            // 只有在「用户手动选过人数」时才写回。
            //
            // 否则自动推导出来的值（比如只有 1 个 AI 时算出 2 人）
            // 会把用户之前设的 3 人覆盖掉，重启后就是「配置不起作用」。
            if (_playerCountTouched)
                _settings.ExpectedPlayers = PlayerCountCombo.SelectedItem is int n ? n : 0;

            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, _settings.ToJson());
        }
        catch (IOException ex)
        {
            Log("保存设置失败: " + ex.Message);
        }
    }

    /// <summary>把内置本地算法加回模型池（删掉了也能一键找回）。</summary>
    private void AddLocalBrainClick(object sender, RoutedEventArgs e)
    {
        if (_settings.ModelPool.Any(m => LocalBrain.IsLocal(m)))
        {
            Log("[本地算法] 已经在模型池里了");
            return;
        }

        _settings.ModelPool.Insert(0, LocalBrain.CreateEndpoint());
        RefreshModelCombos();
        SaveSettings();
        Log("[本地算法] 已加入模型池（不联网、不花钱）");
    }

    /// <summary>导入 API：按厂商预设选地址、检测 Key、挑模型、定思考强度。</summary>
    private void ImportModelsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new ImportModelsWindow { Owner = this };
            var ok = dlg.ShowDialog();
            Log($"[导入] 对话框返回 {ok}，待导入 {dlg.Imported.Count} 个");

            if (ok != true || dlg.Imported.Count == 0) return;

            foreach (var ep in dlg.Imported) _settings.ModelPool.Add(ep);

            RefreshModelCombos();
            SaveSettings();
            Log($"[导入] 添加了 {dlg.Imported.Count} 个模型：{string.Join("、", dlg.Imported.Select(m => m.DisplayLong))}");
        }
        catch (Exception ex)
        {
            Log($"[导入] 打开导入窗口失败：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private void RefreshModelCombos()
    {
        var pool = _settings.ModelPool;

        PlayerModelCombo.ItemsSource = pool;
        PlayerModelCombo.DisplayMemberPath = "DisplayLong";
        PlayerModelCombo.SelectedValuePath = "Id";
        PlayerModelCombo.SelectedValue = _settings.PlayerModel?.Id;

        TranslatorModelCombo.ItemsSource = pool;
        TranslatorModelCombo.DisplayMemberPath = "DisplayLong";
        TranslatorModelCombo.SelectedValuePath = "Id";
        TranslatorModelCombo.SelectedValue = _settings.TranslatorModel?.Id;

        NpcModelList.ItemsSource = pool;
        NpcModelList.DisplayMemberPath = "DisplayLong";
        NpcModelList.SelectedValuePath = "Id";
        NpcModelList.SelectionMode = SelectionMode.Multiple;

        ModelPoolList.ItemsSource = pool;
        ModelPoolList.DisplayMemberPath = "DisplayLong";
        ModelPoolList.SelectedValuePath = "Id";

        // ModelPool 是 List<T>，增删不会通知 UI。
        // 这里统一刷新一次，避免「改了但界面没变」。
        ModelPoolList.Items.Refresh();
        NpcModelList.Items.Refresh();
        PlayerModelCombo.Items.Refresh();
        TranslatorModelCombo.Items.Refresh();
    }

    private void UpdateBackendInfo()
    {
        var ffmpeg = VideoComposer.FindFfmpeg();
        BackendInfo.Text = ffmpeg != null
            ? $"视频后端: ffmpeg ({ffmpeg})"
            : "视频后端: Windows Media Foundation（系统自带，输出 mp4）";
    }

    // ------------------------------------------------------------ 模式

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModeCombo.SelectedItem is not GameProfile p) return;
        _profile = p;
        DeckCombo.ItemsSource = p.DeckOptions.Count > 0 ? p.DeckOptions : null;
        if (p.DeckOptions.Count > 0) DeckCombo.SelectedIndex = 0;

        // 地图尺寸（目前只有卡坦岛有：小/中/大）。
        // 没有该选项的游戏把整块面板隐藏，避免出现一个空下拉框。
        var hasSize = p.SizeOptions.Count > 0;
        SizePanel.Visibility = hasSize ? Visibility.Visible : Visibility.Collapsed;
        SizeCombo.ItemsSource = hasSize ? p.SizeOptions : null;
        if (hasSize) SizeCombo.SelectedIndex = 0;

        ModeNote.Text = p.Implemented
            ? $"{p.BaseUrl}  ·  牌组：{string.Join(" / ", p.DeckOptions)}"
            : $"⚠ {p.Note}";
        ModeNote.Foreground = p.Implemented
            ? (Brush)FindResource("MutedBrush")
            : (Brush)FindResource("DangerBrush");

        RefreshPlayerCountChoices();
    }

    // ------------------------------------------------------------ 启动房间

    private async void StartClick(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            await StopAsync();
            return;
        }

        if (!_profile.Implemented)
        {
            Log($"「{_profile.DisplayName}」还没适配：{_profile.Note}");
            return;
        }

        // 有些游戏必须用大模型（比如截码战：要给「队友能懂、对手不能懂」的线索，
        // 本地算法只能给出废线索，等于送分）。这里提前拦住，
        // 而不是等开局后日志里刷「需要大模型」。
        if (_profile.RequiresLlm)
        {
            var bad = _settings.ModelPool
                .Where(m => LocalBrain.IsLocal(m))
                .Select(m => m.DisplayLong)
                .ToList();

            // 只要池子里还有可用的在线模型就不拦（用户可能给不同 AI 配了不同模型）
            var hasOnline = _settings.ModelPool.Any(m => !LocalBrain.IsLocal(m));
            if (!hasOnline)
            {
                Log($"⚠「{_profile.DisplayName}」需要大模型：{_profile.Note}");
                Log("请到「设置」添加一个在线模型（DeepSeek 等），再回来开始。");
                return;
            }

            if (bad.Count > 0)
                Log($"[提示]「{_profile.DisplayName}」用本地算法无法有效对局，已自动避开这些模型：{string.Join("、", bad)}");
        }

        // 房间号只能是字母数字、最多 8 位；中文和符号会 404
        var room = GameProfile.SanitizeRoomId(RoomIdBox.Text);
        if (room.Length == 0)
        {
            room = NewRoomId();
            RoomIdBox.Text = room;
            Log($"未填房间号，自动使用 {room}");
        }
        else if (room != RoomIdBox.Text)
        {
            RoomIdBox.Text = room;
            Log($"[房间号] 已清理为 {room}");
        }

        SaveSettings();

        _activeReplay = new ReplaySession
        {
            RoomId = room,
            Directory = Path.Combine(_replayRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + room)
        };
        Directory.CreateDirectory(_activeReplay.Directory);
        // 开局就把超出 5 局的旧回放清掉，避免目录越积越多
        PruneReplays();

        _slots.Clear();
        _playerSlot = null;
        _running = true;
        StartButton.Content = "停止";
        _loopCts = new CancellationTokenSource();

        try
        {
            // 只开 AI：玩家可以异地/其他设备进来，本机不必占座
            await AddAiInternalAsync(room);
            StartLoop();
            Log($"=== {_profile.DisplayName} 房间 {room} 已打开（1 个 AI 已就位） ===");
            Log("纯 AI 对局也可以：再加 AI 就能让它们自己打。玩家可从其他设备进同一房间，或点「玩家进入」占座。");
        }
        catch (Exception ex)
        {
            Log("启动失败: " + ex.GetBaseException().Message);
            await StopAsync();
        }
    }

    private static string DefaultUa() =>
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    private async Task CreateHostAndViewAsync(BrowserSlot slot, string room, bool showWindow)
    {
        // 离屏宿主必须「可见」，否则 Chromium 会节流渲染与定时器
        // 拉密需要高窗口：棋盘 SVG 铺满宽度时约 790 CSS px 高，
        // 加手牌区要 900+ CSS px，否则手牌落到视口外，
        // CDP 的鼠标事件被丢弃，拖拽全部落空。
        //
        // ⚠ 这里的换算踩过两个坑：
        //  1. WPF 的 Width/Height 是 DIP，不是 CSS 像素；
        //  2. WPF 的 SystemParameters.WorkArea 也按系统缩放算过，
        //     和 WebView2 里的 CSS 像素不是一回事
        //     （实测：WPF 报工作区 1920x1032、缩放 1.00，
        //      但 WebView 里 innerHeight 只有 668、dpr=1.17）。
        // 所以不能只信 WPF 的数值，窗口要尽量开大，让页面自己有足够空间。
        var work = SystemParameters.WorkArea;

        // 屏幕物理像素（不经过 DIP 换算），用它判断「最多能开多大」
        double screenW = 1920, screenH = 1080;
        try
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                var m = src.CompositionTarget.TransformToDevice;
                screenW = SystemParameters.PrimaryScreenWidth * m.M11;
                screenH = SystemParameters.PrimaryScreenHeight * m.M22;
            }
        }
        catch { }

        // 直接开到屏幕的 92%，给任务栏和边框留余量
        var hostWidth = Math.Max(900, screenW * 0.92);
        var hostHeight = Math.Max(700, screenH * 0.92);

        Log($"[窗口] 屏幕 {screenW:0}x{screenH:0} px, 工作区 {work.Width:0}x{work.Height:0} DIP → 宿主 {hostWidth:0}x{hostHeight:0}");

        var host = new Window
        {
            Title = "RailwayTourHost-" + slot.DisplayName,
            Width = hostWidth,
            Height = hostHeight,
            Left = -6000,
            Top = -6000,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            Content = new Grid(),
            Background = new SolidColorBrush(Color.FromRgb(0x28, 0x32, 0x46))
        };
        host.Show();
        slot.HostWindow = host;

        await slot.Browser.InitializeAsync((Grid)host.Content);

        await slot.Browser.NavigateAsync(_profile.RoomUrl(room));
        slot.Status = "已打开";

        if (showWindow) ShowViewWindow(slot);

        // 等页面真正加载完（首帧 + WebSocket 连接 + 渲染）
        await WaitForLoadedAsync(slot.Browser, TimeSpan.FromSeconds(20));

        // 注意：不要用 Emulation.setDeviceMetricsOverride 撑视口。
        // 它和 WebView2 的输入注入会打架 —— 实测拖拽时事件坐标
        // 会在两个位置之间乱跳（442,861 → 743,904），牌怎么都拖不动。
        // 视口不够高就老老实实把宿主窗口开大（见 CreateHostAndViewAsync）。
    }

    /// <summary>轮询直到页面可探测（不是 Unknown / 空白）。</summary>
    private static async Task WaitForLoadedAsync(BotBrowser browser, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(700);
            var probe = await browser.ProbeAsync();
            if (probe == null) continue;
            if (probe.Phase is not ("Unknown" or "Home")) return;
            if (probe.Seats.Count > 0 || probe.JoinableSeats.Count > 0) return;
        }
    }

    private void ShowViewWindow(BrowserSlot slot)
    {
        if (slot.ViewWindow != null)
        {
            Reparent(slot, (Panel)slot.ViewWindow.Content);
            slot.ViewWindow.Show();
            slot.ViewWindow.Activate();
            slot.WindowVisible = true;
            return;
        }

        // 窗口高度直接决定 WebView 的 CSS 视口高度。
        //
        // 拉密整页要 900+ CSS px 才装得下（棋盘 SVG 约 790 + 手牌区）：
        //   · 视口 668 高 → 手牌在 y≈861，落到视口外，滚动后棋盘又跑到上方，
        //     拖拽起点/终点总有一头在视口外 → 鼠标事件被丢弃 → 拖不动
        //   · 视口 908 高 → 手牌 y≈669、棋盘整块可见，拖拽正常（实测通过）
        //
        // 所以这里按工作区高度开满，不要写死小尺寸。
        var workArea = SystemParameters.WorkArea;
        var viewW = Math.Min(1200, Math.Max(900, workArea.Width - 40));
        var viewH = Math.Max(760, workArea.Height - 20);

        var grid = new Grid();
        var win = new Window
        {
            Title = $"{slot.DisplayName} — {(slot.IsAi ? "AI（只读）" : "玩家（可操作）")}",
            Width = viewW,
            Height = viewH,
            Content = grid,
            Background = new SolidColorBrush(Color.FromRgb(0x28, 0x32, 0x46))
        };

        // 关窗时把 WebView2 搬回离屏宿主：浏览器始终挂在可见宿主里渲染，AI 不被节流
        win.Closing += (_, e) =>
        {
            e.Cancel = true;
            if (slot.HostWindow?.Content is Panel hostPanel)
                Reparent(slot, hostPanel);
            win.Hide();
            slot.WindowVisible = false;
            Log($"[{slot.DisplayName}] 窗口已关闭（后台继续运行）");
        };

        slot.ViewWindow = win;
        Reparent(slot, grid);
        win.Show();
        slot.WindowVisible = true;
    }

    private static void Reparent(BrowserSlot slot, Panel target)
    {
        if (slot.Browser.View.Parent is Panel oldParent)
            oldParent.Children.Remove(slot.Browser.View);
        if (!target.Children.Contains(slot.Browser.View))
            target.Children.Add(slot.Browser.View);
    }

    private void ToggleWindowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BrowserSlot slot }) return;
        if (slot.WindowVisible)
        {
            if (slot.HostWindow?.Content is Panel hostPanel)
                Reparent(slot, hostPanel);
            slot.ViewWindow?.Hide();
            slot.WindowVisible = false;
            Log($"[{slot.DisplayName}] 窗口已隐藏（后台继续运行）");
        }
        else
        {
            ShowViewWindow(slot);
        }
    }

    // ------------------------------------------------------------ 玩家进入

    private async void PlayerJoinClick(object sender, RoutedEventArgs e)
    {
        if (!_running)
        {
            Log("请先点「开始」打开房间");
            return;
        }

        if (_playerSlot != null)
        {
            // 已经在场：切换窗口显示
            if (_playerSlot.WindowVisible)
            {
                if (_playerSlot.HostWindow?.Content is Panel hp) Reparent(_playerSlot, hp);
                _playerSlot.ViewWindow?.Hide();
                _playerSlot.WindowVisible = false;
            }
            else
            {
                ShowViewWindow(_playerSlot);
            }
            return;
        }

        var room = RoomIdBox.Text.Trim();
        var ua = string.IsNullOrWhiteSpace(_settings.UserAgent) ? DefaultUa() : _settings.UserAgent;
        var nick = string.IsNullOrWhiteSpace(_settings.Nickname) ? "我" : _settings.Nickname;

        var slot = new BrowserSlot
        {
            Browser = new BotBrowser(BotRole.Player, 0, nick, ua),
            Role = BotRole.Player
        };
        _playerSlot = slot;
        _slots.Insert(0, slot);

        await CreateHostAndViewAsync(slot, room, showWindow: true);

        if (_settings.AutoSit)
        {
            var raw = await slot.Browser.ExecuteAsync(ActionScripts.SetNickname(nick));
            if (raw != null) Log($"[玩家] 昵称: {raw}");
            raw = await slot.Browser.ExecuteAsync(ActionScripts.SitDown(0));
            Log($"[玩家] 坐下: {raw}");
        }

        if (_settings.AutoPlay && _activeReplay != null)
        {
            slot.Bot = CreateBot(slot, nick, "Player", _settings.PlayerModel);
            StartLoop();
        }
        else
        {
            // 玩家窗口也要自动过「选起始车票」这一步，否则整局开不了局。
            // 只做选票，不代打（对局中的操作留给玩家本人）。
            _ = AutoKeepTicketsAsync(slot);
        }

        UpdateSeatPanel();
        Log("[玩家] 本机玩家已进入房间");
    }

    /// <summary>
    /// 玩家窗口的「选起始车票」自动处理：只点票 + 确认，不做别的。
    /// 选票是开局必经步骤，卡在这里整局都动不了。
    /// </summary>
    private async Task AutoKeepTicketsAsync(BrowserSlot slot)
    {
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(1500);
            if (!_running) return;

            try
            {
                var raw = await slot.Browser.ExecuteAsync(ProbeScriptRunner.Script);
                var probe = PageProbe.Parse(raw);
                if (probe == null) continue;

                if (probe.Phase == "TicketChoice" && probe.OfferedTickets.Count >= 2)
                {
                    if (!probe.CanConfirmTickets)
                    {
                        await slot.Browser.ExecuteAsync(ActionScripts.SelectTopTickets(2));
                        continue;
                    }

                    var ids = probe.OfferedTickets.Take(2).Select(t => t.Id).ToList();
                    var r = await slot.Browser.ExecuteAsync(ActionScripts.KeepTickets(ids));
                    Log($"[玩家] 自动保留起始车票: {r}");
                    return;
                }

                // 已经过了选票阶段就不用再管
                if (probe.Phase is "Playing" or "Finished") return;
            }
            catch
            {
                // 窗口关了就退出
                return;
            }
        }
    }

    // ------------------------------------------------------------ AI 增删

    private async void AddAiClick(object sender, RoutedEventArgs e)
    {
        if (!_running)
        {
            Log("请先点「开始」打开房间");
            return;
        }
        await AddAiInternalAsync(RoomIdBox.Text.Trim());
        StartLoop();
    }

    private async Task AddAiInternalAsync(string room)
    {
        var index = _slots.Count(s => s.IsAi);
        var ua = _settings.NpcUserAgents.Count > 0
            ? _settings.NpcUserAgents[index % _settings.NpcUserAgents.Count]
            : DefaultUa();

        var slot = new BrowserSlot
        {
            Browser = new BotBrowser(BotRole.Ai, index + 1, "AI" + (index + 1), ua),
            Role = BotRole.Ai,
            ModelChoices = _settings.ModelPool.ToList(),
            SelectedModel = PickModelForNewSlot()
        };
        _slots.Add(slot);
        await CreateHostAndViewAsync(slot, room, showWindow: true);

        RenameAiSlots();
        UpdateSeatPanel();
        Log($"[AI{index + 1}] 已加入 · 模型 {slot.SelectedModel?.Name ?? "未选"}");
    }

    /// <summary>
    /// 给新窗口挑模型：优先用用户在「模型」下拉框里选的那个。
    ///
    /// 之前的做法是「挑第一个还没人用的」，结果用户明明选了 deepseek，
    /// 新 AI 却拿了本地算法 —— 选模型等于白选。
    /// 现在：用户选过就用用户的；没选过才退回「没人用的 → 轮流」。
    /// </summary>
    private ApiEndpoint? PickModelForNewSlot()
    {
        var models = _settings.ModelPool;
        if (models.Count == 0) return null;

        // 需要大模型的游戏（截码战）直接跳过本地算法：
        // 给本地算法只会得到废线索，等于送分。
        var pool = _profile.RequiresLlm
            ? models.Where(m => !LocalBrain.IsLocal(m)).ToList()
            : models;

        if (pool.Count == 0) return models[0];   // 没有在线模型时只能退回（上层会拦）

        // 1. 用户在下拉框里明确选的模型
        var preferred = PlayerModelCombo.SelectedItem as ApiEndpoint
                        ?? pool.FirstOrDefault(m => m.Id == _settings.PlayerModelId);
        if (preferred != null && pool.Contains(preferred)) return preferred;

        // 2. 没人用过的最优先
        var used = _slots.Select(s => s.SelectedModel?.Id).Where(id => id != null).ToHashSet();
        return pool.FirstOrDefault(m => !used.Contains(m.Id)) ?? pool[_slots.Count % pool.Count];
    }

    /// <summary>窗口内换模型（只在开局前可用）。</summary>
    private void SlotModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { Tag: BrowserSlot slot }) return;
        if (slot.SelectedModel == null) return;

        Log($"[{slot.DisplayName}] 模型 → {slot.SelectedModel.Name}");
    }

    /// <summary>按「最终 AI 总数」重新分配昵称：1 个=AI，2 个=AI/ai，3+=A1/A2/A3。</summary>
    private void RenameAiSlots()
    {
        var ais = _slots.Where(s => s.IsAi).ToList();
        for (var i = 0; i < ais.Count; i++)
            ais[i].Browser.DisplayName = NicknameAllocator.ForIndex(i, ais.Count);
    }

    private void RemoveAiClick(object sender, RoutedEventArgs e)
    {
        var ai = _slots.LastOrDefault(s => s.IsAi);
        if (ai == null) return;

        ai.Bot?.Stop();
        ai.Bot?.SaveReplay();
        ai.ViewWindow?.Hide();
        ai.HostWindow?.Close();
        _slots.Remove(ai);

        RenameAiSlots();
        UpdateSeatPanel();
        Log("[AI] 已移除最后一个 AI");
    }

    /// <summary>房主（第一个 AI 或本机玩家）自动开局时用的人数：已坐人数即可，全 AI 也能斗蛐蛐。</summary>
    /// <summary>
    /// 人数下拉按游戏给不同范围：卡坦岛 2..8，铁路 2..5。
    /// 之前写死 2..5，选不到卡坦岛支持的 6/7/8 人。
    /// </summary>
    /// <summary>
    /// 用户是否手动选过人数。
    ///
    /// 区分「用户选的」和「程序自动推导的」很重要：
    /// 只有用户选的才值得持久化，否则自动值会覆盖用户意图，
    /// 表现就是「配置不起作用」。
    /// </summary>
    private bool _playerCountTouched;

    /// <summary>程序主动设置选中值时置位，避免被误判成「用户操作」。</summary>
    private bool _suppressPlayerCountChange;

    private void PlayerCountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPlayerCountChange) return;
        if (!IsLoaded || PlayerCountCombo.SelectedItem is not int) return;
        _playerCountTouched = true;
    }

    private void RefreshPlayerCountChoices()
    {
        var counts = _profile.PlayerCounts;
        PlayerCountCombo.ItemsSource = counts;

        // 优先恢复用户上次选择的人数。
        //
        // 以前这里只判断「当前选中项是否合法」，不合法就重置成第一个（2 人）。
        // 于是用户设了 3 人、重启后又变回 2 人（用户报「配置不起作用」）。
        if (PlayerCountCombo.SelectedItem is not int cur || !counts.Contains(cur))
        {
            var saved = _settings.ExpectedPlayers;
            _suppressPlayerCountChange = true;
            try
            {
                PlayerCountCombo.SelectedItem = counts.Contains(saved)
                    ? saved
                    : counts.Count > 0 ? counts[0] : 2;
            }
            finally { _suppressPlayerCountChange = false; }
        }
    }

    private void SyncExpectedPlayers()
    {
        // 人数只由用户决定，程序**绝不自动改**。
        //
        // 之前这里会按「AI 数 + 玩家数」自动推导并覆盖下拉框，
        // 于是用户点「玩家进入」后人数自己从 2 变成 3，而且改不回去——
        // 用户反馈「匪夷所思」，这个行为确实是错的。
        //
        // 现在只做一件事：如果用户当前选的人数装不下已经坐下的人，
        // 只**提示**，不动值。
        var ais = _slots.Count(s => s.IsAi);
        var hasPlayer = _playerSlot != null ? 1 : 0;
        var occupied = ais + hasPlayer;

        if (PlayerCountCombo.SelectedItem is not int cur) return;

        if (occupied > cur)
        {
            Log($"⚠ 当前设的是 {cur} 人，但已经有 {occupied} 个座位（AI {ais} + 玩家 {hasPlayer}）。" +
                $"请手动把人数调到 {occupied} 或更多，否则坐不下。");
        }
    }

    private void UpdateSeatPanel()
    {
        var ais = _slots.Where(s => s.IsAi).ToList();
        AiSummary.Text = ais.Count == 0
            ? "—"
            : string.Join("、", ais.Select(a => a.DisplayName));

        NicknameHint.Text = ais.Count == 0
            ? ""
            : "昵称规则：1 个=AI，2 个=AI / ai，3 个及以上=A1、A2、A3…";

        if (_playerSlot == null)
        {
            PlayerStateText.Text = ais.Count >= 2
                ? "未进入（纯 AI 对局可正常进行）"
                : "未进入（可由其他设备加入）";
            PlayerJoinButton.Content = "玩家进入";
        }
        else
        {
            PlayerStateText.Text = _playerSlot.Seat > 0
                ? $"已进入 · 座位 #{_playerSlot.Seat}"
                : "已进入 · 未坐";
            PlayerJoinButton.Content = _playerSlot.WindowVisible ? "隐藏玩家窗口" : "显示玩家窗口";
        }

        if (_running) SyncExpectedPlayers();
    }

    // ------------------------------------------------------------ 房主控制

    private async void ApplyConfigClick(object sender, RoutedEventArgs e)
    {
        if (!_running) { Log("请先开始"); return; }

        var players = PlayerCountCombo.SelectedItem is int n ? n : 0;
        var deck = DeckCombo.SelectedItem as string;

        // 不依赖 IsOwner 猜测：LastStatus 只在 AI 决策时刷新，
        // 等待室里 Bot 还没决策，IsOwner 往往是 false/空，
        // 于是「有房主的窗口」被排在后面甚至被误判成「没有窗口能应用配置」。
        //
        // 改成：所有就绪窗口都试一遍，让 ConfigureGame 自己校验结果
        // （它现在会回读 checked 状态，改不动就返回 false）。
        var candidates = _slots.Where(s => s.Browser.IsReady)
            .OrderByDescending(s => s.Bot?.LastStatus?.IsOwner == true)
            .ToList();
        if (candidates.Count == 0) { Log("没有可用的浏览器窗口"); return; }

        foreach (var slot in candidates)
        {
            try
            {
                // 页面刚渲染时配置面板可能还没挂上事件，第一次点往往无效。
                // 所以重试两次，而不是一次失败就跳到下一个窗口。
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    var size = SizeCombo.SelectedItem as string;
                    var raw = await slot.Browser.ExecuteAsync(ActionScripts.ConfigureGame(players, deck, size));
                    if (IsOkRaw(raw))
                    {
                        Log($"[{slot.DisplayName}] 应用配置: {raw}");
                        return;
                    }

                    // 面板不存在 = 游戏已开始，重试也没用，直接如实报告
                    if (raw.Contains("配置面板不存在"))
                    {
                        Log($"⚠ 配置面板已关闭：游戏已经开始，人数/牌组只能在「开始游戏」前修改。" +
                            $"若要改，请先「结束游戏」回到等待室。");
                        return;
                    }

                    if (attempt == 2)
                        Log($"[{slot.DisplayName}] 配置未生效: {raw}");

                    await Task.Delay(600);
                }
            }
            catch (Exception ex)
            {
                Log($"[{slot.DisplayName}] 应用配置异常: {ex.Message}");
            }
        }

        Log("⚠ 没有窗口能应用配置：所有窗口都改不动（可能你不是房主）");
    }

    private async void HostStartClick(object sender, RoutedEventArgs e)
    {
        if (!_running) { Log("请先开始"); return; }

        var want = PlayerCountCombo.SelectedItem is int n ? n : 0;
        var deck = DeckCombo.SelectedItem as string;

        // 房主不一定是我们以为的那个窗口：
        // 入座顺序、谁先创建房间都会变，卡坦岛的探测也不带 IsOwner。
        // 所以不去猜「谁是房主」，而是把所有窗口轮一遍，
        // 谁那儿真有「开始游戏」按钮就点谁。都没找到才提示。
        var candidates = _slots.Where(s => s.Browser.IsReady).ToList();
        if (candidates.Count == 0) { Log("没有可用的浏览器窗口"); return; }

        // 房主优先排前面，少点几次
        candidates = candidates
            .OrderByDescending(s => s.Bot?.LastStatus?.IsOwner == true)
            .ToList();

        var tried = new List<string>();
        foreach (var slot in candidates)
        {
            try
            {
                var size = SizeCombo.SelectedItem as string;
                var raw = await slot.Browser.ExecuteAsync(ActionScripts.StartGame(want, deck, size));
                if (IsOkRaw(raw))
                {
                    Log($"[{slot.DisplayName}] 开始游戏: {raw}");
                    return;
                }
                tried.Add(slot.DisplayName);
            }
            catch (Exception ex)
            {
                tried.Add($"{slot.DisplayName}({ex.GetBaseException().Message})");
            }
        }

        // 一个都没点上：说清原因，别只丢一句「找不到」
        var occupied = candidates.Max(s => s.Bot?.LastStatus?.OccupiedSeats ?? 0);
        if (want > 0 && occupied < want)
            Log($"⚠ 没有窗口能开始：当前只有 {occupied} 人坐下，目标是 {want} 人；等其他人（含异地玩家）进来再开始。");
        else
            Log($"⚠ 轮询 {candidates.Count} 个窗口都没有「开始游戏」按钮（{string.Join("、", tried)}）；房主可能还没进房间，或本局已开始。");
    }

    /// <summary>粗略判断脚本返回的 JSON 是否 ok:true。</summary>
    private static bool IsOkRaw(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var json = RailwayTour.Core.Automation.ProbeJson.Unwrap(raw);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("ok", out var ok)
                   && ok.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch
        {
            return raw.Contains("\"ok\":true", StringComparison.Ordinal)
                || raw.Contains("\"ok\": true", StringComparison.Ordinal);
        }
    }

    private async void EndGameClick(object sender, RoutedEventArgs e)
    {
        // 同上：不猜房主，轮询所有窗口，谁有「结束游戏」就点谁
        var candidates = _slots.Where(s => s.Browser.IsReady)
            .OrderByDescending(s => s.Bot?.LastStatus?.IsOwner == true)
            .ToList();
        if (candidates.Count == 0) { Log("没有可用的浏览器窗口"); return; }

        foreach (var slot in candidates)
        {
            try
            {
                var raw = await slot.Browser.ExecuteAsync(ActionScripts.EndGame());
                if (IsOkRaw(raw)) { Log($"[{slot.DisplayName}] 结束游戏: {raw}"); return; }
            }
            catch { /* 换下一个窗口 */ }
        }
        Log("⚠ 没有窗口能结束游戏（可能已结束，或当前窗口不是房主）");
    }

    // ------------------------------------------------------------ 循环

    private void StartLoop()
    {
        if (_loopCts == null)
        {
            Log("[循环] 未启动：_loopCts 为 null");
            return;
        }
        var token = _loopCts.Token;

        // 给还没有 Bot 的 AI 槽位补上
        var ais = _slots.Where(s => s.IsAi).ToList();
        for (var i = 0; i < ais.Count; i++)
        {
            if (ais[i].Bot != null) continue;
            // 每个窗口用它自己选的模型；没选就退回设置页的默认
            var model = ais[i].SelectedModel ?? _settings.NpcModel(ais.Count > 1 ? i : 0);
            ais[i].Bot = CreateBot(ais[i], ais[i].DisplayName, "AI", model);

            // 连续录屏：从开局一直录到停止，比「每步一张」真实得多
            StartRecording(ais[i]);
        }

        // 开局后锁定模型选择
        foreach (var s in _slots) s.ModelSelectable = false;

        var botCount = _slots.Count(s => s.Bot != null);
        if (_loopTask == null || _loopTask.IsCompleted)
        {
            _loopTask = Task.Run(async () => await LoopAsync(token));
            Log($"[循环] 已启动，{botCount} 个 Bot，间隔 {_settings.PollIntervalMs}ms");
        }
        else
        {
            Log($"[循环] 已在运行，{botCount} 个 Bot");
        }
    }

    /// <summary>
    /// 给一个窗口启动连续录屏。
    ///
    /// 帧写到「局目录 / 角色 / frames」，停止时合成「局目录 / 角色 / replay.mp4」。
    /// 抓图失败（页面跳转等）只丢那一帧，不中断录制。
    /// </summary>
    private void StartRecording(BrowserSlot slot)
    {
        if (!_settings.CaptureSnapshots) return;
        if (slot.Recorder != null) return;

        try
        {
            // 目录名必须带序号。
            // 昵称规则是「1 个=AI，2 个=AI/ai」——在 Windows 上 AI 和 ai 是**同一个目录**
            // （大小写不敏感），两个窗口的帧会互相覆盖，回放只剩一个窗口。
            var roleDir = slot.IsAi ? "AI" : "Player";
            var slotIndex = _slots.IndexOf(slot);
            var baseDir = !string.IsNullOrEmpty(_activeReplay?.Directory)
                ? _activeReplay!.Directory
                : Path.Combine(_replayRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));

            var frameDir = Path.Combine(baseDir, $"{roleDir}{slotIndex + 1}", "frames");
            Directory.CreateDirectory(frameDir);

            var recorder = new RailwayTour.Core.Replay.ScreenRecorder(
                ct => slot.Browser.CapturePngAsync(ct),
                frameDir,
                _settings.RecordIntervalMs);

            recorder.Start();
            slot.Recorder = recorder;
            Log($"[{slot.DisplayName}] 开始录屏（每 {_settings.RecordIntervalMs}ms 一帧）");
        }
        catch (Exception ex)
        {
            Log($"[{slot.DisplayName}] 录屏启动失败: {ex.GetBaseException().Message}");
        }
    }

    /// <summary>把显示名变成安全的文件名（去掉路径非法字符）。</summary>
    private static string MakeSafeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "slot";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var s = new string(chars).Trim();
        return s.Length == 0 ? "slot" : s;
    }

    private IGameBot CreateBot(BrowserSlot slot, string nickname, string kind, ApiEndpoint model)
    {
        var dir = Path.Combine(_activeReplay!.Directory, slot.DisplayName);

        // 该窗口的花费：只统计它自己那个模型 + 这段对局期间的调用
        var ledger = new UsageLedger();

        void OnUsage(UsageRecord record)
        {
            _ledger.Add(record);
            Dispatcher.InvokeAsync(() =>
            {
                slot.AddCost(record.Cost, record.Currency);
                slot.AddTokens(record.PromptTokens, record.CompletionTokens);
            });
        }

        Task LogAsync(string msg) => Dispatcher.InvokeAsync(() => Log(msg)).Task;

        // ---------- 卡坦岛：另一套规则、另一套脚本 ----------
        if (_profile.Kind == GameKind.Catan)
        {
            var catanOptions = new CatanBotOptions
            {
                RoomId = RoomIdBox.Text.Trim(),
                Model = model,
                Nickname = nickname,
                Seat = 0,
                ActionDelayMs = _settings.ActionDelayMs,
                PollIntervalMs = _settings.PollIntervalMs,
                ReplayDirectory = dir,
                ActorKind = kind,
                PlayerCount = PlayerCountCombo.SelectedItem is int pc ? pc : 0,
                MapSize = null
            };

            return new CatanBot(
                catanOptions,
                (script, ct) => slot.Browser.ExecuteAsync(script, ct),
                (x, y, ct) => slot.Browser.ClickAtAsync(x, y, ct),
                LogAsync,
                ai: new AiClient(ledger) { OnUsage = OnUsage },
                ledger,
                OnUsage,
                capture: ct => slot.Browser.CapturePngAsync(ct));
        }

        // ---------- 牛头王：另一套规则，动作是点手牌 ----------
        if (_profile.Kind == GameKind.Nimmt)
        {
            var nimmtOptions = new NimmtBotOptions
            {
                RoomId = RoomIdBox.Text.Trim(),
                Model = model,
                Nickname = nickname,
                Seat = 0,
                ActionDelayMs = _settings.ActionDelayMs,
                PollIntervalMs = _settings.PollIntervalMs,
                ReplayDirectory = dir,
                ActorKind = kind,
                PlayerCount = PlayerCountCombo.SelectedItem is int npc ? npc : 0,
                DeckMode = DeckCombo.SelectedItem as string
            };

            return new NimmtBot(
                nimmtOptions,
                (script, ct) => slot.Browser.ExecuteAsync(script, ct),
                LogAsync,
                ai: new AiClient(ledger) { OnUsage = OnUsage },
                ledger,
                OnUsage,
                capture: ct => slot.Browser.CapturePngAsync(ct));
        }

        // ---------- 截码战：语言联想游戏，必须用大模型 ----------
        if (_profile.Kind == GameKind.Jmz)
        {
            var jmzOptions = new JmzBotOptions
            {
                RoomId = RoomIdBox.Text.Trim(),
                Model = model,
                Nickname = nickname,
                ActionDelayMs = _settings.ActionDelayMs,
                PollIntervalMs = _settings.PollIntervalMs,
                ReplayDirectory = dir,
                ActorKind = kind,
                PlayerCount = PlayerCountCombo.SelectedItem is int jpc ? jpc : 0
            };

            return new JmzBot(
                jmzOptions,
                (script, ct) => slot.Browser.ExecuteAsync(script, ct),
                LogAsync,
                ai: new AiClient(ledger) { OnUsage = OnUsage },
                ledger,
                OnUsage,
                capture: ct => slot.Browser.CapturePngAsync(ct));
        }

        // ---------- 拉密：纯逻辑游戏，本地规则引擎就能算 ----------
        if (_profile.Kind == GameKind.Lm)
        {
            var lmOptions = new LmBotOptions
            {
                RoomId = RoomIdBox.Text.Trim(),
                Model = model,
                Nickname = nickname,
                ActionDelayMs = _settings.ActionDelayMs,
                PollIntervalMs = _settings.PollIntervalMs,
                ReplayDirectory = dir,
                ActorKind = kind,
                PlayerCount = PlayerCountCombo.SelectedItem is int lpc ? lpc : 0,
                DeckMode = DeckCombo.SelectedItem as string
            };

            return new LmBot(
                lmOptions,
                (script, ct) => slot.Browser.ExecuteAsync(script, ct),
                LogAsync,
                ai: new AiClient(ledger) { OnUsage = OnUsage },
                ledger,
                OnUsage,
                capture: ct => slot.Browser.CapturePngAsync(ct),
                // 拉密的牌是 SVG，而且必须「拖拽」才能出牌（点击无效）
                dragAt: (sx, sy, dx, dy, ct) => slot.Browser.DragAtAsync(sx, sy, dx, dy, ct));
        }

        // ---------- 铁路环游 ----------
        var options = new BotOptions
        {
            RoomId = RoomIdBox.Text.Trim(),
            Model = model,
            Nickname = nickname,
            // 0 = 坐最小可坐座位；异地玩家可能先占了位置，不能写死
            Seat = 0,
            ActionDelayMs = _settings.ActionDelayMs,
            PollIntervalMs = _settings.PollIntervalMs,
            CaptureSnapshots = _settings.CaptureSnapshots,
            ReplayDirectory = dir,
            ActorKind = kind,
            DeckName = DeckCombo.SelectedItem as string,
            ExpectedPlayers = PlayerCountCombo.SelectedItem is int n ? n : 0
        };

        return new GameBot(
            options,
            (script, ct) => slot.Browser.ExecuteAsync(script, ct),
            ct => slot.Browser.CapturePngAsync(ct),
            msg => Dispatcher.InvokeAsync(() => Log(msg)).Task,
            ledger,
            OnUsage);
    }

    /// <summary>推进一个 Bot 并刷新它的状态显示。</summary>
    private async Task TickSlotAsync(BrowserSlot slot, CancellationToken ct)
    {
        if (slot.Bot == null || ct.IsCancellationRequested) return;

        try
        {
            await slot.Bot.TickAsync(ct);
            var st = slot.Bot.LastStatus;
            if (st == null) return;

            await Dispatcher.InvokeAsync(() =>
            {
                slot.Seat = st.MySeat;
                slot.Status = st.PhaseText;
                if (slot.Role == BotRole.Player) UpdateSeatPanel();
            });
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => Log($"[{slot.DisplayName}] 异常: {ex.GetBaseException().Message}"));
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            tick++;

            // 牛头王是「所有人同时暗选出牌」，AI 之间没有先后依赖。
            // 串行跑会让一个 AI 白等另一个（每次多花好几秒），
            // 所以这一模式并发推进所有 Bot。
            var parallel = _profile.Kind == GameKind.Nimmt;

            if (parallel)
            {
                var tasks = _slots.ToList()
                    .Where(s => s.Bot != null)
                    .Select(slot => TickSlotAsync(slot, ct))
                    .ToList();

                if (tasks.Count > 0)
                {
                    try { await Task.WhenAll(tasks); }
                    catch (OperationCanceledException) { break; }
                }
            }
            else
            {
                foreach (var slot in _slots.ToList())
                {
                    if (ct.IsCancellationRequested) break;
                    if (slot.Bot == null) continue;
                    await TickSlotAsync(slot, ct);
                }
            }

            // 心跳：每 20 轮打一次，用来确认循环确实在跑
            if (tick % 20 == 0)
            {
                var n = _slots.Count(s => s.Bot != null);
                await Dispatcher.InvokeAsync(() => Log($"[循环] 第 {tick} 轮，{n} 个 Bot 在跑"));
            }
            else if (tick == 1)
            {
                var n = _slots.Count(s => s.Bot != null);
                await Dispatcher.InvokeAsync(() => Log($"[循环] 已开始，{n} 个 Bot 在跑"));
            }

            try { await Task.Delay(_settings.PollIntervalMs, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async void StopClick(object sender, RoutedEventArgs e) => await StopAsync();

    private async Task StopAsync()
    {
        _running = false;
        _loopCts?.Cancel();
        _loopCts = null;
        StartButton.Content = "开始";

        // 先把所有窗口的录屏停掉、收集帧，再统一拼成一个视频。
        // 逐个窗口各导一个视频没法对时间，拼在一起才看得出「这一刻谁在干什么」。
        var recorded = new List<RailwayTour.Core.Replay.SlotFrames>();
        string? videoDir = null;

        foreach (var slot in _slots)
        {
            if (slot.Recorder == null) continue;
            try
            {
                var frames = await slot.Recorder.StopAsync();
                if (frames.Count > 0)
                    recorded.Add(new RailwayTour.Core.Replay.SlotFrames(slot.DisplayName, frames));

                videoDir ??= Path.GetDirectoryName(slot.Recorder.FrameDirectory);
                Log($"[{slot.DisplayName}] 录屏停止，{frames.Count} 帧");
            }
            catch (Exception ex)
            {
                Log($"[{slot.DisplayName}] 录屏停止失败: {ex.GetBaseException().Message}");
            }
        }

        if (recorded.Count > 0 && videoDir != null)
        {
            try
            {
                var mp4 = Path.Combine(videoDir, "replay.mp4");
                var frames = recorded.Max(r => r.Frames.Count);
                Log($"正在拼接 {recorded.Count} 个窗口的录屏（{frames} 帧）…");

                var video = await Task.Run(() => RailwayTour.Core.Replay.VideoCollage.Compose(
                    recorded, mp4, _settings.ReplayWidth, _settings.ReplayHeight, _settings.ReplayStepMs));

                if (video != null)
                    Log($"录屏已合成: {Path.GetFileName(video)}（{recorded.Count} 窗口 / {frames} 帧）");
                else
                    Log("录屏帧数不足，未合成视频");
            }
            catch (Exception ex)
            {
                Log("录屏合成失败: " + ex.GetBaseException().Message);
            }
        }

        foreach (var slot in _slots)
        {
            slot.Bot?.Stop();
            slot.Bot?.SaveReplay();

            if (slot.Recorder != null)
            {
                slot.Recorder.Dispose();
                slot.Recorder = null;
            }

            slot.ViewWindow?.Hide();
            await slot.Browser.DisposeAsync();
            slot.HostWindow?.Close();
        }

        _slots.Clear();
        _playerSlot = null;
        _activeReplay = null;
        RefreshReplayList();
        UpdateSeatPanel();
        Log("已停止");
    }

    // ------------------------------------------------------------ 日志

    /// <summary>
    /// 日志是否自动跟随到底部。
    /// 用户没动过 → 保持贴底；用户往上滚看历史 → 停止跟随，等他滚回底部再恢复。
    /// </summary>
    private bool _logFollow = true;

    private void LogBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 只有「用户滚动」才算数（内容变化也会触发，那种不该改跟随状态）
        if (e.ExtentHeightChange != 0) return;

        _logFollow = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - 2;
    }

    private void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {message}";
        _logLines.Add(line);

        // 只 append，不要整体赋值：给 TextBox.Text 赋新值会把光标和滚动位置
        // 重置到开头，日志一多就每加一行跳回顶部（踩过）。
        if (_logLines.Count > 2000)
        {
            // 真正超限时才重建一次内容
            _logLines.RemoveRange(0, 1000);
            LogBox.Text = string.Join(Environment.NewLine, _logLines);
            _logFollow = true;
        }
        else
        {
            if (LogBox.Text.Length > 0) LogBox.AppendText(Environment.NewLine);
            LogBox.AppendText(line);
        }

        // 用户正在翻历史就别抢他的滚动位置
        if (_logFollow)
        {
            LogBox.CaretIndex = LogBox.Text.Length;
            LogBox.ScrollToEnd();
        }

        // 同时落盘，方便外部诊断（UI 日志有时看不到）
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RailwayTour");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "app.log"), line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 日志写不进去不影响主流程
        }
    }

    // ------------------------------------------------------------ 设置页

    /// <summary>明暗主题切换。暗色省眼但浅色更清晰，让用户自己选。</summary>
    private void ThemeClick(object sender, RoutedEventArgs e)
    {
        var mode = Theme.Toggle(Application.Current);
        ThemeButton.Content = Theme.Label;
        Log(mode == Theme.Mode.Dark ? "[主题] 已切换到暗色" : "[主题] 已切换到亮色");
    }

    private void SaveSettingsClick(object sender, RoutedEventArgs e)
    {
        SaveSettings();
        RefreshModelCombos();
        Log("设置已保存");
    }

    private void AddModelClick(object sender, RoutedEventArgs e)
    {
        _settings.ModelPool.Add(new ApiEndpoint
        {
            Name = "新模型 " + (_settings.ModelPool.Count + 1),
            Provider = "自定义"
        });
        RefreshModelCombos();
    }

    private void RemoveModelClick(object sender, RoutedEventArgs e)
    {
        if (ModelPoolList.SelectedItem is not ApiEndpoint ep)
        {
            MessageBox.Show(this, "请先在列表里选中要删除的模型。", "删除模型",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 本地算法是兜底：API 不通、没网、不想花钱时全靠它。
        // 删掉就没有离线能力了，所以禁止删除。
        if (LocalBrain.IsLocal(ep))
        {
            MessageBox.Show(this,
                "「本地算法」是离线兜底模型，不能删除。\n\n" +
                "当 API 不通、没有网络或不想消耗额度时，AI 会回退到它继续打牌。",
                "不能删除本地模型",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 不允许删到空：至少要留一个模型，否则对局无法开始。
        if (_settings.ModelPool.Count <= 1)
        {
            MessageBox.Show(this, "至少要保留一个模型。", "删除模型",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var name = string.IsNullOrWhiteSpace(ep.Name) ? ep.Id : ep.Name;
        var ok = MessageBox.Show(this, $"确定删除模型「{name}」？", "删除模型",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;

        // 按 Id 删除，不靠引用相等——列表项可能来自 UI 绑定的副本。
        _settings.ModelPool.RemoveAll(x => x.Id == ep.Id);

        // 删掉的正好是当前玩家模型 / 翻译模型 → 回退到第一个可用的，
        // 否则下拉框会指向一个已经不存在的 id，开始游戏时直接失败。
        if (!_settings.ModelPool.Any(x => x.Id == _settings.PlayerModelId))
            _settings.PlayerModelId = _settings.ModelPool[0].Id;

        if (!_settings.ModelPool.Any(x => x.Id == _settings.TranslatorModelId))
            _settings.TranslatorModelId = _settings.PlayerModelId;

        // ModelPool 是 List<T>（不是 ObservableCollection），
        // 单纯重设 ItemsSource 到同一个实例时 WPF 不会重建列表，
        // 用户看到的就是「点了删除但模型还在」。所以显式刷新一次。
        RefreshModelCombos();
        ModelPoolList.Items.Refresh();

        SaveSettings();
    }

    private void EditModelClick(object sender, RoutedEventArgs e)
    {
        if (ModelPoolList.SelectedItem is not ApiEndpoint ep) return;
        var dlg = new ModelEditorWindow(ep) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            RefreshModelCombos();
            SaveSettings();
        }
    }

    /// <summary>生成一个像站点那样的房间号：小写字母 + 数字，6 位。</summary>
    private static string NewRoomId()
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyz23456789";
        var rnd = Random.Shared;
        var chars = new char[6];
        for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[rnd.Next(alphabet.Length)];
        return new string(chars);
    }

    // ------------------------------------------------------------ 分享链接

    /// <summary>
    /// 房间号输入变化：过滤成「字母 + 数字」并限长 8 位。
    ///
    /// 踩过的坑（用户报「房间号输入框不能输入、没有光标」）：
    /// 以前每次 TextChanged 都立刻回写过滤结果。中文输入法打字时，
    /// 拼音字母先进文本框、上屏又变成汉字，于是每次输入都被清理一遍——
    /// 用户看到的现象就是框里什么都没有、像根本不能输入。
    ///
    /// 修法：XAML 里给这个框关掉了输入法（InputMethod.IsInputMethodEnabled=False），
    /// 房间号本来就只收字母数字，不需要中文输入法。这里再兜一层：
    /// 整串都被清掉时不清空、只提示一次，避免又把框刷空。
    /// </summary>
    private void RoomIdChanged(object sender, TextChangedEventArgs e)
    {
        var raw = RoomIdBox.Text;
        var clean = GameProfile.SanitizeRoomId(raw);

        if (clean != raw)
        {
            // 整串都被清掉 → 保留原样并提示，别把框刷空
            if (clean.Length == 0)
            {
                HintRoomId();
            }
            else
            {
                var caret = RoomIdBox.CaretIndex;
                RoomIdBox.Text = clean;
                RoomIdBox.CaretIndex = Math.Min(caret, clean.Length);
                Log($"[房间号] 已清理为 {clean}（只能字母或数字，最多 {GameProfile.MaxRoomIdLength} 位）");
            }
        }

        SyncRoomDisplay();
    }

    /// <summary>
    /// 把真实 TextBox 的内容同步到自绘显示层，并定位光标。
    ///
    /// 这个输入框是「伪输入框」：真实 TextBox 的字体和插入符都设成透明，
    /// 只用来接收键盘；视觉由 RoomDisplay（文字）和 RoomCaret（自绘光标）负责。
    /// 原因是 WPF 在该自定义模板下画不出插入符（能打字但看不到光标）。
    /// </summary>
    private void SyncRoomDisplay()
    {
        var text = RoomIdBox.Text ?? string.Empty;

        RoomDisplay.Text = text;
        RoomPlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 光标位置 = 前缀文字宽度 + 左边距
        var caret = Math.Clamp(RoomIdBox.CaretIndex, 0, text.Length);
        var prefix = text[..caret];
        var width = MeasureTextWidth(prefix);

        RoomCaret.Margin = new Thickness(13 + width, 0, 0, 0);
        RoomCaret.Visibility = RoomIdBox.IsKeyboardFocused && text.Length < GameProfile.MaxRoomIdLength
            ? Visibility.Visible
            : (RoomIdBox.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed);
    }

    /// <summary>测量一段文字在输入框字体下的像素宽度。</summary>
    private double MeasureTextWidth(string s)
    {
        if (string.IsNullOrEmpty(s)) return 0;

        var typeface = new System.Windows.Media.Typeface(
            RoomDisplay.FontFamily, RoomDisplay.FontStyle,
            RoomDisplay.FontWeight, RoomDisplay.FontStretch);
        var ft = new System.Windows.Media.FormattedText(
            s,
            System.Globalization.CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            RoomDisplay.FontSize,
            System.Windows.Media.Brushes.Black,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        return ft.WidthIncludingTrailingWhitespace;
    }

    /// <summary>光标闪烁：500ms 亮灭一次，和系统光标节奏一致。</summary>
    private void RoomCaretTick(object? sender, EventArgs e)
    {
        if (!RoomIdBox.IsKeyboardFocused)
        {
            RoomCaret.Visibility = Visibility.Collapsed;
            return;
        }

        RoomCaret.Visibility = RoomCaret.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void RoomBoxFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        RoomBoxBorder.BorderBrush = (Brush)FindResource("AccentBrush");
        RoomBoxBorder.BorderThickness = new Thickness(2);
        RoomCaret.Visibility = Visibility.Visible;
        RoomCaretTimer.Start();
        SyncRoomDisplay();
    }

    private void RoomBoxBlur(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        RoomBoxBorder.BorderBrush = (Brush)FindResource("OutlineBrush");
        RoomBoxBorder.BorderThickness = new Thickness(1);
        RoomCaret.Visibility = Visibility.Collapsed;
        RoomCaretTimer.Stop();
    }

    /// <summary>
    /// 键盘/选区变化时同步光标位置。
    /// 用 PreviewKeyUp 而不是 KeyDown：让 TextBox 先处理完再取 CaretIndex。
    /// </summary>
    private void RoomIdPreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        SyncRoomDisplay();
    }

    private void RoomIdPreviewMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // 真实 TextBox 已经按点击位置设好 CaretIndex，这里只需要让自绘光标跟上
        SyncRoomDisplay();
    }

    /// <summary>
    /// 点击输入框时按「点到的字符位置」设置插入点。
    ///
    /// TextBox 的字体是透明的，默认点击定位依赖它自己的字符命中测试，
    /// 在透明前景 + 自定义模板下并不可靠；这里自己算一次更稳。
    /// </summary>
    private void RoomIdMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        RoomIdBox.Focus();

        var text = RoomIdBox.Text ?? string.Empty;
        if (text.Length == 0)
        {
            RoomIdBox.CaretIndex = 0;
            SyncRoomDisplay();
            return;
        }

        // 把点击位置换算成「第几个字符」
        var x = e.GetPosition(RoomDisplay).X;
        var best = text.Length;
        var acc = 0.0;
        for (var i = 0; i < text.Length; i++)
        {
            var w = MeasureTextWidth(text[i].ToString());
            if (x < acc + w / 2) { best = i; break; }
            acc += w;
        }

        RoomIdBox.CaretIndex = Math.Clamp(best, 0, text.Length);
        SyncRoomDisplay();
    }

    private void RoomIdSelectionChanged(object sender, RoutedEventArgs e)
    {
        SyncRoomDisplay();
    }

    private static bool _roomHinted;

    /// <summary>
    /// 输入了中文/符号时提示一次（只提示一次，避免每敲一个键刷屏）。
    /// </summary>
    private void HintRoomId()
    {
        if (_roomHinted) return;
        _roomHinted = true;
        Log("[房间号] 只能是字母或数字，中文和符号会被忽略");
    }

    /// <summary>复制房间链接，方便发给异地/其他设备的玩家。</summary>
    private void ShareLinkClick(object sender, RoutedEventArgs e)
    {
        var room = GameProfile.SanitizeRoomId(RoomIdBox.Text);
        if (room.Length == 0)
        {
            Log("[分享] 请先填房间号（字母或数字，最多 8 位）");
            return;
        }

        var url = _profile.RoomUrl(room);
        try
        {
            Clipboard.SetText(url);
            Log($"[分享] 已复制房间链接：{url}");
        }
        catch (Exception ex)
        {
            Log($"[分享] 复制失败（{ex.Message}），链接：{url}");
        }
    }

    // ------------------------------------------------------------ 用量页

    private void RefreshUsageClick(object sender, RoutedEventArgs e) => RefreshUsage();

    private void ClearUsageClick(object sender, RoutedEventArgs e)
    {
        _ledger.Clear();
        RefreshUsage();
        Log("用量已清零");
    }

    private void RefreshUsage()
    {
        // 全局汇总（所有窗口加起来）
        var totals = _ledger.TotalByCurrency();
        var hasAny = _ledger.TotalCalls > 0;

        if (!hasAny && _slots.All(s => s.CallCount == 0))
        {
            UsageTotalText.Text = "还没有调用记录";
            UsageBreakdownText.Text = "对局开始后，每次 AI 调用都会在这里累计 token 与花费。";
            UsageList.ItemsSource = null;

            // 即使还没调用，也把计价状态显示出来
            var models = _slots.Select(s => s.SelectedModel)
                .Where(m => m != null && !string.IsNullOrWhiteSpace(m.Model))
                .Select(m => m!.Model).Distinct().ToList();
            PricingSourceText.Text = models.Count == 0
                ? "计价：未选模型"
                : "计价：" + string.Join("；", models.Select(m => $"{m} → {OfficialPricing.Describe(m)}"));
            return;
        }

        UsageTotalText.Text = totals.Count == 0
            ? "—"
            : string.Join("  +  ", totals.OrderBy(kv => kv.Key)
                .Select(kv => kv.Key == Currency.Usd ? $"${kv.Value:0.0000}" : $"¥{kv.Value:0.0000}"));

        UsageBreakdownText.Text =
            $"{_ledger.TotalCalls} 次调用 · 输入 {_ledger.TotalPromptTokens:N0} tok · " +
            $"输出 {_ledger.TotalCompletionTokens:N0} tok · " +
            $"合计 {_ledger.TotalPromptTokens + _ledger.TotalCompletionTokens:N0} tok";

        // 计价来源：官方价格表命中就写清楚单价，查不到就明说暂未支持
        var usedModels = _slots
            .Select(s => s.SelectedModel)
            .Where(m => m != null && !string.IsNullOrWhiteSpace(m.Model))
            .Select(m => m!.Model)
            .Distinct()
            .ToList();

        if (usedModels.Count == 0)
        {
            PricingSourceText.Text = "计价：未选模型";
        }
        else
        {
            var parts = usedModels.Select(m => $"{m} → {OfficialPricing.Describe(m)}").ToList();
            var anyUnsupported = usedModels.Any(m => !OfficialPricing.IsSupported(m));
            PricingSourceText.Text = "计价：" + string.Join("；", parts)
                + (anyUnsupported ? $"（{OfficialPricing.UnsupportedText}）" : "");
        }

        // 每个窗口一行，各自模型与花费
        var rows = _slots.Select(s => new UsageRow
        {
            SlotName = s.DisplayName,
            ModelName = s.SelectedModel?.Name ?? "—",
            CallsText = s.CallCount == 0 ? "—" : s.CallCount + " 次",
            TokenText = s.TotalTokens > 0 ? s.TotalTokens.ToString("N0") + " tok" : "—",
            CostText = s.CostText
        }).ToList();

        // 再按模型补上汇总行
        foreach (var sum in _ledger.Summarize())
        {
            rows.Add(new UsageRow
            {
                SlotName = "合计",
                ModelName = sum.ModelName,
                CallsText = sum.Calls + " 次",
                TokenText = sum.TotalTokens.ToString("N0") + " tok",
                CostText = sum.CostText
            });
        }

        UsageList.ItemsSource = rows;
    }

    // ------------------------------------------------------------ 回放页

    /// <summary>回放最多保留几局，超出的自动删掉最旧的。</summary>
    private const int MaxReplaySessions = 5;

    /// <summary>
    /// 只保留最近 N 局回放，删掉更旧的目录。
    /// 目录名以 yyyyMMdd-HHmmss 开头，按名字倒序就是按时间倒序。
    /// </summary>
    private void PruneReplays()
    {
        if (!Directory.Exists(_replayRoot)) return;

        var dirs = Directory.GetDirectories(_replayRoot)
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
            .ToList();

        foreach (var old in dirs.Skip(MaxReplaySessions))
        {
            // 正在写入的这一局绝不能删
            if (_activeReplay != null &&
                string.Equals(Path.GetFullPath(old), Path.GetFullPath(_activeReplay.Directory),
                    StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 删不掉就算了（可能被别的程序占着），不影响主流程
            }
        }
    }

    private void RefreshReplayList()
    {
        ReplayList.ItemsSource = null;
        if (!Directory.Exists(_replayRoot)) return;

        PruneReplays();

        var items = new List<ReplayListItem>();
        foreach (var dir in Directory.GetDirectories(_replayRoot))
        {
            // session.json 实际写在「每局目录 / 角色子目录（AI、ai、玩家）」下，
            // 不在顶层。之前只在顶层找，所以每局都被标成「不完整」、
            // 导出文本/视频也找不到会话（点了没反应）。
            var sessionFile = FindSessionFile(dir);
            items.Add(new ReplayListItem
            {
                Path = sessionFile != null ? Path.GetDirectoryName(sessionFile)! : dir,
                Name = Path.GetFileName(dir),
                HasSession = sessionFile != null
            });
        }

        ReplayList.ItemsSource = items
            .OrderByDescending(x => x.Name, StringComparer.Ordinal)
            .Take(MaxReplaySessions)
            .ToList();
    }

    /// <summary>
    /// 找一局回放的 session.json。
    ///
    /// 它写在「局目录 / 角色子目录」下（AI、ai、玩家…），不在顶层，
    /// 所以要往下看一层。有多个时优先 AI（主视角），其次任意。
    /// </summary>
    private static string? FindSessionFile(string sessionDir)
    {
        var top = Path.Combine(sessionDir, "session.json");
        if (File.Exists(top)) return top;

        try
        {
            var subs = Directory.GetDirectories(sessionDir);
            // 优先 AI 视角
            foreach (var sub in subs)
            {
                if (!string.Equals(Path.GetFileName(sub), "AI", StringComparison.OrdinalIgnoreCase)) continue;
                var f = Path.Combine(sub, "session.json");
                if (File.Exists(f)) return f;
            }
            foreach (var sub in subs)
            {
                var f = Path.Combine(sub, "session.json");
                if (File.Exists(f)) return f;
            }
        }
        catch
        {
            // 目录读不了就当没有
        }

        return null;
    }

    private void RefreshReplayClick(object sender, RoutedEventArgs e) => RefreshReplayList();

    private void ReplaySelected(object sender, SelectionChangedEventArgs e)
    {
        if (ReplayList.SelectedItem is not ReplayListItem item) return;
        var sessionFile = Path.Combine(item.Path, "session.json");
        if (!File.Exists(sessionFile))
        {
            TranscriptBox.Text = "这个目录没有 session.json";
            return;
        }

        var session = ReplaySession.Load(sessionFile);
        if (session == null)
        {
            TranscriptBox.Text = "读取失败";
            return;
        }

        TranscriptBox.Text = session.BuildTranscript();
        StepCountText.Text = $"共 {session.Steps.Count} 步";
    }

    private async void ExportVideoClick(object sender, RoutedEventArgs e)
    {
        if (ReplayList.SelectedItem is not ReplayListItem item) return;
        var session = ReplaySession.Load(Path.Combine(item.Path, "session.json"));
        if (session == null) return;

        var frames = new List<VideoComposer.Frame>();
        foreach (var step in session.Steps.OrderBy(s => s.Index))
        {
            if (string.IsNullOrEmpty(step.SnapshotFile)) continue;
            var png = Path.Combine(item.Path, step.SnapshotFile);
            if (File.Exists(png)) frames.Add(new VideoComposer.Frame(png, _settings.ReplayStepMs));
        }

        if (frames.Count == 0)
        {
            Log("没有快照可以合成视频");
            return;
        }

        var output = Path.Combine(item.Path, "replay.mp4");
        ExportButton.IsEnabled = false;
        try
        {
            var composer = new VideoComposer();
            var actual = await Task.Run(() => composer.Compose(frames, output, _settings.ReplayWidth, _settings.ReplayHeight));
            Log($"视频已导出: {actual}（后端 {composer.LastBackend}）");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(actual) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("导出失败: " + ex.GetBaseException().Message);
        }
        finally
        {
            ExportButton.IsEnabled = true;
        }
    }

    private void ExportTranscriptClick(object sender, RoutedEventArgs e)
    {
        if (ReplayList.SelectedItem is not ReplayListItem item) return;
        var session = ReplaySession.Load(Path.Combine(item.Path, "session.json"));
        if (session == null) return;

        var output = Path.Combine(item.Path, "transcript.md");
        File.WriteAllText(output, session.BuildTranscript());
        Log("文本已导出: " + output);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(output) { UseShellExecute = true });
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_running) return;
        _loopCts?.Cancel();
        foreach (var slot in _slots)
        {
            slot.Bot?.Stop();
            slot.Bot?.SaveReplay();
        }
    }
}

public sealed class ReplayListItem
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public bool HasSession { get; init; }
    public string Display => HasSession ? Name : Name + "（不完整）";

    /// <summary>
    /// 覆写 ToString。
    /// 界面用 DisplayMemberPath="Display" 显示，但无障碍工具（UIA）读的是 ToString()，
    /// 不覆写就会读成类名 RailwayTour.App.ReplayListItem。
    /// </summary>
    public override string ToString() => Display;
}

/// <summary>用量页表格的一行。</summary>
public sealed class UsageRow
{
    public string SlotName { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public string CallsText { get; init; } = string.Empty;
    public string TokenText { get; init; } = string.Empty;
    public string CostText { get; init; } = string.Empty;
}
